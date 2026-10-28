using UnityEngine;

/* =====================================================================
 * 炮塔子弹 TurretProjectile
 * ---------------------------------------------------------------------
 * 行为：从炮塔飞向目标敌人，命中时结算伤害，然后回收到对象池。
 *
 * 【为什么改成"飞行的子弹"而不是即时命中（hitscan）】
 *   即时命中在画面上什么都没发生（原来只有一条 Debug.DrawLine，还只在 Scene 视图可见），
 *   玩家根本判断不出"炮塔到底有没有在打"。
 *   子弹是**看得见的因果链**：从炮塔飞出去 → 打到敌人 → 敌人闪白/消失。
 *   代价是伤害延后了一个飞行时间（约 0.1~0.3 秒），这在塔防里是正常观感。
 *
 * 【为什么做成"追踪"而不是"朝开火瞬间的位置直线飞"】
 *   目标会移动，直线飞行容易打空，打空之后还得设计"子弹怎么办"。
 *   追踪（每帧朝目标当前位置修正方向）在 MVP 阶段最可靠。
 *   以后要做"预判提前量/散射/溅射"，改这个类的 Update 即可。
 *
 * 【池化对象的三条铁律（本项目 §6.3）】
 *   1. 取出来必须先重置状态 —— 见 Launch()，所有字段都在这里重设；
 *   2. 用完必须还给池 —— 见 Release 调用点，绝不 Destroy；
 *   3. 回收后不要再碰它 —— 因为下一发可能立刻复用它，你手里的引用已经"不是你的了"。
 * ===================================================================== */
public class TurretProjectile : MonoBehaviour
{
    [SerializeField] float hitDistance = 0.25f; // 靠到这么近就算命中（避免在目标附近来回微调、永远判不到）

    EnemyAI target;     // 目标敌人（发射时由 TurretSystem 指定）
    int damage;         // 命中伤害
    float speed;        // 飞行速度（世界单位/秒），由发射方给，方便不同炮塔用不同弹速
    float life;         // 已经飞了多久
    float maxLifetime;  // 存活上限：超时就回收，防止目标消失后子弹永远留在场上

    /// <summary>
    /// 发射：由 TurretSystem 在"从池里取出子弹"之后立刻调用。
    /// 所有状态都在这里重置 —— 池化对象是复用的，任何残留状态都会变成
    /// "刚发射子弹就自己飞回去了"这类诡异 bug（这正是 §6.3 说的"取出要重置状态"）。
    /// </summary>
    public void Launch(EnemyAI target, int damage, float speed, float maxLifetime)
    {
        this.target = target;
        this.damage = damage;
        this.speed = speed;
        this.maxLifetime = maxLifetime;

        life = 0f;
    }

    void Update()
    {
        life += Time.deltaTime;

        // 目标已经没了（被打死 / 被池回收 / 被销毁）或飞得太久：直接回收，不再结算伤害
        if (target == null || target.IsDead || life >= maxLifetime)
        {
            SimplePool.Release(gameObject);
            return;
        }

        Vector3 targetPos = target.transform.position;

        // MoveTowards：匀速朝目标逼近，单帧最多走 speed*dt，自动不会越过目标
        transform.position = Vector3.MoveTowards(transform.position, targetPos, speed * Time.deltaTime);

        // 命中判定：用"走完之后离目标还有多远"，比直接比较坐标相等更稳
        if ((transform.position - targetPos).sqrMagnitude <= hitDistance * hitDistance)
        {
            bool killed = target.TakeDamage(damage); // 伤害在命中这一刻结算（不是开火那一刻）

            // 命中音效；打死了就换成"死亡"音（两声叠着播会糊）
            if (killed) AudioManager.Instance?.PlayEnemyDeath();
            else AudioManager.Instance?.PlayHit();

            SimplePool.Release(gameObject);
        }
    }
}
