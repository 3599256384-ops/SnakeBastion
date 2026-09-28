using UnityEngine;

/// <summary>
/// GridManager：管理 12×12 逻辑网格。
/// 职责：生成格子的 3D 表现；网格坐标与世界坐标互相转换。
/// </summary>
public class GridManager : MonoBehaviour
{
    [Header("网格配置")]
    [SerializeField] int width = 12;        // 列数
    [SerializeField] int height = 12;       // 行数
    [SerializeField] float cellSize = 1f;   // 每格的世界尺寸

    [Header("引用")]
    [SerializeField] GameObject cellPrefab; // 格子的视觉预制体
    [SerializeField] Transform gridRoot;    // 生成的格子挂它下面，Hierarchy 整洁

    void Start()
    {
        BuildGrid();
    }

    // 生成 12×12 个格子
    void BuildGrid()
    {
        for (int x = 0; x < width; x++)
        {
            for (int y = 0; y < height; y++)
            {
                GameObject cell = Instantiate(cellPrefab, gridRoot);
                cell.transform.position = GridToWorld(new Vector2Int(x, y));
                cell.name = $"Cell_{x}_{y}";
            }
        }
    }

    /// <summary>网格坐标 → 世界坐标：把 0..11 平移成以网格中心为原点 (-5.5..5.5)</summary>
    public Vector3 GridToWorld(Vector2Int grid)
    {
        float worldX = (grid.x - (width - 1) * 0.5f) * cellSize;
        float worldZ = (grid.y - (height - 1) * 0.5f) * cellSize;
        return new Vector3(worldX, 0f, worldZ);
    }

    /// <summary>世界坐标 → 网格坐标（以后鼠标点选格子会用到）</summary>
    public Vector2Int WorldToGrid(Vector3 world)
    {
        int x = Mathf.RoundToInt(world.x / cellSize + (width - 1) * 0.5f);
        int y = Mathf.RoundToInt(world.z / cellSize + (height - 1) * 0.5f);
        return new Vector2Int(x, y);
    }

    /// <summary>坐标是否在网格范围内（防止越界）</summary>
    public bool IsInside(Vector2Int grid)
    {
        return grid.x >= 0 && grid.x < width
            && grid.y >= 0 && grid.y < height;
    }
}
