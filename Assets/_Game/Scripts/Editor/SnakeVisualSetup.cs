using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;

/* =====================================================================
 * 机械蛇接线工具 SnakeVisualSetup（编辑器专用）
 * ---------------------------------------------------------------------
 * 把平口切好的 头/身/尾 prefab 自动接到场景里 SnakeController 的字段上，
 * 省得手动拖 4 个引用（还容易漏）。
 *
 * 【为什么单独一个菜单】
 *   接线是"配置"，不是"生成"。模型和脚本分开管理：
 *   · SnakeFlatCut 负责切模型（菜单 27）
 *   · 本工具负责把模型接进逻辑（菜单 29）
 *   · 以后换模型，重跑本菜单即可，不用动 SnakeController ✓
 * ===================================================================== */
public static class SnakeVisualSetup
{
    const string MenuRoot = "SnakeBastion/";
    const string PrefabDir = "Assets/_Game/Prefabs";

    [MenuItem(MenuRoot + "29. 接线机械蛇模型（头/身/尾 → SnakeController）", false, 29)]
    public static void Wire()
    {
        SnakeController snake = Object.FindObjectOfType<SnakeController>();
        if (snake == null)
        {
            Debug.LogError("【接线】场景里没找到 SnakeController。");
            return;
        }

        GameObject head = AssetDatabase.LoadAssetAtPath<GameObject>($"{PrefabDir}/Snake_Flat_Head.prefab");
        GameObject body = AssetDatabase.LoadAssetAtPath<GameObject>($"{PrefabDir}/Snake_Flat_Body.prefab");
        GameObject tail = AssetDatabase.LoadAssetAtPath<GameObject>($"{PrefabDir}/Snake_Flat_Tail.prefab");

        if (head == null || body == null || tail == null)
        {
            Debug.LogError("【接线】三个平口 prefab 不齐，请先执行菜单 27 切分。\n" +
                           $"  Head: {(head != null ? "✓" : "✗")}  " +
                           $"Body: {(body != null ? "✓" : "✗")}  " +
                           $"Tail: {(tail != null ? "✓" : "✗")}");
            return;
        }

        var so = new SerializedObject(snake);
        SetRef(so, "headPrefab", head);
        SetRef(so, "bodyPrefab", body);
        SetRef(so, "tailPrefab", tail);
        SetBool(so, "useModelNodes", true);
        so.ApplyModifiedProperties();

        EditorUtility.SetDirty(snake);
        EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());

        Debug.Log("【接线】完成 ✓\n" +
                  "  · Head → Snake_Flat_Head\n" +
                  "  · Body → Snake_Flat_Body\n" +
                  "  · Tail → Snake_Flat_Tail\n" +
                  "  · useModelNodes = true（关掉即可回退到旧方块）\n" +
                  "请按 Ctrl+S 保存，然后 Play 看效果。\n" +
                  "如果朝向不对，调 SnakeController 的 Model Forward Offset；\n" +
                  "如果整体偏高/偏低，调 Model View Height。");
    }

    [MenuItem(MenuRoot + "30. 回退到旧方块蛇（关闭机械蛇模型）", false, 30)]
    public static void Unwire()
    {
        SnakeController snake = Object.FindObjectOfType<SnakeController>();
        if (snake == null) { Debug.LogError("【回退】场景里没找到 SnakeController。"); return; }

        var so = new SerializedObject(snake);
        SetBool(so, "useModelNodes", false);
        so.ApplyModifiedProperties();

        EditorUtility.SetDirty(snake);
        EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
        Debug.Log("【回退】已关闭机械蛇模型，重新 Play 会变回纯色方块。Ctrl+S 保存。");
    }

    static void SetRef(SerializedObject so, string field, Object value)
    {
        SerializedProperty p = so.FindProperty(field);
        if (p != null) p.objectReferenceValue = value;
        else Debug.LogWarning($"【接线】SnakeController 里没有字段 {field}（脚本可能还没编译）。");
    }

    static void SetBool(SerializedObject so, string field, bool value)
    {
        SerializedProperty p = so.FindProperty(field);
        if (p != null) p.boolValue = value;
    }
}
