using System;
using System.Collections.Generic;
using UnityEngine;

namespace LogisticsHub
{
    /// <summary>
    /// 【0.9.65】站体自动修复：耐久掉了就按秒往回补，电从站内电池扣。
    ///
    /// <para>
    /// <b>为什么需要它</b>：实机里清洗跑到 14% 站体就被黑雾拆了，本轮作废、15 GJ 白扣。
    /// 给建筑加「无敌」能解决，但那是另一套规则；自动修复是玩家本来就能理解的机制
    /// —— 花电把耐久修回来，修不回来就照旧被打死。
    /// </para>
    ///
    /// <para>
    /// <b>耐久是原版数据</b>：<c>EntityData.combatStatId → SkillSystem.combatStats</c>，
    /// 面板上的「耐久 xx%」和地爆天星的触发判据读的都是这一份，
    /// 所以这里改 <c>hp</c> 等于原版真的把建筑修好了（黑雾要重新把它打下去）。
    /// </para>
    ///
    /// <para>
    /// <b>不是白修</b>：按「修出来的百分比」收费（默认 10 MJ / 1%）。
    /// 电池不够就按比例少修（不硬停、不倒扣），所以断电时它会自动让位给采矿和炮塔。
    /// 耐久跌到清洗线（40%）以下时速度 ×2 —— 让它在被打死之前追得上伤害。
    /// </para>
    /// </summary>
    internal static class StationRepair
    {
        private class St
        {
            public long LastTick = -1;
            public float Acc;          // 不足 1 点 hp 的零头
            public bool WasRepairing;
            public bool LoggedFull;
        }

        private static readonly Dictionary<long, St> _states = new Dictionary<long, St>();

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

        /// <summary>站被拆掉时清掉状态，避免 entityId 被复用后带着旧进度。</summary>
        public static void Forget(int entityId)
        {
            if (entityId <= 0 || _states.Count == 0)
                return;
            _tmpKeys.Clear();
            foreach (long k in _states.Keys)
                if (StationKey.Entity(k) == entityId)
                    _tmpKeys.Add(k);
            for (int i = 0; i < _tmpKeys.Count; i++)
                _states.Remove(_tmpKeys[i]);
            _tmpKeys.Clear();
        }

        private static readonly List<long> _tmpKeys = new List<long>(4);

        /// <summary>当前是否在修（面板/日志用）。</summary>
        public static bool IsRepairing(int entityId, int planetId = -1)
        {
            if (entityId <= 0)
                return false;
            foreach (KeyValuePair<long, St> kv in _states)
            {
                if (StationKey.Entity(kv.Key) != entityId)
                    continue;
                if (planetId >= 0 && StationKey.Planet(kv.Key) != planetId)
                    continue;
                return kv.Value.WasRepairing;
            }
            return false;
        }

        /// <summary>由站体巡环每帧调用（只跑玩家当前所在行星 —— 伤害也只会在这颗行星上发生）。</summary>
        public static void Tick(PlanetFactory factory, StationComponent sc)
        {
            if (!Plugin.RepairEnable)
                return;
            if (factory == null || sc == null || sc.entityId <= 0)
                return;

            int sid;
            CombatStat[] buf;
            if (!StationPurge.TryStat(factory, sc.entityId, out sid, out buf))
                return;
            // sid <= 0 = 从没挨过打（满耐久），没得修。
            if (sid <= 0 || buf == null || buf[sid].hpMax <= 0)
                return;

            St st = Get(StationKey.Of(factory, sc.entityId));

            long now = GameMain.gameTick;
            long dtTicks = st.LastTick < 0 ? 0 : now - st.LastTick;
            st.LastTick = now;
            if (dtTicks <= 0)
                return;                                // 暂停 / 同一逻辑帧
            if (dtTicks > 600)
                dtTicks = 600;                         // 极端卡顿：最多按 10 s 补

            ref CombatStat cs = ref buf[sid];
            int missing = cs.hpMax - cs.hp;
            if (missing <= 0)
            {
                if (st.WasRepairing)
                {
                    st.WasRepairing = false;
                    Plugin.Log.LogInfo("自动修复: 站 id=" + sc.id + " 耐久已回满（100%）");
                }
                st.Acc = 0f;
                return;
            }

            float ratio = cs.hp / (float)cs.hpMax;
            float boost = ratio <= C.PurgeHpTrigger ? C.RepairCriticalBoost : 1f;
            float sec = dtTicks / 60f;

            // 本次「想修」的点数（还带小数），再按电池余量打折。
            float want = cs.hpMax * (Plugin.RepairPercentPerSec * boost / 100f) * sec + st.Acc;
            if (want <= 0f)
                return;
            // 先按缺口封顶再算钱：不然最后 1% 会按「本来想修的 2%」收费，多扣一倍电。
            if (want > missing)
                want = missing;

            float percent = want / cs.hpMax * 100f;
            long needJ = (long)(percent * Plugin.RepairEnergyPerPercentMj * 1_000_000f);

            if (needJ > 0)
            {
                if (sc.energy <= 0)
                {
                    st.Acc = 0f;
                    if (st.WasRepairing)
                    {
                        st.WasRepairing = false;
                        Plugin.Log.LogInfo("自动修复: 站 id=" + sc.id + " 站内电池见底，暂停修复" +
                                           "（耐久 " + (ratio * 100f).ToString("0") + "%）");
                    }
                    return;
                }

                if (sc.energy < needJ)
                {
                    float k = (float)sc.energy / needJ;
                    want *= k;
                    needJ = sc.energy;
                }

                sc.energy -= needJ;
                if (sc.energy < 0)
                    sc.energy = 0;
            }

            int gain = (int)want;
            if (gain <= 0)
            {
                st.Acc = want;                         // 攒着，够 1 点再落账
                return;
            }
            if (gain > missing)
                gain = missing;

            cs.hp += gain;
            if (cs.hp > cs.hpMax)
                cs.hp = cs.hpMax;
            st.Acc = want - gain;
            if (st.Acc < 0f)
                st.Acc = 0f;

            if (!st.WasRepairing)
            {
                st.WasRepairing = true;
                st.LoggedFull = false;
                Plugin.Log.LogInfo("自动修复: 站 id=" + sc.id + " 开始修复 · 耐久 " +
                                   (ratio * 100f).ToString("0") + "% → 100%" +
                                   " · " + (Plugin.RepairPercentPerSec * boost).ToString("0.#") + "%/s" +
                                   (boost > 1f ? "（低于 " + (C.PurgeHpTrigger * 100f).ToString("0") +
                                                 "% 提速 ×" + C.RepairCriticalBoost.ToString("0") + "）" : "") +
                                   " · " + Plugin.RepairEnergyPerPercentMj.ToString("0.#") + " MJ/1%");
            }
        }
    }
}
