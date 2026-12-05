using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace LogisticsHub
{
    /// <summary>
    /// 【0.9.61 起】总控面板（星际物流）列表行：把本站的 5 个物品槽按需扩成
    /// <b>1~8 行 × 5 列</b>。
    ///
    /// <para>
    /// 原版 <see cref="UIControlPanelStationEntry"/> 只序列化了 5 个
    /// <see cref="UIControlPanelStorageItem"/>（<c>storageItem0..4</c>），
    /// <c>UpdateItems</c> 里写死按 <c>storage[0..4]</c> 填。本站是 20~40 格
    /// （左列 <c>[0,10)</c> 手动配货、右列 <c>[10,40)</c> 自动采矿/吸气），
    /// 矿 + 气体往往有 6~15 种，5 格根本看不全。
    /// </para>
    ///
    /// <para>
    /// 【0.9.83 动态行数】0.9.61~0.9.82 是固定 2 行 10 格 —— 只有 3 种资源时
    /// 下面一行空着 4 格，13 种资源时又还差 3 格。现在按<b>这一站实际有货的种类数</b>
    /// 算行数：<c>rows = ceil(有货种类 / 5)</c>，夹在 <c>[1, 8]</c>。
    /// 只有 1 行时行高完全等于原版（不加高、不克隆槽位），等于退回原版外观；
    /// 资源变多/变少时行高、槽位数、后续行的位置都会自动跟着变
    /// （<see cref="RowExtra"/> 是幂等的，<c>Patch_ControlPanelRowsHeal</c> 每帧对一次）。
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
    /// <item><b>整块按「这一行的实际矩形」垂直居中</b>：把行的中心换算到格子父空间，
    /// 再按格子自己的锚点反算 <c>anchoredPosition</c>，与 pivot / 锚点无关，永远不会探出行外；</item>
    /// <item><b>行尺寸或可用宽度变了就重排</b>：右侧图标组后显示出来时，
    /// 会自动把格子缩到不再压住它们。</item>
    /// </list>
    /// </summary>
    internal static class ControlPanelSlots
    {
        /// <summary>每行 5 格（和原版一致，位置也沿用原版 5 格的位置）。</summary>
        internal const int Columns = 5;
        /// <summary>最少 1 行 —— 就是原版的 5 格，不加高、不克隆。</summary>
        internal const int MinRows = 1;
        /// <summary>最多 8 行 40 格，与 <see cref="C.HardMaxItemKinds"/> 对齐。</summary>
        internal const int MaxRows = 8;

        private const float MaxScale = 1.45f;
        private const float MinScale = 0.78f;

        private sealed class State
        {
            public UIControlPanelStorageItem[] Extra;   // 克隆槽位池（只增不减，多的藏起来）
            public Vector2[] Pos;            // 原版 5 格的原始位置
            public Vector3 Scl = Vector3.one;
            public float RowH0;              // 原版行高（未加高前的真实高度）
            public float RowW0;
            public float SizeDeltaY0;        // 原版 sizeDelta.y（拉伸锚点行靠它反算）
            public int ExtraH;               // 这一行加了多少高度（按当前行数）
            public int Rows = MinRows;       // 当前排出来的行数
            public bool Saved;
            public bool Laid;
            public float LastH = -1f;        // 上次排版时的行高
            public int LastRows = -1;        // 上次排版时的行数
            public bool WaitWidth;           // 上次排版时没拿到右侧边界（可用宽度）
            public int WidthTick;
            public bool Dumped;
            public bool StretchWarned;
            public bool LayoutKilled;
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

        // ==================== 行数：这一站实际有货的种类数 ====================

        /// <summary>这一站有货（<c>itemId &gt; 0</c>）的卡槽数。</summary>
        internal static int FilledCount(StationComponent sc)
        {
            if (sc == null || sc.storage == null)
                return 0;
            int n = 0;
            for (int i = 0; i < sc.storage.Length; i++)
                if (sc.storage[i].itemId > 0)
                    n++;
            return n;
        }

        /// <summary>
        /// 这一站该排几行：<c>ceil(有货种类 / 5)</c>，夹在 <c>[1, min(8, 格数/5)]</c>。
        /// 站空着也留 1 行（原版外观），不缩成 0 行 —— 0 行会让行高变成 0，整行消失。
        /// </summary>
        internal static int RowsFor(StationComponent sc)
        {
            if (sc == null || sc.storage == null || sc.storage.Length == 0)
                return MinRows;

            int n = FilledCount(sc);
            if (n <= Columns)
                return MinRows;

            int r = (n + Columns - 1) / Columns;
            int cap = sc.storage.Length / Columns;
            if (cap < MinRows) cap = MinRows;
            if (cap > MaxRows) cap = MaxRows;
            if (r > cap) r = cap;
            if (r < MinRows) r = MinRows;
            return r;
        }

        /// <summary>从总控面板的行目标反查 <see cref="StationComponent"/>（按实体 <c>stationId</c>）。</summary>
        internal static StationComponent StationOf(ControlPanelTarget t)
        {
            try
            {
                if (t.objId <= 0)
                    return null;
                if (GameMain.data == null || GameMain.data.galaxy == null)
                    return null;
                PlanetData pd = GameMain.data.galaxy.PlanetById(t.astroId);
                if (pd == null || pd.factory == null)
                    return null;
                EntityData[] ep = pd.factory.entityPool;
                if (ep == null || t.objId >= ep.Length)
                    return null;
                int sid = ep[t.objId].stationId;
                PlanetTransport tr = pd.factory.transport;
                if (tr == null || tr.stationPool == null)
                    return null;
                if (sid <= 0 || sid >= tr.stationPool.Length)
                    return null;
                StationComponent sc = tr.stationPool[sid];
                if (sc == null || sc.id <= 0)
                    return null;
                return sc;
            }
            catch
            {
                return null;
            }
        }

        // ---- 每帧一次的行数缓存：RowExtra 会被 DetermineEntryVisible 每帧每行调一次 ----
        private static readonly Dictionary<long, int> RowCache = new Dictionary<long, int>();
        private static int _cacheFrame = -1;

        private static int CachedRows(ControlPanelTarget t)
        {
            int f = Time.frameCount;
            if (f != _cacheFrame)
            {
                RowCache.Clear();
                _cacheFrame = f;
            }
            long key = ((long)t.astroId << 32) | (uint)t.objId;
            int rows;
            if (RowCache.TryGetValue(key, out rows))
                return rows;
            rows = RowsFor(StationOf(t));
            RowCache[key] = rows;
            return rows;
        }

        // ==================== 行高记账（给 UIControlPanelWindow 的补丁用） ====================

        /// <summary>
        /// 本站这一行要额外加多高（像素）。拿不到就是 0（不加高，退回原版行高）。
        /// 动态：<c>(行数 − 1) × 格子高</c>，行数由这一站有货的种类数决定。
        /// </summary>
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

                int rows = CachedRows(t);
                if (rows <= MinRows)
                    return 0;
                return Mathf.RoundToInt(slotH) * (rows - MinRows);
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
        /// 返回这一行实际可用的槽位数组（长度 = 行数 × 5；克隆失败就退回原版 5 个）。
        /// 只对本站调用。每帧都会进来一次（由 <c>UpdateItems</c> 的补丁驱动）。
        /// </summary>
        internal static UIControlPanelStorageItem[] Prepare(
            UIControlPanelStationEntry e, UIControlPanelStorageItem[] baseSlots, StationComponent sc)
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
                        st.RowH0 = BaseRowH(e);
                        st.SizeDeltaY0 = e.rectTransform.sizeDelta.y;
                    }
                    st.Saved = true;
                }

                int rows = RowsFor(sc);
                if (rows < MinRows) rows = MinRows;
                if (rows > MaxRows) rows = MaxRows;
                int want = rows * Columns;
                int extraNeed = want - baseSlots.Length;
                if (extraNeed < 0) extraNeed = 0;

                if (extraNeed > 0)
                    EnsureExtra(e, st, baseSlots, extraNeed);

                st.Rows = rows;
                st.ExtraH = Mathf.RoundToInt(SlotH(baseSlots)) * (rows - MinRows);

                // 行数变少时，超出的克隆体要藏起来：它们不在返回数组里，外部不会替我们隐藏。
                if (st.Extra != null)
                {
                    for (int i = extraNeed; i < st.Extra.Length; i++)
                    {
                        if (st.Extra[i] == null)
                            continue;
                        st.Extra[i].index = -1;
                        st.Extra[i].SetVisible(false);
                    }
                }

                // ---- 行高每帧对一次（幂等）：已经是目标值就直接返回 ----
                ApplyRowHeight(e, st);

                // ---- 排版：首次 / 行高变了 / 行数变了 / 上次没拿到可用宽度 ----
                float rowH = e.rectTransform != null ? e.rectTransform.rect.height : 0f;
                bool needLayout = !st.Laid || st.LastRows != rows || Mathf.Abs(rowH - st.LastH) > 0.5f;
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
                    st.LastRows = rows;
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

            var all = new List<UIControlPanelStorageItem>(st.Rows * Columns);
            for (int i = 0; i < baseSlots.Length; i++)
                all.Add(baseSlots[i]);
            int n = st.Rows * Columns - baseSlots.Length;
            for (int i = 0; i < n; i++)
                all.Add(st.Extra != null && i < st.Extra.Length ? st.Extra[i] : null);
            return all.ToArray();
        }

        /// <summary>
        /// 原版行高。<b>优先读总控面板自己的 <c>objectEntryPrefabHeights</c></b>
        /// —— 那是建窗口时按 prefab 记下的原始值，永远不受我们加高/还原的影响。
        /// 直接读实例 <c>rect.height</c> 只有在「第一次 Prepare 时行还没被加高」的前提下才对，
        /// 而行高现在由 <see cref="RowExtra"/> 提前报给窗口了，那个前提并不成立（会越加越高）。
        /// </summary>
        private static float BaseRowH(UIControlPanelStationEntry e)
        {
            try
            {
                UIControlPanelWindow w = e.masterWindow;
                if (w != null)
                {
                    int[] hts = ControlPanelRows.Heights(w);
                    int idx = (int)e.target.entryType;
                    if (hts != null && idx >= 0 && idx < hts.Length && hts[idx] > 1)
                        return hts[idx];
                }
            }
            catch
            {
            }

            if (e.rectTransform == null)
                return 0f;
            float h = e.rectTransform.rect.height;
            if (h <= 1f)
                h = e.rectTransform.sizeDelta.y;
            return h;
        }

        /// <summary>格子原始高度（原版 26 px 左右）。</summary>
        private static float SlotH(UIControlPanelStorageItem[] baseSlots)
        {
            float h = baseSlots[0].rectTransform.sizeDelta.y;
            if (h <= 1f || h > 200f)
                h = baseSlots[0].rectTransform.rect.height;
            if (h <= 1f || h > 200f)
                h = 26f;
            return h;
        }

        /// <summary>
        /// 按需补克隆槽位。池子只增不减 —— 行数在「3 行 ↔ 2 行」之间来回跳时
        /// 不会反复 Instantiate / Destroy（那会产生大量 UI 垃圾，也会让布局抖）。
        /// </summary>
        private static void EnsureExtra(UIControlPanelStationEntry e, State st,
                                        UIControlPanelStorageItem[] baseSlots, int need)
        {
            if (st.Extra != null && st.Extra.Length >= need)
                return;

            UIControlPanelStorageItem src = baseSlots[0];
            Transform parent = src.rectTransform.parent;

            // 原版这一组槽位是手工摆位的；万一有 LayoutGroup，它会按自己的规则重排，
            // 10 个以上孩子必然溢出。这里只对本站这一行关掉它，位置由 Layout 统一给。
            if (!st.LayoutKilled && parent != null)
            {
                st.LayoutKilled = true;
                LayoutGroup lg = parent.GetComponent<LayoutGroup>();
                if (lg != null && lg.enabled)
                {
                    lg.enabled = false;
                    Plugin.Log.LogInfo("总控面板: 物品槽容器带 " + lg.GetType().Name +
                                       "，已对本站这一行关闭（改用手工摆位）");
                }
            }

            int old = st.Extra != null ? st.Extra.Length : 0;
            var arr = new UIControlPanelStorageItem[need];
            if (old > 0)
                Array.Copy(st.Extra, arr, old);

            for (int i = old; i < need; i++)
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
                arr[i] = it;
            }

            st.Extra = arr;
            Plugin.Log.LogInfo("总控面板: 本站条目槽位池扩到 " + need + " 个克隆件（+ 原版 " +
                               baseSlots.Length + " 格）");
        }

        /// <summary>
        /// 把 <c>rows × 5</c> 个槽位排成网格：横向沿用原版 5 格的位置（第 1 行就是原版那 5 列），
        /// 纵向把「整块」放在这一行的**实际矩形**里居中。
        ///
        /// <para>
        /// 关键点：行的 pivot 是顶部，加高之后行中心会往下走；格子的锚点又可能是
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

            int rows = st.Rows < MinRows ? MinRows : st.Rows;
            int count = rows * Columns;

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

            // 【0.9.83】只有 1 行时不做任何缩放 / 重排 —— 完全退回原版那 5 格的位置与大小。
            // 否则 sH 会算出 (行高−6)/格子高 ≈ 2.0，被 MaxScale 夹到 1.45，
            // 本来「只有 3 种资源」的站反而把格子放大 45%，比原版还突兀。
            if (rows <= MinRows)
            {
                for (int k = 0; k < baseSlots.Length; k++)
                {
                    if (baseSlots[k] == null || baseSlots[k].rectTransform == null)
                        continue;
                    baseSlots[k].rectTransform.localScale = st.Scl;
                    baseSlots[k].rectTransform.anchoredPosition = st.Pos[k];
                }
                st.ColPitch = pitch;
                return;
            }

            // ---- 缩放：纵向受「这一行的实际高度」限制，横向受「到右侧图标组为止的宽度」限制 ----
            float rowH = e.rectTransform != null ? e.rectTransform.rect.height : (st.RowH0 + st.ExtraH);
            float sH = rowH > 1f ? (rowH - 6f) / (rows * slotH) : 1f;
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

            for (int k = 0; k < count; k++)
            {
                UIControlPanelStorageItem it = k < baseSlots.Length
                    ? baseSlots[k]
                    : (st.Extra != null && k - baseSlots.Length < st.Extra.Length
                        ? st.Extra[k - baseSlots.Length]
                        : null);
                if (it == null || it.rectTransform == null)
                    continue;

                RectTransform rt = it.rectTransform;
                int col = k % Columns;
                int row = k / Columns;

                // 锚点参考点（父空间）：anchor 归一化位置 → 父 rect 里的点
                float ay = rt.anchorMin.y == rt.anchorMax.y ? rt.anchorMin.y : 0.5f;
                float refY = (ay - prt.pivot.y) * prt.rect.height;

                // 整块以行中心对称排：第 0 行在上、第 rows-1 行在下
                float localY = centerY + ((rows - 1) * 0.5f - row) * rowPitch;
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
        /// 把这一行的 RectTransform 调到 <c>原版行高 + ExtraH</c>，并把「原来正好和行一样高」的
        /// 子节点一起拉高。幂等：高度已经是目标值就直接返回。
        /// <para>
        /// 【0.9.83】<c>ExtraH</c> 现在会变（1 行 → 0、3 行 → 两行高），所以「子节点识别基准」
        /// 从「原始行高」改成「改之前的当前行高」—— 否则行数缩回去时，已经被拉高的背景
        /// 认不出来，会一直停在 2 行高。
        /// </para>
        /// </summary>
        private static void ApplyRowHeight(UIControlPanelStationEntry e, State st)
        {
            if (e == null || e.rectTransform == null || st.RowH0 <= 1f)
                return;

            RectTransform rr = e.rectTransform;
            bool stretchedY = rr.anchorMin.y != rr.anchorMax.y;
            float h0 = st.RowH0;
            float h1 = h0 + st.ExtraH;

            float cur = rr.sizeDelta.y;
            float target = stretchedY
                ? st.SizeDeltaY0 - st.ExtraH      // 纵向拉伸锚点：高度 = 父高 − sizeDelta
                : h1;
            if (Mathf.Abs(cur - target) <= 0.5f)
                return;                                 // 已经对

            if (stretchedY && !st.StretchWarned)
            {
                st.StretchWarned = true;
                Plugin.Log.LogWarning("总控面板: 本站行是纵向拉伸锚点（高度由父节点决定），" +
                                      "只能靠 sizeDelta 挤出 " + st.ExtraH + " px，排版可能偏挤");
            }

            rr.sizeDelta = new Vector2(rr.sizeDelta.x, target);

            // 行背景 / 高亮框这类「本来和整行一样高」的节点：跟着拉高，否则加高后背景只有半行。
            // 用「高度≈改之前的行高」来认，不碰图标、文字这些小块。
            int n = rr.childCount;
            for (int i = 0; i < n; i++)
            {
                var c = rr.GetChild(i) as RectTransform;
                if (c == null)
                    continue;
                if (Mathf.Abs(c.sizeDelta.y - cur) > 1.5f)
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
                    st.LastRows = -1;
                }

                if (e.rectTransform != null && st.RowH0 > 1f)
                {
                    RectTransform rr = e.rectTransform;
                    bool stretchedY = rr.anchorMin.y != rr.anchorMax.y;
                    float target = stretchedY ? st.SizeDeltaY0 : st.RowH0;
                    float h1 = rr.sizeDelta.y;
                    if (Mathf.Abs(rr.sizeDelta.y - target) > 0.5f)
                    {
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

                st.ExtraH = 0;
                st.Rows = MinRows;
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
                  .Append(" +").Append(st.ExtraH)
                  .Append(" 行数=").Append(st.Rows);
                Plugin.Log.LogInfo(sb.ToString());
            }
            catch
            {
            }
        }
    }
}
