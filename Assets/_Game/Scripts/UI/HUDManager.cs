using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement; // 重开用：LoadScene 重载当前场景

/* =====================================================================
 * 基础 HUD —— HUDManager（DEV-007）
 * ---------------------------------------------------------------------
 * 职责：把关键运行时数值显示在屏幕上，让 DEV-001/002/003 的验收能直接肉眼确认。
 *   1. 防御能量（订阅 EnergyManager.OnEnergyChanged，能量一变就刷新）
 *   2. 核心血量 / 最大血量；核心被打掉时显示“游戏失败”提示文字
 *   3. 开发期信息（可关）：蛇长、驻守/移动状态、炮塔编辑模式是否开启
 *
 * 【为什么用 OnGUI 而不是 Canvas + TextMeshPro】
 *   MVP 阶段这样零资源、零场景搭建：不用建 Canvas、不用导入 TMP 资源包
 *   （AGENTS.md 又明令禁止引入第三方包），挂上组件就能看。
 *   它的缺点是不适合做正式美术界面，所以后续换成 Canvas 时，只需替换本文件的
 *   绘制部分（OnGUI），BuildLines 里“取哪些数据、什么条件显示”的逻辑可以原样保留。
 *
 * 【分辨率自适应：IMGUI 的坑，也是最容易写错的地方】
 *   OnGUI 的坐标单位是“Game 视图的真实像素”，不是虚拟分辨率、也不是屏幕比例。
 *   所以只要写死像素尺寸（比如 340×280），在 1920×1080 下它只占左上角一小块，
 *   但把 Game 视图调成同样 16:10、像素却少很多的窗口时，同一块框就会占掉半个屏幕。
 *   解决办法：按“当前视图高度 ÷ 基准高度(referenceHeight)”算一个缩放系数，
 *   字号、面板宽高、边距全部乘这个系数，任何分辨率下面板占屏比例都一致。
 *   —— 正式 UI 会用 Canvas + CanvasScaler 的 “Scale With Screen Size” 达到同样效果；
 *      这里因为是 IMGUI 调试面板，所以自己算这个比例。
 *
 * 【为什么能量用事件、核心血量直接读】
 *   EnergyManager 当初就为此设计了 OnEnergyChanged 事件（见该类注释），订阅即可，
 *   不需要每帧轮询；而 CoreManager 目前没有血量变化事件，读的是一个 int 属性，
 *   开销可忽略，所以直接读。以后要给核心加受伤事件（比如做受伤闪红），
 *   把 BuildLines 里那行读值换成事件缓存值即可。
 * ===================================================================== */
public class HUDManager : MonoBehaviour
{
    [Header("依赖")]
    [SerializeField] CoreManager core;        // 提供核心血量与失败判定
    [SerializeField] WaveManager waveManager; // 提供波次进度与胜利判定（留空自动找）

    [Header("显示")]
    [SerializeField] int fontSize = 18;          // 基准字号（在 referenceHeight 这个高度下的字号）

    [Header("分辨率自适应")]
    [SerializeField] float referenceHeight = 1080f; // 基准视图高度：1080 = 1080p，最常见
    [SerializeField] float minScale = 0.6f;         // 缩放下限：窗口拖得很小时别让字小到看不清
    [SerializeField] float maxScale = 2.5f;         // 缩放上限：窗口很大时别让面板撑满整屏

    [Header("结算（胜负 + 重开）")]
    // 结算时盖在整屏上的黑色遮罩透明度（0 = 不遮、1 = 全黑）。
    // 0.72 左右：场景和 HUD 还隐约看得见，但注意力会被标题吸住。
    [SerializeField] float endOverlayAlpha = 0.72f;
    // 标题字号 = 基准字号 × 这个倍数（最终还会再乘分辨率缩放）
    [SerializeField] float endTitleScale = 3.2f;
    [SerializeField] Color victoryColor = new Color(1f, 0.85f, 0.3f); // 胜利：金色
    [SerializeField] Color defeatColor = new Color(1f, 0.34f, 0.3f);  // 失败：红色

    Font cjkFont;             // 动态创建的中文字体（见 EnsureFont）

    // —— 结算状态 ——
    bool endShown;            // 是否已经进入“结算”状态（只进入一次，用来冻结时间）

    /// <summary>
    /// 结算界面是否正在显示。
    /// 【给 PauseMenu 用】游戏中按 Esc 暂停，但结算后 Esc 应该归 HUDManager 管（回主菜单）。
    /// 两者都监听 Esc，必须有个明确的"谁生效"判据 —— 就是这里 ✓
    /// </summary>
    public bool IsEndScreenShowing => endShown;

    GUIStyle endTitleStyle;   // 结算大标题样式（懒加载，随分辨率重建）
    GUIStyle endSubStyle;     // 结算副标题样式
    float endStyleScale = -1f;// 上面两个样式是按哪个缩放系数建的

    void Start()
    {
        // 【必须先做】把时间恢复成 1：上一次结束（失败/胜利）时我们把 timeScale 冻结成了 0，
        // 而它是**全局状态**，重载场景不会自动还原 —— 不清就会“重开之后整局静止”。
        Time.timeScale = 1f;
        endShown = false;

        // 依赖没接线时各自自动找一次：本脚本是后加到场景的，
        // 新序列化字段在场景 YAML 里不存在，载入时是 null，必须兜底
        if (core == null) core = FindObjectOfType<CoreManager>();
        if (waveManager == null) waveManager = FindObjectOfType<WaveManager>();
    }

    void OnDestroy()
    {
        // 运行时动态创建的字体不再使用时手动释放，避免反复进出 Play 模式堆积资源
        if (cjkFont != null) Destroy(cjkFont);
    }

    /// <summary>
    /// 每帧检查“游戏是否结束”，并处理重开按键。
    /// 用 Update 而不是 OnGUI 做逻辑：OnGUI 每帧可能被调用多次（不同类型的 GUI 事件），
    /// 在里面改状态或读按键容易重复触发；Update 每帧只会执行一次。
    /// </summary>
    void Update()
    {
        CheckGameEnd();

        // 只有结算之后 R 才有效：避免玩家打得好好的手滑按到 R 直接重开
        if (endShown && Input.GetKeyDown(KeyCode.R)) RestartGame();
        // 【回主菜单】按 Esc 或 M 都能回，符合"退出当前对局"的直觉
        if (endShown && (Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.M)))
            BackToMenu();
    }

    void OnGUI()
    {
        // 只画结算界面。常驻 HUD（能量/蛇长/状态/核心血条/波次）已迁到 uGUI 独立组件：
        //   EnergyUI / SnakeInfoUI / CoreHealthBarUI / WaveNoticeUI
        if (endShown) DrawEndScreen(Scale());
    }

    /// <summary>统一计算分辨率缩放系数（结算界面用）。</summary>
    float Scale() =>
        Mathf.Clamp(Screen.height / Mathf.Max(1f, referenceHeight), minScale, maxScale);

    #region 核心血条

    #endregion

    #region 结算（A1）

    /// <summary>核心血量归零 = 失败；全部波次清空且场上无活敌 = 胜利（后者由 WaveManager.IsVictory 判定）。</summary>
    bool IsGameOver
    {
        get
        {
            if (core != null && core.IsDead) return true;
            return waveManager != null && waveManager.IsVictory;
        }
    }

    /// <summary>是不是“胜利”结局。核心被摧毁优先级更高（万一同时成立，按失败显示）。</summary>
    bool IsVictoryNow => core == null || !core.IsDead;

    /// <summary>
    /// 检测游戏是否结束；结束时**只做一次**进入结算的动作。
    /// 冻结世界用的是 Time.timeScale = 0（全局）：蛇、敌人、炮塔、波次协程全部自动停住，
    /// 不需要去每个脚本里加“结束了就别动”的判断 —— 这是 A1 里最省事、最不容易漏的做法。
    /// 注意 UnityEngine 的 Update/OnGUI/Input 不受 timeScale 影响，所以结算界面和 R 键照常工作。
    /// </summary>
    void CheckGameEnd()
    {
        if (endShown || !IsGameOver) return;

        endShown = true;

        bool victory = IsVictoryNow;

        // ===== 【通关后解锁下一关】（玩家要求：关卡进度要能推进）=====
        // 【为什么放在这里】这是"游戏确实赢了"的唯一判定点：
        //   · IsGameOver 已确认（核心活着 且 波次全清）
        //   · 只执行一次（endShown 已经置 true）
        // 【为什么用 WaveManager.AppliedLevel 而不是 GameProgress.CurrentLevel】
        //   前者是"本局真正玩的那一关"，后者是"玩家在选关界面点的"。
        //   如果中途有切换/兜底逻辑，两者可能不同 —— 记录实际玩过的那关才准确 ✓
        if (victory && waveManager != null && waveManager.AppliedLevel != null)
        {
            GameProgress.MarkCleared(waveManager.AppliedLevel);
            Debug.Log($"【进度】已通关「{waveManager.AppliedLevel.levelName}」，下一关已解锁。");
        }

        // 结算音效：必须在 timeScale=0 **之前**播，否则 AudioManager 里用 unscaledTime 无妨，
        // 但我们的"节流"逻辑用的是 unscaledTime，本来就不受影响 —— 放这里只是为了语义清晰。
        if (victory) AudioManager.Instance?.PlayVictory();
        else AudioManager.Instance?.PlayDefeat();

        Time.timeScale = 0f;

        Debug.Log(victory
            ? "【结算】全部波次清空 —— 胜利！按 R 重新开始。"
            : "【结算】核心被摧毁 —— 失败。按 R 重新开始。");
    }

    /// <summary>
    /// 重开：重载当前场景。
    /// 为什么用“整场景重载”而不是手动重置各个系统：蛇、能量、核心、波次、对象池
    /// 全都会回到初始状态，不会漏掉某个系统的残留状态（代价只是重新加载一帧）。
    /// </summary>
    void RestartGame()
    {
        Time.timeScale = 1f; // 先恢复时间，否则重载出来的新场景仍然是冻结的

        int index = SceneManager.GetActiveScene().buildIndex;

        // 场景不在 Build Settings 里时 LoadScene 会直接报错、且什么都不会发生。
        // 提前检查并给出人能看懂的提示（打包时这个场景也必须加进列表）。
        if (index < 0 || !Application.CanStreamedLevelBeLoaded(index))
        {
            Debug.LogWarning("HUDManager：当前场景不在 Build Settings 里，无法重开。" +
                             "请用 File → Build Settings → Add Open Scenes 添加后再试。");
            return;
        }

        SceneManager.LoadScene(index);
    }

    /// <summary>
    /// 回主菜单：加载 MainMenu 场景。
    ///
    /// 【为什么要这个功能】原来结算界面只有"按 R 重新开始"，
    ///   玩家赢了之后只能重玩同一关，没法去选下一关 —— 关卡进度就卡死了 ✗
    ///
    /// 【为什么不用 SceneManager.LoadScene("MainMenu") 直接传名字】
    ///   名字拼错时 LoadScene 会抛异常、且什么都不发生。
    ///   先用 CanStreamedLevelBeLoaded 检查，能给出人能看懂的提示 ✓
    /// </summary>
    void BackToMenu()
    {
        Time.timeScale = 1f;   // 先恢复时间，否则主菜单加载出来仍然是冻结的

        const string menuScene = "MainMenu";

        if (Application.CanStreamedLevelBeLoaded(menuScene))
        {
            SceneManager.LoadScene(menuScene);
            return;
        }

        Debug.LogWarning($"HUDManager：场景「{menuScene}」不在 Build Settings 里，无法返回主菜单。" +
                         "请用 File → Build Settings → Add Open Scenes 添加 MainMenu。");
    }

    /// <summary>画结算界面：全屏半透明黑幕 + 居中大标题 + 波次小结 + 重开提示。</summary>
    void DrawEndScreen(float scale)
    {
        EnsureEndStyles(scale);

        bool victory = IsVictoryNow;

        // ① 黑幕：用内置的 Texture2D.whiteTexture（纯白 1×1）+ GUI.color 着色，
        //    不需要任何美术资源；改 GUI.color 的 alpha 就是透明度。
        Color prevColor = GUI.color;
        GUI.color = new Color(0f, 0f, 0f, endOverlayAlpha);
        GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), Texture2D.whiteTexture);
        GUI.color = prevColor;

        // ② 文字：用“整屏宽 + 居中对齐”的 Rect 排版 —— 不用算文字宽度，
        //    任何分辨率、任何字体下都天然居中。
        float titleH = endTitleStyle.fontSize * 1.5f;
        float subH = endSubStyle.fontSize * 1.6f;
        float totalH = titleH + subH * 2f;

        // 0.36 而不是正中：视觉重心略偏上更舒服，下方也留出了空间
        float y = (Screen.height - totalH) * 0.36f;

        endTitleStyle.normal.textColor = victory ? victoryColor : defeatColor;
        GUI.Label(new Rect(0f, y, Screen.width, titleH), victory ? "守 住 了 ！" : "核 心 被 摧 毁", endTitleStyle);
        y += titleH;

        if (waveManager != null)
        {
            GUI.Label(new Rect(0f, y, Screen.width, subH),
                      $"坚持了 {waveManager.CurrentWave} / {waveManager.TotalWaves} 波", endSubStyle);
            y += subH;
        }

        // 【两个选项都给】R 重玩同一关、Esc/M 回主菜单选下一关。
        //   通关的玩家更想去打下一关，所以两个都要 ✓
        GUI.Label(new Rect(0f, y, Screen.width, subH), "<b>按 R 重新开始　|　按 Esc 返回主菜单</b>", endSubStyle);
    }

    /// <summary>懒加载结算用的两个字体样式（随分辨率重建，和 labelStyle 同一套思路）。</summary>
    void EnsureEndStyles(float scale)
    {
        if (endTitleStyle != null && Mathf.Approximately(endStyleScale, scale)) return;

        endStyleScale = scale;

        endTitleStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = Mathf.Max(12, Mathf.RoundToInt(fontSize * scale * endTitleScale)),
            alignment = TextAnchor.MiddleCenter,
            fontStyle = FontStyle.Bold,
            richText = true,
        };
        endTitleStyle.font = EnsureFont();

        endSubStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = Mathf.Max(10, Mathf.RoundToInt(fontSize * scale * 1.15f)),
            alignment = TextAnchor.MiddleCenter,
            richText = true,
        };
        endSubStyle.font = EnsureFont();
        endSubStyle.normal.textColor = new Color(0.92f, 0.92f, 0.92f);
    }

    #endregion

    /// <summary>
    /// 拼“波次”那一行文本。备战期显示倒计时——玩家此刻最想知道的是“我还有几秒可以去吃球”，
    /// 而不是“一共几波”。单独抽成一个方法，是为了让 BuildLines 保持“一行一件事”的清单式结构。
    /// </summary>
    string BuildWaveText(int total)
    {
        if (waveManager.CurrentWave > 0)
        {
            return $"波次：{waveManager.CurrentWave} / {total}"
                 + (waveManager.IsWaveCleared ? "（本波已清空）" : "");
        }

        if (waveManager.PrepTimeRemaining > 0.05f)
        {
            // 向上取整：显示“还剩 1 秒”会一直持续到真正开打那一刻，
            // 不会出现倒计时写着 0 秒、敌人却还没出来的空档。
            return $"波次：备战中（第 1 波还有 {Mathf.CeilToInt(waveManager.PrepTimeRemaining)} 秒，共 {total} 波）";
        }

        // 还没开始、也不在倒计时（例如 autoStart=false，等外部调 StartAllWaves）
        return $"波次：准备中（共 {total} 波）";
    }

    /// <summary>
    /// 保证中文能正常显示。
    /// Unity 内置的 GUI 字体（Arial）本身不含中文字形，某些机器上会画成方块，
    /// 所以这里优先用系统里的中文字体动态建一个；建不出来就退回默认字体（英文数字仍然正常）。
    /// 只在首次 OnGUI（或分辨率变化）时建一次并缓存，避免每帧创建字体。
    /// 注意：这里按“基准字号”建字体即可 —— 动态字体会按 GUIStyle.fontSize 现取对应大小的字形，
    /// 所以分辨率变化只需要改 style.fontSize，不需要重建字体。
    /// </summary>
    Font EnsureFont()
    {
        if (cjkFont != null) return cjkFont;

        // 按优先级尝试常见中文字体：微软雅黑 / 黑体 / 宋体
        string[] candidates = { "Microsoft YaHei", "SimHei", "SimSun" };
        for (int i = 0; i < candidates.Length; i++)
        {
            cjkFont = Font.CreateDynamicFontFromOSFont(candidates[i], fontSize);
            if (cjkFont != null) return cjkFont;
        }

        // 都没找到：返回 null 表示沿用 GUIStyle 原来的字体（不报错、不影响英文数字显示）
        return null;
    }
}
