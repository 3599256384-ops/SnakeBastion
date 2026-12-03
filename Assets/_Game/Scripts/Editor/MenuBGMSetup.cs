using UnityEngine;
using UnityEditor;
using UnityEngine.SceneManagement;
using UnityEditor.SceneManagement;

/* =====================================================================
 * 主菜单背景音乐 MenuBGMSetup（编辑器专用）
 * ---------------------------------------------------------------------
 * 在 MainMenu 场景里建一个 BGMPlayer，并接入选定的菜单音乐。
 *
 * 【为什么主菜单要单独一个 BGMPlayer，而不是和游戏场景共用一个】
 *   · 两个场景是独立加载的，GameSystems 只在 Main 场景里
 *   · 主菜单音乐和战斗音乐**风格完全不同**（舒缓 vs 紧张），本来就要换曲
 *   · 各自管各自的，切换场景时 音乐自然跟着换，不用写"停旧曲/播新曲"的逻辑 ✓
 *     （如果以后想"进游戏时 BGM 淡出不要突然断"，可以在切场景前调 BGMPlayer.Stop()，
 *       它有淡出，但切场景会立刻销毁对象 —— 那是另一个话题，先不做）
 *
 * 【音乐选哪首】（6 首 Mixkit 免费曲，都可商用、免署名）
 *   这些是从 Mixkit 的 ambient / cinematic 分类里挑的，命名里带 Menu_ 前缀。
 *   默认用 Menu_SecretGarden（最长 2:33、响度适中，氛围感最"神秘"，
 *   和"蛇阵围城"的基调契合）✓
 *   想换：改下面 ClipFileName 一行，重跑菜单。
 * ===================================================================== */
public static class MenuBGMSetup
{
    const string MenuRoot = "SnakeBastion/";
    const string BgmDir = "Assets/_Game/Audio/10_BGM";
    const string SceneName = "MainMenu";

    // 【默认选曲】玩家试听后选定的（Serene View，1:54，宁静氛围）
    const string ClipFileName = "Menu_SereneView.mp3";

    [MenuItem(MenuRoot + "51. 接线主菜单背景音乐", false, 51)]
    public static void Wire()
    {
        if (Application.isPlaying)
        {
            Debug.LogWarning("【主菜单BGM】请先退出 Play 模式。");
            return;
        }

        string clipPath = $"{BgmDir}/{ClipFileName}";
        var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(clipPath);
        if (clip == null)
        {
            Debug.LogError($"【主菜单BGM】找不到 {clipPath}（可能还没导入完成，等几秒再试）");
            return;
        }

        // ---- 确认当前打开的是 MainMenu 场景 ----
        string activeScene = SceneManager.GetActiveScene().name;
        if (activeScene != SceneName)
        {
            Debug.LogError($"【主菜单BGM】当前场景是「{activeScene}」，不是 {SceneName}。" +
                           "请先打开 MainMenu 场景再跑这个菜单。");
            return;
        }

        // ---- 找个宿主物体：优先叫 MenuSystems，没有就新建 ----
        // 【为什么单独建 MenuSystems 而不是挂 Canvas 上】
        //   Canvas 是 UI 层，BGM 是"场景级服务"，职责不同。
        //   以后主菜单要加别的系统（设置、存档读取）也放这个物体上，好找 ✓
        GameObject host = GameObject.Find("MenuSystems");
        if (host == null)
        {
            host = new GameObject("MenuSystems");
            Undo.RegisterCreatedObjectUndo(host, "创建主菜单系统");
        }

        // ---- BGMPlayer（幂等）----
        var player = host.GetComponent<BGMPlayer>();
        if (player == null) player = Undo.AddComponent<BGMPlayer>(host);

        // ---- 写入 clip（走 SerializedObject，编辑器下才会正确标记 dirty）----
        var so = new SerializedObject(player);
        var prop = so.FindProperty("bgmClip");
        if (prop == null)
        {
            Debug.LogError("【主菜单BGM】BGMPlayer.bgmClip 字段不存在。");
            return;
        }
        prop.objectReferenceValue = clip;
        so.ApplyModifiedProperties();

        EditorUtility.SetDirty(player);
        EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
        Selection.activeObject = host;

        Debug.Log($"【主菜单BGM】完成 ✓\n" +
                  $"  · 宿主物体：{host.name}\n" +
                  $"  · 音乐：{clip.name}（{clip.length:0:00} 分）\n" +
                  "  · 淡入淡出、循环、不被 timeScale 影响，都在 BGMPlayer 里已处理\n" +
                  "想换曲子：\n" +
                  $"  · 把下面这个常量改成别的文件名（都在 {BgmDir}/）：\n" +
                  "    Menu_SecretGarden / Menu_SereneView / Menu_BeautifulDream /\n" +
                  "    Menu_SpiritWoods / Menu_SilentDescent / Menu_Discover\n" +
                  "  · 或者直接在 Inspector 里把 MenuSystems 的 Bgm Clip 拖成别的\n" +
                  "⚠️ 记得 Ctrl+S 保存 MainMenu 场景！");
    }

    /// <summary>列出所有可用的菜单音乐（只是打印到 Console，方便挑）。</summary>
    [MenuItem(MenuRoot + "52. 列出所有菜单音乐候选", false, 52)]
    public static void ListCandidates()
    {
        var guids = AssetDatabase.FindAssets("t:AudioClip", new[] { BgmDir });
        if (guids == null || guids.Length == 0)
        {
            Debug.LogWarning($"【主菜单BGM】{BgmDir} 里没有音频文件。");
            return;
        }

        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"【主菜单BGM】{BgmDir} 下的全部音乐：");

        foreach (var g in guids)
        {
            string path = AssetDatabase.GUIDToAssetPath(g);
            var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(path);
            if (clip == null) continue;
            sb.AppendLine($"  · {System.IO.Path.GetFileName(path),-34} {clip.length:0:00.0} 秒");
        }

        Debug.Log(sb.ToString());
    }
}
