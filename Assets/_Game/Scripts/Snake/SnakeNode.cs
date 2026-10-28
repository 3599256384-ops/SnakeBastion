using System;
using UnityEngine;

/// <summary>蛇身节点类型</summary>
public enum SnakeNodeType
{
    Normal, // 普通身体
    Tower   // 炮塔节点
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
