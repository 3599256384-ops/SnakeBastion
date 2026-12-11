using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.SceneManagement;

/* =====================================================================
 * 选关界面 LevelSelectUI
 * ---------------------------------------------------------------------
 * 一屏关卡卡片：
 *   · 已解锁 → 显示关名、描述、波次数、敌人数，可点击
 *   · 未解锁 → 显示"?"和大锁图标，灰暗不可点（给玩家"还有更多"的遐想）
 *   · 已通关 → 显示金色星标
 *
 * 【为什么用"程序化生成 UI"而不是手摆节点】
 *   关卡数量会变（现在 2 关，以后可能 10 关）。
 *   手摆的话每加一关都要拖一个卡片到 Scene 里 ✗
 *   程序化生成：只填 levels 数组，卡片自动排开 ✓
 *   （和项目里 TurretCardBar 的做法一致）
 *
 * 【为什么固定 6 个槽位】
 *   现在只有 2 关，但如果只显示 2 个卡片，玩家不知道"后面还有内容"。
 *   显示 2 个已配置 + 4 个"???"占位，既有遐想空间、又不用真做 6 关 ✓
 *   以后加了第 3 关，它自动填进第 3 个槽位，代码不用改。
 * ===================================================================== */
public class LevelSelectUI : MonoBehaviour
{
    [Header("数据")]
    [Tooltip("关卡列表（按 order 排序用）。把 Level_01、Level_02 拖进来")]
    [SerializeField] List<LevelConfig> levels = new List<LevelConfig>();

    [Header("场景")]
    [Tooltip("点击关卡后加载的场景名（必须已在 Build Settings 里）")]
    [SerializeField] string gameSceneName = "Main";

    [Header("布局")]
    [Tooltip("总共显示多少个卡片槽位（多余的是问号占位）")]
    [SerializeField] int slotCount = 6;
    [SerializeField] Vector2 cardSize = new Vector2(220f, 280f);
    [SerializeField] float cardSpacing = 24f;
    [SerializeField] int columns = 3;              // 每行几个

    [Header("配色")]
    [SerializeField] Color unlockedColor = new Color(0.22f, 0.42f, 0.32f, 0.95f);
    [SerializeField] Color clearedColor = new Color(0.30f, 0.50f, 0.35f, 0.95f);
    [SerializeField] Color lockedColor = new Color(0.13f, 0.13f, 0.16f, 0.9f);
    [SerializeField] Color titleColor = new Color(0.96f, 0.96f, 0.96f);
    [SerializeField] Color lockedTitleColor = new Color(0.45f, 0.45f, 0.5f);
    [SerializeField] Color starColor = new Color(1f, 0.85f, 0.3f);

    [Header("玩法介绍")]
    // 说明面板：留空会自动找场景里的 HowToPlayPanel
    [SerializeField] HowToPlayPanel howToPlay;
    // 【为什么按钮由本脚本创建而不是在场景里手摆】
    //   选关卡片的布局是程序化生成的（3 列居中），
    //   按钮的位置要和卡片网格对齐才好看 —— 手摆在 1920 分辨率上对齐，
    //   换分辨率就跑偏了。代码里按卡片网格的位置算，自动跟着走 ✓
    [SerializeField] Vector2 helpButtonSize = new Vector2(240f, 64f);
    [SerializeField] float helpButtonGap = 40f;   // 和卡片网格底部的间距

    // 运行时
    readonly List<GameObject> cards = new List<GameObject>();

    void Start()
    {
        if (howToPlay == null) howToPlay = FindObjectOfType<HowToPlayPanel>();

        BuildUI();
        RefreshCards();
    }

    void BuildUI()
    {
        // ===== 【只删自己创建的卡片，绝不删 Canvas 下的其它东西】=====
        // 【踩过的坑】上一版写的是：
        //     for (int i = transform.childCount - 1; i >= 0; i--)
        //         Destroy(transform.GetChild(i).gameObject);
        //   本组件挂在 Canvas 上，这句会把 Canvas 下**所有**子物体删光 ——
        //   包括主菜单标题 SNAKE_TITLE ✗
        //   表现就是"Play 前标题在、Play 后消失"。
        //   正确做法：只删名字以 Card_ 开头、以及玩法介绍按钮 的自己人 ✓
        for (int i = transform.childCount - 1; i >= 0; i--)
        {
            Transform child = transform.GetChild(i);
            if (child == null) continue;
            if (child.name.StartsWith("Card_") ||
                child.name == "HowToPlayButton" ||
                child.name == "QuitButton")
                Destroy(child.gameObject);
        }
        cards.Clear();

        // 根节点铺满屏幕，作为布局容器
        var root = GetComponent<RectTransform>();
        if (root == null) root = gameObject.AddComponent<RectTransform>();
        root.anchorMin = Vector2.zero;
        root.anchorMax = Vector2.one;
        root.offsetMin = Vector2.zero;
        root.offsetMax = Vector2.zero;

        // 按 order 排序（玩家拖进来的顺序可能乱）
        levels.Sort((a, b) =>
        {
            if (a == null) return 1;
            if (b == null) return -1;
            return a.order.CompareTo(b.order);
        });

        // 网格居中：算总宽高，让整体在屏幕中央
        int rows = Mathf.CeilToInt(slotCount / (float)columns);
        float totalW = columns * cardSize.x + (columns - 1) * cardSpacing;
        float totalH = rows * cardSize.y + (rows - 1) * cardSpacing;

        for (int i = 0; i < slotCount; i++)
        {
            int col = i % columns;
            int row = i / columns;

            var cardGO = new GameObject($"Card_{i}", typeof(RectTransform));
            cardGO.transform.SetParent(transform, false);
            // 【关键：插到标题前面】标题（SNAKE_TITLE）要保持在最上层，
            //   所以卡片要插在"标题之前"的位置，而不是简单地追加到最后 ✗
            //   找不到标题就退化为普通追加（不影响使用）。
            Transform title = transform.Find("SNAKE_TITLE");
            if (title != null) cardGO.transform.SetSiblingIndex(title.GetSiblingIndex());
            var rt = cardGO.GetComponent<RectTransform>();
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);   // 以屏幕中心为基准
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = cardSize;

            // 从左上往右下排（y 轴向上，所以 row 要取负）
            float x = -totalW * 0.5f + cardSize.x * 0.5f + col * (cardSize.x + cardSpacing);
            float y = totalH * 0.5f - cardSize.y * 0.5f - row * (cardSize.y + cardSpacing);
            rt.anchoredPosition = new Vector2(x, y);

            cards.Add(cardGO);
        }

        // ===== 【玩法介绍按钮】放在卡片网格正下方 =====
        // 【为什么位置要按 totalH 算而不是写死坐标】
        //   卡片网格是居中排的，行数变化时底部位置也跟着变。
        //   用 totalH 算出来，按钮永远贴着网格下方，不会飘 ✓
        BuildHelpButton(totalH);
    }

    void BuildHelpButton(float gridTotalH)
    {
        // 网格底部再往下一点，作为这一排按钮的基线
        float rowY = -gridTotalH * 0.5f - helpButtonGap - helpButtonSize.y * 0.5f;

        // ===== 【一排两个按钮：玩法介绍 + 退出游戏】=====
        // 【为什么做成并排而不是上下两行】底部空间有限，上下叠会顶到屏幕边缘；
        //   并排更紧凑，而且"说明"和"退出"是同级操作，视觉上也该平级 ✓
        float gap = 24f;
        float totalW = helpButtonSize.x * 2f + gap;

        // 左：玩法介绍
        MakeBottomButton("HowToPlayButton", "玩 法 介 绍",
                         new Vector2(-helpButtonSize.x * 0.5f - gap * 0.5f, rowY),
                         new Color(0.18f, 0.28f, 0.40f, 0.95f),
                         () =>
                         {
                             if (howToPlay == null) howToPlay = FindObjectOfType<HowToPlayPanel>();
                             if (howToPlay != null) howToPlay.Show();
                             else Debug.LogWarning("【选关】场景里没有 HowToPlayPanel，无法显示玩法介绍。");
                         });

        // 右：退出游戏
        MakeBottomButton("QuitButton", "退 出 游 戏",
                         new Vector2(helpButtonSize.x * 0.5f + gap * 0.5f, rowY),
                         new Color(0.34f, 0.16f, 0.18f, 0.95f),
                         QuitGame);

        _ = totalW;   // 保留变量便于以后调成三按钮
    }

    /// <summary>
    /// 在主菜单底部建一个按钮（统一的样式/锚点/层级处理）。
    /// 【为什么抽成方法】两个按钮除了文字、位置、颜色、回调全都一样，
    ///   复制两遍容易改漏。抽出来只传差异 ✓
    /// </summary>
    void MakeBottomButton(string objName, string label, Vector2 anchoredPos,
                          Color bgColor, UnityEngine.Events.UnityAction onClick)
    {
        var go = new GameObject(objName, typeof(RectTransform));
        go.transform.SetParent(transform, false);

        // 插到标题之前，保证标题在最上层（和卡片同样的处理）
        Transform title = transform.Find("SNAKE_TITLE");
        if (title != null) go.transform.SetSiblingIndex(title.GetSiblingIndex());

        var rt = go.GetComponent<RectTransform>();
        rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = helpButtonSize;
        rt.anchoredPosition = anchoredPos;

        var img = go.AddComponent<Image>();
        img.sprite = UIHelpers.RoundSpriteLarge();
        img.type = Image.Type.Sliced;
        img.color = bgColor;

        var btn = go.AddComponent<Button>();
        btn.targetGraphic = img;
        btn.onClick.AddListener(onClick);

        // 文字
        var txtGO = new GameObject("Label", typeof(RectTransform));
        txtGO.transform.SetParent(go.transform, false);
        var tRt = txtGO.GetComponent<RectTransform>();
        tRt.anchorMin = Vector2.zero;
        tRt.anchorMax = Vector2.one;
        tRt.offsetMin = Vector2.zero;
        tRt.offsetMax = Vector2.zero;

        var t = txtGO.AddComponent<Text>();
        t.font = UIHelpers.CJKFont();
        t.fontSize = 26;
        t.fontStyle = FontStyle.Bold;
        t.color = new Color(0.85f, 0.92f, 1f);
        t.alignment = TextAnchor.MiddleCenter;
        t.text = label;
        t.raycastTarget = false;   // 让点击穿透到按钮本身
    }

    /// <summary>
    /// 退出游戏。
    ///
    /// 【为什么两层保护】Application.Quit 在**编辑器里不起作用**（Unity 故意忽略，
    ///   否则编辑器会自己关掉）—— 所以在编辑器里点这个按钮会"没反应"，
    ///   容易让人以为功能坏了 ✗
    ///   这里在编辑器下改成停止 Play 模式，打包版才真正退出 ✓
    ///
    /// 【为什么不用 Environment.Exit】那会跳过所有清理（存档、日志 flush），
    ///   Application.Quit 才是 Unity 的方式 ✓
    /// </summary>
    void QuitGame()
    {
#if UNITY_EDITOR
        // 编辑器里：停掉 Play 模式（模拟"退出"），并在 Console 说清楚
        Debug.Log("【退出】编辑器环境下不会真的关闭程序，已停止 Play 模式。打包版会真正退出。");
        UnityEditor.EditorApplication.isPlaying = false;
#else
        Debug.Log("【退出】正在关闭游戏…");
        Application.Quit();
#endif
    }

    /// <summary>
    /// 刷新每张卡片的内容/颜色/可点击状态。
    /// 【为什么单独抽出来】将来通关后返回本界面，只要再调一次就能更新星标和解锁状态 ✓
    /// </summary>
    public void RefreshCards()
    {
        for (int i = 0; i < cards.Count; i++)
        {
            bool hasLevel = i < levels.Count && levels[i] != null;
            LevelConfig prev = (i > 0 && i - 1 < levels.Count) ? levels[i - 1] : null;

            bool unlocked = hasLevel && GameProgress.IsUnlocked(levels[i], prev);
            bool cleared = hasLevel && GameProgress.IsCleared(levels[i]);

            BuildCard(cards[i], i, hasLevel ? levels[i] : null, unlocked, cleared);
        }
    }

    void BuildCard(GameObject cardGO, int index, LevelConfig level, bool unlocked, bool cleared)
    {
        // 清掉旧内容（RefreshCards 会重复调用）
        for (int i = cardGO.transform.childCount - 1; i >= 0; i--)
            Destroy(cardGO.transform.GetChild(i).gameObject);

        // ---- 卡片底 ----
        var bg = cardGO.GetComponent<Image>();
        if (bg == null) bg = cardGO.AddComponent<Image>();
        bg.sprite = UIHelpers.RoundSpriteLarge();
        bg.type = Image.Type.Sliced;
        bg.color = !unlocked ? lockedColor : (cleared ? clearedColor : unlockedColor);

        // ---- 点击区（只有解锁的才能点）----
        var btn = cardGO.GetComponent<Button>();
        if (btn == null) btn = cardGO.AddComponent<Button>();
        btn.interactable = unlocked;
        btn.targetGraphic = bg;
        btn.onClick.RemoveAllListeners();
        if (level != null) btn.onClick.AddListener(() => OnLevelClicked(level));

        // ---- 标题 ----
        string title = !unlocked ? "?" : (level != null ? level.levelName : "???");
        CreateText(cardGO.transform, "Title", title,
                   32,
                   unlocked ? titleColor : lockedTitleColor,
                   TextAnchor.MiddleCenter, FontStyle.Bold,
                   new Vector2(0.08f, 0.66f), new Vector2(0.92f, 0.92f));

        // ---- 描述（未解锁不显示描述，保持神秘）----
        if (unlocked && level != null)
        {
            CreateText(cardGO.transform, "Desc", level.description,
                       15,
                       new Color(0.85f, 0.88f, 0.9f),
                       TextAnchor.UpperCenter, FontStyle.Normal,
                       new Vector2(0.10f, 0.30f), new Vector2(0.90f, 0.66f));

            // ---- 底部信息：N 波 / M 敌 ----
            string info = $"{level.WaveCount} 波 · {level.TotalEnemies} 敌";
            CreateText(cardGO.transform, "Info", info,
                       14,
                       new Color(0.7f, 0.75f, 0.8f),
                       TextAnchor.MiddleCenter, FontStyle.Normal,
                       new Vector2(0.08f, 0.06f), new Vector2(0.92f, 0.26f));

            // ---- 已通关：右上角星标 ----
            if (cleared)
            {
                CreateText(cardGO.transform, "Star", "★",
                           26, starColor,
                           TextAnchor.MiddleCenter, FontStyle.Bold,
                           new Vector2(0.76f, 0.80f), new Vector2(0.96f, 0.98f));
            }
        }
        else
        {
            // 未解锁：中间一个大问号 + 一行"继续游玩解锁"
            // 【为什么用"？"而不是锁的 emoji】微软雅黑等常见中文字体
            //   不一定包含 🔒 这类 emoji 字形，会渲染成方块 ✗
            //   全角问号一定在字体里，而且"大问号"本身就很符合"未解锁"的暗示 ✓
            CreateText(cardGO.transform, "Lock", "？",
                       30,
                       new Color(0.35f, 0.35f, 0.4f),
                       TextAnchor.MiddleCenter, FontStyle.Bold,
                       new Vector2(0.3f, 0.34f), new Vector2(0.7f, 0.62f));

            CreateText(cardGO.transform, "Hint", "继续游玩解锁",
                       13,
                       new Color(0.38f, 0.38f, 0.44f),
                       TextAnchor.MiddleCenter, FontStyle.Normal,
                       new Vector2(0.1f, 0.08f), new Vector2(0.9f, 0.30f));
        }
    }

    /// <summary>在父节点下创建一个铺满指定锚点区域的 Text（辅助方法）。</summary>
    /// <remarks>
    /// 【为什么没有 position 参数】位置完全由 anchorMin/anchorMax 决定 ——
    ///   这样父卡片改尺寸时，文字会自动跟着拉伸，不用同步改坐标 ✓
    /// </remarks>
    void CreateText(Transform parent, string name, string content,
                    int size, Color color,
                    TextAnchor align, FontStyle style,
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
        t.alignment = align;
        t.fontStyle = style;
        t.text = content;
        // 不折行，避免描述过长时挤成一团
        t.horizontalOverflow = HorizontalWrapMode.Wrap;
        t.verticalOverflow = VerticalWrapMode.Truncate;
    }

    void OnLevelClicked(LevelConfig level)
    {
        if (level == null) return;

        // 【关键】把选中的关卡存到静态变量，游戏场景的 WaveManager 会读它
        GameProgress.CurrentLevel = level;

        Debug.Log($"【选关】进入「{level.levelName}」（{level.WaveCount} 波 / {level.TotalEnemies} 敌）");

        // 加载游戏场景（名字在 Build Settings 里）
        if (Application.CanStreamedLevelBeLoaded(gameSceneName))
        {
            SceneManager.LoadScene(gameSceneName);
        }
        else
        {
            // 【为什么要有这个兜底】场景名填错时，玩家点卡片会"什么都不发生"，
            // 而且完全不知道原因。给一条明确的错误日志方便排查 ✓
            Debug.LogError($"【选关】场景「{gameSceneName}」不在 Build Settings 里，无法加载。" +
                           "请检查 File → Build Settings 里是否包含 Main 场景。");
        }
    }

    /// <summary>供按钮调用：返回上一级（主菜单）。</summary>
    public void BackToMenu(string menuSceneName = "MainMenu")
    {
        if (Application.CanStreamedLevelBeLoaded(menuSceneName))
            SceneManager.LoadScene(menuSceneName);
        else
            Debug.LogWarning($"【选关】场景「{menuSceneName}」不存在，无法返回主菜单。");
    }
}
