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
 * 【为什么用格子距离而不是世界距离】
 *   项目约定“所有玩法判定基于格子坐标”（见 SnakeController 头部注释）。射程用曼哈顿距离，
 *   与 EnemyAI 里的 GridDist 是同一套度量，结果离散、可复现，不会随方块插值进度抖动。
 *   代价是射程范围呈菱形（曼哈顿）而不是圆形 —— 这是刻意选择，要改成圆形只要换距离函数。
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

    [Header("射速（验收：移动 0.35 倍 / 驻守 1.0 倍）")]
    [SerializeField] float fireRate = 2f;                 // 驻守（全速）时每秒发射几发
    [SerializeField] float movingRateMultiplier = 0.35f;  // 移动状态下的射速倍率

    [Header("火力")]
    // 【已废弃】射程（格，曼哈顿距离）。
    //   自由移动后炮塔位置是连续世界坐标，格子距离会失真（斜向更远），改用 rangeWorld。
    //   保留不删：场景里存着旧值，也方便以后想回退到格子版时直接用。
#pragma warning disable 414
    [SerializeField] int range = 4;
#pragma warning restore 414
    // 射程（世界单位，XZ 平面欧氏距离）。1 格 = 1 单位，所以 4 格 ≈ 4.0
    [SerializeField] float rangeWorld = 4f;
    [SerializeField] int damage = 1;         // 每发伤害；普通敌人 5 血 → 5 发打死

    [Header("子弹（对象池）")]
    // 子弹的可选预制体。留空就用运行时程序化生成的模板（一个去掉碰撞体的小方块）。
    // 以后有美术资源了，把预制体拖进来即可替换表现 —— 前提是它身上有 TurretProjectile 组件。
    [SerializeField] GameObject projectilePrefab;
    [SerializeField] float projectileSpeed = 9f;      // 飞行速度（世界单位/秒）；太快就看不清弹道
    [SerializeField] float projectileScale = 0.18f;   // 子弹大小（世界单位）；比蛇身方块 0.9 小得多才像子弹
    // 开局预热几颗：避免"第一次开火"那一帧才创建物体。
    // 【为什么降到 4】火球模型有 192 个碎片网格，每颗 = 192 个 Renderer；
    //   预热 12 颗会一次性实例化 2304 个网格，开局明显卡顿 ✗
    //   4 颗足够覆盖同时在空中的子弹，其余按需创建。
    [SerializeField] int prewarmCount = 4;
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
        float rate = CurrentFireRate();
        if (rate <= 0f) return;      // 射速或倍率被设成 0/负数：不开火（顺带避免 1/0 得到无穷大）

        float interval = 1f / rate;  // 两发之间的间隔（秒）
        IReadOnlyList<SnakeNode> nodes = snake.Nodes;

        // 从 1 到 Count-2 遍历：跳过头尾 —— SnakeController 不允许把头/尾升级成炮塔
        for (int i = 1; i < nodes.Count - 1; i++)
        {
            SnakeNode node = nodes[i];
            if (node.type != SnakeNodeType.Tower) continue; // 普通蛇身：跳过

            Vector3 towerPos = node.view != null ? node.view.transform.position : transform.position;

            // ---- ① 先找目标并写瞄准方向（每帧都做，跟冷却无关）----
            //   【为什么冷却中也要写】炮塔应该"持续盯着敌人"，而不是开火瞬间才转头 ✗
            //   没目标就清掉 hasAim，让 SnakeController 回落到"跟随蛇身朝向"。
            EnemyAI target = FindTarget(towerPos);
            if (target != null)
            {
                Vector3 to = target.transform.position - towerPos;
                to.y = 0f;
                node.hasAim = to.sqrMagnitude > 0.000001f;
                if (node.hasAim) node.aimDir = to.normalized;
            }
            else
            {
                node.hasAim = false;
            }

            // ---- ② 冷却结算 ----
            // 冷却先走时间，再判断能不能开火：
            // 这样“这段时间没目标”的炮塔冷却一直是冷的，目标一进射程就立刻开火，
            // 而不是还要再白等一个射击间隔。
            if (node.fireCooldown > 0f)
            {
                node.fireCooldown -= Time.deltaTime;
                continue;
            }

            if (target == null) continue; // 射程内没有敌人：保持冷却为 0，等目标进来

            node.fireCooldown = interval;
            Fire(node, i, target);
        }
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
    /// 在射程内挑一个目标：离该炮塔格子曼哈顿距离最近的活敌人；没有则返回 null。
    /// 选“最近”而不是“血最少/最贵”：塔防里先打最逼近防线的敌人更符合直觉，
    /// 而且不需要额外读敌人血量（EnemyAI 也没暴露血量）。
    /// from：炮塔所在格子。
    /// </summary>
    EnemyAI FindTarget(Vector3 towerWorldPos)
    {
        EnemyAI best = null;
        float bestDist = float.MaxValue;

        // 用 EnemyAI 自己的注册表，而不是 FindObjectsOfType：
        // 后者每次调用都要遍历整个场景并产生临时数组，炮塔一多就是明显的 GC 与耗时。
        List<EnemyAI> all = EnemyAI.Active;
        for (int i = 0; i < all.Count; i++)
        {
            EnemyAI e = all[i];

            // 刚被打死、本帧末尾才真正销毁的敌人还留在注册表里：跳过，避免对着尸体开火
            if (e == null || e.IsDead) continue;

            // 【改成世界坐标射程】
            //   蛇改成自由移动后，炮塔不再钉在格心，而是跟着身体在任意世界位置移动。
            //   如果还用"格子曼哈顿距离"判定，斜向时射程会明显失真（斜着看更远）✗
            //   直接用 XZ 平面欧氏距离：连续、各方向一致，和玩家的直觉（一个圆）相符 ✓
            float d = WorldDist(towerWorldPos, e.transform.position);
            if (d > rangeWorld) continue;      // 超出射程
            if (d >= bestDist) continue;       // 不比我已知的更近

            bestDist = d;
            best = e;
        }
        return best;
    }

    /// <summary>
    /// 开火：从对象池取一颗子弹，从炮塔位置朝目标发射。
    /// 注意伤害不在这一刻结算了 —— 改由子弹命中时结算（见 TurretProjectile）。
    /// tower：开火的炮塔节点；nodeIndex：它在蛇身列表里的索引（用于取炮台枪口位置）；
    /// target：目标敌人。
    /// </summary>
    void Fire(SnakeNode tower, int nodeIndex, EnemyAI target)
    {
        if (projectileTemplate == null || tower.view == null) return;

        // 枪口位置 = 炮台模型的实际世界位置。
        // 【为什么不再用蛇身节点位置】炮台是挂在蛇身之上的独立物体
        //   （SnakeController.turretViews，带底座抬高），
        //   从蛇身表面发子弹会看起来"从身体里钻出来"✗
        //   这里问蛇要炮台位置，才是玩家看到的枪口 ✓
        Vector3 muzzle = snake.GetTurretMuzzle(nodeIndex);

        GameObject bullet = SimplePool.Get(projectileTemplate, muzzle, Quaternion.identity);
        if (bullet == null) return;

        TintBullet(bullet); // 池化对象是复用的：每次取出来都要重置表现

        TurretProjectile projectile = bullet.GetComponent<TurretProjectile>();
        if (projectile == null)
        {
            // 模板缺组件：绝不能把一颗“不会飞、也不会自己回收”的子弹留在场上
            Debug.LogWarning("TurretSystem：子弹身上没有 TurretProjectile 组件，已回收。");
            SimplePool.Release(bullet);
            return;
        }

        projectile.Launch(target, damage, projectileSpeed, projectileMaxLifetime);

        // 开火音效：?. 保证场景里没挂 AudioManager 时静默跳过，不报错
        AudioManager.Instance?.PlayShoot();

        // 开火后坐力：让"炮塔在打"这件事在画面里也有反馈。
        // 注意这里调的是 NotifyFire 而不是 RequestShake —— 前者内部带节流，
        // 多座塔同时开火只会合并成一次轻微震动（详见 FollowCamera.RequestFireShake 的注释）。
        FollowCamera.NotifyFire();

        if (drawTracer)
        {
            Debug.DrawLine(muzzle, target.transform.position, tracerColor, tracerDuration);
        }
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

    /// <summary>两格之间的曼哈顿距离（保留：旧的格子版判定还会用到，也方便对照阅读）。</summary>
    static int GridDist(Vector2Int a, Vector2Int b) =>
        Mathf.Abs(a.x - b.x) + Mathf.Abs(a.y - b.y);

    /// <summary>
    /// 两个世界坐标在 XZ 平面上的距离（炮塔射程判定用）。
    /// 【为什么忽略 Y】地面是平的，蛇身和敌人都在同一高度附近；
    ///   带上 Y 会让"抬高后的方块中心"和"贴地的敌人轴心"之间产生固定偏差 ✗
    /// </summary>
    static float WorldDist(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x;
        float dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }
}
