using System;
using System.Collections.Generic;
using UnityEngine;

namespace LogisticsHub
{
    /// <summary>
    /// 地爆天星：站体被打到耐久见底时甩一次全球清洗。
    ///
    /// <para>
    /// <b>为什么需要它</b>：本站是地热自持的孤岛，一旦被黑雾围住，塔顶 18 座电浆 + 基座
    /// 4 座激光虽然能打，但单位是源源不断刷的 —— 站体耐久一路掉到见底就只能看它被拆。
    /// 这里给玩家留一张底牌：15 GJ（装了星环 MOD 时 10 GJ）换 30 秒地毯轰炸，顺带把站体修回满。
    /// </para>
    ///
    /// <para>
    /// <b>触发判据是原版建筑耐久，不是我们自己造的数值</b>：
    /// 黑雾打建筑时，战斗系统会给这栋建筑挂一条 <see cref="CombatStat"/>
    /// （<c>EntityData.combatStatId</c> → <c>SkillSystem.combatStats</c>），
    /// <c>hpMax = ModelProto.HpMax × (1 + history.globalHpEnhancement)</c>。
    /// <c>combatStatId == 0</c> 表示从来没挨过打，按满耐久处理。
    /// 面板上的「耐久 xx%」用的也是这一份数据，所以显示和触发永远同口径。
    /// </para>
    ///
    /// <para>
    /// <b>轰炸走原版炮弹链路</b>（参考「深空来敌」的 PurgeBombing）：
    /// 往 <c>SkillSystem.mechaLocalCannonades</c> 里塞 <see cref="LocalCannonade"/>，
    /// 由原版 <c>TickSkillLogic</c> 负责飞行、命中和伤害结算。
    /// 这条链路只伤 <c>enemyPool</c> 里的敌人与植被/矿脉，**不碰玩家建筑**，
    /// 所以哪怕站旁边全是自己的工厂也不会误伤。
    /// </para>
    ///
    /// <para>
    /// <b>「检测」与「推进」是两条独立的链路</b>（0.9.62 修正）：
    /// 检测由站体巡环（<see cref="Tick"/>，只跑玩家当前所在行星）做；
    /// 推进由 <see cref="TickGlobal"/> 挂在 <c>GameMain.FixedUpdate</c> 上做。
    /// 两者合一曾经导致：玩家触发清洗后一离开那座行星，<c>_running</c> 就永久挂住，
    /// 之后耐久再低也不会触发 —— 而且一点日志都没有。
    /// </para>
    /// </summary>
    internal static class StationPurge
    {
        /// <summary>
        /// 每座站自己的冷却与检查时机（按 entityId 分开，多站互不干扰）。
        ///
        /// 冷却存的是**到期时刻**（<c>Time.unscaledTime</c>）而不是「剩余秒数」：
        /// 剩余秒数要靠每帧 tick 往下减，而 tick 只在玩家站在那座行星上时才跑 ——
        /// 一离开，冷却就会僵在那里。存时刻则任何时候读都是对的。
        /// </summary>
        private class St
        {
            public float ReadyAt;
            public float Next;
        }

        private static readonly Dictionary<long, St> _states = new Dictionary<long, St>();

        private static bool _running;
        private static int _runAstro;
        private static int _runEntity;
        private static Vector3 _runPos;        // 站体最后位置（拆了也照打）
        private static int _casterId;          // 炮弹的施法者 id；站体没了就置 0
        private static long _startTick;        // 启动时的逻辑帧号
        private static long _lastTick;         // 上次推进到的逻辑帧号
        private static float _runSec;          // 已推进的秒数（仅用于显示/日志）
        private static float _offlineStart;    // 行星开始离线的 unscaledTime，<0 = 在线
        private static int _shots;
        private static PlanetFactory _runFactory;

        private static bool _loggedEnd;
        private static bool _errLogged;
        private static bool _holdUsed;       // 本轮「最后一次保命」用掉了没

        public static bool Running { get { return _running; } }

        /// <summary>本轮清洗绑定的站体实体 id（0 = 没在跑）。</summary>
        public static int RunEntity { get { return _running ? _runEntity : 0; } }

        /// <summary>本轮清洗进度（0~100），面板用来显示「全球清洗中 46%」。</summary>
        public static int ProgressPercent
        {
            get
            {
                if (!_running)
                    return 0;
                return Mathf.Clamp(Mathf.RoundToInt(_runSec / C.PurgeSeconds * 100f), 0, 100);
            }
        }

        // ---------------------------------------------------------------- 状态

        private static St Get(long key)
        {
            St s;
            if (!_states.TryGetValue(key, out s))
            {
                s = new St();
                _states[key] = s;
            }
            return s;
        }

        public static float CooldownLeft(int entityId, int planetId = -1)
        {
            if (entityId <= 0)
                return 0f;
            foreach (KeyValuePair<long, St> kv in _states)
            {
                if (StationKey.Entity(kv.Key) != entityId)
                    continue;
                if (planetId >= 0 && StationKey.Planet(kv.Key) != planetId)
                    continue;
                return Mathf.Max(0f, kv.Value.ReadyAt - Time.unscaledTime);
            }
            return 0f;
        }

        // ------------------------------------------------------------ 耐久读取

        /// <summary>
        /// 取站体那条原版耐久记录（`EntityData.combatStatId` → `SkillSystem.combatStats`）。
        ///
        /// `sid &lt;= 0`（或 `buf == null`）= **从没挨过打**，按满耐久处理 ——
        /// 这是原版行为：建筑第一次受伤时才建 <see cref="CombatStat"/>。
        /// </summary>
        /// <returns>false = 站体实体无效 / 战斗数据不可用。</returns>
        public static bool TryStat(PlanetFactory factory, int entityId,
                                   out int sid, out CombatStat[] buf)
        {
            sid = 0;
            buf = null;
            if (factory == null || entityId <= 0)
                return false;

            EntityData[] ep = factory.entityPool;
            if (ep == null || entityId >= ep.Length || ep[entityId].id != entityId)
                return false;

            sid = ep[entityId].combatStatId;
            if (sid <= 0)
                return true;

            SkillSystem ss = factory.skillSystem;
            if (ss == null || ss.combatStats == null)
                return false;

            buf = ss.combatStats.buffer;
            if (buf == null || sid >= buf.Length || buf[sid].id != sid)
            {
                sid = 0;
                buf = null;
            }
            return true;
        }

        /// <summary>
        /// 读站体耐久比例（0~1）。返回 false 表示读不到（站体无效 / 战斗数据没加载）。
        ///
        /// 注意 <c>combatStatId == 0</c> 不是「坏了」而是「没挨过打」，按 1.0 返回。
        /// </summary>
        public static bool Durability(PlanetFactory factory, StationComponent sc, out float ratio)
        {
            ratio = 1f;
            if (sc == null)
                return false;

            int sid;
            CombatStat[] buf;
            if (!TryStat(factory, sc.entityId, out sid, out buf))
                return false;

            if (sid <= 0 || buf == null || buf[sid].hpMax <= 0)
            {
                ratio = 1f;
                return true;
            }

            ratio = Mathf.Clamp01(buf[sid].hp / (float)buf[sid].hpMax);
            return true;
        }

        /// <summary>把站体耐久补满（清洗的「顺便自我修复」那一半）。</summary>
        private static void HealStation(PlanetFactory factory, StationComponent sc)
        {
            if (sc == null)
                return;
            int sid;
            CombatStat[] buf;
            if (!TryStat(factory, sc.entityId, out sid, out buf) || sid <= 0 || buf == null)
                return;

            buf[sid].hp = buf[sid].hpMax;
            buf[sid].hpIncoming = 0;
        }

        // ------------------------------------------------------------ 触发

        /// <summary>
        /// 手动 / 自动 / 最后一搏共用的入口。能量够才扣 —— 先算后扣，不会出现「扣了半截、技能没放」。
        /// </summary>
        public static bool TryStart(PlanetFactory factory, StationComponent sc, bool manual,
                                    out string why, bool lastStand = false)
        {
            why = null;
            if (_running)
            {
                why = "清洗进行中";
                return false;
            }
            if (factory == null || sc == null || sc.entityId <= 0 || factory.entityPool == null)
            {
                why = "站体无效";
                return false;
            }
            float cd = CooldownLeft(sc.entityId, factory.planet != null ? factory.planet.id : -1);
            if (cd > 0f)
            {
                why = "冷却 " + Mathf.CeilToInt(cd) + "s";
                return false;
            }

            Mecha mecha = GameMain.mainPlayer != null ? GameMain.mainPlayer.mecha : null;
            long need = C.PurgeEnergyCost;
            long fromStation = sc.energy > 0 ? Math.Min(sc.energy, need) : 0L;
            long rest = need - fromStation;

            if (rest > 0)
            {
                if (mecha == null)
                {
                    why = "能量不足";
                    return false;
                }
                if (mecha.coreEnergy < rest)
                {
                    why = "能量不足 " + Energy(rest) + " 缺口";
                    return false;
                }
            }

            // 真正扣：站内电池先扣，不够的部分从机甲核心能量补。
            sc.energy -= fromStation;
            if (sc.energy < 0)
                sc.energy = 0;
            if (rest > 0 && mecha != null)
            {
                mecha.coreEnergy -= rest;
                if (mecha.coreEnergy < 0)
                    mecha.coreEnergy = 0;
                mecha.MarkEnergyChange(22, -rest);
            }

            HealStation(factory, sc);

            _running = true;
            _runFactory = factory;
            _runAstro = factory.planet != null ? factory.planet.astroId : 0;
            _runEntity = sc.entityId;
            _casterId = 0;
            _runPos = Vector3.zero;
            if (sc.entityId > 0 && sc.entityId < factory.entityPool.Length &&
                factory.entityPool[sc.entityId].id == sc.entityId)
            {
                _runPos = factory.entityPool[sc.entityId].pos;
                _casterId = sc.entityId;
            }
            _startTick = _lastTick = GameMain.gameTick;
            _runSec = 0f;
            _offlineStart = -1f;
            _shots = 0;
            _holdUsed = false;
            Get(sc.entityId).ReadyAt = Time.unscaledTime + C.PurgeCooldown;

            Plugin.Log.LogInfo("地爆天星: 启动（" +
                               (lastStand ? "最后一搏" : (manual ? "手动" : "自动")) +
                               "）站 id=" + sc.id +
                               " 行星 " + _runAstro +
                               " · 代价 " + Energy(C.PurgeEnergyCost) +
                               (ModCompat.HasOrbitalRing ? "（星环：15 GJ → 10 GJ）" : "") +
                               "（站内 " + Energy(fromStation) + " + 机甲 " + Energy(rest) + "）" +
                               " · 站体耐久已回满 · 持续 " + C.PurgeSeconds.ToString("0") +
                               " s · 冷却 " + C.PurgeCooldown.ToString("0") + " s");
            return true;
        }

        // ------------------------------------------------------------ 最后一搏

        /// <summary>
        /// 【0.9.62】「最后一搏」：站体被**一击打爆**时的抢救。
        ///
        /// 自动触发的判据是「耐久 ≤ 40%」，但黑雾一轮集火完全可以把站从 60% 直接打到 0 ——
        /// 那一下就跳过了 40% 这一档，检测永远没有机会跑。原版处理建筑死亡的是
        /// <c>PlanetFactory.KillEntityFinally</c>（玩家手动拆除走的是另一条
        /// <c>RemoveEntityWithComponents</c>，所以拦这里不会妨碍拆站）。
        ///
        /// 在这里拦下：付同样的能量、回满耐久、启动清洗，建筑保留。
        /// 代价不够（冷却中 / 电量不足）就放行，站体正常损毁 —— 白给的免死金牌不存在。
        /// </summary>
        /// <returns>true = 已拦下（建筑保留），false = 放行摧毁。</returns>
        public static bool LastStand(PlanetFactory factory, int entityId, ref CombatStat cs)
        {
            if (factory == null || entityId <= 0 || factory.entityPool == null)
                return false;
            if (entityId >= factory.entityPool.Length)
                return false;
            if (factory.entityPool[entityId].id != entityId ||
                factory.entityPool[entityId].protoId != C.ItemId)
                return false;

            StationComponent sc = FindStation(factory, entityId);
            if (sc == null)
                return false;

            string why;
            if (!TryStart(factory, sc, false, out why, true))
            {
                Plugin.Log.LogInfo("地爆天星: 站 id=" + sc.id + " 被打爆，最后一搏未能发动（" +
                                   why + "）—— 站体正常损毁");
                return false;
            }

            // 原版在进 KillEntityFinally 之前已经把 entityPool[].combatStatId 置 0，
            // 所以 TryStart 里的 HealStation 拿不到 sid。这里直接把传进来的这条回满，
            // 并把索引接回去 —— 否则这条 CombatStat 会变成孤儿，下次受伤又新建一条（池会慢慢涨）。
            if (cs.id > 0)
            {
                cs.hp = cs.hpMax;
                cs.hpIncoming = 0;
                if (entityId < factory.entityPool.Length)
                    factory.entityPool[entityId].combatStatId = cs.id;
            }

            Plugin.Log.LogInfo("地爆天星: 最后一搏 —— 站 id=" + sc.id +
                               " 濒临损毁（耐久归零），已拦下拆除并启动清洗");
            return true;
        }

        /// <summary>
        /// 【0.9.65】清洗进行中，站体不能被拆。
        ///
        /// 炮弹链路的终点（原版 <c>LocalCannonade.TickSkillLogic</c>）在命中时会做
        /// `planetFactory.entityPool[caster.id].pos` —— **没有边界检查**。站体要是在
        /// 30 秒里被拆掉，正在飞的那几发就会把 <c>caster.id</c> 指到空槽位上。
        /// 另外实测「清洗跑到 14% 站体被拆 → 15 GJ 白扣」，本质上也是同一件事。
        ///
        /// 所以只要本轮是这座站在跑，耐久打穿就地回满、并拦下 <c>KillEntityFinally</c>。
        /// 这和 <see cref="LastStand"/> 用的是同一份额度（已经付过 15 GJ），不是额外白给。
        /// </summary>
        public static bool HoldDuringPurge(PlanetFactory factory, int entityId, ref CombatStat cs)
        {
            if (!_running || entityId <= 0 || entityId != _runEntity)
                return false;

            // 只保一次：这 15 GJ 买的是「一次保命 + 一整轮清洗」，不是 30 秒无敌。
            // 第二次再被打穿就放行 —— 站没了本轮照样按最后位置炸完（见 Advance）。
            if (_holdUsed)
                return false;
            _holdUsed = true;

            if (cs.id > 0)
            {
                cs.hp = cs.hpMax;
                cs.hpIncoming = 0;
                // 原版在调 KillEntityFinally 之前已把 entityPool[].combatStatId 置 0，
                // 这里把它接回去，否则这条 CombatStat 会变成孤儿，下次受伤又新建一条。
                if (factory != null && factory.entityPool != null &&
                    entityId < factory.entityPool.Length)
                {
                    factory.entityPool[entityId].combatStatId = cs.id;
                }
            }

            Plugin.Log.LogInfo("地爆天星: 清洗期间站体被打穿，已按「最后一搏」保住一次（耐久回满，" +
                               "本轮剩余 " + Mathf.RoundToInt(C.PurgeSeconds - _runSec) + " s）");
            return true;
        }

        /// <summary>站体还在原地吗（实体 id 与建筑原型都匹配，防止槽位被别的建筑复用）。</summary>
        private static bool StillThere(PlanetFactory f)
        {
            if (f == null || f.entityPool == null)
                return false;
            if (_runEntity <= 0 || _runEntity >= f.entityPool.Length)
                return false;
            return f.entityPool[_runEntity].id == _runEntity &&
                   f.entityPool[_runEntity].protoId == C.ItemId;
        }

        /// <summary>按 entityId 在站点池里找到对应的 <see cref="StationComponent"/>。</summary>
        private static StationComponent FindStation(PlanetFactory factory, int entityId)
        {
            if (factory.transport == null || factory.transport.stationPool == null)
                return null;
            StationComponent[] pool = factory.transport.stationPool;
            int cursor = Mathf.Min(factory.transport.stationCursor, pool.Length);
            for (int i = 1; i < cursor; i++)
            {
                StationComponent s = pool[i];
                if (s != null && s.id == i && s.entityId == entityId)
                    return s;
            }
            return null;
        }

        // ------------------------------------------------------------ 每帧

        /// <summary>
        /// 由站体巡环（<c>StationTurrets.Update</c>，只跑玩家**当前所在行星**）调用，
        /// 唯一职责是「看耐久、够低就开炸」。
        ///
        /// 【0.9.62】清洗的**推进**不在这里 —— 见 <see cref="TickGlobal"/>。
        /// 老版本把推进也压在这里，结果玩家一离开那座行星（去太空/换星球），
        /// 推进停摆、<c>_running</c> 永久为 true，之后永远不会再触发。
        /// </summary>
        public static void Tick(PlanetFactory factory, StationComponent sc)
        {
            if (factory == null || sc == null || sc.entityId <= 0)
                return;

            // 冷却不再需要逐帧递减（存的是到期时刻），这里只剩「该不该开炸」。
            if (_running)
                return;

            if (!Plugin.PurgeAuto)
                return;

            // 自动触发：每座站 0.5 s 看一次耐久（每帧读 CombatStat 没必要）。
            St st = Get(StationKey.Of(factory, sc.entityId));
            if (Time.unscaledTime < st.Next)
                return;
            st.Next = Time.unscaledTime + 0.5f;

            float ratio;
            if (!Durability(factory, sc, out ratio))
                return;
            if (ratio > C.PurgeHpTrigger)
                return;

            string why;
            if (!TryStart(factory, sc, false, out why))
            {
                if (!_errLogged)
                {
                    _errLogged = true;
                    Plugin.Log.LogInfo("地爆天星: 站 id=" + sc.id + " 耐久 " +
                                       (ratio * 100f).ToString("0") + "% 已到触发线，但" + why +
                                       " —— 补齐能量后会再次尝试");
                }
                return;
            }
            _errLogged = false;
        }

        /// <summary>
        /// 全局推进（挂在 <c>GameMain.FixedUpdate</c> 的 Postfix）：只有正在清洗时才做事，
        /// 平时一次 bool 判断。
        ///
        /// 为什么不能靠 <c>StationTurrets.Update</c>：那个 MonoBehaviour 只遍历
        /// <c>GameMain.localPlanet</c> 的站。玩家一进太空或飞去别的星球，清洗就地冻结，
        /// 而 <c>_running</c> 仍为 true —— 于是「耐久 &lt; 40% 也不触发」且完全没有日志。
        ///
        /// 推进按 <c>GameMain.gameTick</c>（逻辑帧，固定 60/s）算：游戏暂停时不动，
        /// 开倍速时自然跟着快，不受渲染帧率影响。
        /// </summary>
        public static void TickGlobal()
        {
            if (!_running)
                return;

            if (GameMain.data == null)
            {
                Stop("离开存档");
                return;
            }

            PlanetFactory f = _runFactory;
            if (f == null || f.planet == null || f.entityPool == null)
            {
                Stop("工厂已释放");
                return;
            }

            // 行星没加载（玩家在别的星球/太空）时暂停：不推进、不生成。
            // 回来接着炸；但离线太久就作废，免得 _running 永久挂住。
            if (!f.planet.factoryLoaded || f.skillSystem == null)
            {
                if (_offlineStart < 0f)
                    _offlineStart = Time.unscaledTime;
                else if (Time.unscaledTime - _offlineStart >= C.PurgeOfflineTimeout)
                    Stop("行星离线 " + Mathf.RoundToInt(Time.unscaledTime - _offlineStart) + " s 超时");
                return;
            }
            _offlineStart = -1f;

            Advance();
        }

        private static void Advance()
        {
            if (!_running)
                return;

            PlanetFactory f = _runFactory;
            if (f == null || f.planet == null || f.entityPool == null)
            {
                Stop("工厂已释放");
                return;
            }

            // 【0.9.65】站体没了也要把这 30 秒炸完：15 GJ 已经扣了，不能因为建筑先倒就作废
            // （实测过「跑到 14% 就结束」，等于 12.9 GJ 打水漂）。
            // 之后炮弹从**最后位置**出膛，caster 置 0 —— 原版命中时会读 entityPool[caster.id].pos。
            if (StillThere(f))
            {
                _runPos = f.entityPool[_runEntity].pos;
                _casterId = _runEntity;
            }
            else if (_casterId != 0)
            {
                _casterId = 0;
                Plugin.Log.LogInfo("地爆天星: 站体已被拆除，剩余炮弹改用最后位置继续（本轮不中断）");
            }

            long now = GameMain.gameTick;
            long dtTicks = now - _lastTick;
            if (dtTicks <= 0)
                return;                                          // 暂停 / 逻辑帧没走
            _lastTick = now;

            long spanTicks = (long)(C.PurgeSeconds * 60f);
            long elapsed = now - _startTick;
            if (elapsed < 0)
            {
                Stop("逻辑帧时间回退");                         // 读档/换档，本轮作废
                return;
            }
            if (elapsed >= spanTicks)
            {
                _runSec = C.PurgeSeconds;
                Stop("完成");
                return;
            }
            _runSec = elapsed / 60f;

            // 从北极扫到南极：phase 0→1 走纬度 0→180°，赤道附近加密（那里的面积最大）。
            float phase = elapsed / (float)spanTicks;
            float mid = 1f - Mathf.Abs(phase * 2f - 1f);        // 0 两极 / 1 赤道
            // 每逻辑帧 3 ~ 9 发。倍速时一帧会补上刚才跳过的那些逻辑帧，
            // 所以按 dtTicks 折算，决不会因为掉帧/倍速漏炸。
            int burst = Mathf.RoundToInt((3f + mid * 6f) * dtTicks);
            if (burst > 90)
                burst = 90;                                      // 极端卡顿保护

            for (int i = 0; i < burst; i++)
            {
                try
                {
                    Bomb(f, phase);
                    _shots++;
                }
                catch (Exception e)
                {
                    if (!_loggedEnd)
                    {
                        _loggedEnd = true;
                        Plugin.Log.LogError("地爆天星: 生成炮弹失败（本轮停止）: " + e);
                    }
                    Stop("异常");
                    return;
                }
            }
        }

        /// <summary>在 <paramref name="phase"/> 对应的纬度上随机落一发炮弹。</summary>
        private static void Bomb(PlanetFactory f, float phase)
        {
            float r = f.planet.realRadius;
            // 本地坐标里 y 轴就是极轴：先绕 x 轴压纬度，再绕 y 轴转经度 —— 和参考 MOD 同一套。
            Vector3 dir = Quaternion.AngleAxis(phase * 180f + UnityEngine.Random.Range(-6f, 6f),
                                               Vector3.right) * Vector3.up;
            dir = Quaternion.AngleAxis(UnityEngine.Random.Range(0f, 360f), Vector3.up) * dir;
            Vector3 pos = dir.normalized * (r + 1.5f);

            Vector3 from = _runPos;
            float dist = (pos - from).magnitude;

            SkillSystem ss = f.skillSystem;
            ref LocalCannonade p = ref ss.mechaLocalCannonades.Add();
            p.astroId = _runAstro;
            p.hitIndex = C.PurgeHitIndex;
            p.minorHitIndex = C.PurgeMinorHitIndex;
            // 施法者 = 站体实体：原版会在 caster.type == None 时读 entityPool[caster.id].pos
            // 来算命中冲击方向，特效正好从塔身射出（而不是从玩家身上）。
            // 站体已拆时 _casterId = 0，原版那一段整段跳过，不会越界。
            p.caster.type = ETargetType.None;
            p.caster.id = _casterId;
            p.targetPos = pos;
            p.distance = dist;
            // 炮弹要 10 帧左右落地，否则 player.speed 固定 8 时一站到对面要飞好几秒。
            p.speed = Mathf.Max(8f, dist / 10f);
            p.damage = C.PurgeBombDamage;
            p.blastRadius0 = C.PurgeBlastInner;
            p.blastRadius1 = C.PurgeBlastOuter;
            p.blastFalloff = C.PurgeBlastFalloff;
            p.mask = ETargetTypeMask.Vegetable | ETargetTypeMask.Enemy;
            p.life = 3;
        }

        private static void Stop(string reason)
        {
            if (!_running)
                return;
            _running = false;
            _runFactory = null;
            _runEntity = 0;
            _casterId = 0;
            _runPos = Vector3.zero;
            _holdUsed = false;
            _loggedEnd = false;
            Plugin.Log.LogInfo("地爆天星: 结束（" + reason + "）进度 " +
                               (_runSec / C.PurgeSeconds * 100f).ToString("0") + "% · 炮弹 " +
                               _shots + " 发");
            _runSec = 0f;
            _startTick = _lastTick = 0L;
            _offlineStart = -1f;
            _shots = 0;
        }

        // ------------------------------------------------------------ 文案

        /// <summary>能量的人类可读形式：15 GJ / 820 MJ。</summary>
        public static string Energy(long joule)
        {
            if (joule >= 1_000_000_000L)
                return (joule / 1_000_000_000.0).ToString("0.##") + " GJ";
            if (joule >= 1_000_000L)
                return (joule / 1_000_000.0).ToString("0.#") + " MJ";
            return joule + " J";
        }
    }
}
