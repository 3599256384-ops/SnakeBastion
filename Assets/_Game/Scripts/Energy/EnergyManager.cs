using System;
using System.Collections.Generic;
using UnityEngine;

/* =====================================================================
 * 能量管理器 EnergyManager（V2 经济重构版）
 * ---------------------------------------------------------------------
 * 【V2 最重要的改动：一种资源、两个竞争出口】
 *   - 吃能量球“只”获得防御能量，不再直接让蛇变长；
 *   - 防御能量是玩家唯一的资源，它有两个互相争抢的出口：
 *       ① 长身体：1 能量 / 节（SnakeController 在点按 Space 时消费）
 *       ② 造炮塔：3 能量 / 座（炮塔模式点击节点时消费）
 *   这样“1 个炮塔”的机会成本约等于“少长 3 节城墙”，玩家必须取舍，
 *   不会再出现旧版里“吃球既变长、又白送能量、最后全节点炮塔”的漏洞。
 *
 * 职责：
 *   1. 在场上维持固定数量的能量球（大地图默认 4 个）
 *   2. 在随机“空格”生成球；被蛇头吃掉后延迟（默认 3 秒）重新生成
 *   3. 维护防御能量，提供：
 *        AddEnergy   增加能量（吃球时调用）
 *        TrySpend    消费能量（长身体 / 造炮塔时调用，成功才扣）
 *        OnEnergyChanged 事件（能量一变化就通知 UI 刷新）
 *
 * 判定方式：全部基于格子坐标（逻辑层）——蛇头格子 == 能量球格子 即吃掉，
 *          所以能量球不需要物理碰撞体(Collider)，和整体“格子逻辑”一致。
 *
 * 术语：
 *   - event（事件）/ 回调：一种“发布—订阅”机制。EnergyManager 只管宣布
 *     “能量变了”，不关心谁在听；UIManager 订阅 OnEnergyChanged 就能自动
 *     刷新显示。这样资源系统与 UI 互不依赖（解耦），各自可独立修改。
 *   - Action<int>：C# 的一种委托(delegate)类型，表示“一个接收 int 参数、
 *     无返回值的函数”。这里把“当前能量值”作为参数传给订阅者。
 * ===================================================================== */
public class EnergyManager : MonoBehaviour
{
    [Header("依赖")]
    [SerializeField] GridManager grid;
    [SerializeField] SnakeController snake;
    [SerializeField] CoreManager core;           // 核心基地：能量球不能刷在基地里/贴边
    [SerializeField] GameObject orbPrefab;   // 能量球视觉预制体（发光小球）
    [SerializeField] Transform orbsRoot;     // 能量球父物体，留空自动创建

    [Header("能量球配置")]
    [SerializeField] int orbCount = 20;         // 场上同时存在的能量球数量（大地图 20 个，保证补给）
    [SerializeField] float respawnDelay = 3f;  // 被吃掉后多少秒重新生成

    // 距地图边缘多少格以内不刷球（视角能自由偏移后，边缘的球会显得"飘在地图外"）
    [SerializeField] int edgeMargin = 2;
    // 核心基地外再留几格缓冲（球不该贴着基地生成，会和建筑/敌人挤在一起）
    [SerializeField] int coreBuffer = 1;

    [Header("视觉动画")]
    [SerializeField] float spinSpeed = 120f;       // 自转速度（度/秒）
    [SerializeField] float floatHeight = 0.55f;    // 悬浮的基础高度
    [SerializeField] float floatAmplitude = 0.12f; // 上下浮动幅度
    [SerializeField] float floatSpeed = 2f;        // 上下浮动速度

    /// <summary>
    /// 一个能量球槽位的运行时状态（封装一个球的完整生命周期）。
    /// 用 class 而不是 struct：槽位在列表里需要被持续修改，class 引用语义更直观。
    /// </summary>
    class Orb
    {
        public GameObject view;       // 3D 小球；等待刷新期间为 null
        public Vector2Int gridPos;    // 当前所在格子
        public float respawnTimer;    // >0=正在等待刷新的倒计时；0=球在场上
        public float phase;           // 浮动相位，随机化让多个球不同步、更自然
    }

    readonly List<Orb> orbs = new List<Orb>();

    /// <summary>防御能量（玩家唯一资源）：只能通过本类的方法修改，外部只读。</summary>
    public int DefenseEnergy { get; private set; }

    /// <summary>
    /// 能量变化事件：每次增加或消费能量后触发，参数为“当前能量值”。
    /// UI（以后的 UIManager）在自己的 Start 里写：
    ///   energy.OnEnergyChanged += UpdateEnergyText;
    /// 即可在能量变化时自动刷新，EnergyManager 完全不需要知道 UI 的存在。
    /// </summary>
    public event Action<int> OnEnergyChanged;

    void Start()
    {
        // 场景是加 core 字段之前建的，序列化里没有值 → 运行时兜底找一次
        if (core == null) core = FindObjectOfType<CoreManager>();

        if (orbsRoot == null)
        {
            var go = new GameObject("EnergyOrbsRoot");
            go.transform.SetParent(transform, false);
            orbsRoot = go.transform;
        }

        // 建立全部槽位，并立即在场上生成第一个球
        for (int i = 0; i < orbCount; i++)
        {
            // 注意：本文件同时 using System 与 UnityEngine，两者都有 Random 类，
            // 直接写 Random 会触发 CS0104（二义性）编译错误，必须写全 UnityEngine.Random。
            var orb = new Orb { phase = UnityEngine.Random.value * Mathf.PI * 2f };
            orbs.Add(orb);
            Spawn(orb);
        }
    }

    void Update()
    {
        Vector2Int head = snake.HeadGridPos; // 蛇头格子，每帧只取一次

        for (int i = 0; i < orbs.Count; i++)
        {
            Orb orb = orbs[i];

            if (orb.view == null)
            {
                // —— 球被吃掉、等待刷新：倒计时，到点重新生成
                orb.respawnTimer -= Time.deltaTime;
                if (orb.respawnTimer <= 0f) Spawn(orb);
            }
            else
            {
                // —— 球在场上：先判断是否被蛇头吃到
                if (orb.gridPos == head) { Eat(orb); continue; }
                Animate(orb);
            }
        }
    }

    /// <summary>
    /// 增加防御能量（吃球时调用），并触发事件通知 UI。
    /// 集中在这里改能量，保证“任何能量变动都会通知 UI”，不会漏刷新。
    /// </summary>
    public void AddEnergy(int amount)
    {
        if (amount <= 0) return;
        DefenseEnergy += amount;
        OnEnergyChanged?.Invoke(DefenseEnergy); // ?. 表示“若有人订阅才调用”，避免空引用报错
    }

    /// <summary>
    /// 消费防御能量（长身体 / 造炮塔时调用）。
    /// 返回 true=能量足够、已扣减；返回 false=能量不足、原封不动。
    /// 用“先判断、再扣减”的原子式写法，调用方依据返回值驱动后续动作，
    /// 绝不会出现“东西给了、能量却没扣够”的情况。
    /// </summary>
    public bool TrySpend(int amount)
    {
        if (amount < 0) return false;
        if (DefenseEnergy < amount) return false; // 能量不足：拒绝本次消费

        DefenseEnergy -= amount;
        OnEnergyChanged?.Invoke(DefenseEnergy);
        return true;
    }

    /// <summary>在一个随机空格生成该球。</summary>
    void Spawn(Orb orb)
    {
        Vector2Int pos = FindFreeCell();

        // 极端情况：地图几乎被占满、暂时没有空格 → 短暂等待后下帧再试
        if (pos.x < 0) { orb.respawnTimer = 0.2f; return; }

        orb.gridPos = pos;

        Vector3 w = grid.GridToWorld(pos); // 只算一次：下面“取球的位置”和“悬浮高度”都要用

        // 从对象池取球，不再 Instantiate：能量球每隔 respawnDelay 秒就要“被吃掉 → 重新生成”，
        // 是 AGENTS.md §6.3 明确要求池化的对象。
        orb.view = SimplePool.Get(orbPrefab, w, Quaternion.identity, orbsRoot);

        // 取不到（例如没配 orbPrefab）：等一小会儿再试，不要带着 null 往下走
        if (orb.view == null)
        {
            orb.respawnTimer = 0.2f;
            return;
        }

        orb.view.name = $"EnergyOrb_{pos.x}_{pos.y}";
        orb.respawnTimer = 0f;

        // 立即放到正确高度，避免第一帧在预制体默认位置闪一下（w 在上面已经算过了）
        orb.view.transform.position = new Vector3(w.x, floatHeight, w.z);
    }

    /// <summary>
    /// 吃掉球（V2）：把球还给对象池、防御能量 +1，进入刷新倒计时。
    /// 注意：不再调用 snake.Grow()——长身体改由玩家点按 Space、花能量主动进行。
    /// </summary>
    void Eat(Orb orb)
    {
        // 吃球音效：放在最前面，保证“吃到”这件事一定有反馈
        AudioManager.Instance?.PlayPickup();

        // 还给对象池（不 Destroy）：下一轮刷新直接复用这颗球
        SimplePool.Release(orb.view);

        // 关键：引用必须置空 —— Update 用 view == null 表示“球不在场上”。
        // 不置空的话，这颗已回收（inactive）的球会被当成还在场上，继续动画与吃球判定。
        orb.view = null;
        orb.respawnTimer = respawnDelay;

        AddEnergy(1); // 吃球只给能量
    }

    /// <summary>
    /// 收集所有"空闲格子"，随机返回一个。
    /// 用"收集全部再随机"而不是"随机试几次"，保证蛇很长时也一定能找到。
    ///
    /// 【本次新增 3 层限制】（玩家反馈：球会刷到地图外和核心区域）
    ///   ① 地图边缘 edgeMargin 格以内不刷 —— 视角能自由偏移后，边缘球会显得飘在地图外
    ///   ② 核心基地本身（3×3）不刷
    ///   ③ 基地外 coreBuffer 圈也不刷 —— 避免和建筑/进攻敌人挤在一起
    /// </summary>
    Vector2Int FindFreeCell()
    {
        var free = new List<Vector2Int>();
        // 注意：这里每次生成才 new 一个列表（约 3 秒一次），GC 可忽略；
        // 若是每帧执行的"热路径"，应把列表提为字段复用，避免反复分配（GC 优化）。

        int m = Mathf.Max(0, edgeMargin);
        int b = Mathf.Max(0, coreBuffer);

        for (int x = m; x < grid.Width - m; x++)
        {
            for (int y = m; y < grid.Height - m; y++)
            {
                var p = new Vector2Int(x, y);
                if (!grid.IsInside(p)) continue;      // 双保险：越界格直接跳过
                if (snake.Occupies(p)) continue;      // 避开蛇身

                // ---- 核心基地及外圈缓冲 ----
                if (core != null && NearCore(p, b)) continue;

                if (IsOtherOrbAt(p)) continue;        // 避开其他能量球
                free.Add(p);
            }
        }

        if (free.Count == 0) return new Vector2Int(-1, -1); // 用 -1 表示"无空格"
        return free[UnityEngine.Random.Range(0, free.Count)];
    }

    /// <summary>
    /// 格子是否落在"核心基地 + 外圈 buffer 格"范围内。
    /// 【为什么不用 IsAdjacentToCore】那个只判 1 圈且专门给敌人用；
    ///   这里 buffer 可调，用包围盒判断更直接：基地 3×3 的 AABB 往四边各扩 buffer 格。
    /// </summary>
    bool NearCore(Vector2Int p, int buffer)
    {
        // 基地中心格 + 半径（3×3 基地半径 1 格，再外扩 buffer）
        Vector2Int c = core.ResolveCoreGrid();
        int half = core.BaseSize / 2 + buffer;   // 3×3 → half = 1 + buffer
        return Mathf.Abs(p.x - c.x) <= half && Mathf.Abs(p.y - c.y) <= half;
    }

    /// <summary>是否已有别的（在场上的）能量球占据格子 p。</summary>
    bool IsOtherOrbAt(Vector2Int p)
    {
        for (int i = 0; i < orbs.Count; i++)
        {
            if (orbs[i].view != null && orbs[i].gridPos == p) return true;
        }
        return false;
    }

    /// <summary>驱动在场上的球：自转 + 上下浮动。</summary>
    void Animate(Orb orb)
    {
        Transform t = orb.view.transform;

        // 绕自身 Y 轴自转（Space.Self = 绕自身轴向）
        t.Rotate(Vector3.up, spinSpeed * Time.deltaTime, Space.Self);

        // 上下浮动：用 Sin 波形 + 各自相位，运动平滑、循环无突变
        float y = floatHeight + Mathf.Sin(Time.time * floatSpeed + orb.phase) * floatAmplitude;

        Vector3 basePos = grid.GridToWorld(orb.gridPos);
        t.position = new Vector3(basePos.x, y, basePos.z);
    }
}
