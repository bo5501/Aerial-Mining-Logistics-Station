using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace LogisticsHub
{
    /// <summary>
    /// 【0.9.79】Nebula（多人联机）兼容：挡住它的面板补丁里「6 行硬编码」造成的数组越界。
    ///
    /// <para><b>崩溃现场</b>（玩家实测，Nebula 0.9.26.5 + 本站 0.9.78）：</para>
    /// <code>
    /// System.IndexOutOfRangeException
    ///   at NebulaPatcher.Patches.Dynamic.UIControlPanelStationInspector_Patch
    ///        ._OnUpdate_Prefix(UIControlPanelStationInspector __instance) [0x00063]
    /// </code>
    /// <para>
    /// 反编译 <c>NebulaPatcher.dll</c> 后 <c>[0x00063]</c> 落在这一段（IL_0063 是
    /// <c>ldarg.0</c>，真正抛的是紧接着的 <c>IL_006a: ldelem.ref</c>）：
    /// </para>
    /// <code>
    /// int  idx   = Multiplayer.Session.StationsUI.StorageMaxChangeId;
    /// float v    = __instance.storageUIs[idx].maxSlider.value;   // ← 6 个元素，idx 可能是 15
    /// StationStore st = __instance.transport.stationPool[__instance.stationId].storage[idx];
    /// __instance.transport.SetStationStorage(..., idx, st.itemId, (int)(v*100+0.5f), ...);
    /// Multiplayer.Session.StationsUI.StorageMaxChangeId = IsHost ? -1 : -2;
    /// </code>
    /// <para>
    /// <c>storageUIs</c> 是原版写死的 <b>6</b> 行（<c>_OnCreate</c> 里
    /// <c>new UIControlPanelStationStorage[6]</c>），而本站的站是 <b>20</b> 格。
    /// 我们把总控面板那 6 行当成「20 格上的滑动窗口」，行对象的 <c>index</c> 直接写真实下标
    /// （<c>SetData(factory, station, real)</c>，见 <see cref="StationPanelRows"/>），
    /// 所以滚到第 7 格以后 <c>StorageMaxChangeId</c> 就会是 6~19 —— Nebula 拿它索引 6 长度的数组，
    /// 必抛 <c>IndexOutOfRangeException</c>，而且抛在 UI 的 <c>_Update</c> 里，整局报错。
    /// </para>
    ///
    /// <para><b>为什么不在我们这边「不显示第 7 格以后」了事</b></para>
    /// <para>
    /// 那样多人联机下总控面板就只剩前 6 格，而本站右列自动矿是 10~19 —— 等于把功能砍掉。
    /// 而且 <c>UIStationWindow</c>（站体窗口，我们把它补到了 10 行）上 Nebula 也有一份
    /// <b>一模一样</b>的代码（<c>UIStationWindow_Patch._OnUpdate_Prefix</c>），
    /// 只是 10 &gt; 9 才没炸；一旦哪天补造卡槽失败退回 6 行，同一个雷照样响。
    /// </para>
    ///
    /// <para><b>做法：给 Nebula 那两个 Prefix 各挂一个更早的 Prefix</b></para>
    /// <list type="number">
    /// <item>不在松手那一帧（<c>Input.GetMouseButtonUp(0) == false</c>）直接放行 ——
    ///       Nebula 的数组访问全在 <c>if (Input.GetMouseButtonUp(0))</c> 里面，碰不到；</item>
    /// <item><c>StorageMaxChangeId &lt; storageUIs.Length</c> 时也直接放行 —— 正常范围，让它自己走；</item>
    /// <item>只有「下标越界」这一种情况，我们<b>照着它那五行做一遍</b>（值从「显示该格的那一行」的
    ///       滑块上读，<c>SetStationStorage</c> 自带 Nebula 的网络同步前缀），然后返回 false
    ///       把它的 Prefix 跳过 —— 它那五行一句都不能跑，跑了就是越界。</item>
    /// </list>
    /// <para>
    /// 结果和 Nebula 原本想做的完全一致（主机本地生效 + 广播给客户端），只是不再崩。
    /// </para>
    ///
    /// <para><b>为什么用反射而不是直接引用</b></para>
    /// <para>
    /// Nebula 是可选依赖：直接 <c>using NebulaWorld;</c> 会让没装 Nebula 的玩家连游戏都进不去
    /// （程序集解析失败 = 插件加载失败）。所以只在运行时按名字找类型；找不到就什么都不做，
    /// 单机 / 没装 Nebula 的存档完全不受影响。
    /// </para>
    ///
    /// <para><b>兜底</b></para>
    /// <para>
    /// 万一保护没挂上（Nebula 改了方法名 / 程序集还没加载完），<see cref="Guarded"/> 保持 false，
    /// <see cref="StationPanelRows"/> 会把滑动窗口限制在「原版行数」以内 —— 面板退化成只显示
    /// 前 6 格，但至少不会崩。这是最后一道保险，正常情况下用不到。
    /// </para>
    /// </summary>
    internal static class NebulaCompat
    {
        // ==================== 常量：只按名字找，不引用程序集 ====================

        private const string NebulaGuid = "NebulaMultiplayerMod";
        private const string TypeMultiplayer = "NebulaWorld.Multiplayer";
        private const string TypeInspectorPatch =
            "NebulaPatcher.Patches.Dynamic.UIControlPanelStationInspector_Patch";
        private const string TypeWindowPatch =
            "NebulaPatcher.Patches.Dynamic.UIStationWindow_Patch";
        private const string MethodGuard = "_OnUpdate_Prefix";

        // ==================== 状态 ====================

        private static Harmony _harmony;
        private static int _probe;                  // 0 未探测 / 1 没找到（30 帧后可重探）/ 2 有
        private static int _probeFrame = -1000;
        private static bool _installed;
        private static bool _inspectorPatched;
        private static bool _windowPatched;
        private static int _tries;
        private static int _nextTryFrame;
        private static int _tookOver;               // 我们接管了多少次（诊断）
        private static bool _warnedOnce;

        private static PropertyInfo _pSession;
        private static PropertyInfo _pStationsUI;
        private static PropertyInfo _pMaxChangeId;
        private static PropertyInfo _pLocalPlayer;
        private static PropertyInfo _pIsHost;
        private static bool _chainBroken;

        // ==================== 对外 ====================

        /// <summary>装没装 Nebula（只判断插件在不在，不代表多人局正在进行）。</summary>
        internal static bool Present
        {
            get
            {
                if (_probe == 2)
                    return true;                    // 已确认：永久缓存

                // 【0.9.85】「没装」不能永久缓存。
                // 本 mod 的插件号在 Nebula 之前加载（实测日志：本站 v0.9.84 在 36 行、
                // NebulaMultiplayerMod 在 39 行），Awake 里 Chainloader.PluginInfos 还是空的，
                // 而 NebulaWorld 程序集也还没加载 —— 旧代码把这次「没找到」缓存成 _probe=1，
                // 于是 Present 永远 false：越界保护一次都没挂上，面板的行数也被放回 20 格，
                // 多人联机下一拖最大量滑块就 IndexOutOfRangeException。
                // 现在负结果只保留 30 帧，期间一到就重探一次，装上 Nebula 后自然会变成 true。
                int f = Time.frameCount;
                if (_probe == 1 && f - _probeFrame < 30)
                    return false;
                _probeFrame = f;

                _probe = 1;
                try
                {
                    var infos = BepInEx.Bootstrap.Chainloader.PluginInfos;
                    if (infos != null && infos.ContainsKey(NebulaGuid))
                        _probe = 2;
                }
                catch
                {
                    // Chainloader 还没初始化：不算结论，下面按程序集再探一次
                }
                if (_probe == 1 && FindType(TypeMultiplayer) != null)
                    _probe = 2;
                return _probe == 2;
            }
        }

        /// <summary>越界保护是否真的挂上了。没挂上时面板要退回「只用原版行数」。</summary>
        internal static bool Guarded
        {
            get { return _installed; }
        }

        /// <summary>启动时调一次（在逐类打补丁之后）。</summary>
        internal static void Install(Harmony harmony)
        {
            _harmony = harmony;
            if (_harmony == null)
                return;

            // 【0.9.85】本 mod 比 Nebula 先加载（实测：本站 36 行 / Nebula 39 行），
            // 这里 Present 很可能是 false。旧代码直接 return，连 AssemblyLoad 回调都没挂 ——
            // 于是越界保护永远装不上。现在无论探测结果如何都先把回调挂上。
            if (Present)
            {
                TryInstall();
                if (_installed)
                    return;
            }

            // NebulaWorld 可能要等到它自己的补丁第一次跑才会被加载，
            // 这里挂个程序集加载回调，加载完立刻补挂。
            try
            {
                AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoad;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Nebula 兼容: 挂 AssemblyLoad 回调失败: " + e.Message);
            }
        }

        /// <summary>每帧兜底重试（60 帧一次，最多 200 次 ≈ 3 分钟）。</summary>
        internal static void Tick()
        {
            if (_installed || _harmony == null || !Present)
                return;
            if (_tries >= 200)
                return;

            int f = Time.frameCount;
            if (f < _nextTryFrame)
                return;
            _nextTryFrame = f + 60;
            TryInstall();
        }

        // ==================== 安装 ====================

        private static void OnAssemblyLoad(object sender, AssemblyLoadEventArgs e)
        {
            if (_installed)
                return;
            string name = null;
            try { name = e.LoadedAssembly.GetName().Name; }
            catch { }
            if (name == "NebulaWorld" || name == "NebulaPatcher")
                TryInstall();
        }

        private static void TryInstall()
        {
            if (_installed || _harmony == null)
                return;
            _tries++;

            try
            {
                Type inspector = FindType(TypeInspectorPatch);
                Type window = FindType(TypeWindowPatch);
                if (inspector == null || window == null)
                    return;                          // NebulaWorld 还没加载，等回调 / 下次重试

                MethodInfo mi = inspector.GetMethod(MethodGuard,
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                MethodInfo mw = window.GetMethod(MethodGuard,
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

                if (mi != null && !_inspectorPatched)
                {
                    _harmony.Patch(mi, prefix: PrefixOf(nameof(InspectorGuard)));
                    _inspectorPatched = true;
                }
                if (mw != null && !_windowPatched)
                {
                    _harmony.Patch(mw, prefix: PrefixOf(nameof(WindowGuard)));
                    _windowPatched = true;
                }

                if (_inspectorPatched && _windowPatched)
                {
                    _installed = true;
                    Plugin.Log.LogInfo("Nebula 兼容: 已在总控面板 / 站体窗口的 _OnUpdate_Prefix 上挂越界保护" +
                                       "（原版 6 行 vs 本站 20 格，多人联机下拖最大量滑块必崩）");
                    try { AppDomain.CurrentDomain.AssemblyLoad -= OnAssemblyLoad; }
                    catch { }
                }
                else if (!_warnedOnce)
                {
                    _warnedOnce = true;
                    Plugin.Log.LogWarning("Nebula 兼容: 没找到 _OnUpdate_Prefix（版本变了？）—— " +
                                          "面板会退回只显示原版行数以免崩溃");
                }
            }
            catch (Exception e)
            {
                if (!_warnedOnce)
                {
                    _warnedOnce = true;
                    Plugin.Log.LogWarning("Nebula 兼容: 挂保护失败（稍后自动重试）: " + e.Message);
                }
            }
        }

        private static HarmonyMethod PrefixOf(string name)
        {
            return new HarmonyMethod(typeof(NebulaCompat).GetMethod(
                name, BindingFlags.Static | BindingFlags.NonPublic));
        }

        private static Type FindType(string fullName)
        {
            try
            {
                Assembly[] asms = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < asms.Length; i++)
                {
                    try
                    {
                        Type t = asms[i].GetType(fullName, false);
                        if (t != null)
                            return t;
                    }
                    catch
                    {
                        // 程序集依赖不全时 GetType 会抛，跳过它
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        // ==================== 两个守卫 ====================

        /// <summary>
        /// 总控面板（<c>UIControlPanelStationInspector</c>）的守卫。
        /// 返回 false = 已经替 Nebula 做完了，别让它再跑（它跑就是 <c>storageUIs[15]</c> 越界）。
        ///
        /// <para>
        /// 参数用 <c>__0</c>（按位置取原方法第 1 个实参），**不能用 <c>__instance</c>、也不能用 <c>__args</c></b>：
        /// </para>
        /// <list type="bullet">
        /// <item>被补的目标是<b>静态</b>方法
        /// <c>static void _OnUpdate_Prefix(UIControlPanelStationInspector __instance)</c>，
        /// 它的形参名字恰好就叫 <c>__instance</c>。我们如果也写 <c>__instance</c>，
        /// Harmony 会当成「实例指针」这个特殊注入名去取 —— 静态方法没有 this，取到的是 null。</item>
        /// <item><c>__args</c> 是「原方法实参数组」，但**本游戏用的 HarmonyX 2.5.5 不支持它**
        /// （源码 <c>HarmonyManipulator.EmitCallParameter</c> 只认 <c>__instance / __result /
        /// __state / __originalMethod / __runOriginal / __exception / ___字段 / __N</c>）。
        /// 写了它每次启动都会报 <c>Parameter __args does not contain a valid index</c>，
        /// 补丁直接挂不上 —— 0.9.85 的保护就是这么「装了个寂寞」的。</item>
        /// </list>
        /// <para><c>__N</c> 是 0 基下标，所以第 1 个参数就是 <c>__0</c>。</para>
        /// </summary>
        private static bool InspectorGuard(UIControlPanelStationInspector __0)
        {
            try
            {
                UIControlPanelStationInspector __instance = __0;
                if (__instance == null)
                    return true;
                // Nebula 的数组访问全在「松手那一帧」的 if 里，其余帧放行完全安全
                if (!Input.GetMouseButtonUp(0))
                    return true;

                int idx = MaxChangeId;
                if (idx < 0)
                    return true;

                UIControlPanelStationStorage[] rows =
                    Patch_ControlPanelInspectorShowAutoSlots.Rows(__instance);
                if (rows == null || idx < rows.Length)
                    return true;                     // 原版范围：交给 Nebula 自己走

                // —— 只有这里才接管 ——
                float v = -1f;
                for (int i = 0; i < rows.Length; i++)
                {
                    UIControlPanelStationStorage r = rows[i];
                    if (r != null && r.index == idx && r.maxSlider != null)
                    {
                        v = r.maxSlider.value;
                        break;
                    }
                }
                Apply(__instance.transport, __instance.stationId, idx, v);
                ResetMaxChangeId();
                Note("总控面板", rows.Length, idx, v);
                return false;
            }
            catch (Exception e)
            {
                // 宁可丢一次滑块改动，也不能让 Nebula 越界把整局搞崩
                Warn(e);
                return false;
            }
        }

        /// <summary>
        /// 站体窗口（<c>UIStationWindow</c>）的守卫。本站窗口的 <c>storageUIs</c> 被我们补到了 10 行，
        /// 正常不会越界；但只要补造失败退回 6 行，同一个雷就会响 —— 一并挡住。
        /// 参数同样用 <c>__0</c>（原因见 <see cref="InspectorGuard"/>）。
        /// </summary>
        private static bool WindowGuard(UIStationWindow __0)
        {
            try
            {
                UIStationWindow __instance = __0;
                if (__instance == null)
                    return true;
                if (!Input.GetMouseButtonUp(0))
                    return true;

                int idx = MaxChangeId;
                if (idx < 0)
                    return true;

                UIStationStorage[] rows = StationPanel.SlotsField != null
                    ? StationPanel.SlotsField.GetValue(__instance) as UIStationStorage[]
                    : null;
                if (rows == null || idx < rows.Length)
                    return true;

                float v = -1f;
                for (int i = 0; i < rows.Length; i++)
                {
                    UIStationStorage r = rows[i];
                    if (r != null && r.index == idx && r.maxSlider != null)
                    {
                        v = r.maxSlider.value;
                        break;
                    }
                }
                Apply(__instance.transport, __instance.stationId, idx, v);
                ResetMaxChangeId();
                Note("站体窗口", rows.Length, idx, v);
                return false;
            }
            catch (Exception e)
            {
                Warn(e);
                return false;
            }
        }

        // ==================== 照抄 Nebula 那五行 ====================

        /// <summary>
        /// 把「最大量」写进对应卡槽。<c>PlanetTransport.SetStationStorage</c> 自带 Nebula 的前缀
        /// （<c>PlanetTransport_Patch.SetStationStorage_Prefix</c>：主机本地生效 + 发 <c>StorageUI</c>
        /// 包给客户端），所以这里直接调它就是 Nebula 原本的语义。
        /// </summary>
        private static void Apply(PlanetTransport transport, int stationId, int idx, float value)
        {
            if (transport == null || idx < 0 || value < 0f)
                return;

            StationComponent[] pool = transport.stationPool;
            if (pool == null || stationId <= 0 || stationId >= pool.Length)
                return;

            StationComponent sc = pool[stationId];
            if (sc == null || sc.storage == null || idx >= sc.storage.Length)
                return;

            StationStore st = sc.storage[idx];
            transport.SetStationStorage(stationId, idx, st.itemId,
                (int)(value * 100f + 0.5f), st.localLogic, st.remoteLogic, GameMain.mainPlayer);
        }

        private static void Note(string where, int rowCount, int idx, float value)
        {
            _tookOver++;
            if (_tookOver > 5)
                return;
            Plugin.Log.LogInfo("Nebula 兼容: " + where + " 第 " + idx + " 格最大量 → " +
                               (value < 0f ? "未找到对应行（已丢弃本次改动）"
                                           : ((int)(value * 100f + 0.5f)).ToString() + "%") +
                               "（下标超出原版 " + rowCount + " 行，已接管，否则 Nebula 会数组越界）");
        }

        private static void Warn(Exception e)
        {
            if (_tookOver > 20)
                return;
            _tookOver++;
            Plugin.Log.LogWarning("Nebula 兼容: 接管面板滑块时出错（本次改动丢弃，已跳过 Nebula 以免崩溃）: " + e);
        }

        // ==================== Nebula 内部状态的反射读写 ====================

        private static int MaxChangeId
        {
            get
            {
                object mgr = StationsUI;
                if (mgr == null || _pMaxChangeId == null)
                    return -1;
                try { return (int)_pMaxChangeId.GetValue(mgr, null); }
                catch { return -1; }
            }
        }

        private static void ResetMaxChangeId()
        {
            object mgr = StationsUI;
            if (mgr == null || _pMaxChangeId == null)
                return;
            try { _pMaxChangeId.SetValue(mgr, IsHost ? -1 : -2, null); }
            catch { }
        }

        private static object StationsUI
        {
            get
            {
                object session = Session;
                if (session == null)
                    return null;
                if (_pStationsUI == null)
                {
                    _pStationsUI = session.GetType().GetProperty("StationsUI");
                    if (_pStationsUI == null)
                    {
                        _chainBroken = true;
                        return null;
                    }
                }
                object mgr = null;
                try { mgr = _pStationsUI.GetValue(session, null); }
                catch { return null; }
                if (mgr != null && _pMaxChangeId == null)
                {
                    _pMaxChangeId = mgr.GetType().GetProperty("StorageMaxChangeId");
                    if (_pMaxChangeId == null)
                        _chainBroken = true;
                }
                return mgr;
            }
        }

        private static object Session
        {
            get
            {
                if (_chainBroken)
                    return null;
                if (_pSession == null)
                {
                    Type t = FindType(TypeMultiplayer);
                    if (t == null)
                        return null;                 // 还没加载：不缓存失败，下次再找
                    _pSession = t.GetProperty("Session", BindingFlags.Static | BindingFlags.Public);
                    if (_pSession == null)
                    {
                        _chainBroken = true;
                        return null;
                    }
                }
                try { return _pSession.GetValue(null, null); }
                catch { return null; }
            }
        }

        private static bool IsHost
        {
            get
            {
                object session = Session;
                if (session == null)
                    return true;                     // 单机 / 已退出联机：按主机处理
                try
                {
                    if (_pLocalPlayer == null)
                        _pLocalPlayer = session.GetType().GetProperty("LocalPlayer");
                    object lp = _pLocalPlayer != null ? _pLocalPlayer.GetValue(session, null) : null;
                    if (lp == null)
                        return true;
                    if (_pIsHost == null)
                        _pIsHost = lp.GetType().GetProperty("IsHost");
                    if (_pIsHost == null)
                        return true;
                    return (bool)_pIsHost.GetValue(lp, null);
                }
                catch
                {
                    return true;
                }
            }
        }
    }
}
