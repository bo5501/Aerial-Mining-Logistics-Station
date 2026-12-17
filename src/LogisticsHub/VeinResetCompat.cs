using System;
using HarmonyLib;

namespace LogisticsHub
{
    /// <summary>
    /// 矿脉被整体重置时的联动（代表 MOD：星球再生矿物 / SpaceTimeResonanceCore 的「矿脉重构」）。
    ///
    /// <para><b>会发生什么</b>：这类 MOD 把整池矿脉清空（<c>RemoveVeinWithComponents</c>），
    /// 再按自己抽到的矿种重新生成写进 <c>veinPool</c>，最后调
    /// <c>PlanetFactory.InitVeinGroups</c> + <c>RecalculateAllVeinGroups</c> 重建矿脉组。
    /// 于是行星上的矿种、每条矿脉的下标 / 位置 / 储量全部换了一套。</para>
    ///
    /// <para><b>本站哪几处会因此过期</b>（都是按「矿脉」缓存的运行时数据）：</para>
    /// <list type="number">
    /// <item><see cref="StationMiner"/> 的矿脉索引表 —— 旧下标现在指向别的矿或根本不存在的矿脉；</item>
    /// <item><see cref="StationDrill"/> 的星球矿产统计（1.5 s 缓存）—— 面板的储量 / 处数是旧星球的；</item>
    /// <item><see cref="StationDrill"/> 的右列自动格 —— 格子里还占着旧矿种，
    ///       新抽到的矿种没有卡槽就采不出来（<c>MineMixed</c> 只采有卡槽的矿）。</item>
    /// </list>
    ///
    /// <para><b>做法</b>：挂在原版 <c>PlanetFactory.RecalculateAllVeinGroups</c> 的后缀上
    /// （矿脉重构落地时一定会调它，其它改写矿脉的 MOD 重建矿组时也会调）。
    /// 这里只作废缓存、交给各模块按自己的节拍重来 —— 不触碰对方的矿脉数据本身。
    /// 另外 <see cref="StationMiner"/> 与 <see cref="StationDrill"/> 各自还带一层
    /// 「矿脉/资源集合签名」兜底：就算有 MOD 直接改 <c>veinPool</c> 而没调上面那个方法，
    /// 下一轮也会自己发现并重建。</para>
    /// </summary>
    internal static class VeinResetCompat
    {
        private static float _lastLogAt = -99f;
        private static int _lastLogPlanet = -1;

        /// <summary>矿脉组被重算（矿脉池内容变了）时调用；返回是否真的作废了本站的缓存。</summary>
        public static bool OnVeinGroupsRecalculated(PlanetFactory f)
        {
            if (f == null || f.planet == null || f.planet.id <= 0)
                return false;
            int pid = f.planet.id;

            bool anyMiner = StationMiner.OnPlanetVeinsChanged(pid);
            bool anyDrill = StationDrill.OnPlanetVeinsChanged(pid);
            if (!anyMiner && !anyDrill)
                return false;

            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now - _lastLogAt > 2f || _lastLogPlanet != pid)
            {
                _lastLogAt = now;
                _lastLogPlanet = pid;
                Plugin.Log.LogInfo("矿脉重置: 行星 id=" + pid + " 的矿脉组已重算 → 已作废 " +
                                   (anyMiner && anyDrill ? "矿脉索引 / 矿产统计" :
                                    anyMiner ? "矿脉索引" : "矿产统计") +
                                   "，采矿与自动格将在下一轮按新矿种重建");
            }
            return true;
        }
    }

    /// <summary>
    /// 原版 <c>PlanetFactory.RecalculateAllVeinGroups</c> 的后缀：矿脉组重建完成时通知
    /// <see cref="VeinResetCompat"/>。
    ///
    /// 触发时机：矿脉重构（星球再生矿物）、原版矿脉耗尽移除、地形整平删矿脉、读档重建矿组。
    /// 这里只清本站的运行时缓存（很便宜），不写游戏数据；读档时缓存本来也是空的，
    /// 不会产生任何副作用。
    /// </summary>
    [HarmonyPatch(typeof(PlanetFactory), "RecalculateAllVeinGroups")]
    internal static class Patch_VeinGroupsRecalculated
    {
        private static void Postfix(PlanetFactory __instance)
        {
            try
            {
                VeinResetCompat.OnVeinGroupsRecalculated(__instance);
            }
            catch (Exception e)
            {
                if (UnityEngine.Time.frameCount % 600 == 0)
                    Plugin.Log.LogWarning("矿脉重置联动失败: " + e.Message);
            }
        }
    }
}
