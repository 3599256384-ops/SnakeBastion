using System.Collections.Generic;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;

/* =====================================================================
 * 基地视觉搭建工具 BaseBuilder（编辑器专用）
 * ---------------------------------------------------------------------
 * 用途：在 CoreManager 的 3×3 基地格子上，拼出一个"像基地"的 3D 场景。
 *
 * 【设计思路】
 *   中心放 building-c（约 2×2 格，工业厂房）当"主楼"，
 *   外圈 8 格用 SciFi 套件的零件点缀（柱子、通风口、灯、桶、电脑、箱子）。
 *
 * 【为什么中心建筑要比格子小】
 *   3×3 = 9 格，但建筑如果正好占满 3×3，会"顶到"边界，
 *   玩家看不出"这是一块基地"，反而像"地图中间放了个大方块"。
 *   用 2×2 的建筑放在中心，四周留出 1 格空隙 —— 视觉上就有了"院子/空地"，
 *   而且外圈还能摆装饰，看起来才像"一片设施" ✓
 *
 * 【为什么装饰要随机】
 *   规则排列（每格一样的东西）看起来像"阵列"，很假。
 *   随机挑模型 + 随机旋转 + 随机小偏移 → 像"真的有人在这里搭了东西" ✓
 *   但随机种子固定，保证"重新生成"结果可复现（方便对比调参）。
 * ===================================================================== */
public static class BaseBuilder
{
    const string MenuRoot = "SnakeBastion/";
    const string RootName = "BaseVisual";

    // 中心主楼：building-c（用户实测约 2×2 格）
    const string MainBuildingPath = "Assets/_Game/Models/11_Base/Industrial/building-c.glb";

    // 外圈装饰候选（SciFi 套件）
    const string SciFiDir = "Assets/_Game/Models/11_Base/SciFiBase/";
    static readonly string[] DecorNames =
    {
        "Column_Round",
        "Column_Large_Straight",
        "Prop_Barrel_Large",
        "Prop_Computer",
        "Prop_AccessPoint",
        "Prop_Vent_Small",
        "Prop_Vent_Big",
        "Prop_Light_Wide",
        "Prop_Light_Floor",
        "Prop_Crate4",
        "Prop_Chest",
        "Prop_Fan_Small",
    };

    // 固定随机种子：让"重新生成"结果可复现
    const int RandomSeed = 20261105;

    [MenuItem(MenuRoot + "21. 搭建 3×3 基地视觉", false, 21)]
    public static void BuildBase()
    {
        if (!CheckEditable()) return;

        GridManager grid = Object.FindObjectOfType<GridManager>();
        CoreManager core = Object.FindObjectOfType<CoreManager>();
        if (grid == null || core == null)
        {
            Debug.LogError("【基地】场景里需要同时有 GridManager 和 CoreManager。");
            return;
        }

        // 幂等：先删旧的
        GameObject old = GameObject.Find(RootName);
        if (old != null)
        {
            if (!EditorUtility.DisplayDialog("蛇阵围城",
                "已经搭建过基地视觉了。\n要重新搭建吗？（旧的会被删除）", "重新搭建", "取消"))
            {
                return;
            }
            Undo.DestroyObjectImmediate(old);
        }

        // ---- 加载主楼 ----
        GameObject mainBuilding = AssetDatabase.LoadAssetAtPath<GameObject>(MainBuildingPath);
        if (mainBuilding == null)
        {
            Debug.LogError($"【基地】找不到主楼模型：{MainBuildingPath}");
            return;
        }

        // ---- 加载装饰（缺的跳过，不报错）----
        var decorPrefabs = new List<GameObject>();
        foreach (string name in DecorNames)
        {
            GameObject p = AssetDatabase.LoadAssetAtPath<GameObject>(SciFiDir + name + ".fbx");
            if (p != null) decorPrefabs.Add(p);
            else Debug.LogWarning($"【基地】跳过缺失的装饰模型：{name}.fbx");
        }

        if (decorPrefabs.Count == 0)
        {
            Debug.LogError("【基地】一个装饰模型都没加载到，请确认 SciFiBase 目录已导入。");
            return;
        }

        // ---- 创建根节点 ----
        var root = new GameObject(RootName);
        Undo.RegisterCreatedObjectUndo(root, "Create Base Visual");

        float cell = grid.CellSize;
        Vector2Int center = core.CoreGrid;

        // 基地中心的世界坐标
        Vector3 centerWorld = grid.GridToWorld(center);

        Random.InitState(RandomSeed);

        int count = 0;

        // ============================================================
        // ① 中心主楼：building-c（约 2×2 格）
        // ============================================================
        {
            GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(mainBuilding, root.transform);
            go.name = "MainBuilding";

            // 位置：基地正中心，底面贴地
            go.transform.position = centerWorld;
            go.transform.rotation = Quaternion.Euler(0f, 0f, 0f);

            // 【缩放】用户实测 building-c 约 2×2 格，这里不再额外缩放
            // （如果想微调，改这里的 baseScale 即可）
            const float baseScale = 1f;
            go.transform.localScale = Vector3.one * baseScale;

            // 让它"站在地上"：把包围盒的最低点对齐到 y = 0
            AlignBottomToGround(go);

            count++;
        }

        // ============================================================
        // ② 外圈装饰：遍历基地的 9 格里、除中心外的 8 格
        // ============================================================
        // 【命名注意】循环变量不能叫 cell —— 外层的 `float cell` 是"格子尺寸"，
        //   两者含义完全不同（一个是大小，一个是坐标）。重名会直接编译失败 ✗
        IReadOnlyList<Vector2Int> cells = core.OccupiedCells;
        foreach (Vector2Int cellPos in cells)
        {
            if (cellPos == center) continue;   // 中心已经被主楼占了

            Vector3 cellCenter = grid.GridToWorld(cellPos);

            // 每格摆 1~2 个装饰（随机）
            int n = Random.Range(1, 3);
            for (int i = 0; i < n; i++)
            {
                GameObject prefab = decorPrefabs[Random.Range(0, decorPrefabs.Count)];
                GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, root.transform);
                go.name = prefab.name;

                // 位置：格心 + 随机小偏移（避免整齐得像阵列）
                // jitter 是"世界单位"，所以用 float cell（格子尺寸）来算
                float jitter = cell * 0.22f;
                go.transform.position = new Vector3(
                    cellCenter.x + Random.Range(-jitter, jitter),
                    0f,
                    cellCenter.z + Random.Range(-jitter, jitter));

                // 随机朝向
                go.transform.rotation = Quaternion.Euler(0f, Random.Range(0f, 360f), 0f);

                // 缩放：让装饰"不抢主楼的戏"，统一缩到格子的 60%~90%
                float s = Random.Range(0.6f, 0.9f);
                go.transform.localScale = Vector3.one * s;

                AlignBottomToGround(go);
                count++;
            }
        }

        // ============================================================
        // ③ 四角加高柱：让基地有"围合感"
        // ============================================================
        GameObject columnPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(SciFiDir + "Column_Astra.fbx");
        if (columnPrefab != null)
        {
            // 基地四角的世界坐标（外扩半格，正好在角落）
            float half = (core.BaseSize - 1) * 0.5f * cell;
            float offset = half + cell * 0.5f;

            Vector2Int[] corners = new Vector2Int[]
            {
                new Vector2Int(-1, -1), new Vector2Int(1, -1),
                new Vector2Int(1, 1),   new Vector2Int(-1, 1),
            };

            foreach (Vector2Int sign in corners)
            {
                GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(columnPrefab, root.transform);
                go.name = "CornerColumn";
                go.transform.position = new Vector3(
                    centerWorld.x + sign.x * offset,
                    0f,
                    centerWorld.z + sign.y * offset);
                go.transform.rotation = Quaternion.Euler(0f, Random.Range(0f, 360f), 0f);
                go.transform.localScale = Vector3.one * 0.9f;

                AlignBottomToGround(go);
                count++;
            }
        }

        MarkDirty(root);

        Debug.Log($"【基地】已搭建完成：主楼 building-c + {count - 1} 个装饰/柱子。" +
                  $"基地中心格 = ({center.x}, {center.y})，尺寸 {core.BaseSize}×{core.BaseSize}。" +
                  "请按 Ctrl+S 保存场景。");
    }

    /// <summary>
    /// 把一个物体"放到地上"：算出它的包围盒最低点，整体上移，让最低点正好在 y = 0。
    ///
    /// 【为什么必须做】
    ///   不同模型的"轴心"位置不一样：有的在底面，有的在中心，有的在某个奇怪的位置。
    ///   如果直接摆在 y = 0，有的模型会"陷进地里一半"，有的会"浮在空中" ✗
    ///   用包围盒对齐是最稳的做法 —— 不管轴心在哪，看起来都是"站在地上" ✓
    /// </summary>
    static void AlignBottomToGround(GameObject go)
    {
        Renderer[] renderers = go.GetComponentsInChildren<Renderer>();
        if (renderers.Length == 0) return;

        // 合并所有渲染器的世界包围盒
        Bounds bounds = renderers[0].bounds;
        for (int i = 1; i < renderers.Length; i++)
        {
            bounds.Encapsulate(renderers[i].bounds);
        }

        // bounds.min.y 是"当前世界坐标下最低点"。
        // 想让它落到 y = 0，就把物体整体下移 bounds.min.y。
        // 【注意】必须用**世界坐标位移**（position），不能用 localPosition ——
        //   因为父节点（BaseVisual）在原点，两者数值恰好相同，但语义不同；
        //   以后如果父节点挪了位置，用 localPosition 就会算错 ✗
        go.transform.position -= new Vector3(0f, bounds.min.y, 0f);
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
