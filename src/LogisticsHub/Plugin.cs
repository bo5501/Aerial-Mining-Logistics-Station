using System;
using BepInEx;
using BepInEx.Logging;
using CommonAPI;
using CommonAPI.Systems;
using HarmonyLib;
using xiaoye97;

namespace LogisticsHub
{
    [BepInPlugin(C.Guid, C.Name, C.Version)]
    [BepInDependency(CommonAPIPlugin.GUID)]
    [BepInDependency(LDBToolPlugin.MODGUID)]
    [CommonAPISubmoduleDependency(nameof(ProtoRegistry))]
    public class Plugin : BaseUnityPlugin
    {
        public static ManualLogSource Log;
        public static Plugin Instance;

        /// <summary>
        /// 是否允许 LDBTool 用 <c>config/LDBTool/LDBTool.CustomID.cfg</c> 覆盖我们填的 proto ID。
        /// 默认 false（跟 ProjectGenesis 的 UseLDBToolCache 默认一致）：一开就会把科技 ID
        /// 改回配置里的历史值，节点跑到升级页 + Preload2 找不到它 = 科技树 NRE。
        /// </summary>
        public static bool UseLdbToolIds;

        /// <summary>
        /// 【0.9.43】塔顶电浆炮是否主动打黑雾「中继站」（上层空域目标）。
        /// 原版磁化电浆炮默认不打中继站：打掉中继站会快速拉高母巢威胁，可能引来整巢报复，
        /// 所以默认 false，只打真正的太空舰队 / 攻击单位。
        /// </summary>
        public static bool AttackRelay;

        /// <summary>
        /// 【0.9.45】炮塔伤害总倍率（配置 <c>Turret/DamageMul</c>，默认 1.0）。
        ///
        /// 当前基础值（0.9.60）：基座单发 520 / 塔顶 1800，均再 × 原版能量武器升级。
        /// 这个配置是**额外**的一层，给两种场景用：
        ///   · 玩家觉得还不够强，改 2.0 直接翻倍，不用等新版本；
        ///   · 排查问题 / 做对比测试时调到 0.1，能看清是不是伤害本身导致的差异。
        ///
        /// 它只乘伤害、**不乘电浆弹能耗** —— 能耗的唯一真值是
        /// <see cref="C.PlasmaShotEnergy"/>，不能让玩家调伤害顺手把电费也改了。
        /// 取值夹在 0.1~20，防止配置写成 0 或负数把炮塔变成「打不死」。
        /// </summary>
        public static float DamageMul = 1f;

        /// <summary>
        /// 【0.9.49】每台矿机的采矿耗电（MW），配置 <c>Mining/PowerPerMachineMw</c>，默认
        /// <see cref="C.MineMachinePowerMw"/> = 26.46（原版大型采矿机 300% 的标称功率）。
        /// 台数 = 3 + 矿物利用等级，所以 Lv0 = 79.4 MW、每升一级 +26.46 MW。
        /// 觉得后期太吃电就调小这一条，不用重编译。
        /// </summary>
        public static float MinePowerMw = C.MineMachinePowerMw;

        /// <summary>
        /// 【0.9.52】塔顶大气吸收倍率，配置 <c>Gas/CollectSpeed</c>，默认
        /// <see cref="C.GasCollectSpeed"/> = 10（= 一座原版轨道采集器 /
        /// 创世之书大气采集站）。填 0 = 关闭吸收。
        /// </summary>
        public static float GasCollectSpeed = C.GasCollectSpeed;

        /// <summary>
        /// 【0.9.59】地爆天星是否**自动**触发，配置 <c>Purge/AutoTrigger</c>，默认开启。
        /// 关掉之后只能手动点面板按钮；手动不受这条限制（玩家自己点的，拦着没道理）。
        /// </summary>
        public static bool PurgeAuto = true;

        /// <summary>
        /// 【0.9.65】站体自动修复开关，配置 <c>Repair/Enable</c>，默认开启。
        ///
        /// 实机问题：清洗跑到一半站体被拆，`_runEntity` 失效，30 秒的轰炸只走了 14% 就作废，
        /// 15 GJ 照扣。修法不是让建筑免死，而是让它**自己把耐久修回来** ——
        /// 耐久是原版 CombatStat，我们只要往 `hp` 里补就行，不用碰拆除流程。
        /// </summary>
        public static bool RepairEnable = true;

        /// <summary>【0.9.65】自动修复速率（每秒最大耐久的百分比）。</summary>
        public static float RepairPercentPerSec = C.RepairPercentPerSec;

        /// <summary>【0.9.65】修复 1% 耐久的电费（MJ）。</summary>
        public static float RepairEnergyPerPercentMj = C.RepairEnergyPerPercentMj;

        /// <summary>【0.9.68】干扰带**每一次命中**的伤害（0 = 关掉干扰带）。</summary>
        public static float EmpDamage = C.EmpDamage;

        /// <summary>【0.9.68】同一个目标两次命中之间的最短间隔（秒）。</summary>
        public static float EmpShotInterval = C.EmpShotInterval;

        /// <summary>【0.9.69】被干扰到的敌人的减速强度（0~1，原版 disturbValue）。</summary>
        public static float EmpSlow = C.EmpSlow;

        /// <summary>【0.9.68】扫描电弧臂旋转角速度（度/秒）。</summary>
        public static float EmpSweepDegPerSec = C.EmpSweepDegPerSec;

        /// <summary>【0.9.65】干扰带满功率耗电（MW），从站内电池扣。</summary>
        public static float EmpEnergyMw = C.EmpEnergyMw;

        /// <summary>
        /// 【0.9.51】总控面板右侧「信息」页签的物料列表：6 行窗口 + 滚轮翻格（20 格全部可看）。
        /// 关掉就退回「6 行、只显示前 6 个有货格」—— 出问题时可以一键回退。
        /// </summary>
        public static bool PanelExpandRows = true;

        /// <summary>
        /// 【0.9.85】装了星环时，本站的岩浆(6251) / 深层熔岩(6202) / 熔融金属(6203)
        /// 能不能设为「星际供应」，配置 <c>Compat/AllowMagmaSupply</c>，默认 true。
        ///
        /// 星环 v0.7.6 起刻意把这三个流体在星际站上的「星际供应」强制改成「仓储」
        /// （<c>StellarStationBanMagma</c> 的 Prefix），这是它的玩法设计。
        /// 本站是采矿站、岩浆就是要运出去的，所以默认豁免它；想按星环原设计玩就改成 false。
        /// 详见 <see cref="MagmaCompat"/>。
        /// </summary>
        public static bool AllowMagmaSupply = true;

        /// <summary>【0.9.76】站体渲染路线：auto（默认）/ instanced（= 0.9.50）/ self（自绘）。</summary>
        public static string BodyRenderMode = "auto";

        private static Harmony _harmony;
        private static bool _iconApplied;

        private void Awake()
        {
            Instance = this;
            Log = Logger;
            Log.LogInfo(C.Name + " v" + C.Version + " 启动中…");

            try
            {
                UseLdbToolIds = Config.Bind("LDBTool", "UseLDBToolCustomID", false,
                    "允许 LDBTool 用 config/LDBTool/LDBTool.CustomID.cfg 覆盖本 mod 的 proto ID。\n" +
                    "默认关闭：开着的话，配置里残留的旧科技 ID（如 3996）会把科技节点顶到升级页，" +
                    "并导致科技树 NullReferenceException。").Value;
            }
            catch (Exception e)
            {
                Log.LogWarning("读取配置失败: " + e.Message);
            }

            try
            {
                AttackRelay = Config.Bind("Turret", "AttackRelay", false,
                    "塔顶电浆炮是否主动攻击黑雾「中继站」（原版里的上层空域目标）。\n" +
                    "默认关闭：与原版磁化电浆炮一致 —— 打中继站会快速拉高母巢威胁，可能引来整巢报复。\n" +
                    "开启后，中继站进入塔顶射程（原版电浆炮口径）就会被锁定。").Value;
            }
            catch (Exception e)
            {
                Log.LogWarning("读取炮塔配置失败: " + e.Message);
            }

            try
            {
                DamageMul = Config.Bind("Turret", "DamageMul", 1f,
                    "炮塔伤害总倍率（基座激光 + 塔顶电浆都乘这一条），默认 1.0。\n" +
                    "当前基础值（0.9.60）：基座单发 520 / 间隔 0.18s，塔顶电浆单发 1800 / 间隔 1.10s，" +
                    "再乘原版「能量武器伤害」升级倍率（每级 +10%）。\n" +
                    "这里填 2.0 就是在这之上再翻倍。只影响伤害，" +
                    "**不影响**电浆弹每发能耗（固定 20 MJ，见 C.PlasmaShotEnergy）。\n" +
                    "取值会被夹在 0.1 ~ 20 之间。").Value;
                if (DamageMul < 0.1f) DamageMul = 0.1f;
                if (DamageMul > 20f) DamageMul = 20f;
            }
            catch (Exception e)
            {
                DamageMul = 1f;
                Log.LogWarning("读取炮塔伤害倍率失败（按 1.0 处理）: " + e.Message);
            }

            try
            {
                MinePowerMw = Config.Bind("Mining", "PowerPerMachineMw", C.MineMachinePowerMw,
                    "每台矿机的采矿耗电（MW），默认 26.46 = 原版大型采矿机拉到 300% 的标称功率。\n" +
                    "本站台数 = 3 + 矿物利用等级：Lv0 是 3 台 = 79.4 MW，每升一级 +26.46 MW。\n" +
                    "耗电直接从站内电池扣（电网 / 地热 / 核电往同一个池子补），不够就按比例降速。\n" +
                    "站体电网取电上限只有 120 MW，Lv2 往上通常要配第 10 格核电或多建几座塔分摊。\n" +
                    "觉得太贵就调小（例如 8 = 每台 8 MW），填 0 = 采矿不耗电。取值夹在 0 ~ 1000。").Value;
                if (MinePowerMw < 0f) MinePowerMw = 0f;
                if (MinePowerMw > 1000f) MinePowerMw = 1000f;
            }
            catch (Exception e)
            {
                MinePowerMw = C.MineMachinePowerMw;
                Log.LogWarning("读取采矿耗电配置失败（按 " + C.MineMachinePowerMw + " MW/台 处理）: " +
                               e.Message);
            }

            try
            {
                GasCollectSpeed = Config.Bind("Gas", "CollectSpeed", C.GasCollectSpeed,
                    "塔顶大气吸收倍率，默认 10 = 一座原版轨道采集器 / 创世之书「大气采集站」\n" +
                    "（两者的 PrefabDesc.stationCollectSpeed 都是 10）。\n" +
                    "每秒每种气体 = 行星大气速率（PlanetData.gasSpeeds）× 这个倍率。\n" +
                    "创世之书里各行星的大气速率约 0.14 ~ 1.3/s，乘 10 就是 1.4 ~ 13/s。\n" +
                    "在没装创世之书时行星没有大气数据（原版只有气态巨星才有），本功能自动不工作。\n" +
                    "填 0 = 关闭大气吸收。取值夹在 0 ~ 500。").Value;
                if (GasCollectSpeed < 0f) GasCollectSpeed = 0f;
                if (GasCollectSpeed > 500f) GasCollectSpeed = 500f;
            }
            catch (Exception e)
            {
                GasCollectSpeed = C.GasCollectSpeed;
                Log.LogWarning("读取大气吸收倍率失败（按 " + C.GasCollectSpeed + " 处理）: " + e.Message);
            }

            try
            {
                PurgeAuto = Config.Bind("Purge", "AutoTrigger", true,
                    "「地爆天星」是否自动触发，默认开启。\n" +
                    "站体耐久（原版建筑耐久，黑雾打建筑时才会掉）跌到 " +
                    (C.PurgeHpTrigger * 100f).ToString("0") + "% 以下时自动清屏，\n" +
                    "代价 15 GJ（检测到星环 MOD 时降为 10 GJ：先扣站内电池，不够从机甲核心能量补）。\n" +
                    "填 false = 只保留面板上的手动按钮。\n" +
                    "每次清洗持续约 " + (C.PurgeDuration / 60) + " 秒（从北极扫到南极），" +
                    "结束后站体耐久回满，冷却 " + C.PurgeCooldown.ToString("0") + " 秒。").Value;
            }
            catch (Exception e)
            {
                PurgeAuto = true;
                Log.LogWarning("读取地爆天星配置失败（按自动开启处理）: " + e.Message);
            }

            try
            {
                float rate = Config.Bind("Repair", "PercentPerSec", C.RepairPercentPerSec,
                    "自动修复速率（每秒回复最大耐久的百分之几），默认 " +
                    C.RepairPercentPerSec.ToString("0.#") + " = 约 " +
                    (100f / C.RepairPercentPerSec).ToString("0") + " 秒从 0 修满。\n" +
                    "耐久跌到 " + (C.PurgeHpTrigger * 100f).ToString("0") + "% 以下时速度 ×" +
                    C.RepairCriticalBoost.ToString("0") + "。取值夹在 0 ~ 100。").Value;
                if (rate < 0f) rate = 0f;
                if (rate > 100f) rate = 100f;

                float cost = Config.Bind("Repair", "EnergyPerPercentMj", C.RepairEnergyPerPercentMj,
                    "修复 1% 耐久要花的电（MJ），默认 " +
                    C.RepairEnergyPerPercentMj.ToString("0.#") + " → 修满一管约 " +
                    (C.RepairEnergyPerPercentMj / 1000f).ToString("0.##") + " GJ，从站内电池扣。\n" +
                    "电池不够就按比例少修（不硬停、不倒扣）。填 0 = 免费修复。取值夹在 0 ~ 10000。").Value;
                if (cost < 0f) cost = 0f;
                if (cost > 10000f) cost = 10000f;

                RepairPercentPerSec = rate;
                RepairEnergyPerPercentMj = cost;

                RepairEnable = Config.Bind("Repair", "Enable", true,
                    "站体自动修复，默认开启。\n" +
                    "耐久低于 100% 就按 " + rate.ToString("0.#") +
                    "%/秒 往回升（耐久跌到 " + (C.PurgeHpTrigger * 100f).ToString("0") +
                    "% 以下时速度 ×" + C.RepairCriticalBoost.ToString("0") + "），" +
                    "耗电 " + cost.ToString("0.#") + " MJ / 1% 耐久，从站内电池扣。\n" +
                    "满速时约 " + (rate * cost).ToString("0.#") + " MW。").Value;
            }
            catch (Exception e)
            {
                RepairEnable = true;
                RepairPercentPerSec = C.RepairPercentPerSec;
                RepairEnergyPerPercentMj = C.RepairEnergyPerPercentMj;
                Log.LogWarning("读取自动修复配置失败（按默认值处理）: " + e.Message);
            }

            try
            {
                EmpDamage = Config.Bind("Emp", "Damage", C.EmpDamage,
                    "电磁波干扰带**每一次命中**的伤害，默认 " + C.EmpDamage.ToString("0") +
                    "（≈ 1 发基座激光）。\n" +
                    "半径固定 = 基座激光警戒圈（默认 83 m，与原版激光塔同口径，不可单独改）；\n" +
                    "圈里一出现敌人就自动索敌、追着打（电弧跟着目标走），暂停自动停、倍速自动快。\n" +
                    "伤害与减速（见 Slow）同时生效：进圈的单位一边掉血一边减速。\n" +
                    "填 0 = 不打伤害，只保留干扰（减速/降射速），也就是「纯干扰塔」模式。\n" +
                    "取值夹在 0 ~ 200000。").Value;
                if (EmpDamage < 0f) EmpDamage = 0f;
                if (EmpDamage > 200000f) EmpDamage = 200000f;

                EmpShotInterval = Config.Bind("Emp", "ShotInterval", C.EmpShotInterval,
                    "同一个目标两次命中之间的最短间隔（秒），默认 " +
                    C.EmpShotInterval.ToString("0.##") + " → 单目标 ≈ " +
                    (C.EmpDamage / C.EmpShotInterval).ToString("0") + " 伤害/s。\n" +
                    "目标多时各自独立计时，不会排队等前一个。取值夹在 0.05 ~ 10。").Value;
                if (EmpShotInterval < 0.05f) EmpShotInterval = 0.05f;
                if (EmpShotInterval > 10f) EmpShotInterval = 10f;

                EmpSlow = Config.Bind("Emp", "Slow", C.EmpSlow,
                    "被电磁干扰带覆盖的敌人有多慢，默认 " + C.EmpSlow.ToString("0.##") +
                    "（移动速度只剩 " + ((1f - C.EmpSlow) * 100f).ToString("0") +
                    "%，开火速率同步下降）。\n" +
                    "走原版干扰塔同一条 disturbValue，强度还按原版公式随距离衰减" +
                    "（圈边 ≈ 0.81 倍）；\n" +
                    "敌人身上已有原版干扰效果时取更强的那个；离开范围后 1~3 秒自然恢复。\n" +
                    "填 0 = 不减速。取值夹在 0 ~ 1（1 = 几乎定住，原版保留 0.05 蠕速）。").Value;
                if (EmpSlow < 0f) EmpSlow = 0f;
                if (EmpSlow > 1f) EmpSlow = 1f;

                EmpSweepDegPerSec = Config.Bind("Emp", "SweepDegPerSec", C.EmpSweepDegPerSec,
                    "扫描电弧臂的旋转角速度（度/秒），默认 " +
                    C.EmpSweepDegPerSec.ToString("0") + " → " +
                    (360f / C.EmpSweepDegPerSec).ToString("0.#") + " 秒转一圈。\n" +
                    "电弧臂只做表现（damage=0），从外壳表面扫向警戒圈边缘。\n" +
                    "只在圈里有敌人时出现；圈空 = 警戒状态，一条电弧都不画（敌人走后保留 0.6 s 再收）。\n" +
                    "填 0 = 不画。\n" +
                    "取值夹在 0 ~ 1440。").Value;
                if (EmpSweepDegPerSec < 0f) EmpSweepDegPerSec = 0f;
                if (EmpSweepDegPerSec > 1440f) EmpSweepDegPerSec = 1440f;

                EmpEnergyMw = Config.Bind("Emp", "PowerMw", C.EmpEnergyMw,
                    "电磁波干扰带输出时的耗电（MW），默认 " + C.EmpEnergyMw.ToString("0") +
                    "，从站内电池扣。\n" +
                    "只在圈内有敌人、真的在输出时扣；待机（警戒）不耗电、无特效。\n" +
                    "电池不够时只停扣电、不停输出（欠压运行，日志提示一次）。\n" +
                    "填 0 = 不耗电。取值夹在 0 ~ 2000。").Value;
                if (EmpEnergyMw < 0f) EmpEnergyMw = 0f;
                if (EmpEnergyMw > 2000f) EmpEnergyMw = 2000f;

                PanelExpandRows = Config.Bind("Panel", "ExpandRows", true,
                    "总控面板 → 星际物流 → 点本站，右侧「信息」页签的物料列表。\n" +
                    "开（默认）= 6 行窗口，鼠标在右侧面板上滚动滚轮按格翻页，20 格都能看到；\n" +
                    "面板左下角会显示「显示 1-6 / 共 N 格」。\n" +
                    "关 = 退回原版 6 行（只显示前 6 个有货的格子，不翻页）。").Value;

                AllowMagmaSupply = Config.Bind("Compat", "AllowMagmaSupply", true,
                    "装了「星环 / ProjectOrbitalRing」时：本站的岩浆(6251)、深层熔岩(6202)、\n" +
                    "熔融金属(6203) 能不能设为「星际供应」。\n" +
                    "开（默认）= 可以。星环原本会在 SetStationStorage 里把这三个流体的\n" +
                    "「星际供应」静默改成「仓储」，于是面板上点「星际供应」永远改不回去；\n" +
                    "本站是采矿站，岩浆正是要靠星际运输送出去的，所以这里豁免它。\n" +
                    "关 = 尊重星环的设计（这三个流体只能行星内供应，不能跨星系）。\n" +
                    "只影响本站，原版物流塔和星环自己的港一律照旧。").Value;
            }
            catch (Exception e)
            {
                EmpDamage = C.EmpDamage;
                EmpShotInterval = C.EmpShotInterval;
                EmpSlow = C.EmpSlow;
                EmpSweepDegPerSec = C.EmpSweepDegPerSec;
                EmpEnergyMw = C.EmpEnergyMw;
                Log.LogWarning("读取电磁波干扰带配置失败（按默认值处理）: " + e.Message);
            }

            try
            {
                BodyRenderMode = Config.Bind("Body", "RenderMode", "auto",
                    "站体（基座 / 塔身 / 碟体）由谁来画。\n" +
                    "auto（默认）= 先交给原版 GPU 实例化（和 0.9.50 一样），" +
                    "只有当原版这条路真的没挂上实例时才自己画，保证站体不会整块不见。\n" +
                    "instanced = 强制交回原版（= 0.9.50 的观感：光照、逐 submesh 排序、" +
                    "透明件遮挡全部由游戏负责，基座 4 座激光塔和激光射线的位置最准）。\n" +
                    "self = 强制自己画（0.9.63~0.9.75 的做法）。原版那条路出问题时的退路。\n" +
                    "改完需要重新载入存档（站体在进档时创建）。").Value;
                if (BodyRenderMode != null)
                    BodyRenderMode = BodyRenderMode.Trim().ToLowerInvariant();
                if (BodyRenderMode != "auto" && BodyRenderMode != "instanced" && BodyRenderMode != "self")
                {
                    Log.LogWarning("Body/RenderMode 填了不认识的值（" + BodyRenderMode +
                                   "），按 auto 处理。可选：auto / instanced / self");
                    BodyRenderMode = "auto";
                }
                C.BodyRenderMode = BodyRenderMode;
            }
            catch (Exception e)
            {
                BodyRenderMode = "auto";
                C.BodyRenderMode = "auto";
                Log.LogWarning("读取站体渲染路线失败（按 auto 处理）: " + e.Message);
            }

            try
            {
                _harmony = new Harmony(C.Guid);

                // 逐个补丁类落地：PatchAll 是一条链，中间任何一个类打不上（例如原版把方法改名了）
                // 异常会冒出来，排在它后面的补丁就全被丢掉。0.10.35 就踩过：UIStationWindow._Close
                // 改成了 _OnClose，于是 Patch_StationCloseDiag 抛异常，收尾的看门狗补丁一起失联。
                int ok = 0, skip = 0;
                foreach (Type type in typeof(Plugin).Assembly.GetTypes())
                {
                    if (type.GetCustomAttributes(typeof(HarmonyPatch), true).Length == 0)
                        continue;
                    try
                    {
                        _harmony.CreateClassProcessor(type).Patch();
                        ok++;
                    }
                    catch (Exception e)
                    {
                        skip++;
                        Log.LogWarning("补丁 " + type.Name + " 跳过（目标方法不存在？）: " + e.Message);
                    }
                }

                int n = 0;
                foreach (var _ in _harmony.GetPatchedMethods()) n++;
                Log.LogInfo("Harmony patch 完成: " + ok + " 个补丁类 / " + n + " 个目标" +
                            (skip > 0 ? "（跳过 " + skip + " 个）" : ""));
            }
            catch (Exception e)
            {
                Log.LogError("Harmony patch 失败: " + e);
            }

            try
            {
                // 【0.9.79】Nebula 是可选依赖，按名字运行时找，不能 using。
                // 它那两个面板补丁拿「原版 6 行」的 storageUIs 索引「本站 20 格」的下标，
                // 多人联机下拖最大量滑块必抛 IndexOutOfRangeException（见 NebulaCompat 注释）。
                NebulaCompat.Install(_harmony);
            }
            catch (Exception e)
            {
                Log.LogWarning("Nebula 兼容挂载失败（不影响单机）: " + e);
            }

            try
            {
                // 【0.9.85】星环把「岩浆 / 深层熔岩 / 熔融金属」的星际供应强制改成仓储，
                // 本站是采矿站、要跨星系运岩浆。豁免逻辑在 MagmaCompat 的补丁类里
                // （Patch_MagmaSupplyKeep，由上面的逐类打补丁自动落地），这里只报个状态。
                if (ModCompat.HasOrbitalRing && AllowMagmaSupply)
                    Log.LogInfo("星环兼容: 本站的岩浆 / 深层熔岩 / 熔融金属 允许设为「星际供应」" +
                                "（星环默认会把它们静默改成仓储；要按它的设计玩就改 Compat/AllowMagmaSupply=false）");
            }
            catch (Exception e)
            {
                Log.LogWarning("星环岩浆兼容状态输出失败（不影响功能）: " + e);
            }

            try
            {
                // 字符串要早注册（CommonAPI 的字符串表在加载阶段就消费了），
                // proto 本身则等 LDBTool 的 PreAddDataAction（见下）。
                Protos.EnsureStrings();
            }
            catch (Exception e)
            {
                Log.LogError("字符串注册失败: " + e);
            }

            try
            {
                // 照 ProjectGenesis 的时机：注册推迟到 LDBTool 真正要追加 proto 的那一刻
                // （VFPreload.InvokeOnLoadWorkEnded 前缀里的 PreAddDataAction）。
                // 这时 LDB 已经反序列化完，FindGasGiantTechId / FindTechSpot 才能读到真实数据；
                // 原来在 Awake 里注册时 LDB.techs 还是空的，前置和位置全填了默认值，只能事后补。
                LDBTool.PreAddDataAction += Protos.RegisterAll;
                LDBTool.PostAddDataAction += Protos.PreloadAll;
            }
            catch (Exception e)
            {
                Log.LogError("proto 注册失败: " + e);
            }

            try
            {
                StationTurrets.Ensure();       // 炮塔 360° 旋转 + 中央护盾的运行时宿主
            }
            catch (Exception e)
            {
                Log.LogError("炮塔/护盾宿主创建失败: " + e);
            }
        }

        private void Update()
        {
            if (!_iconApplied && LDB.items?.dataArray != null && LDB.items.dataArray.Length > 0)
            {
                _iconApplied = true;
                Protos.EnsureIcon();
            }

            // 兜底：万一 LDBTool 的 PreAddDataAction 没跑到（插件晚加载 / 热重载），
            // 进游戏后补一次注册 + 预加载。
            if (!Protos.Registered && GameMain.data != null)
                Protos.RegisterAll();

            if (!Protos.IsPreloaded && GameMain.data != null)
                Protos.PreloadAll();

            // NebulaWorld 可能要等它自己的补丁第一次执行才被加载，这里低频重试补挂保护。
            try { NebulaCompat.Tick(); }
            catch { }
        }

        private void OnDestroy()
        {
            _harmony?.UnpatchSelf();
        }
    }
}
