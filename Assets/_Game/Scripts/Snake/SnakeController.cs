using System.Collections.Generic;
using UnityEngine;

/* =====================================================================
 * 《蛇阵围城》—— 蛇控制器 SnakeController
 * ---------------------------------------------------------------------
 * 职责：负责“蛇”的全部行为，包括
 *   1. 读取玩家键盘输入（WASD / 方向键）
 *   2. 输入缓冲（快速连转不吞键）
 *   3. 按固定节拍在格子上移动、增长、撞墙判定
 *   4. 驱动 3D 方块平滑跟随（让格子移动看起来不生硬）
 *   5. 给蛇头 / 身体 / 炮塔染不同颜色
 *   6. 【本版新增】被敌人攻击：节点受伤、血量归零后蛇身断裂
 *
 * 【最重要的设计思想：逻辑层 与 表现层 分离】
 *   - 逻辑层：蛇在“哪个格子”用整数坐标 Vector2Int 表示，所有玩法判定
 *            （移动、碰撞、阻挡、炮塔、伤害）都基于格子，离散、精确、可复现。
 *   - 表现层：屏幕上看到的 3D 方块用 Vector3.Lerp 平滑插值移动，纯粹为了好看，
 *            它不影响任何玩法结果。
 *   好处：玩法稳定好调试，画面可以随便改而不会改坏逻辑。以后把方块换成
 *        美术模型，只动表现层，本脚本逻辑一行都不用改。
 *
 * 术语：继承 MonoBehaviour 表示这是一个“组件(Component)”，要挂在场景的
 *      某个 GameObject 上才能运行；Start / Update 是 Unity 的生命周期函数，
 *      由引擎在固定时机自动调用（Start 开始时一次，Update 每帧一次）。
 * ===================================================================== */
// [DefaultExecutionOrder(-100)]：让本脚本的 Start 排在所有默认顺序(0)的脚本之前。两个原因：
//   1) InitSnake 负责创建初始蛇身，而 EnergyManager.Start 生成能量球时要调 snake.Occupies()
//      避开蛇身。蛇不先建好，能量球就可能生成在蛇身上，甚至开局那一个球直接被蛇头白吃掉。
//      （Unity 的规则是：所有 Start 都在当帧任何 Update 之前执行，但同为默认顺序的脚本
//         Start 谁先谁后是未定义的，所以这里显式指定。）
//   2) 出生位置要按核心格推算，但 CoreManager 是在自己的 Start 里才把“自动取中心”的
//      (-1,-1) 解析成真实格子。本脚本先跑时读到的还是 (-1,-1)，因此 InitSnake 里用与
//      CoreManager 完全相同的中心规则做了兜底（见 InitSnake），两种情况都能算对。
[DefaultExecutionOrder(-100)]
public class SnakeController : MonoBehaviour
{
    [Header("依赖")]   // [Header] 让字段在 Inspector 面板里分组显示，纯展示用
    [SerializeField] GridManager grid;          // 引用场景里的网格管理器，用来做“格子<->世界坐标”转换
    [SerializeField] CoreManager core;          // 引用中央核心，蛇不能进入核心格
    [SerializeField] GameObject nodePrefab;     // 【旧】方块节点预制体；useModelNodes = false 时使用
    [SerializeField] Transform bodyRoot;        // 所有蛇节点的父物体，用于层级整理；留空脚本会自动建一个
    [SerializeField] EnergyManager energy;      // 能量账本：生长要从这里扣能量。留空则在 Start 自动在场景里找一个（见 Start）

    [Header("机械蛇模型（平口切分段）")]
    // 【为什么要三个预制体】蛇头/身/尾造型不同，而生长逻辑里
    //   nodes[0] 永远是头、nodes.Last 永远是尾 —— 按索引选 prefab 即可 ✓
    // 【为什么要单独开关】留一条回退到旧 Cube 的路：
    //   模型出问题时把 useModelNodes 关掉，立刻回到纯色方块，方便对比排查。
    [SerializeField] bool useModelNodes = true;
    [SerializeField] GameObject headPrefab;
    [SerializeField] GameObject bodyPrefab;
    [SerializeField] GameObject tailPrefab;

    // 模型离地高度（世界单位）：平口模型 pivot 在中心，抬高一点让它"坐"在地面上。
    // 美术已在 prefab 里调好尺寸；这里只管高度，不动缩放 ✓
    [SerializeField] float modelViewHeight = 0.4f;

    // 模型朝向：模型蛇是长条形，必须跟着路径转弯；方块转不转都一样，所以旧逻辑没有这一步。
    // 【关键】模型原始朝向沿 +X（平口切时长轴检测出来是 X）。
    //   如果导入后实际朝向不同，改这里的 modelForwardOffset 即可，不用动模型文件 ✓
    [SerializeField] float modelForwardOffset = 0f;

    // 【头/尾各自额外的 Y 轴旋转】（度）
    //   为什么需要：FlatSeg_00（头）与 FlatSeg_13（尾）切自长轴两端，
    //   它们保留着原始朝向 —— 头脸朝 -X、尾尖朝 +X，方向本来相反。
    //   上面统一让 +X 朝移动方向后，头尾会各自反 180° ✗
    //   分别给一个偏移量即可校正，不用改模型文件 ✓
    [SerializeField] float headYawOffset = 180f;
    [SerializeField] float tailYawOffset = 0f;

    // 【已废弃】转向平滑速度。
    //   原意是用 Slerp 让朝向慢慢转过去求"柔和"，但实测会让蛇身/蛇尾**滞后于蛇头** ✗
    //   现在改成"位置连续插值 + 中心差分 + 路径圆滑"的即时几何平滑，不再需要时间平滑。
    //   保留不删：场景里可能存着旧值，删了会变成未知字段，也方便以后对比两种方案。
#pragma warning disable 414
    [SerializeField] float modelTurnSpeed = 6f;
#pragma warning restore 414

    // 【路径圆滑度】0~1：把每节位置往"前后两节中点"拉一点，直角折线变圆弧。
    //   0 = 严格按格心（会看到折角）；越大越圆，但太大会让蛇身缩短/挤成一团。
    [Range(0f, 1f)][SerializeField] float modelPathSmooth = 0.45f;

    // 【身段沿长轴(X)的额外缩放】
    //   平口段长度约 0.45（extent.x=0.225 的两倍），乘 prefab scale.x=2 后约 0.9，
    //   比一格(1.0)略短 → 相邻段之间出现空隙 ✗
    //   乘上这个系数把段"拉长"到正好贴住；1.0 = 不额外缩放。
    [Range(0.8f, 2f)][SerializeField] float bodyLengthScale = 1.15f;

    // 【身段沿"身体链"的靠拢量】0~1
    //   转弯时把每节往前一节方向挪一点，让长条段彼此叠住、不露缝。
    //   0 = 严格按格心（旧行为，转弯会散架）；1 = 最多挪半格。
    [Range(0f, 1f)][SerializeField] float modelChainPull = 0.45f;

    [Header("移动参数")]
    [SerializeField] float moveInterval = 0.5f;     // 逻辑节拍：每隔多少秒走一格（0.5 = 每秒2格）
    [SerializeField] float nodeScale = 0.8f;        // 每个方块的世界尺寸；0.8 < 1，相邻方块间留一点缝，看得清节
    // 【已停用，但字段保留】原先这是“指数逼近”的跟随速度；表现层改成整拍匀速滑行后（见 UpdateViews），
    // 它不再参与任何计算。没有直接删掉的原因：这个字段已经序列化进场景文件，删了会让 Inspector 里
    // 那一项消失、也会丢掉你曾经调过的值。等你确认不需要时，可以把字段连同下面两行 pragma 一起删。
#pragma warning disable 414   // CS0414（字段赋值但从未读取）：这里是有意保留的，所以显式关掉这条警告
    [SerializeField] float viewLerpSpeed = 16f;
#pragma warning restore 414
    [SerializeField] float normalNodeHp = 3f;       // 普通蛇身节点血量；破坏者咬(1/秒)3秒断、普通兵啃(0.5/1.5秒)约9秒
    [SerializeField] bool waitForFirstInput = true; // true=开局蛇静止，等玩家按第一个键才启动，避免开局自动撞墙

    [Header("输入缓冲 Input Buffering")]
    [SerializeField] int maxBuffer = 3;          // 缓冲队列最多存几个方向，防止堆积过时指令
    [SerializeField] float inputLifetime = 0.6f; // 一个按键指令的有效时长（秒）；超过还没执行就丢弃

    [Header("生长（DEV-001）")]
    // 生长 1 节消耗的能量。对应经济设计“1 能量 / 1 节”，因此不写死在代码里，
    // 以后调平衡（比如涨到 2 能量 / 节）只改 Inspector，不用重新编译。
    [SerializeField] int growCost = 1;

    [Header("炮塔（DEV-003）")]
    // 把一个蛇身节点升级成炮塔的能量消耗。
    // 经济设计：3 能量 / 座 ≈ 少长 3 节城墙，逼玩家在“变长”和“火力”之间取舍。
    [SerializeField] int turretCost = 3;
    // 点选半径（世界单位）：鼠标射线与地面相交的点，离某个方块中心多近才算“点中了它”。
    // 方块是 0.9 大小（nodeScale），半径 0.7 刚好覆盖整个可见方块，又不会误点到隔壁格。
    [SerializeField] float turretClickRadius = 0.7f;
    // 悬停高亮颜色：按 E 进入“待命”后，鼠标指着的那一节如果真能建造就会亮成这个颜色。
    // 为什么需要它：现在“点空地”也会退出待命，所以点之前必须能看清自己指着哪一节。
    [SerializeField] Color turretHoverColor = new Color(1f, 1f, 0.45f);

    [Header("碰撞眩晕（统一机制）")]
    // 撞到任何东西都一样处理：先拒绝进入（本拍一定不动），再按下面两个时长进入眩晕 ——
    // 眩晕期间逻辑节拍完全不推进、蛇头变成警示色、HUD 显示晕在了什么上。
    // —— 撞地形类：地图边界 / 自己的身体 / 核心。
    //    0.2 秒：短促但看得见（60fps 下约 12 帧），给玩家“这里进不去”的即时反馈。
    //    ⚠ 总停顿不止 0.2 秒：眩晕结束后还要再等满一个逻辑节拍（moveInterval）才走，
    //      所以撞墙的总停顿 ≈ 0.2 + 0.35 ≈ 0.55 秒。想更轻填 0.1，想更明显填 0.35（总停顿约 0.7 秒）。
    [SerializeField] float terrainStunDuration = 0.2f;
    // —— 撞敌人：活物接触给更重的惩罚，逼玩家绕路或用炮塔清场（同样要加上 moveInterval 的等待）。
    [SerializeField] float enemyStunDuration = 0.6f;
    // 眩晕期间蛇头的颜色（淡红）：最直观的“为什么这一拍按方向键不动”反馈
    [SerializeField] Color stunColor = new Color(1f, 0.45f, 0.45f);

    [Header("出生位置")]
    // 蛇头出生格。(-1,-1) = 自动：核心正下方 spawnGap 格，身体继续向下排开（保持“头朝上、面向核心”）。
    // 想固定开局阵型时，在 Inspector 里填具体格子即可覆盖自动值。
    [SerializeField] Vector2Int spawnHeadGrid = new Vector2Int(-1, -1);
    // 自动出生时蛇头与核心之间的格距：2 = 中间空 1 格（不会一出生就贴脸核心）。
    [SerializeField] int spawnGap = 2;

    [Header("霓虹颜色")]
    [SerializeField] Color headColor = new Color(0.4f, 1.0f, 0.4f);  // 蛇头=亮绿
    [SerializeField] Color bodyColor = new Color(0.3f, 0.9f, 1.0f);  // 普通身体=青
    [SerializeField] Color tailColor = new Color(0.3f, 0.9f, 1.0f);  // 蛇尾（默认同身体，以后挂蛇尾建模/改色）
    [SerializeField] Color towerColor = Color.yellow;                // 炮塔节点=金（炮塔系统扩展时用）

    [Header("受击反馈")]
    // 蛇身节点血量越低越偏向这个颜色（受损色）。
    // 为什么需要：敌人啃断一节要 9 秒，如果画面上毫无提示，玩家看不出“墙正在被啃”，
    // 也就无法决定是去救还是弃守 —— 逻辑状态必须让玩家看得见。
    [SerializeField] Color damagedNodeColor = new Color(0.55f, 0.18f, 0.12f);
    // 被咬到的那一瞬间整节闪一下的颜色（受击闪白），让“正在被啃”这件事即时可见
    [SerializeField] Color hitFlashColor = Color.white;
    // 闪白持续时长（秒）。0.1~0.15 比较合适：太短看不见，太长会一直白着、反而看不出血量多少
    [SerializeField] float hitFlashDuration = 0.12f;

    /// <summary>一条被缓冲的转向指令：方向 + 按下的时间戳</summary>
    struct BufferedInput
    {
        public Vector2Int dir;   // 想要转向的方向（上下左右，单位向量）
        public float time;       // 按下时的 Time.time，用于判断是否过期
    }

    readonly List<SnakeNode> nodes = new List<SnakeNode>(); // 蛇的逻辑节点列表，索引 0 是蛇头，往后依次是身体
    readonly List<BufferedInput> buffer = new List<BufferedInput>(); // 待执行的转向指令队列（先进先出）
    Vector2Int moveDir = Vector2Int.up;  // 当前“实际”移动方向；注意与缓冲队列里的“意图方向”区分
    float timer;                         // 节拍累计器：累计经过的时间，达到 moveInterval 就走一格
    // 表现层插值计时：每次成功移动后归零，最多累计到 moveInterval（见 UpdateViews）。
    // 为什么要和 timer 分开：逻辑 timer 在“驻守”时会被清零（为了松手后等满一拍），
    // 而视觉滑行必须始终走完一整拍，否则按住 Shift 时方块会停在半格上。
    float viewTimer;
    float stunTimer;                     // 碰撞眩晕剩余时间：>0 = 正在眩晕，此时逻辑节拍完全不推进（撞地形或撞敌人都可能触发）
    int growthPending;                   // 待增长的节数：点按 Space 扣费成功后 +1（DEV-001），之后移动时真正长出
    bool gameStarted;                    // 玩家是否已经按过第一个键（配合 waitForFirstInput）
    bool blockHandled;                   // 当前这次“前方被挡”是否已处理过，避免每帧重复触发
    bool stationary;                     // 本帧是否按住驻守键（Shift）；由 ReadStationaryInput 每帧刷新（DEV-002）
    bool turretEditMode;                 // 炮塔编辑“待命”状态（E 键）；待命期间点一次左键即消费掉（成败都会退出）
    int hoverNodeIndex = -1;             // 鼠标当前指着、且“真能建造”的节点索引（-1 = 没有）；用于悬停高亮

    // 着色器属性 ID。材质里“基础颜色”属性名是 "_BaseColor"；
    // 用 PropertyToID 预先换成整数 ID，比每次传字符串更快（热路径优化小习惯）。
    static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    MaterialPropertyBlock mpb;   // 用来在“不复制材质”的前提下改单个方块颜色，见 RefreshAppearance

    #region 初始化（引擎在游戏开始时自动调用一次）

    void Start()
    {
        mpb = new MaterialPropertyBlock();

        // 如果没在 Inspector 指定父物体，就新建一个空物体当容器，让 Hierarchy 保持整洁
        if (bodyRoot == null)
        {
            var go = new GameObject("SnakeBodyRoot");
            go.transform.SetParent(transform, false); // false=保持局部坐标，不保留世界位移
            bodyRoot = go.transform;
        }

        // 能量账本没在 Inspector 接线时自动找一次：
        // 场景是本次改动之前建的，新加的序列化字段在 YAML 里不存在 → 载入时会是 null，
        // 所以这里必须兜底，否则一按 Space 就空引用。找到之后仍可在 Inspector 手动指定覆盖。
        if (energy == null) energy = FindObjectOfType<EnergyManager>();
        if (energy == null)
        {
            Debug.LogWarning("SnakeController：场景里没找到 EnergyManager，Space 生长不可用（请给 energy 字段接线）。");
        }

        InitSnake();
    }

    /// <summary>
    /// 创建初始蛇：长度 3，位于核心正下方、蛇头朝上（moveDir 默认 up），与核心留一格空隙。
    /// 出生位置由核心格推算，不写死坐标——15×15 核心在 (7,7) 时是蛇头 (7,5)、身体 (7,4)(7,3)；
    /// 换成 29×29 核心在 (14,14) 时自动变成蛇头 (14,12)、身体 (14,11)(14,10)，
    /// 改地图尺寸不需要再动这段代码（这就是 DEV-004 能纯靠 Inspector 配置完成的前提）。
    /// </summary>
    void InitSnake()
    {
        Vector2Int coreGrid = core != null ? core.CoreGrid : new Vector2Int(-1, -1);

        // 兜底：核心格还没被解析（或场景里压根没有 CoreManager）时，用与 CoreManager 完全相同的
        // “自动取地图中心”规则算一遍，保证出生点永远在地图内、且贴着地图中心。
        if (coreGrid.x < 0) coreGrid = new Vector2Int((grid.Width - 1) / 2, (grid.Height - 1) / 2);

        Vector2Int head = spawnHeadGrid.x >= 0
            ? spawnHeadGrid                                                  // Inspector 指定了固定出生点
            : new Vector2Int(coreGrid.x, coreGrid.y - spawnGap);             // 自动：核心下方 spawnGap 格

        for (int i = 0; i < 3; i++)
        {
            // 头在 head，身体依次向下排：即头在上方、身体向下排列，头朝向核心
            CreateNode(new Vector2Int(head.x, head.y - i));
        }
        SyncNodeModels();   // 初始 3 节：第 0 个换成头模型、最后一个换成尾模型
        RefreshAppearance();
    }

    /// <summary>
    /// 创建一个蛇节点：既生成 3D 视觉物体(表现)，也保存逻辑数据。
    /// 返回的节点追加到 nodes 末尾（旧行为完全保留）。
    /// </summary>
    SnakeNode CreateNode(Vector2Int pos)
    {
        GameObject view = CreateView(pos, SnakeNodeRole.Body);
        var node = new SnakeNode(pos, view, SnakeNodeType.Normal, normalNodeHp);
        nodes.Add(node);
        return node;
    }

    /// <summary>
    /// 生成一个视觉物体。
    ///
    /// 【模型版 vs 旧 Cube 版的三点差异】（接入平口机械蛇时踩过的坑）
    ///   ① 按角色选 prefab：头 / 身 / 尾各一个，不再是单一 Cube
    ///   ② 【不覆盖 localScale】美术已经在 prefab 里把尺寸调好了，
    ///      再乘 nodeScale=0.8 会把尺寸全打乱 ✗
    ///   ③ 模型版不染色，见 RefreshAppearance 里的 useModelNodes 分支
    ///
    /// 【为什么留回退】把 useModelNodes 关掉，立刻回到原来的纯色方块，
    ///   模型出问题时不用改代码就能对比排查 ✓
    /// </summary>
    GameObject CreateView(Vector2Int pos, SnakeNodeRole role)
    {
        GameObject prefab = nodePrefab;   // 兜底：旧 Cube
        bool model = useModelNodes;

        if (model)
        {
            prefab = role == SnakeNodeRole.Head ? headPrefab
                   : role == SnakeNodeRole.Tail ? tailPrefab
                   : bodyPrefab;
            if (prefab == null) prefab = bodyPrefab;   // 缺哪个用身段兜底
            if (prefab == null) { prefab = nodePrefab; model = false; }
        }

        GameObject view = Instantiate(prefab, bodyRoot);

        if (!model)
        {
            // 旧行为：方块统一缩放
            view.transform.localScale = Vector3.one * nodeScale;
        }
        else if (role == SnakeNodeRole.Body)
        {
            // 【把身段沿长轴(X)拉长，消除段间空隙】
            //   只改 X：Y/Z 控制粗细，动了会变胖；X 才是"长度"方向 ✓
            //   用 Vector3.Scale 保持 prefab 自带的 Y/Z 尺寸 ✓
            Vector3 s = view.transform.localScale;
            s.x *= bodyLengthScale;
            view.transform.localScale = s;
        }
        // 头/尾：保留 prefab 自带的 localScale，绝不覆盖

        view.transform.position = GridWorld(pos);
        return view;
    }

    /// <summary>
    /// 节点集合变化后（初始化 / 生长 / 断裂），把每个节点的视觉物体
    /// 校正成它"当前角色"对应的 prefab。
    ///
    /// 【为什么必须做】生长是"插在尾之前"，被咬断是"删掉后半段"，
    ///   都会让原本是身/尾的节点变成新的头或尾。只在创建时选一次角色会错 ✗
    ///
    /// 【实现】角色没变的节点不动；变了才销毁旧 view、按新角色重建，
    ///   并把新 view 接回 node.view（逻辑数据 hp / 计时器全部保留）。
    /// </summary>
    void SyncNodeModels()
    {
        if (!useModelNodes) return;

        int last = nodes.Count - 1;
        for (int i = 0; i < nodes.Count; i++)
        {
            SnakeNode node = nodes[i];
            SnakeNodeRole want = (i == 0) ? SnakeNodeRole.Head
                              : (i == last) ? SnakeNodeRole.Tail
                              : SnakeNodeRole.Body;

            if (node.role == want && node.view != null) continue;   // 已是正确角色：跳过

            // 换模型：位置和朝向先不设，UpdateViews 下一帧会按 fromGridPos 插值摆好
            if (node.view != null) Destroy(node.view);
            node.view = CreateView(node.gridPos, want);
            node.role = want;
        }
    }

    #endregion

    #region 每帧更新（引擎每帧自动调用，约每秒 60 次）

    void Update()
    {
        // 1) 先读这一帧的输入：转向（进缓冲队列）、生长预约（Space）、驻守状态（Shift）、炮塔编辑（E/左键）
        ReadInput();
        ReadGrowInput();
        ReadStationaryInput();
        ReadTurretInput();

        // 1.5) 眩晕倒计时（统一的碰撞惩罚）：在节拍之前结算
        if (stunTimer > 0f)
        {
            stunTimer -= Time.deltaTime;
            if (stunTimer <= 0f)
            {
                stunTimer = 0f;
                RefreshAppearance();   // 眩晕结束：蛇头颜色恢复正常
                Debug.Log("眩晕结束，蛇恢复行动");
            }
        }

        // 2) 逻辑节拍：游戏启动后，累计时间，每隔 moveInterval 走一格
        if (gameStarted || !waitForFirstInput)
        {
            // 驻守（Shift）与眩晕（撞到敌人）都会让这一拍完全不推进：
            // 两者都不调用 TryStep，所以缓冲的转向意图会被保留、也不会执行 PurgeExpired
            if (stationary || IsStunned)
            {
                // 驻守（DEV-002）：原地不动，并让节拍归零。
                // 为什么是“归零”而不是“暂停累计”：松开 Shift 后必须再等满一个完整节拍才走，
                // 否则松手瞬间会补走一格，玩起来像蛇不受控地窜出去。
                // 另外这里不调用 TryStep，也就不会执行 PurgeExpired —— 缓冲队列里的转向意图
                // 会被保留下来，玩家可以“按住驻守 → 想好方向 → 松手即按该方向走”。
                timer = 0f;
            }
            else
            {
                timer += Time.deltaTime; // Time.deltaTime = 上一帧到这一帧的秒数，用它累计才能帧率无关
                if (timer >= moveInterval)
                {
                    // 用 -= 而不是 =0：万一某帧卡顿导致累计超过一个节拍，
                    // 保留多余时间，避免丢节拍造成移动变慢（节奏更精确）
                    timer -= moveInterval;
                    TryStep();
                }
            }
        }

        // 3) 表现层：先推进“这一拍滑到哪了”的计时，再把方块放到该有的位置
        // viewTimer 与逻辑节拍 timer 是两个独立计时器（原因见字段声明处注释）：
        // 它始终累计到 moveInterval，保证一次滑行总能走完整拍，不会停在半格上。
        if (moveInterval > 0.0001f) viewTimer = Mathf.Min(viewTimer + Time.deltaTime, moveInterval);
        UpdateViews();

        // 4) 受击反馈：推进“被咬闪白”的计时（没有节点在闪时只做一次判断就返回，不产生额外开销）
        UpdateHitFlashes();
    }

    #endregion

    #region 输入与输入缓冲

    /// <summary>读取这一帧按下的方向键，并把方向交给缓冲队列。</summary>
    void ReadInput()
    {
        Vector2Int dir;
        bool pressed = false; // 预留：后续用于"是否本帧发生了有效输入"的分支判断，暂时保留

        // 同时支持 WASD 和方向键；GetKeyDown 表示“按下的那一帧”为 true，不会长按重复触发
        if (Input.GetKeyDown(KeyCode.W) || Input.GetKeyDown(KeyCode.UpArrow)) { dir = Vector2Int.up; pressed = true; }
        else if (Input.GetKeyDown(KeyCode.S) || Input.GetKeyDown(KeyCode.DownArrow)) { dir = Vector2Int.down; pressed = true; }
        else if (Input.GetKeyDown(KeyCode.A) || Input.GetKeyDown(KeyCode.LeftArrow)) { dir = Vector2Int.left; pressed = true; }
        else if (Input.GetKeyDown(KeyCode.D) || Input.GetKeyDown(KeyCode.RightArrow)) { dir = Vector2Int.right; pressed = true; }
        else return; // 这一帧没按方向键：直接返回

        if (!gameStarted) gameStarted = true; // 第一次按键：游戏正式启动
        BufferDirection(dir);
    }

    /// <summary>
    /// 读取生长输入（DEV-001）：点按 Space 尝试花能量预约生长 1 节。
    /// 用 GetKeyDown（“按下”的那一帧）而不是 GetKey：按住 Space 不放不应该连续扣能量，
    /// 一次按下 = 一次购买意图，符合“点按”的策划描述。
    /// 注意：按 Space 不会启动游戏节拍（gameStarted 仍只由方向键触发），
    /// 这样玩家可以在开局先攒能量、先预约生长，而不会一按 Space 蛇就自己往前窜。
    /// </summary>
    void ReadGrowInput()
    {
        if (Input.GetKeyDown(KeyCode.Space)) RequestGrow();
    }

    /// <summary>
    /// 刷新驻守状态（DEV-002）：按住左 Shift 或右 Shift 都算驻守。
    /// 用 GetKey（持续按住为 true）而不是 GetKeyDown：驻守是一个持续“状态”，不是一次性动作。
    /// 每帧只在这里读一次输入并缓存成 stationary，炮塔等其他系统读 IsStationary 属性即可，
    /// 不需要各自去轮询键盘（分散读输入会让以后换手柄/触屏时要改很多地方）。
    /// 左右 Shift 都认：左手在 WASD 上时，右手按右 Shift 更顺手。
    /// </summary>
    void ReadStationaryInput()
    {
        stationary = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
    }

    /// <summary>
    /// 读取炮塔编辑输入（DEV-003）——**【一次 E 只换一次点击】**：
    ///   E 键     —— 进入 / 取消“待命”状态（再按一次 E 可主动取消）；
    ///   鼠标左键 —— 待命期间点一下：点中可升级的蛇身中段就建造，**无论成败都立即退出待命**。
    ///
    /// 为什么改成“一次一换”：原来按一次 E 就一直挂在编辑模式里，玩家随手一次左键就会花掉能量，
    /// 而建造是有成本的（默认 3 能量）。一次一换意味着**每次花钱都要一次明确的操作意图**。
    /// 待命期间还会做“悬停高亮”（见 UpdateHover），让玩家点之前就看清会建在哪一节。
    ///
    /// 取点方式：从摄像机往鼠标位置发一条射线，与 y=0 的地面平面求交得到世界坐标，
    /// 再找“离这个点最近的那个方块”（见 FindNearestNodeIndex）。
    ///
    /// 【为什么不能“先算格子、再按 gridPos 找节点”—— 这里踩过坑】
    ///   方块是在两格之间平滑滑行的（见 UpdateViews）：任何时刻它的“逻辑格”其实已经走到下一格了，
    ///   而玩家看到的还在半路上。若先 WorldToGrid 求出格子、再按 gridPos 匹配，
    ///   命中的会是“视觉上还落在这一格”的那个节点 —— 也就是你点的那一节的**后一节**，
    ///   现象就是“点这个方块，变成炮塔的却是后面那个”。所以输入拾取必须用“看到的位置”。
    ///
    /// 用数学平面求交而不是物理射线检测：不依赖地面必须有 Collider（Plane 上的 MeshCollider
    /// 一旦被删/被改就失效），也少一次物理查询。地面就是 y=0（GridManager.GridToWorld 的 y 恒为 0）。
    /// 注意：以后接 UI（DEV-007）时要在这里加 EventSystem.current.IsPointerOverGameObject()
    /// 判断，否则点 UI 按钮会顺带在场景里造炮塔。
    /// </summary>
    void ReadTurretInput()
    {
        // 【V5：E 键已移除】
        //   现在只能用屏幕底部的炮塔卡片进入待命（见 TurretCardBar）。
        //   为什么去掉键盘入口：两套入口会让"当前到底在不在待命"变得难以理解，
        //   而且卡片已经可视化显示价格和可用状态，比记快捷键更友好。

        if (!turretEditMode)
        {
            ClearHover();   // 没在待命：确保高亮被清掉（比如刚被一次点击消费掉）
            return;
        }

        UpdateHover();      // 每帧更新“鼠标指着哪一节”（只在真的换了目标时才重画颜色）

        if (!Input.GetMouseButtonDown(0)) return;

        // 点 UI 上时不要顺带在场景里建造。
        // IsPointerOverGameObject 判断"鼠标是不是在某个 UI 元素上"——
        // 没有这个判断的话，点底部卡片的同时也会触发"点场景建造"✗
        if (UnityEngine.EventSystems.EventSystem.current != null &&
            UnityEngine.EventSystems.EventSystem.current.IsPointerOverGameObject())
        {
            return;
        }

        // 一次待命只换一次点击：点完立刻退出待命，无论有没有真的建成
        bool built = TryBuildTurretAtMouse();
        SetTurretEditMode(false, built);
    }

    /// <summary>
    /// 待命期间每帧更新悬停目标：只有“现在真能建造”的节点才高亮
    /// （是蛇身中段、不是已有炮塔、且能量够）——玩家不用先点一次试错，就能看出该点哪里、能量够不够。
    /// 只在指针真的换了目标时才重画颜色，避免每帧写 MaterialPropertyBlock。
    /// </summary>
    void UpdateHover()
    {
        int index = -1;

        if (TryGetMouseGroundPoint(out Vector3 world))
        {
            int candidate = FindNearestNodeIndex(world);
            if (CanUpgradeToTurret(candidate)) index = candidate;
        }

        if (index == hoverNodeIndex) return; // 目标没变：不必重画

        hoverNodeIndex = index;
        RefreshAppearance();
    }

    /// <summary>清掉悬停高亮（退出待命时调用）。</summary>
    void ClearHover()
    {
        if (hoverNodeIndex < 0) return;

        hoverNodeIndex = -1;
        RefreshAppearance();
    }

    /// <summary>鼠标射线与 y=0 地面求交；成功时通过 out 返回交点世界坐标。</summary>
    bool TryGetMouseGroundPoint(out Vector3 world)
    {
        world = default;

        Camera cam = Camera.main;
        if (cam == null) return false;

        var ground = new Plane(Vector3.up, Vector3.zero); // 地面：y=0 的水平面
        Ray ray = cam.ScreenPointToRay(Input.mousePosition);
        if (!ground.Raycast(ray, out float enter)) return false; // 射线与地面平行或朝上：没点到地面

        world = ray.GetPoint(enter);
        return true;
    }

    /// <summary>把“这一次左键”翻译成一次建造尝试；返回是否真的建成了。</summary>
    bool TryBuildTurretAtMouse()
    {
        if (!TryGetMouseGroundPoint(out Vector3 world)) return false;

        int index = FindNearestNodeIndex(world);
        if (index < 0) return false; // 没点中任何方块（或离得太远）：不扣能量

        return TryUpgradeNodeToTurret(index);
    }

    /// <summary>
    /// 把一个方向加入缓冲队列。
    /// 关键：合法性要相对“队列里最后一个方向”判断，而不是当前 moveDir，
    /// 这样快速连转（如 上->左->下）时每一步都按“当时的朝向”校验，才不会误判。
    /// </summary>
    void BufferDirection(Vector2Int dir)
    {
        Vector2Int refDir = buffer.Count > 0 ? buffer[buffer.Count - 1].dir : moveDir;

        if (dir == refDir) return;  // 和最后方向相同：无意义，忽略
        if (dir == -refDir) return; // 直接 180° 反向会撞到自己，拒绝（贪吃蛇基本规则）

        if (buffer.Count >= maxBuffer) buffer.RemoveAt(0); // 队列满：丢掉最老的，保留玩家最新意图
        buffer.Add(new BufferedInput { dir = dir, time = Time.time });
    }

    #endregion

    #region 逻辑移动（每个节拍执行一次）

    /// <summary>
    /// 一个逻辑节拍要做的事：清理过期指令，取出队首方向，尝试移动。
    /// 这是“消费”缓冲队列的地方。
    /// </summary>
    void TryStep()
    {
        PurgeExpired();

        Vector2Int dir = moveDir;          // 默认保持当前方向
        if (buffer.Count > 0)              // 队列里有意图方向：取最老的一个执行
        {
            dir = buffer[0].dir;
            buffer.RemoveAt(0);
        }

        Vector2Int target = nodes[0].gridPos + dir; // 蛇头下一步的格子

        // 统一的碰撞判定：走不了就交给 OnMoveBlocked —— 它负责“本拍不动 + 按原因决定眩晕多久 + 统一提示”。
        // 撞地形（边界/自己/核心）与撞敌人走的是同一条路径，不再各写一套。
        if (!CanMoveTo(target, out string blockReason, out float blockStun))
        {
            OnMoveBlocked(blockReason, blockStun);
            return;
        }

        DoMove(dir, target);
        blockHandled = false; // 成功移动，重置阻挡标记
    }

    /// <summary>
    /// 统一处理“蛇头没能进入目标格”。不管撞的是地形还是敌人，都走这一个入口：
    ///   1) 本拍一定不移动（调用方在调用后立即 return，不会执行 DoMove）；
    ///   2) 触发眩晕：眩晕时长 &gt; 0 时进入眩晕（节拍完全不推进 + 蛇头变警示色 + HUD 显示原因）；
    ///      时长 = 0 时只挡住这一拍（旧行为）；
    ///   3) 同一处阻挡只处理一次：用已有的 blockHandled 闸门去重，避免顶着墙不放时反复眩晕/刷日志。
    /// 统一的意义：撞墙 / 撞自己 / 撞核心 / 撞敌人 四种情况共用同一套状态与反馈，
    /// 不会再出现“某种碰撞忘了加提示”“某种碰撞没有反馈”这类不一致。
    /// reason：给玩家看的原因文案（"地图边界" / "核心" / "自己的身体" / "敌人"）。
    /// duration：这次阻挡要眩晕多久（秒），由 CanMoveTo 按原因取出对应配置。
    /// </summary>
    void OnMoveBlocked(string reason, float duration)
    {
        LastBlockReason = reason; // 先记下原因：HUD 用它显示“晕在了什么东西上”，音效/震屏以后也能按原因区分

        // 同一处阻挡只处理一次：玩家按住方向键顶着墙或敌人不放时，
        // 不要每隔一个节拍就重新眩晕 + 刷一条日志（那种“反复被罚”的手感很糟，日志也会刷屏）。
        // blockHandled 会在“朝别的方向成功移动一步”后于 TryStep 里重置，所以下一次碰撞仍会正常触发。
        if (blockHandled) return;
        blockHandled = true;

        if (duration <= 0f)
        {
            Debug.Log($"前方被阻挡（{reason}），等待转向"); // 兼容“把眩晕时长配成 0”的调参情况
            return;
        }

        stunTimer = duration;
        RefreshAppearance(); // 立刻换成眩晕色：让玩家明白不是“按键没反应”，而是撞到了东西
        AudioManager.Instance?.PlayStun(); // 撞到东西的闷响：声音比颜色更快让人反应过来
        Debug.Log($"撞上{reason}：眩晕 {duration:0.0} 秒");
    }

    /// <summary>删除缓冲队列里所有超过 inputLifetime 还没执行的旧指令。</summary>
    void PurgeExpired()
    {
        while (buffer.Count > 0 && Time.time - buffer[0].time > inputLifetime)
        {
            buffer.RemoveAt(0);
        }
    }

    /// <summary>
    /// 判断蛇头能否进入格子 p；不能进入时用 out 参数给出“原因”和“该原因对应的眩晕时长”。
    /// 把“能不能走”和“为什么不能走”合并成一次查询：
    ///   TryStep 里就不必为每种阻挡各写一遍 if，以后要加新阻挡类型（比如陷阱格）也只改这一处。
    /// 敌人也算阻挡（见 EnemyAI.IsAnyEnemyAt）——蛇身是城墙，不能从敌人身上穿过去。
    /// </summary>
    bool CanMoveTo(Vector2Int p, out string reason, out float stunDuration)
    {
        reason = null;
        stunDuration = 0f;

        if (!grid.IsInside(p))
        {
            reason = "地图边界";
            stunDuration = terrainStunDuration;
            return false;
        }

        // 核心基地（3×3 = 9 格）都不能踩：蛇撞上去要受伤/眩晕
        if (core != null && core.IsCoreCell(p))
        {
            reason = "核心";
            stunDuration = terrainStunDuration;
            return false;
        }

        for (int i = 0; i < nodes.Count; i++)
        {
            if (nodes[i].gridPos == p)
            {
                reason = "自己的身体";
                stunDuration = terrainStunDuration;
                return false;
            }
        }

        if (EnemyAI.IsAnyEnemyAt(p))
        {
            reason = "敌人";
            stunDuration = enemyStunDuration;
            return false;
        }

        return true; // 可以进入
    }

    /// <summary>
    /// 真正执行移动（每个逻辑节拍一次）。
    /// 普通移动：所有节点坐标“接力”——每个节点移动到前一个节点的位置，
    ///          蛇头进入新格，蛇尾也前移，长度不变。
    /// 增长移动：头和身体照常前进，但“尾节点本拍原地不动”，并在尾节点之前
    ///          插入一个新的普通节（新节长在“倒数第二”），长度 +1。
    ///          这样蛇头始终是同一个方块（不会再变色），蛇尾身份稳定，
    ///          以后蛇尾挂固定建模时，它永远是最后一节。
    /// </summary>
    void DoMove(Vector2Int dir, Vector2Int newHead)
    {
        moveDir = dir;
        int lastIndex = nodes.Count - 1;

        // 动手改坐标之前，先记下每个节点“这一拍从哪来”——表现层要用它当滑行起点（见 UpdateViews）。
        // 必须放在所有 gridPos 改写之前，否则起点会被覆盖成终点，方块就直接瞬移了。
        for (int i = 0; i < nodes.Count; i++) nodes[i].fromGridPos = nodes[i].gridPos;

        if (growthPending > 0)
        {
            // —— 增长：尾节点本拍原地不动，新节插在尾之前
            growthPending--;

            // 新节将占据“尾前一格”，即接力前倒数第二个节点的位置，先记住
            Vector2Int newBodyPos = nodes[lastIndex - 1].gridPos;

            // 除尾外，从倒数第二到 index1 做坐标接力（尾 lastIndex 不动）
            for (int i = lastIndex - 1; i >= 1; i--)
            {
                nodes[i].gridPos = nodes[i - 1].gridPos;
            }
            nodes[0].gridPos = newHead; // 蛇头进入新格

            // 创建新普通节，插到尾节点之前（index = lastIndex）
            // 用 CreateView 统一走模型/方块两套逻辑（旧代码直接 Instantiate(nodePrefab) 会绕过模型）
            GameObject view = CreateView(newBodyPos, SnakeNodeRole.Body);
            nodes.Insert(lastIndex, new SnakeNode(newBodyPos, view, SnakeNodeType.Normal, normalNodeHp));
        }
        else
        {
            // —— 普通移动：从尾到头坐标依次“接力”，尾也前移，长度不变
            for (int i = lastIndex; i >= 1; i--)
            {
                nodes[i].gridPos = nodes[i - 1].gridPos;
            }
            nodes[0].gridPos = newHead; // 蛇头进入新格
        }

        // 新的一拍开始：表现层插值计时归零，方块从各自的 fromGridPos 匀速滑向新的 gridPos
        viewTimer = 0f;
        SyncNodeModels();   // 生长会插入新节点 → 头/尾角色可能变化，校正模型
        RefreshAppearance();
    }

    #endregion

    #region 表现层（3D 平滑，纯视觉，不影响玩法）

    /// <summary>
    /// 每帧把每个方块放到“这一拍应该所在的位置”。
    /// 【关键：整拍匀速直线滑行，而不是指数逼近（这里被改过一次，值得记住）】
    ///   逻辑上蛇是每 moveInterval 秒“瞬间跳一格”。最早的写法是让方块用指数平滑
    ///   （每帧 position = Lerp(position, target, 1 - e^(-k·dt))）去追目标格，看着很“平滑”，
    ///   但它的速度是前快后慢：每拍开头飞掉九成距离、末尾几乎不动，
    ///   于是玩家看到的是“窜一下、停一下”——也就是一抽一抽（跟随相机会把这种顿挫放大）。
    ///   正确做法：用“这一拍已经过去多久 ÷ 整拍时长”当插值系数 p，
    ///   让方块从 fromGridPos 匀速滑到 gridPos，正好在下一拍开始时抵达。
    ///   这样每拍末速度不为零，接上下一拍就是连续匀速运动，看不出是一格一格在走。
    /// </summary>
    void UpdateViews()
    {
        // p = 这一拍走了多少：0 = 刚起步（在上一格），1 = 正好该到下一格
        float p = moveInterval > 0.0001f ? Mathf.Clamp01(viewTimer / moveInterval) : 1f;

        // 【第一遍：算出每节"原始"插值位置】
        //   先全部算完再统一平滑 —— 不能边算边改，否则后面的节读到的是已改过的值，
        //   平滑会顺着链累积放大，蛇会越缩越短 ✗
        EnsureRawPosBuffer(nodes.Count);
        for (int i = 0; i < nodes.Count; i++)
        {
            Vector3 from = GridWorld(nodes[i].fromGridPos);
            Vector3 to = GridWorld(nodes[i].gridPos);
            Vector3 pos = Vector3.Lerp(from, to, p);

            // 沿"身体链"往前一节靠拢一点，压住转弯外侧的缝
            if (useModelNodes && i > 0 && modelChainPull > 0f)
            {
                Vector3 prevFrom = GridWorld(nodes[i - 1].fromGridPos);
                Vector3 prevTo = GridWorld(nodes[i - 1].gridPos);
                Vector3 prevPos = Vector3.Lerp(prevFrom, prevTo, p);

                Vector3 chain = prevPos - pos;
                chain.y = 0f;
                if (chain.sqrMagnitude > 0.0001f)
                {
                    float maxPull = grid.CellSize * 0.5f * modelChainPull;
                    pos += Vector3.ClampMagnitude(chain, maxPull);
                }
            }

            rawPos[i] = pos;
        }

        // 【第二遍：把折线的尖角"拉圆"，然后写入 transform】
        //   转弯时相邻三节构成直角，中间那节的位置往"前后两节的中点"靠一点点，
        //   直角就变成小圆弧 —— 这是让分节蛇看起来连贯的关键一步 ✓
        //   modelPathSmooth = 0 时完全按原格心（旧行为，会看到折角）
        for (int i = 0; i < nodes.Count; i++)
        {
            Vector3 pos = rawPos[i];
            if (useModelNodes && modelPathSmooth > 0f && i > 0 && i < nodes.Count - 1)
            {
                Vector3 mid = (rawPos[i - 1] + rawPos[i + 1]) * 0.5f;
                pos = Vector3.Lerp(pos, mid, modelPathSmooth);
            }
            nodes[i].view.transform.position = pos;
        }

        // 【模型版：让长条形模型跟着路径转弯】
        if (useModelNodes) UpdateModelRotations();
    }

    // 复用的位置缓冲：每帧重写，不产生 GC（List<T> 只在节点数变化时扩容）
    readonly List<Vector3> rawPos = new List<Vector3>();
    void EnsureRawPosBuffer(int n)
    {
        while (rawPos.Count < n) rawPos.Add(Vector3.zero);
        // 不主动 RemoveRange：节点变少时多出来的槽位不会被读到，下次变多直接复用 ✓
    }

    /// <summary>按蛇身链给每个模型算朝向（仅模型版调用）。</summary>
    void UpdateModelRotations()
    {
        for (int i = 0; i < nodes.Count; i++)
        {
            SnakeNode node = nodes[i];
            if (node.view == null) continue;

            // 【中心差分算朝向】用"前一节 → 后一节"的方向，而不是"自己 → 前一节" ✗
            //   为什么：直角转弯时，若用相邻两节方向，中间节会硬折 90°；
            //   用前后两节的中点方向，等于给折线做了一次"切线平均"，
            //   直角被摊成两个 45°，视觉上就是圆滑过渡 ✓
            //   这是让分节模型看起来连贯的关键技巧。
            Vector3 dir;
            Vector3 mine = node.view.transform.position;

            if (i == 0)
            {
                // 头：朝前一节（i=1）的方向；只有 1 节时用本拍移动方向兜底
                if (nodes.Count > 1)
                {
                    dir = nodes[0].view.transform.position - nodes[1].view.transform.position;
                }
                else
                {
                    dir = grid.GridToWorld(node.gridPos) - grid.GridToWorld(node.fromGridPos);
                }
            }
            else if (i == nodes.Count - 1)
            {
                // 尾：朝前一节（更靠头）
                dir = nodes[i - 1].view.transform.position - mine;
            }
            else
            {
                // 中段：中心差分（前一节 − 后一节）
                dir = nodes[i - 1].view.transform.position - nodes[i + 1].view.transform.position;
            }

            dir.y = 0f;
            if (dir.sqrMagnitude < 0.0001f) continue;   // 原地不动：保留上一帧朝向

            Quaternion look = Quaternion.LookRotation(dir.normalized, Vector3.up);

            // 模型原始朝向沿 +X，Quaternion.LookRotation 默认让 +Z 指向 dir，
            //   所以先转 -90°(Y) 把 +X 掰到 +Z，再叠加各角色偏移供美术微调 ✓
            float yaw = modelForwardOffset;
            if (node.role == SnakeNodeRole.Head) yaw += headYawOffset;
            else if (node.role == SnakeNodeRole.Tail) yaw += tailYawOffset;

            Quaternion fix = Quaternion.Euler(0f, -90f + yaw, 0f);

            // 【立即跟随，不做 Slerp 平滑】
            //
            //   【为什么去掉 Slerp】（上一版踩的坑）
            //     之前用 Quaternion.Slerp 让朝向"慢慢转过去"，还把速度调慢求柔和，
            //     结果蛇身、蛇尾**滞后于蛇头** —— 头已经转完了，后面还在慢慢追 ✗
            //     玩家要的是"头一转，全身立刻跟上"，不是拖泥带水。
            //
            //   【那平滑从哪来？】来自"空间"，不是"时间"：
            //     · 每节位置是连续插值的（Lerp(from,to,p)），整条蛇同一拍同步推进
            //     · 朝向用中心差分（前一节 − 后一节），算出的方向随位置连续变化
            //     · modelPathSmooth 把折线拉成圆弧
            //   三者都是**当帧即时生效**的几何圆角，所以既圆滑、又零延迟 ✓
            //   再叠 Slerp 只会引入时间滞后，是多余且有害的 ✗
            node.view.transform.rotation = look * fix;
        }
    }

    /// <summary>
    /// 格子 -> 世界位置，并把物体抬高使其"坐"在地面上。
    /// 【模型版为什么单独一个高度】旧 Cube 用 nodeScale*0.5 正好半身位；
    ///   平口模型的 prefab 尺寸是美术调好的（约 1 格），再用 0.8*0.5 会略低。
    ///   给个独立参数，方便在 Inspector 里微调，不用改模型 ✓
    /// </summary>
    float ViewHeight => useModelNodes ? modelViewHeight : nodeScale * 0.5f;
    Vector3 GridWorld(Vector2Int p) => grid.GridToWorld(p) + Vector3.up * ViewHeight;

    /// <summary>
    /// 按“角色 + 状态”刷新每个方块的颜色。
    /// 分两层算色，写得越靠后优先级越高：
    ///   1) 角色层：头=绿 / 尾=尾巴色 / 炮塔=金 / 普通身体=青；
    ///   2) 状态层：眩晕（头变警示色）＞ 刚被咬（整节闪白）＞ 血量受损（越少越偏向受损色）。
    /// 用 MaterialPropertyBlock 改色，而不是 renderer.material = new Material：
    /// 直接访问 .material 会偷偷复制一份材质实例，既浪费内存、破坏 SRP Batcher
    /// 合批，又可能产生 GC；PropertyBlock 可以在共享同一材质的同时，
    /// 只覆盖这一个物体的颜色参数，是改单个物体颜色的推荐做法。
    /// </summary>
    void RefreshAppearance()
    {
        // 【模型版完全不染色】
        //   旧逻辑给每个方块套 MaterialPropertyBlock 覆盖 _BaseColor（头绿/身青/炮塔金）。
        //   平口机械蛇用的是贴图材质（glTF 的 baseColorFactor + 5 张纹理），
        //   一旦被 MPB 覆盖，贴图颜色会被冲成纯色、而且不同 shader 只认不同属性名，
        //   会出现"有的变有的没变"的花色错乱 ✗
        //   所以模型版直接跳过整套染色，让蛇显示模型本色 ✓
        //   受击/眩晕/炮塔等状态提示以后改用发光或图标，不在这套里做。
        if (useModelNodes) return;

        for (int i = 0; i < nodes.Count; i++)
        {
            SnakeNode node = nodes[i];
            Renderer r = node.view.GetComponent<Renderer>();

            // —— 第 1 层：角色基础色 ——
            Color c = bodyColor;
            if (i == 0) c = headColor;                                 // 头
            else if (i == nodes.Count - 1) c = tailColor;              // 尾（以后挂蛇尾建模）
            else if (node.type == SnakeNodeType.Tower) c = towerColor; // 炮塔

            // —— 第 2 层：状态覆盖（优先级从高到低）——
            if (i == hoverNodeIndex)
            {
                // 炮塔编辑待命时鼠标指着的那一节，优先级最高：它是玩家“此刻正在做的事”。
                // 而且现在点空地也会退出待命，所以点之前必须能看清自己指着哪一节。
                c = turretHoverColor;
            }
            else if (IsStunned && i == 0)
            {
                // 眩晕是玩家此刻最需要知道的状态，优先级最高（不能被血量混合冲淡）
                c = stunColor;
            }
            else if (node.hitFlashTimer > 0f)
            {
                // 刚被咬这一口：整节闪白，让“正在被啃”一眼可见
                c = hitFlashColor;
            }
            else if (node.maxHp > 0.01f)
            {
                // 血量受损：hpRatio 从 1 掉到 0 时，颜色从基础色渐变到受损色
                c = Color.Lerp(damagedNodeColor, c, Mathf.Clamp01(node.hp / node.maxHp));
            }

            mpb.Clear();
            mpb.SetColor(BaseColorId, c);
            r.SetPropertyBlock(mpb);
        }
    }

    /// <summary>
    /// 推进“被咬闪白”的计时，并在还有节点在闪时刷新颜色。
    /// 性能习惯（重要）：没有受击时这里只做一遍循环里的 if 判断就返回，不会每帧去写
    /// MaterialPropertyBlock；只有真在闪的那零点几秒里才逐帧刷新颜色。
    /// </summary>
    void UpdateHitFlashes()
    {
        bool anyFlash = false;

        for (int i = 0; i < nodes.Count; i++)
        {
            if (nodes[i].hitFlashTimer <= 0f) continue;

            nodes[i].hitFlashTimer -= Time.deltaTime;
            if (nodes[i].hitFlashTimer < 0f) nodes[i].hitFlashTimer = 0f; // 夹到 0，避免负值残留
            anyFlash = true;
        }

        if (anyFlash) RefreshAppearance();
    }

    #endregion

    #region 对外接口（供其他脚本调用）

    /// <summary>
    /// 驻守状态（DEV-002）：按住 Shift 时为 true，由 Update 每帧刷新。
    /// 炮塔系统读这个属性决定射速倍率（移动 0.35 倍 / 驻守 100%），
    /// 所以它是一个“只读快照”，外部不要也无法修改。
    /// </summary>
    public bool IsStationary => stationary;

    /// <summary>是否处于碰撞眩晕中（撞地形或撞敌人都算；HUD、音效、炮塔都可以读它做反馈）。</summary>
    public bool IsStunned => stunTimer > 0f;

    /// <summary>
    /// 最近一次没能移动的原因（"地图边界" / "核心" / "自己的身体" / "敌人"）。
    /// HUD 用它显示“眩晕（撞到 XXX）”，玩家不用猜是撞了什么；以后做音效/震屏也能按原因区分。
    /// </summary>
    public string LastBlockReason { get; private set; }

    /// <summary>
    /// 是否处于炮塔编辑“待命”状态（DEV-003）——按了 E、还没点左键。
    /// UI 读它显示“点击蛇身中段建造”的提示；点完（无论成败）会自动变回 false。
    /// </summary>
    public bool IsTurretEditMode => turretEditMode;

    /// <summary>
    /// 【V5 已不再被调用，保留不删】切换炮塔编辑待命。
    ///
    /// 历史：V3/V4 时 E 键调它进入待命。V5 改用底部炮塔卡片后，E 键入口已移除，
    /// 现在进入/退出待命分别走 EnterTurretEditFromUI / ExitTurretEditFromUI。
    ///
    /// 保留它的原因：
    ///   · 万一以后想加回键盘快捷键（比如数字键 1/2 选炮塔），可以直接复用；
    ///   · 方便对照"切换语义"与"进入/退出语义"的差别（见下面 Enter 方法的注释）。
    /// </summary>
    public void ToggleTurretEditMode()
    {
        SetTurretEditMode(!turretEditMode, false);
    }

    /// <summary>建造炮塔要花多少能量（UI 显示价格、判断"买得起吗"时读它）。</summary>
    public int TurretCost => Mathf.Max(1, turretCost);

    /// <summary>长一节身体要花多少能量。</summary>
    public int GrowCost => Mathf.Max(1, growCost);

    /// <summary>
    /// 【给 UI 卡片调用】进入炮塔编辑待命。
    ///
    /// 为什么要单独开一个方法，而不是让 UI 直接调 ToggleTurretEditMode：
    ///   Toggle 是"切换"语义 —— 如果 UI 在已经待命时再调一次，会**取消**待命，
    ///   而卡片的行为是"点它就进入待命"（重复点由 UI 自己处理成取消）。
    ///   这样两边的语义不会互相干扰。
    /// </summary>
    public void EnterTurretEditFromUI()
    {
        if (turretEditMode) return;   // 已经在待命：什么都不做
        SetTurretEditMode(true, false);
    }

    /// <summary>【给 UI 卡片调用】退出炮塔编辑待命（点空地、再点卡片、建成之后都会走这里）。</summary>
    public void ExitTurretEditFromUI()
    {
        if (!turretEditMode) return;
        SetTurretEditMode(false, false);
    }

    /// <summary>
    /// 设置待命状态并给出日志反馈；justBuilt 用来把“为什么退出”写清楚。
    /// 状态变化后刷新一次颜色：悬停高亮需要立刻出现/消失。
    /// </summary>
    void SetTurretEditMode(bool on, bool justBuilt)
    {
        turretEditMode = on;

        if (on)
        {
            Debug.Log($"炮塔编辑待命：点击蛇身中段建造（{Mathf.Max(1, turretCost)} 能量 / 座，点一次后自动退出）");
        }
        else
        {
            hoverNodeIndex = -1; // 退出时清掉悬停高亮
            // 建成了才播“建造成功”音；只是取消待命就静默（否则每次按 E 取消都会响一下）
            if (justBuilt) AudioManager.Instance?.PlayBuild();
            Debug.Log(justBuilt ? "炮塔建造完成，已退出编辑待命" : "已退出炮塔编辑待命");
        }

        RefreshAppearance();
    }

    /// <summary>
    /// 把第 index 个蛇节点升级成炮塔（DEV-003）。
    /// 顺序与 RequestGrow 一致：先向 EnergyManager 扣费，扣费成功才改 type，
    /// 所以能量不足时点击完全无反应（验收标准 3），也不会出现“炮塔造了但能量没扣”的漏洞。
    /// 头尾不允许升级：蛇头是玩家操控的主体（颜色也被 RefreshAppearance 固定为头色），
    /// 蛇尾按设计要留给固定建模使用（见该方法注释），因此只有中段能改炮塔。
    /// index：节点索引（0 = 蛇头）。返回是否升级成功，方便以后接音效/UI 反馈。
    /// </summary>
    /// <summary>
    /// 这个节点现在能不能升级成炮塔（含“能量是否够”）——**悬停高亮与真正建造共用同一套判定**。
    /// 为什么要抽出来：两处判定若各写一遍，迟早出现“高亮了却建不了”或“没高亮反而能建”的不一致。
    /// </summary>
    bool CanUpgradeToTurret(int index)
    {
        if (index < 0 || index >= nodes.Count) return false;        // 索引失效：节点可能刚被敌人咬断
        if (index == 0 || index == nodes.Count - 1) return false;   // 蛇头 / 蛇尾不可升级
        if (nodes[index].type == SnakeNodeType.Tower) return false; // 已经是炮塔
        if (energy == null) return false;                           // 没接能量账本

        return energy.DefenseEnergy >= Mathf.Max(1, turretCost);     // 能量够不够（不够就不高亮）
    }

    /// <summary>
    /// 把第 index 个蛇节点升级成炮塔（DEV-003）。
    /// 顺序与 RequestGrow 一致：先判断能量、再扣费，**扣费成功才改 type**，
    /// 所以能量不足时点击完全无反应（验收标准 3），也不会出现“炮塔造了但能量没扣”的漏洞。
    /// 头尾不允许升级：蛇头是玩家操控的主体（颜色也被 RefreshAppearance 固定为头色），
    /// 蛇尾按设计要留给固定建模使用（见该方法注释），因此只有中段能改炮塔。
    /// index：节点索引（0 = 蛇头）。返回是否升级成功，方便以后接音效/UI 反馈。
    /// </summary>
    public bool TryUpgradeNodeToTurret(int index)
    {
        if (index < 0 || index >= nodes.Count) return false;        // 索引失效：节点可能刚被敌人咬断
        if (index == 0 || index == nodes.Count - 1) return false;   // 蛇头 / 蛇尾不可升级
        if (nodes[index].type == SnakeNodeType.Tower) return false; // 已经是炮塔：不重复扣费
        if (energy == null) return false;                           // 没接能量账本：不出错也不白送

        int cost = Mathf.Max(1, turretCost); // 与 growCost 同理：防止误设 0 导致免费建造

        if (energy.DefenseEnergy < cost)
        {
            // 能量不足：明确提示（悬停高亮同样不会亮，两者表现一致，玩家不会困惑）
            AudioManager.Instance?.PlayError(); // “不行”的声音，比只看日志快得多
            Debug.Log($"能量不足，无法建造炮塔（需要 {cost}，当前 {energy.DefenseEnergy}）");
            return false;
        }

        if (!energy.TrySpend(cost)) return false; // 双保险：真正扣费成功才继续

        nodes[index].type = SnakeNodeType.Tower;
        RefreshAppearance(); // 立刻染成炮塔金，给玩家即时反馈
        return true;
    }

    /// <summary>
    /// 只读访问蛇的全部节点（索引 0 = 蛇头），供炮塔系统遍历“哪些节点是炮塔”。
    /// 用 IReadOnlyList 而不是直接暴露 List：外部只能读、不能增删，
    /// 蛇身结构的修改必须走 DoMove / BreakAt，避免别的系统从外部改坏蛇。
    /// </summary>
    public IReadOnlyList<SnakeNode> Nodes => nodes;

    /// <summary>
    /// 蛇头所在格子的世界坐标（逻辑格子 → 世界坐标）。
    /// 注意它是“离散”的：每 moveInterval 秒才整体跳一格，所以适合做逻辑判断与落点计算，
    /// 不适合直接给相机跟随（那样相机会一格一格地窜，见 HeadViewWorldPos）。
    /// 蛇被完全咬光时退回地图中心（而不是本组件自身位置），免得调用方拿到越界坐标。
    /// </summary>
    public Vector3 HeadWorldPos => nodes.Count > 0
        ? GridWorld(nodes[0].gridPos)
        : grid.GridToWorld(new Vector2Int((grid.Width - 1) / 2, (grid.Height - 1) / 2));

    /// <summary>
    /// 蛇头方块的“表现位置”：3D 方块当前实际所在的世界坐标（已被 UpdateViews 逐帧平滑插值过）。
    /// 与 HeadWorldPos 的区别就是“表现层 vs 逻辑层”这一课：
    ///   HeadWorldPos     = 逻辑格子的最终位置，每 moveInterval 跳一次（台阶式、离散）；
    ///   HeadViewWorldPos = 方块被插值拖动后的连续位置，也就是玩家眼睛看到的那个位置。
    /// 跟随相机要用这个：跟离散值会得到“窜一下、停一下”的顿挫感。
    /// 方块引用意外丢失时退回逻辑格子位置，保证调用方拿到的永远是有效坐标。
    /// </summary>
    public Vector3 HeadViewWorldPos =>
        nodes.Count > 0 && nodes[0].view != null
            ? nodes[0].view.transform.position
            : HeadWorldPos;

    /// <summary>
    /// 玩家点按 Space 请求生长 1 节（DEV-001）：
    /// 先向 EnergyManager 扣费，扣费成功才预约 growthPending。
    /// 与 Grow() 的区别是这里“先花钱、后长节”——TrySpend 返回 false 时什么都不改，
    /// 保证能量不足时按键完全无效果（验收标准 1、2），也不会出现白送一节蛇身的漏洞。
    /// 真正的节点在下一个移动节拍 DoMove 时才创建（下一拍长出一节，验收标准 2）。
    /// </summary>
    public void RequestGrow()
    {
        // 没接线：静默忽略。Start 里已经警告过一次，这里再报会每按一次刷一条日志
        if (energy == null) return;

        // 防御：策划把 growCost 误设成 0 或负数时，TrySpend(0) 会返回 true 变成“免费生长”，
        // 直接把能量经济打穿。这里夹到最小 1，宁可多扣一点也不给白送。
        int cost = Mathf.Max(1, growCost);

        if (!energy.TrySpend(cost))
        {
            // 能量不足：不改任何状态（按键无效果），只留一条开发者提示方便调试
            AudioManager.Instance?.PlayError(); // 生长失败也要有一声“不行”
            Debug.Log($"能量不足，无法生长（需要 {cost}，当前 {energy.DefenseEnergy}）");
            return;
        }

        growthPending++; // 扣费成功：预约一节，等下一个节拍真正长出来
        AudioManager.Instance?.PlayBuild(); // 生长成功：和建造共用“成功”音（都是投入资源变强）
    }

    /// <summary>
    /// 【免费生长原语】直接预约 1 节生长，不扣能量。
    /// 注意：V2 经济重构后，吃能量球不再调用它（吃球只加能量）；
    /// 玩家主动生长请走 RequestGrow()（会向 EnergyManager 扣费）。
    /// 保留它是给“奖励关送节 / 剧情送节 / 调试指令”这类无需付费的场景留入口，
    /// 若确认不再需要可以删掉——删之前先全局搜索 “Grow(” 确认没有调用方。
    /// </summary>
    public void Grow()
    {
        growthPending++;
    }

    /// <summary>蛇头当前所在格子（供能量系统判断是否吃到球）。</summary>
    public Vector2Int HeadGridPos => nodes[0].gridPos;

    /// <summary>蛇当前长度（节点数）；供 UI / 失败判定使用。</summary>
    public int NodeCount => nodes.Count;

    /// <summary>某格子是否被蛇身占据（供能量球找空格避开、敌人寻路判障碍）。</summary>
    public bool Occupies(Vector2Int p)
    {
        for (int i = 0; i < nodes.Count; i++)
        {
            if (nodes[i].gridPos == p) return true;
        }
        return false;
    }

    /// <summary>
    /// 找出“离某个世界坐标最近”的蛇身节点索引；超过点选半径则返回 -1。
    /// 只比较 XZ 平面：方块被抬高了半个身位（见 GridWorld），让 y 参与比较会引入固定偏差。
    /// 用“最近的”而不是“格子完全相等”：鼠标不可能正好点在方块正中心，
    /// 取最近的那个更宽容、也更符合直觉（等价于给每个方块一个圆形点击区）。
    /// </summary>
    int FindNearestNodeIndex(Vector3 worldPoint)
    {
        int best = -1;
        float bestSqr = turretClickRadius * turretClickRadius; // 同时用作“当前最近距离”和“最大允许距离”

        for (int i = 0; i < nodes.Count; i++)
        {
            if (nodes[i].view == null) continue;

            Vector3 p = nodes[i].view.transform.position;
            float dx = p.x - worldPoint.x;
            float dz = p.z - worldPoint.z;
            float sqr = dx * dx + dz * dz;

            if (sqr > bestSqr) continue; // 超出点选半径（含“不比已知的更近”）：跳过

            bestSqr = sqr;
            best = i;
        }

        return best;
    }

    /// <summary>找到占据某格的节点在列表中的索引；没有则返回 -1。</summary>
    int FindNodeIndex(Vector2Int pos)
    {
        for (int i = 0; i < nodes.Count; i++)
        {
            if (nodes[i].gridPos == pos) return i;
        }
        return -1;//防御性编程，"敌人决定攻击某格" 和 "`DamageNodeAt` 真正结算 " 之间有时间差，这期间节点可能已经不存在了
    }

    /// <summary>
    /// 对**指定索引**的蛇节点造成伤害（敌人啃蛇身时调用）。
    ///
    /// 【为什么需要这个重载，而不是只用 DamageNodeAt(格子)】
    ///   蛇的方块是在格子之间**平滑滑行**的：任何时刻它的"逻辑格"已经走到下一格，
    ///   而玩家看到的还在半路上。如果敌人按"逻辑格"选目标，
    ///   就会出现"看着在啃面前这节，实际啃的是后面那节" ✗（和炮塔点选是同一个坑）。
    ///   所以敌人应当先按**视觉位置**选中"我看到的那一节"，记住它的**索引**，
    ///   然后每次啃咬都作用于这个索引 —— 这样不管蛇怎么滑，咬的永远是同一节。
    ///
    /// 索引越界（节点刚好被咬断）时返回 false，调用方据此重新选目标。
    /// </summary>
    public bool DamageNodeByIndex(int index, float damage)
    {
        if (index < 0 || index >= nodes.Count) return false; // 节点已被咬断：让调用方重新选

        nodes[index].hp -= damage;
        nodes[index].hitFlashTimer = hitFlashDuration;

        if (nodes[index].hp <= 0f)
        {
            BreakAt(index);
            return true;
        }

        RefreshAppearance();
        return false;
    }

    /// <summary>
    /// 对某格上的蛇节点造成伤害（敌人啃蛇身时调用）。
    /// damage：本次伤害量（普通兵 0.5、破坏者 1）。
    /// 返回该节点是否因此被摧毁。
    /// </summary>
    public bool DamageNodeAt(Vector2Int pos, float damage)
    {
        int idx = FindNodeIndex(pos);
        if (idx < 0) return false;

        nodes[idx].hp -= damage;
        nodes[idx].hitFlashTimer = hitFlashDuration; // 立刻闪一下：让“正在被啃”在画面里即时可见

        if (nodes[idx].hp <= 0f)
        {
            BreakAt(idx); // 内部会刷新颜色；这一节随即从列表和画面上消失
            return true;
        }

        RefreshAppearance(); // 没断：刷新颜色，让“血量变少 → 颜色越暗”的效果生效
        return false;
    }

    /// <summary>
    /// 蛇身断裂：从 index 节点开始，该节点及其后所有节点全部消失。
    /// 数据从列表移除、对应 3D 方块 Destroy；这是“敌人咬断蛇身”的惩罚，
    /// 后半段一次性损失，惩罚明显。炮塔节点被毁也走这里。
    /// </summary>
    void BreakAt(int index)
    {
        // 从最后一节往前删到 index（倒序删除，列表索引不会错乱）
        for (int i = nodes.Count - 1; i >= index; i--)
        {
            if (nodes[i].view != null) Destroy(nodes[i].view);
            nodes.RemoveAt(i);
        }
        SyncNodeModels();   // 尾巴被咬掉后，新的最后一节要换成尾模型
        RefreshAppearance();

        // 保护：从头断（蛇头被毁）或长度耗尽，蛇已不存在。
        // 完整失败判定由 GameManager（M5）接入，这里先记录警告。
        if (nodes.Count == 0)
        {
            Debug.LogWarning("蛇已被完全摧毁！");
        }
    }

    #endregion
}
