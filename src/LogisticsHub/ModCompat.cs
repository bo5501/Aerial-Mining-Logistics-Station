using System;
using System.Reflection;
using HarmonyLib;

namespace LogisticsHub
{
    /// <summary>
    /// 「装了哪个 MOD」的统一探测：创世之书（ProjectGenesis）与星环（OrbitalRing）。
    /// 本站所有专门为某个 MOD 写的兼容分支都从这里取开关 —— **没装就完全不进那段代码**，
    /// 走原版假设（建造栏 608 / 制造页 8 行 / 能量池 30 GJ）。
    ///
    /// 探测两路，任一命中即算：
    ///   1) BepInEx 已加载插件的 GUID —— 两个 MOD 的主插件与「安装检查」插件都带同一段关键字
    ///      （创世 <c>org.LoShin.GenesisBook[.InstallationCheck]</c>、
    ///       星环 <c>org.ProfessorCat305.OrbitalRing[.InstallationCheck]</c>）；
    ///   2) 反射看关键方法上有没有对应 MOD 的 Harmony 补丁 —— 防 GUID 被改名的分支版本。
    ///      星环用 <c>StationComponent.DispatchSupplyShip</c>（它在那儿拦跨星系派船）。
    ///
    /// 时机：本站 proto 注册在 LDBTool.PreAddDataAction —— 那时 BepInEx 早已把所有 plugin
    /// 的 Awake 跑完，插件表完整，所以注册期读这里就能拿到正确值，不存在「读到还没装」。
    /// 唯一要防的是表还空（理论上不会）：这种情况不缓存、下次再算；其余结论算过就缓存。
    /// </summary>
    internal static class ModCompat
    {
        private const string GenesisKey = "GenesisBook";
        private const string OrbitalKey = "OrbitalRing";

        private static bool? _genesis;
        private static bool? _orbital;
        private static bool _logged;

        /// <summary>创世之书（ProjectGenesis）。</summary>
        public static bool HasGenesis
        {
            get
            {
                if (!_genesis.HasValue)
                {
                    bool? v = Probe(GenesisKey, null);
                    if (v.HasValue)
                    {
                        _genesis = v;
                        LogState();
                    }
                }
                return _genesis.HasValue && _genesis.Value;
            }
        }

        /// <summary>星环（OrbitalRing）。</summary>
        public static bool HasOrbitalRing
        {
            get
            {
                if (!_orbital.HasValue)
                {
                    bool? v = Probe(OrbitalKey, "DispatchSupplyShip");
                    if (v.HasValue)
                    {
                        _orbital = v;
                        LogState();
                    }
                }
                return _orbital.HasValue && _orbital.Value;
            }
        }

        /// <summary>返回 null = 插件表还没填好，调用方下次再问（本次按「没有」处理）。</summary>
        private static bool? Probe(string key, string patchProbe)
        {
            try
            {
                var infos = BepInEx.Bootstrap.Chainloader.PluginInfos;
                if (infos == null || infos.Count == 0)
                    return null;

                foreach (var kv in infos)
                {
                    string guid = kv.Key;
                    if (!string.IsNullOrEmpty(guid) &&
                        guid.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }

                if (!string.IsNullOrEmpty(patchProbe) &&
                    PatchOwnerContains(typeof(StationComponent), patchProbe, key))
                    return true;

                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("MOD 兼容检测（" + key + "）失败，按未安装处理：" + e.Message);
                return false;
            }
        }

        /// <summary>
        /// 反射看某个方法上有没有 owner 含 <paramref name="key"/> 的 Patch。
        /// 不写 <c>Patches.prefixes</c>：本 profile 的 0Harmony 里字段名对不上（CS1061），
        /// 只能按 <c>prefixes</c>/<c>Prefixes</c>、<c>owner</c>/<c>Owner</c> 两种拼写全反射。
        /// </summary>
        private static bool PatchOwnerContains(Type type, string method, string key)
        {
            MethodInfo m = AccessTools.Method(type, method);
            if (m == null)
                return false;

            object info = Harmony.GetPatchInfo(m);
            if (info == null)
                return false;

            object list = Member(info, "prefixes", "Prefixes");
            var seq = list as System.Collections.IEnumerable;
            if (seq == null)
                return false;

            foreach (object p in seq)
            {
                if (p == null)
                    continue;
                string owner = Member(p, "owner", "Owner") as string;
                if (string.IsNullOrEmpty(owner) || owner == C.Guid)
                    continue;
                if (owner.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private static object Member(object o, params string[] names)
        {
            const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            Type t = o.GetType();
            for (int i = 0; i < names.Length; i++)
            {
                FieldInfo f = t.GetField(names[i], F);
                if (f != null)
                    return f.GetValue(o);
                PropertyInfo pr = t.GetProperty(names[i], F);
                if (pr != null)
                    return pr.GetValue(o, null);
            }
            return null;
        }

        /// <summary>首次定下任一结论时打一行，写清「因此改用了什么」——省得靠猜。</summary>
        private static void LogState()
        {
            if (_logged)
                return;
            _logged = true;

            bool g = _genesis.HasValue && _genesis.Value;
            bool o = _orbital.HasValue && _orbital.Value;

            string tail;
            if (o)
                tail = "建造栏 " + C.BuildIndexOrbitalRing + " / 制造格 " + C.GridIndexOrbitalRing +
                       " / 站内能量池 " + (C.StarGateEnergyAcc / 1_000_000_000.0).ToString("0.#") + " GJ";
            else if (g)
                tail = "建造栏 " + C.BuildIndexVanilla + " / 制造格 " + C.GridIndexGenesis +
                       "（7 行布局，避开行 8）/ 站内能量池 " + (C.MaxEnergyAcc / 1_000_000_000.0).ToString("0.#") + " GJ";
            else
                tail = "建造栏 " + C.BuildIndexVanilla + " / 制造格 " + C.GridIndexVanilla +
                       " / 站内能量池 " + (C.MaxEnergyAcc / 1_000_000_000.0).ToString("0.#") + " GJ";

            Plugin.Log.LogInfo("MOD 兼容: 创世之书(ProjectGenesis)=" + State(_genesis) +
                               " · 星环(OrbitalRing)=" + State(_orbital) +
                               "　→ 走原版口径以外的兼容项: " + tail);
        }

        private static string State(bool? v)
        {
            if (!v.HasValue)
                return "未检测";
            return v.Value ? "有" : "无";
        }
    }
}
