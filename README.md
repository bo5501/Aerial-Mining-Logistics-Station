# 空中采矿机物流运输站 · Aerial Mining Logistics Station

> 一座建在行星轨道层上的超大型物流枢纽：底座钻孔直接开采脚下的星球，50 个泊位停靠星际货船，
> 22 座炮塔与半球护盾负责防御，底座的地热井自己发电。
>
> A station-grade logistics hub that also mines the planet it stands on. 12 belt ports,
> 50 vessel berths, 22 turrets, a half-sphere shield, and geothermal wells under the base.
>
> **源码 / Source：** <https://github.com/bo5501/Aerial-Mining-Logistics-Station>

---

## 这个 Mod 加了什么

**一座建筑，替代「物流塔 + 采矿机 + 地热发电机 + 防御塔」四件套。**

- **12 个传送带接口**：绕基座 12 边形每条边的中心各 1 个，径向朝外，传送带直接插进裙边套筒。
- **50 个星际泊位**：碟形站体外面套一圈双层停靠环，上下各 25 个，间距 6.3 m；
  每站 **50 艘星际货船 + 200 架物流运输机**（原版塔是 10 船 / 100 机）。
- **22 座激光炮塔**：碟顶 18 座（电浆炮，基础单发 **1800** / 1.1 s / 每发 **20 MJ**）+
  基座 4 座（激光，基础单发 **320** / 0.18 s / 每发 **15 MJ**），
  全部带三叉重炮模型与开火特效（能量束 + 炮口闪光）。
  实际单发 = 基础值 × 原版「能量武器伤害」倍率（当前存档 ×2.00 → 电浆 3600 / 激光 640）。
  **两路都吃站内电量**：满速功耗 = 塔顶 327 MW + 基座 333 MW = 660 MW，
  供电不足时按功率降速（日志里会算出「够几发/s」）。
  **监控范围**：黑雾只有进入对应范围才会被锁定攻击，全部按原版对应炮塔的口径算。
  基座 = 外壳 43 m + **高频激光塔**的对地 40 m = **83 m**（沿**地表弧长**量：行星半径只有
  200 m，140 m 的地面距离就已经越过地平线了，所以不能再按「轴线到目标」的直线量）；
  碟顶 = **磁化电浆炮**的对空 140 m × 3.5 = **490 m**（按直线距离量）；
  太空中的黑雾舰队用同一座炮的**太空射程 6500 m**（不缩放）。
  真实数值每次启动都会写进日志（`炮塔警戒范围: …`）。
  碟顶**只打空中目标，不打地面**；空中目标还必须在站址天顶以上（不隔行星开火）。
  地面目标必须在地平线以上（不会隔着球面开火、光柱也不会穿地）。
  碟顶电浆炮同样能打**太空中的黑雾舰队**（原版磁化电浆炮同一套目标换算与伤害分发）。
  中继站默认不打（打它会拉满母巢威胁），可在 `BepInEx/config/com.psd.logisticshub.cfg`
  的 `Turret → AttackRelay` 打开。
  伤害吃原版 **升级 → 能量武器伤害**（每级 +10%），与游戏里其他炮塔同一口径；
  嫌不够强可调 `Turret → DamageMul`（默认 1.0，只加伤害不加耗电）。
- **43 m 半球能量护盾**：罩住整个碟形站体，样式照原版行星护盾。
- **底座钻孔**：裙边钻齿咬进地面，钻出 **6 口地脉井**（碎石环 + 井口法兰 + 井底熔岩），
  **24 条熔岩裂缝**从基座往外辐射，三根抽取管把地热抽回基座。
- **地热发电**：底座就是一台地热机组，功率 **10 MW × 地热强度**，取法与采样点与原版地热发电机一致，
  直接充进站内电池 —— 建在热的地方不接电缆也能自己转。
  再乘「矿物利用」倍率（每级 +15%，最高 ×4）：满强度 3.0 时 Lv0 = **30 MW**、Lv20 = **120 MW**。
- **全资源自动采集**：钻孔扫描本星球的 **矿脉 / 原油油渗 / 海洋（水、硫酸）**，
  自动占满 10 格采矿仓储并开始供应，站体窗口右侧那列就是「还剩多少 / 已存多少」。
- **采矿按「台」计**：1 台 = 原版 **大型采矿机拉到 300%** 并覆盖 12 条矿脉（2 160 个/min）。
  本站基准 **3 台**（满强度地热 = 6 480 个/min），**「矿物利用」每升一级 +1 台**；
  每台耗电 **26.46 MW**，从站内电池扣（电网 / 地热 / 核电往同一个池子补），
  电量不足时按比例降速而不是停产。面板钻孔行显示 `N 个/1s · N台 · N MW`。
- **20 卡槽 × 50 万**：原版站体窗口里，左边 10 格留给你自己配货，右边 10 格给自动采矿，互不打架。
- **第 10 格是燃料格**：手拿 **氘核燃料棒 / 反物质燃料棒 / 奇异湮灭燃料棒** 左键点它即可换棒
  （旧棒退回背包），一格叠 100 根。输出 **100 MW 起**，**「矿物利用」每满 3 级 +200 MW**
  （Lv3 = 300 MW、Lv6 = 500 MW、Lv9 = 700 MW…，没有上限）。

## 怎么拿到它

1. 科技页搜 **「空中采矿枢纽」**（Aerial Mining Hub），研究材料：
   电磁矩阵 ×2400 + 能量矩阵 ×2400 + 结构矩阵 ×2400。
2. 制造配方：**星际物流运输站 ×2 + 处理器 ×20 + 钛合金 ×40 + 空间翘曲器 ×2**，
   手工 10 秒一格。

## 安装

**前置（必须）：**

| 前置 | 版本 |
|---|---|
| BepInEx | 5.4.17+ |
| [LDBTool](https://thunderstore.io/c/dyson-sphere-program/p/xiaoye97/LDBTool/) | 3.0.3+ |
| [CommonAPI](https://thunderstore.io/c/dyson-sphere-program/p/CommonAPI/CommonAPI/) | 1.6.7+ |

**用 r2modman / Thunderstore Mod Manager：** 搜索本 Mod，Download with dependencies，Start modded。

**手动：** 把压缩包解到 `Dyson Sphere Program/BepInEx/plugins/AerialMiningLogisticsStation/`，
确认里面直接是 `DSPLogisticsHub.dll`。

## 站体窗口怎么用

打开站体的方式与原版物流塔完全一样（点站体）。

- **左列 10 格**：供应 / 需求 / 容量，和原版物流塔一样操作。
- **右列**：只读的「当前采矿」表格 —— 每种资源的剩余储量、站内储量、占用地表面积。
- **第 10 格（左列最下一格）**：燃料格。放燃料棒就是核电，功率 = **100 MW + 200 MW × ⌊矿物利用等级 ÷ 3⌋**
  （Lv0~2 = 100、Lv3 = 300、Lv6 = 500 …），面板标题会写「核电 300MW · 氘核棒 N」。
- **面板顶部**：供电明细（电网 + 地热 + 核电 = 塔顶总功率）、钻孔状态、电池余量。

> 燃料消耗是能量守恒，没有加成：`秒/根 = 热值 ÷ 当前功率`。
> Lv0（100 MW）下：氘核 600 MJ ≈ **6 秒/根**，反物质 7.2 GJ ≈ **72 秒/根**，奇异湮灭 72 GJ ≈ **720 秒/根**；
> 提到 300 MW 就缩短到 1/3（氘棒 2 秒/根），500 MW 就是 1/5 —— 一格 100 根撑的时间按同样比例缩短。

## 已知限制

- **存档**：Mod 会往存档里写自定义 proto（建筑 / 物品 / 配方 / 科技各一个 ID）。
  中途卸载后，存档里已有的本站建筑会变成空壳，**请勿在重要存档上随意装卸**。
- **多人**：站体数据走原版 `StationComponent` 通道，理论上与 Nebula 兼容，
  但没有做过完整的联机回归测试，建议先备份存档再试。
- **ID 冲突**：本站占用 item 8100 / recipe 320 / model 673 / buildIndex 608。
  若与其他 Mod 撞车，日志里会报 `proto 注册失败`，请把冲突 Mod 的 ID 告诉我。

## 反馈

BepInEx 日志（`BepInEx/LogOutput.log`）里有完整的诊断行，例如：

```
采矿科技: 矿物利用 Lv12 → 15 台矿机（×5.00） 耗电 397 MW（满地热） 耗矿 ×0.476（47.6%） 地热 ×2.80
能量武器: ×2.00（原版「能量武器伤害」升级，每级 +10%）→ 激光单发 640 · 电浆单发 3600
塔顶供电: 电网+地热 · 地热 84.0MW + 电网 76.6MW = 160.6MW · 电浆弹 20MJ/发，18 座满速需 327.3MW（不足，按功率降速 → 约 8.0 发/s）
基座供电: 激光 15MJ/发，4 座满速需 333.3MW（不足，按功率降速 → 约 10.7 发/s）｜塔顶+基座合计满速 660.0MW，当前供电 160.6MW（缺 499.4MW）
地热发电=84.00MW（直充站内电池，10 MW × 强度 3.0 × 矿物利用 ×2.80）
枢纽站网格已构建: 顶点=… 三角=…
```

报问题时把这几行贴上来就行。

**源码 / 问题反馈 / 版本更新：** <https://github.com/bo5501/Aerial-Mining-Logistics-Station>
（Issues 里贴日志 + 存档版本，比在商店评论区问要快得多）

---

## English summary

A single building that replaces a logistics tower, miners, a geothermal plant and a turret line:

- 12 belt ports around a 24-sided base with a drill that bores 6 geothermal wells and 24 lava fissures;
- a saucer hub held 82 m up by an energy column, ringed by **50 vessel berths** (2×25),
  **50 interstellar vessels** and **200 logistics drones** per station;
- **22 turrets** (18 plasma on the saucer, 4 lasers on the base) and a **43 m** shield;
- the drill auto-mines every ore vein, crude oil seep and ocean (water / sulfuric acid) on the planet,
  filling 10 read-only mining slots shown in the vanilla station window;
- 20 cargo slots × 500,000; slot 10 takes **fuel rods** (deuteron / antimatter / strange annihilation)
  for **100 MW** of fusion power on top of the grid, **+200 MW every 3 levels of Mineral Exploitation**.

Requires BepInEx 5.4.17+, LDBTool 3.0.3+, CommonAPI 1.6.7+.
Turret damage scales with the vanilla *Energy Weapon Damage* upgrade (+10% per level);
mining speed, ore cost and geothermal output scale with *Mineral Exploitation*.

Source code & issue tracker: <https://github.com/bo5501/Aerial-Mining-Logistics-Station>
