using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.UI;

namespace LogisticsHub
{
    /// <summary>
    /// 站体窗口里的「本站改造」：卡槽排布 + 右侧只读的采矿情况。
    ///
    /// 为什么不再有独立面板：0.9.0~0.9.3 把 20 格物资拆进了一个自建窗口（Alt+H），
    /// 结果玩家点开站体时屏幕上是**两个**面板 —— 原版窗口（6 个空栏位 + 设置）
    /// 和自建窗口（物资 + 采矿），内容重复、还互相压住。用户实测反馈的正是这一点。
    ///
    /// 0.9.4 改成「只有一个面板，就是原版站体窗口本身」：
    ///   ① <see cref="Patch_StationSlots"/> 把原版 `storageUIs` 从 6 个补造到
    ///      <see cref="C.ManualSlots"/> 个，并把行距压到 <see cref="C.SlotPitch"/>、
    ///      卡槽等比缩到 <see cref="C.SlotScale"/> —— 10 行 580 px 装得进 1080p；
    ///   ② 本类在窗口内容区右侧挂一列只读清单（每种矿：图标 / 名称 / 剩余储量 / 站内库存），
    ///      并把窗口横向加宽同样的宽度；
    ///   ③ 原版站（别的物流塔）一个像素都不动：卡槽恢复 76 px / 1.0 缩放，窗口恢复原宽，
    ///      采矿列隐藏。
    ///
    /// 为什么把采矿列画在**原版窗口里**而不是另开窗口：原版窗口每帧 `RefreshTrans`
    /// 只重算高度，宽度由我们设一次就能稳定；而且窗口被玩家拖着走时，列跟着走，
    /// 不会有「面板飘在别处」的问题。z 序上本列被 `SetAsFirstSibling` 放在最底层，
    /// 所以卡槽自带的供需下拉弹层（`popupBoxRect` 锚在卡槽右外侧）仍然浮在它上面。
    /// </summary>
    internal class StationPanel : MonoBehaviour
    {
        // ---------------- 版面（0.9.31 表格化） ----------------
        // 列高 = ManualSlots × SlotPitch = 540，和左侧 10 行卡槽同高。
        //
        // 0.9.9~0.9.30 是「一段说明文字 + 一堆 13 px 小字 + 10 行两行式矿种」，
        // 玩家实测的两条反馈（「换成表格」「供电/地热/钻孔/电池这些字太小、
        // 背景颜色也不搭」）其实是同一个根因：340 px 宽的列里挤了三层信息，
        // 想放大任何一个字都会顶边，所以只能一路 13 px；而列底又是 0.62 alpha
        // 的半透明深蓝，压在游戏那张亮蓝色行星背景上，13 px 的字自然发糊。
        //
        // 0.9.31 重排成两张表：
        //   ① 上半是四行键值表（供电 / 功率 / 钻孔 / 电池）+ 两行科技表，
        //      标签列固定 46 px、读数列 17~20 px，所有数值左边缘对齐；
        //   ② 下半是真正的四列表格（资源 / 储量 / 处 / 库存），带深色表头条、
        //      斑马纹行底、右对齐数字列 —— 数字列对齐之后「一眼扫完」才成立。
        // 字号整体抬一档：标签 16、读数 17、状态 20、标题 24。
        private const float Pad = 12f;
        private const float KeyW = 46f;          // 标签列宽（供电/科技… 两个汉字 = 32 px）
        private const float ValX = Pad + KeyW;   // 读数列左边缘
        private const float RowPitch = 26.5f;    // 资源表行距：10 行 = 265 px（0.9.52 插了「吸收」行，压 2 px 腾位置）
        /// <summary>
        /// 资源表最多画几行。
        /// 【0.9.59】10 → 9：底部的第 10 行位置腾给「地爆天星」按钮（24 px 高，
        /// 509.5 ~ 533.5，仍在 540 的列高内）。
        /// 【0.9.81】超过 9 种不再截断：改成滚轮翻页（见 <see cref="HandleOreScroll"/>），
        /// 表头「资源」写成「资源 1-9/13」提示还能往下滚。
        /// </summary>
        private const int MaxRows = 9;
        private const float ListTop = 271f;      // 资源表首行
        private const float WindowPadR = 20f;    // 加宽后右侧至少留这么多
        private const float SlotX = 40f;         // 原版卡槽起始 x（storage-box-0 实测 40）
        private const float SlotY = -90f;        // 原版首行 y

        // 资源表的列边界（相对行左边缘，行宽 = MineColW - 2×Pad = 416）
        //
        // 【0.9.37】列宽 380 → 440（行宽 356 → 416）。原因：科技行要加第三条
        // 「地热×1.9」，实测 226 px；加上左格「矿物利用 已解锁」124 px 与标签列 46 px，
        // 356 px 的旧列怎么分都差 40 px（0.9.31 那版把 KeyW 漏算进右格宽度，
        // 实机上右侧文字其实已经挤到左格上）。加宽 60 px 后：
        //   科技行 0.30 → 左 124.8（刚好装「已解锁」）/ 右 245.2（226 有 19 px 余量）；
        //   武器行 0.30 → 左 124.8（「能量+30%」121）/ 右 245.2（「激光…弹10MJ」211）。
        // 四列按新宽度重新分配：名称 +16、储量 +16、处 +4、库存 +12。
        private const float CNameX = 32f;        // 图标 26 px + 6 px 间隙
        private const float CNameW = 112f;       // → 右边缘 144
        private const float CAmtX = 148f;        // 储量
        private const float CAmtW = 100f;        // → 右边缘 248
        private const float CAreaX = 252f;       // 处
        private const float CAreaW = 44f;        // → 右边缘 296
        private const float CStockX = 300f;      // 库存
        private const float CStockW = 116f;      // → 右边缘 416 = 行宽

        // ---------------- 配色 ----------------
        // 0.9.5 把配色从「深底+金色」改成冷色系，但字号只有 10~13 px，冷色又压得偏灰，
        // 实机看就是「字小、颜色和字不搭」（用户 0.9.7 反馈）。
        // 0.9.8 的原则：
        //   · 底部加一层稍实的冷蓝黑，让 14 px 的字有对比度；
        //   · 所有正文统一一个冷色族（白 → 浅青 → 蓝灰），只在末尾降一档亮度，不用五种灰；
        //   · 状态色只给「状态行」三个词用，且都抬高亮度，避免灰扑扑。
        //
        // 0.9.31：底色从 0.62 alpha 提到 0.92 —— 列底压的是游戏里那张亮蓝色行星背景，
        // 半透明底 + 小字 = 字被背景吃掉（玩家反馈「是不是背景颜色搭配的问题」）。
        // 现在整列是一张近实心的深色卡：表头再深一档、偶数行铺一层淡膜做斑马纹，
        // 行与行之间有明确的横向边界，读数字时眼睛不会串行。
        private static readonly Color BgMine = new Color(0.035f, 0.055f, 0.075f, 0.92f);
        private static readonly Color Edge = new Color(0.45f, 0.78f, 0.95f, 0.42f);
        private static readonly Color HeaderBg = new Color(0.10f, 0.16f, 0.22f, 0.96f);  // 表头条
        private static readonly Color RowEven = new Color(0.09f, 0.14f, 0.19f, 0.60f);   // 斑马纹
        private static readonly Color TextMain = new Color(0.94f, 0.98f, 1.00f, 1f);   // 物品名：近白
        private static readonly Color TextValue = new Color(0.66f, 0.90f, 1.00f, 1f);  // 数值：浅青
        private static readonly Color TextDim = new Color(0.74f, 0.84f, 0.91f, 1f);    // 次要说明
        private static readonly Color TextFaint = new Color(0.56f, 0.67f, 0.76f, 1f);  // 表头 / 占位
        private static readonly Color TextKey = new Color(0.60f, 0.77f, 0.88f, 1f);    // 键值表的标签列
        private static readonly Color TitleCol = new Color(0.90f, 0.98f, 1.00f, 1f);   // 列标题
        private static readonly Color Accent = new Color(0.40f, 0.80f, 0.98f, 0.85f);  // 标题下划线 / 强调
        private static readonly Color StGrid = new Color(0.46f, 0.96f, 0.84f, 1f);     // 运行中（电网）
        // 地热的琥珀：0.9.8 用的 (1.00,0.80,0.42) 在深蓝底上太跳，和窗口不是一套色。
        // 压到偏暖的浅金，既还认得出「热」，又不是告警色。
        private static readonly Color StGeo = new Color(0.98f, 0.87f, 0.66f);          // 地热自供电
        private static readonly Color StOff = new Color(0.95f, 0.62f, 0.58f, 1f);      // 未通电
        // 核电（0.9.30）：偏冷绿，和电网的青绿、地热的琥珀区分开 —— 玩家一眼能分出
        // 「现在是谁在供电」，不用读文字。
        private static readonly Color StNuke = new Color(0.66f, 0.96f, 0.72f, 1f);
        // 电力行（原版窗口那一行）专用的低饱和色：截图里 0.9.9 用的亮青 + 亮金
        // 在描边叠伪粗体之后过曝成光斑，这里把明度和饱和度都退一档，让它只当「读数」。
        private static readonly Color PowerValue = new Color(0.62f, 0.78f, 0.88f, 1f);
        private static readonly Color PowerGrid = new Color(0.48f, 0.76f, 0.66f, 1f);
        private static readonly Color PowerGeo = new Color(0.82f, 0.71f, 0.50f, 1f);
        // 「矿物利用」等级：浅金，比地热状态暗一档 —— 它是长期加成，不该比运行状态更抢眼。
        private static readonly Color TechLv = new Color(0.86f, 0.80f, 0.62f, 1f);
        private static readonly Color Line = new Color(0.45f, 0.72f, 0.88f, 0.22f);
        private static readonly Color BattBg = new Color(0.20f, 0.27f, 0.33f, 0.85f);
        // 资源图标底板：比列底再暗半档、偏青，给 80 px 图标一块「槽」的边界。
        // 0.9.26 之前图标是直接贴在深色列上的 22 px 小图，实机看像一块色斑
        // （用户截图反馈「不是实际资源小图标」），加底槽 + 放大后才有图标感。
        private static readonly Color IconBg = new Color(0.10f, 0.155f, 0.20f, 0.70f);

        // ---------------- 静态状态 ----------------
        private static StationPanel _inst;
        private static Sprite _white;
        private static Font _font;
        private static bool _wide;          // 窗口当前是否处于「本站的加宽态」
        private static float _baseW;        // 原版窗口宽度（第一次见到的 sizeDelta.x）
        private static float _slotW = 520f;

        internal static readonly FieldInfo SlotsField =
            AccessTools_Field(typeof(UIStationWindow), "storageUIs");

        /// <summary>面板是否已经建好（诊断用）。</summary>
        internal static bool Ready { get { return _inst != null; } }

        // ---------------- 实例状态 ----------------
        private UIStationWindow _sw;
        private RectTransform _root;
        /// <summary>键值表第 1 行：谁在供电（● 电网 / ● 地热 / ● 核电 / ○ 未通电）。</summary>
        private Text _state;
        /// <summary>键值表第 2 行：功率构成 + 塔顶合计（电网45.2 + 地热6.00 = 塔顶51MW）。</summary>
        private Text _power;
        /// <summary>键值表第 3 行：钻孔节拍（43 个 / 1.0s · ×3.00）。</summary>
        private Text _drill;
        /// <summary>【0.9.52】键值表第 4 行：塔顶大气吸收（3种 · 配1 · 5.1/s）。</summary>
        private Text _gas;
        /// <summary>键值表第 5 行：电池（33%　202.8MJ / 30.0GJ　+6.0MW）。</summary>
        private Text _batt;
        private Image _battImg;
        private RectTransform _battFill;
        private bool _powerStyled;
        // 0.9.12：电力行不再往原版那两个 Text 里写字，而是在它们上面盖两个**自己的**
        // Text（普通 UnityEngine.UI.Text）。原版那两格不管怎么调属性都会同色多遍绘制，
        // 亮色字自己把自己糊成光斑 —— 只有自己造 Text 才能确定它长什么样。
        private Text _geoMw;
        private Text _geoMul;
        private bool _hostHidden;
        /// <summary>科技表第 1 行左格：矿物利用等级。</summary>
        private Text _techLv;
        /// <summary>科技表第 1 行右格：速度 / 耗矿倍率。</summary>
        private Text _techMul;
        /// <summary>科技表第 2 行左格：能量武器加成（0.9.38 起 = 原版「能量武器伤害」升级）。</summary>
        private Text _weapon;
        /// <summary>科技表第 2 行右格：激光 / 电浆伤害与每发能耗（0.9.31 拆成独立 Text，
        /// 之前挤在同一行 340 px 里必然顶边，只能压到 13 px）。</summary>
        private Text _weaponR;
        /// <summary>0.9.30：标题行右侧的核电读数（第 10 格燃料棒 → StationNuclear.PowerMw）。</summary>
        private Text _nuke;
        /// <summary>资源表上方的一行概况：种类 / 总储量。</summary>
        private Text _sumL;
        /// <summary>资源表上方的一行概况：自动格占用 / 每格容量。</summary>
        private Text _sumR;
        private Text _hint;
        private bool _iconLogged;
        private OreRow[] _rows;
        private int _stationId = -1;
        private float _next;

        // ---- 0.9.81 资源表滚轮翻页 ----
        //
        // 资源表只画 9 行（MaxRows），第 10 行位置让给了「地爆天星」按钮，
        // 所以星球资源超过 9 种时以前只能靠 `_hint` 写一句「另 N 种未列出」，
        // 玩家看不到那几种的储量/库存（0.9.80 加长右列之后，13 种资源的星球
        // 会有 4 种查不到明细）。这里改成滚轮翻页：
        //   `_oreTop` = 首行在「矿脉 → 气体」这张总表里的下标，
        //   表头「资源」一格动态写成 `资源 1-9/13`，滚到底就变 `资源 5-13/13`。
        /// <summary>资源表首行在总表里的下标（0 = 第一页）。</summary>
        private int _oreTop;
        /// <summary>上一帧的总行数（矿脉 + 气体），滚轮只在它 &gt; 9 时才接管。</summary>
        private int _oreTotal;
        /// <summary>资源表区域的矩形（不含「地爆天星」按钮），用来判定鼠标是不是在表上。</summary>
        private RectTransform _oreZone;
        /// <summary>表头「资源」那一格 —— 滚动时改写成「资源 1-9/13」。</summary>
        private Text _hName;
        /// <summary>滚轮节流：GetAxis 是平滑量，不节流会一次翻好几页。</summary>
        private float _scrollNext;
        /// <summary>UI canvas 的相机（Overlay 模式为 null），判定鼠标位置时要用。</summary>
        private Camera _oreCam;
        private bool _oreCamReady;
        /// <summary>第一次真的翻页时打一行日志，方便实机确认滚轮通路是否通。</summary>
        private bool _oreScrollLogged;
        /// <summary>UIScrollZone 登记自愈的重试节流与次数（见 <see cref="EnsureScrollZone"/>）。</summary>
        private float _zoneNext;
        private int _zoneTries;
        /// <summary>资源表当前是否需要翻页（= 总行数 &gt; 9）。只有需要时才让 scroll zone 吃掉滚轮，
        /// 否则「滚了没反应、镜头也不动」比原来的「滚了就缩放」更难受。</summary>
        private bool _zoneOn = true;

        // ---- 0.9.59 地爆天星按钮 ----
        private Button _purgeBtn;
        private Image _purgeImg;
        private Text _purgeTxt;
        /// <summary>按钮回调要用「当前打开的那座站」，不能靠每帧参数（点击发生在两帧之间）。</summary>
        private StationComponent _sc;
        private PlanetFactory _fac;
        /// <summary>点击后的临时提示（失败原因 / 已启动），2 秒后回到常态文案。</summary>
        private string _purgeMsg;
        private float _purgeMsgUntil;
        private static readonly Color PurgeOn = new Color(0.62f, 0.20f, 0.16f, 0.96f);
        private static readonly Color PurgeOff = new Color(0.24f, 0.26f, 0.30f, 0.85f);

        private class OreRow
        {
            public RectTransform Root;
            public Image Icon;
            /// <summary>当前图标对应的物品 id：没变就不重设 sprite（换 sprite 会重建网格）。</summary>
            public int IconItem;
            public Text Name;
            /// <summary>储量列（海洋 = 取之不尽）。</summary>
            public Text Amount;
            /// <summary>矿脉处数列。</summary>
            public Text Areas;
            /// <summary>站内库存列。</summary>
            public Text Stock;
        }

        private static FieldInfo AccessTools_Field(Type t, string n)
        {
            try { return t.GetField(n, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public); }
            catch { return null; }
        }

        // ==================== 对外入口 ====================

        /// <summary>
        /// 每次站体窗口切换站点（`OnStationIdChange`）时调用：
        /// 判定是不是本站 → 排卡槽 / 调窗口宽度 / 挂采矿列。
        /// 必须幂等 —— 原版每次开窗都会调它，玩家拖过窗口位置不能被打乱。
        /// </summary>
        internal static void Reflow(UIStationWindow sw)
        {
            try
            {
                if (sw == null || sw.windowTrans == null || sw.transport == null || sw.transport.stationPool == null)
                    return;
                int id = sw.stationId;
                if (id <= 0 || id >= sw.transport.stationPool.Length)
                    return;
                StationComponent sc = sw.transport.stationPool[id];
                if (sc == null || sc.id != id)
                    return;

                bool ours = IsOurs(sw.factory, sc);

                MeasureSlot(sw);
                LayoutSlots(sw, ours);
                LogSwitch(sw, sc, ours);
                if (ours && !Ensure(sw))
                    return;
                FitWidth(sw, ours);
                Patch_StationWindowSize.ResetVertical();
                // 开窗那一帧就把高度夹正：原版 OnStationIdChange 是按 20 行算的高度，
                // 等到下一帧 RefreshTrans 才减会闪一帧 1900 px 高的窗口。
                Patch_StationWindowSize.FixHeight(sw, sc);

                if (!ours)
                {
                    Show(false);
                    return;
                }

                _inst._stationId = -1;          // 强制重画一次
                _inst.Bind(sw, sc);
                _inst.Refresh(true);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("站体面板: 排布失败 — " + e.Message);
            }
        }

        /// <summary>
        /// 每次「窗口切到某个站」打印一行 —— 排查「面板没弹出来」这类问题，
        /// 第一步要能区分「窗口压根没开」和「窗口开了但没认出本站」。
        /// 同一站 + 同一判定结果只打一次，不刷屏。
        /// </summary>
        private static int _logId = int.MinValue;
        private static bool _logOurs;

        private static void LogSwitch(UIStationWindow sw, StationComponent sc, bool ours)
        {
            if (_logId == sc.id && _logOurs == ours)
                return;
            _logId = sc.id;
            _logOurs = ours;
            string win = sw.windowTrans != null
                ? sw.windowTrans.sizeDelta.x.ToString("0") + "×" + sw.windowTrans.sizeDelta.y.ToString("0")
                : "?";
            Plugin.Log.LogInfo("站体面板: 切到站 id=" + sc.id + " entity=" + sc.entityId +
                               (ours ? "（本站）" : "（原版站，保持原样）") +
                               " 卡槽=" + SlotCount(sw) + "/" + (sc.storage != null ? sc.storage.Length : 0) +
                               " 窗口=" + win);
        }

        /// <summary>窗口当前绑定的站（无效时返回 null）。</summary>
        private static StationComponent Current(UIStationWindow sw)
        {
            if (sw == null || sw.transport == null || sw.transport.stationPool == null)
                return null;
            int id = sw.stationId;
            if (id <= 0 || id >= sw.transport.stationPool.Length)
                return null;
            StationComponent sc = sw.transport.stationPool[id];
            return sc != null && sc.id == id ? sc : null;
        }

        /// <summary>原版窗口每帧 `_OnUpdate` 之后调用（0.25 s 节流刷新数值）。</summary>
        internal static void Tick(UIStationWindow sw)
        {
            // 【0.9.6】这里多了一层「自愈」：
            // 正常路径是 OnStationIdChange → Reflow 把采矿列挂上去，但只要那条路径没走到
            // （换站、重开窗口、别的 mod 抢先改了窗口状态、异常被上游吞掉…），
            // _inst 就是 null，整个面板永远不出现，玩家看到的就是「点开站体，右边什么都没有」。
            // _OnUpdate 只在窗口 active 时才被调用，所以它是最可靠的「窗口现在开着」信号：
            // 在这里补一次 Reflow，就能保证「只要窗口开得出来，采矿列就一定在」。
            if (sw == null || !sw.active)
                return;

            if (_inst == null || _inst._sw != sw)
            {
                // 先确认窗口里确实是我们自己的站 —— 原版物流塔不要每帧重排一遍。
                StationComponent cur = Current(sw);
                if (cur == null || !IsOurs(sw.factory, cur))
                {
                    Show(false);
                    return;
                }
                Reflow(sw);
                if (_inst == null || _inst._sw != sw)
                    return;
            }

            try
            {
                _inst.Step(sw);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("站体面板刷新失败: " + e.Message);
            }
        }

        /// <summary>本站判定：protoId / modelIndex 任一命中即可（与 StationTurrets 同口径）。</summary>
        internal static bool IsOurs(PlanetFactory factory, StationComponent sc)
        {
            if (factory == null || sc == null || sc.entityId <= 0 || factory.entityPool == null)
                return false;
            if (sc.entityId >= factory.entityPool.Length)
                return false;
            EntityData ed = factory.entityPool[sc.entityId];
            return ed.protoId == C.ItemId || ed.modelIndex == C.ModelId;
        }

        /// <summary>卡槽数（原版 6 + 我们补造的）。</summary>
        internal static int SlotCount(UIStationWindow sw)
        {
            if (sw == null || SlotsField == null)
                return 0;
            var arr = SlotsField.GetValue(sw) as UIStationStorage[];
            return arr == null ? 0 : arr.Length;
        }

        /// <summary>诊断串：卡槽数量 + 空引用/未初始化数量（0.9.7 定位「一开就关」用）。</summary>
        internal static string SlotDescribe(UIStationWindow sw)
        {
            try
            {
                var arr = sw != null && SlotsField != null
                    ? SlotsField.GetValue(sw) as UIStationStorage[]
                    : null;
                if (arr == null)
                    return "null";
                int nul = 0, uninited = 0;
                for (int i = 0; i < arr.Length; i++)
                {
                    if (arr[i] == null) { nul++; continue; }
                    if (!arr[i].inited) uninited++;
                }
                return arr.Length + "(空" + nul + "/未初始化" + uninited + ")";
            }
            catch (Exception e)
            {
                return "err:" + e.Message;
            }
        }

        private static UIStationStorage[] Slots(UIStationWindow sw)
        {
            if (sw == null || SlotsField == null)
                return null;
            return SlotsField.GetValue(sw) as UIStationStorage[];
        }

        // ==================== 卡槽排布 / 窗口宽度 ====================

        /// <summary>
        /// 卡槽排布。原版每帧只把 `storageUIs[0]` 摆回 (40,-90)，其余位置是 `_OnCreate` 时定的，
        /// 所以这里直接整排重设 —— 原版站恢复 76 px / 1.0，本站改成 58 px / 0.76。
        /// </summary>
        private static void LayoutSlots(UIStationWindow sw, bool ours)
        {
            UIStationStorage[] arr = Slots(sw);
            if (arr == null || arr.Length == 0)
                return;

            float pitch = ours ? C.SlotPitch : 76f;
            float scale = ours ? C.SlotScale : 1f;

            for (int i = 0; i < arr.Length; i++)
            {
                UIStationStorage u = arr[i];
                if (u == null)
                    continue;
                var rt = u.transform as RectTransform;
                if (rt == null)
                    continue;
                rt.anchoredPosition = new Vector2(SlotX, SlotY - pitch * i);
                rt.localScale = new Vector3(scale, scale, 1f);
            }
        }

        /// <summary>卡槽 prefab 的实际尺寸（520×70），面板宽高与行距全跟着它走，不写死。</summary>
        private static void MeasureSlot(UIStationWindow sw)
        {
            if (sw == null || sw.storageUIPrefab == null)
                return;
            var rt = sw.storageUIPrefab.transform as RectTransform;
            if (rt != null && rt.sizeDelta.x > 100f)
                _slotW = rt.sizeDelta.x;
        }

        /// <summary>采矿列的左边界（相对窗口内容区左上角）。</summary>
        private static float ColX()
        {
            return SlotX + _slotW * C.SlotScale + C.MineColGap;
        }

        private static float ExtraW()
        {
            if (_baseW <= 0f)
                return 0f;
            float need = ColX() + C.MineColW + WindowPadR;
            return Mathf.Max(0f, need - _baseW);
        }

        /// <summary>
        /// 窗口宽度：本站 = 原宽 + 采矿列宽；原版站 = 原宽。
        /// 只在「模式切换」时动一次 `anchoredPosition`（按 pivot 折算，保持左边界不动），
        /// 玩家自己拖过的位置在同一个站上不会被反复覆盖。
        /// </summary>
        private static void FitWidth(UIStationWindow sw, bool ours)
        {
            RectTransform win = sw.windowTrans;
            if (win == null)
                return;

            if (_baseW <= 0f)
            {
                _baseW = win.sizeDelta.x;
                if (_baseW < 200f)          // 窗口宽度不是 sizeDelta 语义时不要乱加
                {
                    Plugin.Log.LogWarning("站体面板: 窗口宽度异常（" + _baseW.ToString("0") + "），跳过加宽");
                    _baseW = -1f;
                    return;
                }
            }
            if (_baseW < 0f || ours == _wide)
                return;

            float extra = ExtraW();
            if (extra <= 0f)
                return;

            float dx = ours ? extra : -extra;
            win.sizeDelta = new Vector2(win.sizeDelta.x + dx, win.sizeDelta.y);
            win.anchoredPosition = new Vector2(win.anchoredPosition.x + dx * win.pivot.x,
                                               win.anchoredPosition.y);
            _wide = ours;

            Plugin.Log.LogInfo("站体面板: " + (ours ? "本站" : "原版站") +
                               " → 窗口宽 " + win.sizeDelta.x.ToString("0") +
                               "（原宽 " + _baseW.ToString("0") + "，采矿列 " + C.MineColW.ToString("0") +
                               " @x=" + ColX().ToString("0") + "）");
        }

        // ==================== 构建 ====================

        private static bool Ensure(UIStationWindow sw)
        {
            if (_inst != null && _inst._sw == sw)
                return true;

            if (_inst != null)
            {
                Destroy(_inst.gameObject);
                _inst = null;
            }

            if (sw.storageUIPrefab == null)
            {
                Warn("拿不到 storageUIPrefab，无法定位卡槽容器");
                return false;
            }
            Transform parent = sw.storageUIPrefab.transform.parent;
            if (parent == null)
            {
                Warn("卡槽容器为空，无法挂载采矿列");
                return false;
            }
            if (!EnsureFont(sw))
            {
                Warn("取不到原版字体，无法绘制采矿列");
                return false;
            }

            MeasureSlot(sw);

            var go = new GameObject("hub-mine-column");
            go.layer = parent.gameObject.layer;
            var root = go.AddComponent<RectTransform>();
            root.SetParent(parent, false);
            root.anchorMin = root.anchorMax = new Vector2(0f, 1f);
            root.pivot = new Vector2(0f, 1f);
            root.anchoredPosition = new Vector2(ColX(), SlotY);
            root.sizeDelta = new Vector2(C.MineColW, C.ManualSlots * C.SlotPitch);
            root.localScale = Vector3.one;

            _inst = go.AddComponent<StationPanel>();
            _inst._sw = sw;
            _inst._root = root;
            _inst.Build();

            // z 序很关键，这里既不能放最前也不能放最后：
            //   · 窗口的 panel-bg / shadow 是**拉伸铺满**的兄弟节点，画在后面会把本列盖住；
            //   · 卡槽自带的「本地/星际供应」下拉弹层是卡槽的子节点，若本列排在卡槽之后，
            //     弹层就会被本列压住（它锚在卡槽右外侧，正好落在本列范围内）。
            // 所以插到「第一个卡槽」的位置：背景在它之前（在下面），卡槽与弹层在它之后（在上面）。
            UIStationStorage[] arr = Slots(sw);
            int idx = arr != null && arr.Length > 0 && arr[0] != null
                ? arr[0].transform.GetSiblingIndex()
                : root.GetSiblingIndex();
            root.SetSiblingIndex(idx);

            Plugin.Log.LogInfo("站体面板: 采矿列已挂到窗口内（" + C.MineColW.ToString("0") + "×" +
                               (C.ManualSlots * C.SlotPitch).ToString("0") + " @x=" +
                               ColX().ToString("0") + "，卡槽 " + C.ManualSlots + " 格 " +
                               (C.SlotPitch).ToString("0") + "px/" + C.SlotScale.ToString("0.00") + " 缩放）");
            return true;
        }

        private static float _nextWarn;

        /// <summary>
        /// 挂载失败的提示。原来只打第一次，结果「第一次失败、后来每次都失败」时日志里只有一行，
        /// 很难判断是不是持续失败。现在改成 5 s 一次：既不刷屏，也看得出还在失败。
        /// </summary>
        private static void Warn(string msg)
        {
            float now = Time.unscaledTime;
            if (now < _nextWarn)
                return;
            _nextWarn = now + 5f;
            Plugin.Log.LogWarning("站体面板: " + msg);
        }

        private static bool EnsureFont(UIStationWindow sw)
        {
            if (_font != null)
                return true;
            if (sw.titleText != null)
                _font = sw.titleText.font;
            if (_font == null && sw.namePlaceHolder != null)
                _font = sw.namePlaceHolder.font;
            if (_font == null && sw.storageUIPrefab != null && sw.storageUIPrefab.countValueText != null)
                _font = sw.storageUIPrefab.countValueText.font;
            return _font != null;
        }

        private void Build()
        {
            var bg = _root.gameObject.AddComponent<Image>();
            bg.sprite = White();
            bg.type = Image.Type.Sliced;
            bg.color = BgMine;

            var outline = _root.gameObject.AddComponent<Outline>();
            outline.effectColor = Edge;
            outline.effectDistance = new Vector2(1f, -1f);
            outline.useGraphicAlpha = false;

            float w = C.MineColW;
            float iw = w - Pad * 2f;
            float colH = C.ManualSlots * C.SlotPitch;      // 540，和左侧卡槽同高

            // 左侧分隔线：2 px 淡青竖线（比整块色块更接近原版窗口的视觉语言）。
            RectTransform edge = Node(_root, "edge", 0f, 4f, 2f, colH - 8f);
            var ei = edge.gameObject.AddComponent<Image>();
            ei.sprite = White();
            ei.color = Edge;
            ei.raycastTarget = false;

            // ---- 标题：24 px 粗体 + 44 px 短下划线 ----
            Text head = Label(_root, "head", Pad, 2f, iw, 32f, 24, TitleCol, TextAnchor.MiddleLeft);
            head.text = "当前采矿";
            head.fontStyle = FontStyle.Bold;
            RectTransform hl = Node(_root, "head-line", Pad, 37f, 58f, 2f);
            var hli = hl.gameObject.AddComponent<Image>();
            hli.sprite = White();
            hli.color = Accent;
            hli.raycastTarget = false;

            // 【0.9.30】标题行右侧：核电读数（第 10 格燃料棒 → StationNuclear.PowerMw MW）。
            // 【0.9.31】字号 13 → 14，右边缘和下面所有读数对齐（都是 iw 右边）。
            _nuke = Label(_root, "nuke", Pad + 112f, 2f, iw - 112f, 32f, 14, TextFaint,
                          TextAnchor.MiddleRight);

            // ---- 键值表 1：供电 / 功率 / 钻孔 / 吸收 / 电池 ----
            // 标签列固定 46 px（两个汉字 16 px = 32 px，留 14 px 呼吸），
            // 读数一律从 ValX 起排 —— 五行的读数左边缘在一条竖线上，这就是「表格」。
            KeyLabel("供电", 44f, 26f);
            _state = Label(_root, "state", ValX, 44f, iw - KeyW, 26f, 20, StOff, TextAnchor.MiddleLeft);
            _state.fontStyle = FontStyle.Bold;

            KeyLabel("功率", 70f, 24f);
            _power = Label(_root, "power", ValX, 70f, iw - KeyW, 24f, 16, TextValue,
                           TextAnchor.MiddleLeft);

            KeyLabel("钻孔", 94f, 24f);
            _drill = Label(_root, "drill", ValX, 94f, iw - KeyW, 24f, 17, TextDim,
                           TextAnchor.MiddleLeft);

            // 【0.9.52】塔顶大气吸收：创世之书给行星配了气体，面板要能看出「吸没吸、吸多少」。
            KeyLabel("吸收", 118f, 24f);
            _gas = Label(_root, "gas", ValX, 118f, iw - KeyW, 24f, 17, TextDim,
                         TextAnchor.MiddleLeft);

            KeyLabel("电池", 142f, 24f);
            _batt = Label(_root, "batt", ValX, 142f, iw - KeyW, 24f, 17, TextDim,
                          TextAnchor.MiddleLeft);

            // 站内电池细条（和原版能量条同一个池子：StationComponent.energy）。
            RectTransform bb = Node(_root, "batt-bg", Pad, 166f, iw, 4f);
            var bbi = bb.gameObject.AddComponent<Image>();
            bbi.sprite = White();
            bbi.color = BattBg;
            bbi.raycastTarget = false;
            RectTransform bf = Node(bb, "batt-fill", 0f, 0f, iw, 4f);
            var bfi = bf.gameObject.AddComponent<Image>();
            bfi.sprite = White();
            bfi.color = TextValue;
            bfi.raycastTarget = false;
            _battFill = bf;
            _battImg = bfi;

            Rule(173f, iw);

            // ---- 键值表 2：科技 / 武器 ----
            // 每行拆成「左值 + 右值」两格各自对齐：0.9.14 之前把一整串拼在一行，
            // 340 px 装不下只能压到 13 px（玩家反馈的字小），拆开后两格互不挤压。
            KeyLabel("科技", 176f, 22f);
            // 【0.9.37】右格多了「地热×1.9」（地热转换功率也跟矿物利用等级走）。
            // 分割 0.30/0.70（列加宽到 440 之后）：左格 124.8 px 刚好装下
            // 「矿物利用 已解锁」（实测 124），右格 245.2 px 装下
            // 「速度×1.60 耗矿×0.69 地热×1.9」（实测 226），留 19 px 余量。
            _techLv = Label(_root, "tech-lv", ValX, 176f, iw * 0.30f, 22f, 17, TechLv,
                            TextAnchor.MiddleLeft);
            _techMul = Label(_root, "tech-mul", ValX + iw * 0.30f, 176f, iw - KeyW - iw * 0.30f,
                             22f, 16, TextDim, TextAnchor.MiddleRight);

            KeyLabel("武器", 199f, 22f);
            // 0.9.37 列加宽后这一行终于不挤了：左格 124.8 px 装「能量+30%」（与原来
            // 「电磁+30%」同为 2 汉字 + 百分比，121 px），
            // 右格 245.2 px 装「激光208 · 电浆1170 · 弹10MJ」（211）。
            _weapon = Label(_root, "weapon", ValX, 199f, iw * 0.30f, 22f, 17, TechLv,
                            TextAnchor.MiddleLeft);
            _weaponR = Label(_root, "weapon-r", ValX + iw * 0.30f, 199f,
                             iw - KeyW - iw * 0.30f, 22f, 16, TextDim, TextAnchor.MiddleRight);

            Rule(223f, iw);

            // ---- 概况行：左边「几种 / 多少储量」，右边「自动格占用 / 每格容量」 ----
            _sumL = Label(_root, "sum-l", Pad, 225f, iw * 0.56f, 20f, 15, TextFaint,
                          TextAnchor.MiddleLeft);
            _sumR = Label(_root, "sum-r", Pad + iw * 0.56f, 225f, iw * 0.44f, 20f, 15, TextFaint,
                          TextAnchor.MiddleRight);

            // ---- 资源表头：深色条，四列标题各自和数字列同一条右边缘 ----
            RectTransform th = Node(_root, "thead", Pad, 246f, iw, 24f);
            var thi = th.gameObject.AddComponent<Image>();
            thi.sprite = White();
            thi.color = HeaderBg;
            thi.raycastTarget = false;
            // 【0.9.81】「资源」这一格改成动态文本：资源多于 9 行时写「资源 1-9/13」，
            // 玩家一眼知道还能往下滚。字号 15 是为了「资源 10-13/13」（约 102 px）
            // 也能装进 112 px 的列宽，不挤到「储量」。
            _hName = Label(th, "h-name", CNameX, 0f, CNameW, 24f, 15, TextFaint, TextAnchor.MiddleLeft);
            _hName.text = "资源";
            Label(th, "h-amt", CAmtX, 0f, CAmtW, 24f, 16, TextFaint, TextAnchor.MiddleRight).text = "储量";
            Label(th, "h-area", CAreaX, 0f, CAreaW, 24f, 16, TextFaint, TextAnchor.MiddleRight).text = "处";
            Label(th, "h-stock", CStockX, 0f, CStockW, 24f, 16, TextFaint, TextAnchor.MiddleRight).text = "库存";

            _rows = new OreRow[MaxRows];
            for (int i = 0; i < MaxRows; i++)
                _rows[i] = BuildRow(i, Pad, ListTop + i * RowPitch, iw);

            // 资源表热区：覆盖表头（246，高 24）和 9 行（271 ~ 509.5），**不含**下面的
            // 「地爆天星」按钮 —— 热区要是有 Graphic 就会挡住按钮点击，所以这里只建一个空
            // RectTransform，用 RectTransformUtility 做点判定，不参与渲染/射线。
            // 把表头也算进去：玩家看到「资源 1-9/13」时鼠标往往停在表头上。
            _oreZone = Node(_root, "ore-zone", Pad, 246f, iw, 24f + MaxRows * RowPitch);
            _oreCamReady = false;

            // 【0.9.82】关键：挂上原版的 <see cref="UIScrollZone"/>，否则滚轮翻页的同时
            // 镜头也在缩放。原理在 `VFInput.OnUpdate`：
            // <code>
            // VFInput.inScrollView = UIScrollZone.inScroll;      // 鼠标是否在某个 scroll zone 里
            // VFInput.mouseWheel  = !VFInput.inScrollView ? VFInput.mouseWheel : 0f;
            // </code>
            // 相机读的是 <c>VFInput.mouseWheel</c>，被清零就不会缩放；而
            // <c>VFInput.inScrollMouseWheel</c> 保留原始值。原版 UIComboBox 的下拉列表
            // 用的就是这一套（它是 prefab 里挂的，所以源码里搜不到 AddComponent）。
            // 我们自己读的是 <c>Input.GetAxis</c>，不受清零影响，翻页照常。
            _oreZone.gameObject.AddComponent<UIScrollZone>();

            // ---- 0.9.59 地爆天星按钮 ----
            // 位置：资源表第 10 行（MaxRows 已改成 9，所以 271 + 9×26.5 = 509.5），
            // 24 px 高 → 底边 533.5，仍在 540 的列高内。
            // 用 Image + Button（不用原版 UIButton）：后者的 prefab 在站体窗口里拿不到，
            // 而且它自带一套边框/音效，和本面板的配色对不上。
            RectTransform pbr = Node(_root, "purge", Pad, ListTop + MaxRows * RowPitch, iw, 24f);
            _purgeImg = pbr.gameObject.AddComponent<Image>();
            _purgeImg.sprite = White();
            _purgeImg.type = Image.Type.Sliced;
            _purgeImg.color = PurgeOff;
            _purgeBtn = pbr.gameObject.AddComponent<Button>();
            _purgeBtn.targetGraphic = _purgeImg;
            _purgeBtn.transition = Selectable.Transition.None;
            _purgeBtn.onClick.AddListener(OnPurgeClicked);
            _purgeTxt = Label(pbr, "t", 0f, 0f, iw, 24f, 15, TextMain, TextAnchor.MiddleCenter);
            _purgeTxt.raycastTarget = false;
            _purgeTxt.text = "地爆天星 " + StationPurge.Energy(C.PurgeEnergyCost);

            _hint = Label(_root, "hint", Pad, ListTop, iw, 110f, 16, TextFaint, TextAnchor.UpperLeft);
            _hint.horizontalOverflow = HorizontalWrapMode.Wrap;
            _hint.lineSpacing = 1.35f;
            _hint.text = "";
        }

        /// <summary>键值表的标签列（供电 / 功率 / 钻孔 / 电池 / 科技 / 武器）。</summary>
        private void KeyLabel(string s, float y, float h)
        {
            Label(_root, "k-" + s, Pad, y, KeyW - 4f, h, 16, TextKey, TextAnchor.MiddleLeft).text = s;
        }

        /// <summary>一条 1 px 横向分隔线。</summary>
        private void Rule(float y, float iw)
        {
            RectTransform r = Node(_root, "rule" + y.ToString("0"), Pad, y, iw, 1f);
            var ri = r.gameObject.AddComponent<Image>();
            ri.sprite = White();
            ri.color = Line;
            ri.raycastTarget = false;
        }

        private OreRow BuildRow(int i, float x, float y, float w)
        {
            RectTransform rt = Node(_root, "ore" + i, x, y, w, RowPitch);
            var row = new OreRow { Root = rt };

            // 斑马纹：偶数行铺一层淡膜。表格「不串行」靠的就是这条 ——
            // 比画 10 条横线便宜，也不会和窗口本身的渐变底打架。
            if ((i & 1) == 0)
            {
                var rb = rt.gameObject.AddComponent<Image>();
                rb.sprite = White();
                rb.color = RowEven;
                rb.raycastTarget = false;
            }

            // 【0.9.61】资源图标改用物品自己的 iconSprite（Image）。
            //
            // 0.9.26~0.9.60 走的是「GameMain.iconSet 图集 + RawImage.uvRect」：
            // 按 itemIconIndex[itemId] 算 25×25 格里的 UV 再画。这在新版游戏里会
            // 画成**纯白方块** —— 图集是 `Graphics.CopyTexture` 从
            // `iconSprite.texture` 拷 80×80 拼出来的，一旦 sprite 被打进 SpriteAtlas
            // （新版把 Icons/ 全 pack 了），`sprite.texture` 就是整张图集页，
            // 拷到的永远是页角那一块（空白）→ 每格都是白。
            //
            // 原版自己的小图标（总控面板 UIControlPanelStorageItem、物品拾取器）
            // 都是 `Image.sprite = itemProto.iconSprite` —— 由 Unity 按 sprite 的
            // textureRect 取样，packed/不 packed 都对。这里照做。
            RectTransform ib = Node(rt, "ic-bg", 0f, (RowPitch - 26f) * 0.5f, 26f, 26f);
            var ibi = ib.gameObject.AddComponent<Image>();
            ibi.sprite = White();
            ibi.color = IconBg;
            ibi.raycastTarget = false;

            RectTransform ic = Node(ib, "ic", 1f, 1f, 24f, 24f);
            row.Icon = ic.gameObject.AddComponent<Image>();
            row.Icon.preserveAspect = true;
            row.Icon.raycastTarget = false;
            row.Icon.enabled = false;

            // 四列：名称 18 px（最亮）、储量 17、处 16、库存 17。
            // 三列数字全部 MiddleRight + 同一条右边缘，数量级变化时小数点不会游移。
            row.Name = Label(rt, "nm", CNameX, 0f, CNameW, RowPitch, 18, TextMain,
                             TextAnchor.MiddleLeft);
            row.Amount = Label(rt, "amt", CAmtX, 0f, CAmtW, RowPitch, 17, TextValue,
                               TextAnchor.MiddleRight);
            row.Areas = Label(rt, "area", CAreaX, 0f, CAreaW, RowPitch, 16, TextFaint,
                              TextAnchor.MiddleRight);
            row.Stock = Label(rt, "st", CStockX, 0f, CStockW, RowPitch, 17, TextValue,
                              TextAnchor.MiddleRight);

            rt.gameObject.SetActive(false);
            return row;
        }

        // ==================== 数据绑定与刷新 ====================

        private void Bind(UIStationWindow sw, StationComponent sc)
        {
            _sw = sw;
            _stationId = sc.id;
            if (!gameObject.activeSelf)
                gameObject.SetActive(true);
        }

        /// <summary>
        /// 资源图标：直接画物品自己的 <c>iconSprite</c>（<see cref="Image"/>）。
        ///
        /// <para>
        /// 【0.9.61】0.9.26~0.9.60 走的是 iconSet 图集 + <c>RawImage.uvRect</c>，
        /// 新版游戏里会画成**纯白方块**：图集是用 <c>Graphics.CopyTexture</c> 从
        /// <c>iconSprite.texture</c> 拷 80×80 拼的，而新版把 Icons/ 打进 SpriteAtlas 之后
        /// <c>sprite.texture</c> 是整张图集页 —— 拷进格子的永远是页角（空白），
        /// 于是每一格都是白的。原版自己的小图标（总控面板 / 物品拾取器）都是
        /// <c>Image.sprite = itemProto.iconSprite</c>，交给 Unity 按 sprite 的
        /// <c>textureRect</c> 取样，packed 与否都对，这里照做。
        /// </para>
        /// <para>
        /// 每次都比对 sprite 引用：原版重载存档 / 切场景会重建图标资源，
        /// 旧的 sprite 被销毁后 <c>!=</c> 会成立（Unity 的假 null），自动重设一次，
        /// 不会像只比 itemId 那样把「已失效的图」一直挂在面板上。
        /// </para>
        /// </summary>
        private void SetOreIcon(OreRow row, ItemProto proto, int itemId)
        {
            Sprite sp = proto != null ? proto.iconSprite : null;
            if (sp == null)
            {
                // 没有图标（自定义 proto 常见）：宁可不画，也不要留白框。
                if (row.Icon.enabled)
                    row.Icon.enabled = false;
                row.IconItem = 0;
                return;
            }

            if (row.IconItem == itemId && row.Icon.enabled && row.Icon.sprite == sp)
                return;

            row.IconItem = itemId;
            row.Icon.sprite = sp;
            row.Icon.enabled = true;

            if (!_iconLogged)
            {
                _iconLogged = true;
                Texture tex = sp.texture;
                Plugin.Log.LogInfo("资源图标: 改用物品 iconSprite（Image + textureRect） 示例 " +
                                   (proto != null ? proto.name : ("#" + itemId)) +
                                   " sprite=" + sp.name +
                                   " rect=" + sp.textureRect.width + "x" + sp.textureRect.height +
                                   " tex=" + (tex != null ? tex.name + " " + tex.width + "²" : "空") +
                                   " packed=" + (sp.packed ? "是" : "否"));
            }
        }

        private static void Show(bool on)
        {
            if (_inst == null)
                return;
            if (_inst.gameObject.activeSelf != on)
                _inst.gameObject.SetActive(on);
        }

        private void Step(UIStationWindow sw)
        {
            if (sw == null || sw.transport == null || sw.transport.stationPool == null)
            {
                PowerRowRestore();
                Show(false);
                return;
            }
            int id = sw.stationId;
            if (id <= 0 || id >= sw.transport.stationPool.Length)
            {
                PowerRowRestore();
                Show(false);
                return;
            }
            StationComponent sc = sw.transport.stationPool[id];
            if (sc == null || sc.id != id || !IsOurs(sw.factory, sc))
            {
                // 【0.9.55】原版站（或别的 mod 的站）必须把电力行**还给原版**：
                // 这一行是我们用覆盖 Text 改写的，原版两格被停用（`_hostHidden`）。
                // 之前这里只 Show(false) 隐藏自己的面板，电力行的覆盖层还留在原处、
                // 显示上一座本站的「电网 33MW / 地热 43.5MW」—— 玩家打开的明明是
                // 原版星际物流运输站，看到的却是本站的读数（实机截图反馈）。
                PowerRowRestore();
                Show(false);
                return;
            }
            if (!gameObject.activeSelf)
                gameObject.SetActive(true);

            // 原版电力行改造必须**每帧**做：`UIStationWindow._OnUpdate` 每帧都会把
            // powerText / stateText 重写成「断电 / 无法充电」，节流写就会看到 4 Hz 闪烁。
            PowerRow(sc);

            // 【0.9.81】滚轮翻页要**每帧**读（滚轮事件没有回调，只在 GetAxis 里出现一两帧），
            // 不能挂在下面 0.25 s 的节流里。
            HandleOreScroll();

            // 按钮回调在两次 Refresh 之间触发，所以「当前站」要留一份引用。
            _sc = sc;
            _fac = sw.factory;

            if (_stationId != id)
            {
                _stationId = id;
                _oreTop = 0;                    // 换站：资源表回到第一页
                Refresh(true);
                return;
            }
            if (Time.unscaledTime < _next)
                return;
            _next = Time.unscaledTime + 0.25f;
            Refresh(false);
        }

        /// <summary>
        /// 【0.9.81】资源表滚轮翻页。
        ///
        /// <para>
        /// 只画 9 行是列高 540 px 的硬限制（第 10 行位置给了「地爆天星」按钮），
        /// 所以资源多于 9 种时用滚轮翻页，而不是把明细直接丢掉。
        /// </para>
        ///
        /// <para>
        /// 三个实现细节：
        /// <list type="bullet">
        /// <item>用 <c>Input.GetAxis("Mouse Wheel")</c>（DSP 自己的轴名，见原版
        /// <c>CombineKey</c>），不用 <c>IScrollHandler</c> —— 游戏没装
        /// <c>GraphicRaycaster</c>，EventSystem 根本不派发滚轮事件。</item>
        /// <item>节流 0.09 s：GetAxis 是平滑量，按住滚轮时会连续几十帧返回同一个值，
        /// 不节流一次能翻十几页。</item>
        /// <item>只在鼠标落在资源表矩形内时响应。窗口别的区域（卡槽列表、
        /// 「地爆天星」按钮）本来就没有滚动行为，但让它们翻这张表会很怪。</item>
        /// </list>
        /// </para>
        /// </summary>
        private void HandleOreScroll()
        {
            if (_oreZone == null || _oreTotal <= MaxRows)
                return;

            float wheel;
            try
            {
                wheel = Input.GetAxis("Mouse Wheel");
            }
            catch
            {
                return;                          // 轴不存在（改了 InputManager）：静默停用
            }
            if (Mathf.Abs(wheel) < 0.05f)
                return;
            if (!InOreZone())
                return;
            EnsureScrollZone();                  // 让原版相机知道这块区域要吃掉滚轮
            if (Time.unscaledTime < _scrollNext)
                return;
            _scrollNext = Time.unscaledTime + 0.09f;

            // 向上滚（正）= 看更靠前的资源，和所有列表的直觉一致。
            // 按住 Shift 一次翻一页（资源多的星球最多 40 种，一行一行滚太慢）。
            int step = wheel > 0f ? -1 : 1;
            if (ShiftDown())
                step *= MaxRows;
            int top = Mathf.Clamp(_oreTop + step, 0, Mathf.Max(0, _oreTotal - MaxRows));
            if (top == _oreTop)
                return;
            _oreTop = top;
            if (!_oreScrollLogged)
            {
                _oreScrollLogged = true;
                Plugin.Log.LogInfo("资源表滚轮: 已启用（共 " + _oreTotal + " 行，每页 " + MaxRows +
                                   " 行，当前第 " + (_oreTop + 1) + " 行起）" +
                                   (ShiftDown() ? "　按住 Shift 可整页翻" : ""));
            }
            Refresh(false);                      // 绕开 0.25 s 节流：滚动要跟手
        }

        /// <summary>是否按住 Shift（整页翻）。</summary>
        private static bool ShiftDown()
        {
            try
            {
                return Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>鼠标是否落在资源表（表头 + 9 行）的矩形内。</summary>
        private bool InOreZone()
        {
            try
            {
                if (!_oreCamReady)
                {
                    Canvas c = _root != null ? _root.GetComponentInParent<Canvas>() : null;
                    if (c == null)
                        return false;            // 还没挂到 canvas 下：不缓存，下一帧再解析
                    _oreCamReady = true;
                    // Overlay 模式必须传 null，Camera 模式必须传 worldCamera，
                    // 传错的话 RectangleContainsScreenPoint 恒返回 false。
                    // 用 rootCanvas：嵌套 canvas 自己的 worldCamera 常常是 null，
                    // 真正带相机的是根 canvas（DSP 是 ScreenSpaceCamera 模式）。
                    Canvas root = c.rootCanvas != null ? c.rootCanvas : c;
                    if (root.renderMode != RenderMode.ScreenSpaceOverlay)
                        _oreCam = root.worldCamera != null ? root.worldCamera : c.worldCamera;
                }
                return RectTransformUtility.RectangleContainsScreenPoint(
                    _oreZone, Input.mousePosition, _oreCam);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 按「资源表是否需要翻页」开关 scroll zone。
        ///
        /// <para>
        /// 不需要翻页时（资源 ≤ 9 种）必须把它关掉：<see cref="UIScrollZone"/> 会把
        /// <c>VFInput.mouseWheel</c> 清零，那样鼠标停在资源表上滚轮既翻不了页、
        /// 镜头也不缩放 —— 比原来的「滚了就缩放」更像 bug。
        /// </para>
        /// </summary>
        private void SyncScrollZone(bool on)
        {
            if (_oreZone == null || _zoneOn == on)
                return;
            _zoneOn = on;
            _zoneTries = 0;
            _zoneNext = 0f;
            UIScrollZone z = _oreZone.GetComponent<UIScrollZone>();
            if (z == null)
                return;
            try { z.enabled = on; }
            catch { }
        }

        /// <summary>
        /// 【0.9.82】<see cref="UIScrollZone"/> 的登记自愈。
        ///
        /// <para>
        /// 它只在 <c>OnEnable</c> 里登记一次，而那次要求
        /// <c>GetComponentInParent&lt;Canvas&gt;().worldCamera != null</c>。面板是在
        /// <c>UIStationWindow</c> 开窗那一帧建的，万一那时 canvas 链还没接好，
        /// 组件就永久处于「没登记」状态 —— 表现正是玩家报的「滚轮翻页时镜头也在缩放」。
        /// </para>
        ///
        /// <para>
        /// 反查方式：鼠标明明落在这块矩形里（<see cref="InOreZone"/> 为 true），
        /// 原版却说 <c>UIScrollZone.inScroll == false</c>，那就是没登记。
        /// 重新 <c>enabled = false/true</c> 触发一次 OnEnable 即可。
        /// 最多试 4 次（每秒一次），避免两者判定口径不同时每帧抖动。
        /// </para>
        /// </summary>
        private void EnsureScrollZone()
        {
            if (_oreZone == null || !_zoneOn)
                return;
            UIScrollZone z = _oreZone.GetComponent<UIScrollZone>();
            if (z == null)
            {
                try { z = _oreZone.gameObject.AddComponent<UIScrollZone>(); }
                catch { }
            }
            if (UIScrollZone.inScroll)
                return;                          // 已生效
            if (_zoneTries >= 4 || Time.unscaledTime < _zoneNext)
                return;
            _zoneNext = Time.unscaledTime + 1f;
            _zoneTries++;

            // 第一步：重新启用一次，让 OnEnable 重跑（那时 canvas 多半已经接好了）。
            if (z != null)
            {
                try
                {
                    z.enabled = false;
                    z.enabled = true;
                }
                catch { }
            }
            if (UIScrollZone.inScroll)
            {
                Plugin.Log.LogInfo("资源表滚轮: scroll zone 已登记（第 " + _zoneTries +
                                   " 次重试成功），镜头不会再跟着滚轮缩放");
                return;
            }

            // 第二步：OnEnable 里 `componentInParent.worldCamera == null` 会直接 return，
            // 那种情况重试多少次都没用。直接往它的静态表里补一条（用它自己判定用的同一个相机）。
            if (RegisterScrollZoneByReflect(_oreZone, _oreCam) && UIScrollZone.inScroll)
                Plugin.Log.LogInfo("资源表滚轮: 用反射补登记 scroll zone（原版 OnEnable 没拿到相机）");
        }

        /// <summary>
        /// 直接往 <see cref="UIScrollZone"/> 的私有静态登记表 <c>allScrollTrans</c> 里补一条。
        ///
        /// <para>
        /// 为什么要绕这一下：它的 <c>OnEnable</c> 是
        /// <code>
        /// this.cam = GetComponentInParent&lt;Canvas&gt;().worldCamera;
        /// if (trans == null || cam == null) return;      // ← 这里直接放弃，且再也不重试
        /// </code>
        /// 面板是在开窗那一帧建的，如果当时父链上的 canvas 还没把 worldCamera 设好，
        /// 这个组件就永久失效 —— 表现就是「翻页正常，但镜头也跟着缩放」。
        /// </para>
        /// </summary>
        private static bool RegisterScrollZoneByReflect(RectTransform rt, Camera cam)
        {
            try
            {
                Type t = typeof(UIScrollZone);
                Type zoneT = t.GetNestedType("Zone", BindingFlags.Public | BindingFlags.NonPublic);
                if (zoneT == null)
                    return false;
                FieldInfo fTrans = zoneT.GetField("trans");
                FieldInfo fCam = zoneT.GetField("cam");
                if (fTrans == null || fCam == null)
                    return false;

                FieldInfo fList = t.GetField("allScrollTrans",
                                             BindingFlags.Static | BindingFlags.NonPublic);
                if (fList == null)
                    return false;
                System.Collections.IList list = fList.GetValue(null) as System.Collections.IList;
                if (list == null)
                {
                    Type listT = typeof(List<>).MakeGenericType(zoneT);
                    list = (System.Collections.IList)Activator.CreateInstance(listT);
                    fList.SetValue(null, list);
                }

                for (int i = 0; i < list.Count; i++)
                    if (fTrans.GetValue(list[i]) as RectTransform == rt)
                        return true;             // 已经在表里

                object zone = Activator.CreateInstance(zoneT);   // struct 装箱
                fTrans.SetValue(zone, rt);
                fCam.SetValue(zone, cam);
                list.Add(zone);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 【0.9.55】把原版电力行还原：重新启用原版两格、隐藏我们的覆盖层。
        ///
        /// 覆盖层（<c>_geoMw / _geoMul</c>）是挂在**共享**的 <see cref="UIStationWindow"/> 上的，
        /// 建好之后一直存在。所以每换一座站都要明确「此刻该谁显示」：
        /// 本站 → 原版两格停用、覆盖层显示；原版站 → 反过来。
        /// 少了这一步，原版站会顶着上一座本站的读数（0.9.54 的实机截图就是这个）。
        /// </summary>
        private void PowerRowRestore()
        {
            if (_geoMw != null && _geoMw.gameObject.activeSelf)
                _geoMw.gameObject.SetActive(false);
            if (_geoMul != null && _geoMul.gameObject.activeSelf)
                _geoMul.gameObject.SetActive(false);
            if (!_hostHidden)
                return;
            _hostHidden = false;
            if (_sw == null)
                return;
            // 原版 `_OnUpdate` 每帧都会把这两格重新写一遍，启用后立刻就是原版读数。
            if (_sw.powerText != null)
                _sw.powerText.enabled = true;
            if (_sw.stateText != null)
                _sw.stateText.enabled = true;
        }

        /// <summary>
        /// 原版电力行（闪电图标 + 能量条 + 右侧两行字）就地改写成本站的供电读数。
        ///
        /// 为什么改这一行而不是另加一条：本站是**地热自持**的，没接电缆时原版这段代码
        /// 只会走进 else 分支写死「断电 / 无法充电」，玩家明明在采矿、能量条却标着
        /// 「无法充电」（0.9.7 用户反馈）。这一行的位置、宽度原版已经排好，就地改字
        /// 既不用赌版面，也不会压到别的东西。
        ///
        /// 0.9.25 起这两格的口径（玩家反馈「接上电网看不到当前用了多少电网功率」）：
        ///   接电网  → 第一格「电网 42MW」（= requiredEnergy×60×consumerRatio，原版口径），
        ///             第二格「地热 6.0MW」
        ///   地热自持 → 第一格「地热 6.00MW」，第二格「地热×3.00」
        ///   断电    → 「断电」/「地热×0.62 不足」
        /// </summary>
        private void PowerRow(StationComponent sc)
        {
            if (_sw == null || sc == null || !C.EnableDrill)
                return;
            Text pt = _sw.powerText;
            Text st = _sw.stateText;
            if (pt == null || st == null)
                return;
            if (_font == null)
                EnsureFont(_sw);           // 覆盖 Text 要用和右列同一套字体

            int pid = _sw.factory != null && _sw.factory.planet != null ? _sw.factory.planet.id : -1;
            float geo = StationDrill.StrengthOf(sc.entityId, pid);
            // 【0.9.30】以前这里在「地热强度为 0」时直接返回，保持原版「断电 / 无法充电」；
            // 现在第 10 格有氘棒时核电就是唯一电源，必须继续往下写，否则面板会谎报断电。
            if (geo <= 0.001f && !StationNuclear.HasFuel(sc))
            {
                PowerRowRestore();            // 还没采样到地热：这一行交回原版
                return;
            }

            if (!_powerStyled)
            {
                _powerStyled = true;

                RectTransform pr = pt.rectTransform;
                RectTransform sr = st.rectTransform;
                string grp = _sw.powerGroupRect != null
                    ? _sw.powerGroupRect.sizeDelta.x.ToString("0") + "×" + _sw.powerGroupRect.sizeDelta.y.ToString("0")
                    : "?";
                Plugin.Log.LogInfo("站体面板: 电力行 — 组 " + grp +
                                   " powerText " + pr.sizeDelta.x.ToString("0") + "×" + pr.sizeDelta.y.ToString("0") +
                                   " stateText " + sr.sizeDelta.x.ToString("0") + "×" + sr.sizeDelta.y.ToString("0"));
                Plugin.Log.LogInfo("站体面板: 电力行宿主 " + pt.GetType().FullName + " 字体 " +
                                   FontName(pt) + " / " + MatName(pt) + " ；" +
                                   st.GetType().FullName + " 字体 " + FontName(st) + " / " + MatName(st));

                // ---- 0.9.12：放弃改造原版 Text，改成「盖一层自己的」----
                // 0.9.10 关 Outline、0.9.11 连字体和材质一起换，实机都照旧发光：
                // 那两格的字形是**同色多遍绘制**出来的（伪粗体/发光描边写在渲染路径里，
                // 不在组件上），只要用亮色写进去就是一团光斑，改属性根本管不到。
                // 所以换个思路：原版两格清空并停用组件（它们只用来占位布局），
                // 在上面盖两个我们自己的 Text —— 普通 UI Text、Normal、无任何
                // BaseMeshEffect，画出来是什么样就是什么样。
                _geoMw = Overlay(pt, "hub-geo-mw");
                _geoMul = Overlay(st, "hub-geo-mul");
                if (_geoMw != null && _geoMul != null)
                {
                    pt.text = "";
                    st.text = "";
                    pt.enabled = false;
                    st.enabled = false;
                    _hostHidden = true;
                    Plugin.Log.LogInfo("站体面板: 电力行改用自建 Text 覆盖（原版两格已停用）");
                }
                else
                {
                    Plugin.Log.LogWarning("站体面板: 电力行自建 Text 失败，退回改写原版两格");
                }
            }

            // 【0.9.55】每帧重申「本站 = 覆盖层显示、原版两格停用」。
            // 不能只在上面的 `_powerStyled` 里做一次：从原版站切回本站时，
            // PowerRowRestore() 已经把原版两格重新启用，这里必须再关掉，
            // 否则原版那行字会和我们的覆盖层叠在同一个位置。
            if (_geoMw != null && _geoMul != null)
            {
                if (!_geoMw.gameObject.activeSelf)
                    _geoMw.gameObject.SetActive(true);
                if (!_geoMul.gameObject.activeSelf)
                    _geoMul.gameObject.SetActive(true);
                if (!_hostHidden)
                {
                    pt.text = "";
                    st.text = "";
                    pt.enabled = false;
                    st.enabled = false;
                    _hostHidden = true;
                }
            }

            bool on = StationDrill.Powered(sc.entityId, pid);
            bool grid = StationDrill.GridOn(sc.entityId, pid);
            float mw = StationDrill.GeoPowerMw(sc.entityId, pid);
            float drawMw = StationDrill.GridDrawMw(_sw.factory, sc);

            // 【0.9.25】这两格现在回答两个不同的问题：
            //   第一格 = 「现在是谁在供、供了多少」 —— 接电网时是**电网实际取用**的功率
            //            （原版口径 requiredEnergy×60×consumerRatio），这才是玩家说的
            //            「当前使用电网功率」；没接电网时退回地热发电功率。
            //   第二格 = 另一路电源的读数（接电网时显示地热，地热自持时显示强度倍率）。
            // 第一格刻意取整数 MW：120 MW 上限下小数没有信息量，短一点也不会顶到
            // 左边那条「9.95GJ」能量读数上。
            string sMw, sMul;
            Color cMw, cMul;
            if (grid)
            {
                sMw = drawMw >= 0.05f ? "电网 " + drawMw.ToString("0") + "MW" : "电网 已充满";
                sMul = "地热 " + mw.ToString("0.0") + "MW";
                cMw = PowerGrid;
                cMul = PowerGeo;
            }
            else if (geo >= C.GeoSelfPowerMin)
            {
                sMw = "地热 " + mw.ToString("0.00") + "MW";
                sMul = "地热×" + geo.ToString("0.00");
                cMw = PowerValue;
                cMul = PowerGeo;
            }
            else if (on)
            {
                // 【0.9.30】没电网、地热也不够，但第 10 格有氘棒 → 核电在顶。
                sMw = "核电 " + StationNuclear.PowerMw.ToString("0.#") + "MW";
                sMul = StationNuclear.FuelName(sc) + " " + StationNuclear.FuelCount(sc);
                cMw = StNuke;
                cMul = TextDim;
            }
            else
            {
                sMw = "断电";
                sMul = geo > 0.001f ? "地热×" + geo.ToString("0.00") + " 不足" : "地热 —";
                cMw = StOff;
                cMul = StOff;
            }

            if (_hostHidden)
            {
                SetTxt(_geoMw, sMw);
                SetTxt(_geoMul, sMul);
                if (_geoMw != null) _geoMw.color = cMw;
                if (_geoMul != null) _geoMul.color = cMul;
                return;
            }

            pt.text = sMw;
            pt.color = cMw;
            st.text = sMul;
            st.color = cMul;
        }

        private void Refresh(bool force)
        {
            try
            {
                if (_sw == null || _rows == null)
                    return;
                int id = _sw.stationId;
                if (id <= 0 || _sw.transport == null || id >= _sw.transport.stationPool.Length)
                    return;
                StationComponent sc = _sw.transport.stationPool[id];
                if (sc == null || sc.id != id)
                    return;

                int key = sc.entityId;
                // 【0.9.28】面板自己拉一次科技等级。
                // 之前只在 StationMiner.Tick（要站通电且在钻孔）里刷新，于是站一断电、
                // 或玩家刚解锁科技还没钻孔时，面板就一直显示缓存的「未研究」——
                // 用户反馈的「科技已解锁，面板还写未研究」正是这个场景。
                // Refresh 内部 2 s 节流，成本可以忽略。
                MiningTech.Refresh(Time.unscaledTime);
                int pid = _sw.factory != null && _sw.factory.planet != null ? _sw.factory.planet.id : -1;
                bool on = StationDrill.Powered(key, pid);
                bool grid = StationDrill.GridOn(key, pid);
                float geo = StationDrill.StrengthOf(key, pid);
                float mw = StationDrill.GeoPowerMw(key, pid);
                // 【0.9.25】实际从电网取用的功率。玩家反馈的「接上电网却看不到当前用多少电」
                // 就是这一条 —— 状态行直接把它写进去，电力行也同步显示（见 PowerRow）。
                float drawMw = StationDrill.GridDrawMw(_sw.factory, sc);
                // 【0.9.30】第 10 格核电：有燃料棒就能顶起整座站（PowerMw 直充站内电池，随矿物利用提档）。
                int fuel = StationNuclear.FuelCount(sc);
                bool nukeFuel = StationNuclear.HasFuel(sc);
                float nukeMw = StationNuclear.OutputMw(sc);

                // ---- 1. 供电：现在是谁在供 ----
                if (!on)
                {
                    _state.text = nukeFuel ? "○ 未通电 · 地热不足" : "○ 未通电 · 缺电";
                    _state.color = StOff;
                }
                else if (grid)
                {
                    _state.text = "● 电网供电";
                    _state.color = StGrid;
                }
                else if (geo >= C.GeoSelfPowerMin)
                {
                    _state.text = "● 地热自供";
                    _state.color = StGeo;
                }
                else
                {
                    // 没电网、地热也不够，但第 10 格有氘棒 → 核电在顶（0.9.30）。
                    _state.text = "● 核电供电";
                    _state.color = StNuke;
                }

                // 标题行右侧：核电读数。三种状态分别写清楚，玩家不用猜「第 10 格有没有在工作」。
                // 【0.9.32】第 10 格放哪种棒就写哪种（氘棒 / 反物质棒 / 奇异棒）。
                string rodName = StationNuclear.FuelName(sc);
                if (nukeMw > 0.01f)
                    SetTxt(_nuke, "核电 " + nukeMw.ToString("0.#") + "MW · " + rodName + " " + fuel);
                else if (nukeFuel)
                    SetTxt(_nuke, "核电待机·电池满 · " + rodName + " " + fuel);
                else
                    SetTxt(_nuke, "核电无燃料 · 第" + (C.FuelSlot + 1) + "格");
                _nuke.color = nukeMw > 0.01f ? StNuke : (nukeFuel ? TextDim : TextFaint);

                // ---- 2. 功率：构成 + 塔顶合计 ----
                // 一行回答两个问题：这股电从哪来（电网 / 地热 / 核电各多少），
                // 以及塔顶电浆炮真正能拿到多少（0.9.29 的反馈点，不能因为表格化丢掉）。
                if (!on)
                {
                    _power.text = "—";
                    _power.color = TextFaint;
                }
                else
                {
                    // 【0.9.37】列宽到 440 后可写宽度 370 px，三项并存（电网120.0 +
                    // 地热11.40 + 核电100 = 塔顶231MW）实测 321 px，终于有余量了。
                    // 电网仍用 0.# —— 120.0 这种整数不写小数更短，「45.2」也不会掉精度。
                    string comp = "";
                    if (grid && drawMw >= 0.05f)
                        comp += "电网" + drawMw.ToString("0.#") + "+";
                    if (mw > 0.005f)
                        comp += "地热" + mw.ToString("0.##") + "+";
                    if (nukeMw > 0.01f)
                        comp += "核电" + nukeMw.ToString("0.#") + "+";
                    if (comp.Length > 0)
                        comp = comp.Substring(0, comp.Length - 1);
                    if (comp.Length == 0)
                    {
                        // 电网/地热都在，但原版把 requiredEnergy 切成了 idle（电池满 + 全部待机），
                        // 这时没有任何「正在输入」的功率可写，直接说清楚状态。
                        _power.text = "电池已满 · 全部待机";
                        _power.color = TextDim;
                    }
                    else
                    {
                        float towerMw = mw + (grid ? drawMw : 0f) + nukeMw;
                        _power.text = comp + "=塔顶" + towerMw.ToString("0") + "MW";
                        _power.color = TextValue;
                    }
                }

                // 「矿物利用」每级 +1 台矿机（0.9.49 起不再是原版 +10% 的速度倍率），
                // 消耗仍是原版的 0.94^Lv，见 MiningTech。
                // 0.9.14：这组数字从「钻孔」行的尾巴上挪下来单独成行（那行拼太长会顶出列宽）。
                float techSpd = StationMiner.MachineSpeedFactor();
                float techCost = MiningTech.CostMul;
                int techLv = MiningTech.Level;

                // ---- 3. 钻孔：台数 + 产出 + 耗电 ----
                // 【0.9.49】采矿改成按「台数」计：1 台 = 原版大型采矿机 300% × 12 条矿脉，
                // 每级矿物利用 +1 台，耗电 26.46 MW/台（从站内电池扣）。
                // 面板直接问 StationMiner，避免自己算一套跟实际产出不一致。
                // 供电不足时原版会把产出按比例压下去，这里用暖色标出来，玩家一眼知道该补电。
                bool idle = on && StationMiner.IsIdle(sc.entityId);
                bool limited = on && !idle && StationMiner.SupplyRatio(sc.entityId) < 0.98f;
                // 【0.9.56】每种吃满模式下「N 个 / 1s」是每种矿物各自的额度（总产出 = N × 种数），
                // 加「每种」前缀防止误读成总量；平分模式维持原样。
                _drill.text = on
                    ? (C.MinePerKindFull ? "每种" : "") + StationMiner.CycleCap(sc.entityId) +
                      " 个 / " + C.MinePeriod.ToString("0.#") +
                      "s · " + StationMiner.MachineCount() + "台 · " +
                      StationMiner.MiningPowerMw(sc.entityId).ToString("0") + "MW" +
                      (idle ? " · 待机" : limited ? " · 限流" : "")
                    : "暂停 · 需供电";
                _drill.color = !on ? TextFaint : (limited ? StOff : TextDim);

                // ---- 3b. 吸收：塔顶进气环（0.9.52）----
                // 创世之书给每颗行星都配了大气（普通行星也有），这里的速率就是
                // StationGas.Tick 真正在往卡槽里灌的数：gasSpeeds × CollectSpeed。
                // 0.9.53 起气体自动占**右列自动格**：右列还有空格 → 「分配中」，
                // 一格都拿不到（矿物占满）→ 「无空格」，等玩家腾格子，绝不挤占左列。
                PlanetData planet = _sw.factory != null ? _sw.factory.planet : null;
                int atmoKinds = StationGas.Kinds(planet);
                int gasConf = StationGas.ConfiguredKinds(sc, planet);
                if (!on)
                {
                    _gas.text = "—";
                    _gas.color = TextFaint;
                }
                else if (atmoKinds == 0)
                {
                    _gas.text = "无大气";
                    _gas.color = TextFaint;
                }
                else if (gasConf == 0)
                {
                    bool hasRoom = StationGas.FreeAutoSlots(sc) > 0;
                    _gas.text = atmoKinds + "种 · " + (hasRoom ? "分配中" : "无空格");
                    _gas.color = TextFaint;
                }
                else
                {
                    bool gasFull = StationGas.AnyFull(sc, planet);
                    _gas.text = atmoKinds + "种 · 吸" + gasConf + " · " +
                                StationGas.ConfiguredRate(sc, planet).ToString("0.#") + "/s" +
                                (gasFull ? " · 满" : "");
                    _gas.color = gasFull ? StOff : TextDim;
                }

                // 【0.9.28】区分「没解锁」和「已解锁但还没升级」：
                // 0.9.27 只要算出来 Lv0 就写「未研究」，于是科技页明明已经解锁的玩家
                // 也会看到「未研究」（用户反馈）。现在按 MiningTech.Unlocked 分开写。
                if (techLv > 0)
                    SetTxt(_techLv, "矿物利用 Lv" + techLv);
                else if (MiningTech.Unlocked)
                    SetTxt(_techLv, "矿物利用 已解锁");
                else
                    SetTxt(_techLv, "矿物利用 未解锁");
                _techLv.color = techLv > 0 ? TechLv : (MiningTech.Unlocked ? TextDim : TextFaint);
                // 两个倍率来自存档累计值（见 MiningTech）：速度 ×1.60 / 耗矿 ×0.690
                // 耗矿是连乘 0.94^Lv，所以要 3 位小数才看得出差别（Lv6 = 69.0%，不是 64%）。
                // 0.9.37：右格从「速度 / 耗矿」两条变三条（加了地热转换倍率）。
                // 耗矿改成 2 位小数（0.94^Lv 的第三位对玩家没有决策意义），
                // 地热只留 1 位 —— 这样三条一起放进 231 px 的右格还不顶边（实测 226）。
                SetTxt(_techMul, (techLv > 0 || MiningTech.Unlocked)
                    ? "速度×" + techSpd.ToString("0.00") +
                      " 耗矿×" + techCost.ToString("0.00") +
                      " 地热×" + MiningTech.GeoMul.ToString("0.0")
                    : "");
                _techMul.color = techLv > 0 ? TextDim : TextFaint;

                // ---- 6. 武器：左格加成、右格伤害与弹耗 ----
                // 0.9.30 用户把电浆弹能耗提到 10 MJ/发，这个数字现在是最需要被看见的
                // （够不够电、要补几根棒都靠它）。0.9.31 拆成两格各自对齐 —— 之前一整串
                // 「电磁+10%　激光176　电浆990　弹10MJ」挤在 340 px 里，只能压到 13 px。
                //
                // 0.9.38：左格从「电磁+x%」改成「能量+x%」—— 伤害改绑原版科技
                // 「升级 → 能量武器伤害」（每级 +10%，见 MiningTech.EnergyWeaponMul），
                // 不再是「矿物利用每级 +5%」那套自造效果。倍率为 1.00（没升级）时整行变暗，
                // 和中文化「未解锁」的读感保持一致。
                int wpct = MiningTech.WeaponPct;
                // 0.9.45：面板必须和实际开火算的是同一个数 —— 实际是
                // `基础 × 能量武器倍率 × Plugin.DamageMul`（见 StationTurrets 的 dmg 计算），
                // 少乘一层就会出现「面板写 640、实打 1280」的对不上。
                int dmgLaser = Mathf.RoundToInt(C.TurretDamage * MiningTech.EnergyWeaponMul * Plugin.DamageMul);
                int dmgPlasma = Mathf.RoundToInt(C.TurretDamageSpace * MiningTech.EnergyWeaponMul * Plugin.DamageMul);
                // 【0.9.55】左格写「能量 Lv3 +40%」——
                // 等级和百分比必须同时出现：玩家反馈的就是「Lv3 却是 +60%」，
                // 只写等级看不出加成对不对，只写百分比又对不上升级页的级数。
                // 两者现在同源（MiningTech：等级查表得百分比），所以永远一致。
                // 宽度：左格 0.30 × 行宽 ≈ 124.8 px，17 px 字号下「能量 Lv3 +40%」实测约 103 px；
                // 百分比到四位数（Lv50 起）会顶到 130 px，那时只写等级（升级页照样能对上）。
                int eLv = MiningTech.EnergyTechLevel;
                SetTxt(_weapon, wpct < 1000
                    ? "能量 Lv" + eLv + " +" + wpct + "%"
                    : "能量 Lv" + eLv);
                // 0.9.46：基座激光也开始吃站内电量（0.9.61 起 18 MJ/发），所以「每发耗电」
                // 不再只有电浆弹一个数 —— 改成「伤害/耗电」成对写，两条线各自的账一眼能对上：
                //   激光1040/18MJ · 电浆3600/20MJ
                // 宽度：右格 245 px，实测这一串约 210 px（13 px 字号），不顶边。
                SetTxt(_weaponR, "激光" + dmgLaser + "/" +
                                 (C.LaserShotEnergy / 1_000_000.0).ToString("0.#") + "MJ · 电浆" +
                                 dmgPlasma + "/" +
                                 (C.PlasmaShotEnergy / 1_000_000.0).ToString("0.#") + "MJ");
                _weapon.color = wpct > 0 ? TechLv : TextFaint;
                _weaponR.color = wpct > 0 ? TextDim : TextFaint;

                // 每格容量 = 2 万 + 3 万 × 矿物利用等级（封顶 50 万），
                // 和 StationDrill.SyncAutoCap 写进卡槽的 max 是同一个数（见 MiningTech.AutoSlotCap）。
                // 0.9.31：从表头挪到概况行右半（表头只留列名，四个字 15 px 才排得开）。
                int capExtra = GameMain.history != null ? GameMain.history.remoteStationExtraStorage : 0;

                // ---- 4. 电池（和原版能量条同一个池子：StationComponent.energy）----
                float batt = sc.energyMax > 0 ? Mathf.Clamp01((float)sc.energy / (float)sc.energyMax) : 0f;
                if (_battFill != null)
                {
                    Vector2 sd = _battFill.sizeDelta;
                    sd.x = (C.MineColW - Pad * 2f) * batt;
                    _battFill.sizeDelta = sd;
                }
                if (_battImg != null)
                    _battImg.color = batt <= 0.15f ? StOff : (on && !grid ? StGeo : TextValue);
                // 「+x MW」= 正在往池子里充的功率：电网供电时是电网实际给的（drawMw），
                // 地热自持时是地热发电，只有氘棒时是核电。0.9.31 前面补百分比，
                // 玩家不用自己拿 202.8 除 30.0 才知道还剩多少。
                float chargeMw = grid ? drawMw : mw + nukeMw;
                SetTxt(_batt, (batt * 100f).ToString("0") + "%　" + Energy(sc.energy) + " / " +
                             Energy(sc.energyMax) + (on ? "　+" + chargeMw.ToString("0.0") + "MW" : "　—"));

                // ---- 4b. 地爆天星按钮（0.9.59）----
                RefreshPurge(sc);

                StationDrill.VeinStats stats = StationDrill.PlanetVeinStats(_sw.factory);
                int kinds = stats != null ? stats.Items.Count : 0;
                int autoUsed = 0;
                if (sc.storage != null)
                    for (int i = C.AutoSlotStart; i < sc.storage.Length; i++)
                        if (sc.storage[i].itemId > 0)
                            autoUsed++;

                // ---- 7. 概况行：左「几种 / 总储量」、右「自动格占用 / 每格容量」----
                if (stats == null)
                    _sumL.text = "本星球数据不可用";
                else if (!stats.HasOre)
                    _sumL.text = "本星球无可采资源";
                else
                    _sumL.text = kinds + " 种 · 储量 " + StationDrill.Short(stats.Total) +
                                 (stats.OceanItem > 0 ? " ＋海洋" : "");
                // 【0.9.80】分母用**实际**右列格数：资源种类超过默认 10 种时右列会被加长，
                // 写死 C.MaxItemKinds - AutoSlotStart 会显示成「12/10」。
                int autoSlots = sc.storage != null
                    ? Mathf.Max(0, sc.storage.Length - C.AutoSlotStart)
                    : 0;
                _sumR.text = "自动" + autoUsed + "/" + autoSlots +
                             " · 每格" + StationDrill.Short(MiningTech.AutoSlotCap(capExtra));

                // 【0.9.54】右列清单要包含塔顶吸进来的气体。
                //
                // 这张表原来只列矿脉（PlanetVeinStats），气体不是矿脉 —— 于是 0.9.53
                // 气体自动占格之后，原版站体窗口（只画 10 个手动格）看不到，
                // 这里也看不到，玩家实测的结论就是「自动加格子了，但没有结果」。
                // 气体行排在矿后面：储量列写「大气」、处列写「—」，库存列照常显示站内数量。
                List<int> gases = StationGas.AutoGasItems(sc, planet);
                int oreCount = stats != null ? stats.Items.Count : 0;
                int total = oreCount + gases.Count;

                // 【0.9.81】改成「矿 → 气体」一张总表 + 首行下标 `_oreTop`，
                // 资源多于 9 种时由滚轮翻页（见 HandleOreScroll）。
                // 以前是「气体优先占满行数、矿被截断」，滚起来会很别扭：
                // 气体在最后几行，滚到底反而先看到气体。现在顺序固定为矿在前、气体在后。
                int maxTop = Mathf.Max(0, total - MaxRows);
                if (_oreTop > maxTop) _oreTop = maxTop;   // 资源变少 / 采空：别停在空页
                if (_oreTop < 0) _oreTop = 0;
                _oreTotal = total;
                SyncScrollZone(total > MaxRows);          // 只在真能翻页时才吃掉相机滚轮

                // 表头「资源」动态写成页码：13 种时是「资源 1-9/13」，滚到底「资源 5-13/13」。
                // 有溢出时颜色提到 Accent，玩家才看得出这张表还能滚。
                if (_hName != null)
                {
                    if (total > MaxRows)
                    {
                        _hName.text = "资源 " + (_oreTop + 1) + "-" +
                                      Mathf.Min(_oreTop + MaxRows, total) + "/" + total;
                        _hName.color = Accent;
                    }
                    else
                    {
                        _hName.text = "资源";
                        _hName.color = TextFaint;
                    }
                }

                int shown = Mathf.Min(total, MaxRows);
                bool any = total > 0;
                for (int i = 0; i < _rows.Length; i++)
                {
                    OreRow row = _rows[i];
                    int idx = _oreTop + i;
                    if (i >= shown || idx >= total)
                    {
                        if (row.Root.gameObject.activeSelf)
                            row.Root.gameObject.SetActive(false);
                        continue;
                    }
                    if (!row.Root.gameObject.activeSelf)
                        row.Root.gameObject.SetActive(true);

                    bool isGas = idx >= oreCount;
                    int itemId = isGas ? gases[idx - oreCount] : stats.Items[idx];
                    ItemProto proto = LDB.items.Select(itemId);
                    if (row.Icon != null)
                        SetOreIcon(row, proto, itemId);
                    SetTxt(row.Name, proto != null ? proto.name : ("#" + itemId));

                    // 四列表格：储量 / 处 / 库存各自一格，数字全部右对齐。
                    // 之前是「名字 + 第二行说明」的两行式，10 行里 20 行文字挤在 340 px，
                    // 只能 13 px；改成单行四列之后每格都能给到 16~17 px。
                    if (isGas)
                    {
                        // 气体没有「储量」和「矿脉处数」这两个概念，写死成「大气 / —」，
                        // 和矿行一眼能分开；真正的读数在库存列（吸收速度见上面的「吸收」行）。
                        SetTxt(row.Amount, "大气");
                        row.Amount.color = StGrid;
                        SetTxt(row.Areas, "—");
                        row.Areas.color = TextFaint;
                    }
                    else if (stats.IsInfinite(itemId))
                    {
                        SetTxt(row.Amount, "取之不尽");
                        row.Amount.color = TextDim;
                        SetTxt(row.Areas, "—");
                        row.Areas.color = TextFaint;
                    }
                    else
                    {
                        int areas = 0;
                        long amount = 0;
                        if (stats.Areas != null)
                            stats.Areas.TryGetValue(itemId, out areas);
                        if (stats.Amount != null)
                            stats.Amount.TryGetValue(itemId, out amount);
                        SetTxt(row.Amount, StationDrill.Short(amount));
                        row.Amount.color = TextValue;
                        SetTxt(row.Areas, areas > 0 ? areas.ToString() : "—");
                        row.Areas.color = areas > 0 ? TextDim : TextFaint;
                    }

                    long stock = StationDrill.StationStock(sc, itemId);
                    SetTxt(row.Stock, stock > 0 ? StationDrill.Short(stock) : "—");
                    row.Stock.color = stock > 0 ? TextValue : TextFaint;
                }

                bool showHint = !any;
                if (_hint.gameObject.activeSelf != showHint)
                    _hint.gameObject.SetActive(showHint);
                if (showHint)
                    _hint.text = on
                        ? "本星球没有可采资源，或已采空。\n卡槽可以手动配货，靠运输机转运。"
                        : "未通电。\n接入电网、或把站建在地热 ≥ " +
                          C.GeoSelfPowerMin.ToString("0.00") + " 的地方让它自己顶起来。";
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("站体面板: 刷新数值失败 — " + e.Message);
            }
        }

        // ==================== uGUI 小工具 ====================

        /// <summary>
        /// 在 host 这个 Text 上盖一个我们自己的 Text（同位置、同对齐），用来接管显示。
        /// host 只保留它的 RectTransform 当作版位参考，组件本身由调用方停用。
        /// </summary>
        private Text Overlay(Text host, string name)
        {
            if (host == null || _font == null)
                return null;

            try
            {
                Transform old = host.transform.Find(name);
                GameObject go;
                if (old != null)
                {
                    go = old.gameObject;
                }
                else
                {
                    go = new GameObject(name, typeof(RectTransform));
                    go.transform.SetParent(host.transform, false);
                }

                RectTransform rt = go.GetComponent<RectTransform>();
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.pivot = new Vector2(1f, 0.5f);
                // 原版两格只有 64 / 72 px 宽，写「地热×3.00」会顶边，
                // 这里向左借 14 px（右边不动，MiddleRight 对齐所以不会压到窗口外）。
                rt.offsetMin = new Vector2(-14f, -3f);
                rt.offsetMax = new Vector2(0f, 3f);
                rt.localScale = Vector3.one;

                Text t = go.GetComponent<Text>();
                if (t == null)
                    t = go.AddComponent<Text>();
                t.font = _font;
                t.material = _font.material;      // 不显式给就会沿用挂上去时那套
                t.fontSize = 15;
                t.fontStyle = FontStyle.Normal;    // 绝不伪粗体
                t.alignment = TextAnchor.MiddleRight;
                t.horizontalOverflow = HorizontalWrapMode.Overflow;
                t.verticalOverflow = VerticalWrapMode.Overflow;
                t.supportRichText = false;
                t.raycastTarget = false;
                t.lineSpacing = 1f;

                // 只留一层纯黑投影：黑色不发光，只把亮色字从背后的行星环上剥出来。
                Shadow sh = go.GetComponent<Shadow>();
                if (sh == null)
                    sh = go.AddComponent<Shadow>();
                sh.effectColor = new Color(0f, 0f, 0f, 0.8f);
                sh.effectDistance = new Vector2(1f, -1f);
                sh.useGraphicAlpha = true;
                sh.enabled = true;

                t.enabled = true;
                go.SetActive(true);
                return t;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("站体面板: 覆盖 Text 创建失败 " + name + " — " + e.Message);
                return null;
            }
        }

        private static string FontName(Text t)
        {
            return t.font != null ? t.font.name : "null";
        }

        private static string MatName(Text t)
        {
            Material m = t.material;
            if (m == null)
                return "无材质";
            return m.name + "(" + (m.shader != null ? m.shader.name : "?") + ")";
        }

        private static void SetTxt(Text t, string s)
        {
            if (t != null && t.text != s)
                t.text = s;
        }

        /// <summary>0.9.59：地爆天星按钮的回调（手动触发）。</summary>
        private void OnPurgeClicked()
        {
            if (_sc == null || _fac == null)
                return;

            string why;
            if (StationPurge.TryStart(_fac, _sc, true, out why))
            {
                _purgeMsg = "已启动 · 全球清洗中";
            }
            else
            {
                _purgeMsg = why;
                Plugin.Log.LogInfo("地爆天星: 手动触发失败 —— " + why);
            }
            _purgeMsgUntil = Time.unscaledTime + 2f;
            RefreshPurge(_sc);
        }

        /// <summary>
        /// 0.9.59：刷新地爆天星按钮。
        ///
        /// 文案同时承担「读数」职责 —— 面板已经没有空行放独立的「耐久」栏
        /// （键值表 5 行 + 科技表 2 行 + 资源表 9 行正好占满 540），
        /// 所以耐久百分比直接写在按钮上，和触发判据用的是同一份 CombatStat 数据。
        /// </summary>
        private void RefreshPurge(StationComponent sc)
        {
            if (_purgeTxt == null || _purgeBtn == null || _purgeImg == null)
                return;

            float ratio;
            bool known = StationPurge.Durability(_fac, sc, out ratio);
            float cd = StationPurge.CooldownLeft(sc.entityId);

            long need = C.PurgeEnergyCost;
            long fromStation = sc.energy > 0 ? Math.Min(sc.energy, need) : 0L;
            long rest = need - fromStation;
            Mecha mecha = GameMain.mainPlayer != null ? GameMain.mainPlayer.mecha : null;
            bool enough = rest <= 0 || (mecha != null && mecha.coreEnergy >= rest);

            string hp = known ? "耐久 " + (ratio * 100f).ToString("0") + "%" : "耐久 —";

            // 【0.9.65】自动修复 / 干扰带的状态就写在按钮尾部：这两项是常驻被动，
            // 单独占一行会把资源表挤掉，而「修没修、电障打到几个」又必须看得见。
            string tag = "";
            if (StationRepair.IsRepairing(sc.entityId))
                tag += " 修复中";
            int empHits = StationEmp.LastHits(sc.entityId);
            if (empHits > 0)
                tag += " 电障" + empHits;

            if (Time.unscaledTime < _purgeMsgUntil && !string.IsNullOrEmpty(_purgeMsg))
                _purgeTxt.text = _purgeMsg;
            else if (StationPurge.Running)
                _purgeTxt.text = "全球清洗中 " + StationPurge.ProgressPercent + "%　" + hp + tag;
            else if (cd > 0f)
                _purgeTxt.text = "冷却 " + Mathf.CeilToInt(cd) + "s　" + hp + tag;
            else if (!enough)
                _purgeTxt.text = "地爆天星 " + StationPurge.Energy(need) + "　能量不足 · " + hp + tag;
            else
                _purgeTxt.text = "地爆天星 " + StationPurge.Energy(need) + "　" + hp + tag;

            bool can = !StationPurge.Running && cd <= 0f && enough;
            _purgeBtn.interactable = can;
            _purgeImg.color = can ? PurgeOn : PurgeOff;
            _purgeTxt.color = can ? TextMain : TextFaint;
        }

        /// <summary>能量格式化：1 GJ 以下用 MJ（与原版能量条同口径），以上用 GJ。</summary>
        private static string Energy(long j)
        {
            if (j >= 1_000_000_000L)
                return (j / 1e9).ToString("0.0") + "GJ";
            return (j / 1e6).ToString("0.#") + "MJ";
        }

        private static Sprite White()
        {
            if (_white != null)
                return _white;
            var tex = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            var px = new Color32[16];
            for (int i = 0; i < px.Length; i++)
                px[i] = new Color32(255, 255, 255, 255);
            tex.SetPixels32(px);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.Apply();
            _white = Sprite.Create(tex, new Rect(0f, 0f, 4f, 4f), new Vector2(0.5f, 0.5f), 100f, 0,
                                   SpriteMeshType.FullRect, new Vector4(1f, 1f, 1f, 1f));
            _white.name = "hub-white";
            return _white;
        }

        private static RectTransform Node(Transform parent, string name, float x, float y, float w, float h)
        {
            var go = new GameObject(name);
            go.layer = parent.gameObject.layer;
            var rt = go.AddComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(x, -y);
            rt.sizeDelta = new Vector2(w, h);
            rt.localScale = Vector3.one;
            return rt;
        }

        private static Text Label(Transform parent, string name, float x, float y, float w, float h,
                                  int size, Color color, TextAnchor anchor)
        {
            RectTransform rt = Node(parent, name, x, y, w, h);
            var t = rt.gameObject.AddComponent<Text>();
            t.font = _font;
            t.fontSize = size;
            t.color = color;
            t.alignment = anchor;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;
            t.supportRichText = false;

            // 一层 1 px 的黑色投影：这一列压在原版窗口的半透明底板上，
            // 不加投影时浅青字在亮色背景（例如行星环）上会糊掉。
            // 0.9.31：列底虽然已经提到 0.92 alpha，投影仍然保留 —— 它只作用在
            // 字形边缘，让 16~20 px 的字在「深底 + 斑马纹」上多一层分离感。
            var sh = rt.gameObject.AddComponent<Shadow>();
            sh.effectColor = new Color(0f, 0f, 0f, 0.72f);
            sh.effectDistance = new Vector2(1f, -1f);
            sh.useGraphicAlpha = false;
            return t;
        }
    }
}
