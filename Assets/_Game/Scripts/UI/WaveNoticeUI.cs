using UnityEngine;
using UnityEngine.UI;

/* =====================================================================
 * 波次提醒 UI —— WaveNoticeUI
 * ---------------------------------------------------------------------
 * 屏幕顶部中央的大字提醒："第 N 波"（PvZ 风格，淡入淡出）。
 *
 * 【为什么独立成组件】（开发笔记 6.4：波次是全局状态，放屏幕顶部）
 *   波次提醒是"一次性提示"，和能量条、血条的生命周期完全不同（它只在波次切换时出现），
 *   单独一个组件最清晰。
 *
 * 【为什么用 WaveManager.OnWaveStarted 事件而不是每帧轮询 CurrentWave】
 *   事件在"波次真正开始"的那一刻精确触发一次，天然适合做"每波开始时提醒"；
 *   轮询则要自己维护"上一次是第几波"来去重（容易出错）。
 * ===================================================================== */
public class WaveNoticeUI : MonoBehaviour
{
    [Header("依赖")]
    [SerializeField] WaveManager waveManager;

    [Header("外观")]
    // 【停留时长 3 秒】文案变长后（"第 N 波敌人即将来袭"）2.5 秒读不完，
    //   3 秒刚好够看清 + 感受到"变大变白"的过程 ✓
    [SerializeField] float duration = 3f;
    [SerializeField] float fadeInTime = 0.3f;                     // 淡入时长
    [SerializeField] float fadeOutTime = 0.5f;                    // 淡出时长
    // 【配色：警示红橙，不用黄色】
    //   结算界面用金/红，波次提醒要"有紧张感"，所以选橙红渐变：
    //   第 1 波偏橙、后面越来越红（威胁递增），和核心血条的红色语言一致。
    [SerializeField] Color earlyWaveColor = new Color(1f, 0.45f, 0.15f, 1f);  // 前几波：橙
    [SerializeField] Color lateWaveColor = new Color(1f, 0.18f, 0.12f, 1f);   // 后期：血红
    // 字号：从 52 提到 80（PvZ 式的那种"占屏一截"的体量，扫一眼就能看到）
    [SerializeField] int fontSize = 80;
    // 描边颜色/宽度：深色描边让字从地面里"跳出来"，比纯色更醒目
    [SerializeField] Color outlineColor = new Color(0.15f, 0f, 0f, 0.85f);
    // 描边从 2 → 3：字变大后描边也要跟着加粗，否则比例失衡
    [SerializeField] Vector2 outlineDistance = new Vector2(3f, -3f);

    [Header("出现动画（逐帧变大 + 变白）")]
    // 起始/结束缩放：0.85 → 1.15（约 +35%），"由小冲到眼前"的压迫感
    [SerializeField] float startScale = 0.85f;
    [SerializeField] float endScale = 1.15f;
    // 变白程度：1 = 结束时完全变白；0.8 = 留一点原色（推荐，仍看得出是红/橙）
    [Range(0f, 1f)][SerializeField] float endWhiteness = 0.8f;

    [Header("波前倒计时")]
    // 【字号比大字小】大字 80，这里 44 ≈ 0.55 倍，符合"稍微小一点" ✓
    [SerializeField] int countdownFontSize = 44;
    // 【颜色改成白色】玩家要求。深色描边保证白字在任何背景上都清楚 ✓
    [SerializeField] Color countdownColor = Color.white;
    [SerializeField] Color countdownOutlineColor = new Color(0.1f, 0.05f, 0f, 0.9f);

    Text noticeText;
    Text countdownText;             // 波前倒计时（独立于大字）
    CanvasGroup group;
    float timer;                    // > 0 表示正在显示大字
    Color noticeColorCache;         // 本次提示的"起始色"（动画每帧从它开始往白推）

    void Start()
    {
        if (waveManager == null) waveManager = FindObjectOfType<WaveManager>();
        Build();
        if (waveManager != null) waveManager.OnWaveStarted += OnWaveStarted;
    }

    void OnDestroy()
    {
        if (waveManager != null) waveManager.OnWaveStarted -= OnWaveStarted;
    }

    void Build()
    {
        for (int i = transform.childCount - 1; i >= 0; i--) Destroy(transform.GetChild(i).gameObject);

        var root = GetComponent<RectTransform>();
        if (root == null) root = gameObject.AddComponent<RectTransform>();
        root.anchorMin = new Vector2(0.5f, 1f);
        root.anchorMax = new Vector2(0.5f, 1f);
        root.pivot = new Vector2(0.5f, 1f);
        // 字变大后要往下多留一点，否则贴着屏幕顶边
        root.anchoredPosition = new Vector2(0f, -110f);
        // 【容器要够宽】"第 N 波敌人即将来袭" = 10 个字 × 80 号 ≈ 800px，
        //   动画还会放大到 1.15 倍（≈920px），所以给 1200 留余量，避免文字被裁/折行 ✗
        root.sizeDelta = new Vector2(1200f, fontSize * 1.4f);

        group = gameObject.AddComponent<CanvasGroup>();

        // 【描边/阴影为什么只加一个】
        //   Outline 和 Shadow 都继承自 BaseMeshEffect，挂在**同一个** Graphic 上时，
        //   Shadow 会把 Outline 的效果覆盖掉（v1 实现里它们争同一份顶点修改）✗
        //   所以这里只用 Outline —— 它内部就是"四个方向的深色偏移"，
        //   视觉上已经够跳出背景；再加 Shadow 反而会让字边缘糊掉。
        var outline = gameObject.AddComponent<Outline>();
        outline.effectColor = outlineColor;
        outline.effectDistance = outlineDistance;
        outline.useGraphicAlpha = true;

        noticeText = gameObject.AddComponent<Text>();
        noticeText.font = UIHelpers.CJKFont();
        noticeText.fontSize = fontSize;
        noticeText.fontStyle = FontStyle.Bold;          // 和结算大标题一致
        noticeText.alignment = TextAnchor.MiddleCenter;
        noticeText.horizontalOverflow = HorizontalWrapMode.Overflow;  // 不折行：宁可超出也不断成两行
        noticeText.verticalOverflow = VerticalWrapMode.Overflow;
        noticeText.color = earlyWaveColor;
        noticeText.text = "";

        group.alpha = 0f;

        // 【为什么单独做的说明见 BuildCountdownText 的注释】
        // 保底：如果 root 没有父级（组件直接挂在场景根上），就退回挂在 Canvas 或自己身上
        RectTransform countdownParent = root.parent as RectTransform;
        if (countdownParent == null)
            countdownParent = FindObjectOfType<Canvas>()?.transform as RectTransform;
        if (countdownParent == null)
            countdownParent = root;

        countdownText = BuildCountdownText(countdownParent);
    }

    /// <summary>构建倒计时文字（挂在 Canvas 下、WaveNotice 的兄弟位置）。</summary>
    Text BuildCountdownText(RectTransform canvasRoot)
    {
        var go = new GameObject("WaveCountdown", typeof(RectTransform));
        go.transform.SetParent(canvasRoot, false);
        var rt = go.GetComponent<RectTransform>();

        // 锚点：屏幕上方居中，比大字的位置再往下一点（大字在 -110 处，这里是 -195）
        rt.anchorMin = new Vector2(0.5f, 1f);
        rt.anchorMax = new Vector2(0.5f, 1f);
        rt.pivot = new Vector2(0.5f, 1f);
        rt.anchoredPosition = new Vector2(0f, -195f);
        rt.sizeDelta = new Vector2(800f, countdownFontSize * 1.4f);

        // 描边：和大字同款，保证从背景里跳出来
        var outline = go.AddComponent<Outline>();
        outline.effectColor = countdownOutlineColor;
        outline.effectDistance = new Vector2(2f, -2f);
        outline.useGraphicAlpha = true;

        var t = go.AddComponent<Text>();
        t.font = UIHelpers.CJKFont();
        t.fontSize = countdownFontSize;
        t.fontStyle = FontStyle.Bold;
        t.alignment = TextAnchor.MiddleCenter;
        t.horizontalOverflow = HorizontalWrapMode.Overflow;
        t.verticalOverflow = VerticalWrapMode.Overflow;
        t.color = countdownColor;
        t.text = "";
        return t;
    }

    void OnWaveStarted(int waveNumber)
    {
        if (noticeText == null) return;

        int total = waveManager != null ? Mathf.Max(1, waveManager.TotalWaves) : 3;
        bool isLast = waveNumber >= total;

        // 【文案】普通波："第 N 波敌人即将来袭"
        //         最后一波："最后一波敌人，顶住"
        //   最后一波要单独措辞：玩家看到"最后一波"会立刻明白"打完就赢了"，
        //   紧张感和成就感都更强，比单纯显示数字有效 ✓
        noticeText.text = isLast
            ? "最后一波敌人，顶住"
            : $"第 {waveNumber} 波敌人即将来袭";

        // 【起始颜色】普通波随进度橙→红；最后一波直接给最红的警示色
        Color c = isLast
            ? lateWaveColor
            : Color.Lerp(earlyWaveColor, lateWaveColor,
                         Mathf.Clamp01((waveNumber - 1) / (float)Mathf.Max(1, total - 1)));

        noticeColorCache = c;      // 存下来：Update 每帧从它往白推
        noticeText.color = c;

        timer = duration;
    }

    void Update()
    {
        if (group == null) return;

        if (timer > 0f)
        {
            timer -= Time.deltaTime;
            float alpha = 1f;

            float elapsed = duration - timer;
            if (elapsed < fadeInTime) alpha = Mathf.Clamp01(elapsed / fadeInTime);
            else if (timer < fadeOutTime) alpha = Mathf.Clamp01(timer / fadeOutTime);
            group.alpha = alpha;

            // 【逐帧变大 + 变白】
            //   用 elapsed / duration 当进度 p（0→1），线性插值：
            //     · 缩放：startScale → endScale（0.85 → 1.15，约 +35%）
            //     · 颜色：起始警示色 → 接近白色（0.98 白，收尾最"亮"）
            //   为什么"变大 + 变白"：视觉上是"越来越近、越来越刺眼"，
            //   配合淡出，读起来像"喊完之后消散" ✓
            float p = Mathf.Clamp01(elapsed / Mathf.Max(0.01f, duration));
            transform.localScale = Vector3.one * Mathf.Lerp(startScale, endScale, p);

            if (noticeText != null)
            {
                Color baseColor = noticeColorCache;
                // 只把颜色往白里推，不改变原有的"波次递增红色"信息
                noticeText.color = Color.Lerp(baseColor, Color.white, Mathf.Clamp01(p * endWhiteness));
            }
        }
        else
        {
            group.alpha = 0f;
        }

        // ===== 【波前倒计时】每帧刷新（独立于大字的动画）=====
        RefreshCountdown();
    }

    /// <summary>
    /// 刷新"下一波还有 N 秒"的倒计时。
    ///
    /// 【什么时候显示】
    ///   · 开局备战期（PrepTimeRemaining > 0）
    ///   · 两波之间（NextWaveCountdown > 0）
    ///   · 其余时候（正在打）：隐藏
    ///
    /// 【文案统一成 "N 秒后敌人来袭"】（玩家要求）
    ///   以前两种情况分别写"秒后开始"和"下一波 N 秒"，
    ///   玩家要求统一 —— 而且"敌人来袭"比"开始"更有压迫感，和波次提醒的调性一致 ✓
    ///
    /// 【为什么用 Mathf.CeilToInt】倒计时从 20 开始，用 Ceil 才是"20,19,18..."
    ///   用 Floor 会变成"19,18,17"（少一秒），玩家觉得游戏偷了自己时间 ✗
    ///
    /// 【为什么大字显示时不隐藏倒计时】
    ///   大字只有 3 秒、且是"波次已开始"的提示，
    ///   而倒计时是"波次还没开始"—— 两者时间上不重叠（前者在波次开始时，后者在之前），
    ///   所以不会同时出现，不用特意互斥 ✓
    /// </summary>
    void RefreshCountdown()
    {
        if (countdownText == null || waveManager == null) return;

        float prep = waveManager.PrepTimeRemaining;
        float next = waveManager.NextWaveCountdown;

        // 两种情况文案相同，只有"取哪个剩余时间"不同 —— 合并成一个分支更简洁 ✓
        float remain = prep > 0.5f ? prep : (next > 0.5f ? next : 0f);

        if (remain > 0.5f)
        {
            int sec = Mathf.CeilToInt(remain);
            countdownText.text = $"{sec} 秒后敌人来袭";
            countdownText.gameObject.SetActive(true);
        }
        else
        {
            countdownText.text = "";
            countdownText.gameObject.SetActive(false);
        }
    }
}
