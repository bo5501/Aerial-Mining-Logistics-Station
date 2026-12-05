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

        // ==================== 运行期参数 ====================
        //
        // 【0.9.54】这些字段的值全部由 <see cref="Settings.Load"/> 从
        // BepInEx/config/com.psd.logisticshub.cfg 读入（r2modman 的 Config editor 改的就是它）。
        // 这里只保留「默认值 + 字段本体」，说明文字统一写在 Settings.cs 里 ——
        // 那样 cfg 里的每一项都有一份完整的中文注释，不会像以前散在 Awake 里那样漏写。

        /// <summary>
        /// 是否允许 LDBTool 用 <c>config/LDBTool/LDBTool.CustomID.cfg</c> 覆盖我们填的 proto ID。
        /// 默认 false：一开就会把科技 ID 改回配置里的历史值，节点跑到升级页 = 科技树 NRE。
        /// </summary>
        public static bool UseLdbToolIds;

        /// <summary>
        /// 塔顶电浆炮是否主动打黑雾「中继站」。原版磁化电浆炮默认不打 ——
        /// 打掉中继站会快速拉高母巢威胁，可能引来整巢报复。
        /// </summary>
        public static bool AttackRelay;

        /// <summary>
        /// 炮塔伤害总倍率（默认 1.0）。只乘伤害、**不乘**电浆弹能耗，
        /// 不能让玩家调伤害顺手把电费也改了。取值夹在 0.1~20。
        /// </summary>
        public static float DamageMul = 1f;

        /// <summary>
        /// 每台矿机的采矿耗电（MW），默认 <see cref="C.MineMachinePowerMw"/>。
        /// 台数 = 3 + 矿物利用等级，所以 Lv0 = 79.4 MW、每升一级 +26.46 MW。
        /// </summary>
        public static float MinePowerMw = C.MineMachinePowerMw;

        /// <summary>塔顶大气吸收倍率，默认 <see cref="C.GasCollectSpeed"/>（= 一座原版轨道采集器）。</summary>
        public static float GasCollectSpeed = C.GasCollectSpeed;

        /// <summary>「地爆天星」是否自动触发（关掉只剩面板手动按钮）。</summary>
        public static bool PurgeAuto = true;

        /// <summary>站体自动修复开关。</summary>
        public static bool RepairEnable = true;

        /// <summary>自动修复速率（每秒最大耐久的百分比）。</summary>
        public static float RepairPercentPerSec = C.RepairPercentPerSec;

        /// <summary>修复 1% 耐久的电费（MJ）。</summary>
        public static float RepairEnergyPerPercentMj = C.RepairEnergyPerPercentMj;

        /// <summary>电磁波干扰带**每一次命中**的伤害（0 = 只干扰不掉血）。</summary>
        public static float EmpDamage = C.EmpDamage;

        /// <summary>同一个目标两次命中之间的最短间隔（秒）。</summary>
        public static float EmpShotInterval = C.EmpShotInterval;

        /// <summary>被干扰到的敌人的减速强度（0~1，原版 disturbValue）。</summary>
        public static float EmpSlow = C.EmpSlow;

        /// <summary>扫描电弧臂旋转角速度（度/秒）。</summary>
        public static float EmpSweepDegPerSec = C.EmpSweepDegPerSec;

        /// <summary>干扰带满功率耗电（MW），从站内电池扣。</summary>
        public static float EmpEnergyMw = C.EmpEnergyMw;

        /// <summary>总控面板右侧「信息」页签的物料列表：滚轮翻格（20 格全部可看）。</summary>
        public static bool PanelExpandRows = true;

        /// <summary>
        /// 装了星环时，本站的岩浆(6251) / 深层熔岩(6202) / 熔融金属(6203) 能不能设为「星际供应」。
        /// 星环 v0.7.6 起刻意把它们在星际站上强制改成「仓储」，本站是采矿站所以默认豁免。
        /// </summary>
        public static bool AllowMagmaSupply = true;

        /// <summary>站体渲染路线：auto（默认）/ instanced（= 0.9.50）/ self（自绘）。</summary>
        public static string BodyRenderMode = "auto";

        private static Harmony _harmony;
        private static bool _iconApplied;

        private void Awake()
        {
            Instance = this;
            Log = Logger;
            Log.LogInfo(C.Name + " v" + C.Version + " 启动中…");

            // 【0.9.54】全部可调参数集中在这里读一次，落地到 Plugin.* 与 C.* 的静态字段。
            // 生成的文件：BepInEx/config/com.psd.logisticshub.cfg
            // r2modman → Settings → Config editor 里可以直接编辑（改完重启游戏生效）。
            //
            // 外面再包一层：Settings 内部每项都有 try/catch，这里只是防「连 ConfigFile 本身
            // 都取不到」的极端情况 —— 配置读挂了也必须让后面的补丁照常落地，否则整个 mod 失效。
            try
            {
                Settings.Load(Config);
            }
            catch (Exception e)
            {
                Log.LogError("配置读取失败（全部按默认值运行）: " + e);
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
