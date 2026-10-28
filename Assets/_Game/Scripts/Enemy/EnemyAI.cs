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

    [Header("自身生命（炮塔用）")]
    [SerializeField] int maxHp = 8;

    [Header("受击反馈")]
    // 被炮塔打中时整只闪一下的颜色（受击闪白）：让“炮塔确实在造成伤害”在 Game 视图里看得见。
    // 之前只有一条 Debug.DrawLine 曳光线，那玩意儿只在 Scene 视图里显示，
    // Game 视图除非打开 Gizmos 否则什么都看不到 —— 给人的错觉就是“炮塔没效果”。
    [SerializeField] Color hitFlashColor = Color.white;
    // 闪白持续时长（秒）。炮塔驻守时约 0.5 秒一发，0.1 左右既能看清又不会一直白着
    [SerializeField] float hitFlashDuration = 0.1f;

    [Header("啃蛇身")]
    [SerializeField] float biteDamage = 0.5f;      // 每口伤害
    [SerializeField] float biteInterval = 1.5f;    // 啃咬冷却（秒）

    [Header("啃核心")]
    [SerializeField] int coreDamage = 1;
    [SerializeField] float coreAttackInterval = 1f;

    [Header("进攻路线（挡路就拆墙）")]
    // 绕行的“额外步数”在这个范围内 → 绕过去；超过 → 拆掉挡路的那节蛇身。
    // 越小 = 敌人越爱啃墙（墙越“硬”、越像真正的塔防）；越大 = 越接近“能绕就绕”的旧行为。
    [SerializeField] int detourTolerance = 2;
    // 啃咬粘性：开始啃之后，至少每隔这么久才允许重新考虑“是不是改绕路更好”，
    // 避免蛇在墙边来回摆动时敌人“啃一下、走半步、再啃一下”地抽搐。
    [SerializeField] float minBiteCommit = 1.5f;
    // 换目标格的门槛：新目标必须比当前目标至少短这么多步才值得换。
    // 这就是“瞄定一条路线”的稳定性来源（否则两个等距的目标格会来回跳，敌人原地抖）。
    [SerializeField] int goalSwitchMargin = 2;

    // 四方向，static readonly 全局只建一次
    static readonly Vector2Int[] Dirs = { Vector2Int.up, Vector2Int.down, Vector2Int.left, Vector2Int.right };

    State state;
    Vector2Int currentGrid;          // 已到达的逻辑格
    Vector2Int? moveTarget;          // 正在走向的格（null=当前没有目标）
    Vector2Int biteTarget;           // 正在啃的蛇身格
    Vector2Int? goalGrid;            // 锁定的进攻目标格（核心四邻之一）；null = 四个都不可达 → 走兜底逻辑
    float biteCommitTimer;           // 啃咬粘性倒计时（>0 期间不轻易改判为“绕路”）
    float repathTimer;               // 重新寻路/评估计时
    float actionTimer;               // 攻击/啃咬节拍累计
    int hp;                          // 当前血量
    bool dead;                       // 是否已死亡
    bool initialized;                // Start 是否已经跑完（SpawnAtGrid 需要据此决定“只记出生格”还是“立刻搬过去”）

    // —— 受击反馈与外观（纯表现）——
    // 用 MaterialPropertyBlock 改色而不是 renderer.material：后者会复制一份材质实例、破坏合批（同 SnakeController）。
    static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    MaterialPropertyBlock mpb;
    Renderer bodyRenderer;
    float hitFlashTimer;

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

        // 进攻路线也要清空：池化复用出来的敌人不能带着“上一波的进攻目标格 / 啃咬粘性”
        goalGrid = null;
        biteCommitTimer = 0f;

        // 确定出生格：未指定则自动在边缘选空格
        if (spawnGrid.x < 0) spawnGrid = PickEdgeCell();
        currentGrid = spawnGrid;

        transform.position = GridWorld(currentGrid); // 放到出生格

        RequestNext(); // 求第一步（它会根据有没有路，把 state 设成 Moving 或交给 DecodeBlocked）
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

    /// <summary>把一个边缘格加入候选（排除蛇身、核心、重复）。</summary>
    void TryAddEdge(List<Vector2Int> list, Vector2Int c)
    {
        if (snake.Occupies(c)) return;
        if (c == core.CoreGrid) return;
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
    }

    #endregion

    #region 寻路

    /// <summary>
    /// 一次完整决策（开局 / 每到达一格 / 移动中每 0.5 秒 / 目标格被占时都会调用）：
    ///   ① 先选定或保持“进攻目标格”（核心四邻中可达且最优的那个）—— **保持**就是“瞄定路线”；
    ///   ② 已经贴到核心 → 打核心；
    ///   ③ 目标格可达 → 算“绕行额外步数”：在容忍度内就绕，超出就拆掉挡路的那节蛇身；
    ///   ④ 目标格不可达（被蛇切断）→ 同样优先拆墙（拆通了路自然就通）；
    ///   ⑤ 四个邻格全都不可达（核心被彻底围死）→ 走兜底逻辑（改造前的老行为）。
    /// 这样设计的目的：让“蛇身墙”真正有阻挡意义（挡住就得拆），同时避免敌人因为每 0.5 秒重算
    /// 而在两条路线之间来回抖（目标格有切换门槛、啃咬有粘性）。
    /// </summary>
    void RequestNext()
    {
        // 只做一次 BFS：拿到“从当前位置到每个可达格的步数”。挑目标格、算绕行代价都用它，
        // 省掉“对 4 个候选格各跑一次”的重复搜索（见 Pathfinding.DistancesFrom 的注释）。
        Dictionary<Vector2Int, int> dist = Pathfinding.DistancesFrom(
            grid.Width, grid.Height, currentGrid, IsBlocked);

        UpdateGoalCell(dist); // 目标格：核心四邻中最优的那个；全不可达 → null

        if (!goalGrid.HasValue)
        {
            LegacyRequestNext(); // 兜底：核心被围死，用“最近可达格 + 啃挡路”的老逻辑
            return;
        }

        if (GridDist(currentGrid, core.CoreGrid) == 1)
        {
            EnterAttackCore(); // 已经贴着核心：先打核心（不管目标格是哪一个邻格）
            return;
        }

        if (!dist.TryGetValue(goalGrid.Value, out int pathLen))
        {
            DecideMeleeOrApproach(); // 目标格不在距离图里 = 不可达：拆墙（拆通了路就通了）
            return;
        }

        int detour = pathLen - GridDist(currentGrid, goalGrid.Value); // 额外绕了多少步（0 = 直线可达）

        if (detour <= detourTolerance)
        {
            if (MoveOneStepTowardGoal()) return; // 绕得起：绕
        }

        DecideMeleeOrApproach(); // 绕太远（或迈不出步子）：优先拆墙，没墙可拆就继续靠近
    }

    /// <summary>
    /// 选定 / 保持进攻目标格：核心四邻里“从当前位置可达、且路径最短”的那一个。
    /// dist 参数就是调用方刚算好的距离图（**一次 BFS** 覆盖 4 个候选格 + 当前目标，不必重复搜索）。
    /// 稳定性规则（关键）：当前目标仍然可达时，只有新目标比它**至少短 goalSwitchMargin 步**才换 ——
    /// 否则目标会在两个等距格之间来回跳，敌人就原地抖（这是改造前“取第一个最小格”的隐患）。
    /// </summary>
    void UpdateGoalCell(Dictionary<Vector2Int, int> dist)
    {
        int bestLen = int.MaxValue;
        Vector2Int best = default;

        for (int i = 0; i < Dirs.Length; i++)
        {
            Vector2Int candidate = core.CoreGrid + Dirs[i];
            if (!grid.IsInside(candidate)) continue; // 核心贴地图边时的越界保护

            // 距离图里查得到 = 可达；查不到 = 不可达（被蛇占 / 被围住）
            if (!dist.TryGetValue(candidate, out int len)) continue;
            if (len >= bestLen) continue;

            bestLen = len;
            best = candidate;
        }

        if (bestLen == int.MaxValue)
        {
            goalGrid = null; // 四个邻格全不可达 → 交给兜底逻辑
            return;
        }

        if (goalGrid.HasValue)
        {
            int currentLen = dist.TryGetValue(goalGrid.Value, out int cl) ? cl : -1;

            // 当前目标还好用、且没有明显更优的 → 保持不变（“瞄定路线”就来自这里）
            if (currentLen >= 0 && bestLen + goalSwitchMargin > currentLen) return;
        }

        goalGrid = best;
    }

    /// <summary>朝当前目标格走一步；返回是否真的定下了移动目标。</summary>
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
    /// “能打就打，打不到就继续靠近目标，实在动不了就等一会儿”：
    ///   ① 贴核心 → 打核心；② 四邻有蛇 → 啃（挑离目标格最近的那节）；③ 还能靠近 → 靠近；④ 都不行 → 等。
    /// 把“该啃还是该走”的判断收在这一个方法里，避免散落多处导致行为不一致。
    /// </summary>
    void DecideMeleeOrApproach()
    {
        if (GridDist(currentGrid, core.CoreGrid) == 1) { EnterAttackCore(); return; }

        if (TryFindAdjacentSnake(out biteTarget)) { EnterBiteSnake(); return; }

        if (!MoveOneStepTowardGoal()) EnterWaiting();
    }

    /// <summary>
    /// 兜底逻辑（核心四邻全部不可达，例如被蛇彻底围死）：沿用改造前的行为 ——
    /// BFS 直奔核心格，走不到就停在“离核心最近的可达格”，再由 DecodeBlocked 决定啃什么。
    /// 保留它的理由：“完全围死”时“目标格”这个概念失效了，而这套老逻辑本来就是为那种局面设计的。
    /// </summary>
    void LegacyRequestNext()
    {
        Vector2Int? next = Pathfinding.FindNextStep(
            grid.Width, grid.Height, currentGrid, core.CoreGrid, IsBlocked);

        if (!next.HasValue || next.Value == currentGrid)
        {
            DecodeBlocked();
            return;
        }

        moveTarget = next.Value;
        state = State.Moving;
    }

    /// <summary>
    /// 寻路用的障碍判定：蛇身占据的格子、以及核心格子，都不能进入。
    /// 单独写成方法（而非每次写 lambda），可被多处复用、也少产生临时委托。
    /// </summary>
    bool IsBlocked(Vector2Int cell)
    {
        return snake.Occupies(cell) || cell == core.CoreGrid;
    }

    /// <summary>移动状态每帧：朝目标格滑动，到达后更新逻辑格、求下一步；并定时重算。</summary>
    void TickMoving()
    {
        // 定时重新评估（蛇可能移动让路或挡路）
        repathTimer += Time.deltaTime;
        if (repathTimer >= repathInterval)
        {
            repathTimer = 0f;
            ReconsiderPath();
        }

        if (!moveTarget.HasValue) { RequestNext(); return; }

        // 正在走的目标格若变成障碍（蛇移动过来挡路）：放弃这一步，用完整决策重来
        // （可能改成拆墙、也可能改道 —— 由 RequestNext 统一决定）
        if (IsBlocked(moveTarget.Value))
        {
            moveTarget = null;
            RequestNext();
            return;
        }

        Vector3 targetWorld = GridWorld(moveTarget.Value);

        // MoveTowards：朝目标匀速移动，最多移动 moveSpeed*dt，自动不会越过目标
        transform.position = Vector3.MoveTowards(
            transform.position, targetWorld, moveSpeed * Time.deltaTime);

        // 到达目标格：更新逻辑位置，再求下一步（统一由 RequestNext 决策）
        if (Vector3.Distance(transform.position, targetWorld) < 0.02f)
        {
            currentGrid = moveTarget.Value;
            moveTarget = null;
            RequestNext();
        }
    }

    /// <summary>
    /// 移动中定时重新评估（每 repathInterval 秒一次）：直接走完整决策流程。
    /// 为什么可以这么简单：切换目标格有 goalSwitchMargin 门槛、啃咬有 minBiteCommit 粘性，
    /// 所以“每 0.5 秒重算”不会再导致敌人在两条路线之间来回抖。
    /// </summary>
    void ReconsiderPath()
    {
        RequestNext();
    }

    /// <summary>
    /// 无法再靠近核心时，决定该做什么（按优先级）：
    ///   1) 已贴在核心相邻格 -> 攻击核心
    ///   2) 相邻有蛇身挡住   -> 啃蛇身
    ///   3) 暂时没有目标     -> 进入 Waiting，定时重试
    /// </summary>
    void DecodeBlocked()
    {
        if (GridDist(currentGrid, core.CoreGrid) == 1)
        {
            EnterAttackCore();
            return;
        }

        if (TryFindAdjacentSnake(out biteTarget))
        {
            EnterBiteSnake();
            return;
        }

        EnterWaiting();
    }

    #endregion

    #region 啃蛇身

    /// <summary>进入啃蛇身状态。同时重置“啃咬粘性”计时：既然决定啃了，就先啃满一段再说。</summary>
    void EnterBiteSnake()
    {
        actionTimer = 0f;
        biteCommitTimer = minBiteCommit;
        state = State.BiteSnake;
    }

    void TickBiteSnake()
    {
        // 目标格没有蛇身了（被别的敌人咬断 / 蛇移走）：重新评估，可能路通了或已贴核心
        if (!snake.Occupies(biteTarget))
        {
            RequestNext();
            return;
        }

        // 粘性：每啃满 minBiteCommit 秒，才允许重新考虑“是不是改绕路更好”。
        // 注意这里**不能**无条件调用 RequestNext —— 如果它重新决定啃，EnterBiteSnake 会把
        // actionTimer 清零，咬的节拍就永远走不完。所以只在“确实绕得起”时才交给 RequestNext。
        biteCommitTimer -= Time.deltaTime;
        if (biteCommitTimer <= 0f)
        {
            biteCommitTimer = minBiteCommit;

            if (goalGrid.HasValue)
            {
                int pathLen = Pathfinding.DistanceTo(grid.Width, grid.Height, currentGrid, goalGrid.Value, IsBlocked);
                int detour = pathLen - GridDist(currentGrid, goalGrid.Value);

                if (pathLen >= 0 && detour <= detourTolerance)
                {
                    RequestNext(); // 现在绕得起 → 重新决策（通常会改成走路）
                    return;
                }
            }
        }

        actionTimer += Time.deltaTime;
        if (actionTimer >= biteInterval)
        {
            actionTimer = 0f;
            snake.DamageNodeAt(biteTarget, biteDamage);

            // 啃咬音效：让“它正在拆我的墙”这件事听得见（比只看颜色变化直观）
            AudioManager.Instance?.PlayBite();

            // 若这一口把节点咬断，DamageNodeAt 内部已执行断裂；
            // 下一帧 Occupies 会发现目标消失、重新评估继续推进
        }
    }

    /// <summary>
    /// 找相邻四向中“被蛇占据、且离**当前进攻目标格**最近”的格子，优先啃挡在去目标路上的那节。
    /// 用目标格而不是核心格作为参照：这样啃的方向和它想走的路线一致（目标格未定时退回核心格）。
    /// 找到返回 true、结果写入 result；否则返回 false。
    /// </summary>
    bool TryFindAdjacentSnake(out Vector2Int result)
    {
        result = default;
        bool found = false;
        int bestDist = int.MaxValue;
        Vector2Int reference = goalGrid.HasValue ? goalGrid.Value : core.CoreGrid;

        for (int i = 0; i < Dirs.Length; i++)
        {
            Vector2Int c = currentGrid + Dirs[i];
            if (!snake.Occupies(c)) continue;

            int dist = GridDist(c, reference);
            if (dist < bestDist)
            {
                bestDist = dist;
                result = c;
                found = true;
            }
        }
        return found;
    }

    #endregion

    #region 攻击核心

    void EnterAttackCore()
    {
        state = State.AttackCore;
        actionTimer = 0f;
    }

    /// <summary>停在核心相邻格，每隔 coreAttackInterval 扣一次核心血量。</summary>
    void TickAttackCore()
    {
        if (core.IsDead) return;

        // 若不再贴着核心（极少数情况，核心位置变化）：重新评估
        if (GridDist(currentGrid, core.CoreGrid) != 1)
        {
            RequestNext();
            return;
        }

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
    /// 被击中时闪一下（纯表现）：给渲染器套一个“白色覆盖”，褪色由 UpdateHitFlash 负责。
    /// 渲染器在 Awake 里取（GetComponentInChildren 兼容“模型在子物体上”和“就在自己身上”两种结构）。
    /// </summary>
    void FlashOnHit()
    {
        if (bodyRenderer == null || mpb == null) return;

        hitFlashTimer = hitFlashDuration;

        mpb.Clear();
        mpb.SetColor(BaseColorId, hitFlashColor);
        bodyRenderer.SetPropertyBlock(mpb);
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
        RestoreBaseColor(); // 恢复“底色”（可能是材质原色，也可能是兵种色）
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
