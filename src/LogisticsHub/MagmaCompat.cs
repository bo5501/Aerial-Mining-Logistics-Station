using HarmonyLib;

namespace LogisticsHub
{
    /// <summary>
    /// 【0.9.85】星环「岩浆 / 深层熔岩 / 熔融金属 不许设为星际供应」的豁免。
    ///
    /// <para><b>现象</b>（玩家实测，星环 + 本站）：总控面板里把 <b>岩浆(6251)</b> /
    /// <b>深层熔岩(6202)</b> 的「星际供应」改成别的（仓储 / 需求）之后，就再也改不回
    /// 「星际供应」了 —— 按钮点了没反应，行里始终显示「星际仓储」。</para>
    ///
    /// <para><b>根因：不是本站的 bug，是星环刻意写死的</b></para>
    /// <code>
    /// // ProjectOrbitalRing/Patches/Logic/AddVein/StellarStationBanMagma.cs
    /// [HarmonyPrefix] PlanetTransport.SetStationStorage(...)
    ///   if (station.isStellar &amp;&amp; (itemId == 6202 || itemId == 6203 || itemId == 6251))
    ///       if (remoteLogic == Supply) remoteLogic = None;      // ← 静默改成「仓储」
    /// </code>
    /// <para>
    /// 6202 = 深层熔岩、6203 = 熔融金属、6251 = 岩浆，全是星环自己的流体。
    /// 星环 v0.7.6 的更新日志写得很清楚：
    /// 「岩浆，深层岩浆，熔融金属 从不可进入物流塔，更改为，在物流塔不可选择为星际供应，放开行星内物流」
    /// —— 这是它的**玩法设计**（逼玩家就地加工，不许把原汤运到别的星球），不是 bug。
    /// </para>
    /// <para>
    /// 完整链路：点「星际供应」→ 原版 <c>SetStationStorage</c> → 星环的 Prefix 把
    /// <c>remoteLogic</c> 从 Supply 改成 None → 原版照 None 写回卡槽 → 面板刷新后仍显示
    /// 「星际仓储」。需求(2) / 仓储(0) 不在它的拦截范围内，所以那两个改得动、只有「供应」改不动。
    /// </para>
    ///
    /// <para><b>本 mod 为什么要豁免</b></para>
    /// <para>
    /// 本站的定位就是「从熔岩海里把岩浆抽上来、跨星系运走」。星环那条限制的前提是
    /// 「岩浆只能靠它的机器就地加工」，而本站的自动矿格是**另一种**产出方式；
    /// 被静默改成仓储，等于功能废掉一半（站里堆满岩浆、别的星球永远收不到）。
    /// </para>
    ///
    /// <para><b>做法：记录原意 + 事后还原（不改星环的代码）</b></para>
    /// <list type="number">
    /// <item><c>Priority.First</c> 的前缀：在星环动手之前，把调用方**原本想要**的
    ///       <c>remoteLogic</c> 记下来（只记「本站 + 这三个流体 + 原本就是供应」这一种）；</item>
    /// <item><c>Priority.Last</c> 的前缀：等星环（Normal 优先级）跑完，如果发现它把值改掉了，
    ///       就把原意写回去 —— 原版随后拿到的就是「供应」。</item>
    /// </list>
    /// <para>
    /// 为什么不去给星环那个 Prefix 再挂一个 Prefix：那个方法本身已经是 Harmony 的补丁了，
    /// 它被调用时走的是**打补丁那一刻缓存的委托指针**，我们后加的补丁不一定生效
    /// （Harmony 会把 MethodInvoker 缓存住）。而「两个前缀 + 优先级」只依赖 Harmony
    /// 的确定性排序，跟谁先打补丁无关。
    /// </para>
    /// <para>
    /// 只对<b>本站</b>（<c>entityPool[sc.entityId].protoId == C.ItemId</c>）生效：
    /// 原版物流塔、星环自己的太空港一律照旧，不改别人的玩法。
    /// 想按星环原本的设计玩，把配置 <c>Compat/AllowMagmaSupply</c> 改成 <c>false</c>。
    /// </para>
    /// </summary>
    internal static class MagmaCompat
    {
        /// <summary>深层熔岩（星环自己的流体）。</summary>
        internal const int DeepMagmaItemId = 6202;
        /// <summary>熔融金属（星环自己的流体）。</summary>
        internal const int MoltenMetalItemId = 6203;
        /// <summary>岩浆 —— 熔岩海的海洋资源，见 <see cref="OrbitalRingCompat.MagmaItemId"/>。</summary>
        internal const int MagmaItemId = OrbitalRingCompat.MagmaItemId;

        /// <summary>这三个流体是不是星环禁止「星际供应」的那一组。</summary>
        internal static bool IsBannedFluid(int itemId)
        {
            return itemId == DeepMagmaItemId || itemId == MoltenMetalItemId || itemId == MagmaItemId;
        }

        /// <summary>这个站是不是本站（<c>entityPool[entityId].protoId == 8100</c>）。</summary>
        internal static bool IsOurs(PlanetTransport transport, int stationId)
        {
            if (transport == null)
                return false;
            StationComponent sc = transport.GetStationComponent(stationId);
            if (sc == null || sc.id <= 0 || !sc.isStellar)
                return false;
            PlanetFactory f = transport.factory;
            if (f == null || f.entityPool == null || sc.entityId <= 0 ||
                sc.entityId >= f.entityPool.Length)
                return false;
            return f.entityPool[sc.entityId].protoId == C.ItemId;
        }

        private static bool _logged;

        /// <summary>第一次真的把「供应」救回来时打一行，之后不再刷。</summary>
        internal static void NoteRestored(int stationId, int slot, int itemId)
        {
            if (_logged)
                return;
            _logged = true;
            string name = "#" + itemId;
            try
            {
                ItemProto p = LDB.items.Select(itemId);
                if (p != null && !string.IsNullOrEmpty(p.name))
                    name = p.name;
            }
            catch
            {
            }
            Plugin.Log.LogInfo("星环兼容: 站 id=" + stationId + " 第 " + (slot + 1) + " 格（" + name +
                               "）的「星际供应」已保住 —— 星环 StellarStationBanMagma 会把它静默改成仓储，" +
                               "本站豁免了这条（配置 Compat/AllowMagmaSupply）");
        }
    }

    /// <summary>
    /// 两条前缀：<see cref="Capture"/> 记原意，<see cref="Restore"/> 把星环改掉的值还原。
    /// 详见 <see cref="MagmaCompat"/> 的类注释。
    /// </summary>
    [HarmonyPatch(typeof(PlanetTransport), nameof(PlanetTransport.SetStationStorage))]
    internal static class Patch_MagmaSupplyKeep
    {
        [System.ThreadStatic] private static ELogisticStorage _want;
        [System.ThreadStatic] private static int _wantStation;
        [System.ThreadStatic] private static int _wantSlot;
        [System.ThreadStatic] private static int _wantItem;
        [System.ThreadStatic] private static bool _captured;

        /// <summary>
        /// 星环动手之前：记下调用方想要的 <c>remoteLogic</c>。
        ///
        /// <para>
        /// 参数用 <c>__instance</c> 是安全的：被补的是原版 <c>SetStationStorage</c>（实例方法），
        /// 不是星环那个形参恰好叫 <c>__instance</c> 的静态 Prefix。
        /// </para>
        /// </summary>
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static void Capture(PlanetTransport __instance, int stationId, int storageIdx,
                                    int itemId, ELogisticStorage remoteLogic)
        {
            _captured = false;
            try
            {
                if (!Plugin.AllowMagmaSupply || !ModCompat.HasOrbitalRing)
                    return;                          // 没装星环 / 配置关掉：本来就没有这条限制
                if (remoteLogic != ELogisticStorage.Supply)
                    return;                          // 只保「星际供应」，需求 / 仓储不拦也不管
                if (!MagmaCompat.IsBannedFluid(itemId))
                    return;
                if (!MagmaCompat.IsOurs(__instance, stationId))
                    return;                          // 别人的站：保持星环的规则

                _want = remoteLogic;
                _wantStation = stationId;
                _wantSlot = storageIdx;
                _wantItem = itemId;
                _captured = true;
            }
            catch
            {
                _captured = false;                   // 任何异常都退回星环的行为，不冒险
            }
        }

        /// <summary>
        /// 星环（Normal 优先级）跑完之后：发现值被改掉了就写回原意。
        /// <c>Priority.Last</c> 保证排在它后面，与原版谁先打补丁无关。
        /// </summary>
        [HarmonyPrefix]
        [HarmonyPriority(Priority.Last)]
        private static void Restore(int stationId, int storageIdx, ref ELogisticStorage remoteLogic)
        {
            if (!_captured)
                return;
            _captured = false;
            try
            {
                if (stationId != _wantStation || storageIdx != _wantSlot)
                    return;
                if (remoteLogic == _want)
                    return;                          // 没人改过（没装星环 / 星环改版了）
                remoteLogic = _want;
                MagmaCompat.NoteRestored(stationId, storageIdx, _wantItem);
            }
            catch
            {
                // 还原失败就按星环的结果走，不抛给原版
            }
        }
    }
}
