using UnityEngine;

/// <summary>
/// 对象池标记：由 SimplePool 自动挂到每一个"从池里出来"的实例上。
/// 它只记两件事：
///   1. PoolKey —— 我属于哪个池（= 模板的 InstanceID）；
///   2. InPool  —— 我现在是不是已经在池里。
///
/// 【为什么需要这个标记】
///   Release(实例) 调用时只拿到一个 GameObject。有了标记，池就能自己找回"它是从哪个池来的"，
///   调用方不需要记住这一点；同时 InPool 能防止同一个对象被重复回收
///   （重复入池会让它被取出两次，两个使用方同时改它，出现"子弹刚发射就自己飞回去"这类诡异 bug）。
///
/// 【为什么单独一个文件】
///   Unity 要求 MonoBehaviour 的类名与文件名一致：只有同名文件里的那个类才会被当作脚本资源，
///   可以被 AddComponent / 序列化引用。多写一个类放同一个文件里是行不通的。
/// </summary>
public class PooledObject : MonoBehaviour
{
    /// <summary>所属池的 key（= 模板的 InstanceID），由 SimplePool 写入。</summary>
    public int PoolKey;

    /// <summary>是否已经在池中（true 表示已回收，仍在场上使用说明逻辑有 bug）。</summary>
    public bool InPool;
}
