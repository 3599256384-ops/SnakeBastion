using UnityEngine;
using UnityEditor;
using UnityEngine.SceneManagement;
using UnityEditor.SceneManagement;

/* =====================================================================
 * 瞄准光标接线 AimCursorSetup（编辑器专用）
 * ---------------------------------------------------------------------
 * 在 Main 场景里把 AimCursorController 挂到 GameSystems 上。
 *
 * 【为什么需要这个菜单】
 *   AimCursorController 是新加的组件，场景里原本不存在 ——
 *   必须手动 Add Component 才生效。用菜单可以一步完成，不用拖引用。
 * ===================================================================== */
public static class AimCursorSetup
{
    const string MenuRoot = "SnakeBastion/";
    const string HostName = "GameSystems";   // 和 BGMPlayer / TurretSystem 同一个宿主，便于查找

    [MenuItem(MenuRoot + "53. 接线瞄准光标", false, 53)]
    public static void Wire()
    {
        if (Application.isPlaying)
        {
            Debug.LogWarning("【瞄准光标】请先退出 Play 模式。");
            return;
        }

        GameObject host = GameObject.Find(HostName);
        if (host == null)
        {
            Debug.LogError($"【瞄准光标】场景里找不到「{HostName}」。请先打开 Main 场景。");
            return;
        }

        var comp = host.GetComponent<AimCursorController>();
        if (comp == null) comp = Undo.AddComponent<AimCursorController>(host);

        // 两个依赖都可以自动找，但还是显式赋值一次，方便在 Inspector 里看到
        var so = new SerializedObject(comp);

        var snakeProp = so.FindProperty("snake");
        if (snakeProp != null && snakeProp.objectReferenceValue == null)
        {
            var snake = Object.FindObjectOfType<SnakeController>();
            if (snake != null) snakeProp.objectReferenceValue = snake;
        }

        var turretProp = so.FindProperty("turrets");
        if (turretProp != null && turretProp.objectReferenceValue == null)
        {
            var ts = Object.FindObjectOfType<TurretSystem>();
            if (ts != null) turretProp.objectReferenceValue = ts;
        }

        so.ApplyModifiedProperties();

        EditorUtility.SetDirty(comp);
        EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
        Selection.activeObject = host;

        Debug.Log($"【瞄准光标】完成 ✓\n" +
                  $"  · 挂到：{host.name}\n" +
                  "  · 行为：瞄准状态（按住 Shift 的炮塔第一视角）时显示橙红圆环准星；\n" +
                  "         其余时候（第三人称 / 移动中自动锁敌 / 鼠标在 UI 上）恢复普通光标\n" +
                  "  · 判断依据：TurretSystem.IsFirstPersonView（瞄准状态）\n" +
                  "⚠️ 记得 Ctrl+S 保存场景！");
    }
}
