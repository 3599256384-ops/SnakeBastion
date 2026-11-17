using System.Collections.Generic;
using UnityEngine;

/* =====================================================================
 * 普通敌人 EnemyAI（普通兵）
 * ---------------------------------------------------------------------
 * 行为：从地图边缘出生 → 用 BFS 寻路走向中央核心 →
 *   - 有路     ：逐格移动（视觉连续平滑滑动）
 *   - 被蛇挡住 ：啃相邻蛇身（0.5 伤害 / 1.5s），节点咬断后继续前进
 *   - 到核心旁 ：停在核心相邻格啃核心（1 伤害 / 1s），不走进核心格
 *
 * 【状态机 State Machine】
 *   敌人在任一时刻只处于一种状态、按条件切换：
 *     Moving      正在沿路径移动
 *     BiteSnake   无路可走，正在啃蛇身
 *     AttackCore  已到核心相邻格，正在啃核心
 *     Waiting     暂时无可攻击目标，等待一小段时间后重新评估
 *
 * 【关键：核心格也当作“不可进入”】
 *   寻路的障碍判定 = 蛇身 或 核心格。这样敌人永远不会走到核心里与核心重叠，
 *   BFS 找不到(不可达的)终点时，会把敌人送到“离核心最近的可达格”=核心相邻格，
 *   敌人据此停下攻击核心。这是塔防里敌人贴边攻击目标的常见做法。
 *
 * 【逻辑 vs 表现】
 *   currentGrid 是逻辑位置（整数格）；视觉 transform 用 MoveTowards 连续滑动。
 *   寻路与攻击判定全部基于格子，移动速度只影响画面、不影响玩法结果。
 * ===================================================================== */
public class EnemyAI : MonoBehaviour
{
    /// <summary>敌人可能处于的状态（enum=枚举，一组有名字的常量）。</summary>
    public enum State { Moving, BiteSnake, AttackCore, Waiting }

    [Header("依赖")]
    [SerializeField] GridManager grid;
    [SerializeField] SnakeController snake;
    [SerializeField] CoreManager core;

    [Header("出生")]
    // 出生格；(-1,-1) = 自动在地图边缘随机选一个非蛇格
    [SerializeField] Vector2Int spawnGrid = new Vector2Int(-1, -1);

    [Header("移动")]
    [SerializeField] float moveSpeed = 0.8f;       // 移动速度（格/秒）
    [SerializeField] float repathInterval = 0.5f;  // 每隔多久重新寻路/重新评估（应对蛇移动）
    [SerializeField] float viewHeight = 0.6f;      // 视觉离地面高度（胶囊半高×缩放）

    [Header("转向")]
    // 转向速度：越大转得越快（12 ≈ 约 0.1 秒转到位，看着自然；30+ 就接近瞬间翻面）
    [SerializeField] float turnSpeed = 12f;
    // 模型自身"正面"的偏移角（度）：
    //   0   = 模型正面朝 +Z（Unity 惯例，多数模型如此）
    //   180 = 模型正面朝 -Z（常见于从 Blender 导出的、面向 -Y 的模型）
    //   ±90 = 正面朝 +X / -X
    // 判断方法：Play 时看敌人是不是"背对着走"或"横着走"，按需调整。
    [SerializeField] float modelYawOffset = 0f;

    [Header("动画")]
    // 留空 = 不做动画（敌人静止不动，但逻辑照常）。所以没配动画也能正常玩。
    [SerializeField] Animator animator;
    // 与 Animator Controller 里 Parameters 的名字完全一致（大小写敏感）
    [SerializeField] string movingParam = "Moving";
    // 攻击用 **Bool**（持续状态），配合 Attack 状态**循环播放**。
    //
    // 【为什么不是 Trigger】（踩过的坑）
    //   用 Trigger 时：触发一次 → 动画播完 → 自动回 Idle → 但敌人还在啃 → Idle 一直播 ✗
    //   （现象：敌人在啃蛇，但动画是站着的）
    //   用 Bool 时：啃咬期间 Attacking 一直为 true → Attack 状态一直保持（循环播放）✓
    //   停止啃咬 → Attacking 变 false → 回 Idle ✓
    //
    // 【Bool 版必须注意的两个状态机设置】（否则会"每帧重新进入 → 动画抽搐"）
    //   ① Any State → Attack 的 **Can Transition To Self 必须取消勾选**
    //      勾选时：只要条件满足，连"已经在 Attack"都会被判定为"可以再进入一次"
    //      → 每帧重新进入 → 动画重置到第 0 帧 → 抽搐 ✗
    //   ② Attack → Idle 的条件必须是 Attacking = false（不能为空）
    //      空条件会导致无条件退出 → 一进就出 ✗
    [SerializeField] string attackingParam = "Attacking";
    // 参数名对应的哈希值：每帧用字符串访问 Animator 会有哈希计算开销，
    // 缓存成 int 后就是纯整数比较（Unity 官方的推荐做法）。
    int movingHash;
    int attackingHash;
    // 上一次同步给 Animator 的状态，用于"只在变化时才写"，避免每帧都调 SetBool
    bool lastAnimMoving;
    bool lastAnimAttacking;
    bool animHashesCached;

    [Header("调试")]
    // 临时诊断：打印每次动画参数变化（默认关，排查问题时打开）
    [SerializeField] bool logAnimation = false;

    [Header("自身生命（炮塔用）")]
    [SerializeField] int maxHp = 8;

    [Header("受击反馈")]
    // 被炮塔打中时整只闪一下的颜色（受击闪红）：让"炮塔确实在造成伤害"在 Game 视图里看得见。
    // 之前只有一条 Debug.DrawLine 曳光线，那玩意儿只在 Scene 视图里显示，
    // Game 视图除非打开 Gizmos 否则什么都看不到 —— 给人的错觉就是"炮塔没效果"。
    // 【为什么用红色而不是白色】红色是"受伤"的通用语义，且和蛇身闪红同色（1, 0.25, 0.2），
    //   整局视觉语言统一 ✓
    [SerializeField] Color hitFlashColor = new Color(1f, 0.25f, 0.2f, 1f);
    // 受击闪红持续时长（秒）。炮塔驻守时约 0.5 秒一发，
    //   0.1 秒在 60fps 下只有 6 帧、容易看漏，调到 0.15 更稳。
    [SerializeField] float hitFlashDuration = 0.15f;

    [Header("啃蛇身")]
    [SerializeField] float biteDamage = 0.5f;      // 每口伤害
    [SerializeField] float biteInterval = 1.5f;    // 啃咬冷却（秒）
    // 啃咬判定半径（世界单位）：从敌人中心算，视觉上够得着的距离。
    // 一格 = 1 单位。之前 1.3 在蛇自由移动时偶尔会"蛇明明挡路却判不到"→ 敌人待机 ✗
    //   调到 1.55 留多一点容错（蛇身是连续曲线，不一定正好落在格心）；
    //   再大就会出现"隔着一段距离凭空咬"✗，所以只加一点点。
    [SerializeField] float biteReach = 1.55f;
    // 【已废弃】脱离距离。
    // 旧逻辑：咬住的那节蛇跑得比这更远时放弃它、重新找目标。
    // 现在改成"固定路线 + 只啃路线下一格"，每帧都用 TryFindBiteTargetOnCell 重新确认，
    // 天然不会出现"咬住不放"的问题，这个参数不再参与判断。
    // 保留不删：避免场景里的旧数据变成未知字段，也方便以后想回退对比。
#pragma warning disable 414
    [SerializeField] float biteReleaseDistance = 1.6f;
#pragma warning restore 414

    [Header("啃核心")]
    [SerializeField] int coreDamage = 1;
    [SerializeField] float coreAttackInterval = 1f;

    [Header("进攻路线（挡路就拆墙）")]
    // 【已废弃，保留仅为兼容场景里已有的序列化数据】
    // 旧策略用“绕行额外步数是否超过本值”来决定啃不啃，但曼哈顿距离本身已包含直角绕行成本，
    // 导致 L 形墙的 detour 恒为 0 → 敌人永远绕、永不啃。
    // 现在改为“下一步要踩的格子是蛇就啃”（见 RequestNext 注释），这个字段不再参与任何判断。
    // 保留而不删除：一是避免场景里那条数据变成未知字段，二是万一想回退到旧策略方便对比。
#pragma warning disable 414
    [SerializeField] int detourTolerance = 2;
#pragma warning restore 414
    // 【已废弃】啃咬粘性。
    // 旧策略：开始啃之后至少啃满这么久才允许重新考虑，防止"啃一下走半步"。
    // 现在改成 PvZ 式"有就啃、没有就走"（每帧重新确认面前有没有蛇），不再需要粘性。
    // 保留不删：避免场景里的旧数据变成未知字段，也方便以后想回退对比。
#pragma warning disable 414
    [SerializeField] float minBiteCommit = 1.5f;
#pragma warning restore 414
    // 【已废弃】换目标格的门槛。
    // 旧策略：当前目标仍可达时，只有新目标比它短 goalSwitchMargin 步以上才换。
    // 现在改成“目标一旦选定就不再换”（见 UpdateGoalCell 注释），这个字段不再参与判断。
    // 保留不删：避免场景里的旧数据变成未知字段，也方便以后想回退对比。
#pragma warning disable 414
    [SerializeField] int goalSwitchMargin = 2;
#pragma warning restore 414

    // 四方向，static readonly 全局只建一次
    static readonly Vector2Int[] Dirs = { Vector2Int.up, Vector2Int.down, Vector2Int.left, Vector2Int.right };

    State state;
    Vector2Int currentGrid;          // 已到达的逻辑格
    Vector2Int? moveTarget;          // 正在走向的格（null=当前没有目标）
    // 正在啃的蛇节点**索引**（不是格子！）。
    // 为什么存索引而不是格子：蛇在滑行，逻辑格随时在变；只有"咬住这一节"才稳定。
    // 索引在节点被咬断后可能越界，所以每次啃咬都要校验（见 TickBiteSnake）。
    int biteTargetIndex = -1;

    // ===== 固定路线（V4：出生时定一次，之后永不重算）=====
    // 【为什么要固定路线】
    //   旧逻辑每 0.5 秒重算一次 BFS，蛇一动路径长度就变，
    //   于是敌人会"走一半发现另一条路更短 → 掉头"，玩家看到的就是无意义的绕路。
    //   现在改成：**出生时随机挑一个核心邻格，算一条到它的路径，之后只沿这条路走**。
    //   好处：
    //     · 行为完全可预测（玩家能看出它冲哪边来）
    //     · 零 BFS（只在出生时算一次，之后每帧只查"下一格是什么"）
    //     · 彻底消灭绕路
    //   蛇挡在路上怎么办？→ 啃掉它（"挡路就拆"），路线本身不变。
    readonly List<Vector2Int> path = new List<Vector2Int>();  // 从出生格到目标格的完整路径（不含出生格）
    int pathIndex;                   // 当前走到路径的第几格（= 下一步要走的那格的下标）
    Vector2Int? goalGrid;            // 锁定的进攻目标格（核心四邻之一）；null = 出生时没找到可达的

    // 【已废弃】啃咬粘性倒计时。现在改为 PvZ 式"有就啃、没有就走"，不再使用。
    // 保留不删：避免其他代码引用时报错，也方便以后想回退对比。
    [System.NonSerialized] float biteCommitTimer;
    float repathTimer;               // 重新寻路/评估计时
    float actionTimer;               // 攻击/啃咬节拍累计
    int hp;                          // 当前血量
    bool dead;                       // 是否已死亡
    bool initialized;                // Start 是否已经跑完（SpawnAtGrid 需要据此决定“只记出生格”还是“立刻搬过去”）

    // —— 受击反馈与外观（纯表现）——
    // 用 MaterialPropertyBlock 改色而不是 renderer.material：后者会复制一份材质实例、破坏合批（同 SnakeController）。
    static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

    // 【为什么需要三个属性名】（和 SnakeController 踩过的同一个坑）
    //   敌人模型来自不同来源，材质 shader 不同、颜色属性名也不同：
    //     · URP Lit（fbx 导入）        → _BaseColor
    //     · glTF/PbrMetallicRoughness  → baseColorFactor
    //     · Built-in Standard          → _Color
    //   只设 _BaseColor 的话，glb 敌人（UFO/蜘蛛/雪怪）**完全不会闪红** ✗
    //   不相干的 shader 会忽略不认识的属性，所以全设一遍没有副作用 ✓
    static readonly int[] ColorPropertyIds =
    {
        Shader.PropertyToID("_BaseColor"),
        Shader.PropertyToID("baseColorFactor"),
        Shader.PropertyToID("_Color"),
    };

    MaterialPropertyBlock mpb;
    Renderer bodyRenderer;
    float hitFlashTimer;

    // ===== 闪红材质替换（本次修复"敌人不闪红"）=====
    // 【为什么 MPB 覆盖不了颜色】
    //   敌人模型全部来自 glb（glTFast 导入），它的 shader 用
    //   CBUFFER_START(UnityPerMaterial) 声明颜色，属于 SRP Batcher 常量缓冲区 ——
    //   这种写法下 MaterialPropertyBlock **不生效** ✗
    //   所以只设 MPB 的话，挨打时画面什么都不变（之前就是这个现象）。
    //
    // 【修法】闪红期间临时把 sharedMaterial 换成一个共享的纯色 Unlit 材质，
    //   闪完换回原材质。纯色不吃贴图，100% 可见 ✓
    //   代价是那 0.1 秒看不出模型细节——但"闪红"本来就是警示提示，可接受。
    Renderer[] flashRenderers;          // 所有渲染器（蜘蛛等有多个子网格）
    Material[][] flashOriginalMats;     // 每个渲染器的原材质（含多槽），闪完要还原

    // 共享的闪红材质（所有敌人共用一份，避免每只都 new）
    static Material flashMaterial;

    // —— 兵种档案（EnemyArchetype）相关 ——
    // 记下预制体原本的体型与视觉高度：档案里的 scale 是“倍数”而不是绝对值，
    // 这样同一份档案既能用在原大小预制体上，也能用在已经是 1.3 倍的预制体上。
    Vector3 baseScale;
    float baseViewHeight;
    bool baseMeasurementsCached;   // 保证“量取原始体型/高度”只做一次（在 Awake 里做，见 Awake 注释）
    // 当前“静止状态”的颜色是否被兵种档案覆盖过，以及覆盖成什么色。
    // 为什么需要：挨打闪白结束后要恢复成“底色”，而底色可能是材质原色、也可能是兵种色；
    // 前者用 SetPropertyBlock(null) 清除覆盖即可，后者必须重新写回兵种色 —— 两种情况不能混。
    bool colorOverridden;
    Color baseColor;

    /// <summary>敌人是否已死亡（供生成方/对象池判断）。</summary>
    public bool IsDead => dead;

    /// <summary>
    /// 敌人当前所在的逻辑格子（只读）。
    /// 炮塔用格子距离判断射程：与寻路、啃咬、攻击核心用的是同一套格子度量，
    /// 不掺世界坐标，玩法结果稳定可复现（对应“逻辑层与表现层分离”的约定）。
    /// 注意 moveTarget 还没走完时这里是“已到达的那一格”，而不是正在滑向的那一格。
    /// </summary>
    public Vector2Int CurrentGrid => currentGrid;

    /// <summary>
    /// 场上所有“还挂着的”敌人（含刚被打死、本帧末尾才真正销毁的）。
    /// 炮塔系统靠它找目标：每次射击都 FindObjectsOfType 会遍历整个场景并产生临时数组，
    /// 而敌人是逐个生成的、炮塔手里没有它们的引用，所以需要一张全局查找表。
    /// 由 OnEnable / OnDisable 自动维护：被 Destroy（打死）或 SetActive(false)（以后接对象池回收）
    /// 都会自动移出，调用方不需要手动清理；列表里的元素仍可能是 IsDead=true 的，
    /// 取目标时要自己跳过（见 TurretSystem）。退出 Play 模式时所有对象都会 OnDisable，列表自动清空。
    /// </summary>
    public static readonly List<EnemyAI> Active = new List<EnemyAI>();

    void OnEnable()
    {
        if (!Active.Contains(this)) Active.Add(this); // Contains 双保险：同一物体重复启用不会重复登记
    }

    void OnDisable()
    {
        Active.Remove(this);
    }

    /// <summary>
    /// 该格子上现在是否有活着的敌人。
    /// 供蛇的移动判定使用：蛇头要进这一格之前先问一句，有敌人就拒绝进入，并进入眩晕（见 SnakeController）。
    /// 为什么用 CurrentGrid（已到达的逻辑格）而不是“正在滑向的格”：
    ///   敌人滑行途中逻辑位置还在上一格，这时判定为“不在”—— 与项目“判定全部基于格子”的约定一致。
    /// 开销 O(敌人数)，而调用点只在逻辑节拍里（约 0.35 秒一次），可以忽略。
    /// </summary>
    public static bool IsAnyEnemyAt(Vector2Int cell)
    {
        for (int i = 0; i < Active.Count; i++)
        {
            EnemyAI e = Active[i];
            if (e == null || e.IsDead) continue; // 已被打死、本帧末才销毁的，不算挡路
            if (e.CurrentGrid == cell) return true;
        }
        return false;
    }

    /// <summary>
    /// 有没有敌人"靠近"这个世界坐标（圆-圆距离判定）。
    ///
    /// 【为什么需要这个重载】
    ///   蛇改成自由移动后，蛇头的位置是连续的世界坐标，不再落在格子中心。
    ///   如果用 IsAnyEnemyAt(格子) 判定，斜向移动时会在格线附近抖动（这一帧算这格、下一帧算那格）✗
    ///   直接比世界距离，判定连续、无抖动 ✓
    ///
    /// 【为什么用 XZ 平面距离】地面是平的，y 恒为 0（蛇头和敌人都贴地），带 y 会误判。
    /// </summary>
    public static bool IsAnyEnemyNear(Vector3 worldPos, float radius)
    {
        float sqr = radius * radius;

        for (int i = 0; i < Active.Count; i++)
        {
            EnemyAI e = Active[i];
            if (e == null || e.IsDead) continue;

            Vector3 p = e.transform.position;
            float dx = p.x - worldPos.x;
            float dz = p.z - worldPos.z;
            if (dx * dx + dz * dz <= sqr) return true;
        }
        return false;
    }

    #region 初始化

    /// <summary>
    /// 【为什么这些“量取与取引用”要放在 Awake，而不是 Start】
    ///   Awake 在 Instantiate 的那一刻就同步执行，一定早于 WaveManager 随后的 Configure()；
    ///   而 Start 要等到这一帧的 Update 之前才执行。池里“新建出来”的敌人实际处理顺序是：
    ///       Awake → SpawnAtGrid → Configure → Start
    ///   于是：
    ///     · 若在 Start 里才量 baseScale，Configure 读到的还是 (0,0,0)，乘上缩放倍数会把敌人缩成 0
    ///       → 画面上**完全看不见**（这就是本轮踩到的真实 bug）；
    ///     · 若在 Start 里才取 bodyRenderer，兵种颜色在 Configure 时无处可写 → 破坏者不会变红。
    ///   一句话：**别人可能在你 Start 之前用到的东西，必须在 Awake 里准备好。**
    /// </summary>
    void Awake()
    {
        bodyRenderer = GetComponentInChildren<Renderer>();
        CacheFlashRenderers();
        mpb = new MaterialPropertyBlock();

        CacheBaseMeasurements();
    }

    /// <summary>量取预制体原本的体型与视觉高度（幂等：重复调用没有副作用）。</summary>
    void CacheBaseMeasurements()
    {
        if (baseMeasurementsCached) return;

        baseMeasurementsCached = true;
        baseScale = transform.localScale; // 兵种档案里的 scale 是它的“倍数”，不是绝对值
        baseViewHeight = viewHeight;      // 视觉高度也要按同样倍数放大，否则大块头会陷进地里
    }

    void Start()
    {
        // 注意：“每局状态”（血量、死亡标记、状态机…）不在这里设置 —— 统一由 InitForSpawn() 负责。
        // 这样“新建出来的敌人”和“池里复用出来的敌人”走的是同一条初始化路径，
        // 不会出现两处各设一半、复用时就漏掉的情况（池化最常见的 bug 来源）。
        // 渲染器 / 属性块 / 原始体型已在 Awake 里准备好（原因见 Awake 注释）。

        // 依赖兜底（很关键）：Enemy 预制体里的 grid/snake/core 只能是 null——预制体资产无法引用
        // 场景里的对象，只有“在场景里手动摆放的那一只”才在场景中被覆盖成真实引用。
        // 而 WaveManager 是 Instantiate(预制体) 生成的克隆体，拿到的是预制体的 null 值，
        // 所以必须在这里自己找一遍，否则波次生成出来的敌人一 Start 就会因为 grid 为 null 崩溃。
        if (grid == null) grid = FindObjectOfType<GridManager>();
        if (snake == null) snake = FindObjectOfType<SnakeController>();
        if (core == null) core = FindObjectOfType<CoreManager>();

        // 三个依赖缺一不可：grid 用于坐标换算、snake 用于障碍判定、core 是寻路终点。
        // 场景配置有问题时直接停掉本组件并明确报警，好过每帧空引用刷屏。
        if (grid == null || snake == null || core == null)
        {
            Debug.LogWarning("EnemyAI：场景里缺少 GridManager / SnakeController / CoreManager，" +
                             "敌人无法寻路，已停用（请检查场景配置）。");
            enabled = false;
            return;
        }

        InitForSpawn(); // 出生初始化（池化复用时会再调用一次，见该方法注释）

        initialized = true; // 标记：之后再有 SpawnAtGrid 调用就要“整只重置”而不是只记出生格
    }

    /// <summary>
    /// 出生 / 复用初始化：把这只敌人的全部运行时状态恢复成“刚出生”的样子。
    /// 为什么必须单独抽出来：接了对象池之后 Start 只会执行一次，而同一个敌人对象会被反复取出来复用；
    /// 如果不在复用时清状态，上一波残留的血量 / 死亡标记 / 状态机 / 计时器就会原样带到下一波
    /// （典型现象：新敌人一出生就被当成“已死”而不动，或者僵在上一波的位置上）。
    /// </summary>
    void InitForSpawn()
    {
        hp = maxHp;
        dead = false;

        // 上一次死亡时可能正停在“闪白”中途：恢复成“底色”，否则复用出来会一直白着。
        // 注意用 RestoreBaseColor 而不是直接清覆盖 —— 兵种色也是“底色”的一种。
        hitFlashTimer = 0f;
        RestoreBaseColor();

        state = State.Moving;
        moveTarget = null;
        actionTimer = 0f;

        // 重新寻路的计时器给一个**随机初值（错峰）**：不这么做的话，同一波生成的敌人会永远在同一帧
        // 一起做决策，帧时间出现规律尖峰；错开之后总计算量不变、峰值被摊平。
        // （Random 必须写全 UnityEngine.Random：本文件 using 了 System，裸写会二义 CS0104。）
        repathTimer = UnityEngine.Random.Range(0f, Mathf.Max(0.05f, repathInterval));

        // 进攻路线也要清空：池化复用出来的敌人不能带着“上一波的路线”
        goalGrid = null;
        biteCommitTimer = 0f;
        biteTargetIndex = -1;   // 上一局咬的那一节：必须清掉，否则会对着新蛇的同一索引乱咬
        path.Clear();
        pathIndex = 0;

        // 确定出生格：未指定则自动在边缘选空格
        if (spawnGrid.x < 0) spawnGrid = PickEdgeCell();
        currentGrid = spawnGrid;

        transform.position = GridWorld(currentGrid); // 放到出生格

        // ★ 出生时算一次路线（之后永不重算）：
        //   随机挑一个核心邻格，BFS 出一条到它的路径。
        //   注意必须在 currentGrid 设好之后调用 —— 路径是从"出生格"出发算的。
        BuildPathOnce();

        RequestNext(); // 求第一步（它会根据路线下一格是空/蛇/核心，决定走/啃/打）
    }

    /// <summary>
    /// 指定出生格（AGENTS.md 约定的对外接口，由 WaveManager 调用）。
    /// 两种情况都要正确处理：
    ///   1) 本组件的 Start 还没跑（刚 Instantiate 出来那一刻）—— 只记下 spawnGrid，
    ///      随后 Start 会调用 InitForSpawn() 完成初始化（新建对象的正常路径）；
    ///   2) Start 已经跑过（对象池复用同一个敌人）—— 必须**整只重置**再摆到新出生格：
    ///      因为 Start 不会再执行第二次，不清状态就会把上一波的血量/死亡标记/状态机一起带过来。
    /// </summary>
    public void SpawnAtGrid(Vector2Int spawnPos)
    {
        spawnGrid = spawnPos;

        if (!initialized) return; // 情况 1：交给 Start 里的 InitForSpawn

        InitForSpawn(); // 情况 2：池化复用 —— 完整重置状态并摆到新的出生格
    }

    /// <summary>在地图四周边缘收集“不被蛇占、不是核心”的格子，随机返回一个。</summary>
    Vector2Int PickEdgeCell()
    {
        var candidates = new List<Vector2Int>();

        for (int x = 0; x < grid.Width; x++)
        {
            TryAddEdge(candidates, new Vector2Int(x, 0));
            TryAddEdge(candidates, new Vector2Int(x, grid.Height - 1));
        }
        for (int y = 0; y < grid.Height; y++)
        {
            TryAddEdge(candidates, new Vector2Int(0, y));
            TryAddEdge(candidates, new Vector2Int(grid.Width - 1, y));
        }

        if (candidates.Count == 0) return new Vector2Int(0, 0);
        return candidates[Random.Range(0, candidates.Count)];
    }

    /// <summary>把一个边缘格加入候选（排除蛇身、核心基地、重复）。</summary>
    void TryAddEdge(List<Vector2Int> list, Vector2Int c)
    {
        if (snake.Occupies(c)) return;
        if (core.IsCoreCell(c)) return;   // 3×3 基地：任何一格都不能站
        if (!list.Contains(c)) list.Add(c);
    }

    #endregion

    #region 每帧更新

    void Update()
    {
        // 受击闪白先结算：即使“已死 / 核心已毁”，正在闪的那一下也要正常褪色
        UpdateHitFlash();

        if (dead || core.IsDead) return; // 已死或核心已毁：不再行动

        // 按当前状态执行对应逻辑（switch 把不同状态分发到不同方法）
        switch (state)
        {
            case State.Moving: TickMoving(); break;
            case State.BiteSnake: TickBiteSnake(); break;
            case State.AttackCore: TickAttackCore(); break;
            case State.Waiting: TickWaiting(); break;
        }

        UpdateAnimation();
    }

    /// <summary>
    /// 把当前 AI 状态同步给 Animator。
    ///   · Moving   用 **Bool**：走/不走（Walk ↔ Idle）
    ///   · Attacking 用 **Bool**：在不在啃咬（Any State → Attack）
    /// 两个都是"持续状态"，所以在值变化时才写一次即可。
    ///
    /// 【关键：状态机那边的设置必须配合】
    ///   · Attack 状态要勾 **Loop Time**（啃咬期间循环播）
    ///   · Any State → Attack 要**取消** Can Transition To Self（否则每帧重新进入 → 抽搐）
    ///   · Attack → Idle 的条件是 Attacking = false（不能为空）
    /// 详见 attackingParam 字段上方的注释。
    ///
    /// 【为什么只在"值变化时"才写参数】
    ///   Animator 的参数写入会触发内部查找与状态机求值。
    ///   敌人多起来后（几十只）每帧无脑调用是纯浪费，还可能反复触发过渡判断。
    /// </summary>
    void UpdateAnimation()
    {
        if (animator == null) return; // 没配动画：直接跳过（游戏照常运行）

        if (!animHashesCached)
        {
            movingHash = Animator.StringToHash(movingParam);
            attackingHash = Animator.StringToHash(attackingParam);
            animHashesCached = true;
        }

        bool isMoving = state == State.Moving;
        bool isAttacking = state == State.BiteSnake || state == State.AttackCore;

        if (isMoving != lastAnimMoving)
        {
            lastAnimMoving = isMoving;
            animator.SetBool(movingHash, isMoving);
        }

        if (isAttacking != lastAnimAttacking)
        {
            lastAnimAttacking = isAttacking;
            animator.SetBool(attackingHash, isAttacking);

            if (logAnimation)
            {
                Debug.Log($"[动画] {name}: state={state} attacking={isAttacking} " +
                          $"→ SetBool(\"{attackingParam}\", {isAttacking})");
            }
        }
    }

    #endregion

    #region 寻路

    /// <summary>
    /// 一次完整决策（开局 / 每到达一格 / 移动中每 0.5 秒 / 目标格被占时都会调用）：
    ///   ① 选定或保持“进攻目标格”（核心四邻中可达且最优的那个）—— **保持**就是“瞄定路线”；
    ///   ② 已经贴到核心 → 打核心；
    ///   ③ **下一步要去的格子被蛇占了 → 直接啃它**（“挡路就拆”策略）；
    ///   ④ 目标格不可达（被蛇切断）→ 同样优先拆墙；
    ///   ⑤ 四个邻格全都不可达（核心被彻底围死）→ 走兜底逻辑。
    ///
    /// 【为什么改成“挡路就啃”，而不是“绕行代价超过阈值才啃”】
    ///   旧逻辑用 detour = 有障碍步数 − 曼哈顿距离 来判断。问题是：
    ///   **曼哈顿距离本身就包含了“横着走再竖着走”的成本**，所以当蛇是一道 L 形/直角墙时，
    ///   绕过去的步数恰好等于曼哈顿距离 → detour = 0 → 敌人永远选择绕、永远不啃 ✗
    ///   （实测：把 tolerance 调成 0，敌人反而全都绕着走，一个都不啃。）
    ///
    ///   而这个游戏的核心玩法是“蛇用身体筑墙”，墙的意义就是“逼敌人拆”。
    ///   所以策略改成：**只要下一步要踩的格子是蛇，就停下来啃它**。
    ///   这样玩家能真正用蛇身挡住敌人，而不是被敌人绕过去。
    /// </summary>
    /// <summary>
    /// 一次决策（每走到一格 / 每 0.5 秒 都会调用）。
    ///
    /// 【V4 固定路线：不再做任何 BFS】
    ///   路线在出生时就定好了（见 BuildPathOnce），之后永不重算。
    ///   这里只做三件事：
    ///     ① 贴着核心 → 打核心
    ///     ② 看"路线的下一格"是什么：
    ///          · 蛇 → 啃它（且必须在攻击半径内够得着）
    ///          · 空 → 走过去
    ///          · 核心 → 打核心
    ///     ③ 路线走完了（或没有路线）→ 原地等待
    ///
    /// 【为什么这样能解决"意义不明的绕路"】
    ///   旧逻辑每 0.5 秒重算一次路径，蛇一动路径长度就变，
    ///   敌人就会"走一半发现另一条更短 → 掉头"，观感就是来回绕。
    ///   现在路线固定，它只可能沿一条线推进：要么走过去，要么把挡路的蛇啃掉。
    /// </summary>
    void RequestNext()
    {
        // ① 贴着核心基地：直接打（不管路线走没走完）
        //    注意用 IsAdjacentToCore 而不是 GridDist(...) == 1：
        //    3×3 基地有 12 个外圈格，而"距中心格 1"只有 4 格，会漏判 ✗
        if (core.IsAdjacentToCore(currentGrid))
        {
            EnterAttackCore();
            return;
        }

        // ② 没有路线（出生时四个邻格全被围死）：走兜底逻辑
        if (path.Count == 0 || pathIndex >= path.Count)
        {
            // 路线走完却还没到核心（理论上不该发生）：打核心或等待
            if (core.IsAdjacentToCore(currentGrid)) { EnterAttackCore(); return; }
            EnterWaiting();
            return;
        }

        Vector2Int nextCell = path[pathIndex];

        // ③ 路线下一格是核心基地 → 打核心
        if (core.IsCoreCell(nextCell))
        {
            EnterAttackCore();
            return;
        }

        // ④ 攻击范围内有蛇 → 咬它
        //
        // 【为什么不再看"路线下一格是不是被蛇占着"】（本次改动的核心）
        //   蛇改成自由移动后，它的位置是连续世界坐标，不再落在格心。
        //   用 snake.Occupies(nextCell) 判断"路上有没有蛇"，会因为蛇在两格之间而时真时假 ✗
        //   表现就是：蛇明明挡在面前，敌人却判不到 → EnterWaiting 待机不动。
        //
        //   所以改成：**每帧在攻击半径内扫一遍，够得着就咬**。
        //   格子从此只用于 BFS 寻路（算一条到核心的路线），战斗判定全部用世界坐标距离 ✓
        if (TryFindBiteTargetInRange(out biteTargetIndex))
        {
            EnterBiteSnake();
            return;
        }

        // ⑤ 路线下一格是空的 → 走过去
        //   （如果那格被蛇占着但够不着，也照走：走过去自然就进攻击范围了）
        moveTarget = nextCell;
        state = State.Moving;
    }

    /// <summary>
    /// 出生时算一次路线：随机挑一个核心邻格，BFS 出一条到它的路径，存进 path。
    ///
    /// 【为什么随机】
    ///   每个敌人从不同方向进攻，玩家需要分兵防守；如果全都走同一条路，
    ///   防守就变成"堆一个点"，没有策略深度。
    ///
    /// 【为什么 BFS 只在出生时算一次】
    ///   之后蛇怎么动都不影响这条路 —— 蛇挡路就啃掉，路线本身不变。
    ///   这样既有"从出生点绕开地图障碍"的合理性，又完全没有运行时开销。
    ///
    /// 【为什么障碍判定要忽略蛇】
    ///   出生时蛇可能刚好挡在路上，但那条路依然是"逻辑上正确的进攻路线"；
    ///   敌人会把挡路的蛇啃掉再继续走。如果把蛇算进障碍，
    ///   出生时就会选一条"躲开蛇"的路线 → 又变成绕路。
    /// </summary>
    void BuildPathOnce()
    {
        path.Clear();
        pathIndex = 0;
        goalGrid = null;

        // 收集候选目标格：基地外圈所有格（3×3 基地 = 16 个候选，而不是原来的 4 个）
        //
        // 【为什么从 4 个变成 16 个】
        //   1×1 核心时，敌人只能从上下左右 4 个方向贴上来。
        //   3×3 基地时，外圈是 5×5 的外框 = 16 格（含 4 个斜角）。
        //   候选越多 → 每只敌人的进攻路线越分散 → 玩家必须"围一圈"而不是"堵一个点" ✓
        var candidates = new List<Vector2Int>(core.GetAttackableCells());

        if (candidates.Count == 0) return;

        // 随机打乱候选顺序，逐个尝试：找到第一条能走通的路就用它
        // （打乱而不是"随便挑一个然后失败就放弃"：避免随机到被围死的方向就原地不动）
        for (int i = candidates.Count - 1; i > 0; i--)
        {
            int j = UnityEngine.Random.Range(0, i + 1);
            (candidates[i], candidates[j]) = (candidates[j], candidates[i]);
        }

        foreach (Vector2Int goal in candidates)
        {
            if (!TryBuildPathTo(goal, out List<Vector2Int> result)) continue;

            path.AddRange(result);
            goalGrid = goal;
            return;
        }

        // 四个方向全走不通（核心被完全围死）：path 留空，运行时走兜底逻辑
    }

    /// <summary>
    /// 用 BFS 算一条从当前位置到 goal 的路径（忽略蛇身，只避开核心格）。
    /// 成功时 result 是"不含起点、含终点"的格子序列；失败返回 false。
    /// </summary>
    bool TryBuildPathTo(Vector2Int goal, out List<Vector2Int> result)
    {
        result = null;

        // 复用 Pathfinding 的距离图：它记录"每个可达格是从哪来的"，可以反推整条路径
        Dictionary<Vector2Int, int> dist = Pathfinding.DistancesFrom(
            grid.Width, grid.Height, currentGrid, IsBlockedIgnoringSnake);

        if (!dist.ContainsKey(goal)) return false; // 走不到

        // 从 goal 反向贪心回溯：每步找一个"距离比当前小 1"的邻居
        var reversed = new List<Vector2Int>();
        Vector2Int cur = goal;
        int guard = 0;

        while (cur != currentGrid)
        {
            reversed.Add(cur);

            int curDist = dist[cur];
            bool stepped = false;

            for (int i = 0; i < Dirs.Length; i++)
            {
                Vector2Int n = cur + Dirs[i];
                if (!dist.TryGetValue(n, out int d)) continue; // 不可达/越界
                if (d != curDist - 1) continue;                // 只走"距离刚好小 1"的邻居

                cur = n;
                stepped = true;
                break;
            }

            if (!stepped) return false;      // 理论上不会发生（距离图保证有路）
            if (++guard > 10000) return false; // 防御：避免极端情况死循环
        }

        reversed.Reverse(); // 反转成"从起点出发"的顺序
        result = reversed;
        return true;
    }

    /// <summary>
    /// 选定进攻目标格：核心四邻里“从当前位置可达、且路径最短”的那一个。
    ///
    /// 【关键规则：只选一次，之后不再更换】
    ///   一旦选定某个邻格，就一直朝它走，直到出现下列**不得不换**的情况：
    ///     · 那个邻格变得不可达（被蛇堵死）→ 换一个可达的
    ///     · 四个邻格全不可达 → goalGrid = null，交给兜底逻辑
    ///
    /// 【为什么去掉“新目标明显更短才换”的门槛】（踩过的坑）
    ///   旧逻辑是：当前目标还能用，且新目标比它短 goalSwitchMargin 步以上才换。
    ///   问题是敌人**每 0.5 秒重算一次**，蛇又一直在动，路径长度不断变化 ——
    ///   只要某次重算让另一个邻格“刚好短了 2 步”，它就会换目标、掉头，
    ///   于是出现“走到一半又绕回去”的观感 ✗（玩家看到的就是"老是在绕路"）
    ///   改成“只选一次”之后，敌人的路线是**一条直线到底**，非常直观：
    ///   它瞄准某个邻格 → 路上有蛇就啃 → 啃通了继续走 → 到了就打核心。
    ///   这也更符合塔防的观感（敌人像在“冲一个点”，而不是在找最优解）。
    ///
    /// dist 参数是调用方刚算好的距离图（一次 BFS 覆盖 4 个候选格），不必重复搜索。
    /// </summary>
    /// <remarks>
    /// 【V4 已废弃，保留不删】
    ///   现在路线在出生时由 BuildPathOnce 算一次并缓存（path 列表），运行时不再调用本方法。
    ///   保留它的原因：万一想回退到"运行时动态选目标"的策略，可以直接接回来；
    ///   另外也方便对照阅读两种策略的差异。
    /// </remarks>
    void UpdateGoalCell(Dictionary<Vector2Int, int> dist)
    {
        // 已经有目标，且它仍然可达 → 保持不变（这就是"只选一次"）
        if (goalGrid.HasValue)
        {
            if (dist.ContainsKey(goalGrid.Value)) return; // 还通着：不换
            // 不可达了（被蛇堵死）：往下走，重新挑一个
        }

        int bestLen = int.MaxValue;
        Vector2Int best = default;

        // 遍历基地外圈所有格（3×3 基地 = 16 格），找最近的可达格
        IReadOnlyList<Vector2Int> attackCells = core.GetAttackableCells();
        for (int i = 0; i < attackCells.Count; i++)
        {
            Vector2Int candidate = attackCells[i];

            // 距离图里查得到 = 可达；查不到 = 不可达（被蛇占 / 被围住）
            if (!dist.TryGetValue(candidate, out int len)) continue;
            if (len >= bestLen) continue;

            bestLen = len;
            best = candidate;
        }

        if (bestLen == int.MaxValue)
        {
            goalGrid = null; // 外圈全不可达 → 交给兜底逻辑
            return;
        }

        goalGrid = best;
    }

    /// <summary>
    /// 【V4 已废弃，保留不删】沿"当前 goalGrid"走一步。
    /// 现在路线固定（path 列表），由 RequestNext 直接读 path[pathIndex]，不再需要这个。
    /// </summary>
    bool MoveOneStepTowardGoal()
    {
        Vector2Int? next = Pathfinding.FindNextStep(
            grid.Width, grid.Height, currentGrid, goalGrid.Value, IsBlocked);

        if (!next.HasValue || next.Value == currentGrid) return false; // 原地 / 无处可去

        moveTarget = next.Value;
        state = State.Moving;
        return true;
    }

    /// <summary>
    /// 【V4 已废弃，保留不删】“能打就打，打不到就靠近”的旧决策。
    /// 现在 RequestNext 直接判断"路线下一格是蛇/空/核心"，逻辑更简单。
    /// </summary>
    void DecideMeleeOrApproach()
    {
        if (core.IsAdjacentToCore(currentGrid)) { EnterAttackCore(); return; }

        // 用**视觉距离**选目标（不是逻辑格），见 TryFindBiteTarget 的注释
        if (TryFindBiteTarget(out biteTargetIndex)) { EnterBiteSnake(); return; }

        if (!MoveOneStepTowardGoal()) EnterWaiting();
    }

    /// <summary>
    /// 【V4 已废弃，保留不删】核心被完全围死时的兜底寻路。
    /// 现在 BuildPathOnce 在出生时就处理了"四个方向全走不通"的情况（path 留空 → 原地等待）。
    /// </summary>
    void LegacyRequestNext()
    {
        // 旧兜底：目标是"中心格"（1×1 核心时代的写法）。
        // 3×3 基地下中心格进不去，所以这里用一个可达的外圈格作目标更合理；
        // 但本方法已废弃不调用，为了"逻辑上仍自洽"，取第一个外圈格。
        IReadOnlyList<Vector2Int> attackCells = core.GetAttackableCells();
        if (attackCells.Count == 0) { EnterWaiting(); return; }

        Vector2Int? next = Pathfinding.FindNextStep(
            grid.Width, grid.Height, currentGrid, attackCells[0], IsBlocked);

        if (!next.HasValue || next.Value == currentGrid)
        {
            DecodeBlocked();
            return;
        }

        moveTarget = next.Value;
        state = State.Moving;
    }

    /// <summary>
    /// 寻路用的障碍判定：蛇身占据的格子、以及核心基地的所有格子，都不能进入。
    /// 单独写成方法（而非每次写 lambda），可被多处复用、也少产生临时委托。
    /// </summary>
    bool IsBlocked(Vector2Int cell)
    {
        return snake.Occupies(cell) || core.IsCoreCell(cell);
    }

    /// <summary>
    /// “理想路线”的障碍判定：**只把核心格当障碍，完全忽略蛇身**。
    ///
    /// 用途：算出“如果没有蛇，我会怎么走”。拿它的下一步去和蛇的实际位置比对，
    /// 就能知道**蛇有没有挡在我去核心的必经之路上** —— 这是“挡路就啃”策略的判据。
    ///
    /// 为什么不能直接用 IsBlocked 算：它已经把蛇身排除了，
    /// 返回的下一步永远不是蛇格，于是“前面有蛇”这个判断永远不成立（这是上一版的 bug）。
    /// </summary>
    bool IsBlockedIgnoringSnake(Vector2Int cell)
    {
        return core.IsCoreCell(cell); // 基地 9 格都不能进入（那是终点本身）
    }

    /// <summary>移动状态每帧：朝目标格滑动，到达后推进路线、求下一步。</summary>
    void TickMoving()
    {
        // 定时重新评估：蛇可能移走，让被挡的路重新可用；也可能新蛇挡上来。
        // 注意：这只是"重新检查下一格"，**不会重算路线**（路线在出生时就定死了）。
        repathTimer += Time.deltaTime;
        if (repathTimer >= repathInterval)
        {
            repathTimer = 0f;
            ReconsiderPath();
        }

        if (!moveTarget.HasValue) { RequestNext(); return; }

        // 正在走的目标格若变成障碍（蛇移动过来挡路）：放弃这一步，重新决策
        // （RequestNext 会判定"路线下一格是蛇"→ 转为啃咬）
        if (IsBlocked(moveTarget.Value))
        {
            moveTarget = null;
            RequestNext();
            return;
        }

        Vector3 targetWorld = GridWorld(moveTarget.Value);

        // 转向：让模型面朝"它正在走的方向"。
        // 不转的话，敌人会像方块一样横向滑行，看着很假。
        // 用 Slerp 平滑转向（而不是瞬间对齐）：格子移动是一格一格跳的，
        // 瞬间转向会让模型在拐角处"啪"地一下翻面。
        FaceTowards(targetWorld - transform.position);

        // MoveTowards：朝目标匀速移动，最多移动 moveSpeed*dt，自动不会越过目标
        transform.position = Vector3.MoveTowards(
            transform.position, targetWorld, moveSpeed * Time.deltaTime);

        // 到达目标格：更新逻辑位置，推进路线索引，再求下一步
        if (Vector3.Distance(transform.position, targetWorld) < 0.02f)
        {
            currentGrid = moveTarget.Value;
            moveTarget = null;

            // ★ 推进固定路线：如果刚到的这一格正好是"路线上的下一格"，索引前移
            //    （用判断而不是无脑 ++：万一因为啃咬/等待导致位置和路径不同步，也不会越界）
            if (pathIndex < path.Count && path[pathIndex] == currentGrid)
            {
                pathIndex++;
            }

            RequestNext();
        }
    }

    /// <summary>
    /// 让模型平滑地朝向某个方向（只用水平面，忽略 Y 分量）。
    ///
    /// 【为什么要忽略 Y】敌人贴地移动，方向向量的 Y 分量应该恒为 0；
    /// 但如果目标点和自己在不同高度（比如 viewHeight 有差异），
    /// 带上 Y 会让模型"抬头看天"。
    ///
    /// 【modelYawOffset 是什么】不同模型的"正面"不一样：
    ///   · 多数模型正面朝 +Z（Unity 惯例）→ offset = 0
    ///   · 有的模型正面朝 -Z（背对镜头）→ offset = 180
    ///   · 有的朝 +X → offset = 90（或 -90）
    /// 如果敌人转向后看起来"背对着走"或"横着走"，就是这里需要调。
    /// </summary>
    void FaceTowards(Vector3 dir)
    {
        dir.y = 0f;
        if (dir.sqrMagnitude < 0.0001f) return; // 方向退化：保持当前朝向，避免 LookRotation 报错

        Quaternion look = Quaternion.LookRotation(dir.normalized, Vector3.up);
        if (Mathf.Abs(modelYawOffset) > 0.01f)
        {
            look *= Quaternion.Euler(0f, modelYawOffset, 0f); // 修正模型自身的正面朝向
        }

        // 帧率无关的指数平滑：turnSpeed 越大转得越快（12 ≈ 约 0.1 秒转到位）
        float t = 1f - Mathf.Exp(-turnSpeed * Time.deltaTime);
        transform.rotation = Quaternion.Slerp(transform.rotation, look, t);
    }

    /// <summary>
    /// 移动中定时重新评估（每 repathInterval 秒一次）：直接走完整决策流程。
    /// 为什么可以这么简单：
    ///   · 目标格**只选一次**（除非它变得不可达），所以不会因为重算而改道；
    ///   · 啃咬是 PvZ 式"有就啃、没有就走"，每帧自己判断，不需要粘性。
    /// </summary>
    void ReconsiderPath()
    {
        RequestNext();
    }

    /// <summary>
    /// 【V4 已废弃，保留不删】旧版"走不动时该做什么"的分支（打核心 / 啃蛇 / 等待）。
    /// 现在由 RequestNext 直接按"路线下一格是什么"决定，不再需要它。
    /// </summary>
    void DecodeBlocked()
    {
        if (core.IsAdjacentToCore(currentGrid))
        {
            EnterAttackCore();
            return;
        }

        if (TryFindBiteTarget(out biteTargetIndex))
        {
            EnterBiteSnake();
            return;
        }

        EnterWaiting();
    }

    #endregion

    #region 啃蛇身

    /// <summary>
    /// 进入啃蛇身状态。
    /// 重置 actionTimer：从"刚张开嘴"开始算，第一口在 biteInterval 之后咬下。
    /// （不再重置 biteCommitTimer —— 粘性机制已废弃，见字段注释。）
    /// </summary>
    void EnterBiteSnake()
    {
        actionTimer = 0f;
        state = State.BiteSnake;
    }

    void TickBiteSnake()
    {
        // 【V4 逻辑：只啃"路线上的下一格"那节蛇】
        //   每帧检查：
        //     · 路线下一格还是蛇吗？→ 是就继续啃，不是就走
        //     · 那节蛇还够得着吗？  → 跑远了就重新找（蛇在滑行，可能暂时"够不着"）
        //   不设粘性、不设最短啃咬时间 —— 蛇一让开敌人立刻就走（PvZ 式）。

        // ② 路线走完了 / 没有路线 → 交给主决策
        if (pathIndex >= path.Count)
        {
            RequestNext();
            return;
        }

        // ③ 每帧重新在攻击范围内找蛇（世界坐标距离）
        //   【为什么不用"路线下一格还是不是蛇"】蛇自由移动后不在格心，
        //   那个判定会时真时假 → 敌人一会儿咬一会儿回去走路，来回抽搐 ✗
        //   改成"够得着就继续咬，够不着就回去走路"，行为稳定 ✓
        if (!TryFindBiteTargetInRange(out biteTargetIndex))
        {
            // 攻击范围内已经没有蛇了 → 回去走路
            RequestNext();
            return;
        }

        // ④ 面朝目标（用视觉位置，和玩家看到的一致）
        IReadOnlyList<SnakeNode> nodes = snake.Nodes;
        if (biteTargetIndex < 0 || biteTargetIndex >= nodes.Count) { RequestNext(); return; }

        Vector3 targetPos = nodes[biteTargetIndex].view != null
            ? nodes[biteTargetIndex].view.transform.position
            : nodes[biteTargetIndex].viewWorldPos;
        FaceTowards(targetPos - transform.position);

        // ⑤ 按固定节拍咬
        actionTimer += Time.deltaTime;
        if (actionTimer >= biteInterval)
        {
            actionTimer = 0f;
            snake.DamageNodeByIndex(biteTargetIndex, biteDamage);
            AudioManager.Instance?.PlayBite();
        }
    }

    /// <summary>
    /// 【V4 主用】在**指定格子**上找那节蛇，并确认它在我攻击半径内。
    ///
    /// 为什么按格子找，而不是遍历所有节点挑最近的：
    ///   现在路线是固定的，敌人只关心"我下一步要踩的那格"有没有蛇。
    ///   按格子找 → 精确、不会选到旁边不挡路的蛇、也不会因为几节距离相近而抖动。
    ///
    /// 为什么还要检查半径：
    ///   蛇在滑行，逻辑上"那格被占"的瞬间，视觉上那节可能还在半格之外。
    ///   如果不管距离直接咬，就会出现"隔空啃"的观感 ✗
    ///   所以要求：**视觉位置**到我 的水平距离 ≤ biteReach 才允许咬。
    ///
    /// 返回 true 时 nodeIndex 是那一节的索引（给 DamageNodeByIndex 用）。
    /// </summary>
    /// <summary>
    /// 在**攻击半径内**找最近的一节蛇（世界坐标距离），找到就返回它的节点索引。
    ///
    /// 【为什么改成这个，替代 TryFindBiteTargetOnCell】
    ///   蛇自由移动后位置是连续世界坐标，不再落在格心。
    ///   "某格有没有蛇"这种判定会因为蛇在两格之间而时真时假 ✗
    ///   直接扫距离：每帧问一次"我够得着哪一节"，够得着就咬，简单可靠 ✓
    ///
    /// 【为什么选最近的那节】
    ///   敌人视觉上正对着哪节就咬哪节，符合直觉；也避免"咬到远处那节"的怪异感。
    ///
    /// 【为什么只用 XZ 距离】
    ///   地面是平的，蛇身和敌人都在同一高度附近；带 Y 会因为方块被抬高而引入固定偏差 ✗
    /// </summary>
    bool TryFindBiteTargetInRange(out int nodeIndex)
    {
        nodeIndex = -1;

        IReadOnlyList<SnakeNode> nodes = snake.Nodes;
        if (nodes == null || nodes.Count == 0) return false;

        Vector3 myPos = transform.position;
        float bestSqr = biteReach * biteReach;
        int best = -1;

        for (int i = 0; i < nodes.Count; i++)
        {
            SnakeNode node = nodes[i];
            if (node == null) continue;

            // 用连续世界位置（自由移动下这才是真实位置）；没有就退回 transform
            Vector3 p = node.view != null ? node.view.transform.position : node.viewWorldPos;

            float dx = p.x - myPos.x;
            float dz = p.z - myPos.z;
            float sqr = dx * dx + dz * dz;

            if (sqr > bestSqr) continue;   // 超出攻击半径

            bestSqr = sqr;
            best = i;
        }

        if (best < 0) return false;

        nodeIndex = best;
        if (logAnimation)
        {
            Debug.Log($"[啃咬] {name}: 攻击范围内锁定节点 {best}，距离 {Mathf.Sqrt(bestSqr):F2}");
        }
        return true;
    }

    /// <summary>
    /// 【已废弃，保留供旧逻辑调用】按格子找蛇节点。
    /// 蛇自由移动后位置不再对齐格子，这个判定会不稳定，已被 TryFindBiteTargetInRange 取代。
    /// </summary>
    bool TryFindBiteTargetOnCell(Vector2Int cell, out int nodeIndex)
    {
        nodeIndex = -1;

        IReadOnlyList<SnakeNode> nodes = snake.Nodes;
        if (nodes == null || nodes.Count == 0) return false;

        Vector3 myPos = transform.position;
        float reachSqr = biteReach * biteReach;

        // 在节点里找"逻辑格 == cell"的那一节
        for (int i = 0; i < nodes.Count; i++)
        {
            SnakeNode node = nodes[i];
            if (node == null || node.view == null) continue;
            if (node.gridPos != cell) continue;   // 不是这一格，跳过

            Vector3 p = node.view.transform.position;
            float dx = p.x - myPos.x;
            float dz = p.z - myPos.z;

            if (dx * dx + dz * dz > reachSqr)
            {
                // 逻辑上是这格，但视觉上还没滑到够得着的范围 → 这一帧先不咬
                // （下一帧它会更近，或者蛇会移走）
                if (logAnimation)
                {
                    Debug.Log($"[啃咬] {name}: 目标格 {cell} 有蛇，但视觉距离 " +
                              $"{Mathf.Sqrt(dx * dx + dz * dz):F2} > reach {biteReach:F2}，等待");
                }
                return false;
            }

            nodeIndex = i;
            if (logAnimation)
            {
                Debug.Log($"[啃咬] {name}: 锁定格子 {cell} 上的节点 {i}，" +
                          $"距离 {Mathf.Sqrt(dx * dx + dz * dz):F2}");
            }
            return true;
        }

        return false; // 这一格上找不到蛇节点（可能刚被咬断）
    }

    /// <summary>
    /// 【V4 已不再使用，保留供兜底逻辑调用】找"视觉上紧贴着我"的那节蛇，返回它的节点索引。
    /// </summary>
    bool TryFindBiteTarget(out int nodeIndex)
    {
        nodeIndex = -1;

        IReadOnlyList<SnakeNode> nodes = snake.Nodes;
        if (nodes == null || nodes.Count == 0) return false;

        Vector3 myPos = transform.position;
        float reachSqr = biteReach * biteReach;

        // 【选目标的判据：谁在我"朝向核心"的那一侧、且最挡路】
        //
        // 为什么要看方向，而不是单纯比距离：
        //   敌人站在两节蛇的交界处时，两节的视觉距离几乎相同（实测 1.04 / 1.05），
        //   光比距离必然抖动。而玩家心里的"面前那一节"是**朝核心方向的那一节** ——
        //   所以这里把"到核心的方向"作为主轴：
        //     · 投影 > 0 表示那节在敌人前方（朝核心一侧）
        //     · 投影越大 = 越"在前面" = 越挡路
        //   于是先按"前方程度"排序，前方程度接近时才比距离。
        //
        // 这样敌人在两节之间时，会稳定地选"更靠核心的那节"，和玩家直觉一致。
        Vector3 toCore = grid.GridToWorld(core.CoreGrid) - myPos;
        toCore.y = 0f;
        Vector3 coreDir = toCore.sqrMagnitude > 0.0001f ? toCore.normalized : Vector3.forward;

        float bestSqr = reachSqr;          // 当前最优的平方距离
        float bestForward = float.MinValue; // 当前最优的"前方投影"
        const float TieDistance = 0.15f;    // 距离差小于这个值视为"一样近"

        for (int i = 0; i < nodes.Count; i++)
        {
            SnakeNode node = nodes[i];
            if (node == null || node.view == null) continue; // 没有视觉物体：跳过（理论上不会发生）

            Vector3 p = node.view.transform.position;
            // 只比较水平距离：方块和敌人可能有轻微高度差，带上 Y 会误判"太远"
            float dx = p.x - myPos.x;
            float dz = p.z - myPos.z;
            float sqr = dx * dx + dz * dz;

            if (sqr > reachSqr) continue; // 够不着，直接跳过

            float dist = Mathf.Sqrt(sqr);

            // 该节点在"朝核心方向"上的投影：越大 = 越在前面
            float forwardAmount = dx * coreDir.x + dz * coreDir.z;

            bool better;
            if (nodeIndex < 0)
            {
                better = true;                                  // 第一个够得着的：先占位
            }
            else if (dist < Mathf.Sqrt(bestSqr) - TieDistance)
            {
                // 明显更近（差超过 0.15）：距离优先
                // 为什么距离优先：如果有一节紧贴着我的脸，哪怕它不在正前方也该先咬它
                better = true;
            }
            else if (dist <= Mathf.Sqrt(bestSqr) + TieDistance)
            {
                // 距离几乎相同（站在两节交界处）→ 选**更靠核心方向**的那节
                better = forwardAmount > bestForward + 0.05f;
            }
            else
            {
                better = false;                                 // 明显更远：忽略
            }

            if (better)
            {
                bestSqr = Mathf.Min(bestSqr, sqr);
                bestForward = forwardAmount;
                nodeIndex = i;
            }
        }

        // —— 临时诊断（排查完删）——
        if (logAnimation)
        {
            if (nodeIndex >= 0)
            {
                Debug.Log($"[啃咬选目标] {name}: 选中节点 {nodeIndex}（共 {nodes.Count} 节），" +
                          $"距离 {Mathf.Sqrt(bestSqr):F2}，reach {biteReach:F2}");
            }
            else
            {
                // 找不到时也要打印：区分"周围根本没有蛇"和"有蛇但都超出 biteReach"
                float nearest = float.MaxValue;
                for (int i = 0; i < nodes.Count; i++)
                {
                    if (nodes[i] == null || nodes[i].view == null) continue;
                    Vector3 p = nodes[i].view.transform.position;
                    float dx = p.x - myPos.x, dz = p.z - myPos.z;
                    float d = Mathf.Sqrt(dx * dx + dz * dz);
                    if (d < nearest) nearest = d;
                }
                Debug.Log($"[啃咬选目标] {name}: 没找到目标！最近蛇节距离 " +
                          $"{(nearest > 1000f ? "无" : nearest.ToString("F2"))}，reach {biteReach:F2}");
            }
        }

        return nodeIndex >= 0;
    }

    #endregion

    #region 攻击核心

    void EnterAttackCore()
    {
        state = State.AttackCore;
        actionTimer = 0f;
    }

    /// <summary>停在核心基地外圈，每隔 coreAttackInterval 扣一次核心血量。</summary>
    void TickAttackCore()
    {
        if (core.IsDead) return;

        // 若不再贴着基地（极少数情况，比如被推开了）：重新评估
        if (!core.IsAdjacentToCore(currentGrid))
        {
            RequestNext();
            return;
        }

        // 攻击核心时面朝基地中心
        FaceTowards(grid.GridToWorld(core.CoreGrid) - transform.position);

        actionTimer += Time.deltaTime;
        if (actionTimer >= coreAttackInterval)
        {
            actionTimer = 0f;
            core.TakeDamage(coreDamage);
        }
    }

    #endregion

    #region 等待

    void EnterWaiting()
    {
        state = State.Waiting;
        repathTimer = 0f;
    }

    /// <summary>暂时无可攻击目标：每隔 repathInterval 重新评估一次。</summary>
    void TickWaiting()
    {
        repathTimer += Time.deltaTime;
        if (repathTimer >= repathInterval)
        {
            repathTimer = 0f;
            RequestNext();
        }
    }

    #endregion

    #region 对外接口 / 工具

    /// <summary>
    /// 敌人受到伤害（炮塔子弹调用）。返回是否因此死亡。
    /// 死亡时是**把敌人还给对象池**（不是 Destroy）—— 敌人是“一波一波高频生灭”的东西，
    /// 正是 AGENTS.md §6.3 要求池化的对象；反复 Instantiate/Destroy 会持续制造 GC。
    /// </summary>
    public bool TakeDamage(int amount)
    {
        if (dead) return false;

        hp -= amount;
        if (hp <= 0)
        {
            dead = true;

            // 还给池：池会把它 SetActive(false)，OnDisable 会顺带把它移出 EnemyAI.Active，
            // 于是炮塔选目标和蛇判断“前方有没有敌人”都会立刻不再把它算成活的。
            // 若它是场景里手摆的那只（不属于任何池），池会直接销毁它并给一条提示。
            SimplePool.Release(gameObject);
            return true;
        }

        // 没打死：闪一下，让玩家看见“这一发打中了、这只还剩几发才倒”
        FlashOnHit();
        return false;
    }

    /// <summary>
    /// 缓存所有渲染器 + 各自的原始材质，供闪红时临时替换 / 闪完还原。
    ///
    /// 【为什么在 Awake 缓存】敌人从对象池复用时 Awake 只跑一次，
    ///   原材质在整个生命周期内不变，缓存一次就够，每帧不用再查 ✗
    /// 【为什么要数组】蜘蛛等模型有多个子网格（SkinnedMeshRenderer × 2），
    ///   只换第一个会导致"只有一条腿闪红" ✗
    /// </summary>
    void CacheFlashRenderers()
    {
        flashRenderers = GetComponentsInChildren<Renderer>(true);
        flashOriginalMats = new Material[flashRenderers.Length][];

        for (int i = 0; i < flashRenderers.Length; i++)
        {
            Renderer r = flashRenderers[i];
            flashOriginalMats[i] = r != null ? r.sharedMaterials : null;
        }
    }

    /// <summary>
    /// 取（必要时创建）共享的闪红材质：纯色 Unlit，不吃贴图、不依赖 shader 属性名。
    /// 【为什么用 Unlit】不需要光照就能亮，任何视角下都醒目；而且不会因为场景太暗而看不见。
    /// 【为什么是 static】一波 8 只敌人同时挨打，各建一份材质纯属浪费；
    ///   颜色通过 hitFlashColor 在每次闪红时同步（颜色相同，共享没有副作用）。
    /// </summary>
    static Material GetFlashMaterial(Color color)
    {
        if (flashMaterial == null)
        {
            Shader sh = Shader.Find("Universal Render Pipeline/Unlit");
            if (sh == null) sh = Shader.Find("Unlit/Color");
            if (sh == null) sh = Shader.Find("Standard");

            flashMaterial = new Material(sh) { name = "EnemyHitFlash" };
        }

        // 三个常见颜色属性都设一遍，兼容不同 shader
        flashMaterial.SetColor("_BaseColor", color);
        flashMaterial.SetColor("_Color", color);
        flashMaterial.SetColor("baseColorFactor", color);

        return flashMaterial;
    }

    /// <summary>
    /// 被击中时闪一下（纯表现）：把所有渲染器的材质临时换成纯色，由 UpdateHitFlash 还原。
    ///
    /// 【为什么不再用 MaterialPropertyBlock】见 flashRenderers 字段处的注释 ——
    ///   glTFast 的 shader 是 SRP Batcher 兼容写法（CBUFFER），MPB 覆盖不了颜色 ✗
    /// </summary>
    void FlashOnHit()
    {
        // 【兜底】Awake 时如果模型还没实例化（理论上不该发生，但对象池/热更可能出岔），
        //   这里补缓存一次，避免"敌人永远不闪红"这种静默失效 ✗
        // 【只在从未缓存过时补】如果 flashOriginalMats 已存在，说明缓存有效；
        //   此时若重跑 CacheFlashRenderers，会把"正在闪的纯色材质"当成原材质存下来
        //   → 闪完永远回不到贴图（敌人变成一坨红）✗
        if (flashOriginalMats == null) CacheFlashRenderers();
        if (flashRenderers == null || flashRenderers.Length == 0) return;

        hitFlashTimer = hitFlashDuration;

        Material flash = GetFlashMaterial(hitFlashColor);

        for (int i = 0; i < flashRenderers.Length; i++)
        {
            Renderer r = flashRenderers[i];
            if (r == null) continue;

            // 每个材质槽都换成纯红（多槽模型才会整只都闪）
            Material[] slots = r.sharedMaterials;
            if (slots == null || slots.Length == 0) continue;

            for (int k = 0; k < slots.Length; k++) slots[k] = flash;
            r.sharedMaterials = slots;

            // 属性块也清掉：避免兵种色的 MPB 残留干扰纯色显示
            r.SetPropertyBlock(null);
        }
    }

    /// <summary>还原所有渲染器的原材质（闪红结束时调用）。</summary>
    void RestoreFlashMaterials()
    {
        if (flashRenderers == null) return;

        for (int i = 0; i < flashRenderers.Length; i++)
        {
            Renderer r = flashRenderers[i];
            if (r == null) continue;

            if (flashOriginalMats != null && i < flashOriginalMats.Length && flashOriginalMats[i] != null)
            {
                r.sharedMaterials = flashOriginalMats[i];
            }
        }
    }

    /// <summary>
    /// 推进受击闪白计时；闪完就清掉属性块覆盖，回到材质本身的颜色。
    /// 平时一帧只做一次 if 判断，只有真在闪的那 0.1 秒里才去写渲染器。
    /// </summary>
    void UpdateHitFlash()
    {
        if (hitFlashTimer <= 0f) return;

        hitFlashTimer -= Time.deltaTime;
        if (hitFlashTimer > 0f) return;

        hitFlashTimer = 0f;
        RestoreFlashMaterials();   // 先换回原材质（纯色 → 贴图模型）
        RestoreBaseColor();        // 再恢复"底色"（可能是材质原色，也可能是兵种色）
    }

    /// <summary>
    /// 套用一份兵种档案（由 WaveManager 生成敌人时通过 EnemyArchetype.ApplyTo 调用）。
    /// 参数多，但每一个都只是“覆盖一个字段”，所以直接把字段名列出来，方便和 Inspector 对照。
    /// </summary>
    public void Configure(int maxHp, float moveSpeed, float biteDamage, float biteInterval,
                          int coreDamage, float coreAttackInterval,
                          float scale, bool overrideColor, Color color)
    {
        // 兜底：确保原始体型已经量过（正常情况 Awake 已经量了）。
        // 少了它，万一调用顺序变了就会把敌人缩成 0 —— 这种“静默消失”的 bug 最难查，所以留一道保险。
        CacheBaseMeasurements();

        this.maxHp = Mathf.Max(1, maxHp);
        this.moveSpeed = moveSpeed;
        this.biteDamage = biteDamage;
        this.biteInterval = Mathf.Max(0.05f, biteInterval);         // 夹一下：策划填 0 会变成每帧啃
        this.coreDamage = coreDamage;
        this.coreAttackInterval = Mathf.Max(0.05f, coreAttackInterval);

        // 体型：按倍数缩放（记的是预制体原大小，不是绝对值）
        float safeScale = Mathf.Max(0.05f, scale);
        transform.localScale = baseScale * safeScale;

        // 视觉高度跟着体型一起放大，否则大块头会半截埋进地里
        viewHeight = baseViewHeight * safeScale;

        // 颜色：只有明确要求覆盖时才写属性块（不覆盖就走材质原色，最省事也不会搞错）
        colorOverridden = overrideColor;
        baseColor = color;
        RestoreBaseColor();

        // Start 还没跑（刚创建出来的敌人）：数值设好就够了，Start 里的 InitForSpawn 会用它初始化。
        // Start 已经跑过（对象池复用）：必须立刻按新上限重置一次，
        // 否则会出现“血上限变成 8 了，但当前血量还是上一局的 0”这种半初始化状态。
        if (initialized) InitForSpawn();
    }

    /// <summary>
    /// 把渲染器恢复到“静止状态”的颜色：
    ///   - 档案没要求覆盖颜色 → SetPropertyBlock(null)，用材质原色；
    ///   - 档案要求覆盖颜色   → 重新写回兵种色。
    /// 挨打闪白结束时也走这里，所以“闪白 → 恢复成兵种色”是自动正确的。
    /// </summary>
    void RestoreBaseColor()
    {
        if (bodyRenderer == null) return;

        // 【先确保材质是原材质】如果闪红还没结束就被 Configure/池化复用调用，
        //   这里必须先把纯色材质换回去，否则兵种色会写到纯红材质上（永远显示红色）✗
        RestoreFlashMaterials();

        if (!colorOverridden)
        {
            bodyRenderer.SetPropertyBlock(null); // null = 清除覆盖，回到材质原色
            return;
        }

        if (mpb == null) mpb = new MaterialPropertyBlock();

        mpb.Clear();
        mpb.SetColor(BaseColorId, baseColor);
        bodyRenderer.SetPropertyBlock(mpb);
    }

    /// <summary>格子 -> 世界位置（xz 平面 + 固定视觉高度）。</summary>
    Vector3 GridWorld(Vector2Int g) =>
        grid.GridToWorld(g) + Vector3.up * viewHeight;

    /// <summary>两格之间的曼哈顿距离（|x差|+|y差|）。</summary>
    static int GridDist(Vector2Int a, Vector2Int b) =>
        Mathf.Abs(a.x - b.x) + Mathf.Abs(a.y - b.y);

    #endregion
}
