using UnityEngine;
using UnityEngine.UI;

/* =====================================================================
 * 玩法介绍面板 HowToPlayPanel
 * ---------------------------------------------------------------------
 * 主菜单里的一块"可开关的说明面板"：列出游戏的操控、目标、机制。
 *
 * 【为什么做成"同一个场景里的可开关面板"，而不是单独一个场景】
 *   · 单独场景要多一次 LoadScene、要加进 Build Settings，还多一份 Canvas 要维护 ✗
 *   · 同场景开关面板：立刻显示/隐藏，无加载延迟，实现也简单 ✓
 *   · 这只是几段说明文字，不需要独立场景那套开销 ✓
 *
 * 【为什么不用 ScrollRect】
 *   现在的内容量是"一屏能放下"的（5~6 条说明）。
 *   加 ScrollRect 会引入 Viewport / Content / Mask 三层嵌套，
 *   对这种固定文案是过度设计 ✗
 *   以后说明变长了再加，改起来也就是包一层 ScrollRect。
 *
 * 【怎么用】
 *   1. 场景里建一个空 GameObject（建议叫 HowToPlay，放在 Canvas 下）
 *   2. 挂这个组件
 *   3. 它会在 Start 时把所有内容画出来，并默认隐藏
 *   4. 调用 Show() / Hide() / Toggle() 控制显示
 * ===================================================================== */
public class HowToPlayPanel : MonoBehaviour
{
    [Header("尺寸")]
    [SerializeField] Vector2 panelSize = new Vector2(980f, 720f);
    [SerializeField] int titleFontSize = 52;
    [SerializeField] int bodyFontSize = 24;
    [SerializeField] float lineSpacing = 10f;

    [Header("配色")]
    [SerializeField] Color panelColor = new Color(0.06f, 0.09f, 0.13f, 0.96f);
    [SerializeField] Color titleColor = new Color(0.75f, 0.85f, 1f);
    [SerializeField] Color bodyColor = new Color(0.88f, 0.9f, 0.94f);
    [SerializeField] Color keyColor = new Color(1f, 0.82f, 0.42f);   // 按键高亮色

    [Header("启动时显示")]
    [SerializeField] bool showOnStart = false;

    CanvasGroup group;
    RectTransform root;

    // ---- 说明内容 ----
    // 【为什么写成常量数组而不是一个个摆 Text】
    //   6 条说明手摆要 6 个 Text 节点、逐个对坐标，改文案还得重新对齐 ✗
    //   写在这里，代码按行数自动排版，加一条只要加一行字符串 ✓
    static readonly string[] Lines =
    {
        "<b>目标</b>：守住中央的核心，撑过全部波次的敌人。",
        "",
        "<b>A / D</b>　转向（蛇会自动前进，不能后退）",
        "<b>W</b>　　　冲刺（消耗 1 能量，冲刺时撞敌人可以咬伤它）",
        "<b>Shift</b>　　驻守（按住停止前进，身体保持弯曲；炮塔射速全开）",
        "",
        "<b>鼠标左键</b>　按住连射（所有炮塔朝鼠标方向开火）",
        "<b>鼠标移动</b>　瞄准（蛇身上有炮塔时，光标变成准星）",
        "",
        "<b>吃能量球</b>　身体变长，能量增加",
        "<b>点炮塔卡片</b>　再点蛇身中段，就能把那一节升级成炮塔",
        "",
        "<b>小提示</b>：移动时炮塔射速只有 35%，想全力输出就按住 Shift 驻守。",
    };

    void Awake()
    {
        Build();
    }

    void Start()
    {
        if (showOnStart) Show();
        else Hide();
    }

    /// <summary>构建面板（只建一次）。</summary>
    void Build()
    {
        root = GetComponent<RectTransform>();
        if (root == null) root = gameObject.AddComponent<RectTransform>();

        // 铺满屏幕，作为居中容器
        root.anchorMin = Vector2.zero;
        root.anchorMax = Vector2.one;
        root.offsetMin = Vector2.zero;
        root.offsetMax = Vector2.zero;

        group = GetComponent<CanvasGroup>();
        if (group == null) group = gameObject.AddComponent<CanvasGroup>();

        // ---- 半透明黑幕（点击它也能关闭）----
        var bg = new GameObject("Backdrop", typeof(RectTransform));
        bg.transform.SetParent(transform, false);
        var bgRt = bg.GetComponent<RectTransform>();
        bgRt.anchorMin = Vector2.zero;
        bgRt.anchorMax = Vector2.one;
        bgRt.offsetMin = Vector2.zero;
        bgRt.offsetMax = Vector2.zero;
        var bgImg = bg.AddComponent<Image>();
        bgImg.color = new Color(0f, 0f, 0f, 0.72f);
        // 点黑幕关闭
        var bgBtn = bg.AddComponent<Button>();
        bgBtn.transition = Selectable.Transition.None;
        bgBtn.onClick.AddListener(Hide);

        // ---- 面板本体 ----
        var panel = new GameObject("Panel", typeof(RectTransform));
        panel.transform.SetParent(transform, false);
        var pRt = panel.GetComponent<RectTransform>();
        pRt.anchorMin = pRt.anchorMax = new Vector2(0.5f, 0.5f);
        pRt.pivot = new Vector2(0.5f, 0.5f);
        pRt.sizeDelta = panelSize;
        var pImg = panel.AddComponent<Image>();
        pImg.color = panelColor;

        // ---- 标题 ----
        CreateText(panel.transform, "Title", "玩 法 介 绍",
                   titleFontSize, titleColor, FontStyle.Bold,
                   new Vector2(0.06f, 0.86f), new Vector2(0.94f, 0.97f));

        // ---- 正文（自动按行排）----
        // 【为什么用"一个 Text 装多行"而不是每行一个 Text】
        //   行数和行高都不一样（有空行、有标题行），
        //   用单个 Text + rich text 让 Unity 自己排版最简单 ✓
        //   代价是无法给每行单独上色 —— 但 rich text 的 <b> 已经够区分重点了。
        var body = new GameObject("Body", typeof(RectTransform));
        body.transform.SetParent(panel.transform, false);
        var bRt = body.GetComponent<RectTransform>();
        bRt.anchorMin = new Vector2(0.06f, 0.08f);
        bRt.anchorMax = new Vector2(0.94f, 0.84f);
        bRt.offsetMin = Vector2.zero;
        bRt.offsetMax = Vector2.zero;

        var bodyText = body.AddComponent<Text>();
        bodyText.font = UIHelpers.CJKFont();
        bodyText.fontSize = bodyFontSize;
        bodyText.color = bodyColor;
        bodyText.alignment = TextAnchor.UpperLeft;
        bodyText.supportRichText = true;
        bodyText.lineSpacing = lineSpacing / Mathf.Max(1, bodyFontSize) + 1f;
        bodyText.horizontalOverflow = HorizontalWrapMode.Wrap;
        bodyText.verticalOverflow = VerticalWrapMode.Overflow;
        bodyText.text = string.Join("\n", Lines);

        // ---- 关闭按钮（右上角）----
        var close = new GameObject("Close", typeof(RectTransform));
        close.transform.SetParent(panel.transform, false);
        var cRt = close.GetComponent<RectTransform>();
        cRt.anchorMin = cRt.anchorMax = new Vector2(1f, 1f);
        cRt.pivot = new Vector2(1f, 1f);
        cRt.anchoredPosition = new Vector2(-16f, -16f);
        cRt.sizeDelta = new Vector2(48f, 48f);

        var cImg = close.AddComponent<Image>();
        cImg.color = new Color(0.75f, 0.25f, 0.25f, 0.9f);
        var cBtn = close.AddComponent<Button>();
        cBtn.targetGraphic = cImg;
        cBtn.onClick.AddListener(Hide);

        CreateText(close.transform, "X", "×", 34, Color.white, FontStyle.Bold,
                   new Vector2(0f, 0f), new Vector2(1f, 1f));

        // ---- 底部提示 ----
        CreateText(panel.transform, "Hint", "点击任意处或按 Esc 关闭",
                   18, new Color(0.6f, 0.65f, 0.72f), FontStyle.Normal,
                   new Vector2(0.06f, 0.02f), new Vector2(0.94f, 0.07f));
    }

    void Update()
    {
        // Esc 关闭（只在显示时生效）
        if (group != null && group.alpha > 0f && Input.GetKeyDown(KeyCode.Escape))
            Hide();
    }

    public void Show()
    {
        if (group == null) return;
        group.alpha = 1f;
        group.interactable = true;
        group.blocksRaycasts = true;
        // 【为什么用 SetActive 而不是只调 alpha】
        //   只调 alpha 时面板仍在接收点击，会挡住下面的选关卡片 ✗
        //   同时关掉 blocksRaycasts 也能达到目的，但 SetActive 更彻底、性能也更好 ✓
        gameObject.SetActive(true);
    }

    public void Hide()
    {
        if (group == null) return;
        group.alpha = 0f;
        group.interactable = false;
        group.blocksRaycasts = false;
        gameObject.SetActive(false);
    }

    public void Toggle()
    {
        if (gameObject.activeSelf) Hide();
        else Show();
    }

    /// <summary>创建一段铺满指定锚点区域的文字（辅助方法）。</summary>
    void CreateText(Transform parent, string name, string content,
                    int size, Color color, FontStyle style,
                    Vector2 anchorMin, Vector2 anchorMax)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var rt = go.GetComponent<RectTransform>();
        rt.anchorMin = anchorMin;
        rt.anchorMax = anchorMax;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;

        var t = go.AddComponent<Text>();
        t.font = UIHelpers.CJKFont();
        t.fontSize = size;
        t.color = color;
        t.alignment = TextAnchor.MiddleCenter;
        t.fontStyle = style;
        t.supportRichText = true;
        t.text = content;
        t.horizontalOverflow = HorizontalWrapMode.Wrap;
        t.verticalOverflow = VerticalWrapMode.Overflow;
    }
}
