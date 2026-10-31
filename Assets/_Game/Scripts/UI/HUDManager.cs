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
    [SerializeField] EnergyManager energy;    // 提供能量值（订阅事件）
    [SerializeField] CoreManager core;        // 提供核心血量与失败判定
    [SerializeField] SnakeController snake;   // 提供蛇长 / 驻守 / 炮塔模式（开发期信息）
    [SerializeField] WaveManager waveManager; // 提供波次进度与胜利判定（留空自动找）

    [Header("显示")]
    [SerializeField] bool showDebugInfo = true;  // 是否显示蛇长、驻守状态、炮塔编辑模式等开发期信息
    [SerializeField] int fontSize = 18;          // 基准字号（在 referenceHeight 这个高度下的字号）
    [SerializeField] Vector2 margin = new Vector2(12f, 12f); // 基准边距（距屏幕左上角）

    [Header("分辨率自适应")]
    [SerializeField] float referenceHeight = 1080f; // 基准视图高度：1080 = 1080p，最常见
    [SerializeField] float minScale = 0.6f;         // 缩放下限：窗口拖得很小时别让字小到看不清
    [SerializeField] float maxScale = 2.5f;         // 缩放上限：窗口很大时别让面板撑满整屏

    [Header("结算（A1：胜负 + 重开）")]
    // 结算时盖在整屏上的黑色遮罩透明度（0 = 不遮、1 = 全黑）。
    // 0.72 左右：场景和 HUD 还隐约看得见，但注意力会被标题吸住。
    [SerializeField] float endOverlayAlpha = 0.72f;
    // 标题字号 = 基准字号 × 这个倍数（最终还会再乘分辨率缩放）
    [SerializeField] float endTitleScale = 3.2f;
    [SerializeField] Color victoryColor = new Color(1f, 0.85f, 0.3f); // 胜利：金色
    [SerializeField] Color defeatColor = new Color(1f, 0.34f, 0.3f);  // 失败：红色

    string energyText;        // 能量文本缓存：由事件刷新，OnGUI 每帧直接画，不做字符串拼接
    GUIStyle labelStyle;      // 懒加载：GUIStyle 要用到 GUI.skin，只能在 OnGUI 里首次创建
    float labelStyleScale = -1f; // labelStyle 是按哪个缩放系数建的；分辨率变了要重建，否则字号不跟着变
    Font cjkFont;             // 动态创建的中文字体（见 EnsureFont）

    // —— 结算状态 ——
    bool endShown;            // 是否已经进入“结算”状态（只进入一次，用来冻结时间）
    GUIStyle endTitleStyle;   // 结算大标题样式（懒加载，随分辨率重建）
    GUIStyle endSubStyle;     // 结算副标题样式
    float endStyleScale = -1f;// 上面两个样式是按哪个缩放系数建的

    // 复用的“待显示文本行”列表。每帧 Clear 再填，而不是每帧 new List：
    // 这是项目中反复强调的热路径 GC 习惯（每帧分配会持续制造垃圾，让 GC 频繁触发掉帧）。
    readonly List<string> lines = new List<string>();

    void Start()
    {
        // 【必须先做】把时间恢复成 1：上一次结束（失败/胜利）时我们把 timeScale 冻结成了 0，
        // 而它是**全局状态**，重载场景不会自动还原 —— 不清就会“重开之后整局静止”。
        Time.timeScale = 1f;
        endShown = false;

        // 依赖没接线时各自自动找一次：本脚本是后加到场景的，
        // 新序列化字段在场景 YAML 里不存在，载入时是 null，必须兜底
        if (energy == null) energy = FindObjectOfType<EnergyManager>();
        if (core == null) core = FindObjectOfType<CoreManager>();
        if (snake == null) snake = FindObjectOfType<SnakeController>();
        if (waveManager == null) waveManager = FindObjectOfType<WaveManager>();

        if (energy != null)
        {
            // 订阅“能量变化”：这正是 EnergyManager 设计该事件的用途，UI 不需要每帧轮询
            energy.OnEnergyChanged += HandleEnergyChanged;
            HandleEnergyChanged(energy.DefenseEnergy); // 先取一次现值，避免开局那一帧显示空
        }
        else
        {
            Debug.LogWarning("HUDManager：场景里没找到 EnergyManager，能量数值无法显示（请给 energy 字段接线）。");
        }

        if (core == null) Debug.LogWarning("HUDManager：场景里没找到 CoreManager，核心血量无法显示。");
    }

    void OnDestroy()
    {
        // 必须退订：事件持有本对象的委托引用，不退订会在本对象销毁后仍然被回调（报 MissingReference）
        if (energy != null) energy.OnEnergyChanged -= HandleEnergyChanged;

        // 运行时动态创建的字体不再使用时手动释放，避免反复进出 Play 模式堆积资源
        if (cjkFont != null) Destroy(cjkFont);
    }

    /// <summary>能量变化回调（由 EnergyManager 的事件触发）：只更新文本缓存。</summary>
    void HandleEnergyChanged(int value)
    {
        energyText = $"防御能量：{value}";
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
    }

    void OnGUI()
    {
        // —— 第 1 步：算分辨率缩放系数（见类头注释“分辨率自适应”）——
        // 用 Screen.height（Game 视图当前像素高度）除以基准高度。
        // Clamp 是为了两头兜底：窗口太小不至于字看不见，窗口太大不至于面板铺满屏幕。
        float scale = Mathf.Clamp(Screen.height / Mathf.Max(1f, referenceHeight), minScale, maxScale);

        if (labelStyle == null || !Mathf.Approximately(labelStyleScale, scale))
        {
            // 复制默认 label 样式再改字号/富文本：直接改 GUI.skin 会影响全局 IMGUI 外观。
            // 动态字体（EnsureFont 创建的那种）会按 style.fontSize 现取字形，所以字号可以随分辨率变。
            labelStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = Mathf.Max(8, Mathf.RoundToInt(fontSize * scale)),
                richText = true   // 允许 <color=...> 这类富文本标签
            };
            labelStyle.font = EnsureFont();
            labelStyleScale = scale;
        }

        // —— 第 2 步：先整理内容，再交给 GUILayout 自己排版 ——
        // 踩过的坑：上一版是我自己“猜”面板高度（行数 × 字号 × 1.35），猜小了就把最后一行截掉。
        // 正确做法：BeginArea 只用来划定绘制/裁剪区域，真正的背景面板是里面的
        // GUILayout.BeginVertical(GUI.skin.box) —— GUILayout 会把组的高度算成“内容真实高度”，
        // 所以无论几行、无论是否折行，都恰好包住文字，不会截断、也不会留一大块空白。
        BuildLines();

        // 宽度随分辨率缩放，但永远不超过屏幕宽度（不够宽时文字会自动折行，面板随之变高，仍不会被截）
        float panelWidth = Mathf.Min(340f * scale, Screen.width - margin.x * scale * 2f - 8f);

        // 区域高度给足（屏幕剩余高度），它只是裁剪范围；可见的框由里面的组决定
        float areaHeight = Mathf.Max(1f, Screen.height - margin.y * scale * 2f);

        GUILayout.BeginArea(new Rect(margin.x * scale, margin.y * scale, panelWidth, areaHeight));

        GUILayout.BeginVertical(GUI.skin.box); // 背景框：高度自动 = 内容高度

        for (int i = 0; i < lines.Count; i++)
        {
            GUILayout.Label(lines[i], labelStyle);
        }

        // 核心血条画在文字下方：数字告诉"精确值"，血条告诉"还剩多少比例"——两者互补。
        // 放在面板里（而不是屏幕顶部中间）是为了跟核心信息挨在一起，眼睛不用来回找。
        DrawCoreBar(scale);

        GUILayout.EndVertical();
        GUILayout.EndArea();

        // —— 第 3 步：结算界面（如果有）——
        // 画在最上层：它会盖住上面的调试面板，符合“结算时只看结果”的预期。
        if (endShown) DrawEndScreen(scale);
    }

    #region 核心血条

    /// <summary>
    /// 用 IMGUI 画一条横向血条（零资源：纯色块拼出来，不需要任何贴图）。
    /// 结构：底槽（深灰）→ 血量（按比例，颜色随血量变化：绿→橙→红）
    /// 高 8×scale 像素，太细看不清、太粗显得笨重。
    /// </summary>
    void DrawCoreBar(float scale)
    {
        if (core == null || core.MaxHp <= 0) return;

        float barHeight = 8f * scale;
        float barWidth = Mathf.Min(300f * scale, Screen.width - margin.x * scale * 4f);
        if (barWidth < 40f) return; // 窗口太窄就不画血条（挤成一条线反而更难看）

        // GUILayout 里拿一个横条的空间：GUILayout.Height 让这个 Rect 只占固定高度，
        // ExpandWidth(true) 让它撑满面板宽度
        Rect row = GUILayoutUtility.GetRect(barWidth, barHeight, GUILayout.ExpandWidth(true));
        row.height = barHeight; // 保险：某些 GUISkin 下 GetRect 返回的高度可能被撑大

        // ① 底槽：用内置的 whiteTexture 着色，不需要美术资源
        //    注意 OnGUI 的坐标原点在左上角、y 向下，所以"往下画" = y 增大
        Color prev = GUI.color;
        GUI.color = new Color(0f, 0f, 0f, 0.55f);
        GUI.DrawTexture(row, Texture2D.whiteTexture);

        // ② 血量条：宽度 = 比例 × 总宽
        float ratio = Mathf.Clamp01((float)core.CurrentHp / core.MaxHp);
        Rect fill = new Rect(row.x, row.y, row.width * ratio, row.height);
        GUI.color = CoreBarColor(ratio);
        GUI.DrawTexture(fill, Texture2D.whiteTexture);

        // ③ 边框：四条细线拼一个框（比再画一层贴图省事，也不依赖 Editor skin 的 box）
        GUI.color = new Color(1f, 1f, 1f, 0.35f);
        float border = Mathf.Max(1f, scale);
        GUI.DrawTexture(new Rect(row.x, row.y, row.width, border), Texture2D.whiteTexture);
        GUI.DrawTexture(new Rect(row.x, row.yMax - border, row.width, border), Texture2D.whiteTexture);

        GUI.color = prev; // 必须还原：GUI.color 是全局状态，不还原会把后面所有 UI 都染色
    }

    /// <summary>
    /// 血条颜色：绿（安全）→ 橙（警戒）→ 红（危险）。
    /// 分段线性插值，比"三档硬切"看着舒服，也让"血量在掉"这件事连续可感。
    /// </summary>
    static Color CoreBarColor(float ratio)
    {
        Color green = new Color(0.35f, 0.85f, 0.35f);
        Color orange = new Color(1f, 0.7f, 0.2f);
        Color red = new Color(1f, 0.25f, 0.2f);

        if (ratio > 0.6f) return Color.Lerp(orange, green, (ratio - 0.6f) / 0.4f); // 60%~100%
        return Color.Lerp(red, orange, ratio / 0.6f);                              // 0%~60%
    }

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

        GUI.Label(new Rect(0f, y, Screen.width, subH), "<b>按 R 重新开始</b>", endSubStyle);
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
    /// 把这一帧要显示的文本整理成若干行（写进复用的 lines 列表）。
    /// 与“怎么画”分开写的好处：数据来源与显示条件集中在这里，绘制只是循环画字符串。
    /// 以后换成 Canvas + Text 时，本方法可以原样保留，只替换 OnGUI。
    /// </summary>
    void BuildLines()
    {
        lines.Clear();

        lines.Add(string.IsNullOrEmpty(energyText) ? "防御能量：--" : energyText);

        if (core != null)
        {
            // 核心血量：正在挨打 → 红字 + 警告；血量低于 1/3 → 橙字提示。
            // 为什么要这样：玩家的镜头多半在别处忙，必须让“核心危险”在 HUD 上自己喊出来，
            // 否则等他注意到时，核心往往已经掉了一半血。
            int hp = core.CurrentHp;
            bool low = core.MaxHp > 0 && hp * 3 <= core.MaxHp;

            if (core.IsUnderAttack)
            {
                lines.Add($"<color=#FF5A5A>核心血量：{hp} / {core.MaxHp}  ⚠ 正在受到攻击</color>");
            }
            else if (low)
            {
                // 危险优先于“恢复中”显示：血量告急比“正在回血”更重要
                lines.Add($"<color=#FFB35A>核心血量：{hp} / {core.MaxHp}（危险）</color>");
            }
            else if (core.IsRegenerating)
            {
                // 给玩家一个正反馈：守住别被啃，核心会自己慢慢回血
                lines.Add($"<color=#7CFF7C>核心血量：{hp} / {core.MaxHp}（恢复中）</color>");
            }
            else
            {
                lines.Add($"核心血量：{hp} / {core.MaxHp}");
            }
        }

        if (waveManager != null)
        {
            lines.Add(BuildWaveText(waveManager.TotalWaves));

            // 备战期（第一波出来之前）额外给一条操作提示：这是玩家唯一的“发育窗口”，
            // 不提示的话新手很容易站在原地等敌人出现，把这段已经加长的备战期白白浪费掉。
            if (waveManager.CurrentWave <= 0 && waveManager.PrepTimeRemaining > 0f)
            {
                lines.Add("<color=#FFD84D>备战期：先去吃场上的能量球 → 点底部卡片（炮塔 / 长身）</color>");
            }
        }

        if (showDebugInfo && snake != null)
        {
            lines.Add($"蛇长：{snake.NodeCount} 节");
            // 眩晕优先显示：它才是玩家此刻最关心的“为什么按方向键不动”。
            // 原因由 SnakeController.LastBlockReason 给出（地图边界/核心/自己的身体/敌人），
            // 这样撞墙和撞敌人不会都只显示一句含糊的“不能移动”。
            if (snake.IsStunned)
            {
                string hit = string.IsNullOrEmpty(snake.LastBlockReason) ? "障碍" : snake.LastBlockReason;
                lines.Add($"<color=#FF8A8A>状态：眩晕（撞到{hit}）</color>");
            }
            else if (snake.IsStationary) lines.Add("状态：驻守（全速开火）");
            else lines.Add("状态：移动（0.35 倍射速）");

            if (snake.IsTurretEditMode)
            {
                lines.Add("<color=#FFD84D>炮塔编辑待命：点击蛇身中段建造（再点一次卡片可取消）</color>");
            }
        }

        // 胜负提示：核心血量归零 = 失败；全部波次清空且场上无活敌 = 胜利（MVP 的“基础胜负判定”）。
        // 完整的结算界面（重开按钮、动画）在后续迭代，这里先满足 DEV-007 的验收要求。
        if (core != null && core.IsDead)
        {
            lines.Add("<color=#FF5A5A><b>核心已被摧毁 —— 游戏失败</b></color>");
        }
        else if (waveManager != null && waveManager.IsVictory)
        {
            lines.Add("<color=#7CFF7C><b>全部波次已清空 —— 胜利</b></color>");
        }
    }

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
