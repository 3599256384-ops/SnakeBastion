using UnityEngine;
using UnityEditor;
using UnityEngine.SceneManagement;
using UnityEditor.SceneManagement;

/* =====================================================================
 * 暂停菜单接线 PauseMenuSetup（编辑器专用）
 * ---------------------------------------------------------------------
 * 在 Main 场景的 GameHUD_Canvas 下创建 PauseMenu 物体并挂上组件。
 * ===================================================================== */
public static class PauseMenuSetup
{
    const string MenuRoot = "SnakeBastion/";
    const string SceneName = "Main";
    const string HostName = "PauseMenu";
    const string CanvasName = "GameHUD_Canvas";

    [MenuItem(MenuRoot + "55. 生成暂停菜单（Esc）", false, 55)]
    public static void Create()
    {
        if (Application.isPlaying)
        {
            Debug.LogWarning("【暂停菜单】请先退出 Play 模式。");
            return;
        }

        string active = SceneManager.GetActiveScene().name;
        if (active != SceneName)
        {
            Debug.LogError($"【暂停菜单】当前场景是「{active}」，请先打开 {SceneName} 场景。");
            return;
        }

        // 找 GameHUD_Canvas（HUD 都在它下面）
        GameObject canvas = GameObject.Find(CanvasName);
        if (canvas == null)
        {
            // 兜底：找任意 Canvas
            Canvas any = Object.FindObjectOfType<Canvas>();
            if (any != null) canvas = any.gameObject;
        }
        if (canvas == null)
        {
            Debug.LogError("【暂停菜单】场景里没有 Canvas，无法创建。");
            return;
        }

        // 幂等
        GameObject host = GameObject.Find(HostName);
        if (host == null)
        {
            host = new GameObject(HostName, typeof(RectTransform));
            Undo.RegisterCreatedObjectUndo(host, "创建暂停菜单");
        }
        host.transform.SetParent(canvas.transform, false);

        // 【放到最上层】暂停时要盖住 HUD（能量条、卡片等）✓
        host.transform.SetAsLastSibling();

        var rt = host.GetComponent<RectTransform>();
        if (rt == null) rt = host.AddComponent<RectTransform>();
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;

        var menu = host.GetComponent<PauseMenu>();
        if (menu == null) menu = host.AddComponent<PauseMenu>();

        EditorUtility.SetDirty(menu);
        EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
        Selection.activeObject = host;

        Debug.Log("【暂停菜单】完成 ✓\n" +
                  $"  · 在「{canvas.name}」下创建了「{HostName}」（最上层）\n" +
                  "  · 游戏中按 Esc 弹出：继续游戏 / 重新开始 / 返回主菜单\n" +
                  "  · 暂停会 Time.timeScale = 0（蛇、敌人、炮塔、波次全部停住）\n" +
                  "  · 再按 Esc 或点「继续游戏」恢复\n" +
                  "  · 与结算界面互斥：结算后 Esc 归 HUDManager（回主菜单）\n" +
                  "⚠️ 记得 Ctrl+S 保存 Main 场景！");
    }
}
