using System;
using HarmonyLib;
using UnityEngine;

namespace LogisticsHub
{
    /// <summary>
    /// 【0.9.53】传送带 → 站点：原版只认前 5 个卡槽，这里放开到 20 格。
    ///
    /// **原版为什么只能进 5 种货**（0.10.35 反编译实证，<c>StationComponent</c>）：
    /// <code>
    /// public int[] needs;                       // Init: needs = new int[6];
    /// UpdateNeeds(): needs[0..4] = storage[0..4]（未满时）; needs[5] = 星际站的跃迁器 1210;
    /// UpdateInputSlots(): num2 = needs[0]+…+needs[5];
    ///                     num2 == 0 → 整条带子跳过（不进货）;
    ///                     TryPickItemAtRear(needs, …) → 只比对 needs[0..5]
    /// </code>
    /// 也就是说：**第 6 个卡槽（下标 5）以后，传送带永远送不进去** ——
    /// 玩家看到的就是「前 5 个物品都能进，第 6 个不行」。
    /// （第 6 个下标之所以被占，是给星际站的跃迁器留的。）
    ///
    /// **为什么不能只改 needs**：<c>CargoPath.TryPickItemAtRear</c> 内部把
    /// <c>needs[0]…needs[5]</c> 六条比较全部写死了，`needs` 加长没用；
    /// 而它是公共方法（别的系统也在用），不能为我们改。
    ///
    /// **做法**：只对本站（<c>storage.Length ≥ 20</c>）把 <c>UpdateInputSlots</c> 整个接过来，
    /// 逻辑与原文一一对应（计数器节流、<c>storageIdx</c>、传送带图标都一样），
    /// 区别只有两点：
    ///   1. 候选卡槽从 `[0,6)` 扩到 `[0, storage.Length)`；
    ///   2. 取货仍然走原版 <c>TryPickItemAtRear</c> —— 把候选按 6 个一批喂进去，
    ///      命中后用返回的批内下标反查真实卡槽。**不碰 CargoPath 的 buffer/updateLen
    ///      私有字段**，路径删除、脏段刷新全由原版完成，安全边界最小。
    /// 原版站（10 格）直接放行原方法，行为零变化。
    /// </summary>
    internal static class StationBeltIn
    {
        [ThreadStatic] private static int[] _pick;      // 一批 6 个物品 id（TryPickItemAtRear 要求长度 6）
        [ThreadStatic] private static int[] _cand;      // 候选：真实 storage 下标，-2 = 跃迁器
        [ThreadStatic] private static int[] _candItem;  // 候选：物品 id

        /// <summary>
        /// 接管 <c>StationComponent.UpdateInputSlots</c> 的主体。
        /// 返回值无意义，调用方（Harmony Prefix）固定返回 false 跳过原版。
        /// </summary>
        public static void Handle(StationComponent sc, CargoTraffic traffic,
                                  SignData[] signPool, bool active)
        {
            if (sc == null || sc.storage == null || sc.slots == null)
                return;
            BeltComponent[] belts = traffic != null ? traffic.beltPool : null;
            if (belts == null)
                return;

            lock (sc.storage)
            {
                for (int i = 0; i < sc.slots.Length; i++)
                {
                    ref SlotData slot = ref sc.slots[i];

                    if (slot.dir != IODir.Input)
                    {
                        // 与原文一致：非输入也非输出的槽位，清掉皮带绑定
                        if (slot.dir != IODir.Output)
                        {
                            slot.beltId = 0;
                            slot.counter = 0;
                        }
                        continue;
                    }

                    if (slot.counter > 0)
                    {
                        slot.counter--;
                        continue;
                    }
                    if (slot.beltId <= 0 || slot.beltId >= belts.Length)
                        continue;

                    int item, uiIdx;
                    byte stack, inc;
                    if (!Feed(sc, traffic, slot.beltId, out item, out uiIdx, out stack, out inc))
                        continue;

                    slot.storageIdx = uiIdx;         // 原版：needIdx + 1
                    slot.counter = 1;

                    if (active && signPool != null && uiIdx > 0)
                    {
                        int eid = belts[slot.beltId].entityId;
                        if (eid > 0 && eid < signPool.Length)
                        {
                            if (sc.isVeinCollector)
                            {
                                signPool[eid].iconType = 0u;
                                signPool[eid].iconId0 = 0u;
                            }
                            else
                            {
                                signPool[eid].iconType = 1u;
                                signPool[eid].iconId0 = (uint)item;
                            }
                        }
                    }
                }
            }
        }

        /// <summary>
        /// 从 <paramref name="beltId"/> 这条带的尾部吸一个本站需要（且装得下）的物品。
        /// 返回 false = 这条带子尾部没有本站能收的东西（原版此时也什么都不做）。
        /// </summary>
        private static bool Feed(StationComponent sc, CargoTraffic traffic, int beltId,
                                 out int item, out int uiIdx, out byte stack, out byte inc)
        {
            item = 0;
            uiIdx = 0;
            stack = 0;
            inc = 0;

            CargoPath path = traffic.GetCargoPath(traffic.beltPool[beltId].segPathId);
            if (path == null)
                return false;

            StationStore[] st = sc.storage;
            EnsureBuffers(st.Length + 2);

            // ---- 候选：所有「有物、没满」的卡槽（原版只取前 5 个 + 跃迁器）----
            int cn = 0;
            for (int i = 0; i < st.Length && cn < _cand.Length; i++)
            {
                if (st[i].itemId <= 0 || st[i].max <= 0)
                    continue;
                if (st[i].count >= st[i].max)
                    continue;
                _cand[cn] = i;
                _candItem[cn] = st[i].itemId;
                cn++;
            }
            // 星际站的跃迁器：原版放在 needs[5]（优先级最低），这里同样排最后
            if (sc.isStellar && sc.warperCount < sc.warperMaxCount && cn < _cand.Length)
            {
                _cand[cn] = -2;
                _candItem[cn] = StationComponent.WARPER_ITEMID;
                cn++;
            }
            if (cn == 0)
                return false;                       // 一个都不想收：和原版 num2 == 0 一样

            // ---- 每 6 个候选一批喂给原版取货函数 ----
            for (int start = 0; start < cn; start += 6)
            {
                for (int k = 0; k < 6; k++)
                {
                    int c = start + k;
                    _pick[k] = c < cn ? _candItem[c] : 0;
                }

                int needIdx;
                int got = path.TryPickItemAtRear(_pick, out needIdx, out stack, out inc);
                if (got <= 0 || needIdx < 0)
                    continue;                       // 尾部不是这批里的东西（原版此时同样返回 0）

                int real = _cand[start + needIdx];
                item = got;
                if (real < 0)
                {
                    sc.warperCount += stack;        // 跃迁器不进 storage（原版 InputItem 同一分支）
                    uiIdx = 6;                      // 原版 needs[5] → storageIdx = 6
                }
                else
                {
                    st[real].count += stack;
                    st[real].inc += inc;
                    uiIdx = real + 1;
                }
                return true;
            }
            return false;
        }

        private static void EnsureBuffers(int len)
        {
            if (len < 8)
                len = 8;
            if (_pick == null)
                _pick = new int[6];
            if (_cand == null || _cand.Length < len)
            {
                _cand = new int[len];
                _candItem = new int[len];
            }
            else if (_candItem == null || _candItem.Length < len)
            {
                _candItem = new int[len];
            }
        }
    }

    /// <summary>
    /// 只挂本站（卡槽 ≥ <see cref="C.MaxItemKinds"/>）。原版站 / 别的 mod 的站原样走原方法。
    /// </summary>
    [HarmonyPatch(typeof(StationComponent), nameof(StationComponent.UpdateInputSlots))]
    internal static class Patch_StationBeltInput
    {
        private static bool _failed;

        private static bool Prefix(StationComponent __instance, CargoTraffic traffic,
                                   SignData[] signPool, bool active)
        {
            if (_failed || __instance == null || traffic == null)
                return true;
            StationStore[] st = __instance.storage;
            if (st == null || st.Length < C.MaxItemKinds)
                return true;                        // 原版站：不接管

            try
            {
                StationBeltIn.Handle(__instance, traffic, signPool, active);
                return false;
            }
            catch (Exception e)
            {
                _failed = true;                     // 只报一次，然后永久退回原版逻辑
                Plugin.Log.LogError("传送带入库接管失败（已退回原版逻辑）: " + e);
                return true;
            }
        }
    }
}
