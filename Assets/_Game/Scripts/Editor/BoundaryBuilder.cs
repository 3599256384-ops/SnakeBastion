using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;

/* =====================================================================
 * 地图边界布置工具 BoundaryBuilder（编辑器专用）
 * ---------------------------------------------------------------------
 * 用途：沿地图四条边自动摆一圈围墙 + 四个墙角 + 出入口大门，
 *       并在地图外围随机撒草木装饰。一键完成，不用手动摆 200+ 个物体。
 *
 * 【为什么要用工具而不是手动摆】
 *   59×59 的地图，一圈墙就是 59×4 ≈ 236 段。手动摆：
 *     · 要点 236 次，还要对齐格子 → 半小时起步
 *     · 改地图尺寸就得重摆一遍 ✗
 *   用工具：点一下菜单，3 秒生成完，改尺寸再点一次即可 ✓
 *
 * 【坐标系约定（关键）】
 *   GridManager.GridToWorld 是**以地图中心为原点**的：
 *     worldX = (x - (Width-1)/2) * cellSize
 *   所以：
 *     · 第 0 格中心  = -(Width-1)/2 * cellSize
 *     · 最后一格中心 = +(Width-1)/2 * cellSize
 *     · 地图边界     = ±Width*cellSize/2（再外扩半格）
 *   围墙要摆在"边界外侧半格"的位置，正好把地图框住。
 *
 * 【模型朝向】
 *   corridor_wall 默认朝向需要实测。如果摆出来是"横着的墙却用了竖着的朝向"，
 *   把 wallYawOffset 从 0 改成 90 再试。
 * ===================================================================== */
public static class BoundaryBuilder
{
    const string MenuRoot = "SnakeBastion/";

    // 模型路径（相对于 Assets）
    const string WallPath      = "Assets/_Game/Models/08_Boundary/corridor_wall.glb";
    const string WallCornerPath = "Assets/_Game/Models/08_Boundary/corridor_wallCorner.glb";
    const string GatePath      = "Assets/_Game/Models/08_Boundary/gate_simple.glb";

    const string TreePath      = "Assets/_Game/Models/09_Nature/detail-tree.glb";
    const string TreeLargePath = "Assets/_Game/Models/09_Nature/detail-tree-large.glb";
    const string RockPath      = "Assets/_Game/Models/09_Nature/detail-rocks.glb";
    const string RockLargePath = "Assets/_Game/Models/09_Nature/detail-rocks-large.glb";
    const string CrystalPath   = "Assets/_Game/Models/09_Nature/detail-crystal.glb";

    const string RootName = "MapBoundary";

    [MenuItem(MenuRoot + "8. 生成地图边界（围墙方案 · 已弃用）", false, 8)]
    public static void BuildBoundary()
    {
        // 【已弃用】改用自然植被过渡方案（菜单 9，见 NatureSceneBuilder）。
        //   玩家反馈"围墙太生硬"，改成"由疏到密的植被"更符合自然风格。
        //   保留代码不删：以后想做"人造要塞"风格时可以直接切回来。
        EditorUtility.DisplayDialog("蛇阵围城",
            "围墙方案已弃用（改成自然植被过渡）。\n\n" +
            "请改用：SnakeBastion → 9. 生成自然场景（三层植被过渡）\n\n" +
            "（这个菜单保留着，以后想做「人造要塞」风格时还能用）", "知道了");
    }

    /// <summary>
    /// 【已弃用的围墙生成逻辑，保留备查】沿地图四条边摆一圈 corridor_wall。
    /// 想重新启用：把上面 BuildBoundary 里的对话框去掉，把本方法接到菜单上即可。
    /// </summary>
    static void BuildBoundaryWalls()
    {
        if (!CheckEditable()) return;

        GridManager grid = Object.FindObjectOfType<GridManager>();
        if (grid == null)
        {
            Debug.LogError("【边界】场景里没找到 GridManager，无法确定地图尺寸。");
            return;
        }

        // 先清掉旧的（幂等：重复执行结果一样）
        GameObject oldRoot = GameObject.Find(RootName);
        if (oldRoot != null)
        {
            if (!EditorUtility.DisplayDialog("蛇阵围城",
                "已经生成过边界了。\n要重新生成吗？（旧的会被删除）", "重新生成", "取消"))
            {
                return;
            }
            Undo.DestroyObjectImmediate(oldRoot);
        }

        GameObject wallPrefab = LoadPrefab(WallPath);
        GameObject cornerPrefab = LoadPrefab(WallCornerPath);
        GameObject gatePrefab = LoadPrefab(GatePath);

        if (wallPrefab == null)
        {
            Debug.LogError($"【边界】找不到围墙模型：{WallPath}\n" +
                           "请确认文件存在，并且在 Inspector 里能看到 3D 预览（说明已成功导入）。");
            return;
        }

        // 根节点：所有边界物体都挂在它下面，方便整体删除/隐藏
        var root = new GameObject(RootName);
        Undo.RegisterCreatedObjectUndo(root, "Create Map Boundary");

        int w = grid.Width;
        int h = grid.Height;
        float cell = grid.CellSize;

        // 地图半宽/半高（世界单位）：格心范围 ±(N-1)/2*cell，再加半格就是边界
        float halfW = w * cell * 0.5f;
        float halfZ = h * cell * 0.5f;

        // 围墙摆在地图边界【外侧半格】，正好框住可玩区域
        float wallX = halfW + cell * 0.5f;
        float wallZ = halfZ + cell * 0.5f;

        int count = 0;

        // ---- 四条边：每格一段墙 ----
        // 南边（-Z）和北边（+Z）：墙沿 X 方向排列
        for (int i = 0; i < w; i++)
        {
            float x = -halfW + cell * 0.5f + i * cell;   // 第 i 格的中心 x

            // 出入口：南边中间留 2 格放门（敌人从这里进场）
            bool isGate = (i == w / 2 || i == w / 2 - 1);

            if (isGate && gatePrefab != null)
            {
                PlaceGate(root, gatePrefab, new Vector3(x, 0f, -wallZ), 0f, ref count);
            }
            else
            {
                PlaceWall(root, wallPrefab, new Vector3(x, 0f, -wallZ), 0f, ref count);
            }

            PlaceWall(root, wallPrefab, new Vector3(x, 0f, wallZ), 0f, ref count);
        }

        // 东边（+X）和西边（-X）：墙沿 Z 方向排列，要转 90°
        for (int j = 0; j < h; j++)
        {
            float z = -halfZ + cell * 0.5f + j * cell;

            // 跳过四角（角上单独放 corner 模型）
            if (j == 0 || j == h - 1) continue;

            PlaceWall(root, wallPrefab, new Vector3(-wallX, 0f, z), 90f, ref count);
            PlaceWall(root, wallPrefab, new Vector3(wallX, 0f, z), 90f, ref count);
        }

        // ---- 四个角：用 corner 模型（没有就用普通墙顶替）----
        GameObject cornerToUse = cornerPrefab != null ? cornerPrefab : wallPrefab;
        PlaceWall(root, cornerToUse, new Vector3(-wallX, 0f, -wallZ), 0f, ref count);
        PlaceWall(root, cornerToUse, new Vector3(wallX, 0f, -wallZ), 90f, ref count);
        PlaceWall(root, cornerToUse, new Vector3(wallX, 0f, wallZ), 180f, ref count);
        PlaceWall(root, cornerToUse, new Vector3(-wallX, 0f, wallZ), 270f, ref count);

        // 全部标记为 Static：让 Unity 做静态合批，236 段墙几乎不增加渲染开销
        MarkStaticRecursive(root);

        MarkDirty(root);

        Debug.Log($"【边界】已生成 {count} 个围墙/墙角/门（地图 {w}×{h}，边长 {w * cell:0.#}）。" +
                  "南边中间留了 2 格出入口。" +
                  "如果墙的朝向不对（横墙用了竖朝向），把脚本里的 wallYawOffset 从 0 改成 90。" +
                  "请按 Ctrl+S 保存场景。");
    }

    /// <summary>
    /// 【已弃用】旧的"随机撒草木"（只有 5 个模型、单层密度）。
    /// 现在用 NatureSceneBuilder 的三层密度方案（26 个模型、由疏到密）。
    /// 保留代码不删，方便对比两种方案的效果。
    /// </summary>
    public static void ScatterNature()
    {
        if (!CheckEditable()) return;

        GridManager grid = Object.FindObjectOfType<GridManager>();
        if (grid == null)
        {
            Debug.LogError("【草木】场景里没找到 GridManager。");
            return;
        }

        GameObject oldRoot = GameObject.Find("MapNature");
        if (oldRoot != null)
        {
            if (!EditorUtility.DisplayDialog("蛇阵围城",
                "已经撒过草木了。\n要重新撒吗？（旧的会被删除）", "重新撒", "取消"))
            {
                return;
            }
            Undo.DestroyObjectImmediate(oldRoot);
        }

        // 收集可用的模型
        var prefabs = new System.Collections.Generic.List<GameObject>();
        GameObject tree = LoadPrefab(TreePath);
        GameObject treeLarge = LoadPrefab(TreeLargePath);
        GameObject rock = LoadPrefab(RockPath);
        GameObject rockLarge = LoadPrefab(RockLargePath);
        GameObject crystal = LoadPrefab(CrystalPath);

        if (tree != null) prefabs.Add(tree);
        if (rock != null) prefabs.Add(rock);
        if (crystal != null) prefabs.Add(crystal);
        if (treeLarge != null) prefabs.Add(treeLarge);
        if (rockLarge != null) prefabs.Add(rockLarge);

        if (prefabs.Count == 0)
        {
            Debug.LogError("【草木】一个模型都没找到，请确认 09_Nature 目录里的文件已导入。");
            return;
        }

        var root = new GameObject("MapNature");
        Undo.RegisterCreatedObjectUndo(root, "Create Map Nature");

        int w = grid.Width;
        int h = grid.Height;
        float cell = grid.CellSize;
        float halfW = w * cell * 0.5f;
        float halfZ = h * cell * 0.5f;

        // 撒在围墙外侧 1~3 格的环形带里，随机位置 + 随机旋转 + 随机大小
        // 数量：周长 × 密度（太多会糊，太少显得空）
        int targetCount = Mathf.RoundToInt((w + h) * 2 * 0.55f);
        int spawned = 0;   // 实际生成数（不能用 targetCount 当计数器 —— 那会把目标值本身也改掉）

        for (int i = 0; i < targetCount; i++)
        {
            // 沿周长随机取一点（用"边"的方式采样，保证分布在四条边上）
            int side = Random.Range(0, 4);

            if (side == 0 || side == 1) // 南北边：沿 X 分布
            {
                float along = Random.Range(-halfW, halfW);
                float outward = Random.Range(1f, 3f) * cell;
                float z = (side == 0 ? -1f : 1f) * (halfZ + outward);
                SpawnOne(root, prefabs, new Vector3(along, 0f, z), ref spawned);
            }
            else // 东西边：沿 Z 分布
            {
                float along = Random.Range(-halfZ, halfZ);
                float outward = Random.Range(1f, 3f) * cell;
                float x = (side == 2 ? -1f : 1f) * (halfW + outward);
                SpawnOne(root, prefabs, new Vector3(x, 0f, along), ref spawned);
            }
        }

        MarkStaticRecursive(root);
        MarkDirty(root);

        Debug.Log($"【草木】已在地图外围撒了 {spawned} 个装饰（树/石头/水晶）。" +
                  "它们都在围墙外侧，不会挡住地图内的视野。请按 Ctrl+S 保存场景。");
    }

    // ===== 辅助方法 =====

    /// <summary>摆一段墙/角/门。</summary>
    static void PlaceWall(GameObject root, GameObject prefab, Vector3 pos, float yaw, ref int count)
    {
        GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, root.transform);
        go.transform.position = pos;
        go.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
        go.name = prefab.name;
        count++;
    }

    /// <summary>摆一个门。</summary>
    static void PlaceGate(GameObject root, GameObject prefab, Vector3 pos, float yaw, ref int count)
    {
        GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, root.transform);
        go.transform.position = pos;
        go.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
        go.name = "Gate";
        count++;
    }

    /// <summary>随机挑一个模型撒在指定位置（带随机旋转和缩放）。</summary>
    static void SpawnOne(GameObject root, System.Collections.Generic.List<GameObject> prefabs,
                         Vector3 pos, ref int count)
    {
        GameObject prefab = prefabs[Random.Range(0, prefabs.Count)];
        GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, root.transform);

        go.transform.position = pos;
        go.transform.rotation = Quaternion.Euler(0f, Random.Range(0f, 360f), 0f);

        // 随机大小（0.8~1.3 倍）：让同一模型看起来不那么重复
        float s = Random.Range(0.8f, 1.3f);
        go.transform.localScale = new Vector3(s, s, s);

        count++;
    }

    /// <summary>递归把所有子物体标记为 Static（启用静态合批，大幅降低 draw call）。</summary>
    static void MarkStaticRecursive(GameObject go)
    {
        go.isStatic = true;
        foreach (Transform child in go.transform)
        {
            MarkStaticRecursive(child.gameObject);
        }
    }

    /// <summary>
    /// 从 .glb 里取出可用的"模型物体"。
    /// glTFast 导入的 glb 是一个资源，里面包含网格/材质/Prefab 等多个子资源。
    /// 用 AssetDatabase.LoadAssetAtPath&lt;GameObject&gt; 拿到的是它的主资源（可直接实例化）。
    /// </summary>
    static GameObject LoadPrefab(string path)
    {
        GameObject go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        if (go == null)
        {
            Debug.LogWarning($"【边界】加载失败：{path}");
        }
        return go;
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
