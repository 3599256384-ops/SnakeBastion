using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/* =====================================================================
 * 技能卡片栏 SkillCardBar（右下角）
 * ---------------------------------------------------------------------
 * 屏幕右下角一排"技能卡片"，点卡片 → 释放对应技能。
 * 现在只有 1 张（甩尾），以后加技能只要在 cards 里加一项 ✓
 *
 * 【为什么照着 TurretCardBar 做】
 *   · 同一种交互（点卡片触发），视觉语言应该统一 ✓
 *   · 那套"边框 + 内缩填充 + 图标 + 标题 + 副标题"的结构已经调好了比例，
 *     照抄能保证两张栏看起来是一家人
 *   · 坑也一样：Button.targetGraphic 必须指向可见的 Fill，
 *     指向透明根节点就没有悬停反馈 ✗
 *
 * 【和炮塔卡片的三点不同】
 *   ① 位置：右下角（炮塔在左下角）
 *   ② 状态：技能有"冷却"和"能量不足"两种不可用原因，卡片要用不同表现区分
 *      · 能量不足 → 变灰
 *      · 冷却中   → 变灰 + 显示剩余秒数
 *   ③ 点击后不进入"待命"状态，而是**直接释放技能** ✓
 * ===================================================================== */
public class SkillCardBar : MonoBehaviour
{
    /// <summary>一张技能卡片的配置。</summary>
    [System.Serializable]
    public class SkillCardConfig
    {
        [Tooltip("卡片标题")]
        public string title = "逆鳞·千军扫";
        [Tooltip("副标题（显示消耗）")]
        public string subtitle = "5 能量";
        [Tooltip("按键提示（显示在标题下，可留空）")]
        public string keyHint = "Q";
        [Tooltip("强调色（图标底色/边框）")]
        public Color accent = new Color(0.55f, 0.85f, 1f);
        [Tooltip("图标。留空 = 用强调色画一个纯色块占位")]
        public Sprite icon;
        [Tooltip("释放消耗的能量（显示用；真正扣费在技能脚本里）")]
        public int cost = 5;
    }

    [Header("依赖")]
    [SerializeField] EnergyManager energy;
    // 甩尾技能：点卡片时直接调它
    [SerializeField] TailWhipSkill tailWhip;

    [Header("卡片配置（加新技能就在这里加一项）")]
    [SerializeField] List<SkillCardConfig> cards = new List<SkillCardConfig>
    {
        new SkillCardConfig
        {
            // 「逆鳞·千军扫」—— 甩尾技能
            // 名字来源："逆鳞"是龙的鳞片（触之必怒），"千军扫"= 一扫扫倒千军
            title = "逆鳞·千军扫",
            subtitle = "5 能量",
            keyHint = "Q",
            accent = new Color(0.55f, 0.85f, 1f),
            cost = 5,
            // icon 留空 = 自动用蛇尾渲染图（见 SkillIconBuilder 菜单 58）
            // 生成图标后到这里把 Sprite 拖进来即可
        },
    };

    [Header("布局（右下角）")]
    [SerializeField] float cardWidth = 120f;
    [SerializeField] float cardHeight = 120f;
    [SerializeField] float cardSpacing = 8f;
    [SerializeField] float rightMargin = 16f;
    [SerializeField] float bottomMargin = 16f;

    [Header("栏背景")]
    [SerializeField] bool showBarBackground = true;
    [SerializeField] Color barBackgroundColor = new Color(0.06f, 0.07f, 0.1f, 0.85f);
    [SerializeField] float barPadding = 12f;

    [Header("颜色")]
    [SerializeField] Color normalColor = new Color(0.16f, 0.19f, 0.26f, 0.95f);
    [SerializeField] Color readyColor = new Color(0.20f, 0.34f, 0.46f, 0.98f);   // 可用（比炮塔稍亮，像"待触发"）
    [SerializeField] Color disabledColor = new Color(0.1f, 0.1f, 0.12f, 0.6f);
    [SerializeField] Color textColor = new Color(0.95f, 0.95f, 0.95f);
    [SerializeField] Color disabledTextColor = new Color(0.42f, 0.42f, 0.42f);

    // —— 运行时 ——
    readonly List<Image> cardFills = new List<Image>();
    readonly List<Text> titleTexts = new List<Text>();
    readonly List<Text> subtitleTexts = new List<Text>();
    readonly List<Image> iconImages = new List<Image>();

    GameObject barBackground;
    int lastEnergy = int.MinValue;
    bool lastWhipActive;

    void Start()
    {
        if (energy == null) energy = FindObjectOfType<EnergyManager>();
        if (tailWhip == null) tailWhip = FindObjectOfType<TailWhipSkill>();

        BuildBar();
        RefreshCardStates();
    }

    void Update()
    {
        // 【只在状态变化时刷新】每帧无脑刷会持续写 Image.color，
        //   几十张卡片时是纯浪费（炮塔卡片也是这么做的）✓
        int curEnergy = energy != null ? energy.DefenseEnergy : 0;
        bool whipActive = tailWhip != null && tailWhip.IsWhipActive;

        if (curEnergy != lastEnergy || whipActive != lastWhipActive)
        {
            RefreshCardStates();
        }
    }

    /// <summary>构建整排卡片（程序化生成，不用手动摆 UI 节点）。</summary>
    void BuildBar()
    {
        for (int i = transform.childCount - 1; i >= 0; i--)
        {
            Destroy(transform.GetChild(i).gameObject);
        }
        cardFills.Clear();
        titleTexts.Clear();
        subtitleTexts.Clear();
        iconImages.Clear();

        if (cards.Count == 0) return;

        float totalWidth = cards.Count * cardWidth + (cards.Count - 1) * cardSpacing;

        // ---- 底板：深色横条，让卡片"坐在"上面 ----
        if (showBarBackground)
        {
            barBackground = new GameObject("BarBackground", typeof(RectTransform), typeof(Image));
            barBackground.transform.SetParent(transform, false);

            var bgRt = barBackground.GetComponent<RectTransform>();
            // 【右下角】锚点放右下 (1,0)
            bgRt.anchorMin = new Vector2(1f, 0f);
            bgRt.anchorMax = new Vector2(1f, 0f);
            bgRt.pivot = new Vector2(1f, 0f);
            bgRt.anchoredPosition = new Vector2(
                -(rightMargin - barPadding),
                bottomMargin - barPadding);
            bgRt.sizeDelta = new Vector2(totalWidth + barPadding * 2f,
                                         cardHeight + barPadding * 2f);

            var bgImg = barBackground.GetComponent<Image>();
            bgImg.color = barBackgroundColor;
            bgImg.sprite = UIHelpers.RoundSpriteLarge();
            bgImg.type = Image.Type.Sliced;
            barBackground.transform.SetAsFirstSibling();
        }

        // ---- 逐张卡片 ----
        // 【从右往左排】第一张卡贴着右边，后续往左推（右下角的自然阅读顺序）
        for (int i = 0; i < cards.Count; i++)
        {
            SkillCardConfig cfg = cards[i];
            int index = i;   // 闭包捕获必须用局部变量

            var cardGO = new GameObject($"SkillCard_{cfg.title}", typeof(RectTransform), typeof(Image));
            cardGO.transform.SetParent(transform, false);

            var rt = cardGO.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(1f, 0f);
            rt.anchorMax = new Vector2(1f, 0f);
            rt.pivot = new Vector2(1f, 0f);
            rt.anchoredPosition = new Vector2(
                -(rightMargin + i * (cardWidth + cardSpacing)),
                bottomMargin);
            rt.sizeDelta = new Vector2(cardWidth, cardHeight);

            var bg = cardGO.GetComponent<Image>();
            bg.color = new Color(0f, 0f, 0f, 0f);   // 根节点只当点击区

            // ---- 边框：半透明亮线，让卡片从底板浮出来 ----
            var borderGO = new GameObject("Border", typeof(RectTransform), typeof(Image));
            borderGO.transform.SetParent(cardGO.transform, false);
            var borderRt = borderGO.GetComponent<RectTransform>();
            borderRt.anchorMin = Vector2.zero;
            borderRt.anchorMax = Vector2.one;
            borderRt.offsetMin = Vector2.zero;
            borderRt.offsetMax = Vector2.zero;
            var borderImg = borderGO.GetComponent<Image>();
            borderImg.color = new Color(1f, 1f, 1f, 0.18f);
            borderImg.sprite = UIHelpers.RoundSpriteLarge();
            borderImg.type = Image.Type.Sliced;
            borderGO.transform.SetAsFirstSibling();

            // ---- 内容底色：内缩 2px，只剩外圈细边 ----
            var fillGO = new GameObject("Fill", typeof(RectTransform), typeof(Image));
            fillGO.transform.SetParent(cardGO.transform, false);
            var fillRt = fillGO.GetComponent<RectTransform>();
            fillRt.anchorMin = Vector2.zero;
            fillRt.anchorMax = Vector2.one;
            fillRt.offsetMin = new Vector2(2f, 2f);
            fillRt.offsetMax = new Vector2(-2f, -2f);
            var fillImg = fillGO.GetComponent<Image>();
            fillImg.color = normalColor;
            fillImg.sprite = UIHelpers.RoundSpriteLarge();
            fillImg.type = Image.Type.Sliced;
            fillGO.transform.SetSiblingIndex(1);
            cardFills.Add(fillImg);

            // ---- 图标区 ----
            var iconGO = new GameObject("Icon", typeof(RectTransform), typeof(Image));
            iconGO.transform.SetParent(cardGO.transform, false);
            var iconRt = iconGO.GetComponent<RectTransform>();
            iconRt.anchorMin = new Vector2(0.5f, 0.42f);
            iconRt.anchorMax = new Vector2(0.5f, 0.42f);
            iconRt.pivot = new Vector2(0.5f, 0.5f);
            iconRt.anchoredPosition = new Vector2(0f, 12f);
            iconRt.sizeDelta = new Vector2(cardWidth * 0.52f, cardWidth * 0.52f);
            var iconImg = iconGO.GetComponent<Image>();

            // 【图标优先级】配置里手动拖的 > 蛇尾渲染图（自动加载）> 纯色块占位
            // 为什么自动加载：图标是 SkillIconBuilder（菜单 58）离屏渲染出来的，
            //   让它自动生效就不用每次手动拖到 Inspector（也避免忘记拖变成纯色块）✓
            Sprite iconSprite = cfg.icon;
            if (iconSprite == null) iconSprite = LoadDefaultIcon(index);

            if (iconSprite != null)
            {
                iconImg.sprite = iconSprite;
                iconImg.color = Color.white;
                iconImg.preserveAspect = true;
                // 图标是带透明背景的渲染图，不要 Sliced（Sliced 需要九宫格边框数据）
                iconImg.type = Image.Type.Simple;
            }
            else
            {
                iconImg.sprite = UIHelpers.RoundSpriteLarge();
                iconImg.type = Image.Type.Sliced;
                iconImg.color = new Color(cfg.accent.r * 0.85f, cfg.accent.g * 0.85f,
                                          cfg.accent.b * 0.85f, 1f);
            }
            iconImages.Add(iconImg);

            // ---- 标题 ----
            var titleGO = new GameObject("Title", typeof(RectTransform), typeof(Text));
            titleGO.transform.SetParent(cardGO.transform, false);
            var titleRt = titleGO.GetComponent<RectTransform>();
            titleRt.anchorMin = new Vector2(0f, 0.24f);
            titleRt.anchorMax = new Vector2(1f, 0.42f);
            titleRt.offsetMin = new Vector2(6f, 0f);
            titleRt.offsetMax = new Vector2(-6f, 0f);
            var title = titleGO.GetComponent<Text>();
            title.text = cfg.title;
            title.font = UIHelpers.CJKFont();
            title.fontSize = 24;
            title.fontStyle = FontStyle.Bold;
            title.alignment = TextAnchor.MiddleCenter;
            title.color = textColor;
            title.horizontalOverflow = HorizontalWrapMode.Overflow;
            // 【自动缩小字号】技能名可能很长（"逆鳞·千军扫" 6 个字 × 24 号 ≈ 144px，
            //   而卡片只有 120px 宽）→ 会溢出卡片 ✗
            //   BestFit 让 Unity 在 18~24 之间自动挑一个放得下的字号 ✓
            //   （炮塔卡片名字短，没有这个问题；技能卡名字长，必须开这个）
            title.resizeTextForBestFit = true;
            title.resizeTextMinSize = 15;
            title.resizeTextMaxSize = 24;
            titleTexts.Add(title);

            // ---- 副标题（消耗 + 按键提示）----
            var subGO = new GameObject("Subtitle", typeof(RectTransform), typeof(Text));
            subGO.transform.SetParent(cardGO.transform, false);
            var subRt = subGO.GetComponent<RectTransform>();
            subRt.anchorMin = new Vector2(0f, 0.02f);
            subRt.anchorMax = new Vector2(1f, 0.24f);
            subRt.offsetMin = new Vector2(6f, 2f);
            subRt.offsetMax = new Vector2(-6f, 0f);
            var sub = subGO.GetComponent<Text>();
            // 【为什么把按键和消耗合并成一行】
            //   卡片高度只有 120，"消耗"和"按键"各占一行会挤。
            //   合并成 "5 能量 · Q" 既省空间又能一眼看全 ✓
            sub.text = string.IsNullOrEmpty(cfg.keyHint)
                ? cfg.subtitle
                : $"{cfg.subtitle} · {cfg.keyHint}";
            sub.font = UIHelpers.CJKFont();
            sub.fontSize = 17;
            sub.alignment = TextAnchor.MiddleCenter;
            sub.color = textColor;
            sub.horizontalOverflow = HorizontalWrapMode.Overflow;
            subtitleTexts.Add(sub);

            // ---- 点击 ----
            var btn = cardGO.AddComponent<Button>();
            btn.targetGraphic = fillImg;   // 指向可见的 Fill，悬停才有反馈
            btn.onClick.AddListener(() => OnCardClicked(index));
        }
    }

    /// <summary>
    /// 加载某个技能的默认图标（蛇尾渲染图）。
    ///
    /// 【为什么用 Resources.Load 而不是拖引用】
    ///   图标是编辑器脚本（菜单 58）渲染出来的成品，路径固定。
    ///   走 Resources 加载 → 生成后运行时立刻生效，不用手动拖到 Inspector ✓
    ///   也避免"忘了拖 → 卡片变成纯色块"这种低级失误 ✗
    ///
    /// 【为什么每个技能一个文件名】
    ///   以后加技能时，只要按约定命名（Skill_XXX.png）就能自动对应上。
    ///   现在只有甩尾一个（Skill_TailWhip）。
    /// </summary>
    static Sprite LoadDefaultIcon(int index)
    {
        // 索引 0 = 逆鳞·千军扫（甩尾）
        string path = index == 0 ? "Icons/Skill_TailWhip" : null;
        if (string.IsNullOrEmpty(path)) return null;

        Sprite s = Resources.Load<Sprite>(path);
        if (s == null)
        {
            // 图标还没生成：不算错误，只是退回纯色块占位
            // （提示一次，避免玩家以为功能坏了）
            Debug.Log($"[技能卡片] 未找到图标 Resources/{path}（可选），使用纯色块占位。" +
                      "如需图标请运行菜单 58 生成。");
        }
        return s;
    }

    /// <summary>点卡片：直接释放对应技能。</summary>
    void OnCardClicked(int index)
    {
        if (index < 0 || index >= cards.Count) return;

        // 现在只有甩尾一个技能，直接调它。
        // 【以后加技能时】在这里按 index 分发：
        //   switch (index) { case 0: tailWhip.TryCast(); break; case 1: ... }
        tailWhip?.TryCast();

        RefreshCardStates();
    }

    /// <summary>刷新卡片视觉：可用 / 能量不足 / 技能进行中。</summary>
    void RefreshCardStates()
    {
        lastEnergy = energy != null ? energy.DefenseEnergy : 0;
        lastWhipActive = tailWhip != null && tailWhip.IsWhipActive;

        for (int i = 0; i < cardFills.Count && i < cards.Count; i++)
        {
            SkillCardConfig cfg = cards[i];

            bool affordable = energy == null || energy.DefenseEnergy >= Mathf.Max(1, cfg.cost);
            // 技能正在释放中 → 也当作不可用（避免连点）
            bool busy = lastWhipActive;
            bool usable = affordable && !busy;

            // 底色
            Color bgColor = !affordable ? disabledColor : (usable ? readyColor : normalColor);
            cardFills[i].color = bgColor;

            // 文字
            Color txt = usable ? textColor : disabledTextColor;
            if (i < titleTexts.Count) titleTexts[i].color = txt;
            if (i < subtitleTexts.Count)
            {
                subtitleTexts[i].color = txt;
                // 技能进行中：副标题临时显示"释放中"，给玩家明确反馈
                subtitleTexts[i].text = busy
                    ? "释放中…"
                    : (string.IsNullOrEmpty(cfg.keyHint) ? cfg.subtitle : $"{cfg.subtitle} · {cfg.keyHint}");
            }

            // 图标
            if (i < iconImages.Count)
            {
                Image icon = iconImages[i];
                if (cfg.icon != null)
                {
                    icon.color = usable ? Color.white : new Color(0.35f, 0.35f, 0.35f, 1f);
                }
                else
                {
                    Color a = cfg.accent;
                    icon.color = usable
                        ? new Color(a.r * 0.85f, a.g * 0.85f, a.b * 0.85f, 1f)
                        : new Color(a.r * 0.3f, a.g * 0.3f, a.b * 0.3f, 0.7f);
                }
            }
        }
    }
}
