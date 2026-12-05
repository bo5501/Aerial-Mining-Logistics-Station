using System;
using HarmonyLib;
using UnityEngine;

namespace LogisticsHub
{
    /// <summary>
    /// 【0.9.44】<c>storage</c>（卡槽）与 <c>priorityLocks</c>（优先级锁）的长度必须严格相等。
    ///
    /// 原版这两处的分配都天然对齐：
    ///   · <c>StationComponent.Init</c>  → 两个数组都用 <c>_desc.stationMaxItemKinds</c> 建；
    ///   · <c>StationComponent.Import</c> → <c>storage</c> 按存档长度建，<c>priorityLocks</c>
    ///     也按存档里写的长度建（存档版本 &lt; 7 时用 <c>storage.Length</c> 兜底）。
    ///
    /// 而 0.10.x 的星际派单是拿**格子下标**去索引 <c>priorityLocks</c> 的：
    /// <code>
    /// GalacticTransport.GameTick
    ///   → StationComponent.DetermineDispatch(...)
    ///       priorityLocks[reference.supplyIndex].priorityIndex   // ← 下标就是 storage 下标
    ///       priorityLocks[reference.demandIndex].priorityIndex
    /// </code>
    /// 下标来自遥距配对（<c>RematchRemotePairs</c> 扫的是 <c>storage.Length</c> 全区间），
    /// 所以只要 <c>priorityLocks</c> 比 <c>storage</c> 短，就**必抛**
    /// <c>IndexOutOfRangeException</c>，而且是在物流派单里抛，玩家看到的就是
    /// 「<c>GalacticTransport</c> / <c>StationComponent.DetermineDispatch</c> 数组索引越界」。
    ///
    /// 这颗雷是 0.6.x～0.9.43 的 <c>Patch_StationStorageGrow</c> 埋的：它挂在
    /// <c>StationComponent.Import</c> 后缀上，**只扩 <c>storage</c>、不扩 <c>priorityLocks</c>**，
    /// 而且没有「是不是本站」的判断 —— 于是读一次档，存档里**所有**物流站
    /// （含原版星际物流运输站）的卡槽都被扩到 20，锁还是原长度。
    ///
    /// 顺带解释第二个现象：<see cref="Patch_StationSlots"/> 让每个站体窗口都只有 10 个
    /// <c>UIStationStorage</c>，而原版窗口高度是按 <c>76 × storage.Length</c> 算的 ——
    /// 原版站被扩成 20 格之后，窗口按 20 行撑高、实际只画得出 10 行，
    /// 玩家看到的就是「星际物流运输站界面变成 10 个卡槽 + 底下大片空白」。
    ///
    /// 现在的做法分两层：
    ///   1) 读档巡检（<see cref="Patch_FactoryImportRepair"/>，挂在 <c>PlanetFactory.Import</c>
    ///      后缀 —— 此时 <c>entityPool</c> 与 <c>transport.stationPool</c> 都已导入完毕，
    ///      能可靠判定「是不是本站」）：
    ///        · 本站 → <c>storage</c> 与 <c>priorityLocks</c> 一起补齐到 <see cref="C.MaxItemKinds"/>；
    ///        · 别的站 → **按 <c>priorityLocks</c> 的长度把 <c>storage</c> 还原**。
    ///          那个长度正好是它被误扩之前的真实格数（原版站 5、老站 10…），
    ///          等于把玩家存档里被我们改坏的部分改回去。
    ///   2) 运行时兜底（<see cref="Patch_DispatchGuard"/>，每秒一次）：只**补长**、绝不截短，
    ///      保证任何没走巡检的路径（蓝图粘贴、别的 mod 造的站…）也不会再把派单炸掉。
    ///   3) **改长度就必须重建远程配对**（<see cref="RequestRebuild"/> / <see cref="GuardFast"/>）。
    ///      这是 0.9.53 补上的一层：<c>remotePairs[]</c> 里缓存的
    ///      <c>supplyIndex / demandIndex</c> 是**建表那一刻**的 <c>storage</c> 下标，
    ///      卡槽一变长（本站 6→20）新格子就永远匹配不到货源，一变短（别人的站 20→5）
    ///      旧下标就直接越界 —— 前者是「不送货」，后者是「运输一会儿之后报错」。
    /// </summary>
    internal static class StationSlots
    {
        // ==================== 对外入口 ====================

        private static bool _needRebuild;
        private static string _rebuildWhy;
        private static long _sig = -1;

        /// <summary>
        /// 【0.9.86】需要重算「行星内」配对表（<c>PlanetTransport.RefreshStationTraffic</c>）的行星。
        ///
        /// <para>
        /// 原版有两张配对表，我们原来只修了星际那张：
        ///   · <c>GalacticTransport.RefreshTraffic</c> → <c>remotePairs</c>（星际货船）；
        ///   · <c>PlanetTransport.RefreshStationTraffic</c> → <c>localPairs</c>（行星内无人机）。
        /// </para>
        /// <para>
        /// 本地那张只在「读档 / 拆站 / <c>SetStationStorage</c>」时重建，**建站不重建**
        /// （建完站玩家一定会配货，配货那次会顺带刷新，原版靠这个兜住）。
        /// 本站是自动配货、直接写卡槽，所以同星球先放好的行星内物流塔，它的
        /// <c>localPairs</c> 里永远没有本站 —— 无人机同样不来取货。
        /// </para>
        /// </summary>
        private static readonly System.Collections.Generic.List<int> _localPlanets =
            new System.Collections.Generic.List<int>(4);

        /// <summary>
        /// 【0.9.53】请求重建全星系远程配对表（<c>GalacticTransport.RefreshTraffic()</c>）。
        ///
        /// 只要 <c>storage.Length</c> 变了就必须重建，两个方向都会坏：
        ///   · **变短**（<see cref="Restore"/> 把被误扩的别人的站截回原长度）——
        ///     <c>remotePairs[]</c> 里缓存的 <c>supplyIndex / demandIndex</c> 可能是
        ///     已经不存在的高位下标，<c>DetermineDispatch</c> 里
        ///     <c>other.storage[local1.demandIndex]</c> 直接
        ///     <c>IndexOutOfRangeException</c>（玩家报的「运输一会儿之后报错」就是这个：
        ///     读档时星球工厂是懒加载的，配对表先按 20 格建好，等玩家飞到那颗星、
        ///     <c>PlanetFactory.Import</c> 把站截回 5~6 格，配对表就过期了，
        ///     要等派单轮转到那一条才会炸，所以看起来是「运输一会儿才报错」）。
        ///   · **变长**（<see cref="Grow"/> 把本站从 6 格补到 20 格）——
        ///     新格子没有配对记录，远程供货永远匹配不到它们，
        ///     表现是「右列 10 格矿物全配好了却没人来拉货」，也就是「不送货」。
        ///
        /// 不在这里直接调 <c>RefreshTraffic</c>：这个方法可能在
        /// <c>PlanetFactory.Import</c>（读档任务）里被调到，那时星系数据未必齐；
        /// 统一推迟到 <c>GalacticTransport.GameTick</c> 的 Prefix（<see cref="GuardFast"/>），
        /// 那是所有 <c>DetermineDispatch</c> 之前，等于零窗口。
        /// </summary>
        public static void RequestRebuild(string why)
        {
            if (!_needRebuild)
                _rebuildWhy = why;
            _needRebuild = true;
        }

        /// <summary>
        /// 已经有人请求过重建、<see cref="GuardFast"/> 还没消费掉。
        ///
        /// <para>
        /// 【0.9.86】给「卡槽内容签名」那层用的：<c>RefreshTraffic</c> 是
        /// O(站数² × 格数²) 的全星系重算，一次已经够贵了，同一帧里
        /// 「自动配货请求 + 签名变化请求」不能各来一次。签名那层看到这个为 true
        /// 就只更新基线、不重复请求 —— 反正那一次重建会把全星系的配对表重算一遍，
        /// 我们新写的格子一定在里面。
        /// </para>
        /// </summary>
        public static bool RebuildPending
        {
            get { return _needRebuild; }
        }

        /// <summary>
        /// 【0.9.86】请求重算某颗行星的**行星内**配对表（无人机那张）。
        /// 与 <see cref="RequestRebuild"/> 一样推迟到 <c>GalacticTransport.GameTick</c> 再执行。
        /// </summary>
        public static void RequestLocal(int planetId)
        {
            if (planetId <= 0)
                return;
            if (!_localPlanets.Contains(planetId))
                _localPlanets.Add(planetId);
            if (!_needRebuild)
                _rebuildWhy = "本站卡槽内容变化（行星 " + planetId + "）";
            _needRebuild = true;
        }

        /// <summary>本站卡槽补齐（幂等，正常只在老存档第一次跑到时真正动手）。</summary>
        public static void Ensure(StationComponent sc)
        {
            if (sc == null || sc.storage == null)
                return;
            if (sc.storage.Length < C.MaxItemKinds)
                Grow(sc, C.MaxItemKinds);
            SyncLocks(sc, true);
        }

        /// <summary>
        /// 【0.9.80】按需加长右列（自动矿）——「这颗星球资源种类比 10 格多」时用。
        ///
        /// <paramref name="need"/> 是**总格数**（含左列 10 格），会被夹在
        /// <c>[MaxItemKinds, HardMaxItemKinds]</c> 之间：只长不缩，且绝不超过硬上限。
        /// 返回 true = 真的动过（调用方手里的 <c>sc.storage</c> 引用已经失效，必须重新取）。
        ///
        /// 为什么要动态长：<c>StationMiner.Store</c> 在右列找不到空槽时返回 false，
        /// <c>MineMixed</c> 会把这一轮采矿直接掐掉 —— 12 种资源的星球配 10 格，
        /// 那 2 种永远采不出来，玩家看到的是「这颗星球完全不采矿」。
        /// 长度一变必须 <see cref="RequestRebuild"/>，否则远程配对表还是旧下标。
        /// </summary>
        public static bool EnsureCapacity(StationComponent sc, int need)
        {
            if (sc == null || sc.storage == null)
                return false;
            int target = Mathf.Clamp(need, C.MaxItemKinds, C.HardMaxItemKinds);
            if (sc.storage.Length >= target)
                return false;
            Grow(sc, target);
            SyncLocks(sc, false);
            return true;
        }

        /// <summary>读档巡检：整星球的站走一遍，该补的补、该还原的还原。</summary>
        public static void Repair(PlanetFactory f)
        {
            if (f == null || f.transport == null || f.transport.stationPool == null || f.entityPool == null)
                return;

            StationComponent[] pool = f.transport.stationPool;
            int n = Mathf.Min(f.transport.stationCursor, pool.Length);
            if (n <= 1)
                return;

            int grown = 0, shrunk = 0, patched = 0;
            string lost = "";

            for (int i = 1; i < n; i++)
            {
                StationComponent sc = pool[i];
                if (sc == null || sc.id != i || sc.storage == null)
                    continue;

                if (StationPanel.IsOurs(f, sc))
                {
                    int before = sc.storage.Length;
                    Ensure(sc);
                    if (sc.storage.Length != before)
                        grown++;
                    // 【0.9.88】读档后强制重建一次行星内配对表：星环的 RematchLocalPairs
                    // 会把星际站排除在候选之外，而读档时那次重建可能早于本站被认出来。
                    // 这里是「每颗行星只请求一次」，代价可以忽略。
                    RequestLocal(f.planet != null ? f.planet.id : 0);
                    continue;
                }

                // ---- 别的站：storage 比 priorityLocks 长 = 被我们 0.9.43 及更早版本误扩过 ----
                int lockLen = sc.priorityLocks != null ? sc.priorityLocks.Length : 0;
                if (lockLen <= 0)
                {
                    // 连锁数组都没有（极老存档 / 别的 mod 造的站）：补一份等长的，别再让它炸派单
                    SyncLocks(sc, false);
                    patched++;
                    continue;
                }

                if (sc.storage.Length > lockLen)
                {
                    lost += Restore(sc, lockLen);
                    shrunk++;
                }
                else if (sc.priorityLocks == null || sc.priorityLocks.Length < sc.storage.Length)
                {
                    SyncLocks(sc, false);
                    patched++;
                }
            }

            if (grown > 0 || shrunk > 0 || patched > 0)
            {
                string msg = "卡槽巡检: 本站补齐 " + grown + " 座, 非本站还原 " + shrunk +
                             " 座, 补锁 " + patched + " 座";
                if (lost.Length > 0)
                    msg += "；还原时无处安放的货物已丢弃:" + lost;
                if (lost.Length > 0)
                    Plugin.Log.LogWarning(msg);
                else
                    Plugin.Log.LogInfo(msg);
            }
        }

        /// <summary>运行时兜底：把「锁比卡槽短」的站补长（不截短，不动别人的货）。</summary>
        public static void Guard(GalacticTransport gt)
        {
            if (gt == null || gt.stationPool == null)
                return;
            StationComponent[] pool = gt.stationPool;
            int fixedCount = 0;
            for (int i = 1; i < pool.Length; i++)
            {
                StationComponent sc = pool[i];
                if (sc == null || sc.storage == null)
                    continue;
                if (sc.priorityLocks != null && sc.priorityLocks.Length >= sc.storage.Length)
                    continue;
                int before = sc.priorityLocks != null ? sc.priorityLocks.Length : 0;
                SyncLocks(sc, false);
                fixedCount++;
                if (fixedCount <= 4)
                    Plugin.Log.LogWarning("派单保护: 站 gid=" + sc.gid + " 的 priorityLocks(" + before +
                                          ") 短于卡槽(" + sc.storage.Length +
                                          ")，已补长 —— 否则原版 DetermineDispatch 会数组越界");
            }
            if (fixedCount > 4)
                Plugin.Log.LogInfo("派单保护: 另有 " + (fixedCount - 4) + " 座站已补锁");
        }

        /// <summary>
        /// 【0.9.53】每帧一次的重建闸门（O(站数)，只做长度签名比对）。
        ///
        /// 三种触发：
        ///   ① <see cref="RequestRebuild"/> 显式请求（本站补格 / 别人的站还原 / 海洋格补配）；
        ///   ② 长度签名变了 —— 兜住我们没预料到的路径（蓝图粘贴、别的 mod 造的站、
        ///      别的 mod 自己改 <c>storage</c>）；
        ///   ③ 首次运行只记签名，不重建（读档时配对表本来就是新算的）。
        ///
        /// 挂在 <c>GalacticTransport.GameTick</c> 的 Prefix：比它里面所有
        /// <c>DetermineDispatch</c> 都早，所以重建完立刻就是新表，没有窗口期。
        /// </summary>
        public static void GuardFast(GalacticTransport gt)
        {
            if (gt == null || gt.stationPool == null)
                return;

            // 【0.9.88】星环行星内配对豁免的收尾兜底（正常在 Postfix 里就还原了）
            Patch_LocalPairsIncludeOurs.FlushPending();

            StationComponent[] pool = gt.stationPool;
            int n = Mathf.Min(gt.stationCursor, pool.Length);

            long sig;
            unchecked
            {
                sig = 17L;
                for (int i = 1; i < n; i++)
                {
                    StationComponent sc = pool[i];
                    if (sc == null || sc.gid != i || sc.storage == null)
                        continue;
                    sig = sig * 31L + (long)(i + 1) * sc.storage.Length;
                }
            }

            bool forced = _needRebuild;
            bool changed = _sig >= 0 && sig != _sig;
            _sig = sig;
            if (!forced && !changed)
                return;

            string why = forced ? _rebuildWhy : "卡槽长度变化（未预期的路径）";
            _needRebuild = false;
            _rebuildWhy = null;

            gt.RefreshTraffic();
            FlushLocal();
            Plugin.Log.LogInfo("远程配对重建: " + why +
                               " —— 否则过期下标会让 DetermineDispatch 数组越界，新卡槽也匹配不到货源");
        }

        /// <summary>
        /// 把 <see cref="RequestLocal"/> 攒下的行星重算一遍「行星内」配对表。
        /// 只动玩家已加载的工厂（没加载的行星在 <c>PlanetFactory.Import</c> 里本来就会重建一次）。
        /// </summary>
        private static void FlushLocal()
        {
            if (_localPlanets.Count == 0)
                return;
            try
            {
                GameData data = GameMain.data;
                PlanetFactory[] fs = data != null ? data.factories : null;
                if (fs != null)
                {
                    int n = Mathf.Min(data.factoryCount, fs.Length);
                    for (int i = 0; i < n; i++)
                    {
                        PlanetFactory f = fs[i];
                        if (f == null || f.transport == null || f.planet == null)
                            continue;
                        if (!_localPlanets.Contains(f.planet.id))
                            continue;
                        f.transport.RefreshStationTraffic();
                        Plugin.Log.LogInfo("行星内配对重建: 行星 " + f.planet.id +
                                           " —— 自动配货写卡槽没走 SetStationStorage，本地那张表也得重算");
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("行星内配对重建失败（不影响星际）: " + e.Message);
            }
            _localPlanets.Clear();
        }

        // ==================== 实现 ====================

        private static void Grow(StationComponent sc, int target)
        {
            StationStore[] st = sc.storage;
            target = Mathf.Clamp(target, st.Length, C.HardMaxItemKinds);
            if (target <= st.Length)
                return;

            var bigger = new StationStore[target];
            Array.Copy(st, bigger, st.Length);

            int extra = GameMain.history != null ? GameMain.history.remoteStationExtraStorage : 0;
            long capL = (long)C.MaxItemCount + (extra > 0 ? extra : 0);
            int cap = capL > int.MaxValue ? int.MaxValue : (int)capL;
            int autoCap = MiningTech.AutoSlotCap(extra);

            for (int i = st.Length; i < target; i++)
            {
                bigger[i].itemId = 0;
                bigger[i].count = 0;
                bigger[i].inc = 0;
                bigger[i].max = i >= C.AutoSlotStart ? autoCap : cap;
                bigger[i].localLogic = ELogisticStorage.None;
                bigger[i].remoteLogic = ELogisticStorage.None;
            }

            sc.storage = bigger;
            Plugin.Log.LogInfo("本站卡槽补齐: 站 id=" + sc.id + " " + st.Length + " → " + target +
                               "（1~" + C.ManualSlots + " 手动 / " + (C.AutoSlotStart + 1) + "~" +
                               target + " 自动矿）");
            // 新格子必须重新配对，否则远程供货匹配不到它们（「不送货」）
            RequestRebuild("本站卡槽 " + st.Length + "→" + target + "（站 id=" + sc.id + "）");
        }

        /// <summary>把 <c>priorityLocks</c> 对齐到 <c>storage</c> 的长度。</summary>
        private static void SyncLocks(StationComponent sc, bool allowShrink)
        {
            if (sc == null || sc.storage == null)
                return;
            int n = sc.storage.Length;
            StationPriorityLock[] locks = sc.priorityLocks;
            if (locks != null && locks.Length == n)
                return;
            if (locks != null && locks.Length > n && !allowShrink)
                return;

            var nw = new StationPriorityLock[n];
            if (locks != null)
                Array.Copy(locks, nw, Mathf.Min(locks.Length, n));
            sc.priorityLocks = nw;
        }

        /// <summary>
        /// 把被误扩的卡槽还原成 <paramref name="keep"/> 格。丢弃区里还有货的格子先尝试
        /// 合并进保留区的同种格（不超 max），实在放不下的才计入返回值（随日志报出来）。
        /// </summary>
        private static string Restore(StationComponent sc, int keep)
        {
            StationStore[] st = sc.storage;
            var orig = new StationStore[keep];
            Array.Copy(st, orig, keep);

            string lost = "";
            for (int i = keep; i < st.Length; i++)
            {
                if (st[i].itemId <= 0 || st[i].count <= 0)
                    continue;

                int left = st[i].count;
                for (int j = 0; j < keep && left > 0; j++)
                {
                    if (orig[j].itemId != st[i].itemId)
                        continue;
                    long room = (long)orig[j].max - orig[j].count;
                    if (room <= 0)
                        continue;
                    int move = (int)Math.Min(room, left);
                    orig[j].count += move;
                    orig[j].inc += Mathf.RoundToInt(st[i].inc * (move / (float)st[i].count));
                    left -= move;
                }

                if (left > 0)
                    lost += " " + ItemName(st[i].itemId) + "×" + left;
            }

            int wasSlots = sc.storage.Length;
            sc.storage = orig;
            SyncLocks(sc, true);

            Plugin.Log.LogWarning("非本站卡槽还原: 站 id=" + sc.id + " " + wasSlots + " → " + keep +
                                  " 格（0.9.43 及更早版本把它一起扩成了 20 格）");
            // 【0.9.53】截短之后配对表里可能留着 [keep, wasSlots) 的下标 ——
            // 不重建就会在 DetermineDispatch 里 other.storage[demandIndex] 越界崩溃。
            RequestRebuild("非本站卡槽 " + wasSlots + "→" + keep + "（站 id=" + sc.id + "）");
            return lost;
        }

        private static string ItemName(int itemId)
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
    }

    /// <summary>
    /// 读档巡检挂点。选 <c>PlanetFactory.Import</c> 而不是 <c>StationComponent.Import</c>：
    /// 后者跑的时候 <c>entityPool</c> 还没导完，判不出「这个站是不是我们的」，
    /// 而这正是 0.9.43 及更早版本把原版站一起扩掉的根因。
    /// </summary>
    [HarmonyPatch(typeof(PlanetFactory), "Import")]
    internal static class Patch_FactoryImportRepair
    {
        private static void Postfix(PlanetFactory __instance)
        {
            try
            {
                StationSlots.Repair(__instance);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("卡槽巡检失败: " + e.Message);
            }
            // 【0.9.73】读档 / 进星球时再补一次静态索引表（幂等）。
            // 原版 HasEnemyBuildingNear 等直接解引用 PrefabDescByModelIndex[modelIndex]，
            // 我们那一格是 null 就会在「点开建筑 + 附近有黑雾基地」时崩。
            try { StaticTables.Ensure(); }
            catch (Exception e) { Plugin.Log.LogWarning("补静态表失败: " + e.Message); }
        }
    }

    /// <summary>
    /// 运行时兜底：原版派单入口前每秒检查一次「锁 ≥ 卡槽」，补长后再放行。
    /// Prefix 跑在 <c>GameTick</c> 里所有 <c>DetermineDispatch</c> 之前，
    /// 所以同一帧就能挡掉越界。
    /// </summary>
    [HarmonyPatch(typeof(GalacticTransport), nameof(GalacticTransport.GameTick))]
    internal static class Patch_DispatchGuard
    {
        private static long _next;

        private static void Prefix(GalacticTransport __instance)
        {
            try
            {
                // 【0.9.53】每帧：卡槽长度一变就重建远程配对表（O(站数)，只比签名）。
                // 必须放在补锁巡检之前 —— 重建会顺带把 remotePairOffsets 清成 0，
                // 补锁巡检本身不受影响，但顺序上先重建能让同一帧的派单用上新表。
                StationSlots.GuardFast(__instance);

                long t = GameMain.gameTick;
                if (t < _next)
                    return;
                _next = t + 60;
                StationSlots.Guard(__instance);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("派单保护失败: " + e.Message);
            }
        }
    }

    /// <summary>
    /// 【0.9.78】<c>DetermineDispatch</c> 最后一层保险：**放行之前先验一条配对**。
    ///
    /// 前面两层（<see cref="StationSlots.GuardFast"/> 的重建、<see cref="StationSlots.Guard"/>
    /// 的补锁）是「不让它坏」；这一层是「万一还是坏了，也别让游戏崩」。
    ///
    /// 原版 <c>DetermineDispatch</c> 一进方法就直接拿缓存的配对下标去索引：
    /// <code>
    /// this.priorityLocks[local1.supplyIndex]        // 供应商的锁
    /// other.priorityLocks[local1.demandIndex]       // 需求方的锁
    /// this.storage[local1.supplyIndex]              // 供应商的卡槽
    /// other.storage[local1.demandIndex]             // 需求方的卡槽  ← 玩家报的崩溃点
    /// </code>
    /// 四个下标都来自**建表那一刻**的 <c>storage.Length</c>。只要有一处对不上就必抛
    /// <c>IndexOutOfRangeException</c>，而且是抛在物流任务线程里，整局报错。
    ///
    /// 做法刻意选「让原版自己早退」而不是 <c>return false</c>：
    /// <c>DetermineDispatch</c> 上还挂着星环的 Prefix/Postfix 成对操作
    /// （<c>warperCount += 20</c> / <c>-= 20</c>）。如果我们的 Prefix 返回 false，
    /// 原方法被跳过，星环那个 <c>-= 20</c> 能不能跑取决于 Harmony 的版本行为 ——
    /// 赌错就是把 <c>warperCount</c> 永久加高 20。改成「临时把
    /// <c>remotePairOffsets</c> 置 null，原版在方法开头
    /// <c>if (remotePairOffsets == null || ...) return;</c> 直接返回」，
    /// 我们照常返回 true，星环的 Prefix/Postfix 一进一出完全对称，没有任何副作用。
    /// 随后在 Postfix 里把原数组放回去。
    ///
    /// 顺序要求：本 Prefix 必须**最后**跑（<c>Priority.Last</c>），这样星环的
    /// <c>+20</c> 已经加过，后面只剩原方法体和 Postfix，配对关系不会被别的 Prefix 打乱。
    /// </summary>
    [HarmonyPatch(typeof(StationComponent), nameof(StationComponent.DetermineDispatch))]
    internal static class Patch_DispatchPairGuard
    {
        private static bool _failed;
        private static int _blocked;

        [HarmonyPriority(Priority.Last)]
        private static void Prefix(StationComponent __instance, int priorityIndex,
                                   StationComponent[] gStationPool, ref int[] __state)
        {
            __state = null;
            if (_failed || __instance == null || gStationPool == null)
                return;

            try
            {
                int[] off = __instance.remotePairOffsets;
                SupplyDemandPair[] pairs = __instance.remotePairs;
                int[] proc = __instance.remotePairProcesses;
                if (off == null || pairs == null || proc == null)
                    return;                                  // 原版自己会早退
                if (off.Length < 7 || proc.Length < 6)
                    return;                                  // 结构不对：交给原版，别乱动
                if (priorityIndex < 0 || priorityIndex > 5)
                    return;

                int total = off[6];
                if (total <= 0)
                    return;                                  // 原版自己会早退

                int seg = off[priorityIndex + 1] - off[priorityIndex];
                if (seg <= 0)
                    return;                                  // 原版自己会早退

                int idx = proc[priorityIndex] % seg + off[priorityIndex];
                if (idx < 0 || idx >= pairs.Length || idx >= total)
                {
                    Block(__instance, ref __state, "配对数组下标越界（idx=" + idx + " / " + pairs.Length + "）");
                    return;
                }

                SupplyDemandPair p = pairs[idx];
                StationComponent sup = p.supplyId > 0 && p.supplyId < gStationPool.Length
                    ? gStationPool[p.supplyId] : null;
                StationComponent dem = p.demandId > 0 && p.demandId < gStationPool.Length
                    ? gStationPool[p.demandId] : null;
                if (sup == null || dem == null || sup.storage == null || dem.storage == null)
                    return;                                  // 原版对 null 有判空分支，不插手

                int sl = sup.storage.Length;
                int dl = dem.storage.Length;
                int pl = sup.priorityLocks != null ? sup.priorityLocks.Length : 0;
                int ql = dem.priorityLocks != null ? dem.priorityLocks.Length : 0;

                if (p.supplyIndex < 0 || p.supplyIndex >= sl || p.supplyIndex >= pl ||
                    p.demandIndex < 0 || p.demandIndex >= dl || p.demandIndex >= ql)
                {
                    Block(__instance, ref __state,
                          "配对下标超出卡槽/锁长度（供 " + p.supplyIndex + "/" + sl + "·" + pl +
                          "，需 " + p.demandIndex + "/" + dl + "·" + ql + "）");
                }
            }
            catch (Exception e)
            {
                _failed = true;
                Plugin.Log.LogWarning("派单配对校验失败（已停用，交回原版）: " + e);
            }
        }

        /// <summary>把 <c>remotePairOffsets</c> 暂存并置空，让原版在方法开头直接 return。</summary>
        private static void Block(StationComponent sc, ref int[] __state, string why)
        {
            __state = sc.remotePairOffsets;
            sc.remotePairOffsets = null;
            StationSlots.RequestRebuild("派单配对过期（站 gid=" + sc.gid + "：" + why + "）");
            _blocked++;
            if (_blocked <= 5)
                Plugin.Log.LogWarning("派单保护: 站 gid=" + sc.gid + " " + why +
                                      " —— 本帧跳过派单并请求重建配对表，否则原版会数组越界崩溃");
            else if (_blocked == 6)
                Plugin.Log.LogWarning("派单保护: 已累计跳过 6 次派单，后续同类日志不再重复");
        }

        private static void Postfix(StationComponent __instance, int[] __state)
        {
            if (__state == null || __instance == null)
                return;
            __instance.remotePairOffsets = __state;           // 原数组放回去，站体状态不留痕
        }
    }
}