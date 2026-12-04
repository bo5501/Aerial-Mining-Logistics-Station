using System;

namespace LogisticsHub
{
    /// <summary>
    /// 【0.9.48】一个站的全星区唯一键。
    ///
    /// <para>
    /// <b>为什么需要</b>：所有模块的运行时缓存原本都用 <c>sc.entityId</c> 做键，
    /// 而 <c>entityId</c> 是<b>每个 PlanetFactory 独立编号</b>的 —— 两个行星上各有一个站，
    /// 完全可能都是 <c>entityId = 137</c>。0.9.47 之前只在<b>本地行星</b>跑逻辑，所以撞不上；
    /// 0.9.48 起改成全星系驱动（玩家在 B 星系时 A 星系的站照样采矿），
    /// 同一个字典里就会同时装两个行星的站，键必须带上行星。
    /// </para>
    ///
    /// <para>
    /// 高 32 位 = <c>planet.id</c>，低 32 位 = <c>entityId</c>。
    /// 行星 id 是存档内唯一且稳定的（0 号是太空/无效，正常行星从 1 起）。
    /// </para>
    /// </summary>
    internal static class StationKey
    {
        /// <summary>行星 id + 实体 id 组合成全星区唯一的缓存键。</summary>
        public static long Of(PlanetFactory factory, int entityId)
        {
            int pid = factory != null && factory.planet != null ? factory.planet.id : 0;
            return ((long)pid << 32) | (uint)entityId;
        }

        /// <summary>从组合键里取回 entityId（拆站清理 / 面板查询用）。</summary>
        public static int Entity(long key)
        {
            return (int)(key & 0xFFFFFFFFL);
        }

        /// <summary>从组合键里取回行星 id。</summary>
        public static int Planet(long key)
        {
            return (int)(key >> 32);
        }
    }
}
