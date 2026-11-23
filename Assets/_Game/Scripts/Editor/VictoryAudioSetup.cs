using UnityEngine;
using UnityEditor;

/* =====================================================================
 * 胜利音效接线 VictoryAudioSetup（编辑器专用）
 * ---------------------------------------------------------------------
 * 把 Victory_2013.mp3（短 jingle，2.8 秒）接到 AudioManager.victoryClip。
 * 其它 9 个候选也导入了项目，可在 Inspector 里直接切换试听。
 *
 * 【为什么默认选 2013】
 *   打赢时的胜利音不需要太长 —— 2.8 秒的 jingle 刚好，
 *   10 秒的人群欢呼会拖慢"结算 → 重开"的节奏 ✓
 * ===================================================================== */
public static class VictoryAudioSetup
{
    const string MenuRoot = "SnakeBastion/";
    const string ClipPath = "Assets/_Game/Audio/09_Victory/Victory_2013.mp3";

    [MenuItem(MenuRoot + "45. 接线胜利音效（Victory_2013）", false, 45)]
    public static void Wire()
    {
        if (Selection.activeObject != null &&
            AssetDatabase.GetAssetPath(Selection.activeObject) == ClipPath)
            Selection.activeObject = null;

        var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(ClipPath);
        if (clip == null)
        {
            Debug.LogError($"【胜利音效】找不到 {ClipPath}（可能还没导入完成）");
            return;
        }

        var manager = Object.FindObjectOfType<AudioManager>();
        if (manager == null)
        {
            Debug.LogError("【胜利音效】场景里找不到 AudioManager。");
            return;
        }

        if (Selection.activeObject == manager) Selection.activeObject = null;

        var so = new SerializedObject(manager);
        var prop = so.FindProperty("victoryClip");
        if (prop == null)
        {
            Debug.LogError("【胜利音效】AudioManager.victoryClip 字段不存在。");
            return;
        }

        prop.objectReferenceValue = clip;
        so.ApplyModifiedProperties();

        EditorUtility.SetDirty(manager);
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(
            UnityEditor.SceneManagement.EditorSceneManager.GetActiveScene());

        Debug.Log($"【胜利音效】接线完成 ✓\n" +
                  $"  · {ClipPath}\n" +
                  "  · 其它 9 个候选在 Assets/_Game/Audio/09_Victory/，\n" +
                  "    在 AudioManager 的 Victory Clip 字段拖不同文件即可试听切换。\n" +
                  "请 Ctrl+S 保存。");
    }
}
