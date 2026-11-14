using UnityEngine;
using UnityEditor;

/* =====================================================================
 * 蛇关节预制体生成器 SnakeJointPrefabMaker（编辑器专用）
 * ---------------------------------------------------------------------
 * 把 pipe_straight.glb 包成一个"关节 prefab"，尺寸按美术调好的值固定下来。
 *
 * 【为什么要包一层 prefab，不直接用 glb】
 *   · glb 资源本身不能保存"缩放/旋转"这类场景信息（它只是模型数据）
 *   · 包成 prefab 后，缩放可以持久保存，SnakeController 里 Instantiate 即可用 ✓
 *   · 以后想换关节模型，只要重做这个 prefab，代码一行不用改 ✓
 *
 * 【为什么用父物体包一层，而不是直接改 glb 根节点的缩放】
 *   glb 的根节点带导入器的坐标轴修正（Sketchfab/Kenney 常见），
 *   直接改根节点缩放会和那个修正矩阵相乘，结果难以预期 ✗
 *   包一层空父物体，缩放设在父物体上，glb 作为子物体原样保留 → 干净可控 ✓
 * ===================================================================== */
public static class SnakeJointPrefabMaker
{
    const string MenuRoot = "SnakeBastion/";
    const string SourcePath = "Assets/_Game/Models/13_Joint/pipe_straight.glb";
    const string PrefabPath = "Assets/_Game/Prefabs/Snake_Joint.prefab";

    // 关节尺寸：Z 是 pipe_straight 的长轴（管道方向，模型原始长度 1.0）。
    //
    // 【为什么要拉到接近一整节】
    //   关节放在"两节中点"，bodySpacing = 1.2（两节中心距离）。
    //   之前 Z=0.45 只盖住中间一小段，两端各空 0.375 → 蛇身按血量缩小时就镂空 ✗
    //   现在 Z=1.25 ≈ 节距 1.2 + 一点重叠，相邻关节首尾相接成一条连续脊柱，
    //   不管蛇身怎么缩，中间始终有一根"骨头"连着 ✓
    //
    // 【为什么不是越长越好】转弯时关节是直的，太长会在弯道外侧戳出蛇身 ✗
    //   1.25 是"盖满 + 略重叠"的平衡值；急弯露得多时再微增到 1.35。
    // 【X/Y 保持细】0.32 让它是"骨"而不是"柱"，不会显得比蛇身还粗。
    static readonly Vector3 JointScale = new Vector3(0.32f, 0.32f, 1.25f);

    // 关节离地高度（美术调到 0.2）
    const float JointHeight = 0.2f;

    [MenuItem(MenuRoot + "31. 生成蛇关节预制体（pipe_straight）", false, 31)]
    public static void Make()
    {
        GameObject src = AssetDatabase.LoadAssetAtPath<GameObject>(SourcePath);
        if (src == null)
        {
            Debug.LogError($"【关节】找不到模型：{SourcePath}\n" +
                           "请确认 pipe_straight.glb 已导入（Project 里能看到 3D 预览）。");
            return;
        }

        // 【不要 DeleteAsset 再重建】（踩过的坑）
        //   如果这个 prefab 此刻正在 Inspector 里被查看/选中，
        //   DeleteAsset 会让 Inspector 的 SerializedObject 瞬间失效，报：
        //     SerializedObjectNotCreatableException / GameObjectInspector.OnDisable NRE
        //   正确做法：先从当前选择里移除，然后让 SaveAsPrefabAsset **原地覆盖**
        //   —— 覆盖会保留资源 GUID，场景里已有的引用也不会断 ✓
        if (Selection.activeObject == AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath))
        {
            Selection.activeObject = null;
        }

        // ---- 根节点：承载缩放 ----
        var root = new GameObject("Snake_Joint");
        root.transform.localScale = JointScale;

        // ---- 子物体：模型本体 ----
        // 用 InstantiatePrefab 保留和 glb 资源的关联（而不是 Instantiate 复制一份网格）
        GameObject model = (GameObject)PrefabUtility.InstantiatePrefab(src, root.transform);
        model.name = "Model";
        model.transform.localPosition = Vector3.zero;
        model.transform.localRotation = Quaternion.identity;
        model.transform.localScale = Vector3.one;   // 模型本身不缩放，缩放交给根节点

        // ---- 去掉碰撞体 ----
        // 关节只是视觉零件，不该参与物理（项目规则：不用物理碰撞）
        foreach (Collider c in root.GetComponentsInChildren<Collider>(true))
        {
            Object.DestroyImmediate(c);
        }

        // ---- 存成 prefab（原地覆盖，保留 GUID）----
        GameObject saved = PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
        Object.DestroyImmediate(root);

        if (saved == null)
        {
            Debug.LogError("【关节】prefab 保存失败。");
            return;
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        // 让 Inspector 重新加载新内容（否则它显示的还是旧数据）
        Selection.activeObject = null;
        EditorUtility.SetDirty(saved);

        Debug.Log($"【关节】prefab 已生成：{PrefabPath}\n" +
                  "  · 缩放 (0.32, 0.32, 1.25) 已写进 prefab：Z≈节距，连成一整根蛇骨\n" +
                  "  · 高度 0.2 在 SnakeController 的 Joint Height 里调\n" +
                  "  · 下一步：执行菜单 32 把它接到蛇身上");
    }

    [MenuItem(MenuRoot + "32. 接线关节到蛇身", false, 32)]
    public static void Wire()
    {
        SnakeController snake = Object.FindObjectOfType<SnakeController>();
        if (snake == null)
        {
            Debug.LogError("【关节】场景里没找到 SnakeController。");
            return;
        }

        GameObject jointPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        if (jointPrefab == null)
        {
            Debug.LogError("【关节】找不到 Snake_Joint.prefab，请先执行菜单 31。");
            return;
        }

        var so = new SerializedObject(snake);
        SetBool(so, "useJoints", true);
        SetRef(so, "jointPrefab", jointPrefab);
        SetFloat(so, "jointHeight", JointHeight);
        so.ApplyModifiedProperties();

        EditorUtility.SetDirty(snake);
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(
            UnityEditor.SceneManagement.EditorSceneManager.GetActiveScene());

        Debug.Log("【关节】接线完成 ✓\n" +
                  "  · Use Joints = true\n" +
                  "  · Joint Prefab = Snake_Joint\n" +
                  $"  · Joint Height = {JointHeight}\n" +
                  "请按 Ctrl+S 保存，然后 Play 看效果。");
    }

    static void SetBool(SerializedObject so, string f, bool v)
    {
        SerializedProperty p = so.FindProperty(f);
        if (p != null) p.boolValue = v;
        else Debug.LogWarning($"【关节】字段 {f} 不存在（脚本可能还没编译）。");
    }

    static void SetFloat(SerializedObject so, string f, float v)
    {
        SerializedProperty p = so.FindProperty(f);
        if (p != null) p.floatValue = v;
        else Debug.LogWarning($"【关节】字段 {f} 不存在。");
    }

    static void SetRef(SerializedObject so, string f, Object v)
    {
        SerializedProperty p = so.FindProperty(f);
        if (p != null) p.objectReferenceValue = v;
        else Debug.LogWarning($"【关节】字段 {f} 不存在。");
    }
}
