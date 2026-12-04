using System;
using UnityEngine;

namespace LogisticsHub
{
    /// <summary>
    /// 【0.9.48】全星系站体逻辑驱动。
    ///
    /// <para>
    /// <b>为什么要它</b>：0.9.47 及以前，采矿 / 大气吸收 / 地热发电 / 核电 / 自动修复 /
    /// 清洗检测全都写在 <c>StationTurrets.Update</c> 里，而那个 Update 只遍历
    /// <c>GameMain.localPlanet</c> —— 玩家坐飞船去别的星系，A 星系的站就<b>整条停摆</b>：
    /// 不采矿、不吸气、地热不发电、核电不烧棒、耐久不修。玩家在 B 星系待十分钟，
    /// A 星系的产量是零。这就是「跨星系不工作」。
    /// </para>
    ///
    /// <para>
    /// <b>为什么能跑未加载行星</b>：DSP 的 <c>GameLogic</c> 每逻辑帧对
    /// <c>GameMain.data.factories[0..factoryCount)</c> <b>全部</b>工厂调用
    /// <c>System.GameTick</c>（只把 <c>isActive = localLoadedFactory == factory</c> 传下去），
    /// 也就是「统计面板里未加载行星的产量一直在涨」的原因。我们的生产逻辑是纯数据
    /// （写 <c>station.storage</c> / <c>station.energy</c>），不依赖渲染，所以在这里跑同样成立。
    /// </para>
    ///
    /// <para>
    /// <b>不在这里跑什么</b>：炮塔开火、护盾、光柱、干扰带电弧、扫描臂 ——
    /// 那些要 <c>skillSystem</c> 的射线池和场景对象，未加载行星既没有也不需要。
    /// 它们仍然留在 <see cref="StationTurrets"/> 的 Update 里，只服务玩家眼前这颗行星。
    /// </para>
    ///
    /// <para>
    /// <b>时间基准</b>：<c>GameMain.gameTick</c>（逻辑帧，60/s）。暂停不涨、倍速自然快；
    /// 卡顿/切场景时单帧最多补 6 帧，避免一次倾泻几十秒产量。
    /// </para>
    /// </summary>
    internal static class StationGlobal
    {
        private static long _lastTick = -1;
        private static int _errCount;      // 连续异常次数（读档瞬间的偶发异常不该永久停掉驱动）
        /// <summary>调试：上一次打印「全星系驱动」时的站数，避免刷屏。</summary>
        private static int _lastStations = -1;

        /// <summary>每逻辑帧调用一次（挂在 <c>GameMain.FixedUpdate</c> 的 Postfix）。</summary>
        public static void Tick()
        {
            if (_errCount >= 5)
                return;                                   // 连续 5 次都炸才停，避免读档瞬间一次异常永久停摆

            GameData data = GameMain.data;
            if (data == null || data.factories == null)
                return;

            long now = GameMain.gameTick;
            if (_lastTick < 0)
            {
                _lastTick = now;
                return;                                   // 首帧只建立基准，不补产量
            }

            long dtTicks = now - _lastTick;
            _lastTick = now;
            if (dtTicks <= 0)
                return;                                   // 同一逻辑帧（渲染帧率高于逻辑帧）
            if (dtTicks > 6L)
                dtTicks = 6L;                             // 卡顿 / 切场景：最多补 0.1 s
            float dt = dtTicks / 60f;

            try
            {
                PlanetFactory[] fs = data.factories;
                int n = Mathf.Min(data.factoryCount, fs.Length);
                int live = 0;

                for (int i = 0; i < n; i++)
                {
                    PlanetFactory f = fs[i];
                    if (f == null || f.transport == null || f.entityPool == null || f.planet == null)
                        continue;

                    StationComponent[] pool = f.transport.stationPool;
                    if (pool == null)
                        continue;

                    int cursor = Mathf.Min(f.transport.stationCursor, pool.Length);
                    for (int j = 1; j < cursor; j++)
                    {
                        StationComponent sc = pool[j];
                        // pool 里空位很多（拆掉的站留 null），撞上空位会让整轮中断。
                        if (sc == null || sc.id != j || sc.entityId <= 0 ||
                            sc.entityId >= f.entityPool.Length)
                            continue;

                        EntityData ed = f.entityPool[sc.entityId];
                        if (ed.protoId != C.ItemId && ed.modelIndex != C.ModelId)
                            continue;

                        live++;
                        try
                        {
                            TickOne(f, sc, ed, dt);
                        }
                        catch (Exception e)
                        {
                            // 单个站出错不能拖垮整轮（否则一颗坏站会让全星区的站都停摆）。
                            Plugin.Log.LogError("全星系站体 tick 异常（跳过该站）: " + e);
                        }
                    }
                }

                _errCount = 0;

                if (live != _lastStations)
                {
                    _lastStations = live;
                    if (live > 0)
                        Plugin.Log.LogInfo("全星系站体: 正在驱动 " + live + " 座站（玩家不在的行星也照常采矿/发电）");
                }
            }
            catch (Exception e)
            {
                // 读档过程中 factories 正在重建，偶发异常是正常的：连续 5 次都炸才停。
                _errCount++;
                if (_errCount <= 5)
                    Plugin.Log.LogError("全星系站体驱动异常（第 " + _errCount + " 次）: " + e);
            }
        }

        /// <summary>一个新存档 / 读档后重置时间基准。</summary>
        public static void Reset()
        {
            _lastTick = -1;
            _errCount = 0;
            _lastStations = -1;
        }

        /// <summary>一座站的生产类逻辑。顺序与 <c>StationTurrets.Update</c> 里完全一致。</summary>
        private static void TickOne(PlanetFactory f, StationComponent sc, EntityData ed, float dt)
        {
            // 卡槽自愈：storage 与 priorityLocks 都必须到 MaxItemKinds。
            StationSlots.Ensure(sc);

            // 底座钻孔：算出「能不能工作（电网 / 地热自供）/ 地热强度」，并往站点能量池充电。
            StationDrill.Tick(f, sc, ed.pos, ed.rot, dt);
            // 底部吸气钟：把矿脉吸进站点仓储。
            StationMiner.Tick(f, sc, ed.pos, dt);
            // 塔顶进气环：把行星大气吸进站点仓储（创世之书的气体）。
            StationGas.Tick(f, sc, dt);
            // 地爆天星：耐久见底就开炸（推进在 StationPurge.TickGlobal，另挂一处）。
            StationPurge.Tick(f, sc);
            // 自动修复：把耐久补回来。
            StationRepair.Tick(f, sc);
        }
    }
}
