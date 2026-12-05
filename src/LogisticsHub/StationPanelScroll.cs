using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace LogisticsHub
{
    /// <summary>
    /// 【0.9.51】总控面板右侧「信息」页签的物料列表：<b>6 行窗口 + 滚轮翻格</b>。
    ///
    /// <para>
    /// <b>为什么推倒 0.9.50 的做法</b>：0.9.50 把行扩到 20 个、外面套了一个自建
    /// <c>RectMask2D</c> 视口，靠平移 <c>anchoredPosition</c> 滚动。实机截图反馈「显示错位」。
    /// 根因有三条，每一条都不是调参数能解决的：
    /// <list type="number">
    /// <item>视口定位用的是原容器左上/右上角的中点（<b>顶部中缝</b>），不是左上角 ——
    ///       于是遮罩只盖住面板右半边，每行的图标、名称、滑块全被裁掉，只剩右边的供需按钮；</item>
    /// <item>行 reparent 到新视口后，行内的「本地/星际供应」弹层也跟着被遮罩裁掉；</item>
    /// <item>原版 <c>OnStationIdChange</c> 按 <c>storage.Length</c>（本站 20）把
    ///       <c>deliveryGroupRectTransform</c> 摆到 <c>-144 - 20×行距 ≈ -1680</c>，
    ///       直接掉到面板外 —— 无人机/运输机/翘曲器读数和电力条整块消失。</item>
    /// </list>
    /// </para>
    ///
    /// <para>
    /// <b>0.9.51 的做法</b>：不新造行、不造遮罩、不 reparent。原版那 6 行本来就是「任意下标的显示槽」
    /// （<c>SetData(factory, station, 真实下标)</c>），于是把它们当成一个**滑动窗口**：
    /// 一次给 6 个连续的有货格子，滚轮把窗口按行移动，窗口外的行 <c>_Close()</c> 隐藏。
    /// 行仍在原父节点、原位、原尺寸，弹层和滑块全部照常；面板底部用一行小字提示
    /// 「显示 1-6 / 共 12 格」。
    /// </para>
    ///
    /// <para>
    /// 顺带把 <c>deliveryGroupRectTransform</c> 的 y 按「最多 6 行」重算，
    /// 让无人机/运输机/电力条回到面板里。
    /// </para>
    /// </summary>
    internal static class StationPanelRows
    {
        /// <summary>面板里物理上能放下的行数（原版就是 6 行，行高 + 间距 = 76.8 px）。</summary>
        private const int MaxVisible = 6;

        /// <summary>重新扫格子（库存变化）的间隔，秒。</summary>
        private const float RescanInterval = 0.75f;

        private static UIControlPanelStationInspector _ins;
        private static RectTransform _panel;
        private static UIControlPanelStationStorage[] _rows;
        private static List<int> _slots = new List<int>();

        private static PlanetFactory _factory;
        private static StationComponent _sc;

        /// <summary>当前窗口第一行对应的 <c>_slots</c> 下标。</summary>
        private static int _start;

        /// <summary>格子列表签名：变了才重新绑定，避免打断玩家拖滑块。</summary>
        private static int _sig = -1;

        private static long _stationKey;
        private static float _nextScan;

        private static Text _hint;
        private static int _hintOn = -1;
        private static RectTransform _infoRect;
        private static int _lastN;
        private static bool _logged;
        /// <summary>滚轮最小间隔，避免 GetAxis 连续几帧非零时一次滚过多格。</summary>
        private static float _nextWheel;
        private static bool _wheelLogged;
        private static bool _stepLogged;
        /// <summary>上一帧的滚轮值：只在「由 0 变非 0」时翻页，避免一次滚动翻多格。</summary>
        private static float _lastWheel;
        /// <summary>本帧是否已经步进过（两个驱动通道去重）。</summary>
        private static int _stepFrame = -1;
        /// <summary>本次窗口行数（正常 = 6；别的 MOD 把行数改小时跟着变小）。</summary>
        private static int _visible = 6;

        /// <summary>面板被销毁（读档 / 换存档）后，旧引用会变成 Unity 伪 null。</summary>
        internal static void ResetIfGone()
        {
            // 只看两个「一定存在」的引用：提示行的 Text 可能因为取不到字体建不出来，
            // 不能拿它当「面板还在」的判据，否则每次换站都会把滚动位置清回第一行。
            if (_ins != null && _panel != null)
                return;
            _ins = null;
            _panel = null;
            _rows = null;
            _slots = new List<int>();
            _factory = null;
            _sc = null;
            _start = 0;
            _sig = -1;
            _stationKey = 0;
            _nextScan = 0f;
            _hint = null;
            _hintOn = -1;
            _infoRect = null;
            _lastN = 0;
            _logged = false;
            _nextWheel = 0f;
            _wheelLogged = false;
            _stepLogged = false;
            _lastWheel = 0f;
            _stepFrame = -1;
        }

        /// <summary>
        /// 原版 <c>OnStationIdChange</c> 之后调用：把 6 行绑成当前窗口，并修好下方的读数区。
        /// 只对本站（<c>storage.Length ≥ C.MaxItemKinds</c>）调用。
        /// </summary>
        internal static void Bind(UIControlPanelStationInspector ins,
                                  PlanetFactory factory,
                                  StationComponent sc,
                                  UIControlPanelStationStorage[] rows)
        {
            if (ins == null || sc == null || rows == null || rows.Length == 0)
                return;

            ResetIfGone();

            // 换站 → 窗口回到第一行；同一站重开页签保持位置。
            long key = StationKey.Of(factory, sc.entityId);
            if (key != _stationKey)
            {
                _stationKey = key;
                _start = 0;
            }

            _ins = ins;
            _panel = Panel(ins);
            _rows = rows;
            _factory = factory;
            _sc = sc;
            _infoRect = ins.infoRectTransform;

            EnsureWheel(ins);
            EnsureHint(ins);
            _visible = Mathf.Clamp(rows.Length, 1, MaxVisible);
            FixDeliveryGroup(ins, sc, _visible);

            ScanSlots();
            ClampStart(_visible);
            Apply(_visible);

            if (!_logged)
            {
                _logged = true;
                RectTransform dp = ins.deliveryGroupRectTransform;
                Plugin.Log.LogInfo("总控面板: 物料列表 = " + _visible + " 行窗口（共 " + _slots.Count +
                                   " 个有货格，滚轮按格翻页）；读数区 y=" +
                                   (dp != null ? dp.anchoredPosition.y.ToString("0") : "?"));
            }

            _nextScan = Time.unscaledTime + RescanInterval;
        }

        /// <summary>
        /// 面板矩形（滚轮判定用）。优先用原版序列化的 <c>rectTransform</c>；没赋值、
        /// 或它其实是个小方块（不是整块面板）时退回自身 transform —— 判定区太小会「滚不动」。
        /// </summary>
        private static RectTransform Panel(UIControlPanelStationInspector ins)
        {
            if (ins == null)
                return null;
            RectTransform own = ins.transform as RectTransform;
            RectTransform rt = ins.rectTransform;
            if (rt == null)
                return own;
            if (own != null && (rt.rect.width < 100f || rt.rect.height < 100f))
                return own;
            return rt;
        }

        /// <summary>
        /// 【配置回退】不做滚轮翻页时用：只把前 N 个有货格子填进现有行，并修好读数区位置。
        /// 等价于 0.9.49 的行为（出问题时可以在配置里一键退回）。
        /// </summary>
        internal static void FillFirst(UIControlPanelStationInspector ins,
                                       PlanetFactory factory,
                                       StationComponent sc,
                                       UIControlPanelStationStorage[] rows)
        {
            if (ins == null || sc == null || sc.storage == null || rows == null || rows.Length == 0)
                return;

            FixDeliveryGroup(ins, sc, rows.Length);

            int limit = SlotLimit(rows.Length, sc.storage.Length);
            int shown = 0;
            for (int i = 0; i < limit && shown < rows.Length; i++)
            {
                if (sc.storage[i].itemId <= 0)
                    continue;
                UIControlPanelStationStorage ui = rows[shown];
                if (ui == null) { shown++; continue; }
                ui.SetData(factory, sc, i);
                ui._Open();
                ui.ClosePopMenu();
                shown++;
            }
            for (; shown < rows.Length; shown++)
                if (rows[shown] != null)
                    rows[shown]._Close();
        }

        /// <summary>
        /// 原版按 <c>storage.Length</c>（本站 20）把下方读数区摆到面板外。
        /// 这里按「面板实际能显示的行数」重算，无人机 / 运输机 / 翘曲器 / 电力条才回得来。
        /// </summary>
        private static void FixDeliveryGroup(UIControlPanelStationInspector ins,
                                             StationComponent sc, int rows)
        {
            RectTransform group = ins.deliveryGroupRectTransform;
            if (group == null || ins.storageUIPrefab == null)
                return;

            RectTransform prefab = ins.storageUIPrefab.transform as RectTransform;
            if (prefab == null)
                return;

            float rowH = prefab.sizeDelta.y;
            if (rowH < 8f)
                rowH = prefab.rect.height;          // 行高被拉伸时的兜底
            if (rowH < 8f)
                return;

            int stored = sc.storage != null ? sc.storage.Length : rows;
            int shown = Mathf.Min(stored, rows);

            // 与原版同一个公式：-144 - 行数 × (行高 + 6)。只是行数换成「看得见的行数」。
            float y = -144f - shown * (rowH + 6f);
            Vector2 p = group.anchoredPosition;
            if (Mathf.Abs(p.y - y) > 0.5f)
                group.anchoredPosition = new Vector2(p.x, y);
        }

        /// <summary>重扫「有货的格子」，签名变了才重新绑定。</summary>
        private static void ScanSlots()
        {
            List<int> slots = _slots;
            if (slots == null)
                slots = _slots = new List<int>();
            slots.Clear();

            StationComponent sc = _sc;
            if (sc == null || sc.storage == null)
            {
                _sig = -1;
                return;
            }

            int sig = 17;
            StationStore[] st = sc.storage;

            // 【0.9.79】Nebula 兜底：它的面板补丁拿 storageUIs 的长度当上限索引本站卡槽。
            // 越界保护没挂上时（Nebula 改了方法名 / 程序集还没加载），只把「原版行数以内」的
            // 格子放进窗口 —— 面板退化成只显示前几格，但不会把游戏崩掉。
            int limit = SlotLimit(_rows != null ? _rows.Length : 6, st.Length);

            for (int i = 0; i < limit; i++)
            {
                if (st[i].itemId <= 0)
                    continue;                       // 空格不占行（左列通常前几格就空）
                slots.Add(i);
                sig = unchecked(sig * 31 + i);
            }
            sig = unchecked(sig * 31 + slots.Count);
            _sig = sig;
        }

        /// <summary>
        /// 可以交给面板显示的卡槽上限。
        ///
        /// 正常情况下就是 <c>storage.Length</c>（本站 20）—— 行只有 <paramref name="rows"/> 个，
        /// 靠滑动窗口翻。但装了 Nebula 而越界保护没挂上时必须收窄到 <paramref name="rows"/>：
        /// Nebula 的 <c>_OnUpdate_Prefix</c> 会拿行的 <c>index</c> 直接索引原版那个定长数组，
        /// 下标一旦 ≥ 行数就是 <c>IndexOutOfRangeException</c>（见 <see cref="NebulaCompat"/>）。
        /// </summary>
        private static int SlotLimit(int rows, int stored)
        {
            if (NebulaCompat.Present && !NebulaCompat.Guarded && rows > 0 && stored > rows)
                return rows;
            return stored;
        }

        private static void ClampStart(int rows)
        {
            int max = Mathf.Max(0, _slots.Count - Mathf.Max(1, rows));
            if (_start > max) _start = max;
            if (_start < 0) _start = 0;
        }

        /// <summary>把窗口 [start, start+rows) 里的格子绑到各行上；窗口外的行关闭。</summary>
        private static void Apply(int rows)
        {
            if (_rows == null || _sc == null)
                return;

            int n = Mathf.Clamp(rows, 1, _rows.Length);
            for (int k = 0; k < _rows.Length; k++)
            {
                UIControlPanelStationStorage ui = _rows[k];
                if (ui == null)
                    continue;

                int slot = k < n ? _start + k : -1;
                if (slot >= 0 && slot < _slots.Count)
                {
                    int real = _slots[slot];
                    bool changed = ui.index != real || ui.station != _sc || !ui.active;
                    ui.SetData(_factory, _sc, real);   // 真实下标 → 数量条 / 滑块不会串格
                    ui._Open();
                    if (changed)
                        ui.ClosePopMenu();
                }
                else if (ui.active)
                {
                    ui._Close();
                }
            }

            UpdateHint(n);
        }

        // ==================== 滚轮 ====================

        private static void EnsureWheel(UIControlPanelStationInspector ins)
        {
            if (ins == null)
                return;
            // 不检查 activeInHierarchy：Bind 可能在面板刚打开、还没激活的那一帧跑，
            // 漏挂就会永远没有滚轮（组件挂在未激活对象上本身没问题，激活后自然开始跑）。
            if (ins.gameObject.GetComponent<StationRowsWheel>() == null)
                ins.gameObject.AddComponent<StationRowsWheel>();
        }

        /// <summary>每帧：先按需重扫库存，再处理滚轮。挂在 inspector 上，面板关掉就不跑。</summary>
        internal static void Step()
        {
            if (_ins == null || _rows == null)
                return;

            // 两条驱动通道（组件 Update + 原版 _OnUpdate 的 Postfix）都会调进来，一帧只算一次。
            int frame = Time.frameCount;
            if (frame == _stepFrame)
                return;
            _stepFrame = frame;

            float now = Time.unscaledTime;
            UpdateHint(_lastN);                 // 顺带把「切到别的页签」时的提示行收起来

            if (!_stepLogged)
            {
                _stepLogged = true;
                Plugin.Log.LogInfo("总控面板: 物料列表滚动组件已运行");
            }

            if (now >= _nextScan)
            {
                _nextScan = now + RescanInterval;
                int old = _sig;
                ScanSlots();
                if (_sig != old)
                {
                    ClampStart(_visible);
                    Apply(_visible);
                }
            }

            int max = Mathf.Max(0, _slots.Count - Mathf.Max(1, _visible));

            // 【0.9.52】原来读 Input.mouseScrollDelta —— DSP 不用这个字段，
            // 它自己每帧在 VFInput.OnUpdate 里用 Input.GetAxis("Mouse Wheel") 取滚轮，
            // 再把「在滚动视图上」的那部分清零。原版 UIComboBox 读的就是
            // VFInput.inScrollMouseWheel（未经过滤的原始值），所以这里优先用同一个。
            float d = WheelDelta();
            if (Mathf.Abs(d) < 0.01f)
            {
                _lastWheel = 0f;
                return;
            }

            bool onPanel = MouseOnPanel();
            LogWheelOnce(d, onPanel);
            if (!onPanel)
            {
                _lastWheel = d;                 // 别把「面板外滚过」的残值带进来，否则移进面板第一下会丢
                return;
            }

            // 一次物理滚动只翻一格：GetAxis 的回调可能连续几帧非零，只在「由 0 变非 0」时动作。
            bool rising = Mathf.Abs(_lastWheel) < 0.01f;
            _lastWheel = d;
            if (!rising || now < _nextWheel)
                return;
            _nextWheel = now + 0.05f;

            if (max <= 0)
                return;

            int step = Mathf.RoundToInt(d);
            if (step == 0)
                step = d > 0f ? 1 : -1;

            int before = _start;
            _start = Mathf.Clamp(_start - step, 0, max);
            if (_start != before)
                Apply(_visible);
        }

        /// <summary>
        /// 滚轮原始值。DSP 的 <c>UIComboBox</c> 也用这个字段，说明它在游戏里是可靠的；
        /// 后两个只是别的版本/环境下的兜底。
        /// </summary>
        private static float WheelDelta()
        {
            float d = 0f;
            try { d = VFInput.inScrollMouseWheel; }
            catch { }
            if (Mathf.Abs(d) >= 0.01f)
                return d;

            d = Input.mouseScrollDelta.y;
            if (Mathf.Abs(d) >= 0.01f)
                return d;

            try { d = Input.GetAxis("Mouse Wheel"); }
            catch { }
            return d;
        }

        /// <summary>
        /// 鼠标是否在右侧详情面板上。
        /// <b>不能用 <c>RectangleContainsScreenPoint</c> 传 null 相机</b>：DSP 的 UI 是
        /// ScreenSpaceCamera，传 null 时它按「Overlay，世界坐标 == 屏幕坐标」算，判定必然失败
        /// （这是 0.9.51 滚不动的另一半原因）。这里直接把四角转到屏幕坐标比区间。
        /// </summary>
        private static bool MouseOnPanel()
        {
            if (_panel == null)
                return true;                    // 拿不到面板矩形就不拦，宁可多翻也不要完全不响应
            if (!_panel.gameObject.activeInHierarchy)
                return false;

            Rect r;
            return TryPanelScreenRect(out r) && r.Contains(Input.mousePosition);
        }

        private static bool TryPanelScreenRect(out Rect r)
        {
            r = default(Rect);
            if (_panel == null)
                return false;

            Canvas c = _panel.GetComponentInParent<Canvas>();
            Camera cam = c != null && c.renderMode != RenderMode.ScreenSpaceOverlay ? c.worldCamera : null;

            Vector3[] corners = new Vector3[4];
            _panel.GetWorldCorners(corners);

            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            for (int i = 0; i < 4; i++)
            {
                Vector3 sp = cam != null ? cam.WorldToScreenPoint(corners[i]) : corners[i];
                if (sp.x < minX) minX = sp.x;
                if (sp.x > maxX) maxX = sp.x;
                if (sp.y < minY) minY = sp.y;
                if (sp.y > maxY) maxY = sp.y;
            }
            r = new Rect(minX, minY, maxX - minX, maxY - minY);
            return true;
        }

        /// <summary>只打一次：确认 Step 在跑、原始值是多少、命中判定是真是假。</summary>
        private static void LogWheelOnce(float d, bool onPanel)
        {
            if (_wheelLogged)
                return;
            _wheelLogged = true;

            Rect r;
            bool has = TryPanelScreenRect(out r);
            Plugin.Log.LogInfo("总控面板: 滚轮 = " + d.ToString("0.###") + "，鼠标在面板上 = " + onPanel +
                               (has
                                    ? "，面板屏幕区 = " + r.x.ToString("0") + "," + r.y.ToString("0") + " " +
                                      r.width.ToString("0") + "×" + r.height.ToString("0")
                                    : "，面板矩形未取到") +
                               "，鼠标 = " + ((Vector2)Input.mousePosition).x.ToString("0") + "," +
                               ((Vector2)Input.mousePosition).y.ToString("0"));
        }

        // ==================== 提示行 ====================

        private static void EnsureHint(UIControlPanelStationInspector ins)
        {
            RectTransform p = Panel(ins);
            if (p == null)
                return;
            if (_hint != null)
            {
                // 已经建过：万一宿主矩形换了（布局第一帧宽高还是 0），搬过去，不重建，
                // 否则会留下一个孤儿 Text 和新的叠在一起。
                if (_hint.transform.parent != p)
                    _hint.transform.SetParent(p, false);
                return;
            }

            Font font = null;
            if (ins.namePlaceHolderText != null)
                font = ins.namePlaceHolderText.font;
            if (font == null)
                return;

            GameObject go = new GameObject("hub-storage-hint");
            go.layer = p.gameObject.layer;
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.SetParent(p, false);
            rt.anchorMin = new Vector2(0f, 0f);     // 面板左下角：页签按钮在右下，不打架
            rt.anchorMax = new Vector2(0f, 0f);
            rt.pivot = new Vector2(0f, 0f);
            rt.anchoredPosition = new Vector2(18f, 12f);
            rt.sizeDelta = new Vector2(320f, 22f);
            rt.localScale = Vector3.one;

            Text t = go.AddComponent<Text>();
            t.font = font;
            t.fontSize = 14;
            t.color = new Color(0.56f, 0.68f, 0.78f, 0.9f);
            t.alignment = TextAnchor.MiddleLeft;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;
            t.supportRichText = false;
            t.text = "";

            _hint = t;
            _hintOn = -1;
        }

        private static void UpdateHint(int n)
        {
            _lastN = n;
            if (_hint == null)
                return;

            // 只在「信息」页签显示：切到设置/运输/配对时这行小字没有意义。
            bool infoOn = _infoRect == null || _infoRect.gameObject.activeInHierarchy;

            int total = _slots.Count;
            bool show = infoOn && n > 0 && total > n;
            int on = show ? 1 : 0;
            if (_hintOn != on)
            {
                _hint.gameObject.SetActive(show);
                _hintOn = on;
            }
            if (!show)
                return;

            int last = Mathf.Min(total, _start + n);
            string s = "显示 " + (_start + 1) + "-" + last + " / 共 " + total + " 格 · 滚轮翻页";
            if (_hint.text != s)
                _hint.text = s;
        }
    }

    /// <summary>滚轮驱动（挂在 <c>UIControlPanelStationInspector</c> 上，面板关闭时随对象停跑）。</summary>
    internal class StationRowsWheel : MonoBehaviour
    {
        private void Update()
        {
            try
            {
                StationPanelRows.Step();
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("总控面板: 物料列表滚动失败 — " + e.Message);
                enabled = false;
            }
        }
    }
}
