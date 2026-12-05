using System.Collections.Generic;

namespace LogisticsHub
{
    /// <summary>
    /// 星环（OrbitalRing / ProjectOrbitalRing）兼容层。
    ///
    /// 装星环时要处理的事，按「会不会真的坏」排序：
    ///
    /// <list type="number">
    /// <item>
    /// <b>站内能量池必须精确等于 12 GJ</b>（<see cref="EnergyAcc"/>）。
    /// 星环的 <c>DispatchSupplyShip / DispatchDemandShip</c> Prefix 写的是
    /// <c>if (station.energyMax != 12000000000) return false;</c> —— 精确等于才放行跨星系。
    /// 我们原设计 30 GJ 必然落进「禁止」分支，所以装了星环就换成它的判定线。
    /// </item>
    /// <item>
    /// <b>翘曲器上限会被星环清成 0</b>（<see cref="EnsureWarpers"/>）。
    /// 星环给 <c>StationComponent.Init</c> 挂了一个后置补丁：
    /// <code>
    /// warperMaxCount = isStellar ? (drive ? (energyMax == 12GJ ? 50 : 0) : 0) : 0;
    /// </code>
    /// 也就是说它**按建站那一刻的 energyMax** 决定本站能不能装翘曲器。
    /// 我们的 energyMax 是运行期逐帧纠正的（老存档、探测晚到都会让它短暂不等于 12 GJ），
    /// 一旦那一刻被判成 0，之后再改 energyMax 也不会自动恢复 —— 表现就是
    /// 「站里放不进翘曲器、跨星系彻底不派船」。所以这里每帧补一次。
    /// </item>
    /// <item>
    /// <b>建造栏 / 制造页 / 科技号要主动避让</b>（<see cref="BuildSlotReserved"/> 等）。
    /// 星环的 <c>data/items_mod.json</c> 把格位写死在数据里（不走运行时扫描），
    /// 所以它那 30 个建造栏格、32 个制造页格、1900~1992 的科技号属于「预定席」。
    /// 我们的落位逻辑虽然也会扫 LDB 的实占，但**扫描结果取决于两个 mod 谁先注册**；
    /// 这里把星环的预定席做成静态表，任何时候扫描都跳过，顺序就不重要了。
    /// </item>
    /// <item>
    /// <b>熔岩海要按星环的「岩浆」物品算</b>（<see cref="HasMagma"/>）。
    /// 星环把熔岩主题的 <c>WaterItemId</c> 改成它的岩浆（6251），新星球上
    /// <c>planet.waterItemId</c> 就是 6251；但老存档 / 没装 GalacticScale 时仍是原版 <c>-1</c>，
    /// 本站的海洋配货只认 <c>&gt; 0</c>，于是熔岩星一个海洋格都配不出来 —— 这就是
    /// 「岩浆海抽不到」。见 <see cref="StationDrill.OceanItem"/>。
    /// </item>
    /// </list>
    ///
    /// 已知**不需要**处理的（排查过，结论记在这里，免得以后重复怀疑）：
    /// <list type="bullet">
    /// <item>
    /// 星环的 <c>LDBTool.Bind</c> 前缀（<c>return false</c>）和我们 0.9.16 那条是同一种做法，
    /// 都是「不让 CustomID.cfg 覆盖 proto.ID」，效果一致，不冲突。
    /// </item>
    /// <item>
    /// 星环的 <c>GridIndexExpand</c> 整段被注释掉了，制造窗口仍是原版 8×14，
    /// 所以我们的 <see cref="C.GridIndexOrbitalRing"/>（行 6 列 10）不会被裁掉。
    /// </item>
    /// <item>
    /// 星环的 <c>RematchLocalPairs</c> 前缀只拦「非矿脉采集器且运输机数为 0」的站；
    /// 本站 <c>stationMaxDroneCount = 200</c>，<c>workDroneDatas.Length &gt; 0</c>，不会被这条前缀拦。
    /// <b>但它的 Transpiler 是另一回事</b>：<c>ShouldLocalPairsRematch</c> 把所有
    /// <c>isStellar</c> 的站从「行星内配对」的候选里排掉（本意是让运输机只送太空电梯），
    /// 本站是星际站 → 会被排掉。因为它只拦**候选方**，所以表现成「先放塔（id 小）、
    /// 后放本站（id 大）→ 塔扫描时本站被跳过 → 永远不派无人机」，
    /// 反过来放就正常。豁免见 <see cref="Patch_LocalPairsIncludeOurs"/>。
    /// </item>
    /// <item>
    /// 星环的 <c>UpdateInputSlots / UpdateOutputSlots</c> Transpiler 只改原方法体；
    /// 本站走自己的 <c>UpdateInputSlots</c> 前缀并 <c>return false</c>，原方法体根本不执行。
    /// </item>
    /// <item>
    /// 星环的「共享储存」按钮挂在站体窗口 <c>(412,-50)</c>，但只对它的
    /// 深空物流港 / 太空物流港 / 太空电梯 <c>SetActive(true)</c>，本站一律隐藏。
    /// </item>
    /// </list>
    /// </summary>
    internal static class OrbitalRingCompat
    {
        /// <summary>装了星环。</summary>
        public static bool Present
        {
            get { return ModCompat.HasOrbitalRing; }
        }

        /// <summary>站内能量池应该用的上限（J）：有星环走它的判定线，否则走本站设计值。</summary>
        public static long EnergyAcc
        {
            get { return Present ? C.StarGateEnergyAcc : C.MaxEnergyAcc; }
        }

        /// <summary>面板 / 日志用的可读文本，例如「12 GJ」。</summary>
        public static string EnergyText
        {
            get { return (EnergyAcc / 1_000_000_000.0).ToString("0.#") + " GJ"; }
        }

        // ================= 预留位 =================

        /// <summary>
        /// 星环写死在 <c>data/items_mod.json</c> 里的 <c>BuildIndex</c>（建造栏「页×100+格」）。
        /// 共 30 个，覆盖它的全部建筑。608 = 超空间中继器基座 —— 和本站原设计的兜底值撞车，
        /// 这就是 <see cref="C.BuildIndexOrbitalRing"/> 存在的原因。
        /// </summary>
        private static readonly int[] ReservedBuildSlots =
        {
            103, 110, 122, 123, 124, 125, 126, 304, 321,
            404, 405, 406, 407, 408, 409,
            509, 523, 524, 525, 526, 527, 528, 530,
            604, 606, 607, 608, 610,
            805, 807, 809,
        };

        /// <summary>
        /// 星环写死的制造窗口格子（<c>GridIndex</c>，只取建筑页 2xxx）。
        /// 原版制造窗口是 8 行 × 14 列，越界会被 <c>UIReplicatorWindow.RefreshRecipeIcons</c>
        /// 静默丢弃，所以只列得出来的这些。
        /// </summary>
        private static readonly int[] ReservedGridCells =
        {
            2108, 2211,
            2405, 2409, 2411, 2501, 2502,
            2601, 2604, 2606, 2608, 2609, 2611, 2614,
            2701, 2702, 2703, 2705, 2706, 2707, 2708, 2709, 2710, 2711, 2712, 2714,
            2801, 2802, 2804, 2807, 2808, 2809,
        };

        /// <summary>
        /// 星环占用的科技号区间（实测 1900~1992 连续占用，只空 1905~1910、1918）。
        /// 我们的科技区间是 1900~1999，避开这一段后剩 1993~1999 可用（默认 1997）。
        /// 之所以按整段保留而不是逐号保留：星环的科技号会随版本增删，
        /// 逐号列一张表反而更容易过期；整段让开最省事，代价只是少 7 个候选号。
        /// </summary>
        public const int TechIdReservedLo = 1900;
        public const int TechIdReservedHi = 1992;

        private static HashSet<int> _buildSet;
        private static HashSet<int> _gridSet;

        private static HashSet<int> BuildSet
        {
            get { return _buildSet ?? (_buildSet = new HashSet<int>(ReservedBuildSlots)); }
        }

        private static HashSet<int> GridSet
        {
            get { return _gridSet ?? (_gridSet = new HashSet<int>(ReservedGridCells)); }
        }

        /// <summary>
        /// 这个建造栏格是不是星环的预定席。没装星环一律返回 false（不改变原行为）。
        /// </summary>
        public static bool BuildSlotReserved(int buildIndex)
        {
            return Present && buildIndex > 0 && BuildSet.Contains(buildIndex);
        }

        /// <summary>这个制造页格子是不是星环的预定席。</summary>
        public static bool GridCellReserved(int gridIndex)
        {
            return Present && gridIndex > 0 && GridSet.Contains(gridIndex);
        }

        /// <summary>这个科技号是不是星环占用的区间。</summary>
        public static bool TechIdReserved(int techId)
        {
            return Present && techId >= TechIdReservedLo && techId <= TechIdReservedHi;
        }

        /// <summary>星环预定的制造页格子（只读遍历用；不装星环时是空表）。</summary>
        public static IList<int> ReservedGridCellList
        {
            get { return Present ? (IList<int>)ReservedGridCells : Empty; }
        }

        /// <summary>星环预定的建造栏格（只读遍历用；不装星环时是空表）。</summary>
        public static IList<int> ReservedBuildSlotList
        {
            get { return Present ? (IList<int>)ReservedBuildSlots : Empty; }
        }

        private static readonly int[] Empty = new int[0];

        // ================= 熔岩海（岩浆） =================

        /// <summary>
        /// 星环的「岩浆」物品 id。写死在它的 <c>data/items_mod.json</c> 里：
        /// <c>{"ID": 6251, "Name": "岩浆", "Type": 1, "IsFluid": true, "StackSize": 100, ...}</c>。
        /// </summary>
        public const int MagmaItemId = 6251;

        private static int _magma = -1;

        /// <summary>
        /// 装了星环 **且** 它确实注册了「岩浆」物品（6251）。
        ///
        /// 星环在 <c>PreAddDataAction</c> 里跑 <c>ModifyPlanetThemeDataVanilla()</c>，
        /// 把熔岩主题（<c>theme.ID == 9</c>）的 <c>WaterItemId</c> 从原版的 <c>-1</c>
        /// 改成它的岩浆物品 —— 所以**新生成的**熔岩星球 <c>planet.waterItemId == 6251</c>，
        /// 原版抽水站（<c>MinerComponent</c> 的 Water 分支直接取 <c>planet.waterItemId</c>）
        /// 就能抽出岩浆。这就是「熔岩海」的来源。
        ///
        /// 但有两种情况星球上仍是原版的 <c>-1</c>：
        ///   ① 星球是在装星环之前生成的（主题改写只影响之后的 <c>PlanetGen</c>）；
        ///   ② 星环没装 GalacticScale 时，它的 <c>GameData.Import</c> 后置补丁不挂载，
        ///      老存档不会在每次读档时被纠正回来。
        /// 这两种情况原版语义是「只有海洋球体、没有可抽的液体」，本站如果不做映射，
        /// 熔岩星就永远配不出海洋格 —— 表现正是「岩浆海抽不到」。
        /// </summary>
        public static bool HasMagma
        {
            get
            {
                if (!Present)
                    return false;
                if (_magma >= 0)
                    return _magma > 0;
                // LDB 还没反序列化完（dataArray 为空）：**不缓存**，下次再问。
                // 这里如果缓存成「无」，岩浆海就永久失效了 —— 本站的 OceanItem 会一直返回 0。
                if (LDB.items == null || LDB.items.dataArray == null || LDB.items.dataArray.Length == 0)
                    return false;
                try
                {
                    _magma = LDB.items.Select(MagmaItemId) != null ? MagmaItemId : 0;
                    if (_magma > 0)
                        Plugin.Log.LogInfo("星环兼容: 已识别它的「岩浆」物品（id=" + MagmaItemId +
                                           "），熔岩海的海洋格按它配货");
                }
                catch
                {
                    _magma = 0;
                }
                return _magma > 0;
            }
        }

        // ================= 翘曲器 =================

        private static bool _loggedWarpers;

        /// <summary>
        /// 把 <c>warperMaxCount</c> 补回原版语义（星际站 + 已研究星际物流系统 = 50）。
        ///
        /// 触发条件收紧到「装了星环 + 能量池已经是 12 GJ」，因为只有这种站
        /// 在星环眼里才该有翘曲器；其余站一律不碰（免得把星环有意压掉的站又打开）。
        /// 只补不削：别的 mod 给得比 50 大就保留它的值。
        /// </summary>
        public static void EnsureWarpers(StationComponent sc)
        {
            if (!Present || sc == null || sc.id <= 0)
                return;
            if (sc.energyMax != C.StarGateEnergyAcc || !sc.isStellar)
                return;

            try
            {
                bool drive = GameMain.history != null && GameMain.history.logisticShipWarpDrive;
                int want = drive ? 50 : 0;
                if (sc.warperMaxCount >= want)
                    return;

                int was = sc.warperMaxCount;
                sc.warperMaxCount = want;

                if (!_loggedWarpers)
                {
                    _loggedWarpers = true;
                    Plugin.Log.LogInfo("星环兼容: 站 id=" + sc.id + " 的翘曲器上限 " + was +
                                       " → " + want +
                                       "（星环的 StationComponent.Init 后置补丁按建站那一刻的 energyMax 判定，" +
                                       "我们的能量池是运行期才对齐到 " + EnergyText + " 的，所以要补回来）");
                }
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("星环兼容: 补翘曲器上限失败（站 id=" + sc.id + "）: " + e.Message);
            }
        }

        // ================= 诊断 =================

        private static bool _logged;

        /// <summary>装星环时打一行「因此改用了什么」，出问题时不用猜。</summary>
        public static void LogState()
        {
            if (_logged || !Present)
                return;
            _logged = true;

            Plugin.Log.LogInfo("星环兼容: 能量池 " + EnergyText +
                               " · 建造栏 " + C.BuildIndexOrbitalRing +
                               "（让开它的 " + ReservedBuildSlots.Length + " 个预定格，含 608 超空间中继器基座）" +
                               " · 制造页 " + C.GridIndexOrbitalRing +
                               "（让开它的 " + ReservedGridCells.Length + " 个预定格）" +
                               " · 科技号避开 " + TechIdReservedLo + "~" + TechIdReservedHi +
                               "，本站用 " + C.TechId +
                               " · 熔岩海→岩浆(" + MagmaItemId + ")=" + (HasMagma ? "已识别" : "未找到该物品") +
                               " · 跨星系需带 ≥2 个空间翘曲器");
        }
    }
}
