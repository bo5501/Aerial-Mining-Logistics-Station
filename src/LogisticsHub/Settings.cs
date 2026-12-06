using System;
using BepInEx.Configuration;

namespace LogisticsHub
{
    /// <summary>
    /// 【0.9.54】全部可调参数的唯一入口。
    ///
    /// <para>
    /// BepInEx 会把这里 <c>Bind</c> 的每一项写进
    /// <c>BepInEx/config/com.psd.logisticshub.cfg</c>。r2modman 的 **Config editor**
    /// 读的就是这个文件：左侧按 section 分组，右侧逐项显示 key + 下面这段中文说明，
    /// 改完保存、重启游戏即可生效（少数进档时才读的参数，改完要重进存档）。
    /// </para>
    ///
    /// <para>
    /// 三条约定：
    /// ① 每一项的说明第一行都写成 <c>【中文名】…</c>，因为 r2modman 只显示 key 名
    ///    （Radius / MaxShips 这种英文），中文名放在说明首行玩家才看得懂；
    /// ② 数值一律带 <see cref="AcceptableValueRange{T}"/>，BepInEx 会把
    ///    <c># Acceptable value range: From 1 to 50</c> 写进 cfg，玩家一眼知道边界；
    ///    同时这里再做一次夹取，手改文件填了越界值也不会把玩法搞崩；
    /// ③ 任何一项读取失败都只回退到默认值并打一行警告，**绝不抛异常** ——
    ///    配置写错不该让整个 mod 加载不起来。
    /// </para>
    ///
    /// <para>
    /// 默认值全部取自 <see cref="Def"/> 里对 <see cref="C"/> 的编译期快照，
    /// 所以「没改配置」和「没有这个功能」的行为完全一致，说明文字里的数字也不会
    /// 因为玩家改过配置而漂移。
    /// </para>
    /// </summary>
    internal static class Settings
    {
        /// <summary>已成功读取的项数（只用于启动日志）。</summary>
        public static int Count { get; private set; }

        /// <summary>配置文件路径（给日志 / 面板提示用）。</summary>
        public static string FilePath { get; private set; }

        public static void Load(ConfigFile cfg)
        {
            if (cfg == null)
            {
                Warn("Settings.Load", "ConfigFile 为空，全部按默认值运行");
                return;
            }

            FilePath = cfg.ConfigFilePath;
            Count = 0;

            LoadMining(cfg);
            LoadLogistics(cfg);
            LoadPower(cfg);
            LoadTurret(cfg);
            LoadEmp(cfg);
            LoadPurge(cfg);
            LoadRepair(cfg);
            LoadFusion(cfg);
            LoadGas(cfg);
            LoadPanel(cfg);
            LoadCompat(cfg);
            LoadBody(cfg);
            LoadAdvanced(cfg);

            if (Plugin.Log != null)
            {
                Plugin.Log.LogInfo("配置: 已读取 " + Count + " 项 → " + FilePath);
                Plugin.Log.LogInfo("配置: r2modman → Settings → Config editor 里可以直接改（改完重启游戏）");
            }
        }

        // ==================== 采矿 ====================

        private static void LoadMining(ConfigFile c)
        {
            const string S = "Mining";

            C.EnableSurfaceMining = Bool(c, S, "Enable", Def.EnableSurfaceMining,
                "【启用采矿】false = 本站只做物流，不钻孔采矿（已采出的矿照常发货）。\n" +
                "关掉后塔顶大气吸收、核电、炮塔仍然工作。");

            C.MineRadius = Float(c, S, "Radius", Def.MineRadius, 5f, 300f,
                "【采矿半径】单位：米，默认 " + Fmt(Def.MineRadius) + "。\n" +
                "半径内的矿脉全部纳入开采；半径外只补「每种矿物最近的一条」，\n" +
                "保证站在空地上建站也能配出矿来。\n" +
                "调大 = 一座站能吃到更多矿脉（小心和相邻站点抢同一片矿区）。");

            C.MinePeriod = Float(c, S, "Period", Def.MinePeriod, 0.1f, 10f,
                "【结算周期】单位：秒，默认 " + Fmt(Def.MinePeriod) + "。\n" +
                "每隔这么久结算一轮产量。调大不会减少总产量，只是把出矿「攒成大块」；\n" +
                "调小则面板数字跳得更勤，但每帧计算量会略增。一般不用动。");

            C.MineMachineBase = Int(c, S, "MachinesBase", Def.MineMachineBase, 0, 64,
                "【基础矿机台数】默认 " + Def.MineMachineBase + " 台。\n" +
                "1 台 = 原版大型采矿机拉满 300%、覆盖 12 条矿脉 = 36 个/秒。\n" +
                "本站总台数 = 本项 + 矿物利用等级 × MachinesPerTechLevel。\n" +
                "默认 Lv0 的 " + Def.MineMachineBase + " 台 = 108 个/秒（6480 个/分）。填 0 = 一级不升时完全不产矿。");

            C.MineMachinePerTechLevel = Int(c, S, "MachinesPerTechLevel", Def.MineMachinePerTechLevel, 0, 32,
                "【每级矿物利用 +几台】默认 " + Def.MineMachinePerTechLevel + " 台。\n" +
                "「矿物利用」每升 1 级就多这么多台满速矿机，同时按比例多耗电。\n" +
                "填 0 = 科技只提升每格容量和地热，不再增加采矿量。");

            C.MineBaseVeinPerSec = Float(c, S, "VeinPerSec", Def.MineBaseVeinPerSec, 0.01f, 100f,
                "【单矿脉基准产量】单位：个/秒，默认 " + Fmt(Def.MineBaseVeinPerSec) + "。\n" +
                "= 原版大型采矿机每分每矿脉 60 个。改这一条等于整体改采矿倍率：\n" +
                "填 2 = 全部产量翻倍（不额外耗电）；填 0.5 = 减半。\n" +
                "想「轻松一点」建议调这里，而不是改台数 —— 台数会连带改变耗电和面板读数。");

            C.MinePerKindFull = Bool(c, S, "PerKindFullSpeed", Def.MinePerKindFull,
                "【多种矿物分配】默认开启。\n" +
                "开启 = 每种矿物都按全额速度采集：面板「每秒 N 个」是每种各自的额度，\n" +
                "10 种矿就是每种都跑满 N 个/s，总产出 = N × 种数，额度互不挤占\n" +
                "（某种矿满仓也只影响它自己，其它矿照常满速）。\n" +
                "关闭 = 总量平分（0.9.55 及以前的老行为）：N 个/s 摊给所有种类，\n" +
                "每种只能拿到 N ÷ 种数。\n" +
                "注意：开启后采矿耗电也会随种数增长（比例见下一项 KindPowerPercent）。");

            C.KindPowerPercent = Float(c, S, "KindPowerPercent", Def.KindPowerPercent, 0f, 100f,
                "【每种吃满的耗电比例】单位：%，默认 " + Fmt(Def.KindPowerPercent) + "。\n" +
                "「PerKindFullSpeed 开启」时采矿耗电随种数增长的比例，\n" +
                "总耗电 = 单种耗电 × (1 + (种数−1) × 本项÷100)：\n" +
                "30 = 默认档（13 种 ≈ 单种 × 4.6 倍）；100 = 完全对齐产出（单种 × 种数）；\n" +
                "0 = 不加电（0.9.56 的行为）。\n" +
                "电力跟不上时采矿会按供电比例自动限速，面板标「限流」。");

            C.GeoMineBoostMax = Float(c, S, "GeoBoostMax", Def.GeoMineBoostMax, 1f, 20f,
                "【地热加成上限】默认 ×" + Fmt(Def.GeoMineBoostMax) + "。\n" +
                "站址地热强度越高，钻孔采矿越快，最多快到这个倍数（强度 3.0 的熔岩区拉满）。\n" +
                "填 1 = 地热完全不影响采矿速度。");

            Plugin.MinePowerMw = Float(c, S, "PowerPerMachineMw", Def.MinePowerMw, 0f, 1000f,
                "【每台矿机耗电】单位：MW，默认 " + Fmt(Def.MinePowerMw) + "。\n" +
                "= 原版大型采矿机 300% 的标称功率。总耗电 = 台数 × 本项，从站内电池扣，\n" +
                "不够就按比例降速。觉得后期太吃电就调小；填 0 = 采矿不耗电。");

            C.AutoCapBase = Int(c, S, "AutoCapBase", Def.AutoCapBase, 1000, 500000,
                "【自动矿格基础容量】默认 " + Def.AutoCapBase + " 个/格（矿物利用 Lv0）。\n" +
                "右列自动采矿格每格的仓储上限，随「矿物利用」等级线性上涨（见下一项），\n" +
                "最高不超过原版卡槽上限 50 万。填大 = 一格能存更多，减少运力压力。");

            C.AutoCapPerLevel = Int(c, S, "AutoCapPerLevel", Def.AutoCapPerLevel, 0, 500000,
                "【每级矿物利用 +容量】默认 " + Def.AutoCapPerLevel + " 个/格。\n" +
                "每格容量 = AutoCapBase + 本项 × 矿物利用等级，到 50 万封顶（Lv16 左右）。\n" +
                "填 0 = 容量固定为 AutoCapBase，不随科技增长。");
        }

        // ==================== 物流 ====================

        private static void LoadLogistics(ConfigFile c)
        {
            const string S = "Logistics";

            C.MaxShips = Int(c, S, "MaxShips", Def.MaxShips, 1, 50,
                "【星际货船数】默认 " + Def.MaxShips + " 艘（上下两层泊位各 25）。\n" +
                "上限 50：塔顶停靠环只有 50 个泊位（原版 idleShipIndices 是 ulong 位图，也最多 64）。\n" +
                "调小只会少用几个泊位，不影响建筑外观。改完需要重建这座站才生效。");

            C.MaxDrones = Int(c, S, "MaxDrones", Def.MaxDrones, 0, 1000,
                "【运输机数量】默认 " + Def.MaxDrones + " 架（原版物流塔上限 100）。\n" +
                "行星内送货用。调大能缓解「行星内运力不足」，但每架都要占一点性能。\n" +
                "改完需要重建这座站才生效。");

            C.MaxEnergyAcc = (long)(Float(c, S, "EnergyCapacityGj", Def.MaxEnergyAcc / 1e9f, 0.5f, 1000f,
                "【站内电池容量】单位：GJ，默认 " + Fmt(Def.MaxEnergyAcc / 1e9f) + " GJ。\n" +
                "货船起飞、无人机派单、炮塔开火、采矿都从这一个池子里扣。\n" +
                "★ 装了「星环」时本项无效 —— 星环的星门要求能量池恰好 12 GJ 才准跨星系翘曲，\n" +
                "  检测到星环会自动压到 12 GJ。\n" +
                "老存档里的站会在进档后自动纠正到这个值，不用重建。") * 1e9);

            C.LogiEnergyFloor = (long)(Float(c, S, "EnergyFloorMj", Def.LogiEnergyFloor / 1e6f, 0f, 5000f,
                "【物流保底电量】单位：MJ，默认 " + Fmt(Def.LogiEnergyFloor / 1e6f) + " MJ。\n" +
                "采矿最多把站内电池吃到「只剩这么多」，剩下的电专门留给派船 / 派无人机。\n" +
                "原版要 >0.8 MJ 才起飞无人机、>6 MJ 才派货船；调成 0 会出现\n" +
                "「矿堆满了却一架都飞不起来」。运力吃紧就调大（例如 50）。") * 1e6);
        }

        // ==================== 电力（地热） ====================

        private static void LoadPower(ConfigFile c)
        {
            const string S = "Power";

            C.GeoPowerPerSec = Float(c, S, "GeoPowerMwPerIntensity", Def.GeoPowerPerSec / 1e6f, 0f, 200f,
                "【地热发电系数】单位：MW / 每 1.0 地热强度，默认 " +
                Fmt(Def.GeoPowerPerSec / 1e6f) + "。\n" +
                "发电功率 = 本项 × 地热强度（约 0.55~3.0）× 矿物利用倍率，直接充进站内电池。\n" +
                "满强度 3.0 时默认 = 30 MW；填 0 = 地热不发电（必须接电网）。") * 1e6f;

            C.GeoTechPerLevel = Float(c, S, "GeoPerTechLevel", Def.GeoTechPerLevel, 0f, 1f,
                "【地热每级加成】默认 +" + Fmt(Def.GeoTechPerLevel * 100f) + "% / 级矿物利用。\n" +
                "倍率 = 1 + 本项 × 等级，上限 ×4（Lv20 到顶）。填 0 = 地热不随科技增长。");

            C.GeoSelfPowerMin = Float(c, S, "GeoSelfPowerMin", Def.GeoSelfPowerMin, 0f, 3f,
                "【脱网自持门槛】默认 " + Fmt(Def.GeoSelfPowerMin) + "。\n" +
                "站址地热强度达到这个值，本站可以不接电网自己运转（面板显示「地热自持」）。\n" +
                "调低 = 更多地方能脱网；调高 = 必须找到真正的热点。");
        }

        // ==================== 炮塔 ====================

        private static void LoadTurret(ConfigFile c)
        {
            const string S = "Turret";

            Plugin.AttackRelay = Bool(c, S, "AttackRelay", false,
                "【打不打中继站】默认 false。\n" +
                "塔顶电浆炮是否主动攻击黑雾「中继站」（上层空域目标）。\n" +
                "与原版磁化电浆炮一致：打中继站会快速拉高母巢威胁，可能引来整巢报复。\n" +
                "开启后中继站进入塔顶射程就会被锁定。");

            Plugin.DamageMul = Float(c, S, "DamageMul", 1f, 0.1f, 20f,
                "【伤害总倍率】默认 1.0，基座激光与塔顶电浆都乘这一条。\n" +
                "基础值：激光单发 " + Def.TurretDamage + " / 间隔 " + Fmt(Def.TurretFireInterval) +
                "s，电浆单发 " + Def.TurretDamageSpace + " / 间隔 " + Fmt(Def.TurretFireIntervalSpace) +
                "s，\n再乘原版「能量武器伤害」升级倍率（阶梯：Lv1~2 各 +10%、Lv3 +20%、\n" +
                "Lv4~5 各 +30%、Lv6 起每级 +20%）。\n" +
                "填 2.0 = 在这之上再翻倍。只影响伤害，不改每发耗电。");

            C.TurretDamage = Int(c, S, "LaserDamage", Def.TurretDamage, 0, 1000000,
                "【基座激光单发伤害】默认 " + Def.TurretDamage + "（对地）。\n" +
                "实际伤害 = 本项 × 能量武器升级倍率 × DamageMul。\n" +
                "4 座基座激光、间隔 " + Fmt(Def.TurretFireInterval) + " s，改这一条最直观。");

            C.TurretFireInterval = Float(c, S, "LaserInterval", Def.TurretFireInterval, 0.02f, 10f,
                "【基座激光射击间隔】单位：秒，默认 " + Fmt(Def.TurretFireInterval) + "。\n" +
                "越小打得越快，但耗电同步上升（每发固定扣 LaserEnergyMj）。\n" +
                "供电不足时会自动降速，所以调太小并不会真的变强。");

            C.LaserShotEnergy = (long)(Float(c, S, "LaserEnergyMj", Def.LaserShotEnergy / 1e6f, 0f, 1000f,
                "【基座激光每发耗电】单位：MJ，默认 " + Fmt(Def.LaserShotEnergy / 1e6f) + " MJ。\n" +
                "从站内电池扣。4 座满速 ≈ " +
                Fmt(4f / Def.TurretFireInterval * Def.LaserShotEnergy / 1e6f) + " MW。\n" +
                "填 0 = 激光不耗电（纯收益，会明显变强）。") * 1e6);

            C.TurretDamageSpace = Int(c, S, "PlasmaDamage", Def.TurretDamageSpace, 0, 1000000,
                "【塔顶电浆单发伤害】默认 " + Def.TurretDamageSpace + "（对空 / 太空）。\n" +
                "打小兵会大量溢出伤害，塔顶的定位是重炮：打舰队、打母巢。\n" +
                "清小兵请靠基座激光。");

            C.TurretFireIntervalSpace = Float(c, S, "PlasmaInterval", Def.TurretFireIntervalSpace, 0.05f, 30f,
                "【塔顶电浆射击间隔】单位：秒，默认 " + Fmt(Def.TurretFireIntervalSpace) + "。\n" +
                "塔顶按功率降速，单纯调快只会更快抽干电池、实际 DPS 不一定涨。");

            C.PlasmaShotEnergy = (long)(Float(c, S, "PlasmaEnergyMj", Def.PlasmaShotEnergy / 1e6f, 0f, 1000f,
                "【塔顶电浆每发耗电】单位：MJ，默认 " + Fmt(Def.PlasmaShotEnergy / 1e6f) + " MJ。\n" +
                "18 座满速 ≈ " +
                Fmt(C.PlasmaTopCount / Def.TurretFireIntervalSpace * Def.PlasmaShotEnergy / 1e6f) + " MW。\n" +
                "填 0 = 电浆不耗电。") * 1e6);

            C.TurretRangeScale = Float(c, S, "RangeScale", Def.TurretRangeScale, 1f, 20f,
                "【塔顶对空射程倍率】默认 ×" + Fmt(Def.TurretRangeScale) + "。\n" +
                "塔顶电浆对「行星本地空中目标」的射程 = 原版 140 m × 本项（默认 490 m）。\n" +
                "基座激光的地面警戒圈不走这条（固定 = 外壳 43 + 原版 40 = 83 m）。");
        }

        // ==================== 电磁波干扰带 ====================

        private static void LoadEmp(ConfigFile c)
        {
            const string S = "Emp";

            Plugin.EmpDamage = Float(c, S, "Damage", Def.EmpDamage, 0f, 200000f,
                "【干扰带每发伤害】默认 " + Fmt(Def.EmpDamage) + "（≈ 1 发基座激光）。\n" +
                "半径固定 = 基座激光警戒圈（83 m），圈里一出现敌人就自动索敌、电弧追着打。\n" +
                "填 0 = 只干扰不掉血（纯减速塔）。");

            Plugin.EmpShotInterval = Float(c, S, "ShotInterval", Def.EmpShotInterval, 0.05f, 10f,
                "【同一目标命中间隔】单位：秒，默认 " + Fmt(Def.EmpShotInterval) + "。\n" +
                "单目标 ≈ " + Fmt(Def.EmpDamage / Def.EmpShotInterval) + " 伤害/秒。\n" +
                "目标多时各自独立计时，不排队。");

            Plugin.EmpSlow = Float(c, S, "Slow", Def.EmpSlow, 0f, 1f,
                "【减速强度】默认 " + Fmt(Def.EmpSlow) + "（移速只剩 " +
                Fmt((1f - Def.EmpSlow) * 100f) + "%，开火速率同步下降）。\n" +
                "走原版 disturbValue，强度随距离衰减（圈边约 0.81 倍）。\n" +
                "填 0 = 不减速；1 = 几乎定住（原版保留 0.05 最低蠕速）。");

            Plugin.EmpSweepDegPerSec = Float(c, S, "SweepDegPerSec", Def.EmpSweepDegPerSec, 0f, 1440f,
                "【电弧旋转速度】单位：度/秒，默认 " + Fmt(Def.EmpSweepDegPerSec) +
                "（" + Fmt(360f / Def.EmpSweepDegPerSec) + " 秒一圈）。\n" +
                "只是表现，不影响伤害。填 0 = 不画扫描电弧。");

            Plugin.EmpEnergyMw = Float(c, S, "PowerMw", Def.EmpEnergyMw, 0f, 2000f,
                "【干扰带耗电】单位：MW，默认 " + Fmt(Def.EmpEnergyMw) + "，从站内电池扣。\n" +
                "只在圈内有敌人、真的在输出时扣；待机不耗电。\n" +
                "电池不够时只停扣电、不停输出。填 0 = 不耗电。");
        }

        // ==================== 地爆天星 ====================

        private static void LoadPurge(ConfigFile c)
        {
            const string S = "Purge";

            Plugin.PurgeAuto = Bool(c, S, "AutoTrigger", true,
                "【自动触发】默认开启。\n" +
                "站体耐久跌到 HpTriggerPercent 以下时自动「地爆天星」：约 30 秒从北极扫到南极，\n" +
                "清掉地表黑雾并回满耐久。代价 15 GJ（装星环时 10 GJ），先扣站内电池、\n" +
                "不够从机甲核心能量补。填 false = 只保留面板上的手动按钮。");

            C.PurgeHpTrigger = Float(c, S, "HpTriggerPercent", Def.PurgeHpTrigger * 100f, 1f, 99f,
                "【触发耐久】单位：百分比，默认 " + Fmt(Def.PurgeHpTrigger * 100f) + "%。\n" +
                "站体耐久掉到这个比例（含）以下就自动清洗。\n" +
                "调高 = 更早开大清（更安全但更费电）；调低 = 更极限。\n" +
                "低于这个值时自动修复也会提速（×" + Fmt(C.RepairCriticalBoost) + "）。") / 100f;

            C.PurgeCooldown = Float(c, S, "CooldownSeconds", Def.PurgeCooldown, 0f, 3600f,
                "【清洗冷却】单位：秒，默认 " + Fmt(Def.PurgeCooldown) + "。\n" +
                "两次清洗之间的最短间隔，手动和自动共用同一条冷却。");

            C.PurgeBombDamage = Int(c, S, "BombDamage", Def.PurgeBombDamage, 0, 100000000,
                "【清洗炮弹伤害】默认 " + Def.PurgeBombDamage + "。\n" +
                "黑雾普通地面单位约 3~6 万血，默认一发清一片。\n" +
                "觉得清不干净（高难度 / 母巢单位）就调大。");
        }

        // ==================== 自动修复 ====================

        private static void LoadRepair(ConfigFile c)
        {
            const string S = "Repair";

            Plugin.RepairEnable = Bool(c, S, "Enable", true,
                "【自动修复】默认开启。\n" +
                "耐久低于 100% 就按 PercentPerSec 往回升（低于触发线时速度 ×" +
                Fmt(C.RepairCriticalBoost) + "），\n" +
                "按实际修出来的量扣电。站体被打到半血会自动补回来，不用手动修。");

            Plugin.RepairPercentPerSec = Float(c, S, "PercentPerSec", Def.RepairPercentPerSec, 0f, 100f,
                "【修复速度】单位：每秒回复最大耐久的百分比，默认 " +
                Fmt(Def.RepairPercentPerSec) + "（约 " +
                Fmt(100f / Def.RepairPercentPerSec) + " 秒从 0 修满）。\n" +
                "填 0 = 不自动修复（但开关仍算开启，只是不涨）。");

            Plugin.RepairEnergyPerPercentMj = Float(c, S, "EnergyPerPercentMj", Def.RepairEnergyPerPercentMj,
                0f, 10000f,
                "【修复电费】单位：MJ / 每 1% 耐久，默认 " + Fmt(Def.RepairEnergyPerPercentMj) + "。\n" +
                "修满一管约 " + Fmt(Def.RepairEnergyPerPercentMj / 1000f) + " GJ，从站内电池扣。\n" +
                "电池不够就按比例少修（不硬停）。填 0 = 免费修复。");
        }

        // ==================== 核电（第 10 格燃料） ====================

        private static void LoadFusion(ConfigFile c)
        {
            const string S = "Fusion";

            C.FusionPowerBaseMw = Float(c, S, "BasePowerMw", Def.FusionPowerBaseMw, 0f, 100000f,
                "【核电基础功率】单位：MW，默认 " + Fmt(Def.FusionPowerBaseMw) +
                "（矿物利用 Lv0~2）。\n" +
                "左列第 10 格放燃料棒就是核电。能量守恒：功率越高，同一根棒烧得越快\n" +
                "（时长 = 热值 ÷ 功率，氘棒 600 MJ → 100 MW 下 6 秒一根）。\n" +
                "填 0 = 核电不发电。");

            C.FusionPowerStepMw = Float(c, S, "StepPowerMw", Def.FusionPowerStepMw, 0f, 100000f,
                "【核电每档加成】单位：MW，默认 " + Fmt(Def.FusionPowerStepMw) + "。\n" +
                "每满 " + C.FusionPowerStepLevels + " 级矿物利用 +这么多 MW：\n" +
                "Lv3 = " + Fmt(Def.FusionPowerBaseMw + Def.FusionPowerStepMw) +
                "、Lv6 = " + Fmt(Def.FusionPowerBaseMw + Def.FusionPowerStepMw * 2f) +
                "、Lv9 = " + Fmt(Def.FusionPowerBaseMw + Def.FusionPowerStepMw * 3f) + " MW。");
        }

        // ==================== 大气吸收 ====================

        private static void LoadGas(ConfigFile c)
        {
            const string S = "Gas";

            Plugin.GasCollectSpeed = Float(c, S, "CollectSpeed", Def.GasCollectSpeed, 0f, 500f,
                "【大气吸收倍率】默认 " + Fmt(Def.GasCollectSpeed) +
                "（= 一座原版轨道采集器 / 创世之书「大气采集站」）。\n" +
                "每秒每种气体 = 行星大气速率（创世之书约 0.14~1.3/s）× 本项。\n" +
                "只往「已经有这个物品的卡槽」里灌，不占空槽、不扣储量。\n" +
                "没装创世之书时行星没有大气数据，本功能自动不工作。填 0 = 关闭。");
        }

        // ==================== 面板 ====================

        private static void LoadPanel(ConfigFile c)
        {
            const string S = "Panel";

            Plugin.PanelExpandRows = Bool(c, S, "ExpandRows", true,
                "【总控面板翻页】默认开启。\n" +
                "总控面板 → 星际物流 → 点本站，右侧「信息」页签的物料列表：\n" +
                "开 = 6 行窗口 + 滚轮按格翻页，20 格都能看到（左下角显示「显示 1-6 / 共 N 格」）；\n" +
                "关 = 退回原版 6 行，只显示前 6 个有货的格子。");
        }

        // ==================== 兼容 ====================

        private static void LoadCompat(ConfigFile c)
        {
            const string S = "Compat";

            Plugin.AllowMagmaSupply = Bool(c, S, "AllowMagmaSupply", true,
                "【岩浆可否星际供应】默认 true。只在装了「星环 / ProjectOrbitalRing」时有意义。\n" +
                "星环会把星际站上岩浆(6251) / 深层熔岩(6202) / 熔融金属(6203) 的\n" +
                "「星际供应」静默改成「仓储」，于是面板上点回去永远失败。\n" +
                "本站是采矿站、岩浆正是要跨星系运出去的，所以默认豁免它。\n" +
                "填 false = 尊重星环原设计（这三个流体只能行星内供应）。只影响本站。");
        }

        // ==================== 显示 ====================

        private static void LoadBody(ConfigFile c)
        {
            const string S = "Body";

            string mode = Str(c, S, "RenderMode", "auto",
                "【站体渲染路线】auto（默认）/ instanced / self。\n" +
                "auto = 先交给原版 GPU 实例化（光照、透明件遮挡最准），只有原版没挂上实例时才自己画；\n" +
                "instanced = 强制原版路线；self = 强制自己画（站体显示异常时的退路）。\n" +
                "★ 改完必须重新载入存档（站体在进档时创建）。");

            mode = (mode ?? "auto").Trim().ToLowerInvariant();
            if (mode != "auto" && mode != "instanced" && mode != "self")
            {
                Warn(S + "/RenderMode", "不认识的值「" + mode + "」，按 auto 处理（可选 auto / instanced / self）");
                mode = "auto";
            }
            Plugin.BodyRenderMode = mode;
            C.BodyRenderMode = mode;
        }

        // ==================== 高级 ====================

        private static void LoadAdvanced(ConfigFile c)
        {
            const string S = "LDBTool";

            Plugin.UseLdbToolIds = Bool(c, S, "UseLDBToolCustomID", false,
                "【允许 LDBTool 覆盖 ID】默认 false。\n" +
                "允许 LDBTool 用 config/LDBTool/LDBTool.CustomID.cfg 覆盖本 mod 的 proto ID。\n" +
                "一般不要开：配置里残留的旧科技 ID（如 3996）会把科技节点顶到「升级」页，\n" +
                "并导致科技树 NullReferenceException。只有你明确知道自己要改 ID 时才开。");
        }

        // ==================== 绑定助手 ====================

        private static bool Bool(ConfigFile c, string sec, string key, bool def, string desc)
        {
            try
            {
                Count++;
                return c.Bind(sec, key, def, desc).Value;
            }
            catch (Exception e)
            {
                Warn(sec + "/" + key, e.Message);
                return def;
            }
        }

        private static int Int(ConfigFile c, string sec, string key, int def, int min, int max, string desc)
        {
            try
            {
                Count++;
                ConfigEntry<int> e = c.Bind(sec, key, def,
                    new ConfigDescription(desc, new AcceptableValueRange<int>(min, max)));
                int v = e.Value;
                if (v < min) v = min;
                if (v > max) v = max;
                if (v != e.Value) e.Value = v;
                return v;
            }
            catch (Exception ex)
            {
                Warn(sec + "/" + key, ex.Message);
                return def;
            }
        }

        private static float Float(ConfigFile c, string sec, string key, float def, float min, float max,
            string desc)
        {
            try
            {
                Count++;
                ConfigEntry<float> e = c.Bind(sec, key, def,
                    new ConfigDescription(desc, new AcceptableValueRange<float>(min, max)));
                float v = e.Value;
                if (float.IsNaN(v) || float.IsInfinity(v)) v = def;
                if (v < min) v = min;
                if (v > max) v = max;
                if (v != e.Value) e.Value = v;
                return v;
            }
            catch (Exception ex)
            {
                Warn(sec + "/" + key, ex.Message);
                return def;
            }
        }

        private static string Str(ConfigFile c, string sec, string key, string def, string desc)
        {
            try
            {
                Count++;
                string v = c.Bind(sec, key, def, desc).Value;
                return string.IsNullOrEmpty(v) ? def : v;
            }
            catch (Exception ex)
            {
                Warn(sec + "/" + key, ex.Message);
                return def;
            }
        }

        /// <summary>说明文字里的数字格式化：整数不带小数点，小数最多两位。</summary>
        private static string Fmt(float v)
        {
            if (Math.Abs(v - (float)Math.Round(v)) < 0.0005f)
                return ((int)Math.Round(v)).ToString();
            return v.ToString("0.##");
        }

        private static void Warn(string where, string msg)
        {
            if (Plugin.Log != null) Plugin.Log.LogWarning("配置 " + where + " 读取失败（按默认值）：" + msg);
        }

        /// <summary>
        /// 编译期默认值快照。<see cref="Load"/> 会把 <see cref="C"/> 里的字段改掉，
        /// 说明文字里要引用的「默认 xx」必须来自这里，否则第二次启动就会显示成玩家改过的值。
        /// 静态构造函数在 <see cref="Load"/> 里第一次被访问时运行，此时 <see cref="C"/>
        /// 的字段还是字面量初始值。
        /// </summary>
        private static class Def
        {
            public static readonly bool EnableSurfaceMining = C.EnableSurfaceMining;
            public static readonly float MineRadius = C.MineRadius;
            public static readonly float MinePeriod = C.MinePeriod;
            public static readonly int MineMachineBase = C.MineMachineBase;
            public static readonly int MineMachinePerTechLevel = C.MineMachinePerTechLevel;
            public static readonly float MineBaseVeinPerSec = C.MineBaseVeinPerSec;
            public static readonly bool MinePerKindFull = C.MinePerKindFull;
            public static readonly float KindPowerPercent = C.KindPowerPercent;
            public static readonly float GeoMineBoostMax = C.GeoMineBoostMax;
            public static readonly float MinePowerMw = C.MineMachinePowerMw;
            public static readonly int AutoCapBase = C.AutoCapBase;
            public static readonly int AutoCapPerLevel = C.AutoCapPerLevel;

            public static readonly int MaxShips = C.MaxShips;
            public static readonly int MaxDrones = C.MaxDrones;
            public static readonly long MaxEnergyAcc = C.MaxEnergyAcc;
            public static readonly long LogiEnergyFloor = C.LogiEnergyFloor;

            public static readonly float GeoPowerPerSec = C.GeoPowerPerSec;
            public static readonly float GeoTechPerLevel = C.GeoTechPerLevel;
            public static readonly float GeoSelfPowerMin = C.GeoSelfPowerMin;

            public static readonly int TurretDamage = C.TurretDamage;
            public static readonly float TurretFireInterval = C.TurretFireInterval;
            public static readonly int TurretDamageSpace = C.TurretDamageSpace;
            public static readonly float TurretFireIntervalSpace = C.TurretFireIntervalSpace;
            public static readonly long LaserShotEnergy = C.LaserShotEnergy;
            public static readonly long PlasmaShotEnergy = C.PlasmaShotEnergy;
            public static readonly float TurretRangeScale = C.TurretRangeScale;

            public static readonly float EmpDamage = C.EmpDamage;
            public static readonly float EmpShotInterval = C.EmpShotInterval;
            public static readonly float EmpSlow = C.EmpSlow;
            public static readonly float EmpSweepDegPerSec = C.EmpSweepDegPerSec;
            public static readonly float EmpEnergyMw = C.EmpEnergyMw;

            public static readonly float PurgeHpTrigger = C.PurgeHpTrigger;
            public static readonly float PurgeCooldown = C.PurgeCooldown;
            public static readonly int PurgeBombDamage = C.PurgeBombDamage;

            public static readonly float RepairPercentPerSec = C.RepairPercentPerSec;
            public static readonly float RepairEnergyPerPercentMj = C.RepairEnergyPerPercentMj;

            public static readonly float FusionPowerBaseMw = C.FusionPowerBaseMw;
            public static readonly float FusionPowerStepMw = C.FusionPowerStepMw;

            public static readonly float GasCollectSpeed = C.GasCollectSpeed;
        }
    }
}
