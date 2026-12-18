using UnityEngine;

/* =====================================================================
 * 炮塔第一视角相机 TurretFirstPersonCamera
 * ---------------------------------------------------------------------
 * 按住 Shift 驻守时，把相机切到"某座炮塔的枪口视角"：
 *   · 相机位于炮塔后上方，朝向由鼠标位移累积的 yaw/pitch 决定
 *   · 鼠标被锁定在屏幕中央，屏幕中心显示准星
 *   · 开火时施加后坐力：镜头瞬间上抬 + 抖动 + 缓慢回正
 *   · 松开 Shift 立刻切回 FollowCamera（第三人称）
 *
 * 【为什么改成"相对鼠标"而不是"鼠标指向地面点"】
 *   旧做法：相机朝向 = 炮塔 → 鼠标地面点。
 *   但鼠标射线是由相机发出的 —— 相机一转，同一个屏幕位置的射线打到的地面点就变了，
 *   炮塔又跟着转向，相机再转……形成反馈回路。
 *   表现就是"鼠标动一点点，镜头就转很多圈" ✗
 *
 *   现在改成 FPS 的标准做法：
 *     · 鼠标的**位移量**（Mouse X / Mouse Y）累积成 yaw / pitch
 *     · 相机朝向只由 yaw / pitch 决定，不再反过来读鼠标射线
 *     · 瞄准方向 = 屏幕中心射线打到地面的点 → 没有回路 ✓
 *
 * 【为什么本组件始终 enabled，而不是"进入时才启用"】
 *   Unity 里被禁用的组件不会收到 Update。
 *   如果靠 enabled=false 表示"不在第一视角"，就永远检测不到 Shift 按下 ✗
 *   所以本组件始终启用，只靠 firstPersonActive 这个状态位控制"是否接管相机"。
 *
 * 【与 FollowCamera 的协调】
 *   进入第一视角：followCam.enabled = false，本组件接管 transform
 *   退出第一视角：followCam.enabled = true，本组件不再写 transform
 *
 * 【执行顺序】DefaultExecutionOrder(-50)：本组件先于 TurretSystem 执行，
 *   保证 TurretSystem 读到的是本帧刚算好的瞄准方向（而不是上一帧的）。
 * ===================================================================== */
[DefaultExecutionOrder(-50)]
public class TurretFirstPersonCamera : MonoBehaviour
{
    [Header("依赖")]
    [SerializeField] SnakeController snake;      // 读炮塔 / 蛇头朝向
    [SerializeField] TurretSystem turrets;       // 读有没有炮塔
    [SerializeField] Camera cam;                 // 本相机（挂载对象上的 Camera）

    [Header("触发条件")]
    [Tooltip("按住这个键进入第一视角（默认左 Shift，和驻守一致）")]
    [SerializeField] KeyCode holdKey = KeyCode.LeftShift;
    [Tooltip("按住右键也能临时进入（可选，默认关）")]
    [SerializeField] bool alsoRightMouse = false;

    [Header("第一视角相机")]
    [Tooltip("相机在炮塔上方的抬高量（世界单位）")]
    [SerializeField] float cameraHeight = 1.5f;
    [Tooltip("相机在炮塔后方的距离（世界单位）。0 = 正好在炮塔位置")]
    [SerializeField] float cameraBackDistance = 2.5f;
    [Tooltip("进入第一视角时的初始俯角（度）。正数 = 向下看")]
    [SerializeField] float startPitch = 12f;
    [Tooltip("俯角下限（度）。负数 = 可以向上看")]
    [SerializeField] float pitchMin = -25f;
    [Tooltip("俯角上限（度）。正数 = 向下看")]
    [SerializeField] float pitchMax = 50f;
    [Tooltip("鼠标灵敏度（度 / 鼠标单位）。2 左右比较跟手；觉得太快就调小")]
    [SerializeField] float lookSensitivity = 2f;
    [Tooltip("是否反转 Y 轴（勾上 = 鼠标上移视角下移）")]
    [SerializeField] bool invertY = false;
    [Tooltip("视角切换的平滑时间（秒）。0.15 比较顺滑，0 为瞬切")]
    [SerializeField] float transitionTime = 0.15f;

    [Header("瞄准准星（屏幕中心）")]
    [Tooltip("第一视角时在屏幕中心画的准星颜色")]
    [SerializeField] Color crosshairColor = new Color(1f, 0.35f, 0.2f, 0.95f);
    [Tooltip("准星在屏幕上的像素尺寸")]
    [SerializeField] int crosshairScreenSize = 28;

    [Header("选炮塔（进入第一视角时）")]
    [Tooltip("鼠标悬停命中的容差（世界单位）：把炮塔包围盒向外扩这么多，更容易点中")]
    [SerializeField] float turretHoverPadding = 0.25f;
    [Tooltip("没精确命中时，鼠标射线到炮塔中心的距离小于这个值（世界单位）才采用该炮塔")]
    [SerializeField] float turretHoverMaxDistance = 1.0f;

    [Header("后坐力（Recoil）")]
    [Tooltip("每次开火镜头上抬的角度（度）。想让后坐力更明显就调大这个")]
    [SerializeField] float recoilPitchPerShot = 2.5f;
    [Tooltip("每次开火镜头左右随机偏移（度）")]
    [SerializeField] float recoilYawRandom = 0.5f;
    [Tooltip("后坐力回正速度（度/秒）。越大回得越快")]
    [SerializeField] float recoilRecoverSpeed = 8f;
    [Tooltip("停火多久后才开始回正（秒）。连射期间不回正 → 后坐力会累积，需要玩家自己压枪")]
    [SerializeField] float recoilRecoverDelay = 0.2f;
    [Tooltip("后坐力累积上限（度）：连射时不会抬到天上去")]
    [SerializeField] float maxRecoilPitch = 12f;
    [Tooltip("开火时的镜头抖动强度（世界单位）")]
    [SerializeField] float recoilShakeStrength = 0.08f;
    [Tooltip("开火时抖动持续时间（秒）")]
    [SerializeField] float recoilShakeDuration = 0.1f;

    // —— 运行时 ——
    FollowCamera followCam;         // 第三视角相机（接管时禁用）
    float yaw;                      // 当前水平角（度）。由鼠标 X 位移累积
    float pitch;                    // 当前俯角（度，正 = 向下看）。由鼠标 Y 位移累积
    float recoilPitch;              // 当前后坐力上抬（度）
    float recoilYaw;                // 当前后坐力水平偏移（度）
    float lastRecoilTime = -999f;   // 上次开火（施加后坐力）的时刻，用于"停火后才开始回正"
    float shakeTimer;               // 抖动剩余时间
    float shakeStrength;            // 抖动强度
    float shakeSeed;                // 抖动随机种子
    bool firstPersonActive;         // 当前是否由本组件接管相机
    float transitionProgress;       // 0 = 刚切换, 1 = 完全到位
    Vector3 transitionStartPos;     // 切换起点位置（进入第一视角那一刻的相机位置）
    Quaternion transitionStartRot;  // 切换起点朝向
    int focusIndex = -1;            // 当前视角锚定的炮塔节点索引
    Vector3 aimPoint;               // 当前瞄准点（屏幕中心射线与地面的交点）
    Vector3 aimDirWorld = Vector3.forward;   // 当前瞄准方向（炮塔 → 瞄准点，XZ 平面）

    /// <summary>是否正处于炮塔第一视角（外部可读）。</summary>
    public bool IsFirstPerson => firstPersonActive;

    /// <summary>当前第一视角锚定的炮塔节点索引（-1 = 没有）。</summary>
    public int FocusTowerIndex => focusIndex;

    /// <summary>是否正在瞄准（= 第一视角激活）。给准星用。</summary>
    public bool IsAiming => firstPersonActive;

    /// <summary>当前瞄准方向（XZ 平面单位向量）。给 TurretSystem 开火用。</summary>
    public Vector3 AimDirectionWorld => aimDirWorld;

    /// <summary>当前瞄准点（世界坐标，y = 0）。调试用。</summary>
    public Vector3 AimPoint => aimPoint;

    void Awake()
    {
        if (cam == null) cam = GetComponent<Camera>();
        if (snake == null) snake = FindObjectOfType<SnakeController>();
        if (turrets == null) turrets = FindObjectOfType<TurretSystem>();
        if (followCam == null) followCam = FindObjectOfType<FollowCamera>();

        // 【新字段在旧场景里没有序列化数据 → Unity 会给值类型填 0，而不是代码默认值】
        //   本项目踩过这个坑（见 FollowCamera.ValidateOrbitParams）。
        //   后果：turretHoverPadding=0 → 包围盒不扩，几乎不可能点中；
        //         turretHoverMaxDistance=0 → "最近炮塔"兜底永远不生效。
        //   这里把明显无效的值拉回默认，保证旧场景也能正常用。
        if (turretHoverPadding <= 0f) turretHoverPadding = 0.25f;
        if (turretHoverMaxDistance <= 0f) turretHoverMaxDistance = 1.0f;
    }

    void Update()
    {
        bool want = ShouldUseFirstPerson();

        if (want && !firstPersonActive)
        {
            EnterFirstPerson();
        }
        else if (!want && firstPersonActive)
        {
            ExitFirstPerson();
        }

        if (!firstPersonActive) return;

        UpdateLookInput();
        UpdateCameraAndAim();
    }

    /// <summary>
    /// 当前是否应该进入第一视角。
    /// 【条件】
    ///   ① 蛇身上至少有一座炮塔（没炮塔时切视角没有意义）
    ///   ② 玩家按住 Shift（驻守键）
    ///   ③ 游戏没有暂停（timeScale > 0）
    /// </summary>
    bool ShouldUseFirstPerson()
    {
        if (snake == null || turrets == null) return false;
        if (Time.timeScale <= 0f) return false;

        if (!turrets.HasAnyTurretPublic) return false;

        bool held = Input.GetKey(holdKey) || (alsoRightMouse && Input.GetMouseButton(1));
        return held;
    }

    void EnterFirstPerson()
    {
        firstPersonActive = true;
        transitionProgress = 0f;

        // 记录切换起点（从当前第三人称相机位置平滑过渡到第一视角）
        transitionStartPos = transform.position;
        transitionStartRot = transform.rotation;

        // 后坐力/抖动状态清零（每次进入都干净）
        recoilPitch = 0f;
        recoilYaw = 0f;
        shakeTimer = 0f;

        // 初始朝向 = 当前相机水平朝向（第三人称时就是蛇头朝向），俯角 = startPitch
        yaw = cam != null ? cam.transform.eulerAngles.y : 0f;
        pitch = startPitch;

        // 选一座炮塔作为视角锚点：鼠标悬停的那座（没悬停就取最近，再不行任意一座）
        focusIndex = PickFocusTower();

        // 禁用第三视角相机，由本组件接管 transform
        if (followCam != null) followCam.enabled = false;

        // 【锁定鼠标到屏幕中心】第一视角是 FPS 式相对瞄准：
        //   鼠标位移 → yaw/pitch，光标本身不参与瞄准。
        //   如果不锁定，鼠标推到屏幕边缘后就没法继续转视角了 ✗
        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;
    }

    void ExitFirstPerson()
    {
        firstPersonActive = false;

        // 恢复鼠标（解锁 + 显示），退出第一视角后要能正常点 UI
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;

        // 恢复第三视角相机。FollowCamera 的位置平滑会自己追上，不需要额外处理
        if (followCam != null) followCam.enabled = true;
    }

    // 屏幕中心准星贴图（第一视角时自己画，因为系统光标被隐藏了）
    Texture2D centerCrosshairTex;

    /// <summary>第一视角时在屏幕中心画准星（系统光标已锁定隐藏）。</summary>
    void OnGUI()
    {
        if (!firstPersonActive) return;

        if (centerCrosshairTex == null) centerCrosshairTex = BuildCenterCrosshair();

        float size = Mathf.Max(8, crosshairScreenSize);
        float x = (Screen.width - size) * 0.5f;
        float y = (Screen.height - size) * 0.5f;

        Color old = GUI.color;
        GUI.color = crosshairColor;
        GUI.DrawTexture(new Rect(x, y, size, size), centerCrosshairTex,
                        ScaleMode.StretchToFill, true);
        GUI.color = old;
    }

    /// <summary>程序化生成一个"圆环 + 中心点"准星贴图（与 AimCursorController 风格一致）。</summary>
    Texture2D BuildCenterCrosshair()
    {
        int size = 64;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        tex.filterMode = FilterMode.Bilinear;
        tex.wrapMode = TextureWrapMode.Clamp;

        Color[] px = new Color[size * size];
        float half = size * 0.5f;
        float outer = half * 0.85f;
        float inner = outer - 2.5f;
        float dotR = 2.2f;

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = x - half;
                float dy = y - half;
                float d = Mathf.Sqrt(dx * dx + dy * dy);
                bool onRing = d <= outer && d >= inner;
                bool onDot = d <= dotR;
                px[y * size + x] = (onRing || onDot) ? Color.white : new Color(0, 0, 0, 0);
            }
        }
        tex.SetPixels(px);
        tex.Apply();
        return tex;
    }

    /// <summary>读鼠标位移，累积 yaw / pitch。</summary>
    void UpdateLookInput()
    {
        float mx = Input.GetAxis("Mouse X");
        float my = Input.GetAxis("Mouse Y");

        yaw += mx * lookSensitivity;

        // 【符号】Unity 的 Euler X 正值 = 向下看。
        //   鼠标上移（Mouse Y 为正）应该"向上看" → pitch 减小 ✓
        pitch += (invertY ? 1f : -1f) * my * lookSensitivity;

        pitch = Mathf.Clamp(pitch, pitchMin, pitchMax);

        // yaw 归一化，避免数值无限增大
        if (yaw > 360f || yaw < -360f) yaw = Mathf.Repeat(yaw + 180f, 360f) - 180f;
    }

    /// <summary>
    /// 根据 yaw / pitch 计算相机位置与朝向，并算出"屏幕中心射线 → 地面"的瞄准点。
    /// </summary>
    void UpdateCameraAndAim()
    {
        if (snake == null || turrets == null) return;

        // ---- ① 校验视角锚定的炮塔还在（可能被咬断）----
        if (!IsValidTower(focusIndex))
        {
            focusIndex = PickAnyTower();
            if (focusIndex < 0)
            {
                // 炮塔全没了：直接退回第三人称
                ExitFirstPerson();
                return;
            }
        }

        Vector3 muzzle = snake.GetTurretMuzzle(focusIndex);

        // ---- ② 朝向：yaw / pitch（叠加后坐力）----
        // 【后坐力方向】recoilPitch 正 = 镜头上抬 → 最终俯角 = pitch - recoilPitch
        float finalPitch = pitch - recoilPitch;
        float finalYaw = yaw + recoilYaw;
        Quaternion lookRot = Quaternion.Euler(finalPitch, finalYaw, 0f);

        // ---- ③ 相机位置：炮塔后上方（按水平朝向后退，不随俯仰摆动）----
        Vector3 forwardFlat = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
        Vector3 camPos = muzzle
                       + Vector3.up * cameraHeight
                       - forwardFlat * cameraBackDistance;

        // ---- ④ 平滑过渡（从第三人称切过来）----
        float t = 1f;
        if (transitionTime > 0.001f)
        {
            transitionProgress = Mathf.MoveTowards(transitionProgress, 1f,
                                                   Time.unscaledDeltaTime / transitionTime);
            t = Mathf.SmoothStep(0f, 1f, transitionProgress);
        }

        Vector3 finalPos = camPos;
        Quaternion finalRot = lookRot;

        if (t < 0.999f)
        {
            finalPos = Vector3.Lerp(transitionStartPos, camPos, t);
            finalRot = Quaternion.Slerp(transitionStartRot, lookRot, t);
        }

        // ---- ⑤ 开火抖动（短促随机偏移，只影响相机位置）----
        if (shakeTimer > 0f)
        {
            shakeTimer -= Time.unscaledDeltaTime;
            float s = shakeStrength * Mathf.Clamp01(shakeTimer / Mathf.Max(0.001f, recoilShakeDuration));
            float time = Time.unscaledTime * 35f;
            float nx = Mathf.PerlinNoise(shakeSeed, time) * 2f - 1f;
            float ny = Mathf.PerlinNoise(shakeSeed + 37f, time) * 2f - 1f;
            finalPos += new Vector3(nx, ny, 0f) * s;
        }

        transform.position = finalPos;
        transform.rotation = finalRot;

        // ---- ⑥ 瞄准方向：屏幕中心射线打到地面的点 ----
        // 【为什么用屏幕中心射线】
        //   鼠标被锁在屏幕中央，准星也在中央；
        //   中心射线打到地面哪里，炮塔就瞄哪里 —— 所见即所得 ✓
        //   注意这里用"目标位置 camPos"而不是 finalPos：
        //   过渡/抖动只是镜头表现，不应该影响瞄准。
        ComputeAim(muzzle, camPos, lookRot, forwardFlat);

        // ---- ⑦ 后坐力回正（停火后才开始，连射期间会累积）----
        // 【为什么要加"停火延迟"】
        //   没有延迟时，后坐力在 发与发之间就被回正完了（射速 3 发/秒 → 间隔 0.33s，
        //   而 1.2° 以 10°/秒回正只需 0.12s）→ 玩家几乎看不到镜头上抬 ✗
        //   现在：停火 recoilRecoverDelay 秒后才开始回正，连射时后坐力会持续累积，
        //   需要玩家把鼠标往下压（压枪）✓ 类似 PUBG 的手感
        bool recovering = Time.unscaledTime - lastRecoilTime > recoilRecoverDelay;
        if (recovering)
        {
            float recover = recoilRecoverSpeed * Time.unscaledDeltaTime;
            recoilPitch = Mathf.MoveTowards(recoilPitch, 0f, recover);
            recoilYaw = Mathf.MoveTowards(recoilYaw, 0f, recover * 0.6f);
        }
    }

    /// <summary>用屏幕中心射线求地面瞄准点，再换算成"炮塔 → 瞄准点"的方向。</summary>
    void ComputeAim(Vector3 muzzle, Vector3 camPos, Quaternion lookRot, Vector3 forwardFlat)
    {
        Vector3 rayDir = lookRot * Vector3.forward;
        Vector3 fallback = muzzle + forwardFlat * 30f;

        // 射线与 y=0 地面求交
        if (rayDir.y < -0.001f)
        {
            float dist = -camPos.y / rayDir.y;
            if (dist > 0.1f && dist < 200f)
            {
                aimPoint = camPos + rayDir * dist;
                aimPoint.y = 0f;
            }
            else
            {
                aimPoint = fallback;
            }
        }
        else
        {
            // 朝上看/平视：射线打不到地面，用"前方 30 米"兜底
            aimPoint = fallback;
        }

        Vector3 d = aimPoint - muzzle;
        d.y = 0f;
        aimDirWorld = d.sqrMagnitude > 0.0001f ? d.normalized : forwardFlat;
    }

    /// <summary>索引是否是一座有效炮塔（不是头尾、类型是 Tower、节点还在）。</summary>
    bool IsValidTower(int index)
    {
        if (snake == null) return false;
        var nodes = snake.Nodes;
        if (index < 1 || index >= nodes.Count - 1) return false;
        return nodes[index] != null && nodes[index].type == SnakeNodeType.Tower;
    }

    /// <summary>任选一座炮塔（优先离蛇头最近的）。</summary>
    int PickAnyTower()
    {
        if (snake == null) return -1;

        var nodes = snake.Nodes;
        Vector3 head = snake.HeadViewWorldPos;
        int best = -1;
        float bestSqr = float.MaxValue;

        for (int i = 1; i < nodes.Count - 1; i++)
        {
            if (!IsValidTower(i)) continue;
            Vector3 p = snake.GetTurretMuzzle(i);
            float dx = p.x - head.x;
            float dz = p.z - head.z;
            float d2 = dx * dx + dz * dz;
            if (d2 < bestSqr) { bestSqr = d2; best = i; }
        }
        return best;
    }

    /// <summary>
    /// 进入第一视角时选锚点炮塔（玩家要求：鼠标悬停在哪座炮塔，就进哪座的第一视角）。
    ///
    /// 【判定顺序（从精确到宽松）】
    ///   1. **精确悬停**：鼠标射线与炮塔包围盒求交（盒子按 turretHoverPadding 向外扩）。
    ///      射中哪座就是哪座 —— 这就是"鼠标悬停在哪个炮塔上"。
    ///   2. **近似悬停**：没精确射中时，看鼠标射线到炮塔中心的**最近距离**，
    ///      小于 turretHoverMaxDistance 就采用最近的那座（"不够精准就用离鼠标最近的"）。
    ///   3. **兜底**：以上都没命中，才退回"离蛇头最近的炮塔"，保证按 Shift 一定能进视角。
    ///
    /// 【为什么在进入时选一次，而不是每帧重选】
    ///   如果每帧重选，转头时焦点会在几座炮塔之间跳来跳去，视角会乱跳 ✗
    ///   进入时选一次，之后一直用它，直到它被咬断或退出第一视角 ✓
    /// </summary>
    int PickFocusTower()
    {
        Camera c = Camera.main != null ? Camera.main : cam;

        if (c != null)
        {
            var nodes = snake.Nodes;
            Ray ray = c.ScreenPointToRay(Input.mousePosition);

            // ---- ① 精确悬停：射线 vs 炮塔包围盒 ----
            // 【为什么用包围盒而不是 mouselight 地面点】
            //   第一视角下鼠标就在屏幕中央、炮塔离镜头很近，
            //   用"射线打到地面的点离炮塔多远"来选会飘（地面点被透视拉得很远），
            //   射线与包围盒求交才是真正的"我指着这座炮塔" ✓
            int hitBest = -1;
            float hitBestDist = float.MaxValue;

            for (int i = 1; i < nodes.Count - 1; i++)
            {
                if (!IsValidTower(i)) continue;
                if (!snake.TryGetTurretBounds(i, out Bounds b)) continue;

                // Bounds.Expand(amount)：向每一侧各扩 amount（总尺寸 +2×amount）
                b.Expand(turretHoverPadding);

                if (b.IntersectRay(ray, out float enter) && enter >= 0f && enter < hitBestDist)
                {
                    hitBestDist = enter;
                    hitBest = i;
                }
            }
            if (hitBest >= 0) return hitBest;

            // ---- ② 近似悬停：射线到炮塔中心最近距离 ----
            int nearBest = -1;
            float nearBestDist = turretHoverMaxDistance;

            for (int i = 1; i < nodes.Count - 1; i++)
            {
                if (!IsValidTower(i)) continue;
                if (!snake.TryGetTurretBounds(i, out Bounds b)) continue;

                // 点到直线（射线）的距离
                float d = Vector3.Cross(ray.direction, b.center - ray.origin).magnitude;
                if (d < nearBestDist)
                {
                    nearBestDist = d;
                    nearBest = i;
                }
            }
            if (nearBest >= 0) return nearBest;
        }

        // ---- ③ 兜底：任意炮塔（优先离蛇头最近）----
        return PickAnyTower();
    }

    /// <summary>
    /// 【给 TurretSystem 调用】开火时施加后坐力。
    /// 每发子弹：镜头往上抬一点 + 随机左右偏一点 + 短促抖动。
    /// 【为什么要夹上限】连射时不夹的话镜头会一路抬到天上，玩家完全失去视野 ✗
    /// </summary>
    public void ApplyRecoil()
    {
        if (!firstPersonActive) return;

        recoilPitch = Mathf.Min(maxRecoilPitch, recoilPitch + recoilPitchPerShot);
        recoilYaw = Mathf.Clamp(recoilYaw + Random.Range(-recoilYawRandom, recoilYawRandom),
                                -recoilYawRandom * 3f, recoilYawRandom * 3f);

        // 记录开火时刻：用于"停火后才开始回正"（见 UpdateCameraAndAim）
        lastRecoilTime = Time.unscaledTime;

        shakeTimer = recoilShakeDuration;
        shakeStrength = recoilShakeStrength;
        shakeSeed = Random.value * 100f;
    }

    void OnDisable()
    {
        // 组件被禁用/对象销毁时，确保第三视角相机恢复（避免相机停在半空）
        if (firstPersonActive)
        {
            firstPersonActive = false;
            if (followCam != null) followCam.enabled = true;
        }

        // 【必须恢复鼠标】第一视角会锁定隐藏光标；
        //   如果组件被禁用/场景卸载时不恢复，玩家会永远看不到鼠标（连菜单都点不了）✗
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }
}
