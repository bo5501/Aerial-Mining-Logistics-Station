using System.Collections.Generic;
using UnityEngine;

namespace LogisticsHub
{
    /// <summary>
    /// 塔顶大气吸收（0.9.52）：把本站所在行星的大气成分吸进站点仓储。
    ///
    /// **为什么需要它**：创世之书（ProjectGenesis）给每颗行星都配了大气成分
    /// （<c>ThemeProto.GasItems / GasSpeeds</c>，并通过 transpiler 去掉了
    /// <c>PlanetGen.SetPlanetTheme</c> 里「只有气态巨星才填 gasItems」的判断，见它的
    /// <c>PlanetThemePatches.PlanetGen_SetPlanetTheme_ActiveGasItems_Transpiler</c>）。
    /// 二氧化硫 / 二氧化碳 / 氮 / 氧 都是化工线的原料，但能取的只有原版「轨道采集器」
    /// （<c>isCollectStation</c>，建造条件限定气态巨星）和创世之书的「大气采集站」
    /// （itemId 6267，同样是 isCollectStation，只是被放开了建造位置）。
    /// 本站塔顶加一圈进气环，等于自带一座大气采集站。
    ///
    /// **口径**（与原版 <c>PlanetTransport.NewStationComponent</c> 的采集器分支一致）：
    ///   · 每秒每种气体 = <c>planet.gasSpeeds[i] × C.GasCollectSpeed</c>，默认 ×10
    ///     （原版轨道采集器 / 创世之书大气采集站的 <c>stationCollectSpeed</c> 都是 10）；
    ///   · 只往**已经有这个物品的卡槽**里灌；站里还没有这种气体时，
    ///     **自动在右列（自动格）占一格**（0.9.53 起，用户要求：气体进自动格、自动加位置）；
    ///     左列是玩家手动配货区，**永远不新建**，右列排满就停在那里等；
    ///   · 大气取之不尽，不扣矿脉储量、不扣 <c>veinGroups</c>；
    ///   · 通电才吸（<see cref="StationDrill.Working"/>）—— 和采矿、护盾同一个总闸；
    ///   · 不额外扣电：原版轨道采集器与创世之书大气采集站的 workEnergyPerTick 都是 0。
    ///
    /// **存档安全性**：只写 <c>StationComponent.storage</c>（本来就是存档数据），
    /// 不新增任何存档字段，也不给 station 挂组件，反复读档不会留下悬空引用。
    /// 没装创世之书时普通行星的 <c>gasItems</c> 是 null（原版只在 EPlanetType.Gas 时填），
    /// 整段直接跳过 —— 等于对原版完全无副作用。
    /// </summary>
    internal static class StationGas
    {
        /// <summary>每个站、每种气体的小数累积（下标 = planet.gasItems 的下标）。</summary>
        private static readonly Dictionary<long, float[]> _acc = new Dictionary<long, float[]>();
        private static bool _failed;
        // 【0.9.48】「每颗行星只打一次」从单个 bool 换成按行星记 —— 全星系驱动下
        // 玩家在 A/B 两颗星之间来回，单 bool 会每次切回来都重打一遍日志。
        private static readonly HashSet<int> _logged = new HashSet<int>();
        private static readonly HashSet<int> _noted = new HashSet<int>();
        private static readonly HashSet<int> _firstLogged = new HashSet<int>();

        /// <summary>每帧调用（在 StationDrill.Tick 之后：吸收要靠它算出的「通电」状态）。</summary>
        public static void Tick(PlanetFactory factory, StationComponent sc, float dt)
        {
            if (_failed || !C.EnableGasCollect || Plugin.GasCollectSpeed <= 0f)
                return;

            try
            {
                if (factory == null || sc == null || sc.storage == null || sc.storage.Length == 0)
                    return;

                PlanetData planet = factory.planet;
                if (planet == null)
                    return;

                int[] items = planet.gasItems;
                float[] speeds = planet.gasSpeeds;
                if (items == null || speeds == null || items.Length == 0)
                    return;                         // 无大气（原版普通行星 / 真空星）

                // 断电不吸：和采矿、护盾共用同一个总闸（电网 / 地热 / 核电任一即可）。
                if (!StationDrill.Working(factory, sc))
                    return;

                long key = StationKey.Of(factory, sc.entityId);
                float[] acc;
                if (!_acc.TryGetValue(key, out acc) || acc == null || acc.Length != items.Length)
                {
                    acc = new float[items.Length];
                    _acc[key] = acc;
                }

                float mul = Plugin.GasCollectSpeed;
                int kinds = 0;
                bool full = false;
                int freeAuto = -1;                  // 懒算：右列还有几格空（0 = 已排满）
                int firstPut = 0, firstItem = 0;    // 首条入库实锤（见下面的日志）

                int n = Mathf.Min(items.Length, speeds.Length);
                for (int i = 0; i < n; i++)
                {
                    int item = items[i];
                    float sp = speeds[i];
                    if (item <= 0 || sp <= 0f)
                        continue;
                    kinds++;

                    float rate = sp * mul;         // 个/s
                    acc[i] += rate * dt;
                    int want = (int)acc[i];
                    if (want <= 0)
                        continue;

                    // 站里还没有这种气体的卡槽 → 只有右列（自动格）还有空格才自动占位；
                    // 右列排满就停在原地等，绝不往左列手动格塞。
                    if (!HasSlot(sc, item))
                    {
                        if (freeAuto < 0)
                            freeAuto = FreeAutoSlots(sc);
                        if (freeAuto <= 0)
                        {
                            full = true;
                            if (acc[i] > rate)
                                acc[i] = rate;
                            continue;
                        }
                        freeAuto--;
                    }

                    int put = Store(sc, item, want);
                    acc[i] -= put;
                    if (put > 0 && firstPut == 0)
                    {
                        firstPut = put;
                        firstItem = item;
                    }
                    if (put < want)
                    {
                        full = true;
                        // 卡槽满时别让累加器无限涨：最多留 1 s 的量，腾出空间就能立刻续上。
                        if (acc[i] > rate)
                            acc[i] = rate;
                    }
                }

                // 首条入库实锤：0.9.53 只有「占格」日志，玩家看不出气体到底有没有进来。
                if (firstPut > 0 && !_firstLogged.Contains(planet.id))
                {
                    _firstLogged.Add(planet.id);
                    Plugin.Log.LogInfo("大气入库: 站 id=" + sc.id + " " + ItemName(firstItem) +
                                       " +" + firstPut + " → 站内 " +
                                       StationDrill.StationStock(sc, firstItem) +
                                       " 个（站体面板右列清单的「库存」列会持续涨）");
                }

                // 统计放在灌完之后：第一帧自动占格成功后就能直接报「已配 N 种」
                int configured = ConfiguredKinds(sc, planet);

                if (configured > 0 && !_logged.Contains(planet.id))
                {
                    _logged.Add(planet.id);
                    Plugin.Log.LogInfo(Describe(planet, sc, mul, kinds, configured, full));
                }
                else if (configured == 0 && kinds > 0 && !_noted.Contains(planet.id))
                {
                    _noted.Add(planet.id);
                    Plugin.Log.LogInfo(Describe(planet, sc, mul, kinds, 0, false) +
                                       " —— 右列（自动格）已经排满，腾出一格后气体就会自动占位" +
                                       "（气体只占右列，不会挤占左列手动格）");
                }
            }
            catch (System.Exception e)
            {
                _failed = true;
                Plugin.Log.LogError("大气吸收失败（已停用本功能）: " + e);
            }
        }

        /// <summary>站点被拆除时清掉缓存，避免字典无限增长。</summary>
        public static void Forget(int entityId)
        {
            if (_acc.Count == 0)
                return;
            _tmpKeys.Clear();
            foreach (long k in _acc.Keys)
                if (StationKey.Entity(k) == entityId)
                    _tmpKeys.Add(k);
            for (int i = 0; i < _tmpKeys.Count; i++)
                _acc.Remove(_tmpKeys[i]);
            _tmpKeys.Clear();
        }

        private static readonly List<long> _tmpKeys = new List<long>(4);

        // ==================== 面板 / 日志用的只读口径 ====================

        /// <summary>这颗行星有没有大气数据（创世之书下普通行星也有）。</summary>
        internal static bool HasAtmosphere(PlanetData planet)
        {
            return planet != null && planet.gasItems != null && planet.gasSpeeds != null &&
                   planet.gasItems.Length > 0;
        }

        /// <summary>大气里有几种有效气体（itemId &gt; 0 且速率 &gt; 0）。</summary>
        internal static int Kinds(PlanetData planet)
        {
            if (!HasAtmosphere(planet))
                return 0;
            int n = 0;
            int len = Mathf.Min(planet.gasItems.Length, planet.gasSpeeds.Length);
            for (int i = 0; i < len; i++)
                if (planet.gasItems[i] > 0 && planet.gasSpeeds[i] > 0f)
                    n++;
            return n;
        }

        /// <summary>右列（自动格）里还空着几格。</summary>
        internal static int FreeAutoSlots(StationComponent sc)
        {
            StationStore[] st = sc != null ? sc.storage : null;
            if (st == null)
                return 0;
            int n = 0;
            int from = Mathf.Clamp(C.AutoSlotStart, 0, st.Length);
            for (int i = from; i < st.Length; i++)
                if (st[i].itemId == 0)
                    n++;
            return n;
        }

        /// <summary>右列（自动格）里已经被气体占掉的格数。</summary>
        internal static int GasSlotsInAuto(StationComponent sc, PlanetData planet)
        {
            if (!HasAtmosphere(planet) || sc == null || sc.storage == null)
                return 0;
            int n = 0;
            int from = Mathf.Clamp(C.AutoSlotStart, 0, sc.storage.Length);
            for (int i = from; i < sc.storage.Length; i++)
            {
                int id = sc.storage[i].itemId;
                if (id > 0 && System.Array.IndexOf(planet.gasItems, id) >= 0)
                    n++;
            }
            return n;
        }

        /// <summary>
        /// 【0.9.54】已经占着卡槽的气体物品（按 <c>planet.gasItems</c> 的顺序）。
        ///
        /// 站体面板的资源表原本只列矿脉（<see cref="StationDrill.PlanetVeinStats"/>），
        /// 气体不在矿脉里 —— 于是气体被吸进右列之后，原版站体窗口（只画 10 个手动格）
        /// 和面板资源表里都看不到，玩家看到的就是「自动占格了却没有结果」。
        /// 这里给面板补一份「气体清单」，左列手动配的气体也会一并列出。
        /// </summary>
        internal static List<int> AutoGasItems(StationComponent sc, PlanetData planet)
        {
            var list = new List<int>(4);
            if (!HasAtmosphere(planet) || sc == null || sc.storage == null)
                return list;
            int len = Mathf.Min(planet.gasItems.Length, planet.gasSpeeds.Length);
            for (int i = 0; i < len; i++)
            {
                int item = planet.gasItems[i];
                if (item <= 0 || planet.gasSpeeds[i] <= 0f)
                    continue;
                if (HasSlot(sc, item) && !list.Contains(item))
                    list.Add(item);
            }
            return list;
        }

        /// <summary>
        /// 首次自动配货时，右列要留几格给大气。
        ///
        /// 为什么需要「预留」：<see cref="StationDrill.AutoFill"/> 一次就把右列 10 格
        /// 按矿脉填满，气体再想自动占格就没地方了（创世之书一颗星球能有好几种矿）。
        /// 这里按「本行星有几种气体 − 已经自动占掉的格数」预留，最多留到「矿物至少还剩 1 格」。
        /// 没装创世之书 / 关了气体吸收时返回 0，右列照旧全给矿。
        /// </summary>
        internal static int ReserveSlots(PlanetFactory factory, StationComponent sc, int slots)
        {
            if (!C.EnableGasCollect || Plugin.GasCollectSpeed <= 0f || factory == null)
                return 0;
            PlanetData pd = factory.planet;
            int kinds = Kinds(pd);
            if (kinds <= 0 || slots <= 1)
                return 0;
            int left = kinds - GasSlotsInAuto(sc, pd);
            return Mathf.Clamp(left, 0, slots - 1);
        }

        /// <summary>站里已经配了卡槽的气体种数。</summary>
        internal static int ConfiguredKinds(StationComponent sc, PlanetData planet)
        {
            if (!HasAtmosphere(planet) || sc == null)
                return 0;
            int n = 0;
            int len = Mathf.Min(planet.gasItems.Length, planet.gasSpeeds.Length);
            for (int i = 0; i < len; i++)
                if (planet.gasItems[i] > 0 && planet.gasSpeeds[i] > 0f && HasSlot(sc, planet.gasItems[i]))
                    n++;
            return n;
        }

        /// <summary>已配气体的合计速率（个/s），面板用。</summary>
        internal static float ConfiguredRate(StationComponent sc, PlanetData planet)
        {
            if (!HasAtmosphere(planet) || sc == null)
                return 0f;
            float sum = 0f;
            int len = Mathf.Min(planet.gasItems.Length, planet.gasSpeeds.Length);
            for (int i = 0; i < len; i++)
                if (planet.gasItems[i] > 0 && planet.gasSpeeds[i] > 0f && HasSlot(sc, planet.gasItems[i]))
                    sum += planet.gasSpeeds[i] * Plugin.GasCollectSpeed;
            return sum;
        }

        /// <summary>已配气体的卡槽是否全满（面板标「满」）。</summary>
        internal static bool AnyFull(StationComponent sc, PlanetData planet)
        {
            if (!HasAtmosphere(planet) || sc == null)
                return false;
            int len = Mathf.Min(planet.gasItems.Length, planet.gasSpeeds.Length);
            for (int i = 0; i < len; i++)
            {
                int item = planet.gasItems[i];
                if (item <= 0 || planet.gasSpeeds[i] <= 0f)
                    continue;
                if (!HasSlot(sc, item))
                    continue;
                if (Room(sc, item) <= 0)
                    return true;
            }
            return false;
        }

        // ==================== 内部 ====================

        private static string Describe(PlanetData planet, StationComponent sc, float mul,
                                       int kinds, int configured, bool full)
        {
            var sb = new System.Text.StringBuilder(192);
            sb.Append("大气吸收已启动: 站 id=").Append(sc.id).Append("，本行星大气 ").Append(kinds)
              .Append(" 种（");
            int len = Mathf.Min(planet.gasItems.Length, planet.gasSpeeds.Length);
            int shown = 0;
            for (int i = 0; i < len && shown < 6; i++)
            {
                int item = planet.gasItems[i];
                if (item <= 0 || planet.gasSpeeds[i] <= 0f)
                    continue;
                if (shown++ > 0)
                    sb.Append(" · ");
                sb.Append(ItemName(item)).Append(' ')
                  .Append((planet.gasSpeeds[i] * mul).ToString("0.##")).Append("/s")
                  .Append(HasSlot(sc, item) ? "" : "(无空格)");
            }
            if (kinds > shown)
                sb.Append(" …");
            sb.Append("）");
            if (configured > 0)
            {
                sb.Append("→ 已配 ").Append(configured).Append(" 种，合计 ")
                  .Append(ConfiguredRate(sc, planet).ToString("0.##"))
                  .Append("/s（×").Append(mul.ToString("0.#")).Append(" 大气速率）");
            }
            else
            {
                sb.Append("→ 站内还没有气体卡槽");
            }
            if (full)
                sb.Append("；部分卡槽已满");
            return sb.ToString();
        }

        private static string ItemName(int itemId)
        {
            try
            {
                ItemProto p = LDB.items.Select(itemId);
                if (p != null && !string.IsNullOrEmpty(p.name))
                    return p.name;
            }
            catch { }
            return "#" + itemId;
        }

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

        /// <summary>这个物品在站里还能塞多少（同种槽的剩余空间之和）。</summary>
        private static int Room(StationComponent sc, int itemId)
        {
            StationStore[] st = sc.storage;
            int room = 0;
            for (int i = 0; i < st.Length; i++)
            {
                if (st[i].itemId != itemId || st[i].max <= 0)
                    continue;
                int r = st[i].max - (st[i].count + st[i].localOrder);
                if (r > 0)
                    room += r;
            }
            return room;
        }

        /// <summary>
        /// 【0.9.53】往站点仓储里塞气体。
        ///
        /// 规则（对应用户的三条要求）：
        ///   ① 已经有这种气体的卡槽（玩家手动放在左列的、或上次自动建的）→ 直接灌；
        ///   ② 站里还没有这种气体 → **只在右列（自动格）新建一格**，气体自动占位；
        ///   ③ 左列是玩家手动配货区，**永远不新建**；右列也没有空格/已有的槽满了
        ///      → 返回 0，气体停在这里等（不会溢出到别的卡槽，也不会挖东墙补西墙）。
        ///
        /// 注意 ① 和 ② 的分界：只要「有同种卡槽」，就不再新建第二格 ——
        /// 否则一格满了就再建一格，10 个自动格会被同一种气体吃光。
        /// </summary>
        private static int Store(StationComponent sc, int itemId, int count)
        {
            StationStore[] st = sc.storage;
            int left = count;
            bool has = false;

            for (int i = 0; i < st.Length && left > 0; i++)
            {
                if (st[i].itemId != itemId || st[i].max <= 0)
                    continue;
                has = true;
                int room = st[i].max - (st[i].count + st[i].localOrder);
                if (room <= 0)
                    continue;
                int n = Mathf.Min(room, left);
                st[i].count += n;
                left -= n;
            }
            if (has || left <= 0)
                return count - left;            // 已有槽位（满了就等着），不再新建

            // 站里还没有这种气体：只在右列（自动格）拿一个空格
            int from = Mathf.Clamp(C.AutoSlotStart, 0, st.Length);
            for (int i = from; i < st.Length; i++)
            {
                if (st[i].itemId != 0)
                    continue;
                if (st[i].max <= 0)
                    st[i].max = AutoCap();
                st[i].itemId = itemId;
                st[i].count = 0;
                st[i].inc = 0;
                // 【0.9.54】空格子里可能残留上一件货的订单（localOrder / remoteOrder），
                // 不清掉就会出现「格子建好了、room 却是 0，气体一个都进不去」。
                st[i].localOrder = 0;
                st[i].remoteOrder = 0;
                st[i].keepMode = 0;
                st[i].keepIncRatio = 0f;
                // 和 AutoFill 同一口径：本地点对点供货、星际站才开「星际供应」，
                // 否则吸进来的气体运不出去，只能堆在站里。
                st[i].localLogic = ELogisticStorage.Supply;
                st[i].remoteLogic = sc.isStellar ? ELogisticStorage.Supply : ELogisticStorage.None;

                int room = st[i].max - st[i].localOrder;
                int n = Mathf.Min(room, left);
                st[i].count += n;
                left -= n;

                Plugin.Log.LogInfo("大气自动占格: 站 id=" + sc.id + " " + ItemName(itemId) +
                                   " → 第 " + (i + 1) + " 格（自动格，左列手动格未动）");
                break;
            }
            return count - left;
        }

        /// <summary>自动格（右列）每格容量 —— 与 <see cref="StationDrill"/> 的 SyncAutoCap 同源。</summary>
        private static int AutoCap()
        {
            int extra = GameMain.history != null ? GameMain.history.remoteStationExtraStorage : 0;
            return MiningTech.AutoSlotCap(extra);
        }
    }
}
