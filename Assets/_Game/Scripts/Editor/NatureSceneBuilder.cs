using System.Collections.Generic;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;

/* =====================================================================
 * 自然场景布置工具 NatureSceneBuilder（编辑器专用）
 * ---------------------------------------------------------------------
 * 用途：把地图外围布置成"自然过渡"的场景，替代生硬的围墙。
 *
 * 【设计思路：三层密度过渡】
 *   玩家看到的效果应该是"地图渐渐消失在森林里"，而不是"被一圈墙围住"。
 *   所以按距离分成三层：
 *
 *     第 1 层（地图边缘外 0~2 格）：稀疏
 *        —— 小石头、草丛、花。让边缘不那么突兀。
 *     第 2 层（2~6 格）：中等
 *        —— 树、灌木、大石头。开始形成"屏障"。
 *     第 3 层（6~14 格）：密集
 *        —— 大树、高树。视觉上把地图包起来，看不到"地图外的虚空"。
 *
 *   为什么用三层而不是均匀撒：
 *     均匀撒会显得"草地在无限延伸"，边缘感反而弱；
 *     由疏到密的变化能形成"视线逐渐被挡住"的自然边界 ✓
 *
 * 【为什么用随机而不是规则排列】
 *   自然场景的关键是"不规则"。规则排列（比如每隔一格一棵树）会显得很假。
 *   这里用随机位置 + 随机旋转 + 随机缩放，让每一局看起来都不一样。
 *   但随机种子固定（见 randomSeed），保证"重新生成"时结果可复现，方便调试。
 * ===================================================================== */
public static class NatureSceneBuilder
{
    const string MenuRoot = "SnakeBastion/";
    const string NatureRootName = "MapNature";
    const string ModelDir = "Assets/_Game/Models/09_Nature/";

    // 随机种子：固定值让"重新生成"得到相同结果（方便对比调整效果）。
    // 想换一种分布就改这个数字。
    const int RandomSeed = 20261102;

    // ---- 层配置 ----
    // 每层：范围（格）、数量、可用模型、缩放
    struct Layer
    {
        public float minDist;    // 距离地图边界多少格开始（负值 = 地图内部）
        public float maxDist;    // 到多少格结束
        public int count;        // 撒多少个
        public string[] models;  // 可用模型文件名（不含 .glb）
        public float scaleMin;   // 缩放范围
        public float scaleMax;

        // 【新增】是否"铺满整个矩形区域"（而不是只沿四条边摆一圈）。
        //   false = 沿矩形环摆（地图外围 / 内边缘）—— 用于边界过渡
        //   true  = 在矩形区域内随机撒（地图内部）—— 用于场地点缀
        public bool fillArea;
    }

    static readonly Layer[] Layers = new Layer[]
    {
        // ============================================================
        // 【设计原则】小物件（石头/草/蘑菇/花）在地图内外的密度保持一致，
        //            真正区分"地图内 / 地图外"的是【树】。
        //
        // 为什么这样更好：
        //   如果内部密度低、边缘密度高，玩家会感觉"地图中间很空、边缘很挤"，
        //   视觉重心跑到外围去了。
        //   而让地面上的小物件均匀铺满、只在边缘开始长树，
        //   玩家一眼就能看出"树以内 = 我的地盘，树以外 = 野外"——
        //   边界清晰，而且中间也不单调 ✓
        // ============================================================

        // ===== 第 0 层：地图内部 + 外圈统一的【小物件】铺满 =====
        // 覆盖范围：地图内部全部 + 地图外 1.5 格（一个连续的区域，密度一致）
        // 这样"地图边界"这条线在视觉上是不存在的 —— 只有树才标记边界。
        new Layer {
            minDist = -1.5f, maxDist = 1.5f, count = 780,
            models = new[] { "rock_smallA", "rock_smallB", "grass", "grass_large",
                             "flower_purpleA", "flower_redA", "flower_yellowA",
                             "mushroom_red", "mushroom_tan" },
            scaleMin = 0.45f, scaleMax = 0.85f,
            fillArea = true          // 铺满（矩形区域 + 外扩 1.5 格）
        },

        // ===== 第 1 层：【树的起点】紧贴地图边缘外 =====
        // 这一层开始出现树，是玩家眼里的"边界线"。
        // 树 + 灌木混排，密度高，形成明确的"这里是外面"的视觉信号。
        new Layer {
            minDist = 1.5f, maxDist = 3f, count = 420,
            models = new[] { "tree_small", "tree_thin", "plant_bush", "plant_bushSmall",
                             "plant_bushDetailed", "rock_largeA", "grass_leafs", "grass_leafsLarge" },
            scaleMin = 0.9f, scaleMax = 1.4f,
            fillArea = false
        },

        // ===== 第 2 层：边缘外 3~5 格（树变高变密）=====
        new Layer {
            minDist = 3f, maxDist = 5f, count = 460,
            models = new[] { "tree_default", "tree_oak", "tree_pineRoundA",
                             "rock_largeB", "rock_tallA" },
            scaleMin = 1.1f, scaleMax = 1.6f,
            fillArea = false
        },

        // ===== 第 3 层：边缘外 5~8 格（大树，彻底挡住虚空）=====
        new Layer {
            minDist = 5f, maxDist = 8f, count = 420,
            models = new[] { "tree_default", "tree_pineTallA", "tree_pineRoundA",
                             "tree_oak", "tree_thin" },
            scaleMin = 1.3f, scaleMax = 1.9f,
            fillArea = false
        },

        // ===== 第 4 层：8~14 格（远景，树更大）=====
        // 【为什么要加这两层】玩家加了右键视角偏移后，相机能拉得更远、视角更自由，
        //   原来只到 8 格的树会在远处露出"地图外的虚空"✗
        //   继续往外铺并把树逐渐放大，边界就"消失在森林里"了 ✓
        // 【为什么越远越大】透视会让远处物体看起来小，放大能补偿；
        //   同时形成"近小远大"的层次，视线被层层树冠挡住，看不到地平线。
        new Layer {
            minDist = 8f, maxDist = 14f, count = 360,
            models = new[] { "tree_default", "tree_pineTallA", "tree_oak", "tree_thin" },
            scaleMin = 1.8f, scaleMax = 2.6f,
            fillArea = false
        },

        // ===== 第 5 层：14~22 格（最远景，最大的树，封住地平线）=====
        new Layer {
            minDist = 14f, maxDist = 22f, count = 300,
            models = new[] { "tree_default", "tree_pineTallA", "tree_oak" },
            scaleMin = 2.5f, scaleMax = 3.6f,
            fillArea = false
        },
    };

    /// <summary>
    /// 设置天空盒：程序化生成一个"晴朗森林"渐变天空，不依赖外部贴图。
    ///
    /// 【为什么要天空盒】玩家加了右键视角偏移后，相机能抬头/拉远看到地平线以上，
    ///   没有天空盒就是一片死黑或纯色，很突兀 ✗
    ///
    /// 【为什么用 Skybox/Procedural shader 而不是 6 面贴图】
    ///   Unity 内置 Procedural 天空盒不需要任何贴图资源，改几个数值就能调出
    ///   大气散射/太阳/地平线颜色，零资源依赖、体积为 0 ✓
    /// </summary>
    [MenuItem(MenuRoot + "11. 设置天空盒（森林渐变）", false, 11)]
    public static void SetupSkybox()
    {
        if (!CheckEditable()) return;

        Shader sh = Shader.Find("Skybox/Procedural");
        if (sh == null)
        {
            Debug.LogError("【天空盒】找不到 Skybox/Procedural shader。");
            return;
        }

        const string matPath = "Assets/_Game/Materials/Skybox_Forest.mat";
        EnsureFolder("Assets/_Game/Materials");

        Material mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
        if (mat == null)
        {
            mat = new Material(sh) { name = "Skybox_Forest" };
            AssetDatabase.CreateAsset(mat, matPath);
        }
        else
        {
            mat.shader = sh;
        }

        // 天空颜色：天顶淡蓝、地面暗绿褐，和 PBR 泥土/植被场景协调
        mat.SetColor("_SkyTint", new Color(0.52f, 0.68f, 0.82f, 1f));
        mat.SetColor("_GroundColor", new Color(0.32f, 0.30f, 0.24f, 1f));
        mat.SetFloat("_AtmosphereThickness", 0.85f);
        mat.SetFloat("_SunSize", 0.02f);
        mat.SetFloat("_SunSizeConvergence", 6f);
        mat.SetFloat("_Exposure", 1.1f);
        EditorUtility.SetDirty(mat);

        RenderSettings.skybox = mat;
        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Skybox;
        RenderSettings.ambientIntensity = 1f;

        // 雾：让远景树逐渐融进天空，边界彻底"消失" ✓
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.Linear;
        RenderSettings.fogColor = new Color(0.62f, 0.70f, 0.72f, 1f);
        GridManager grid = Object.FindObjectOfType<GridManager>();
        float mapSize = grid != null ? Mathf.Max(grid.Width, grid.Height) * grid.CellSize : 59f;
        RenderSettings.fogStartDistance = mapSize * 0.75f;
        RenderSettings.fogEndDistance = mapSize * 2.2f;

        AssetDatabase.SaveAssets();
        MarkDirty(mat);   // 复用文件里已有的辅助方法（内含 EditorSceneManager.MarkSceneDirty）

        Debug.Log("【天空盒】已设置 ✓\n" +
                  "  · Skybox/Procedural 渐变天空\n" +
                  "  · 开启线性雾，远景树渐渐融进天空\n" +
                  $"  · 雾 {RenderSettings.fogStartDistance:0.#} ~ {RenderSettings.fogEndDistance:0.#} 单位\n" +
                  "请按 Ctrl+S 保存场景。");
    }

    /// <summary>确保文件夹存在（AssetDatabase 不会自动建父目录）。</summary>
    static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = System.IO.Path.GetDirectoryName(path).Replace('\\', '/');
        string leaf = System.IO.Path.GetFileName(path);
        if (!AssetDatabase.IsValidFolder(parent)) EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, leaf);
    }


    /// <summary>
    /// 清理所有旧的场景装饰（围墙 + 自然植被）。
    /// 用途：方案迭代时把旧东西彻底清掉，避免"墙还在""旧植被还留着"这类残留。
    /// </summary>
    [MenuItem(MenuRoot + "10. 清理场景装饰（围墙 / 旧植被）", false, 10)]
    public static void CleanupDecorations()
    {
        if (!CheckEditable()) return;

        int removed = 0;

        string[] targets = { "MapBoundary", "MapNature" };
        foreach (string name in targets)
        {
            GameObject go = GameObject.Find(name);
            if (go == null) continue;

            Undo.DestroyObjectImmediate(go);
            removed++;
            Debug.Log($"【清理】已删除 {name}");
        }

        if (removed == 0)
        {
            Debug.Log("【清理】场景里没有需要清理的装饰物体。");
        }
        else
        {
            Debug.Log($"【清理】完成，共删除 {removed} 个根节点。请按 Ctrl+S 保存场景。");
        }
    }

    [MenuItem(MenuRoot + "9. 生成自然场景（三层植被过渡）", false, 9)]
    public static void BuildNatureScene()
    {
        if (!CheckEditable()) return;

        GridManager grid = Object.FindObjectOfType<GridManager>();
        if (grid == null)
        {
            Debug.LogError("【自然场景】场景里没找到 GridManager，无法确定地图尺寸。");
            return;
        }

        // 幂等：先删旧的
        // 同时清理**旧的围墙**（MapBoundary）—— 围墙方案已弃用，
        // 之前生成过的墙会一直留在场景里挡视线（玩家反馈"墙还是没删"就是这个原因）。
        GameObject oldBoundary = GameObject.Find("MapBoundary");
        if (oldBoundary != null)
        {
            Undo.DestroyObjectImmediate(oldBoundary);
            Debug.Log("【自然场景】已清理旧的围墙（MapBoundary，弃用方案）。");
        }

        GameObject oldRoot = GameObject.Find(NatureRootName);
        if (oldRoot != null)
        {
            if (!EditorUtility.DisplayDialog("蛇阵围城",
                "已经生成过自然场景了。\n要重新生成吗？（旧的会被删除）", "重新生成", "取消"))
            {
                return;
            }
            Undo.DestroyObjectImmediate(oldRoot);
        }

        // 预加载所有模型（一次性加载，避免循环里反复查 AssetDatabase）
        var prefabCache = new Dictionary<string, GameObject>();
        foreach (Layer layer in Layers)
        {
            foreach (string name in layer.models)
            {
                if (prefabCache.ContainsKey(name)) continue;
                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(ModelDir + name + ".glb");
                if (prefab != null) prefabCache[name] = prefab;
                else Debug.LogWarning($"【自然场景】加载失败：{name}.glb（可能还没导入）");
            }
        }

        if (prefabCache.Count == 0)
        {
            Debug.LogError("【自然场景】一个模型都没加载成功，请确认 09_Nature 里的文件已导入。");
            return;
        }

        var root = new GameObject(NatureRootName);
        Undo.RegisterCreatedObjectUndo(root, "Create Map Nature");

        float cell = grid.CellSize;
        float halfW = grid.Width * cell * 0.5f;
        float halfZ = grid.Height * cell * 0.5f;

        // 核心的世界坐标：用于"地图内部撒装饰时避开核心周围"（那里是战斗焦点）
        CoreManager core = Object.FindObjectOfType<CoreManager>();
        Vector3 coreCorePos = core != null
            ? grid.GridToWorld(core.CoreGrid)
            : Vector3.zero;   // 没有核心就用地图中心（CoreManager 默认也放在中心）

        // 固定随机种子：让"重新生成"结果可复现（方便调参对比）
        Random.InitState(RandomSeed);

        int totalSpawned = 0;

        for (int li = 0; li < Layers.Length; li++)
        {
            Layer layer = Layers[li];
            int spawnedThisLayer = 0;

            // 收集本层可用的 prefab
            var pool = new List<GameObject>();
            foreach (string name in layer.models)
            {
                if (prefabCache.TryGetValue(name, out GameObject p)) pool.Add(p);
            }
            if (pool.Count == 0) continue;

            for (int i = 0; i < layer.count; i++)
            {
                Vector3 pos;

                if (layer.fillArea)
                {
                    // 【铺满模式】在地图内部（+ 可选的向外扩展）随机撒
                    // 避开核心周围 2 格：那里是战斗焦点，摆装饰会干扰判断
                    // maxDist 现在是"向外扩展多少格"，让内部装饰和边缘外的小物件连成一片
                    float expand = Mathf.Max(0f, layer.maxDist);
                    pos = RandomPointInArea(halfW, halfZ, cell, coreCorePos, 2f, expand);
                }
                else
                {
                    // 【环状模式】沿矩形环摆（地图外围 / 内边缘）
                    pos = RandomRingPoint(halfW, halfZ, cell, layer.minDist, layer.maxDist);
                }

                GameObject prefab = pool[Random.Range(0, pool.Count)];
                GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, root.transform);

                go.transform.position = pos;
                go.transform.rotation = Quaternion.Euler(0f, Random.Range(0f, 360f), 0f);

                float s = Random.Range(layer.scaleMin, layer.scaleMax);
                go.transform.localScale = new Vector3(s, s, s);

                go.name = prefab.name;
                spawnedThisLayer++;
                totalSpawned++;
            }

            // 层号直接用数组下标（第 0 层 = 地图内部边缘，第 1 层起是地图外）
            string rangeText;
            if (layer.fillArea)
            {
                rangeText = layer.maxDist > 0f
                    ? $"地图内部铺满（外扩 {layer.maxDist:0.#} 格）"
                    : "地图内部铺满";
            }
            else if (layer.minDist < 0f) rangeText = $"地图内 {-layer.minDist:0.#} 格 ~ 边界";
            else rangeText = $"边界外 {layer.minDist:0.#}~{layer.maxDist:0.#} 格";
            Debug.Log($"【自然场景】第 {li} 层（{rangeText}）：{spawnedThisLayer} 个");
        }

        // 标记静态：让 Unity 做静态合批（几百个物体也不会掉帧）
        MarkStaticRecursive(root);
        MarkDirty(root);

        Debug.Log($"【自然场景】完成：共 {totalSpawned} 个植被/岩石。" +
                  "请按 Ctrl+S 保存场景。如果想换一种分布，改脚本里的 RandomSeed 再重新生成。");
    }

    /// <summary>
    /// 在"地图内部的矩形区域"里随机取一点（用于场地点缀）。
    ///
    /// 会避开 avoidCenter 周围 avoidRadius 格的范围（那是核心所在，战斗焦点，
    /// 摆装饰会干扰玩家判断"核心在哪"）。
    /// 最多重试 20 次；如果一直落在禁区（地图很小、核心很大时可能发生），
    /// 就返回最后一次的位置 —— 保证一定能撒出来，不会死循环。
    /// </summary>
    static Vector3 RandomPointInArea(float halfW, float halfZ, float cell,
                                     Vector3 avoidCenter, float avoidRadius, float expand = 0f)
    {
        // 留出边缘 1 格：避免装饰压在地图边线上（视觉上会"一半在里一半在外"）
        // expand 让区域可以向外扩展（用于"内部装饰和边缘外连成一片"）
        float usableW = Mathf.Max(0f, halfW - cell) + expand * cell;
        float usableZ = Mathf.Max(0f, halfZ - cell) + expand * cell;

        Vector3 result = Vector3.zero;

        for (int attempt = 0; attempt < 20; attempt++)
        {
            float x = Random.Range(-usableW, usableW);
            float z = Random.Range(-usableZ, usableZ);
            result = new Vector3(x, 0f, z);

            // 离核心够远就采用
            float dx = x - avoidCenter.x;
            float dz = z - avoidCenter.z;
            if (dx * dx + dz * dz > avoidRadius * avoidRadius) return result;
        }

        return result;   // 20 次都在禁区：用最后一次（罕见，但保证不死循环）
    }

    /// <summary>
    /// 在"地图外围的矩形环"上随机取一点（世界坐标）。
    ///
    /// 参数 minDist/maxDist 是距离地图边界的**格数**：
    ///   · 正值 = 在地图外（越往外越远）
    ///   · **负值 = 在地图内**（用于"地图内部边缘的小装饰"这一层）
    ///
    /// 做法：先随机选一条边（上下左右），再在这条边上随机位置、随机外扩距离。
    /// 因为 outward 可以是负数，所以同一个函数既能撒外面也能撒里面 —— 不用写两套逻辑。
    /// </summary>
    static Vector3 RandomRingPoint(float halfW, float halfZ, float cell, float minDist, float maxDist)
    {
        int side = Random.Range(0, 4);
        float outward = Random.Range(minDist, maxDist) * cell;

        // 沿边方向的范围。
        //
        // 【为什么外面用 halfW + outward，里面用 halfW + outward 也可以】
        //   outward > 0（地图外）：边线在 halfW + outward，沿边范围也该扩到那儿
        //   outward < 0（地图内）：边线在 halfW - |outward|，沿边范围要收进来
        // 两种情况的表达式恰好都是 halfW + outward ✓ 所以一个式子通吃。
        //
        // 但要保证不会变成负数（outward 比 -halfW 还负时），否则 Random.Range(-负, 负) 会出错
        float spanX = Mathf.Max(0f, halfW + outward);
        float spanZ = Mathf.Max(0f, halfZ + outward);

        switch (side)
        {
            case 0: // 南边（-Z）
                return new Vector3(Random.Range(-spanX, spanX), 0f, -(halfZ + outward));
            case 1: // 北边（+Z）
                return new Vector3(Random.Range(-spanX, spanX), 0f, halfZ + outward);
            case 2: // 西边（-X）
                return new Vector3(-(halfW + outward), 0f, Random.Range(-spanZ, spanZ));
            default: // 东边（+X）
                return new Vector3(halfW + outward, 0f, Random.Range(-spanZ, spanZ));
        }
    }

    /// <summary>递归标记为 Static（启用静态合批）。</summary>
    static void MarkStaticRecursive(GameObject go)
    {
        go.isStatic = true;
        foreach (Transform child in go.transform)
        {
            MarkStaticRecursive(child.gameObject);
        }
    }

    static void MarkDirty(Object target)
    {
        EditorUtility.SetDirty(target);
        if (!Application.isPlaying)
        {
            EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
        }
    }

    static bool CheckEditable()
    {
        if (!EditorApplication.isPlayingOrWillChangePlaymode) return true;

        EditorUtility.DisplayDialog("蛇阵围城",
            "请先退出播放模式（Play）再执行。\n播放中对场景的修改不会被保存。", "知道了");
        return false;
    }
}
