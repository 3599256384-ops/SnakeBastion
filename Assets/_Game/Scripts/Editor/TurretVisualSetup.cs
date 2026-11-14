using UnityEngine;
using UnityEditor;

/* =====================================================================
 * 炮台模型接线 TurretVisualSetup（编辑器专用）
 * ---------------------------------------------------------------------
 * 把 15_Turret 下的候选 glb 包成 Snake_Turret.prefab，并接到
 * SnakeController 的 turretPrefab 字段。
 *
 * 【为什么包一层 prefab】
 *   glb 根节点带导入器坐标轴修正，包一层空父物体让缩放/朝向归我们管 ✓
 *   而且换候选模型时只要重跑菜单，代码一行不用改。
 *
 * 【为什么炮台是"独立物体"而不是挂在蛇身节点下】
 *   SyncNodeModels 换角色时会 Destroy 旧 view，挂一起会被连带销毁 ✗
 *   SnakeController 用 turretViews 列表独立管理，每帧按节点位置摆放 ✓
 * ===================================================================== */
public static class TurretVisualSetup
{
    const string MenuRoot = "SnakeBastion/";
    const string ModelDir = "Assets/_Game/Models/15_Turret";
    const string PrefabPath = "Assets/_Game/Prefabs/Snake_Turret.prefab";

    // 默认用 weapon-turret；想换候选就改这里，或跑菜单 37 循环切换
    static string CurrentModel = "weapon-turret";

    // 实测 weapon-turret.glb 原始包围盒 0.51 × 0.30 × 0.62，最大边 0.62。
    // 乘 1.0 → 约 0.6，和一节蛇身(1.0)搭配比例合适；
    // 之前 0.5 会缩到 0.3，挂在蛇身上几乎看不见 ✗
    const float DefaultScale = 1.0f;

    [MenuItem(MenuRoot + "36. 生成炮台 prefab（weapon-turret）", false, 36)]
    public static void MakeDefault()
    {
        CurrentModel = "weapon-turret";
        Make(CurrentModel);
    }

    [MenuItem(MenuRoot + "37. 切换炮台候选模型（逐个试）", false, 37)]
    public static void Cycle()
    {
        // 依次轮换 4 个候选，每点一次换一个，方便在 Unity 里对比
        string[] candidates = { "weapon-turret", "weapon-cannon", "tower-round-top-a", "tower-square-top-a" };
        int idx = System.Array.IndexOf(candidates, CurrentModel);
        CurrentModel = candidates[(idx + 1) % candidates.Length];

        string path = $"{ModelDir}/{CurrentModel}.glb";
        if (AssetDatabase.LoadAssetAtPath<GameObject>(path) == null)
        {
            Debug.LogError($"【炮台】找不到 {path}，请先确认模型已导入。");
            return;
        }
        Make(CurrentModel);
    }

    // 底座模型（Kenney Tower Defense Kit, CC0）：1.0 × 0.21 × 1.0 的扁圆座
    const string BasePath = "Assets/_Game/Models/01_Turret/tower-base.glb";
    // 底座缩放：0.6 宽 → 实际 0.6 × 0.126 × 0.6。
    //   比蛇身(1.0)小、比炮台(0.51)略大，叠起来比例自然 ✓
    const float BaseScale = 0.6f;
    const float BaseHeight = 0.21f * BaseScale;   // = 0.126，炮台就坐在这个高度

    static void Make(string modelName)
    {
        string srcPath = $"{ModelDir}/{modelName}.glb";
        GameObject src = AssetDatabase.LoadAssetAtPath<GameObject>(srcPath);
        if (src == null)
        {
            Debug.LogError($"【炮台】找不到模型 {srcPath}\n" +
                           "请确认 15_Turret 下的 glb 已导入（Project 里能看到 3D 预览）。");
            return;
        }

        GameObject baseSrc = AssetDatabase.LoadAssetAtPath<GameObject>(BasePath);
        if (baseSrc == null)
        {
            Debug.LogError($"【炮台】找不到底座 {BasePath}，请确认 tower-base.glb 存在。");
            return;
        }

        GameObject existing = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        if (existing != null && Selection.activeObject == existing) Selection.activeObject = null;

        var root = new GameObject("Snake_Turret");
        root.transform.localScale = Vector3.one * DefaultScale;

        // ---- 底座：坐在蛇身表面（y=0）----
        // 【为什么要加底座】之前炮台靠 turretHeight=0.35 抬高，悬在空中 ✗
        //   现在用一个 0.126 高的实体底座把空隙填上，视觉上"炮台装在座上"✓
        GameObject baseGo = (GameObject)PrefabUtility.InstantiatePrefab(baseSrc, root.transform);
        baseGo.name = "Base";
        baseGo.transform.localPosition = Vector3.zero;
        baseGo.transform.localRotation = Quaternion.identity;
        baseGo.transform.localScale = Vector3.one * BaseScale;

        // ---- 炮台：叠在底座顶面 ----
        GameObject model = (GameObject)PrefabUtility.InstantiatePrefab(src, root.transform);
        model.name = "Model";
        model.transform.localPosition = new Vector3(0f, BaseHeight, 0f);
        model.transform.localRotation = Quaternion.identity;
        model.transform.localScale = Vector3.one;

        foreach (Collider c in root.GetComponentsInChildren<Collider>(true))
        {
            Object.DestroyImmediate(c);
        }

        GameObject saved = PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
        Object.DestroyImmediate(root);
        if (saved == null) { Debug.LogError("【炮台】prefab 保存失败。"); return; }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Selection.activeObject = null;

        Debug.Log($"【炮台】prefab 已生成 ✓  当前模型：{modelName}\n" +
                  $"  · 炮台：{srcPath}\n" +
                  $"  · 底座：{BasePath}（缩放 {BaseScale}，高 {BaseHeight:0.###}，炮台坐在顶面）\n" +
                  $"  · prefab：{PrefabPath}\n" +
                  "  · 下一步：执行菜单 38 接线；并把 SnakeController 的 Turret Height 调小到 0 附近\n" +
                  "  · 想换别的造型：点菜单 37 逐个轮换候选");
    }

    [MenuItem(MenuRoot + "38. 接线炮台到 SnakeController", false, 38)]
    public static void Wire()
    {
        SnakeController snake = Object.FindObjectOfType<SnakeController>();
        if (snake == null) { Debug.LogError("【炮台】场景里没找到 SnakeController。"); return; }

        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        if (prefab == null) { Debug.LogError("【炮台】找不到 Snake_Turret.prefab，请先执行菜单 36。"); return; }

        var so = new SerializedObject(snake);
        SerializedProperty p = so.FindProperty("turretPrefab");
        if (p == null) { Debug.LogError("【炮台】turretPrefab 字段不存在（脚本可能还没编译）。"); return; }

        p.objectReferenceValue = prefab;
        so.ApplyModifiedProperties();

        EditorUtility.SetDirty(snake);
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(
            UnityEditor.SceneManagement.EditorSceneManager.GetActiveScene());

        Debug.Log("【炮台】接线完成 ✓\n" +
                  "  · 蛇身中段被升级成炮塔时，会自动挂一个小炮台并跟着蛇身移动\n" +
                  "  · 大小在 SnakeController 的 Turret Scale 里调\n" +
                  "  · 高度在 Turret Height 里调，朝向歪了调 Turret Yaw Offset\n" +
                  "请按 Ctrl+S 保存，然后 Play。");
    }
}
