using UnityEngine;

namespace LogisticsHub
{
    /// <summary>
    /// 「矿物利用」升级（原版 <c>TechProto.INFINITE_MINE_TECH_ID = 3606</c>）对本站钻孔的加成。
    ///
    /// 原版这条科技每升一级，在 <c>GameHistoryData.UnlockTechFunction</c> 里做两件事：
    ///   · case 20：<c>miningCostRate *= 0.94</c>   —— 每次采矿作业消耗的矿脉 -6%（<b>连乘，不是线性</b>）
    ///   · case 21：<c>miningSpeedScale += 0.10</c> —— 采矿速度 +10%（线性累加）
    /// （另外还会连带抬高「残骸产出倍率」，那是黑雾掉落，跟本站钻孔无关，不处理。）
    ///
    /// 0.9.18 之前本站是自己按等级现算的：速度 1+0.10×Lv、消耗 max(5%, 1-0.06×Lv)。
    /// 消耗那一条是错的 —— 原版是 0.94^Lv：Lv6 时 0.94^6 = 0.690，而不是 1-0.36 = 0.640；
    /// 等级越高差得越多（Lv20：原版 0.29，线性公式早就压到 5% 下限了）。
    /// 现在直接读存档里的两个累计值，天然跟原版、自由模式、别的 mod 的改动保持一致。
    ///
    /// 等级每 2 秒刷新一次（科技树是低频变化，没必要每帧读字典）。
    /// </summary>
    internal static class MiningTech
    {
        /// <summary>当前「矿物利用」等级。</summary>
        public static int Level { get; private set; }

        /// <summary>
        /// 原版采矿速度倍率 = <c>history.miningSpeedScale</c>（1 + 0.10 × 等级）。
        ///
        /// 【0.9.49】本站钻孔**不再**用它：采矿速度改成「台数」制
        /// （<see cref="C.MineMachineBase"/> + 每级 <see cref="C.MineMachinePerTechLevel"/> 台，
        /// 见 <c>StationMiner.MachineCount</c>），升一级就多一台拉满的原版大矿机，
        /// 而不是 +10%。这里只保留原值，供日志诊断（确认存档里的科技状态没被别的 mod 改坏）。
        /// </summary>
        public static float SpeedMul { get; private set; } = 1f;

        /// <summary>矿脉消耗倍率 = <c>history.miningCostRate</c>（0.94 ^ 等级）。</summary>
        public static float CostMul { get; private set; } = 1f;

        /// <summary>
        /// 能量武器伤害倍率 = <c>1 + Σ(C.EnergyWeaponSteps[1..等级])</c>（0.9.38 引入、0.9.55 改口径）。
        ///
        /// 绑的是原版科技「升级 → 能量武器伤害」：原版 TurretComponent 的
        /// Shoot_Laser / Shoot_Plasma / Shoot_LocalPlasma 三处都是 `damage × energyDamageScale`，
        /// 也就是说高频激光塔与磁化电浆炮在原版里本来就同吃这一条，本站的激光塔（基座 4 座）
        /// 与电浆炮（塔顶 18 座）照抄这一档。
        ///
        /// 【0.9.55 为什么不再直接乘存档里的 energyDamageScale】
        /// 这条科技**不是等额累加**：Lv1 +10%、Lv2 +10%、Lv3 +20%、Lv4 +30%、Lv5 +30%、
        /// Lv6 起每级 +20%。0.9.38~0.9.54 直接乘存档累计值、再用「(倍率−1)÷每级加成」
        /// 反推等级，两头都会错（玩家实测：面板 Lv3、伤害却是 +60%，按表应为 +40%）。
        /// 现在倍率只由**等级**查表得出，面板百分比 / 面板单发 / 实际开火三处同源。
        /// </summary>
        public static float EnergyWeaponMul { get; private set; } = 1f;

        /// <summary>
        /// 地热转换功率倍率（0.9.37）：<c>1 + 0.15 × 等级</c>，封顶
        /// <see cref="C.GeoTechMulMax"/>。
        ///
        /// 玩家要求「地热 6 MW 也要和矿物利用等级同步绑定」。地热功率 = 2 MW/强度 × 强度，
        /// 满强度 3.0 正好 6 MW；乘上这个倍率之后，Lv6 的满强度地热 = 11.4 MW、
        /// Lv20 到顶 24 MW —— 后期单靠打洞也能顶住一部分塔顶电浆炮的开销。
        /// 与采矿速度用同一条等级、同一套线性累加，存档里只有 <c>TechState</c> 一个真值。
        /// </summary>
        public static float GeoMul
        {
            get
            {
                float m = 1f + C.GeoTechPerLevel * Level;
                return m > C.GeoTechMulMax ? C.GeoTechMulMax : m;
            }
        }

        /// <summary>面板用：能量武器加成百分比（30 表示 +30%）。</summary>
        public static int WeaponPct
        {
            get { return Mathf.RoundToInt((EnergyWeaponMul - 1f) * 100f); }
        }

        // ================= 【0.9.55】能量武器科技：等级 ↔ 每级加成表 =================
        //
        // 玩家要求「检测当前 科技 → 升级 → 能量武器伤害 的等级，并把对应的增强加到攻击上」。
        //
        // 0.9.38 起伤害乘的是存档累计值 history.energyDamageScale；0.9.56 起又用
        // 「(倍率 − 1) ÷ 每级加成」把这个倍率反推成等级写进面板。两处都建立在一个
        // 错误假设上：**这条科技每级加的一样多**。实际原版给的是阶梯值
        // （见 C.EnergyWeaponSteps：Lv1 +10 / Lv2 +10 / Lv3 +20 / Lv4 +30 / Lv5 +30 / Lv6+ 每级 +20），
        // 于是：
        //   · 等级反推错 —— 面板写 Lv3，升级页其实是别的级数；
        //   · 百分比也不对 —— 玩家实测 Lv3 拿到 +60%，按表应该是 +40%。
        //
        // 现在改成「表就是唯一真值」：
        //   ① 等级 = max(科技存档里记的级数, 由累计倍率按表反推的级数)
        //      —— 前者保证和升级页一致，后者保证科技存档没同步时也不会少算；
        //   ② 倍率 = 1 + Σ(表[1..等级])
        //      —— 面板百分比、面板单发、实际开火三处读的都是它，天然同步。
        //
        // 存档累计值 energyDamageScale 不再参与计算，只写进日志做交叉校验
        // （它和表对不上时说明这个存档被别的 mod / 沙盒改过，日志会提示一次）。

        /// <summary>
        /// 当前「能量武器伤害」科技等级（0 = 一级没升）。
        /// 与升级页上的数字一致（= <c>TechState.curLevel − TechProto.Level</c>）。
        /// </summary>
        public static int EnergyTechLevel { get; private set; }

        /// <summary>该科技在 LDB 里的 ID（运行时扫 UnlockFunction = 62 得到，0 = 没找到）。</summary>
        public static int EnergyTechId { get; private set; }

        /// <summary>**当前等级这一级**的加成（Lv3 = 0.20），取自 <see cref="C.EnergyWeaponSteps"/>。</summary>
        public static float EnergyTechStep { get; private set; } = 0.1f;

        /// <summary>该科技的等级上限（原版 10000，只是日志诊断用）。</summary>
        public static int EnergyTechMaxLevel { get; private set; }

        /// <summary>TechState 里记的等级（curLevel − protoLevel），只用于和最终等级对账。</summary>
        public static int EnergyTechLevelRaw { get; private set; }

        /// <summary>
        /// 存档里的累计倍率 <c>history.energyDamageScale</c>（0.9.38~0.9.54 曾直接拿它当伤害倍率）。
        /// 0.9.55 起只做交叉校验：它和按表算出的倍率对不上时，日志会写明以表为准。
        /// </summary>
        public static float EnergyTechScale { get; private set; } = 1f;

        /// <summary>第 <paramref name="level"/> 级（1 基）这一级加多少；超出表尾一律按最后一档。</summary>
        public static float StepAt(int level)
        {
            int i = level - 1;
            if (i < 0)
                i = 0;
            if (i >= C.EnergyWeaponSteps.Length)
                i = C.EnergyWeaponSteps.Length - 1;
            return C.EnergyWeaponSteps[i];
        }

        /// <summary>等级 → 累计倍率：Lv0 = 1.00、Lv3 = 1.40、Lv6 = 2.20、Lv7 = 2.40 …（封顶 WeaponMulMax）。</summary>
        public static float MulForLevel(int level)
        {
            float m = 1f;
            for (int i = 1; i <= level; i++)
            {
                m += StepAt(i);
                if (m >= C.WeaponMulMax)
                    return C.WeaponMulMax;
            }
            return m;
        }

        /// <summary>
        /// 累计倍率 → 等级（<see cref="MulForLevel"/> 的逆运算）。
        /// 取「累计值不超过 mul」的最大级数，所以 1.6 会落到 Lv3（1.40 ≤ 1.6 &lt; 1.70）。
        /// </summary>
        public static int LevelForMul(float mul)
        {
            int lv = 0;
            float acc = 1f;
            while (lv < 9999)
            {
                float next = acc + StepAt(lv + 1);
                if (next > mul + 0.0005f)
                    break;
                acc = next;
                lv++;
            }
            return lv;
        }


        /// <summary>
        /// 自动采矿格的**每格**仓储容量（0.9.19）。跟「矿物利用」等级绑定：
        /// 科技研究完成（Lv0）= 2 万，每级 +3 万，Lv16 到顶 50 万（= <c>C.MaxItemCount</c>）。
        ///
        /// 为什么要跟这条科技绑：矿物利用本身就是「挖得少、挖得快」，等级越高矿脉越耐用；
        /// 顺带给仓储加容量，等于把「后期一船一船拉矿」的压力也一起缓解掉，
        /// 不用再单独做一条仓储科技。等级是原版存档里的真值，所以它和别的 mod 天然一致。
        /// </summary>
        public static int AutoCap
        {
            get
            {
                long v = (long)C.AutoCapBase + (long)C.AutoCapPerLevel * Level;
                return v > C.AutoCapMax ? C.AutoCapMax : (int)v;
            }
        }

        /// <summary>
        /// 自动采矿格的每格容量，叠加原版「科技附加仓储」（<c>remoteStationExtraStorage</c>），
        /// 但仍然不超过 <see cref="C.AutoCapMax"/> —— 上限就是原版卡槽的 50 万。
        /// </summary>
        public static int AutoSlotCap(int extra)
        {
            long v = (long)AutoCap + (extra > 0 ? extra : 0);
            return v > C.AutoCapMax ? C.AutoCapMax : (int)v;
        }

        /// <summary>0.9.28：这条科技是否已解锁（面板用来区分「未解锁」与「Lv0」）。</summary>
        public static bool Unlocked { get; private set; }

        private static float _next;
        private static bool _logged;
        private static bool _errLogged;

        // ---- 能量武器科技（运行时从 LDB 扫出来，不写死 techId）----
        /// <summary>UnlockTechFunction 里「能量武器伤害」那一条：<c>energyDamageScale += value</c>。</summary>
        private const int EnergyFunc = 62;
        /// <summary>
        /// 无限科技（出现在「升级」页、可以无限点）的 MaxLevel 远大于普通科技。
        /// 原版 3606 与能量武器都是 10000，这里取 100 作分界 ——
        /// 一次性科技也配了 62 的话（比如某个 +10% 的普通研究）不能被当成等级来源。
        /// </summary>
        private const int InfiniteMaxLevel = 100;

        /// <summary>所有 UnlockFunction 含 62 的无限科技 ID（原版一条，装了别的 mod 可能多条）。</summary>
        private static int[] _energyIds;
        private static bool _energyTechMissing;
        private static bool _energyTechMismatchLogged;

        /// <summary>
        /// 扫 <c>LDB.techs</c> 收集所有「UnlockFunction 含 62、且 MaxLevel 很大」的科技。
        ///
        /// 不写死 techId 的原因和 0.9.38 一样：只认原版数据里的字段，换语言 / 别的 mod
        /// 改了数值都能跟上。**收集全部而不是取第一条**是 0.9.55 的修正 —— 装了别的 mod
        /// （创世之书等）时表里可能有好几条带 62 的科技，取第一条会绑到错的那条上，
        /// 等级自然对不上（玩家实测：面板 Lv3、伤害却是 +60%）。
        /// 具体用哪一条在 <see cref="Refresh"/> 里按「谁的数据最贴合存档累计值」挑。
        /// </summary>
        private static void FindEnergyTechs()
        {
            try
            {
                TechProto[] ta = LDB.techs.dataArray;
                if (ta == null)
                    return;                       // LDB 还没就绪：下次刷新再扫

                var ids = new System.Collections.Generic.List<int>();
                for (int i = 0; i < ta.Length; i++)
                {
                    TechProto p = ta[i];
                    if (p == null || p.UnlockFunctions == null)
                        continue;
                    if (p.MaxLevel < InfiniteMaxLevel)
                        continue;

                    for (int j = 0; j < p.UnlockFunctions.Length; j++)
                    {
                        if (p.UnlockFunctions[j] == EnergyFunc)
                        {
                            ids.Add(p.ID);
                            break;
                        }
                    }
                }

                if (ids.Count == 0)
                {
                    _energyTechMissing = true;     // 这份 LDB 里确实没有：别再每 2 s 扫一遍
                    Plugin.Log.LogWarning("能量武器科技: LDB 里没找到 UnlockFunction=62 的无限科技，" +
                                          "等级按存档累计倍率反推");
                    return;
                }

                _energyIds = ids.ToArray();
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogError("能量武器科技扫描失败（等级改为倍率反推）: " + e);
            }
        }

        /// <summary>节流刷新；第一次调用一定刷新。</summary>
        public static void Refresh(float now)
        {
            if (_logged && now < _next)
                return;
            _next = now + 2f;

            int lv = 0;
            bool read = false;
            bool unlocked = false;
            float spd = 1f, cost = 1f;
            // 0.9.38：能量武器倍率（原版「能量武器伤害」升级的累计值，初始 1.00）
            float energy = 1f;
            int cur = 0, maxLv = 0, baseLv = 0, lvTech = 0, lvBySpeed = 0;
            // 0.9.56：能量武器科技（升级页那条无限科技）的检测结果
            int eId = 0, eMaxLv = 0, eRawLv = 0, eCur = 0, eBase = 0;
            float eStep = 0.1f;

            try
            {
                var h = GameMain.history;
                if (h != null)
                {
                    // 【0.9.27 修正等级口径】不能直接用 curLevel —— 它的初值是
                    // `TechProto.Level`，不是 0：`GameHistoryData.Init` 里写着
                    //     new TechState(..., dataArray[j].Level, dataArray[j].MaxLevel, ...)
                    // 矿物利用（3606）的 Level 是 6（它在科技树上的层位），于是
                    // 一级都没升的存档读出来也是 Lv6 —— 和「升级」页显示的等级、
                    // 以及 miningSpeedScale×1.00 完全对不上（用户 0.9.26 截图：
                    // 面板写着 Lv6，右边却是 速度×1.00 耗矿×1.000）。
                    //
                    // 【0.9.28】用户反馈「科技页已解锁，面板还写未研究」。现在改成：
                    //   ① lvTech    = curLevel - baseLevel —— **权威值**，原版自己也是这么算的
                    //      （GameScenario 的 ABN_VeinsUtil 反作弊检查：curLevel - techProto.Level
                    //       + (unlocked ? 1 : 0)，再按级累加 miningCostRate / miningSpeedScale）；
                    //   ② lvBySpeed = round((miningSpeedScale - 1) / 0.1) —— 实际生效的级数；
                    //   ③ 两者相等时用 ①；差超过 1 级说明科技数据与效果确实不同步
                    //      （别的 mod 改了倍率 / 存档迁移），这时以实际生效值 ② 为准。
                    // 这样科技页显示 Lv1，面板也是 Lv1，不会再「已解锁却写未研究」。
                    TechProto tp = LDB.techs.Select(C.MineralTechId);
                    baseLv = tp != null ? tp.Level : 0;

                    TechState ts = h.TechState(C.MineralTechId);
                    cur = ts.curLevel;
                    maxLv = ts.maxLevel;
                    unlocked = ts.unlocked;

                    lvTech = cur - baseLv;
                    if (unlocked && lvTech < 1)
                        lvTech = 1;             // 满级解锁但 curLevel 未跨基线
                    if (lvTech < 0)
                        lvTech = 0;

                    spd = h.miningSpeedScale;
                    cost = h.miningCostRate;
                    // 0.9.38：能量武器伤害倍率（存档累计值）。0.9.55 起它只做交叉校验，
                    // 真正的倍率按 C.EnergyWeaponSteps 那张表从等级算出来。
                    energy = h.energyDamageScale;

                    lvBySpeed = Mathf.RoundToInt((spd - 1f) / C.MineTechSpeedPer);
                    if (lvBySpeed < 0)
                        lvBySpeed = 0;

                    // 【0.9.84】取两者较大值，不再「差超过 1 级才采信倍率」。
                    //
                    // 实机日志（0.9.83）：
                    //   采矿科技: 矿物利用 Lv3 … [curLevel=6 protoLevel=6 lvTech=0 lvBySpeed=3 spd=1.300]
                    // 这个存档里 TechState.curLevel 一直停在基线 6（科技页已经升到 Lv3，
                    // miningSpeedScale 也确实涨到 1.30），于是 lvTech 恒为 0。
                    // 旧判据是 `|lvTech − lvBySpeed| > 1` 才改用倍率：
                    //   Lv1：差 1 → 不触发 → lv = 0  ← 玩家反馈的「Lv1 没有效果」
                    //   Lv2：差 2 → 触发   → lv = 2
                    //   Lv3：差 3 → 触发   → lv = 3
                    // 也就是说恰好只有第 1 级被吃掉。
                    // 现在无条件取 max：倍率是「实际生效了几级」，科技页记账是「点了几个」，
                    // 两边哪个大就以哪个为准 —— 少记（curLevel 不同步）和多记（沙盒改倍率）都不会漏。
                    lv = lvTech > lvBySpeed ? lvTech : lvBySpeed;

                    // ---- 0.9.55：检测「科技 → 升级 → 能量武器伤害」这条无限科技 ----
                    // LDB 是静态数据，扫到一次就缓存候选 ID，之后每轮只读 TechState。
                    if (_energyIds == null && !_energyTechMissing)
                        FindEnergyTechs();

                    if (_energyIds != null)
                    {
                        // 装了别的 mod 时可能有多条带 62 的科技，这里按「谁自己的数据最贴合
                        // 存档累计值」挑一条：1 + 自己的每级加成 × 自己的级数 ≈ energyDamageScale。
                        // 原版那条永远能对上（它就是往这个字段里累加的），别的 mod 的假科技对不上。
                        float bestFit = float.MaxValue;
                        for (int i = 0; i < _energyIds.Length; i++)
                        {
                            int id = _energyIds[i];
                            TechProto p = LDB.techs.Select(id);
                            TechState ets0 = h.TechState(id);
                            int lv0 = ets0.curLevel - (p != null ? p.Level : 0);
                            if (lv0 < 0)
                                lv0 = 0;

                            float st = 0.1f;
                            if (p != null && p.UnlockValues != null && p.UnlockFunctions != null)
                            {
                                for (int j = 0; j < p.UnlockFunctions.Length; j++)
                                {
                                    if (p.UnlockFunctions[j] == EnergyFunc && j < p.UnlockValues.Length)
                                    {
                                        double v = p.UnlockValues[j];
                                        st = (v > 0.0001 && v < 10.0) ? (float)v : 0.1f;
                                        break;
                                    }
                                }
                            }

                            // 只有明显更贴合才换（等值时保留先扫到的那条 —— 候选按 ID 升序，
                            // 原版科技 ID 比后加的 mod 科技小，等于「原版优先」）。
                            float fit = Mathf.Abs(1f + st * lv0 - energy);
                            if (fit < bestFit - 0.0005f)
                            {
                                bestFit = fit;
                                eId = id;
                                eBase = p != null ? p.Level : 0;
                                eCur = ets0.curLevel;
                                eMaxLv = ets0.maxLevel;
                                eRawLv = lv0;
                                eStep = st;
                            }
                        }
                    }

                    read = true;
                }
            }
            catch (System.Exception e)
            {
                if (!_errLogged)
                {
                    _errLogged = true;
                    Plugin.Log.LogError("采矿科技读取失败（本次按未解锁处理，等级会一直显示未研究）: " + e);
                }
            }

            // 读不到存档（还没进游戏）时按同口径算一份兜底值：速度 1+0.1×lv、消耗 0.94^lv
            if (!read)
            {
                spd = 1f + C.MineTechSpeedPer * lv;
                cost = Mathf.Pow(1f - C.MineTechCostPer, lv);
            }

            if (spd < 0.01f)
                spd = 1f;
            if (cost < 0f)
                cost = 0f;
            // 兜底：没解锁时存档里就是 1.00；有 mod 把它改小也按 1.00 算（别让武器反而变弱），
            // 上限只为防 int 溢出。
            if (energy < 1f)
                energy = 1f;
            if (energy > C.WeaponMulMax)
                energy = C.WeaponMulMax;

            // ---- 0.9.55：等级 ↔ 加成，一律按 C.EnergyWeaponSteps 那张表 ----
            // 等级取两者较大值：
            //   ① eRawLv        = TechState.curLevel − TechProto.Level —— 升级页上的数字；
            //   ② LevelForMul() = 存档累计倍率按表反推的级数 —— 实际叠了几层。
            // ① 保证面板和升级页一致；② 保证科技存档没同步（0.9.84 那种 curLevel 卡在基线）
            // 时也不会少算。两者相等是常态，不等说明这个存档的数据被改过，日志里会写清楚。
            int eLvScale = LevelForMul(energy);
            int eLv = eRawLv > eLvScale ? eRawLv : eLvScale;
            if (eLv < 0)
                eLv = 0;
            // 存档里的原值留一份做日志对账，之后 energy 会被表算出来的倍率覆盖。
            float energyRaw = energy;
            // 伤害倍率 = 表(等级)，和面板百分比、面板单发同一个数。
            energy = MulForLevel(eLv);
            eStep = StepAt(eLv);

            bool first = !_logged;
            bool changed = lv != Level || first;
            bool mulChanged = Mathf.Abs(energy - EnergyWeaponMul) > 0.0005f || first;
            bool eLvChanged = eLv != EnergyTechLevel || first;
            Level = lv;
            // 对无限科技（3606）来说 `TechState.unlocked` 只有升到满级才是 true，
            // 所以「已解锁」要再加上「已经升过至少一级」这一条 —— 面板用它区分
            // 「未解锁」与「已解锁但还没升」。
            Unlocked = unlocked || lv > 0;
            SpeedMul = spd;
            CostMul = cost;
            EnergyWeaponMul = energy;
            EnergyTechLevel = eLv;
            EnergyTechId = eId;
            EnergyTechStep = eStep;
            EnergyTechMaxLevel = eMaxLv;
            EnergyTechLevelRaw = eRawLv;
            EnergyTechScale = energyRaw;
            _logged = true;

            if (changed)
            {
                Plugin.Log.LogInfo("采矿科技: 矿物利用 Lv" + lv +
                                   " → " + StationMiner.MachineCount() + " 台矿机（×" +
                                   StationMiner.MachineSpeedFactor().ToString("0.00") + "）" +
                                   " 耗电 " + StationMiner.MachinePowerMwMax().ToString("0") + " MW（满地热）" +
                                   " 核电 " + StationNuclear.PowerMw.ToString("0") + " MW" +
                                   " 耗矿 ×" + cost.ToString("0.000") +
                                   "（" + (cost * 100f).ToString("0.#") + "%）" +
                                   " 地热 ×" + GeoMul.ToString("0.00") +
                                   " 自动格容量 " + AutoCap +
                                   "　[诊断 id=" + C.MineralTechId +
                                   " curLevel=" + cur + " maxLevel=" + maxLv +
                                   " protoLevel=" + baseLv + " unlocked=" + unlocked +
                                   " lvTech=" + lvTech + " lvBySpeed=" + lvBySpeed +
                                   " spd=" + spd.ToString("0.000") + "]");
            }
            // 0.9.38：能量武器单独一行 —— 它跟矿物利用是两条完全不同的科技，
            // 混在「采矿科技」那行里会让人以为升级 3606 也能提伤害。
            // 0.9.55：等级 / 百分比 / 单发三处同源（C.EnergyWeaponSteps 那张表），
            // 并把存档累计值一起打出来，方便对照「表 vs 存档」有没有被别的 mod 改过。
            if (mulChanged || eLvChanged)
            {
                // 0.9.45：和面板/实际开火同口径 —— 再乘一层玩家配置 Turret/DamageMul。
                Plugin.Log.LogInfo("能量武器: 科技 Lv" + eLv +
                                   (eId > 0 ? "（id=" + eId + "）" : "（id 未找到）") +
                                   " ×" + energy.ToString("0.00") +
                                   "（「升级 → 能量武器伤害」阶梯加成：Lv1~2 各 +10%，Lv3 +20%，" +
                                   "Lv4~5 各 +30%，Lv6 起每级 +20%；本级 +" +
                                   (eStep * 100f).ToString("0.#") + "%）" +
                                   (Mathf.Abs(Plugin.DamageMul - 1f) > 0.001f
                                       ? " × 配置 " + Plugin.DamageMul.ToString("0.00")
                                       : "") +
                                   " → 激光单发 " +
                                   Mathf.RoundToInt(C.TurretDamage * energy * Plugin.DamageMul) +
                                   " · 电浆单发 " +
                                   Mathf.RoundToInt(C.TurretDamageSpace * energy * Plugin.DamageMul) +
                                   "　[等级来源 techStateLv=" + eRawLv +
                                   " 倍率反推Lv=" + eLvScale +
                                   " 存档 energyDamageScale=" + energyRaw.ToString("0.000") +
                                   " curLevel=" + eCur + " protoLevel=" + eBase +
                                   " maxLevel=" + eMaxLv + "]");
                // 表算出来的倍率和存档累计值对不上：说清楚以谁为准（面板/伤害按表）。
                if (Mathf.Abs(energy - energyRaw) > 0.02f && !_energyTechMismatchLogged)
                {
                    _energyTechMismatchLogged = true;
                    Plugin.Log.LogWarning("能量武器: 存档累计值（×" + energyRaw.ToString("0.000") +
                                          "）与按等级查表算出的倍率（×" + energy.ToString("0.00") +
                                          "，Lv" + eLv + "）不一致 —— 面板/伤害一律按**等级**算，" +
                                          "这个存档的科技数据可能被别的 mod / 沙盒改过");
                }
            }
        }
    }
}
