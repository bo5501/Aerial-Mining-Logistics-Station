using System.Collections.Generic;
using UnityEngine;

namespace LogisticsHub
{
    /// <summary>
    /// 空中采矿：站体底部 12 个吸气钟从星球地脉取矿，直接进站点仓储。
    ///
    /// 取矿范围是整个星球（见 GetVeins 的注释），优先吸半径 40 m 内的矿脉，
    /// 半径外则按距离取最近的 —— 「打洞取星球物资」不该因为站址偏远就完全不出货。
    ///
    /// 为什么不走原版 MinerComponent：
    ///   1) 原版矿机把产物存在 MinerComponent.productCount 里，要靠传送带/分拣器取走；
    ///      本站没有输出带，产物必须直接进 StationComponent.storage。
    ///   2) 复用「轨道采集器」那种 isVeinCollector 写法会把 StationComponent 的
    ///      slots（12 个传送带接口）整段跳过（见 StationComponent 内 !isVeinCollector 分支），
    ///      等于用吸矿换掉辊道口，不可接受。
    ///   所以这里自己维护一份「脚下矿脉表」，按周期扣矿脉储量并写入站点仓储，
    ///   扣减方式与 MinerComponent 保持一致（veinPool.amount / veinGroups.amount / veinAnimPool.time）。
    ///
    /// 存档安全性：本组件不新增任何存档字段，只改游戏本来就存档的 veinPool 与 station.storage，
    /// 所以反复进出存档不会出现悬空引用。
    /// </summary>
    internal static class StationMiner
    {
        private static readonly Dictionary<long, List<int>> _veins = new Dictionary<long, List<int>>();
        /// <summary>每个站自己的结算计时器。用全局计时器会导致多站并存时只有循环里第一个站能吸到矿。</summary>
        private static readonly Dictionary<long, float> _acc = new Dictionary<long, float>();
        private static bool _failed;
        /// <summary>0.9.27：采矿基准（原版矿机 → 本站 12 条）只打一次日志。</summary>
        private static bool _baseLogged;
        /// <summary>0.9.28：扫描到的原版采矿机（minerPeriod 最小的一台），null = 还没扫到。</summary>
        private static ItemProto _minerProto;
        /// <summary>
        /// 矿脉消耗的小数累积：矿物利用每级 -6% 消耗，倍率是小数（0.94 / 0.88 / …），
        /// 而 VeinData.amount 是整数，只能攒够 1 再扣 —— 这样长期平均正好等于倍率。
        /// </summary>
        private static readonly Dictionary<long, float> _costAcc = new Dictionary<long, float>();
        /// <summary>【0.9.49】每帧的供电比例（0~1）。电量不够时按比例降速，不做「一刀切停机」。</summary>
        private static readonly Dictionary<long, float> _supply = new Dictionary<long, float>();
        /// <summary>采矿耗电的焦耳余数：一帧只有几十万 J 的小数部分，不累加会被截断。</summary>
        private static readonly Dictionary<long, double> _powerAcc = new Dictionary<long, double>();
        /// <summary>「供电不足」日志节流（每站 15 s 一条）。</summary>
        private static readonly Dictionary<long, float> _limLog = new Dictionary<long, float>();
        /// <summary>上一周期一个都没取到（仓储满 / 矿挖空）：按原版待机处理，不扣采矿电。</summary>
        private static readonly Dictionary<long, bool> _idle = new Dictionary<long, bool>();

        /// <summary>每帧调用；内部按 C.MinePeriod 逐站节流。</summary>
        public static void Tick(PlanetFactory factory, StationComponent sc, Vector3 pos, float dt)
        {
            if (_failed || !C.EnableSurfaceMining)
                return;
            try
            {
                // 【0.9.48】键里带 planet.id，多行星同时跑不再互相清空 / 踩键。
                long key = StationKey.Of(factory, sc.entityId);

                // 没电就不钻孔。供电来自电网，或来自底座钻到的地热（StationDrill.Working）。
                // 【0.9.49】这一条挪到周期节流**之前**：采矿耗电要每帧扣，不能只在结算那一帧扣
                // （否则电池会像阶梯一样一秒掉一大格，货船起飞的扣电也挤在同一帧）。
                if (!StationDrill.Working(factory, sc))
                {
                    _supply[key] = 0f;
                    _acc[key] = 0f;
                    return;
                }

                // 采矿耗电：台数 × 26.46 MW，从站点能量池扣；不够就按比例降速。
                DrawPower(sc, key, dt);

                float acc;
                _acc.TryGetValue(key, out acc);
                acc += dt;
                if (acc < C.MinePeriod)
                {
                    _acc[key] = acc;
                    return;
                }
                _acc[key] = 0f;                     // 无论是否采到都要清零，否则矿挖空后每帧都空转

                List<int> list = GetVeins(factory, key, pos);
                // 注意：list 可能是空的（纯海洋星球没有矿脉），但海洋资源照样要采，
                // 所以这里不能提前 return，交给 MineMixed 自己判断。

                // 【0.9.49】产出 = 台数 × 一台机的速率 × 地热场地系数 × 供电比例。
                // 台数 = C.MineMachineBase + 矿物利用等级 × C.MineMachinePerTechLevel
                // （每级 +1 台，1 台 = 原版 300% 大矿机覆盖 12 条矿脉 = 36 个/s）。
                // 面板「每 1 s 取 N 个」显示的仍是最终 cap，所以改台数后数字会跟着变。
                MiningTech.Refresh(Time.unscaledTime);
                float perVein = VanillaVeinPerSecond();
                int machines = MachineCount();
                int cap = CycleCap(sc.entityId, StationKey.Planet(key));

                if (!_baseLogged)
                {
                    _baseLogged = true;
                    Plugin.Log.LogInfo("采矿基准（钉死）: 每矿脉 " + perVein.ToString("0.###") +
                                       " 个/s × " + C.MineBaseVeins + " 条 × " +
                                       C.MineMachineSpeed.ToString("0") + "（原版滑条上限）= 1 台 " +
                                       (perVein * C.MineBaseVeins * C.MineMachineSpeed).ToString("0.#") +
                                       " 个/s；本站 " + machines + " 台（基准 " + C.MineMachineBase +
                                       " + 矿物利用每级 " + C.MineMachinePerTechLevel + "）= " +
                                       (perVein * C.MineBaseVeins * C.MineMachineSpeed * machines)
                                       .ToString("0.#") + " 个/s。不随 mod 变化。");

                    // 对照：游戏里当前最快的固体矿机（装创世之书会变成 2 个/s·矿脉）。
                    ItemProto mp = VanillaMinerProto();
                    int period = VanillaMinerPeriod();
                    if (mp != null && period > 0)
                    {
                        float ldb = 600000f / period;
                        Plugin.Log.LogInfo("游戏内最快固体矿机: " + mp.name + "（itemId " + mp.ID +
                                           "，minerPeriod=" + period + "）→ 每矿脉 " +
                                           ldb.ToString("0.###") + " 个/s" +
                                           (Mathf.Abs(ldb - perVein) > 0.01f
                                               ? "（与本站基准不同，本站按设计值不跟随）"
                                               : "（与本站基准一致）"));
                    }
                    else
                    {
                        Plugin.Log.LogInfo("游戏内最快固体矿机: 暂时扫不到（prefabDesc 未就绪或本存档没有固体矿机），" +
                                           "本站仍按设计值 1 个/s·矿脉 产出。");
                    }

                    Plugin.Log.LogInfo("采矿耗电: " + machines + " 台 × " +
                                       Plugin.MinePowerMw.ToString("0.##") + " MW × 地热场地 " +
                                       MineGeoFactor(sc.entityId, StationKey.Planet(key)).ToString("0.00") + " = " +
                                       MiningPowerMw(sc.entityId, StationKey.Planet(key)).ToString("0.#") +
                                       " MW（从站内电池扣，电网/地热/核电往同一个池子灌）");
                }

                int got = MineMixed(factory, sc, list, cap);
                _idle[key] = got == 0;
            }
            catch (System.Exception e)
            {
                _failed = true;
                Plugin.Log.LogError("空中采矿失败（已停用本功能）: " + e);
            }
        }

        /// <summary>
        /// 【0.9.28】扫表找**游戏里**效率最高的固体矿机（只用于日志对照与兜底，不再参与产量计算）。
        ///
        /// 0.9.27 把 id 写死成 2302，实测那是**电弧熔炉**（`minerPeriod = 0`），
        /// 于是基准退化成写死的 1 个/秒。0.9.28 起改为扫表取 `minerPeriod` 最小的那台。
        /// 【0.9.45b】加了 <see cref="EMinerType.Vein"/> 过滤，并且**这个值已不再驱动产量** ——
        /// 产量改用钉死的 <see cref="C.MineBaseVeinPerSec"/>，因为创世之书的「大抽水机」
        /// （ModelID 808，minerPeriod 30000）会把这个扫描结果带偏 20 倍。
        /// prefabDesc 未加载时返回 null，下次调用会重扫（不缓存失败结果）。
        /// </summary>
        internal static ItemProto VanillaMinerProto()
        {
            if (_minerProto != null)
                return _minerProto;
            try
            {
                ItemProto[] arr = LDB.items.dataArray;
                if (arr != null)
                {
                    for (int i = 0; i < arr.Length; i++)
                    {
                        ItemProto p = arr[i];
                        if (p == null || p.prefabDesc == null)
                            continue;
                        int period = p.prefabDesc.minerPeriod;
                        if (period <= 0)
                            continue;                       // 不是矿机（熔炉、制造台…）
                        // 【0.9.45b】只认固体矿机（EMinerType.Vein）。
                        // 抽水机 = Water、原油萃取站 = Oil，都不是「大矿机」那一档；
                        // 创世之书把它的「大抽水机」（ModelID 808）minerPeriod 覆盖成 30000
                        // （20 个/s·矿脉，是大矿机的 20 倍），不过滤就会把它当成基准。
                        if (p.prefabDesc.minerType != EMinerType.Vein)
                            continue;
                        if (_minerProto == null || period < _minerProto.prefabDesc.minerPeriod)
                            _minerProto = p;
                    }
                }
            }
            catch { }
            if (_minerProto == null)
            {
                // 兜底也要求 minerPeriod > 0：prefabDesc 还没加载时不要把这个「空壳」
                // 缓存下来，否则后面永远不会重扫（`_minerProto != null` 直接 return）。
                try
                {
                    ItemProto fb = LDB.items.Select(C.AdvMinerItemId);
                    if (fb != null && fb.prefabDesc != null && fb.prefabDesc.minerPeriod > 0 &&
                        fb.prefabDesc.minerType == EMinerType.Vein)
                        _minerProto = fb;
                }
                catch { }
            }
            return _minerProto;
        }

        /// <summary>
        /// 【0.9.45b】每矿脉每秒的产出 —— 钉死成 <see cref="C.MineBaseVeinPerSec"/> = 1 个/s。
        ///
        /// 原版 prefab 的 `periodf` 在 PrefabDesc 里被写成 `minerPeriod = periodf × 600000`，
        /// 原版 UI 的「每分每矿脉」= <c>60 × 600000 / minerPeriod × miningSpeedScale</c>，
        /// 大矿机 minerPeriod = 600000 → 60 个/min·矿脉 = 1 个/s。
        ///
        /// 之前这里读 LDB 的实际值（找 minerPeriod 最小的矿机），装了创世之书就会被它的
        /// 「大抽水机」（ModelID 808，minerPeriod 30000）劫持成 20 个/s·矿脉。
        /// 玩家选的是「钉死设计值」：不管装什么 mod，Lv0 三台永远是 6 480 个/min。
        /// 游戏内的真实值只用于日志对照，见 <see cref="VanillaMinerPeriod"/>。
        /// </summary>
        internal static float VanillaVeinPerSecond()
        {
            return C.MineBaseVeinPerSec;
        }

        /// <summary>
        /// 当前周期实际取矿上限。**面板与产出共用这一个函数**，免得两处各算一遍
        /// （0.9.26 之前面板自己拿 C.MinePerCycle 算，基准一换就会显示与实际不符）。
        ///
        /// 【0.9.49】口径 = 台数 × 一台机（12 条矿脉 × 原版 300%）× 地热场地系数 × 供电比例。
        /// </summary>
        internal static int CycleCap(int entityId, int planetId = -1)
        {
            float perMachine = VanillaVeinPerSecond() * C.MineBaseVeins * C.MineMachineSpeed;
            float cap = MachineCount() * perMachine * MineGeoFactor(entityId, planetId) * C.MinePeriod *
                        SupplyRatio(entityId, planetId);
            return Mathf.Clamp(Mathf.RoundToInt(cap), 0, C.MineCapMax);
        }

        /// <summary>
        /// 【0.9.49】当前台数 = <see cref="C.MineMachineBase"/> + 矿物利用等级 ×
        /// <see cref="C.MineMachinePerTechLevel"/>。
        ///
        /// 1 台的定义跟着原版走：大型采矿机滑条上限 300% × 覆盖 12 条矿脉 = 36 个/s。
        /// 升一级科技就多一台（玩家要的「升一级 = 多一台拉满的矿机」），
        /// 不再用原版 miningSpeedScale 那种 +10% 的线性倍率 —— 因为本站的基数
        /// 已经是 3 台，+10% 一级只等于 0.3 台，玩家看不出变化。
        /// </summary>
        internal static int MachineCount()
        {
            long n = (long)C.MineMachineBase + (long)C.MineMachinePerTechLevel * MiningTech.Level;
            if (n < 1) n = 1;
            if (n > 100000) n = 100000;             // 防溢出（真有这种等级时 cap 也早被 MineCapMax 截住）
            return (int)n;
        }

        /// <summary>相对 Lv0 基准的速度倍率（面板「速度×N」用）。</summary>
        internal static float MachineSpeedFactor()
        {
            return C.MineMachineBase > 0 ? (float)MachineCount() / C.MineMachineBase : 1f;
        }

        /// <summary>
        /// 地热场地系数（0.33~1.0）：满强度 3.0 = 1.0（就是「3 台拉满机」的基准），
        /// 强度 1.0 及以下 = 1/3 → 只剩 1 台机的速度。
        ///
        /// 为什么除一下：<see cref="C.MineMachineBase"/> 那 3 台的定义本来就按「满强度地热」
        /// 定（玩家在满强度热点的实测值），再乘一次 3 会变成 9 台。
        /// </summary>
        internal static float MineGeoFactor(int entityId, int planetId = -1)
        {
            float f = StationDrill.MineBoost(entityId, planetId) / C.GeoMineBoostMax;
            if (f < 0.01f) return 0.01f;
            return f > 1f ? 1f : f;
        }

        /// <summary>满强度地热下的采矿功率（MW）—— 文档、日志、面板基准用。</summary>
        internal static float MachinePowerMwMax()
        {
            return MachineCount() * Plugin.MinePowerMw;
        }

        /// <summary>当前台数下的采矿功率（MW），从站内电池扣。</summary>
        internal static float MiningPowerMw(int entityId, int planetId = -1)
        {
            return MachinePowerMwMax() * MineGeoFactor(entityId, planetId);
        }

        /// <summary>上一帧的供电比例（0~1，1 = 电量充足按满速产出）。面板用来标「限流」。</summary>
        internal static float SupplyRatio(int entityId, int planetId = -1)
        {
            return Find(_supply, entityId, planetId, 1f);
        }

        /// <summary>上一周期是否待机（仓储满 / 矿挖空）：此时不扣采矿电，面板标「待机」。</summary>
        internal static bool IsIdle(int entityId, int planetId = -1)
        {
            return Find(_idle, entityId, planetId, false);
        }

        /// <summary>【0.9.48】按实体号在「任意行星 / 指定行星」里查一条缓存。</summary>
        private static T Find<T>(Dictionary<long, T> d, int entityId, int planetId, T dflt)
        {
            foreach (KeyValuePair<long, T> kv in d)
            {
                if (StationKey.Entity(kv.Key) != entityId)
                    continue;
                if (planetId >= 0 && StationKey.Planet(kv.Key) != planetId)
                    continue;
                return kv.Value;
            }
            return dflt;
        }

        /// <summary>
        /// 【0.9.49】每帧扣采矿电费：<c>台数 × 26.46 MW × dt</c>，写 <c>StationComponent.energy</c>
        /// —— 和货船起飞、电网充电、地热/核电补电是同一个池子，所以「补电」与「耗电」
        /// 在同一本账上，面板的电池读数就是真实余额。
        ///
        /// 不够电时**不硬停**，而是按 <c>可用电量 / 本帧需要</c> 的比例降速：
        /// 电网供 120 MW、采矿要 200 MW 时，仍然按 60% 出矿，而不是 0 或满速跳变。
        /// 比例写进 <c>_supply</c>，<see cref="CycleCap"/> 与面板共用。
        /// </summary>
        private static void DrawPower(StationComponent sc, long key, float dt)
        {
            // 上一周期一个都没取到（仓储满 / 矿脉挖空）：原版此时也退回待机功率，
            // 这里干脆不扣 —— 否则站里塞满了还一直吃 79 MW，玩家只会觉得「漏电」。
            // 但「没电导致限流」不能算待机，否则会来回抖：供电比例接近 0 时照常扣。
            bool idle;
            float sup;
            _supply.TryGetValue(key, out sup);
            if (_idle.TryGetValue(key, out idle) && idle && sup > 0.01f)
            {
                _supply[key] = 1f;
                return;
            }

            double need = (double)MiningPowerMw(sc.entityId, StationKey.Planet(key)) * 1e6 * dt;
            if (need <= 0.0)
            {
                _supply[key] = 1f;
                return;
            }

            double acc;
            _powerAcc.TryGetValue(key, out acc);
            acc += need;
            if (acc < 1.0)
            {
                _powerAcc[key] = acc;               // 不足 1 J 先攒着，别被 long 截断
                _supply[key] = 1f;
                return;
            }

            long take = (long)acc;
            acc -= take;
            _powerAcc[key] = acc;

            long have = sc.energy;
            float ratio;
            if (have >= take)
            {
                sc.energy = have - take;
                ratio = 1f;
            }
            else
            {
                sc.energy = 0;
                ratio = take > 0 ? (float)((double)have / take) : 0f;
            }
            _supply[key] = ratio;

            if (ratio < 0.98f)
                LogLimited(sc, key, ratio);
        }

        private static void LogLimited(StationComponent sc, long key, float ratio)
        {
            float now = Time.unscaledTime;
            float last;
            if (_limLog.TryGetValue(key, out last) && now - last < 15f)
                return;
            _limLog[key] = now;

            Plugin.Log.LogWarning("采矿供电不足: 站 id=" + sc.id +
                                  " 需要 " + MiningPowerMw(sc.entityId, StationKey.Planet(key)).ToString("0.#") + " MW（" +
                                  MachineCount() + " 台），电池只剩 " +
                                  (sc.energy / 1e6).ToString("0.#") + " MJ → 按 " +
                                  (ratio * 100f).ToString("0") + "% 限速出矿；" +
                                  "接通电网（上限 120 MW）、补氘棒或给地热热点才能跑满");
        }

        /// <summary>原版采矿机的 prefabDesc.minerPeriod；读不到返回 0。</summary>
        internal static int VanillaMinerPeriod()
        {
            try
            {
                ItemProto p = VanillaMinerProto();
                if (p != null && p.prefabDesc != null)
                    return p.prefabDesc.minerPeriod;
            }
            catch { }
            return 0;
        }

        /// <summary>
        /// 一个周期内按「资源种类」摊派额度：每种取一次，取 <c>ceil(cap / 种数)</c> 个。
        ///
        /// 0.6.0 之前是从列表头部连续取 cap 个 —— 而列表头的矿脉通常同属一个矿脉群，
        /// 于是每周期只挖同一种矿，面板里另外 9 格永远是 0，看起来像「没在采矿」。
        ///
        /// 0.9.5 起「海洋（水 / 硫酸）」也算一种：它不是矿脉（原版是 EMinerType.Water，
        /// 产物取 planet.waterItemId），所以单独走一条不扣储量的分支。
        /// 只有站里真的有一个海洋卡槽时才产水，免得凭空生成玩家没配的物资。
        /// </summary>
        /// <summary>返回本周期实际入库的个数（0 = 满仓/无矿 → 下一帧按待机处理，不扣采矿电）。</summary>
        private static int MineMixed(PlanetFactory factory, StationComponent sc,
                                     List<int> list, int cap)
        {
            VeinData[] pool = factory.veinPool;
            var seen = new HashSet<int>();
            int kinds = 0;
            if (list != null)
            {
                for (int k = 0; k < list.Count && kinds < 10; k++)
                {
                    int vi = list[k];
                    if (vi <= 0 || vi >= pool.Length)
                        continue;
                    VeinData v = pool[vi];
                    if (v.id != vi || v.productId <= 0)
                        continue;
                    if (v.amount <= 0 && !Infinite)
                        continue;
                    if (seen.Add(v.productId))
                        kinds++;
                }
                seen.Clear();
            }

            int ocean = StationDrill.OceanItem(factory);
            bool hasOcean = ocean > 0 && HasSlot(sc, ocean);
            int totalKinds = kinds + (hasOcean ? 1 : 0);
            if (totalKinds == 0)
                return 0;

            int perKind = Mathf.Max(1, Mathf.CeilToInt((float)cap / totalKinds));
            int taken = 0;

            if (list != null)
            {
                for (int k = 0; k < list.Count && taken < cap; k++)
                {
                    int vi = list[k];
                    if (vi <= 0 || vi >= pool.Length)
                        continue;
                    VeinData v = pool[vi];
                    if (v.id != vi || v.productId <= 0)
                        continue;
                    if (v.amount <= 0 && !Infinite)
                        continue;
                    if (!seen.Add(v.productId))
                        continue;                                  // 这一轮已经取过这个矿种

                    int n = Mathf.Min(perKind, cap - taken);
                    for (int q = 0; q < n; q++)
                    {
                        if (!Store(sc, v.productId, 1))
                            return taken;                          // 仓储满了就停，别把矿挖掉却存不下
                        Deplete(factory, vi);
                        taken++;
                    }
                }
            }

            // 海洋：取之不尽，不扣储量。抽水站也是这么干的（Water 分支不碰 veinPool）。
            // 只写「已有的海洋卡槽」——不走 Store 的「找空槽新建」兜底，
            // 否则水一旦把卡槽灌满，就会继续往外溢、把剩下所有空格都填成水。
            if (hasOcean && taken < cap)
            {
                int n = Mathf.Min(perKind, cap - taken);
                for (int q = 0; q < n; q++)
                    if (!StoreExisting(sc, ocean, 1))
                        return taken;
            }

            return taken;
        }

        /// <summary>只往「已经有这个物品的卡槽」里塞；没有/满了就返回 false（不会新建卡槽）。</summary>
        private static bool StoreExisting(StationComponent sc, int itemId, int count)
        {
            StationStore[] st = sc != null ? sc.storage : null;
            if (st == null)
                return false;
            for (int i = 0; i < st.Length; i++)
            {
                if (st[i].itemId != itemId || st[i].max <= 0)
                    continue;
                int room = st[i].max - (st[i].count + st[i].localOrder);
                if (room <= 0)
                    return false;
                st[i].count += Mathf.Min(room, count);
                return true;
            }
            return false;
        }

        /// <summary>站里有没有这个物品的卡槽（有 = 玩家/自动配货配了它，那就该产出）。</summary>
        private static bool HasSlot(StationComponent sc, int itemId)
        {
            StationStore[] st = sc != null ? sc.storage : null;
            if (st == null)
                return false;
            for (int i = 0; i < st.Length; i++)
                if (st[i].itemId == itemId && st[i].max > 0)
                    return true;
            return false;
        }

        /// <summary>站点被拆除时清掉缓存，避免字典无限增长。</summary>
        public static void Forget(int entityId)
        {
            Prune(_veins, entityId);
            Prune(_acc, entityId);
            Prune(_costAcc, entityId);
            Prune(_supply, entityId);
            Prune(_powerAcc, entityId);
            Prune(_limLog, entityId);
            Prune(_idle, entityId);
        }

        /// <summary>【0.9.48】按实体号清掉所有行星里的这条缓存（拆站时调用）。</summary>
        private static void Prune<T>(Dictionary<long, T> d, int entityId)
        {
            if (d.Count == 0)
                return;
            _pruneKeys.Clear();
            foreach (long k in d.Keys)
                if (StationKey.Entity(k) == entityId)
                    _pruneKeys.Add(k);
            for (int i = 0; i < _pruneKeys.Count; i++)
                d.Remove(_pruneKeys[i]);
            _pruneKeys.Clear();
        }

        private static readonly List<long> _pruneKeys = new List<long>(8);

        /// <summary>无限资源模式（该模式下矿脉储量不扣，只出货）。</summary>
        private static bool Infinite
        {
            get
            {
                return GameMain.data != null && GameMain.data.gameDesc != null &&
                       GameMain.data.gameDesc.isInfiniteResource;
            }
        }

        /// <summary>
        /// 脚下矿脉索引表，按实体缓存；矿脉被挖空后自动重建。
        ///
        /// 取矿范围是**整个星球**，而不是只取 40 m 内：
        /// 站址常常落在空地（辊道要接出来、要避开已有产线），附近根本没有矿脉，
        /// 只按半径吸就会「通电了、也配好了 10 格、但永远不出货」。
        /// 「打洞」的设定本来就是钻到地脉去，所以这里按距离排序，优先近的，
        /// 但保证每种矿物至少有一条可采 —— 面板里填上的 10 格都能真的产出。
        /// </summary>
        private static List<int> GetVeins(PlanetFactory factory, long key, Vector3 pos)
        {
            List<int> list;
            if (_veins.TryGetValue(key, out list) && HasOre(factory, list))
                return list;

            list = Collect(factory, pos);
            _veins[key] = list;
            return list;
        }

        private static List<int> Collect(PlanetFactory factory, Vector3 pos)
        {
            VeinData[] pool = factory.veinPool;
            bool inf = Infinite;
            var best = new Dictionary<int, KeyValuePair<float, int>>(16);   // 每种矿：最近的一条
            var near = new List<KeyValuePair<float, int>>(64);              // 半径内
            float r2 = C.MineRadius * C.MineRadius;

            for (int i = 1; i < pool.Length; i++)
            {
                VeinData v = pool[i];
                if (v.id != i || v.productId <= 0)
                    continue;
                if (v.amount <= 0 && !inf)
                    continue;
                float d = (v.pos - pos).sqrMagnitude;
                if (d <= r2)
                    near.Add(new KeyValuePair<float, int>(d, i));
                KeyValuePair<float, int> cur;
                if (!best.TryGetValue(v.productId, out cur) || d < cur.Key)
                    best[v.productId] = new KeyValuePair<float, int>(d, i);
            }

            var list = new List<int>(48);
            var kinds = new List<KeyValuePair<float, int>>(best.Values);
            kinds.Sort((a, b) => a.Key.CompareTo(b.Key));
            for (int i = 0; i < kinds.Count && list.Count < 12; i++)
                list.Add(kinds[i].Value);

            near.Sort((a, b) => a.Key.CompareTo(b.Key));
            for (int i = 0; i < near.Count && list.Count < 48; i++)
            {
                if (list.Contains(near[i].Value))
                    continue;
                list.Add(near[i].Value);
            }
            return list;
        }

        /// <summary>缓存里是否还有能采的矿（原判断 <c>amount &gt;= 0</c> 恒为真，导致矿挖空后永不重建）。</summary>
        private static bool HasOre(PlanetFactory factory, List<int> list)
        {
            if (list == null || list.Count == 0)
                return false;
            if (Infinite)
                return true;             // 无限资源模式下储量不会减少，缓存永久有效
            VeinData[] pool = factory.veinPool;
            for (int i = 0; i < list.Count; i++)
            {
                int vi = list[i];
                if (vi <= 0 || vi >= pool.Length)
                    continue;
                VeinData v = pool[vi];
                if (v.id == vi && v.productId > 0 && v.amount > 0)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// 把 count 个 itemId 塞进站点仓储：优先同种矿，其次**右列（自动格）的空槽**。
        ///
        /// 【0.9.53】空槽兜底以前是从第 1 格开始全表扫的，于是右列 10 格被矿占满之后，
        /// 第 11 种矿会直接落到**左列**的空手工格里 —— 玩家看到的就是「右边的库存满了，
        /// 会占用一个左边的槽位」。左列是玩家手动配货区，不能这样被吃掉：
        /// 现在只在 <c>[AutoSlotStart, MaxItemKinds)</c> 里找空槽，找不到就返回 false，
        /// 上层（<see cref="MineMixed"/>）会当「仓储满了」停下，等玩家腾格子。
        /// </summary>
        private static bool Store(StationComponent sc, int itemId, int count)
        {
            StationStore[] st = sc.storage;
            if (st == null || st.Length == 0)
                return false;

            for (int i = 0; i < st.Length; i++)
            {
                if (st[i].itemId != itemId || st[i].max <= 0)
                    continue;
                int room = st[i].max - (st[i].count + st[i].localOrder);
                if (room <= 0)
                    continue;
                st[i].count += Mathf.Min(room, count);
                return true;
            }

            // 没有这种矿的卡槽：**只允许在右列（自动格）新建**，左列一格都不碰。
            int from = Mathf.Clamp(C.AutoSlotStart, 0, st.Length);
            for (int i = from; i < st.Length; i++)
            {
                if (st[i].itemId != 0)
                    continue;
                if (st[i].max <= 0)
                {
                    int extra = GameMain.history != null ? GameMain.history.remoteStationExtraStorage : 0;
                    st[i].max = MiningTech.AutoSlotCap(extra);
                }
                st[i].itemId = itemId;
                st[i].count = Mathf.Min(count, st[i].max);
                st[i].localLogic = ELogisticStorage.Supply;
                st[i].remoteLogic = sc.isStellar ? ELogisticStorage.Supply : ELogisticStorage.None;
                // 与 UpdateVeinCollection 一致：让物流系统立刻把它看成「有货」
                if (sc.collectionIds != null && sc.collectionIds.Length > 0 && sc.collectionIds[0] == 0)
                    sc.collectionIds[0] = itemId;
                return true;
            }
            return false;
        }

        /// <summary>扣矿脉储量，写法对齐 MinerComponent.InternalUpdate。</summary>
        private static void Deplete(PlanetFactory factory, int vi)
        {
            if (Infinite)
                return;

            float cost = MiningTech.CostMul;
            if (cost <= 0f)                 // 无限资源档 / 消耗倍率已归零：只出货，不扣储量
                return;

            VeinData[] pool = factory.veinPool;
            if (pool[vi].amount <= 0)
            {
                _costAcc.Remove(vi);
                return;
            }

            // 原版 miningCostRate 是「每次采矿作业消耗的储量倍率」，0.94^等级。
            // 每出 1 个货扣 cost 点储量；take 是小数累积到整数才真扣，长期平均正好等于 cost。
            float acc;
            _costAcc.TryGetValue(vi, out acc);
            acc += cost;
            int take = (int)acc;
            if (take <= 0)
            {
                _costAcc[vi] = acc;
                return;
            }
            _costAcc[vi] = acc - take;
            if (take > pool[vi].amount)
                take = pool[vi].amount;
            if (take <= 0)
                return;

            pool[vi].amount -= take;
            if (pool[vi].amount < 0)
                pool[vi].amount = 0;

            int gi = pool[vi].groupIndex;
            if (factory.veinGroups != null && gi >= 0 && gi < factory.veinGroups.Length)
                factory.veinGroups[gi].amount -= take;

            if (factory.veinAnimPool != null && vi < factory.veinAnimPool.Length)
                factory.veinAnimPool[vi].time = pool[vi].amount >= 20000
                    ? 0f
                    : 1f - pool[vi].amount * 5e-5f;
        }
    }
}
