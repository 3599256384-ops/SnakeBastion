using UnityEngine;

/* =====================================================================
 * 炮塔子弹 TurretProjectile
 * ---------------------------------------------------------------------
 * 【本版改成"自由飞行"】（玩家要求：炮塔跟随鼠标瞄准，手动开火）
 *   旧行为：追踪某个敌人，命中才结算，目标没了就自己回收。
 *   新行为：
 *     · 发射时只给一个**方向**，不再绑定敌人
 *     · 直线飞行，不追踪 —— 所以"瞄准"才有意义（打偏就是真打偏了）✓
 *     · 命中任意敌人 → 结算伤害 + 消失
 *     · 飞出地图边缘 → 自动消失
 *     · 超过存活上限 → 兜底消失（防极端情况）
 *
 * 【为什么不再追踪】
 *   追踪子弹会让"瞄准"失去意义 —— 玩家怎么瞄都能中，鼠标操作就白设计了 ✗
 *   自由飞行 + 手动开火 = 真正的"射击手感"，打空是玩家自己的责任 ✓
 *
 * 【为什么用"地图边界"判断而不是"飞出相机视野"】
 *   相机视野会随拖动/缩放变化，同一颗子弹可能看起来"还在屏幕内"却已经飞远了。
 *   地图边界是固定的事实，和玩法一致：子弹离开战场就该消失 ✓
 *
 * 【池化对象的三条铁律（本项目 §6.3）】
 *   1. 取出来必须先重置状态 —— 见 Launch()，所有字段都在这里重设；
 *   2. 用完必须还给池 —— 绝不 Destroy；
 *   3. 回收后不要再碰它 —— 下一发可能立刻复用它。
 * ===================================================================== */
public class TurretProjectile : MonoBehaviour
{
    [Header("命中判定")]
    // 靠到这么近就算命中（避免高速移动时"穿过去"检测不到）
    // 【为什么按速度动态放大】子弹速度 9~20 时，一帧移动 0.15~0.33 单位，
    //   固定的 0.25 半径在高速下会漏判（子弹从敌人一侧跳到另一侧）✗
    //   所以实际判定半径 = max(hitDistance, speed * dt * 0.6)
    [SerializeField] float hitDistance = 0.25f;
    // 敌人碰撞半径（和蛇头撞敌人用的是同一个数量级）
    [SerializeField] float enemyRadius = 0.35f;

    [Header("边界")]
    // 子弹飞出这个范围就自动回收（世界单位，正方形半边长）
    // 默认 30 = 地图 59 格的一半(29.5) + 一点余量，会由 TurretSystem 在发射时覆盖
    [SerializeField] float mapHalfSize = 30f;

    int damage;         // 命中伤害
    float speed;        // 飞行速度（世界单位/秒）
    Vector3 dir;        // 飞行方向（XZ 平面单位向量）
    float life;         // 已经飞了多久
    float maxLifetime;  // 存活上限：超时兜底回收

    /// <summary>
    /// 发射：由 TurretSystem 在"从池里取出子弹"之后立刻调用。
    /// 所有状态都在这里重置 —— 池化对象是复用的，任何残留状态都会变成诡异 bug。
    /// </summary>
    /// <param name="direction">飞行方向（XZ 平面，内部会 normalize）</param>
    /// <param name="damage">命中伤害</param>
    /// <param name="speed">飞行速度</param>
    /// <param name="maxLifetime">最长存活时间（兜底）</param>
    /// <param name="mapHalf">地图半边长，超出即回收</param>
    public void Launch(Vector3 direction, int damage, float speed, float maxLifetime, float mapHalf)
    {
        this.damage = damage;
        this.speed = speed;
        this.maxLifetime = maxLifetime;
        this.mapHalfSize = mapHalf;

        // Y 轴清零：子弹只在水平面飞，避免仰角导致"打不到地面的敌人"
        dir = new Vector3(direction.x, 0f, direction.z);
        dir = dir.sqrMagnitude > 0.000001f ? dir.normalized : Vector3.forward;

        life = 0f;
    }

    void Update()
    {
        float dt = Time.deltaTime;
        life += dt;

        // ---- ① 前进 ----
        Vector3 delta = dir * (speed * dt);
        transform.position += delta;

        // 让子弹"躺着飞"（长轴沿飞行方向），视觉上像一颗流弹而不是飘着的方块
        if (delta.sqrMagnitude > 0.000001f)
            transform.rotation = Quaternion.LookRotation(dir, Vector3.up);

        // ---- ② 边界回收：飞出地图就消失 ----
        Vector3 p = transform.position;
        if (Mathf.Abs(p.x) > mapHalfSize || Mathf.Abs(p.z) > mapHalfSize)
        {
            SimplePool.Release(gameObject);
            return;
        }

        // ---- ③ 超时兜底（正常情况走不到这里，防御性代码）----
        if (life >= maxLifetime)
        {
            SimplePool.Release(gameObject);
            return;
        }

        // ---- ④ 命中判定 ----
        // 【为什么判定半径要随速度放大】见 hitDistance 字段的注释。
        //   高速子弹一帧走很远，固定半径会漏判。
        float effective = Mathf.Max(hitDistance, speed * dt * 0.6f);
        float reach = effective + enemyRadius;

        EnemyAI hit = FindHitEnemy(p, reach);
        if (hit == null) return;

        // ===== 【必须保证子弹无论如何都被回收】（打包后"一枪死"的根因）=====
        // 【踩过的坑】旧代码是顺序执行：
        //     bool killed = hit.TakeDamage(damage);   ← 如果这里抛异常…
        //     ... 音效 ...
        //     SimplePool.Release(gameObject);          ← …这一行就永远不执行 ✗
        //   打包版里 EnemyAI.FlashOnHit() 因为拿不到 shader 会抛 ArgumentNullException，
        //   于是子弹留在原地、下一帧又判定"命中同一只敌人"、又扣一次血 →
        //   8 帧（0.13 秒）内把 8 血打光 → 玩家看到的就是"一枪秒杀" ✗
        //
        // 【修法】把"扣血"放进 try，"回收"放进 finally。
        //   无论伤害结算成不成功，这颗子弹都必须归还池子，绝不能留在场上重复命中 ✓
        bool killed = false;
        try
        {
            killed = hit.TakeDamage(damage);
        }
        catch (System.Exception ex)
        {
            // 【为什么只 Warning】伤害结算失败是"表现层问题"，
            //   不该让整个游戏停下来；但必须留日志方便排查 ✓
            Debug.LogWarning($"【子弹】结算伤害时出错（子弹已回收）：{ex.Message}");
        }
        finally
        {
            SimplePool.Release(gameObject);
        }

        if (killed) AudioManager.Instance?.PlayEnemyDeath();
        else AudioManager.Instance?.PlayHit();
    }

    /// <summary>
    /// 找出子弹当前位置附近最近的敌人。
    ///
    /// 【为什么取"最近"而不是"第一个命中"】
    ///   子弹可能同时挨着两只敌人（挤在一起时），打最近的那只更符合直觉，
    ///   也避免"总是打到列表里排在前面的那只"这种怪异行为 ✓
    /// </summary>
    static EnemyAI FindHitEnemy(Vector3 pos, float reach)
    {
        float sqr = reach * reach;
        EnemyAI best = null;
        float bestSqr = float.MaxValue;

        var all = EnemyAI.Active;
        for (int i = 0; i < all.Count; i++)
        {
            EnemyAI e = all[i];
            if (e == null || e.IsDead) continue;

            Vector3 ep = e.transform.position;
            float dx = ep.x - pos.x;
            float dz = ep.z - pos.z;
            float d2 = dx * dx + dz * dz;

            if (d2 > sqr) continue;
            if (d2 >= bestSqr) continue;

            bestSqr = d2;
            best = e;
        }
        return best;
    }
}
