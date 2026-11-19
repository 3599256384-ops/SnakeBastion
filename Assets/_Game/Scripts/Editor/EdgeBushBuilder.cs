using System.Collections.Generic;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;

/* =====================================================================
 * 边缘密灌木 EdgeBushBuilder（编辑器专用）
 * ---------------------------------------------------------------------
 * 用途：在地图边缘（敌人出生的那一圈格）密密麻麻地摆灌木丛，
 *   让敌人看起来像是"从灌木里钻出来"的。
 *
 * 【为什么不改 NatureSceneBuilder，而是新建脚本】
 *   用户要求"在现在的场景基础上"追加 —— 现有 MapNature（2740 个物体）不能动。
 *   单独一个 root（EdgeBushes）便于：
 *     · 单独撤销 / 删除（不影响原有植被）
 *     · 单独调密度（改 count 一个数字）
 *     · 幂等重跑（先删自己的旧 root，再重建）✓
 *
 * 【为什么放在"边缘那一圈"而不是更外面】
 *   WaveManager 的敌人出生点是**地图最外圈格**（useRandomEdge = true）。
 *   所以灌木要压在"边界内外 ±1 格"这条带上，敌人才会正好从灌木里冒出来 ✓
 *   放太外面（比如边界外 3 格）敌人就改成"从灌木后面走出来"，效果不对。
 *
 * 【位置范围】minDist = -0.6 格（地图内一点）~ +1.2 格（地图外一点）
 *   这样灌木横跨边界线，把"从格子里冒出来"这件事完全遮住。
 * ===================================================================== */
public static class EdgeBushBuilder
{
    const string MenuRoot = "SnakeBastion/";
    const string RootName = "EdgeBushes";
    const string ModelDir = "Assets/_Game/Models/09_Nature/";
    const int RandomSeed = 20261118;   // 固定种子：重新生成结果一致，方便对比

    // ---- 可调参数（改这几个数就能调效果）----
    // 灌木数量：地形约 236 格
    //   600  → 每格 2.5 丛（太稀）
    //   2400 → 每格 10 丛（上一版）
    //   3200 → 每格 13.5 丛（当前值：光圈里再密一点，配合放大的尺寸）✓
    //   6000 → 每格 25 丛（试过，过头了 —— 近 9000 个物体，编辑器很卡）
    // 【性能】静态合批 + 进度条 + 生成期间关自动刷新，三重保护。
    const int BushCount = 3200;
    // 横跨边界的范围（格）：负=地图内，正=地图外
    const float MinDist = -0.6f;
    const float MaxDist = 1.2f;
    // 缩放：要和"后面的树"差不多、但比树小一点点。
    // 【实测尺寸】（glb 原始 Y 高度 × 场景缩放）：
    //   灌木 plant_bush       0.44 高、bushDetailed 0.66 高
    //   树 tree_small         1.31 × 0.9~1.4 = 1.18~1.83 高
    //   树 tree_oak           1.60 × 1.1~1.6 = 1.76~2.56 高
    //   → 目标灌木实际高度 ~1.3~1.8（比树略小）
    //   因三种灌木混排，取缩放 2.2~3.2：
    //     0.44 × 3.0 = 1.32；0.66 × 2.2 = 1.45 ✓
    const float ScaleMin = 2.2f;
    const float ScaleMax = 3.2f;

    // 灌木模型（三种混排，避免看起来是复制粘贴）
    static readonly string[] BushModels =
    {
        "plant_bush", "plant_bushSmall", "plant_bushDetailed",
    };

    [MenuItem(MenuRoot + "44. 边缘密植灌木（敌人从灌木中钻出）", false, 44)]
    public static void Build()
    {
        if (!CheckEditable()) return;

        GridManager grid = Object.FindObjectOfType<GridManager>();
        if (grid == null)
        {
            Debug.LogError("【边缘灌木】场景里没找到 GridManager，无法确定地图尺寸。");
            return;
        }

        // 幂等：先删自己的旧 root（绝不动 MapNature）
        GameObject old = GameObject.Find(RootName);
        if (old != null)
        {
            Undo.DestroyObjectImmediate(old);
            Debug.Log("【边缘灌木】已清理旧的 EdgeBushes。");
        }

        // 预加载灌木 prefab（一次加载，别在循环里反复查）
        var pool = new List<GameObject>();
        foreach (string name in BushModels)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(ModelDir + name + ".glb");
            if (prefab != null) pool.Add(prefab);
            else Debug.LogWarning($"【边缘灌木】加载失败：{name}.glb（09_Nature 里可能没有）");
        }
        if (pool.Count == 0)
        {
            Debug.LogError("【边缘灌木】一个灌木模型都没加载成功。");
            return;
        }

        var root = new GameObject(RootName);
        Undo.RegisterCreatedObjectUndo(root, "Create Edge Bushes");

        float cell = grid.CellSize;
        float halfW = grid.Width * cell * 0.5f;
        float halfZ = grid.Height * cell * 0.5f;

        Random.InitState(RandomSeed);

        // 【6000 个物体的性能处理】
        //   ① 不逐个 RegisterUndo（6000 条撤销记录会吃掉几百 MB 内存，
        //      而且没人会一步步撤销 6000 次）—— 只给 root 注册一次，
        //      要撤销就整批撤销 ✓
        //   ② 用 DisplayProgressBar 显示进度，避免用户以为 Unity 卡死 ✗
        //   ③ 生成期间关掉场景自动刷新，最后统一 Refresh 一次（省掉 6000 次重绘）
        bool autoRefresh = EditorPrefs.GetBool("kAutoRefresh", true);
        EditorPrefs.SetBool("kAutoRefresh", false);
        try
        {
            for (int i = 0; i < BushCount; i++)
            {
                if (EditorUtility.DisplayCancelableProgressBar(
                        "边缘密植灌木",
                        $"生成中 {i + 1} / {BushCount}（生成完请 Ctrl+S 保存）",
                        (float)i / BushCount))
                {
                    Debug.LogWarning("【边缘灌木】用户取消，已生成 " + i + " 丛。");
                    break;
                }

                Vector3 pos = RandomRingPoint(halfW, halfZ, cell, MinDist, MaxDist);

                GameObject prefab = pool[Random.Range(0, pool.Count)];
                GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, root.transform);

                go.transform.position = pos;
                go.transform.rotation = Quaternion.Euler(0f, Random.Range(0f, 360f), 0f);

                float s = Random.Range(ScaleMin, ScaleMax);
                go.transform.localScale = new Vector3(s, s, s);
                go.name = prefab.name;
            }
        }
        finally
        {
            EditorUtility.ClearProgressBar();
            EditorPrefs.SetBool("kAutoRefresh", autoRefresh);
        }

        MarkStaticRecursive(root);
        MarkDirty(root);

        Debug.Log($"【边缘灌木】完成：{BushCount} 丛，分布在边界 {MinDist}~{MaxDist} 格。\n" +
                  "  · 敌人出生在最外圈格，灌木横跨边界 → 看起来像从灌木里钻出来 ✓\n" +
                  "  · 独立的 EdgeBushes 节点，不影响原有 MapNature。请 Ctrl+S 保存。");
    }

    /// <summary>沿矩形环随机取点（和 NatureSceneBuilder 同款逻辑，outward 可正可负）。</summary>
    static Vector3 RandomRingPoint(float halfW, float halfZ, float cell, float minDist, float maxDist)
    {
        int side = Random.Range(0, 4);
        float outward = Random.Range(minDist, maxDist) * cell;

        float spanX = Mathf.Max(0f, halfW + outward);
        float spanZ = Mathf.Max(0f, halfZ + outward);

        switch (side)
        {
            case 0: return new Vector3(Random.Range(-spanX, spanX), 0f, -(halfZ + outward));
            case 1: return new Vector3(Random.Range(-spanX, spanX), 0f, halfZ + outward);
            case 2: return new Vector3(-(halfW + outward), 0f, Random.Range(-spanZ, spanZ));
            default: return new Vector3(halfW + outward, 0f, Random.Range(-spanZ, spanZ));
        }
    }

    static void MarkStaticRecursive(GameObject go)
    {
        go.isStatic = true;
        foreach (Transform child in go.transform) MarkStaticRecursive(child.gameObject);
    }

    static void MarkDirty(Object target)
    {
        EditorUtility.SetDirty(target);
        EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
    }

    static bool CheckEditable()
    {
        if (Application.isPlaying)
        {
            Debug.LogWarning("【边缘灌木】请先退出 Play 模式再生成。");
            return false;
        }
        return true;
    }
}
