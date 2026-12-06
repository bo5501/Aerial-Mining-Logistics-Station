using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace LogisticsHub
{
    /// <summary>
    /// 深空物流枢纽站的两个「活」部件：
    ///   · 22 座激光炮塔 —— 塔顶 18 座（6 块武器平台 × 3）+ 基座 4 座（45° 外伸炮座），
    ///     每座绕自己的 Y 轴 360° 连续扫掠（转速各不相同，避免整齐划一）
    ///   · 中央护盾 —— 天线顶部的核心展开半径 43 m 的半球能量罩，覆盖整个站体
    ///
    /// 为什么用普通 GameObject 而不是 Graphics.DrawMesh：
    /// DSP 的建筑走 GPU instancing（BatchRenderer + DrawMeshInstancedIndirect），shader 从实例
    /// 缓冲读每栋建筑的矩阵；单独 DrawMesh 时 SV_InstanceID 恒为 0，模型会叠到别人身上。
    /// 这里改成普通 MeshRenderer（layer 0，与建筑同层），由 Unity 正常走 transform 渲染，
    /// 材质仍然复用主建筑偷来的 VF PBR 材质，配色与站体一致。
    ///
    /// 炮塔几何来自 StationTurretGeometry（tools/station_model.py 导出的局部模板），
    /// 所以游戏内与预览图逐三角一致。
    /// </summary>
    internal class StationTurrets : MonoBehaviour
    {
        private class Rig
        {
            public GameObject Root;
            public MeshRenderer Shield;
            public GameObject Beam;        // 原版中继站光柱网格（取不到时光柱退回内置棱柱）
            public Transform[] Turret;
            public Transform[] BeamRing;   // 光柱上流动的能量环
            public Transform[] Signal;     // 底座 ⇄ 塔顶的 4 条细传输带（信息 + 物资）
            public Transform[] Cargo;      // 沿传输带上行的货箱光点
            public float[] Angle;      // 相对初始朝向的累计转角（度）
            public float[] Speed;      // 每座自己的扫掠速度（度/秒）
            public float Age;
            public bool Seen;
            public bool Powered;
            /// <summary>【0.9.63】站体（基座 / 塔身 / 碟体）—— 我们自己的普通 MeshRenderer。
            /// 不再依赖原版 GPU 实例化（0.9.61 / 0.9.62 两版都栽在那条路径上）。</summary>
            public MeshRenderer Body;
            /// <summary>【0.9.75】站体里那几块透明件（玻璃 / 光柱槽）单独一个 renderer，
            /// 让它走透明队列 —— 混在不透明 renderer 里会挡住基座激光塔和激光射线。</summary>
            public MeshRenderer BodyFx;

            // ---- 0.9.23 武器系统：直接借用原版高频激光塔的连续射线 ----
            // LaserId[t*3+b] = 工厂 skillSystem.turretLaserContinuous 池里的句柄，0 表示当前没有射线。
            // 【0.9.25】改成每座塔三根炮管各一条（b = 0/1/2，见 C.TurretMuzzles）：
            // 模型本来就是三叉三管，只画中间一条，实机看上去像「三根管子只有一根在工作」。
            // 光束的网格 / 材质 / 流动动画 / 命中火花全由原版系统负责，我们只喂三个起点 + 一个终点。
            public int[] LaserId;
            /// <summary>
            /// 【0.9.64】这座站挂射线用的那个原版池（<c>skillSystem.turretLaserContinuous</c>）。
            ///
            /// 以前收射线一律走 <c>_ss</c>（Combat 里记的当前行星 SkillSystem），可池是
            /// **每个 PlanetFactory 一份**：只要 `_ss` 因为任何原因不是这一份（换星球途中、
            /// 行星重载、Combat 本帧没进…），`Stop` 就打在别的池上 —— 我们这条射线的
            /// `fade` 永远停在 1，谁也不回收它。建的时候把池记下来，收的时候就一定收对。
            /// </summary>
            public DataPoolRenderer<LocalLaserContinuous> Pool;
            public float[] FireCd;
            public int[] TargetEnemy;      // 当前锁定的 enemyPool 索引，-1 为空
            public Tgt[] Candidates;       // 每 0.35 s 扫一次的结果
            public int CandCount;
            public float ScanTimer;
            /// <summary>0.9.25：电浆炮因电量不足停火（每台一个，用于只打一次日志）。</summary>
            public bool[] NoAmmo;

            // ---- 0.9.24：塔顶 18 座是原版「磁化电浆炮」----
            // Gun[t] = 俯仰节点。电浆炮的模型分「静止底座 + 偏航围壳 + 可俯仰炮身」，
            // 只能转枪身；激光塔没有这个节点（null → 直接俯仰整座塔）。
            public Transform[] Gun;
            // Space[t] = true → 只打空中目标（电浆炮），false → 只打地面（激光塔）。
            public bool[] Space;
            // 每帧把候选目标按「空中 / 地面」分到两个下标表里，塔按 t % N 轮着打，
            // 免得 22 座全扑同一个目标（实机上就是一圈光柱聚成一个点）。
            public int[] GIdx;
            public int[] AIdx;
            public int GN;
            public int AN;
            // 「打不动就放」：同一目标连续开火超过 C.TurretGiveUpSeconds 还没死，
            // 拉黑一段时间，免得死锁在一个打不掉的目标上一直输出（实机上就是
            // 「敌人没了/打不动，炮塔还在持续开火」）。
            public float[] Lock;
            public int[] Ignore;
            /// <summary>0.9.40：黑名单对应目标的 astroId（行星本地 = 0）。</summary>
            public int[] IgnoreAstro;
            public float[] IgnoreT;
        }

        /// <summary>
        /// 一个可打的目标。
        /// 【0.9.40】AstroId = 0 表示行星本地敌人（factory.enemyPool）；&gt;0 表示
        /// 星区敌人（factory.sector.enemyPool，黑雾母巢舰队），值为其 originAstroId ——
        /// 伤害分发（SkillSystem.DamageObject）按它走星区分支。
        /// </summary>
        private struct Tgt
        {
            public int Id;
            public int AstroId;
            public Vector3 Pos;
            public bool Air;
            public float Height;
            public float Dist2;
        }

        private static StationTurrets _inst;

        private readonly Dictionary<int, Rig> _rigs = new Dictionary<int, Rig>();
        private Mesh _turretMesh;
        private GameObject _plasmaTpl;      // 原版磁化电浆炮模板（5 块网格 + 1 个俯仰节点）
        private Material _plasmaMat;        // 电浆炮专用材质（原版贴图 + PBR Standard）
        private Mesh _shieldMesh;
        private Mesh _beamRingMesh;
        private Material[] _turretMats;
        private Material[] _shieldMats;
        private Material[] _beamRingMats;
        private bool _combatFailed;
        /// <summary>最近一次战斗用到的技能系统（原版连续激光池挂在它上面）。</summary>
        private SkillSystem _ss;
        private bool _laserLogged;
        private bool _laserErr;
        /// <summary>0.9.64：收射线/扫孤儿时出错只报一次，免得刷屏。（0.9.69 起为静态，两路共用）</summary>
        private static bool _laserStopErr;

        /// <summary>
        /// 【0.9.66】电磁干扰带借用的连续激光句柄 → 所属池。
        /// 它们与炮塔射线签名完全相同（damage=0 / caster.id=0），所以
        /// <see cref="SweepOrphanLasers"/> 必须按句柄跳过，否则每秒巡检会把它们当「无主射线」收掉。
        ///
        /// 【0.9.69】必须额外记住两样：
        /// · <see cref="EmpBeamRef.Ss"/> —— <c>LocalLaserContinuous.Stop(ss)</c> 要拿 ss 去释放
        ///   <c>hitEffects[hitIndex]</c> 里那条 <c>duration = -1</c>（永不过期）的命中粒子。
        ///   0.9.68 传的是 null，Stop 里 `skillSystem.hitEffects[...]` 直接炸、命中粒子没人回收，
        ///   每条被收掉的电弧都在原地留下一个永久的蓝色星芒 —— 就是玩家截图里那一片。
        /// · <see cref="EmpBeamRef.Tick"/> —— 最后一次更新的逻辑帧。主人（StationEmp）如果因为
        ///   站体被拆 / entityId 错位而不再更新，句柄就成了「有人认领但尸体」，
        ///   扫孤儿会一直跳过它。超过 3 秒没更新就当作无主，交给扫孤儿收掉。
        /// </summary>
        private struct EmpBeamRef
        {
            public DataPoolRenderer<LocalLaserContinuous> Pool;
            public SkillSystem Ss;
            public long Tick;
        }

        private static readonly Dictionary<int, EmpBeamRef> _empBeams =
            new Dictionary<int, EmpBeamRef>();
        /// <summary>0.9.69：孤儿句柄判定阈值（逻辑帧）。3 秒没被更新 = 主人没了。</summary>
        private const long EmpBeamStaleTicks = 180;
        /// <summary>0.9.64：扫孤儿射线用的临时句柄集合（避免每帧 new）。</summary>
        private readonly HashSet<int> _sweepIds = new HashSet<int>();
        /// <summary>0.9.64：孤儿射线巡检节流（秒）。</summary>
        private float _sweepTimer;
        private bool _shellLogged;
        private bool _giveUpLogged;
        private bool _shellErr;
        /// <summary>0.9.25：电浆炮电量不足停火，只打一次日志。</summary>
        private bool _noAmmoLogged;
        /// <summary>0.9.46：基座激光电量不足停火，只打一次日志。</summary>
        private bool _laserNoAmmoLogged;
        /// <summary>0.9.26：上一次记过日志的能量武器倍率（电浆炮伤害变化时打一行）。</summary>
        private float _plasmaMul = -1f;
        /// <summary>0.9.29：上一次记过日志的塔顶供电状态（断电位 ×10000 + 总功率 MW）。</summary>
        private float _towerKey = -1f;
        /// <summary>0.9.29：电浆炮材质当前的自发光倍率（通电 1.10 / 断电 0.28）。</summary>
        private float _plasmaGlow = 0.28f;
        private Color _shellBase = new Color(0.14f, 0.48f, 0.92f, 0.075f);
        private float _time;
        private int _planetId = -1;
        private bool _failed;

        public static void Ensure()
        {
            if (_inst != null)
                return;
            var go = new GameObject("logistics-hub-turrets");
            DontDestroyOnLoad(go);
            _inst = go.AddComponent<StationTurrets>();
        }

        private void Prepare()
        {
            try
            {
                int rigTurretCount = Mathf.Min(C.TurretCount, StationTurretGeometry.Slots.Length);
                _turretMesh = StationMesh.GetTurret();
                _turretMats = StationMesh.TurretMaterials();
                BuildPlasmaTemplate();
                _shieldMesh = StationMesh.BuildShield(C.ShieldRadius, C.ShieldSeg, C.ShieldRings, C.ShieldBaseY);
                _shieldMats = StationMesh.ShieldMaterials();
                _beamRingMesh = StationMesh.BuildBeamRing(C.BeamRingR, C.BeamRingTube, 32, 6);
                _beamRingMats = StationMesh.BeamRingMaterials();
                if (_shieldMats != null && _shieldMats.Length > 0 && _shieldMats[0] != null &&
                    _shieldMats[0].HasProperty("_Color"))
                    _shellBase = _shieldMats[0].GetColor("_Color");
                Plugin.Log.LogInfo("炮塔 / 护盾运行时已就绪: 炮塔=" +
                                   (rigTurretCount) + " 座（塔顶 " + Mathf.Min(C.PlasmaTopCount, rigTurretCount) +
                                   " 座 = 原版磁化电浆炮，只打空中；基座剩下的 = 高频激光塔，只打地面） 材质=" +
                                   (_turretMats != null ? _turretMats.Length : 0) +
                                   (_plasmaTpl != null ? " + 电浆炮原版材质" : "（电浆炮模型缺失，塔顶沿用激光塔）") +
                                   " 护盾半径=" + C.ShieldRadius + "m");
            }
            catch (System.Exception e)
            {
                _failed = true;
                Plugin.Log.LogError("炮塔/护盾初始化失败: " + e);
            }
        }

        private void Update()
        {
            if (_failed)
                return;

            float dt = Mathf.Min(Time.deltaTime, 0.05f);
            if (dt <= 0f)
                return;                                  // 游戏暂停时 Time.deltaTime = 0
            _time += dt;

            PlanetData planet = GameMain.localPlanet;
            PlanetFactory factory = planet == null ? null : planet.factory;
            if (factory == null || factory.transport == null || factory.entityPool == null)
            {
                ClearAll();
                return;
            }

            if (_planetId != planet.id)
            {
                ClearAll();
                _planetId = planet.id;
            }

            // 【0.9.64】收射线要的池从这里就跟上当前行星 —— 以前只有 Combat 里才赋 `_ss`，
            // 一旦某帧没进 Combat（断电待机 / 战斗初始化失败），清理就打在旧池或空池上。
            _ss = factory.skillSystem;

            if (_turretMesh == null)
            {
                Prepare();
                if (_turretMesh == null)
                    return;
            }

            foreach (var kv in _rigs)
                kv.Value.Seen = false;

            StationComponent[] pool = factory.transport.stationPool;
            int cursor = Mathf.Min(factory.transport.stationCursor, pool.Length);
            int live = 0;

            for (int i = 1; i < cursor; i++)
            {
                StationComponent sc = pool[i];
                // 【0.9.6】pool 里空位很多（拆掉的站会留 null）。原来这里直接 sc.id，
                // 一旦撞上空位就抛 NullReferenceException，整个 Update 从这一行中断：
                // 后面的站不再处理（炮塔/护盾/光柱全不出现），StationDrill / StationMiner
                // 也一起停摆，日志还误报「本星球暂时没有枢纽站建筑」。
                if (sc == null || sc.id != i || sc.entityId <= 0 || sc.entityId >= factory.entityPool.Length)
                    continue;

                EntityData ed = factory.entityPool[sc.entityId];
                if (ed.protoId != C.ItemId && ed.modelIndex != C.ModelId)
                    continue;

                Rig rig;
                if (!_rigs.TryGetValue(sc.entityId, out rig))
                {
                    rig = CreateRig(factory, sc.entityId);
                    if (rig == null)
                        continue;
                    _rigs[sc.entityId] = rig;
                }

                rig.Seen = true;
                rig.Age += dt;
                live++;

                // 【0.9.76】站体渲染归属：
                // · 自绘（rig.Body != null）→ 每帧把原版实例摘掉，免得同一块几何画两遍；
                //   读档 / 蓝图粘贴时游戏会再补一个实例，下一帧这里再摘一次（幂等）。
                // · 原版画（rig.Body == null）→ 什么都不做，交给 GPUInstancingManager。
                // · 兜底：CreateRig 那一刻原版还没挂上实例，但后面也没挂上 ——
                //   这时补建自绘，绝不留下「站体整块不见」。
                if (rig.Body != null)
                {
                    StationRender.ReleaseInstanced(factory, sc.entityId);
                }
                else if (rig.Age > 2f && !StationRender.InstancedAlive(factory, sc.entityId))
                {
                    // 给原版 2 秒把实例挂上（读档 / 建造那一帧 objectRenderers 可能还没建）。
                    // 过了还没挂上就说明这条路真的不通，补建自绘兜底。
                    MeshRenderer bmr, fmr;
                    if (StationRender.BuildSelfBody(rig.Root.transform, out bmr, out fmr))
                    {
                        rig.Body = bmr;
                        rig.BodyFx = fmr;
                        StationRender.ReleaseInstanced(factory, sc.entityId);
                        StationRender.LogRoute(true);
                    }
                }

                // 【0.9.48】生产类逻辑（钻孔 / 采矿 / 吸气 / 清洗检测 / 自动修复）已经
                // 全部搬到 StationGlobal，由 GameMain.FixedUpdate 对**全星系**的站驱动 ——
                // 玩家在 A 星系时 B 星系的站照样采矿，反之亦然。这里只留「看得见」的部分：
                // 模型、炮塔、护盾、光柱、干扰带电弧（都需要本地的 skillSystem 与场景对象）。
                //
                // 唯一保留的数据读取是 rig.Powered（光柱亮不亮），它读的是 StationGlobal
                // 刚算好的缓存 —— 带 planetId 精确查，避免两颗行星的站 entityId 相同串值。
                StationEmp.Tick(factory, sc);
                rig.Powered = StationDrill.Powered(sc.entityId, planet.id);

                Transform root = rig.Root.transform;
                root.SetPositionAndRotation(ed.pos, ed.rot);

                if (C.TurretCombat && !_combatFailed)
                    Combat(factory, sc, rig, dt);
                else
                    SweepAll(rig, dt);

                // 光柱流光：环沿柱上移，越往上收得越小（跟光柱本身的收口一致）。
                // 这是「特效」而不是模型 —— 静态节环只会把线撑成一根带箍的杆子。
                // 0.6.0：流光 = 在运送能量，所以没通电就不转（整组隐藏）。
                if (rig.BeamRing != null && rig.BeamRing.Length > 0)
                {
                    float span = Mathf.Max(1f, C.BeamY1 - C.BeamY0);
                    for (int b = 0; b < rig.BeamRing.Length; b++)
                    {
                        if (rig.BeamRing[b] == null)
                            continue;
                        GameObject rg = rig.BeamRing[b].gameObject;
                        if (rg.activeSelf != rig.Powered)
                            rg.SetActive(rig.Powered);
                        if (!rig.Powered)
                            continue;
                        float y = Mathf.Repeat(_time * C.BeamRingSpeed + b * C.BeamRingGap, span);
                        rig.BeamRing[b].localPosition = new Vector3(0f, C.BeamY0 + y, 0f);
                        float k = y / span;
                        float s = Mathf.Lerp(1.25f, 0.55f, k);
                        rig.BeamRing[b].localScale = new Vector3(s, 1f, s);
                    }
                }

                // 传输带：断电时整组隐藏（没电就没有信息/物资在跑）。
                // 货箱沿各自带子上行，到顶回绕；每条的初相位与速度都错开，
                // 看起来才是「四个通道各自在送东西」，而不是四份同步副本。
                if (rig.Signal != null)
                {
                    for (int bi = 0; bi < rig.Signal.Length; bi++)
                    {
                        Transform st = rig.Signal[bi];
                        if (st != null && st.gameObject.activeSelf != rig.Powered)
                            st.gameObject.SetActive(rig.Powered);
                    }
                }
                if (rig.Cargo != null && rig.Cargo.Length > 0)
                {
                    if (rig.Powered)
                    {
                        float span = Mathf.Max(1f, C.SignalY1 - C.SignalY0);
                        int per = Mathf.Max(1, Mathf.RoundToInt(C.CargoPerBand));
                        int bands = Mathf.Max(1, C.SignalCount);
                        for (int k = 0; k < rig.Cargo.Length; k++)
                        {
                            Transform cg = rig.Cargo[k];
                            if (cg == null)
                                continue;
                            if (!cg.gameObject.activeSelf)
                                cg.gameObject.SetActive(true);

                            int band = k / per;
                            float a = Mathf.PI * 2f * band / bands;
                            float spd = C.SignalSpeed * (1f + 0.12f * band);
                            // 同一条带上「一格上行、一格下行」：上行是待运物资，
                            // 下行是回执/指令 —— 用户说的「相互传送信息」就是这个双向感。
                            int idx = k % per;
                            bool up = (idx % 2) == 0;
                            float y = Mathf.Repeat(_time * spd + (idx * span) / per, span);
                            if (!up)
                                y = span - y;
                            cg.localPosition = new Vector3(Mathf.Cos(a) * C.SignalR,
                                                           C.SignalY0 + y,
                                                           Mathf.Sin(a) * C.SignalR);
                            cg.localRotation = Quaternion.Euler(y * 24f, y * 37f, y * 11f);
                        }
                    }
                    else
                    {
                        for (int k = 0; k < rig.Cargo.Length; k++)
                        {
                            Transform cg = rig.Cargo[k];
                            if (cg != null && cg.gameObject.activeSelf)
                                cg.gameObject.SetActive(false);
                        }
                    }
                }

                // 护盾：通电才启动。展开（0.9 s）→ 常驻；罩面做缓慢呼吸。
                if (rig.Shield != null)
                {
                    if (rig.Shield.enabled != rig.Powered)
                    {
                        rig.Shield.enabled = rig.Powered;
                        if (rig.Powered)
                            rig.Age = 0f;                 // 每次上电都重新展开
                    }
                    if (rig.Powered)
                    {
                        float grow = Mathf.Clamp01(rig.Age / 0.9f);
                        float s = Mathf.SmoothStep(0.06f, 1f, grow);
                        rig.Shield.transform.localScale = new Vector3(s, s, s);
                    }
                }

                // 【0.9.29】塔顶「通电」的视觉反馈：底座把电送上来之后，炮身自发光抬到 1.10，
                // 断电熄回 0.28。用户反馈「底座在打洞发电，塔顶却看不出通电」——
                // 面板上给数字（「塔顶 xMW」），模型上给亮度，两条一起才说得清。
                if (_plasmaMat != null)
                {
                    float em = rig.Powered ? 1.10f : 0.28f;
                    if (!Mathf.Approximately(em, _plasmaGlow))
                    {
                        _plasmaGlow = em;
                        _plasmaMat.SetFloat("_EmissionMultiplier", em);
                    }
                }
            }

            // 护盾呼吸（材质共享，一次设置对所有站生效）
            if (_shieldMats != null && _shieldMats.Length > 0 && _shieldMats[0] != null)
            {
                float a = 1f + C.ShieldPulse * 0.4f * Mathf.Sin(_time * 1.35f);
                Color c = _shellBase;
                c.a = _shellBase.a * a;
                _shieldMats[0].SetColor("_Color", c);
            }

            CleanupUnseen();

            // 【0.9.64】孤儿射线巡检（1 s 一次，池里通常只有个位数条目，开销可忽略）：
            // 兜住「句柄在中途丢了」的一切来路 —— 池里的元素不会自己过期，
            // 没人 Stop 它就一直挂在最后的位置上（实机：拆了建筑，光束还在半空）。
            _sweepTimer -= dt;
            if (_sweepTimer <= 0f)
            {
                _sweepTimer = 1f;
                SweepOrphanLasers(factory.skillSystem, _rigs.Count == 0);
            }

            if (live == 0 && _rigs.Count == 0 && _warned == false)
            {
                _warned = true;
                Plugin.Log.LogInfo("炮塔/护盾：本星球暂时没有枢纽站建筑，等待建造…");
            }
            if (live > 0)
                _warned = false;
        }

        private bool _warned;

        // ================= 原版「磁化电浆炮」模型 =================

        private static Transform FindDeep(Transform root, string name)
        {
            if (root == null)
                return null;
            if (root.name == name)
                return root;
            for (int i = 0; i < root.childCount; i++)
            {
                Transform r = FindDeep(root.GetChild(i), name);
                if (r != null)
                    return r;
            }
            return null;
        }

        /// <summary>
        /// 电浆炮材质：**贴图全用原版的，shader 换成我们验证过的 PBR Standard**。
        ///
        /// 原版那份 `VF Shaders/Forward/PBR Turret Plasma` 的俯仰/偏航不是靠 Transform，
        /// 而是顶点着色器按材质里的 `_Pivot`（0, 5.865, −0.850）转网格 —— 它读的是
        /// BatchRenderer 喂的实例缓冲，套在普通 MeshRenderer 上根本拿不到，姿态会乱。
        /// 所以把 shader 换掉，姿态交回 Transform（见 <see cref="CreateRig"/> 的 gun 节点）。
        ///
        /// 另外两处必须改口径：
        /// · 反照率贴图的 alpha 均值只有 17/255（原版 shader 压根不读 alpha），
        ///   在 PBR Standard 上必须 `_AlphaClip = 0`，否则整座炮被裁掉一半；
        /// · 原版 `_EmissionTex`（turret-plasma-lod0-e）是**分区掩码**而不是亮度图，
        ///   均值接近纯白，直接拿来当自发光会把整座炮烧成白棍 —— 换成用反照率贴图
        ///   做极弱的「微光漆」，和塔顶激光塔的自发光托底同一个路子。
        /// </summary>
        private static Material MakePlasmaMaterial(Material src)
        {
            Shader sh = Shader.Find("VF Shaders/Forward/PBR Standard");
            if (sh == null)
                sh = Shader.Find("Standard");

            Material m = src != null ? new Material(src) : new Material(sh);
            if (sh != null)
                m.shader = sh;
            m.name = "hub-plasma-hull";
            m.enableInstancing = false;

            if (m.HasProperty("_ToggleVerta")) m.SetFloat("_ToggleVerta", 0f);
            if (m.HasProperty("_ToggleAnim")) m.SetFloat("_ToggleAnim", 0f);
            if (m.HasProperty("_AlphaClip")) m.SetFloat("_AlphaClip", 0f);
            if (m.HasProperty("_Cutoff")) m.SetFloat("_Cutoff", 0f);
            if (m.HasProperty("_CullMode")) m.SetFloat("_CullMode", 2f);
            // MS 贴图金属度均值 147/255、光滑度 252/255：满金属 + 全光滑在没有反射探针的
            // 普通 MeshRenderer 上就是一片黑（0.9.21 踩过的同一个坑），压下来。
            if (m.HasProperty("_MetallicMultiplier")) m.SetFloat("_MetallicMultiplier", 0.15f);
            if (m.HasProperty("_SmoothMultiplier")) m.SetFloat("_SmoothMultiplier", 0.45f);
            if (m.HasProperty("_AlbedoMultiplier")) m.SetFloat("_AlbedoMultiplier", 2.20f);
            if (m.HasProperty("_Color"))
            {
                Color c = m.GetColor("_Color");
                c.a = 1f;
                m.SetColor("_Color", c);
            }

            Texture albedo = m.HasProperty("_MainTex") ? m.GetTexture("_MainTex") : null;
            if (m.HasProperty("_EmissionTex") && albedo != null)
                m.SetTexture("_EmissionTex", albedo);
            if (m.HasProperty("_EmissionColor")) m.SetColor("_EmissionColor", Color.white);
            if (m.HasProperty("_EmissionSwitch")) m.SetFloat("_EmissionSwitch", 1f);
            if (m.HasProperty("_EmissionMultiplier")) m.SetFloat("_EmissionMultiplier", 0.28f);
            if (m.HasProperty("_EmissionUsePower")) m.SetFloat("_EmissionUsePower", 0f);
            if (m.HasProperty("_EmissionJitter")) m.SetFloat("_EmissionJitter", 0f);
            m.EnableKeyword("_EMISSION");
            return m;
        }

        /// <summary>
        /// 做一份「电浆炮」模板：从 LDB 里按名字找原版预制体，取它 lod0 的 5 块网格，
        /// 摆成和原版一致的三段结构 —— 底座 / 围壳 / 活塞静止，炮身（p3·p4）挂在
        /// `gun` 节点下，绕原版 `_Pivot` 俯仰。
        ///
        /// 子节点一律用**模型原始坐标**，缩放（<see cref="C.PlasmaScale"/>）与 180° 转向
        /// 都挂在模板根节点上：模型炮口朝 −Z，转 180° 后才对得上我们「+Z 为正向」的约定，
        /// 而炮口世界坐标由 <c>gun.TransformPoint</c> 自动带上根节点的缩放，不用手乘。
        /// </summary>
        private void BuildPlasmaTemplate()
        {
            try
            {
                ModelProtoSet set = LDB.models;
                if (set == null || set.modelArray == null)
                {
                    Plugin.Log.LogWarning("电浆炮: LDB.models 还没就绪，塔顶暂时沿用激光塔");
                    return;
                }
                ModelProto[] models = set.modelArray;
                GameObject prefab = null;
                for (int i = 1; i < models.Length; i++)
                {
                    ModelProto mp = models[i];
                    if (mp == null || mp.prefabDesc == null)
                        continue;
                    GameObject pf = mp.prefabDesc.prefab;
                    if (pf == null || pf.name != C.PlasmaModelName)
                        continue;
                    prefab = pf;
                    break;
                }
                if (prefab == null)
                {
                    Plugin.Log.LogWarning("电浆炮: LDB 里没找到模型 " + C.PlasmaModelName +
                                          "，塔顶 18 座暂时沿用激光塔");
                    return;
                }

                var src = new Transform[5];
                for (int i = 0; i < 5; i++)
                {
                    src[i] = FindDeep(prefab.transform, C.PlasmaModelName + "-lod0-" + i);
                    if (src[i] == null)
                    {
                        Plugin.Log.LogWarning("电浆炮: 预制体缺少部件 " + C.PlasmaModelName + "-lod0-" + i);
                        return;
                    }
                }

                MeshRenderer srcMr = src[0].GetComponent<MeshRenderer>();
                _plasmaMat = MakePlasmaMaterial(srcMr != null ? srcMr.sharedMaterial : null);

                var tpl = new GameObject("plasma-tpl");
                tpl.layer = 0;
                tpl.SetActive(false);
                UnityEngine.Object.DontDestroyOnLoad(tpl);
                Transform rt = tpl.transform;

                Transform AddPart(Transform parent, int idx, Vector3 pos)
                {
                    var go = new GameObject("p" + idx);
                    go.layer = 0;
                    go.transform.SetParent(parent, false);
                    go.transform.localPosition = pos;
                    MeshFilter mf = src[idx].GetComponent<MeshFilter>();
                    go.AddComponent<MeshFilter>().sharedMesh = mf != null ? mf.sharedMesh : null;
                    var mr = go.AddComponent<MeshRenderer>();
                    mr.sharedMaterial = _plasmaMat;
                    mr.shadowCastingMode = ShadowCastingMode.On;
                    // 和激光塔一个口径：不接收阴影，否则在碟体投影里整片发黑。
                    mr.receiveShadows = false;
                    mr.lightProbeUsage = LightProbeUsage.BlendProbes;
                    mr.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes;
                    return go.transform;
                }

                AddPart(rt, 0, Vector3.zero);                       // 蝶形底座
                AddPart(rt, 1, Vector3.zero);                       // 偏航围壳
                AddPart(rt, 2, src[2].localPosition);               // 液压活塞

                var gun = new GameObject("gun");
                gun.layer = 0;
                gun.transform.SetParent(rt, false);
                gun.transform.localPosition = new Vector3(0f, C.PlasmaPivotY, C.PlasmaPivotZ);
                Vector3 pivot = gun.transform.localPosition;
                AddPart(gun.transform, 3, src[3].localPosition - pivot);
                AddPart(gun.transform, 4, src[4].localPosition - pivot);

                _plasmaTpl = tpl;
                Plugin.Log.LogInfo("电浆炮模型: 原版 " + C.PlasmaModelName + " lod0 五件（底座/围壳/活塞/炮身×2），" +
                                   "缩放 " + C.PlasmaScale.ToString("0.00") + "（高 " +
                                   (8.32f * C.PlasmaScale).ToString("0.00") + "m、底径 " +
                                   (11.26f * C.PlasmaScale).ToString("0.00") + "m），" +
                                   "俯仰枢轴=(" + C.PlasmaPivotY + ", " + C.PlasmaPivotZ + ")，" +
                                   "贴图=原版 turret-plasma-lod0-a/n/s，shader=PBR Standard");
            }
            catch (System.Exception e)
            {
                _plasmaTpl = null;
                Plugin.Log.LogError("电浆炮模型构建失败（塔顶沿用激光塔）: " + e);
            }
        }

        private Rig CreateRig(PlanetFactory factory, int entityId)
        {
            try
            {
                var root = new GameObject("hub-rig");
                root.layer = 0;

                var rig = new Rig { Root = root };
                int n = Mathf.Min(C.TurretCount, StationTurretGeometry.Slots.Length);
                rig.Turret = new Transform[n];
                rig.Angle = new float[n];
                rig.Speed = new float[n];
                rig.LaserId = new int[n * C.TurretMuzzles.Length];
                rig.FireCd = new float[n];
                rig.TargetEnemy = new int[n];
                rig.NoAmmo = new bool[n];
                rig.Gun = new Transform[n];
                rig.Space = new bool[n];
                rig.Candidates = new Tgt[C.TurretCount + 4];
                rig.GIdx = new int[C.TurretCount + 4];
                rig.AIdx = new int[C.TurretCount + 4];
                rig.Lock = new float[n];
                rig.Ignore = new int[8];
                rig.IgnoreAstro = new int[8];
                rig.IgnoreT = new float[8];
                rig.ScanTimer = 0f;

                // ---- 站体本体 ----
                // 【0.9.76】默认交回原版 GPU 实例化（= 0.9.50 的做法）：站体由游戏统一喂光照、
                // 逐个 submesh 按自己材质的队列排序，基座 4 座激光塔的明暗和激光射线的遮挡
                // 才会和 0.9.50 一致。0.9.63 ~ 0.9.75 自己画的那些副作用（塔底发白糊掉、
                // 激光被挡）就是这么来的。
                // 只有原版这条路当前真的画不出来（实例没挂上 / 表里没这一格）时，
                // 才退回自绘，保证「站体不会整块不见」。路线见 C.BodyRenderMode。
                bool selfDraw = StationRender.WantSelfDraw(factory, entityId);
                if (selfDraw)
                {
                    MeshRenderer bmr, fmr;
                    if (StationRender.BuildSelfBody(root.transform, out bmr, out fmr))
                    {
                        rig.Body = bmr;
                        rig.BodyFx = fmr;
                    }
                }
                StationRender.LogRoute(selfDraw);

                // 模板可能因为换星球 / 场景重载被销毁，这里补一次。
                if (_plasmaTpl == null)
                    BuildPlasmaTemplate();

                int plasmaCount = 0;
                for (int i = 0; i < n; i++)
                {
                    TurretSlot slot = StationTurretGeometry.Slots[i];
                    var go = new GameObject("turret-" + i);
                    go.layer = 0;
                    go.transform.SetParent(root.transform, false);
                    // 塔顶跟着 BodyScale 一起长；基座 4 座原样（ScaleBody 内部按 y 判断）。
                    go.transform.localPosition = C.ScaleBody(slot.Pivot);
                    go.transform.localRotation = Quaternion.Euler(0f, slot.Yaw, 0f);

                    // 【0.9.24】塔顶 18 座 = 原版磁化电浆炮（只打空中），
                    // 基座 4 座 = 原来的激光塔（只打地面）。
                    bool plasma = i < C.PlasmaTopCount && _plasmaTpl != null;
                    rig.Gun[i] = null;
                    rig.Space[i] = plasma;

                    if (plasma)
                    {
                        GameObject inst = Instantiate(_plasmaTpl, go.transform, false);
                        inst.name = "plasma";
                        inst.transform.localPosition = new Vector3(0f, C.PlasmaLift, 0f);
                        // 模型炮口朝 −Z，转 180° 让 +Z 成为正向，跟瞄准公式对齐。
                        inst.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
                        inst.transform.localScale = Vector3.one * C.PlasmaScale;
                        inst.SetActive(true);
                        rig.Gun[i] = inst.transform.Find("gun");
                        plasmaCount++;
                    }
                    else
                    {
                        go.AddComponent<MeshFilter>().sharedMesh = _turretMesh;
                        var mr = go.AddComponent<MeshRenderer>();
                        mr.sharedMaterials = _turretMats;
                        mr.shadowCastingMode = ShadowCastingMode.On;
                        // 【0.9.21】不接收阴影。塔顶 18 座正好在碟体的投影里、基座 4 座在裙边
                        // 投影里，一接收阴影就只剩环境光 —— 而环境光在没有反射探针的场景里
                        // 几乎为 0（原版建筑走 BatchRenderer，是游戏统一喂光照，不吃这一套）。
                        // 炮塔不接收阴影后永远按「太阳直射」着色，配合材质侧金属度归零
                        // （见 StationMesh.BrightenForTurret），实机不会再出现整片发黑。
                        mr.receiveShadows = false;
                        // 探针仍开：有探针时能拿到一点环境色，没有就自动退回环境光，不会报错。
                        mr.lightProbeUsage = LightProbeUsage.BlendProbes;
                        mr.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes;
                    }

                    rig.Turret[i] = go.transform;
                    rig.FireCd[i] = 0f;
                    rig.TargetEnemy[i] = -1;
                    // 每座转速略有差异：0.62 ~ 0.90 倍基准
                    rig.Speed[i] = C.TurretSweepSpeed * (0.62f + 0.28f * (((i * 37) % 11) / 11f));
                    rig.Angle[i] = 0f;
                }
                if (plasmaCount > 0)
                    Plugin.Log.LogInfo("塔顶武器: " + plasmaCount + " 座换成原版磁化电浆炮（只打空中/太空目标），" +
                                       "基座 " + (n - plasmaCount) + " 座仍是高频激光塔（只打地面）；" +
                                       "警戒范围（0.9.47 起全部读原版 prefab）：基座对地 " +
                                       GroundRange().ToString("0") + " m / 塔顶对空 " +
                                       AirRange().ToString("0") + " m / 塔顶对太空 " +
                                       SpaceRange().ToString("0") + " m —— " +
                                       "黑雾只有进入对应范围才会被锁定攻击，且空中目标必须在站址切平面以上" +
                                       "（中继站默认不打，见配置 Turret/AttackRelay）");

                // 光柱本体：原版黑雾中继站自带的那段特效网格（StationBeam 负责搬过来）。
                // 不用 Graphics.DrawMesh，也不塞进建筑 prefab —— 普通 MeshRenderer ，
                // 和炮塔同一条渲染路径，材质用中继站自己的 Unlit Alpha（关掉 instancing）。
                if (StationBeam.Ensure())
                {
                    var bg = new GameObject("beam");
                    bg.layer = 0;
                    bg.transform.SetParent(root.transform, false);
                    bg.transform.localPosition = StationBeam.LocalPos;
                    bg.transform.localScale = Vector3.one * StationBeam.LocalScale;
                    bg.AddComponent<MeshFilter>().sharedMesh = StationBeam.BeamMesh;
                    var bmr = bg.AddComponent<MeshRenderer>();
                    bmr.sharedMaterial = StationBeam.BeamMaterial;
                    bmr.shadowCastingMode = ShadowCastingMode.Off;
                    bmr.receiveShadows = false;
                    bmr.lightProbeUsage = LightProbeUsage.Off;
                    bmr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                    rig.Beam = bg;
                }

                // 光柱流光环：只做上下平移，挂在站根节点下（localPosition 相对地面基座）
                int nb = Mathf.Max(1, C.BeamRingCount);
                rig.BeamRing = new Transform[nb];
                for (int b = 0; b < nb; b++)
                {
                    var rg = new GameObject("beam-ring-" + b);
                    rg.layer = 0;
                    rg.transform.SetParent(root.transform, false);
                    rg.AddComponent<MeshFilter>().sharedMesh = _beamRingMesh;
                    var rmr = rg.AddComponent<MeshRenderer>();
                    rmr.sharedMaterials = _beamRingMats;
                    rmr.shadowCastingMode = ShadowCastingMode.Off;
                    rmr.receiveShadows = false;
                    rmr.lightProbeUsage = LightProbeUsage.Off;
                    rmr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                    rig.BeamRing[b] = rg.transform;
                }

                // 4 条细传输带：底座 ⇄ 塔顶，除能量外还传「信息与待运物资」。
                // 网格与主光柱是同一段（中继站 eff），只是横向压窄、纵向按
                // SignalY0..SignalY1 重新落位 —— 这才是中继站那种「几条细带」的读感，
                // 自己拿棱柱拼出来的永远是一根柱子。
                if (StationBeam.Ready)
                {
                    int ns = Mathf.Max(1, C.SignalCount);
                    int per = Mathf.Max(1, Mathf.RoundToInt(C.CargoPerBand));
                    rig.Signal = new Transform[ns];
                    rig.Cargo = new Transform[ns * per];

                    float srcH = Mathf.Max(0.001f, StationBeam.SourceHeight);
                    float sy = (C.SignalY1 - C.SignalY0) / srcH;
                    float sxz = StationBeam.LocalScale * C.SignalWidthScale;
                    // 源网格底端在 SourceMinY，缩放后为 SourceMinY·sy；要落到 SignalY0 就补这个差
                    float baseY = C.SignalY0 - StationBeam.SourceMinY * sy;

                    for (int i = 0; i < ns; i++)
                    {
                        float a = Mathf.PI * 2f * i / ns;
                        var sg = new GameObject("signal-band-" + i);
                        sg.layer = 0;
                        sg.transform.SetParent(root.transform, false);
                        sg.transform.localPosition =
                            new Vector3(Mathf.Cos(a) * C.SignalR, baseY, Mathf.Sin(a) * C.SignalR);
                        sg.transform.localRotation = Quaternion.Euler(0f, -a * Mathf.Rad2Deg, 0f);

                        var inner = new GameObject("mesh");
                        inner.layer = 0;
                        inner.transform.SetParent(sg.transform, false);
                        inner.transform.localScale = new Vector3(sxz, sy, sxz);
                        inner.AddComponent<MeshFilter>().sharedMesh = StationBeam.BeamMesh;
                        var bmr = inner.AddComponent<MeshRenderer>();
                        Material sm = StationBeam.SignalMaterial(i);
                        bmr.sharedMaterial = sm != null ? sm : StationBeam.BeamMaterial;
                        bmr.shadowCastingMode = ShadowCastingMode.Off;
                        bmr.receiveShadows = false;
                        bmr.lightProbeUsage = LightProbeUsage.Off;
                        bmr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                        rig.Signal[i] = sg.transform;
                    }

                    // 货箱光点：每条带 per 个，沿带子往上走 —— 这就是「包含物资」的那一项
                    for (int k = 0; k < rig.Cargo.Length; k++)
                    {
                        var cg = new GameObject("cargo-" + k);
                        cg.layer = 0;
                        cg.transform.SetParent(root.transform, false);
                        cg.AddComponent<MeshFilter>().sharedMesh = StationMesh.GetCargoMesh();
                        var cmr = cg.AddComponent<MeshRenderer>();
                        cmr.sharedMaterials = StationMesh.CargoMaterials();
                        cmr.shadowCastingMode = ShadowCastingMode.Off;
                        cmr.receiveShadows = false;
                        cmr.lightProbeUsage = LightProbeUsage.Off;
                        cmr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                        rig.Cargo[k] = cg.transform;
                    }

                    Plugin.Log.LogInfo("传输带: " + ns + " 条（半径 " + C.SignalR + "m，" +
                                       C.SignalY0 + "~" + C.SignalY1.ToString("0.0") + "m，" +
                                       "每条宽约 " + (5.0f * sxz).ToString("0.00") + "m）+ 货箱光点 " +
                                       rig.Cargo.Length + " 个");
                }

                var sh = new GameObject("shield");
                sh.layer = 0;
                sh.transform.SetParent(root.transform, false);
                sh.AddComponent<MeshFilter>().sharedMesh = _shieldMesh;
                var smr = sh.AddComponent<MeshRenderer>();
                smr.sharedMaterials = _shieldMats;
                smr.shadowCastingMode = ShadowCastingMode.Off;
                smr.receiveShadows = false;
                smr.lightProbeUsage = LightProbeUsage.Off;
                smr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                rig.Shield = smr;

                return rig;
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogError("创建炮塔挂点失败: " + e);
                return null;
            }
        }

        // ================= 炮塔实战 =================

        /// <summary>空闲扫掠（原行为）：绕自身 Y 轴慢慢转。</summary>
        private static void SweepOne(Rig rig, int t, float dt)
        {
            rig.Angle[t] += rig.Speed[t] * dt;
            float yaw = StationTurretGeometry.Slots[t].Yaw + rig.Angle[t];
            rig.Turret[t].localRotation = Quaternion.Euler(0f, yaw, 0f);
        }

        /// <summary>
        /// 扫一遍可打的目标（每 0.35 s 一次）。两个来源：
        /// ① <c>factory.enemyPool</c> —— 行星本地敌人（黑雾基地刷出的地面/飞行单位）；
        /// ② 【0.9.40】<c>factory.sector.enemyPool</c> —— 星区敌人（黑雾母巢舰队）。
        ///
        /// 为什么以前对太空舰队「没有任何效果」：舰队根本不在行星池里，② 从来没扫过；
        /// 伤害入口 <see cref="Fire"/> 用的 DamageGroundObjectByLocalCaster 也只认行星池。
        /// 原版磁化电浆炮（TurretComponent.Search_Plasma）是从 factory.spaceHashSystemDynamic
        /// 读星区敌人的行星本地坐标来打 —— 但那个哈希只在 defenseSystem.turretEnableDefenseSpace
        /// 打开时才更新（行星上造过原版电浆炮才会自动开），没造过的存档里是关的。
        /// 所以这里不走哈希，直接把星区敌人经 TransformFromAstro → InverseTransformToAstro
        /// 换算到行星本地坐标（与原版同一换算链），再按监控范围过滤。
        ///
        /// 【0.9.43 修「塔顶武器不会攻击太空黑雾」】0.9.40 的塔顶射程写死 600 m，
        /// 而黑雾舰队在 1000~6000 m 的轨道上就开始对地炮击，600 m 永远够不到；
        /// 现在射程改读原版磁化电浆炮 prefab 的 <c>turretSpaceAttackRange</c>（6500 m），
        /// 星区目标也一律归塔顶电浆炮（不再按高度错分给 140 m 的基座激光塔）。
        /// </summary>
        private static int Scan(PlanetFactory factory, Vector3 origin, Tgt[] buf)
        {
            if (buf == null || factory.enemyPool == null)
                return 0;

            EnemyData[] pool = factory.enemyPool;
            int n = 0;
            int cursor = Mathf.Min(pool.Length, factory.enemyCursor);
            // 【0.9.47】两个圈都改读原版 prefab（见 GroundRange / AirRange）：
            //   · 基座 4 座 = 高频激光塔 → 原版激光塔自己的对地射程；
            //   · 塔顶 18 座 = 磁化电浆炮 → 原版电浆炮自己的对空射程。
            // 0.9.40~0.9.46 基座写死 140；塔顶更离谱 —— 把「太空射程 6500 m」直接当成
            // 对空射程用，在半径只有 200 m 的行星上等于整个空域无差别锁定。
            float rg = GroundRange();
            float ra = AirRange();
            float rgs = SpaceRange();
            // 坐标合法性上限：地面目标在行星半径量级；星区目标换算到行星本地后最远也就
            // 射程量级。0.9.40 写死 6000，射程提到 6500 后会把近轨道目标误杀，这里跟着放宽。
            float lim = Mathf.Max(6000f, rgs * 1.5f);
            // 站址的「上」：行星本地坐标以球心为原点，origin 的方向就是当地天顶。
            Vector3 up = origin.sqrMagnitude > 1e-6f ? origin.normalized : Vector3.up;
            // 【0.9.48】行星半径：地面圈必须按**地表弧长**量，不能拿切平面弦长当距离。
            float pr = factory.planet != null ? factory.planet.realRadius : 200f;

            for (int i = 1; i < cursor; i++)
            {
                EnemyData e = pool[i];
                if (e.id != i || e.id <= 0 || e.isInvincible)
                    continue;

                Vector3 p = (Vector3)e.pos;
                // 星区坐标/异常坐标直接排除（行星本地目标的坐标都在行星半径量级内）
                if (Mathf.Abs(p.x) > lim || Mathf.Abs(p.z) > lim || Mathf.Abs(p.y) > lim)
                    continue;

                // 【0.9.47 修「塔顶武器会打地面」】
                // 旧口径 height = p.y - origin.y 根本不是在量高度：行星本地坐标里 y 只是
                // 一条普通坐标轴，只有站在南北极时它才近似天顶。站点在赤道上时，同一高度、
                // 正东 100 m 的**地面**黑雾 y 差就有 100 → height >= 95 判成「空中」，
                // 塔顶电浆炮于是跑去打地面目标（玩家报的就是这个）。
                // 正确做法：把位移分解到「天顶 / 切平面」两个方向 ——
                //   · alt = v·up  径向高度（正 = 在站址上方）
                // 这一条与站点在赤道还是两极完全无关：up 取的是站址自己的天顶方向，
                // 不是世界 y 轴。0.9.47 起北/南极、赤道、任意纬度都用同一套判定。
                Vector3 v = p - origin;
                float alt = Vector3.Dot(v, up);

                // 「空中目标」与原版 TurretComponent.IsAirEnemy() 同一口径：
                // protoId 8129 / 8130 = 黑雾飞行单位；再留一条径向高度兜底给别的 mod，
                // 免得它们自定义的飞行单位全被当成地面。地形起伏（±50 m）不会误判。
                bool air = e.protoId == 8129 || e.protoId == 8130 || alt >= C.PlasmaAirHeight;

                // 【0.9.48 修「警戒圈明显比标称的大」】距离分两个口径：
                //   · 地面目标 → 沿地表的**弧长** arc = R·θ（θ = 站址天顶与目标方向的夹角）。
                //     这才是玩家眼里的「走过去还有多远」，也与「半径 r 米的警戒圈」字面一致；
                //   · 空中目标 → 直线距离 |v|（飞行单位不在球面上，没有弧长可言）。
                // 0.9.40~0.9.47 一律用切平面弦长 sqrt(|v|²−alt²)：在半径 200 m 的行星上
                // 它把 **155 m** 的地面距离量成 140 m，圈越大偏得越多（弦长 = R·sinθ < R·θ）。
                float arc;
                if (air)
                {
                    arc = v.magnitude;
                }
                else
                {
                    float pl = p.magnitude;
                    float cosA = pl > 1e-4f ? Vector3.Dot(up, p / pl) : 1f;
                    arc = pr * Mathf.Acos(Mathf.Clamp(cosA, -1f, 1f));
                }

                float r = air ? ra : rg;

                // 视界 / 地下：
                //   · 空中目标必须在地平线以上（alt ≥ −3 m）—— 否则就是隔着行星 / 穿地开火；
                //   · 地面目标与「同弧长处的球面」比：球面在 arc 米外本来就低 arc²/(2R)
                //     （140 m 处低 49 m），这是正常曲率；再低 12 m 以上才是真的沉进地里
                //     或跑到了行星背面 —— 旧代码用 alt ≥ −max(r,95) 放得太宽，
                //     行星正背面的目标 horiz² 会退化成 ~0，被当成「就在正下方」。
                if (air)
                {
                    if (alt < -3f)
                        continue;
                }
                else if (alt < -(arc * arc) / (2f * pr) - 12f)
                {
                    continue;
                }

                if (arc > r)
                    continue;

                AddTgt(buf, ref n, new Tgt
                {
                    Id = i,
                    Pos = p,
                    Air = air,
                    Height = alt,
                    Dist2 = v.sqrMagnitude,
                });
            }

            // ---- 【0.9.40】星区敌人：黑雾母巢舰队 / 中继站 ----
            SpaceSector sector = factory.sector;
            if (sector == null || sector.enemyPool == null)
                return n;

            EnemyData[] spool = sector.enemyPool;
            int scur = Mathf.Min(spool.Length, sector.enemyCursor);
            float radius = factory.planet != null ? factory.planet.realRadius : 200f;
            Vector3 originDir = up;

            int hiveCount = 0, inRange = 0, badCoord = 0, sunk = 0;
            float nearD2 = float.MaxValue, nearAlt = 0f;

            for (int i = 1; i < scur; i++)
            {
                ref EnemyData e = ref spool[i];
                if (e.id != i || e.id <= 0 || e.isInvincible)
                    continue;
                // 只打母巢名下的目标：DamageObject 的星区分支按 target.astroId 扣
                // sector.enemyPool 的血，astroId 不是母巢的打下去也分不对（原版
                // Search_Plasma 选出来后写的就是 originAstroId）。
                if (!sector.IsHiveAstro(e.originAstroId))
                    continue;

                // 只处理本星系的母巢：sector.enemyPool 是全银河共用的池，后期存档里
                // 其它星系的母巢单位可能有上万条 —— 全部做一遍宇宙坐标换算会拖帧，
                // 原版 DFSDynamicHashSystem 也只遍历 this.planetData.star 名下的母巢。
                if (sector.dfHivesByAstro != null)
                {
                    int hi = e.originAstroId - 1000000;
                    if (hi >= 0 && hi < sector.dfHivesByAstro.Length)
                    {
                        EnemyDFHiveSystem hive = sector.dfHivesByAstro[hi];
                        if (hive != null && hive.starData != null &&
                            hive.starData.id != factory.planet.star.id)
                            continue;
                    }
                }

                // 中继站：原版属于「上层空域」，磁化电浆炮默认不打 —— 打中继站会快速
                // 拉高母巢威胁、可能招来整巢报复（见 Plugin.AttackRelay）。
                if (e.dfRelayId > 0 && !Plugin.AttackRelay)
                    continue;

                hiveCount++;

                // 星区坐标 → 行星本地坐标。e.pos 是它所属天体（astroId）的本地坐标，
                // 先换到宇宙坐标，再换到本行星的本地坐标（与 DFSDynamicHashSystem.GameTick
                // 完全同一套调用）。
                VectorLF3 lpos = e.pos;
                sector.TransformFromAstro_ref(e.astroId, out VectorLF3 upos, ref lpos);
                sector.InverseTransformToAstro_ref(factory.planet.astroId, ref upos, out VectorLF3 lf);
                Vector3 p = (Vector3)lf;
                if (p.sqrMagnitude < 1e-4f || Mathf.Abs(p.x) > lim ||
                    Mathf.Abs(p.z) > lim || Mathf.Abs(p.y) > lim)
                {
                    badCoord++;
                    continue;
                }

                // 高度按「离地表的径向距离」算（星区敌人的 pos 是行星本地坐标，
                // 不能像地面敌人那样只比 y 轴）。
                float alt = p.magnitude - radius;
                if (alt < -5f)
                {
                    sunk++;                         // 已沉进行星体（降落/回收中），不追
                    continue;
                }

                float d2 = (p - origin).sqrMagnitude;
                if (d2 < nearD2)
                {
                    nearD2 = d2;
                    nearAlt = alt;
                }

                // 视界：从站基座看出去，目标必须在基座切平面以上。
                // 0.9.40 用的是「与站址径向夹角 < 101°」的粗判 —— 600 m 射程时还看不出
                // 问题；现在射程按原版改成 6500 m，能覆盖小半个行星，行星背面/地平线
                // 以下的舰队会被「隔着星球」锁定，必须按切平面判。
                if (Vector3.Dot(p - origin, originDir) < 0f)
                    continue;

                if (d2 > rgs * rgs)
                    continue;

                inRange++;
                AddTgt(buf, ref n, new Tgt
                {
                    Id = i,
                    AstroId = e.originAstroId,
                    Pos = p,
                    // 【0.9.43】星区目标（轨道/太空）一律归塔顶电浆炮：基座激光塔只打
                    // 地面，140 m 射程也够不到轨道目标。
                    Air = true,
                    Height = alt,
                    Dist2 = d2,
                });
            }

            LogSpaceScan(scur, hiveCount, inRange, badCoord, sunk, nearD2, nearAlt, rgs);
            return n;
        }

        /// <summary>
        /// 【0.9.47】三个警戒圈一次性读齐，读不到才退回 <see cref="C"/> 里的常量。
        ///
        /// 口径照原版 <c>TurretComponent</c>：
        ///   · 行星本地目标（地面 / 空中）→ <c>prefabDesc.turretMaxAttackRange</c>
        ///     （<c>Search_Laser</c> / <c>Search_Plasma</c> 与 <c>CheckEnemyIsInAttackRange</c>
        ///     行星分支全程只用这一个值）；
        ///   · 星区目标（母巢舰队 / 中继站）→ <c>prefabDesc.turretSpaceAttackRange</c>
        ///     （<c>CheckTargetValidBeforeShoot</c> 的星区分支）。
        ///
        /// **地面圈从外壳往外量**（【0.9.48】）：原版高频激光塔对地只有 **40 m**，那是
        /// 「炮塔 → 圈边」的距离；本站 4 座激光装在半径 43 m 的外壳上，所以
        /// 地面圈 = 43 + 40 = **83 m**，按**地表弧长**量。
        /// 0.9.40~0.9.47 是 40 × 3.5 = 140 m：从轴线量、还按切平面弦长比，
        /// 在半径 200 m 的行星上等于让玩家看着敌人在 155 m 外就挨打 —— 而且那时目标
        /// 已经沉到切平面下 47 m（越过地平线），这就是「离得还远就开火」的来源。
        /// 塔顶对空仍按 <see cref="C.TurretRangeScale"/> 放大（140 × 3.5 = 490 m，按直线距离量）。
        /// 太空射程**不缩放**：6500 m 是轨道口径，本来就覆盖整颗行星。
        ///
        /// 0.9.43 只把「太空」那一档改成了读 prefab，行星这一档还写着死数 140；
        /// 而塔顶的「对空」干脆借用了太空档（6500 m）—— 在半径 200 m 的行星上等于
        /// 全空域锁定，这正是玩家看到的「警戒范围不对」。
        /// </summary>
        private static void EnsureRanges()
        {
            if (_rangesReady)
                return;
            _rangesReady = true;

            float g = PrefabTurretRange(ETurretType.Laser, false);
            float a = PrefabTurretRange(ETurretType.Plasma, false);
            float s = PrefabTurretRange(ETurretType.Plasma, true);

            _groundRange = g > 0f ? C.TurretHullRadius + g : C.TurretRange;
            _airRange = a > 0f ? a * C.TurretRangeScale : C.TurretRangeAir;
            _spaceRange = s > 0f ? s : C.TurretRangeSpace;

            if (_rangeLogged)
                return;
            _rangeLogged = true;
            // 【0.9.74】把「原版读到的值」和「兜底值」分开打：以前只打最终值，
            // 6500 到底是 prefab 的原值还是 C.TurretRangeSpace 兜底，日志里看不出来。
            Plugin.Log.LogInfo("炮塔警戒范围: 基座激光(对地)=" + _groundRange.ToString("0") + " m" +
                               "（外壳 " + C.TurretHullRadius.ToString("0") + " m + 原版激光塔 " +
                               g.ToString("0") + " m" + (g > 0f ? "" : "【读不到，用兜底】") +
                               "，按**地表弧长**量） / " +
                               "塔顶电浆(对空)=" + _airRange.ToString("0") + " m" +
                               "（原版磁化电浆炮 " + a.ToString("0") + " m" + (a > 0f ? "" : "【读不到，用兜底】") +
                               " × " + C.TurretRangeScale.ToString("0.##") + "，按直线距离量） / " +
                               "星区(太空)=" + _spaceRange.ToString("0") + " m" +
                               "（prefab turretSpaceAttackRange=" + s.ToString("0") +
                               (s > 0f ? "" : "【读不到，退到兜底常量 " + C.TurretRangeSpace.ToString("0") + "】") +
                               "，不缩放）；地面目标必须在地平线上；空中目标必须在站址天顶以上");
            DumpTurretPrefabs();
        }

        /// <summary>
        /// 【0.9.74】一次性把 LDB 里所有「炮塔类」物品的射程打出来。
        ///
        /// 只为回答一个具体问题：日志里的「对太空 6500 m」到底是游戏 prefab 的原值，
        /// 还是我们读不到之后退的兜底常量。扫描逻辑和 <see cref="PrefabTurretRange"/> 完全一致
        /// （同样是 Plasma / LocalPlasma 两种类型都收），所以这里列出的最大值就是它读到的值。
        /// </summary>
        private static void DumpTurretPrefabs()
        {
            try
            {
                ItemProto[] items = LDB.items?.dataArray;
                if (items == null)
                    return;
                var sb = new StringBuilder("[炮塔 prefab 扫描]");
                int n = 0;
                for (int i = 0; i < items.Length; i++)
                {
                    ItemProto it = items[i];
                    if (it == null || it.prefabDesc == null || !it.prefabDesc.isTurret)
                        continue;
                    ETurretType tt = it.prefabDesc.turretType;
                    if (tt != ETurretType.Plasma && tt != ETurretType.LocalPlasma &&
                        tt != ETurretType.Laser)
                        continue;
                    sb.Append(" | ").Append(it.name)
                      .Append("(").Append(tt).Append(")")
                      .Append(" 对地=").Append(it.prefabDesc.turretMaxAttackRange.ToString("0"))
                      .Append(" 太空=").Append(it.prefabDesc.turretSpaceAttackRange.ToString("0"));
                    n++;
                }
                Plugin.Log.LogInfo(n > 0 ? sb.ToString() : "炮塔 prefab 扫描: 一个都没扫到（LDB 未就绪？）");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("炮塔 prefab 扫描失败: " + e.Message);
            }
        }

        /// <summary>基座激光塔（对地）警戒圈。</summary>
        private static float GroundRange()
        {
            EnsureRanges();
            return _groundRange;
        }

        /// <summary>
        /// 【0.9.66】基座激光警戒圈（米，地面按地表弧长量）。
        /// 对外公开只为一件事：电磁干扰带的半径必须与它**完全一致**，
        /// 不允许再单独维护一份半径常量（旧版 53 m 与激光 83 m 对不上）。
        /// </summary>
        public static float GroundRangeMeters
        {
            get { return GroundRange(); }
        }

        /// <summary>塔顶电浆炮（对空）警戒圈 —— 行星本地目标，不含太空。</summary>
        private static float AirRange()
        {
            EnsureRanges();
            return _airRange;
        }

        /// <summary>塔顶电浆炮的太空警戒圈（星区敌人）。</summary>
        private static float SpaceRange()
        {
            EnsureRanges();
            return _spaceRange;
        }

        /// <summary>
        /// 扫 <c>LDB.items</c> 取某一类原版炮塔的射程上限，读不到返回 0（调用方决定兜底）。
        /// 不写死 item id：语言 / ID 变动都不受影响；同类型有多件时取最大值。
        /// </summary>
        private static float PrefabTurretRange(ETurretType type, bool space)
        {
            float v = 0f;
            try
            {
                ItemProto[] items = LDB.items?.dataArray;
                if (items != null)
                {
                    for (int i = 0; i < items.Length; i++)
                    {
                        ItemProto it = items[i];
                        if (it == null || it.prefabDesc == null || !it.prefabDesc.isTurret)
                            continue;
                        ETurretType tt = it.prefabDesc.turretType;
                        // 【0.9.48】磁化电浆炮在 LDB 里有 Plasma / LocalPlasma 两个类型：
                        // 只按 Plasma 扫会拿到 0（那一个只填了 turretSpaceAttackRange），
                        // 行星本地那份在 LocalPlasma 上 —— 实测值 140 m。两个都收。
                        if (type == ETurretType.Plasma)
                        {
                            if (tt != ETurretType.Plasma && tt != ETurretType.LocalPlasma)
                                continue;
                        }
                        else if (tt != type)
                        {
                            continue;
                        }
                        float r = space ? it.prefabDesc.turretSpaceAttackRange
                                        : it.prefabDesc.turretMaxAttackRange;
                        if (r > v)
                            v = r;
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("读取原版炮塔射程失败（" + type + "）: " + e.Message);
            }

            if (v < 5f)
                v = 0f;                 // 没读到 / 异常值 → 交给调用方用兜底常量
            return v;
        }

        private static float _groundRange;
        private static float _airRange;
        private static float _spaceRange;
        private static bool _rangesReady;
        private static bool _rangeLogged;

        /// <summary>
        /// 【0.9.43】星区扫描诊断：只有当本星系母巢有单位在行星本地坐标里时才打，
        /// 5 s 一条。用于实机确认「塔顶到底看没看见太空黑雾」：
        /// 池 = 星区 enemyCursor；母巢目标 = originAstroId 属于母巢的条目；
        /// 最近 = 换算到行星本地后离站最近的目标；进入范围 = 通过视界 + 射程过滤的数量。
        /// 【0.9.47】「最近=无」时按原因分开写（坐标越限 / 沉进地表 / 真的没有），
        /// 原来一律写「超出行星本地坐标范围」，会把「目标在轨道上太低」误报成换算问题。
        /// </summary>
        private static void LogSpaceScan(int poolCursor, int hiveCount, int inRange, int badCoord,
                                         int sunk, float nearD2, float nearAlt, float range)
        {
            if (hiveCount <= 0)
                return;
            bool near = nearD2 < float.MaxValue;
            float now = Time.time;
            if (now < _spaceLogT + (near ? 5f : 30f))
                return;
            _spaceLogT = now;

            string nearText;
            if (near)
                nearText = Mathf.Sqrt(nearD2).ToString("0") + " m（离地 " + nearAlt.ToString("0") + " m）";
            else if (badCoord > 0)
                nearText = "无（" + badCoord + " 个换算后不在行星本地范围）";
            else if (sunk > 0)
                nearText = "无（" + sunk + " 个已沉进行星体）";
            else
                nearText = "无";
            Plugin.Log.LogInfo("星区扫描: 池=" + poolCursor + " 母巢目标=" + hiveCount +
                               " 最近=" + nearText + " 塔顶太空射程=" + range.ToString("0") +
                               " m 进入范围=" + inRange);
        }

        private static float _spaceLogT = -10f;

        /// <summary>候选表插入：满了就顶掉最远的一个。</summary>
        private static void AddTgt(Tgt[] buf, ref int n, in Tgt t)
        {
            if (n < buf.Length)
            {
                buf[n++] = t;
                return;
            }
            int worst = 0;
            for (int k = 1; k < n; k++)
                if (buf[k].Dist2 > buf[worst].Dist2)
                    worst = k;
            if (t.Dist2 < buf[worst].Dist2)
                buf[worst] = t;
        }

        /// <summary>
        /// 目标是否还活着（每帧验一次，不用等下一次 Scan）。
        /// 【0.9.40】astroId &gt; 0 时验星区池，否则验行星池。
        /// </summary>
        private static bool Alive(PlanetFactory factory, int id, int astroId)
        {
            if (factory == null || id <= 0)
                return false;
            if (astroId > 0)
            {
                SpaceSector sector = factory.sector;
                if (sector == null || sector.enemyPool == null || id >= sector.enemyPool.Length)
                    return false;
                return sector.enemyPool[id].id == id && !sector.enemyPool[id].isInvincible;
            }

            EnemyData[] pool = factory.enemyPool;
            if (pool == null || id >= pool.Length)
                return false;
            return pool[id].id == id && !pool[id].isInvincible;
        }

        /// <summary>把一个「打不死」的目标记进黑名单（环形 8 槽，到点自动失效）。槽位按 id+astroId 区分，行星/星区两个池的索引互不干扰。</summary>
        private static void IgnoreAdd(Rig rig, int id, int astroId)
        {
            if (id <= 0 || rig.Ignore == null)
                return;
            int slot = (id * 31 + astroId) % rig.Ignore.Length;
            rig.Ignore[slot] = id;
            rig.IgnoreAstro[slot] = astroId;
            rig.IgnoreT[slot] = Time.time + C.TurretGiveUpHold;
        }

        private static bool Ignored(Rig rig, int id, int astroId)
        {
            if (rig.Ignore == null || id <= 0)
                return false;
            int slot = (id * 31 + astroId) % rig.Ignore.Length;
            return rig.Ignore[slot] == id && rig.IgnoreAstro[slot] == astroId &&
                   Time.time < rig.IgnoreT[slot];
        }

        /// <summary>炮口世界坐标：电浆炮取枪身上的炮口点，激光塔取中管管口。</summary>
        private static Vector3 Muzzle(Rig rig, int t)
        {
            Transform gun = rig.Gun != null ? rig.Gun[t] : null;
            if (gun != null)
                return gun.TransformPoint(new Vector3(0f, C.PlasmaMuzzleY, C.PlasmaMuzzleZ));
            return rig.Turret[t].TransformPoint(new Vector3(0f, C.TurretMuzzleY, C.TurretMuzzleZ));
        }

        private void Combat(PlanetFactory factory, StationComponent sc, Rig rig, float dt)
        {
            if (factory == null || factory.enemyPool == null || factory.skillSystem == null ||
                rig.Turret == null || rig.LaserId == null)
            {
                SweepAll(rig, dt);
                return;
            }

            _ss = factory.skillSystem;

            // 【0.9.29】塔顶靠底座送电：没电就不打。
            // 之前 Combat 完全不看 Powered —— 断电时炮塔照样开火、还会把站内电池抽干，
            // 玩家看到的是「底座明明在打洞发电，塔顶却在打空包弹」，和「没通电」的直觉冲突。
            // 现在断电只做扫掠（待机转塔），射线一并收掉。
            // 判定走 Working：钻孔模块被关掉时会退回「只看电网」，与采矿/护盾同一个口。
            if (!StationDrill.Working(factory, sc))
            {
                SweepAll(rig, dt);
                LogTowerPower(factory, sc);
                return;
            }
            LogTowerPower(factory, sc);

            rig.ScanTimer -= dt;
            if (rig.ScanTimer <= 0f)
            {
                rig.ScanTimer = 0.35f;
                rig.CandCount = Scan(factory, rig.Root.transform.position, rig.Candidates);
                // 按「空中 / 地面」拆成两张下标表，各打各的，互不抢目标；
                // 顺手把「打不动被拉黑」的目标滤掉。
                rig.GN = 0;
                rig.AN = 0;
                for (int k = 0; k < rig.CandCount; k++)
                {
                    if (Ignored(rig, rig.Candidates[k].Id, rig.Candidates[k].AstroId))
                        continue;
                    if (rig.Candidates[k].Air)
                        rig.AIdx[rig.AN++] = k;
                    else
                        rig.GIdx[rig.GN++] = k;
                }
            }

            for (int t = 0; t < rig.Turret.Length; t++)
            {
                bool air = rig.Space[t];
                int count = air ? rig.AN : rig.GN;
                if (count <= 0)
                {
                    LaserStop(rig, t);
                    SweepOne(rig, t, dt);
                    rig.TargetEnemy[t] = -1;
                    continue;
                }

                // 轮着打：22 座塔不会全扑同一个目标（实机上那样就是一圈光柱聚成一个点）。
                int ci = air ? rig.AIdx[t % count] : rig.GIdx[t % count];
                Tgt tg = rig.Candidates[ci];

                // 【0.9.24】每帧验一次目标：死了 / 变无敌 / 没了，立刻收射线去扫掠，
                // 不再等下一次 Scan（0.35 s）—— 实机上那 0.35 s 就是「敌人没了还在打」。
                if (!Alive(factory, tg.Id, tg.AstroId))
                {
                    rig.TargetEnemy[t] = -1;
                    LaserStop(rig, t);           // 目标已经出池，射线也要收（Stop 会让池自己淡出回收）
                    SweepOne(rig, t, dt);
                    rig.ScanTimer = 0f;          // 下一帧立刻重扫
                    continue;
                }

                if (rig.TargetEnemy[t] != tg.Id)
                {
                    rig.TargetEnemy[t] = tg.Id;
                    rig.Lock[t] = 0f;            // 换目标就重新计时
                }
                // 【0.9.47】「打不动就放」的计时挪到真正打出弹/射线之后（见 NoteShot）：
                // 0.9.24 起这里是无条件 += dt，站内电量不足一发都打不出去时，8 s 后
                // 照样把目标拉黑 6 s —— 日志里那条「连续锁定 8s 仍未击毁」其实是
                // 「一发都没打出去」。现在只有真开火才累计，饿电只会让它干等，不会误拉黑。

                Vector3 lp = rig.Root.transform.InverseTransformPoint(tg.Pos);
                Vector3 d = lp - rig.Turret[t].localPosition;
                float yaw = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;
                float flat = Mathf.Sqrt(d.x * d.x + d.z * d.z);
                float pitch = -Mathf.Atan2(d.y, Mathf.Max(0.001f, flat)) * Mathf.Rad2Deg;
                Quaternion want = Quaternion.Euler(pitch, yaw, 0f);

                float turn = C.TurretTurnSpeed * 4f * dt;
                rig.Turret[t].localRotation = Quaternion.RotateTowards(
                    rig.Turret[t].localRotation, want, turn);

                // 电浆炮只有枪身俯仰（底座/围壳不动），而且模型炮口朝 −Z、
                // 外层又转了 180° → 俯仰角取反才是「抬高」。
                Transform gun = rig.Gun[t];
                Quaternion gunWant = Quaternion.Euler(-pitch, 0f, 0f);
                if (gun != null)
                    gun.localRotation = Quaternion.RotateTowards(gun.localRotation, gunWant, turn);

                bool aimed = Quaternion.Angle(rig.Turret[t].localRotation, want) <= 9f &&
                             (gun == null || Quaternion.Angle(gun.localRotation, gunWant) <= 14f);
                if (!aimed)
                {
                    LaserStop(rig, t);              // 还没转到位，射线先收掉
                    continue;
                }

                // 【0.9.23】激光塔：射线直接写进原版高频激光塔的连续激光池。
                // 炮口在转塔局部坐标里固定（三根炮管各自的管口），端点每帧跟着目标走，
                // 原版系统自己做网格朝向、流光动画与命中火花。
                // 【0.9.24】电浆炮不走这条路 —— 它开的是弹丸（见 PlasmaShot）。
                // 【0.9.25】三根炮管 → 三条射线（C.TurretMuzzles 里的三个管口点）。
                if (gun == null)
                {
                    // 【0.9.46】基座激光吃电之后，没电就**连射线一起收掉** ——
                    // 否则画面是「光柱亮着打在怪身上」，实际一发都没结算（伤害在下面
                    // 的弹药检查里被 continue 掉了），玩家会以为「打了不掉血」是 BUG。
                    if (sc.energy < C.LaserShotEnergy)
                    {
                        LaserStop(rig, t);
                    }
                    else
                    {
                        try
                        {
                            for (int b = 0; b < C.TurretMuzzles.Length; b++)
                                LaserAim(factory, rig, t, b, tg.Pos);
                        }
                        catch (Exception e)
                        {
                            // 原版池的接口是 internal 实现，跨版本可能改；出错只停射线，
                            // 不影响扣血与扫掠（否则一发异常会把整座站的战斗打断）。
                            if (!_laserErr)
                            {
                                _laserErr = true;
                                Plugin.Log.LogError("原版激光射线更新失败（射线停用，伤害照常）: " + e);
                            }
                        }
                    }
                }

                rig.FireCd[t] -= dt;
                if (rig.FireCd[t] > 0f)
                    continue;

                rig.FireCd[t] = air ? C.TurretFireIntervalSpace : C.TurretFireInterval;
                // 【0.9.38】伤害倍率 = 原版「能量武器伤害」升级（每级 +10%）。
                // 口径与 TurretComponent.Shoot_Laser / Shoot_Plasma 完全一致：
                // 原版就是 `基础伤害 × history.energyDamageScale`，所以激光塔和电浆炮
                // 在原版里本来就同吃这一条，本站照抄（见 MiningTech.EnergyWeaponMul）。
                //
                // 【0.9.45】再叠一层玩家配置 <c>Turret/DamageMul</c>（默认 1.0）。
                // 它**只乘伤害**，不乘电浆弹能耗 —— 能耗真值固定是 C.PlasmaShotEnergy，
                // 玩家调伤害不该顺手把电费改掉（那会让「塔顶供电」那本账对不上）。
                int dmg = Mathf.RoundToInt(
                    (air ? C.TurretDamageSpace : C.TurretDamage) *
                    MiningTech.EnergyWeaponMul * Plugin.DamageMul);
                if (dmg < 1)
                    dmg = 1;   // 配置写成 0.1 也至少打 1，别让炮塔「打了不掉血」

                if (air)
                {
                    // 电浆炮要有「弹药」才打得出去：每发扣 C.PlasmaShotEnergy 的站内电量。
                    // 电量不够就这一发不打（连伤害一起跳过），面板的电池读数就是玩家要的弹仓。
                    // 【0.9.44】伤害改由原版弹丸（GeneralProjectile）命中时结算，所以
                    // Fired 之后不再调 Fire()，否则一发会扣两次血；只有弹丸系统挂不上
                    // （池为空 / 目标已出池）时才退回即时结算。
                    ShotResult shot = PlasmaShot(factory, sc, rig, t, tg, dmg);
                    if (shot == ShotResult.NoAmmo)
                        continue;                      // 没电：这一发没打出去，不计「连续开火」
                    if (shot == ShotResult.Failed)
                        Fire(factory, tg.Id, tg.AstroId, dmg, sc.entityId);
                    else
                        LogPlasmaDamage(dmg);
                    if (NoteShot(rig, t, tg, dt))
                        SweepOne(rig, t, dt);
                    continue;
                }

                // 【0.9.46】基座激光也要「上子弹」了：每发扣 C.LaserShotEnergy（0.9.61 起 18 MJ）站内电量。
                // 和塔顶电浆弹是同一个电池（StationComponent.energy），电量不足这一发就不打
                // —— 连伤害一起跳过，否则会出现「没电照样掉血」的假象。
                // 电量恢复后清掉停火标记（和 PlasmaShot 里的写法对称）。
                if (sc.energy < C.LaserShotEnergy)
                {
                    if (rig.NoAmmo != null && t < rig.NoAmmo.Length && !rig.NoAmmo[t])
                    {
                        rig.NoAmmo[t] = true;
                        if (!_laserNoAmmoLogged)
                        {
                            _laserNoAmmoLogged = true;
                            Plugin.Log.LogInfo("基座激光停火: 站 id=" + sc.id + " 电量不足（" + sc.energy +
                                               " J < 每发 " + C.LaserShotEnergy + " J）——" +
                                               "接电网 / 建在地热上 / 往左列第 " + (C.FuelSlot + 1) +
                                               " 格补氘核燃料棒（核电 " +
                                               StationNuclear.PowerMw.ToString("0.#") + " MW）即可");
                        }
                    }
                    continue;
                }
                if (rig.NoAmmo != null && t < rig.NoAmmo.Length)
                    rig.NoAmmo[t] = false;
                sc.energy -= C.LaserShotEnergy;
                if (sc.energy < 0)
                    sc.energy = 0;

                Fire(factory, tg.Id, tg.AstroId, dmg, sc.entityId);
                if (NoteShot(rig, t, tg, dt))
                    SweepOne(rig, t, dt);
            }
        }

        /// <summary>
        /// 【0.9.47】一发真正打出去之后才累计「连续开火」计时；超过
        /// <see cref="C.TurretGiveUpSeconds"/> 判定为打不动的目标，拉黑
        /// <see cref="C.TurretGiveUpHold"/> 秒换目标。返回 true 表示刚刚拉黑。
        ///
        /// 为什么必须挂在开火之后：0.9.24~0.9.46 是「连续锁定」计时，包含
        /// 「炮塔转到位了但站内电量不足、一发都没打出去」的情况。那种目标
        /// 8 s 后被拉黑，日志还写「仍未击毁」—— 实机上就是「有电的怪不掉血、
        /// 没电的怪被当成打不动」。
        /// </summary>
        private bool NoteShot(Rig rig, int t, in Tgt tg, float dt)
        {
            if (rig.Lock == null || t >= rig.Lock.Length)
                return false;
            rig.Lock[t] += dt;
            if (rig.Lock[t] <= C.TurretGiveUpSeconds)
                return false;

            rig.Lock[t] = 0f;
            IgnoreAdd(rig, tg.Id, tg.AstroId);
            LaserStop(rig, t);
            rig.TargetEnemy[t] = -1;
            rig.ScanTimer = 0f;
            if (!_giveUpLogged)
            {
                _giveUpLogged = true;
                Plugin.Log.LogInfo("炮塔目标放弃: enemyId=" + tg.Id + (tg.AstroId > 0 ? " astroId=" + tg.AstroId : "") +
                                   " 连续开火 " + C.TurretGiveUpSeconds.ToString("0") +
                                   "s 仍未击毁（判定为打不动的目标），拉黑 " +
                                   C.TurretGiveUpHold.ToString("0") + "s 后重新选目标");
            }
            return true;
        }

        private void SweepAll(Rig rig, float dt)
        {
            if (rig.Turret == null)
                return;
            for (int t = 0; t < rig.Turret.Length; t++)
            {
                LaserStop(rig, t);            // 停火时把原版射线收掉
                SweepOne(rig, t, dt);
            }
        }

        /// <summary>
        /// 实际扣血，按目标归属分两条路（口径与原版完全一致）：
        ///
        /// · 行星本地（astroId == 0）→ <c>SkillSystem.DamageGroundObjectByLocalCaster</c>：
        ///   原版高频激光塔打地面敌人用的同一个入口，内部处理黑雾基地等级减伤、
        ///   combatStats 血量、lastCaster 仇恨，死亡由战斗系统下一 tick 收尾。
        ///   自己动 CombatStat.hp 会漏掉死亡流程，尸体会留在场上。
        ///
        /// · 【0.9.40】星区敌人（astroId &gt; 0，黑雾母巢舰队）→
        ///   <c>SkillSystem.DamageObject</c>：原版磁化电浆炮 Shoot_Plasma 的弹丸命中后
        ///   走的就是这个分发 —— 按 target.astroId 判定归属，母巢目标扣
        ///   sector.enemyPool 的血（带巢等级减伤、加巢经验）。以前只会走上面的
        ///   行星入口，所以对太空舰队「没有任何效果」。caster 用
        ///   (None, id=0)：DamageObject 里 caster.id&gt;0 才会回头查建筑实体，
        ///   我们没有实体，置 0 让它跳过仇恨/统计即可（母巢经验照加）。
        ///
        /// <b>【0.9.63】行星本地的 caster 必须是站体实体，不能是 0</b>：
        /// 原版 <c>DamageGroundObjectByLocalCaster</c> 打敌人的尾巴上有一段
        /// <c>if (caster.id &gt; 0 &amp;&amp; isEnemyHostileTmp)</c> →
        /// <c>AddGroundEnemyHatred(...)</c>，即「挨了谁的打就记住谁」。
        /// 我们原来传 id=0，这一段整段被跳过 —— 站体把黑雾打成筛子，黑雾却**完全不知道**
        /// 是谁在打它，于是只按「机甲朝它开枪」记仇恨，转头全扑机甲。
        /// 原版炮塔同一处写的就是 `caster.id = entityId`（炮塔实体），这里换成本站实体。
        /// </summary>
        private void Fire(PlanetFactory factory, int enemyId, int astroId, int dmg, int casterEntityId)
        {
            try
            {
                if (astroId > 0)
                {
                    SkillTarget target = new SkillTarget
                    {
                        type = ETargetType.Enemy,
                        id = enemyId,
                        astroId = astroId,
                    };
                    SkillTarget caster = new SkillTarget
                    {
                        type = ETargetType.None,
                        id = 0,
                        astroId = factory.planet != null ? factory.planet.astroId : 0,
                    };
                    factory.skillSystem.DamageObject(dmg, 1, ref target, ref caster);
                    return;
                }

                SkillTargetLocal targetL = new SkillTargetLocal();
                targetL.type = ETargetType.Enemy;
                targetL.id = enemyId;

                SkillTargetLocal casterL = new SkillTargetLocal();
                casterL.type = ETargetType.None;          // 0 = ETargetType.Entity（同一值）
                // 站体实体：原版据此把「谁打的我」记进黑雾单位的仇恨表（AddGroundEnemyHatred），
                // 黑雾才会反过来打这座站，而不是无视它去追机甲。
                // 边界必须自己查：原版这段直接 `entityPool[caster.id]`，越界就是崩。
                casterL.id = (casterEntityId > 0 && factory.entityPool != null &&
                              casterEntityId < factory.entityPool.Length &&
                              factory.entityPool[casterEntityId].id == casterEntityId)
                    ? casterEntityId : 0;

                factory.skillSystem.DamageGroundObjectByLocalCaster(factory, dmg, 1, ref targetL, ref casterL);
            }
            catch (Exception e)
            {
                _combatFailed = true;
                Plugin.Log.LogError("炮塔开火失败（已停用实战逻辑，炮塔恢复扫掠）: " + e);
            }
        }

        // ================= 塔顶供电 =================

        /// <summary>
        /// 【0.9.29】把「底座 → 塔顶」这条电力链路打到日志里，只在功率变化超过 0.1 MW 时输出。
        ///
        /// 玩家看到的是「底座在打洞发电，塔顶却像没通电」，而面板原先只写地热/电网，
        /// 没有任何一行说明「这些电塔顶到底用不用得上」。这里把三个数放在一起：
        /// 地热发多少、电网给多少、满速开火需要多少 —— 缺多少一眼就能算出来。
        /// </summary>
        private void LogTowerPower(PlanetFactory factory, StationComponent sc)
        {
            if (sc == null)
                return;

            bool on = StationDrill.Powered(sc.entityId);
            bool grid = StationDrill.GridOn(sc.entityId);
            float geoMw = StationDrill.GeoPowerMw(sc.entityId, factory.planet != null ? factory.planet.id : -1);
            float gridMw = grid ? StationDrill.GridDrawMw(factory, sc) : 0f;
            // 【0.9.30】第 10 格核电也是「送到塔顶的电」的一部分 —— 不写进来，
            // 玩家会以为核电白烧了（面板和这里必须是同一份账）。
            float nukeMw = StationNuclear.OutputMw(sc);
            float total = geoMw + gridMw + nukeMw;

            // 状态位也进比较：断电 / 恢复供电要打，不只看功率数字。
            float key = (on ? 1f : 0f) * 10000f + total;
            if (Mathf.Abs(key - _towerKey) < 0.1f)
                return;
            _towerKey = key;

            float need = C.PlasmaTopCount / Mathf.Max(0.05f, C.TurretFireIntervalSpace) *
                         C.PlasmaShotEnergy / 1e6f;      // 满速需要多少 MW
            string state = !on
                ? "断电（塔顶停火）"
                : (grid ? "电网+地热" : (nukeMw > 0.01f ? "核电" : "地热自供电"));
            Plugin.Log.LogInfo("塔顶供电: " + state +
                               " · 地热 " + geoMw.ToString("0.00") + "MW" +
                               (grid ? " + 电网 " + gridMw.ToString("0.0") + "MW" : "") +
                               (nukeMw > 0.01f ? " + 核电 " + nukeMw.ToString("0.0") + "MW" : "") +
                               " = " + total.ToString("0.0") + "MW" +
                               " · 电浆弹 " + (C.PlasmaShotEnergy / 1e6f).ToString("0.##") +
                               "MJ/发，18 座满速需 " + need.ToString("0.0") + "MW" +
                               (on
                                   ? (total >= need
                                       ? "（够用，满火力）"
                                       : "（不足，按功率降速 → 约 " +
                                         (total * 1e6f / C.PlasmaShotEnergy).ToString("0.0") + " 发/s）")
                                   : ""));
            // 【0.9.46】基座激光也吃站内电量之后，功率账要两条一起看 ——
            // 只报塔顶会让玩家误以为「够用了」，其实基座还在抢同一个电池。
            float laserCount = Mathf.Max(1, C.TurretCount - C.PlasmaTopCount);
            float laserNeed = laserCount / Mathf.Max(0.05f, C.TurretFireInterval) *
                              C.LaserShotEnergy / 1e6f;
            Plugin.Log.LogInfo("基座供电: 激光 " + (C.LaserShotEnergy / 1e6f).ToString("0.##") +
                               "MJ/发，" + laserCount.ToString("0") + " 座满速需 " +
                               laserNeed.ToString("0.0") + "MW" +
                               (on
                                   ? (total >= laserNeed
                                       ? "（够用）"
                                       : "（不足，按功率降速 → 约 " +
                                         (total * 1e6f / C.LaserShotEnergy).ToString("0.0") + " 发/s）")
                                   : "（断电）") +
                               "｜塔顶+基座合计满速 " + (need + laserNeed).ToString("0.0") +
                               "MW，当前供电 " + total.ToString("0.0") + "MW" +
                               (total >= need + laserNeed
                                   ? "（刚够两条线满火力）"
                                   : "（缺 " + (need + laserNeed - total).ToString("0.0") + "MW）"));
        }

        // ================= 原版「磁化电浆炮」的弹丸 =================

        /// <summary>
        /// 【0.9.26 / 0.9.38】电浆炮的伤害倍率 = 原版「能量武器伤害」升级，
        /// 倍率一变就打一行日志。
        ///
        /// 数值上它和激光塔走的是同一个 <see cref="MiningTech.EnergyWeaponMul"/>（见 Combat
        /// 里的 dmg 计算），打日志只是让玩家能在 BepInEx 里核对「升了一级，电浆确实涨了」，
        /// 面板那行 `电浆1170` 也是同一个数。
        /// 0.9.55 起这条科技的加成是阶梯的（Lv1~2 +10%、Lv3 +20%、Lv4~5 +30%、Lv6+ 每级 +20%），
        /// 所以日志写「本级 +X%」而不是「每级 +X%」。
        /// </summary>
        private void LogPlasmaDamage(int dmg)
        {
            float m = MiningTech.EnergyWeaponMul;
            if (Mathf.Abs(m - _plasmaMul) < 0.001f)
                return;
            _plasmaMul = m;
            Plugin.Log.LogInfo("电浆炮: 能量武器 科技 Lv" + MiningTech.EnergyTechLevel +
                               " ×" + m.ToString("0.00") +
                               " → 塔顶单发 " + dmg + " 伤害（与激光塔同吃原版「能量武器伤害」升级，" +
                               "本级 +" + (MiningTech.EnergyTechStep * 100f).ToString("0.#") + "%）");
        }

        /// <summary>塔顶电浆炮一次开火的结果。</summary>
        private enum ShotResult
        {
            /// <summary>弹丸已挂上，伤害由弹丸命中时结算（调用方不要再调 Fire）。</summary>
            Fired,
            /// <summary>站内电量不足，这一发不打（「没子弹了」）。</summary>
            NoAmmo,
            /// <summary>弹丸系统不可用（池为空 / 坐标换算失败），调用方退回即时结算。</summary>
            Failed,
        }

        /// <summary>
        /// 【0.9.44】塔顶电浆炮开火：走原版「磁化电浆炮」的**真弹丸**链路
        /// （<c>SkillSystem.turretPlasmas</c>，<see cref="GeneralProjectile"/>）。
        ///
        /// <para>
        /// 【为什么换池】0.9.25~0.9.43 是往 <c>skillSystem.turretCannonades</c>（原版加农炮的
        /// 弹道池，元素是 <see cref="LocalCannonade"/>）里塞「伤害 0 的表现弹」。但那个池在
        /// <c>SkillSystem</c> 里只有 <c>DataPool</c>、**没有对应的 DataPoolRenderer** ——
        /// 原版加农炮的炮弹本来就只靠落点特效表现，本身不画网格。结果就是实机上
        /// 「炮塔转了、瞄上了、炮口没有火花、天上没有弹丸」，玩家看到的就是
        /// 「塔顶武器根本不开火」。
        /// </para>
        /// <para>
        /// 【原版怎么做】<c>TurretComponent.Shoot_Plasma</c> 真正的弹丸在
        /// <c>turretPlasmas</c>（<c>DataPoolRenderer&lt;GeneralProjectile&gt;</c>，有网格 / 材质 /
        /// 拖尾 / 命中爆炸 33），坐标是**宇宙坐标**（uPos/uVel），所以 1.8 km 外甚至
        /// 轨道上的目标都飞得到、看得见。这里整段照抄：
        ///   · 炮口世界坐标 → 宇宙坐标（<c>galaxyAstro.uPos + R · muzzle − 行星速度/60</c>）；
        ///   · 目标宇宙坐标 + 目标速度做提前量（eta = 距离 / 速度，速度 = 距离 × 5，夹 200~20000）；
        ///   · 母巢目标再按 <c>hiveAstroOrbit.GetEstimatePointOffset(eta)</c> 补一次提前量
        ///     （原版同一处，舰队是绕着巢心转的）；
        ///   · <c>caster = 站体实体</c>（<c>sc.entityId</c>）：原版这里放炮塔实体 id，
        ///     弹丸与命中特效靠它定位；之前写 0，等于告诉渲染器「没有发射者」；
        ///   · 伤害交给弹丸命中时结算（<c>GeneralProjectile</c> 命中 → <c>DamageObject</c>），
        ///     母巢减伤 / 巢经验 / 血条预扣全部由原版处理，和激光塔不重复扣血。
        /// </para>
        /// <para>
        /// 弹药仍然是**站内电量**：每发扣 <see cref="C.PlasmaShotEnergy"/>（和货船起飞同一个电池），
        /// 不用找实体弹链 —— 只有真正挂上弹丸才扣电。
        /// </para>
        /// </summary>
        private ShotResult PlasmaShot(PlanetFactory factory, StationComponent sc, Rig rig, int t, in Tgt tg, int dmg)
        {
            SkillSystem ss = factory.skillSystem;
            SpaceSector sector = factory.sector;
            if (ss == null || sector == null || sc == null || factory.planet == null)
                return ShotResult.Failed;
            DataPoolRenderer<GeneralProjectile> pool = ss.turretPlasmas;
            if (pool == null || pool.buffer == null)
                return ShotResult.Failed;

            // ---- 弹药 = 站内电量 ----
            if (sc.energy < C.PlasmaShotEnergy)
            {
                if (rig.NoAmmo != null && t < rig.NoAmmo.Length && !rig.NoAmmo[t])
                {
                    rig.NoAmmo[t] = true;
                    if (!_noAmmoLogged)
                    {
                        _noAmmoLogged = true;
                        Plugin.Log.LogInfo("电浆炮停火: 站 id=" + sc.id + " 电量不足（" + sc.energy +
                                           " J < 每发 " + C.PlasmaShotEnergy + " J）——" +
                                           "接电网 / 建在地热上 / 往左列第 " + (C.FuelSlot + 1) +
                                           " 格补氘核燃料棒（核电 " +
                                           StationNuclear.PowerMw.ToString("0.#") + " MW）即可");
                    }
                }
                return ShotResult.NoAmmo;
            }
            if (rig.NoAmmo != null && t < rig.NoAmmo.Length)
                rig.NoAmmo[t] = false;

            int entityId = sc.entityId;
            if (entityId <= 0)
                return ShotResult.Failed;      // 没有实体就没有炮口，弹丸画不出来

            try
            {
                int astroId = factory.planet.astroId;

                // 行星本地目标（行星池里的飞行单位）带行星 astroId，星区目标带母巢 astroId：
                // GetObjectUPositionAndVelocity 靠它区分两个池。
                SkillTarget target = new SkillTarget
                {
                    type = ETargetType.Enemy,
                    id = tg.Id,
                    astroId = tg.AstroId > 0 ? tg.AstroId : astroId,
                };
                if (!ss.GetObjectUPositionAndVelocity(ref target,
                                                     out VectorLF3 targetUPos, out Vector3 targetUVel))
                    return ShotResult.Failed;  // 目标已经出池

                Vector3 muzzle = Muzzle(rig, t);
                AstroData galaxyAstro = sector.galaxyAstros[astroId];
                galaxyAstro.VelocityU(ref muzzle, out Vector3 astroVel);
                VectorLF3 upos = galaxyAstro.uPos +
                                 Maths.QRotateLF(galaxyAstro.uRot, (VectorLF3)muzzle) -
                                 (VectorLF3)astroVel * (1f / 60f);

                Vector3 diff = (Vector3)(targetUPos - upos);
                double dist = Math.Sqrt((double)diff.x * diff.x +
                                        (double)diff.y * diff.y +
                                        (double)diff.z * diff.z);
                double speed = dist * 5.0;
                if (speed < 200.0) speed = 200.0;
                else if (speed > 20000.0) speed = 20000.0;
                float eta = (float)(dist / speed) - (1f / 60f);
                if (eta < 1e-3f) eta = 1e-3f;

                // 母巢舰队是绕巢心转的，按 eta 预估一下提前量（原版 Shoot_Plasma 同一处）。
                if (sector.IsHiveAstro(target.astroId))
                {
                    int hi = target.astroId - 1000000;
                    if (sector.dfHivesByAstro != null && hi >= 0 && hi < sector.dfHivesByAstro.Length)
                    {
                        EnemyDFHiveSystem hive = sector.dfHivesByAstro[hi];
                        if (hive != null && hive.starData != null)
                        {
                            Vector3 n = (Vector3)(hive.starData.uPosition - targetUPos).normalized;
                            diff += n * hive.hiveAstroOrbit.GetEstimatePointOffset(eta);
                        }
                    }
                }

                int id;
                using (pool.Add(out id))
                {
                    ref GeneralProjectile p = ref pool.buffer[id];
                    p.astroId = astroId;
                    p.hitIndex = 33;               // 原版电浆炮的命中特效组（Shoot_Plasma 同值）
                    p.uPos = upos;
                    p.uVel = (diff + targetUVel * eta) / eta;
                    p.uVelObj = p.uVel - astroVel;
                    p.target = target;
                    p.caster.type = ETargetType.None;
                    p.caster.id = entityId;        // 原版=炮塔实体；这里=站体实体（决定炮口/特效位置）
                    p.caster.astroId = astroId;
                    p.damage = dmg;
                    p.damageRange = 0f;
                    p.damageFalloff = 0f;
                    p.mask = ETargetTypeMask.Enemy;
                    p.life = 120;
                    p.lifemax = 120;
                    // 原版在这里预扣「即将命中」的血量，血条才会在飞行途中就变短。
                    p.damageIncoming = ss.CalculateDamageIncoming(ref target, dmg);
                    p.targetCombatStatId = ss.AddCombatStatHPIncoming(ref target, -p.damageIncoming);
                }

                sc.energy -= C.PlasmaShotEnergy;   // 真挂上了才扣电
                if (sc.energy < 0)
                    sc.energy = 0;

                if (!_shellLogged)
                {
                    _shellLogged = true;
                    Plugin.Log.LogInfo("电浆炮弹丸: 已接入原版 turretPlasmas（GeneralProjectile，" +
                                       "与 TurretComponent.Shoot_Plasma 同一条链路：宇宙坐标 + 母巢提前量 + " +
                                       "caster=站体实体，命中特效 33，伤害由弹丸命中时结算）；" +
                                       "弹药=站内电量，每发 " + (C.PlasmaShotEnergy / 1_000_000) + " MJ");
                }
                return ShotResult.Fired;
            }
            catch (Exception e)
            {
                if (!_shellErr)
                {
                    _shellErr = true;
                    Plugin.Log.LogError("电浆炮弹丸发射失败（退回即时结算）: " + e);
                }
                return ShotResult.Failed;
            }
        }

        // ================= 原版高频激光塔的连续射线 =================

        /// <summary>
        /// 让<b>某座炮塔</b>对着 world 射出原版高频激光塔那条射线。
        ///
        /// 做法完全照抄原版 <c>TurretComponent</c> 的激光分支：往工厂的
        /// <c>skillSystem.turretLaserContinuous</c> 池里挂一条 <see cref="LocalLaserContinuous"/>，
        /// 之后每帧只更新 <c>beginPos</c> / <c>endPos</c>。光束的网格、材质、
        /// 沿光束流动的流光、命中点的火花粒子，全部由原版 <c>SkillSystem.TickSkillLogic</c>
        /// 驱动 —— 连材质的实例（`turret-laser-continuous`）都是游戏自己 Instantiate 的，
        /// 所以外观与真正的高频激光塔 100% 一致，不存在「自己拼特效拼出黑块」的可能。
        ///
        /// 为什么 <c>target.id</c> 留 0：这个池每帧会拿 target 去
        /// <c>DamageGroundObjectByLocalCaster</c> 结算伤害。我们的伤害仍然走
        /// <see cref="Fire"/>（160 / 0.22 s，数值在 C.cs 里可调），
        /// 这里只借它的表现，所以把 target 清空让结算直接返回 —— 否则会双重扣血、
        /// 而且每帧都会给敌人刷 lastCaster。
        /// </summary>
        private void LaserAim(PlanetFactory factory, Rig rig, int t, int barrel, Vector3 world)
        {
            SkillSystem ss = factory.skillSystem;
            if (ss == null)
                return;
            DataPoolRenderer<LocalLaserContinuous> pool = ss.turretLaserContinuous;
            if (pool == null || pool.buffer == null)
                return;
            // 【0.9.64】把池记在 rig 上：拆站时不靠 `_ss`，直接收这一个池。
            rig.Pool = pool;

            // 【0.9.25】三根炮管各自的管口（C.TurretMuzzles，模型原始单位）：
            // 中管最高、左右两管略低且外撇 —— 三条射线在远处汇聚到同一个目标点，
            // 近处看得出是「三管齐射」，这正是玩家要的那三条激活线。
            int idx = t * C.TurretMuzzles.Length + barrel;
            if (rig.LaserId == null || idx < 0 || idx >= rig.LaserId.Length)
                return;
            Vector3 muzzle = C.TurretMuzzles[barrel];
            Vector3 from = rig.Turret[t].TransformPoint(muzzle);

            int id = rig.LaserId[idx];
            // 句柄有效性只在锁外粗判一次（id 落在池内 + 槽位没被别人回收）。
            // 注意：这里 **不能** 在持锁时再 pool.Add —— 同一个 LockScopeHandle
            // 上再进一次 upgradeable-read 会和手里的 read 锁打架。
            //
            // 【0.9.64】边界用 `buffer.Length` 而不是 `cursor`：`DataPoolRenderer.Remove`
            // 在池被清空时会把 `cursor` 重置成 1，而槽位里的元素这一刻仍然活着。
            // 拿 cursor 当边界会把「还活着的射线」判成「已经没了」—— 句柄被清 0、射线
            // 从此没人更新也没人回收，正是「拆了建筑光束还挂在半空」的来路之一。
            if (id <= 0 || id >= pool.buffer.Length || pool.buffer[id].id != id)
            {
                StopLaser(pool, id, ss);
                rig.LaserId[idx] = 0;
                id = LaserAdd(pool, factory, from, world);
                rig.LaserId[idx] = id;
                if (id > 0 && !_laserLogged)
                {
                    _laserLogged = true;
                    Plugin.Log.LogInfo("激光射线: 已改用原版高频激光塔的连续激光" +
                                       "（skillSystem.turretLaserContinuous，" +
                                       "每座塔三根炮管各一条，共 " + C.TurretMuzzles.Length +
                                       " 条/座；网格/材质/流光/命中火花全部由原版驱动）");
                }
                return;
            }

            using (pool.GetScopeLock())
            {
                ref LocalLaserContinuous l = ref pool.buffer[id];
                if (l.id != id)
                {
                    // 刚好被系统回收了，下一帧重挂
                    rig.LaserId[idx] = 0;
                    return;
                }
                l.astroId = factory.planet.astroId;
                l.hitIndex = 4;                  // 原版炮塔激光用的命中火花组
                l.beginPos = from;
                l.endPos = world;
            }
        }

        /// <summary>新挂一条连续激光，返回池句柄（0 = 失败）。</summary>
        private static int LaserAdd(DataPoolRenderer<LocalLaserContinuous> pool,
                                    PlanetFactory factory, Vector3 from, Vector3 to)
        {
            try
            {
                int id;
                using (pool.Add(out id))
                {
                    ref LocalLaserContinuous l = ref pool.buffer[id];
                    l.Start();                   // fade = 0.01，开始淡入
                    l.astroId = factory.planet.astroId;
                    l.hitIndex = 4;
                    l.beginPos = from;
                    l.endPos = to;
                    l.finalPos = to;
                    l.damage = 0;                // 只做表现，伤害在 Fire() 里
                    l.damageScale = 1f;
                    l.mask = ETargetTypeMask.Enemy;
                    l.target.id = 0;
                    l.target.type = ETargetType.None;
                    l.caster.id = 0;
                    l.caster.type = ETargetType.None;
                }
                return id;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("原版激光射线挂载失败: " + e);
                return 0;
            }
        }

        // ---------------------------------------------------------------- 干扰带电弧
        // 干扰带的「电弧」直接复用原版连续激光池：从外壳表面射向目标，外观/流光/命中火花
        // 全由原版驱动（与基座激光同一套材质），不需要自己拼特效。
        // 与炮塔射线的唯一区别是它们不在 Rig.LaserId 里，所以句柄单独记在 _empBeams。

        /// <summary>【0.9.66】挂一条干扰带电弧，返回句柄（0 = 失败）。</summary>
        internal static int EmpBeamAdd(PlanetFactory factory, Vector3 from, Vector3 to)
        {
            SkillSystem ss = factory != null ? factory.skillSystem : null;
            if (ss == null)
                return 0;
            DataPoolRenderer<LocalLaserContinuous> pool = ss.turretLaserContinuous;
            if (pool == null || pool.buffer == null)
                return 0;
            int id = LaserAdd(pool, factory, from, to);
            if (id > 0)
            {
                EmpBeamRef r = new EmpBeamRef();
                r.Pool = pool;
                r.Ss = ss;                       // 【0.9.69】收尾时要拿它释放命中粒子
                r.Tick = GameMain.gameTick;
                _empBeams[id] = r;
            }
            return id;
        }

        /// <summary>【0.9.66】把现有电弧的端点挪到目标上；句柄失效返回 false（调用方重挂）。</summary>
        internal static bool EmpBeamUpdate(int id, Vector3 from, Vector3 to)
        {
            EmpBeamRef r;
            if (id <= 0 || !_empBeams.TryGetValue(id, out r))
                return false;
            DataPoolRenderer<LocalLaserContinuous> pool = r.Pool;
            if (pool == null || pool.buffer == null || id >= pool.buffer.Length ||
                pool.buffer[id].id != id)
            {
                _empBeams.Remove(id);
                return false;
            }
            try
            {
                using (pool.GetScopeLock())
                {
                    ref LocalLaserContinuous l = ref pool.buffer[id];
                    if (l.id != id)
                    {
                        _empBeams.Remove(id);
                        return false;
                    }
                    l.beginPos = from;
                    l.endPos = to;
                    l.finalPos = to;
                }
                r.Tick = GameMain.gameTick;      // 【0.9.69】续命：证明主人还活着
                _empBeams[id] = r;
                return true;
            }
            catch (Exception e)
            {
                _empBeams.Remove(id);
                Plugin.Log.LogError("干扰带电弧更新失败（下帧重挂）: " + e);
                return false;
            }
        }

        /// <summary>
        /// 【0.9.66】收掉一条干扰带电弧。
        /// 【0.9.69】必须把记下来的 SkillSystem 交给 <c>Stop</c>：
        /// 它内部要 `skillSystem.hitEffects[hitIndex].buffer[hitId].duration = time + 10`
        /// 来结束那条 <c>duration = -1</c> 的命中粒子。传 null 的话这里一炸，
        /// 粒子就永远留在世界里 —— 玩家看到的就是「电完一片，蓝色星芒不消失」。
        /// </summary>
        internal static void EmpBeamStop(int id)
        {
            EmpBeamRef r;
            if (id <= 0 || !_empBeams.TryGetValue(id, out r))
                return;
            _empBeams.Remove(id);
            StopLaserCore(r.Pool, id, r.Ss);
        }

        /// <summary>【0.9.66】收掉所有干扰带电弧（换星球 / 清空站体时）。</summary>
        internal static void EmpBeamStopAll()
        {
            if (_empBeams.Count == 0)
                return;
            List<int> ids = new List<int>(_empBeams.Keys);
            for (int i = 0; i < ids.Count; i++)
                EmpBeamStop(ids[i]);
            _empBeams.Clear();
        }

        /// <summary>
        /// 收掉某座炮塔的射线（0.9.25 起一座塔有三条，一起收）。<c>Stop</c> 只是把 fade 置 -1，
        /// 池自己会在下一帧按 fade 归零回收 —— 千万别手动 Remove，
        /// 会和系统的回收撞在一起。
        /// </summary>
        private void LaserStop(Rig rig, int t)
        {
            if (rig == null || rig.LaserId == null || t < 0)
                return;
            DataPoolRenderer<LocalLaserContinuous> pool = RigPool(rig);
            int m = C.TurretMuzzles.Length;
            for (int b = 0; b < m; b++)
            {
                int idx = t * m + b;
                if (idx < 0 || idx >= rig.LaserId.Length)
                    continue;
                int id = rig.LaserId[idx];
                rig.LaserId[idx] = 0;
                if (pool != null)
                    StopLaser(pool, id, _ss);
            }
        }

        /// <summary>rig 建射线时用的那个池；取不到才退回当前行星的 SkillSystem。</summary>
        private DataPoolRenderer<LocalLaserContinuous> RigPool(Rig rig)
        {
            if (rig != null && rig.Pool != null)
                return rig.Pool;
            SkillSystem ss = _ss;
            return ss != null ? ss.turretLaserContinuous : null;
        }

        /// <summary>
        /// 按句柄收掉一条射线。
        ///
        /// 【0.9.64】两处硬化：
        /// · 边界用 `buffer.Length`，不用 `cursor` —— `Remove` 在池清空时会把 cursor
        ///   重置成 1，用 cursor 当边界会直接跳过一条**还活着**的射线；
        /// · `Stop()` 之后**无条件**把 `fade` 写成 -1。原版 `Stop` 会顺手去关命中火花
        ///   （`hitEffects[hitIndex].buffer[hitId]`），那条链一旦抛异常，fade 虽已置 -1
        ///   但异常会顺着清理链路往上冒，把后面的射线和 rig 回收一起中断掉。
        /// </summary>
        private void StopLaser(DataPoolRenderer<LocalLaserContinuous> pool, int id, SkillSystem ss)
        {
            StopLaserCore(pool, id, ss != null ? ss : _ss);
        }

        /// <summary>
        /// 【0.9.69】收射线的唯一实现（实例/静态两路共用）。
        /// <paramref name="ss"/> 必须尽量给到：<c>Stop</c> 内部靠它结束命中粒子
        /// （`hitEffects[hitIndex].buffer[hitId].duration = time + 10`），
        /// 那条粒子的 `duration` 是 **-1（永不过期）**，拿不到 ss 就等于在世界里钉了一个亮点。
        /// </summary>
        private static void StopLaserCore(DataPoolRenderer<LocalLaserContinuous> pool,
                                          int id, SkillSystem ss)
        {
            if (pool == null || pool.buffer == null || id <= 0 || id >= pool.buffer.Length)
                return;
            try
            {
                using (pool.GetScopeLock())
                {
                    ref LocalLaserContinuous l = ref pool.buffer[id];
                    if (l.id != id)
                        return;                          // 槽位已经被别人拿走，不是我们那条
                    try
                    {
                        l.Stop(ss);
                    }
                    catch (Exception e)
                    {
                        if (!_laserStopErr)
                        {
                            _laserStopErr = true;
                            Plugin.Log.LogError("激光射线收尾失败（命中粒子可能残留）: " + e);
                        }
                    }
                    l.fade = -1f;                        // 池下一逻辑帧按 fade 归零回收
                }
            }
            catch (Exception e)
            {
                if (!_laserStopErr)
                {
                    _laserStopErr = true;
                    Plugin.Log.LogError("激光射线清理失败: " + e);
                }
            }
        }

        /// <summary>
        /// 【0.9.64】扫掉池里「我们创建、但已经没有任何 rig 引用」的射线。
        ///
        /// `LocalLaserContinuous` 的生命周期归**原版池**：元素一旦挂进去，只有
        /// `Stop()`（fade → -1）才会在 6 个逻辑帧后被回收。站体被拆时我们虽然按
        /// `Rig.LaserId` 逐条 Stop，但只要有任何一个句柄在中途被写成 0（池容量重排、
        /// 槽位回收后重编号、某次清理被异常打断…），那条射线就彻底没有主人：
        /// 没人再更新它的起点/终点，`fade` 又一直是 1 —— 实机表现就是
        /// 「建筑拆了，光束还挂在半空」。
        ///
        /// 这里不再依赖句柄，而是按**签名**认领：我们的射线一律
        /// `damage = 0 / target.id = 0 / caster.id = 0 / damageScale = 1`，
        /// 原版炮塔射出的射线永远带着真实伤害与真实目标 id，不会误伤。
        /// </summary>
        private void SweepOrphanLasers(SkillSystem ss, bool allRigsGone)
        {
            if (ss == null)
                return;
            DataPoolRenderer<LocalLaserContinuous> pool = ss.turretLaserContinuous;
            if (pool == null || pool.buffer == null)
                return;

            int n = Mathf.Min(pool.cursor, pool.buffer.Length);
            if (n <= 1)
                return;

            _sweepIds.Clear();
            if (!allRigsGone)
            {
                foreach (var kv in _rigs)
                {
                    int[] a = kv.Value.LaserId;
                    if (a == null)
                        continue;
                    for (int i = 0; i < a.Length; i++)
                        if (a[i] > 0)
                            _sweepIds.Add(a[i]);
                }
            }

            int stopped = 0;
            try
            {
                using (pool.GetScopeLock())
                {
                    for (int i = 1; i < n; i++)
                    {
                        ref LocalLaserContinuous l = ref pool.buffer[i];
                        if (l.id != i)
                            continue;
                        if (!allRigsGone && _sweepIds.Contains(i))
                            continue;                    // 还有 rig 拿着，不动
                        EmpBeamRef own;
                        if (_empBeams.TryGetValue(i, out own))
                        {
                            // 【0.9.69】有人认领不等于还活着：主人（StationEmp）如果因为站体被拆 /
                            // entityId 错位而停止更新，句柄会一直把它挡住、永远扫不到 —— 实机就是
                            // 「一条电弧冻在半空」。超过 3 秒没更新就撤销认领，下面按签名收掉。
                            if (GameMain.gameTick - own.Tick <= EmpBeamStaleTicks)
                                continue;
                            _empBeams.Remove(i);
                        }
                        if (l.fade < 0f)
                            continue;                    // 已经在淡出，别重复计数
                        if (l.damage != 0 || l.target.id != 0 || l.caster.id != 0 ||
                            l.damageScale != 1f || l.mask != ETargetTypeMask.Enemy ||
                            l.hitIndex != 4)
                            continue;                    // 不是我们挂的（原版炮塔射线）
                        try { l.Stop(ss); }
                        catch (Exception e) { if (!_laserStopErr) { _laserStopErr = true; Plugin.Log.LogError("激光射线收尾失败（仍会强制淡出）: " + e); } }
                        l.fade = -1f;
                        stopped++;
                    }
                }
            }
            catch (Exception e)
            {
                if (!_laserStopErr)
                {
                    _laserStopErr = true;
                    Plugin.Log.LogError("激光射线清理失败: " + e);
                }
            }

            if (stopped > 0)
                Plugin.Log.LogInfo("激光特效清理: 收掉 " + stopped +
                                   " 条无主射线（站体已拆，原版池不会自己回收）");
        }


        private void CleanupUnseen()
        {
            List<int> dead = null;
            foreach (var kv in _rigs)
            {
                if (kv.Value.Seen)
                    continue;
                if (dead == null)
                    dead = new List<int>();
                dead.Add(kv.Key);
            }
            if (dead == null)
                return;
            for (int i = 0; i < dead.Count; i++)
            {
                Rig r = _rigs[dead[i]];
                // 站被拆了：先把还挂着的原版射线收掉，否则光束会留在原地不消失
                // （池里那条的 fade 一直停在 1，永远不回收）。
                LaserStopAll(r);
                if (r.Root != null)
                    Destroy(r.Root);
                StationMiner.Forget(dead[i]);
                StationDrill.Forget(dead[i]);
                StationGas.Forget(dead[i]);
                StationRepair.Forget(dead[i]);
                StationEmp.Forget(dead[i]);
                _rigs.Remove(dead[i]);
            }

            // 【0.9.64】兜底：句柄可能已经丢了（见 SweepOrphanLasers 的说明），
            // 拆完 rig 再按签名把池里无主的射线扫一遍，一次都不留。
            SweepOrphanLasers(_ss, _rigs.Count == 0);
        }

        private void ClearAll()
        {
            foreach (var kv in _rigs)
            {
                LaserStopAll(kv.Value);
                if (kv.Value.Root != null)
                    Destroy(kv.Value.Root);
            }
            _rigs.Clear();
            // 干扰带电弧不属于任何 rig，必须单独收（否则换星球后它们会挂在半空）。
            EmpBeamStopAll();
            // 【0.9.64】rig 全没了 → 池里剩下的我们那几条一律是无主的，扫干净。
            SweepOrphanLasers(_ss, true);
        }

        /// <summary>
        /// 收掉一个 rig 名下**所有**射线。
        ///
        /// 【0.9.64】改成直接按下标走数组：以前是 `for (t = 0; t &lt; LaserId.Length; t++)`
        /// 再调 `LaserStop(rig, t)`，而 `LaserStop` 内部又按 `idx = t * 3 + b` 反算 ——
        /// 等于对同一批下标做了两遍乘法，t 只要越过前 1/3 就全部越界跳过。
        /// 当时刚好因为「越界的 t 也会覆盖到 0..Length-1」而侥幸没漏，但这种写法
        /// 一旦炮塔数或炮管数变化就会静默漏收（正是「光束不消失」的温床）。
        /// </summary>
        private void LaserStopAll(Rig rig)
        {
            if (rig == null || rig.LaserId == null)
                return;
            DataPoolRenderer<LocalLaserContinuous> pool = RigPool(rig);
            for (int i = 0; i < rig.LaserId.Length; i++)
            {
                int id = rig.LaserId[i];
                rig.LaserId[i] = 0;
                if (pool != null)
                    StopLaser(pool, id, _ss);
            }
        }

        private void OnDestroy()
        {
            ClearAll();
        }
    }
}
