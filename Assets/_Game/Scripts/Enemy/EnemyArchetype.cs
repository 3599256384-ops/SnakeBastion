using UnityEngine;

/* =====================================================================
 * 敌人档案 EnemyArchetype（D：破坏者等新兵种）
 * ---------------------------------------------------------------------
 * 一份"兵种配置"：把一只敌人的数值与外观参数打包起来，供 WaveManager 按波次选用。
 *
 * 【为什么用"配置表"而不是"每种敌人做一个预制体"】
 *   预制体解决的是"模型不同"，而兵种差异往往只是**数值 + 一点点外观**（更大、更红、更耐打）。
 *   用一份可在 Inspector 里增删改的配置表，好处是：
 *     - 加新兵种不用做资源、不用改代码，只在配置表里加一行；
 *     - 所有数值集中在一处，调平衡不用到处翻预制体；
 *     - 对象池天然支持：同一份预制体出来的实例复用同一个池（不同预制体各有一个池）。
 *   真需要不同模型时，把 prefab 字段填上即可 —— 两种方式可以混用。
 *
 * 【scale 与 viewHeight 的关系（容易忘）】
 *   体型放大后，敌人的"视觉中心高度"也要跟着放大，否则它会半截埋进地里。
 *   EnemyAI 内部会自动按 scale 换算，不需要在这里单独填高度。
 * ===================================================================== */
[System.Serializable]
public class EnemyArchetype
{
    [Header("标识")]
    public string name = "普通兵"; // 只用于 Inspector 辨认，不参与逻辑

    [Tooltip("可选：专用预制体。留空 = 用 WaveManager 的默认 enemyPrefab，只改数值与外观。")]
    public GameObject prefab;

    [Header("数值")]
    public int maxHp = 5;                    // 血量（炮塔每发 1 点伤害）
    public float moveSpeed = 1.5f;           // 移动速度（格/秒）
    public float biteDamage = 0.5f;          // 每口咬蛇身的伤害
    public float biteInterval = 1.5f;        // 咬蛇身的间隔（秒）
    public int coreDamage = 1;               // 每口啃核心的伤害
    public float coreAttackInterval = 1f;    // 啃核心的间隔（秒）

    [Header("外观")]
    public float scale = 1f;                 // 体型倍数（1 = 预制体原大小）
    // 是否用下面的颜色覆盖敌人的材质颜色。
    // 为什么要有这个开关：不覆盖时走"材质原色"（不写属性块），最省事也不会搞错；
    // 只有确实要染色时才打开，避免把一个默认的白色误覆盖到所有敌人身上。
    public bool overrideColor;
    public Color color = Color.white;        // overrideColor = true 时生效

    /// <summary>
    /// 把这份档案套用到一只敌人身上（由 WaveManager 在生成时调用）。
    /// 抽成方法而不是"调用方逐字段赋值"：以后加字段（比如护甲、抗性）只需要改这里一处。
    /// </summary>
    public void ApplyTo(EnemyAI enemy)
    {
        if (enemy == null) return;

        enemy.Configure(maxHp, moveSpeed, biteDamage, biteInterval,
                        coreDamage, coreAttackInterval, scale, overrideColor, color);
    }
}
