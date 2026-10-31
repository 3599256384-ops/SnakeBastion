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
    [SerializeField] float pitch = 58f;         // 俯视角（度）；与场景原相机 (0,13,-8) 看向原点的角度一致
    [SerializeField] float yaw = 0f;            // 水平朝向；MVP 不做环绕，留字段方便以后接 Q/E 旋转
    [SerializeField] float lookHeight = 0.6f;   // 注视点抬高量：让蛇略低于画面中心，视野更偏向前方
    [SerializeField] float smoothTime = 0.15f;  // 位置平滑时间（秒）；越大越“拖”，越小越硬跟
    [SerializeField] float rotateSmoothTime = 0.1f; // 朝向平滑时间常数（秒）

    [Header("缩放（鼠标滚轮）")]
    [SerializeField] float distance = 14f;      // 当前观察距离（相机到注视点的世界距离）
    [SerializeField] float minDistance = 6f;    // 拉近下限：再近就会穿进蛇身方块里
    [SerializeField] float maxDistance = 34f;   // 拉远上限：29×29 地图要能拉到这个距离才看得到全图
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
    [Range(0f, 0.5f)][SerializeField] float deadZoneRatio = 0.25f;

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

        currentDistance = Mathf.Clamp(distance, minDistance, maxDistance);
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

        Vector3 focus = FocusPoint();
        Vector3 desired = focus + OffsetDirection() * currentDistance;
        tr.position = Vector3.SmoothDamp(tr.position, desired, ref positionVelocity, smoothTime);

        // 朝向也做平滑：位置被 SmoothDamp 拖慢时，若朝向瞬时对齐会让人感觉相机在“甩头”
        Quaternion desiredRot = Quaternion.LookRotation(focus - tr.position, Vector3.up);
        float rotT = 1f - Mathf.Exp(-Time.deltaTime / Mathf.Max(0.0001f, rotateSmoothTime));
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

        float pitchRad = Mathf.Clamp(pitch, 1f, 89f) * Mathf.Deg2Rad;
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
    /// </summary>
    Vector3 OffsetDirection() => Quaternion.Euler(pitch, yaw, 0f) * Vector3.back;
}
