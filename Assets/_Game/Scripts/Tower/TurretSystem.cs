using System.Collections.Generic;
using UnityEngine;

/* =====================================================================
 * 炮塔系统 TurretSystem（DEV-003）
 * ---------------------------------------------------------------------
 * 职责：让“已经升级成炮塔的蛇身节点”开火。
 *   1. 每帧遍历蛇身上的炮塔节点（node.type == SnakeNodeType.Tower）
 *   2. 按射程挑一个目标：场上最近的活敌人（格子曼哈顿距离）
 *   3. 冷却到了就打一发：直接结算伤害，并画一条曳光线
 *
 * 【射速倍率（DEV-003 验收标准 2）】
 *   移动状态：fireRate × movingRateMultiplier（默认 0.35 倍）
 *   Shift 驻守：fireRate × 1.0（全速开火）
 *   倍率不在这里读键盘，而是读 snake.IsStationary —— 输入只在 SnakeController 里读一次并缓存，
 *   炮塔只消费这个状态。好处：以后改键位、接手柄或触屏，本脚本一行都不用动。
 *
 * 【本版：炮塔跟随鼠标瞄准 + 按住左键连射】
 *   所有炮塔朝向"鼠标指的地面点"；按住左键按射速连续开火；
 *   子弹朝"炮塔 → 鼠标点"的方向自由飞行（不追踪），命中/飞出地图/超时才回收。
 *   鼠标在 UI 上（比如炮塔卡片栏）时不开火 —— 那是"选卡"不是"射击"。
 *
 * 【为什么取消自动锁敌和射程】
 *   自动锁敌让鼠标只剩"点卡片"一个用途，玩家没有参与感。
 *   改成手动瞄准后，鼠标变成"武器"，炮塔是"扳机" ✓
 *   射程也随之失去意义：玩家瞄得远就能打远，子弹飞到地图边缘才消失。
 *
 * 【命中与表现：走"看得见的子弹"，而且全程走对象池】
 *   开火时从 SimplePool 取一颗子弹（模板在运行时程序化生成，见 CreateProjectileTemplate），
 *   子弹自己飞向目标、**命中那一刻才结算伤害**，然后回收到池里（SetActive(false)，不 Destroy）。
 *   为什么改成子弹：原来的"即时命中 + Debug.DrawLine"在画面上几乎什么都没发生
 *   （DrawLine 只在 Scene 视图显示），玩家判断不出炮塔到底有没有在打；
 *   子弹是看得见的因果链：飞出去 → 打中 → 敌人闪白/消失。
 *   代价是伤害延后了一个飞行时间（约 0.1~0.3 秒），这在塔防里是正常观感。
 *   调试用的曳光线保留成开关 drawTracer（默认关，因为子弹已经看得见了）。
 *
 * 【节点被咬断怎么办】
 *   炮塔本身就是蛇身节点，被咬断时 SnakeController.BreakAt 会把它从节点列表移除，
 *   本系统下一帧遍历时就看不到它了，不需要额外清理（冷却数据挂在节点上，随节点一起消失）。
 * ===================================================================== */
public class TurretSystem : MonoBehaviour
{
    [Header("依赖")]
    [SerializeField] SnakeController snake;   // 蛇：提供炮塔节点列表 + 驻守状态
    // 地图信息：只用来算"子弹飞出多远就回收"的边界
    // 留空会自动找（新字段在场景 YAML 里不存在，载入即 null）
    [SerializeField] GridManager grid;

    [Header("射速（验收：移动 0.35 倍 / 驻守 1.0 倍）")]
    [SerializeField] float fireRate = 2f;                 // 驻守（全速）时每秒发射几发
    [SerializeField] float movingRateMultiplier = 0.35f;  // 移动状态下的射速倍率

    [Header("自动锁敌（移动中）")]
    [Tooltip("自动锁敌的范围（世界单位）。敌人进入这个距离才会被自动锁定开火。\n" +
             "为什么要有范围：没有范围限制的话，敌人一出现在地图边缘就被锁定，\n" +
             "子弹要飞很远才打到，看起来像「全场自动炮台」，没有战术感。\n" +
             "建议值：8~14（地图半边长约 29.5）")]
    [SerializeField] float autoAimRange = 10f;

    [Header("火力")]
    // 【射程字段已删除】自动锁敌取消后，"射程"不再是限制条件 ——
    //   子弹朝鼠标方向自由飞，能飞到地图边缘才消失。
    //   玩家瞄得远就能打远，这是设计上刻意给的操作空间 ✓
    [SerializeField] int damage = 1;         // 每发伤害；普通敌人 5 血 → 5 发打死

    [Header("子弹（对象池）")]
    // 子弹的可选预制体。留空就用运行时程序化生成的模板（一个去掉碰撞体的小方块）。
    // 以后有美术资源了，把预制体拖进来即可替换表现 —— 前提是它身上有 TurretProjectile 组件。
    [SerializeField] GameObject projectilePrefab;
    [SerializeField] float projectileSpeed = 14f;     // 飞行速度（世界单位/秒）；太快就看不清弹道
    [SerializeField] float projectileScale = 0.18f;   // 子弹大小（世界单位）；比蛇身方块 0.9 小得多才像子弹
    // 【预热多少颗】从 4 提到 40（玩家要求"连射的快感"）
    //   【为什么原来的 4 不够】按住左键连射时，射速 2 发/秒 × 存活 3 秒 = 最多 6 颗同时在空中，
    //   但一发都没回收时池就空了 → SimplePool 每次都 Instantiate，卡顿 + 手上没子弹 ✗
    //   40 颗足够覆盖"多座炮塔同时连射 + 子弹飞到地图边缘"的极端情况 ✓
    [SerializeField] int prewarmCount = 40;
    [SerializeField] Color projectileColor = new Color(1f, 0.85f, 0.2f); // 子弹颜色（金，与炮塔同色）
    // 【是否给子弹染色】用了自带材质/自发光的美术子弹时关掉 ——
    //   TintBullet 会把整个材质盖成纯金色，火球/水晶球都会被毁掉 ✗
    //   程序化方块子弹才需要染色（它本身没颜色）。
    [SerializeField] bool tintProjectile = true;
    [SerializeField] float projectileMaxLifetime = 3f; // 存活上限（秒）：目标没了也不会永远飞

    [Header("曳光（调试用）")]
    // 现在有了看得见的子弹，这条调试线默认关掉；排查“到底有没有开火”时可以打开。
    // 注意它只在 Scene 视图（或 Game 视图开了 Gizmos）里显示。
    [SerializeField] bool drawTracer = false;
    [SerializeField] Color tracerColor = new Color(1f, 0.85f, 0.2f);
    [SerializeField] float tracerDuration = 0.06f;

    // —— 子弹模板（运行时程序化创建，见 CreateProjectileTemplate）——
    GameObject projectileTemplate;
    MaterialPropertyBlock projectileMpb;    // 给子弹染色用；用属性块而不是改材质，避免复制材质实例
    static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

    void Start()
    {
        // 没在 Inspector 接线时自动找一次：本脚本是后加到场景里的，
        // 新序列化字段在场景 YAML 里不存在，载入时会是 null，必须兜底
        if (snake == null) snake = FindObjectOfType<SnakeController>();
        if (grid == null) grid = FindObjectOfType<GridManager>();

        if (snake == null)
        {
            Debug.LogWarning("TurretSystem：场景里没找到 SnakeController，炮塔不会开火（请给 snake 字段接线）。");
            enabled = false; // 依赖缺失：停掉本组件，避免每帧空跑一遍遍历
            return;
        }

        // 子弹模板：优先用 Inspector 指定的预制体；没指定就在运行时程序化造一个
        projectileTemplate = projectilePrefab != null ? projectilePrefab : CreateProjectileTemplate();

        if (projectilePrefab != null && projectilePrefab.GetComponent<TurretProjectile>() == null)
        {
            Debug.LogWarning("TurretSystem：projectilePrefab 上没有 TurretProjectile 组件，子弹不会飞（请检查该预制体）。");
        }

        if (projectileTemplate == null)
        {
            // 兜底警报：将来如果把 CreateProjectileTemplate 删掉、又忘了在 Inspector 指定预制体，
            // 就会一路走到这里 —— 必须明确报警并停用，而不是让炮塔“静默地一枪不开”（那种 bug 最难查）。
            Debug.LogWarning("TurretSystem：没有可用的子弹模板（既没指定 Projectile Prefab，也没能生成默认模板），炮塔不会开火。");
            enabled = false;
            return;
        }

        // 预热：开局一次性把子弹建好放进池里。之后战斗中只做“取 / 还”，不再 Instantiate。
        SimplePool.Prewarm(projectileTemplate, prewarmCount);
    }

    void Update()
    {
        // ===== 【双模式射击】（玩家要求：打击感 + 后坐力）=====
        //   模式 A · 移动中：自动锁敌（低射速 ×0.35），玩家不用管，专心开蛇。
        //   模式 B · 按住 Shift 驻守：进入炮塔第一视角（TurretFirstPersonCamera），
        //            鼠标瞄准 + 按住左键连射 + 开火后坐力，射速全开 ×1.0。
        //
        // 【为什么这样分】
        //   移动时玩家在操控蛇，再让他瞄准手忙脚乱；自动锁敌把注意力还给走位。
        //   驻守时蛇停下来了，玩家腾出手来瞄准 —— 这时候手动瞄准 + 后坐力最带感 ✓
        //
        // 【为什么用 snake.IsStationary 判断】
        //   它就是"按住 Shift 驻守"的状态（输入只在 SnakeController 里读一次）。
        //   这里只消费状态，不直接读键盘 —— 以后改键位不用动本脚本 ✓

        IReadOnlyList<SnakeNode> nodes = snake.Nodes;
        bool firstPerson = IsFirstPersonMode;   // = 驻守中

        if (firstPerson)
        {
            // ---------- 模式 B：第一视角手动瞄准 ----------
            UpdateFirstPersonMode(nodes);
        }
        else
        {
            // ---------- 模式 A：移动中自动锁敌 ----------
            UpdateAutoAimMode(nodes);
        }
    }

    /// <summary>
    /// 当前是否处于"第一视角手动瞄准"模式。
    ///
    /// 【条件：按住 Shift（瞄准键）】
    ///   第一视角只由"是否真的在瞄准"决定：firstPersonCamera.IsAiming。
    ///   注意不要用 snake.IsStationary 判断 —— 驻守状态也可能来自其他来源，
    ///   而"瞄准"是更具体的动作（按住 Shift 才进入）。
    ///
    /// 【时序】TurretFirstPersonCamera 标了 [DefaultExecutionOrder(-50)]，
    ///   它的 Update 先于本脚本执行，所以这里读到的是本帧最新的状态 ✓
    /// </summary>
    bool IsFirstPersonMode
    {
        get
        {
            if (snake == null) return false;
            if (firstPersonCamera == null)
                firstPersonCamera = FindObjectOfType<TurretFirstPersonCamera>();
            return firstPersonCamera != null && firstPersonCamera.IsAiming;
        }
    }

    // 缓存第一视角相机（场景里可能后于本组件存在）
    TurretFirstPersonCamera firstPersonCamera;

    /// <summary>
    /// 【模式 A】移动中：自动锁敌，自动开火（低射速）。
    ///
    /// 【为什么自动锁敌】
    ///   移动时玩家的注意力在"开蛇走位"，再要求他瞄准会手忙脚乱。
    ///   自动锁敌把开火交给系统，玩家专心躲敌人、围堵、吃球 ✓
    ///
    /// 【射速】CurrentFireRate() 在移动时自动乘 movingRateMultiplier（0.35），
    ///   所以自动锁敌是"低射速"的，不会破坏平衡。
    ///
    /// 【目标选择】最近的活敌人（世界坐标距离）。
    ///   没目标就不开火；目标死了下一帧重新选。
    /// </summary>
    void UpdateAutoAimMode(IReadOnlyList<SnakeNode> nodes)
    {
        // ---- ① 所有炮塔各自结算冷却（始终走，保证松手/切模式后能立刻开火）----
        for (int i = 1; i < nodes.Count - 1; i++)
        {
            SnakeNode node = nodes[i];
            if (node.type != SnakeNodeType.Tower) continue;
            if (node.fireCooldown > 0f) node.fireCooldown -= Time.deltaTime;
        }

        // ---- ② 每座炮塔找最近的敌人并转过去 ----
        float rate = CurrentFireRate();
        float interval = rate > 0f ? 1f / rate : float.MaxValue;

        for (int i = 1; i < nodes.Count - 1; i++)
        {
            SnakeNode node = nodes[i];
            if (node.type != SnakeNodeType.Tower) continue;

            Vector3 towerPos = node.view != null ? node.view.transform.position : transform.position;

            // 找最近的活敌人
            EnemyAI target = FindNearestEnemy(towerPos, out float targetDist);
            if (target == null)
            {
                node.hasAim = false;
                continue;
            }

            Vector3 to = target.transform.position - towerPos;
            to.y = 0f;
            node.hasAim = to.sqrMagnitude > 0.000001f;
            if (!node.hasAim) continue;
            node.aimDir = to.normalized;

            // 冷却到了就自动开火
            if (node.fireCooldown <= 0f)
            {
                node.fireCooldown = interval;
                Fire(node, i, node.aimDir);
            }
        }
    }

    /// <summary>
    /// 【模式 B】第一视角：鼠标瞄准 + 按住左键连射 + 开火后坐力。
    ///
    /// 【和旧版手动瞄准的区别】
    ///   旧版是"第三人称下所有炮塔跟着鼠标转，按住左键所有炮塔一起开火"。
    ///   现在切到第一视角后：
    ///     · 只有"当前视角那座炮塔"开火（其他炮塔由自动锁敌逻辑照常打）
    ///     · 每发子弹都会触发后坐力（镜头抬一下 + 抖一下）
    ///     · 玩家看到的是炮口视角，更有"我在操作炮塔"的感觉 ✓
    /// </summary>
    void UpdateFirstPersonMode(IReadOnlyList<SnakeNode> nodes)
    {
        // ---- ① 冷却始终走（所有炮塔）----
        for (int i = 1; i < nodes.Count - 1; i++)
        {
            SnakeNode n = nodes[i];
            if (n.type != SnakeNodeType.Tower) continue;
            if (n.fireCooldown > 0f) n.fireCooldown -= Time.deltaTime;
        }

        // ---- ② 先让"非视角炮塔"继续自动锁敌 ----
        // 【为什么要保留自动锁敌】驻守时玩家只操作"视角那座炮塔"，
        //   其他炮塔如果停火，等于驻守反而变弱，破坏了「驻守 = 全速输出」的设计 ✗
        //   所以：视角炮塔手动（带后坐力），其余炮塔照常自动打 ✓
        int focusIndex = firstPersonCamera != null ? firstPersonCamera.FocusTowerIndex : -1;

        for (int i = 1; i < nodes.Count - 1; i++)
        {
            if (i == focusIndex) continue;   // 视角炮塔下面单独处理
            SnakeNode node = nodes[i];
            if (node.type != SnakeNodeType.Tower) continue;

            Vector3 towerPos = node.view != null ? node.view.transform.position : transform.position;
            EnemyAI target = FindNearestEnemy(towerPos, out float dist);
            if (target == null)
            {
                node.hasAim = false;
                continue;
            }

            Vector3 to = target.transform.position - towerPos;
            to.y = 0f;
            node.hasAim = to.sqrMagnitude > 0.000001f;
            if (!node.hasAim) continue;
            node.aimDir = to.normalized;

            if (node.fireCooldown <= 0f)
            {
                node.fireCooldown = 1f / Mathf.Max(0.01f, CurrentFireRate());
                Fire(node, i, node.aimDir);
            }
        }

        // ---- ③ 视角炮塔：使用第一视角相机的瞄准方向 ----
        // 【为什么不再自己算"鼠标射线 → 地面点"】
        //   第一视角相机已经用"相对鼠标"算出 yaw/pitch，
        //   并把"屏幕中心射线 → 地面点 → 炮塔方向"算好了（AimDirectionWorld）。
        //   这里直接读它，避免两处各算一遍、也彻底断开了"相机 ↔ 鼠标射线"的反馈回路 ✓
        if (focusIndex < 0) return;
        if (firstPersonCamera == null) return;

        SnakeNode focusNode = nodes[focusIndex];
        Vector3 dir = firstPersonCamera.AimDirectionWorld;
        dir.y = 0f;
        if (dir.sqrMagnitude < 0.0001f) return;

        focusNode.hasAim = true;
        focusNode.aimDir = dir.normalized;

        // 开火条件：按住左键 + 不在 UI 上
        if (suppressFireUntilMouseUp)
        {
            if (!Input.GetMouseButton(0)) suppressFireUntilMouseUp = false;
            return;
        }
        if (!Input.GetMouseButton(0)) return;
        if (IsPointerOverInteractiveUI()) return;

        if (focusNode.fireCooldown > 0f) return;

        float rate = CurrentFireRate();
        if (rate <= 0f) return;

        focusNode.fireCooldown = 1f / rate;
        Fire(focusNode, focusIndex, focusNode.aimDir);

        // ---- ④ 后坐力：每发都抬镜头 ----
        if (firstPersonCamera != null) firstPersonCamera.ApplyRecoil();
    }

    /// <summary>
    /// 找离给定位置最近、且在"自动锁敌范围"内的活敌人。
    /// 【为什么加范围限制】（玩家反馈）
    ///   原来的自动锁敌没有距离限制，敌人一从地图边缘出现就会被锁定开火 ——
    ///   子弹要飞很远才打到，而且看起来像"全场自动炮台"，没有战术感。
    ///   加上 autoAimRange 之后：敌人进入炮塔附近才被锁，
    ///   玩家可以靠走位把敌人放进射程、或者驻守时手动打远处目标 ✓
    /// </summary>
    EnemyAI FindNearestEnemy(Vector3 from, out float distance)
    {
        distance = float.MaxValue;
        EnemyAI best = null;

        // 自动锁敌范围（平方，避免开方）
        float range = Mathf.Max(0.1f, autoAimRange);
        float rangeSqr = range * range;

        var all = EnemyAI.Active;
        for (int i = 0; i < all.Count; i++)
        {
            EnemyAI e = all[i];
            if (e == null || e.IsDead) continue;

            Vector3 ep = e.transform.position;
            float dx = ep.x - from.x;
            float dz = ep.z - from.z;
            float d2 = dx * dx + dz * dz;

            // 【近范围才锁】超出 autoAimRange 的敌人不参与自动锁敌
            if (d2 > rangeSqr) continue;

            if (d2 < distance)
            {
                distance = d2;
                best = e;
            }
        }
        if (best != null) distance = Mathf.Sqrt(distance);
        return best;
    }

    // ===== 【建造后屏蔽开火】（玩家反馈：建造瞬间会开火一下）=====
    // 【为什么要有这个开关，而不是靠"判断鼠标是不是刚点过卡片"】
    //   建造是两步：点卡片（进入待命）→ 点蛇身（真的建造）。
    //   第二步那次点击发生在场景里，此时炮塔已经存在，
    //   如果不屏蔽，同一次按住会立刻变成"开火" ✗
    //   【为什么不直接判断 GetMouseButtonDown】
    //   因为玩家可能"按住不放"完成建造，那样 Down 只触发一次、
    //   但后续帧的 GetMouseButton(0) 仍然是 true → 照样会连射 ✗
    //   所以必须"屏蔽到鼠标松开为止" ✓
    bool suppressFireUntilMouseUp;

    /// <summary>
    /// 供外部调用：屏蔽开火，直到玩家松开鼠标。
    /// 建造炮塔、退出炮塔编辑模式时调用 —— 防止"点完就顺带开火"。
    /// </summary>
    public void SuppressFireUntilMouseUp()
    {
        if (Input.GetMouseButton(0)) suppressFireUntilMouseUp = true;
    }

    /// <summary>
    /// 当前射速（发/秒）：Shift 驻守时全速，移动时按 movingRateMultiplier 打折。
    /// 单独的出参没有，纯读蛇的驻守状态 —— 射速倍率是 DEV-003 的核心验收点，所以单独成一个方法，
    /// 以后要做“炮塔升级加射速”“不同炮塔类型不同射速”，改这里就行。
    /// </summary>
    float CurrentFireRate()
    {
        float multiplier = snake.IsStationary ? 1f : movingRateMultiplier;
        return fireRate * multiplier;
    }

    /// <summary>
    /// 开火：从对象池取一颗子弹，朝指定方向发射（不再绑定敌人）。
    /// tower：开火的炮塔节点；nodeIndex：它在蛇身列表里的索引（用于取炮台枪口位置）；
    /// dir：射击方向（XZ 平面单位向量，由鼠标位置决定）。
    /// </summary>
    void Fire(SnakeNode tower, int nodeIndex, Vector3 dir)
    {
        if (projectileTemplate == null || tower.view == null) return;

        // 枪口位置 = 炮台模型的实际世界位置。
        // 【为什么不再用蛇身节点位置】炮台是挂在蛇身之上的独立物体
        //   （SnakeController.turretViews，带底座抬高），
        //   从蛇身表面发子弹会看起来"从身体里钻出来"✗
        Vector3 muzzle = snake.GetTurretMuzzle(nodeIndex);

        GameObject bullet = SimplePool.Get(projectileTemplate, muzzle, Quaternion.identity);
        if (bullet == null) return;

        TintBullet(bullet); // 池化对象是复用的：每次取出来都要重置表现

        TurretProjectile projectile = bullet.GetComponent<TurretProjectile>();
        if (projectile == null)
        {
            Debug.LogWarning("TurretSystem：子弹身上没有 TurretProjectile 组件，已回收。");
            SimplePool.Release(bullet);
            return;
        }

        // 地图半边长：用 GridManager 的真实尺寸，而不是写死
        // 【为什么从 grid 算】关卡可能改地图大小，写死 30 会在小地图上"子弹飞出场外仍在飞" ✗
        float mapHalf = 30f;
        if (grid != null)
            mapHalf = Mathf.Max(grid.Width, grid.Height) * grid.CellSize * 0.5f + 2f;

        projectile.Launch(dir, damage, projectileSpeed, projectileMaxLifetime, mapHalf);

        AudioManager.Instance?.PlayShoot();
        FollowCamera.NotifyFire();

        if (drawTracer)
        {
            Debug.DrawLine(muzzle, muzzle + dir * 5f, tracerColor, tracerDuration);
        }
    }

    /// <summary>
    /// 鼠标射线与 y=0 地面求交，返回交点的世界坐标。
    ///
    /// 【为什么要和 y=0 平面求交，而不是拿鼠标像素坐标直接用】
    ///   鼠标是屏幕坐标（0~1920, 0~1080），游戏是世界坐标（-29.5~29.5）。
    ///   必须用相机把屏幕点反投影成世界射线，再和地面求交，才能得到"鼠标指在哪块地上" ✓
    ///
    /// 【为什么不用 Physics.Raycast】
    ///   本项目**不用物理碰撞**（AGENTS.md 约定），地面没有 Collider，
    ///   所以用纯数学的平面求交，零依赖、也不会被其它碰撞体干扰 ✓
    ///
    /// 【踩过的坑：鼠标指向屏幕上方时打不到地面】
    ///   相机是透视图、俯角 58°。鼠标移到屏幕上半部分时，射线是**朝天上飞的**，
    ///   与 y=0 平面没有交点（或交点在相机背后）→ 这里返回 false →
    ///   玩家看到的现象就是"某些角度点了没反应" ✗
    ///   【修法】打不到地面时，**沿射线取一个远点**当作瞄准点。
    ///   这样鼠标在屏幕任何位置都能瞄准，只是屏幕上方对应"更远的地面" ✓
    /// </summary>
    bool TryGetMouseGroundPoint(out Vector3 world)
    {
        world = Vector3.zero;

        Camera cam = Camera.main;
        if (cam == null) return false;

        Ray ray = cam.ScreenPointToRay(Input.mousePosition);

        // 平面：y = 0，法线 (0,1,0)
        var plane = new Plane(Vector3.up, Vector3.zero);

        if (plane.Raycast(ray, out float dist) && dist > 0f && dist < 500f)
        {
            world = ray.GetPoint(dist);
            return true;
        }

        // ---- 兜底：射线打不到地面（鼠标在屏幕上方）----
        // 沿射线取一个固定距离的点，再把它**投影回 y=0**。
        // 【为什么用 Mathf.Abs(ray.direction.y)】直接除会得到负数/巨大值；
        //   取绝对值保证"永远往前投"，方向不会反 ✓
        float fallbackDist = 200f;
        Vector3 far = ray.origin + ray.direction * fallbackDist;

        // 如果射线朝上（direction.y >= 0），把它按 y 镜像一下再投影，
        // 相当于"把屏幕上方映射成地图远方"——直觉上鼠标越往上、炮塔瞄得越远 ✓
        if (ray.direction.y >= -0.01f)
        {
            float t = Mathf.Abs(ray.direction.y) + 0.5f;
            world = ray.origin + new Vector3(ray.direction.x, 0f, ray.direction.z) * (fallbackDist / t);
            // 再夹到地图范围内，避免瞄准点飞到无限远导致方向计算异常
            world.y = 0f;
            return true;
        }

        world = new Vector3(far.x, 0f, far.z);
        return true;
    }

    /// <summary>
    /// 鼠标是否在**可交互**的 UI 上（按钮、卡片、输入框等）。
    ///
    /// 【为什么不能用 EventSystem.IsPointerOverGameObject()】
    ///   它对**任何** UI 元素都返回 true —— 包括纯粹用来显示的核心血条、能量条、
    ///   蛇身状态文字。这些 HUD 元素横在屏幕上下方，玩家瞄那里时
    ///   光标会莫名其妙变回普通箭头、而且打不出子弹 ✗（玩家反馈的正是这个）
    ///
    /// 【怎么判断"可交互"】
    ///   逐层往父级找 Selectable 组件（Button / Toggle / Slider / InputField 都是它的子类），
    ///   同时允许多带一个 GraphicRaycaster 的 Canvas 本身不算 —— 只有"真的能点的元素"才算 ✓
    ///
    /// 【为什么只查鼠标下最上面那一个 UI 元素】
    ///   UI 是叠起来的，玩家看到的是最上层那个。用 GetComponentInParent 查它
    ///   以及它的祖先链，就能覆盖"按钮里的图标"这种嵌套情况 ✓
    /// </summary>
    static bool IsPointerOverInteractiveUI()
    {
        var es = UnityEngine.EventSystems.EventSystem.current;
        if (es == null) return false;

        // 【为什么传 PointerEventData 而不是无参版本】无参版本在部分配置下
        //   只认"上一次处理的鼠标事件"，不够实时；显式传当前射线事件更准 ✓
        var data = new UnityEngine.EventSystems.PointerEventData(es);
        data.position = Input.mousePosition;

        var results = new System.Collections.Generic.List<UnityEngine.EventSystems.RaycastResult>();
        es.RaycastAll(data, results);

        for (int i = 0; i < results.Count; i++)
        {
            GameObject go = results[i].gameObject;
            if (go == null) continue;

            // 鼠标下最上层的 UI 元素决定"能不能点" —— 只查这一个，然后看它是否可交互
            // （RaycastAll 的第一个就是最上层）
            if (go.GetComponentInParent<UnityEngine.UI.Selectable>(true) != null)
                return true;

            // 只检查最上层那一个，后面的都被它挡住了
            break;
        }

        return false;
    }

    /// <summary>蛇身上是否至少有一座炮塔（公开给第一视角相机用）。</summary>
    public bool HasAnyTurretPublic => HasAnyTurret();

    /// <summary>
    /// 当前是否处于"炮塔第一视角"（公开给准星控制器用）。
    /// 【判断条件】真正的瞄准状态 = firstPersonCamera.IsAiming（按住 Shift 时）。
    /// </summary>
    public bool IsFirstPersonView
    {
        get
        {
            if (snake == null) return false;
            if (firstPersonCamera == null)
                firstPersonCamera = FindObjectOfType<TurretFirstPersonCamera>();
            return firstPersonCamera != null && firstPersonCamera.IsAiming;
        }
    }

    /// <summary>蛇身上是否至少有一座炮塔。</summary>
    bool HasAnyTurret()
    {
        var nodes = snake.Nodes;
        for (int i = 0; i < nodes.Count; i++)
        {
            if (nodes[i] != null && nodes[i].type == SnakeNodeType.Tower) return true;
        }
        return false;
    }

    /// <summary>给程序化方块子弹上色（金）：用 MaterialPropertyBlock 覆盖颜色，不复制材质实例。</summary>
    void TintBullet(GameObject bullet)
    {
        // 【美术子弹跳过】crystal_orb 这类模型自带材质，染成纯色会毁掉它 ✗
        if (!tintProjectile) return;

        Renderer r = bullet.GetComponent<Renderer>();
        if (r == null) return;

        if (projectileMpb == null) projectileMpb = new MaterialPropertyBlock();

        projectileMpb.Clear();
        projectileMpb.SetColor(BaseColorId, projectileColor);
        r.SetPropertyBlock(projectileMpb);
    }

    /// <summary>
    /// 运行时造一个子弹模板（不依赖任何美术资源）：去掉碰撞体的小方块 + 项目现有材质 + TurretProjectile 脚本。
    /// 【为什么借用蛇身方块的材质】那是项目里已经在用的 URP 材质，渲染一定正常；
    /// 自己 Shader.Find 或新建材质，在 URP 下很容易拿到不兼容的 shader（画面直接变洋红）。
    /// 【为什么去掉 Collider】项目不用物理碰撞，留着只是白费开销；
    /// 用 Destroy 而不是 DestroyImmediate：运行时不建议用后者。
    /// </summary>
    GameObject CreateProjectileTemplate()
    {
        GameObject template = GameObject.CreatePrimitive(PrimitiveType.Cube);
        template.name = "TurretProjectileTemplate";

        Collider collider = template.GetComponent<Collider>();
        if (collider != null) Destroy(collider);

        template.transform.localScale = Vector3.one * projectileScale;

        Renderer r = template.GetComponent<Renderer>();
        Material snakeMaterial = GetSnakeMaterial();
        if (r != null && snakeMaterial != null) r.sharedMaterial = snakeMaterial;

        template.AddComponent<TurretProjectile>();
        template.SetActive(false); // 模板自己不参与显示，只用来被复制

        return template;
    }

    /// <summary>取蛇身方块用的共享材质（所有方块共用一个），拿不到就返回 null（用默认材质兜底）。</summary>
    Material GetSnakeMaterial()
    {
        if (snake == null || snake.Nodes.Count == 0) return null;

        GameObject headView = snake.Nodes[0].view;
        if (headView == null) return null;

        Renderer r = headView.GetComponent<Renderer>();
        return r != null ? r.sharedMaterial : null;
    }
}
