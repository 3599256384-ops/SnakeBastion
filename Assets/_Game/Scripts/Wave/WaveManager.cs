using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/* =====================================================================
 * 波次管理器 WaveManager（DEV-006）
 * ---------------------------------------------------------------------
 * 职责：按配置一波一波地生成敌人，并对外提供波次进度。
 *   1. 开局先给 prepTime 秒“备战期”（吃能量球、长身体、造炮塔），期间没有任何敌人；
 *      也可 autoStart=false，由外部调 StartAllWaves()
 *   2. 每一波按 spawnInterval 逐个生成敌人到地图边缘（避开蛇身）
 *   3. 这一波敌人全部清空（或到达超时上限）后记为“本波结束”，等 delayAfter 秒进入下一波
 *   4. 全部波次跑完 → IsAllWavesDone = true（HUD 据此显示胜利提示）
 *
 * 【为什么要有备战期，而且必须是 20 秒这个量级】
 *   玩家唯一的资源是“防御能量”，而它只能靠蛇头去吃场上的能量球换来（1 球 = 1 能量，
 *   1 座炮塔 = 3 能量）。地图是 29×29、蛇每 0.35 秒走一格（约 2.9 格/秒），
 *   从出生点到最近的一个球往往也要走七八格——也就是说“吃到第一份能量”本身就要好几秒。
 *   旧值 startDelay = 3 秒的结果是：玩家刚起步，第一波敌人已经在从地图边缘往核心走了
 *   （敌人 1.5 格/秒，边缘到核心约 13 格 ≈ 9 秒），核心 20 点血、每只敌人每秒啃 1 点，
 *   4 只一起到就是 4 点/秒——玩家没有能量、没炮塔，只能眼看着核心掉血。
 *   所以备战期给到 20 秒：够吃掉场上 4 个球再等一轮刷新，正好做出
 *   “造 1 座炮塔（3 能量）还是长 3 节身体”的开局取舍。
 *
 * 【为什么出生格由 WaveManager 选，而不是交给 EnemyAI 自己】
 *   EnemyAI 内部也能随机选边缘格（PickEdgeCell），但那是私有实现，也没法统一考虑
 *   “本波要生几只、要不要按固定点轮流出生”。波次管理器统一选址，才好做关卡节奏。
 *
 * 【波次结束的判定】
 *   “生成完”不等于“结束”：真正结束是这一波敌人被清空。所以这里逐帧检查本波生成出来的
 *   实例是否都死了（被 Destroy 后引用变 null，也算死了）。同时留一个超时上限 waveClearTimeout，
 *   避免个别敌人卡在寻路死角导致波次永远不推进（宁可让节奏继续，也不能卡住）。
 *
 * 【节奏参数存在哪：场景值优先，这决定了调参方式】
 *   prepTime 与 waves 都是 [SerializeField]，Main.unity 里存下来的值会盖过脚本默认值
 *   （BUG-001 就是踩的这个坑：只改脚本默认值等于没改）。改完脚本后如果 Unity 里画面没变化，
 *   用菜单 SnakeBastion → 5 一键把目标值写进场景，或者重新打开一次 Main 场景。
 *
 * 术语：协程（Coroutine）—— 一种可以“分帧执行”的函数。yield return new WaitForSeconds(1f)
 *       表示“暂停 1 秒后从这一行继续”，比在 Update 里手写一堆计时器状态更直观。
 *
 * 注意：本文件 using 了 System，所以 Random 会与 System.Random 二义（CS0104），
 *       凡是用随机数都必须写全 UnityEngine.Random（EnergyManager 踩过同一个坑）。
 * ===================================================================== */
[Serializable]
public class WaveConfig
{
    public int count = 4;               // 这一波生成几只敌人
    public float spawnInterval = 1.5f;  // 波内相邻两只敌人的生成间隔（秒）
    public float delayAfter = 10f;      // 本波结束后、下一波开始前的等待（秒）

    // —— 这一波用哪种敌人（下标对应 WaveManager.archetypes）——
    public int archetypeIndex = 0;      // 主类型：0 = 普通兵
    // 混入的第二种敌人：让“破坏者”从某一波开始少量出现，比“整波都是破坏者”更好玩、也更好调平衡。
    public int mixArchetypeIndex = 1;   // 混入类型：1 = 破坏者
    // 混入比例（0 = 纯主类型，1 = 全是混入类型）
    // 注意：这三个字段是新加的，场景里已有的波次配置没有它们 → 会直接用这里的默认值，
    // 所以老场景一更新就会自动变成“70% 普通兵 + 30% 破坏者”（不想要就把 mixChance 调 0）。
    [Range(0f, 1f)] public float mixChance = 0.3f;
}

public class WaveManager : MonoBehaviour
{
    [Header("依赖")]
    [SerializeField] GameObject enemyPrefab;   // 敌人预制体（Assets/_Game/Prefabs/Enemy.prefab）
    [SerializeField] GridManager grid;         // 取地图宽高，用来枚举边缘格（留空自动找）
    [SerializeField] SnakeController snake;    // 只用于避开蛇身出生（留空自动找）
    [SerializeField] Transform enemiesRoot;    // 敌人的父物体，留空自动创建

    [Header("波次配置")]
    // 默认给 3 波起步配置，可在 Inspector 里随意增删改 —— 关卡难度调参全在这里
    // delayAfter（本波清空 → 下一波开始的“建设期”）从 6/7/5 提到 10/12/10：
    // 备战期只解决“第一波之前”，波与波之间同样要留出吃球、造塔的时间，
    // 否则刚清完一波、能量还是空的，下一波就已经在路上了。
    [SerializeField] List<WaveConfig> waves = new List<WaveConfig>
    {
        new WaveConfig { count = 10, spawnInterval = 2f, delayAfter = 15f },
        new WaveConfig { count = 16, spawnInterval = 1.5f, delayAfter = 13f },
        new WaveConfig { count = 20, spawnInterval = 1.2f, delayAfter = 12f },
    };

    [Header("敌人兵种（D 破坏者）")]
    // 兵种配置表：加新兵种不用做预制体、不用改代码，在这里加一行即可（详见 EnemyArchetype 注释）。
    //   0 = 普通兵：原有数值
    //   1 = 破坏者：更耐打、更慢，但咬蛇身与啃核心的伤害翻倍 —— 逼玩家优先集火它，而不是无脑堆长度
    //
    // ⚠️ 下面这些只是**脚本默认值**，只对“从来没有保存过兵种数据”的场景生效。
    // 一旦场景保存过（游戏里跑过一次并且按了 Ctrl+S），场景里序列化的值就会**永远盖过它们** ——
    // 所以调平衡请改 Inspector 里的 Archetypes 并 Ctrl+S；改这里的初始值对已存在的场景无效。
    // （这正是 BUG-001 那条规则的反面：新字段吃脚本默认值，已有字段吃场景数据。）
    [SerializeField] List<EnemyArchetype> archetypes = new List<EnemyArchetype>
    {
        new EnemyArchetype
        {
            name = "普通兵",
            maxHp = 8, moveSpeed = 0.8f,
            biteDamage = 0.5f, biteInterval = 1.5f,
            coreDamage = 1, coreAttackInterval = 1f,
            scale = 1f, overrideColor = false,
        },
        new EnemyArchetype
        {
            name = "破坏者",
            // 血量 8→15（要 15 发子弹才倒）、移速 0.8→0.4（慢，给你反应时间，但更难被顺手清掉）
            maxHp = 15, moveSpeed = 0.4f,
            // 咬蛇身 0.5/1.5 秒 → 1.0/1.0 秒：3 秒断一节
            // （对应 SnakeController 头部注释里写的“破坏者咬(1/秒)3秒断”）
            biteDamage = 1f, biteInterval = 1f,
            // 啃核心伤害翻倍：它摸到核心时压力明显更大
            coreDamage = 2, coreAttackInterval = 1f,
            // 外观：大一圈 + 深红 —— 不用新预制体也能一眼区分（以后有美术资源再填 prefab 字段）
            scale = 1.35f, overrideColor = true, color = new Color(1f, 0.25f, 0.2f),
        },
    };

    [Header("调试")]
    // 每次生成敌人打一条日志（档案名 + 数值）。调平衡时很有用：
    // 一眼就能确认“游戏里真正生效的到底是哪组数值”。
    // 之所以需要它：Unity 的规则是**场景里已经序列化的值永远盖过脚本里的默认值** ——
    // 于是“我改了代码里的默认值但敌人数值没变”这种问题，只看代码永远查不出来，日志能立刻暴露。
    [SerializeField] bool logSpawnDetails = true;

    [Header("开局备战期")]
    // 【为什么字段名是 prepTime 而不是沿用 startDelay】
    // 开局到第一波之间的时间（秒）：这段时间场上没有任何敌人，玩家专心吃能量球、长身体、造炮塔。
    // 20 秒 ≈ 吃掉场上 4 个球 + 等 1 轮刷新（具体理由见文件头“为什么要有备战期”）。
    // 想更硬核就改小、想让新手更舒服就改大，都属于纯数值调参，不用动代码。
    // 【为什么字段名是 prepTime 而不是沿用 startDelay】
    //   Main.unity 里存着旧值 startDelay: 3，而场景序列化值永远盖过脚本默认值（BUG-001 那个坑）。
    //   换成新名字后场景里没有它的数据，脚本默认值 20 会直接生效；
    //   场景 YAML 里那条 startDelay 会被引擎当成未知字段直接忽略。
    [SerializeField] float prepTime = 20f;
    [SerializeField] bool autoStart = true;        // 开局自动开打；关掉则等外部调 StartAllWaves()
    [SerializeField] float waveClearTimeout = 60f; // 单波等待清空的超时上限（秒），防止卡死

    [Header("出生点")]
    [SerializeField] bool useRandomEdge = true;    // true=随机边缘格；false=轮流使用 spawnPoints
    [SerializeField] List<Vector2Int> spawnPoints = new List<Vector2Int>(); // 指定出生格（可选）

    readonly List<Vector2Int> edgeBuffer = new List<Vector2Int>(); // 复用的候选格缓冲区：避免每次生成都 new List（GC）
    readonly List<EnemyAI> waveEnemies = new List<EnemyAI>();      // 本波已生成的敌人，用于清空判定

    Coroutine running;   // 正在跑的主协程；非 null 表示波次已开始（防止重复启动两套波次）
    int spawnPointIndex; // 固定出生点的轮询下标

    // ===== 关卡（选关界面选中的那一关）=====
    // 运行时会从 GameProgress.CurrentLevel 套用，套用结果记在这里供 HUD/结算读取
    LevelConfig appliedLevel;

    /// <summary>本局实际使用的关卡（没选关卡时为 null）。结算界面读它显示"第几关"。</summary>
    public LevelConfig AppliedLevel => appliedLevel;

    /// <summary>当前波次序号（从 1 开始；0 = 还没开始）。</summary>
    public int CurrentWave { get; private set; }

    /// <summary>
    /// 备战期剩余秒数（>0 = 第一波还没出来）。
    /// 只在主协程的备战阶段逐帧递减，其余时候保持 0 —— HUD 靠它显示“还有几秒开打”。
    /// </summary>
    public float PrepTimeRemaining { get; private set; }

    /// <summary>总波数。</summary>
    public int TotalWaves => waves.Count;

    /// <summary>
    /// 下一波倒计时剩余秒数（>0 = 两波之间的建设期，正在等下一波）。
    /// 【和 PrepTimeRemaining 的区别】
    ///   PrepTimeRemaining = 开局到第 1 波（只在游戏开始时 >0）
    ///   NextWaveCountdown = 第 N 波清空后到第 N+1 波（每两波之间都会 >0）
    /// 【为什么拆成两个而不是合并】合并的话 UI 分不清"游戏刚开还没打"和"打完一波在等下一波"，
    ///   文案会写错（"即将来袭" vs "下一波"）✗
    /// </summary>
    public float NextWaveCountdown { get; private set; }

    /// <summary>本波是否已经清空（清空后会在 delayAfter 秒进入下一波）。</summary>
    public bool IsWaveCleared { get; private set; }

    /// <summary>全部波次是否已经跑完（“波次结束标记”，HUD 与胜利判定读它）。</summary>
    public bool IsAllWavesDone { get; private set; }

    /// <summary>
    /// 是否达成胜利：全部波次跑完、且场上没有活着的敌人（MVP 的“基础胜负判定”这一半）。
    /// 为什么要再查一遍活敌：波次清空等待有超时上限，超时是“放行”而不是“打完了”，
    /// 那种情况下 IsAllWavesDone 也会变 true，但场上还有敌人，不能算赢。
    /// 失败判定不在这里：核心血量归零由 CoreManager.IsDead 表示。
    /// </summary>
    public bool IsVictory
    {
        get
        {
            if (!IsAllWavesDone) return false;

            List<EnemyAI> all = EnemyAI.Active;
            for (int i = 0; i < all.Count; i++)
            {
                EnemyAI e = all[i];
                if (e != null && !e.IsDead) return false; // 还有活敌：不算赢
            }
            return true;
        }
    }

    /// <summary>一波开始生成时触发，参数为波次序号（从 1 开始）。</summary>
    public event Action<int> OnWaveStarted;

    /// <summary>一波被清空（或超时）时触发，参数为波次序号。</summary>
    public event Action<int> OnWaveCompleted;

    /// <summary>全部波次结束时触发一次。</summary>
    public event Action OnAllWavesCompleted;

    void Start()
    {
        if (enemyPrefab == null)
        {
            Debug.LogWarning("WaveManager：没有指定 enemyPrefab，无法生成敌人（请把 Enemy 预制体拖到该字段后重开）。");
            enabled = false; // 依赖缺失：停掉本组件，避免空跑协程
            return;
        }

        // ===== 【关卡配置覆盖】在选关界面选了关卡，就用它的数据 =====
        //   注意顺序：必须在 Prewarm 之前套用，否则预热按的还是旧的 waves[0].count ✗
        ApplyLevelConfig();

        // 依赖没接线时自动找一次（本组件是后加到场景的，新字段在场景 YAML 里不存在，载入即 null）
        if (grid == null) grid = FindObjectOfType<GridManager>();
        if (snake == null) snake = FindObjectOfType<SnakeController>();

        if (grid == null)
        {
            Debug.LogWarning("WaveManager：场景里没找到 GridManager，无法计算地图边缘出生点。");
            enabled = false;
            return;
        }

        if (enemiesRoot == null)
        {
            var go = new GameObject("EnemiesRoot");
            enemiesRoot = go.transform;
        }

        // 预热敌人：开局按"第一波的数量"先把敌人生成好放进池里。
        // 为什么按第一波数量：它正好覆盖第一波同时在场的最多只数，之后复用即可；
        // 而且不用多添一个要策划填的参数（填少了会临时创建，填多了白建）。
        if (waves.Count > 0) SimplePool.Prewarm(enemyPrefab, waves[0].count, enemiesRoot);

        if (autoStart) StartAllWaves();
    }

    /// <summary>
    /// 如果选关界面设置了 CurrentLevel，就把它的波次数据套用到本组件。
    ///
    /// 【为什么要有这一步】
    ///   关卡配置是独立资产（LevelConfig），而本组件在场景里存着自己的一份 waves。
    ///   不套用的话，无论玩家选哪一关，玩起来都是 Inspector 里那一份 ✗
    ///
    /// 【为什么直接覆盖 waves 而不是"引用"】
    ///   本组件的所有逻辑都读 this.waves，直接替换成关卡的那份最省事，
    ///   不用把 waves 改成"从 LevelConfig 现取"，避免改动一大片已有代码 ✓
    ///   注意：LevelConfig.waves 是引用传递，所以这里要复制一份，避免运行时改到资产 ✗
    ///
    /// 【没有 CurrentLevel 时怎么办】
    ///   直接用场景里配的 waves —— 这样"直接在编辑器里 Play 主场景"依然能跑，
    ///   不影响以前的调试流程 ✓
    /// </summary>
    void ApplyLevelConfig()
    {
        LevelConfig level = GameProgress.CurrentLevel;
        if (level == null) return;

        appliedLevel = level;

        // 复制波次列表（不直接引用资产里的 List，避免运行时意外改到资产）
        waves = new List<WaveConfig>(level.waves);
        prepTime = level.prepTime;

        // 【关卡差异只体现在敌人质量和数量上】冲刺/炮塔每关都有，不做开关。
        //   以后要在特定关卡给蛇新技能，可以在这里扩展（比如读 level.extraSkills）。

        Debug.Log($"【关卡】已套用「{level.levelName}」：{waves.Count} 波 / 共 {level.TotalEnemies} 敌，" +
                  $"备战 {prepTime:0} 秒");
    }

    /// <summary>
    /// 开始全部波次（对外接口）。
    /// 重复调用不会启动第二套波次：已经在跑就直接忽略，避免敌人被生成两遍。
    /// </summary>
    public void StartAllWaves()
    {
        if (running != null) return; // 已经在跑

        if (waves.Count == 0)
        {
            Debug.LogWarning("WaveManager：波次列表是空的，没有敌人会出现（请在 Inspector 里配置至少一波）。");
            return;
        }

        running = StartCoroutine(RunAllWaves());
    }

    /// <summary>
    /// 主协程：按顺序跑完每一波。
    /// 流程：备战期倒计时（prepTime）→ 逐只生成（间隔 spawnInterval）→ 等清空/超时 → 报本波结束
    ///       → 等 delayAfter → 下一波；全部结束时报 IsAllWavesDone 与结束事件。
    /// </summary>
    IEnumerator RunAllWaves()
    {
        // 备战期：逐帧递减倒计时，而不是一句 WaitForSeconds(prepTime)。
        // 多这几行的意义在于 HUD 能读到 PrepTimeRemaining，把“还有几秒开打”显示给玩家；
        // 否则玩家只能干等着，不知道这 20 秒要用来干什么、还剩多久。
        PrepTimeRemaining = prepTime;
        while (PrepTimeRemaining > 0f)
        {
            PrepTimeRemaining -= Time.deltaTime;
            yield return null; // 等到下一帧
        }
        PrepTimeRemaining = 0f;

        for (int i = 0; i < waves.Count; i++)
        {
            CurrentWave = i + 1;
            IsWaveCleared = false;
            OnWaveStarted?.Invoke(CurrentWave);

            WaveConfig w = waves[i];
            waveEnemies.Clear();

            for (int n = 0; n < w.count; n++)
            {
                waveEnemies.Add(SpawnOne(w));

                // 最后一只生成后不再等待：直接进入“等清空”阶段，节奏更紧凑
                if (n < w.count - 1) yield return new WaitForSeconds(w.spawnInterval);
            }

            // 等这一波清空；超时也放行，防止个别敌人卡死让游戏永远停在这一波
            float waited = 0f;
            while (waited < waveClearTimeout && AnyAliveWaveEnemy())
            {
                waited += Time.deltaTime;
                yield return null; // 等到下一帧
            }

            IsWaveCleared = true;
            OnWaveCompleted?.Invoke(CurrentWave);

            // ===== 【波间倒计时】用逐帧递减代替 WaitForSeconds =====
            // 【为什么不用 yield return new WaitForSeconds(w.delayAfter)】
            //   那样 UI 拿不到"还有几秒下一波"，只能干等，玩家不知道还剩多久 ✗
            //   改成逐帧递减 + 暴露 NextWaveCountdown，HUD 就能显示秒数 ✓
            //   （和开局备战期 PrepTimeRemaining 的思路一致）
            if (i < waves.Count - 1)
            {
                NextWaveCountdown = w.delayAfter;
                while (NextWaveCountdown > 0f)
                {
                    NextWaveCountdown -= Time.deltaTime;
                    yield return null;
                }
                NextWaveCountdown = 0f;
            }
        }

        IsAllWavesDone = true;
        OnAllWavesCompleted?.Invoke();
        running = null; // 置空后允许再次调用 StartAllWaves（例如以后做“重开一局”）
    }

    /// <summary>生成一只敌人并指定出生格；返回其实例（本波的清空判定要用）。</summary>
    EnemyAI SpawnOne(WaveConfig wave)
    {
        Vector2Int cell = PickSpawnCell();

        EnemyArchetype archetype = PickArchetype(wave);
        GameObject prefab = ResolvePrefab(archetype);

        // 从对象池取一只敌人（池里有就复用，没有才真正 Instantiate）。
        // 位置先给“格子中心”的世界坐标，敌人自己的 SpawnAtGrid/InitForSpawn 会按视觉高度再修正一次。
        // 不同预制体各自有一个池，所以兵种用不同预制体也不会互相污染。
        GameObject go = SimplePool.Get(prefab, grid.GridToWorld(cell), Quaternion.identity, enemiesRoot);
        EnemyAI e = go != null ? go.GetComponent<EnemyAI>() : null;

        if (e != null)
        {
            // 顺序很重要：
            //   1) SpawnAtGrid：位置 + 基础初始化（新建的敌人此时 Start 还没跑，只记下出生格）；
            //   2) ApplyTo：套用兵种数值 —— 它内部会按新的血上限再初始化一次，
            //      避免出现“血上限改成 8 了、当前血量还是上一局的 0”这种半初始化状态。
            e.SpawnAtGrid(cell);
            archetype?.ApplyTo(e);

            // 生成日志：调参时一眼确认“这只敌人用的是哪份档案、什么数值”。
            // 排查“改了数值但敌人没变”时它是第一手证据 —— 如果这里打出来还是 1.5，
            // 就说明外面那份档案本身还是 1.5（是数据没存进去，不是生成代码的问题）。
            if (logSpawnDetails)
            {
                Debug.Log(archetype != null
                    ? $"[波次] 生成 {archetype.name}：HP {archetype.maxHp} / 移速 {archetype.moveSpeed}（第 {CurrentWave} 波）"
                    : "[波次] 生成：没有可用兵种档案（Archetypes 为空或下标越界）→ 敌人使用预制体自身的数值");
            }
        }
        else
        {
            Debug.LogWarning("WaveManager：敌人预制体上找不到 EnemyAI 组件（或取不到实例），生成的敌人不会行动。");
        }

        return e;
    }

    /// <summary>
    /// 挑这一波这一只要用哪一档：默认主类型，按 mixChance 的概率换成“混入类型”。
    /// 随机数必须写全 UnityEngine.Random：本文件 using 了 System，裸写 Random 会二义（CS0104）。
    /// </summary>
    EnemyArchetype PickArchetype(WaveConfig wave)
    {
        if (archetypes.Count == 0) return null;

        int index = wave.archetypeIndex;

        if (wave.mixChance > 0f && wave.mixArchetypeIndex != index &&
            UnityEngine.Random.value < wave.mixChance)
        {
            index = wave.mixArchetypeIndex;
        }

        // 夹一下下标：配置表被改短、而旧波次还指着老下标时不至于报错
        index = Mathf.Clamp(index, 0, archetypes.Count - 1);
        return archetypes[index];
    }

    /// <summary>兵种自带专用预制体就用它的，否则用本组件的默认敌人预制体。</summary>
    GameObject ResolvePrefab(EnemyArchetype archetype)
    {
        if (archetype != null && archetype.prefab != null) return archetype.prefab;
        return enemyPrefab;
    }

    /// <summary>本波生成的敌人里是否还有活着的（被 Destroy 后引用为 null，同样算已死）。</summary>
    bool AnyAliveWaveEnemy()
    {
        for (int i = 0; i < waveEnemies.Count; i++)
        {
            EnemyAI e = waveEnemies[i];
            if (e != null && !e.IsDead) return true;
        }
        return false;
    }

    /// <summary>
    /// 选一个出生格：默认在地图最外圈挑，避开蛇身。
    /// 用“先收集全部可用的、再随机取一个”而不是“随机试几次就放弃”：蛇很长时也一定能找到位置。
    /// 核心永远在地图中心（MVP 里不会落在最外圈），所以不用额外排除核心格。
    /// </summary>
    Vector2Int PickSpawnCell()
    {
        // 配置了固定出生点：按顺序轮流使用，方便策划设计“从哪边来”的关卡节奏
        if (!useRandomEdge && spawnPoints.Count > 0)
        {
            Vector2Int fixedCell = spawnPoints[spawnPointIndex % spawnPoints.Count];
            spawnPointIndex++;
            return fixedCell;
        }

        edgeBuffer.Clear();

        // 上下两条边
        for (int x = 0; x < grid.Width; x++)
        {
            TryAddEdgeCell(new Vector2Int(x, 0));
            TryAddEdgeCell(new Vector2Int(x, grid.Height - 1));
        }
        // 左右两条边（四个角在上面已经加过，TryAddEdgeCell 内部会去重）
        for (int y = 0; y < grid.Height; y++)
        {
            TryAddEdgeCell(new Vector2Int(0, y));
            TryAddEdgeCell(new Vector2Int(grid.Width - 1, y));
        }

        // 极端情况：整圈边缘都被蛇占满（几乎不可能）——退回地图角落，宁可位置不理想也不能让波次卡住
        if (edgeBuffer.Count == 0) return new Vector2Int(0, 0);

        return edgeBuffer[UnityEngine.Random.Range(0, edgeBuffer.Count)];
    }

    /// <summary>把一个边缘格加入候选：跳过被蛇占据的格子与重复项。</summary>
    void TryAddEdgeCell(Vector2Int cell)
    {
        // 不生在蛇身上：否则敌人一出生就“站在”蛇身格里，寻路与啃咬判定都会很别扭
        if (snake != null && snake.Occupies(cell)) return;
        if (edgeBuffer.Contains(cell)) return;

        edgeBuffer.Add(cell);
    }
}
