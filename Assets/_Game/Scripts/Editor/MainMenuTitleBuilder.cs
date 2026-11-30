using UnityEngine;
using UnityEngine.UI;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

/* =====================================================================
 * 主菜单标题生成 MainMenuTitleBuilder（编辑器专用）
 * ---------------------------------------------------------------------
 * 在当前场景里生成"蛇阵围城"的游戏标题（带机械/电玩风的艺术效果）。
 *
 * 【为什么标题要单独做一个脚本而不是手摆 Text】
 *   你要的效果（电玩、机械化、有艺术气息）需要**多层叠加**：
 *     主体大字 + 描边 + 外发光 + 底部阴影 + 装饰横线
 *   手摆的话要建 5~6 个 Text 节点、对齐、调颜色，非常累且容易歪 ✗
 *   脚本一次生成，参数集中在顶部几个常量，想调直接改 ✓
 *
 * 【没有美术字体怎么做出"机械感"】
 *   项目里没有现成的电玩字体，但可以用**排版手法**弥补：
 *     ① 字距拉开（字与字之间插空格）—— 这是机械/科幻标题最常用的手法
 *     ② 粗描边 + 深色内阴影 → 硬朗的立体感
 *     ③ 底部加一盏"发光条"（细长矩形，加色）→ 像机甲的能量槽
 *     ④ 整体用偏冷的钢蓝色 + 高光 → 金属质感
 *   配合黑体（CN_Bold）的方正字形，视觉上已经很"机械"了 ✓
 *
 * 【想更好的效果】以后找到真正的电玩字体（比如 "Orbitron"/"Rajdhani" 这类
 *   免费商用英文体，中文可用"站酷高端黑"），替换 font 字段即可，排版代码不用改。
 * ===================================================================== */
public static class MainMenuTitleBuilder
{
    const string MenuRoot = "SnakeBastion/";
    const string FontDir = "Assets/_Game/Fonts";
    const string TitleText = "蛇 阵 围 城";   // 字间加空格 → 拉开字距，机械感关键

    // ---- 可调参数 ----
    const int TitleFontSize = 110;              // 主标题字号（从 72 提到 110）
    // 【位置 300 → 400】往顶部移。
    //   参考：Canvas 参考分辨率 1080 高，屏幕中心是 0，上边缘是 +540。
    //   300 时标题只在中上部、还压着第 1 关卡片；400 后基本到顶部，不再遮卡片 ✓
    const float TitleY = 400f;                  // 距屏幕中心的高度
    static readonly Color TitleColor = new Color(0.88f, 0.94f, 1f);     // 偏冷白，像金属反光
    // 【描边改成紫色】深紫描边 + 青色主体 → 赛博/机械感更强，
    //   也呼应能量水晶的紫调 ✓
    static readonly Color OutlineColor = new Color(0.28f, 0.10f, 0.42f, 1f);  // 深紫描边
    // 【发光改成紫色】亮紫，比原来的青色更"能量感"
    static readonly Color GlowColor = new Color(0.75f, 0.35f, 1f, 0.55f);     // 紫色外发光
    static readonly Color ShadowColor = new Color(0f, 0f, 0f, 0.6f);

    [MenuItem(MenuRoot + "50. 生成主菜单标题（机械风）", false, 50)]
    public static void Build()
    {
        if (Application.isPlaying)
        {
            Debug.LogWarning("【标题】请先退出 Play 模式。");
            return;
        }

        // 找 Canvas
        Canvas canvas = Object.FindObjectOfType<Canvas>();
        if (canvas == null)
        {
            Debug.LogError("【标题】场景里没有 Canvas。请先建 Canvas（UI → Canvas）。");
            return;
        }

        // 幂等：删旧的标题（名叫 SNAKE_TITLE 的根节点）
        Transform old = canvas.transform.Find("SNAKE_TITLE");
        if (old != null) Object.DestroyImmediate(old.gameObject);

        // 字体：优先黑体（方正、粗壮，机械感强）
        Font font = LoadFont("CN_Bold.ttf");
        if (font == null) font = LoadFont("CN_DengBold.ttf");
        if (font == null)
        {
            Debug.LogError($"【标题】{FontDir} 里找不到中文字体。" +
                           "请先运行一次字体复制（或手动拖 ttf 进去）。");
            return;
        }

        // ---- 根节点（居中，方便整体移动/缩放）----
        var root = new GameObject("SNAKE_TITLE", typeof(RectTransform));
        root.transform.SetParent(canvas.transform, false);
        var rootRt = root.GetComponent<RectTransform>();
        rootRt.anchorMin = rootRt.anchorMax = new Vector2(0.5f, 0.5f);
        rootRt.pivot = new Vector2(0.5f, 0.5f);
        rootRt.anchoredPosition = new Vector2(0f, TitleY);
        rootRt.sizeDelta = new Vector2(1400f, 200f);

        // 【放到最上层】uGUI 的绘制顺序由 Hierarchy 顺序决定，越靠后越靠前。
        //   卡片（Card_0~5）是 LevelSelectUI 在运行时创建的，
        //   如果它们排在标题后面，就会盖住标题 ✗
        //   把标题设为最后一个子物体，保证它压在最上面 ✓
        //   （另外 LevelSelectUI 创建卡片时也会主动把卡片插到标题之前，双保险）
        root.transform.SetAsLastSibling();

        // ---- ① 外发光（最底层，比主体大一圈、青色、模糊感靠描边模拟）----
        //   为什么不用真模糊：uGUI 的 Text 没有模糊功能，要么上 Shader、要么用
        //   多层半透明描边模拟。这里用最省的做法：一个大的半透明描边层 ✓
        CreateTitleLayer(root.transform, "Glow", font,
                         TitleFontSize + 6, GlowColor,
                         new Vector2(0f, 0f), true, 6f);

        // ---- ② 底部阴影（往右下偏移，制造厚度）----
        CreateTitleLayer(root.transform, "Shadow", font,
                         TitleFontSize, ShadowColor,
                         new Vector2(5f, -6f), false, 0f);

        // ---- ③ 主体（最上层，带深色描边）----
        CreateTitleLayer(root.transform, "Main", font,
                         TitleFontSize, TitleColor,
                         Vector2.zero, true, 3f);

        // ---- ④ 底部能量槽（两条细横线，机甲感）----
        CreateBar(root.transform, "BarLeft", new Vector2(-330f, -22f), new Vector2(220f, 4f));
        CreateBar(root.transform, "BarRight", new Vector2(330f, -22f), new Vector2(220f, 4f));

        // ---- ⑤ 副标题 ----
        var sub = new GameObject("Subtitle", typeof(RectTransform));
        sub.transform.SetParent(root.transform, false);
        var subRt = sub.GetComponent<RectTransform>();
        subRt.anchorMin = subRt.anchorMax = new Vector2(0.5f, 0.5f);
        subRt.pivot = new Vector2(0.5f, 0.5f);
        subRt.anchoredPosition = new Vector2(0f, -75f);
        subRt.sizeDelta = new Vector2(900f, 40f);
        var subT = sub.AddComponent<Text>();
        subT.font = font;
        subT.fontSize = 22;
        subT.text = "S N A K E   B A S T I O N";
        // 【副标题改成紫色调】和标题的紫色描边/发光配套
        subT.color = new Color(0.78f, 0.65f, 1f, 0.9f);
        subT.alignment = TextAnchor.MiddleCenter;
        // 英文用黑体也能显示（有 ASCII 字形）

        EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
        Selection.activeObject = root;

        Debug.Log($"【标题】生成完成 ✓\n" +
                  $"  · 文字「{TitleText}」，字号 {TitleFontSize}，字体 {font.name}\n" +
                  "  · 三层叠加：青色外发光 + 底部阴影 + 深描边主体 → 机械金属感\n" +
                  "  · 底部两条能量槽 + 英文副标题\n" +
                  "想调：选中 SNAKE_TITLE 下的 Main 子物体改字号/颜色；" +
                  "或改本脚本顶部的常量重跑。\n" +
                  "⚠️ 记得 Ctrl+S 保存场景！");
    }

    /// <summary>创建一层标题文字。</summary>
    static void CreateTitleLayer(Transform parent, string name, Font font,
                                 int size, Color color, Vector2 offset,
                                 bool useOutline, float outlineWidth)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var rt = go.GetComponent<RectTransform>();
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
        rt.anchoredPosition = offset;

        var t = go.AddComponent<Text>();
        t.font = font;
        t.fontSize = size;
        t.text = TitleText;
        t.color = color;
        t.alignment = TextAnchor.MiddleCenter;
        t.fontStyle = FontStyle.Bold;
        t.horizontalOverflow = HorizontalWrapMode.Overflow;
        t.verticalOverflow = VerticalWrapMode.Overflow;

        if (useOutline)
        {
            var outline = go.AddComponent<Outline>();
            outline.effectColor = OutlineColor;
            outline.effectDistance = new Vector2(outlineWidth, -outlineWidth);
            outline.useGraphicAlpha = true;
        }
    }

    /// <summary>创建一条发光的细横线（底部能量槽）。</summary>
    static void CreateBar(Transform parent, string name, Vector2 pos, Vector2 size)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var rt = go.GetComponent<RectTransform>();
        rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = pos;
        rt.sizeDelta = size;

        var img = go.AddComponent<Image>();
        img.color = GlowColor;
        // 【注意】这里不能用 UIHelpers.RoundSpriteLarge()，那是运行时方法，
        //   在编辑器脚本里调用会创建不保存的临时贴图 → 打包后丢失 ✗
        //   所以用纯色 Image（默认白贴图），四角是直角 —— 能量槽要的就是直角硬朗感 ✓
    }

    /// <summary>加载项目里的字体资源。</summary>
    static Font LoadFont(string fileName)
    {
        string path = $"{FontDir}/{fileName}";
        return AssetDatabase.LoadAssetAtPath<Font>(path);
    }
}
