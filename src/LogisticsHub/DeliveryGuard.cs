using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace LogisticsHub
{
    /// <summary>
    /// 【0.9.59】原版「玩家配送」面板（<see cref="UIPlayerDeliveryPanel"/>）越界保护。
    /// <para>
    /// 玩家反馈 0.9.50 之后每帧刷：
    /// <c>IndexOutOfRangeException at UIPlayerDeliveryPanel.SyncDeliveryStorage</c>。
    /// 反编译定位到循环体第一句：
    /// </para>
    /// <code>
    /// int num = _index_box2player[i];              // IL_0037 ldelem.i4
    /// ref GRID g = ref deliveryPackage.grids[num]; // IL_0047 ldelema —— num = -1 就炸
    /// deliveryStorage.grids[i] ...                 // i ≥ 容量也炸
    /// </code>
    /// <para>
    /// 两个成因（都是原版的，跟本站逻辑无关）：
    /// </para>
    /// <list type="number">
    /// <item>
    /// <b>索引表没算</b>：<c>DeliveryPackage.RecalcIndexMaps()</c> 在 <c>!unlocked</c> 时
    /// 直接 return（表里全是 -1），而 <c>UnlockRecipe(122)</c> 把 <c>unlocked = true</c> 之后
    /// <b>不会</b>重算。玩家若先研究「配送包裹扩容」（tech value 32 → <c>colCount += n</c>）、
    /// 后解锁「配送物流系统」，表就一直是 -1 → <c>grids[-1]</c>。
    /// </item>
    /// <item>
    /// <b>存储格数与包裹格数脱节</b>：<c>deliveryStorage</c> 是打开面板时按当时的
    /// <c>activeCount</c> 建的（<c>new StorageComponent(activeCount)</c>），尺寸在面板打开期间
    /// 变大（科技加列 / 别的 MOD 改包裹）时，原版仍按新 <c>activeCount</c> 去读旧数组。
    /// </item>
    /// </list>
    /// <para>
    /// 做法：进原方法前先校验一遍，能修的当场修（<c>RecalcIndexMaps</c> / 重建 deliveryStorage），
    /// 修不了就跳过本帧（面板这一帧不刷新，但不会再抛异常刷屏）。
    /// 只在异常状态动作，正常存档不会走任何一条分支。
    /// </para>
    /// </summary>
    [HarmonyPatch(typeof(UIPlayerDeliveryPanel), nameof(UIPlayerDeliveryPanel.SyncDeliveryStorage))]
    internal static class Patch_DeliverySyncGuard
    {
        private const BindingFlags Flags =
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        private static readonly FieldInfo FPackage =
            typeof(UIPlayerDeliveryPanel).GetField("deliveryPackage", Flags);
        private static readonly FieldInfo FStorage =
            typeof(UIPlayerDeliveryPanel).GetField("deliveryStorage", Flags);
        private static readonly FieldInfo FMap =
            typeof(UIPlayerDeliveryPanel).GetField("_index_box2player", Flags);
        private static readonly MethodInfo MRebuild =
            typeof(UIPlayerDeliveryPanel).GetMethod("OnDeliveryBoxChange", Flags);

        private static int _lastWarnFrame = -1;
        private static bool _inside;

        private static bool Prefix(UIPlayerDeliveryPanel __instance)
        {
            // 重建时会回调 OnStorageContentChanged → 可能再进 SyncDeliveryStorage，防重入。
            if (_inside)
                return true;

            try
            {
                var dp = FPackage?.GetValue(__instance) as DeliveryPackage;
                if (dp == null)
                    return true;

                int active = dp.activeCount;
                if (active <= 0)
                    return true;

                var grids = dp.grids;
                var map = FMap?.GetValue(__instance) as int[];
                if (grids == null || map == null)
                    return true;

                // ---- ① 索引表是空的（全 -1）或长度不够 ----
                bool broken = map.Length < active;
                for (int i = 0; !broken && i < active; i++)
                {
                    int k = map[i];
                    if (k < 0 || k >= grids.Length)
                        broken = true;
                }
                if (broken)
                {
                    dp.RecalcIndexMaps();   // public，原版自己的重建入口
                    WarnOnce("配送包裹索引表是空的（常见于「先研究扩容、后解锁配送」），已重算");

                    // 重算后仍不可用（例如包裹未解锁）→ 这一帧跳过，别让它抛。
                    for (int i = 0; i < active; i++)
                    {
                        int k = map[i];
                        if (k < 0 || k >= grids.Length)
                            return false;
                    }
                }

                // ---- ② deliveryStorage 的格子数比包裹格数少 ----
                var st = FStorage?.GetValue(__instance) as StorageComponent;
                if (st != null && st.grids != null && st.grids.Length < active)
                {
                    _inside = true;
                    try
                    {
                        MRebuild?.Invoke(__instance, null);
                    }
                    catch (Exception e)
                    {
                        WarnOnce("配送面板重建失败：" + e.Message);
                    }
                    finally
                    {
                        _inside = false;
                    }

                    st = FStorage?.GetValue(__instance) as StorageComponent;
                    if (st == null || st.grids == null || st.grids.Length < active)
                    {
                        WarnOnce("配送面板存储格数（" + (st?.grids?.Length ?? 0) +
                                 "）少于包裹格数（" + active + "），本帧跳过同步");
                        return false;
                    }
                }
            }
            catch (Exception e)
            {
                WarnOnce("配送面板保护失败，本帧跳过：" + e.Message);
                return false;
            }

            return true;
        }

        /// <summary>同一帧只打一次，避免日志刷屏；正常存档永远不会走到这里。</summary>
        private static void WarnOnce(string msg)
        {
            if (Time.frameCount == _lastWarnFrame)
                return;
            _lastWarnFrame = Time.frameCount;
            Plugin.Log.LogWarning("[配送面板] " + msg);
        }
    }
}
