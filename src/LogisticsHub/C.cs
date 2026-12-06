using UnityEngine;

namespace LogisticsHub
{
    /// <summary>
    /// 全局常量。几何数值与 tools/station_model.py 严格对应（改动请两边同步，或只改 Python
    /// 后重新导出 StationGeometry.Generated.cs）。
    /// </summary>
    internal static class C
    {
        public const string Guid = "com.psd.logisticshub";
        public const string Name = "空中采矿机物流运输站";
        public const string Version = "0.9.56";

        // ---- id 分配（避开「星际能量枢纽塔」666/8000/300 与本体重载区间）----
        public const int ModelId = 673;
        public const int ItemId = 8100;
        public const int RecipeId = 320;
        /// <summary>
        /// 建造栏槽位 = 页×100 + 格（页 ≤ 9、格 ≤ 12）。这里只是兜底：
        /// 运行时 <c>Protos.ResolveBuildIndex()</c> 会按实际占位重挑。
        /// 【0.9.58】按环境取值：装了星环（OrbitalRing）才让出 608 —— 它的「超空间中继器基座」
        /// （itemId 6281）写死 <c>BuildIndex = 608</c>，两栋建筑抢同一格时后注册的那个在菜单里点不到。
        /// 没装星环就用原设计 608，不做任何避让。
        /// </summary>
        public const int BuildIndexVanilla = 608;       // 页 6 格 8，原设计
        public const int BuildIndexOrbitalRing = 611;   // 页 6 格 11，避开星环
        public static int BuildIndex
        {
            get { return ModCompat.HasOrbitalRing ? BuildIndexOrbitalRing : BuildIndexVanilla; }
        }

        /// <summary>
        /// 建造栏可见分类页只有 1..9（UIBuildMenu._OnUpdate 循环 1..9，10/11 是拆除/升级）。
        /// 落到 10 页以后等于玩家永远点不进去。
        /// </summary>
        public const int BuildBarMaxPage = 9;

        /// <summary>
        /// 制造窗口 / 物品选择器的格子号：GridIndex = 类型×1000 + 行×100 + 列（行、列均从 1 起）。
        /// 原版是 8 行 × 14 列（UIItemPicker.RefreshIcons、UIReplicatorWindow.RefreshRecipeIcons
        /// 都判 row&lt;8 &amp;&amp; col&lt;14），越界直接丢弃 —— 之前 2115 的列号是 15，正好被扔掉。
        ///
        /// 【0.9.58】三种环境三个兜底值，由 <see cref="ModCompat"/> 选：
        ///   · 原版            → 2801（行 8 列 1，就是原来从底行往上挑的落点）；
        ///   · 创世之书        → 2701（行 7 列 1）：它用 Transpiler 把行数 8 改成 7，
        ///                       行 8 的格子根本不画，2801 会「图标凭空消失」；
        ///   · 星环            → 2610（行 6 列 10）：星环的 items / recipes 数据里写死了 2701
        ///                       （它的格子扩展补丁整段被注释掉了，所以布局仍是原版 8×14，
        ///                       只是数据占格不同）。行 6 在 8×14 与 7×17 的交集里，三种布局都画得出。
        /// FixGridCell() 会优先用它（仅星环），被占时才退回扫描。
        /// </summary>
        public const int GridIndexVanilla = 2801;
        public const int GridIndexGenesis = 2701;
        public const int GridIndexOrbitalRing = 2610;
        public static int GridIndex
        {
            get
            {
                if (ModCompat.HasOrbitalRing) return GridIndexOrbitalRing;
                if (ModCompat.HasGenesis) return GridIndexGenesis;
                return GridIndexVanilla;
            }
        }
        public const int GridType = 2;          // 2 = 建筑页
        /// <summary>原版格子行数（占位判定用，多算几行不会出错）。</summary>
        public const int GridRows = 8;
        /// <summary>原版格子列数（占位判定用）。</summary>
        public const int GridCols = 14;
        /// <summary>
        /// 创世之书布局下的**行数上限**（7）。它把制造窗口改成 7 行 × 17 列后，行号 8 的格子
        /// 不再被绘制 —— 装它时只往 1~7 行放。没装就走 <see cref="GridRows"/> 的 8 行。
        /// </summary>
        public const int GridSafeRows = 7;
        /// <summary>
        /// 创世之书布局下的**列数上限**（取交集 14；它给到 17，但原版只有 14，min 仍是 14）。
        /// </summary>
        public const int GridSafeCols = 14;

        // ---- 造型尺寸（米）----
        public const float BaseRadius = 8.15f;   // 基座裙边外接圆
        /// <summary>
        /// 建造碰撞盒半宽。必须比 BaseRadius 小一档：12 个接口按 30° 均布，
        /// 传送带起点 = 接口位置 + forward×1.1（BuildTool_Path），再按 0.28 m 半径做
        /// OverlapSphere 检查。r=9.70 在 30° 方向上的切向坐标是 cos30×9.70 = 8.40，
        /// 减去球半径后为 8.12 —— 若碰撞盒半宽仍取 8.15，这 4 个斜向接口的带子会被判 Occupied。
        /// 取 7.90 留 0.22 m 余量。
        /// </summary>
        public const float BuildHalf = 7.90f;
        public const float BaseTop = 4.05f;      // 二级平台顶面
        /// <summary>地面基座高度（建造占位盒/血条/框选用它，不含 264 m 以上的站体）。</summary>
        public const float Height = 4.05f;
        /// <summary>
        /// 站体抬升量 = 站体底面高度。对齐原版黑雾中继站：它的停驻位置是
        /// `planetData.realRadius + 70`（DFRelayComponent.SearchTargetPlaceProcess），
        /// 即本体中心离地 70 m；我们站体高 32.2 m，底面取 50 m → 中心 66.1 m、顶面 82.2 m。
        /// </summary>
        public const float BodyY = 50.00f;

        /// <summary>
        /// 塔顶（站体）整体缩放。基座一个像素都不动 —— 基座半径 8.15 是建造占位、
        /// 12 个传送带接口、OverlapSphere 判定一起咬合的，放大就会把带子挤成 Occupied。
        ///
        /// 0.9.13：用户实机反馈「塔顶再放大一些，50 艘星际货船还是挤」。原来泊位环
        /// 半径 25 m、25 个泊位一圈，相邻弧长 2π×25/25 = 6.28 m，而货船模型宽约 5.6 m，
        /// 停满就是贴脸。放到 1.18 倍后环半径 29.5 m、弧长 7.42 m，同时船、环、炮塔
        /// 全部按同一比例长，视觉上不会有「船飘在环外面」的错位。
        /// </summary>
        public const float BodyScale = 1.18f;

        /// <summary>
        /// 【0.9.76】站体（基座 / 塔身 / 碟体）的渲染归属。
        ///
        /// <para>
        /// <c>"instanced"</c> = 交回原版 GPU 实例化（<c>GPUInstancingManager</c> →
        /// <c>BatchRenderer</c> → <c>DrawMeshInstancedIndirect</c>）。这是 <b>0.9.50 的做法</b>：
        /// 站体由游戏统一喂光照、逐个 submesh 按自己材质的队列排序，所以
        /// 「基座 4 座激光塔」「激光射线」「玻璃件」的位置和明暗都是对的。
        /// </para>
        /// <para>
        /// <c>"self"</c> = 我们自己拿普通 <c>MeshRenderer</c> 画（0.9.63 ~ 0.9.75 的做法）。
        /// 只在原版那条路真的画不出来时用。
        /// </para>
        /// <para>
        /// <c>"auto"</c>（默认）= 先看原版这张模型有没有真的拿到实例
        /// （<c>gpui.lodCounts / prefabDescs / objectRenderers</c> + <c>entity.modelId</c>），
        /// 拿到就走原版（= 0.9.50 观感），拿不到才退回自绘。
        /// 0.9.61 / 0.9.62 的「站体整块不见」正是这几张表里 <c>[673]</c> 那一格是空的，
        /// 现在由 <see cref="StaticTables"/> 补齐；万一还有别的机型补不上，auto 会自动兜住。
        /// </para>
        /// </summary>
        public static string BodyRenderMode = "auto";

        /// <summary>
        /// 把站体局部坐标（塔顶部分）按 <see cref="BodyScale"/> 放大，以 BodyY 为基准。
        /// mesh 顶点、炮塔安装点、泊位环都必须走这一个函数，否则模型/炮塔/船会互相错开。
        /// 基座（y &lt; 25）原样返回。
        /// </summary>
        public static Vector3 ScaleBody(Vector3 v)
        {
            if (BodyScale == 1f || v.y <= 25f)
                return v;
            return new Vector3(v.x * BodyScale,
                               BodyY + (v.y - BodyY) * BodyScale,
                               v.z * BodyScale);
        }
        /// <summary>
        /// 网格实际总高。0.9.39 起塔顶多了一根天线（碟顶核心塔 31.4~34.96，桅杆顶 84.96 = 局部 34.96），
        /// 这里必须跟着改 —— 它同时喂给 <c>prefabDesc.cullingHeight</c>（+2）与
        /// <c>signHeight</c>（+6），写小了会出现「天线在屏幕里、整栋建筑被裁掉」。
        /// </summary>
        public const float TotalHeight = BodyY + 35.00f * BodyScale;   // ≈91.30

        // ---- 塔顶站体拾取盒 ----
        // RaycastLogic 只命中 usage==Build（isTrigger=true）的 ColliderData，所以要让
        // 264 m 高的碟形站体可点击/可拆除，必须单独放一个触发盒上去。盒子只做逻辑体积，
        // 不参与地面占位判定（占位用的是 collider-build 那个）。
        public const float PickCenterY = BodyY + 17.00f * BodyScale;   // 站体腰部
        public const float PickHeight = 40.00f * BodyScale;            // 包住吊环/主环/碟顶/核心环
        public const float PickHalf = 28.60f * BodyScale;              // 略大于主环外径
        /// <summary>
        /// 鼠标拾取距离（m）。
        ///
        /// 【0.9.6 修的就是这个】原版 <c>PrefabDesc.selectDistance</c> 默认 35 m，而
        /// <c>PlayerAction_Inspect.InspectSomething</c> 在给 UIGame 回调之前先做一次距离判定：
        /// <code>
        /// objectPos = entityPool[objId].pos            // 基座中心，贴地
        /// if ((player.position - objectPos).sqrMagnitude &gt; selectDistance²) return;   // 静默返回
        /// </code>
        /// 本站塔顶站体在 50~82 m 高（对齐黑雾中继站），站在地面点碟体时距离
        /// = √(水平² + 67²) ≥ 67 m → 直接 return，<b>既不报错也不打日志</b>，
        /// UIGame 收不到回调，站体窗口自然不弹 —— 表现就是「点了没反应 / 面板没弹出来」。
        ///
        /// 给到 90 m：站在基座旁边点碟体也能开窗；再远（90 m 外）仍旧点不到，
        /// 免得隔着半个厂区误点。
        /// </summary>
        public const float SelectDistance = 90f;
        public const int PortCount = 12;         // 传送带接口数（每条 12 边形边的中心 1 个）
        public const float PortPoseRadius = 8.60f;
        public const float PortPoseY = 0.2f;     // 传送带带面高度（与 BuildTool_Path 的地面基准一致）

        // ---- 空中采矿：钻孔取矿 ----
        //
        // 【0.9.54】下面这一批从 const 改成 static 字段，由 <see cref="Settings"/> 在插件
        // Awake 时按 config/com.psd.logisticshub.cfg 覆盖（r2modman 的 Config editor 里能改）。
        // 写成 static 而不是让调用方改读 Plugin.xxx，是为了让所有既有调用点（C.MineRadius …）
        // 一行都不用动 —— 默认值仍然是这里写的数，玩家没改配置时行为与之前完全一致。
        public static bool EnableSurfaceMining = true;
        /// <summary>
        /// 优先吸附半径（米）。半径内的矿脉全部纳入，半径外按距离取最近的，
        /// 并保证每种矿物至少有一条可采 —— 站址常常在空地上，只按半径吸会「配好货但永远不出矿」。
        /// </summary>
        public static float MineRadius = 40f;
        public static float MinePeriod = 1.0f;    // 每 1 s 结算一个周期

        // 【0.9.27】采矿基准改成原版「大型采矿机」（高级采矿机，itemId 2302）。
        //
        // 原来写死 `MinePerCycle = 16 个/周期`，是拍出来的数；玩家要求「初始参数按原版
        // 大型采矿机算」。原版口径在 ItemProto 的描述里：
        //     产出/分/矿脉 = 60 × 600000 / prefabDesc.minerPeriod × miningSpeedScale
        // 也就是每矿脉每秒 = 600000 / minerPeriod（高级矿机的 periodf 由 prefab 决定）。
        // 本站底盘有 12 个吸气钟，等价于 12 条矿脉同时开采，所以
        //     base = 12 × 600000 / minerPeriod 个/周期（周期 1 s）
        // 【0.9.49】再按「台数」放大：1 台 = 上面这条 × 原版滑条上限 300%，
        // 台数 = C.MineMachineBase + 矿物利用等级 × C.MineMachinePerTechLevel，
        // 并同步扣 26.46 MW/台的站内电量（见 StationMiner.DrawPower）。
        /// <summary>
        /// 原版采矿机的**回退**物品 id（基础「采矿机」）。
        ///
        /// 0.9.27 这里写的是 2302，实测那是「电弧熔炉」——`prefabDesc.minerPeriod = 0`，
        /// 于是基准退化成写死的 1 个/秒（日志：`原版电弧熔炉（itemId 2302）… minerPeriod=0`）。
        /// 0.9.28 起真实取值改为扫 `LDB.items.dataArray` 找 `minerPeriod > 0` 且最小的那台
        /// （= 效率最高的原版矿机，即大型/高级采矿机），这个常量只在扫不到时兜底。
        /// </summary>
        public const int AdvMinerItemId = 2301;
        /// <summary>本站钻孔等价覆盖的矿脉条数：12 个吸气钟，一个钟对一条矿脉。</summary>
        public const int MineBaseVeins = 12;
        /// <summary>
        /// 【0.9.45b】每矿脉每秒的**钉死基准**（个/s）。
        ///
        /// 数值出处：原版大型采矿机 `minerPeriod = 600000`，
        /// 每分每矿脉 = 60 × 600000 / 600000 = 60 个/min = **1 个/s**。
        ///
        /// 为什么钉死、不再读 LDB：原先的取值方式是在 `LDB.items.dataArray` 里找
        /// `minerPeriod` 最小的那台当基准，而创世之书（ProjectGenesis 3.2.3）用
        /// `prefabDescs.json` 覆盖了两个模型：
        ///   - `ModelID 808`（它的「大抽水机」itemId 6266）= **30000** → 20 个/s·矿脉
        ///   - `ModelID 256`（大型采矿机）              = 300000 → 2 个/s·矿脉
        /// 装上它，本站的「1 台」就会挑中抽水机，Lv0 三台从 108 个/s 变成 2160 个/s（20 倍）。
        /// 本版起 1 台机的定义固定为「原版 300% 大矿机 × 12 条矿脉」= 36 个/s，
        /// 不随任何 mod 或游戏版本漂移；LDB 的真实值只打进日志做对照（见 StationMiner.Tick）。
        /// </summary>
        public static float MineBaseVeinPerSec = 1.0f;
        // 【0.9.49】采矿从「倍率」改成「台数」，口径跟玩家对齐：
        //   1 台 = 原版大型采矿机拉到滑条上限 300%、覆盖 12 条矿脉
        //        = 12 × 60 × 3 = 2160 个/min = 36 个/s（满强度地热、矿物利用 Lv0）
        //   本站 Lv0 基准 = 3 台（= 900% 原版 100%，6480 个/min）
        //   矿物利用每升一级 +1 台（不做 +10% 的线性倍率了 —— 玩家要的是
        //   「升一级就多一台拉满的矿机」这个直觉），并且同步加电力消耗。
        /// <summary>原版大型采矿机滑条上限（300%）。1 台机的产出 = 12 条矿脉 × 这个倍率。</summary>
        public const float MineMachineSpeed = 3.00f;
        /// <summary>Lv0、满强度地热的基准台数（3 台 = 900% 原版 100%）。</summary>
        public static int MineMachineBase = 3;
        /// <summary>「矿物利用」每升一级增加的台数。</summary>
        public static int MineMachinePerTechLevel = 1;
        /// <summary>
        /// 【0.9.56】多种矿物的分配模式（true = 每种吃满，false = 总量平分）。
        ///
        /// true（默认，玩家要求）：面板上的「每秒 N 个」是**每种矿物**各自的额度，
        /// 10 种矿就是每种都跑满 N 个/s，总产出 = N × 种数 —— 额度之间互不挤占，
        /// 也不会再出现「某种矿满仓了，它的份额白浪费」。
        /// false（0.9.84~0.9.55 的老行为）：总量 N 个/s 平摊给所有种类。
        /// </summary>
        public static bool MinePerKindFull = true;
        /// <summary>
        /// 【0.9.57】每种吃满模式下，耗电随种数增长的百分比。
        /// 30（默认，玩家定档）= 每多一种多收 30% 的电：13 种时系数 = 1 + 12×0.3 = 4.6；
        /// 100 = 完全对齐产出；0 = 每种吃满但不加电（0.9.56 行为）。
        /// </summary>
        public static float KindPowerPercent = 30f;
        /// <summary>
        /// 每台机的耗电（MW）= 原版大型采矿机 300% 的标称功率 2.94 × 3² = 26.46 MW。
        /// 只有三分之一功率会从「待机功率」里扣回来，这里直接取标称值当口径。
        /// 本站 30 GJ 电池在 79 MW 下能顶约 380 s，电网 120 MW 可以覆盖到 Lv1，
        /// 再往上就得靠第 10 格核电（100 MW）或多建几座塔分摊。
        /// </summary>
        public const float MineMachinePowerMw = 26.46f;
        /// <summary>单周期硬上限（个）。20 台机 = 720 个/s，给到 8192 足够且不会撑爆仓储。</summary>
        public const int MineCapMax = 8192;

        // ---- 塔顶大气吸收（0.9.52）----
        // 创世之书给每颗行星都配了大气成分（二氧化硫 / 二氧化碳 / 氮 / 氧…），
        // 这些气体是化工线的原料，但原版只有「轨道采集器」（只能放气态巨星）能取，
        // 创世之书另加了一座「大气采集站」（itemId 6267，prefabDesc.stationCollectSpeed = 10）。
        // 本站塔顶加一圈进气环，口径直接对齐那座采集站：
        //     每秒每种气体 = planet.gasSpeeds[i] × 10
        // 只往**已经有这个物品的卡槽**里灌（和海洋水同一条规则），不占空槽、不扣储量。
        public const bool EnableGasCollect = true;
        /// <summary>
        /// 大气吸收倍率。<c>10</c> = 一座原版轨道采集器 / 创世之书大气采集站
        /// （两者的 <c>PrefabDesc.stationCollectSpeed</c> 都是 10）。
        /// 每颗行星每种气体的实际速率见 <c>PlanetData.gasSpeeds</c>（创世之书约 0.14~1.3/s）。
        /// </summary>
        public const float GasCollectSpeed = 10f;

        // ---- 泊位环：上下两层，各 25 个（合计必须 = MaxShips = 50）----
        // 单圈 50 个时相邻只隔 2π·25/50 = 3.14 m，货船长约 6 m 必然首尾重叠；
        // 拆成两层 25+25 后间距 2π·25/25 = 6.28 m，船体（长约 6 m、翼展约 4 m）
        // 首尾不再叠在一起。RingBerths 之和必须等于 MaxShips。
        public static readonly float[] RingY = { BodyY + 24.60f * BodyScale, BodyY + 17.60f * BodyScale };  // 环体中心高度（第二层=下层吊环）
        public static readonly float[] RingR = { 25.00f * BodyScale, 25.00f * BodyScale };   // 泊位半径（29.5）
        public static readonly float[] RingTube = { 3.20f * BodyScale, 0.30f * BodyScale };  // 环体径向半深（仅文档用）
        public static readonly int[] RingBerths = { 25, 25 };

        /// <summary>各层泊位所在高度（飞船停靠点）。上层=环顶甲板 +1.7，下层=吊环甲板 +1.3。</summary>
        public static readonly float[] ShipY = { BodyY + 30.60f * BodyScale, BodyY + 19.20f * BodyScale };

        public static float ShipYOn(int ring)
        {
            return ShipY[ring];
        }

        // ---- 主环造型（与 StationGeometry 对齐，供图纸/调试参考）----
        public const float RingDeckY = 28.90f;   // 环顶甲板面（发射座基面）
        public const float RingOuterR = 28.20f;  // 环外半径（外径 56.4 m）

        // ---- 中央光柱 ----
        // 光柱不再自己建模：直接借原版黑雾「中继站」自带的那段特效 mesh
        // （模型 288 的 space-unit-relay-eff-1，96 顶点 / 60 三角，长 67.85 m）。
        // 这里只保留「从哪到哪」和材质兜底用的半径，几何本身由 StationBeam 运行时取用。
        // 中继站的光柱本来就是「一根很细的能量带 + 几处爆闪」，靠 Unlit Alpha 材质
        // 滚动 UV 撑存在感，所以之前的实心棱柱怎么调都不像。
        public const float BeamRBot = 0.36f;      // 仅兜底棱柱用（取不到原版 mesh 时）
        public const float BeamRMid = 0.44f;      // 同上
        public const float BeamY0 = 6.40f;        // 光柱起点 = 地面发射筒喷口
        public const float BeamY1 = BodyY + 4.05f;// 54.05：插进站体底部接收锥
        public const float ReceiverR = 2.05f;     // 接收锥口半径

        // ---- 光柱流动特效（运行时对象，不烘进静态网格）----
        // 静态节环会把线撑成一根「带箍的杆子」，所以节环改成沿柱上移的实时对象。
        public const int BeamRingCount = 5;        // 同时存在的流动环数量
        public const float BeamRingGap = 7.60f;    // 环间距（m）
        public const float BeamRingSpeed = 13.0f;  // 上升速度（m/s）
        public const float BeamRingR = 0.86f;      // 环半径
        public const float BeamRingTube = 0.075f;  // 环管半径

        // ---- 钻孔（底座打洞：取地热 / 读矿脉 / 自动配货）----
        public const bool EnableDrill = true;
        public const float GeoPeriod = 2.0f;       // 地热强度采样周期（地形查询较贵，别每帧算）
        public const float GeoMinStrength = 0.25f; // 强度下限
        public const float GeoMaxStrength = 3.00f; // 强度上限（水星球分支会返回 3.0）
        /// <summary>
        /// 地热强度对采矿速度的加成上限：强度 3.0 时每周期多吸 3 倍。
        /// 地热只用来「加速钻孔」和面板读数，站点能量由电网 + 地热发电共同供给。
        /// </summary>
        public static float GeoMineBoostMax = 3.00f;

        // ---- 地热发电（0.9.4 重新接回，这次是「真的产出能量」）----
        // 0.6.0 曾把底座自发电彻底删掉，理由是「凭空 30 MW」。但那样一来
        // 面板上那个「地热 ×1.08」就只是个除法系数，玩家看不到任何能量收益 ——
        // 用户实测反馈的正是这一点（「打洞地热获取能量没有效果」）。
        // 现在按原版地热发电机同一套强度值换算功率：
        //   功率(W) = GeoPowerPerSec × 强度
        // 强度由 PowerSystem.CalculateGeothermalStrength 给出（基座周围 5 点地形采样，
        // 实测原版取值区间约 0.55 ~ 1.36，熔岩/低洼处更高），所以「选址」这件事终于有意义。
        //
        // 【0.9.51】系数从 2 MW 提到 **10 MW**（玩家指定）。之前对外文案写的是 6 MW，
        //   是 0.9.5「并网发电机组」时代的额定值（GeoGenPower），那条路径 0.9.9 就被
        //   回收掉了、实际生效的一直是 2 MW —— 文案与代码差了 3 倍。
        //   现在统一成 10 MW：满强度 3.0 在 Lv0 = **30 MW**、Lv20（×4）= **120 MW**。
        //   量级参照：塔顶 18 座电浆炮满速需 327 MW、采矿 Lv0 需 79 MW，
        //   满强度热点上的地热刚好能顶掉采矿那一份，不再只是个零头。
        /// <summary>地热强度 ×1.0 时的发电功率（W）。满强度 3.0 → 30 MW。</summary>
        public static float GeoPowerPerSec = 10_000_000f;
        // 【0.9.37】地热转换功率也跟「矿物利用」等级走（玩家要求「地热也要同步绑定等级」）。
        // 口径与采矿速度同一套线性累加：功率 ×(1 + 0.15 × Lv)。
        // 0.9.51 系数提到 10 MW 后：Lv0 满强度 = 30 MW，Lv6（×1.90）= 57 MW，
        // Lv20 到顶（×4）= 120 MW。
        // 为什么比采矿的 +10%/级 高 5 个点：地热量级本来就小，若也按 10% 累加，
        // 玩家升到 Lv6 只多几 MW，等于没感觉。
        /// <summary>「矿物利用」每级给地热转换功率的加成（0.15 = +15%/级）。</summary>
        public static float GeoTechPerLevel = 0.15f;
        /// <summary>地热倍率上限（×4，即 Lv20 到顶）。</summary>
        public const float GeoTechMulMax = 4.00f;
        /// <summary>
        /// 地热强度达到这个值，钻孔可以**不接电网**自持运转（自供电），
        /// 站点能量也一并由地热充上来。达不到就必须接电网 ——
        /// 这样「通电才工作」的设定还在，同时「打洞取能量」在好矿点上真的能顶用。
        /// </summary>
        public static float GeoSelfPowerMin = 1.05f;

        // ---- 0.9.5 的「并网发电机组」常量已删除（0.9.51 清理）----
        // 当年想让底座在电网里算一台发电机（EnableGeoGenerator / GeoGenPower = 6 MW /
        // GeoGenPerTick），靠给站点实体挂 PowerGeneratorComponent 实现。
        // 0.9.9 起这条路被**永久放弃**并主动回收（见 StationGeo：会让原版每帧开关
        // 「地热发电站」窗口，站体面板根本弹不出来），发电改由
        // StationDrill.ChargeGeo 直接充站内电池，功率取 GeoPowerPerSec × 强度。
        // 那三个常量留着只会误导（对外文案的 6 MW 就是从这儿漏出去的），故删除。
        // 下面两个也只是历史记录，当前无代码引用（并网路径已废弃）：
        /// <summary>（未使用）当年拉电缆的连线距离（m）。</summary>
        public const float GeoGridConnect = 30f;
        /// <summary>
        /// （未使用）无线覆盖半径（m）。刻意给 0：本站不是输电塔，不该白送周围建筑无线供电。
        /// 「脱网自持」走的是另一条路 —— 地热强度 ≥ <see cref="GeoSelfPowerMin"/> 时
        /// 直接把地热充进站内能量池（StationDrill.ChargeGeo），不需要电网覆盖。
        /// </summary>
        public const float GeoGridCover = 0f;

        // ---- 海洋资源（水 / 硫酸）----
        // 原版抽水站是 EMinerType.Water：产物取 planet.waterItemId，与矿脉无关。
        // 底座是「打洞取本星球物资」，所以海洋也应该算一份 —— 之前只扫 veinPool，
        // 水星球上永远拿不到水。
        public const bool EnableOceanMining = true;

        // ---- 站内功能 ----
        public static int MaxShips = 50;          // 上下两层泊位各 25
        /// <summary>
        /// 运输机（小货运船）数量。原版物流塔上限 100，这里按用户要求给到 200；
        /// StationComponent 的 idleDroneCount 是 int（不像 idleShipIndices 是 ulong 位图），
        /// 200 不受位宽限制。
        /// </summary>
        public static int MaxDrones = 200;
        /// <summary>
        /// 卡槽数（20 = 两段语义不同）：
        ///   前段 <c>[0, ManualSlots)</c> —— 玩家自己配货（原版的「供应/需求」那一套）；
        ///   后段 <c>[AutoSlotStart, MaxItemKinds)</c> —— 通电后自动扫描本星球矿物填入，
        ///   专门给「采矿 + 存储」用，玩家不用管。
        ///
        /// 0.9.0~0.9.3 这 20 格被搬进了一个自建的独立窗口（Alt+H），结果玩家点开站体时
        /// 屏幕上是「原版窗口 + 独立窗口」两个面板，内容还重复。
        /// 0.9.4 起只有一个面板：**原版站体窗口本身**。原版窗口原来只造 6 个卡槽
        /// （<c>UIStationWindow._OnCreate</c> 里 `new UIStationStorage[6]`），
        /// 这里把它扩到 <see cref="ManualSlots"/> 个（补造 4 个克隆件），
        /// 行距压到 <see cref="SlotPitch"/>、卡槽等比缩到 <see cref="SlotScale"/>，
        /// 10 行才装得进 1080p；窗口右侧再挂一列只读的「当前采矿情况」。
        /// 后段那 10 格仍旧不铺卡槽 —— 它们本来就不可交互，铺出来只是把
        /// 「供应 / 0 / 50万」重复十遍。
        /// </summary>
        public const int MaxItemKinds = 20;
        /// <summary>前段（手动配货）格数，同时是原版窗口里要铺的卡槽个数。</summary>
        public const int ManualSlots = 10;
        /// <summary>后段（自动矿）起始索引，必须 = ManualSlots。</summary>
        public const int AutoSlotStart = 10;

        /// <summary>
        /// 【0.9.80】右列（自动矿）的**默认**格数 = <c>MaxItemKinds - AutoSlotStart</c>。
        /// 星球资源不超过这个数时，站就是 <see cref="MaxItemKinds"/> 格，和以前完全一样。
        /// </summary>
        public const int AutoSlotsDefault = MaxItemKinds - AutoSlotStart;

        /// <summary>
        /// 【0.9.80】右列（自动矿）的**硬上限**。
        ///
        /// 为什么需要「按星球加格」：装星环 / 创世之书之后，一颗星球的资源种类很容易超过 10
        /// （矿脉 8~9 种 + 海洋 + 原油 + 大气 3~4 种）。右列只有 10 格时，
        /// <see cref="StationMiner"/> 的 <c>Store</c> 找不到空槽就返回 false，
        /// <c>MineMixed</c> 直接把这一轮采矿掐掉 —— 玩家看到的就是「这颗星球完全采不出矿」。
        /// 所以改成：**按本星球实际种类数把 storage 加长**，多余的空格不占存档空间
        /// （只在真的需要时才长）。
        ///
        /// 30 这个数不是随便定的：原版一颗星球最多 9 种矿脉 + 1 海洋 + 1 原油，
        /// 星环的星球主题会再叠 2~4 种，气体最多 4 种，合计不超过 20；
        /// 留到 30 是给别的 mod 继续加矿留余量。整站上限 = 10 + 30 = 40 格。
        /// </summary>
        public const int MaxAutoSlots = 30;

        /// <summary>站卡槽总数的硬上限（手动 10 + 自动 30）。扩容一律夹在这个范围内。</summary>
        public const int HardMaxItemKinds = AutoSlotStart + MaxAutoSlots;

        // ---- 站体窗口内卡槽排布（只对本站生效，原版站保持 76/1.0）----
        /// <summary>
        /// 卡槽行距。原版 76 px，10 行就是 760 px，窗口高度会到 1916 px、下半截配置面板
        /// 直接顶出屏幕；压到 54 px 后 10 行占 540 px，窗口 936 px（切到「优先级设置」页
        /// 是 1030 px），1080p 下整窗可见。
        /// </summary>
        public const float SlotPitch = 54f;
        /// <summary>
        /// 卡槽等比缩放。原版卡槽内部全是绝对定位（图标 34 / 文本 / 200 px 进度条 /
        /// 两颗供需按钮），单独压宽高会互相压住，只能整块 scale —— pivot 是 (0,1)，
        /// 缩放后左上角仍在原处，所以只剩「整体变小」这一种视觉后果。
        /// 0.70 时卡槽 520×70 → 364×49，正好落在 54 px 行距里。
        /// </summary>
        public const float SlotScale = 0.70f;
        /// <summary>
        /// 窗口右侧「当前采矿情况」列宽（只读，替代后段那 10 个卡槽）。
        /// 0.9.31：340 → 380。玩家反馈「供电 / 地热 / 钻孔 / 电池这些字太小」，
        /// 根因不是字号不够大，而是 340 px 里塞了三列（标签 + 读数 + 表头），
        /// 一放大就顶边，只能把字压在 13 px。改成表格后必须给右侧的
        /// 「储量 / 处 / 库存」三列留出对齐宽度，所以整列加宽 40 px。
        /// </summary>
        public const float MineColW = 440f;
        /// <summary>卡槽列与采矿列之间的间距。</summary>
        public const float MineColGap = 16f;
        public const int MaxItemCount = 500000;  // 每格容量（左列手动配货格始终是它）

        /// <summary>
        /// 自动采矿格（右列 <c>[AutoSlotStart, MaxItemKinds)</c>）的**每格**容量，跟原版
        /// 「矿物利用」（ID 3606）的等级绑定：
        ///   · 科技研究完成（Lv0）= 2 万；
        ///   · 之后每升 1 级 +3 万；
        ///   · Lv16 正好 20 000 + 30 000 × 16 = 500 000，封顶（= <see cref="MaxItemCount"/>）。
        ///
        /// 为什么按「每格」算而不是「整列合计」：右列 10 格一格一种矿，面板上玩家看到的就是
        /// 每格的「库存 / 容量」，门槛做在每格上才对得上眼睛看到的东西。
        /// 10 格合计：2 万 ×10 = 20 万 → 50 万 ×10 = 500 万。
        /// 若想改成「整列合计 50 万」，把 <see cref="AutoCapMax"/> 改成 50 000 即可，
        /// 曲线、封顶等级都不用动。
        /// </summary>
        public static int AutoCapBase = 20000;
        public static int AutoCapPerLevel = 30000;
        public const int AutoCapMax = 500000;
        /// <summary>
        /// 站内能量池上限。原版站点是 800 MJ，用户实测觉得太小（面板上「电池 701/800 MJ」
        /// 一格就满了，50 艘货船起两趟就空）—— 0.9.9 起提到 30 GJ。
        /// 注意它同时写进存档（StationComponent.energyMax），老存档要在运行时纠正一次。
        /// </summary>
        public static long MaxEnergyAcc = 30_000_000_000L;   // 30 GJ
        /// <summary>
        /// 星环（OrbitalRing）「超空间中继器」的判定线：它的 <c>DispatchSupplyShip</c> /
        /// <c>DispatchDemandShip</c> Prefix 写的是
        /// <c>if (station.energyMax != 12000000000) { 禁止翘曲 }</c> ——
        /// **精确等于** 12 GJ 才放行，30 GJ 和 1 GJ 一样被拦，没有「大于等于」的余地。
        /// 所以检测到星环时装它的线，用能量池深度换跨星系派船；没装就还是 30 GJ。
        /// 取值入口统一走 <see cref="OrbitalRingCompat.EnergyAcc"/>，不要再直接读本常量。
        /// </summary>
        public const long StarGateEnergyAcc = 12_000_000_000L;   // 12 GJ
        public const long WorkEnergyPerTick = 2_000_000L;
        public const long IdleEnergyPerTick = 100_000L;

        /// <summary>
        /// 【0.9.88】给物流留的电（J）：采矿最多把站内电池吃到**剩这么多**。
        ///
        /// <para>
        /// 原版派单硬卡能量：<c>InternalTickLocal</c> 要 <c>energy &gt; 800 000</c> 才起飞无人机，
        /// <c>DetermineDispatch</c> 要 <c>energy &gt; 6 000 000</c> 才派货船。本站采矿很吃电
        /// （9 台 × 26.46 MW ≈ 238 MW），地热只有 57 MW 时电池会被吃到 0 ——
        /// 日志里那句「电池只剩 0 MJ → 按 24% 限速出矿」就是这个状态。
        /// </para>
        /// <para>
        /// 后果不是「采得慢」，而是**一格货都运不出去**：站里明明有矿，无人机/货船
        /// 一架都起不来，玩家看到的就是「不发货」。所以采矿扣电时给物流留一条底线。
        /// 20 MJ ≈ 3 趟短途货船 / 20 多架次无人机，几十秒就能被地热补回来。
        /// </para>
        /// </summary>
        public static long LogiEnergyFloor = 20_000_000L;   // 20 MJ

        // ---- 地爆天星（全球清洗）----
        //
        // 站体被打到耐久见底时甩一发「全球清洗」：约 30 秒内从北极扫到南极，
        // 把地表的黑雾单位连同植被一起犁一遍，同时把站体耐久回满（这 15 GJ 里
        // 有一半是拿来修自己的）。
        //
        // 触发判据用**原版建筑耐久**：黑雾打建筑时，战斗系统会在
        // `EntityData.combatStatId` 上挂一条 `CombatStat`，
        // `hpMax = ModelProto.HpMax × (1 + history.globalHpEnhancement)`。
        // `combatStatId == 0` 表示这栋建筑从来没挨过打 —— 按满耐久算。
        // 这也是面板「耐久」一栏的数据源（见 StationPurge.Durability）。

        /// <summary>一次清洗的总代价（原版）：15 GJ。站内电池不够时从机甲核心能量里补。</summary>
        public const long PurgeEnergyCostVanilla = 15_000_000_000L;

        /// <summary>
        /// 装了星环（OrbitalRing）时的清洗代价：**10 GJ**。
        ///
        /// 星环把站内电池上限压到 12 GJ（它的星门判定要求 energyMax 精确等于 12 GJ，
        /// 见 <see cref="StarGateEnergyAcc"/>），15 GJ 的价码每次都要从机甲身上倒贴 3 GJ，
        /// 战斗中机甲电量本来就在掉，很容易凑不齐 → 底牌打不出来。
        /// 降到 10 GJ 后只需要站内电池就能付清，清洗完还剩约 2 GJ 继续供炮。
        /// （满池 12 GJ 时：付 10 GJ，剩 2 GJ ≈ 能再撑十几秒激光 + 电浆满载。）
        /// </summary>
        public const long PurgeEnergyCostOrbitalRing = 10_000_000_000L;

        /// <summary>
        /// 一次清洗的总代价：默认 15 GJ，检测到星环时 10 GJ。
        /// 唯一取值入口 —— 面板文案、能量校验、实际扣除三处都走这里，避免显示与实扣不一致。
        /// </summary>
        public static long PurgeEnergyCost
        {
            get
            {
                return ModCompat.HasOrbitalRing
                    ? PurgeEnergyCostOrbitalRing
                    : PurgeEnergyCostVanilla;
            }
        }

        /// <summary>站体耐久跌到这个比例（含）以下就自动触发。0.40 = 40%。</summary>
        public static float PurgeHpTrigger = 0.40f;

        /// <summary>两次清洗之间的冷却（秒）。手动和自动共用同一条冷却。</summary>
        public static float PurgeCooldown = 60f;

        /// <summary>
        /// 地毯轰炸持续帧数（60 fps 下 1800 帧 = 30 秒）。
        ///
        /// 【0.9.62】内部推进已改为**按秒累计**（<see cref="PurgeSeconds"/>），
        /// 这个帧数常量只保留给配置文案与旧日志用 —— 推进挂在 <c>GameMain.Update</c> 上，
        /// 帧率与游戏内倍速都不再影响总时长。
        /// </summary>
        public const int PurgeDuration = 1800;

        /// <summary>一次清洗的实际时长（秒）。唯一推进口径，来自 <see cref="PurgeDuration"/> / 60。</summary>
        public const float PurgeSeconds = PurgeDuration / 60f;

        /// <summary>
        /// 清洗途中站体所在行星离线超过这么久（秒，真实时间）就作废。
        ///
        /// 没有它的话：玩家开着清洗飞去别的星系、而那座站又永远不会再被加载，
        /// <c>_running</c> 会永久停在 true —— 之后再也不会自动触发，也不会给任何日志。
        /// </summary>
        public const float PurgeOfflineTimeout = 300f;

        /// <summary>每发炮弹的中心伤害。黑雾普通地面单位约 3~6 万血，一发清一片。</summary>
        public static int PurgeBombDamage = 200_000;

        /// <summary>满伤害半径（米）。</summary>
        public const float PurgeBlastInner = 14f;

        /// <summary>衰减到 0 的半径（米）。原版机枪炮弹约 20 m，这里放大到 34 m 才可能 30 秒盖满全球。</summary>
        public const float PurgeBlastOuter = 34f;

        /// <summary>伤害随距离的衰减指数（1 = 线性）。</summary>
        public const float PurgeBlastFalloff = 1.6f;

        /// <summary>命中特效组（原版 `SkillSystem.hitEffects` 的下标，18 = 炮弹爆炸）。</summary>
        public const int PurgeHitIndex = 18;

        /// <summary>次级命中特效（打在单位身上的小火花），17 = 通用弹着点。</summary>
        public const int PurgeMinorHitIndex = 17;

        // ================= 自动修复（0.9.65） =================

        /// <summary>
        /// 自动修复速率：每秒回复 **最大耐久的百分之几**。默认 2 = 50 秒从 0 修满。
        ///
        /// 为什么不按「点/秒」：站体 <c>hpMax</c> 来自 <c>ModelProto.HpMax × (1 + globalHpEnhancement)</c>，
        /// 会随存档的「建筑耐久」升级一起涨，写死点数会越到后期越没用。
        /// </summary>
        public const float RepairPercentPerSec = 2f;

        /// <summary>
        /// 修复 1% 耐久要花的电（MJ）。默认 10 → 修满一管电 = 1 GJ。
        ///
        /// 2%/s × 10 MJ = **20 MW**，与站体 200~400 MW 的供电量相比是个零头，
        /// 不会把采矿和炮塔的电抢光。
        /// </summary>
        public const float RepairEnergyPerPercentMj = 10f;

        /// <summary>
        /// 耐久跌到自动清洗线（40%）以下时，修复速度 ×2 —— 这对应「低于 40% 触发行星清洗**和**自动修复」。
        /// 代价按实际修出来的量算，所以提速只是让它在被打死之前追上伤害，不是白给。
        /// </summary>
        public const float RepairCriticalBoost = 2f;

        // ================= 电磁波干扰带（0.9.68 起「500/发 + 旋转电弧带」） =================

        // 半径**不在这里定义**：运行时直接取 StationTurrets.GroundRangeMeters，
        // 也就是基座激光的警戒防御圈（默认外壳 43 + 原版激光塔 40 = 83 m，地面按地表弧长量）。
        // 0.9.65 用的是「外壳 + 10 = 53 m」，与激光圈对不上 —— 玩家要求两者一致，0.9.66 统一。

        /// <summary>
        /// 【0.9.68】干扰带**每一次命中**的伤害。默认 500（≈ 1 发基座激光）。
        /// 0.9.65~0.9.67 是「2400 伤害/秒 持续灼烧」，玩家要求改成「一发一发、每发 500」。
        /// </summary>
        public const float EmpDamage = 500f;

        /// <summary>
        /// 【0.9.68】同一个目标两次命中之间的最短间隔（秒）。默认 0.45 → 单目标 ≈ 1111 伤害/s。
        /// 目标数多时各自独立计时，互不排队。
        /// </summary>
        public const float EmpShotInterval = 0.45f;

        /// <summary>
        /// 【0.9.69】被干扰到的敌人的**减速强度**（原版 <c>EnemyUnitComponent.disturbValue</c>）。
        /// 0.75 = 移动速度只剩 25%；0 = 不减速。范围 0~1（原版会留 0.05 的最低蠕速）。
        ///
        /// <para>
        /// 0.9.70 起默认值从 0.5 提到 <b>0.75</b>：原版干扰塔的 <c>disturbStrength</c> 来自
        /// <c>bulletDamage × turretDamageScale × magneticDamageScale × power × 0.01</c>，
        /// 实测接近满强度（敌人几乎定住）。0.5 在实机上「看不出在减速」。
        /// </para>
        /// </summary>
        public const float EmpSlow = 0.75f;

        /// <summary>
        /// 【0.9.68】扫描电弧臂的旋转角速度（度/秒）。默认 150 → 2.4 秒转一圈。
        /// 三条臂 120° 均布，所以看上去是「每 0.8 秒扫过同一方向一次」。
        /// </summary>
        public const float EmpSweepDegPerSec = 150f;

        /// <summary>
        /// 【0.9.68】扫描电弧臂数量：从外壳表面指向警戒圈边缘、绕塔轴匀速旋转。
        /// </summary>
        public const int EmpArms = 3;

        /// <summary>
        /// 干扰带输出时的满功率耗电（MW）。默认 30 → 每秒 30 MJ，从站内电池扣；圈内无敌人不耗电。
        /// 电池不够时**只停扣电、不停输出**（0.9.66 实机：采矿把电池抽干 → 干扰带一帧都打不出来）。
        /// </summary>
        public const float EmpEnergyMw = 30f;

        /// <summary>
        /// 一帧最多结算几个目标（伤害 + 减速）。
        /// 0.9.70 从 12 提到 48：12 条以外的那批黑雾既不挨打也不减速，
        /// 实机上就是「冲进来 20 个，只有前 12 个被电」。
        /// **电弧表现**另有上限 <see cref="EmpBeamMax"/>，不跟着一起涨。
        /// </summary>
        public const int EmpMaxTargets = 48;

        /// <summary>
        /// 同时挂几条「追敌电弧」的纯表现（0.9.70）。伤害/减速对所有 <see cref="EmpMaxTargets"/> 生效，
        /// 这里只限制看得见的光束数量 —— 20 条以上会糊成一片，看不出谁挨打。
        /// </summary>
        public const int EmpBeamMax = 12;

        public const float ShipDockY = BodyY + 24.6f * BodyScale;   // stationShipPos（= 主环中心高度）
        public const float DroneDockY = BodyY + 6.70f * BodyScale;   // stationDronePos = 运输机甲板顶面

        // ---- 低空运输机甲板（小货船出口，16 条朝外发射道）----
        public const float DroneDeckY = BodyY + 6.30f * BodyScale;
        public const float DroneDeckR = 12.20f;
        public const int DroneBays = 16;

        // ---- 底座 ⇄ 塔顶的「信息 / 物资」传输带 ----
        // 主光柱（中继站 eff 网格）只负责能量。用户要的「几条细能量带互相传送信息、
        // 也包括待运物资」是另一组：4 条细带绕主轴 90° 均布，从底座肩台升到站体底面，
        // 每条都带小货箱光点往上走。分布半径要避让主光柱的宽度
        // （源宽 5.0 m × 0.7023 ≈ 3.51 m，半宽 1.75），3.80 m 留出 1.3 m 空隙，
        // 四条带之间也不会互相压住。
        public const int SignalCount = 4;
        public const float SignalR = 3.80f;        // 分布半径
        public const float SignalY0 = 4.30f;       // 起点：二级平台上方
        public const float SignalY1 = BodyY + 1.60f; // 51.60：插进站体底面
        public const float SignalWidthScale = 0.34f; // 相对主光柱网格的横向缩放（→ 宽约 1.19 m）
        public const float SignalSpeed = 9.0f;     // 物资光点上行速度（m/s）
        public const float CargoScale = 0.26f;     // 货箱光点半径（m）
        public const float CargoPerBand = 2;       // 每条带上的货箱数量

        // ---- 激光炮塔（塔顶 6 块武器平台 × 3 座 + 基座 4 座，绕 Y 轴 360° 旋转）----
        // 基座那 4 座挂在 45° + 90°k 的外伸炮座上，避开 12 个辊道口与 12 个吸气钟；
        // 与塔顶共用同一份转塔网格，所以数量必须等于 station_model.py 里 TURRETS 的长度。
        public const int TurretCount = 22;
        public const float TurretTurnSpeed = 55f;    // 度/秒，空闲扫掠与转向目标的最大角速度
        public const float TurretSweepSpeed = 9f;    // 度/秒，无敌可打时的巡逻扫掠

        // 炮塔的「亮度补偿」。塔顶那 18 座在碟体阴影里、基座那 4 座在裙边阴影里，
        // 而主建筑靠 BatchRenderer 由游戏统一喂光照；炮塔是普通 MeshRenderer，
        // 只吃场景光 —— 纯 PBR 反照率在阴影下就是一片黑。这里给炮塔专用材质
        // 铺一层很弱的冷白自发光，把轮廓「托」出来，物理上相当于微光漆。
        public const float TurretHullBoost = 1.06f;     // hull 反照率放大
        public const float TurretDarkBoost = 1.85f;     // dark 反照率放大（原来 0.26 太黑）
        public const float TurretWeaponBoost = 2.10f;   // weapon 反照率放大（新模型大量用它，原 1.45 仍偏黑）
        public const float TurretHullGlow = 0.62f;      // hull 自发光强度
        public const float TurretDarkGlow = 0.44f;      // dark 自发光强度
        public const float TurretWeaponGlow = 0.44f;    // weapon 自发光强度
        public const float TurretWarnGlow = 2.60f;      // 炮口琥珀镜片自发光

        // ---- 0.9.21：炮塔「在游戏里是黑的」的根治参数 ----
        // 0.8.0 只提亮了反照率、加了 0.30 的自发光，实机仍然是黑的，说明「黑」
        // 不是反照率不够，而是**光照这条路径本身没吃到东西**：
        //   · _MS_Tex 里 hull 那个取色点的金属度是满的（R=255）→ 纯金属面在
        //     没有反射探针的普通 MeshRenderer 上只剩镜面高光，漫反射项为 0；
        //   · 炮塔又是一直待在碟体/裙边的投影里，连高光都少；
        //   · 自发光 0.30 × 暗色贴图 ≈ 0.15，托不住。
        // 所以 0.9.21 改成「哑光 + 自发光托底 + 不接收阴影」三件套 ——
        // 金属度乘子归零（漫反射重新占主导），自发光翻倍，并且让炮塔不再接收
        // 站体的投影。这样无论太阳在哪个角度、玩家站在哪一侧，都不可能再是黑的。
        public const float TurretMetallicScale = 0.00f; // _MetallicMultiplier：0 = 纯漫反射
        public const float TurretSmoothScale = 0.55f;   // _SmoothMultiplier：留一点高光，别成塑料
        public const float TurretAlbedoScale = 1.10f;   // _AlbedoMultiplier 追加提亮

        // ---- 【0.9.63】站体（基座 / 塔身 / 碟体）改由普通 MeshRenderer 画 ----
        // 站体不再走原版 GPU 实例化（那条路径的实例矩阵 / LOD 剔除依赖开局一次性快照，
        // 运行时注册的模型会被整块漏掉），改用普通 MeshRenderer。
        // 【0.9.72】材质**不再套炮塔那套「提亮托底」口径**：站体体积大、能晒到太阳，
        // 照搬炮塔的「金属度归零 + 反照率提亮 + 自发光托底」只会让它变成偏灰偏亮的塑料块，
        // 和之前正常版本对不上。现在只关 instancing / Verta，颜色一律保持 prefab 原值。
        // （原 BodyMetallicScale / BodySmoothScale / BodyAlbedoScale / BodyGlowFloor 已删除。）

        // ---- 炮塔实战参数（0.9.13 / 0.9.24 分家）----
        // 基座 4 座照「高频激光塔」：对地，射程短、伤害中等、连发快，射线是连续激光；
        // 塔顶 18 座照「磁化电浆炮」：只打空中/太空目标，射程远、单发重、间隔长，弹丸是电浆炮。
        public const bool TurretCombat = true;
        // 【0.9.40】监控范围（玩家口中的「只有黑雾进圈才开打」就是这两条）：
        // 目标每 0.35 s 扫一次，超出对应圈的直接不进候选表 —— 基座激光塔不打圈外
        // 的地面黑雾，塔顶电浆炮不打射程外的空中/太空目标。
        //
        // 【0.9.47】这三个数**都只是兜底**：运行时由 StationTurrets.EnsureRanges() 直接读
        // 原版 prefab（基座 = 高频激光塔的 turretMaxAttackRange，塔顶对空 = 磁化电浆炮的
        // turretMaxAttackRange，太空 = 同一 prefab 的 turretSpaceAttackRange），
        // 再按 TurretRangeScale 放大站体口径。真值看启动日志「炮塔警戒范围: …」。
        public const float TurretRange = 83f;           // 兜底：基座激光对地监控范围（= 外壳 43 + 原版 40，m）
        /// <summary>
        /// 【0.9.48】站体外壳半径（= 护盾罩半径，见 <see cref="ShieldRadius"/>）。
        ///
        /// 基座激光的警戒圈要从**外壳**往外量，不是从站体轴线（球心投影）量：
        /// 原版高频激光塔的 40 m 是「炮塔 → 圈边」的距离，本站 4 座激光装在这个外壳上，
        /// 所以地面圈 = 43 + 40 = **83 m**。
        /// 0.9.40~0.9.47 写的是 40 × 3.5 = 140 m，那是从轴线量的，等于外墙再往外 97 m ——
        /// 在半径 200 m 的行星上已经越过地平线（切平面下 47 m），所以看着「敌人还老远就开火」。
        /// </summary>
        public const float TurretHullRadius = 43f;
        /// <summary>
        /// 【0.9.47】警戒圈的「站体缩放系数」——**只用于塔顶对空**（太空射程不缩放）。
        ///
        /// 原版磁化电浆炮对空 140 m，×3.5 = 490 m。基座对地不走这个系数了（见
        /// <see cref="TurretHullRadius"/>：从外壳量 40 m 才是原版手感）。
        /// </summary>
        public static float TurretRangeScale = 3.5f;
        /// <summary>
        /// 【0.9.47】兜底：塔顶电浆炮的**对空**（行星本地目标）监控范围 = 140 × 3.5。
        ///
        /// 之前这里没有独立常量 —— 对空直接借用了下面的太空射程 6500 m，结果在半径
        /// 200 m 的行星上等于「整个空域无差别锁定」。原版对行星本地目标用的是
        /// <c>turretMaxAttackRange</c>，太空目标才用 <c>turretSpaceAttackRange</c>。
        /// </summary>
        public const float TurretRangeAir = 490f;
        // 【0.9.45】玩家选定「方案 B」：两处基础伤害同时翻倍。
        //   基座激光 160 → 320，间隔 0.22 → 0.18（4 座合计 DPS 5818 → 14222）。
        //   当时基座还是纯电武器、不占站内电池；**0.9.46 起改为吃站内电量**
        //   （初始 15 MJ/发，0.9.61 起 18 MJ/发，见 C.LaserShotEnergy），所以「白打」这条从那时起不再成立。
        //   实际单发仍要乘 history.energyDamageScale（能量武器伤害升级）。
        // 【0.9.60/0.9.61】玩家要求再提一档：**320 → 520**（+62.5%），间隔 0.18 s 不变；
        //   同批把电费 15 → 18 MJ/发（+20%）。
        //   基础口径 4 座合计 DPS 7,111 → 11,556；当前存档 ×2.00 → 单发 1040 / DPS 22,222。
        //   **不是纯加强**：满速功耗 333 → 400 MW，同样一块电池的持续作战时长降为 83%（15/18），
        //   但每秒伤害提高 62.5%，净收益仍为正（能量效率 21.3 → 28.9 伤害/MW，详见 C.LaserShotEnergy）。
        public static int TurretDamage = 520;            // 对地单发伤害（基础值，再 × energyDamageScale）
        public static float TurretFireInterval = 0.18f;  // 对地射击间隔（s）
        /// <summary>
        /// 塔顶电浆炮的太空监控范围，**只作为读不到原版数据时的兜底**：
        /// 运行时由 <c>StationTurrets.SpaceRange()</c> 直接读原版磁化电浆炮 prefab 的
        /// <c>turretSpaceAttackRange</c>（0.10.35 = 6500 m），与原版
        /// <c>TurretComponent.Search_Plasma / CheckTargetValidBeforeShoot</c> 同一口径。
        ///
        /// 0.9.40 这里写的是 600 m —— 只有原版射程的 1/10。黑雾舰队在行星轨道上
        /// 1000~6000 m 就开始对地轰炸（<c>EnemyUnitComponent</c> 的轨道炮击），
        /// 600 m 的圈永远够不到，实机表现就是「塔顶武器完全不会攻击太空黑雾」。
        /// </summary>
        public const float TurretRangeSpace = 6500f;
        // 【0.9.45】方案 B：电浆炮基础单发 900 → 1800（当前存档 ×2.00 → 实发 3600）。
        //   射速（1.10 s）刻意**不动**：塔顶是「按功率降速」的，提高射速只会更快把
        //   站内电池抽干、实际 DPS 反而不涨；提单发才是这个模型下唯一有效的加强。
        //   代价见 C.PlasmaShotEnergy —— 每发能耗同步翻倍（10 → 20 MJ）。
        public static int TurretDamageSpace = 1800;      // 电浆炮单发伤害（基础值，再 × energyDamageScale）
        public static float TurretFireIntervalSpace = 1.10f;
        /// <summary>
        /// 【0.9.24】「打不动就放」：同一目标连续开火这么多秒还没击毁，判定为打不动的
        /// （无敌单位 / 护盾里 / 别的 mod 的怪），拉黑 <see cref="TurretGiveUpHold"/> 秒换目标。
        /// 上限：0.9.60 起基座单发 520 / 间隔 0.18 s，8 s 内一座能打 44 发 ≈ 22,880 伤害，
        /// 足够打死普通黑雾兵，又不会死磕（旧口径 0.9.45 的 320 对应 14,080，已过时）。
        /// </summary>
        public const float TurretGiveUpSeconds = 8f;
        public const float TurretGiveUpHold = 6f;

        // ---- 0.9.46：基座激光也吃站内电量（原 15 MJ/发，0.9.61 起 18 MJ/发）----
        // 玩家要求：「基座激光每发能耗 15，需要吃站内电量」。
        // 之前基座是白打的（原版高频激光塔靠建筑自身供电，不占站内电池），
        // 0.9.45 伤害翻倍之后它成了纯收益，这次把电费补上，两条武器线才同一本账。
        //
        // 【代价必须先看清】4 座 × 1/0.18 s = 22.2 发/s × 15 MJ ≈ **333 MW**，
        // 和塔顶电浆炮的 327 MW 合起来满速要 **660 MW** —— 这已经是一整颗戴森球的量级。
        // 实机上（82 MW 的站）基座只能打到约 5.5 发/s（DPS 3,520），
        // 比 0.9.45「不吃电、14,222 DPS」明显更弱，这是玩家明确要的取舍。
        // 想兼顾就调小这个常数：5 MJ/发 → 111 MW（满速 DPS 降到 3,520 但供电轻松），
        // 3 MJ/发 → 67 MW。
        //
        // 【0.9.61】单发 320 → 520 之后，玩家要求电费也跟上：15 → **18 MJ/发**（+20%）。
        //   22.2 发/s × 18 MJ ≈ **400 MW**；加塔顶 327 MW，合计满速 **727 MW**。
        //   用意是「单发更疼，但不是白送」：能量效率从 0.9.60 的 34.7 降到 **28.9 伤害/MW**
        //   （0.9.45 的 320/15 MJ 时是 21.3），仍比 0.9.60 之前高约 35%。
        //   只提 20% 而不按单发比例提 62.5%（≈24.4 MJ）的原因：实际供电多在 160 MW 左右，
        //   按比例提会把发数压到 6.7 发/s，实际 DPS 反而与 0.9.60 持平，等于白改。
        public static long LaserShotEnergy = 18_000_000L;

        // ---- 0.9.25：电浆炮「上子弹」= 塔顶电力 ----
        // 原版磁化电浆炮本来就不吃实体弹药（DSP 全系炮塔都是能量武器），所以塔顶这 18 座
        // 也不该让玩家去找弹链；但它必须**真的要能量**，否则「怎么上子弹」这个问题永远
        // 没有答案。这里按发扣站内电池（StationComponent.energy，和货船起飞同一个池子）。
        //
        // 【0.9.30】用户实测后要求「电浆弹能耗太低了，改成 10 MJ/发」：
        //   18 座满速 = 16.4 发/s × 10 MJ ≈ **164 MW**，单靠地热（6 MW）只能零星开火，
        //   必须接电网（120 MW 充电上限 + 电池缓冲）或靠第 10 格的核聚变发电机补足 ——
        //   这正是玩家想要的「电浆炮是重武器、烧电」的读感。
        //   面板武器行会直接写「弹10MJ」，日志「塔顶供电: …」会算出当前功率够几发/s。
        //
        // 【0.9.45】方案 B 的配套：单发伤害 900 → 1800（翻倍），每发能耗同步 10 → **20 MJ**，
        //   也就是「每 MJ 换多少伤害」这条比值保持不变 —— 强化的代价就是烧电。
        //   代价要说清楚：18 座满速从 163.6 MW 涨到 **327.3 MW**。
        //   好消息是**打母巢反而更划算**了：DamageObject 对母巢舰队是「每发固定减伤
        //   巢等级×50」，发数越少被扣的总额越少 ——
        //     旧：8.2 发/s × (1800−500) ≈ 10,660 DPS
        //     新：4.1 发/s × (3600−500) ≈ 12,710 DPS（同样 82 MW 供电，+19%）
        //   坏消息是打**小目标**会变慢：一发 3600 秒杀 800 血的小兵，剩下的 2800 是纯浪费，
        //   而发数只有原来一半。所以「想清小兵」请靠基座激光（0.9.60 已提到 520/0.18s），
        //   塔顶的定位就是重炮：打太空舰队、打母巢。
        public static long PlasmaShotEnergy = 20_000_000L;

        // ---- 0.9.30：第 10 格 = 核电燃料格（氘核燃料棒 → 发电）----
        // 用户要求：「左列最后一个（第 10 个）卡槽做成核电发电机，只需要请求氘核燃料棒来发电」。
        //
        // 做法：把第 10 格（storage[9]）固定成氘核燃料棒的**需求**槽 —— 别的站/运输机会
        // 自动把它送来（本地无人机 + 星际运输船都认），塔顶电浆炮与站内电池直接吃这份电。
        // 燃料热值取原版 ItemProto.HeatValue（氘核燃料棒 = 600 MJ），**能量守恒**：
        // 一根棒能发多少电是固定的，输出功率越高、烧得越快（时长为 热值 ÷ 功率）。
        //
        // 【0.9.36】输出从 15 MW 提到 **100 MW**（玩家先要 80、再改 100）。
        // 参考量级：塔顶 18 座电浆炮满速需 163.6 MW、单发电浆弹 10 MJ，
        // 15 MW 只够约 1.5 发/s；100 MW 能到约 10 发/s，单棒塔终于有「重武器」的读感。
        // 代价是烧得快：氘棒 6 s / 反物质棒 72 s / 奇异湮灭棒 720 s，一格 100 根
        // 在 100 MW 下分别撑 10 分钟 / 2 小时 / 20 小时 —— 靠物流自动补货。
        // 【0.9.45】单发能耗翻到 20 MJ 之后，100 MW 只够 5 发/s（18 座满速需 327 MW），
        // 单棒塔从「接近满速」退回「半速」—— 这是方案 B 的直接代价，要满速就得
        // 电网 120 MW 上限叠满 + 地热 + 核电三路一起上，或者多建几座塔分散。
        public const int FuelSlot = ManualSlots - 1;     // 9 = 面板左列第 10 格
        public const int FuelSlotMax = 100;              // 一格存 100 根（氘棒约 10 分钟满功率）

        // 【0.9.50】核电输出改成「跟矿物利用等级走」：
        //   基础 100 MW；矿物利用每满 3 级 +200 MW（Lv3 = 300、Lv6 = 500、Lv9 = 700 …）。
        //   公式：PowerMw = 基础 + 200 × ⌊等级 / 3⌋
        // 仍然遵守能量守恒：功率越高、同一根棒烧得越快（时长 = 热值 ÷ 功率），
        // 所以这不是「白拿电」，只是把一格燃料的放电速度提上去 ——
        // 后期塔顶 18 座电浆炮满速要 327 MW，光靠电网 120 MW 早就顶不住，
        // 必须让核电跟着科技一起长大。
        /// <summary>核电基础输出（MW）= 矿物利用 Lv0~2 时的功率。</summary>
        public static float FusionPowerBaseMw = 100f;
        /// <summary>每满 <see cref="FusionPowerStepLevels"/> 级矿物利用，核电 +这么多 MW。</summary>
        public static float FusionPowerStepMw = 200f;
        /// <summary>核电提档所需的矿物利用级数（3 级一档）。</summary>
        public const int FusionPowerStepLevels = 3;
        /// <summary>读不到 ItemProto.HeatValue 时的兜底热值（氘核燃料棒 600 MJ）。</summary>
        public const long FallbackRodHeat = 600_000_000L;

        // ---- 0.9.38：炮塔伤害绑定原版「能量武器伤害」升级 ----
        // 【为什么不再自造绑定】0.9.25~0.9.37 是「每级矿物利用 +5% 电磁武器」——
        // 那是凭空加的第五条效果，科技页上并没有这条说明，玩家也无从对照。
        //
        // 玩家要求改绑「科技 → 升级 → 能量武器伤害（每级 +10%）」。这条是原版真科技：
        // 原版 TurretComponent 里三处开火都是这个口径 ——
        //   · Shoot_Laser       `100 × turretDamageScale × combatUpgradeData.energyDamageScale`
        //   · Shoot_Plasma      同上
        //   · Shoot_LocalPlasma 同上
        // 也就是「高频激光塔」和「磁化电浆炮」在**原版里就是同一档能量武器伤害**，
        // 所以本站的激光塔与电浆炮一起吃这个倍率，不需要再分家。
        //
        // 取值方式和 0.9.18 的 miningSpeedScale 完全一致：直接读存档累计值
        // `GameMain.history.energyDamageScale`（UnlockTechFunction case 62 每级 += 0.1），
        // 换存档 / 别的 mod 改等级都自动跟随，本站不再保存任何等级副本。
        /// <summary>能量武器倍率的安全上限（只为防 int 溢出，正常科技远到不了）。</summary>
        public const float WeaponMulMax = 100f;

        // ---- 0.9.24：塔顶 18 座换成原版「磁化电浆炮」的炮 ----
        // 模型不是自己拼的，而是运行时从 LDB 里按名字找原版预制体
        // （<see cref="PlasmaModelName"/>），只取它 lod0 的 5 块网格 +
        // 原版贴图（反照率 / 法线 / MS / 自发光掩码），shader 换成我们已经
        // 验证过的 PBR Standard —— 原版那份 `PBR Turret Plasma` 的俯仰/偏航
        // 是**顶点着色器按 _Pivot 转的**，直接拿来放在普通 MeshRenderer 上会
        // 读不到实例数据，所以必须脱掉那层。
        public const string PlasmaModelName = "turret-plasma";
        /// <summary>原版炮塔总高 8.32 m、底座直径 11.26 m，缩到 0.26 倍 = 高 2.16 m / 底 2.93 m。</summary>
        public const float PlasmaScale = 0.26f;
        /// <summary>模型原点比底座低 0.60 m，缩放后要抬起来才坐在平台上。</summary>
        public const float PlasmaLift = 0.156f;
        /// <summary>
        /// 俯仰枢轴，**模型原始坐标**（缩放挂在模板根节点上，所以子节点一律用模型单位）。
        /// 取自原版材质里的 `_Pivot = (0, 5.865, −0.850)` —— 原版 shader 就是绕这个点转炮身的。
        /// </summary>
        public const float PlasmaPivotY = 5.865f;
        public const float PlasmaPivotZ = -0.850f;
        /// <summary>
        /// 炮口相对俯仰枢轴的位置（模型单位）：炮口在 (0, 6.615, −5.634)，
        /// 减掉枢轴 = (0, 0.750, −4.784)。
        /// </summary>
        public const float PlasmaMuzzleY = 0.750f;
        public const float PlasmaMuzzleZ = -4.784f;
        /// <summary>塔顶前 18 个挂点是电浆炮，基座 4 座留给激光。</summary>
        public const int PlasmaTopCount = 18;
        /// <summary>
        /// 「空中目标」的高度兜底：高出地面多少米算天上的敌人。
        /// 主判据是原版的 <c>TurretComponent.IsAirEnemy()</c>（protoId 8129 / 8130，
        /// 黑雾的飞行单位）；这条只是给别的 mod 的飞行单位兜底 —— 取 95 m，
        /// 正好在站顶（约 75 m）之上，站在甲板上的东西不会被误判成空中。
        /// 行星敌人池里 `isSpace` 恒为 false（真正的星区单位在 SpaceSector 池里，
        /// 坐标是星区尺度，走的是太空战斗子系统，本 mod 不介入）。
        /// </summary>
        public const float PlasmaAirHeight = 95f;
        // ---- 0.9.23 射线改用原版高频激光塔 ----
        // 光束的网格 / 材质 / 流光动画 / 命中火花，全部由原版
        // `skillSystem.turretLaserContinuous` 负责（见 StationTurrets.LaserAim），
        // 所以这里不再有「束宽 / 三层颜色 / 持续时长 / 闪光缩放」这些参数 ——
        // 0.9.20~0.9.22 那套自制特效已整体删除。
        //
        // 炮口在转塔局部坐标系里的位置仍然要用：原版射线需要一段精确的起点，
        // 取 StationTurretGeometry 的中管口（主筒轴线 Y=0.95、中管抬高 +0.12、管口 z=3.30）。
        public const float TurretMuzzleY = 1.07f;
        public const float TurretMuzzleZ = 3.30f;
        /// <summary>
        /// 【0.9.25】三根炮管 → 三条射线。坐标是转塔局部单位（米），来自
        /// tools/station_model.py 的 `_barrel()` 三根管的终点：
        ///   · 中管：(0, Y+0.12, 3.30)（Y = 0.95，即上面的 1.07 / 3.30）；
        ///   · 左管：(-0.92, Y-0.44, 3.10)；
        ///   · 右管：(+0.92, Y-0.44, 3.10)。
        /// 管口还有 0.012 的薄框，这里取到 3.31 / 3.11，让射线起点稍微探出管口，
        /// 不会在炮口内部闪一条短线。
        /// </summary>
        public static readonly Vector3[] TurretMuzzles =
        {
            new Vector3(0f, TurretMuzzleY, TurretMuzzleZ),
            new Vector3(-0.92f, 0.51f, 3.112f),
            new Vector3(0.92f, 0.51f, 3.112f),
        };

        // ---- 中央护盾（原版行星护盾样式的半球能量罩）----
        // 塔顶放大到 1.18 后顶面 88.2 m，底圈在 BodyY=50，半径必须 ≥ 38.2 才包得住。
        // 0.9.39：碟顶核心塔加了一根天线，塔顶从局部 32.4 长到 34.96
        // （世界 50 + 34.96×1.18 = 91.3），40 m 的罩顶正好 90.0 —— 信标球会从罩顶戳出去。
        // 罩子是按「半球底圈在 BodyY、半径 R」算的，加 3 m 在 40 m 的球上根本看不出来，
        // 但能把天线整个包回罩内，所以 R 从 40 提到 43（罩顶 93.0）。
        public const float ShieldRadius = 43.00f;
        public const float ShieldBaseY = BodyY;      // 半球底圈高度 = 站体底部（不再是地面）
        public const int ShieldSeg = 48;
        public const int ShieldRings = 16;
        public const int ShieldLatLines = 9;
        public const float ShieldPulse = 0.55f;      // 罩面呼吸幅度

        // ---- 科技树 ----
        /// <summary>
        /// mod 科技 ID。**必须 &lt; 2000**：原版 <c>TechProto.page => ID >= 2000 ? 1 : 0</c>，
        /// 大于等于 2000 会被排到「升级」那一页（graphGroup1），主科技树上根本看不到，
        /// 也画不出到前置科技的那条连线 —— 0.9.13 用的 3996 就是这个毛病。
        /// 运行时 <see cref="Protos.RegisterTech"/> 会先挑一个空号（1900~1999），避让其它 mod。
        /// </summary>
        public static int TechId = 1997;
        /// <summary>可用的科技 ID 区间（含端点）。EnergyHub 用了 1999。</summary>
        public const int TechIdMin = 1900;
        public const int TechIdMax = 1999;
        /// <summary>
        /// 原版科技条数（0.10.35 实测 143）。用来判断「科技表里有没有别人加的科技」：
        /// 只有原版 + 本站这一条时，<c>Protos.ResolveTechLayout</c> 那一遍跨 MOD 防撞完全没必要跑
        /// —— 没装任何加科技的 MOD 时直接跳过，不做无意义的全表扫描。
        /// </summary>
        public const int VanillaTechCount = 143;

        /// <summary>
        /// 本站科技的研究成本（0.9.58 重定）。
        /// <para>
        /// 原版科技的成本是「hash 需求」+「每 hash 消耗多少点矩阵」两个数一起定的：
        /// <c>每种材料数量 = HashNeeded × ItemPoints / 3600</c>，而研究站上传速度固定
        /// 60 hash/s（<c>labResearchSpeed × 60 × techSpeed</c>，默认 techSpeed=1）。
        /// 所以 <c>ItemPoints</c> 决定「矩阵值多少钱」，<c>HashNeeded</c> 决定「研究多久」，
        /// 两者不能各按各的意愿填 —— 0.9.19 就是只盯着「材料要 2400 个」，取了
        /// ItemPoints=2400，结果每个矩阵只值 1.5 hash（原版 30~720），连带三个毛病：
        /// ① 研究站开工门槛 <c>matrixServed[i] ≥ ItemPoints[i]</c> 变成每种 2400 个，
        ///    没攒够就显示「矩阵不足」、速度 0（原版门槛只有 10~120 个）；
        /// ② 满速消耗 <c>ItemPoints/3600 × 60</c> = 40 个/s/种，超过 MK3 传送带 30/s，
        ///    边研究边掉库存，掉到门槛以下又停摆；
        /// ③ 科技节点显示「算力 60/s · 剩余 3600 哈希」= 1 分钟，但实际要喂 7200 个矩阵，
        ///    材料量是同阶段原版科技（1606：1200 个/种）的 6 倍，比例差 240 倍。
        /// </para>
        /// <para>
        /// 现在按原版口径：ItemPoints=20/10/10（电磁多耗，能量/结构少耗，同 1604 的 [25,15] 思路），
        /// HashNeeded=36000（原版有 8 条科技用这个值）→ 电磁 200 + 能量 100 + 结构 100，
        /// 单站 10 分钟，门槛 20/10/10 个，消耗 0.33/0.17/0.17 个/s，一条带就够喂。
        /// </para>
        /// </summary>
        public const long TechHashNeeded = 36000L;
        /// <summary>每种矩阵的「点数」。材料数量 = TechHashNeeded × 本值 / 3600。与 Items 一一对应。</summary>
        public static readonly int[] TechItemPoints = { 20, 10, 10 };

        /// <summary>
        /// 科技树格距：原版与创世之书**都是 4**。统计 143 条原版坐标，相邻前置/后继的位移是
        /// (4,0) 92 次、(4,±4) 44 次、(4,±8) 9 次，没有一个是 2。节点卡宽 ≈456 px、行高 ≈192 px，
        /// 原版连线长度算的是 <c>目标.x − (前置右边 + 140)</c>，格距不足 4 会算成负数（线消失）。
        /// </summary>
        public const int TechGridStep = 4;

        /// <summary>
        /// 创世之书布局下，同行最多往外扫几格找空位（4×16 = 64 单位）。
        /// 原版树是稀疏的，同行 ±8 格（0.9.16 的 8 步）就够；创世之书把整棵树重排成**密排网格**
        /// （实测一行连着排十几个节点，x 从 5 排到 57），±8 格经常整段都是别人的节点。
        /// </summary>
        public const int TechRowScanMax = 16;

        /// <summary>
        /// 创世之书布局下，同行实在挤不下时最多换几行（4×8 = 32 单位）。
        /// 跨行节点原版不画流程线（<c>UITechNode.UpdateConnDynamic</c> 只认同行），
        /// 所以这是「宁可不画线也别重叠」的最后手段，日志里会明确说明。
        /// </summary>
        public const int TechRowFallbackMax = 8;

        /// <summary>
        /// 原版「矿物利用」升级科技 ID（TechProto.INFINITE_MINE_TECH_ID）。
        /// 我们的钻孔直接读存档里的三个累计值（miningSpeedScale / miningCostRate / enemyDropScale），
        /// 每级等于：采矿速度 +10%、每次作业消耗 -6%（连乘 0.94^Lv）。
        /// </summary>
        public const int MineralTechId = 3606;

        /// <summary>
        /// 【0.9.55】原版「升级 → 能量武器伤害」的**每级加成表**（下标 0 = Lv1）。
        ///
        /// 这条科技不是「每级 +10%」的等额累加，原版给的是阶梯值：
        /// <code>
        ///   Lv1 +10%（合计 110%）
        ///   Lv2 +10%（合计 120%）
        ///   Lv3 +20%（合计 140%）
        ///   Lv4 +30%（合计 170%）
        ///   Lv5 +30%（合计 200%）
        ///   Lv6 及以后 每级 +20%（220% / 240% / …）
        /// </code>
        /// 0.9.38~0.9.54 本站直接拿存档累计值 <c>history.energyDamageScale</c> 当倍率、
        /// 再用「(倍率 − 1) ÷ 每级加成」反推等级 —— 那套算法只在「每级等额」时成立，
        /// 遇到这条阶梯科技就会两头都错：面板写的等级和升级页对不上，
        /// 面板/实际伤害的百分比也不符合上表（玩家实测 Lv3 却是 +60%）。
        ///
        /// 现在等级和加成**都按这张表算**：等级决定加成，加成反推等级，
        /// 面板上的「能量 Lv N +X%」和打出去的伤害永远同一个数。
        /// 存档累计值只保留做交叉校验（倍率与表对不上时写一行警告，见 MiningTech）。
        /// </summary>
        public static readonly float[] EnergyWeaponSteps = { 0.10f, 0.10f, 0.20f, 0.30f, 0.30f, 0.20f };

        /// <summary>兜底公式用的每级系数（正常路径读存档，不经过这里）。</summary>
        public const float MineTechSpeedPer = 0.10f;
        public const float MineTechCostPer = 0.06f;
        /// <summary>
        /// 【已废弃，0.9.18 起不再使用】原版消耗倍率没有 5% 下限，
        /// 它一路连乘到 3.4E-11 以下才归零，所以本站也不再压下限。
        /// </summary>
        public const float MineTechCostMin = 0.05f;

        // ---- 本地化 key ----
        public const string LTechName = "LogisticsHub.Tech.Name";
        public const string LTechDesc = "LogisticsHub.Tech.Desc";
        public const string LTechConclusion = "LogisticsHub.Tech.Conclusion";
        public const string LItemName = "LogisticsHub.Item.Name";
        public const string LItemDesc = "LogisticsHub.Item.Desc";
        public const string LRecipeName = "LogisticsHub.Recipe.Name";
        public const string LRecipeDesc = "LogisticsHub.Recipe.Desc";

        // ---- 配方（按名字在 LDB 就绪后反查，避免硬编码 id）----
        // 注意：原版中文名是「星际物流运输站」，之前写成「星际物流站」导致反查失败、配方退化成占位材料
        public const string RecipeItemName1 = "星际物流运输站";
        public const int RecipeItemCount1 = 2;
        public const string RecipeItemName2 = "处理器";
        public const int RecipeItemCount2 = 20;
        public const string RecipeItemName3 = "钛合金";
        public const int RecipeItemCount3 = 40;
        public const string RecipeItemName4 = "空间翘曲器";
        public const int RecipeItemCount4 = 2;
        public const int RecipeTimeSpend = 600;  // 帧，10 秒
    }
}
