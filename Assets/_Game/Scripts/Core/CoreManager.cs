using System.Collections.Generic;
using UnityEngine;

/* =====================================================================
 * 中央核心管理器 CoreManager
 * ---------------------------------------------------------------------
 * 职责：
 *   1. 占据地图中央的 **N×N 基地**（默认 3×3 = 9 格）—— 敌人进攻的最终目标
 *   2. 维护核心血量，提供 TakeDamage（受伤）接口
 *   3. 生成基地的 3D 视觉
 *
 * 【为什么从 1 格改成 N×N】
 *   1 格核心的问题是：
 *     · 视觉上只是一个"球"，不像"要守护的基地"
 *     · 敌人只有 4 个进攻角度，防守方只需要堵 4 个口子
 *     · 地图 59×59 那么大，核心只占 1 格显得不成比例
 *   改成 3×3 之后：
 *     · 视觉上是一个"基地"（可以摆多个建筑）
 *     · 敌人有 12 个进攻角度（外圈 12 格），需要更全面的防守
 *     · 和地图比例更协调
 *
 * 【关键设计：敌人怎么"贴到"基地】
 *   基地占 9 格，敌人不能进去，但可以站在**外圈**。
 *   所以判定"贴着基地"要检查：敌人四邻里有没有任何一格属于基地。
 *   这就是 IsAdjacentToCore(cell) 的作用。
 *
 * 【敌人选哪个方向进攻】
 *   基地外圈的格子（3×3 时是 12 格）都可以作为进攻目标。
 *   敌人在出生时随机选一个，之后沿固定路线推进 —— 这样每只敌人的进攻方向不同，
 *   玩家需要分散防守，而不是"堆一个点"。
 * ===================================================================== */
public class CoreManager : MonoBehaviour
{
    [Header("依赖")]
    [SerializeField] GridManager grid;
    [SerializeField] GameObject coreViewPrefab; // 中心的主视觉（发光核心）
    [SerializeField] Transform viewRoot;        // 自动生成时挂在哪个父物体下（留空自动创建）

    // 【手动视觉根节点】自己摆好基地模型后，把那个父物体拖到这里。
    //
    // 为什么需要这个字段：
    //   CoreManager 的"受击闪红"和"低血脉冲"要作用到基地的所有渲染器上。
    //   如果视觉是自动生成的，它自己知道有哪些渲染器；
    //   但如果视觉是**你手动摆的**，它不知道 —— 必须你告诉它"这些就是基地" ✓
    //
    // 用法：
    //   1. 在场景里摆好基地模型，全部塞进一个空物体（比如 BaseVisual）
    //   2. 把那个空物体拖到这里
    //   3. 受击时整片基地闪红、低血时整片基地脉动 ✓
    //
    // 留空 = 用自动生成的视觉（coreViewPrefab / edgeDecorPrefabs）。
    [Tooltip("手动摆好的基地根节点（留空则用自动生成的视觉）")]
    [SerializeField] Transform manualViewRoot;

    // 中心能量核的视觉控制器（可选）。
    // 配了它之后，核心挨打时那个球会额外闪红 + 变亮（shader 里的 _HitFlash）。
    // 留空 = 只有基地整体闪红，中心球不单独响应。
    [Tooltip("中心能量核的视觉控制器（可选，留空则不做单独闪红）")]
    [SerializeField] EnergyCoreVisual energyCore;

    [Header("基地尺寸")]
    // 基地边长（格）：3 = 3×3 = 9 格。
    // 必须是奇数，这样才有唯一的"中心格"（用来放主视觉、算相机焦点）。
    [SerializeField] int baseSize = 3;
    // 基地中心格：默认 (-1,-1) 表示"自动取地图中心"
    [SerializeField] Vector2Int coreGrid = new Vector2Int(-1, -1);

    [Header("核心参数")]
    [SerializeField] int maxHp = 120;           // 核心最大血量（3×3 基地，血量按面积放大）

    [Header("基地外观")]
    // 外圈建筑预制体（可选）：在基地外圈随机摆一些装饰建筑，让它看起来像"基地"而不是"一个大方块"。
    // 留空 = 只有中心的主视觉。
    [SerializeField] GameObject[] edgeDecorPrefabs;
    // 外圈每格放几个装饰（0 = 不放）
    [SerializeField] int decorPerCell = 1;
    // 装饰的整体缩放（相对格子大小）
    [SerializeField] float decorScale = 0.85f;

    [Header("受击反馈")]
    // 被敌人啃到时基地整片闪一下的颜色（红）
    [SerializeField] Color hitFlashColor = new Color(1f, 0.25f, 0.2f);
    [SerializeField] float hitFlashDuration = 0.15f;
    [SerializeField] float underAttackWindow = 1.5f;

    [Header("核心恢复")]
    // 每隔 regenInterval 秒恢复 regenAmount 点血，挨打后要等 regenDelayAfterHit 秒才重新累计。
    // 【数值原则】回血速率必须远小于单个敌人的 DPS，否则"漏怪"就没有惩罚了。
    //   1 个敌人 = coreDamage 1 / coreAttackInterval 1 秒 = 1 HP/秒
    //   1 血 / 10 秒 = 0.1 HP/秒 = 敌人 DPS 的 10% → 合理 ✓
    [SerializeField] int regenAmount = 1;
    [SerializeField] float regenInterval = 10f;
    [SerializeField] float regenDelayAfterHit = 3f;

    [Header("受击震屏")]
    [SerializeField] float hitShakeStrength = 0.18f;

    [Header("低血危险脉冲")]
    [Range(0f, 1f)][SerializeField] float dangerThreshold = 0.33f;
    [SerializeField] float dangerPulseSpeed = 0.6f;

    // 【已废弃】缩放脉冲幅度。
    // 低血时的"放大缩小"效果已移除（会让手动拼接的基地移位/跳动，见 UpdateDangerPulse 的注释）。
    // 字段保留不删：场景里存着旧值，删掉会变成"未知字段"，也方便以后想恢复时直接用。
#pragma warning disable 414
    [SerializeField] float dangerPulseScale = 0.06f;
#pragma warning restore 414

    // 低血时是否让基地"呼吸式泛红"（颜色预警，比缩放更容易被注意到）
    [SerializeField] bool dangerGlow = true;
    // 泛红强度：1 = 完全变成受击红，0.65 = 只是染一层红
    [Range(0f, 1f)][SerializeField] float dangerGlowStrength = 0.65f;

    int currentHp;
    GameObject view;

    // ===== 基地格子（3×3 = 9 格）=====
    // 用 List 而不是每次现算：这些格子在 Start 时算一次就不变了，
    // 而 IsCoreCell / IsAdjacentToCore 每帧都会被敌人调用几十次，不能每次都循环算。
    readonly List<Vector2Int> occupiedCells = new List<Vector2Int>();
    // 用 HashSet 做 O(1) 查询：IsCoreCell 是热路径（每个敌人每帧都可能问）
    readonly HashSet<Vector2Int> occupiedSet = new HashSet<Vector2Int>();
    // 基地外圈的可进攻格（敌人从这里打核心）
    readonly List<Vector2Int> attackableCells = new List<Vector2Int>();

    // —— 受击反馈（纯表现）——
    //
    // 【为什么需要多个属性名】（踩过的坑）
    //   基地模型来自不同来源，材质的 shader 也不一样，而每个 shader 的"颜色属性名"不同：
    //     · URP Lit（fbx 导入的 SciFi 模型）  → _BaseColor
    //     · glTF/PbrMetallicRoughness（glb）   → baseColorFactor
    //     · Built-in Standard（旧模型）         → _Color
    //   只设 _BaseColor 的话，glb 模型（比如 building-c）**完全不会闪红** ✗
    //   所以这里把三个名字都设一遍 —— 不相干的 shader 会忽略不认识的属性，没有副作用 ✓
    static readonly int[] ColorPropertyIds =
    {
        Shader.PropertyToID("_BaseColor"),      // URP Lit
        Shader.PropertyToID("baseColorFactor"), // glTF PBR
        Shader.PropertyToID("_Color"),          // Built-in Standard
    };

    Renderer[] viewRenderers;   // 基地可能由多个物体组成，所以是数组
    MaterialPropertyBlock mpb;
    float hitFlashTimer;
    float lastHitTime = float.NegativeInfinity;
    float regenTimer;
    Vector3 baseScale;
    bool dangerPulsing;

    // ===== 对外接口 =====

    /// <summary>
    /// 基地**中心格**（兼容旧代码：相机焦点、蛇出生点、UI 都用它）。
    /// 注意：敌人不该用它做寻路终点 —— 那是基地内部，进不去。
    /// 敌人应该用 GetAttackableCells() 里的格子。
    /// </summary>
    public Vector2Int CoreGrid => coreGrid;

    /// <summary>基地边长（格）。3 = 3×3。</summary>
    public int BaseSize => Mathf.Max(1, baseSize);

    /// <summary>基地占用的所有格子（只读）。</summary>
    public IReadOnlyList<Vector2Int> OccupiedCells => occupiedCells;

    /// <summary>基地外圈所有"可以被敌人站上去攻击"的格子（只读）。</summary>
    public IReadOnlyList<Vector2Int> GetAttackableCells() => attackableCells;

    /// <summary>当前血量。</summary>
    public int CurrentHp => currentHp;

    /// <summary>最大血量。</summary>
    public int MaxHp => maxHp;

    /// <summary>核心是否已被摧毁。</summary>
    public bool IsDead => currentHp <= 0;

    /// <summary>核心是否"正在受到攻击"。</summary>
    public bool IsUnderAttack => Time.time - lastHitTime <= underAttackWindow;

    /// <summary>核心是否"正在恢复中"。</summary>
    public bool IsRegenerating => currentHp > 0 && currentHp < maxHp && Time.time - lastHitTime >= regenDelayAfterHit;

    /// <summary>
    /// 这一格是不是基地的一部分？（O(1)，热路径可放心调用）
    /// 敌人寻路的障碍判定、蛇不能踩核心的判定，都用它。
    /// </summary>
    public bool IsCoreCell(Vector2Int cell) => occupiedSet.Contains(cell);

    /// <summary>
    /// 这一格是不是"紧贴基地"？（它的四邻里有任何一格属于基地）
    /// 敌人用它判断"我已经到基地边上了，可以开始打核心"。
    ///
    /// 【为什么不能再用 GridDist(cell, CoreGrid) == 1】
    ///   那是"到中心格距离 1"，在 1×1 核心时等价于"贴着核心"。
    ///   但 3×3 基地时，中心格距离 1 的只有 4 格，而实际"贴着基地"的外圈有 12 格 ✗
    ///   所以必须改成"四邻有没有基地格"。
    /// </summary>
    public bool IsAdjacentToCore(Vector2Int cell)
    {
        // 本身就在基地里：不算"贴着"（那是"在内部"，敌人进不来）
        if (IsCoreCell(cell)) return false;

        // 检查四邻
        if (IsCoreCell(cell + Vector2Int.up)) return true;
        if (IsCoreCell(cell + Vector2Int.down)) return true;
        if (IsCoreCell(cell + Vector2Int.left)) return true;
        if (IsCoreCell(cell + Vector2Int.right)) return true;

        return false;
    }

    // ===== 生命周期 =====

    /// <summary>
    /// 解析"基地中心格"：如果 Inspector 里没指定（负值），就取地图正中心。
    ///
    /// 【为什么要有这个方法，而不是直接在 Start 里算】
    ///   编辑器工具（比如基地定位框的 Gizmos）也需要知道中心格在哪，
    ///   但 **Start() 在编辑器模式下不执行** —— 那时 coreGrid 还是 (-1, -1)，
    ///   算出来的世界坐标在地图外，画出来的东西在屏幕外看不到 ✗
    ///   把算法抽出来，让编辑器和运行时共用同一份逻辑，就不会不一致 ✓
    /// </summary>
    public Vector2Int ResolveCoreGrid()
    {
        if (grid == null) grid = FindObjectOfType<GridManager>();
        if (grid == null) return coreGrid;

        if (coreGrid.x < 0 || coreGrid.y < 0)
        {
            return new Vector2Int((grid.Width - 1) / 2, (grid.Height - 1) / 2);
        }

        return coreGrid;
    }

    void Start()
    {
        if (grid == null) grid = FindObjectOfType<GridManager>();

        // 未手动指定：自动取地图正中心（和 ResolveCoreGrid 用同一套算法）
        coreGrid = ResolveCoreGrid();

        BuildBaseCells();
        currentHp = maxHp;

        if (viewRoot == null)
        {
            var go = new GameObject("CoreRoot");
            go.transform.SetParent(transform, false);
            viewRoot = go.transform;
        }

        BuildVisual();

        mpb = new MaterialPropertyBlock();
        if (view != null) baseScale = view.transform.localScale;
    }

    /// <summary>
    /// 计算基地占用的 9 格 + 外圈的 12 个可进攻格。
    /// 只算一次（Start 里调用），之后所有查询都是 O(1) / O(n) 读现成的表。
    /// </summary>
    void BuildBaseCells()
    {
        occupiedCells.Clear();
        occupiedSet.Clear();
        attackableCells.Clear();

        int size = BaseSize;
        int half = size / 2;   // 3 → 1，即中心格 ±1

        // ① 基地本体：以 coreGrid 为中心的 size×size 方块
        for (int dx = -half; dx <= half; dx++)
        {
            for (int dy = -half; dy <= half; dy++)
            {
                Vector2Int c = new Vector2Int(coreGrid.x + dx, coreGrid.y + dy);
                if (!grid.IsInside(c)) continue;   // 基地贴地图边时的保护

                occupiedCells.Add(c);
                occupiedSet.Add(c);
            }
        }

        // ② 外圈可进攻格：基地外扩一圈的所有格子（去掉基地本体）
        //    3×3 时：5×5 的外框 = 25 - 9 = 16 格
        //    但四角在斜向，敌人只能走四邻，所以四角实际打不到核心 ——
        //    这里仍然全部收集，让敌人有更多"目标方向"可选（它们会先走到那儿再贴边）。
        for (int dx = -half - 1; dx <= half + 1; dx++)
        {
            for (int dy = -half - 1; dy <= half + 1; dy++)
            {
                Vector2Int c = new Vector2Int(coreGrid.x + dx, coreGrid.y + dy);
                if (!grid.IsInside(c)) continue;
                if (occupiedSet.Contains(c)) continue;   // 基地本体不算

                attackableCells.Add(c);
            }
        }
    }

    /// <summary>生成基地视觉：中心主核心 + 外圈装饰建筑。</summary>
    void BuildVisual()
    {
        // ===== 优先：用户手动摆好的基地 =====
        // 如果配了 manualViewRoot，就**完全不生成任何东西**，
        // 只把它的所有渲染器收集起来（受击闪红 / 低血脉冲要作用到它们）。
        if (manualViewRoot != null)
        {
            view = manualViewRoot.gameObject;
            viewRenderers = manualViewRoot.GetComponentsInChildren<Renderer>();
            baseScale = manualViewRoot.localScale;

            if (viewRenderers.Length == 0)
            {
                Debug.LogWarning("【核心】Manual View Root 已配置，但它下面没有任何渲染器 —— " +
                                 "受击闪红和低血脉冲不会有视觉效果。");
            }
            return;
        }

        // ===== 兜底：自动生成 =====
        if (viewRoot == null) return;

        // 清掉旧视觉（重复 Start 时防止叠加）
        for (int i = viewRoot.childCount - 1; i >= 0; i--)
        {
            Destroy(viewRoot.GetChild(i).gameObject);
        }

        var rendererList = new List<Renderer>();

        // ① 中心主视觉
        if (coreViewPrefab != null)
        {
            view = Instantiate(coreViewPrefab, viewRoot);
            view.name = "CoreCenter";
            view.transform.position = grid.GridToWorld(coreGrid) + Vector3.up * 0.5f;

            // 主视觉稍微放大，让它成为视觉焦点
            float cellSize = grid.CellSize;
            view.transform.localScale = view.transform.localScale * (cellSize * 1.2f);

            rendererList.AddRange(view.GetComponentsInChildren<Renderer>());
        }

        // ② 外圈装饰建筑：让基地看起来像"一片设施"而不是"一个球"
        if (edgeDecorPrefabs != null && edgeDecorPrefabs.Length > 0 && decorPerCell > 0)
        {
            float cellSize = grid.CellSize;

            for (int i = 0; i < occupiedCells.Count; i++)
            {
                Vector2Int cell = occupiedCells[i];
                if (cell == coreGrid) continue;   // 中心格已经有主视觉了

                for (int n = 0; n < decorPerCell; n++)
                {
                    GameObject prefab = edgeDecorPrefabs[Random.Range(0, edgeDecorPrefabs.Length)];
                    if (prefab == null) continue;

                    GameObject deco = Instantiate(prefab, viewRoot);
                    deco.name = $"BaseDecor_{cell.x}_{cell.y}_{n}";

                    // 位置：格心 + 随机小偏移（避免整齐得像"阵列"，更像"建筑群"）
                    Vector3 center = grid.GridToWorld(cell);
                    float jitter = cellSize * 0.18f;
                    deco.transform.position = new Vector3(
                        center.x + Random.Range(-jitter, jitter),
                        0f,
                        center.z + Random.Range(-jitter, jitter));

                    // 随机朝向 + 统一缩放
                    deco.transform.rotation = Quaternion.Euler(0f, Random.Range(0f, 360f), 0f);
                    deco.transform.localScale = Vector3.one * (cellSize * decorScale);

                    rendererList.AddRange(deco.GetComponentsInChildren<Renderer>());
                }
            }
        }

        viewRenderers = rendererList.ToArray();
    }

    void Update()
    {
        UpdateHitFlash();
        UpdateRegen();
        UpdateDangerPulse();
    }

    /// <summary>
    /// 低血危险脉冲：血量低于阈值时，基地像心脏一样缓慢放大缩小。
    /// 【要点】每帧从 baseScale 重算，不能累加（否则指数膨胀）。
    /// </summary>
    void UpdateDangerPulse()
    {
        if (view == null) return;

        bool danger = currentHp > 0 && maxHp > 0 && (float)currentHp / maxHp <= dangerThreshold;

        if (!danger)
        {
            if (dangerPulsing)
            {
                // 恢复原状：清掉颜色覆盖，回到模型原本的颜色
                if (viewRenderers != null)
                {
                    for (int i = 0; i < viewRenderers.Length; i++)
                    {
                        if (viewRenderers[i] != null) viewRenderers[i].SetPropertyBlock(null);
                    }
                }
                dangerPulsing = false;
            }
            return;
        }

        dangerPulsing = true;

        // 【已删除：缩放脉冲】
        //
        //   原来的做法是 view.transform.localScale = baseScale * k，
        //   低血时让整片基地"像心脏一样放大缩小"。
        //   但玩家反馈"基地会上下乱跳，甚至跳到地图下面" —— 原因是：
        //     · view 是你手动拼的 BaseVisual，它的**轴心不一定在基地中心**
        //     · 缩放是"以轴心为中心"进行的，轴心偏了 → 每个子物体都会被
        //       "推离轴心"，偏移量 = 距离 × (k - 1)
        //     · 而且模型的 y 轴（高度）也会被一起缩放 → 看起来就是"上下跳"✗
        //   所以缩放方案对"手动拼接的视觉根节点"根本不适用，直接去掉。
        //   颜色预警（下面这段）不受轴心影响，是安全的 ✓
        //
        //   如果以后想恢复缩放脉冲，前提是把所有模型的父节点轴心
        //   精确对齐到基地中心，并且模型本身不能在 y 轴上有偏移。

        // 脉冲波形：sin 在 -1~1 之间循环，用它的"正半周"做"心脏跳动"的节奏
        float wave = Mathf.Sin(Time.time * dangerPulseSpeed * Mathf.PI * 2f);

        // 【低血发光预警】整片基地"呼吸式泛红"。
        //
        // 为什么用颜色而不是缩放：
        //   颜色变化不依赖轴心，无论模型怎么摆都不会移位 ✓
        //   而且红色是**余光就能察觉**的信号，比尺寸变化有效得多 ✓
        //
        // 怎么算：把 hitFlashColor（红）按 0~1 的强度混进去。
        //   用 wave 的"正半周"而不是完整正弦 —— 这样是"脉冲式泛红"，
        //   不是"一直红着"，更像"心脏在跳" ✓
        if (dangerGlow && viewRenderers != null && mpb != null)
        {
            float glow = Mathf.Clamp01(wave * 0.5f + 0.5f);   // 0~1
            glow *= dangerGlowStrength;

            mpb.Clear();
            for (int i = 0; i < ColorPropertyIds.Length; i++)
            {
                // 混色：白 → 红，按 glow 强度插值。
                // 用白色做基底（而不是直接设纯红）是为了保留模型的明暗细节 ——
                // 直接设纯红会把整个基地拍成一片纯色，看不出结构 ✗
                mpb.SetColor(ColorPropertyIds[i], Color.Lerp(Color.white, hitFlashColor, glow));
            }

            for (int i = 0; i < viewRenderers.Length; i++)
            {
                if (viewRenderers[i] != null) viewRenderers[i].SetPropertyBlock(mpb);
            }
        }
    }

    /// <summary>核心回血（详见字段注释的数值原则）。</summary>
    void UpdateRegen()
    {
        if (currentHp <= 0 || currentHp >= maxHp)
        {
            regenTimer = 0f;
            return;
        }

        if (regenInterval <= 0f) return;

        if (Time.time - lastHitTime < regenDelayAfterHit)
        {
            regenTimer = 0f;
            return;
        }

        regenTimer += Time.deltaTime;
        if (regenTimer < regenInterval) return;

        regenTimer = 0f;
        currentHp = Mathf.Min(maxHp, currentHp + regenAmount);
    }

    /// <summary>核心受到伤害。返回是否因此被摧毁。</summary>
    public bool TakeDamage(int amount)
    {
        if (currentHp <= 0) return false;

        currentHp = Mathf.Max(0, currentHp - amount);

        lastHitTime = Time.time;
        FlashOnHit();

        AudioManager.Instance?.PlayCoreHit();
        FollowCamera.RequestShake(hitShakeStrength);

        // 让中心的能量核也闪一下（它用的是自己的 shader，走另一条路径）
        if (energyCore != null) energyCore.TriggerFlash();

        return currentHp <= 0;
    }

    /// <summary>被啃到时整片基地闪红（遍历所有渲染器，不只是中心）。</summary>
    void FlashOnHit()
    {
        if (viewRenderers == null || mpb == null) return;

        hitFlashTimer = hitFlashDuration;

        mpb.Clear();

        // 三个属性名都设一遍：不同来源的模型用不同 shader（见 ColorPropertyIds 的注释）
        for (int i = 0; i < ColorPropertyIds.Length; i++)
        {
            mpb.SetColor(ColorPropertyIds[i], hitFlashColor);
        }

        for (int i = 0; i < viewRenderers.Length; i++)
        {
            if (viewRenderers[i] != null) viewRenderers[i].SetPropertyBlock(mpb);
        }
    }

    /// <summary>推进闪红计时；闪完恢复原色。</summary>
    void UpdateHitFlash()
    {
        if (hitFlashTimer <= 0f) return;

        hitFlashTimer -= Time.deltaTime;
        if (hitFlashTimer > 0f) return;

        hitFlashTimer = 0f;

        if (viewRenderers == null) return;
        for (int i = 0; i < viewRenderers.Length; i++)
        {
            if (viewRenderers[i] != null) viewRenderers[i].SetPropertyBlock(null);
        }
    }
}
