using System.Collections.Generic;
using UnityEngine;

/* =====================================================================
 * 极简对象池 SimplePool（自研，不依赖任何第三方插件 ）
 * ---------------------------------------------------------------------
 * 【为什么需要对象池】
 *   Instantiate / Destroy 一个物体要分配内存、走一遍创建/销毁流程，频繁做会持续制造
 *   GC（掉帧的常见来源）。塔防里"子弹"和"敌人"都是高频生灭的东西，所以它们应该
 *   "用过收回、需要再取"，而不是反复创建销毁。
 *
 * 【用法：三步】
 *   1. 准备一个"模板"物体（例如一颗子弹），把它 SetActive(false) 当模板，不要直接拿它用；
 *   2. 取：SimplePool.Get(template, 位置, 朝向)
 *   3. 还：SimplePool.Release(实例)        ← 内部只做 SetActive(false)，不 Destroy
 *
 * 【本池遵守的约定】
 *   - 回收 = SetActive(false)，绝不 Destroy；
 *   - 取出 = SetActive(true)，并设置好位置朝向；**业务状态由使用方自己重置**
 *     （速度、目标、计时等，见 TurretProjectile.Launch）；
 *   - 静态工具类：不继承 MonoBehaviour、不挂到 GameObject 上，池根节点按需自动创建。
 *
 * 【实现要点】
 *   - 每个模板一个池，用模板的 InstanceID 当 key；
 *   - 复用出来的实例身上会自动挂一个 PooledObject 标记，记住"我属于哪个池、现在在不在池里"——
 *     这样 Release 只给它一个实例就能自己找回所属池，调用方不用记"这是从哪个池拿的"，
 *     也能防止同一个对象被重复回收（重复入池会让它被取两次，状态互相打架）。
 * ===================================================================== */
public static class SimplePool
{
    // key = 模板的 InstanceID；value = 空闲可复用的实例栈（后进先出，优先复用刚还回来的那个）
    static readonly Dictionary<int, Stack<GameObject>> pools = new Dictionary<int, Stack<GameObject>>();

    static Transform poolRoot; // 回收后的实例统一挂到这个父物体下，保持 Hierarchy 干净

    /// <summary>
    /// 预热：提前建好 count 个实例放进池里。
    /// 为什么需要：不预热的话，战斗中"第一次开火"才去 Instantiate，会有一帧的瞬时开销；
    /// 开局一次性建好，之后全程零分配。
    /// </summary>
    public static void Prewarm(GameObject template, int count, Transform parent = null)
    {
        if (template == null || count <= 0) return;

        GetOrCreatePool(template);

        for (int i = 0; i < count; i++)
        {
            GameObject instance = CreateInstance(template, parent);
            Release(instance); // 立刻收回池里备用（Release 会把它 SetActive(false)）
        }
    }

    /// <summary>
    /// 取一个可用实例（池空了就新建一个），摆好位置与朝向并激活后返回。
    /// 注意：**业务状态（速度/目标/计时）必须由调用方在拿到之后自己重置**，
    /// 池只负责"给你一个干净可用的物体"，它不知道你的业务字段有哪些。
    /// parent 传 null 时挂在池根节点下（位置朝向仍按参数设置）。
    /// </summary>
    public static GameObject Get(GameObject template, Vector3 position, Quaternion rotation, Transform parent = null)
    {
        if (template == null)
        {
            Debug.LogWarning("SimplePool.Get：模板为 null，取不到实例。");
            return null;
        }

        Stack<GameObject> pool = GetOrCreatePool(template);

        GameObject instance = null;

        // 池里可能残留"已被外部销毁"的空引用（有人绕过池把对象 Destroy 了），跳过所有已经被销毁的null物体，取到正常的就跳过
        while (pool.Count > 0 && instance == null)
        {
            instance = pool.Pop();
        }

        if (instance == null) instance = CreateInstance(template, parent);
        else instance.transform.SetParent(parent != null ? parent : PoolRoot, false);

        instance.transform.SetPositionAndRotation(position, rotation);
        instance.SetActive(true);

        PooledObject marker = instance.GetComponent<PooledObject>();
        if (marker != null) marker.InPool = false; // 已经取出来了

        return instance;
    }

    /// <summary>
    /// 回收一个实例：SetActive(false) 并挂回池根节点，**不 Destroy**。
    /// 对"已经在池里"的对象重复调用是安全的（直接忽略，不会重复入池）。
    /// </summary>
    public static void Release(GameObject instance)
    {
        if (instance == null) return; // Unity 的 == 会把"已销毁"也判成 null，这里顺带防了这种情况

        PooledObject marker = instance.GetComponent<PooledObject>();
        if (marker == null)
        {
            // 不是通过本池取出来的对象：直接销毁更安全，否则它会永远留在场景里
            Debug.LogWarning($"SimplePool.Release：{instance.name} 不是池对象（没有 PooledObject 标记），已直接销毁。");
            Object.Destroy(instance);
            return;
        }

        if (marker.InPool) return; // 重复回收：忽略

        instance.SetActive(false);
        instance.transform.SetParent(PoolRoot, false);

        marker.InPool = true;

        if (pools.TryGetValue(marker.PoolKey, out Stack<GameObject> pool)) pool.Push(instance);
    }

    /// <summary>某个模板当前还有多少个空闲实例（调试/验收用；不参与玩法逻辑）。</summary>
    public static int CountIdle(GameObject template)
    {
        if (template == null) return 0;

        return pools.TryGetValue(template.GetInstanceID(), out Stack<GameObject> pool) ? pool.Count : 0;
    }

    #region 内部实现

    /// <summary>真正创建一个实例（只在池空时发生），并给它挂上池标记。</summary>
    static GameObject CreateInstance(GameObject template, Transform parent)
    {
        GameObject instance = Object.Instantiate(template, parent != null ? parent : PoolRoot);

        PooledObject marker = instance.GetComponent<PooledObject>();
        if (marker == null) marker = instance.AddComponent<PooledObject>(); // 模板不用自己挂，池自动补

        marker.PoolKey = template.GetInstanceID();
        marker.InPool = false;

        return instance;
    }

    /// <summary>按模板取池，没有就建一个。</summary>
    static Stack<GameObject> GetOrCreatePool(GameObject template)
    {
        int key = template.GetInstanceID();

        if (!pools.TryGetValue(key, out Stack<GameObject> pool))
        {
            pool = new Stack<GameObject>();
            pools[key] = pool;
        }

        return pool;
    }

    /// <summary>
    /// 回收实例的父物体（懒创建）。
    /// 名字带方括号，方便在 Hierarchy 里一眼认出这是池的容器，而不是玩法物体。
    /// </summary>
    static Transform PoolRoot
    {
        get
        {
            // 用 Unity 的 == 判断：场景重载后旧引用会变成"假的 null"，这里能正确重建
            if (poolRoot == null) poolRoot = new GameObject("[ObjectPool]").transform;

            return poolRoot;
        }
    }

    #endregion
}
