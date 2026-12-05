using System;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using xiaoye97;

namespace LogisticsHub
{
    /// <summary>
    /// 【0.9.16】学 ProjectGenesis：直接掐掉 LDBTool 的 <c>Bind()</c>。
    /// <para>
    /// <c>PreAddProto → Bind → IdBind</c> 会拿 <c>BepInEx/config/LDBTool/LDBTool.CustomID.cfg</c>
    /// 里同名的 ConfigEntry 覆盖我们刚设好的 <c>proto.ID</c> —— 玩家配置里只要留着旧值
    /// （0.9.13 写下的 3996），我们的科技就会被塞回 ≥2000 的升级页，而且
    /// <c>FindTech()</c> 按 1997 找不到它 → Preload2 不跑 → 科技树 NRE。
    /// </para>
    /// <para>
    /// 之前是在 <c>PreAddProto</c> 之后反射把 ID 改回来，属于事后补救；ProjectGenesis
    /// 的做法是<b>从源头不让它改</b>：<c>[HarmonyPriority(Priority.VeryHigh)]</c> 前缀返回 false，
    /// 整个 Bind（ID + GridIndex 两条）直接跳过。优先级必须最高，否则别的 mod 也可能挂前缀。
    /// </para>
    /// </summary>
    [HarmonyPatch(typeof(LDBTool), "Bind")]
    [HarmonyPriority(Priority.VeryHigh)]
    internal static class Patch_LdbToolNoBind
    {
        // 默认（UseLDBToolCustomID=false）返回 false = 跳过原版 Bind；
        // 玩家确实要靠配置文件改 ID 时，把配置打开即可恢复 LDBTool 原行为。
        private static bool Prefix() => Plugin.UseLdbToolIds;
    }

    /// <summary>
    /// LDBTool 在 VFPreload.InvokeOnLoadWorkEnded 里才把 proto 追加进 dataArray，
    /// 且不会调 Preload()。这里在它跑完（同方法 Prefix 末端）补一次。
    /// </summary>
    [HarmonyPatch(typeof(VFPreload), "InvokeOnLoadWorkEnded")]
    [HarmonyAfter(LDBToolPlugin.MODGUID)]
    internal static class Patch_PostProtoPreload
    {
        // 【0.9.60】Prefix → Postfix：LDBTool 是在这个方法里（不是它的补丁里）把 proto
        // 追加进 dataArray 的，Prefix 跑在方法体之前，那时表里还没有我们的 proto。
        // 现在改到方法体之后，配合 Protos.PreloadAll 的时序守卫，两条路都安全。
        private static void Postfix()
        {
            try { Protos.PreloadAll(); }
            catch (Exception e) { Plugin.Log.LogError("PreloadAll 异常: " + e); }
        }
    }

    /// <summary>保底：读档时 SkillSystem 会遍历所有 model 的 prefabDesc。</summary>
    [HarmonyPatch(typeof(SkillSystem), MethodType.Constructor, typeof(SpaceSector))]
    internal static class Patch_SkillSystemCtor
    {
        private static void Prefix()
        {
            try { Protos.PreloadAll(); }
            catch (Exception e) { Plugin.Log.LogWarning("SkillSystem 兜底预加载异常: " + e.Message); }
        }
    }

    /// <summary>
    /// ModelProto.Preload 每次都会用 Resources.Load 重建 prefabDesc（PrefabPath 为空时退化为
    /// PrefabDesc.none）。我们的 prefab 是运行时构造的，必须在这里重新挂回去。
    /// </summary>
    [HarmonyPatch(typeof(ModelProto), "Preload")]
    internal static class Patch_ModelPreload
    {
        private static void Postfix(ModelProto __instance)
        {
            if (__instance == null || __instance.ID != C.ModelId)
                return;
            try
            {
                PrefabDesc desc = StationPrefab.GetDesc();
                __instance.prefabDesc = desc;
                if (desc?.mesh != null)
                    __instance.meshBounds = desc.mesh.bounds;

                // 自检：这一行能打印出真实数值，就说明 prefabDesc 已真正挂上而不是 none
                Material m0 = (desc?.materials != null && desc.materials.Length > 0) ? desc.materials[0] : null;
                Plugin.Log.LogInfo("prefabDesc 挂载完成: mesh顶点=" + (desc?.mesh != null ? desc.mesh.vertexCount : 0) +
                                   " 接口=" + (desc?.portPoses != null ? desc.portPoses.Length : 0) +
                                   " 泊位=" + (desc?.stationMaxShipCount ?? 0) +
                                   " shader=" + (m0 != null && m0.shader != null ? m0.shader.name : "none"));
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("挂载 prefabDesc 失败: " + e);
            }
            finally
            {
                // 无论 desc 是否构建成功，modelArray 都必须补齐，
                // 否则 modelArray[ModelId] 为 null 会让建筑退化成 PrefabDesc.none（不可见）
                try { Patch_ModelArray.Ensure(); }
                catch (Exception e) { Plugin.Log.LogWarning("Ensure modelArray 失败: " + e.Message); }
            }
        }
    }

    /// <summary>
    /// 【0.9.62】GPU 实例化管理器初始化前，先把本站的 prefabDesc 钉到 proto 上。
    ///
    /// <para>
    /// <c>GPUInstancingManager.Init()</c>（在 <c>GameMain.Awake</c> 里只跑一次）会把
    /// <c>modelArray[i].prefabDesc.lodCount</c> **抄成一份快照** 存进 <c>lodCounts[]</c>：
    /// </para>
    /// <code>
    /// lodCounts[i] = modelArray[i].prefabDesc.lodCount;
    /// // 之后 GetObjectRenderer() 里：
    /// if (lodCounts[modelIndex] &lt;= 0) return null;   // 这一局里永远不会画
    /// </code>
    /// <para>
    /// 我们的 prefabDesc 是运行时构造的，挂载时机取决于 proto 预加载的先后。只要快照那一刻
    /// 还没挂上（<c>PrefabDesc.none</c> → lodCount = 0），整座站的模型在这一局里就
    /// **永远不渲染** —— 而炮塔 / 光柱 / 光环是普通 MeshRenderer，照画不误，
    /// 于是看到的就是「塔身碟体没了，只剩基座上四座炮塔悬在空中」。
    /// </para>
    /// <para>
    /// 这里在快照之前补一次挂载（幂等）—— <b>0.9.71 起站体已经改由自带 MeshRenderer 画
    /// （见 <see cref="StationRender"/>），但建造预览 / 蓝图残影仍然走 <c>GetPrebuildRenderer</c>，
    /// 它也读 <c>lodCounts</c>，所以这一补必须留着</b>，否则本站的建造预览会消失。
    /// </para>
    /// </summary>
    [HarmonyPatch(typeof(GPUInstancingManager), "Init")]
    internal static class Patch_GPUInstancingInit
    {
        private static void Prefix()
        {
            try
            {
                PrefabDesc desc = StationPrefab.GetDesc();
                ModelProto model = LDB.models.Select(C.ModelId);
                if (model != null && desc != null && !ReferenceEquals(model.prefabDesc, desc))
                {
                    model.prefabDesc = desc;
                    if (desc.mesh != null)
                        model.meshBounds = desc.mesh.bounds;
                    Plugin.Log.LogInfo("GPU 实例化初始化前补挂 prefabDesc（lodCount=" + desc.lodCount + "）");
                }
                Patch_ModelArray.Ensure();
                // 这里正好在 PlanetFactory.InitPrefabDescArray() 之后（GameMain.Awake 里
                // 399 行抄表、400 行 CreateGPUInstancing），是补静态表的第一个可靠时机。
                StaticTables.Ensure();
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("GPU 实例化初始化前挂 prefabDesc 失败: " + e.Message);
            }
        }
    }

    /// <summary>
    /// 【0.9.73】<c>PlanetFactory.HasEnemyBuildingNear</c> 的空引用护栏。
    ///
    /// <para>
    /// 这个方法（玩家点开 / 悬停建筑时 <c>PlayerAction_Inspect.GameTick</c> 每帧都调）里：
    /// </para>
    /// <code>
    /// PrefabDesc prefabDesc = PlanetFactory.PrefabDescByModelIndex[local.modelIndex];
    /// ...
    /// ColliderData[] buildColliders = prefabDesc.buildColliders;   // ← null 就 NRE
    /// </code>
    /// <para>
    /// 而 <c>PrefabDescByModelIndex</c> 是 <c>GameMain.Awake</c> 里抄的一次性快照，
    /// 运行时注册的模型（我们的 673）那一格是 null —— 只要附近有黑雾基地（flag2 成立）
    /// 点开本站就崩。静态表已经由 <see cref="StaticTables"/> 补上，这里是最后一道护栏：
    /// 真拿不到 desc 时直接返回 false（当作「附近没有敌人」），不让原版解引用 null。
    /// </para>
    /// </summary>
    [HarmonyPatch(typeof(PlanetFactory), "HasEnemyBuildingNear")]
    internal static class Patch_HasEnemyBuildingNearGuard
    {
        private static readonly System.Collections.Generic.HashSet<int> _warned =
            new System.Collections.Generic.HashSet<int>();

        private static bool Prefix(PlanetFactory __instance, int objectId, ref bool __result)
        {
            try
            {
                if (__instance == null || objectId == 0)
                    return true;

                int modelIndex;
                if (objectId > 0)
                {
                    EntityData[] pool = __instance.entityPool;
                    if (pool == null || objectId >= pool.Length)
                        return true;
                    modelIndex = pool[objectId].modelIndex;
                }
                else
                {
                    int i = -objectId;
                    PrebuildData[] pool = __instance.prebuildPool;
                    if (pool == null || i >= pool.Length)
                        return true;
                    modelIndex = pool[i].modelIndex;
                }

                if (HasDesc(modelIndex))
                    return true;

                // 这一格是 null：先试着补一次表（可能刚好是本站）
                StaticTables.Ensure();
                if (HasDesc(modelIndex))
                    return true;

                if (modelIndex >= 0 && _warned.Add(modelIndex))
                    Plugin.Log.LogWarning("HasEnemyBuildingNear: 模型 " + modelIndex +
                                          " 没有 prefabDesc（运行时注册的模型常见），本次跳过判定，避免 NRE");
                __result = false;
                return false;
            }
            catch
            {
                return true;            // 护栏自己出错就交给原版
            }
        }

        private static bool HasDesc(int modelIndex)
        {
            PrefabDesc[] table = PlanetFactory.PrefabDescByModelIndex;
            return table != null && modelIndex >= 0 && modelIndex < table.Length &&
                   table[modelIndex] != null;
        }
    }

    /// <summary>
    /// 【0.9.73】<c>SpaceSector.Init</c> 里刚把 SkillSystem 那几张尺寸表抄完
    /// （<c>RoughRadius/RoughWidth/BarWidth…ByModelIndex</c>），这里补上本站那一格。
    /// 这几张表在 <c>GameMain.Awake</c> 之后才建，补得太早会拿不到数组。
    /// </summary>
    [HarmonyPatch(typeof(SpaceSector), "Init")]
    internal static class Patch_SpaceSectorInitTables
    {
        private static void Postfix()
        {
            try { StaticTables.Ensure(); }
            catch (Exception e) { Plugin.Log.LogWarning("补 SkillSystem 尺寸表失败: " + e.Message); }
        }
    }

    /// <summary>
    /// ModelProtoSet.modelArray 是按模型 id 直接索引的数组，长度只有 dataArray.Length + 64。
    /// 必须保证我们的 id 落在数组内并指向正确的 ModelProto，否则 ItemProto.Preload 读到 null，
    /// 建筑会变成 PrefabDesc.none（不可见）。
    /// </summary>
    [HarmonyPatch(typeof(ModelProtoSet), "OnAfterDeserialize")]
    internal static class Patch_ModelArray
    {
        [HarmonyPriority(Priority.Low)]
        private static void Postfix()
        {
            Ensure();
        }

        public static void Ensure()
        {
            try
            {
                ModelProtoSet set = LDB.models;
                if (set?.dataArray == null)
                    return;

                ModelProto mine = null;
                var data = set.dataArray;
                for (int i = 0; i < data.Length; i++)
                {
                    if (data[i] != null && data[i].ID == C.ModelId)
                    {
                        mine = data[i];
                        break;
                    }
                }
                if (mine == null)
                    return;

                var arr = set.modelArray;
                if (arr == null || arr.Length <= C.ModelId)
                {
                    int n = Math.Max(C.ModelId + 1, (arr?.Length ?? 0) + 64);
                    var grown = new ModelProto[n];
                    if (arr != null)
                        Array.Copy(arr, grown, arr.Length);
                    set.modelArray = grown;
                    arr = grown;
                }
                if (arr[C.ModelId] == null)
                    arr[C.ModelId] = mine;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("修正 modelArray 失败: " + e.Message);
            }
        }
    }

    /// <summary>ItemProto.Preload 会读 modelArray[ModelIndex]，在它之前确保数组就绪。</summary>
    [HarmonyPatch(typeof(ItemProto), "Preload")]
    internal static class Patch_ItemPreload
    {
        private static void Prefix(ItemProto __instance)
        {
            if (__instance == null || __instance.ID != C.ItemId)
                return;
            Patch_ModelArray.Ensure();
            ModelProto model = LDB.models.Select(C.ModelId);
            if (model != null && model.prefabDesc == null)
            {
                model.prefabDesc = StationPrefab.GetDesc();
                if (model.prefabDesc?.mesh != null)
                    model.meshBounds = model.prefabDesc.mesh.bounds;
            }
        }
    }

    /// <summary>
    /// 50 个泊位的停靠点：原版把 stationMaxShipCount 艘船均匀摆在半径 11.5 m 的单层圆盘上，
    /// 50 艘时相邻只隔 7.2°（弧长 1.44 m），船会叠在一起。
    ///
    /// 这里按 C.RingR / C.RingBerths 重铺泊位（当前是单圈 R=25 的 50 泊位），高度取
    /// C.ShipYOn，所以船正好停在模型环顶的发射座上。数组写成多维是留给以后加环的余地。
    /// —— 只处理「泊位数 = 50」的站，不动原版站与别的 mod 的站。
    /// </summary>
    [HarmonyPatch(typeof(StationComponent), nameof(StationComponent.Init))]
    internal static class Patch_StationInit
    {
        private static void Postfix(StationComponent __instance, PrefabDesc _desc)
        {
            try
            {
                if (_desc == null || !_desc.isStellarStation || _desc.stationMaxShipCount != C.MaxShips)
                    return;

                int n = Mathf.Min(C.MaxShips, __instance.shipDiskPos.Length);
                int idx = 0;
                for (int ring = 0; ring < C.RingR.Length && idx < n; ring++)
                {
                    int berths = Mathf.Min(C.RingBerths[ring], n - idx);
                    float ry = C.ShipYOn(ring) - C.ShipDockY;   // 相对 stationShipPos 的高度
                    float rr = C.RingR[ring];
                    for (int j = 0; j < berths; j++, idx++)
                    {
                        float angDeg = 360f / C.RingBerths[ring] * j +
                                       (ring % 2 == 0 ? 0f : 180f / C.RingBerths[ring]);
                        float a = angDeg * Mathf.Deg2Rad;
                        var local = new Vector3(Mathf.Cos(a) * rr, ry, Mathf.Sin(a) * rr);
                        __instance.shipDiskPos[idx] = __instance.shipDockPos + __instance.shipDockRot * local;
                        __instance.shipDiskRot[idx] = __instance.shipDockRot *
                                                      Quaternion.Euler(0f, angDeg, 0f);
                    }
                }

                if (__instance.id == 1 || __instance.id % 20 == 0)
                    Plugin.Log.LogInfo("物流站泊位已铺开: id=" + __instance.id +
                                       " 泊位=" + idx + " 环=" + C.RingR.Length);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("重排泊位失败: " + e);
            }
        }
    }

    /// <summary>
    /// 建造栏（UIBuildMenu）诊断 + 自愈。
    ///
    /// 原版 StaticLoad(): buildIndex > 0 时 页 = buildIndex / 100、格 = buildIndex % 100
    /// （页 ≤ 15、格 ≤ 12）填进 private static protos[16,13]；staticLoaded 之后永久跳过。
    /// 一旦它在我们 proto 入表之前跑过一次，我们就永远不在表里。
    ///
    /// 所以这里记下 staticLoaded 的位置，并在每次打开建造栏时重跑一次 StaticLoad，
    /// 顺手确认我们确实占到了某一格。
    /// </summary>
    [HarmonyPatch(typeof(UIBuildMenu), "StaticLoad")]
    internal static class Patch_BuildMenuDiag
    {
        internal static readonly System.Reflection.FieldInfo ProtosField =
            AccessTools.Field(typeof(UIBuildMenu), "protos");

        internal static readonly System.Reflection.FieldInfo StaticLoadedField =
            AccessTools.Field(typeof(UIBuildMenu), "staticLoaded");

        private static bool _quiet;

        private static void Postfix()
        {
            try
            {
                ItemProto item = Protos.FindItem();
                if (item == null)
                {
                    // 【0.9.60】这里不是错误：StaticLoad 跑在 LDBTool 追加 proto 之前，
                    // 表里当然还没有 8100。真正落位由 _OnOpen 里的同名逻辑补做，
                    // 所以只记一条普通日志，别再刷红字误导玩家。
                    Plugin.Log.LogInfo("建造栏: proto 尚未进表（LDBTool 未 Add），落位推迟到打开建造栏时");
                    return;
                }

                var protos = ProtosField != null ? ProtosField.GetValue(null) as ItemProto[,] : null;
                if (protos == null)
                {
                    Plugin.Log.LogWarning("建造栏: 读不到 UIBuildMenu.protos 字段");
                    return;
                }

                if (_quiet && Placed(protos) >= 0)
                    return;     // 后续每次开 UI 都重跑 StaticLoad，没变化就不吵了

                int pgN = protos.GetLength(0), slN = protos.GetLength(1);
                int page = item.BuildIndex / 100, slot = item.BuildIndex % 100;

                bool unlocked = GameMain.history != null && GameMain.history.ItemUnlocked(C.ItemId);
                Plugin.Log.LogInfo("=== 建造栏诊断 ===");
                Plugin.Log.LogInfo("item: id=" + item.ID + " name=" + item.name +
                                   " buildIndex=" + item.BuildIndex +
                                   " gridIndex=" + item.GridIndex +
                                   " unlockKey=" + item.UnlockKey +
                                   " canBuild=" + item.CanBuild +
                                   " isEntity=" + item.IsEntity +
                                   " icon=" + (item.iconSprite != null) +
                                   " prefabDesc=" + (item.prefabDesc != null && item.prefabDesc.mesh != null ? "ok" : "MISSING"));
                Plugin.Log.LogInfo("history.ItemUnlocked(" + C.ItemId + ") = " + unlocked);

                if (Placed(protos) >= 0)
                {
                    Plugin.Log.LogInfo("建造栏: 已在表中（页" + page + " 格" + slot + "）");
                    _quiet = true;
                    return;
                }

                // 表里没有：先看目标格空不空，再在**同页** 1..11 顺延。
                // 【0.9.48】不再「全表找空格」：原版建造栏有些格子的按钮根本没绑 UI
                // （childButtons / childIcons 里是 null），UIBuildMenu._OnUpdate 处理到那一格
                // 会每帧抛 NullReferenceException。宁可这一版不放，也别把玩家的建造栏搞炸。
                bool placed = false;
                if (page >= 1 && page < pgN && slot >= 1 && slot <= 11 && protos[page, slot] == null)
                {
                    protos[page, slot] = item;
                    placed = true;
                }
                if (!placed && page >= 1 && page < pgN)
                {
                    for (int s = 1; s <= 11 && !placed; s++)
                        if (protos[page, s] == null)
                        {
                            protos[page, s] = item;
                            placed = true;
                            Plugin.Log.LogWarning("建造栏: [" + page + "," + slot + "] 被占，改放 [" + page + "," + s + "]");
                        }
                }
                if (!placed)
                    Plugin.Log.LogWarning("建造栏: 页" + page + " 没有空位，保留 BuildIndex=" +
                                          item.BuildIndex + "（不跨页硬塞，避免落到没绑按钮的格子）");
                Plugin.Log.LogInfo("建造栏注册: 目标[" + page + "," + slot + "] → " + (placed ? "OK" : "跳过"));

                for (int p = 1; p < pgN && p <= 10; p++)
                {
                    int used = 0;
                    var sb = new System.Text.StringBuilder(13);
                    for (int s = 1; s <= 12; s++)
                    {
                        ItemProto q = protos[p, s];
                        if (q == null) sb.Append('.');
                        else { used++; sb.Append(q.ID == C.ItemId ? '#' : 'o'); }
                    }
                    Plugin.Log.LogInfo("  页" + p + ": 占" + used + "  " + sb);
                }
                _quiet = placed;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("建造栏诊断异常: " + e.Message);
            }
        }

        /// <summary>返回我们所在的 [页,格]（找不到返回 -1）。</summary>
        internal static int Placed(ItemProto[,] protos)
        {
            for (int p = 0; p < protos.GetLength(0); p++)
                for (int s = 0; s < protos.GetLength(1); s++)
                {
                    ItemProto q = protos[p, s];
                    if (q != null && q.ID == C.ItemId)
                        return p * 100 + s;
                }
            return -1;
        }
    }

    /// <summary>
    /// 【0.9.48】建造栏某一格的按钮是否真的存在。
    ///
    /// <para>
    /// 原版 <c>UIBuildMenu</c> 的 <c>childButtons / childBgs / childIcons / childTips /
    /// childNumTexts</c> 是 prefab 上序列化的数组，<b>个别下标天然是 null</b>
    /// （原版从没在那些格放过东西，所以一直没人踩）。
    /// 而 <c>_OnUpdate</c> 遇到 <c>protos[页, 格] != null</c> 时会无条件访问它们 ——
    /// 谁把物品塞进这种格子，谁就让玩家每次打开那一页刷
    /// <c>NullReferenceException at UIBuildMenu._OnUpdate</c>。
    /// </para>
    /// </summary>
    internal static class BuildMenuSlots
    {
        private static readonly string[] FieldNames =
        {
            "childButtons", "childBgs", "childIcons", "childTips", "childNumTexts",
        };

        private static System.Reflection.FieldInfo[] _fields;

        private static System.Reflection.FieldInfo[] Fields
        {
            get
            {
                if (_fields != null)
                    return _fields;
                var list = new System.Collections.Generic.List<System.Reflection.FieldInfo>();
                for (int i = 0; i < FieldNames.Length; i++)
                {
                    System.Reflection.FieldInfo f = AccessTools.Field(typeof(UIBuildMenu), FieldNames[i]);
                    if (f != null)
                        list.Add(f);
                }
                _fields = list.ToArray();
                return _fields;
            }
        }

        /// <summary>该格在 UI 上是否可用：所有数组都有这一项、且都不是 null。</summary>
        internal static bool Ok(UIBuildMenu menu, int slot)
        {
            if (menu == null || slot < 0)
                return false;

            System.Reflection.FieldInfo[] fs = Fields;
            if (fs.Length == 0)
                return true;                    // 读不到字段就不拦（宁可不校正，也别乱挪）

            for (int i = 0; i < fs.Length; i++)
            {
                Array arr = fs[i].GetValue(menu) as Array;
                if (arr == null || slot >= arr.Length)
                    return false;
                if (arr.GetValue(slot) == null)
                    return false;
            }
            return true;
        }
    }

    /// <summary>
    /// 建造栏每次打开都把 staticLoaded 复位、重跑 StaticLoad。
    /// 这样不管开局那次 StaticLoad 跑得多早，只要 LDB 已经就绪，我们就能进表。
    ///
    /// <para>
    /// 【0.9.48】顺带做一次「落位安全校正」：英文客户端里锚点名匹配不上，
    /// 落位可能漂到原版没绑按钮的格子，导致 <c>_OnUpdate</c> 每帧空引用。
    /// 这里在 UI 已经建好的时刻检查我们的格子，不安全就搬到最近的空格。
    /// </para>
    /// </summary>
    [HarmonyPatch(typeof(UIBuildMenu), "_OnOpen")]
    internal static class Patch_BuildMenuOpen
    {
        private static void Prefix(UIBuildMenu __instance)
        {
            try
            {
                if (Patch_BuildMenuDiag.StaticLoadedField != null)
                    Patch_BuildMenuDiag.StaticLoadedField.SetValue(null, false);
                UIBuildMenu.StaticLoad();

                // 必须放在 StaticLoad 之后：这时 protos 里才有我们的位置可检查。
                RelocateIfUnsafe(__instance);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("重跑 StaticLoad 失败: " + e.Message);
            }
        }

        /// <summary>我们的建筑若落在「按钮不存在」的格子上，换到最近的安全空格。</summary>
        private static bool _okLogged;

        private static void RelocateIfUnsafe(UIBuildMenu menu)
        {
            if (menu == null || Patch_BuildMenuDiag.ProtosField == null)
                return;

            ItemProto[,] protos = Patch_BuildMenuDiag.ProtosField.GetValue(null) as ItemProto[,];
            if (protos == null)
                return;

            int at = Patch_BuildMenuDiag.Placed(protos);
            if (at < 0)
                return;                          // 还没进表，交给 StaticLoad

            int page = at / 100, slot = at % 100;
            if (BuildMenuSlots.Ok(menu, slot))
            {
                if (!_okLogged)
                {
                    _okLogged = true;
                    Plugin.Log.LogInfo("建造栏: 页" + page + " 格" + slot + " 的按钮齐全（不会空引用）");
                }
                return;
            }

            ItemProto item = Protos.FindItem();
            int alt = FindSafeSlot(menu, protos, page);
            if (alt < 0)
            {
                Plugin.Log.LogWarning("建造栏: 页" + page + " 格" + slot +
                                      " 的原版按钮缺失（打开这页会刷空引用），但找不到其它安全格；" +
                                      "请把 BuildIndex 改到别的页");
                return;
            }

            protos[page, slot] = null;
            protos[alt / 100, alt % 100] = item;
            if (item != null)
                item.BuildIndex = alt;
            Plugin.Log.LogWarning("建造栏: 页" + page + " 格" + slot +
                                  " 的按钮在原版 prefab 里是空的（会导致打开该页刷空引用）→ 已改放 页" +
                                  (alt / 100) + " 格" + (alt % 100));
        }

        private static int FindSafeSlot(UIBuildMenu menu, ItemProto[,] protos, int page)
        {
            int pgN = protos.GetLength(0), slN = protos.GetLength(1);

            for (int s = 1; s <= 11 && s < slN; s++)
                if (protos[page, s] == null && Safe(menu, protos, page, s))
                    return page * 100 + s;

            for (int p = 1; p <= 9 && p < pgN; p++)
            {
                if (p == page)
                    continue;
                for (int s = 1; s <= 11 && s < slN; s++)
                    if (protos[p, s] == null && Safe(menu, protos, p, s))
                        return p * 100 + s;
            }
            return -1;
        }

        /// <summary>
        /// 这一格能不能放我们：按钮齐全 + 不是星环（OrbitalRing）的预定席。
        ///
        /// 后半条是 0.9.77 加的：星环的建造栏格写死在它的数据里，不参与我们的扫描。
        /// 自动校正如果把我们挪到它的格子上，就会反过来把它的建筑顶掉
        /// （<c>UIBuildMenu.StaticLoad</c> 同格后注册者胜，先注册的那栋在菜单里点不到）。
        /// </summary>
        private static bool Safe(UIBuildMenu menu, ItemProto[,] protos, int page, int slot)
        {
            if (!BuildMenuSlots.Ok(menu, slot))
                return false;
            if (OrbitalRingCompat.BuildSlotReserved(page * 100 + slot))
                return false;
            return true;
        }
    }

    /// <summary>
    /// 【0.9.48】建造栏 <c>_OnUpdate</c> 的兜底网。
    ///
    /// <para>
    /// 只要 <c>protos</c> 里某个物品落在「按钮没绑」的格子上，原版就会每帧抛空引用，
    /// 刷满日志、把后面的 UI 更新全打断。真实用户（英文客户端 / 干净安装）已经踩到。
    /// 这里捕获并<b>吞掉</b>异常（只打一次带诊断的日志），让游戏至少能玩；
    /// 根治靠 <see cref="Patch_BuildMenuOpen.RelocateIfUnsafe"/> 把格子挪走。
    /// </para>
    /// </summary>
    [HarmonyPatch(typeof(UIBuildMenu), "_OnUpdate")]
    internal static class Patch_BuildMenuGuard
    {
        private static int _reported;

        private static Exception Finalizer(UIBuildMenu __instance, Exception __exception)
        {
            if (__exception == null)
                return null;

            // 只吞「建造栏格子没绑按钮」这一类空引用；别的异常原样抛回去，
            // 免得把游戏自己的真 bug 藏起来。
            if (!(__exception is NullReferenceException) && !(__exception is IndexOutOfRangeException))
                return __exception;

            if (_reported++ < 3)
            {
                try { Report(__instance, __exception); }
                catch { }
            }
            return null;                        // 吞掉，别让它每帧刷屏
        }

        internal static int Category(UIBuildMenu menu)
        {
            try
            {
                System.Reflection.FieldInfo f = AccessTools.Field(typeof(UIBuildMenu), "currentCategory");
                return f != null ? (int)f.GetValue(menu) : -1;
            }
            catch { return -1; }
        }

        private static void Report(UIBuildMenu menu, Exception e)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("建造栏 UI 空引用（已吞掉，不再刷屏）: ").Append(e.GetType().Name)
              .Append(": ").Append(e.Message);
            try { sb.Append("  当前分类 = ").Append(Patch_BuildMenuGuard.Category(menu)); }
            catch { }

            try
            {
                ItemProto[,] protos = Patch_BuildMenuDiag.ProtosField != null
                    ? Patch_BuildMenuDiag.ProtosField.GetValue(null) as ItemProto[,]
                    : null;
                if (protos != null)
                {
                    sb.Append("\n  我们的位置: ").Append(Patch_BuildMenuDiag.Placed(protos));
                    for (int p = 1; p <= 9; p++)
                    {
                        var line = new System.Text.StringBuilder();
                        bool any = false;
                        for (int s = 0; s <= 12; s++)
                        {
                            ItemProto q = protos[p, s];
                            if (q == null) { line.Append('.'); continue; }
                            any = true;
                            line.Append(q.ID == C.ItemId ? '#' : 'o');
                        }
                        if (any)
                            sb.Append("\n  页").Append(p).Append(": ").Append(line);
                    }
                }

                for (int i = 0; i < 5; i++)
                {
                    string n = i == 0 ? "childButtons" : i == 1 ? "childBgs" : i == 2 ? "childIcons"
                             : i == 3 ? "childTips" : "childNumTexts";
                    System.Reflection.FieldInfo f = AccessTools.Field(typeof(UIBuildMenu), n);
                    Array arr = f != null ? f.GetValue(menu) as Array : null;
                    if (arr == null) { sb.Append("\n  ").Append(n).Append(" = null"); continue; }

                    var bad = new System.Text.StringBuilder();
                    for (int k = 0; k < arr.Length; k++)
                        if (arr.GetValue(k) == null)
                            bad.Append(k).Append(',');
                    sb.Append("\n  ").Append(n).Append(" len=").Append(arr.Length)
                      .Append(" 空下标: ").Append(bad.Length > 0 ? bad.ToString() : "无");
                }
            }
            catch { }

            Plugin.Log.LogWarning(sb.ToString());
        }
    }

    /// <summary>
    /// 制造窗口「建筑」页是按 recipe.GridIndex 铺格的，且只画
    /// history.RecipeUnlocked(recipe.ID) 为真的配方。我们的配方没有科技前置，
    /// 必须手动塞进 recipeUnlocked，否则那格里永远是空的。
    /// </summary>
    [HarmonyPatch(typeof(UIReplicatorWindow), "RefreshRecipeIcons")]
    internal static class Patch_RecipeUnlock
    {
        private static void Prefix()
        {
            Protos.UnlockRecipe();
        }
    }

    [HarmonyPatch(typeof(UIItemPicker), "RefreshIcons")]
    internal static class Patch_ItemPickerUnlock
    {
        private static void Prefix()
        {
            Protos.UnlockRecipe();
        }
    }

    /// <summary>
    /// 【崩溃修复】UIEntityBriefInfo（鼠标悬停在建筑上时的左下角简报）在 _OnCreate 里按
    /// 预制体序列化长度建 icons 数组（原版 12 个）。而 _OnUpdate 里对物流站会算：
    ///     num8  = isStellar ? 3 : 4;
    ///     index1 = ((storage.Length - 1) / num8 + 1) * num8;      // 20 槽、num8=3 → 21
    ///     for (int length = storage.Length; length &lt; index1; ++length)
    ///         this.icons[length].visible = false;                 // → icons[20] 越界
    /// 我们的站有 20 个卡槽，于是每次悬停都抛 IndexOutOfRangeException，
    /// 异常持续刷屏并让简报 UI 卡死。这里把 icons 数组扩到 MaxItemKinds + 8。
    /// </summary>
    [HarmonyPatch(typeof(UIEntityBriefInfo), "_OnCreate")]
    internal static class Patch_EntityBriefIcons
    {
        private const int Extra = 8;      // 预留给装备（翘曲器等）图标

        private static void Postfix(UIEntityBriefInfo __instance)
        {
            try
            {
                var old = __instance.icons;
                if (old == null || old.Length == 0)
                    return;
                int need = C.MaxItemKinds + Extra;
                if (old.Length >= need)
                    return;

                var nw = new UIIconCountInc[need];
                Array.Copy(old, nw, old.Length);
                UIIconCountInc proto = old[0];
                Transform parent = proto.transform.parent;
                for (int i = old.Length; i < need; i++)
                {
                    UIIconCountInc com = UnityEngine.Object.Instantiate(proto, parent);
                    com.SetTransformIdentity();
                    com.visible = false;
                    nw[i] = com;
                }
                __instance.icons = nw;
                Plugin.Log.LogInfo("物品简报图标位: " + old.Length + " → " + need +
                                   "（卡槽 " + C.MaxItemKinds + " + 装备 " + Extra + "）");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("扩充物品简报图标位失败: " + e.Message);
            }
        }
    }

    /// <summary>
    /// 原版窗口高度口径是 `常数 + 76 × station.storage.Length + 36`。我们把
    /// stationMaxItemKinds 提到 20 之后，原版窗口会被算成 1900+ px 高、下半截配置面板
    /// 直接顶出屏幕。
    ///
    /// 0.9.4 起窗口里真正铺了 <see cref="C.ManualSlots"/> 个卡槽（见 <see cref="Patch_StationSlots"/>），
    /// 行距压到 <see cref="C.SlotPitch"/>，所以这里把「按 20 行 76 px 算出来的高度」
    /// 换成「按 10 行 54 px 算出来的高度」：
    ///
    /// <code>
    /// delta = 76 × n − ManualSlots × SlotPitch
    /// </code>
    ///
    /// 幂等性：RefreshTrans 每帧都会先把 sizeDelta 重设成原版口径（用当前 storage.Length 算），
    /// 所以这里的减法每帧都作用在「原版刚算完的值」上，不会累积。
    /// 底部那块配置面板是锚在窗口底边的，窗口变矮它跟着上移，间距与 6 行时完全一致。
    ///
    /// 只对**本站**生效：别的物流塔（原版 5 格 / 其它 mod 的站）一个字节都不碰。
    /// </summary>
    [HarmonyPatch(typeof(UIStationWindow), "RefreshTrans")]
    internal static class Patch_StationWindowSize
    {
        /// <summary>原版 storageUIs 的数量。UIStationWindow._OnCreate 里硬编码 new UIStationStorage[6]。</summary>
        internal const int VanillaSlots = 6;
        private static int _loggedN = -1;
        /// <summary>本次开窗是否已经做过「整窗可见」的垂直校正（避免每帧把玩家拖的窗口拽回去）。</summary>
        private static bool _vFixed;

        internal static void ResetVertical()
        {
            _vFixed = false;
        }

        /// <summary>
        /// 高度夹正的主体。既被 `RefreshTrans` 的 Postfix 每帧调用，也被
        /// <see cref="StationPanel.Reflow"/> 在开窗那一帧调一次 ——
        /// 否则「OnStationIdChange 按 20 行算完高度」到「下一帧 RefreshTrans」之间，
        /// 会有一帧 1900 px 高的窗口闪过去。
        /// </summary>
        internal static void FixHeight(UIStationWindow sw, StationComponent station)
        {
            if (station == null || station.storage == null || sw == null)
                return;
            int n = station.storage.Length;
            if (n <= VanillaSlots)
                return;                      // 原版站：一个字节都不碰
            if (!StationPanel.IsOurs(sw.factory, station))
                return;

            RectTransform win = sw.windowTrans;
            if (win == null)
                return;

            float delta = 76f * n - C.ManualSlots * C.SlotPitch;

            // 【0.9.6】改成「按原版公式算出目标高度」而不是「在当前值上减 delta」。
            // 原因：Reflow 是在 OnStationIdChange 里调的，而 OnStationIdChange **不会**
            // 重算高度（高度只在 _OnUpdate → RefreshTrans 里算）。所以「当前 sizeDelta」
            // 可能是上一帧刚被我们减过的 936，再减 980 就成负数 —— 窗口整体塌成一条线，
            // 玩家看到的就是「面板没弹出来」。
            float target = VanillaHeight(sw, station) - delta;
            if (target < 240f)
                target = win.sizeDelta.y - delta;      // 公式对不上（改版）时退回相对算法
            win.sizeDelta = new Vector2(win.sizeDelta.x, target);

            float canvasH = 1080f;
            RectTransform host = win.parent as RectTransform;
            if (host != null && host.rect.height > 1f)
                canvasH = host.rect.height;

            float h = win.sizeDelta.y;
            if (h > canvasH - 20f)
            {
                h = canvasH - 20f;
                win.sizeDelta = new Vector2(win.sizeDelta.x, h);
            }

            // 原版窗口锚点是 (0.5,0.5)、pivot 是 (0.5,1)：anchoredPosition.y 是「顶边相对中心」。
            // 10 行卡槽把窗口撑高之后，底边可能落到屏幕外（窗口顶边默认离屏幕顶只有 ~90 px），
            // 所以开窗时向上抬一次，保证底边 ≥ 20 px 内边距。只校正一次，
            // 之后玩家自己拖到哪就是哪。
            if (!_vFixed)
            {
                _vFixed = true;
                float top = win.anchoredPosition.y;
                float bottom = top + canvasH * 0.5f - h;          // 顶边 − 高 = 底边（相对中心）
                float minBottom = -canvasH * 0.5f + 20f;
                if (bottom < minBottom)
                {
                    float raise = minBottom - bottom;
                    float maxTop = canvasH * 0.5f - 16f;
                    float ny = Mathf.Min(top + raise, maxTop);
                    if (ny > top)
                        win.anchoredPosition = new Vector2(win.anchoredPosition.x, ny);
                }
            }

            if (_loggedN != n)
            {
                _loggedN = n;
                Plugin.Log.LogInfo("站体窗口: storage=" + n + " 格 → 铺 " + C.ManualSlots +
                                   " 行 × " + C.SlotPitch.ToString("0") + "px（-" +
                                   delta.ToString("0") + "px）→ " +
                                   win.sizeDelta.x.ToString("0") + "×" +
                                   win.sizeDelta.y.ToString("0") + " pos=" +
                                   win.anchoredPosition.x.ToString("0") + "," +
                                   win.anchoredPosition.y.ToString("0") +
                                   "；第 " + (C.AutoSlotStart + 1) + " 格起为自动矿，只在右侧清单里显示");
            }
        }

        private static void Postfix(UIStationWindow __instance, StationComponent station)
        {
            try
            {
                FixHeight(__instance, station);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("夹正原版窗口高度失败: " + e.Message);
            }
        }

        private static System.Reflection.FieldInfo _tabField;

        /// <summary>原版 `UIStationWindow.tabIndex`（0 = 物流设置，1 = 优先级设置）。</summary>
        private static int TabIndex(UIStationWindow sw)
        {
            try
            {
                if (_tabField == null)
                    _tabField = AccessTools.Field(typeof(UIStationWindow), "tabIndex");
                return _tabField != null ? (int)_tabField.GetValue(sw) : 0;
            }
            catch
            {
                return 0;
            }
        }

        private static bool PilerTech()
        {
            try
            {
                if (GameMain.history == null || !GameMain.history.TechUnlocked(3803))
                    return false;
                TechProto tp = LDB.techs.Select(3803);
                return tp != null && tp.UnlockValues != null && tp.UnlockValues.Length > 0 &&
                       (int)tp.UnlockValues[0] >= 1;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 原版 `RefreshTrans` 算出来的窗口高度（逐分支照抄 0.10.35 的实现）。
        /// 复制一份是为了让 <see cref="FixHeight"/> 能给出**绝对值**，从而幂等 ——
        /// 不管被调用几次、上一帧的 sizeDelta 是多少，结果都一致。
        /// </summary>
        private static float VanillaHeight(UIStationWindow sw, StationComponent sc)
        {
            int n = sc.storage != null ? sc.storage.Length : 0;
            bool piler = PilerTech();
            if (sc.isCollector)
                return 100f + 76f * n + 36f;
            if (sc.isVeinCollector)
                return (piler ? 268f : 248f) + 76f * n + 36f;
            if (sc.isStellar)
            {
                if (TabIndex(sw) == 1)
                    return 360f + 76f * n + 36f + 94f;
                return (piler ? 360f : 340f) + 76f * n + 36f;
            }
            return (piler ? 300f : 280f) + 76f * n + 36f;
        }
    }

    /// <summary>
    /// 把原版 `UIStationWindow.storageUIs` 从 6 个补造到 <see cref="C.ManualSlots"/> 个。
    ///
    /// 原版 `_OnCreate` 里写死了 `new UIStationStorage[6]`，`OnStationIdChange` / `_OnOpen` /
    /// `_OnUpdate` / `_OnClose` / `_OnInit` / `_OnFree` 全部是遍历这个数组的，所以只要在
    /// `_OnCreate` 之后把数组换成长度 10 的版本，原版逻辑就会自动接管新增的 4 个卡槽 ——
    /// 换货、供需下拉、tooltip、取货全靠原版，我们一行交互代码都不用写。
    ///
    /// 补造的写法照抄原版：`Instantiate(storageUIPrefab, storageUIPrefab.transform.parent)`
    /// + 设 `stationWindow` + `_Create()`；`_Init(data)` 由随后的 `_OnInit` 循环补上。
    /// 位置与缩放由 <see cref="StationPanel"/> 每次开窗时统一重排（原版站会被摆回 76 px 原样）。
    /// </summary>
    [HarmonyPatch(typeof(UIStationWindow), "_OnCreate")]
    internal static class Patch_StationSlots
    {
        private static void Postfix(UIStationWindow __instance)
        {
            try
            {
                if (StationPanel.SlotsField == null || __instance.storageUIPrefab == null)
                    return;

                var old = StationPanel.SlotsField.GetValue(__instance) as UIStationStorage[];
                if (old == null || old.Length >= C.ManualSlots)
                    return;

                Transform parent = __instance.storageUIPrefab.transform.parent;
                if (parent == null)
                    return;

                var arr = new UIStationStorage[C.ManualSlots];
                Array.Copy(old, arr, old.Length);
                bool bad = false;
                for (int i = old.Length; i < arr.Length; i++)
                {
                    UIStationStorage u = UnityEngine.Object.Instantiate(__instance.storageUIPrefab, parent);
                    if (u == null)
                    {
                        bad = true;                     // 补造失败：整批放弃，绝不留下 null
                        break;
                    }
                    var rt = u.transform as RectTransform;
                    if (rt != null)
                        rt.anchoredPosition = new Vector2(40f, -90f - 76f * i);
                    u.name = "storage-ui-" + i;
                    u.stationWindow = __instance;
                    u._Create();
                    arr[i] = u;
                }
                if (bad)
                {
                    // 【0.9.79】原样保留旧数组。留 null 的话 Nebula 的 _OnOpen_Postfix
                    // 会 foreach 全部行去 _Close()，直接空引用崩在多人联机里。
                    Plugin.Log.LogWarning("站体窗口卡槽: 克隆失败，保持原版 " + old.Length + " 格");
                    return;
                }
                StationPanel.SlotsField.SetValue(__instance, arr);
                Plugin.Log.LogInfo("站体窗口卡槽: " + old.Length + " → " + arr.Length +
                                   " 个（补造 " + (arr.Length - old.Length) +
                                   " 个克隆件，交互仍走原版 UIStationStorage）");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("补造卡槽失败（保持原版 6 格）: " + e);
            }
        }
    }

    // 【0.9.44】老存档的卡槽扩容（原 Patch_StationStorageGrow）已搬到 StationSlots.cs。
    //
    // 原来的实现挂在 StationComponent.Import 后缀上，有两个致命缺陷：
    //   ① 只扩 storage，没扩 priorityLocks —— 原版 DetermineDispatch 拿格子下标索引
    //      priorityLocks，只要锁数组短于卡槽就必抛 IndexOutOfRangeException；
    //   ② StationComponent.Import 跑的时候 entityPool 还没导完，判不出「这个站是谁的」，
    //      于是存档里所有原版星际物流运输站也被一起扩成了 20 格
    //      （界面只有 10 个 storageUI → 显示 10 个卡槽，窗口却按 20 行撑高）。
    //
    // 现在改为在 PlanetFactory.Import 后缀做整星巡检（Patch_FactoryImportRepair）：
    // 能判归属 —— 本站补到 20 格（storage + priorityLocks 一起），别的站按锁的长度还原。

    /// <summary>
    /// StationComponent.UpdateNeeds：把「本站要什么」写进 <c>needs[]</c>（传送带进货用）。
    ///
    /// 原版只认 storage[0..4]；本站卡槽扩到 20 个之后，这里仍然**保持下标对齐**
    /// （needs[i] ↔ storage[i]），只写前 5 格 —— 原因见方法里的注释：needIdx 会被
    /// InputItem 直接当 storage 下标用，错位就会吞货。
    ///
    /// 第 6 格以后（含 0.9.30 的核电燃料格）由无人机 / 运输船的供需配对负责，
    /// 配对逻辑是遍历整个 storage 的，不受 needs 长度限制
    /// （`HasLocalDemand` / `HasRemoteSupply` 等已由本文件补上 6~9 格的扫描）。
    ///
    /// 右列 <c>[AutoSlotStart, MaxItemKinds)</c> 是自动矿（固定供应、由钻孔填），
    /// 刻意排除在 needs 之外 —— 否则运输机会把传送带上的同类矿石再倒回来，
    /// 白白占掉运力，也看不出「自动矿在产」这个效果。
    /// </summary>
    [HarmonyPatch(typeof(StationComponent), nameof(StationComponent.UpdateNeeds))]
    internal static class Patch_UpdateNeeds
    {
        private static bool Prefix(StationComponent __instance)
        {
            try
            {
                var st = __instance.storage;
                if (st == null || st.Length <= 6)
                    return true;      // 原版站（≤5 卡槽）走原逻辑

                lock (st)
                {
                    // 【0.9.30 修正】needs[] 的下标**就是** storage 的下标：
                    // 传送带进货走 `cargoPath.TryPickItemAtRear(needs, out needIdx, …)`
                    // → `InputItem(itemId, needIdx, …)`，而 InputItem 只在
                    // `storage[needIdx].itemId == itemId` 时才加货。
                    // 0.9.4~0.9.29 这里是把「前 5 个欠料槽」按顺序塞进 needs[0..4]，
                    // 一旦欠料的是第 6~10 格，needIdx 就指向错的格子 —— 货被从传送带上
                    // 取下来却存不进去，等于**凭空吞货**。所以这里恢复「下标对齐」：
                    // 只写 storage[0..4] 对应的需求，第 6 格以后交给无人机/运输船
                    // （它们的配对是遍历整个 storage，不受 needs 限制，见 HasLocalDemand 等）。
                    int manual = Mathf.Min(5, Mathf.Min(C.AutoSlotStart, st.Length));
                    for (int i = 0; i < manual; i++)
                        __instance.needs[i] = st[i].itemId > 0 && st[i].count < st[i].max
                            ? st[i].itemId : 0;
                    for (int i = manual; i < 5; i++)
                        __instance.needs[i] = 0;
                    __instance.needs[5] = !__instance.isStellar ||
                                          __instance.warperCount >= __instance.warperMaxCount
                        ? 0 : 1210;
                }
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("UpdateNeeds 改写失败，回退原逻辑: " + e.Message);
                return true;
            }
        }
    }

    /// <summary>
    /// 【0.9.30】把「只有前 6 格参与物流」这条原版硬编码扩到全部手动格。
    ///
    /// 原版 `StationComponent.HasLocalDemand` / `HasLocalSupply` / `HasRemoteDemand` /
    /// `HasRemoteSupply` 都是把 `storage[0]`..`storage[5]` 一段段写死的（反编译里能看到
    /// 六段 if）。卡槽扩到 10 个以后，第 7~10 格即使设了「供应 / 需求」也**永远配不上**：
    /// 核电站的氘棒需求放在第 10 格，无人机/运输船会当它不存在。
    ///
    /// 这里只做「兜底」：原版那 6 格查不到（返回 -1）时，再往后扫到
    /// <see cref="C.ManualSlots"/>，语义与返回值完全一致（返回格号，调用方照原逻辑取货/放货）。
    /// </summary>
    internal static class StationSlotScan
    {
        /// <summary>
        /// 兜底扫描的上限。<b>整条 storage</b>（不是 <c>C.ManualSlots</c>）。
        ///
        /// <para>
        /// 【0.9.85】原来只扫到第 10 格（<c>C.ManualSlots</c>），因为写这段的时候
        /// 自动矿格（下标 10 起）还没做。现在自动矿格就是「固定供应、由钻孔填」的那批，
        /// 它们才是岩浆 / 深层熔岩 / 银矿这类资源真正的出货口 ——
        /// 只扫到第 10 格会让 <c>HasRemoteSupply(itemId)</c> 对第 11 格起的卡槽返回 −1，
        /// 而原版 <c>StationComponent</c> 的派单逻辑拿它做「货源还在不在」的校验
        /// （<c>workShipDatas[...].direction &gt; 0</c> 那段）：一旦返回 −1，
        /// 已经在飞的货船会被判成「来源没货」直接取消订单 —— 表现就是「设了星际供应也不送货」。
        /// </para>
        /// <para>
        /// 与 <c>DetermineDispatch</c> / <c>RematchRemotePairs</c> 的口径一致：
        /// 那两个原版方法本来就是遍历整条 storage 的，只有这四个 <c>Has*</c> 是六段写死。
        /// </para>
        /// </summary>
        private static int Limit(StationStore[] st)
        {
            return st != null ? st.Length : 0;
        }

        internal static int Demand(StationComponent sc, int from, int itemId, int need, bool remote)
        {
            StationStore[] st = sc != null ? sc.storage : null;
            if (st == null)
                return -1;
            int to = Limit(st);
            for (int i = from; i < to; i++)
            {
                if (st[i].itemId != itemId)
                    continue;
                if ((remote ? st[i].remoteLogic : st[i].localLogic) != ELogisticStorage.Demand)
                    continue;
                if (st[i].max - st[i].count >= need)
                    return i;
            }
            return -1;
        }

        internal static int Supply(StationComponent sc, int from, int itemId, int least, bool remote)
        {
            StationStore[] st = sc != null ? sc.storage : null;
            if (st == null)
                return -1;
            int to = Limit(st);
            for (int i = from; i < to; i++)
            {
                if (st[i].itemId != itemId)
                    continue;
                if ((remote ? st[i].remoteLogic : st[i].localLogic) != ELogisticStorage.Supply)
                    continue;
                if (st[i].count >= least)
                    return i;
            }
            return -1;
        }
    }

    /// <summary>
    /// 【0.9.30】<c>StationComponent.AddItem(itemId, count, inc)</c> 同样只认 storage[0..5]
    /// （反编译里是六段 if）。
    ///
    /// 这一条比供需查询更致命：无人机 / 星际货船到站卸货时走的就是它
    /// （`PlanetTransport` 里 `stationComponent.AddItem(...)`），第 7~10 格即使
    /// 设了需求、船也飞到了，货还是会**凭空消失**。
    /// 核电燃料格正好在第 10 格，所以这里必须把 6~9 格补上 —— 语义与原版一致：
    /// 找到同 itemId 的格子就累加，不看 max（原版也不看）。
    /// </summary>
    [HarmonyPatch(typeof(StationComponent), "AddItem",
                  new[] { typeof(int), typeof(int), typeof(int) })]
    internal static class Patch_StationAddItem
    {
        private static void Postfix(StationComponent __instance, int itemId, int count, int inc, ref int __result)
        {
            if (__result > 0 || itemId <= 0 || count <= 0)
                return;
            StationStore[] st = __instance.storage;
            if (st == null)
                return;
            int to = Mathf.Min(C.ManualSlots, st.Length);
            lock (st)
            {
                for (int i = 6; i < to; i++)
                {
                    if (st[i].itemId != itemId)
                        continue;
                    st[i].count += count;
                    st[i].inc += inc;
                    __result = count;
                    return;
                }
            }
        }
    }

    [HarmonyPatch(typeof(StationComponent), "HasLocalDemand")]
    internal static class Patch_HasLocalDemand
    {
        private static void Postfix(StationComponent __instance, int itemId, int countAtLeast, ref int __result)
        {
            if (__result >= 0)
                return;
            __result = StationSlotScan.Demand(__instance, 6, itemId, countAtLeast, false);
        }
    }

    [HarmonyPatch(typeof(StationComponent), "HasLocalSupply")]
    internal static class Patch_HasLocalSupply
    {
        private static void Postfix(StationComponent __instance, int itemId, int countAtLeast, ref int __result)
        {
            if (__result >= 0)
                return;
            __result = StationSlotScan.Supply(__instance, 6, itemId, countAtLeast, false);
        }
    }

    [HarmonyPatch(typeof(StationComponent), "HasRemoteDemand")]
    internal static class Patch_HasRemoteDemand
    {
        private static void Postfix(StationComponent __instance, int itemId, int countAtLeast, ref int __result)
        {
            if (__result >= 0)
                return;
            __result = StationSlotScan.Demand(__instance, 6, itemId, countAtLeast, true);
        }
    }

    [HarmonyPatch(typeof(StationComponent), "HasRemoteSupply")]
    internal static class Patch_HasRemoteSupply
    {
        private static void Postfix(StationComponent __instance, int itemId, int countAtLeast, ref int __result)
        {
            if (__result >= 0)
                return;
            __result = StationSlotScan.Supply(__instance, 6, itemId, countAtLeast, true);
        }
    }

    /// <summary>
    /// 【0.9.7】`LDB.items.Select(8100)` 的兜底。
    ///
    /// `ProtoSet&lt;T&gt;.Select` 只查 `dataIndices` 字典，而这个字典是 `OnAfterDeserialize`
    /// 里按 `dataArray` 建的 —— LDBTool 之后追加的 proto 要靠 <see cref="Protos.RepairIndices{T}"/>
    /// 补进去。一旦某条路径（重载 LDB、别的 mod 重建索引）把我们的条目弄丢，
    /// `Select` 就返回 null，而原版 `UIStationWindow.OnStationIdChange` 里正好有：
    /// <code>
    /// ItemProto itemProto = LDB.items.Select((int)factory.entityPool[station.entityId].protoId);
    /// if (itemProto == null) { this._Close(); return; }      // ← 窗口「一开就关」
    /// </code>
    /// 于是整扇站体窗口直接 `_Close()`，玩家看到的就是「点了没反应」。
    /// 这里只对**我们自己的 id** 兜底，其余 id 原样返回。
    /// </summary>
    [HarmonyPatch(typeof(ProtoSet<ItemProto>), "Select")]
    internal static class Patch_ItemSelectFallback
    {
        private static void Postfix(int id, ref ItemProto __result)
        {
            if (__result != null || id != C.ItemId)
                return;
            try
            {
                ItemProto item = Protos.FindItem();
                if (item != null)
                {
                    __result = item;
                    if (!_logged)
                    {
                        _logged = true;
                        Plugin.Log.LogWarning("LDB.items.Select(" + id + ") 查不到（dataIndices 丢条目），" +
                                              "已用 FindItem 兜底；原版站体窗口会因此直接关窗");
                    }
                }
            }
            catch
            {
                // 兜底失败就走原版结果（null）
            }
        }

        private static bool _logged;
    }

    /// <summary>
    /// 站体窗口切站时的「本站改造」：卡槽排布 / 窗口宽度 / 采矿列挂载。
    ///
    /// 0.9.0~0.9.3 这里挂的是「在标题栏加一颗『物资』按钮 + 首次开站自动弹出独立面板」，
    /// 结果就是两个面板同时出现。现在只保留原版窗口一个面板，这块改成幂等的排布调用 ——
    /// 原版每次开窗 / 换站都会调 `OnStationIdChange`，正好是重新排布的时机。
    /// </summary>
    [HarmonyPatch(typeof(UIStationWindow), "OnStationIdChange")]
    internal static class Patch_StationPanelHint
    {
        private static void Postfix(UIStationWindow __instance)
        {
            try
            {
                if (__instance == null || !__instance.active)
                    return;
                StationPanel.Reflow(__instance);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("站体窗口排布失败: " + e.Message);
            }
        }
    }

    /// <summary>原版窗口每帧刷新完后，顺手刷新窗口内的采矿列（内部 0.25 s 节流）。</summary>
    [HarmonyPatch(typeof(UIStationWindow), "_OnUpdate")]
    internal static class Patch_StationPanelTick
    {
        private static void Postfix(UIStationWindow __instance)
        {
            StationPanel.Tick(__instance);
        }
    }

    /// <summary>
    /// 「点开站体窗口」的体检日志（0.9.6）。
    ///
    /// 用户反馈「UI 面板没弹出来」时，必须能区分三种情况，否则只能瞎猜：
    ///   ① 点击根本没被识别 —— <c>PlayerAction_Inspect.InspectSomething</c> 的距离判定
    ///      （`selectDistance`）静默 return，这条日志**不会**出现；
    ///   ② 点击到了、`OpenStationWindow` 也调了，但 `inited == false`
    ///      （`_OnInit` 没成功）→ `_Open()` 直接 return，窗口永远不出现；
    ///   ③ 窗口正常打开 —— active=true，随后 `OnStationIdChange` → 站体面板日志。
    /// 看到 ① 就该查拾取距离，看到 ② 就该查 UIStationStorage 的补造。
    /// </summary>
    [HarmonyPatch(typeof(UIGame), "OpenStationWindow")]
    internal static class Patch_OpenStationDiag
    {
        private static void Postfix()
        {
            try
            {
                UIGame ui = UIRoot.instance != null ? UIRoot.instance.uiGame : null;
                UIStationWindow sw = ui != null ? ui.stationWindow : null;
                if (sw == null)
                {
                    Plugin.Log.LogWarning("开站窗口: stationWindow 为空（UIRoot 未就绪）");
                    return;
                }
                Plugin.Log.LogInfo("开站窗口: active=" + sw.active +
                                   " inited=" + sw.inited +
                                   " stationId=" + sw.stationId +
                                   " 卡槽=" + StationPanel.SlotCount(sw) +
                                   " 窗口=" + (sw.windowTrans != null
                                       ? sw.windowTrans.sizeDelta.x.ToString("0") + "×" +
                                         sw.windowTrans.sizeDelta.y.ToString("0")
                                       : "?"));
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("开站窗口日志失败: " + e.Message);
            }
        }
    }

    /// <summary>`_OnOpen` 结束后的状态快照（配合 <see cref="Patch_OpenStationDiag"/> 定位）。</summary>
    [HarmonyPatch(typeof(UIStationWindow), "_OnOpen")]
    internal static class Patch_StationOnOpenDiag
    {
        private static int _enterId;

        private static void Prefix(UIStationWindow __instance)
        {
            try
            {
                _enterId = __instance != null ? __instance.stationId : -1;
                // 顺便比对「原版 _OnOpen 用的 factory」和「UIGame 算 num17 用的 factory」是不是同一个。
                // 二者若不同（例如人在太空、localPlanet 与 mainPlayer.factory 不一致），
                // OnStationIdChange 就会在 stationPool 里查不到站，直接把窗口 _Close() 掉。
                PlanetFactory byPlanet = GameMain.localPlanet != null ? GameMain.localPlanet.factory : null;
                PlanetFactory byPlayer = GameMain.mainPlayer != null ? GameMain.mainPlayer.factory : null;
                Plugin.Log.LogInfo("站体窗口 _OnOpen 进入: stationId=" + _enterId +
                                   " active=" + (__instance != null && __instance.active) +
                                   " factory=" + (__instance != null && __instance.factory != null) +
                                   " localPlanet=" + (GameMain.localPlanet != null
                                       ? GameMain.localPlanet.id.ToString() : "null") +
                                   " planetFactory=" + (byPlanet != null ? byPlanet.planet.id.ToString() : "null") +
                                   " playerFactory=" + (byPlayer != null ? byPlayer.planet.id.ToString() : "null") +
                                   " 同一个=" + (byPlanet != null && ReferenceEquals(byPlanet, byPlayer)));
            }
            catch { }
        }

        private static void Postfix(UIStationWindow __instance)
        {
            try
            {
                Plugin.Log.LogInfo("站体窗口 _OnOpen 完成: 进入时 stationId=" + _enterId +
                                   " → 现在 active=" + __instance.active +
                                   " inited=" + __instance.inited +
                                   " stationId=" + __instance.stationId +
                                   " factory=" + (__instance.factory != null) +
                                   " 卡槽=" + StationPanel.SlotCount(__instance));
            }
            catch
            {
                // 日志失败不影响功能
            }
        }
    }

    /// <summary>
    /// 【0.9.7 诊断】站体窗口「一开就关」的定位器。
    ///
    /// 现象：日志里 4 次 `_OnOpen 完成: active=False stationId=0 factory=False`，
    /// 而 `UIGame.OpenStationWindow` 在整个游戏里只有 `UIGame._OnUpdate`
    /// （`inspectStationId == 0 &amp;&amp; num17 &gt; 0`，即真的点到站）一个调用点，
    /// 所以点击是有效的 —— 是 `OnStationIdChange` 里某个早退分支把窗口 `_Close()` 掉了。
    /// `_OnClose` 会把 stationId 清 0、factory 清空，事后从日志看不出是哪条分支，
    /// 所以这里把**退出之前的所有判据**打出来，并在 `_Close` 上挂调用栈。
    ///
    /// 三条早退分支（`UIStationWindow.OnStationIdChange`）：
    ///   ① `stationId == 0 || factory == null`
    ///   ② `transport.stationPool[stationId] == null || station.id != stationId`
    ///   ③ `LDB.items.Select(entityPool[station.entityId].protoId) == null`
    /// 日志里 `sc=…` / `protoId=…` / `itemOk=…` 一眼就能指到其中一条。
    /// </summary>
    [HarmonyPatch(typeof(UIStationWindow), "OnStationIdChange")]
    internal static class Patch_StationIdDiag
    {
        private static float _next;

        private static void Prefix(UIStationWindow __instance)
        {
            try
            {
                if (__instance == null)
                    return;
                float now = Time.realtimeSinceStartup;
                if (now < _next)
                    return;
                _next = now + 0.5f;

                PlanetTransport tr = __instance.transport;
                int id = __instance.stationId;
                int len = tr != null && tr.stationPool != null ? tr.stationPool.Length : -1;
                StationComponent sc = (id > 0 && id < len) ? tr.stationPool[id] : null;

                string detail = "";
                int protoId = -1, modelId = -1;
                bool itemOk = false;
                if (sc != null && __instance.factory != null && __instance.factory.entityPool != null)
                {
                    EntityData[] ep = __instance.factory.entityPool;
                    if (sc.entityId > 0 && sc.entityId < ep.Length)
                    {
                        protoId = ep[sc.entityId].protoId;
                        modelId = ep[sc.entityId].modelIndex;
                        itemOk = LDB.items.Select(protoId) != null;
                    }
                    else detail += " entityId越界(" + sc.entityId + "/" + ep.Length + ")";
                }

                Plugin.Log.LogInfo("[诊断] OnStationIdChange: active=" + __instance.active +
                                   " inited=" + __instance.inited +
                                   " stationId=" + id +
                                   " poolLen=" + len +
                                   " factory=" + (__instance.factory != null) +
                                   " transport=" + (tr != null) +
                                   " sc=" + (sc != null) +
                                   (sc != null
                                       ? " sc.id=" + sc.id +
                                         " entity=" + sc.entityId +
                                         " stellar=" + sc.isStellar +
                                         " pcId=" + sc.pcId +
                                         " storage=" + (sc.storage != null ? sc.storage.Length : -1)
                                       : "") +
                                   " protoId=" + protoId + " modelIndex=" + modelId +
                                   " itemOk=" + itemOk + detail +
                                   " 卡槽=" + StationPanel.SlotDescribe(__instance));
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[诊断] OnStationIdChange 前缀失败: " + e.Message);
            }
        }
    }

    /// <summary>
    /// 【0.9.42 修「存档显示无效 / 存档损坏」】**绝对不能在 <c>GameHistoryData.Init</c> 里补建
    /// <c>techStates</c>**（0.9.15 起就是这么干的，0.9.41 之前一直埋着这颗雷）。
    ///
    /// 原版 <c>GameData.Import</c> 的顺序是：
    /// <code>
    /// this.history = new GameHistoryData();
    /// this.history.Init(this);    // 只把 techStates 换成空字典
    /// this.history.Import(r);     // 逐条 techStates.Add(...)
    /// </code>
    /// 而 <c>GameHistoryData.Import</c> 对存档里每条科技状态是**不判重、直接 Add**：
    /// <code>
    /// if (techProto != null) this.techStates.Add(num9, techState);
    /// </code>
    /// 我们在 Init 之后先把 1997 塞进去，Import 再读到存档里那条 1997，就是
    /// <c>ArgumentException: An item with the same key has already been added</c>：
    ///   · 点「加载」：异常冒到 <c>GameSave.LoadCurrentGame</c> 被 catch → 返回 false →
    ///     GameMain 自毁 → GameLoader 弹 <b>「无效存档 / 加载存档失败」</b>；
    ///   · 读档窗口选中存档时走 <c>GameData.ImportGamePropertyData</c>（预览导入，同样是
    ///     Init + Import）→ 异常 → 右侧详情显示 <b>「存档损坏」</b>。
    ///
    /// 存档里有没有 1997，取决于「这份存档是不是本 mod 写过的」：本 mod 写过的存档一定有
    /// （Init 补建的那一条会被 <c>GameHistoryData.Export</c> 原样写进去），所以
    /// <b>用本 mod 存一次档，之后就读不开了</b>；反过来 0.9.39 之前写下、还没被本 mod
    /// 覆写过的老存档能读 —— 这就是「0.9.39 看着正常」的假象。
    ///
    /// 现在的时机照 ProjectGenesis：<c>Init</c> 保持原样（空字典交给 Import 填），
    /// 在整个 <c>GameData.Import</c> 跑完之后再兜底补建（<see cref="Patch_GameDataImport"/>，
    /// 对应它的 <c>InitialTechPatches.Import</c>），新档用 <c>SetForNewGame</c> 收尾。
    /// </summary>
    [HarmonyPatch(typeof(GameData), nameof(GameData.Import))]
    internal static class Patch_GameDataImport
    {
        private static void Postfix(GameData __instance)
        {
            if (__instance != null && !DSPGame.IsMenuDemo)
                Protos.EnsureTechState(__instance.history);
        }
    }

    /// <summary>
    /// 新档：原版 <c>SetForNewGame</c> 会按 <c>LDB.techs.dataArray</c> 逐条建状态，本 mod
    /// 科技只要那时已经在表里就自然带上；这里是「科技注册晚于新档初始化」时的兜底。
    /// </summary>
    [HarmonyPatch(typeof(GameData), nameof(GameData.SetForNewGame))]
    internal static class Patch_GameDataSetForNewGame
    {
        private static void Postfix(GameData __instance)
        {
            if (__instance != null && !DSPGame.IsMenuDemo)
                Protos.EnsureTechState(__instance.history);
        }
    }

    /// <summary>
    /// 读档：<c>GameHistoryData.Import</c> 正常跑完后兜底一次（原版已经按 LDB 全表补过，
    /// 这里只兜「Import 时科技还不在表里」的极端情况）。
    ///
    /// 只对**真正的游戏历史**生效：读档窗口预览会 <c>new</c> 一个临时 GameHistoryData
    /// （<c>GameData.ImportGamePropertyData</c>），往那上面写没有意义，还会让
    /// 「科技状态补建」日志刷屏 —— 这个预览实例必须和真实存档数据完全隔离。
    /// </summary>
    [HarmonyPatch(typeof(GameHistoryData), nameof(GameHistoryData.Import))]
    internal static class Patch_HistoryImport
    {
        private static void Postfix(GameHistoryData __instance)
        {
            GameData d = GameMain.data;
            if (d != null && ReferenceEquals(__instance, d.history))
                Protos.EnsureTechState(__instance);
        }
    }

    /// <summary>
    /// 【0.9.15】UITechNode 的 NullReferenceException 兜底。
    ///
    /// 原版 <c>UITechNode.UpdateInfoComplete()</c> 会直接读 <c>techProto.unlockRecipeArray.Length</c>、
    /// <c>itemArray.Length</c>、<c>preTechArray</c> 这些派生字段，而它们只有
    /// <c>TechProto.Preload2()</c> 会建。任何 mod 的科技只要漏跑一次 Preload2，一开科技树就是：
    /// <code>
    /// NullReferenceException
    ///   at UITechNode.UpdateInfoComplete () [0x0038f] ;IL_038F
    ///   at UITechNode.SetTechProto (TechProto proto)
    ///   at UITechNode._OnInit ()
    /// </code>
    /// 0.9.14 正是被这个坑死的：LDBTool 用配置文件里的旧 ID（3996）覆盖了 proto.ID，
    /// 预加载按 1997 找不到它，整个 PreloadTech 被跳过。
    /// 这里在节点初始化前把派生数组补齐 —— 不管是谁的科技都不会再炸。
    /// </summary>
    [HarmonyPatch(typeof(UITechNode), "SetTechProto")]
    internal static class Patch_TechNodePreload
    {
        private static void Prefix(TechProto __0)
        {
            try
            {
                Protos.EnsureTechArrays(__0);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("科技节点兜底失败: " + e.Message);
            }
        }
    }

    /// <summary>【0.9.7 诊断】谁把「还开着」的站体窗口关了 —— 打托管调用栈。</summary>
    [HarmonyPatch(typeof(UIStationWindow), "_OnClose")]   // 0.10.35 起原版只有 _OnClose，_Close 已不存在
    internal static class Patch_StationCloseDiag
    {        private static void Prefix(UIStationWindow __instance)
        {
            try
            {
                if (__instance == null || !__instance.active)
                    return;
                var sb = new System.Text.StringBuilder(512);
                sb.Append("[诊断] 站体窗口被关闭: stationId=").Append(__instance.stationId)
                  .Append(" factory=").Append(__instance.factory != null)
                  .Append('\n');
                string[] lines = (Environment.StackTrace ?? "").Split('\n');
                for (int i = 0; i < lines.Length && i < 10; i++)
                {
                    string t = lines[i].Trim();
                    if (t.Length == 0)
                        continue;
                    sb.Append("    ").Append(t).Append('\n');
                }
                Plugin.Log.LogWarning(sb.ToString());
            }
            catch
            {
                // 诊断失败不影响功能
            }
        }
    }

    /// <summary>
    /// 【0.9.7 兜底】「玩家正看着一个站，站体窗口却是关的」→ 重新开一次。
    ///
    /// 原版 `UIGame._OnUpdate` 里每个建筑类别都有一段
    /// `ShutAllFunctionWindow(); OpenXxxWindow();`，而 `ShutAllFunctionWindow()` 会连带
    /// `ShutStationWindow()`。只要同一个实体身上多挂了一个组件 id
    /// （例如站点实体被补了 `powerGenId` / `powerNodeId`），就会先关掉站体窗口
    /// 再开「发电机 / 电力节点」窗口 —— 表现就是「面板弹不出来 / 弹出来是别的窗口」。
    ///
    /// 正常情况这一层永远不会触发（日志里不会有「被原版关掉了」）；
    /// 一旦触发，说明还有别的分支在抢窗口：最多重开 3 次后放弃，
    /// 真正关窗的调用栈由 <see cref="Patch_StationCloseDiag"/> 打出来。
    /// 只对本站生效（原版站一个字节都不碰）。
    /// </summary>
    [HarmonyPatch(typeof(UIGame), "_OnUpdate")]
    internal static class Patch_StationWindowWatchdog
    {
        private static readonly System.Reflection.FieldInfo InspectField =
            AccessTools.Field(typeof(UIGame), "inspectStationId");

        private static int _lastInspect = -1;
        private static int _tries;

        private static void Postfix(UIGame __instance)
        {
            try
            {
                if (__instance == null || InspectField == null)
                    return;

                int inspect = (int)InspectField.GetValue(__instance);
                if (inspect != _lastInspect)
                {
                    _lastInspect = inspect;
                    _tries = 0;
                }
                if (inspect <= 0)
                    return;

                UIStationWindow sw = __instance.stationWindow;
                if (sw == null || sw.active || !sw.inited)
                    return;

                PlanetFactory f = GameMain.mainPlayer != null ? GameMain.mainPlayer.factory : null;
                if (f == null || f.transport == null || f.transport.stationPool == null)
                    return;
                if (inspect >= f.transport.stationPool.Length)
                    return;
                StationComponent sc = f.transport.stationPool[inspect];
                if (sc == null || sc.id != inspect || !StationPanel.IsOurs(f, sc))
                    return;                     // 原版站不管

                if (_tries >= 3)
                    return;
                _tries++;

                Plugin.Log.LogWarning("站体窗口被原版关掉了，重开第 " + _tries + " 次: stationId=" + inspect);
                sw.stationId = inspect;         // 窗口此时 inactive，setter 只写字段
                sw._Open();
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[诊断] 站体窗口兜底重开失败: " + e.Message);
            }
        }
    }
    /// <summary>
    /// 【0.9.34】让第 10 格（核电燃料格）能放「任意一种燃料棒」。
    ///
    /// 原版 <c>UIStationStorage.OnItemIconMouseDown</c> 的第一道判断是
    /// <c>mainPlayer.inhandItemId != station.storage[index].itemId → return</c>，
    /// 也就是「手上拿的物品必须和格子里已锁定的物品同种」才允许放。而物流站的格子
    /// 一旦 itemId 被设成氘核燃料棒，就再没有第二个入口换成反物质棒 / 奇异湮灭棒
    /// —— 「选择物品」按钮（<c>selectItemButton</c>）只在 <c>itemId == 0</c> 的
    /// <c>emptyRelatedGos</c> 里可见。于是玩家反馈「只能放入氘棒 40 s，
    /// 反物质棒和奇异湮灭棒放不进去」。
    ///
    /// 这里在鼠标按下时先把格子换成手上那种棒，再交给原版继续走：
    ///   · 换种类调用原版自己的 <see cref="PlanetTransport.SetStationStorage"/>，
    ///     它在 itemId 变化时会自动把格子里原有的棒退回玩家背包
    ///     （<c>player.TryAddItemToPackage(..., throwTrash: true)</c> + 背包满提示），
    ///     不吞货、不丢 inc，多人同步也走原版通道；
    ///   · 换完之后原版那道 <c>inhandItemId != itemId</c> 自然成立，
    ///     塞货、扣手、inc 处理全部沿用原版代码，我们不重复实现。
    /// </summary>
    [HarmonyPatch(typeof(UIStationStorage), "OnItemIconMouseDown")]
    internal static class Patch_FuelSlotAnyRod
    {
        private static bool Prefix(UIStationStorage __instance,
                                   UnityEngine.EventSystems.BaseEventData evt)
        {
            try
            {
                if (__instance == null || __instance.station == null || __instance.stationWindow == null)
                    return true;

                int idx = __instance.index;
                if (idx != C.FuelSlot)
                    return true;                    // 只动第 10 格

                var ped = evt as UnityEngine.EventSystems.PointerEventData;
                if (ped == null ||
                    ped.button != UnityEngine.EventSystems.PointerEventData.InputButton.Left)
                    return true;                    // 右键是「取出」，走原版

                Player p = GameMain.mainPlayer;
                if (p == null || p.inhandItemId <= 0 || p.inhandItemCount <= 0)
                    return true;                    // 手上没东西（= 取回/投放模式）

                if (!StationNuclear.IsRod(p.inhandItemId))
                    return true;                    // 手上不是燃料棒，原版该怎么拒就怎么拒

                StationComponent sc = __instance.station;
                if (sc.storage == null || idx >= sc.storage.Length)
                    return true;

                int cur = sc.storage[idx].itemId;
                if (cur == p.inhandItemId)
                    return true;                    // 同种：原版自己会累加

                PlanetTransport tp = __instance.stationWindow.transport;
                if (tp == null)
                    return true;

                tp.SetStationStorage(sc.id, idx, p.inhandItemId, C.FuelSlotMax,
                                     ELogisticStorage.Demand,
                                     sc.isStellar ? ELogisticStorage.Demand : ELogisticStorage.None,
                                     p);

                Plugin.Log.LogInfo("核电燃料格: 站 id=" + sc.id + " 手动换棒 " +
                                   (cur > 0 ? StationNuclear.ShortName(cur) : "空") + " → " +
                                   StationNuclear.ShortName(p.inhandItemId));
                return true;                        // 交给原版：此时 itemId 已匹配，正常放入
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("核电燃料格: 换棒补丁异常 — " + e.Message);
                return true;
            }
        }
    }

    /// <summary>
    /// 【0.9.41】开局「跳过序章 / 开始序章」的就绪守卫。
    /// <para>
    /// 崩溃现场（ErrorAnalyzer 报告，13 mod 环境）：
    /// <c>GameLoader.FixedUpdate → GameData.SkipStandardModeGuide →
    /// GuideMissionStandardMode.Skip → NullReferenceException</c>。
    /// </para>
    /// <para>
    /// 根因不在我们，但和我们同环境的组合会触发：BulletTime 的「快速加载」Transpiler 把
    /// frame 7 的等待条件 <c>localStar != null &amp;&amp; !localStar.loaded</c> 里的
    /// <c>StarData.loaded</c> 换成了 <c>GameMain.localPlanet?.loaded ?? true</c> ——
    /// <b>localPlanet 尚未赋值时该条件恒为 true，frame 7 的等待被完全绕过</b>；
    /// 原版第二道闸（<c>localPlanet != null &amp;&amp; !localPlanet.factoryLoaded</c>）
    /// 在 localPlanet 为 null 时同样放行。于是 frame 9 一到就执行
    /// <c>SkipStandardModeGuide()</c>，而 <c>GuideMissionStandardMode.Skip</c> 第一段就要
    /// <c>localPlanet.birthPoint</c> / <c>localPlanet.factory.FlattenTerrain(...)</c> → NRE。
    /// </para>
    /// <para>
    /// 修法：前缀里检查就绪条件（mainPlayer / localPlanet / factory 都非空），不就绪就
    /// 拦下这次调用并登记 pending；<c>GameMain.FixedUpdate</c> 的 postfix 里每帧重试，
    /// 星球一就绪立刻补发（此时仍在游戏最初几 tick，行为与原版 frame 9 等价）。
    /// 两个入口（Skip / Start）都守，Start 的 NRE 风险相同。
    /// </para>
    /// </summary>
    [HarmonyPatch(typeof(GameData), "SkipStandardModeGuide")]
    internal static class Patch_GuideSkipGuard
    {
        internal static Action _pending;     // 待补发的原版调用
        internal static GameData _owner;     // pending 归属的 GameData（防止回主菜单/换档后串档）
        internal static float _expireAt;     // 超过 30 秒仍不就绪就放弃并报错

        internal static bool Ready(GameData g)
        {
            return g != null && g.mainPlayer != null &&
                   g.localPlanet != null && g.localPlanet.factory != null;
        }

        internal static void Defer(GameData g, Action vanillaCall, string what)
        {
            // 【0.9.60】原版 GameLoader 的帧状态机会**反复**调这两个入口，之前每调一次
            // 就覆盖 _pending 并把 _expireAt 往后推 30 秒、还打一条 Warning ——
            // 结果是「星球迟迟不就绪」的放弃条件永远不成立，日志被同一句刷几十行。
            // 现在：只在第一次（或换了 owner）时打日志并定截止时间，后续只更新 action。
            bool first = _pending == null || !ReferenceEquals(_owner, g);
            _pending = vanillaCall;
            _owner = g;
            if (first)
            {
                _expireAt = Time.unscaledTime + 30f;
                Plugin.Log.LogWarning("开局引导: localPlanet/factory 尚未就绪，" + what +
                                      "的调用已推迟到星球加载完成后自动执行" +
                                      "（防 BulletTime 快速加载抢跑 NRE）");
            }
        }

        [HarmonyPrefix]
        [HarmonyPriority(Priority.High)]
        private static bool Prefix(GameData __instance)
        {
            try
            {
                if (Ready(__instance))
                    return true;                     // 正常路径：放行原版

                // 拦下这次调用；postfix 补发时直接调 __instance.SkipStandardModeGuide()，
                // 会再次进本前缀 —— 届时 Ready 已成立，自然放行，不会死循环。
                Defer(__instance, () => __instance.SkipStandardModeGuide(), "跳过序章");
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("开局引导守卫异常: " + e);
                return true;
            }
        }
    }

    /// <summary>每帧重试挂点：GameMain.FixedUpdate 只在 Begin 之后跑，正好覆盖补发窗口。</summary>
    [HarmonyPatch(typeof(GameMain), "FixedUpdate")]
    internal static class Patch_GuideRetry
    {
        private static void Postfix()
        {
            if (Patch_GuideSkipGuard._pending == null)
                return;

            Action act = Patch_GuideSkipGuard._pending;
            GameData d = GameMain.data;
            if (d == null || !ReferenceEquals(d, Patch_GuideSkipGuard._owner))
            {
                Patch_GuideSkipGuard._pending = null;    // 回主菜单 / 换档：作废
                return;
            }

            if (GameMain.gameTick > 1 || Time.unscaledTime > Patch_GuideSkipGuard._expireAt)
            {
                Patch_GuideSkipGuard._pending = null;
                Plugin.Log.LogError("开局引导: 星球迟迟未就绪，放弃补发开局引导" +
                                    "（gameTick=" + GameMain.gameTick + "）。如复现请反馈日志。");
                return;
            }

            if (!Patch_GuideSkipGuard.Ready(d))
                return;                              // 继续等

            Patch_GuideSkipGuard._pending = null;
            Plugin.Log.LogInfo("开局引导: 星球已就绪，补发开局引导调用");
            try { act(); }
            catch (Exception e) { Plugin.Log.LogError("开局引导补发失败: " + e); }
        }
    }

    /// <summary>StartStandardModeGuide 与 Skip 同一条链、同样的 NRE 风险，走同一套守卫。</summary>
    [HarmonyPatch(typeof(GameData), "StartStandardModeGuide")]
    internal static class Patch_GuideStartGuard
    {
        private static bool Prefix(GameData __instance)
        {
            try
            {
                if (Patch_GuideSkipGuard.Ready(__instance))
                    return true;

                Patch_GuideSkipGuard.Defer(__instance,
                    () => __instance.StartStandardModeGuide(), "开始序章");
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("开局引导守卫异常: " + e);
                return true;
            }
        }
    }

    /// <summary>
    /// 【0.9.62】地爆天星的推进挂点。
    ///
    /// 之前推进写在 <see cref="StationTurrets"/> 的 Update 里，而那个 Update 只遍历
    /// <c>GameMain.localPlanet</c> 的站 —— 玩家一进太空或飞去别的星球，清洗就地冻结，
    /// <c>StationPurge._running</c> 却一直是 true，之后耐久再低也不会触发（还没有日志）。
    ///
    /// 这里改成跟着 <c>GameMain.FixedUpdate</c>（逻辑帧）走：暂停不推进、倍速自然加速。
    /// </summary>
    [HarmonyPatch(typeof(GameMain), "FixedUpdate")]
    internal static class Patch_PurgeTick
    {
        private static void Postfix()
        {
            if (!StationPurge.Running)
                return;
            try { StationPurge.TickGlobal(); }
            catch (Exception e) { Plugin.Log.LogError("地爆天星: 推进异常: " + e); }
        }
    }

    /// <summary>
    /// 【0.9.48】全星系站体逻辑驱动：采矿 / 吸气 / 地热 / 核电 / 自动修复 / 清洗检测。
    ///
    /// 0.9.47 及以前这些全在 <c>StationTurrets.Update</c> 里，而那个 MonoBehaviour 只跑
    /// <c>GameMain.localPlanet</c> —— 玩家飞去别的星系，A 星系的站就整条停摆（不采矿、
    /// 不发电、不修）。挂到 <c>GameMain.FixedUpdate</c> 后对
    /// <c>GameMain.data.factories</c> 全量遍历，未加载行星的数据逻辑照样推进
    /// （DSP 的 <c>GameLogic</c> 本来就是这样驱动所有工厂的）。
    ///
    /// 视觉（模型 / 炮塔 / 电弧 / 光柱）仍然只在本地行星，见 <see cref="StationTurrets"/>。
    /// </summary>
    [HarmonyPatch(typeof(GameMain), "FixedUpdate")]
    internal static class Patch_GlobalStationTick
    {
        private static void Postfix()
        {
            try { StationGlobal.Tick(); }
            catch (Exception e) { Plugin.Log.LogError("全星系站体: 驱动异常: " + e); }
        }
    }

    /// <summary>
    /// 【0.9.62】地爆天星「最后一搏」：站体被一击打爆时，在建筑被移除前拦一下。
    ///
    /// 自动触发看的是「耐久 ≤ 40%」，但一轮集火能把站从 60% 直接打到 0，
    /// 中间那一档根本来不及采样。原版建筑死亡统一走
    /// <c>PlanetFactory.KillEntityFinally</c>（玩家手动拆除走 <c>RemoveEntityWithComponents</c>，
    /// 不会经过这里），所以在这里拦不影响正常拆站。
    ///
    /// 代价不够时 <see cref="StationPurge.LastStand"/> 返回 false，Prefix 放行，站体照常损毁。
    ///
    /// 【0.9.65】原来这里写的是 `if (Running) return true;`（正在清洗就按原版处理），
    /// 结果是「清洗一开，站体反而失去了免死资格」—— 实测清洗跑到 14% 站体被拆，
    /// 15 GJ 白扣、本轮直接作废。现在改成清洗期间同样保护
    /// （<see cref="StationPurge.HoldDuringPurge"/>），因为炮弹链路在命中时要读站体坐标。
    /// </summary>
    [HarmonyPatch(typeof(PlanetFactory), "KillEntityFinally")]
    internal static class Patch_PurgeLastStand
    {
        private static bool Prefix(PlanetFactory __instance, int objId, ref CombatStat combatStat)
        {
            try
            {
                if (StationPurge.Running)
                    return !StationPurge.HoldDuringPurge(__instance, objId, ref combatStat);
                return !StationPurge.LastStand(__instance, objId, ref combatStat);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("地爆天星: 最后一搏异常（放行拆除）: " + e);
                return true;
            }
        }
    }

    /// <summary>
    /// 【0.9.48】总控面板（<c>UIControlPanelWindow</c> → 星际物流）里，本站的自动采矿产物看不见。
    ///
    /// <para>
    /// 原版条目固定只显示 <c>storage[0..4]</c> 这 5 格（<c>UpdateItems</c> 里写死的
    /// <c>storage[0].itemId &gt; 0</c> / <c>storage[1]</c> …）。而本站的
    /// <b>左列 [0,10) 是玩家手动配货</b>、<b>右列 [10,20) 才是自动采矿/吸气的产物</b>
    /// —— 于是「矿采出来了、仓储里一堆」，总控面板上那 5 格全是空的，看起来就是
    /// 「本站的自动采矿数据不显示」。
    /// </para>
    ///
    /// <para>
    /// 修法：只对本站接管 <c>UpdateItems</c>，把 5 个格子改成「按顺序取前 5 个<b>有货</b>的格」。
    /// 左列的货优先（玩家配的），右列自动矿排后面 —— 也就是说只要有产出，
    /// 总控面板上就一定能看到矿石图标与数量。原版站（storage 不足 20 格）完全走原逻辑。
    /// </para>
    /// </summary>
    [HarmonyPatch(typeof(UIControlPanelStationEntry), "UpdateItems")]
    internal static class Patch_ControlPanelShowAutoSlots
    {
        private static bool Prefix(UIControlPanelStationEntry __instance)
        {
            try
            {
                StationComponent sc = __instance.station;
                if (sc == null || sc.storage == null || sc.storage.Length < C.MaxItemKinds)
                {
                    // 这一行可能是被池子复用后换成原版站了：把缩放/位置/克隆槽位还原。
                    ControlPanelSlots.Restore(__instance, BaseSlots(__instance));
                    return true;                        // 不是本站 → 原版逻辑
                }

                if (!__instance.isTargetDataValid)
                {
                    ControlPanelSlots.Restore(__instance, BaseSlots(__instance));
                    return true;                        // 目标失效：让原版自己处理
                }

                // 【0.9.61】本站扩成多行；【0.9.83】行数改成动态 ——
                // 按这一站「实际有货的种类数」算 ceil(种类/5)，夹在 1~8 行。
                // 只有 1 行时行高就是原版（不加高、不克隆槽位）。
                UIControlPanelStorageItem[] items =
                    ControlPanelSlots.Prepare(__instance, BaseSlots(__instance), sc);

                StationStore[] storage = sc.storage;
                int used = 0;
                for (int i = 0; i < storage.Length && used < items.Length; i++)
                {
                    if (storage[i].itemId <= 0)
                        continue;                       // 空格跳过（左列通常前几格就有货）
                    UIControlPanelStorageItem it = items[used];
                    if (it == null)
                    {
                        used++;
                        continue;
                    }
                    if (it.station != sc)
                        it.station = sc;                // 克隆体第一次绑定时补上
                    it.index = i;
                    it.SetVisible(true);
                    it._Update();
                    used++;
                }
                for (; used < items.Length; used++)
                    if (items[used] != null)
                        items[used].SetVisible(false);
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("总控面板: 显示本站自动矿异常（回退原版显示）: " + e.Message);
                return true;
            }
        }

        /// <summary>原版这一行写死的 5 个槽位（顺序就是 storageItem0..4）。</summary>
        private static UIControlPanelStorageItem[] BaseSlots(UIControlPanelStationEntry e)
        {
            return new[]
            {
                e.storageItem0, e.storageItem1, e.storageItem2, e.storageItem3, e.storageItem4
            };
        }
    }

    /// <summary>
    /// 【0.9.63】总控面板：行星分组展开 / 收起（<c>SetPlanetEntryExpand</c>）会用原版行高
    /// <b>重算整张表</b>，这里把本站那一行的额外高度补回去，否则展开一次行星分组，
    /// 行高就退回原版、两行槽位挤成一行。
    ///
    /// <para>
    /// 【0.9.74】原来这里还有一个挂在 <c>AddFilterResult</c> 上的同类补丁，用
    /// <c>object[] __args</c> 取参数。**本游戏用的 HarmonyX 2.5.5 根本不支持 <c>__args</c>**
    /// （源码里只认 <c>__instance / __result / __state / __originalMethod / __runOriginal /
    /// __exception / ___字段 / __N</c>，`__args` 会掉进「按位置取参」那条分支然后报错），实机每次启动都报：
    /// </para>
    /// <code>
    /// [Error : HarmonyX] Failed to patch UIControlPanelWindow::AddFilterResult:
    ///   System.Exception: Parameter __args does not contain a valid index
    /// </code>
    /// <para>
    /// 也就是说那个补丁从 0.9.63 起<b>一次都没生效过</b>。它要干的事（把本站这一行的记账高度
    /// 补成「原版行高 + 额外一行」）已经由 <see cref="Patch_ControlPanelRowsHeal"/> 在
    /// <c>DetermineEntryVisible</c> 之前统一兜住了 —— 那是所有行定位的唯一入口，且幂等
    /// （少了补、多了减）。所以直接删掉，不再留一个永远失败的补丁。
    /// </para>
    /// </summary>
    [HarmonyPatch(typeof(UIControlPanelWindow), "SetPlanetEntryExpand")]
    internal static class Patch_ControlPanelRowHeightExpand
    {
        private static void Postfix(UIControlPanelWindow __instance)
        {
            try
            {
                System.Collections.Generic.List<ControlPanelTarget> results = ControlPanelRows.Results(__instance);
                System.Collections.Generic.List<int> pos = ControlPanelRows.Positions(__instance);
                if (results == null || pos == null)
                    return;

                int n = results.Count;
                for (int i = 0; i + 1 < pos.Count && i < n; i++)
                {
                    if (pos[i + 1] <= pos[i])
                        continue;                       // 收起的行：高度 0，不补
                    int extra = ControlPanelSlots.RowExtra(__instance, results[i]);
                    if (extra <= 0)
                        continue;
                    for (int j = i + 1; j < pos.Count; j++)
                        pos[j] += extra;
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("总控面板: 展开分组后补行高失败: " + e.Message);
            }
        }
    }

    /// <summary>
    /// 【0.9.72】行位置「自愈」：<c>DetermineEntryVisible</c> 是**所有**行定位的唯一入口
    /// （打开面板、滚动、选中跳转、展开分组、改筛选之后都会走到它）。它开头就按
    /// <c>resultPositions</c> 摆条目，所以只要在它之前把这一行的记账修正过来，
    /// 不管中途是哪条路径重算过表（<c>AddFilterResult</c> / <c>SetPlanetEntryExpand</c> /
    /// 原版自己重排），最终摆出来都是对的。
    ///
    /// <para>
    /// 判据是「这一行的记账高度 <c>pos[i+1]-pos[i]</c>」：本站行应该是
    /// <c>原版行高 + 额外一行</c>。少了就补、多了就减（幂等）。
    /// 这正是「打开时布局冲突、点几下才正常」的兜底 —— 之前只在两个特定函数上打补丁，
    /// 中间任何一次原版重算都会把额外高度抹掉，抹掉之后行还是 2 行高、记账却只有 1 行，
    /// 下一行就叠上来了。
    /// </para>
    /// </summary>
    [HarmonyPatch(typeof(UIControlPanelWindow), "DetermineEntryVisible")]
    internal static class Patch_ControlPanelRowsHeal
    {
        private static void Prefix(UIControlPanelWindow __instance)
        {
            try
            {
                System.Collections.Generic.List<ControlPanelTarget> res =
                    ControlPanelRows.Results(__instance);
                System.Collections.Generic.List<int> pos = ControlPanelRows.Positions(__instance);
                int[] hts = ControlPanelRows.Heights(__instance);
                if (res == null || pos == null || hts == null)
                    return;

                int n = res.Count;
                for (int i = 0; i + 1 < pos.Count && i < n; i++)
                {
                    if (pos[i + 1] <= pos[i])
                        continue;                       // 收起的行：高度 0，不补
                    int idx = (int)res[i].entryType;
                    if (idx < 0 || idx >= hts.Length)
                        continue;

                    // 【0.9.83】必须先按「是不是本站」判，再看额外高度：
                    // 行数从 2 行缩回 1 行时 want 会变成 0，若按 want<=0 直接 continue，
                    // 之前补上去的那一行高度就永远减不回来了（下一行会一直空着一条缝）。
                    if (!ControlPanelSlots.IsOurs(res[i]))
                        continue;                       // 只修本站那一行，别碰原版的行

                    int want = ControlPanelSlots.RowExtra(__instance, res[i]);
                    int delta = pos[i + 1] - pos[i] - hts[idx];
                    if (delta == want)
                        continue;                       // 已经对

                    int fix = want - delta;
                    for (int j = i + 1; j < pos.Count; j++)
                        pos[j] += fix;
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("总控面板: 行位置自愈失败: " + e.Message);
            }
        }
    }

    /// <summary>反射拿 <c>UIControlPanelWindow</c> 的几个私有列表（行目标 / 行位置 / 行高表）。</summary>
    internal static class ControlPanelRows
    {
        private static System.Reflection.FieldInfo _fPos;
        private static System.Reflection.FieldInfo _fRes;
        private static System.Reflection.FieldInfo _fHts;
        private static bool _tried;

        private static void Init()
        {
            if (_tried)
                return;
            _tried = true;
            try
            {
                const System.Reflection.BindingFlags F =
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                _fPos = typeof(UIControlPanelWindow).GetField("resultPositions", F);
                _fRes = typeof(UIControlPanelWindow).GetField("results", F);
                _fHts = typeof(UIControlPanelWindow).GetField("objectEntryPrefabHeights", F);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("总控面板: 反射取列表字段失败: " + e.Message);
            }
        }

        internal static System.Collections.Generic.List<int> Positions(UIControlPanelWindow w)
        {
            Init();
            return _fPos == null || w == null
                ? null
                : _fPos.GetValue(w) as System.Collections.Generic.List<int>;
        }

        internal static System.Collections.Generic.List<ControlPanelTarget> Results(UIControlPanelWindow w)
        {
            Init();
            return _fRes == null || w == null
                ? null
                : _fRes.GetValue(w) as System.Collections.Generic.List<ControlPanelTarget>;
        }

        /// <summary>每种行类型的原版高度（<c>objectEntryPrefabHeights</c>，按 entryType 索引）。</summary>
        internal static int[] Heights(UIControlPanelWindow w)
        {
            Init();
            return _fHts == null || w == null ? null : _fHts.GetValue(w) as int[];
        }
    }

    /// <summary>
    /// 【0.9.49】总控面板右侧详情：让本站（20 格）显示「有货的格子」，而不是 6 行「空栏位」。
    /// <para>
    /// 原版 <c>UIControlPanelStationInspector</c> 固定只建 <b>6</b> 行
    /// （<c>storageUIs = new UIControlPanelStationStorage[6]</c>），
    /// <c>OnStationIdChange</c> 里按 <c>storageUIs[i].SetData(factory, station, i)</c> 从第 0 格往后填。
    /// 原版站只有 5 格（+ 翘曲器），所以刚好铺满。
    /// </para>
    /// <para>
    /// 本站是 20 格：左列 <c>[0,10)</c> 玩家手动配货、右列 <c>[10,20)</c> 自动矿产。
    /// 玩家不手动配货时，前 6 格全空 → 面板右半屏 6 行全是「空栏位」，
    /// 看起来就是「自动采矿数据完全没显示」。
    /// </para>
    /// <para>
    /// 这里在 Postfix 里把原版 6 行当成<b>滑动窗口</b>：一次给 6 个有货格子，滚轮按行移动窗口
    /// （见 <see cref="StationPanelRows"/>）。行内数量条 / 方向 / 最大量滑块都读
    /// <c>storage[索引]</c>，索引给的是真实下标，所以交互仍然作用在正确的格子上，不会串格。
    /// </para>
    /// <para>
    /// 另：原版按 <c>storage.Length</c>（本站 20）把下方读数区推到面板外，
    /// 这里一并按 6 行重算，无人机 / 运输机 / 电力条才回得来。
    /// </para>
    /// <para>
    /// 原版站（<c>storage.Length &lt; 20</c>）与矿脉收集器一律不动。
    /// </para>
    /// </summary>
    [HarmonyPatch(typeof(UIControlPanelStationInspector), "OnStationIdChange")]
    internal static class Patch_ControlPanelInspectorShowAutoSlots
    {
        /// <summary>
        /// 原版把行数组存成 private 字段，这里用反射读（不用 <c>___storageUIs</c> 注入：
        /// 万一字段名对不上，Harmony 会在打补丁阶段就报错，整条补丁直接失效；
        /// 反射读失败只是这里 return，面板退回原版显示，代价小得多）。
        /// </summary>
        private static readonly System.Reflection.FieldInfo FStorageUIs =
            typeof(UIControlPanelStationInspector).GetField(
                "storageUIs",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        /// <summary>
        /// 原版那 6 行（只读，给 <see cref="NebulaCompat"/> 用）。
        /// 行对象的 <c>index</c> 被我们改写成真实卡槽下标（0~19），所以下标可能 ≥ 数组长度 ——
        /// 这正是 Nebula 那个越界的来源，见 <see cref="NebulaCompat"/>。
        /// </summary>
        internal static UIControlPanelStationStorage[] Rows(UIControlPanelStationInspector ins)
        {
            if (FStorageUIs == null || ins == null)
                return null;
            return FStorageUIs.GetValue(ins) as UIControlPanelStationStorage[];
        }

        private static void Postfix(UIControlPanelStationInspector __instance)
        {
            try
            {
                if (FStorageUIs == null)
                    return;
                UIControlPanelStationStorage[] uis =
                    FStorageUIs.GetValue(__instance) as UIControlPanelStationStorage[];
                if (uis == null || uis.Length == 0)
                    return;

                PlanetFactory factory = __instance.factory;
                PlanetTransport transport = __instance.transport;
                if (factory == null || transport == null)
                    return;

                int id = __instance.stationId;
                if (id <= 0 || id >= transport.stationPool.Length)
                    return;

                StationComponent sc = transport.stationPool[id];
                if (sc == null || sc.id != id || sc.storage == null ||
                    sc.storage.Length < C.MaxItemKinds)
                    return;                             // 原版站 / 矿脉收集器 → 原逻辑

                // 【0.9.51】不扩行、不做遮罩：把原版 6 行当成「20 格上的滑动窗口」，
                // 滚轮移动窗口（详见 StationPanelScroll.cs）。行仍在原位原父节点，
                // 行内弹层 / 滑块不会被裁剪。
                if (Plugin.PanelExpandRows)
                {
                    StationPanelRows.Bind(__instance, factory, sc, uis);
                    return;
                }

                // 配置里关掉 = 退回 0.9.49 的行为：只填前 N 个有货格子。
                StationPanelRows.FillFirst(__instance, factory, sc, uis);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("总控面板: 详情显示本站自动矿异常（回退原版显示）: " + e.Message);
            }
        }
    }

    /// <summary>
    /// 【0.9.52】滚轮驱动的保底通道：<c>UIControlPanelStationInspector._OnUpdate</c> 每帧必跑
    /// （面板激活时由 <c>ManualBehaviour._Update</c> 调用），而挂在它 GameObject 上的
    /// <c>StationRowsWheel</c> 组件在某些情况下不一定跑（组件被禁用 / 添加失败）。
    /// 两条路都调 <see cref="StationPanelRows.Step"/>，内部按 <c>Time.frameCount</c> 去重，
    /// 所以一帧只会处理一次滚轮。
    /// </summary>
    [HarmonyPatch(typeof(UIControlPanelStationInspector), "_OnUpdate")]
    internal static class Patch_ControlPanelInspectorStep
    {
        private static void Postfix()
        {
            try { StationPanelRows.Step(); }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("总控面板: 物料列表滚动失败 — " + e.Message);
            }
        }
    }

}
