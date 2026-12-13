using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/* =====================================================================
 * 炮塔卡片栏 TurretCardBar（PvZ 式底部炮塔选择栏）
 * ---------------------------------------------------------------------
 * 职责：屏幕底部一排"炮塔卡片"，玩家点卡片 → 进入建造待命 → 点蛇身中段建造。
 *
 * 【为什么要有这一栏】（取代 E 键）
 *   原来的交互是"按 E 进入待命 → 点蛇身 → 建造"，问题：
 *     1. 新手不知道有 E 键（没有任何提示）
 *     2. 看不到"要花多少能量"（只能靠记忆）
 *     3. 以后想加"火焰塔/冰塔"就得再加一个键，键盘会不够用
 *   改成卡片后：价格、图标、可用状态全部可视化，加新炮塔只要加一张卡。
 *
 * 【设计：卡片 = 一个"炮塔类型"的入口】
 *   每张卡对应一种炮塔（现在只有一种）。以后扩展时：
 *     · 在 cards 列表里加一项
 *     · 填上对应的 Prefab / 图标
 *     · 不用改任何布局代码（卡片会自动排开、居中）
 *
 * 【图标怎么做】（给以后扩展留的路）
 *   CardConfig 里有 icon 字段，三种填法：
 *     1. 留空 → 用强调色画一个纯色块（现在的默认表现，够用）
 *     2. 填 Sprite → 直接显示这张图片（最简单）
 *     3. 填 Prefab + 用 RenderTexture 渲染成图（最好看，但要额外做）
 *   现在先用第 1 种，等有炮塔模型了再升级成第 2/3 种，**不用改代码结构**。
 * ===================================================================== */
public class TurretCardBar : MonoBehaviour
{
    /// <summary>一张炮塔卡片的配置。</summary>
    [Serializable]
    public class CardConfig
    {
        public string title = "炮塔";              // 卡片标题
        public string subtitle = "3 能量";         // 副标题（价格）
        public Color accent = new Color(1f, 0.85f, 0.3f); // 强调色（图标底色/边框）

        [Tooltip("卡片图标。留空 = 用强调色画一个纯色块（占位）。")]
        public Sprite icon;

        [Tooltip("以后放炮塔预制体，用于生成缩略图。现在留空即可。")]
        public GameObject turretPrefab;

        [Tooltip("这座塔的建造花费（能量）。会显示在副标题里，也用于判断能不能点。")]
        public int cost = 3;
    }

    [Header("依赖")]
    [SerializeField] SnakeController snake;      // 卡片点击后通知它进入待命
    [SerializeField] EnergyManager energy;       // 读能量值，用于"变灰"判断

    [Header("卡片配置（加新炮塔就在这里加一项）")]
    [SerializeField] List<CardConfig> cards = new List<CardConfig>
    {
        new CardConfig { title = "普通炮塔", subtitle = "3 能量", accent = new Color(1f, 0.85f, 0.3f), cost = 3 },
    };

    [Header("布局（PvZ 式一排栏）")]
    // 卡片尺寸：从 150 缩到 120，底部占屏更少，不挡战斗视野
    [SerializeField] float cardWidth = 120f;
    [SerializeField] float cardHeight = 120f;
    [SerializeField] float cardSpacing = 8f;
    [SerializeField] float bottomMargin = 16f;
    // 左对齐（true）还是居中（false）：玩家要求靠左下角，不再居中
    [SerializeField] bool alignLeft = true;
    // 左对齐时距屏幕左边缘多少像素
    [SerializeField] float leftMargin = 16f;

    [Header("栏背景")]
    // 整排卡片的底板：给一个深色横条，让卡片"坐在"上面，而不是浮在画面上。
    [SerializeField] bool showBarBackground = true;
    [SerializeField] Color barBackgroundColor = new Color(0.06f, 0.07f, 0.1f, 0.85f);
    [SerializeField] float barPadding = 12f;      // 底板比卡片大出多少
    [SerializeField] float barHeightExtra = 0f;   // 底板额外高度（想让栏更高就加）

    [Header("颜色")]
    [SerializeField] Color normalColor = new Color(0.16f, 0.19f, 0.26f, 0.95f);
    [SerializeField] Color selectedColor = new Color(0.28f, 0.52f, 0.38f, 1f);
    [SerializeField] Color disabledColor = new Color(0.1f, 0.1f, 0.12f, 0.6f);
    [SerializeField] Color textColor = new Color(0.95f, 0.95f, 0.95f);
    [SerializeField] Color disabledTextColor = new Color(0.42f, 0.42f, 0.42f);

    // 顶部强调色条（黄条）：玩家要求去掉，默认关。
    // 【为什么保留创建代码而不是全删】万一以后想加回装饰，把 showAccentBar 打开即可 ✓
    [SerializeField] bool showAccentBar = false;

    // —— 运行时 ——
    readonly List<Image> cardImages = new List<Image>();   // 卡片根节点（按钮点击区，透明）
    readonly List<Image> cardFills = new List<Image>();    // 卡片可见底色（边框内缩后填充）
    readonly List<Text> titleTexts = new List<Text>();
    readonly List<Text> subtitleTexts = new List<Text>();
    readonly List<Image> iconImages = new List<Image>();
    readonly List<Image> accentBars = new List<Image>();

    GameObject barBackground;          // 底板（可关）
    int selectedIndex = -1;            // 当前选中的卡片（-1 = 没选）
    int lastEnergy = int.MinValue;     // 上一帧能量，用于"只在变化时刷新"
    TurretBuildPanel buildPanel;       // 蛇身选节面板（第一次点卡片时动态创建）

    void Start()
    {
        if (snake == null) snake = FindObjectOfType<SnakeController>();
        if (energy == null) energy = FindObjectOfType<EnergyManager>();

        BuildBar();
        RefreshCardStates();
    }

    void Update()
    {
        // 能量变化时才刷新"可用/变灰"（能量不变就没必要每帧遍历）
        if (energy != null && energy.DefenseEnergy != lastEnergy)
        {
            RefreshCardStates();
        }

        // 卡片高亮要跟随 SnakeController —— 建造完成 / 点空地取消时同步熄灭
        if (snake != null && selectedIndex >= 0 && !snake.IsTurretEditMode)
        {
            selectedIndex = -1;
            HideBuildPanel();   // 待命态被外部取消时，选节面板也要一起收起
            RefreshCardStates();
        }

        // 右键 = 取消建造（右键是"转视角"，但在建造态下更应该优先响应"取消"）
        if (selectedIndex >= 0 && Input.GetMouseButtonDown(1))
        {
            selectedIndex = -1;
            if (snake != null) snake.ExitTurretEditFromUI();
            HideBuildPanel();
            RefreshCardStates();
        }
    }

    /// <summary>
    /// 创建整排卡片（程序化生成，不需要手动摆 UI 节点）。
    ///
    /// 结构：
    ///   BarBackground (Image)          ← 底板，一整条深色横条
    ///   ├── Card_0 (Image + Button)
    ///   │    ├── AccentBar (Image)     ← 顶部强调色条
    ///   │    ├── Icon (Image)          ← 图标区（现在用纯色块占位）
    ///   │    ├── Title (Text)
    ///   │    └── Subtitle (Text)
    ///   └── Card_1 ...
    /// </summary>
    void BuildBar()
    {
        // 清掉旧内容（重进 Play / 热重载可能残留）
        for (int i = transform.childCount - 1; i >= 0; i--)
        {
            Destroy(transform.GetChild(i).gameObject);
        }
        cardImages.Clear();
        cardFills.Clear();
        titleTexts.Clear();
        subtitleTexts.Clear();
        iconImages.Clear();
        accentBars.Clear();

        if (cards.Count == 0) return;

        // ---- 整排的宽度：卡片总宽 + 间距 ----
        float totalWidth = cards.Count * cardWidth + (cards.Count - 1) * cardSpacing;
        // 【左对齐】锚点放左边(0,0)，第一张卡从 leftMargin 开始；
        //   居中时锚点放中间(0.5,0)，startX 从 -半宽 开始。
        float anchorX = alignLeft ? 0f : 0.5f;
        float baseX = alignLeft ? leftMargin + cardWidth * 0.5f : -totalWidth * 0.5f + cardWidth * 0.5f;
        float startX = baseX;

        // ---- 底板：一整条深色横条，让卡片有"卡槽"的感觉 ----
        if (showBarBackground)
        {
            barBackground = new GameObject("BarBackground", typeof(RectTransform), typeof(Image));
            barBackground.transform.SetParent(transform, false);

            var bgRt = barBackground.GetComponent<RectTransform>();
            bgRt.anchorMin = new Vector2(anchorX, 0f);
            bgRt.anchorMax = new Vector2(anchorX, 0f);
            bgRt.pivot = new Vector2(0.5f, 0f);
            bgRt.anchoredPosition = new Vector2(
                alignLeft ? leftMargin + totalWidth * 0.5f : 0f,
                bottomMargin - barPadding);
            bgRt.sizeDelta = new Vector2(totalWidth + barPadding * 2f,
                                         cardHeight + barPadding * 2f + barHeightExtra);

            var bgImg = barBackground.GetComponent<Image>();
            bgImg.color = barBackgroundColor;
            // 底板放在最底层：SetAsFirstSibling 保证卡片画在它上面
            barBackground.transform.SetAsFirstSibling();
        }

        // ---- 逐张卡片 ----
        for (int i = 0; i < cards.Count; i++)
        {
            CardConfig cfg = cards[i];
            int index = i;   // 闭包捕获：必须用局部变量，否则所有按钮都会拿到最后一个下标

            // 卡片根节点
            var cardGO = new GameObject($"Card_{cfg.title}", typeof(RectTransform), typeof(Image));
            cardGO.transform.SetParent(transform, false);

            var rt = cardGO.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(anchorX, 0f);
            rt.anchorMax = new Vector2(anchorX, 0f);
            rt.pivot = new Vector2(0.5f, 0f);
            rt.anchoredPosition = new Vector2(startX + i * (cardWidth + cardSpacing), bottomMargin);
            rt.sizeDelta = new Vector2(cardWidth, cardHeight);

            var bg = cardGO.GetComponent<Image>();
            bg.color = normalColor;
            cardImages.Add(bg);

            // 顶部强调色条（黄条）：默认关，玩家要求去掉；想加回就把 showAccentBar 打开
            if (showAccentBar)
            {
                var accentGO = new GameObject("Accent", typeof(RectTransform), typeof(Image));
                accentGO.transform.SetParent(cardGO.transform, false);
                var accentRt = accentGO.GetComponent<RectTransform>();
                accentRt.anchorMin = new Vector2(0f, 1f);
                accentRt.anchorMax = new Vector2(1f, 1f);
                accentRt.pivot = new Vector2(0.5f, 1f);
                accentRt.anchoredPosition = Vector2.zero;
                accentRt.sizeDelta = new Vector2(0f, 6f);
                var accentImg = accentGO.GetComponent<Image>();
                accentImg.color = cfg.accent;
                accentBars.Add(accentImg);
            }

            // ---- 边框：一圈细亮线，让卡片从深色底板里"浮"出来 ----
            // 为什么加：纯色块在深色背景上边界模糊，加一圈边框立刻有"卡槽"的实体感。
            var borderGO = new GameObject("Border", typeof(RectTransform), typeof(Image));
            borderGO.transform.SetParent(cardGO.transform, false);
            var borderRt = borderGO.GetComponent<RectTransform>();
            borderRt.anchorMin = Vector2.zero;
            borderRt.anchorMax = Vector2.one;
            borderRt.offsetMin = Vector2.zero;
            borderRt.offsetMax = Vector2.zero;
            var borderImg = borderGO.GetComponent<Image>();
            // 用半透明白做边框色，不可用时由 RefreshCardStates 调暗
            borderImg.color = new Color(1f, 1f, 1f, 0.18f);
            // 边框用"内缩的镂空"效果：把它放在最底层，卡片背景稍微内缩一点
            // （这里简化处理：边框作为一层半透明覆盖，只在外圈可见 —— 见下面的 Fill 节点）
            borderGO.transform.SetAsFirstSibling();

            // ---- 内容底色：比边框略小一圈，盖住边框中间，只留下外圈细线 ----
            var fillGO = new GameObject("Fill", typeof(RectTransform), typeof(Image));
            fillGO.transform.SetParent(cardGO.transform, false);
            var fillRt = fillGO.GetComponent<RectTransform>();
            fillRt.anchorMin = Vector2.zero;
            fillRt.anchorMax = Vector2.one;
            fillRt.offsetMin = new Vector2(2f, 2f);   // 内缩 2 像素 → 露出 2 像素的边框
            fillRt.offsetMax = new Vector2(-2f, -2f);
            var fillImg = fillGO.GetComponent<Image>();
            fillImg.color = normalColor;
            // 卡片自身的 Image 变成透明（只当按钮的点击区域），可见颜色交给 Fill
            bg.color = new Color(0f, 0f, 0f, 0f);
            fillGO.transform.SetSiblingIndex(1);       // 在边框之上、其它元素之下
            cardFills.Add(fillImg);

            // 图标区：有 icon 就显示图片，没有就用强调色画一个方块占位
            var iconGO = new GameObject("Icon", typeof(RectTransform), typeof(Image));
            iconGO.transform.SetParent(cardGO.transform, false);
            var iconRt = iconGO.GetComponent<RectTransform>();
            iconRt.anchorMin = new Vector2(0.5f, 0.42f);
            iconRt.anchorMax = new Vector2(0.5f, 0.42f);
            iconRt.pivot = new Vector2(0.5f, 0.5f);
            iconRt.anchoredPosition = new Vector2(0f, 12f);
            iconRt.sizeDelta = new Vector2(cardWidth * 0.52f, cardWidth * 0.52f);
            var iconImg = iconGO.GetComponent<Image>();

            if (cfg.icon != null)
            {
                iconImg.sprite = cfg.icon;
                iconImg.color = Color.white;        // 有图就原色显示
                iconImg.preserveAspect = true;      // 保持比例，不变形
            }
            else
            {
                // 占位：用强调色画一个方块（以后有炮塔模型了就填 icon）
                iconImg.color = new Color(cfg.accent.r * 0.85f, cfg.accent.g * 0.85f, cfg.accent.b * 0.85f, 1f);
            }
            iconImages.Add(iconImg);

            // 标题
            var titleGO = new GameObject("Title", typeof(RectTransform), typeof(Text));
            titleGO.transform.SetParent(cardGO.transform, false);
            var titleRt = titleGO.GetComponent<RectTransform>();
            titleRt.anchorMin = new Vector2(0f, 0.24f);
            titleRt.anchorMax = new Vector2(1f, 0.42f);
            titleRt.offsetMin = new Vector2(6f, 0f);
            titleRt.offsetMax = new Vector2(-6f, 0f);
            var title = titleGO.GetComponent<Text>();
            title.text = cfg.title;
            title.font = GetFont();
            title.fontSize = 24;
            title.fontStyle = FontStyle.Bold;
            title.alignment = TextAnchor.MiddleCenter;
            title.color = textColor;
            title.horizontalOverflow = HorizontalWrapMode.Overflow;
            titleTexts.Add(title);

            // 副标题（价格）
            var subGO = new GameObject("Subtitle", typeof(RectTransform), typeof(Text));
            subGO.transform.SetParent(cardGO.transform, false);
            var subRt = subGO.GetComponent<RectTransform>();
            subRt.anchorMin = new Vector2(0f, 0.02f);
            subRt.anchorMax = new Vector2(1f, 0.24f);
            subRt.offsetMin = new Vector2(6f, 2f);
            subRt.offsetMax = new Vector2(-6f, 0f);
            var sub = subGO.GetComponent<Text>();
            sub.text = cfg.subtitle;
            sub.font = GetFont();
            sub.fontSize = 18;
            sub.alignment = TextAnchor.MiddleCenter;
            sub.color = textColor;
            sub.horizontalOverflow = HorizontalWrapMode.Overflow;
            subtitleTexts.Add(sub);

            // 点击
            var btn = cardGO.AddComponent<Button>();
            // targetGraphic 指向可见的 Fill（不是透明的根节点）：
            // Button 的"按下/悬停变色"效果作用在 targetGraphic 上，指向透明节点就看不到反馈。
            btn.targetGraphic = fillImg;
            btn.onClick.AddListener(() => OnCardClicked(index));
        }
    }

    /// <summary>
    /// 点卡片：弹出"蛇身选节面板"，玩家在面板上点某一节建塔。再点一次同一张 = 取消。
    ///
    /// 【为什么改成面板选节，而不是点场景里的蛇身】
    ///   相机改成第三人称背后视角后，蛇身离镜头很近、节与节互相遮挡，
    ///   用鼠标点场景里的某一节几乎点不准（想建第 3 节、结果点到第 5 节）✗
    ///   改成"在 UI 上摆一排节、点哪个就是哪个" —— 精确、直观、不受相机影响 ✓
    /// </summary>
    void OnCardClicked(int index)
    {
        if (snake == null || index < 0 || index >= cards.Count) return;

        // 再点一次已选中的卡片 → 取消
        if (selectedIndex == index)
        {
            selectedIndex = -1;
            snake.ExitTurretEditFromUI();
            HideBuildPanel();
            RefreshCardStates();
            return;
        }

        // 能量不够：不进入待命（卡片本身已经是灰的，这里是双保险）
        if (!CanAfford(cards[index])) return;

        selectedIndex = index;
        snake.EnterTurretEditFromUI();
        // 【顺序很重要】先创建面板，再隐藏卡片。
        //   反过来的话，SetBarVisible(false) 遍历子物体时面板还不存在，
        //   等面板建出来就已经是"卡片隐藏"状态，恢复时找不到它 → 面板残留/卡片不回来 ✗
        ShowBuildPanel();
        RefreshCardStates();
    }

    /// <summary>显示蛇身选节面板（没有就动态建一个）。</summary>
    void ShowBuildPanel()
    {
        if (buildPanel == null)
        {
            // 【挂在哪里很重要】
            //   面板用"左下角锚点 + 距左边/下边 leftMargin/bottomMargin"定位，
            //   这要求它的父物体 rect 覆盖整个屏幕。
            //   卡片栏自己通常是一个铺满 Canvas 的空容器（它的卡片是用锚点定位的子物体），
            //   所以挂在 transform 下面，坐标就和卡片对齐了 ✓
            //   （挂到 Canvas 的直接子物体也能工作，但如果 Canvas 有缩放/偏移就会偏）
            var go = new GameObject("TurretBuildPanel", typeof(RectTransform));
            go.transform.SetParent(transform, false);

            // 先把容器铺满父级，再让面板自己在左下角定位
            var rt = go.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            buildPanel = go.AddComponent<TurretBuildPanel>();
        }
        buildPanel.Show();
    }

    void HideBuildPanel()
    {
        if (buildPanel != null) buildPanel.Hide();
    }

    /// <summary>
    /// 供 TurretBuildPanel 回调：玩家已经在面板上建好塔了。
    /// 这里负责"退出待命态 + 卡片恢复未选中"。
    /// </summary>
    public void OnTurretBuiltFromPanel()
    {
        selectedIndex = -1;
        if (snake != null) snake.ExitTurretEditFromUI();
        HideBuildPanel();
        RefreshCardStates();
    }

    /// <summary>供 TurretBuildPanel 回调：玩家右键取消了选节。</summary>
    public void OnTurretBuildCancelled()
    {
        selectedIndex = -1;
        if (snake != null) snake.ExitTurretEditFromUI();
        RefreshCardStates();
    }

    /// <summary>
    /// 显示 / 隐藏整排卡片（含底板），但**不影响选节面板**。
    ///
    /// 【为什么不用 CanvasGroup 隐藏整个卡片栏】
    ///   选节面板挂在卡片栏下面（为了共用同一套锚点坐标）。
    ///   如果给卡片栏加 CanvasGroup 并设 alpha=0，面板也会跟着消失 ✗
    ///   所以这里改成：只隐藏"底板 + 每张卡片"这些具体的子物体。
    ///
    /// 【为什么用 CanvasGroup 而不是 SetActive】
    ///   本项目踩过两次坑：SetActive(false) 会让物体上的 Update 停止，
    ///   而"重新显示"的逻辑往往也写在 Update 里 → 死锁，永远回不来。
    ///   这里给每个卡片单独挂 CanvasGroup，物体保持激活、逻辑照跑 ✓
    /// </summary>
    public void SetBarVisible(bool v)
    {
        // 底板
        if (barBackground != null)
        {
            var bg = barBackground.GetComponent<CanvasGroup>();
            if (bg == null) bg = barBackground.AddComponent<CanvasGroup>();
            bg.alpha = v ? 1f : 0f;
            bg.blocksRaycasts = v;
        }

        // 每张卡片（跳过选节面板本身）
        for (int i = 0; i < transform.childCount; i++)
        {
            Transform child = transform.GetChild(i);
            if (child.name == "TurretBuildPanel") continue;   // 面板不受影响

            var cg = child.GetComponent<CanvasGroup>();
            if (cg == null) cg = child.gameObject.AddComponent<CanvasGroup>();
            cg.alpha = v ? 1f : 0f;
            cg.blocksRaycasts = v;
            cg.interactable = v;
        }
    }

    /// <summary>
    /// 刷新所有卡片的视觉：选中高亮 / 能量不足变灰。
    /// 只在能量变化或选中变化时调用，不是每帧。
    /// </summary>
    void RefreshCardStates()
    {
        if (energy != null) lastEnergy = energy.DefenseEnergy;

        for (int i = 0; i < cardImages.Count && i < cards.Count; i++)
        {
            bool selected = (i == selectedIndex);
            bool affordable = CanAfford(cards[i]);

            // 底色：选中 > 可用 > 不可用（改 Fill 而不是卡片根节点 —— 根节点是透明的点击区）
            Color bgColor = selected ? selectedColor : (affordable ? normalColor : disabledColor);
            if (i < cardFills.Count) cardFills[i].color = bgColor;

            // 文字：不可用时变暗
            Color txt = affordable ? textColor : disabledTextColor;
            if (i < titleTexts.Count) titleTexts[i].color = txt;
            if (i < subtitleTexts.Count) subtitleTexts[i].color = txt;

            // 图标：不可用时也变暗
            if (i < iconImages.Count)
            {
                Image icon = iconImages[i];
                if (cards[i].icon != null)
                {
                    icon.color = affordable ? Color.white : new Color(0.35f, 0.35f, 0.35f, 1f);
                }
                else
                {
                    Color a = cards[i].accent;
                    icon.color = affordable
                        ? new Color(a.r * 0.85f, a.g * 0.85f, a.b * 0.85f, 1f)
                        : new Color(a.r * 0.3f, a.g * 0.3f, a.b * 0.3f, 0.7f);
                }
            }

            // 强调条：不可用时降亮度（保留色相）
            if (i < accentBars.Count)
            {
                Color a = cards[i].accent;
                accentBars[i].color = affordable ? a : new Color(a.r * 0.35f, a.g * 0.35f, a.b * 0.35f, 0.6f);
            }
        }
    }

    /// <summary>当前能量够不够买这张卡。</summary>
    bool CanAfford(CardConfig cfg)
    {
        if (energy == null) return true;   // 没接能量账本：不限制（避免卡片全灰）
        return energy.DefenseEnergy >= Mathf.Max(1, cfg.cost);
    }

    /// <summary>
    /// 取一个能显示中文的字体。
    /// uGUI 的 Text 需要显式指定 font，否则中文会是方块。
    /// </summary>
    static Font GetFont()
    {
        string[] candidates = { "Microsoft YaHei", "SimHei", "SimSun" };
        for (int i = 0; i < candidates.Length; i++)
        {
            Font f = Font.CreateDynamicFontFromOSFont(candidates[i], 24);
            if (f != null) return f;
        }
        return null;
    }
}
