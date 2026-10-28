using UnityEngine;

/// <summary>
/// GridManager：纯逻辑网格（不负责视觉）。
/// 视觉网格由地面材质上的程序化网格 Shader（Custom/GridGround）绘制。
/// 提供格子坐标与 3D 世界坐标互转、范围查询。
/// </summary>
public class GridManager : MonoBehaviour
{
    [Header("网格参数")]
    [SerializeField] int width = 15;        // 列数
    [SerializeField] int height = 15;       // 行数
    [SerializeField] float cellSize = 1f;   // 每格世界尺寸

    /// <summary>格子 -> 世界（格子中心）。0..11 映射到 -5.5..5.5</summary>
    public Vector3 GridToWorld(Vector2Int grid)
    {
        float worldX = (grid.x - (width - 1) * 0.5f) * cellSize;
        float worldZ = (grid.y - (height - 1) * 0.5f) * cellSize;
        return new Vector3(worldX, 0f, worldZ);
    }

    /// <summary>世界 -> 格子（落在哪个格子）</summary>
    public Vector2Int WorldToGrid(Vector3 world)
    {
        int x = Mathf.RoundToInt(world.x / cellSize + (width - 1) * 0.5f);
        int y = Mathf.RoundToInt(world.z / cellSize + (height - 1) * 0.5f);
        return new Vector2Int(x, y);
    }

    /// <summary>是否在网格范围内（用于禁止越界）</summary>
    public bool IsInside(Vector2Int grid)
    {
        return grid.x >= 0 && grid.x < width
            && grid.y >= 0 && grid.y < height;
    }

    /// <summary>网格列数（只读，供其他系统遍历/查询）。</summary>
    public int Width => width;

    /// <summary>网格行数（只读）。</summary>
    public int Height => height;

    /// <summary>每格的世界尺寸（只读）。相机等系统计算“地图世界范围”时需要它。</summary>
    public float CellSize => cellSize;
}
