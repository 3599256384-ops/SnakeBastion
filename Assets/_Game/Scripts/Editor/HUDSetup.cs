using UnityEngine;
using UnityEngine.UI;
using UnityEditor;

/* =====================================================================
 * 常驻 HUD 接线 HUDSetup（编辑器专用）
 * ---------------------------------------------------------------------
 * 按开发笔记 6.5 的架构"一个 UI 元素 = 一个组件"，**新建一个独立 Canvas**，
 * 把能量条 / 核心血条 / 波次提醒 / 蛇长状态四个组件挂上去并串好依赖。
 *
 * 【为什么新建 Canvas 而不是复用卡片栏的 UI_Canvas】
 *   卡片栏在 UI_Canvas 下，它有自己的层级和清理逻辑（SceneSetupTool 会删"空 Canvas"）；
 *   HUD 用独立 Canvas 职责更清晰，也避免卡片栏的清理逻辑误删 HUD。
 *   CanvasScaler 用和 UI_Canvas 相同的 1920×1080 等比缩放，保证缩放规则一致。
 *
 * 【为什么每个 UI 组件自己 Build 而不是手动摆节点】
 *   程序化生成让"接线"变成"挂组件 + 点菜单"，不用在 Hierarchy 里手摆几十个节点；
 *   改尺寸/颜色直接改组件上的序列化字段。
 * ===================================================================== */
public static class HUDSetup
{
    const string MenuRoot = "SnakeBastion/";
    const string CanvasName = "GameHUD_Canvas";

    [MenuItem(MenuRoot + "42. 新建 HUD 画布并接线（能量/血条/波次）", false, 42)]
    public static void Wire()
    {
        // 1) 找/建独立 Canvas
        Canvas canvas = FindOrCreateCanvas();

        // 2) 确保四个 UI 组件各就位（挂到 Canvas 下）
        //   每个组件的 Build() 会自己设置锚点和位置（自包含），这里只负责"挂上去"
        EnsureElement<EnergyUI>(canvas, "EnergyUI", new Vector2(1, 1), new Vector2(1, 1));
        EnsureElement<CoreHealthBarUI>(canvas, "CoreHealthBar", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
        EnsureElement<WaveNoticeUI>(canvas, "WaveNotice", new Vector2(0.5f, 1), new Vector2(0.5f, 1));
        EnsureElement<SnakeInfoUI>(canvas, "SnakeInfo", new Vector2(1, 1), new Vector2(1, 1));

        // 3) 串依赖
        EnergyManager energy = Object.FindObjectOfType<EnergyManager>();
        CoreManager core = Object.FindObjectOfType<CoreManager>();
        SnakeController snake = Object.FindObjectOfType<SnakeController>();
        WaveManager wave = Object.FindObjectOfType<WaveManager>();
        GridManager grid = Object.FindObjectOfType<GridManager>();
        Camera cam = Camera.main;

        WireRefs<EnergyUI>(canvas, new (string, Object)[] {
            ("energy", energy),
        });
        WireRefs<CoreHealthBarUI>(canvas, new (string, Object)[] {
            ("core", core), ("grid", grid), ("worldCamera", cam),
        });
        WireRefs<WaveNoticeUI>(canvas, new (string, Object)[] {
            ("waveManager", wave),
        });
        WireRefs<SnakeInfoUI>(canvas, new (string, Object)[] {
            ("snake", snake),
        });

        EditorUtility.SetDirty(canvas.gameObject);
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(
            UnityEditor.SceneManagement.EditorSceneManager.GetActiveScene());

        Debug.Log("【HUD】新建画布 + 接线完成 ✓\n" +
                  $"  · Canvas：{CanvasName}（独立，1920×1080 等比缩放）\n" +
                  "  · EnergyUI（右上角能量条）/ SnakeInfoUI（蛇长+状态）\n" +
                  "  · CoreHealthBarUI（核心头顶血条，投影）/ WaveNoticeUI（顶部波次大字）\n" +
                  "  · 旧 HUDManager 的 OnGUI 面板已默认关闭（只保留结算）\n" +
                  "请 Ctrl+S 保存，然后 Play。");
    }

    static Canvas FindOrCreateCanvas()
    {
        // 复用已有的同名 Canvas（幂等，重复点菜单不新增）
        Canvas existing = null;
        foreach (Canvas c in Object.FindObjectsOfType<Canvas>())
        {
            if (c.gameObject.name == CanvasName) { existing = c; break; }
        }
        if (existing != null) return existing;

        var go = new GameObject(CanvasName, typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        Undo.RegisterCreatedObjectUndo(go, "Create GameHUD_Canvas");
        var canvas = go.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;

        var scaler = go.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        return canvas;
    }

    static void EnsureElement<T>(Canvas canvas, string name, Vector2 anchorMin, Vector2 anchorMax)
        where T : MonoBehaviour
    {
        Transform child = canvas.transform.Find(name);
        GameObject go;
        if (child != null)
        {
            go = child.gameObject;
        }
        else
        {
            go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(canvas.transform, false);
            Undo.RegisterCreatedObjectUndo(go, $"Create {name}");
        }

        var rt = go.GetComponent<RectTransform>();
        rt.anchorMin = anchorMin;
        rt.anchorMax = anchorMax;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;

        if (go.GetComponent<T>() == null) Undo.AddComponent<T>(go);
    }

    static void WireRefs<T>(Canvas canvas, (string, Object)[] refs) where T : MonoBehaviour
    {
        T comp = canvas.GetComponentInChildren<T>(true);
        if (comp == null) return;

        var so = new SerializedObject(comp);
        foreach (var (field, value) in refs)
        {
            SerializedProperty p = so.FindProperty(field);
            if (p != null) p.objectReferenceValue = value;
            else Debug.LogWarning($"[HUD] {typeof(T).Name} 字段 {field} 不存在（脚本可能还没编译）。");
        }
        so.ApplyModifiedProperties();
        EditorUtility.SetDirty(comp);
    }
}
