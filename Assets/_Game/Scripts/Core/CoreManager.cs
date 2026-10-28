using UnityEngine;

/* =====================================================================
 * 中央核心管理器 CoreManager
 * ---------------------------------------------------------------------
 * 职责：
 *   1. 占据地图中央 1 格——它是敌人进攻的最终目标、玩家要守护的对象
 *   2. 维护核心血量（初始 20），提供 TakeDamage（受伤）接口
 *   3. 生成核心的 3D 视觉（蓝色发光球）
 *
 * 以后：敌人寻路以“核心格子”为终点；敌人到达后周期性调用 TakeDamage。
 * 核心格子默认自动取地图正中心（奇数尺寸时正好在世界原点）。
 * ===================================================================== */
public class CoreManager : MonoBehaviour
{
    [Header("依赖")]
    [SerializeField] GridManager grid;
    [SerializeField] GameObject coreViewPrefab; // 核心视觉预制体（蓝色发光球）
    [SerializeField] Transform viewRoot;        // 父物体，留空自动创建

    [Header("核心参数")]
    [SerializeField] int maxHp = 20;            // 核心最大血量
    // 核心格子：默认 (-1,-1) 表示“自动取地图中心”；想手动指定可在 Inspector 改
    [SerializeField] Vector2Int coreGrid = new Vector2Int(-1, -1);

    [Header("受击反馈")]
    // 被敌人啃到时核心整颗闪一下的颜色（红）：让“核心正在挨打”在画面里看得见。
    // 这正是原来 TakeDamage 里留的接入点（“以后：触发受伤闪红”）。
    [SerializeField] Color hitFlashColor = new Color(1f, 0.25f, 0.2f);
    [SerializeField] float hitFlashDuration = 0.15f; // 闪红时长（秒）；敌人每 1 秒啃一次，0.15 刚好闪一下
    // “最近挨打后多少秒内算正在受到攻击”——HUD 用它显示警告（要比啃咬间隔长，否则会一闪一闪）
    [SerializeField] float underAttackWindow = 1.5f;

    [Header("核心恢复")]
    // 每隔 regenInterval 秒恢复 regenAmount 点血，但“挨打之后”要等 regenDelayAfterHit 秒才重新开始累计。
    // 【数值怎么定的（按当前配置算）】
    //   威胁：1 个敌人在核心旁 = coreDamage 1 / coreAttackInterval 1 秒 = 1 HP/秒 → 20 血 20 秒见底。
    //   · 1 血 / 15 秒 = 0.067 HP/秒，只有单个敌人 DPS 的 6.7%，整局（3 波）大约只回 2 点（10%）——几乎感觉不到。
    //   · 1 血 / 10 秒 = 0.1  HP/秒，约 10%，整局回 4~6 点（20~30%）——守得住的玩家能感到“喘回来了”。
    //   · 任何情况都不要超过约 0.2 HP/秒（即 1 血/5 秒）：否则净掉血只剩 0.8 HP/秒，漏怪惩罚被稀释太多。
    //   所以默认取 10 秒；想更宽松就调 8 秒，想要你原本的保守值就调回 15 秒。
    [SerializeField] int regenAmount = 1;
    [SerializeField] float regenInterval = 10f;
    // 挨打后多久才重新开始累计（0 = 一直在恢复）。
    // 为什么要这个延迟：低速率回血唯一有意义的场合是“战斗间隙”——
    // 把恢复集中在清完场之后，才有“守住了一波”的回报感；否则就变成“被啃的时候也在回血”，
    // 数字上没意义、观感上也怪。
    [SerializeField] float regenDelayAfterHit = 3f;

    [Header("受击震屏")]
    // 核心挨打时的屏幕震动强度（世界单位）。核心是"最重要的东西"，抖得比子弹命中明显一点。
    [SerializeField] float hitShakeStrength = 0.18f;

    [Header("低血危险脉冲")]
    // 血量低于这个比例时，核心开始"呼吸发光"（提示玩家快撑不住了）
    [Range(0f, 1f)][SerializeField] float dangerThreshold = 0.33f;
    // 脉冲速度（每秒循环次数）：0.6 ≈ 一次呼吸 1.7 秒，够慢、不烦躁
    [SerializeField] float dangerPulseSpeed = 0.6f;
    // 脉冲时核心缩放的最大放大量（0.06 = 放大 6%）
    [SerializeField] float dangerPulseScale = 0.06f;

    int currentHp;       // 当前血量
    GameObject view;     // 核心 3D 视觉实例

    // —— 受击反馈（纯表现）——
    // 与蛇身/敌人用的是同一套做法：MaterialPropertyBlock 覆盖颜色，不复制材质；
    // 褪色时 SetPropertyBlock(null) 清掉覆盖就自动回到材质本身的颜色（不需要缓存原色）。
    static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    Renderer viewRenderer;
    MaterialPropertyBlock mpb;
    float hitFlashTimer;
    float lastHitTime = float.NegativeInfinity; // 从没挨过打（用负无穷表示，IsUnderAttack 就自然是 false）
    float regenTimer;                           // 距离下一次回血已经累计了多久
    Vector3 baseScale;                          // 核心的原始缩放（危险脉冲在它基础上放大，避免累积变形）
    bool dangerPulsing;                         // 上一帧是否处于"危险脉冲"状态（用于只在切换时记录基准缩放）

    /// <summary>核心所在格子（敌人寻路的终点）。</summary>
    public Vector2Int CoreGrid => coreGrid;

    /// <summary>当前血量（UI 读取显示）。</summary>
    public int CurrentHp => currentHp;

    /// <summary>最大血量。</summary>
    public int MaxHp => maxHp;

    /// <summary>核心是否已被摧毁（用于判定游戏失败）。</summary>
    public bool IsDead => currentHp <= 0;

    /// <summary>
    /// 核心是否“正在受到攻击”（最近 underAttackWindow 秒内挨过打）。
    /// 给 HUD 用：玩家的镜头多半不在核心这边，必须让“核心危险”这件事在界面上自己喊出来，
    /// 否则等玩家发现时往往已经掉了一半血。
    /// </summary>
    public bool IsUnderAttack => Time.time - lastHitTime <= underAttackWindow;

    /// <summary>
    /// 核心是否“正在恢复中”（已脱离战斗、血量未满，正在累计下一次回血）。
    /// HUD 用它显示“（恢复中）”，让玩家知道“保持清场就能回血”，而不只是被动挨打。
    /// </summary>
    public bool IsRegenerating => currentHp > 0 && currentHp < maxHp && Time.time - lastHitTime >= regenDelayAfterHit;

    void Start()
    {
        // 未手动指定格子：自动取地图正中心。
        // (Width-1)/2：12→5、13→6，正好是中心那格的索引。
        if (coreGrid.x < 0)
        {
            coreGrid = new Vector2Int((grid.Width - 1) / 2, (grid.Height - 1) / 2);
        }

        currentHp = maxHp;

        if (viewRoot == null)
        {
            var go = new GameObject("CoreRoot");
            go.transform.SetParent(transform, false);
            viewRoot = go.transform;
        }

        // 生成核心视觉，放在中心格、抬高半个身位“坐”在地面上
        view = Instantiate(coreViewPrefab, viewRoot);
        view.name = "Core";
        view.transform.position = grid.GridToWorld(coreGrid) + Vector3.up * 0.5f;

        // 受击反馈用的渲染器与属性块（视觉是预制体实例，所以从子物体里找）
        viewRenderer = view.GetComponentInChildren<Renderer>();
        mpb = new MaterialPropertyBlock();

        // 记下原始缩放：危险脉冲是在它基础上乘系数，不能拿"已经在抖的缩放"再乘（会越抖越大）
        baseScale = view.transform.localScale;
    }

    void Update()
    {
        UpdateHitFlash();
        UpdateRegen();
        UpdateDangerPulse();
    }

    /// <summary>
    /// 低血危险脉冲：血量低于 dangerThreshold 时，核心像心脏一样缓慢放大缩小。
    ///
    /// 【为什么这个反馈有用】
    ///   玩家的镜头多半不在核心这边。数字变大变红还不够醒目，而"呼吸"是一种
    ///   人眼在余光里也能察觉的运动——它在说"这里快撑不住了"。
    ///
    /// 【实现要点：必须基于 baseScale，而不是自身的当前缩放】
    ///   若写成 transform.localScale *= 1.06，每帧都会在上一次的结果上再乘，
    ///   缩放会指数级膨胀（几秒后核心就变成一个巨球）。正确做法是每帧从基准重算：
    ///   localScale = baseScale × (1 + 波幅)。
    ///   这是"用绝对值重建、不要累加"的经典场景（相机震动用的也是同一个原则）。
    /// </summary>
    void UpdateDangerPulse()
    {
        if (view == null) return;

        bool danger = currentHp > 0 && maxHp > 0 && (float)currentHp / maxHp <= dangerThreshold;

        if (!danger)
        {
            // 刚脱离危险：把缩放还原成基准（不还原的话会永远停在"放大一半"的状态）
            if (dangerPulsing)
            {
                view.transform.localScale = baseScale;
                dangerPulsing = false;
            }
            return;
        }

        dangerPulsing = true;

        // Sin 在 0~2π 循环：用 unscaledTime 而不是 time，结算冻结后不会突然卡在某个形状上
        float wave = Mathf.Sin(Time.time * dangerPulseSpeed * Mathf.PI * 2f);
        float k = 1f + wave * dangerPulseScale; // 0.94 ~ 1.06 之间呼吸
        view.transform.localScale = baseScale * k;
    }

    /// <summary>
    /// 核心回血：挨打后静默 regenDelayAfterHit 秒，然后每 regenInterval 秒恢复 regenAmount 点。
    /// 几个细节：
    ///   - 满血或已被摧毁时直接返回并清零进度：不做无意义的累计（也避免“满血时攒着、一挨打就立刻回一点”）；
    ///   - 挨打会把进度清零：所以一次被啃不只是掉 1 血，还会“重新等 3 秒 + 再等 10 秒”，让漏怪真的有代价；
    ///   - 只在 Update 里做一次减法，没有协程、没有每帧分配。
    /// </summary>
    void UpdateRegen()
    {
        if (currentHp <= 0 || currentHp >= maxHp)
        {
            regenTimer = 0f;
            return;
        }

        if (regenInterval <= 0f) return; // 间隔配成 0：视为关闭回血（避免下面变成每帧回血）

        if (Time.time - lastHitTime < regenDelayAfterHit)
        {
            regenTimer = 0f; // 刚挨打：从头开始等
            return;
        }

        regenTimer += Time.deltaTime;
        if (regenTimer < regenInterval) return;

        regenTimer = 0f;
        currentHp = Mathf.Min(maxHp, currentHp + regenAmount);
    }

    /// <summary>
    /// 核心受到伤害（敌人到达核心后周期性调用）。
    /// amount：本次扣血量；返回核心是否因此被摧毁。
    /// </summary>
    public bool TakeDamage(int amount)
    {
        if (currentHp <= 0) return false;          // 已摧毁，不再重复处理

        currentHp = Mathf.Max(0, currentHp - amount); // 夹到 0，不出现负数

        lastHitTime = Time.time; // 记下挨打时刻：HUD 靠 IsUnderAttack 显示“正在受到攻击”
        FlashOnHit();

        // 核心挨打音效：这是玩家最需要被提醒的声音（镜头可能不在这边）
        AudioManager.Instance?.PlayCoreHit();

        // 屏幕震动：让"核心被啃"这件事在身体上也能感觉到（音效 + 震屏 + 闪红，三重反馈）
        FollowCamera.RequestShake(hitShakeStrength);

        return currentHp <= 0;
    }

    /// <summary>
    /// 被啃到时闪一下红（纯表现）：套一个红色属性块覆盖，褪色交给 UpdateHitFlash。
    /// 以后接音效/震屏，也挂在这里（“挨打了”这件事只有一个触发点）。
    /// </summary>
    void FlashOnHit()
    {
        if (viewRenderer == null || mpb == null) return;

        hitFlashTimer = hitFlashDuration;

        mpb.Clear();
        mpb.SetColor(BaseColorId, hitFlashColor);
        viewRenderer.SetPropertyBlock(mpb);
    }

    /// <summary>
    /// 推进闪红计时；闪完清掉属性块覆盖，回到核心原本的颜色（蓝）。
    /// 平时一帧只做一次 if 判断，只有真在闪的那 0.15 秒里才写渲染器。
    /// </summary>
    void UpdateHitFlash()
    {
        if (hitFlashTimer <= 0f) return;

        hitFlashTimer -= Time.deltaTime;
        if (hitFlashTimer > 0f) return;

        hitFlashTimer = 0f;
        if (viewRenderer != null) viewRenderer.SetPropertyBlock(null); // null = 清除覆盖，恢复原色
    }
}
