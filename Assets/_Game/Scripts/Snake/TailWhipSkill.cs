using System.Collections.Generic;
using UnityEngine;

/* =====================================================================
 * 【逆鳞·千军扫】甩尾技能 TailWhipSkill
 * ---------------------------------------------------------------------
 * 技能名「逆鳞·千军扫」：
 *   "逆鳞" = 龙的鳞片，触之必怒；"千军扫" = 一扫扫倒千军。
 *   名字霸气，也和"整条身体横扫一圈"的动作对得上 ✓
 * ---------------------------------------------------------------------
 * 按 Q（或点右下角技能卡片）释放：蛇身原地快速横扫 4 下，
 * 扫到身体条带上的敌人 → 每扫中一次造成伤害 + 击飞，共 4 下。
 * 消耗 5 点防守能量。
 *
 * 【为什么做成独立组件，而不是塞进 SnakeController】
 *   ① SnakeController 已经 2600 多行，再塞技能会越来越难维护
 *   ② 技能是"可扩展"的：以后加冲刺斩、毒雾…每个技能一个组件，互不干扰 ✓
 *   ③ 蛇本身的移动/跟随逻辑一行都不用改，风险最低
 *
 * 【扫摆动画怎么做的】
 *   不改蛇的实际朝向（那会影响移动和身体跟随），而是改**身体的位置**：
 *     · 技能期间，每个节点绕蛇头旋转 (节序号 × perNodeBendDeg) 度
 *     · 角度沿身体递增 → 整条身体弯成一条**连续的弧**，和蛇转弯时一模一样 ✓
 *     · 摆动方向每拍反转 → 左右左右甩 4 下
 *   位置弯了之后，朝向由 SnakeController 的"中心差分"自动算出正确切线 ✓
 *   （上一版错在"只转每节的 rotation、位置不动"→ 每节原地扭，像手风琴 ✗）
 *
 * 【判定：以视觉为准 —— 沿蛇身逐节检测】
 *   不再用"大扇形"，因为扇形会覆盖蛇身根本扫不到的空白区域，
 *   导致"敌人站在蛇旁边的空地上也被打飞" ✗（玩家反馈的核心问题）
 *
 *   现在遍历每一节的**当前显示位置**（含甩尾弯曲），
 *   敌人只要落在某一节"身体粗细"范围内就算被扫中 ✓
 *   判定区域 = 蛇身实际扫过的那个"条带"，和眼睛看到的一模一样。
 *
 *   【判定半径】max(节距/2, bodyHitRadius)
 *     取 max 保证相邻两节的判定圆一定重叠，
 *     否则长蛇会出现"一节一节断开的圆"，从缝里走过去不算命中 ✗
 *
 *   每拍结算一次：条带内的敌人 → 掉 1 血 + 被沿"蛇头 → 敌人"方向推飞
 * ===================================================================== */
public class TailWhipSkill : MonoBehaviour
{
    [Header("依赖")]
    [SerializeField] SnakeController snake;
    [SerializeField] EnergyManager energy;

    [Header("消耗")]
    [Tooltip("释放一次「逆鳞·千军扫」消耗多少防守能量。")]
    [SerializeField] int energyCost = 5;

    [Header("判定（以视觉为准）")]
    // 【这两个旧参数已废弃】
    //   sweepAngle（扇形张角）和 radiusMargin（扇形半径余量）不再使用 ——
    //   它们描述的"大扇形"会覆盖蛇身根本扫不到的空白区域，导致
    //   "敌人站在蛇旁边的空地上也被打飞" ✗（玩家反馈的核心问题）
    //
    // 【现在改成沿蛇身逐节检测】判定 = 蛇身实际扫过的那个"条带"，
    //   和玩家眼睛看到的一模一样 ✓
    //
    // 【这条参数控制判定带的粗细】
    //   实际判定半径 = max(节距/2, bodyHitRadius)
    //   取 max 是为了保证相邻两节的判定圆一定重叠（否则会出现"从缝里走过去不算命中"）
    //   0.7 格 ≈ 蛇身粗细 + 一点点容错，视觉上"贴着身体"比较自然
    [Tooltip("判定带的粗细（世界单位，1 格 = 1 单位）。\n" +
             "敌人只要离蛇身某一节小于这个距离就算被扫中。\n" +
             "调小 = 判定更贴视觉但可能漏判；调大 = 更容易命中。\n" +
             "建议 0.5~0.9，不要低于 0.6（否则相邻节判定圆不重叠，会漏）。")]
    [SerializeField] float bodyHitRadius = 0.7f;

    [Header("扫摆节奏")]
    [Tooltip("一共甩几下。每一下都会结算一次伤害 + 击飞。")]
    [SerializeField] int sweepCount = 4;
    [Tooltip("每一下用时（秒）。越小甩得越快。0.28 ≈ 有分量但不拖沓。")]
    [SerializeField] float sweepDuration = 0.28f;
    [Tooltip("每一下对命中的敌人造成多少伤害。")]
    [SerializeField] int damagePerHit = 1;

    [Header("弯曲幅度")]
    // ===== 【Per Node Bend Deg 是什么】=====
    // 它是"**每一节**比前一节额外多弯多少度"。
    // 不是整条蛇统一转多少度，而是**逐节累加**的：
    //
    //   第 0 节（蛇头）：转 0 × 8° =  0°
    //   第 1 节：      转 1 × 8° =  8°
    //   第 2 节：      转 2 × 8° = 16°
    //   ...
    //   第 8 节（蛇尾）：转 8 × 8° = 64°
    //
    // 所以"尾巴相对蛇头总共偏了多少度" = 这个值 × (节数 - 1)：
    //    5 节  × 8° =  32°   → 轻微弯曲
    //   10 节  × 8° =  72°   → 明显的弧（当前效果）
    //   15 节  × 8° = 112°   → 大弯
    //   20 节  × 8° = 152°   → 几乎卷成半圈
    //
    // 【为什么会这样算】为了让整条身体弯成一条**连续的弧**，而不是每节扭一下。
    //   每节只转一点点，但因为逐节累加，尾巴就甩出去很远 ——
    //   这和真实的蛇/鞭子弯曲完全一致 ✓
    //
    // 【调参建议】
    //   · 觉得甩得太夸张（尤其蛇很长时）→ 调到 4~5
    //   · 觉得几乎看不出在甩            → 调到 10~12
    //   · ⚠️ 蛇越长这个值要越小，否则会卷成圈
    [Tooltip("每一节比前一节多弯多少度（逐节累加）。\n" +
             "尾巴总偏角 = 本值 × (节数-1)。\n" +
             "例：10 节蛇 × 8° = 尾巴偏 72°。\n" +
             "蛇越长越要调小，否则会卷成圈。")]
    [SerializeField] float perNodeBendDeg = 8f;

    [Header("击飞")]
    [Tooltip("被扫中的敌人沿\"蛇头→敌人\"方向被推开多少世界单位（1 格 = 1 单位）。")]
    [SerializeField] float knockbackDistance = 2.2f;
    [Tooltip("推飞用时（秒）。越小飞得越快、越像被打飞。")]
    [SerializeField] float knockbackDuration = 0.35f;

    [Header("表现")]
    [SerializeField] Color whipVFXColor = new Color(0.6f, 0.9f, 1f, 1f);
    [SerializeField] int whipVFXCount = 16;

    // ---- 运行时 ----
    float whipTimer;          // >0 表示技能进行中
    float whipTotal;
    int lastHitIndex;         // 上一次结算到第几拍，用来检测"是否跨到下一拍"
    // 找敌人用的复用缓冲区（避免每次扫击都 new List 制造 GC）
    readonly List<EnemyAI> hitBuffer = new List<EnemyAI>();

    public bool IsWhipActive => whipTimer > 0f;

    /// <summary>当前扫摆的偏航角（度），供 SnakeController 叠加到视觉模型上。</summary>
    public float CurrentYawOffset { get; private set; }

    void Start()
    {
        if (snake == null) snake = FindObjectOfType<SnakeController>();
        if (energy == null) energy = FindObjectOfType<EnergyManager>();
    }

    void Update()
    {
        // 读输入：Q 释放（只在没在放技能时响应）
        if (Input.GetKeyDown(KeyCode.Q) && whipTimer <= 0f)
            TryCast();

        if (whipTimer <= 0f) return;

        TickWhip();
    }

    /// <summary>尝试释放「逆鳞·千军扫」。能量不足会播错误音。</summary>
    public void TryCast()
    {
        if (snake == null || energy == null) return;
        if (whipTimer > 0f) return;   // 正在放：忽略连按

        int cost = Mathf.Max(1, energyCost);
        if (!energy.TrySpend(cost))
        {
            AudioManager.Instance?.PlayError();
            Debug.Log($"能量不足，无法施放「逆鳞·千军扫」（需要 {cost}，当前 {energy.DefenseEnergy}）");
            return;
        }

        whipTotal = Mathf.Max(0.05f, sweepDuration * sweepCount);
        whipTimer = whipTotal;
        lastHitIndex = -1;   // -1 = 还没结算过任何一拍

        AudioManager.Instance?.PlayDash();   // 复用冲刺音做"甩"的声音
        Debug.Log($"「逆鳞·千军扫」！{sweepCount} 下，每下 {damagePerHit} 伤害，击飞 {knockbackDistance} 米");
    }

    /// <summary>推进扫摆动画 + 在每一拍结算伤害。</summary>
    void TickWhip()
    {
        whipTimer -= Time.deltaTime;

        float elapsed = whipTotal - whipTimer;
        float perSweep = Mathf.Max(0.01f, sweepDuration);

        // 当前是第几下（0 起）
        int index = Mathf.Clamp(Mathf.FloorToInt(elapsed / perSweep), 0, sweepCount - 1);
        // 这一拍内的进度 0→1
        float local = Mathf.Clamp01((elapsed - index * perSweep) / perSweep);

        // ---- 扫摆角度（每节累加量）----
        // 【设计】每一下 = 身体从一侧弯到另一侧，相邻两下方向相反，
        //   连起来就是"左右左右"来回甩 4 下 ✓
        //
        // 【注意 CurrentYawOffset 的含义】
        //   它现在表示"**每节**额外旋转的角度"（不是整条蛇统一角度）。
        //   SnakeController.DisplayPosOf 会算：第 i 节转 (i × CurrentYawOffset) 度，
        //   所以尾巴相对头会偏 (节数 × CurrentYawOffset) 度 —— 整条身体弯成弧 ✓
        //
        // 【为什么用 (1-cos)/2 缓动】0→1→0 的曲线两端慢、中间快，
        //   像鞭子"先蓄力、再甩出去、最后收住"，比线性自然 ✓
        float eased = (1f - Mathf.Cos(local * Mathf.PI)) * 0.5f;

        float dir = (index % 2 == 0) ? 1f : -1f;
        // 从 -perNode 弯到 +perNode（相邻两下反向）
        CurrentYawOffset = Mathf.Lerp(-dir * perNodeBendDeg, dir * perNodeBendDeg, eased);

        // ---- 每拍结算一次 ----
        // 【踩过的坑：用 local >= 0.85f 判断会漏拍】
        //   低帧率时（比如每帧 0.033 秒、每拍 0.22 秒），local 可能从 0.80 直接跳到 1.05
        //   （已进入下一拍）→ 永远碰不到 0.85~1.0 这个窗口 → 这一下白甩了 ✗
        //   【修法】改用"拍号是否推进了"来判断：index 比 lastHitIndex 大就说明
        //   跨过了一拍的边界，立刻结算那一拍。无论帧率高低都不会漏 ✓
        if (index > lastHitIndex)
        {
            // 可能一次跨了多拍（极低帧率）：把跳过的每一拍都补结算
            for (int s = lastHitIndex + 1; s <= index; s++)
            {
                SweepOnce(s);
            }
            lastHitIndex = index;
        }

        if (whipTimer <= 0f)
        {
            // 收尾：最后一拍可能还没结算（技能在最后一拍中途结束）
            if (lastHitIndex < sweepCount - 1)
            {
                SweepOnce(sweepCount - 1);
                lastHitIndex = sweepCount - 1;
            }

            whipTimer = 0f;
            CurrentYawOffset = 0f;   // 收尾归零，避免模型歪着
        }
    }

    /// <summary>
    /// 结算一次扫击。
    ///
    /// 【本版改成"沿蛇身逐节检测"】（玩家要求：一切以视觉为准）
    ///
    /// 【上一版错在哪】用一个大扇形（半径 = 蛇身长度、张角 150°）判定。
    ///   那个扇形会覆盖蛇身根本扫不到的空白区域 →
    ///   玩家看到"敌人站在蛇旁边的空地上也被打飞了" ✗
    ///
    /// 【现在的做法】贴着蛇身逐节找：
    ///   遍历每一节的**当前显示位置**（已含甩尾弯曲），
    ///   敌人只要落在某一节的"身体粗细 + 一点容错"范围内，就算被扫中 ✓
    ///   于是判定区域 = 蛇身实际扫过的那个"条带"，
    ///   和玩家眼睛看到的一模一样 ✓
    ///
    /// 【为什么用"逐节圆检测"而不是"线段检测"】
    ///   相邻两节间距 1.2 格，圆半径 0.7 时圆心间会有缝（0.7+0.7=1.4 > 1.2 其实已重叠）。
    ///   这里取 max(节距/2, 身体半径) 保证相邻圆一定重叠，
    ///   整条身体像一根连续的"胶囊"，不会漏判 ✓
    /// </summary>
    void SweepOnce(int index)
    {
        if (snake == null) return;

        var nodes = snake.Nodes;
        int count = nodes.Count;
        if (count == 0) return;

        // 【判定半径】蛇身"粗细" + 容错。
        //   身体半径这么算：节距的一半是硬下限（保证相邻节判定圆重叠），
        //   否则长蛇的判定会出现"一节一节断开的圆"，从缝里走过去就不算命中 ✗
        float bodyHalf = snake.BodySpacing * 0.5f;
        float hitRadius = Mathf.Max(bodyHalf, bodyHitRadius);

        hitBuffer.Clear();

        var all = EnemyAI.Active;
        for (int ei = 0; ei < all.Count; ei++)
        {
            EnemyAI e = all[ei];
            if (e == null || e.IsDead) continue;

            Vector3 ep = e.transform.position;
            ep.y = 0f;

            // 逐节判断：离任意一节足够近就算被扫中
            bool hit = false;
            for (int ni = 0; ni < count; ni++)
            {
                Vector3 np = snake.NodeDisplayWorldPos(ni);
                np.y = 0f;

                float dx = np.x - ep.x;
                float dz = np.z - ep.z;
                if (dx * dx + dz * dz <= hitRadius * hitRadius)
                {
                    hit = true;
                    break;   // 命中一次就够了，不用继续查后面的节
                }
            }

            if (hit) hitBuffer.Add(e);
        }

        if (hitBuffer.Count == 0) return;

        Vector3 origin = snake.HeadViewWorldPos;

        for (int i = 0; i < hitBuffer.Count; i++)
        {
            EnemyAI e = hitBuffer[i];
            if (e == null || e.IsDead) continue;

            // 伤害（TakeDamage 内部会闪红 / 死亡回收）
            e.TakeDamage(damagePerHit);

            // 击飞：沿"蛇头 → 敌人"方向推开
            Vector3 push = e.transform.position - origin;
            push.y = 0f;
            if (push.sqrMagnitude > 0.0001f)
                e.ApplyKnockback(push.normalized, knockbackDistance, knockbackDuration);

            // 粒子：在敌人身上炸一下
            VFXBurst.Play(e.transform.position + Vector3.up * 0.35f,
                          whipVFXColor, whipVFXCount);
        }

        AudioManager.Instance?.PlayHit();
    }
}
