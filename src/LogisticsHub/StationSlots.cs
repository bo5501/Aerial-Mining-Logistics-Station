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
    /// </summary>
    internal static class StationSlots
    {
        // ==================== 对外入口 ====================

        /// <summary>本站卡槽补齐（幂等，正常只在老存档第一次跑到时真正动手）。</summary>
        public static void Ensure(StationComponent sc)
        {
            if (sc == null || sc.storage == null)
                return;
            if (sc.storage.Length < C.MaxItemKinds)
                Grow(sc);
            SyncLocks(sc, true);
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

        // ==================== 实现 ====================

        private static void Grow(StationComponent sc)
        {
            StationStore[] st = sc.storage;
            int target = C.MaxItemKinds;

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
}
