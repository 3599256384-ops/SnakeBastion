using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/* =====================================================================
 * 暂停菜单 PauseMenu
 * ---------------------------------------------------------------------
 * 游戏中按 Esc 弹出：暂停 / 继续 / 重玩 / 返回主菜单。
 *
 * 【为什么用 Time.timeScale = 0 暂停】
 *   这是 Unity 最简单可靠的暂停方式：所有用 deltaTime 的逻辑自动停住
 *   （蛇、敌人、炮塔、波次协程），不需要去每个脚本里加"暂停了就别动"的判断 ✓
 *   代价：Update/OnGUI/Input 不受影响，所以要自己处理"暂停时的 UI 点击"（本脚本在做）。
 *
 * 【为什么用 unscaledDeltaTime / 不依赖 timeScale】
 *   菜单本身的显示/隐藏、按键检测必须在 timeScale=0 时也能正常工作 ✗
 *   Unity 的 Update 本来就不受 timeScale 影响，所以这里正常写即可 ✓
 *
 * 【为什么不复用 HUDManager 的结算界面】
 *   结算界面是"游戏结束"（不可恢复），暂停菜单是"临时中断"（可继续）。
 *   两者语义相反，混在一起会很难维护 ✗ 分开做，各自职责清晰 ✓
 *
 * 【怎么用】
 *   挂在 GameHUD_Canvas 下的一个空物体上（或直接挂在 Canvas 上）。
 *   运行时按 Esc 自动弹出。
 * ===================================================================== */
public class PauseMenu : MonoBehaviour
{
    [Header("配色")]
    [SerializeField] Color panelColor = new Color(0.07f, 0.1f, 0.14f, 0.97f);
    [SerializeField] Color titleColor = new Color(0.85f, 0.92f, 1f);
    [SerializeField] Color buttonColor = new Color(0.20f, 0.30f, 0.42f, 1f);
    [SerializeField] Color buttonHoverColor = new Color(0.28f, 0.42f, 0.58f, 1f);

    [Header("尺寸")]
    [SerializeField] Vector2 panelSize = new Vector2(520f, 540f);
    [SerializeField] Vector2 buttonSize = new Vector2(340f, 52f);
    [SerializeField] float buttonGap = 12f;
    [SerializeField] int titleFontSize = 46;
    [SerializeField] int buttonFontSize = 24;

    [Header("场景")]
    [SerializeField] string menuSceneName = "MainMenu";
    // 玩法介绍面板：留空会自动在场景里找
    [SerializeField] HowToPlayPanel howToPlay;

    CanvasGroup group;
    bool paused;

    // 【为什么不用 Update 里的 Input.GetKeyDown 判断 Esc】
    //   HUDManager 结算后也监听 Esc（回主菜单）。两者同时响应会冲突 ✗
    //   这里用 paused 状态做门控：游戏结束（HUDManager 已接管）时本脚本不响应。
    //   实际互斥靠 isGameOver 判断（见 Update）。

    void Awake()
    {
        Build();
    }

    void Start()
    {
        SetVisible(false);
        if (howToPlay == null) howToPlay = FindObjectOfType<HowToPlayPanel>();
    }

    void Update()
    {
        // 游戏已经结束（结算界面显示中）时，Esc 归 HUDManager 管，这里不响应
        if (IsGameOver()) return;

        // 【玩法介绍打开时，Esc 只关玩法介绍、不切暂停】
        //   HowToPlayPanel 自己也监听 Esc 关闭，两者若都响应，
        //   一次 Esc 会"关掉玩法介绍 + 顺手把暂停菜单也切回游戏" ✗
        if (howToPlay != null && howToPlay.IsShowing) return;

        if (Input.GetKeyDown(KeyCode.Escape)) Toggle();
    }

    /// <summary>游戏是否已经结束（结算界面在显示）。</summary>
    bool IsGameOver()
    {
        // 【为什么这样判断】HUDManager 结算时会把 timeScale 设成 0 并保持。
        //   但暂停时 timeScale 也是 0，两者混在一起无法区分 ✗
        //   所以直接问 HUDManager 有没有在结算 —— 它是唯一权威。
        var hud = FindObjectOfType<HUDManager>();
        return hud != null && hud.IsEndScreenShowing;
    }

    public void Toggle()
    {
        if (paused) Resume();
        else Pause();
    }

    public void Pause()
    {
        if (paused) return;
        paused = true;

        Time.timeScale = 0f;
        SetVisible(true);
    }

    public void Resume()
    {
        if (!paused) return;
        paused = false;

        Time.timeScale = 1f;
        SetVisible(false);
    }

    void Restart()
    {
        Time.timeScale = 1f;
        int index = SceneManager.GetActiveScene().buildIndex;
        if (index >= 0 && Application.CanStreamedLevelBeLoaded(index))
            SceneManager.LoadScene(index);
        else
            Debug.LogWarning("【暂停】当前场景不在 Build Settings 里，无法重玩。");
    }

    /// <summary>
    /// 从暂停菜单打开玩法介绍。
    ///
    /// 【为什么暂停菜单里也要能看玩法介绍】（玩家要求）
    ///   玩家进游戏后可能忘了某个操作（比如空格是生长），
    ///   不该强制退回主菜单才能看说明 —— 暂停时直接看最方便 ✓
    ///
    /// 【为什么打开时暂停菜单保持显示】
    ///   玩法介绍面板会叠在暂停菜单之上（它的层级更高、有全屏遮罩）。
    ///   看完关闭玩法介绍后，玩家回到暂停菜单，继续"继续/重开/退出"的选择。
    ///   如果打开时把暂停菜单也关了，会丢失当前的选择上下文 ✗
    /// </summary>
    void ShowHowToPlay()
    {
        if (howToPlay == null) howToPlay = FindObjectOfType<HowToPlayPanel>();

        // ===== 【兜底：场景里没预置面板就运行时自己建一个】=====
        // 【为什么必须这样做】
        //   Main 场景本来没有 HowToPlayPanel（它只在 MainMenu 里），
        //   而且"点菜单 54 再保存场景"这一步很容易漏 —— 漏了就是玩家反馈的
        //   "在 Main 场景按 Esc 点玩法介绍没反应" ✗
        //   运行时自建：无论场景有没有预置、有没有打包，都能保证功能可用 ✓
        //   先按名字找一遍，避免重复创建（物体始终 active，FindObjectOfType 也能找到它）。
        if (howToPlay == null)
        {
            Canvas canvas = GetComponentInParent<Canvas>();
            Transform parent = canvas != null ? canvas.transform : transform.parent;
            Transform existing = parent != null ? parent.Find("HowToPlay") : null;

            GameObject host;
            if (existing != null)
            {
                host = existing.gameObject;
            }
            else
            {
                host = new GameObject("HowToPlay", typeof(RectTransform));
                host.transform.SetParent(parent, false);
                var rt = host.GetComponent<RectTransform>();
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.offsetMin = Vector2.zero;
                rt.offsetMax = Vector2.zero;
            }

            howToPlay = host.GetComponent<HowToPlayPanel>();
            if (howToPlay == null) howToPlay = host.AddComponent<HowToPlayPanel>();
        }

        if (howToPlay != null)
        {
            // 【层级靠 HowToPlayPanel 自己的 Canvas + sortingOrder 保证】
            //   它会给自身挂 Canvas(overrideSorting, sortingOrder=30000)，
            //   所以跨 Canvas 也能稳定压在最上面，这里不需要 SetAsLastSibling ✓
            //   （SetAsLastSibling 只在同一 Canvas 内有效，之前就是它失效导致被暂停菜单盖住）
            howToPlay.Show();
        }
        else
        {
            Debug.LogWarning("【暂停】无法创建 HowToPlayPanel，玩法介绍不可用。");
        }
    }

    void BackToMenu()
    {
        Time.timeScale = 1f;
        if (Application.CanStreamedLevelBeLoaded(menuSceneName))
            SceneManager.LoadScene(menuSceneName);
        else
            Debug.LogWarning($"【暂停】场景「{menuSceneName}」不在 Build Settings 里。");
    }

    void SetVisible(bool visible)
    {
        if (group == null) return;
        group.alpha = visible ? 1f : 0f;
        group.interactable = visible;
        group.blocksRaycasts = visible;
    }

    // ===== 构建 UI =====
    void Build()
    {
        // 【保证面板够高】场景里可能存着旧值（比如 460），
        //   4 个按钮 + 间距 + 标题 + 底部提示 至少要 ~540 才不挤 ✗
        //   用 Max 夹一下，避免"改了脚本但场景旧值盖住"导致排版依旧错乱 ✓
        panelSize.y = Mathf.Max(panelSize.y, 540f);
        var root = GetComponent<RectTransform>();
        if (root == null) root = gameObject.AddComponent<RectTransform>();
        root.anchorMin = Vector2.zero;
        root.anchorMax = Vector2.one;
        root.offsetMin = Vector2.zero;
        root.offsetMax = Vector2.zero;

        group = GetComponent<CanvasGroup>();
        if (group == null) group = gameObject.AddComponent<CanvasGroup>();

        // 半透明黑幕
        var backdrop = new GameObject("Backdrop", typeof(RectTransform));
        backdrop.transform.SetParent(transform, false);
        var bdRt = backdrop.GetComponent<RectTransform>();
        bdRt.anchorMin = Vector2.zero;
        bdRt.anchorMax = Vector2.one;
        bdRt.offsetMin = Vector2.zero;
        bdRt.offsetMax = Vector2.zero;
        var bdImg = backdrop.AddComponent<Image>();
        bdImg.color = new Color(0f, 0f, 0f, 0.7f);

        // 面板
        var panel = new GameObject("Panel", typeof(RectTransform));
        panel.transform.SetParent(transform, false);
        var pRt = panel.GetComponent<RectTransform>();
        pRt.anchorMin = pRt.anchorMax = new Vector2(0.5f, 0.5f);
        pRt.pivot = new Vector2(0.5f, 0.5f);
        pRt.sizeDelta = panelSize;
        var pImg = panel.AddComponent<Image>();
        pImg.color = panelColor;

        // 标题
        MakeText(panel.transform, "Title", "暂 停", titleFontSize, titleColor, FontStyle.Bold,
                 new Vector2(0f, 0.80f), new Vector2(1f, 0.96f));

        // 【四个按钮：从上往下排，整体偏下】
        // 【踩过的坑】旧代码是 index 越大 y 越高（从下往上堆），
        //   最上面那个按钮正好顶到「暂停」标题上，把字挡住 ✗
        //   现在改成"第一个在最上、依次往下"，并让整组按钮落在面板中线偏下，
        //   标题（顶部 0.80~0.96）和按钮之间留出明显空隙 ✓
        float groupCenterY = -24f;   // 按钮组整体中心，相对面板中心的像素偏移（负 = 偏下）
        float totalBtnH = 4 * buttonSize.y + 3 * buttonGap;

        MakeButton(panel.transform, "继续游戏", 0, groupCenterY, totalBtnH, Resume);
        MakeButton(panel.transform, "重新开始", 1, groupCenterY, totalBtnH, Restart);
        MakeButton(panel.transform, "玩法介绍", 2, groupCenterY, totalBtnH, ShowHowToPlay);
        MakeButton(panel.transform, "返回主菜单", 3, groupCenterY, totalBtnH, BackToMenu);

        // 底部提示
        MakeText(panel.transform, "Hint", "按 Esc 继续游戏", 18,
                 new Color(0.6f, 0.65f, 0.72f), FontStyle.Normal,
                 new Vector2(0f, 0.04f), new Vector2(1f, 0.12f));
    }

    void MakeButton(Transform parent, string label, int index, float groupCenterY,
                    float totalBtnH, UnityEngine.Events.UnityAction onClick)
    {
        var go = new GameObject($"Btn_{label}", typeof(RectTransform));
        go.transform.SetParent(parent, false);

        var rt = go.GetComponent<RectTransform>();
        rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = buttonSize;

        // 【从上往下排】
        //   index 0 在按钮组最顶端，index 越大越往下。
        //   totalBtnH 是整组高度，先算出顶端位置，再逐个减去 (按钮高 + 间距)。
        float topY = groupCenterY + totalBtnH * 0.5f - buttonSize.y * 0.5f;
        float y = topY - index * (buttonSize.y + buttonGap);
        rt.anchoredPosition = new Vector2(0f, y);

        var img = go.AddComponent<Image>();
        img.sprite = UIHelpers.RoundSpriteLarge();
        img.type = Image.Type.Sliced;
        img.color = buttonColor;

        var btn = go.AddComponent<Button>();
        btn.targetGraphic = img;
        btn.onClick.AddListener(onClick);

        // 悬停变色（Button 的 ColorBlock）
        var colors = btn.colors;
        colors.normalColor = Color.white;
        colors.highlightedColor = new Color(1.25f, 1.25f, 1.25f, 1f);
        colors.pressedColor = new Color(0.8f, 0.8f, 0.8f, 1f);
        btn.colors = colors;

        MakeText(go.transform, "Label", label, buttonFontSize,
                 new Color(0.92f, 0.95f, 1f), FontStyle.Bold,
                 Vector2.zero, Vector2.one);
    }

    void MakeText(Transform parent, string name, string content, int size,
                  Color color, FontStyle style, Vector2 anchorMin, Vector2 anchorMax)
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
        t.fontStyle = style;
        t.alignment = TextAnchor.MiddleCenter;
        t.text = content;
        t.raycastTarget = false;   // 让点击穿透到按钮
    }

    // 【重要】暂停时 timeScale = 0，如果直接退出 Play 或切场景，
    //   timeScale 会保持 0，导致新场景也是冻结的 ✗
    //   所以离开时必须恢复。
    void OnDestroy()
    {
        if (paused) Time.timeScale = 1f;
    }
}
