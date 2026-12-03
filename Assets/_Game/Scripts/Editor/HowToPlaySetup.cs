using UnityEngine;
using UnityEditor;
using UnityEngine.SceneManagement;
using UnityEditor.SceneManagement;

/* =====================================================================
 * 玩法介绍接线 HowToPlaySetup（编辑器专用）
 * ---------------------------------------------------------------------
 * 在 MainMenu 场景里创建 HowToPlay 物体并挂上 HowToPlayPanel。
 * ===================================================================== */
public static class HowToPlaySetup
{
    const string MenuRoot = "SnakeBastion/";
    const string SceneName = "MainMenu";
    const string HostName = "HowToPlay";

    [MenuItem(MenuRoot + "54. 生成玩法介绍面板", false, 54)]
    public static void Create()
    {
        if (Application.isPlaying)
        {
            Debug.LogWarning("【玩法介绍】请先退出 Play 模式。");
            return;
        }

        string active = SceneManager.GetActiveScene().name;
        if (active != SceneName)
        {
            Debug.LogError($"【玩法介绍】当前场景是「{active}」，请先打开 {SceneName}。");
            return;
        }

        Canvas canvas = Object.FindObjectOfType<Canvas>();
        if (canvas == null)
        {
            Debug.LogError("【玩法介绍】场景里没有 Canvas。");
            return;
        }

        // 幂等：有就复用
        GameObject host = GameObject.Find(HostName);
        if (host == null)
        {
            host = new GameObject(HostName, typeof(RectTransform));
            Undo.RegisterCreatedObjectUndo(host, "创建玩法介绍面板");
        }
        host.transform.SetParent(canvas.transform, false);

        // 【必须放在最上层】它是全屏遮罩，要盖住选关卡片和标题 ✓
        host.transform.SetAsLastSibling();

        var rt = host.GetComponent<RectTransform>();
        if (rt == null) rt = host.AddComponent<RectTransform>();
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;

        // 组件（幂等）
        var panel = host.GetComponent<HowToPlayPanel>();
        if (panel == null) panel = host.AddComponent<HowToPlayPanel>();

        // 默认隐藏：脚本 Start 里会 Hide()，但编辑器里也想看到它不挡路
        host.SetActive(true);   // 保持激活，由 CanvasGroup 控制可见性

        EditorUtility.SetDirty(panel);
        EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
        Selection.activeObject = host;

        Debug.Log("【玩法介绍】完成 ✓\n" +
                  $"  · 在 Canvas 下创建了「{HostName}」，挂在最上层\n" +
                  "  · 内容包含：目标 / 操控 / 冲刺 / 驻守 / 鼠标瞄准 / 能量 / 造炮塔 / 小提示\n" +
                  "  · 默认隐藏；点「玩法介绍」按钮或代码调 Show() 显示\n" +
                  "  · 显示时点黑幕任意处、点右上角 ×、或按 Esc 都能关闭\n" +
                  "⚠️ 记得 Ctrl+S 保存 MainMenu 场景！");
    }
}
