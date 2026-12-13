using UnityEngine;

/* =====================================================================
 * 跟随相机 FollowCamera（DEV-005）
 * ---------------------------------------------------------------------
 * 职责：平滑跟随蛇头移动，鼠标滚轮缩放视口（带最近/最远限制）。
 *
 * 做法：
 *   - 相机相对注视点保持一个固定俯角 pitch，距离 distance 由滚轮控制；
 *   - 注视点 = 蛇头方块“当前实际所在位置” + lookHeight（SnakeController.HeadViewWorldPos）；
 *   - 位置用 Vector3.SmoothDamp 平滑，朝向用帧率无关的指数平滑（1 - Exp(-dt/tau)）。
 *
 * 【踩过的坑：必须跟“方块的实际位置”，不能跟“逻辑格子”（初版就是这里错了）】
 *   蛇的逻辑格子是离散的——每 moveInterval（默认 0.35 秒）才整体跳一格。相机若盯逻辑格子，
 *   拿到的就是每 0.35 秒一次的“台阶式”目标：窜一格、停住、再窜一格；
 *   叠加 SmoothDamp 也只会变成“窜一下、停一下”，看起来一抽一抽。
 *   正确做法：跟方块被 UpdateViews 平滑插值后的真实位置（SnakeController.HeadViewWorldPos）。
 *   方块本身已经是连续运动，相机再叠一点阻尼才顺。
 *   —— 结论：跟随类相机要跟“玩家眼睛看到的东西（表现层的实际位置）”，而不是“模拟层的最终值”。
 *      表现层已经平滑过一次了，不要在它前面再制造一次台阶。
 *
 * 【为什么放在 LateUpdate】
 *   必须等蛇这一帧把方块位置更新完（SnakeController.UpdateViews）再摆相机，
 *   否则相机拍到的永远是上一帧的蛇，快速移动时会有说不清的滞后感。
 * ===================================================================== */
public class FollowCamera : MonoBehaviour
{
    /// <summary>
    /// 全局震动请求入口：任何脚本都能调用 CameraShake.Request(强度) 来"晃一下屏幕"。
    /// 为什么用静态事件而不是"找相机再调方法"：
    ///   1. 业务代码（核心受伤、敌人生成）不需要认识相机，耦合更低；
    ///   2. 场景里没有 FollowCamera（比如换了别的相机方案）时，事件没人订阅，自然静默不报错。
    /// 用法：CameraShake.Request(0.25f);
    /// </summary>
    public static event System.Action<float> OnShakeRequested;

    /// <summary>请求一次屏幕震动。strength 是"最大偏移量（世界单位）"，0.1~0.3 属于轻微。</summary>
    public static void RequestShake(float strength) => OnShakeRequested?.Invoke(strength);

    [Header("依赖")]
    [SerializeField] SnakeController target;   // 跟随目标（蛇）。留空则在 Start 自动在场景里找一个

    [Header("跟随")]
    [SerializeField] float pitch = 45f;         // 俯视角（度）；与场景原相机 (0,13,-8) 看向原点的角度一致
    [SerializeField] float yaw = 0f;            // 水平朝向；MVP 不做环绕，留字段方便以后接 Q/E 旋转

    [Header("第三人称背后视角（chaseYaw）")]
    // 【为什么加这个开关】
    //   原来的相机是"高空俯视 + 世界朝向固定（yaw=0 永远朝 +Z 看）"。
    //   问题是：蛇往任何方向走，画面方向都不变 —— 玩家感觉自己在"看地图"，而不是"在蛇身上"。
    //   打开后：相机水平朝向 = 蛇头朝向（始终在蛇背后看向前方），沉浸感明显更强。
    //   【关掉就完全回到旧行为】yaw 固定、pitch 用你调好的值，一行不改。
    [Tooltip("开启：相机始终在蛇背后看向前方（第三人称）。关闭：保持原来的固定俯视朝向")]
    [SerializeField] bool chaseBehind = true;

    [Tooltip("背后视角的默认俯角（度）。按截图效果给 14°：接近平视、能看清蛇身与前方道路")]
    [SerializeField] float chasePitch = 19f;

    [Tooltip("相机朝向跟随蛇转向的平滑时间（秒）。越大越\"懒得转\"，0.25~0.4 比较自然，太小会跟着蛇头抖动")]
    [SerializeField] float chaseYawSmoothTime = 0.9f;

    [Tooltip("视线抬高：相机看向蛇头前方多远的位置。给正数会让画面更偏\"看前方\"而不是\"盯着蛇头\"")]
    [SerializeField] float chaseLookAhead = 0f;

    [Tooltip("背后视角的基础距离（世界单位）。截图效果约等于原最近距离 6 + 2 = 8，贴近但不穿模")]
    [SerializeField] float chaseBaseDistance = 7f;

    [Header("随蛇身长度自动拉远")]
    // 【为什么要加】蛇越长，身体在画面里占的范围越大；固定距离下长蛇会顶出画面/看不见全身。
    //   做法：距离 = chaseBaseDistance + 蛇长 × 系数，并夹在 [minDistance, maxDistance] 内。
    //   "保持同等比例"：系数固定，所以蛇每长一节，镜头就按固定比例后退一点；
    //   到 autoDistanceMax 就不再退（避免放得太大 / 撑破画面）。
    [Tooltip("开启：相机距离随蛇身长度自动拉远（保持同等比例）。关闭：只用滚轮距离")]
    [SerializeField] bool autoDistanceByLength = true;

    [Tooltip("每 1 米蛇身额外拉远多少。0.35 左右比较温和；太大长蛇会退到看不清")]
    [SerializeField] float distancePerBodyLength = 0.35f;

    [Tooltip("自动拉远的距离上限（世界单位）。到顶就不再后退，避免放得过大")]
    [SerializeField] float autoDistanceMax = 20f;

    [Tooltip("第三人称时相机相对蛇头的最低高度。防止近水平视角穿进地面（0.8~1.5 合适）")]
    [SerializeField] float minChaseHeight = 1.2f;
    [SerializeField] float lookHeight = 0.6f;   // 注视点抬高量：让蛇略低于画面中心，视野更偏向前方
    [SerializeField] float smoothTime = 0.15f;  // 位置平滑时间（秒）；越大越“拖”，越小越硬跟
    [SerializeField] float rotateSmoothTime = 0.1f; // 朝向平滑时间常数（秒）

    [Header("缩放（鼠标滚轮）")]
    [SerializeField] float distance = 14f;      // 当前观察距离（相机到注视点的世界距离）
    [SerializeField] float minDistance = 6f;    // 拉近下限：再近就会穿进蛇身方块里
    [SerializeField] float maxDistance = 18f;   // 拉远上限：29×29 地图要能拉到这个距离才看得到全图
    [SerializeField] float zoomStep = 2f;       // 滚轮滚一格改变多少距离
    [SerializeField] float zoomSmoothTime = 0.12f; // 缩放平滑时间（秒）

    [Header("地图边界（防止看到地图外）")]
    // 打开后：把镜头"能看到的地面范围"限制在地图内 —— 到边缘就停住，蛇走回来再继续跟随。
    //
    // 【为什么不是"夹注视点"】
    //   注视点只是"画面正中心"落在地面的位置。只夹它的话，
    //   中心虽然在地图内，但画面四周照样会溢出到地图外 ✗（这是最初版本的错误）。
    //   真正要约束的是"画面四条边对应的地面位置"，所以这里从相机视锥反推：
    //     画面在地面上的覆盖矩形 ← 由 相机距离、俯角、FOV、屏幕宽高比 算出
    //     再让"覆盖矩形"整体不超出地图。
    [SerializeField] bool clampToMap = true;
    // 允许画面露出地图外的余量（世界单位）。
    // 0 = 严丝合缝不露；给一点正值（如 1~2）可以让边缘城墙完整入画，视觉上更自然。
    [SerializeField] float mapEdgeMargin = 0f;

    // —— 分方向的额外余量 ——
    // 【为什么需要】相机是斜着看的（pitch 58°），屏幕【下方】对应离相机更近的地面、
    // 屏幕【上方】对应更远的地面 —— 透视让下方能看到更多细节，玩家也更在意脚下区域。
    // 所以下边界常常需要"多放开一点"，否则蛇走到地图下缘时会被夹得太死、感觉没走到底。
    // 这些值加在 mapEdgeMargin 之上，只对对应方向生效。
    [Tooltip("下边界（蛇往 -Z 走的方向）额外放开多少。0 = 与其它方向一致")]
    [SerializeField] float extraMarginBottom = 0f;
    [Tooltip("上边界额外放开多少")]
    [SerializeField] float extraMarginTop = 0f;
    [Tooltip("左边界额外放开多少")]
    [SerializeField] float extraMarginLeft = 0f;
    [Tooltip("右边界额外放开多少")]
    [SerializeField] float extraMarginRight = 0f;

    [Header("软边界（减少“蛇贴边就不在中央”的突兀感）")]
    // 【要解决的问题】
    //   硬边界下，蛇一贴边相机就硬停，蛇会一直往画面边缘挤，越走越偏 —— 观感很怪。
    //   软边界的思路：把"蛇的屏幕位置"和"相机的可移动范围"解耦，
    //   允许相机在到达边界 *之前* 就提前减速/停住，让偏离发生得更平滑；
    //   同时给蛇一个"视觉安全区"：在安全区内相机完全不推挤，超出才按比例推。
    //
    // 安全区半径（占可见范围的比例，0~0.5）：
    //   0    = 蛇永远在正中央（相机立即跟随，会出现"贴边蛇还在中央"的硬切）
    //   0.25 = 蛇可以先偏出中心 25% 才推相机（推荐，观感自然）
    //   0.45 = 几乎不推相机，蛇能跑到很偏的位置
    [Range(0f, 0.5f)][SerializeField] float deadZoneRatio = 0.02f;

    [Header("屏幕震动")]
    // 震动衰减时间（秒）：一次震动在这个时间内线性衰减到 0。
    // 太长会让人晕，0.2~0.3 秒是"打击感刚好"的区间。
    [SerializeField] float shakeDuration = 0.22f;
    // 震动频率（次/秒）：用 Perlin 噪声而不是随机抖动，动作更顺滑、不抽搐
    [SerializeField] float shakeFrequency = 22f;
    // 震动上限：多次同时请求时取最大值，避免叠加到天旋地转
    [SerializeField] float shakeMaxStrength = 0.4f;

    [Header("开火后坐力")]
    // 炮塔开火时叠加的震动强度。刻意做得很小：
    // 射击是高频事件（每座塔 2 发/秒 × 可能 6 座塔），如果每次都抖得像核心挨打，
    // 画面会一直颤、很快让人头晕。0.03~0.06 刚好是"有后坐力但不烦"的区间。
    [SerializeField] float fireShakeStrength = 0.025f;
    // 开火震动的最短间隔（秒）：多座塔同时开火时，不要把 10 次震动挤在 1 帧里叠加，
    // 而是合并成"每 0.08 秒最多抖一次"，观感上更像持续的射击震动，而不是抽搐。
    [SerializeField] float fireShakeInterval = 0.08f;

    [Header("右键拖动视角（临时环绕）")]
    // 【设计原则：只做"叠加"，不改动你已经调好的自动跟随】
    //   自动跟随（FocusPoint 的边界夹取 / 死区 / SmoothDamp）整段照常运行，永远不关；
    //   按住右键只给"相机相对注视点的方向"加一个临时偏移（orbitYaw / orbitPitch），
    //   松开后这个偏移平滑回到 0 —— 也回到你现在的默认跟随视角。
    //   所以：跟随目标、边界、死区、缩放、震动全部不受影响，只是"镜头挂的角度"临时偏了。
    [Tooltip("每像素鼠标位移对应多少度水平环绕。0.25 左右较跟手")]
    [SerializeField] float orbitYawSensitivity = 0.22f;
    [Tooltip("每像素鼠标位移对应多少度俯仰。0.18 左右，比水平稍钝避免晕")]
    [SerializeField] float orbitPitchSensitivity = 0.21f;
    [Tooltip("俯角下限（度）：越小越接近平视。15° 保证相机始终俯视地面、不会翻上去仰头看天；"
           + "若想连画面上缘都不露出天空，调大到 ≥ 相机垂直 FOV 的一半（默认 FOV 60 → 30°）")]
    [SerializeField] float orbitMinPitch = 15f;
    [Tooltip("俯角上限（度）：越大越接近垂直俯视/钻地。给 85° 保证不会入地")]
    [SerializeField] float orbitMaxPitch = 68f;
    [Tooltip("拖动中位置平滑时间（秒）：越小越跟手；0.02 基本紧跟鼠标")]
    [SerializeField] float dragSmoothTime = 0.02f;
    [Tooltip("拖动中朝向平滑时间（秒）：0.03 让镜头紧跟但不瞬移")]
    [SerializeField] float dragRotateSmoothTime = 0.02f;
    [Tooltip("松开右键后，视角回正的平滑时间常数（秒）。0.18 顺滑且不拖沓")]
    [SerializeField] float returnSmoothTime = 0.18f;

    Transform tr;
    float currentDistance;        // 平滑后的实际距离（distance 是玩家滚轮设定的目标距离）
    float distanceVelocity;       // Vector3/float SmoothDamp 需要的外部速度缓存
    Vector3 positionVelocity;
    GridManager grid;             // 用来查地图边界（留空则自动找）

    // —— 震动状态 ——
    float shakeStrength;          // 本次震动剩余强度（线性衰减到 0）
    float shakeTimer;             // 剩余时间
    float shakeSeed;              // 每次震动的随机相位，避免每次都走同一条抖动轨迹
    float nextFireShakeTime;      // 下一次允许“开火震动”的时刻（节流用，见 fireShakeInterval）

    // —— 右键拖动视角状态 ——
    // 用"偏移"而不是直接改 pitch/yaw：pitch/yaw 是你在 Inspector 里调好的默认值，
    // 运行时不覆盖它们，松开右键后偏移归零 = 视角精确回到默认，绝不漂移。
    float orbitYaw;               // 当前水平环绕偏移（度），右键拖动时累积
    float orbitPitch;             // 当前俯仰偏移（度），右键拖动时累积
    bool rightHeld;               // 右键是否按住（用于区分"拖动中"和"回正中"）
    Vector2 lastMousePos;         // 上一帧鼠标位置：按下时先记录，避免第一帧把"按下前移动的距离"当成一次大跳变

    // —— 第三人称背后视角状态 ——
    float chaseYaw;               // 平滑后的"蛇背后朝向"（度）；0 表示还没初始化
    float chaseYawVelocity;       // SmoothDamp 用的速度缓存
    bool chaseYawInited;          // 是否已初始化（避免第一帧从 0 猛转到真实朝向）
    float autoDistanceBase;       // 自动拉远的基础距离（进入时取一次，避免滚轮与自动逻辑互相打架）

    void OnEnable()
    {
        OnShakeRequested += HandleShake;
        OnFireShakeRequested += RequestFireShake;
    }

    void OnDisable()
    {
        // 必须退订：静态事件持有本对象的方法引用，不退订会在相机销毁后仍被回调（MissingReference）
        OnShakeRequested -= HandleShake;
        OnFireShakeRequested -= RequestFireShake;
    }

    /// <summary>收到震动请求：重启震动计时，强度取"新请求"与"当前剩余"的较大值。</summary>
    void HandleShake(float strength)
    {
        shakeStrength = Mathf.Min(shakeMaxStrength, Mathf.Max(shakeStrength, strength));
        shakeTimer = shakeDuration;
        shakeSeed = Random.value * 100f; // 换个相位，连续震动时不会看起来像同一段动画
    }

    /// <summary>
    /// 炮塔开火的后坐力震动（带节流）。
    ///
    /// 【为什么开火震动要单独一个节流，而不是直接 RequestShake】
    ///   开火是"高频、可并发"的事件：6 座塔 × 2 发/秒 = 每秒 12 次请求。
    ///   如果每次都走 HandleShake，同一帧内连开 6 枪就会连续 6 次重置 shakeSeed，
    ///   结果是"抖动相位被反复打断"——视觉上反而像卡顿，而不是后坐力。
    ///   这里加一个最短间隔：无论多少座塔同时开火，每 fireShakeInterval 秒最多抖一次，
    ///   观感上就是"持续的射击震动"，而不是抽搐。（这和 AudioManager 里的音效节流是同一思路。）
    ///
    /// 【为什么用 unscaledTime】
    ///   结算时 timeScale = 0，若用 Time.time 则这个时间永远不前进，
    ///   会出现"游戏结束了还能触发震动"或"时间戳永远停在某个值"的怪现象。
    /// </summary>
    void RequestFireShake()
    {
        if (Time.unscaledTime < nextFireShakeTime) return;

        nextFireShakeTime = Time.unscaledTime + fireShakeInterval;
        HandleShake(fireShakeStrength);
    }

    /// <summary>供炮塔调用的开火震动入口（静态：业务代码不需要持有相机引用）。</summary>
    public static event System.Action OnFireShakeRequested;

    /// <summary>请求一次"开火震动"。场景里没有相机时静默跳过。</summary>
    public static void NotifyFire() => OnFireShakeRequested?.Invoke();

    void Start()
    {
        tr = transform;

        ValidateOrbitParams();

        currentDistance = Mathf.Clamp(distance, minDistance, maxDistance);

        // 【第三人称：开场就用贴近距离】
        //   否则会从 Inspector 里的 distance（14）开始，玩家一进场看到的是远景，
        //   再慢慢被自动拉远逻辑拉近 —— 开场就有一秒"镜头往前冲"的怪异感。
        if (chaseBehind)
        {
            currentDistance = Mathf.Clamp(chaseBaseDistance, minDistance, maxDistance);
            distance = currentDistance;
            autoDistanceBase = currentDistance;   // 同时锁住自动拉远的基数
        }
        distance = currentDistance;

        // 没接线时自动找一次：本脚本是后加的，新序列化字段在场景 YAML 里不存在，载入即 null
        if (target == null) target = FindObjectOfType<SnakeController>();
        if (target == null)
        {
            Debug.LogWarning("FollowCamera：场景里没找到 SnakeController，相机不会跟随（请给 target 字段接线）。");
            enabled = false;
            return;
        }

        // 开局直接贴到位，避免从场景里保存的旧位置“飞”过去
        Vector3 focus = FocusPoint();
        tr.position = focus + OffsetDirection() * currentDistance;
        tr.rotation = Quaternion.LookRotation(focus - tr.position, Vector3.up);
    }

    void LateUpdate()
    {
        if (target == null) { enabled = false; return; } // 目标被销毁：停掉，别每帧报空引用

        ReadZoom();
        ReadOrbitInput();   // 右键拖动：只累积一个"角度偏移"，不动 FocusPoint/边界/死区
        UpdateChaseYaw();       // 第三人称：算出"蛇背后"的水平朝向（chaseBehind 关闭时直接返回）
        UpdateAutoDistance();   // 随蛇长自动拉远（autoDistanceByLength 关闭时直接返回）

        Vector3 focus = FocusPoint();
        Vector3 desired = focus + OffsetDirection() * currentDistance;

        // 拖动中用更小的平滑时间：镜头紧跟鼠标（跟手）；松开后恢复你在 Inspector 里调好的默认值。
        // 注意：只是切换时间常数，SmoothDamp 的 velocity 状态不重置，所以切换瞬间不会跳变。
        float posSmoothTime = rightHeld ? dragSmoothTime : smoothTime;
        tr.position = Vector3.SmoothDamp(tr.position, desired, ref positionVelocity, posSmoothTime);

        // 【第三人称的高度保护】
        //   俯角降到 20° 后，相机几乎贴着地面平视；蛇走到低处/地形起伏时，
        //   相机会穿到地面以下，画面直接变成"从地底往上看"。
        //   这里给一个最低高度兜底：只抬 Y，不动 XZ —— 所以不影响跟随手感。
        if (chaseBehind)
        {
            float minY = tr.position.y;
            Vector3 headPos = target.HeadViewWorldPos;
            minY = headPos.y + minChaseHeight;
            if (tr.position.y < minY)
            {
                tr.position = new Vector3(tr.position.x, minY, tr.position.z);
            }
        }

        // 朝向也做平滑：位置被 SmoothDamp 拖慢时，若朝向瞬时对齐会让人感觉相机在“甩头”
        Quaternion desiredRot = Quaternion.LookRotation(focus - tr.position, Vector3.up);
        float rotTau = rightHeld ? dragRotateSmoothTime : rotateSmoothTime;
        float rotT = 1f - Mathf.Exp(-Time.deltaTime / Mathf.Max(0.0001f, rotTau));
        tr.rotation = Quaternion.Slerp(tr.rotation, desiredRot, rotT);

        // 震动放在最后：它只在“最终位置上”叠一个临时偏移，不参与 SmoothDamp，
        // 所以既不会污染平滑状态，也不会让相机"追着抖动跑"（否则镜头会越抖越偏）。
        ApplyShake();
    }

    /// <summary>
    /// 应用屏幕震动：用 Perlin 噪声生成平滑的三轴偏移，并随时间线性衰减。
    /// 为什么用 PerlinNoise 而不是 Random.insideUnitSphere：
    ///   随机数是"帧与帧之间乱跳"，看起来像画面撕裂；Perlin 噪声连续，像真实的震动。
    /// 为什么在 LateUpdate 里"每帧重新计算、不累加"：
    ///   如果每帧 tr.position += 偏移，偏移会一直累积，相机就飘走了。
    ///   正确做法是"基准位置（SmoothDamp 结果）+ 当帧偏移"，下一帧重新算基准。
    /// </summary>
    void ApplyShake()
    {
        if (shakeTimer <= 0f) return;

        shakeTimer -= Time.unscaledDeltaTime; // 用 unscaled：结算时 timeScale=0 也要能抖（失败演出）
        if (shakeTimer <= 0f)
        {
            shakeStrength = 0f;
            return;
        }

        float t = shakeTimer / Mathf.Max(0.0001f, shakeDuration); // 1 → 0 的衰减系数
        float amount = shakeStrength * t;                          // 线性衰减
        float time = Time.unscaledTime * shakeFrequency;

        // 用两条“不相干”的噪声曲线分别驱动 X 和 Y —— 两个种子必须不同，
        // 否则 nx 与 ny 会完全相同，抖动就变成沿 45° 对角线来回晃（一眼假）。
        float nx = Mathf.PerlinNoise(shakeSeed, time) * 2f - 1f;
        float ny = Mathf.PerlinNoise(shakeSeed + 37f, time) * 2f - 1f;

        // 只抖 X/Y（屏幕平面方向）：Z 是朝向纵深，抖起来会像"镜头忽远忽近"，很晕，所以固定为 0。
        tr.position += new Vector3(nx, ny, 0f) * amount;
    }

    /// <summary>
    /// 读鼠标滚轮并平滑改变观察距离。
    /// 用 Input.mouseScrollDelta.y 而不是 Input.GetAxis("Mouse ScrollWheel")：
    /// 前者不依赖 ProjectSettings/InputManager 里的轴配置，避免轴被改名或删掉后“滚轮静默失效”的坑。
    /// 滚轮向上为正 → 距离变小（拉近），符合“放大”的直觉。
    /// </summary>
    void ReadZoom()
    {
        float scroll = Input.mouseScrollDelta.y;
        if (Mathf.Abs(scroll) > 0.01f)
        {
            distance = Mathf.Clamp(distance - scroll * zoomStep, minDistance, maxDistance);
        }

        // 平滑逼近目标距离，避免滚一格画面“跳”一下
        currentDistance = Mathf.SmoothDamp(currentDistance, distance, ref distanceVelocity, zoomSmoothTime);
    }

    /// <summary>
    /// 兜底修正"旧场景里不存在的新序列化字段"。
    ///
    /// 【为什么要做】本脚本是后加到已有场景上的；类头注释里记过同一个坑：新字段在
    /// 场景 YAML 里没有对应条目，Unity 反序列化时会给值类型字段填 0（而不是代码里的默认值）。
    /// 如果 orbitMinPitch/orbitMaxPitch 变成 0，ReadOrbitInput 的夹取会把有效俯角压到 0
    /// → 相机平视看天，正好违反"不能看天/入地"的要求。这里在 Start 里把它们拉回安全值。
    /// 注意：脚本默认值在 Inspector 新建组件时是正常的，这个兜底只影响旧场景已有的组件实例。
    /// </summary>
    void ValidateOrbitParams()
    {
        // 下限/上限任一失效就恢复成代码默认值；同时保证 min < max。
        if (orbitMinPitch <= 0f) orbitMinPitch = 15f;
        if (orbitMaxPitch <= 0f) orbitMaxPitch = 68f;
        if (orbitMinPitch > orbitMaxPitch)
        {
            float t = orbitMinPitch; orbitMinPitch = orbitMaxPitch; orbitMaxPitch = t;
        }

        // 灵敏度为 0 时右键拖动完全没反应（同样可能是旧场景还原成 0），给回默认值。
        if (orbitYawSensitivity <= 0f) orbitYawSensitivity = 0.22f;
        if (orbitPitchSensitivity <= 0f) orbitPitchSensitivity = 0.21f;

        // 时间常数 ≤ 0 会让 Mathf/Exp 除零或平滑失效，拉回安全值。
        if (dragSmoothTime <= 0f) dragSmoothTime = 0.02f;
        if (dragRotateSmoothTime <= 0f) dragRotateSmoothTime = 0.02f;
        if (returnSmoothTime <= 0f) returnSmoothTime = 0.18f;
    }

    /// <summary>
    /// 右键拖动环绕（临时视角偏移）+ 松开后回正。
    ///
    /// 【帧率无关怎么做到的】
    ///   1) 拖动量来自"每帧鼠标像素位移"(Input.mousePosition 的差值)，这是一帧内真实发生的位移，
    ///      不是"每秒速度 × dt"。同一段鼠标移动，60 帧和 144 帧累积出的总角度相同 → 与帧率无关。
    ///   2) 松开后的回正用指数平滑：factor = 1 - Exp(-dt / tau)。
    ///      这是"每秒衰减到 1/e"的连续衰减，任意帧率下相同真实时间的回正程度一致 → 帧率无关。
    ///      （对比直接写 lerp(a, b, 0.1f)：每帧衰减 10%，帧率越高回得越快 ✗）
    ///
    /// 【为什么"自动跟随一直都在"】
    ///   这里只改 orbitYaw / orbitPitch 两个"角度偏移"，从不关闭跟随、不换注视点、不碰边界夹取。
    ///   FocusPoint() 照常每帧算蛇头位置并夹到地图内，SmoothDamp 照常跟随 —— 唯一变化是
    ///   OffsetDirection() 用 (pitch+偏移, yaw+偏移) 摆相机。松开后偏移归 0，精确回到默认视角。
    ///
    /// 【不能看天 / 不能入地】
    ///   把"最终俯角" = pitch + orbitPitch 夹在 [orbitMinPitch, orbitMaxPitch]：
    ///     · 下限（如 15°）：相机始终保持俯视，不会低到平视、更不会翻上去仰头看天。
    ///       注：15° 时画面上缘可能仍看得到远处地平线/天空（取决于 FOV），这是"镜头方向不朝天"
    ///       与"画面完全不露天空"的区别；要后者把下限调到 ≥ FOV/2（默认 60° FOV → 30°）。
    ///     · 上限（如 85°）：不会垂直向下钻进地面。
    ///   注意夹的是"叠加后的绝对角度"，所以即使你以后把默认 pitch 调大调小，约束依旧成立。
    /// </summary>
    void ReadOrbitInput()
    {
        // 旧版 Input Manager（项目 activeInputHandler=0），与 ReadZoom 的 Input.mouseScrollDelta 同一套。
        // 【为什么用 GetMouseButton(1) 当"每帧唯一真相源"，不用 Down/Up 事件配对】
        //   若玩家在窗口外松开右键，Up 事件会丢失 → 用 Down/Up 维护的 held 会永远卡在 true（视角再也回不去）。
        //   改成每帧直接读"当前是否按住"：不管中间发生过什么，松开后的下一帧必然进入回正，天然稳健。
        bool held = Input.GetMouseButton(1);

        if (held && !rightHeld)
        {
            // 刚按下这一帧：先锚定鼠标位置。否则 delta 会把"按下前那一刻到本帧"的移动
            // 当成一次拖动，镜头会突然猛地跳一下。
            // (Vector2) 显式转换：Input.mousePosition 是 Vector3，这里只需要屏幕平面的 x/y。
            lastMousePos = (Vector2)Input.mousePosition;
        }
        rightHeld = held;

        if (rightHeld)
        {
            Vector2 mouse = (Vector2)Input.mousePosition;
            Vector2 delta = mouse - lastMousePos;   // 本帧真实像素位移（帧率无关，见方法头注释）
            lastMousePos = mouse;

            // 方向按实测手感逐轴调整（两轴符号不同，是分别试出来的）：
            //   · 水平：鼠标右移 → 视角向右环绕（+yaw），"跟着镜头转"；
            //   · 俯仰：鼠标上移 → 俯角变小（更平视），"抓住场景拖动"。
            // 灵敏度数值不变，只是符号；夹取/回正/跟随逻辑完全不受影响。
            orbitYaw += delta.x * orbitYawSensitivity;
            orbitPitch -= delta.y * orbitPitchSensitivity;

            // 关键：夹"默认 pitch + 偏移"，保证不会看天/入地。
            // orbitPitch = Clamp(pitch+orbitPitch, min, max) - pitch  ⇒  绝对角度被限位，默认 pitch 保持不动。
            //
            // 【第三人称修正】基准角必须和 OffsetDirection() 里用的一致：
            //   chaseBehind 打开时基准是 chasePitch（默认 20°），不是 pitch（58°）。
            //   如果这里仍用 pitch 当基准，20° 会被夹到 [15,85] 的偏移区间之外，
            //   表现为"右键一拖就猛地跳到 58° 附近" ✗
            float basePitchForClamp = chaseBehind ? chasePitch : pitch;
            float minP = Mathf.Min(orbitMinPitch, orbitMaxPitch);
            float maxP = Mathf.Max(orbitMinPitch, orbitMaxPitch);
            orbitPitch = Mathf.Clamp(basePitchForClamp + orbitPitch, minP, maxP) - basePitchForClamp;

            // yaw 不设限（水平 360° 环绕是合理的，也不会看到天/地）；避免数值无限增大即可。
            if (orbitYaw > 360f || orbitYaw < -360f)
                orbitYaw = Mathf.Repeat(orbitYaw + 180f, 360f) - 180f;
        }
        else
        {
            // 松手后的回正：指数平滑，帧率无关。
            // 用足够小的阈值直接归零，避免"永远差一点点"导致每帧都在算、也避免残留偏移让视角慢慢歪。
            float tau = Mathf.Max(0.0001f, returnSmoothTime);
            float k = 1f - Mathf.Exp(-Time.deltaTime / tau);
            orbitYaw = Mathf.Lerp(orbitYaw, 0f, k);
            orbitPitch = Mathf.Lerp(orbitPitch, 0f, k);
            if (Mathf.Abs(orbitYaw) < 0.01f) orbitYaw = 0f;
            if (Mathf.Abs(orbitPitch) < 0.01f) orbitPitch = 0f;
        }
    }

    /// <summary>
    /// 相机注视点：蛇头方块当前的实际位置再抬高一点，并按需要夹到地图范围内。
    /// 用 HeadViewWorldPos（表现层的连续位置），不用 HeadWorldPos（逻辑格子，每 0.35 秒跳一次）——
    /// 这是“跟随要跟玩家看到的东西”的具体落点，详见类头注释里踩过的坑。
    ///
    /// 【为什么要夹取，而不是“到边界就完全不跟随”】
    ///   如果蛇走到地图边缘时相机硬停，蛇会离画面中心越来越远、最后跑出屏幕 —— 更糟。
    ///   正确做法是：**注视点横/纵各自独立夹取**（分轴夹取）。
    ///   比如蛇在地图右边、纵向居中：横向已到边（相机不再向右跟），纵向仍可自由跟随 ——
    ///   蛇贴着右墙上下走，画面依然流畅。这比整体锁死体验好得多。
    /// </summary>
    Vector3 FocusPoint()
    {
        // 蛇头（+ 抬高）在世界里的位置 —— 这是"相机希望看向"的点
        Vector3 headPoint = target.HeadViewWorldPos + Vector3.up * lookHeight;

        // 【第三人称：看向蛇头前方】
        //   如果只盯蛇头，蛇会一直在画面正中央偏下，前方道路被挤到画面上缘，看不到"要去哪"。
        //   把注视点沿前进方向前移 chaseLookAhead，画面自然变成"看向前方"。
        //   注意这里用的是 MoveDirectionWorld（平滑后的朝向），不是瞬时方向，避免镜头随蛇头抖。
        if (chaseBehind && chaseLookAhead > 0.01f)
        {
            Vector3 fwd = target.MoveDirectionWorld;
            fwd.y = 0f;
            if (fwd.sqrMagnitude > 0.0001f)
            {
                headPoint += fwd.normalized * chaseLookAhead;
            }
        }

        if (!clampToMap) return headPoint;

        if (grid == null) grid = FindObjectOfType<GridManager>();
        if (grid == null || grid.Width <= 0 || grid.Height <= 0) return headPoint; // 没地图信息：不夹，保持旧行为

        // ---- 1) 地图的世界范围 ----
        // 【注意坐标系】GridManager.GridToWorld 是**以地图中心为原点**的：
        //     worldX = (x - (Width-1)/2) * cellSize
        // 所以格心范围是 [-(W-1)/2, +(W-1)/2]，各外扩半格后地图边界是 [-W*cell/2, +W*cell/2]。
        float cell = Mathf.Max(0.0001f, grid.CellSize);
        float mapHalfW = grid.Width * cell * 0.5f + mapEdgeMargin;
        float mapHalfZ = grid.Height * cell * 0.5f + mapEdgeMargin;

        // ---- 2) 画面在地面上覆盖多大（梯形，远近两侧分开算）----
        float viewHalfW, viewNearZ, viewFarZ;
        MeasureGroundCoverage(out viewHalfW, out viewNearZ, out viewFarZ);

        // ---- 2.5) 第三人称降级：近水平视角下"看到天边"就不夹该方向 ----
        // 【为什么必须处理】
        //   chasePitch=20° 时，画面上缘的射线可能几乎与地面平行甚至朝上，
        //   MeasureGroundCoverage 会返回 99999（表示看到天边）。
        //   这个值代进 limit 会算出大负数 → 相机被钉死在地图中心，完全无法跟随 ✗
        //   处理方式：某一方向算不出有效覆盖，就放弃该方向的夹取（允许露一点地图外），
        //   优先保证"相机跟着蛇走"这个更重要的体验。
        const float InfinityLike = 9000f;
        if (chaseBehind)
        {
            if (viewFarZ > InfinityLike || viewHalfW > InfinityLike)
            {
                // 上边缘看到天边：不夹 Z（上下自由跟随）
                // 这里直接跳过整个边界夹取，比逐轴判断更安全（近水平视角本就不需要贴边限制）
                return headPoint;
            }
        }

        // ---- 3) 相机中心的移动极限 = 地图范围 内缩 画面半径 ----
        // 直觉：画面覆盖范围要整个装进地图里，所以中心最多移动到"地图边界 - 覆盖距离"。
        //
        // 【关键：上边界用 farZ、下边界用 nearZ】
        //   相机朝 +Z 看（yaw=0），所以：
        //     · 画面上方（远）= 世界 +Z → 用 viewFarZ
        //     · 画面下方（近）= 世界 -Z → 用 viewNearZ
        //   两者不相等，用错就会一边露白、一边夹得过死。
        float limitXPlus = mapHalfW - viewHalfW + extraMarginRight;
        float limitXMinus = -(mapHalfW - viewHalfW) - extraMarginLeft;
        float limitZPlus = mapHalfZ - viewFarZ + extraMarginTop;
        float limitZMinus = -(mapHalfZ - viewNearZ) - extraMarginBottom;

        // ---- 4) 死区（软边界）：蛇在安全区内时，相机中心完全不动 ----
        // 作用：蛇在画面中间来回小范围走动时，镜头不会跟着一抽一抽地晃。
        // 只有蛇偏离超过"安全区半径"之后，相机才开始追 —— 而且只追"超出的部分"。
        float deadX = viewHalfW * deadZoneRatio;
        // 纵向死区取远近两侧的较大值：不管蛇往上还是往下走，安全区都一样大
        float deadZ = Mathf.Max(viewNearZ, viewFarZ) * deadZoneRatio;

        // ---- 5) 组合：先算"扣掉死区后的目标"，再夹到移动极限 ----
        // DeadZone(x, r) 的语义：|x| 在 r 以内返回 0（相机不动）；超出则返回 x ∓ r（只追超出部分）。
        Vector3 focus = headPoint;

        // X 轴
        if (limitXPlus > limitXMinus)
        {
            float targetX = DeadZone(headPoint.x, deadX);
            focus.x = Mathf.Clamp(targetX, limitXMinus, limitXPlus);
        }
        else
        {
            // 画面比地图还宽（相机拉太远）：无论中心放哪都会露，固定在正中心，至少不抖。
            focus.x = 0f;
        }

        // Z 轴（下边界通常需要更多余量，见 extraMarginBottom）
        if (limitZPlus > limitZMinus)
        {
            float targetZ = DeadZone(headPoint.z, deadZ);
            focus.z = Mathf.Clamp(targetZ, limitZMinus, limitZPlus);
        }
        else
        {
            focus.z = 0f;
        }

        return focus;
    }

    /// <summary>
    /// 死区函数：把"蛇相对中心的位置"映射成"相机应该看向的位置"。
    ///   |value| ≤ radius        → 返回 0（相机保持不动，蛇在安全区内自由走动）
    ///   |value| > radius        → 返回 value - radius*Sign(value)（相机只追超出部分）
    /// 这样蛇从中心走到安全区边缘的过程中，镜头纹丝不动；越过边缘后才平滑地跟上去，
    /// 比"镜头死死锁在蛇身上"自然得多（这也是很多第三人称游戏的相机做法）。
    /// </summary>
    static float DeadZone(float value, float radius)
    {
        if (radius <= 0f) return value;                 // 死区关闭：相机始终对准目标
        if (Mathf.Abs(value) <= radius) return 0f;      // 在安全区内：不动

        // 超出部分：保留方向，减去安全区宽度
        return value - Mathf.Sign(value) * radius;
    }

    /// <summary>
    /// 算出"相机能看到的地面范围"，并且**区分远近两侧**（梯形，不是矩形）。
    ///
    /// 【为什么不能用对称近似】
    ///   最初我用的是一阶近似 depth = d·tan(fov/2) / sin(pitch)，假设上边缘和下边缘离注视点一样远。
    ///   但透视下地面覆盖是**梯形**：画面上边缘对应很远的地面、下边缘对应很近的地面，两者明显不等。
    ///   实测 d=20 / fov=60 / pitch=58 时：近似给 ±13.6，精确值是 上 21.3 / 下 10.0 —— 上边少算了 7.7！
    ///   结果就是"上边界总是露白"，只能靠手填 extraMarginTop = -4 去补。（这正是踩过的坑。）
    ///
    /// 【精确推导】
    ///   建立临时坐标系：相机在 C = (0, d·s, -d·c)，注视点 O = (0,0,0)，
    ///   其中 s = sin(pitch)、c = cos(pitch)。
    ///   图像平面上的一个点 P = (cx, cy·c, cy·s)（cx/cy 是相对画面中心的偏移）。
    ///   射线 C→P 的参数方程代入 y = 0 解出 t，再回代得到交点：
    ///       分母 denom = d·s − cy·c
    ///       t  = d·s / denom
    ///       x  = t · cx
    ///       z  = d·cy / denom
    ///   把四个角（±w, ±h）各代一次，取包围盒就得到真实覆盖范围。
    ///   注意 denom ≤ 0 表示这条射线朝上、打不到地面（pitch 太小时会出现），要单独兜底。
    /// </summary>
    /// <param name="halfWidth">横向半宽（取左右角的较大值，因为上边缘更宽）</param>
    /// <param name="nearDist">下边缘（近侧）到注视点的地面距离，正值</param>
    /// <param name="farDist">上边缘（远侧）到注视点的地面距离，正值</param>
    void MeasureGroundCoverage(out float halfWidth, out float nearDist, out float farDist)
    {
        halfWidth = 0f;
        nearDist = 0f;
        farDist = 0f;

        Camera cam = Camera.main;
        float d = Mathf.Max(0.01f, currentDistance);

        // 垂直 FOV：优先用真正在渲染的相机；没有相机就退回 60° 的经验值
        float fov = cam != null ? cam.fieldOfView : 60f;
        float aspect = cam != null
            ? cam.aspect
            : (Screen.height > 0 ? (float)Screen.width / Screen.height : 16f / 9f);

        // 【右键拖动时仍用"默认 pitch"，刻意不用 pitch+orbitPitch】
        //   边界夹取描述的是"画面覆盖多大地面"，属于自动跟随的基础几何，应保持稳定。
        //   若随拖动改用有效角度：俯角被拖小时 farZ 会爆炸式变大 → limit 变负 → 相机被钉死在中心，
        //   拖动反而卡住不动。固定用默认 pitch，右键期间边界行为与你调好的一致，只是镜头角度临时偏了。
        //
        // 【第三人称】这里必须用 chasePitch（20°）而不是 pitch（58°），否则几何完全对不上。
        //   但 20° 近水平时，画面上缘的射线可能根本打不到地面（看到天边），
        //   此时 GroundPoint 返回 99999 → limit 变负 → 相机被钉死在中心。
        //   所以下面加了一道"看到天边就不夹该方向"的降级处理，避免近水平视角下相机卡死。
        float basePitchGeo = chaseBehind ? chasePitch : pitch;
        float pitchRad = Mathf.Clamp(basePitchGeo, 1f, 89f) * Mathf.Deg2Rad;
        float s = Mathf.Sin(pitchRad);
        float c = Mathf.Cos(pitchRad);
        float tanHalf = Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad);

        // 图像平面上的半高 / 半宽
        float h = d * tanHalf;
        float w = d * tanHalf * aspect;

        // 把图像平面上的一个偏移点 (cx, cy) 投到地面，返回交点相对注视点的 (x, z)
        Vector2 GroundPoint(float cx, float cy)
        {
            float denom = d * s - cy * c;

            // 分母 ≤ 0：这条射线与地面平行或朝上，永远打不到地面。
            // 用一个很大的值表示"看到天边"，后续夹取时会让 limit 变成负数 → 相机固定在中心。
            if (denom <= 0.001f) return new Vector2(99999f, 99999f);

            float t = d * s / denom;
            return new Vector2(t * cx, d * cy / denom);
        }

        // 四个角：上排是"远"（cy = +h），下排是"近"（cy = -h）
        Vector2 topLeft = GroundPoint(-w, h);
        Vector2 topRight = GroundPoint(w, h);
        Vector2 bottomLeft = GroundPoint(-w, -h);
        Vector2 bottomRight = GroundPoint(w, -h);

        // 横向：用**画面中心线**的宽度，而不是最宽的上边缘。
        //
        // 【为什么不能取四个角的最大值】
        //   真实地面覆盖是梯形：上边缘最宽、下边缘最窄。如果按最宽处夹，
        //   limitX = mapHalfW - 最宽半宽 会算得过小甚至变负数 →
        //   相机被死死钉在地图正中，左右完全不能动 ✗（这是踩过的坑）
        //   实测 d=20/fov=60/16:9 时：上边缘 32.1、中心 20.5、下边缘 15.1，
        //   地图半宽 29.5 → 用 32.1 会得到 limit = -2.6（负数，动不了）。
        //
        // 用中心线宽度（20.5）的代价：画面最上方那一条会略微超出地图左右边界。
        // 但这个超出量很小，且只发生在"画面上边缘的角落"，视觉上几乎看不出；
        // 相比"左右完全不能动"，这是明显更好的取舍。
        halfWidth = w; // 中心线处的半宽 = 图像平面半宽（横向投影不改变长度）

        // 纵向：上边缘取正值最大、下边缘取负值绝对值最大
        farDist = Mathf.Max(topLeft.y, topRight.y);
        nearDist = Mathf.Abs(Mathf.Min(bottomLeft.y, bottomRight.y));
    }

    /// <summary>
    /// “注视点 → 相机”的单位方向，由俯角 pitch 和水平角 yaw 决定。
    /// 推导：先让相机按同样角度旋转，再取它的本地“后方”(Vector3.back)。
    /// 相机本地后方 = -本地前向，而相机是沿本地前向看注视点的，
    /// 所以这个方向正好是“从注视点指向相机”，相机位置 = 注视点 + 该方向 × 距离。
    /// 例：pitch=58 时该方向 ≈ (0, 0.85, -0.53)，即相机在注视点的后上方。
    ///
    /// 【右键拖动叠加】这里用"默认角度 + 临时偏移"作为有效角度。
    /// pitch/yaw 是 Inspector 里调好的默认值，运行时绝不覆盖；orbitYaw/orbitPitch 只在按住右键时非零，
    /// 松开后平滑回到 0 —— 于是 OffsetDirection 自动回到默认方向，视角精确复位。
    /// 这一行是整个功能与"自动跟随"唯一的交汇点：其余（FocusPoint/边界/死区/缩放/震动）全部不变。
    /// </summary>
    Vector3 OffsetDirection()
    {
        // 【第三人称】chaseBehind 打开时，水平角用"蛇背后朝向"替代固定的 yaw，
        // 俯角用 chasePitch 替代 pitch —— 这样相机永远站在蛇的背后看向前方。
        // 关闭时两个值原样使用，行为与改造前完全一致（可随时回滚）。
        float baseYaw = chaseBehind ? chaseYaw : yaw;
        float basePitch = chaseBehind ? chasePitch : pitch;

        float effectivePitch = basePitch + orbitPitch;
        float effectiveYaw = baseYaw + orbitYaw;
        return Quaternion.Euler(effectivePitch, effectiveYaw, 0f) * Vector3.back;
    }

    /// <summary>
    /// 计算"蛇背后"的水平朝向（度），并做平滑。
    ///
    /// 【为什么取反 + 180】
    ///   moveDir 是蛇头的**前进方向**；相机要站在它背后，所以朝向应该是前进方向的反向。
    ///   Quaternion.LookRotation 里 yaw 的含义是"看向哪个水平方向"，
    ///   因此 yaw = 前进方向的 atan2 + 180°。
    ///
    /// 【为什么要平滑，而且平滑的是"角度"不是"方向向量"】
    ///   蛇头每帧都在微调朝向，直接用会让镜头持续小幅抖动（晕）。
    ///   而角度做 Mathf.SmoothDamp 有个坑：359° → 1° 会被当成"转了一大圈"。
    ///   所以先做 ±180° 归一化求最短转角，再平滑 —— 这样跨 0° 也是走最短路径。
    /// </summary>
    void UpdateChaseYaw()
    {
        if (!chaseBehind || target == null) return;

        Vector3 dir = target.MoveDirectionWorld;
        dir.y = 0f;
        // 蛇刚出生/静止时方向可能是零向量：保持上一帧朝向，别把相机甩到原点
        if (dir.sqrMagnitude < 0.0001f) return;
        dir.Normalize();

        // 目标：相机在蛇的**背后**、朝蛇前进的方向看。
        //
        // 【为什么直接用 Atan2，不加 180°】
        //   OffsetDirection() = Euler(pitch, yaw, 0) * Vector3.back，
        //   yaw=0 时相机位于注视点的 -Z 方向、看向 +Z。
        //   蛇朝 +Z 前进 → Atan2(0,1)=0° → 相机在 -Z（蛇背后）✓ 方向天然一致。
        //   （早先误加了 180°，结果相机跑到蛇**前面**反着看——已修正）
        float targetYaw = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
        targetYaw = Mathf.Repeat(targetYaw + 180f, 360f) - 180f;   // 归一到 (-180, 180]

        if (!chaseYawInited)
        {
            // 第一帧直接对齐：否则相机会从 0° 慢慢转到真实朝向，开场就是一个大幅甩镜头
            chaseYaw = targetYaw;
            chaseYawInited = true;
            return;
        }

        // 求最短转角（避免 359°→1° 绕远路）
        float delta = Mathf.Repeat(targetYaw - chaseYaw + 180f, 360f) - 180f;
        float smoothTarget = chaseYaw + delta;

        chaseYaw = Mathf.SmoothDamp(chaseYaw, smoothTarget, ref chaseYawVelocity,
                                    Mathf.Max(0.01f, chaseYawSmoothTime));
        chaseYaw = Mathf.Repeat(chaseYaw + 180f, 360f) - 180f;
    }

    /// <summary>
    /// 根据蛇身长度计算"应该拉多远"，并平滑写入 distance。
    ///
    /// 【设计意图（玩家要求）】
    ///   "视角可以随着蛇身长长一点点往后延伸，但是保持同等比例"——
    ///   所以是线性：distance = 基础距离 + 蛇长 × 每米系数。
    ///   "延伸到一定程度就不再延伸，避免撑破"——所以夹一个 autoDistanceMax 上限。
    ///
    /// 【为什么用 autoDistanceBase 而不是直接用 distance】
    ///   distance 会被滚轮改。如果每帧都拿 distance 当基数再加蛇长，
    ///   滚轮和自动拉远会互相累加，越滚越远（正反馈）。
    ///   所以进入自动模式时锁一次基数，之后自动拉远只在这个基数上算。
    /// </summary>
    void UpdateAutoDistance()
    {
        if (!autoDistanceByLength || target == null) return;

        // 【基数取一次并锁住】
        //   distance 会被滚轮改。如果每帧拿 distance 当基数再加蛇长，
        //   滚轮和自动拉远会互相累加，越滚越远（正反馈）。
        //   第三人称用 chaseBaseDistance（8），旧俯视模式用进入时的 distance。
        if (autoDistanceBase <= 0f)
        {
            autoDistanceBase = chaseBehind ? chaseBaseDistance : distance;
        }

        float bodyLen = target.BodyLengthWorld;
        float wanted = autoDistanceBase + bodyLen * distancePerBodyLength;
        // 上限同时受 maxDistance（滚轮上限）和 autoDistanceMax（自动上限）约束
        float cap = Mathf.Min(maxDistance, Mathf.Max(minDistance, autoDistanceMax));
        distance = Mathf.Clamp(wanted, minDistance, cap);
    }
}
