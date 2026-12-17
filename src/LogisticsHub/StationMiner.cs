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
        /// <summary>
        /// 与 <see cref="_veins"/> 配套的「矿脉池指纹」（见 <see cref="VeinSignature"/>）。
        /// 指纹变了 = 星球上的矿脉被整体换过（矿脉重构 / 别家 MOD 重置），旧索引表作废重扫。
        /// </summary>
        private static readonly Dictionary<long, int> _veinSig = new Dictionary<long, int>();
        /// <summary>每个站自己的结算计时器。用全局计时器会导致多站并存时只有循环里第一个站能吸到矿。</summary>
        private static readonly Dictionary<long, float> _acc = new Dictionary<long, float>();
        private static bool _failed;
        /// <summary>0.9.27：采矿基准（原版矿机 → 本站 12 条）只打一次日志。</summary>
        private static bool _baseLogged;
        /// <summary>耗电基准日志（每游戏进程一次，挪到首轮 MineMixed 之后打）。</summary>
        private static bool _powerLogged;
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
        /// <summary>【0.9.80】已经报过「某种矿没卡槽」的站（实体号），每站只报一次。</summary>
        private static readonly HashSet<int> _noSlot = new HashSet<int>();

        /// <summary>
        /// 【0.9.57】上一周期参与分配的「矿种 + 海洋」数。
        /// 每种吃满模式下采矿耗电要 × 这个数（产出翻几倍、耗电同倍）；
        /// MineMixed 每周期刷新，首周期之前查不到 → 耗电按 1 种算。
        /// </summary>
        private static readonly Dictionary<long, int> _kinds = new Dictionary<long, int>();

        /// <summary>物品名（拿不到 proto 就退回 #id），只用于诊断日志。</summary>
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
                                   .ToString("0.#") + " 个/s。不随 mod 变化。分配模式: " +
                                   (C.MinePerKindFull
                                       ? "每种吃满（面板每秒额度是每种各自的，总产出 = 额度 × 种数）"
                                       : "总量平分（总产出 = 面板每秒额度，每种拿额度 ÷ 种数）"));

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
                    // 耗电基准 0.9.57 起挪到 MineMixed 之后打（那时种类数才刷新）。
                }

                int got = MineMixed(factory, sc, list, cap);
                _idle[key] = got == 0;

                // 【0.9.57】耗电基准挪到 MineMixed 之后打：种类数这轮刚刷新，
                // 每种吃满模式下这里才能打出「× N 种」的真实功率。
                if (!_powerLogged)
                {
                    _powerLogged = true;
                    int pid = StationKey.Planet(key);
                    Plugin.Log.LogInfo("采矿耗电: " + machines + " 台 × " +
                                       Plugin.MinePowerMw.ToString("0.##") + " MW × 地热场地 " +
                                       MineGeoFactor(sc.entityId, pid).ToString("0.00") +
                                       (C.MinePerKindFull
                                           ? " × " + KindCount(sc.entityId, pid) + " 种（每种吃满 ×" +
                                             KindPowerFactor(sc.entityId, pid).ToString("0.##") + "）"
                                           : "") +
                                       " = " + MiningPowerMw(sc.entityId, pid).ToString("0.#") +
                                       " MW（从站内电池扣，电网/地热/核电往同一个池子灌）");
                }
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
        /// 【0.9.56】这个数是「每种矿物」的额度上限：MinePerKindFull（默认）时每种都拿满
        /// 这么多，总产出 = 本值 × 种数；平分模式（false）时总量 = 本值，每种拿 1/N。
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
            return MachinePowerMwMax() * MineGeoFactor(entityId, planetId) * KindPowerFactor(entityId, planetId);
        }

        /// <summary>
        /// 【0.9.57】每种吃满模式的耗电系数：产出 × 种数，耗电也按 × 种数走
        /// （每多一种 = 多一整台队的功率），比例由配置 <c>Mining → KindPowerPercent</c> 调：
        /// 100% = 完全对齐产出（默认），50% = 每多一种只多半台队的电，0% = 不加。
        /// 平分模式恒为 1。首周期还不知道种类数时按 1 算。
        /// </summary>
        internal static float KindPowerFactor(int entityId, int planetId = -1)
        {
            if (!C.MinePerKindFull)
                return 1f;
            int n = Find(_kinds, entityId, planetId, 1);
            if (n < 1)
                n = 1;
            return 1f + (n - 1) * Mathf.Clamp01(C.KindPowerPercent / 100f);
        }

        /// <summary>上一周期参与分配的种类数（矿种 + 海洋），面板与耗电用。</summary>
        internal static int KindCount(int entityId, int planetId = -1)
        {
            int n = Find(_kinds, entityId, planetId, 0);
            return n < 1 ? 1 : n;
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

            // 【0.9.88】给物流留一条底线：采矿最多把电池吃到 C.LogiEnergyFloor（20 MJ）。
            // 原版派单硬卡能量 —— InternalTickLocal 要 energy > 800 000 才起飞无人机，
            // DetermineDispatch 要 energy > 6 000 000 才派货船。以前这里允许吃到 0，
            // 于是「采得慢」变成「一格货都运不出去」（日志里的「电池只剩 0 MJ」）。
            long have = sc.energy - C.LogiEnergyFloor;
            if (have < 0)
                have = 0;
            float ratio;
            if (have >= take)
            {
                sc.energy -= take;
                ratio = 1f;
            }
            else
            {
                sc.energy -= have;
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
                                  (sc.energy / 1e6).ToString("0.#") + " MJ（其中 " +
                                  (C.LogiEnergyFloor / 1e6).ToString("0.#") + " MJ 留给物流，采矿不动它）→ 按 " +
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

            // 【0.9.80】种类上限跟着**实际卡槽数**走，不再写死 10。
            // 右列会被 StationDrill.AutoFill 按星球资源种类加长（10 → 最多 30），
            // 写死 10 会让第 11 种之后的矿连「算进 perKind」的机会都没有。
            int autoSlots = sc.storage != null
                ? Mathf.Max(1, sc.storage.Length - C.AutoSlotStart)
                : 1;

            // 【0.9.84】统计种类时**不再**用 `kinds < autoSlots` 截断。
            //
            // 实机日志（0.9.83，星环 10 种资源的星球）：
            //   钻孔已启动: 本星球资源 10 种 → 自动填充右列 10/10 格: 岩浆 · 硫磺矿 · 钛矿 ·
            //   铁矿 · 硅石 · 石矿 · 深层熔岩 · 铜矿 · 铀矿 · 辉银矿
            // 格子全配上了，但「深层熔岩」「辉银矿」库存一直是 0（面板写「—」）。
            //
            // 根因就是这里的两个循环口径不一致：
            //   · 第一个循环（统计 perKind 的除数）被 `kinds < autoSlots` 卡在 10 种；
            //   · 第二个循环（真正产出）遍历整个 list，不卡种类数。
            // list 里除了这 10 种矿，还有「岩浆」海洋 + 其它矿脉，实际参与分配的是 12~13 种，
            // 而 perKind = cap / 10 是按 10 份算的 → 前面几种把 cap 吃光，
            // 排在 list 末尾的深层熔岩 / 辉银矿 / 海洋一滴都分不到。
            //
            // 现在统计全部有效种类（与产出循环同口径），perKind 按真实份数算，每种都能分到。
            if (list != null)
            {
                for (int k = 0; k < list.Count; k++)
                {
                    int vi = list[k];
                    if (vi <= 0 || vi >= pool.Length)
                        continue;
                    VeinData v = pool[vi];
                    if (v.id != vi || v.productId <= 0)
                        continue;
                    if (v.amount <= 0 && !Infinite)
                        continue;
                    // 只统计「站里真有这个卡槽」的种类：AutoFill 会把全星球的种类都配上格，
                    // 但右列格数有上限（10~30），多出来的种类 Store 会失败、不产出 ——
                    // 把它们算进除数只会白稀释 perKind（10 格却按 20 份分）。
                    if (seen.Add(v.productId) && HasSlot(sc, v.productId))
                        kinds++;
                }
                seen.Clear();
            }

            int ocean = StationDrill.OceanItem(factory);
            bool hasOcean = ocean > 0 && HasSlot(sc, ocean);
            int totalKinds = kinds + (hasOcean ? 1 : 0);
            if (totalKinds == 0)
                return 0;

            // 【0.9.57】记下本轮种类数（含海洋），下一周期的采矿耗电按它乘：
            // 每种吃满模式下产出 × 种数，耗电也 × 种数（比例可通过配置 KindPowerPercent 调）。
            _kinds[StationKey.Of(factory, sc.entityId)] = totalKinds;

            // 【0.9.56】两种分配模式（C.MinePerKindFull，cfg：Mining → PerKindFullSpeed）：
            //
            //   · 每种吃满（默认，玩家要求）：perKind = cap。面板「每秒 N 个」是**每种**
            //     各自的额度，10 种矿就是每种都跑满 N 个/s，总产出 = N × 种数。
            //     额度互不挤占，某种满仓也只是它自己这轮拿不到，别的矿照常满速。
            //
            //   · 总量平分（0.9.84~0.9.55 老行为）：perKind = cap / 种数（整除）。
            //     ceil 会让前几种各多拿 1 个，累积起来刚好把 cap 吃光，排在 list 末尾的
            //     那几种（星环的深层熔岩 / 辉银矿、以及最后单独结算的海洋）就一直是 0。
            //     例：cap=68、11 份 → ceil 得 7（10 种先拿走 70，第 11 种 −2 → 0）；
            //         整除得 6（11 × 6 = 66，每种都有）。
            int perKind = C.MinePerKindFull
                ? cap
                : Mathf.Max(1, cap / totalKinds);
            int taken = 0;

            if (list != null)
            {
                for (int k = 0; k < list.Count; k++)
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

                    // 平分模式：全局额度 cap 用完就停；每种吃满模式：各拿各的 perKind。
                    int n = C.MinePerKindFull ? perKind : Mathf.Min(perKind, cap - taken);
                    if (n <= 0)
                        break;
                    for (int q = 0; q < n; q++)
                    {
                        if (!Store(sc, v.productId, 1))
                        {
                            // 【0.9.80】这种矿没有可用卡槽（右列被别的矿 / 气体占满）。
                            // 只跳过它，别连累其它矿 —— 以前这里 return，一颗 12 种资源的
                            // 星球配 10 格，整轮采矿就全停了，表现是「这颗星球完全不采矿」。
                            if (_noSlot.Add(sc.entityId))
                                Plugin.Log.LogWarning("采矿受阻: 站 id=" + sc.id + " 的 " +
                                                      ItemNameOf(v.productId) + " 没有可用卡槽（右列 " +
                                                      autoSlots + " 格已占满），已跳过它继续采其它矿");
                            break;
                        }
                        Deplete(factory, vi);
                        taken++;
                    }
                }
            }

            // 海洋：取之不尽，不扣储量。抽水站也是这么干的（Water 分支不碰 veinPool）。
            // 只写「已有的海洋卡槽」——不走 Store 的「找空槽新建」兜底，
            // 否则水一旦把卡槽灌满，就会继续往外溢、把剩下所有空格都填成水。
            // 每种吃满模式：海洋也算「一种」，同样拿全额 perKind（取之不尽，不挤占矿脉额度）。
            if (hasOcean)
            {
                int n = C.MinePerKindFull ? perKind : Mathf.Min(perKind, cap - taken);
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
            Prune(_veinSig, entityId);
            Prune(_acc, entityId);
            Prune(_costAcc, entityId);
            Prune(_supply, entityId);
            Prune(_powerAcc, entityId);
            Prune(_limLog, entityId);
            Prune(_idle, entityId);
            Prune(_kinds, entityId);
            _noSlot.Remove(entityId);
        }

        /// <summary>
        /// 矿脉被整体重置（星球再生矿物等 MOD 的「矿脉重构」）时，作废该行星上所有站的
        /// 矿脉索引缓存：旧下标在新池里要么指向别的矿、要么已经不存在。
        ///
        /// 返回是否真的清掉了东西（用于日志判断：读档 / 没站的星球返回 false）。
        /// 由 <see cref="VeinResetCompat"/> 调（<c>RecalculateAllVeinGroups</c> 后缀）。
        /// </summary>
        public static bool OnPlanetVeinsChanged(int planetId)
        {
            bool any = false;
            if (_veins.Count > 0)
            {
                _pruneKeys.Clear();
                foreach (long k in _veins.Keys)
                    if (StationKey.Planet(k) == planetId)
                        _pruneKeys.Add(k);
                for (int i = 0; i < _pruneKeys.Count; i++)
                {
                    _veins.Remove(_pruneKeys[i]);
                    _veinSig.Remove(_pruneKeys[i]);
                    any = true;
                }
                _pruneKeys.Clear();
            }
            // 消耗余数按矿脉下标记账，池子换了以后下标意义已变：一并清空（事件级，很少发生）。
            if (_costAcc.Count > 0)
            {
                _costAcc.Clear();
                any = true;
            }
            return any;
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
            int sig = VeinSignature(factory);
            List<int> list;
            int oldSig;
            if (_veins.TryGetValue(key, out list) &&
                _veinSig.TryGetValue(key, out oldSig) && oldSig == sig &&
                HasOre(factory, list))
                return list;

            list = Collect(factory, pos);
            _veins[key] = list;
            _veinSig[key] = sig;
            return list;
        }

        /// <summary>
        /// 矿脉池「身份指纹」：类型 + 产物 + 位置，**不含储量**。
        ///
        /// 为什么不能含储量：本站采矿、再生 MOD 的回填每秒都在改 <c>amount</c>，
        /// 含进去等于每秒作废一次缓存。而矿脉重构换的是矿种 / 位置 / 下标，
        /// 这几个字段一定变 —— 所以用它当「矿脉被重置过」的判据。
        /// 这是 <see cref="VeinResetCompat"/> 之外的兜底：就算有 MOD 直接改 pool
        /// 而不调 <c>RecalculateAllVeinGroups</c>，下一轮采矿也会自己发现并重扫。
        /// </summary>
        private static int VeinSignature(PlanetFactory factory)
        {
            VeinData[] pool = factory.veinPool;
            if (pool == null)
                return 0;
            int limit = Mathf.Min(factory.veinCursor, pool.Length);
            unchecked
            {
                int h = (int)2166136261;
                h = (h ^ limit) * 16777619;
                for (int i = 1; i < limit; i++)
                {
                    VeinData v = pool[i];
                    if (v.id != i)
                        continue;
                    h = (h ^ ((int)v.type * 397 ^ v.productId)) * 16777619;
                    h = (h ^ v.pos.x.GetHashCode()) * 16777619;
                    h = (h ^ v.pos.y.GetHashCode()) * 16777619;
                    h = (h ^ v.pos.z.GetHashCode()) * 16777619;
                }
                return h;
            }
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
            // 【0.9.84】每种矿取最近的一条，最多 24 种（原 12）。
            // 装星环 / 创世之书之后一颗星球 12~16 种资源很常见，12 种的上限会把
            // 「距离最远的那几种」直接排除在 list 之外 —— 它们的卡槽配了、储量也够，
            // 但采矿循环永远遍历不到，表现就是「库存一直是 0」。
            for (int i = 0; i < kinds.Count && list.Count < 24; i++)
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

        /// <summary>
        /// 缓存里的矿脉是否还能用。
        ///
        /// 【0.9.84】判据从「list 里**任意一条**还有量」改成「list 里**每一条**都还有量」。
        ///
        /// <para>
        /// 原判据的问题是：<see cref="Collect"/> 给每种矿只挑**最近的一条**，
        /// 而 <see cref="HasOre"/> 只要看到其它 9 种还有量就返回 true，缓存永远不重建。
        /// 于是「深层熔岩」那一条（全星球只有 21 处、站附近没有）被采空之后，
        /// 这种矿就再也不会被换进来 —— 表现是卡槽配着、储量显示 177 万、库存永远是 0。
        /// </para>
        /// <para>
        /// 现在只要发现 list 里有采空的条目就重建，<see cref="Collect"/> 会自动跳过
        /// <c>amount &lt;= 0</c> 的矿脉、给这种矿换一条还有量的最近矿脉。
        /// 重建频率 = 一条矿脉采空一次（几十万储量），不是每帧。
        /// </para>
        /// </summary>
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
                if (v.id != vi || v.productId <= 0)
                    continue;
                if (v.amount <= 0)
                    return false;        // 有一条采空：重建，让这种矿换一条矿脉
            }
            return true;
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
