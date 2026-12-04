using System;
using System.Collections.Generic;
using UnityEngine;

namespace LogisticsHub
{
    /// <summary>
    /// 【0.9.68】电磁波干扰带：半径与**基座激光的警戒防御圈**完全一致
    /// （<see cref="StationTurrets.GroundRangeMeters"/>，默认外壳 43 + 原版激光塔 40 = 83 m）。
    ///
    /// <para>
    /// <b>定位</b>：基座激光是「点杀」，同一瞬间只打一个目标、还有转向与射线时间；
    /// 干扰带补的是「圈内所有单位一起挨电」—— 黑雾成群冲进来时不用排队。
    /// </para>
    ///
    /// <para>
    /// <b>伤害口径（0.9.68 起）</b>：<b>一发一发</b>，每发 <see cref="C.EmpDamage"/>（默认 500），
    /// 同一个目标两次命中之间至少隔 <see cref="C.EmpShotInterval"/>（默认 0.45 s）→ 单目标约
    /// 1111 伤害/s；目标多时各自独立计时，互不排队。0.9.65~0.9.67 是「2400 伤害/秒持续灼烧」，
    /// 玩家要求改成看得见「一发 500」的节奏。
    /// </para>
    ///
    /// <para>
    /// <b>追敌</b>：命中的目标挂一条原版连续激光（<c>turretLaserContinuous</c>，damage=0 纯表现），
    /// 端点<b>每帧</b>重写到目标当前位置 —— 敌人跑，电弧跟着跑，就是「追着敌人打」。
    /// </para>
    ///
    /// <para>
    /// <b>旋转特效</b>：<see cref="C.EmpArms"/> 条扫描电弧臂（默认 3 条、120° 均布），
    /// 从外壳表面指向警戒圈边缘，绕塔轴以 <see cref="C.EmpSweepDegPerSec"/>（默认 150°/s =
    /// 2.4 s 一圈）匀速自转。
    /// <b>【0.9.53】只在圈里真的有人时才出现</b>：没有敌人 = 警戒模式，一条电弧都不画
    /// （0.9.68~0.9.52 是圈空也一直转，玩家觉得「明明没敌人却在放电」）。
    /// 敌人离开后保留 <see cref="ArmLinger"/> 秒再收，避免目标在圈边进出时特效闪烁。
    /// </para>
    ///
    /// <para>
    /// <b>欠压不停机</b>：站内电池不够时只停扣电、不停输出（日志提示一次）。
    /// 0.9.65 是「电池不足就整跳跳过」，实机遇到「采矿把电池抽干」的站，
    /// 干扰带会一帧都打不出来 —— 而它本质上是站体结构自带的被动电磁场，
    /// 不该被采矿 / 炮塔的用电顺序饿死。
    /// </para>
    ///
    /// <para>
    /// <b>距离口径</b>：地面目标按**地表弧长** <c>R·acos(dot(up, p̂))</c>，
    /// 空中目标按直线距离 —— 与炮塔索敌（<c>StationTurrets.Scan</c>）完全一致。
    /// 行星本地坐标里 <c>y</c> 不是高度，任何 <c>p.y - origin.y</c> 的写法都是错的。
    /// </para>
    ///
    /// <para>
    /// <b>伤害走原版入口</b>（<c>DamageGroundObjectByLocalCaster</c>），caster 带站体实体 id ——
    /// 这样登记仇恨、算黑雾基地威胁、死亡结算全部和炮塔同一套（见 0.9.63）。
    /// 不走 <c>LocalCannonade</c> 结算：炮弹有飞行时间，贴脸防御不能等它飞。
    /// </para>
    /// </summary>
    internal static class StationEmp
    {
        /// <summary>敌人离开后扫描臂还保留多久（秒），防止目标在圈边进进出出时特效闪烁。</summary>
        private const float ArmLinger = 0.6f;

        /// <summary>每座站的输出状态（按 entityId 分开，多站互不干扰）。</summary>
        private class St
        {
            public long LastTick = -1;     // 上次结算到的逻辑帧，用来算 dt
            public double EnergyAcc;       // 电量的小数余量（J）
            public int Hits;               // 本帧圈内目标数（面板显示）
            public bool Active;            // 上一帧是否在输出（用于日志跳变）
            public bool Warned;            // 是否已经打过「欠压运行」
            public bool Erred;             // 是否已经打过「结算失败」
            public int[] Beams;            // 每个目标一条「追敌电弧」的池句柄（0 = 没有）
            public float[] ArmAng;         // 每条扫描臂的方位角（弧度）
            public int[] ArmBeam;          // 每条扫描臂的池句柄（0 = 没有）
            public bool ArmInit;           // 扫描臂角度是否已经初始化
            public bool ArmLogged;         // 是否已经打过「扫描臂」日志
            public float SlowPeak;         // 本帧实际顶到的最大干扰强度（日志 / 面板用）
            public bool SlowLogged;        // 是否已经打过「干扰减速」日志
            /// <summary>【0.9.53】特效保留计时：> 0 时画扫描臂，敌人走后逐帧递减到 0。</summary>
            public float Linger;
            public readonly Dictionary<int, long> Cd = new Dictionary<int, long>();  // 目标 → 下次可命中帧

            public St()
            {
                Beams = new int[C.EmpBeamMax];
                ArmAng = new float[C.EmpArms];
                ArmBeam = new int[C.EmpArms];
            }
        }

        private static readonly Dictionary<int, St> _states = new Dictionary<int, St>();
        private static readonly List<int> _ids = new List<int>(64);
        private static readonly List<Vector3> _pos = new List<Vector3>(64);
        private static readonly List<float> _dist = new List<float>(64);   // 与 _ids 一一对应的圈内距离（地面=弧长）
        private static readonly List<int> _tmpIds = new List<int>(32);

        /// <summary>站被拆掉时清状态 + 收电弧，避免 entityId 复用后带着旧计时。</summary>
        public static void Forget(int entityId)
        {
            if (entityId <= 0)
                return;
            St s;
            if (_states.TryGetValue(entityId, out s))
            {
                StopBeams(s);
                StopArms(s);
                _states.Remove(entityId);
            }
        }

        /// <summary>最近一帧圈内目标数（面板显示用）。</summary>
        public static int LastHits(int entityId)
        {
            St s;
            return entityId > 0 && _states.TryGetValue(entityId, out s) ? s.Hits : 0;
        }

        private static St Get(int entityId)
        {
            St s;
            if (!_states.TryGetValue(entityId, out s))
            {
                s = new St();
                _states[entityId] = s;
            }
            return s;
        }

        private static void StopBeams(St st)
        {
            if (st == null || st.Beams == null)
                return;
            for (int i = 0; i < st.Beams.Length; i++)
            {
                if (st.Beams[i] > 0)
                {
                    StationTurrets.EmpBeamStop(st.Beams[i]);
                    st.Beams[i] = 0;
                }
            }
            st.Cd.Clear();
        }

        private static void StopArms(St st)
        {
            if (st == null || st.ArmBeam == null)
                return;
            for (int i = 0; i < st.ArmBeam.Length; i++)
            {
                if (st.ArmBeam[i] > 0)
                {
                    StationTurrets.EmpBeamStop(st.ArmBeam[i]);
                    st.ArmBeam[i] = 0;
                }
            }
        }

        /// <summary>由站体巡环每帧调用。圈内有敌人就持续开火，没有就只留扫描臂空转（零耗电）。</summary>
        public static void Tick(PlanetFactory factory, StationComponent sc)
        {
            if (factory == null || sc == null || sc.entityId <= 0)
                return;
            if (factory.planet == null || factory.enemyPool == null || factory.skillSystem == null)
                return;

            St st;
            _states.TryGetValue(sc.entityId, out st);

            // 伤害与转速都填 0 = 整个干扰带关掉（连扫描臂一起收）。
            if (Plugin.EmpDamage <= 0f && Plugin.EmpSweepDegPerSec <= 0f)
            {
                if (st != null)
                {
                    StopBeams(st);
                    StopArms(st);
                    st.Hits = 0;
                }
                return;
            }

            EntityData[] ep = factory.entityPool;
            if (ep == null || sc.entityId >= ep.Length || ep[sc.entityId].id != sc.entityId)
            {
                // 【0.9.69】站体在工厂里已经找不到（拆了 / id 错位）→ 必须把电弧和扫描臂收掉。
                // 0.9.68 是直接 return，两条电弧就冻在原地；而句柄还在 _empBeams 里「有人认领」，
                // 扫孤儿会一直跳过它 —— 永久残留。
                if (st != null)
                {
                    StopBeams(st);
                    StopArms(st);
                    st.Hits = 0;
                    st.Active = false;
                }
                return;
            }

            if (st == null)
                st = Get(sc.entityId);

            // 时间基准 = 逻辑帧（60/s）：暂停不动、倍速自动快，倍速下每帧的 dt 也更大。
            long now = GameMain.gameTick;
            if (st.LastTick < 0)
                st.LastTick = now;
            long dtTicks = now - st.LastTick;
            st.LastTick = now;
            if (dtTicks <= 0)
                return;                                   // 同一逻辑帧（高渲染帧率）
            if (dtTicks > 6)
                dtTicks = 6;                              // 卡顿 / 切场景不一次性倾泻
            float dt = dtTicks / 60f;

            Vector3 origin = ep[sc.entityId].pos;
            float R = StationTurrets.GroundRangeMeters;    // 与基座激光警戒圈同口径

            Scan(factory, origin, R);

            // 【0.9.53】特效只在「圈里有敌人」时出现：
            // 有目标 → 计时器顶满；没目标 → 逐帧递减，归零就收掉全部扫描臂。
            // 留 0.6 s 尾巴是为了敌人贴着圈边进出时不闪。
            if (_ids.Count > 0)
                st.Linger = ArmLinger;
            else if (st.Linger > 0f)
                st.Linger = Mathf.Max(0f, st.Linger - dt);

            if (Plugin.EmpSweepDegPerSec > 0f && st.Linger > 0f)
                UpdateArms(factory, st, origin, R, dt, sc);
            else
                StopArms(st);

            // 伤害填 0 = 只留扫描臂 + 干扰（减速/降射速）：不挂追敌电弧、不扣电。
            // 0.9.70 起这一支也照样 ApplySlow —— 玩家可以把干扰带配成「纯干扰塔」。
            if (Plugin.EmpDamage <= 0f)
            {
                StopBeams(st);
                st.Hits = _ids.Count;
                st.Active = false;
                if (_ids.Count > 0)
                    ApplySlow(factory, R, st);
                else
                    st.SlowPeak = 0f;
                LogSlowOnce(sc, st);
                return;
            }

            if (_ids.Count == 0)
            {
                StopBeams(st);
                st.Hits = 0;
                st.Erred = false;
                st.SlowPeak = 0f;
                if (st.Active)
                {
                    st.Active = false;
                    st.Warned = false;
                    Plugin.Log.LogInfo("电磁干扰带: 站 id=" + sc.id +
                                       " 范围内已无敌 → 转入警戒（不耗电、无特效；敌人再进圈自动启动）");
                }
                return;
            }

            // 追敌电弧：圈里有几个目标就挂几条（多余的收掉），端点每帧跟着目标走。
            SyncBeams(factory, st, origin);

            // 电费按本帧经过时间折算。**欠压不停机**：电池不够只停扣电，
            // 输出照旧（0.9.65 的「整跳跳过」会让采矿把电池抽干的站一帧都打不出来）。
            double needAcc = st.EnergyAcc + Plugin.EmpEnergyMw * 1_000_000.0 * dt;
            long needJ = (long)needAcc;
            st.EnergyAcc = needAcc - needJ;
            if (needJ > 0)
            {
                if (sc.energy >= needJ)
                {
                    sc.energy -= needJ;
                    st.Warned = false;
                }
                else
                {
                    sc.energy = 0;
                    if (!st.Warned)
                    {
                        st.Warned = true;
                        Plugin.Log.LogInfo("电磁干扰带: 站 id=" + sc.id + " 站内电池不足（本帧需要 " +
                                           StationPurge.Energy(needJ) +
                                           "）→ 欠压运行，输出不中断；接电网 / 补燃料棒可恢复满功率");
                    }
                }
            }

            int hits = FireAll(factory, sc, st, now);

            st.Hits = _ids.Count;

            // 【0.9.69】电磁减速 + 降射速：用原版 <c>EnemyUnitComponent.disturbValue</c>
            // （原版干扰塔 / 电磁胶囊同一条链路），原版每逻辑帧自己衰减，我们每帧在圈内顶回目标值。
            ApplySlow(factory, R, st);
            LogSlowOnce(sc, st);

            if (!st.Active && hits > 0)
            {
                st.Active = true;
                Plugin.Log.LogInfo("电磁干扰带: 站 id=" + sc.id + " 生效 · 半径 " +
                                   R.ToString("0") + " m（= 基座激光警戒圈，外壳 " +
                                   C.TurretHullRadius.ToString("0") + " m + 原版激光塔 " +
                                   (R - C.TurretHullRadius).ToString("0") + " m）· 圈内 " +
                                   _ids.Count + " 目标 · 每发 " +
                                   Plugin.EmpDamage.ToString("0") + " 伤害 / " +
                                   Plugin.EmpShotInterval.ToString("0.##") + " s" +
                                   (Plugin.EmpSlow > 0f
                                       ? " · 减速 " + (Plugin.EmpSlow * 100f).ToString("0") + "%"
                                       : "") +
                                   (Plugin.EmpEnergyMw > 0f
                                       ? " · 耗电 " + Plugin.EmpEnergyMw.ToString("0") + " MW"
                                       : " · 不额外耗电") +
                                   " · 电弧 " + Mathf.Min(_ids.Count, C.EmpBeamMax) +
                                   " 条 + 扫描臂 " + C.EmpArms + " 条");
            }
        }

        /// <summary>【0.9.70】第一次真的把敌人的 <c>disturbValue</c> 顶上去时打一条日志，方便实机确认。</summary>
        private static void LogSlowOnce(StationComponent sc, St st)
        {
            if (st.SlowLogged || st.SlowPeak <= 0f)
                return;
            st.SlowLogged = true;
            // 原版：移动速度 = 1 - dv；开火速率 = round((1-dv)*11) / 11（每 11 帧能跑几帧 UpdateFireCondition）。
            float fire = Mathf.Round((1f - st.SlowPeak) * 11f) / 11f;
            Plugin.Log.LogInfo("电磁干扰带: 站 id=" + sc.id + " 干扰生效 · " + _ids.Count +
                               " 个目标 移动速度 ×" +
                               (1f - st.SlowPeak).ToString("0.00") + " · 开火速率 ×" +
                               fire.ToString("0.00") + "（disturbValue " +
                               st.SlowPeak.ToString("0.00") + "，与原版干扰塔同一条链路）");
        }

        /// <summary>
        /// 对圈内每个目标结算一发（各自独立冷却）。返回本帧真正打出去的发数。
        /// </summary>
        private static int FireAll(PlanetFactory factory, StationComponent sc, St st, long now)
        {
            if (Plugin.EmpDamage <= 0f || _ids.Count == 0)
                return 0;

            float interval = Mathf.Max(0.05f, Plugin.EmpShotInterval);
            long gap = (long)Math.Round((double)interval * 60.0);
            if (gap < 1L)
                gap = 1L;
            // 口径与炮塔完全一致（StationTurrets 的 dmg 计算）：基础 × 能量武器科技 × 玩家倍率。
            // 玩家配 500、能量武器研究几级之后打出更多，和基座激光一样 —— 不另开一套账。
            int dmg = Mathf.RoundToInt(Plugin.EmpDamage * MiningTech.EnergyWeaponMul * Plugin.DamageMul);
            if (dmg < 1)
                dmg = 1;   // 配置写成极小值也至少打 1，别让干扰带「打了不掉血」

            SkillSystem ss = factory.skillSystem;
            int fired = 0;
            for (int i = 0; i < _ids.Count; i++)
            {
                int id = _ids[i];
                long ready;
                if (st.Cd.TryGetValue(id, out ready) && now < ready)
                    continue;                             // 这个目标还在冷却里
                try
                {
                    SkillTargetLocal target = new SkillTargetLocal();
                    target.type = ETargetType.Enemy;
                    target.id = id;

                    SkillTargetLocal caster = new SkillTargetLocal();
                    caster.type = ETargetType.None;        // 0 = Entity
                    caster.id = sc.entityId;               // 仇恨/威胁/结算与原版炮塔同口径

                    ss.DamageGroundObjectByLocalCaster(factory, dmg, 1, ref target, ref caster);
                    st.Cd[id] = now + gap;
                    fired++;
                }
                catch (Exception ex)
                {
                    if (!st.Erred)
                    {
                        st.Erred = true;
                        Plugin.Log.LogError("电磁干扰带: 结算失败（本帧中断，下一帧重试）: " + ex);
                    }
                    break;
                }
            }

            PruneCooldowns(st, now);
            return fired;
        }

        /// <summary>
        /// 【0.9.69】把圈内敌人顶成「被干扰」状态：<c>disturbValue = 强度</c>，
        /// 移动速度变成 <c>1 - disturbValue</c>，开火间隔被拉长
        /// （<c>EnemyDFGroundSystem</c> 里 <c>(1 - disturbValue) * 11</c> 就是那条）——
        /// 这正是原版**干扰塔**（<c>LocalDisturbingWave</c>）在用的同一套数值。
        ///
        /// <para>
        /// 强度照抄原版随距离衰减的公式：
        /// <c>pow(clamp01(1.5 - d / R), 0.3) * EmpSlow</c>
        /// —— 圈中心略高于设定值（1.5^0.3 ≈ 1.13 倍，已夹到 1），圈边缘仍有约 0.81 倍。
        /// 0.3 次幂让「圈边缘」和「贴脸」差别不大，体感上是「进圈就被干扰」而不是「越远越没用」。
        /// </para>
        ///
        /// <para>
        /// 只抬不压（<c>max</c>）：敌人身上可能还叠着原版干扰塔 / 电磁胶囊的强度，
        /// 我们不该把它拽低。原版每帧自己衰减 <c>max(0.1, 1.25-dv)/120</c>，
        /// 所以敌人一离开圈，1~3 秒内自然恢复，不需要我们回滚。
        /// </para>
        /// </summary>
        private static void ApplySlow(PlanetFactory factory, float R, St st)
        {
            if (Plugin.EmpSlow <= 0f || _ids.Count == 0)
                return;

            EnemyDFGroundSystem system = factory.enemySystem;
            if (system == null || system.units == null)
                return;
            EnemyUnitComponent[] units = system.units.buffer;
            if (units == null)
                return;

            EnemyData[] pool = factory.enemyPool;
            float want = Plugin.EmpSlow > 1f ? 1f : Plugin.EmpSlow;
            float radius = R > 1e-3f ? R : 1f;
            float peak = 0f;
            for (int i = 0; i < _ids.Count; i++)
            {
                int id = _ids[i];
                if (id <= 0 || id >= pool.Length)
                    continue;
                EnemyData e = pool[id];
                if (e.id != id || e.unitId <= 0 || e.unitId >= units.Length)
                    continue;
                ref EnemyUnitComponent u = ref units[e.unitId];
                if (u.id != e.unitId)
                    continue;                              // 槽位已经换人（单位死亡后复用）

                // 原版公式：圈中心 1.13 倍（夹 1），圈边 0.81 倍。
                float k = Mathf.Clamp01(1.5f - _dist[i] / radius);
                float strength = Mathf.Pow(k, 0.3f) * want;
                if (strength > 1f)
                    strength = 1f;
                if (u.disturbValue < strength)
                    u.disturbValue = strength;
                if (strength > peak)
                    peak = strength;
            }

            st.SlowPeak = peak;
        }

        /// <summary>冷却表只保留「还在圈里 / 刚打完」的目标，长期不打的清掉，避免无限增长。</summary>
        private static void PruneCooldowns(St st, long now)
        {
            if (st.Cd.Count <= 128)
                return;
            _tmpIds.Clear();
            foreach (KeyValuePair<int, long> kv in st.Cd)
                if (kv.Value + 900 < now)                 // 15 s 没再打过 → 丢
                    _tmpIds.Add(kv.Key);
            for (int i = 0; i < _tmpIds.Count; i++)
                st.Cd.Remove(_tmpIds[i]);
            _tmpIds.Clear();
        }

        // ---------------------------------------------------------------- 扫描电弧臂

        /// <summary>以站心为原点的局部正交基（<c>Up</c> = 径向，<c>East/North</c> 张成切平面）。</summary>
        private struct Basis
        {
            public Vector3 Origin;
            public Vector3 Up;
            public Vector3 East;
            public Vector3 North;
            public float PlanetR;
            public float Radius;
        }

        private static Basis MakeBasis(Vector3 origin, float planetR)
        {
            Basis b = new Basis();
            b.Origin = origin;
            b.Up = origin.sqrMagnitude > 1e-6f ? origin.normalized : Vector3.up;

            Vector3 east = Vector3.Cross(b.Up, Vector3.forward);
            if (east.sqrMagnitude < 1e-4f)
                east = Vector3.Cross(b.Up, Vector3.right);
            if (east.sqrMagnitude < 1e-4f)
                east = Vector3.Cross(b.Up, Vector3.up);
            b.East = east.normalized;
            b.North = Vector3.Cross(b.Up, b.East).normalized;

            b.PlanetR = planetR > 1f ? planetR : 200f;
            b.Radius = origin.magnitude;
            return b;
        }

        /// <summary>切平面上方位角 <paramref name="ang"/> 的单位方向。</summary>
        private static Vector3 Dir(Basis b, float ang)
        {
            return b.East * Mathf.Cos(ang) + b.North * Mathf.Sin(ang);
        }

        /// <summary>
        /// 沿方位角 <paramref name="ang"/>、距离 <paramref name="dist"/>（**地表弧长**）处的
        /// 警戒圈边缘点。半径取站心自身半径 +3 m，让电弧浮在地面之上而不是切进土里。
        /// </summary>
        private static Vector3 RimPoint(Basis b, float ang, float dist)
        {
            Vector3 d = Dir(b, ang);
            float a = dist / b.PlanetR;                   // 弧长 → 球心角
            Vector3 n = (b.Up * Mathf.Cos(a) + d * Mathf.Sin(a)).normalized;
            return n * (b.Radius + 3f);
        }

        /// <summary>
        /// 推进并重画扫描臂。**只在圈里有敌人时调用**（0.9.53 起）：
        /// 空圈 = 警戒状态，连一条电弧都不画。
        /// </summary>
        private static void UpdateArms(PlanetFactory factory, St st, Vector3 origin, float R,
                                       float dt, StationComponent sc)
        {
            if (Plugin.EmpSweepDegPerSec <= 0f)
            {
                StopArms(st);
                return;
            }

            if (!st.ArmInit)
            {
                st.ArmInit = true;
                for (int i = 0; i < C.EmpArms; i++)
                    st.ArmAng[i] = i * (Mathf.PI * 2f / C.EmpArms);
            }

            Basis b = MakeBasis(origin, factory.planet.realRadius);
            float spin = Plugin.EmpSweepDegPerSec * Mathf.Deg2Rad * dt;

            for (int i = 0; i < C.EmpArms; i++)
            {
                float ang = st.ArmAng[i] + spin;
                if (ang > Mathf.PI * 2f)
                    ang -= Mathf.PI * 2f;
                else if (ang < 0f)
                    ang += Mathf.PI * 2f;
                st.ArmAng[i] = ang;

                Vector3 from = origin + Dir(b, ang) * C.TurretHullRadius;
                Vector3 to = RimPoint(b, ang, R);
                st.ArmBeam[i] = Beam(factory, st.ArmBeam[i], from, to);
            }

            if (!st.ArmLogged && st.ArmBeam[0] > 0)
            {
                st.ArmLogged = true;
                Plugin.Log.LogInfo("电磁干扰带: 站 id=" + sc.id + " 启动 · " + C.EmpArms +
                                   " 条扫描臂 · " + Plugin.EmpSweepDegPerSec.ToString("0") + "°/s（" +
                                   (360f / Plugin.EmpSweepDegPerSec).ToString("0.#") + " 秒一圈）· 半径 " +
                                   R.ToString("0") + " m");
            }
        }

        /// <summary>挂/更新一条电弧（句柄失效就重挂），返回仍然有效的句柄。</summary>
        private static int Beam(PlanetFactory factory, int id, Vector3 from, Vector3 to)
        {
            if (id > 0 && StationTurrets.EmpBeamUpdate(id, from, to))
                return id;
            if (id > 0)
                StationTurrets.EmpBeamStop(id);
            return StationTurrets.EmpBeamAdd(factory, from, to);
        }

        // ---------------------------------------------------------------- 追敌电弧

        /// <summary>把电弧端点同步到当前目标；目标变少时把多余的那几条收掉。</summary>
        private static void SyncBeams(PlanetFactory factory, St st, Vector3 origin)
        {
            if (st.Beams == null || st.Beams.Length != C.EmpBeamMax)
                st.Beams = new int[C.EmpBeamMax];

            Vector3 up = origin.sqrMagnitude > 1e-6f ? origin.normalized : Vector3.up;
            int show = Mathf.Min(_ids.Count, st.Beams.Length);   // 电弧只画前 EmpBeamMax 条
            for (int i = 0; i < st.Beams.Length; i++)
            {
                if (i >= show)
                {
                    if (st.Beams[i] > 0)
                    {
                        StationTurrets.EmpBeamStop(st.Beams[i]);
                        st.Beams[i] = 0;
                    }
                    continue;
                }

                Vector3 to = _pos[i];
                Vector3 dir = to - origin;
                float len = dir.magnitude;
                // 起点放在外壳表面（塔身占满 43 m 球），电弧不会从建筑内部冒出来。
                Vector3 from = len > 1e-3f
                    ? origin + (dir / len) * C.TurretHullRadius
                    : origin + up * C.TurretHullRadius;

                st.Beams[i] = Beam(factory, st.Beams[i], from, to);
            }
        }

        /// <summary>
        /// 扫出圈内目标，填 <see cref="_ids"/> / <see cref="_pos"/> / <see cref="_dist"/>
        /// （最多 <see cref="C.EmpMaxTargets"/> 个）。
        /// </summary>
        private static void Scan(PlanetFactory factory, Vector3 origin, float R)
        {
            _ids.Clear();
            _pos.Clear();
            _dist.Clear();

            Vector3 up = origin.sqrMagnitude > 1e-6f ? origin.normalized : Vector3.up;
            float pr = factory.planet.realRadius;
            EnemyData[] pool = factory.enemyPool;
            int cursor = Mathf.Min(pool.Length, factory.enemyCursor);

            for (int i = 1; i < cursor && _ids.Count < C.EmpMaxTargets; i++)
            {
                EnemyData e = pool[i];
                if (e.id != i || e.id <= 0 || e.isInvincible)
                    continue;

                Vector3 p = e.pos;
                Vector3 v = p - origin;

                float d;
                if (e.protoId == 8129 || e.protoId == 8130)
                {
                    d = v.magnitude;                       // 空中单位：直线距离
                }
                else
                {
                    float pl = p.magnitude;
                    if (pl < 1e-3f)
                        continue;
                    float cos = Mathf.Clamp(Vector3.Dot(up, p / pl), -1f, 1f);
                    d = pr * Mathf.Acos(cos);              // 地面：地表弧长
                }
                if (d > R)
                    continue;

                _ids.Add(e.id);                            // 0.9.70 修：0.9.68 重构时漏了这一行，
                _pos.Add(p);                               //   _ids 恒空 → 整条干扰带一帧都不输出。
                _dist.Add(d);
            }
        }
    }
}
