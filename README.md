# 空中采矿机物流运输站 · Aerial Mining Logistics Station

> **一座建筑，顶掉「物流塔 + 采矿机 + 地热发电机 + 一排防御塔」。**
>
> 底座钻进地里，把整颗星球的矿、原油、海水全挖出来；塔顶吸收大气；
> 外圈 50 个泊位停靠星际货船；22 座炮塔和一层护盾守着它自己。

**一句话玩法**：研究出「空中采矿枢纽」→ 造一座 → 插上传送带，或者让货船自己来拉，
脚下的资源就自动进站了。矿机、电线、防御塔都不用另外铺。

源码 / 问题反馈：<https://github.com/bo5501/Aerial-Mining-Logistics-Station>

---

## 它能干什么

### ① 把整颗星球的资源挖出来

- 底座钻头自动扫描本星球的 **矿脉 / 原油 / 海洋（水、硫酸）**，占满 10 格自动仓储就开始供货。
  不用铺矿机、不用拉传送带。
- 起步 **3 台**采矿机（**6480 个/分钟**），「矿物利用」每升一级 **+1 台**。
  单台按原版大型采矿机 300% 计，所以装了别的改矿机数值的 MOD 也不会被带偏。

### ② 一座站当四种建筑用

| 原版要建的 | 本站 |
|---|---|
| 星际物流塔 | 12 个传送带接口 + **50 个星际泊位** + **50 艘货船 / 200 架运输机** |
| 采矿机（一大片） | 底座钻头，全星球矿脉/原油/海洋 |
| 地热发电机 | 底座地热井，**10 MW 起**，不用接电线 |
| 防御塔（一排） | **22 座炮塔** + **43 m 护盾** |

### ③ 自己发电，也能烧燃料棒

- **地热**：10 MW × 地热强度，再乘「矿物利用」（每级 +15%，最高 ×4）。
  建在热的地方，不接电网也能自己转。
- **核电**：左列最下一格（第 10 格）放 **氘核 / 反物质 / 奇异湮灭燃料棒**，
  输出 **100 MW 起**，「矿物利用」每满 3 级 **+200 MW**（Lv3 = 300 MW、Lv6 = 500 MW，无上限）。
- **站内电池 30 GJ**：炮塔、采矿、修复都从这里扣电，电不够时按比例降速，不会突然停产。

### ④ 能自己扛黑雾

- **碟顶 18 座电浆炮**：打空中目标，也能打**太空里的黑雾舰队**。
- **底座 4 座激光炮**：只打地面，射程 83 m。
- **43 m 半球护盾**：罩住整个站体。
- **83 m 干扰带**：圈里出现敌人就自动放电弧，被打到的敌人**减速 75%**。
- **自动修复**：耐久掉了按 **2%/秒** 往回补，残血（低于 40%）时 **4%/秒**。
- **地爆天星**：耐久跌破 **40%** 自动触发，约 30 秒从北极扫到南极，清掉地面黑雾，
  结束后耐久回满，冷却 60 秒。也能在面板底部手动点（15 GJ，装星环时 10 GJ）。
- 满速开火要 **727 MW**。电不够时炮塔会降速 —— 这是设计内的，接电网、加地热或塞燃料棒就好。

### ⑤ 塔顶吸大气（装了创世之书才有）

核心塔上的进气环把**所在行星的大气**吸进站内（二氧化硫 / 二氧化碳 / 氮 / 氧都能取），
速率等于一座大气采集站，**不额外耗电**。没装创世之书时这功能自动关闭，面板显示「无大气」。

---

## 怎么拿到

1. **科技页**搜「空中采矿枢纽」，研究材料：电磁矩阵 **200** + 能量矩阵 **100** + 结构矩阵 **100**
   （一座研究站约 10 分钟，可以多站并行）。
2. **配方**：星际物流运输站 ×2 + 处理器 ×20 + 钛合金 ×40 + 空间翘曲器 ×2。

## 安装

**前置（必须）：**

| 前置 | 版本 |
|---|---|
| BepInEx | 5.4.17+ |
| [LDBTool](https://thunderstore.io/c/dyson-sphere-program/p/xiaoye97/LDBTool/) | 3.0.3+ |
| [CommonAPI](https://thunderstore.io/c/dyson-sphere-program/p/CommonAPI/CommonAPI/) | 1.6.7+ |

- **用 r2modman / Thunderstore Mod Manager**：搜本 MOD → Download with dependencies → Start modded。
- **手动**：解压到 `Dyson Sphere Program/BepInEx/plugins/AerialMiningLogisticsStation/`，
  确认里面直接是 `DSPLogisticsHub.dll`。

## 站体窗口怎么看

点站体就打开，和原版物流塔一样。

- **左列 10 格**：供应 / 需求 / 容量，和原版一样操作，留给你自己配货。
- **右列 10 格**：自动采矿占的格（只读）。满了就停下等，**不会挤你左列手动配的货**。
- **20 格都能用传送带直接喂**（原版只支持前 5 格）。
- **左列最下一格（第 10 格）= 燃料格**：放燃料棒就是核电，一格叠 100 根。
- **面板顶部**：供电明细（电网 + 地热 + 核电）、钻孔状态、电池余量。

> 燃料按能量守恒走，没有额外加成：氘核棒 600 MJ、反物质棒 7.2 GJ、奇异湮灭棒 72 GJ。
> 100 MW 下分别是 6 秒 / 72 秒 / 720 秒一根，功率越高烧得越快。

---

## 注意

- **存档**：本 MOD 会往存档里写自己的建筑 / 物品 / 配方 / 科技。中途卸载后，
  存档里已建好的站会变成空壳，**重要存档请勿随意装卸**。
- **联机**：站体数据走原版物流塔的通道，理论上兼容 Nebula，但没做过完整联机测试，
  建议先备份存档。
- **星环 MOD（OrbitalRing）**：检测到星环时，建造栏位置、制造页图标会让位，
  站内电池从 30 GJ 降到 12 GJ（星环的星门要求恰好 12 GJ 才准翘曲）。
  跨星系除能量外还要带 **≥2 个空间翘曲器**。星环和创世之书的物品 ID 段重叠，
  **两者不能同时装**。没装星环时全部保持原样。
- **ID 占用**：物品 8100 / 配方 320 / 模型 673 / 建造栏 608（装星环时 611）。
  若与其他 MOD 撞车，日志里会报「注册失败」，把冲突 MOD 告诉我即可。

## 出问题了怎么反馈

游戏目录下 `BepInEx/LogOutput.log` 里有完整的诊断信息，报问题时把这几行贴上来最快：

```
采矿科技: 矿物利用 Lv12 → 15 台矿机（×5.00） 耗电 397 MW …
能量武器: 科技 Lv18 ×2.80 → 激光单发 1456 · 电浆单发 5040
塔顶供电: 地热 84.0MW + 电网 76.6MW = 160.6MW · 18 座满速需 327.3MW（不足，降速）
基座供电: 激光 4 座满速需 400.0MW（不足，降速）
地热发电=84.00MW（10 MW × 强度 3.0 × 矿物利用 ×2.80）
```

也可以在 GitHub Issues 里贴日志 + 游戏版本：<https://github.com/bo5501/Aerial-Mining-Logistics-Station>

---

## English summary

One building that replaces a logistics tower, a miner farm, a geothermal plant and a turret line.

- Drills the planet: auto-mines every ore vein, crude oil seep and ocean (water / sulfuric acid).
  Starts at 3 mining units (6480/min), +1 per level of *Mineral Exploitation*.
- 12 belt ports, **50 vessel berths**, **50 interstellar vessels** and **200 logistics drones**.
- Self-powered: geothermal **10 MW** base (scales with vent strength and *Mineral Exploitation*),
  or burn fuel rods in slot 10 for **100 MW+**.
- **22 turrets** (18 plasma on top, 4 lasers on the base) plus a **43 m** shield,
  an EMP field that slows enemies, auto-repair and a global purge at low durability.
- With *Project Genesis* installed, the top intake ring also collects the planet's atmosphere.

Requires BepInEx 5.4.17+, LDBTool 3.0.3+, CommonAPI 1.6.7+.
Source & issues: <https://github.com/bo5501/Aerial-Mining-Logistics-Station>
