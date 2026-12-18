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
    // 面板尺寸/字号/行距的真实下限在 Build() 里用 Mathf.Max/Min 夹死 ——
    //   因为场景里存着旧值（720/24/10），会盖住这里的默认值 ✗
    [SerializeField] Vector2 panelSize = new Vector2(980f, 960f);
    [SerializeField] int titleFontSize = 52;
    [SerializeField] int bodyFontSize = 20;
    [SerializeField] float lineSpacing = 2f;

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
    //   手摆要很多个 Text 节点、逐个对坐标，改文案还得重新对齐 ✗
    //   写在这里，代码按行数自动排版，加一条只要加一行字符串 ✓
    //
    // 【排版原则：每行都要短】
    //   面板宽 980，正文可用宽度约 860。20 号中文字一行约 40 字，
    //   超过就会折行 → 行数翻倍 → 溢出面板底部 ✗
    //   所以这里刻意把每行控制在 30 字以内，并把括号里的说明写短 ✓
    static readonly string[] Lines =
    {
        "<b>目标</b>：守住中央的核心，撑过全部波次。",
        "",
        "<b>A / D</b>　　转向（自动前进，不能后退）",
        "<b>W</b>　　　　冲刺（消耗 1 能量，撞敌人可咬伤）",
        "<b>Shift</b>　　　按住：停下并进入炮塔第一视角",
        "<b>空格</b>　　　消耗防守能量，生长 1 节蛇身",
        "",
        "<b>移动中</b>　　　炮塔自动锁定近处敌人（射速较低）",
        "<b>按住 Shift</b>　鼠标悬停哪座炮塔，就进哪座的第一视角",
        "<b>第一视角</b>　　移动鼠标瞄准，按住左键连射",
        "<b>后坐力</b>　　　每发都会顶高镜头，需要往下压枪",
        "<b>鼠标右键拖动</b>　转动视角，观察战场全貌（松开自动回正）",
        "<b>滚轮</b>　　　　拉近 / 拉远镜头",
        "",
        "<b>吃能量球</b>　获得防守能量（可生长或造炮塔）",
        "<b>炮塔卡片</b>　点卡片后在下方的蛇身图上点一节建塔",
        "",
        "<b>Q / 技能卡片</b>　逆鳞·千军扫（5 能量）",
        "　　身体横扫 4 下，扫中敌人造成伤害并击飞",
        "<b>提示</b>：移动时射速 50%，按住 Shift 驻守可全速输出。",
    };

    void Awake()
    {
        Build();

        // 【初始隐藏放在 Awake 而不是 Start】
        //   暂停菜单会在运行时**动态创建**本组件（Main 场景里没有预置）。
        //   如果放在 Start：动态创建后我们立刻调 Show()，但下一帧 Start 又会 Hide()，
        //   把刚显示的面板盖掉 → 玩家看到的就是"点了没反应" ✗
        //   放在 Awake：AddComponent 返回时已经隐藏，随后外部 Show() 能正常覆盖 ✓
        if (!showOnStart) Hide();
    }

    void Start()
    {
        // 只有明确要求"启动就显示"时才主动 Show；其余情况完全由外部控制。
        if (showOnStart) Show();
    }

    /// <summary>构建面板（只建一次）。</summary>
    void Build()
    {
        // ===== 【一、独立 Canvas：保证永远盖在所有 UI 之上】=====
        // 【踩过的坑：Main 场景里玩法介绍被暂停菜单盖住】
        //   Main 场景有 UI_Canvas 和 GameHUD_Canvas 两个 Canvas。
        //   玩法介绍挂在其中一个、暂停菜单挂在另一个，
        //   而 transform.SetAsLastSibling() **只在同一个 Canvas 内有效** ——
        //   跨 Canvas 的先后顺序完全由各自的 sortingOrder 决定 ✗
        //   【修法】给自己挂一个 Canvas 并 overrideSorting + 高 sortingOrder，
        //   它就成了独立的排序层，无论挂在哪个 Canvas 下、无论谁先谁后，
        //   都稳定压在其它 UI 上面 ✓
        var ownCanvas = GetComponent<Canvas>();
        if (ownCanvas == null) ownCanvas = gameObject.AddComponent<Canvas>();
        ownCanvas.overrideSorting = true;
        ownCanvas.sortingOrder = 30000;   // 足够大：高于任何正常 UI 层

        // 【独立 Canvas 必须自带 GraphicRaycaster】
        //   否则父 Canvas 的射线检测管不到这一层，黑幕点击和 × 按钮全部失效 ✗
        if (GetComponent<UnityEngine.UI.GraphicRaycaster>() == null)
            gameObject.AddComponent<UnityEngine.UI.GraphicRaycaster>();

        // ===== 【二、强制参数下限：挡住场景里存的旧值】=====
        // 【为什么需要】Unity 的规矩是**场景序列化值优先于脚本默认值**。
        //   MainMenu.unity 里存着 panelSize 720 / bodyFontSize 24 / lineSpacing 10，
        //   把这里改成 780/22/3 也不会生效 —— 玩家看到的还是旧排版 ✗
        //   （这个坑之前倒计时颜色也踩过一次）
        //   这里用 Max/Min 夹死，保证无论场景存什么，实际效果都是新排版 ✓
        panelSize.x = Mathf.Max(panelSize.x, 980f);
        panelSize.y = Mathf.Max(panelSize.y, 960f);
        bodyFontSize = Mathf.Min(bodyFontSize, 20);
        lineSpacing = Mathf.Min(lineSpacing, 2f);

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
        // 【正文上边界 0.84 → 0.82、下边界 0.08 → 0.13】
        //   上边给标题让一点，下边给底部提示留出独立空间，互不重叠 ✓
        bRt.anchorMin = new Vector2(0.06f, 0.13f);
        bRt.anchorMax = new Vector2(0.94f, 0.82f);
        bRt.offsetMin = Vector2.zero;
        bRt.offsetMax = Vector2.zero;

        var bodyText = body.AddComponent<Text>();
        bodyText.font = UIHelpers.CJKFont();
        bodyText.fontSize = bodyFontSize;
        bodyText.color = bodyColor;
        bodyText.alignment = TextAnchor.UpperLeft;
        bodyText.supportRichText = true;
        // lineSpacing 现在直接当"额外像素"用（不再换算成倍率），
        // 避免 14 行 × 大倍率 把内容顶出面板 ✗
        bodyText.lineSpacing = 1f + lineSpacing / Mathf.Max(1, bodyFontSize);
        bodyText.horizontalOverflow = HorizontalWrapMode.Wrap;
        // 【Overflow → Truncate】兜底：万一某行还是太长折了行，
        //   内容也只会在正文区域内被裁掉，绝不会画到面板外面压住底部按钮 ✗
        //   （之前就是 Overflow 让"小提示"跑到了面板外、盖住选关卡片）
        bodyText.verticalOverflow = VerticalWrapMode.Truncate;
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
        // 【锚点下移到 0.01~0.06，字号 18 → 16】
        //   给正文让出下方空间，避免"小提示"那行和"点击任意处关闭"叠在一起 ✗
        CreateText(panel.transform, "Hint", "点击任意处或按 Esc 关闭",
                   16, new Color(0.6f, 0.65f, 0.72f), FontStyle.Normal,
                   new Vector2(0.06f, 0.01f), new Vector2(0.94f, 0.06f));
    }

    void Update()
    {
        // Esc 关闭（只在显示时生效）
        if (IsShowing && Input.GetKeyDown(KeyCode.Escape))
            Hide();
    }

    public void Show()
    {
        if (group == null) return;
        group.alpha = 1f;
        group.interactable = true;
        group.blocksRaycasts = true;
        // 【绝不用 SetActive】见 Hide() 的注释：物体一旦 inactive，
        //   FindObjectOfType 就找不到它，主菜单点按钮会"没反应" ✗
    }

    public void Hide()
    {
        if (group == null) return;
        // ===== 【只用 CanvasGroup 控制可见性，GameObject 始终保持 active】=====
        // 【踩过的坑：主菜单玩法介绍弹不出来】
        //   旧版 Hide() 里写了 gameObject.SetActive(false)。物体一加载就 inactive，
        //   而 LevelSelectUI 用 FindObjectOfType<HowToPlayPanel>() 找它 ——
        //   这个 API **不返回 inactive 物体上的组件** → 引用永远为 null → 点了没反应 ✗
        //   （Main 场景能用是因为 PauseMenu 改用了按名字 transform.Find，能找到 inactive）
        //
        //   blocksRaycasts=false 已经足够让"看不见的面板"不挡住下面的选关卡片，
        //   所以完全没必要 SetActive ✓
        group.alpha = 0f;
        group.interactable = false;
        group.blocksRaycasts = false;
    }

    public void Toggle()
    {
        if (IsShowing) Hide();
        else Show();
    }

    /// <summary>
    /// 面板当前是否正在显示。
    /// 【给 PauseMenu 用】暂停菜单的 Esc 和本面板的 Esc 会冲突 ——
    ///   当玩法介绍叠在暂停菜单之上时，Esc 应该只关闭本面板，
    ///   而不是同时把暂停菜单也切回游戏 ✗
    ///   所以暂停菜单每次要判断"玩法介绍是否开着"，开着就不响应 Esc。
    ///
    /// 【为什么用 alpha 而不是 activeSelf】见 Hide() 注释：
    ///   物体始终 active，可见性完全由 CanvasGroup.alpha 表达 ✓
    /// </summary>
    public bool IsShowing => group != null && group.alpha > 0f;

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
