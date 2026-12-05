using System;

namespace LogisticsHub
{
    /// <summary>
    /// 补齐原版「按模型 id 索引」的那几张静态表。
    ///
    /// <para>
    /// 原版在 <c>GameMain.Awake</c> 里一次性把这几张表抄好：
    /// </para>
    /// <code>
    /// SpaceSector.InitPrefabDescArray();      // SpaceSector.PrefabDescByModelIndex
    /// PlanetFactory.InitPrefabDescArray();    // PlanetFactory.PrefabDescByModelIndex
    /// ...
    /// SkillSystem.Init(...)                   // RoughRadius/RoughWidth/BarWidth…ByModelIndex
    /// </code>
    /// <para>
    /// 数据源都是**那一刻**的 <c>LDB.models.dataArray</c>。我们的 ModelProto 是运行时注册的，
    /// 抄表时它要么还没进 <c>dataArray</c>、要么 <c>prefabDesc</c> 还是 null —— 于是表里
    /// <c>[673]</c> 这一格永久是 <c>null</c>。这不只是显示问题，原版很多地方直接解引用它：
    /// </para>
    /// <code>
    /// // PlanetFactory.HasEnemyBuildingNear（玩家点开建筑时每帧都调）
    /// PrefabDesc prefabDesc = PlanetFactory.PrefabDescByModelIndex[local.modelIndex];
    /// ...
    /// ColliderData[] buildColliders = prefabDesc.buildColliders;   // ← null 就 NRE
    /// </code>
    /// <para>
    /// 实机报错（2026-12-05，0.9.72）：
    /// <c>NullReferenceException at PlanetFactory.HasEnemyBuildingNear + PlayerAction_Inspect.GameTick</c>
    /// —— 附近有黑雾基地时点开本站就崩，正是这一格为 null。
    /// </para>
    /// <para>
    /// 所以每次「表已经建好」的时刻都补一次（幂等、按需扩容、只碰我们自己的下标）。
    /// </para>
    /// </summary>
    internal static class StaticTables
    {
        private static int _loggedDescId = -1;
        private static int _loggedSkillId = -1;
        private static int _loggedGpuiId = -1;

        internal static void Ensure()
        {
            PrefabDesc desc = StationPrefab.Current;
            if (desc == null)
                return;                     // 还没构造出来，下次再来

            try
            {
                int id = C.ModelId;

                // HasEnemyBuildingNear 会直接 buildColliders.Length，为 null 同样崩。
                // （StationPrefab.FillNullArrays 已经兜过一次，这里是第二道。）
                if (desc.buildColliders == null)
                    desc.buildColliders = new ColliderData[0];

                bool d1 = FillDesc(ref PlanetFactory.PrefabDescByModelIndex, desc);
                bool d2 = FillDesc(ref SpaceSector.PrefabDescByModelIndex, desc);

                bool s1 = FillFloat(ref SkillSystem.RoughRadiusByModelIndex, desc.roughRadius);
                bool s2 = FillFloat(ref SkillSystem.RoughWidthByModelIndex, desc.roughWidth);
                bool s3 = FillFloat(ref SkillSystem.RoughHeightByModelIndex, desc.roughHeight);
                bool s4 = FillFloat(ref SkillSystem.BarWidthByModelIndex, desc.barWidth);
                bool s5 = FillFloat(ref SkillSystem.BarHeightByModelIndex, desc.barHeight);

                // 【0.9.76】GPU 实例化自己那三张表。
                // 这三格空了，原版连「这个模型该画几个 submesh」都建不出来：
                // GetObjectRenderer 先看 lodCounts[673]，<=0 直接返回 null（这一局永不渲染）；
                // 建 ObjectRenderer 时又拿 prefabDescs[673] 去 Init batch。
                // 0.9.61 / 0.9.62 的「站体整块不见」就是栽在这里。
                bool g = FillGpui(desc);

                if ((d1 || d2) && _loggedDescId != id)
                {
                    _loggedDescId = id;
                    Plugin.Log.LogInfo("静态表: PrefabDescByModelIndex[" + id + "] 已补齐" +
                                       "（PlanetFactory=" + d1 + " SpaceSector=" + d2 +
                                       "，否则 HasEnemyBuildingNear 等处会 NRE）");
                }
                if ((s1 || s2 || s3 || s4 || s5) && _loggedSkillId != id)
                {
                    _loggedSkillId = id;
                    Plugin.Log.LogInfo("静态表: SkillSystem 尺寸表[" + id + "] 已补齐" +
                                       "（宽 " + desc.roughWidth.ToString("F1") +
                                       " 半径 " + desc.roughRadius.ToString("F1") +
                                       " 高 " + desc.roughHeight.ToString("F1") + "）");
                }
                if (g && _loggedGpuiId != id)
                {
                    _loggedGpuiId = id;
                    GPUInstancingManager gpui = GameMain.gpuiManager;
                    Plugin.Log.LogInfo("静态表: GPU 实例化表[" + id + "] 已补齐" +
                                       "（prefabDesc=" + (gpui != null && gpui.prefabDescs[id] != null) +
                                       " lodCount=" + (gpui != null ? gpui.lodCounts[id] : -1) +
                                       " rendererType=" + (gpui != null && gpui.rendererTypes != null
                                           ? gpui.rendererTypes[id] : -1) +
                                       "）—— 站体可以交回原版实例化画（= 0.9.50 的路线）");
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("补齐静态索引表失败: " + e.Message);
            }
        }

        /// <summary>
        /// 补 <see cref="GPUInstancingManager"/> 里「按模型 id 索引」的那几张表。
        ///
        /// <para>
        /// 这些表是 <c>GPUInstancingManager.Init()</c>（<c>GameMain.Awake</c> 里只跑一次）
        /// 从那一刻的 <c>LDB.models.modelArray</c> 抄的。我们的 ModelProto 是运行时注册的，
        /// 抄的时候它要么不在 <c>modelArray</c> 里、要么 <c>prefabDesc</c> 还是 null ——
        /// <c>[673]</c> 就成了 null / 0，之后实例加进去也一个像素都不画。
        /// </para>
        /// <para>
        /// 这里只补我们自己的下标，<b>幂等</b>；<c>lodCounts</c> 只在「原本 &lt;= 0」时才写，
        /// 绝不动别的模型，也不会把它写成 0（建造预览的 <c>GetPrebuildRenderer</c> 同样读这张表，
        /// 写成 0 会让本站的建造预览一起消失）。
        /// </para>
        /// </summary>
        private static bool FillGpui(PrefabDesc desc)
        {
            GPUInstancingManager gpui = GameMain.gpuiManager;
            if (gpui == null || gpui.prefabDescs == null || gpui.lodCounts == null)
                return false;               // 还没 Init，等下一次

            int m = C.ModelId;
            if (m <= 0 || m >= gpui.prefabDescs.Length || m >= gpui.lodCounts.Length)
                return false;

            bool changed = false;

            if (!ReferenceEquals(gpui.prefabDescs[m], desc))
            {
                gpui.prefabDescs[m] = desc;
                changed = true;
            }

            int lod = desc.lodCount > 0 ? desc.lodCount : 1;
            if (gpui.lodCounts[m] <= 0 && gpui.lodCounts[m] != lod)
            {
                gpui.lodCounts[m] = lod;
                changed = true;
            }

            // 建筑统一走普通 ObjectRenderer（rendererType = 0）。
            // 抄表时如果这一格是别的类型（比如被别的 mod 占了同一个 id），
            // 原版会用错渲染器 —— 这里钉回 0。
            if (gpui.rendererTypes != null && m < gpui.rendererTypes.Length && gpui.rendererTypes[m] != 0)
            {
                gpui.rendererTypes[m] = 0;
                changed = true;
            }

            if (gpui.objectTypes != null && m < gpui.objectTypes.Length &&
                gpui.objectTypes[m] != EObjectType.Entity)
            {
                // 与 Protos.cs 里注册 ModelProto 时写的一致（ObjectType = Entity, RendererType = 0）
                gpui.objectTypes[m] = EObjectType.Entity;
                changed = true;
            }

            return changed;
        }

        /// <summary>数组为 null（表还没建）就跳过；不够长就扩容；然后钉上我们的 desc。</summary>
        private static bool FillDesc(ref PrefabDesc[] arr, PrefabDesc desc)
        {
            if (arr == null)
                return false;               // 原版还没建表，等它建完再来
            if (arr.Length <= C.ModelId)
            {
                var grown = new PrefabDesc[C.ModelId + 64];
                Array.Copy(arr, grown, arr.Length);
                arr = grown;
            }
            if (ReferenceEquals(arr[C.ModelId], desc))
                return false;
            arr[C.ModelId] = desc;
            return true;
        }

        private static bool FillFloat(ref float[] arr, float value)
        {
            if (arr == null || value <= 0f)
                return false;
            if (arr.Length <= C.ModelId)
            {
                var grown = new float[C.ModelId + 64];
                Array.Copy(arr, grown, arr.Length);
                arr = grown;
            }
            if (Math.Abs(arr[C.ModelId] - value) < 0.001f)
                return false;
            arr[C.ModelId] = value;
            return true;
        }
    }
}
