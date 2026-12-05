using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace LogisticsHub
{
    /// <summary>
    /// 【0.9.61 起】总控面板（星际物流）列表行：把本站的 5 个物品槽扩成 <b>10</b> 个。
    ///
    /// <para>
    /// 原版 <see cref="UIControlPanelStationEntry"/> 只序列化了 5 个
    /// <see cref="UIControlPanelStorageItem"/>（<c>storageItem0..4</c>），
    /// <c>UpdateItems</c> 里写死按 <c>storage[0..4]</c> 填。本站是 20 格
    /// （左列 <c>[0,10)</c> 手动配货、右列 <c>[10,20)</c> 自动采矿/吸气），
    /// 矿 + 气体往往有 6~10 种，5 格根本看不全。
    /// </para>
    ///
    /// <para>
    /// 【0.9.72 重做几何】0.9.63 的排版是「以第一格原来的 anchoredPosition 为基准，
    /// 上下各推 half rowPitch」。这一条只有在「格子锚点是行中心、行加高后中心不动」时才成立；
    /// 实际行是**顶部 pivot、向下长高**，行加高 40 px 之后行中心下移了 20 px，
    /// 而格子还是按旧中心摆 → 第一行格子探到行外、压到上一行；而且排版只做一次，
    /// 右侧「无人机 / 飞船 / 电力」那组图标是**稍后**才显示的，可用宽度第一次拿不到，
    /// 就按原版宽度放大了，压到右边那组图标上。两件事叠在一起，看起来就是「布局冲突」，
    /// 点几下（滚动触发重新定位 / 行被池子回收重建）才碰巧恢复。
    /// </para>
    ///
    /// <para>
    /// 现在的做法：
    /// </para>
    /// <list type="bullet">
    /// <item><b>行高每帧对一次</b>（幂等）：读档、换绑、原版重算都可能把它改回去；</item>
    /// <item><b>2 行 × 5 列整块按「这一行的实际矩形」垂直居中</b>：把行的中心换算到格子父空间，
    /// 再按格子自己的锚点反算 <c>anchoredPosition</c>，与 pivot / 锚点无关，永远不会探出行外；</item>
    /// <item><b>行尺寸或可用宽度变了就重排</b>：右侧图标组后显示出来时，
    /// 会自动把格子缩到不再压住它们。</item>
    /// </list>
    /// </summary>
    internal static class ControlPanelSlots
    {
        /// <summary>每行 5 格（和原版一致，位置也沿用原版 5 格的位置）。</summary>
        internal const int Columns = 5;
        internal const int Rows = 2;
        internal const int Max = Columns * Rows;

        private const float MaxScale = 1.45f;
        private const float MinScale = 0.78f;

        private sealed class State
        {
            public UIControlPanelStorageItem[] Extra;
            public Vector2[] Pos;            // 原版 5 格的原始位置
            public Vector3 Scl = Vector3.one;
            public float RowH0;              // 原版行高（未加高前的真实高度）
            public float RowW0;
            public int ExtraH;               // 这一行加了多少高度
            public bool Saved;
            public bool Laid;
            public float LastH = -1f;        // 上次排版时的行高
            public bool WaitWidth;           // 上次排版时没拿到右侧边界（可用宽度）
            public int WidthTick;
            public bool Dumped;
            public bool StretchWarned;
            public float ColPitch;
        }

        private static readonly Dictionary<int, State> Map = new Dictionary<int, State>();

        private static State Get(UIControlPanelStationEntry e)
        {
            int key = e.GetInstanceID();
            State st;
            if (!Map.TryGetValue(key, out st))
            {
                st = new State();
                Map[key] = st;
            }
            return st;
        }

        // ==================== 行高记账（给 UIControlPanelWindow 的补丁用） ====================

        /// <summary>本站这一行要额外加多高（像素）。拿不到就是 0（不加高，退回原版行高）。</summary>
        internal static int RowExtra(UIControlPanelWindow w, ControlPanelTarget t)
        {
            try
            {
                if (w == null || !IsOurs(t))
                    return 0;
                UIControlPanelObjectEntry[] arr = w.objectEntryPrefabs;
                if (arr == null)
                    return 0;
                int idx = (int)t.entryType;
                if (idx < 0 || idx >= arr.Length)
                    return 0;
                var e = arr[idx] as UIControlPanelStationEntry;
                if (e == null || e.storageItem0 == null || e.storageItem0.rectTransform == null)
                    return 0;
                float slotH = e.storageItem0.rectTransform.sizeDelta.y;
                if (slotH <= 1f || slotH > 200f)
                    return 0;
                return Mathf.RoundToInt(slotH);          // 正好多一行
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>这个目标是不是本站的站（按建筑 protoId 认，最稳）。</summary>
        internal static bool IsOurs(ControlPanelTarget t)
        {
            try
            {
                if (t.objId <= 0)
                    return false;
                if (t.entryType != EControlPanelEntryType.InterstellarStation &&
                    t.entryType != EControlPanelEntryType.LocalStation)
                    return false;
                if (GameMain.data == null || GameMain.data.galaxy == null)
                    return false;
                PlanetData pd = GameMain.data.galaxy.PlanetById(t.astroId);
                if (pd == null || pd.factory == null || pd.factory.entityPool == null)
                    return false;
                if (t.objId >= pd.factory.entityPool.Length)
                    return false;
                return pd.factory.entityPool[t.objId].protoId == C.ItemId;
            }
            catch
            {
                return false;
            }
        }

        // ==================== 槽位准备 / 排版 ====================

        /// <summary>
        /// 返回这一行实际可用的槽位数组（正常是 10 个；克隆失败就退回原版 5 个）。
        /// 只对本站调用。每帧都会进来一次（由 <c>UpdateItems</c> 的补丁驱动）。
        /// </summary>
        internal static UIControlPanelStorageItem[] Prepare(
            UIControlPanelStationEntry e, UIControlPanelStorageItem[] baseSlots)
        {
            if (e == null || baseSlots == null || baseSlots.Length == 0 || baseSlots[0] == null ||
                baseSlots[0].rectTransform == null)
                return baseSlots;

            State st = Get(e);
            try
            {
                if (!st.Saved)
                {
                    st.Pos = new Vector2[baseSlots.Length];
                    for (int i = 0; i < baseSlots.Length; i++)
                        if (baseSlots[i] != null)
                            st.Pos[i] = baseSlots[i].rectTransform.anchoredPosition;
                    st.Scl = baseSlots[0].rectTransform.localScale;
                    if (e.rectTransform != null)
                    {
                        st.RowW0 = e.rectTransform.sizeDelta.x;
                        // 行高取「真实高度」：行是顶部 pivot、向下长高的，rect.height 才是它现在多高。
                        st.RowH0 = e.rectTransform.rect.height;
                        if (st.RowH0 <= 1f)
                            st.RowH0 = e.rectTransform.sizeDelta.y;
                    }
                    st.Saved = true;
                }

                if (st.Extra == null)
                {
                    UIControlPanelStorageItem src = baseSlots[0];
                    Transform parent = src.rectTransform.parent;

                    // 原版这一组槽位是手工摆位的；万一有 LayoutGroup，它会按自己的规则重排，
                    // 10 个孩子必然溢出。这里只对本站这一行关掉它，位置由下面统一给。
                    LayoutGroup lg = parent != null ? parent.GetComponent<LayoutGroup>() : null;
                    if (lg != null && lg.enabled)
                    {
                        lg.enabled = false;
                        Plugin.Log.LogInfo("总控面板: 物品槽容器带 " + lg.GetType().Name +
                                           "，已对本站这一行关闭（改用手工 2×5 摆位）");
                    }

                    int extra = Max - baseSlots.Length;
                    if (extra > 0)
                    {
                        st.Extra = new UIControlPanelStorageItem[extra];
                        for (int i = 0; i < extra; i++)
                        {
                            GameObject go = UnityEngine.Object.Instantiate(src.gameObject, parent);
                            go.name = "hub-item-" + (baseSlots.Length + i);
                            var it = go.GetComponent<UIControlPanelStorageItem>();
                            if (it == null)
                                continue;
                            // 克隆体的序列化引用一般已经指向本行，这里再钉一次，避免模板串行。
                            it.parentEntry = e;
                            if (it.masterWindow == null)
                                it.masterWindow = src.masterWindow;
                            it.index = -1;
                            it.SetVisible(false);
                            st.Extra[i] = it;
                        }
                    }

                    st.ExtraH = Mathf.RoundToInt(baseSlots[0].rectTransform.sizeDelta.y);
                    if (st.ExtraH <= 0 || st.ExtraH > 200)
                        st.ExtraH = Mathf.RoundToInt(baseSlots[0].rectTransform.rect.height);
                    Plugin.Log.LogInfo("总控面板: 本站条目扩到 " + Max + " 个物品槽（" + Rows +
                                       " 行 × " + Columns + " 列，行高 +" + st.ExtraH + " px）");
                }

                // ---- 行高每帧对一次（幂等）：已经是目标值就直接返回 ----
                ApplyRowHeight(e, st);

                // ---- 排版：首次 / 行高变了 / 上次没拿到可用宽度（右侧图标组还没显示）----
                float rowH = e.rectTransform != null ? e.rectTransform.rect.height : 0f;
                bool needLayout = !st.Laid || Mathf.Abs(rowH - st.LastH) > 0.5f;
                if (!needLayout && st.WaitWidth)
                {
                    // 每 20 帧重试一次，拿到右侧边界就重排（否则会一直按原版宽度放大，压住右边图标）
                    if (++st.WidthTick >= 20)
                    {
                        st.WidthTick = 0;
                        needLayout = true;
                    }
                }
                if (needLayout)
                {
                    Layout(e, st, baseSlots);
                    st.Laid = true;
                    st.LastH = rowH;
                }

                if (!st.Dumped)
                {
                    st.Dumped = true;
                    DumpGeometry(e, st, baseSlots);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("总控面板: 扩槽失败，退回原版 5 格显示: " + ex.Message);
                return baseSlots;
            }

            var all = new List<UIControlPanelStorageItem>(Max);
            for (int i = 0; i < baseSlots.Length; i++)
                all.Add(baseSlots[i]);
            if (st.Extra != null)
                for (int i = 0; i < st.Extra.Length; i++)
                    all.Add(st.Extra[i]);
            return all.ToArray();
        }

        /// <summary>
        /// 把 10 个槽位排成 2 行 × 5 列：横向沿用原版 5 格的位置（第 1 行就是原版那 5 列），
        /// 纵向把「两行整块」放在这一行的**实际矩形**里居中。
        ///
        /// <para>
        /// 关键点：行的 pivot 是顶部，加高 40 px 之后行中心会往下走 20 px；格子的锚点又可能是
        /// 行中心 / 行左上，各不相同。所以这里不再假设任何 pivot，而是：
        /// ① 把行的中心点换算到格子父空间；② 用格子自己的锚点算出「锚点参考点」在父空间的位置；
        /// ③ <c>anchoredPosition = 目标点 − 锚点参考点</c>。这样不管锚点/pivot 怎么设都摆得准。
        /// </para>
        /// </summary>
        private static void Layout(UIControlPanelStationEntry e, State st,
                                   UIControlPanelStorageItem[] baseSlots)
        {
            if (baseSlots == null || baseSlots.Length == 0 || baseSlots[0] == null ||
                baseSlots[0].rectTransform == null)
                return;

            RectTransform rt0 = baseSlots[0].rectTransform;
            var prt = rt0.parent as RectTransform;
            if (prt == null)
                return;

            float slotW = rt0.rect.width;
            float slotH = rt0.rect.height;
            if (slotW <= 1f || slotW > 200f) slotW = 26f;
            if (slotH <= 1f || slotH > 200f) slotH = 26f;

            // 原版 5 格的间距（取前两格的实际间距，拿不到就按格子宽 + 6 估）
            float pitch = slotW + 6f;
            if (baseSlots.Length > 1 && baseSlots[1] != null && baseSlots[1].rectTransform != null)
            {
                float d = baseSlots[1].rectTransform.anchoredPosition.x - st.Pos[0].x;
                if (Mathf.Abs(d) > 1f)
                    pitch = Mathf.Abs(d);
            }
            float blockW = (Columns - 1) * pitch + slotW;

            // ---- 缩放：纵向受「这一行的实际高度」限制，横向受「到右侧图标组为止的宽度」限制 ----
            float rowH = e.rectTransform != null ? e.rectTransform.rect.height : (st.RowH0 + st.ExtraH);
            float sH = rowH > 1f ? (rowH - 6f) / (Rows * slotH) : 1f;
            float sW = blockW > 1f ? AvailableWidth(e, rt0, st.Pos[0].x) / blockW : 0f;
            st.WaitWidth = sW <= 0.1f;
            if (st.WaitWidth)
                sW = 1f;                                     // 拿不到右侧边界 → 先按原版宽度
            float s = Mathf.Min(MaxScale, Mathf.Min(sW, sH));
            if (s < MinScale)
                s = Mathf.Max(0.1f, Mathf.Min(MinScale, sH)); // 行高不够就以下限为准，但绝不超出这一行

            float colPitch = pitch * s;
            float gap = Mathf.Clamp(slotH * s * 0.08f, 1f, 4f);
            float rowPitch = slotH * s + gap;
            float centerY = RowCenterY(e, prt);              // 行中心在「格子父空间」的 y

            for (int k = 0; k < Max; k++)
            {
                UIControlPanelStorageItem it = k < baseSlots.Length
                    ? baseSlots[k]
                    : (st.Extra != null ? st.Extra[k - baseSlots.Length] : null);
                if (it == null || it.rectTransform == null)
                    continue;

                RectTransform rt = it.rectTransform;
                int col = k % Columns;
                int row = k / Columns;

                // 锚点参考点（父空间）：anchor 归一化位置 → 父 rect 里的点
                float ay = rt.anchorMin.y == rt.anchorMax.y ? rt.anchorMin.y : 0.5f;
                float refY = (ay - prt.pivot.y) * prt.rect.height;

                float localY = centerY + (row == 0 ? 0.5f : -0.5f) * rowPitch;
                float px = col < st.Pos.Length ? st.Pos[col].x : st.Pos[0].x + col * pitch;

                rt.localScale = st.Scl * s;
                rt.anchoredPosition = new Vector2(px, localY - refY);
            }

            st.ColPitch = colPitch;
        }

        /// <summary>这一行的中心点在「格子父空间」里的 y。</summary>
        private static float RowCenterY(UIControlPanelStationEntry e, RectTransform prt)
        {
            RectTransform rr = e != null ? e.rectTransform : null;
            if (rr == null || prt == null)
                return 0f;
            Vector2 pv = rr.pivot;
            var localCenter = new Vector3((0.5f - pv.x) * rr.rect.width,
                                          (0.5f - pv.y) * rr.rect.height, 0f);
            return prt.InverseTransformPoint(rr.TransformPoint(localCenter)).y;
        }

        /// <summary>
        /// 物品区横向可用宽度：从第一格左边到右侧「无人机 / 飞船 / 翘曲器 / 电力」那一组的左边。
        /// 用世界坐标换算到同一个父节点再相减，父节点的 pivot 偏移会自动抵消。
        /// 拿不到就返回 0（调用方按原版宽度处理，并标记「稍后重试」）。
        /// </summary>
        private static float AvailableWidth(UIControlPanelStationEntry e, RectTransform rt0, float x0)
        {
            try
            {
                Transform parent = rt0.parent;
                if (e == null || parent == null)
                    return 0f;

                GameObject[] groups = { e.droneGroupGo, e.shipGroupGo, e.warperGroupGo, e.powerGroupGo };
                var corners = new Vector3[4];
                float best = 0f;
                for (int i = 0; i < groups.Length; i++)
                {
                    if (groups[i] == null)
                        continue;
                    var g = groups[i].transform as RectTransform;
                    if (g == null || !g.gameObject.activeInHierarchy)
                        continue;
                    g.GetWorldCorners(corners);
                    Vector3 leftMid = (corners[0] + corners[1]) * 0.5f;   // 左边中点
                    float gx = parent.InverseTransformPoint(leftMid).x;
                    if (best <= 0f || gx < best)
                        best = gx;
                }
                if (best <= 0f)
                    return 0f;

                // 第一格左边（锚点空间）→ 与 gx 同一坐标系
                float leftEdge = parent.InverseTransformPoint(rt0.TransformPoint(
                    new Vector3(-rt0.rect.width * 0.5f, 0f, 0f))).x;
                float w = best - leftEdge - 4f;
                return w > 1f ? w : 0f;
            }
            catch
            {
                return 0f;
            }
        }

        /// <summary>
        /// 把这一行的 RectTransform 加高，并把「原来正好和行一样高」的子节点一起拉高。
        /// 幂等：高度已经是目标值就直接返回（子节点是同一次操作里改的，不用再走一遍）。
        /// </summary>
        private static void ApplyRowHeight(UIControlPanelStationEntry e, State st)
        {
            if (e == null || e.rectTransform == null || st.ExtraH <= 0)
                return;

            RectTransform rr = e.rectTransform;
            bool stretchedY = rr.anchorMin.y != rr.anchorMax.y;
            float h0 = st.RowH0 > 1f ? st.RowH0 : rr.rect.height;
            float h1 = h0 + st.ExtraH;

            float target = stretchedY
                ? rr.sizeDelta.y - st.ExtraH          // 纵向拉伸锚点：高度 = 父高 − sizeDelta，加高要减小它
                : h1;
            if (Mathf.Abs(rr.sizeDelta.y - target) <= 0.5f)
                return;                               // 已经对

            if (stretchedY && !st.StretchWarned)
            {
                st.StretchWarned = true;
                Plugin.Log.LogWarning("总控面板: 本站行是纵向拉伸锚点（高度由父节点决定），" +
                                      "只能靠 sizeDelta 挤出 " + st.ExtraH + " px，排版可能偏挤");
            }

            rr.sizeDelta = new Vector2(rr.sizeDelta.x, target);

            // 行背景 / 高亮框这类「本来和整行一样高」的节点：跟着拉高，否则加高后背景只有半行。
            // 用「高度≈原行高」来认，不碰图标、文字这些小块。
            int n = rr.childCount;
            for (int i = 0; i < n; i++)
            {
                var c = rr.GetChild(i) as RectTransform;
                if (c == null)
                    continue;
                if (Mathf.Abs(c.sizeDelta.y - h0) > 1.5f)
                    continue;
                if (c.anchorMin.y != c.anchorMax.y)
                    continue;                      // 已经是拉伸锚点，会自动跟着变高
                c.sizeDelta = new Vector2(c.sizeDelta.x, h1);
            }
        }

        /// <summary>这一行换成了原版站：把行高/位置/缩放还原，克隆体藏起来。</summary>
        internal static void Restore(UIControlPanelStationEntry e, UIControlPanelStorageItem[] baseSlots)
        {
            if (e == null || baseSlots == null)
                return;

            State st;
            if (!Map.TryGetValue(e.GetInstanceID(), out st))
                return;

            try
            {
                if (st.Saved)
                {
                    for (int i = 0; i < baseSlots.Length; i++)
                    {
                        if (baseSlots[i] == null || baseSlots[i].rectTransform == null)
                            continue;
                        baseSlots[i].rectTransform.localScale = st.Scl;
                        baseSlots[i].rectTransform.anchoredPosition = st.Pos[i];
                    }
                    st.Laid = false;
                    st.LastH = -1f;
                }

                if (e.rectTransform != null && st.RowH0 > 1f)
                {
                    RectTransform rr = e.rectTransform;
                    bool stretchedY = rr.anchorMin.y != rr.anchorMax.y;
                    float target = stretchedY ? rr.sizeDelta.y + st.ExtraH : st.RowH0;
                    if (Mathf.Abs(rr.sizeDelta.y - target) > 0.5f)
                    {
                        float h1 = rr.sizeDelta.y;
                        rr.sizeDelta = new Vector2(rr.sizeDelta.x, target);
                        int n = rr.childCount;
                        for (int i = 0; i < n; i++)
                        {
                            var c = rr.GetChild(i) as RectTransform;
                            if (c == null || c.anchorMin.y != c.anchorMax.y)
                                continue;
                            if (Mathf.Abs(c.sizeDelta.y - h1) > 1.5f)
                                continue;
                            c.sizeDelta = new Vector2(c.sizeDelta.x, st.RowH0);
                        }
                    }
                }

                if (st.Extra != null)
                    for (int i = 0; i < st.Extra.Length; i++)
                        if (st.Extra[i] != null)
                        {
                            st.Extra[i].index = -1;
                            st.Extra[i].SetVisible(false);
                        }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("总控面板: 还原原版槽位失败: " + ex.Message);
            }
        }

        /// <summary>一次性把这一行的几何打出来：以后排版再出问题，看这一行就能定位是锚点还是行高。</summary>
        private static void DumpGeometry(UIControlPanelStationEntry e, State st,
                                         UIControlPanelStorageItem[] baseSlots)
        {
            try
            {
                RectTransform rr = e != null ? e.rectTransform : null;
                RectTransform rt0 = baseSlots[0].rectTransform;
                var prt = rt0.parent as RectTransform;
                var sb = new System.Text.StringBuilder("[总控面板几何] ");
                if (rr != null)
                    sb.Append("行 rect=").Append(rr.rect.width.ToString("0.#")).Append("×")
                      .Append(rr.rect.height.ToString("0.#"))
                      .Append(" pivot=").Append(rr.pivot)
                      .Append(" anchor=").Append(rr.anchorMin).Append("~").Append(rr.anchorMax)
                      .Append(" sizeDelta=").Append(rr.sizeDelta)
                      .Append(" pos=").Append(rr.anchoredPosition);
                sb.Append(" | 父=").Append(prt != null ? prt.name : "null");
                if (prt != null)
                    sb.Append(" ").Append(prt.rect.width.ToString("0.#")).Append("×")
                      .Append(prt.rect.height.ToString("0.#"))
                      .Append(" pivot=").Append(prt.pivot);
                sb.Append(" | 格0 rect=").Append(rt0.rect.width.ToString("0.#")).Append("×")
                  .Append(rt0.rect.height.ToString("0.#"))
                  .Append(" anchor=").Append(rt0.anchorMin).Append("~").Append(rt0.anchorMax)
                  .Append(" pos=").Append(st.Pos.Length > 0 ? st.Pos[0].ToString() : "n/a")
                  .Append(" | 行高0=").Append(st.RowH0.ToString("0.#"))
                  .Append(" +").Append(st.ExtraH);
                Plugin.Log.LogInfo(sb.ToString());
            }
            catch
            {
            }
        }
    }
}
