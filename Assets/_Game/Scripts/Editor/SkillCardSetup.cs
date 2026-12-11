using UnityEngine;
using UnityEditor;
using UnityEngine.SceneManagement;
using UnityEditor.SceneManagement;

/* =====================================================================
 * 技能卡片栏接线 SkillCardSetup（编辑器专用）
 * ---------------------------------------------------------------------
 * 在 Main 场景的 GameHUD_Canvas 下创建 SkillCardBar（右下角）。
 *
 * 【为什么用菜单而不是直接改场景 YAML】
 *   手写 YAML 容易出错（fileID 冲突、字段顺序、组件引用），
 *   而且 Unity 打开时会重新序列化整个场景（之前吃过这个亏）。
 *   走编辑器 API 让 Unity 自己创建，最可靠 ✓
 * ===================================================================== */
public static class SkillCardSetup
{
    const string MenuRoot = "SnakeBastion/";
    const string SceneName = "Main";
    const string HostName = "SkillCardBar";
    const string CanvasName = "GameHUD_Canvas";

    [MenuItem(MenuRoot + "57. 生成技能卡片栏（右下角）", false, 57)]
    public static void Create()
    {
        if (Application.isPlaying)
        {
            Debug.LogWarning("【技能卡片】请先退出 Play 模式。");
            return;
        }

        string active = SceneManager.GetActiveScene().name;
        if (active != SceneName)
        {
            Debug.LogError($"【技能卡片】当前场景是「{active}」，请先打开 {SceneName} 场景。");
            return;
        }

        GameObject canvas = GameObject.Find(CanvasName);
        if (canvas == null)
        {
            var any = Object.FindObjectOfType<Canvas>();
            if (any != null) canvas = any.gameObject;
        }
        if (canvas == null)
        {
            Debug.LogError("【技能卡片】场景里没有 Canvas。");
            return;
        }

        // 幂等：已存在就复用
        GameObject host = GameObject.Find(HostName);
        bool created = false;
        if (host == null)
        {
            host = new GameObject(HostName, typeof(RectTransform));
            Undo.RegisterCreatedObjectUndo(host, "创建技能卡片栏");
            created = true;
        }

        if (host.transform.parent != canvas.transform)
            host.transform.SetParent(canvas.transform, false);

        // 【铺满 Canvas】卡片栏自己用右下角锚点定位，容器必须铺满
        var rt = host.GetComponent<RectTransform>();
        if (rt == null) rt = host.AddComponent<RectTransform>();
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;

        var bar = host.GetComponent<SkillCardBar>();
        if (bar == null) bar = host.AddComponent<SkillCardBar>();

        // ---- 串引用 ----
        var so = new SerializedObject(bar);

        var energyProp = so.FindProperty("energy");
        if (energyProp != null && energyProp.objectReferenceValue == null)
        {
            var e = Object.FindObjectOfType<EnergyManager>();
            if (e != null) energyProp.objectReferenceValue = e;
        }

        var whipProp = so.FindProperty("tailWhip");
        if (whipProp != null && whipProp.objectReferenceValue == null)
        {
            var w = Object.FindObjectOfType<TailWhipSkill>();
            if (w != null) whipProp.objectReferenceValue = w;
        }

        // ---- 【确保卡片列表里有"逆鳞·千军扫"】----
        // 【为什么这里要写】场景里序列化的 cards 会覆盖脚本默认值，
        //   如果是老场景（列表为空或旧标题），卡片就显示不对 ✗
        var cardsProp = so.FindProperty("cards");
        if (cardsProp != null)
        {
            bool needFix = cardsProp.arraySize == 0;
            if (!needFix)
            {
                var first = cardsProp.GetArrayElementAtIndex(0);
                var titleProp = first.FindPropertyRelative("title");
                // 标题为空或还是旧的"甩尾"→ 需要更新
                if (titleProp == null || string.IsNullOrEmpty(titleProp.stringValue)
                    || titleProp.stringValue == "甩尾")
                    needFix = true;
            }

            if (needFix)
            {
                cardsProp.arraySize = 1;
                var c0 = cardsProp.GetArrayElementAtIndex(0);
                c0.FindPropertyRelative("title").stringValue = "逆鳞·千军扫";
                c0.FindPropertyRelative("subtitle").stringValue = "5 能量";
                c0.FindPropertyRelative("keyHint").stringValue = "Q";
                c0.FindPropertyRelative("accent").colorValue = new Color(0.55f, 0.85f, 1f);
                c0.FindPropertyRelative("cost").intValue = 5;
                var iconRel = c0.FindPropertyRelative("icon");
                if (iconRel != null) iconRel.objectReferenceValue = null;
            }
        }

        so.ApplyModifiedProperties();

        EditorUtility.SetDirty(bar);
        EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
        Selection.activeObject = host;

        Debug.Log("【技能卡片】完成 ✓\n" +
                  $"  · {(created ? "新建" : "已存在，已更新")}：{HostName}（挂在 {canvas.name} 下）\n" +
                  "  · 位置：屏幕右下角\n" +
                  "  · 卡片：「逆鳞·千军扫」5 能量 · Q\n" +
                  "  · 状态：可用亮蓝 / 能量不足变灰 / 释放中显示「释放中…」\n" +
                  "  · 图标：自动从 Resources/Icons/Skill_TailWhip.png 加载（跑过菜单 58 即可）\n" +
                  "⚠️ 记得 Ctrl+S 保存 Main 场景！");
    }
}
