using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace LogisticsHub
{
    /// <summary>
    /// 底座「打洞」模块：量脚下地热、把地热换成站点能量、把本星球矿脉自动配进卡槽。
    ///
    /// 三件事，按发生顺序：
    ///   1) **地热采样**（<c>PowerSystem.CalculateGeothermalStrength</c>，与地热发电机同款，
    ///      基座周围 5 点地形采样，实测取值约 0.55~1.36）。采样与电网状态无关 ——
    ///      需要先知道这儿烫不烫，才能判断能不能靠地热自己跑起来。
    ///   2) **地热发电**：钻孔在工作时，按 <c>GeoPowerPerSec × 强度</c> 直接充进
    ///      <c>StationComponent.energy</c>（0.6.0 删掉的 30 MW 回来了，但这次是按地形强度算，
    ///      不是凭空一个定值）。能量池是货船起飞的燃料池，所以这条收益是实打实可见的。
    ///   3) **能不能工作**：电网通电（<c>consumerRatio &gt; 0.01</c>）**或** 地热强度够高
    ///      （<c>≥ GeoSelfPowerMin</c>，即钻到了够烫的地缝）→ 钻孔 / 采矿 / 护盾全部启动。
    ///      地热不够、又没接电缆 → 什么都不做，通电才工作的设定保留。
    ///
    /// 「通电」判定照抄 UIStationWindow._OnUpdate：
    ///   <c>pcId &gt; 0</c> 且 <c>powerSystem.netPool[consumerPool[pcId].networkId].consumerRatio &gt; 0</c>。
    ///   原版面板就是靠 consumerRatio 显示「断电 / 充电中」，二者口径一致。
    ///
    /// 存档安全性：只写运行时字典；station.storage / station.energy 本来就是存档数据。
    /// </summary>
    internal static class StationDrill
    {
        private static readonly Dictionary<long, bool> _powered = new Dictionary<long, bool>();
        private static readonly Dictionary<long, bool> _grid = new Dictionary<long, bool>();
        private static readonly Dictionary<long, bool> _filled = new Dictionary<long, bool>();
        private static readonly Dictionary<long, bool> _migrated = new Dictionary<long, bool>();
        private static readonly Dictionary<long, float> _strength = new Dictionary<long, float>();
        private static readonly Dictionary<long, float> _acc = new Dictionary<long, float>();
        private static readonly Dictionary<long, float> _fillAcc = new Dictionary<long, float>();
        /// <summary>海洋格兜底的节流计时器（3 s 一轮，见 <see cref="EnsureOceanSlot"/>）。</summary>
        private static readonly Dictionary<long, float> _oceanAcc = new Dictionary<long, float>();
        /// <summary>自动矿格容量的刷新计时器（1 s 一轮，独立于首次配货）。</summary>
        private static readonly Dictionary<long, float> _capAcc = new Dictionary<long, float>();
        /// <summary>每个站上一次写进去的自动格容量，用来判断「要不要打日志 / 要不要重写」。</summary>
        private static readonly Dictionary<long, int> _capNow = new Dictionary<long, int>();
        /// <summary>【0.9.80】每个站上一次「已配上有货的自动格数」，只在数字变了才打日志。</summary>
        private static readonly Dictionary<long, int> _fillPlaced = new Dictionary<long, int>();
        /// <summary>
        /// 【0.9.86】本站卡槽的「内容签名」（物品 id + 本地/星际供需逻辑，**不含库存数量**）。
        ///
        /// <para>
        /// 为什么需要：原版 <c>PlanetTransport.SetStationStorage</c> 每次改供需都会调
        /// <c>GalacticTransport.RefreshTraffic()</c> 重建远程配对表，而本 mod 的
        /// <see cref="AutoFill"/> / <see cref="EnsureOceanSlot"/> / <c>StationGas.Store</c> /
        /// <c>StationMiner.Store</c> 都是**直接写** <c>storage[i]</c> 的，一条都没通知物流系统。
        /// </para>
        /// <para>
        /// 后果就是玩家报的「**先放物流塔、后放采矿站 → 塔不来取货**」：
        /// 塔建好时 <c>AddStationComponent</c> 重建过一次配对表，那时本站还不存在；
        /// 本站建好时又会重建一次，但 <see cref="AutoFill"/> 要等通电后 0.5 s 才配货，
        /// 那一刻 20 格全是空的 → 一对都配不上；等配货真的写进去了，
        /// **配对表再没人重建**，塔那边的 <c>remotePairs</c> 里根本没有本站。
        /// 反过来「先放采矿站、后放塔」就正常 —— 建塔本身会重建一次，那时货已经配好了。
        /// </para>
        /// <para>
        /// 这层是兜底：每帧比一次签名，变了就请求重建。O(格数)，可忽略。
        /// </para>
        /// </summary>
        private static readonly Dictionary<long, long> _slotSig = new Dictionary<long, long>();
        /// <summary>
        /// 每个站右列自动格上一次对齐的「本星球资源集合」签名（见 <see cref="SyncVeinSlots"/>）。
        /// 签名变了 = 星球上的矿种换过（矿脉重构 / 某种矿被挖光），需要清旧格、补新矿种。
        /// </summary>
        private static readonly Dictionary<long, int> _resSig = new Dictionary<long, int>();
        /// <summary>矿脉重置后自动格重排的节流计时器（1 s 一轮）。</summary>
        private static readonly Dictionary<long, float> _resAcc = new Dictionary<long, float>();
        /// <summary>地热充能的余数累加器 —— 每帧的功率×dt 远小于 1 J 之外，不累加会全被截断成 0。</summary>
        private static readonly Dictionary<long, double> _geoAcc = new Dictionary<long, double>();
        private static bool _failed;
        private static bool _loggedPower;

        /// <summary>
        /// 能量池上限对齐：平时 30 GJ；装星环（OrbitalRing）时用它的星门判定线 12 GJ
        /// （它判的是 <c>energyMax == 12 GJ</c> 才准翘曲，30 GJ 反而被拦）。
        /// 每帧一个 long 比较，代价可忽略。与钻孔开关解耦 —— 见 Tick 开头。
        /// 新站初值走 PrefabDesc.stationMaxEnergyAcc，老存档读回来的值靠这里纠正。
        /// </summary>
        private static void EnsureEnergyAcc(StationComponent sc)
        {
            long eAcc = OrbitalRingCompat.EnergyAcc;
            if (sc.energyMax != eAcc)
            {
                Plugin.Log.LogInfo("站内能量池: 站 id=" + sc.id + " " + sc.energyMax +
                                   " J → " + eAcc + " J");
                sc.energyMax = eAcc;
            }
            // 上限被调小时（30 → 12 GJ）把溢出的电量截回去，避免 energy > energyMax。
            if (sc.energy > sc.energyMax)
                sc.energy = sc.energyMax;

            // 【0.9.77】装星环时，energyMax 一改，翘曲器上限就可能对不上：
            // 它的 StationComponent.Init 后置补丁按「建站那一刻的 energyMax」把 warperMaxCount
            // 定成 50 或 0，之后我们再改 energyMax 它不会跟着恢复。
            // 判成 0 的后果很硬：站里放不进翘曲器（needs[5] 恒为需求、传送带也喂不进去），
            // 跨星系彻底不派船。这里每帧补一次，只补不削。
            OrbitalRingCompat.EnsureWarpers(sc);
        }

        /// <summary>每帧调用（在 StationMiner.Tick 之前，采矿要用这里的发电/强度结果）。</summary>
        public static void Tick(PlanetFactory factory, StationComponent sc, Vector3 pos, Quaternion rot, float dt)
        {
            // 能量池上限与「钻孔开关」无关：玩家把钻孔关了（EnableDrill=false）也照样要跨星系派船，
            // 装星环时池子必须对齐到它的判定线 12 GJ —— 所以这一步放在早退之前。
            if (factory != null && sc != null && sc.id > 0)
                EnsureEnergyAcc(sc);

            if (_failed || !C.EnableDrill || factory == null || sc == null || sc.id <= 0)
                return;

            try
            {
                // 【0.9.48】不再按行星清空缓存：键里已经带了 planet.id（StationKey），
                // 多个行星的站可以同时存在。原来这段「换行星就 Clear()」在全星系驱动下
                // 会被每帧反复触发（A→B→A），缓存全部失效、还互相踩键。
                long key = StationKey.Of(factory, sc.entityId);

                // ---- 0a) 【0.9.86】卡槽内容变了就重建远程配对 ----
                // 必须放在「配货 / 吸气 / 采矿」之前：本帧末尾写进去的格子，
                // 下一帧这里就能发现，下一帧的 GalacticTransport.GameTick 重建完就生效。
                SyncSlotSignature(sc, key);

                // ---- 0) 能量池上限已由开头的 EnsureEnergyAcc() 对齐（与钻孔开关无关）----

                // ---- 0b) 接电网：修 plug 点 + 无线覆盖兜底（详见 StationPower）----
                StationPower.Ensure(factory, sc);

                // ---- 1) 地热采样（2 s 一次）。放在通电判定之前：
                //     没有这个值就没法判断「能不能靠地热自供电」。
                float acc;
                _acc.TryGetValue(key, out acc);
                acc += dt;
                if (acc >= C.GeoPeriod || !_strength.ContainsKey(key))
                {
                    acc = 0f;
                    _strength[key] = Sample(factory, pos, rot);
                }
                _acc[key] = acc;

                float geo = _strength[key];

                // ---- 1b) 回收 0.9.5/0.9.6 给站点实体补上去的发电机组 / 电力节点。
                //      那两个组件会让原版 UIGame 把本站当成「发电机建筑」，
                //      点击时去开「地热发电站 / 电力节点」窗口，并在同一帧里
                //      ShutAllFunctionWindow() 把站体窗口关掉 —— 表现就是「面板弹不出来」。
                //      地热收益不受影响：下面第 3 步 ChargeGeo 直接充站内电池。
                StationGeo.Ensure(factory, sc);

                // ---- 1c) 自动矿格容量：跟「矿物利用」等级走（1 s 一轮）----
                //      放在通电判定之前：断电的站也把容量刷对，面板一打开看到的就是真值。
                SyncAutoCap(sc, key, dt);

                // ---- 1d) 【0.9.30】第 10 格核电：氘核燃料棒 → 站内电池 ----
                //      必须放在供电判定之前 —— 「没电网、地热也不够、但有氘棒」的站
                //      要靠它把自己顶起来（这是玩家要的「核电发电机」）。
                StationNuclear.Tick(factory, sc, dt);

                // ---- 2) 供电判定：电网优先，其次地热，最后核电 ----
                bool grid = IsPowered(factory, sc);
                bool self = !grid && geo >= C.GeoSelfPowerMin;
                bool nuke = !grid && !self && StationNuclear.HasFuel(sc);
                bool on = grid || self || nuke;

                _grid[key] = grid;
                bool was;
                _powered.TryGetValue(key, out was);
                _powered[key] = on;

                // ---- 2b) 塔顶「未接电源」图标：原版只看 networkId，不看站内电池 ----
                //      本站靠地热/核电自持、常常不在任何电网里，原版会给它挂一个
                //      「未接电源」（SignData.NO_POWER_CONN）—— 站明明满功率在挖矿。
                //      这里把它改写成真实状态（通电 0 / 断电 2）。
                StationPower.SyncSign(factory, sc, on);

                if (!on)
                    return;                      // 断电且地热不够：不采矿、不开盾

                if (!was)
                    _loggedPower = false;

                if (!_loggedPower)
                {
                    _loggedPower = true;
                    Plugin.Log.LogInfo("物流站已启动: id=" + sc.id +
                                       " 供电=" + (grid
                                           ? "电网(" + Ratio(factory, sc).ToString("0.00") + ")"
                                           : (self ? "地热自供电" : "核电（" + StationNuclear.FuelName(sc) +
                                              " " + StationNuclear.FuelCount(sc) + " 根）")) +
                                       " 地热强度=" + geo.ToString("0.00") +
                                       " 地热发电=" + (C.GeoPowerPerSec * MiningTech.GeoMul * geo / 1e6f).ToString("0.00") + "MW（直充站内电池，" +
                                       "矿物利用 ×" + MiningTech.GeoMul.ToString("0.00") + "）" +
                                       (nuke ? " 核电=" + StationNuclear.PowerMw.ToString("0.#") + "MW" : ""));
                }

                // ---- 3) 地热直充：除了并网发电，还直接往站内能量池灌一份，
                //      这样即使节点没挂上（或旁边电网不给电）货船也起得来。
                ChargeGeo(sc, key, geo, dt);

                // 首次通电：把本星球矿物配进卡槽。独立于地热采样节流，
                // 0.5 s 一轮 —— 通电后玩家应该「马上就看见面板被填满」，
                // 而不是等下一次地形采样（2 s）才有动静。
                bool done;
                _filled.TryGetValue(key, out done);
                if (!done)
                {
                    float facc;
                    _fillAcc.TryGetValue(key, out facc);
                    facc += dt;
                    if (facc >= 0.5f)
                    {
                        facc = 0f;
                        if (AutoFill(factory, sc, key))
                            _filled[key] = true;
                    }
                    _fillAcc[key] = facc;
                }
                else
                {
                    // 0.9.5 迁移：0.9.4 之前配好的站，右列只有矿脉，没有水 / 原油。
                    // 只往「空槽」或「货量为 0 的槽」里补，绝不覆盖已有库存。
                    bool migrated;
                    _migrated.TryGetValue(key, out migrated);
                    if (!migrated)
                    {
                        float macc;
                        _fillAcc.TryGetValue(key, out macc);
                        macc += dt;
                        if (macc >= 1.0f)
                        {
                            _fillAcc[key] = 0f;
                            if (MigrateAutoSlots(factory, sc))
                                _migrated[key] = true;
                        }
                        else
                            _fillAcc[key] = macc;
                    }
                }

                // ---- 3b) 海洋格兜底（3 s 一轮）----
                // AutoFill / MigrateAutoSlots 都是「一座站只跑一次」的一次性动作：
                //   · 站是在装星环之前配好货的 → 那时熔岩星还是 -1，配不出海洋格；
                //   · 右列当时被矿占满 → AutoFill 直接 return false，永远不会再补。
                // 两种情况都会表现成「海洋抽不到」。这里做一条与那两条解耦的慢速兜底：
                // 只要右列还有空槽，就把海洋资源补进去（绝不覆盖已有物品）。
                EnsureOceanSlot(factory, sc, key, dt);

                // ---- 3c) 矿脉重置后的自动格重排（1 s 一轮）----
                // 矿脉重构（星球再生矿物）会把整颗星的矿种换掉：右列旧矿种的格子还占着，
                // 新矿种没有卡槽就永远采不出来。详见 SyncVeinSlots 注释。
                SyncVeinSlots(factory, sc, key, dt);

                // ---- 3d) 发货诊断（20 s 一轮，每站最多 3 条）----
                // 「站里有货、别处有需求，却一单都派不出去」时把关键数字打出来：
                // 原版派单要同时满足「配对表里有这一对」「本站有空闲运输机/货船」「电量过线」，
                // 少任何一条都表现成「不发货」，光看面板看不出来。
                LogShipping(sc, key, dt);
            }
            catch (System.Exception e)
            {
                _failed = true;
                Plugin.Log.LogError("钻孔模块失败（已停用）: " + e);
            }
        }

        public static void Forget(int entityId)
        {
            // 【0.9.48】键是 (行星, 实体)，拆站时行星可能已经不是本地行星了 ——
            // 按实体号把所有行星里的这一条都清掉（站数很少，遍历代价可忽略）。
            Prune(_powered, entityId);
            Prune(_grid, entityId);
            Prune(_filled, entityId);
            Prune(_migrated, entityId);
            Prune(_strength, entityId);
            Prune(_acc, entityId);
            Prune(_fillAcc, entityId);
            Prune(_oceanAcc, entityId);
            Prune(_capAcc, entityId);
            Prune(_capNow, entityId);
            Prune(_fillPlaced, entityId);
            Prune(_slotSig, entityId);
            Prune(_resSig, entityId);
            Prune(_resAcc, entityId);
            Prune(_geoAcc, entityId);
            Prune(_diagAcc, entityId);
            Prune(_diagN, entityId);
            StationNuclear.Forget(entityId);
            StationPower.Forget(entityId);
        }

        private static void Prune<T>(Dictionary<long, T> d, int entityId)
        {
            if (d.Count == 0)
                return;
            _tmpKeys.Clear();
            foreach (long k in d.Keys)
                if (StationKey.Entity(k) == entityId)
                    _tmpKeys.Add(k);
            for (int i = 0; i < _tmpKeys.Count; i++)
                d.Remove(_tmpKeys[i]);
            _tmpKeys.Clear();
        }

        private static readonly List<long> _tmpKeys = new List<long>(8);

        /// <summary>【0.9.88】发货诊断的节流计时 / 已报次数。</summary>
        private static readonly Dictionary<long, float> _diagAcc = new Dictionary<long, float>();
        private static readonly Dictionary<long, int> _diagN = new Dictionary<long, int>();

        /// <summary>
        /// 【0.9.88】「有货却发不出去」的诊断。原版派单要同时满足三件事：
        ///
        /// <list type="number">
        /// <item>配对表里有「本站供货 → 对方需求」这一对（<c>localPairs</c> / <c>remotePairs</c>）；</item>
        /// <item>本站还有空闲运输机 / 货船（<c>idleDroneCount</c> / <c>idleShipCount</c>，
        ///       都是玩家把「物流运输机 / 物流运输船」放进站里才有的）；</item>
        /// <item>站内电量过线（无人机 &gt; 0.8 MJ、货船 &gt; 6 MJ）。</item>
        /// </list>
        ///
        /// 少任何一条，面板上看起来都只是「不发货」，看不出是哪一条。所以这里在
        /// 「供给格里有货、但三条里有一条不满足」时打一行诊断（20 s 一轮、每站最多 3 条，
        /// 不会刷屏）。星环把星际站踢出行星内配对那个坑就靠这行暴露。
        /// </summary>
        private static void LogShipping(StationComponent sc, long key, float dt)
        {
            if (sc == null || sc.storage == null)
                return;

            float acc;
            _diagAcc.TryGetValue(key, out acc);
            acc += dt;
            if (acc < 20f)
            {
                _diagAcc[key] = acc;
                return;
            }
            _diagAcc[key] = 0f;

            int reported;
            _diagN.TryGetValue(key, out reported);
            if (reported >= 3)
                return;

            StationStore[] st = sc.storage;
            int supply = 0, stocked = 0;
            for (int i = 0; i < st.Length; i++)
            {
                if (st[i].itemId <= 0)
                    continue;
                if (st[i].localLogic != ELogisticStorage.Supply &&
                    st[i].remoteLogic != ELogisticStorage.Supply)
                    continue;
                supply++;
                if (st[i].count > 0)
                    stocked++;
            }
            if (stocked <= 0)
                return;                                  // 还没货：不用报

            int local = sc.localPairCount;
            int remote = sc.remotePairTotalCount;
            int drones = sc.idleDroneCount + sc.workDroneCount;
            int ships = sc.idleShipCount + sc.workShipCount;

            bool noPair = local <= 0 && remote <= 0;
            bool noCarrier = drones <= 0 && ships <= 0;
            bool noEnergy = sc.energy < 6000000L;
            // 只在「肯定发不出去」的两种状态下报，避免正常运转时刷噪声：
            //   · 一张配对表里都没有本站 —— 谁来都不会派单（星环那个坑就是这个形态）；
            //   · 电量连货船起飞的 6 MJ 都不到 —— 原版 DetermineDispatch 直接跳过。
            // 没有运输机/货船只是「本站自己不发」，对方仍可能派船来取，所以只写进日志不触发。
            if (!noPair && !noEnergy)
                return;

            var sb = new StringBuilder(220);
            sb.Append("发货诊断: 站 id=").Append(sc.id)
              .Append(" 供给格 ").Append(supply).Append("（有货 ").Append(stocked).Append("）")
              .Append(" · 行星内配对 ").Append(local)
              .Append(" · 星际配对 ").Append(remote)
              .Append(" · 运输机 ").Append(drones).Append("/").Append(sc.workDroneDatas != null ? sc.workDroneDatas.Length : 0)
              .Append(" · 货船 ").Append(ships).Append("/").Append(sc.workShipDatas != null ? sc.workShipDatas.Length : 0)
              .Append(" · 电量 ").Append((sc.energy / 1e6).ToString("0.#")).Append(" MJ");
            if (noPair)
                sb.Append("　→ 没有任何配对：确认塔那边设的是「需求」（同星球用行星内需求，跨星球用星际需求）；" +
                          "装了星环时还要确认本站没被它的 RematchLocalPairs 补丁排除");
            if (noCarrier)
                sb.Append("　→ 站里没有运输机/货船：把「物流运输机 / 物流运输船」放进站内卡槽，或用面板底部的 + 按钮补");
            if (noEnergy)
                sb.Append("　→ 电量不够起飞（无人机要 0.8 MJ、货船要 6 MJ）：接电网 / 补氘棒 / 给地热热点");
            _diagN[key] = reported + 1;
            Plugin.Log.LogWarning(sb.ToString());
        }

        /// <summary>
        /// 本站卡槽的「内容签名」：只看 <c>itemId</c> 与两路供需逻辑，**不看库存数量** ——
        /// 数量每帧都在变，带上它等于每帧重建一次配对表。
        /// </summary>
        private static long SlotSignature(StationComponent sc)
        {
            StationStore[] st = sc != null ? sc.storage : null;
            if (st == null)
                return 0L;
            long sig;
            unchecked
            {
                sig = 1469598103L;
                for (int i = 0; i < st.Length; i++)
                {
                    sig = sig * 31L + st[i].itemId;
                    sig = sig * 31L + (long)st[i].remoteLogic;
                    sig = sig * 31L + (long)st[i].localLogic;
                }
            }
            return sig;
        }

        /// <summary>
        /// 每帧比对一次签名：内容变了（自动配货写进新矿种、大气占格、别的路径改供需）
        /// 就请求重建远程配对表，否则「先建塔后建站」时塔永远看不到本站的货源。
        /// 第一次见到这个站只记基线，不触发重建（建站本身已经重建过一次）。
        /// </summary>
        private static void SyncSlotSignature(StationComponent sc, long key)
        {
            long sig = SlotSignature(sc);
            long prev;
            if (!_slotSig.TryGetValue(key, out prev))
            {
                _slotSig[key] = sig;
                return;
            }
            if (prev == sig)
                return;

            _slotSig[key] = sig;

            // 同一帧里已经有人请求过（卡槽加长 / 海洋格补配 / 面板改供需）就不再重复请求：
            // RefreshTraffic 是全星系 O(站数²×格数²) 的重算，一次就够。
            // 但「行星内」那张表一定要补 —— 它是按行星单独重算的，很便宜，
            // 而且别人请求重建时未必带上 <see cref="StationSlots.RequestLocal"/>。
            if (!StationSlots.RebuildPending)
                StationSlots.RequestRebuild("本站卡槽内容变化（站 id=" + sc.id +
                                            "）—— 自动配货 / 大气占格 / 新矿种，不重建的话塔那边匹配不到货源");
            StationSlots.RequestLocal(sc.planetId);
        }

        /// <summary>
        /// 【0.9.86】写完卡槽后调用：请求重建 + **同步签名基线**。
        /// 同步基线是为了避免「本帧显式请求 + 下一帧签名兜底」各触发一次重建。
        /// </summary>
        private static void MarkSlotsChanged(StationComponent sc, long key, string why)
        {
            StationSlots.RequestRebuild(why);
            StationSlots.RequestLocal(sc.planetId);
            _slotSig[key] = SlotSignature(sc);
        }

        /// <summary>
        /// 这个站现在能不能工作（电网通电 或 地热自供电）。
        /// <paramref name="planetId"/> 给 -1 = 任意行星（面板 / 旧调用），给了就精确匹配。
        /// </summary>
        public static bool Powered(int entityId, int planetId = -1)
        {
            return Find(_powered, entityId, planetId);
        }

        /// <summary>电网是不是在给它供电（不看地热）。面板要区分「电网友好 / 靠地热自己顶」。</summary>
        public static bool GridOn(int entityId, int planetId = -1)
        {
            return Find(_grid, entityId, planetId);
        }

        private static bool Find(Dictionary<long, bool> d, int entityId, int planetId)
        {
            foreach (KeyValuePair<long, bool> kv in d)
            {
                if (StationKey.Entity(kv.Key) != entityId)
                    continue;
                if (planetId >= 0 && StationKey.Planet(kv.Key) != planetId)
                    continue;
                return kv.Value;
            }
            return false;
        }

        /// <summary>
        /// 组合判定：能工作吗？钻孔模块被关掉时退回「只看电网」，与 0.9.3 之前一致。
        /// StationMiner / StationTurrets 都走这个口，避免两处各判一套。
        /// </summary>
        public static bool Working(PlanetFactory factory, StationComponent sc)
        {
            if (sc == null)
                return false;
            long wkey = StationKey.Of(factory, sc.entityId);
            if (C.EnableDrill && _powered.ContainsKey(wkey))
                return Powered(sc.entityId, factory != null && factory.planet != null ? factory.planet.id : -1);
            return IsPowered(factory, sc);
        }

        /// <summary>当前站的地热强度（未采样时为 0）。断电也会采样，面板据此给建议。</summary>
        public static float StrengthOf(int entityId, int planetId = -1)
        {
            foreach (KeyValuePair<long, float> kv in _strength)
            {
                if (StationKey.Entity(kv.Key) != entityId)
                    continue;
                if (planetId >= 0 && StationKey.Planet(kv.Key) != planetId)
                    continue;
                return kv.Value;
            }
            return 0f;
        }

        /// <summary>
        /// 地热发电功率（MW）：<c>GeoPowerPerSec × 强度 × 矿物利用倍率</c>。
        ///
        /// 【0.9.51】系数 = 10 MW：满强度 3.0 在 Lv0 就是 **30 MW**，Lv6（×1.90）= 57 MW，
        /// Lv20 到顶（×4）= 120 MW。面板读数、功率算式、`物流站已启动` 日志都读这里，
        /// 所以改系数不会出现「显示一个数、实际发另一个数」的两份口径。
        /// </summary>
        public static float GeoPowerMw(int entityId, int planetId = -1)
        {
            return C.GeoPowerPerSec * MiningTech.GeoMul * StrengthOf(entityId, planetId) / 1e6f;
        }

        /// <summary>采矿倍率：1.0 ~ C.GeoMineBoostMax（地热越强钻孔越快）。</summary>
        public static float MineBoost(int entityId, int planetId = -1)
        {
            float s = StrengthOf(entityId, planetId);
            return Mathf.Clamp(s, 1f, C.GeoMineBoostMax);
        }

        // ==================== 地热发电 ====================

        /// <summary>
        /// 把地热换成站点能量。写的是 <c>StationComponent.energy</c> —— 和电网充电、
        /// 货船起飞扣能量用的是同一个池子（原版 <c>InternalTickLocal</c> 里
        /// <c>energy += energyPerTick*power; energy -= 1000</c>），所以这里的收益
        /// 立刻能体现在「充电更快 / 没电缆也能起飞」上。
        ///
        /// 为什么用 double 累加：一帧只有 16 ms，2 MW × 0.016 = 32 000 J，虽然够大，
        /// 但低强度时（0.5 MW）也常有被截断的情况；累加器能保证长期不漏算。
        /// </summary>
        private static void ChargeGeo(StationComponent sc, long key, float geo, float dt)
        {
            if (sc.energyMax <= 0 || sc.energy >= sc.energyMax)
                return;

            // 【0.9.37】地热转换功率同样吃「矿物利用」等级：×（1 + 0.15 × Lv）。
            // 这里自己刷一次科技等级，不指望 SyncAutoCap 那条路径先刷过 ——
            // 它在 storage 长度不足时会提前 return，而地热收益不该因此掉回 Lv0。
            // Refresh 内部 2 s 节流，每帧调也不心疼。
            MiningTech.Refresh(Time.unscaledTime);
            double geoW = (double)C.GeoPowerPerSec * MiningTech.GeoMul;

            double acc;
            _geoAcc.TryGetValue(key, out acc);
            acc += geoW * geo * dt;
            if (acc < 1.0)
            {
                _geoAcc[key] = acc;
                return;
            }

            long add = (long)acc;
            acc -= add;
            _geoAcc[key] = acc;

            long e = sc.energy + add;
            sc.energy = e > sc.energyMax ? sc.energyMax : e;
            if (sc.energy < 0)
                sc.energy = 0;
        }

        // ==================== 通电判定 ====================

        /// <summary>电网是不是在给它供电（consumerRatio &gt; 0.01，口径同原版面板的「断电/充电中」）。</summary>
        public static bool IsPowered(PlanetFactory factory, StationComponent sc)
        {
            if (sc.pcId <= 0)
                return false;
            PowerSystem ps = factory != null ? factory.powerSystem : null;
            if (ps == null || ps.consumerPool == null || ps.netPool == null)
                return false;
            if (sc.pcId >= ps.consumerPool.Length)
                return false;

            int net = ps.consumerPool[sc.pcId].networkId;
            if (net <= 0 || net >= ps.netPool.Length)
                return false;
            PowerNetwork pn = ps.netPool[net];
            return pn != null && pn.consumerRatio > 0.01;
        }

        /// <summary>电网供电比供面板显示。</summary>
        internal static float GridRatio(PlanetFactory factory, StationComponent sc)
        {
            return factory == null || sc == null ? 0f : Ratio(factory, sc);
        }

        /// <summary>
        /// 【0.9.25】当前**实际从电网取用**的功率（MW）。
        ///
        /// 玩家反馈「接入电网之后，看不到当前用了多少电网功率」—— 原版站体窗口那一行
        /// 本来是会显示这个数的（`UIStationWindow._OnUpdate` 里
        /// <c>powerText = requiredEnergy × 60 × consumerRatio</c>），但 0.9.12 起我们把
        /// 那两格换成了「地热功率 / 地热强度」，电网一侧的数字就整条丢了。
        ///
        /// 口径和原版一字不差：
        ///   · <c>requiredEnergy</c> 是**每 tick 的所需能量**（J/tick），由
        ///     <c>StationComponent.SetPCState</c> 按电量比例写进消费者组件；
        ///   · × 60 换成 J/s（= W），再 × 网络的 <c>consumerRatio</c> 才是真正拿到的部分
        ///     （供电不足时电网只给一部分，这个比例同时决定站体能不能工作）。
        /// 所以它的上限就是 <c>workEnergyPerTick × 60</c> = 120 MW，正好和面板上的
        /// 「电池 … / +x MW」对得上。
        /// </summary>
        public static float GridDrawMw(PlanetFactory factory, StationComponent sc)
        {
            if (factory == null || sc == null || sc.pcId <= 0)
                return 0f;
            PowerSystem ps = factory.powerSystem;
            if (ps == null || ps.consumerPool == null || ps.netPool == null)
                return 0f;
            if (sc.pcId >= ps.consumerPool.Length)
                return 0f;

            PowerConsumerComponent c = ps.consumerPool[sc.pcId];
            int net = c.networkId;
            if (net <= 0 || net >= ps.netPool.Length)
                return 0f;
            PowerNetwork pn = ps.netPool[net];
            if (pn == null || pn.consumerRatio <= 0.0)
                return 0f;

            double w = (double)c.requiredEnergy * 60.0 * pn.consumerRatio;
            if (w <= 0.0)
                return 0f;
            return (float)(w / 1e6);
        }

        private static int NetworkId(PlanetFactory factory, StationComponent sc)
        {
            PowerSystem ps = factory.powerSystem;
            return ps?.consumerPool != null && sc.pcId > 0 && sc.pcId < ps.consumerPool.Length
                ? ps.consumerPool[sc.pcId].networkId
                : 0;
        }

        private static float Ratio(PlanetFactory factory, StationComponent sc)
        {
            PowerSystem ps = factory.powerSystem;
            int net = NetworkId(factory, sc);
            return ps?.netPool != null && net > 0 && net < ps.netPool.Length && ps.netPool[net] != null
                ? (float)ps.netPool[net].consumerRatio
                : 0f;
        }

        /// <summary>
        /// 自动矿格（右列）的每格容量跟「矿物利用」等级走：科技解锁 2 万，每级 +3 万，Lv16 到顶 50 万
        /// （曲线见 <see cref="MiningTech.AutoCap"/>）。
        ///
        /// 三个注意点：
        ///   ① 只动右列 <c>[AutoSlotStart, MaxItemKinds)</c>；左列是玩家手动配货区，永远按原版满容量；
        ///   ② <c>max</c> 是**会存档**的字段，所以不做「每帧刷」：1 s 一轮，值没变就一次都不写；
        ///   ③ 老存档的格子里可能已经存着超过新容量的货 —— 库存不动，只是不再进新货，
        ///      显示成「满格」，和原版把 max 调小是同一种表现。
        /// </summary>
        private static void SyncAutoCap(StationComponent sc, long key, float dt)
        {
            float acc;
            _capAcc.TryGetValue(key, out acc);
            acc += dt;
            if (acc < 1f)
            {
                _capAcc[key] = acc;
                return;
            }
            _capAcc[key] = 0f;

            StationStore[] st = sc.storage;
            if (st == null || st.Length <= C.AutoSlotStart)
                return;

            MiningTech.Refresh(Time.unscaledTime);

            int extra = GameMain.history != null ? GameMain.history.remoteStationExtraStorage : 0;
            int cap = MiningTech.AutoSlotCap(extra);

            int from = Mathf.Clamp(C.AutoSlotStart, 0, st.Length);
            bool wrote = false;
            for (int i = from; i < st.Length; i++)
            {
                if (st[i].max == cap)
                    continue;
                st[i].max = cap;
                wrote = true;
            }
            if (!wrote)
                return;

            int before;
            _capNow.TryGetValue(key, out before);
            _capNow[key] = cap;
            if (before != cap)
                Plugin.Log.LogInfo("自动矿格容量: 站 id=" + sc.id + " 每格 " + before + " → " + cap +
                                   "（矿物利用 Lv" + MiningTech.Level + "，" + (st.Length - from) +
                                   " 格合计 " + Short((long)cap * (st.Length - from)) + "）");
        }

        // ==================== 自动配货 ====================

        /// <summary>
        /// 本星球的**海洋资源**物品 id（水 / 硫酸 / 星环的岩浆），没有可抽取的海洋返回 0。
        ///
        /// 原版抽水站不是矿机的一种矿脉：它是 <c>EMinerType.Water</c>，产物直接取
        /// <c>planet.waterItemId</c>（见 MinerComponent 里 Water 分支）。
        /// 底座「打洞取本星球物资」当然应该把海洋也算一份 —— 之前只扫 veinPool，
        /// 水星球上 20 个卡槽里永远不会有水。
        ///
        /// <para>
        /// 【0.9.53】<c>waterItemId</c> 的取值口径（原版反编译核对过）：
        ///   · <c>&gt; 0</c> —— 可抽取的液体：水 1000、硫酸 1001、星环的甲烷 6205、
        ///     星环的黑海盐滩原油 1007、星环的岩浆 6251；
        ///   · <c>-1</c> —— **熔岩海**（<c>UIPlanetDetail</c> 显示「熔岩」，
        ///     <c>PlanetModelingManager</c> 把 <c>-waterItemId</c> 当海洋球体下标用）。
        ///     原版语义是「只有一层岩浆外观，没有能抽的液体」——
        ///     <c>MinerComponent</c> 的 Water 分支也是 <c>if (productId &gt; 0)</c> 才产出。
        ///   · <c>-2</c> —— **冰海**（显示「冰」），同理抽不出东西。
        /// </para>
        /// <para>
        /// 星环把熔岩主题（<c>theme.ID == 9</c>）的 <c>WaterItemId</c> 换成了它的岩浆（6251），
        /// 所以**新生成的**熔岩星 <c>waterItemId</c> 就是 6251，走第一个分支即可。
        /// 但老存档、以及没装 GalacticScale 时的老星球仍是 <c>-1</c>（它的
        /// <c>GameData.Import</c> 纠正补丁只挂在 GalacticScale 兼容块里），
        /// 那时必须补一条映射，否则熔岩星永远配不出海洋格 —— 就是玩家说的「岩浆海抽不到」。
        /// </para>
        /// </summary>
        public static int OceanItem(PlanetFactory factory)
        {
            if (!C.EnableOceanMining || factory == null)
                return 0;
            PlanetData pd = factory.planet;
            if (pd == null)
                return 0;

            int id = pd.waterItemId;
            if (id > 0)
                return id;

            // 熔岩海 + 装了星环：按星环的岩浆算（它自己也是这么定义熔岩海的）
            if (id == -1 && OrbitalRingCompat.HasMagma)
            {
                NoteOcean(pd, OrbitalRingCompat.MagmaItemId,
                          "熔岩海 → 星环的岩浆（原版 waterItemId=-1 没有可抽的液体，装了星环才按岩浆算）");
                return OrbitalRingCompat.MagmaItemId;
            }

            NoteOcean(pd, 0, id == -2 ? "冰海（原版也没有可抽的液体）" : "熔岩海（未装星环，原版不可抽取）");
            return 0;                             // -2 = 冰海 / 0 = 无海洋
        }

        /// <summary>每个星球只打一次「海洋判定结论」，出问题时一眼能看到是哪种情况。</summary>
        private static void NoteOcean(PlanetData pd, int item, string why)
        {
            int pid = pd != null ? pd.id : 0;
            if (!_oceanLogged.Add(pid))
                return;
            Plugin.Log.LogInfo("海洋判定: 星球 id=" + pid + " waterItemId=" + (pd != null ? pd.waterItemId : 0) +
                               " → " + (item > 0 ? ItemNameOf(item) + "（可抽）" : "不配海洋格") + "　" + why);
        }

        private static readonly HashSet<int> _oceanLogged = new HashSet<int>();

        /// <summary>
        /// 通电后把本星球矿物按储量降序配进**右列**卡槽
        /// （<c>[AutoSlotStart, storage.Length)</c>，默认 10 格，资源多时自动加长，每格 50 万）。
        ///
        /// 0.8.0 起卡槽分两列语义（用户要求）：
        ///   左列 <c>[0, 10)</c> —— 玩家自己配货，本模块**绝不触碰**；
        ///   右列 <c>[10, ...)</c> —— 自动扫描本星球矿物填入，专供「采矿 + 存储」。
        /// 所以「已配货」的判定只看右列：玩家往左列放过东西，不该阻止自动填充。
        /// 写法对齐 StationComponent.Init 里 isCollector 分支填 collectionIds 的方式。
        ///
        /// 【0.9.80】右列不再固定 10 格：进来先按本星球资源种类把 storage 加长
        /// （见 <see cref="AutoSlotsFor"/>），并且**配不完就一直重试**（返回 false），
        /// 直到每一种资源都有卡槽为止 —— 否则没有卡槽的那几种矿永远采不出来。
        /// </summary>
        private static bool AutoFill(PlanetFactory factory, StationComponent sc, long key)
        {
            StationStore[] st = sc.storage;
            if (st == null || st.Length == 0)
                return false;

            int from = Mathf.Clamp(C.AutoSlotStart, 0, st.Length);
            if (st.Length - from <= 0)
                return false;                     // 卡槽没扩到 20（老存档）：不自动填

            List<int> items = PlanetVeins(factory);
            if (items.Count == 0)
                return false;                     // 本星球没矿脉：留空，等玩家手动配

            // 【0.9.80】先按「本星球资源种类」把右列加长到刚好装下（只长不缩，硬上限 30 格）。
            // 以前死守 10 格：资源超过 10 种的星球会有几种永远没有卡槽，
            // StationMiner.Store 找不到空槽 → MineMixed 把整轮采矿掐掉 ——
            // 玩家看到的就是「这颗星球完全不采矿」（实测：12 种的星球）。
            int need = C.AutoSlotStart + AutoSlotsFor(factory, items.Count);
            if (StationSlots.EnsureCapacity(sc, need))
                st = sc.storage;                  // 换了新数组，旧引用作废

            int slots = st.Length - from;
            if (slots <= 0)
                return false;

            // 【0.9.53】不再要求「右列全空」：塔顶大气可能先自动占了预留格，
            // 这时矿照样要补进剩下的空格（以前这里一看到右列有货就整体放弃，
            // 结果气体先占一格 → 矿物一格都不配）。
            int free = 0;
            for (int i = from; i < st.Length; i++)
                if (st[i].itemId == 0)
                    free++;
            if (free <= 0)
                return false;                     // 右列满了：没地方放，等玩家腾格子

            int extra = GameMain.history != null ? GameMain.history.remoteStationExtraStorage : 0;
            // 右列：容量跟「矿物利用」等级走（2 万起，每级 +3 万，封顶 50 万）；见 MiningTech.AutoSlotCap。
            // 左列是玩家手动配货区，仍按原版满容量，不受科技限制。
            MiningTech.Refresh(Time.unscaledTime);        // 首次配货可能早于 SyncAutoCap 的 1 s 节流
            int cap = MiningTech.AutoSlotCap(extra);
            int full = C.MaxItemCount + extra;

            // 【0.9.80】先排除「右列里已经有」的物品。
            // 以前 AutoFill 只跑一次、右列全空，直接 items[0..n-1] 铺下去就行；
            // 现在会重试（见 return），前面几种已经有卡槽了，再铺一遍会让同一种矿占两格。
            List<int> todo = null;
            for (int i = 0; i < items.Count; i++)
            {
                if (HasColumn(st, from, items[i]))
                    continue;
                if (todo == null)
                    todo = new List<int>(items.Count);
                todo.Add(items[i]);
            }

            int occupied = 0;
            for (int i = from; i < st.Length; i++)
                if (st[i].itemId != 0)
                    occupied++;

            // 【0.9.53】给大气留几格：本站塔顶会吸本行星的气体（创世之书下普通行星也有），
            // 气体自动占右列。这里先按「本行星几种气体」预留，免得矿把格子一次占满。
            int reserve = StationGas.ReserveSlots(factory, sc, slots);
            int budget = Mathf.Max(0, free - reserve);
            int n = todo != null ? Mathf.Min(todo.Count, budget) : 0;
            if (n <= 0)
                return todo == null;              // 全都配好了 → 收工；还有没配的 → 等空槽

            // 只往**空格**里放：气体可能已经先占了预留格，所以绝不清空/覆盖已有卡槽。
            // 本地点对点喂给传送带、星际靠运输机出货：两路都设成「供应」，
            // 站里一有矿就能被拉走（这正是「开始采矿供应」要的效果）。
            // 非星际站的原版口径是把 remoteLogic 压成 None（见 PlanetTransport.SetStationStorage），
            // 这里照同一条规则来，免得存档里留下一个永不生效的「星际供应」。
            ELogisticStorage rem = sc.isStellar ? ELogisticStorage.Supply : ELogisticStorage.None;
            int placed = 0;
            for (int i = from; i < st.Length && placed < n; i++)
            {
                if (st[i].itemId != 0)
                    continue;                     // 气体已占的格子跳过
                st[i] = new StationStore(todo[placed], 0, 0, 0, 0, cap,
                                         ELogisticStorage.Supply, rem);
                placed++;
            }
            // 【0.9.86】新配上的格子必须让物流系统重建一次配对表。
            // 这就是「先放物流塔、后放采矿站 → 塔不来取货」的根因：
            // 塔建好时配对表里没有本站，本站建好那次重建又赶在配货之前（那时 20 格全空）。
            if (placed > 0)
                MarkSlotsChanged(sc, key, "自动配货新增 " + placed + " 格（站 id=" + sc.id + "）");

            // 剩下的空格只补容量（max 是 0 时 UI 会显示成满格），不动物品
            for (int i = from; i < st.Length; i++)
                if (st[i].max <= 0)
                    st[i].max = cap;
            // 左列空槽补容量：玩家往里放货时 max 是 0 会显示成满格
            for (int i = 0; i < from && i < st.Length; i++)
                if (st[i].max <= 0)
                    st[i].max = full;

            // 只在「这一轮真的多配上了几格」时打日志：AutoFill 现在会一直重试到
            // 所有资源都有卡槽为止（见 return），每 0.5 s 打一遍会把日志刷爆。
            int nowUsed = occupied + placed;
            int prevPlaced;
            _fillPlaced.TryGetValue(key, out prevPlaced);
            if (nowUsed != prevPlaced)
            {
                _fillPlaced[key] = nowUsed;
                var sb = new StringBuilder(160);
                int ocean = OceanItem(factory);
                int oil = OilItem(factory);
                sb.Append("钻孔已启动: 本星球资源 ").Append(items.Count).Append(" 种 → 自动填充右列 ")
                  .Append(nowUsed).Append("/").Append(slots).Append(" 格: ");
                int shownNames = 0;
                for (int i = from; i < st.Length && shownNames < nowUsed; i++)
                {
                    if (st[i].itemId <= 0)
                        continue;
                    ItemProto ip = LDB.items.Select(st[i].itemId);
                    if (shownNames > 0) sb.Append(" · ");
                    sb.Append(ip != null ? ip.name : ("#" + st[i].itemId));
                    if (ocean > 0 && st[i].itemId == ocean) sb.Append("（海洋·无限）");
                    else if (oil > 0 && st[i].itemId == oil) sb.Append("（油渗）");
                    shownNames++;
                }
                sb.Append("　| 每格 ").Append(cap)
                  .Append("；左列 1~").Append(from).Append(" 格留给玩家手动配货");
                if (reserve > 0)
                    sb.Append("；右列另留 ").Append(reserve).Append(" 格给塔顶大气（自动占位）");
                if (slots > C.AutoSlotsDefault)
                    sb.Append("；本星球资源 ").Append(items.Count)
                      .Append(" 种 > 默认 ").Append(C.AutoSlotsDefault)
                      .Append(" 格，右列已加长到 ").Append(slots).Append(" 格");
                Plugin.Log.LogInfo(sb.ToString());
            }

            // 只有「所有资源都拿到卡槽」才算配完。没配完就保持 false，0.5 s 后再来一轮
            // （下一轮若容量不够会继续加长，直到硬上限）。以前这里恒返回 true，
            // 于是「装不下的那几种」被永久放弃 —— 也就是玩家说的「这颗星球采不出矿」。
            return placed >= (todo != null ? todo.Count : 0);
        }

        /// <summary>
        /// 【0.9.80】本星球需要几格**自动矿格**。
        ///
        /// 口径 = 矿脉/海洋/原油种类（<paramref name="oreKinds"/>，来自 <see cref="PlanetVeins"/>）
        /// + 大气气体种类（<see cref="StationGas.Kinds"/>，塔顶会吸进右列）。
        /// 夹在 <c>[AutoSlotsDefault, MaxAutoSlots]</c>：
        ///   · 资源少的星球维持 10 格，站体大小、存档体积都不变；
        ///   · 资源多的（星环 / 创世之书下 12 种很常见）按需加长，最多 30 格。
        ///
        /// 为什么要 + 气体：<see cref="AutoFill"/> 会先扣掉 <c>StationGas.ReserveSlots</c>
        /// 给气体留的格数，只加长矿的部分的话气体一来又把矿挤出去，白忙。
        /// 重叠（同一物品既是海洋又是气体，例如甲烷星）会多算一格，无所谓 ——
        /// 多一个空格比少一个格（那种资源直接采不出来）便宜得多。
        /// </summary>
        private static int AutoSlotsFor(PlanetFactory factory, int oreKinds)
        {
            int gas = 0;
            try
            {
                if (C.EnableGasCollect && Plugin.GasCollectSpeed > 0f && factory != null)
                    gas = StationGas.Kinds(factory.planet);
            }
            catch
            {
                gas = 0;
            }
            return Mathf.Clamp(oreKinds + gas, C.AutoSlotsDefault, C.MaxAutoSlots);
        }

        /// <summary>
        /// 老存档迁移：0.9.4 之前右列只配了矿脉，海洋（水 / 硫酸）和原油没进去。
        /// 这里把缺的那几种补进右列，规则很保守 ——
        ///   · 只往「空槽（itemId=0）」或「货量为 0 的槽」里写，**绝不动已有库存**；
        ///   · 没有可用槽位就放弃（返回 false，下一轮再试，玩家腾出槽位就能补上）。
        /// 返回 true = 没什么可补的了（不再重试）。
        /// </summary>
        private static bool MigrateAutoSlots(PlanetFactory factory, StationComponent sc)
        {
            StationStore[] st = sc.storage;
            if (st == null)
                return true;
            int from = Mathf.Clamp(C.AutoSlotStart, 0, st.Length);
            if (from >= st.Length)
                return true;

            int ocean = OceanItem(factory);
            int oil = OilItem(factory);

            bool needOcean = ocean > 0 && !HasColumn(st, from, ocean);
            bool needOil = oil > 0 && !HasColumn(st, from, oil);
            if (!needOcean && !needOil)
                return true;

            int extra = GameMain.history != null ? GameMain.history.remoteStationExtraStorage : 0;
            int cap = MiningTech.AutoSlotCap(extra);
            ELogisticStorage rem = sc.isStellar ? ELogisticStorage.Supply : ELogisticStorage.None;

            bool ok = true;
            if (needOcean && !PutIntoFreeSlot(st, from, ocean, cap, rem))
                ok = false;
            if (needOil && !HasColumn(st, from, oil) && !PutIntoFreeSlot(st, from, oil, cap, rem))
                ok = false;

            if (ok)
            {
                var sb = new StringBuilder(120);
                sb.Append("钻孔迁移: 右列补配 ");
                if (needOcean) sb.Append("海洋(").Append(ocean).Append(") ");
                if (needOil) sb.Append("原油(").Append(oil).Append(") ");
                sb.Append("→ 现有库存未改动");
                Plugin.Log.LogInfo(sb.ToString());
            }
            return ok;
        }

        private static bool HasColumn(StationStore[] st, int from, int itemId)
        {
            for (int i = from; i < st.Length; i++)
                if (st[i].itemId == itemId)
                    return true;
            return false;
        }

        /// <summary>往右列找一个能安全写入的槽：先空槽，再「有物品但货量为 0」的槽。</summary>
        private static bool PutIntoFreeSlot(StationStore[] st, int from, int itemId,
                                            int cap, ELogisticStorage rem)
        {
            for (int pass = 0; pass < 2; pass++)
            {
                for (int i = from; i < st.Length; i++)
                {
                    bool usable = pass == 0 ? st[i].itemId == 0 : (st[i].itemId > 0 && st[i].count <= 0);
                    if (!usable)
                        continue;
                    st[i] = new StationStore(itemId, 0, 0, 0, 0, cap,
                                             ELogisticStorage.Supply, rem);
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 【0.9.53】海洋格慢速兜底：右列没有海洋资源格、又还有空槽，就补一格。
        ///
        /// 为什么需要它：<see cref="AutoFill"/> 和 <see cref="MigrateAutoSlots"/> 都是
        /// 「一座站只跑一次」的一次性动作（<c>_filled</c> / <c>_migrated</c>），而海洋资源
        /// 的判定依赖 <c>planet.waterItemId</c> —— 这个值会因为「后装星环」而变化
        /// （熔岩星从 -1 变成它的岩浆 6251），也会因为「右列当时被矿占满」而错过。
        /// 一次性动作一旦错过就再也不会补，玩家看到的就是「海洋抽不到」。
        ///
        /// 三条约束，都是照 <see cref="AutoFill"/> 的口径：
        ///   · 只动右列 <c>[AutoSlotStart, MaxItemKinds)</c>，左列是玩家的手配区；
        ///   · 只写 <c>itemId == 0</c> 的空槽，**绝不覆盖**已有物品 / 已有库存；
        ///   · 3 s 一轮，且已经有该物品的卡槽（含玩家自己放左列的）就什么都不做。
        /// </summary>
        private static void EnsureOceanSlot(PlanetFactory factory, StationComponent sc, long key, float dt)
        {
            int ocean = OceanItem(factory);
            if (ocean <= 0)
                return;
            StationStore[] st = sc.storage;
            if (st == null || st.Length == 0)
                return;
            if (HasColumn(st, 0, ocean))
                return;                           // 已经有了（左列玩家手放的也算）

            float acc;
            _oceanAcc.TryGetValue(key, out acc);
            acc += dt;
            if (acc < 3f)
            {
                _oceanAcc[key] = acc;
                return;
            }
            _oceanAcc[key] = 0f;

            int from = Mathf.Clamp(C.AutoSlotStart, 0, st.Length);
            int extra = GameMain.history != null ? GameMain.history.remoteStationExtraStorage : 0;
            int cap = MiningTech.AutoSlotCap(extra);
            ELogisticStorage rem = sc.isStellar ? ELogisticStorage.Supply : ELogisticStorage.None;

            for (int i = from; i < st.Length; i++)
            {
                if (st[i].itemId != 0)
                    continue;
                st[i] = new StationStore(ocean, 0, 0, 0, 0, cap, ELogisticStorage.Supply, rem);
                Plugin.Log.LogInfo("海洋格补配: 站 id=" + sc.id + " 第 " + (i + 1) + " 格 ← " +
                                   ItemNameOf(ocean) + "（本星球海洋资源；waterItemId=" +
                                   (factory.planet != null ? factory.planet.waterItemId : 0) + "）");
                // 新格子在远程配对表里还不存在，必须让物流重建一次，否则这一格永远不参与派单
                MarkSlotsChanged(sc, key, "海洋格补配（站 id=" + sc.id + "）");
                return;
            }
        }

        /// <summary>
        /// 矿脉被整体重置（星球再生矿物等 MOD 的「矿脉重构」）时，作废该行星的矿产统计缓存
        /// （<see cref="_stats"/> 有 1.5 s 节流，不主动清的话面板会短暂显示旧矿种）。
        /// 返回是否真的清掉了缓存。自动格的重排由 <see cref="SyncVeinSlots"/> 按资源签名完成。
        /// </summary>
        public static bool OnPlanetVeinsChanged(int planetId)
        {
            if (_stats == null || _statsPlanet != planetId)
                return false;
            _stats = null;
            _statsAt = -99f;
            return true;
        }

        /// <summary>
        /// 矿脉重置后的自动格对账（1 s 一轮，与 <see cref="EnsureOceanSlot"/> 解耦）。
        ///
        /// <para><b>必须做的原因</b>：同伴 MOD（星球再生矿物 / SpaceTimeResonanceCore）的矿脉重构
        /// 会把整颗星的矿种换掉，而本站右列自动格里还留着旧矿种：</para>
        ///   · 旧矿种的格子（货量为 0 的）永远等不到产出，新矿种又没有卡槽 ——
        ///     <c>StationMiner.MineMixed</c> 只采「站里真有卡槽」的矿，于是新矿全部采不出来；
        ///   · <see cref="AutoFill"/> 是一次性的（<c>_filled</c> 成功后就再也不跑），
        ///     所以矿种换了它不会自己重配。
        ///
        /// <para><b>做法</b>：按本星球当前资源集合（<see cref="PlanetVeins"/>）算一个无序签名，
        /// 签名变了就：</para>
        /// <list type="number">
        ///   <item>把「本星已没有这种资源、货量 0、无订单、玩家没改过供需」的右列格清空；</item>
        ///   <item>旧矿还有库存的格子不动（不能吞玩家的货），若因此没空格，就把右列临时加长
        ///         （<see cref="StationSlots.EnsureCapacity"/>，硬上限 40 格）给新矿种让位；</item>
        ///   <item>调 <see cref="AutoFill"/> 把新矿种补进空格；没配齐就交回 0.5 s 重试那条路。</item>
        /// </list>
        /// <para>天然气体的自动格（<c>planet.gasItems</c>）不算失效，不会被清。</para>
        /// </summary>
        private static void SyncVeinSlots(PlanetFactory factory, StationComponent sc, long key, float dt)
        {
            float acc;
            _resAcc.TryGetValue(key, out acc);
            acc += dt;
            if (acc < 1f)
            {
                _resAcc[key] = acc;
                return;
            }
            _resAcc[key] = 0f;

            List<int> items = PlanetVeins(factory);
            if (items == null)
                return;

            int sig = ItemSetSignature(items);
            int prev;
            bool have = _resSig.TryGetValue(key, out prev);
            bool changed = !have || prev != sig;

            int cleared = ClearStaleAutoSlots(factory, sc, items);
            if (cleared > 0)
            {
                Plugin.Log.LogInfo("矿脉变化: 站 id=" + sc.id + " 清理 " + cleared +
                                   " 个已失效的自动格（本星球已没有这些资源，货量为 0）");
                MarkSlotsChanged(sc, key, "矿脉变化清理失效自动格（站 id=" + sc.id + "）");
            }

            if (!changed && cleared <= 0)
                return;

            _resSig[key] = sig;

            int grown = 0;
            if (changed && have)
            {
                // 旧矿种还压着库存的格子不能动 —— 给右列加长，让新矿种有格可放。
                int stuck = CountStuckAutoSlots(factory, sc, items);
                if (stuck > 0 && sc.storage != null)
                {
                    int before = sc.storage.Length;
                    if (StationSlots.EnsureCapacity(sc, before + stuck))
                    {
                        grown = sc.storage.Length - before;
                        MarkSlotsChanged(sc, key, "矿脉变化右列加长（站 id=" + sc.id + "，" +
                                                  before + "→" + sc.storage.Length + " 格）");
                    }
                }
            }

            // AutoFill 只往空格补当前资源、按需加长右列、跳过已有格；配完返回 true。
            bool ok = AutoFill(factory, sc, key);
            if (ok)
                _filled[key] = true;
            else
                _filled[key] = false;       // 没配齐：交回 Tick 的 0.5 s 重试路径（等空槽/等库存发完）

            if (changed && have)
            {
                int used = 0;
                if (sc.storage != null)
                    for (int i = Mathf.Clamp(C.AutoSlotStart, 0, sc.storage.Length); i < sc.storage.Length; i++)
                        if (sc.storage[i].itemId > 0) used++;
                Plugin.Log.LogInfo("矿脉变化: 站 id=" + sc.id + " 本星球资源 " + items.Count +
                                   " 种 → 自动格重排（现存 " + used + " 格" +
                                   (cleared > 0 ? "，清失效 " + cleared : "") +
                                   (grown > 0 ? "，右列加长 " + grown : "") +
                                   (ok ? "" : "，尚未配齐，继续重试") + "）");
            }
        }

        /// <summary>本星球当前资源 / 有效大气里有没有这个物品（决定右列自动格是否保留）。</summary>
        private static bool IsPlanetResource(PlanetData pd, List<int> items, int itemId)
        {
            if (itemId <= 0)
                return false;
            if (items != null)
                for (int i = 0; i < items.Count; i++)
                    if (items[i] == itemId)
                        return true;
            if (pd != null && pd.gasItems != null)
            {
                int len = pd.gasSpeeds != null ? Mathf.Min(pd.gasItems.Length, pd.gasSpeeds.Length)
                                               : pd.gasItems.Length;
                for (int i = 0; i < len; i++)
                    if (pd.gasItems[i] == itemId && (pd.gasSpeeds == null || pd.gasSpeeds[i] > 0f))
                        return true;
            }
            return false;
        }

        /// <summary>
        /// 这是不是一个「本星已无此资源」的自动格：供给格、玩家没设保留策略、物品既不在当前
        /// 矿脉/海洋/原油里也不是大气气体。玩家手动改成需求/仓储的格子一律不碰。
        /// </summary>
        private static bool IsStaleAutoSlot(PlanetData pd, List<int> items, StationStore s)
        {
            if (s.itemId <= 0 || s.keepMode > 0)
                return false;
            if (s.localLogic != ELogisticStorage.Supply && s.remoteLogic != ELogisticStorage.Supply)
                return false;
            return !IsPlanetResource(pd, items, s.itemId);
        }

        /// <summary>清空右列里「已失效且彻底空掉」的自动格（货量/在制/订单全为 0），返回清了几格。</summary>
        private static int ClearStaleAutoSlots(PlanetFactory factory, StationComponent sc, List<int> items)
        {
            StationStore[] st = sc != null ? sc.storage : null;
            if (st == null || st.Length <= C.AutoSlotStart)
                return 0;
            PlanetData pd = factory != null ? factory.planet : null;
            int from = Mathf.Clamp(C.AutoSlotStart, 0, st.Length);
            int cleared = 0;
            for (int i = from; i < st.Length; i++)
            {
                StationStore s = st[i];
                if (!IsStaleAutoSlot(pd, items, s))
                    continue;
                if (s.count > 0 || s.inc > 0 || s.localOrder > 0 || s.remoteOrder > 0)
                    continue;                       // 还有货 / 在制 / 在途：不动，等它走完
                st[i] = new StationStore(0, 0, 0, 0, 0, s.max,
                                         ELogisticStorage.None, ELogisticStorage.None);
                cleared++;
            }
            return cleared;
        }

        /// <summary>右列里「已失效但还压着库存/订单」的格数（给它们腾位置用）。</summary>
        private static int CountStuckAutoSlots(PlanetFactory factory, StationComponent sc, List<int> items)
        {
            StationStore[] st = sc != null ? sc.storage : null;
            if (st == null || st.Length <= C.AutoSlotStart)
                return 0;
            PlanetData pd = factory != null ? factory.planet : null;
            int from = Mathf.Clamp(C.AutoSlotStart, 0, st.Length);
            int n = 0;
            for (int i = from; i < st.Length; i++)
            {
                StationStore s = st[i];
                if (!IsStaleAutoSlot(pd, items, s))
                    continue;
                if (s.count > 0 || s.inc > 0 || s.localOrder > 0 || s.remoteOrder > 0)
                    n++;
            }
            return n;
        }

        /// <summary>资源集合的无序签名（顺序会随储量排序变，不能参与哈希）。</summary>
        private static int ItemSetSignature(List<int> items)
        {
            if (items == null || items.Count == 0)
                return 0;
            var sorted = new List<int>(items);
            sorted.Sort();
            unchecked
            {
                int h = 17;
                for (int i = 0; i < sorted.Count; i++)
                    h = h * 31 + sorted[i];
                return h;
            }
        }

        /// <summary>物品名（拿不到 proto 就退回 #id）。</summary>
        private static string ItemNameOf(int itemId)
        {
            try
            {
                ItemProto p = LDB.items.Select(itemId);
                return p != null ? p.name : ("#" + itemId);
            }
            catch
            {
                return "#" + itemId;
            }
        }

        /// <summary>
        /// 本星球「底座能取到的物资源」的物品 id 列表 —— <see cref="AutoFill"/> 用它决定自动格填什么。
        ///
        /// 顺序是有讲究的（右列只有 10 格，挤不下时会被截断）：
        ///   ① 海洋资源（水 / 硫酸）—— 无限，而且没有它很多产线直接停摆；
        ///   ② 原油 —— 星际物流的硬通货，且只在少数星球有油渗；
        ///   ③ 其余矿脉，按总储量降序。
        /// 之前只按储量排序，水星球上「水」压根不在列表里、原油常常被挤到第 11 位之后，
        /// 于是面板上一格都不显示 —— 这就是用户说的「水和原油都是物资资源，需要采集」。
        /// </summary>
        public static List<int> PlanetVeins(PlanetFactory factory)
        {
            var result = new List<int>(Mathf.Max(1, C.AutoSlotStart));

            int ocean = OceanItem(factory);
            if (ocean > 0)
                result.Add(ocean);

            VeinStats s = PlanetVeinStats(factory);
            if (s == null)
                return result;

            // 原油优先：它也是一种矿脉（EVeinType.Oil），储量大但不该排在最后
            int oil = OilItem(factory);
            if (oil > 0 && !result.Contains(oil))
                result.Add(oil);

            if (s.Items != null)
                for (int i = 0; i < s.Items.Count; i++)
                    if (!result.Contains(s.Items[i]))
                        result.Add(s.Items[i]);
            return result;
        }

        /// <summary>
        /// 本星球**原油**的物品 id（有油渗返回原版原油 id，否则 0）。
        /// 油渗在 <c>veinPool</c> 里是 <c>EVeinType.Oil</c> 的矿脉，产物就是原油
        /// （PlanetAlgorithm 里 <c>vein.productId = veinProducts[...]</c>）。
        /// </summary>
        public static int OilItem(PlanetFactory factory)
        {
            if (factory == null || factory.veinPool == null)
                return 0;
            VeinData[] pool = factory.veinPool;
            for (int i = 1; i < pool.Length; i++)
            {
                VeinData v = pool[i];
                if (v.id == i && v.type == EVeinType.Oil && v.productId > 0)
                    return v.productId;
            }
            return 0;
        }

        /// <summary>
        /// 调用原版采样（<c>PowerSystem.CalculateGeothermalStrength</c>，与地热发电机同一条公式）。
        ///
        /// 0.9.5 去掉了「水星球固定 0.60」的兜底：那条兜底会让面板读数与真正的发电机组
        /// （NewGeneratorComponent 内部也是调这个函数）对不上 —— 同一个站，面板显示 0.60、
        /// 电网里按 3.00 发电。现在两边同源，显示多少就发多少。
        /// 原版这条函数对「有水 + baseRuinId=0」会走遗迹分支返回 3.0，等于水星球地热极好，
        /// 这与游戏里地热发电机在水星球上的行为一致，照收。
        /// </summary>
        private static float Sample(PlanetFactory factory, Vector3 pos, Quaternion rot)
        {
            float s = 1f;
            try
            {
                // 【0.9.58】熔岩星球（waterItemId == -1，原版 UIPlanetDetail 里显示「熔岩」的
                // 就是这一种）：原版 CalculateGeothermalStrength 只有它走「按地形高度采样」的
                // 分支 —— 因为条件写的是 waterItemId == -1；其它星球（水 / 冰 / 沙漠，乃至
                // 冰川 -2）waterItemId != -1 都会直接落到 else 分支返回 3.0。
                // 结果熔岩星只有贴着岩浆海的低地才量得到高热度，高地读数只有 0.5 左右，
                // 达不到 GeoSelfPowerMin（1.05）→ 不接电网就不发电、钻孔也不转。
                // 玩家要求熔岩星不必建在岩浆上：整颗星本来就是熔岩热源，直接按满强度 3.0 算，
                // 与其它星球的待遇一致（面板 / 发电 / 采矿加成全部走同一个返回值）。
                PlanetData pd = factory != null ? factory.planet : null;
                if (pd != null && pd.waterItemId == -1)
                    return C.GeoMaxStrength;
                if (factory.powerSystem != null)
                    s = factory.powerSystem.CalculateGeothermalStrength(pos, rot, 0);
            }
            catch
            {
                s = 1f;
            }
            return Mathf.Clamp(s, C.GeoMinStrength, C.GeoMaxStrength);
        }

        // ==================== 星球矿产统计 ====================

        /// <summary>
        /// 本星球矿脉的一张快照。面板右列要逐矿展示「储量 / 处数 / 站内库存」，
        /// 状态行要「种类数 / 总储量」，都从这里取，避免每次刷新重算字典。
        /// </summary>
        internal sealed class VeinStats
        {
            /// <summary>物品 id 列表：第 0 位是海洋资源（有的话），其后按剩余总储量降序。</summary>
            public readonly List<int> Items = new List<int>(16);
            public readonly Dictionary<int, long> Amount = new Dictionary<int, long>(16);
            public readonly Dictionary<long, int> Areas = new Dictionary<long, int>(16);
            /// <summary>海洋资源（水 / 硫酸）的物品 id，0 = 本星球没有海洋。</summary>
            public int OceanItem;
            /// <summary>矿脉总储量（不含海洋 —— 海洋是无限的，加进去会让总量失真）。</summary>
            public long Total;
            public bool HasOre { get { return Items.Count > 0; } }

            /// <summary>这种资源是不是「取之不尽」（海洋）。面板显示「∞」而不是具体储量。</summary>
            public bool IsInfinite(int itemId)
            {
                return OceanItem > 0 && itemId == OceanItem;
            }
        }

        private static VeinStats _stats;
        private static int _statsPlanet = -1;
        private static float _statsAt = -99f;

        /// <summary>
        /// 统计本星球可采资源（按星球 + 1.5 s 缓存）。
        ///
        /// 三个数据源：
        ///   ① <c>veinGroups</c> —— 探矿系统维护的矿脉群表，含量最准，还带「处数」；
        ///   ② <c>veinPool</c>  —— 单条矿脉。气体/液体巨星、以及部分星球的群表为空，
        ///      只读群表会得出「本星球没有矿」的错误结论；另外群表漏掉的矿（例如油渗）
        ///      也要靠它补进来 —— 所以现在是「群表 + 逐条补齐」，不是二选一；
        ///   ③ <c>planet.waterItemId</c> —— 海洋资源（水 / 硫酸），原版抽水站的口径。
        /// </summary>
        public static VeinStats PlanetVeinStats(PlanetFactory factory)
        {
            if (factory == null)
                return null;

            int pid = factory.planet != null ? factory.planet.id : 0;
            float now = Time.realtimeSinceStartup;
            if (_stats != null && _statsPlanet == pid && now - _statsAt < 1.5f)
                return _stats;

            var s = new VeinStats();
            try
            {
                VeinGroup[] groups = factory.veinGroups;
                if (groups != null)
                {
                    for (int i = 0; i < groups.Length; i++)
                    {
                        VeinGroup g = groups[i];
                        if (g.isEmpty || g.amount <= 0)
                            continue;
                        int item = 0;
                        VeinProto vp = LDB.veins.Select((int)g.type);
                        if (vp != null)
                            item = vp.MiningItem;
                        if (item <= 0)
                            continue;

                        long a;
                        s.Amount.TryGetValue(item, out a);
                        s.Amount[item] = a + g.amount;
                        int c;
                        s.Areas.TryGetValue(item, out c);
                        s.Areas[item] = c + g.count;
                    }
                }

                // 群表漏掉的矿（或群表为空）用逐条矿脉补齐：只补「还没统计过的物品」，
                // 不会把已经统计过的矿重复累加。
                if (factory.veinPool != null)
                {
                    VeinData[] pool = factory.veinPool;
                    for (int i = 1; i < pool.Length; i++)
                    {
                        VeinData v = pool[i];
                        if (v.id != i || v.productId <= 0)
                            continue;
                        if (s.Amount.ContainsKey(v.productId))
                            continue;
                        s.Amount[v.productId] = Mathf.Max(1, v.amount);
                        s.Areas[v.productId] = 1;
                    }
                }

                s.Items.AddRange(s.Amount.Keys);
                s.Items.Sort((x, y) => s.Amount[y].CompareTo(s.Amount[x]));
                for (int i = 0; i < s.Items.Count; i++)
                    s.Total += s.Amount[s.Items[i]];

                // 海洋资源插到最前：它是无限的、也是水星球唯一能「就地取」的物资
                s.OceanItem = OceanItem(factory);
                if (s.OceanItem > 0)
                {
                    s.Items.Remove(s.OceanItem);
                    s.Items.Insert(0, s.OceanItem);
                    s.Amount[s.OceanItem] = -1L;      // -1 = 无限（面板据此显示 ∞）
                    if (!s.Areas.ContainsKey(s.OceanItem))
                        s.Areas[s.OceanItem] = 1;
                }
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("统计星球矿产失败: " + e.Message);
            }

            _stats = s;
            _statsPlanet = pid;
            _statsAt = now;
            return s;
        }

        /// <summary>站内该物品的总库存（左右两列一起算 —— 都是「这个站存了多少这种矿」）。</summary>
        public static long StationStock(StationComponent sc, int itemId)
        {
            if (sc == null || sc.storage == null || itemId <= 0)
                return 0L;
            long sum = 0L;
            StationStore[] st = sc.storage;
            for (int i = 0; i < st.Length; i++)
                if (st[i].itemId == itemId)
                    sum += st[i].count;
            return sum;
        }

        // ==================== 面板文案 ====================

        /// <summary>万 / 亿 缩写。</summary>
        internal static string Short(long v)
        {
            if (v >= 100000000L)
                return (v / 100000000.0).ToString("0.##") + "亿";
            if (v >= 10000L)
                return (v / 10000.0).ToString("0.#") + "万";
            return v.ToString();
        }
    }
}
