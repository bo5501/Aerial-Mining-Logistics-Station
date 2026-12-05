using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace LogisticsHub
{
    /// <summary>
    /// 【0.9.63 / 0.9.76】站体主模型（基座 / 塔身 / 碟体）的渲染归属。
    ///
    /// <para>
    /// 历史：站体原先交给原版 GPU 实例化（<c>GPUInstancingManager.AddModel</c> →
    /// <c>ObjectRenderer</c> → <c>BatchRenderer</c> → <c>DrawMeshInstancedIndirect</c>）。
    /// 那条路径上有三道「开局一次性快照」：
    /// </para>
    /// <code>
    /// // GPUInstancingManager.Init()（GameMain.Awake 里只跑一次）
    /// prefabDescs[i] = modelArray[i].prefabDesc;
    /// lodCounts[i]   = modelArray[i].prefabDesc.lodCount;   // 抄一份，之后不再更新
    /// ...
    /// public ObjectRenderer GetObjectRenderer(int modelIndex) {
    ///     if (lodCounts[modelIndex] &lt;= 0) return null;      // ← 这一局永不渲染
    ///     ... objectRenderers[modelIndex].Init(this, modelIndex, prefabDescs[modelIndex], ...)
    /// }
    /// </code>
    /// <para>
    /// 我们的 ModelProto 是运行时注册的，抄表那一刻它可能还没进 <c>dataArray</c>、
    /// 或者 <c>prefabDesc</c> 还是 null —— 于是这三张表里 <c>[673]</c> 永久是空/0，
    /// 实例加进去了却一个像素都不画（0.9.61 / 0.9.62 实机就是「炮塔、光柱、光环都在，
    /// 站体整块不见」）。0.9.63 因此改成自己画。
    /// </para>
    /// <para>
    /// 【0.9.76】但自己画之后，站体的光照与排序口径就和原版不一样了：
    /// 原版是<b>逐个 submesh</b> 用自己那份材质画的，透明件（玻璃 / 光柱槽）自然进透明队列；
    /// 而且原版由 BatchRenderer 统一喂光照。改成普通 MeshRenderer 之后，
    /// 「基座 4 座激光塔」的明暗、以及它射出的连续激光的遮挡关系都对不上 0.9.50。
    /// </para>
    /// <para>
    /// 所以 0.9.76 把<b>默认路线改回原版实例化</b>（= 0.9.50），
    /// 缺的那三张表由 <see cref="StaticTables"/> 补（<c>prefabDescs / lodCounts</c> 等）；
    /// 只有原版确实拿不到实例时（<see cref="InstancedAlive"/> 为 false）才退回自绘。
    /// 路线由 <see cref="C.BodyRenderMode"/> 控制：auto（默认）/ instanced / self。
    /// </para>
    /// </summary>
    internal static class StationRender
    {
        private static bool _loggedRelease;
        private static int _loggedMode = -1;

        /// <summary>当前生效的路线（打日志用）。</summary>
        private static string Mode
        {
            get { return (C.BodyRenderMode ?? "auto").Trim().ToLowerInvariant(); }
        }

        /// <summary>
        /// 这座站要不要由我们自己画站体。
        ///
        /// <para>
        /// <c>self</c> → 永远自绘；<c>instanced</c> → 永远交给原版；
        /// <c>auto</c> → <b>只要原版那几张表里有我们的下标就走原版</b>（= 0.9.50），
        /// 表里缺格（<c>prefabDescs[673]</c> 为 null / <c>lodCounts[673]</c> 为 0）
        /// 才自绘。0.9.61 / 0.9.62 的「站体整块不见」就是表里缺格。
        /// </para>
        /// <para>
        /// 注意这里<b>不</b>拿 <c>objectRenderers[673]</c> 当门槛：它要等第一次
        /// <c>AddModel</c> 才建，读档时序上可能比这里晚一帧 —— 拿它当门槛会把
        /// 「原版正常」误判成「原版不行」，白白退回自绘（也就是 0.9.75 那套观感）。
        /// 真正的兜底在 <c>Update</c> 里（<see cref="InstancedAlive"/>）。
        /// </para>
        /// </summary>
        internal static bool WantSelfDraw(PlanetFactory factory, int entityId)
        {
            string mode = Mode;
            if (mode == "self")
                return true;
            if (mode == "instanced")
                return false;
            return !TablesReady();
        }

        /// <summary>原版 GPU 实例化那几张「按模型 id 索引」的表里，我们这一格齐不齐。</summary>
        internal static bool TablesReady()
        {
            try
            {
                GPUInstancingManager gpui = GameMain.gpuiManager;
                if (gpui == null || gpui.prefabDescs == null || gpui.lodCounts == null)
                    return false;
                int m = C.ModelId;
                if (m <= 0 || m >= gpui.prefabDescs.Length || m >= gpui.lodCounts.Length)
                    return false;
                if (gpui.prefabDescs[m] == null)
                    return false;
                if (gpui.lodCounts[m] <= 0)
                    return false;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// 原版这条路上，这座站是不是真的会画出来。
        ///
        /// <para>
        /// 逐环检查 —— 任何一环断掉，原版就一个像素都不会画：
        /// 1. <c>gpui.prefabDescs[673]</c> 有值（<c>ObjectRenderer.Init</c> 要拿它建 batch）；
        /// 2. <c>gpui.lodCounts[673] &gt; 0</c>（<c>GetObjectRenderer</c> 的第一道门槛）；
        /// 3. <c>gpui.objectRenderers[673]</c> 已经建出来；
        /// 4. 这个 entity 的 <c>modelId &gt; 0</c>（实例真的加进了实例池）。
        /// </para>
        /// </summary>
        internal static bool InstancedAlive(PlanetFactory factory, int entityId)
        {
            try
            {
                GPUInstancingManager gpui = GameMain.gpuiManager;
                if (gpui == null || gpui.prefabDescs == null || gpui.lodCounts == null ||
                    gpui.objectRenderers == null)
                    return false;

                int m = C.ModelId;
                if (m <= 0 || m >= gpui.prefabDescs.Length || m >= gpui.lodCounts.Length ||
                    m >= gpui.objectRenderers.Length)
                    return false;

                if (gpui.prefabDescs[m] == null)
                    return false;
                if (gpui.lodCounts[m] <= 0)
                    return false;
                if (gpui.objectRenderers[m] == null)
                    return false;

                if (factory == null || factory.entityPool == null ||
                    entityId <= 0 || entityId >= factory.entityPool.Length)
                    return false;
                if (factory.entityPool[entityId].id != entityId)
                    return false;
                if (factory.entityPool[entityId].modelId <= 0)
                    return false;

                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// 自绘站体：不透明件一个 renderer，透明件（玻璃 / 光柱槽）另一个。
        ///
        /// <para>
        /// 透明件必须单独一个 renderer：一个 MeshRenderer 挂全部材质时，
        /// Unity 按<b>整个 renderer</b> 排序（取材质 0 的队列），
        /// 透明子网格会被塞进不透明队列并写深度 —— 它后面 / 里面的东西全被挡掉
        /// （0.9.75 实机：基座激光塔发白糊掉、激光射线被深度剔除）。
        /// 拆成两块之后 Unity 按各自的队列排，恢复原版那种「透明件最后画、不挡人」。
        /// </para>
        /// </summary>
        internal static bool BuildSelfBody(Transform root, out MeshRenderer body, out MeshRenderer fx)
        {
            body = null;
            fx = null;
            if (root == null)
                return false;

            try
            {
                Mesh bodyMesh = StationMesh.BodyOpaqueMesh();
                Material[] bodyMats = StationMesh.BodyOpaqueMats();
                if (bodyMesh == null || bodyMats == null || bodyMats.Length == 0)
                {
                    Plugin.Log.LogWarning("站体: 自绘网格或材质没建好（网格=" +
                                          (bodyMesh != null) + " 材质=" +
                                          (bodyMats != null ? bodyMats.Length : 0) +
                                          "），这座站会看不到塔身");
                    return false;
                }

                var bodyGo = new GameObject("hub-body");
                bodyGo.layer = 0;
                bodyGo.transform.SetParent(root, false);
                bodyGo.AddComponent<MeshFilter>().sharedMesh = bodyMesh;
                body = bodyGo.AddComponent<MeshRenderer>();
                body.sharedMaterials = bodyMats;
                body.shadowCastingMode = ShadowCastingMode.On;
                // 和原版一致：我们自己的 prefabDesc.recvShadow = 99，
                // 原版实例化路径（BatchRenderer → DrawMeshInstancedIndirect）就是 receiveShadows = true。
                body.receiveShadows = true;
                body.lightProbeUsage = LightProbeUsage.BlendProbes;
                body.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes;

                Mesh fxMesh = StationMesh.BodyFxMesh();
                Material[] fxMats = StationMesh.BodyFxMats();
                if (fxMesh != null && fxMats != null && fxMats.Length > 0)
                {
                    var fxGo = new GameObject("hub-body-fx");
                    fxGo.layer = 0;
                    fxGo.transform.SetParent(root, false);
                    fxGo.AddComponent<MeshFilter>().sharedMesh = fxMesh;
                    fx = fxGo.AddComponent<MeshRenderer>();
                    fx.sharedMaterials = fxMats;
                    fx.shadowCastingMode = ShadowCastingMode.Off;
                    fx.receiveShadows = false;
                    fx.lightProbeUsage = LightProbeUsage.BlendProbes;
                    fx.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes;
                }
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("站体: 自绘 MeshRenderer 创建失败（这座站看不到塔身）: " + e);
                body = null;
                fx = null;
                return false;
            }
        }

        /// <summary>
        /// 摘掉这座站的原版实例化模型（只在自绘时调，免得同一块几何被画两遍）。
        /// 每帧调用，只在真的存在实例时动手，幂等。
        /// </summary>
        internal static void ReleaseInstanced(PlanetFactory factory, int entityId)
        {
            try
            {
                if (factory == null || factory.entityPool == null ||
                    entityId <= 0 || entityId >= factory.entityPool.Length)
                    return;
                if (factory.entityPool[entityId].id != entityId)
                    return;

                int modelId = factory.entityPool[entityId].modelId;
                if (modelId <= 0)
                    return;

                GPUInstancingManager gpui = GameMain.gpuiManager;
                if (gpui != null)
                    gpui.RemoveModel(C.ModelId, modelId, true);
                factory.entityPool[entityId].modelId = 0;

                if (!_loggedRelease)
                {
                    _loggedRelease = true;
                    Mesh mesh = StationMesh.Get();
                    Plugin.Log.LogInfo("站体: 原版实例化那份已让位（modelId=" + modelId +
                                       " 已摘除），改由自带 MeshRenderer 画" +
                                       "（网格顶点=" + (mesh != null ? mesh.vertexCount : 0) +
                                       " submesh=" + (mesh != null ? mesh.subMeshCount : 0) + "）");
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("站体: 摘除原版实例失败（不影响自带渲染）: " + e.Message);
            }
        }

        /// <summary>一次性把「这条站体走的是哪条路」打进日志，方便实机对照。</summary>
        internal static void LogRoute(bool selfDraw)
        {
            int key = selfDraw ? 1 : 0;
            if (_loggedMode == key)
                return;
            _loggedMode = key;

            if (selfDraw)
            {
                Plugin.Log.LogInfo("站体渲染: 自绘（hub-body + hub-body-fx）—— " +
                                   "原版实例化这条路当前不完整（配置 Body/RenderMode=" +
                                   Mode + "）；想强制回到 0.9.50 的观感就把它改成 instanced");
            }
            else
            {
                Plugin.Log.LogInfo("站体渲染: 原版 GPU 实例化（= 0.9.50 的做法）—— " +
                                   "光照 / 逐 submesh 排序 / 透明件全部交回游戏，" +
                                   "基座 4 座激光塔与激光射线的遮挡关系跟着恢复" +
                                   "（配置 Body/RenderMode=" + Mode + "）");
            }
        }
    }
}
