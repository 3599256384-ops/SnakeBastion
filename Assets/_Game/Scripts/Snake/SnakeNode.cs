using System;
using UnityEngine;

/// <summary>蛇身节点类型</summary>
public enum SnakeNodeType
{
    Normal, // 普通身体
    Tower   // 炮塔节点
}

/// <summary>
/// 节点在蛇里的"角色"：决定用 头 / 身 / 尾 哪个模型预制体。
/// 【为什么和 SnakeNodeType 分开】type 是玩法类型（普通/炮塔），
///   role 是外形位置（头/身/尾），两者正交：炮塔节点也可以是身段 ✓
/// </summary>
public enum SnakeNodeRole
{
    Head,
    Body,
    Tail
}

/// <summary>
/// 蛇身节点：纯逻辑数据，不继承 MonoBehaviour。
/// 一个节点 = 一个逻辑格子坐标 + 一个 3D 视图物体。
/// </summary>
[Serializable]
public class SnakeNode
{
    public Vector2Int gridPos;                  // 所在逻辑格子
    // 上一拍所在的格子 = 表现层插值的“起点”（见 SnakeController.UpdateViews）。
    // 为什么要它：逻辑上节点是“瞬间跳格”的，如果方块也跟着瞬间跳，画面就是一格一格地闪。
    // 记住“从哪来”，才能让方块在这一拍的时间内从 fromGridPos 匀速滑到 gridPos。
    public Vector2Int fromGridPos;
    public SnakeNodeType type;                  // 普通身体 / 炮塔
    public float hp;                            // 当前血量；用 float 才能表达普通兵 0.5 这种小数伤害
    // 血量上限（构造时把初始血量记下来）。
    // 为什么要存上限：表现层要按 hp/maxHp 算“受损程度”来变色 —— 只有当前值是不够的，
    // 看到 1.5 血时没法判断它是“还剩一半”还是“快断了”。
    public float maxHp;
    // “被咬闪白”剩余时间：受击时置为正数，表现层据此让这一节闪一下（见 SnakeController.RefreshAppearance）。
    // 和 fireCooldown 一样放在节点数据里：节点被咬断时数据随之消失，不需要额外清理。
    public float hitFlashTimer;
    // 炮塔的射击冷却剩余秒数（DEV-003）：由 TurretSystem 每帧递减，<=0 表示可以开火。
    // 放在节点数据里而不是 TurretSystem 的字典里：节点增删（生长 / 被咬断）由蛇自己管理，
    // 冷却跟着节点走就不会出现“节点没了、字典里还留着一条记录”的泄漏。
    public float fireCooldown;
    [NonSerialized] public GameObject view;     // 对应的 3D 物体（不序列化）
    // 自由移动下这一节的**连续世界位置**（由轨迹采样得到）。
    // 【为什么不能只靠 transform.position】采样完还要"按身体链算朝向"，
    //   朝向要读邻居的采样位置；如果直接读 transform，会被上一帧的值污染。
    //   存一份干净值，同一帧内所有节点都基于它算，结果一致 ✓
    [NonSerialized] public Vector3 viewWorldPos;
    // 当前外形角色（头/身/尾）。不序列化：每次运行由 SyncNodeModels 按索引重新计算。
    // 存它是为了避免"每次集合变化都无脑重建所有 view" —— 角色没变的节点跳过即可 ✓
    [NonSerialized] public SnakeNodeRole role = SnakeNodeRole.Body;

    // ===== 生长动画状态（不序列化）=====
    // 【为什么放在节点里而不是外部字典】节点被咬断时数据随之消失，
    //   动画状态跟着走就不会出现"节点没了、字典里还留一条"的泄漏 ✓
    [NonSerialized] public float growT = 1f;        // 生长进度 0→1；=1 表示已长成
    [NonSerialized] public Vector3 baseScale;       // 长成后的目标缩放（创建 view 时记下）

    // 闪红期间记下的"原材质"：闪完要换回来。
    // 【为什么必须按节点存】头/身/尾用的是不同材质，统一用一个值会把角色颜色搞乱 ✗
    [NonSerialized] public Material flashOriginalMat;

    public SnakeNode(Vector2Int pos, GameObject view,
                     SnakeNodeType type = SnakeNodeType.Normal, float hp = 3f)
    {
        this.gridPos = pos;
        this.fromGridPos = pos; // 新建时“起点 = 终点”：新长出来的节直接出现在目标格，不需要滑行
        this.view = view;
        this.type = type;
        this.hp = hp;
        this.maxHp = hp; // 记下上限：初始血量就是这一节的血量上限
    }
}
