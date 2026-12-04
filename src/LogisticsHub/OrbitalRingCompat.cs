using UnityEngine;

namespace LogisticsHub
{
    /// <summary>
    /// 星环（OrbitalRing）兼容：只处理一件会真正挡住玩法的事 —— **跨星系派船被它的星门拦住**。
    ///
    /// 星环的 <c>DispatchSupplyShipPrefixPatch</c> / <c>DispatchDemandShipPrefixPatch</c> 逻辑：
    ///   · 星系内（takeWarper == false）      → 放行；
    ///   · 两端都有「超空间中继器」            → 放行，还白送 +2 翘曲器；
    ///   · 否则 <c>energyMax != 12 GJ</c>     → 直接 return false，连翘曲器都不看。
    ///
    /// 「精确等于」这点很关键：本站原设计 30 GJ（0.9.9 从 800 MJ 提上来的）必然落进第三条，
    /// 装星环后本站就只能做星系内物流。所以改成「**装了星环才**用 12 GJ」：
    /// 装星环换跨星系能力，没装的话 30 GJ 一动不动。
    ///
    /// 检测本身统一在 <see cref="ModCompat.HasOrbitalRing"/>（插件 GUID + 补丁 owner 两路），
    /// 这里只负责「有这个 MOD 时取什么值」。
    ///
    /// 代价（已与用户确认）：12 GJ 下满载炮塔（0.9.61 起激光 400 MW + 电浆 327 MW ≈ 727 MW，
    /// 电网补 120 MW → 净放电约 607 MW）持续作战的容错时长从约 49 s 降到约 20 s；
    /// 日常采矿 79 MW 靠电网补，无感。
    /// 另外星环还有一条 <c>warperCount > 21</c>（它在 DetermineDispatch 里先 +20 再 -20），
    /// 所以跨星系**至少得带 2 个翘曲器**，光有能量池不够。
    /// </summary>
    internal static class OrbitalRingCompat
    {
        /// <summary>装了星环。</summary>
        public static bool Present
        {
            get { return ModCompat.HasOrbitalRing; }
        }

        /// <summary>站内能量池应该用的上限（J）：有星环走它的判定线，否则走本站设计值。</summary>
        public static long EnergyAcc
        {
            get { return Present ? C.StarGateEnergyAcc : C.MaxEnergyAcc; }
        }

        /// <summary>面板 / 日志用的可读文本，例如「12 GJ」。</summary>
        public static string EnergyText
        {
            get { return (EnergyAcc / 1_000_000_000.0).ToString("0.#") + " GJ"; }
        }
    }
}
