using UnityEngine;
using UnityEditor;

/* =====================================================================
 * 冲刺音效接线 DashAudioSetup（编辑器专用）
 * ---------------------------------------------------------------------
 * 把 Kenney SciFi Sounds（CC0）里的 thrusterFire_000.ogg 接到
 * AudioManager.dashClip 字段上。
 *
 * 【为什么用编辑器脚本而不是直接改场景 YAML】
 *   dashClip 是新字段，场景里存着旧数据（没有这个字段）。
 *   用 SerializedObject 写入 + MarkSceneDirty 是 Unity 官方推荐做法，
 *   比手改 YAML 安全（不会破坏 fileID / 引用关系）✓
 *
 * 【为什么选 thrusterFire 而不是 laser/forceField】
 *   thrusterFire = 推进器点火，"咻——"的持续喷射感，最贴合"冲刺" ✓
 *   laserLarge   = 激光扫过，偏"攻击"语义
 *   forceField   = 能量场，偏"防御"语义
 * ===================================================================== */
public static class DashAudioSetup
{
    const string MenuRoot = "SnakeBastion/";
    // 【换用响尾蛇 rattle 音效】（玩家要求：像响尾蛇的"咔哒咔哒"沙铃声）
    //   Mixkit 免费可商用（Mixkit License）。
    //     Rattle_327  = snake 页面的响尾蛇音（1.4 秒）← 默认，最贴合 ✓
    //     Rattle_2642 = Rattle toy shaking（14 秒，偏长）
    //     Rattle_1848 = Spinning rattle noise（34 秒，太长）
    //   另外之前的 whoosh 候选（Dash_1485/3005/1491）也都保留，可在 Inspector 切换。
    const string ClipPath = "Assets/_Game/Audio/08_Dash/Rattle_327.mp3";

    [MenuItem(MenuRoot + "43. 接线冲刺音效（响尾蛇 rattle）", false, 43)]
    public static void Wire()
    {
        // 清选中：避免 SerializedObjectNotCreatableException / Inspector NRE
        if (Selection.activeObject != null &&
            AssetDatabase.GetAssetPath(Selection.activeObject) == ClipPath)
            Selection.activeObject = null;

        var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(ClipPath);
        if (clip == null)
        {
            Debug.LogError($"【冲刺音效】找不到 {ClipPath}");
            return;
        }

        var manager = Object.FindObjectOfType<AudioManager>();
        if (manager == null)
        {
            Debug.LogError("【冲刺音效】场景里找不到 AudioManager。");
            return;
        }

        if (Selection.activeObject == manager) Selection.activeObject = null;

        var so = new SerializedObject(manager);
        var prop = so.FindProperty("dashClip");
        if (prop == null)
        {
            Debug.LogError("【冲刺音效】AudioManager.dashClip 字段不存在（脚本可能还没编译）。");
            return;
        }

        prop.objectReferenceValue = clip;
        so.ApplyModifiedProperties();

        EditorUtility.SetDirty(manager);
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(
            UnityEditor.SceneManagement.EditorSceneManager.GetActiveScene());

        Debug.Log($"【冲刺音效】接线完成 ✓\n" +
                  $"  · clip：{ClipPath}（Kenney SciFi Sounds，CC0）\n" +
                  $"  · AudioManager.dashClip ← {clip.name}\n" +
                  $"  · 播放时 pitch = 1.9（把 2.5 秒原音压到 ~1.3 秒，更贴合 0.6 秒冲刺）\n" +
                  "请 Ctrl+S 保存，然后 Play 按 W 试听。");
    }
}
