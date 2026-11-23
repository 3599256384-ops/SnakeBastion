using UnityEngine;
using UnityEditor;

/* =====================================================================
 * 背景音乐接线 BGMSetup（编辑器专用）
 * ---------------------------------------------------------------------
 * 把 BGMPlayer 挂到 GameSystems 上，并接入默认的 SLOW MOTION (CASTLE. Remix)。
 * 其它 5 首候选在 Assets/_Game/Audio/10_BGM/，可在 Inspector 里切换。
 *
 * 【为什么默认是 SLOW MOTION】玩家指定的曲子（从 B站 BV1XdNs6zEkG 提取音频）。
 *   ⚠️ 授权：这是 Jonah Marais 的商业发行歌曲，有版权！
 *   玩家确认"只用于本地/答辩演示，不商用发布"。CREDITS 已标注。
 *   若要商用发布，必须换成 10_BGM 里的 Mixkit 免费音乐。
 *
 * 【为什么不自动加到 AudioManager】
 *   BGMPlayer 是独立 MonoBehaviour，职责单一；挂 GameSystems 上即可。
 * ===================================================================== */
public static class BGMSetup
{
    const string MenuRoot = "SnakeBastion/";
    // 玩家指定的曲子
    // 【为什么是 .mp3 而不是 .m4a】Unity 不支持 m4a/aac（只支持 wav/mp3/ogg/aiff）。
    //   原始下载是 m4a，已用 ffmpeg 转成 192k mp3，时长 3:06 保持原样 ✓
    const string ClipPath = "Assets/_Game/Audio/10_BGM/SLOW_MOTION_CASTLE_Remix.mp3";

    [MenuItem(MenuRoot + "46. 接线背景音乐（BGMPlayer）", false, 46)]
    public static void Wire()
    {
        if (Selection.activeObject != null &&
            AssetDatabase.GetAssetPath(Selection.activeObject) == ClipPath)
            Selection.activeObject = null;

        var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(ClipPath);
        if (clip == null)
        {
            Debug.LogError($"【BGM】找不到 {ClipPath}（可能还没导入完成）");
            return;
        }

        // 找宿主：优先 GameSystems，找不到就建一个
        GameObject host = GameObject.Find("GameSystems");
        if (host == null)
        {
            host = new GameObject("GameSystems");
            Undo.RegisterCreatedObjectUndo(host, "Create GameSystems");
        }

        if (Selection.activeObject == host) Selection.activeObject = null;

        // 幂等：已有 BGMPlayer 就复用
        BGMPlayer player = host.GetComponent<BGMPlayer>();
        if (player == null) player = Undo.AddComponent<BGMPlayer>(host);

        var so = new SerializedObject(player);
        var prop = so.FindProperty("bgmClip");
        if (prop == null)
        {
            Debug.LogError("【BGM】BGMPlayer.bgmClip 字段不存在（脚本可能没编译）。");
            return;
        }
        prop.objectReferenceValue = clip;
        so.ApplyModifiedProperties();

        EditorUtility.SetDirty(player);
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(
            UnityEditor.SceneManagement.EditorSceneManager.GetActiveScene());

        Debug.Log($"【BGM】接线完成 ✓\n" +
                  $"  · BGMPlayer 挂在 {host.name}\n" +
                  $"  · 默认音乐：{ClipPath}\n" +
                  "  · 其它 4 首在 Assets/_Game/Audio/10_BGM/，\n" +
                  "    Inspector 里拖到 Bgm Clip 字段即可切换试听。\n" +
                  "  · 音量默认 0.25（不盖过音效），可在 Inspector 调。\n" +
                  "请 Ctrl+S 保存。");
    }
}
