using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace LogisticsHub
{
    /// <summary>
    /// 【0.9.88】星环把「星际站」整个踢出行星内配对表 —— 本站是星际站，于是
    /// 同星球的物流塔（小塔 PLS / 大塔 ILS）配不到本站，一格货都运不出去。
    ///
    /// <para><b>现象</b>（玩家实测，星环 + 本站）：先放物流塔（小塔 / 大塔），
    /// 塔里选好物品设成「需求」，再放本站 —— 本站明明采出了矿，塔却永远不来取货；
    /// 反过来先放本站、后放塔就正常。</para>
    ///
    /// <para><b>根因：星环的 <c>RematchLocalPairs</c> 补丁</b></para>
    /// <code>
    /// // ProjectOrbitalRing/Patches/Logic/OrbitalRing/OrbitalSpaceStation.cs
    /// private static bool ShouldLocalPairsRematch(StationComponent station)
    /// {
    ///     if (!station.isStellar) return true;                 // 行星内物流站：照常
    ///     if (station.shipDiskPos.Length == 0) return true;    // 空投站：照常
    ///     return false;                                        // ★ 星际站：跳过
    /// }
    /// // 再用 Transpiler 把这两个判断插进 RematchLocalPairs 的「供货 / 需求」两个循环里
    /// </code>
    /// <para>
    /// 它的本意是「让运输机只送太空电梯」（源码注释原话），代价是**所有**星际站都不参与
    /// 行星内配对。关键在于它只拦**被扫描到的那一端（候选方）**，而原版
    /// <c>RematchLocalPairs</c> 每个站只扫 <c>id &gt; this.id</c> 的站，于是出现顺序依赖：
    /// </para>
    /// <list type="bullet">
    /// <item>塔先建（id 小）→ 塔扫描时本站是候选 → 被星环跳过 → 零配对 → 不发货；</item>
    /// <item>本站先建（id 小）→ 本站扫描时塔是候选（塔不是星际站，不跳过）→ 配对成立 → 正常。</item>
    /// </list>
    /// <para>
    /// 这正是玩家说的「顺序反了就好了」。跨星球（星际货船）那条路星环没动
    /// <c>RematchRemotePairs</c>，所以只有「同星球取货」会坏。
    /// </para>
    ///
    /// <para><b>修法</b>：在 <c>PlanetTransport.RefreshStationTraffic</c>（行星内配对表重建的
    /// 唯一入口）期间，把**本站**的 <c>isStellar</c> 临时压成 <c>false</c>，重建完立刻还原。
    /// 这样星环那两个判断对本站返回 true，本站正常进表。</para>
    /// <para>
    /// 为什么安全：<c>RefreshStationTraffic</c> 只调 <c>ClearLocalPairs</c> +
    /// <c>RematchLocalPairs</c>，这两个方法（以及 <c>HasLocalSupply / HasLocalDemand</c>）
    /// **完全不读 <c>isStellar</c>** —— 星环的 Transpiler 读的正是这个字段，
    /// 所以只在那一小段窗口里生效。另外 <see cref="FlushPending"/> 每帧兜一次：
    /// 万一原版/星环在重建中途抛异常（Postfix 不执行），下一帧也会把状态改回来。
    /// </para>
    /// </summary>
    [HarmonyPatch(typeof(PlanetTransport), nameof(PlanetTransport.RefreshStationTraffic))]
    internal static class Patch_LocalPairsIncludeOurs
    {
        private static bool _logged;

        /// <summary>本次重建里被临时改过 <c>isStellar</c> 的站（正常在 Postfix 里就清空）。</summary>
        private static readonly List<StationComponent> _flipped = new List<StationComponent>(4);

        private static void Prefix(PlanetTransport __instance)
        {
            Restore();                                   // 上一轮若没收尾，先还原
            if (__instance == null || !OrbitalRingCompat.Present)
                return;                                  // 没装星环：原版本来就不看 isStellar

            try
            {
                PlanetFactory f = __instance.factory;
                StationComponent[] pool = __instance.stationPool;
                if (f == null || f.entityPool == null || pool == null)
                    return;

                int n = Mathf.Min(__instance.stationCursor, pool.Length);
                for (int i = 1; i < n; i++)
                {
                    StationComponent sc = pool[i];
                    if (sc == null || sc.id != i || !sc.isStellar)
                        continue;
                    if (!StationPanel.IsOurs(f, sc))
                        continue;                        // 别人的站：保持星环的规则

                    sc.isStellar = false;                // 只在本次重建期间「假扮」行星内物流站
                    _flipped.Add(sc);

                    if (!_logged)
                    {
                        _logged = true;
                        Plugin.Log.LogInfo(
                            "星环兼容: 本站 id=" + sc.id + " 已临时按「行星内物流站」参与配对 —— " +
                            "星环的 RematchLocalPairs 补丁会把所有星际站从行星内配对表里排除，" +
                            "同星球的物流塔因此永远配不到本站（首次触发）");
                    }
                }
            }
            catch (Exception e)
            {
                Restore();
                Plugin.Log.LogWarning("星环兼容: 行星内配对豁免失败（不影响其它功能）: " + e.Message);
            }
        }

        private static void Postfix()
        {
            Restore();
        }

        /// <summary>
        /// 每帧兜底（<see cref="StationSlots.GuardFast"/> 里调）：把「还没还原」的站改回去。
        /// 原版 <c>RematchLocalPairs</c> 中途抛异常时 Postfix 不会执行，靠这一条收尾。
        /// </summary>
        internal static void FlushPending()
        {
            if (_flipped.Count > 0)
            {
                Plugin.Log.LogWarning("星环兼容: 上一轮行星内配对重建没收尾，已把 " +
                                      _flipped.Count + " 座本站的 isStellar 改回 true");
                Restore();
            }
        }

        private static void Restore()
        {
            if (_flipped.Count == 0)
                return;
            for (int i = 0; i < _flipped.Count; i++)
                if (_flipped[i] != null)
                    _flipped[i].isStellar = true;
            _flipped.Clear();
        }
    }
}
