using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/* =====================================================================
 * 能量 UI —— EnergyUI（离散格子版）
 * ---------------------------------------------------------------------
 * 右上角的防御能量：**一格 = 1 点能量**，固定 N 格窗口。
 *
 * 【为什么改成离散格子而不是连续条】
 *   · 这个游戏的能量是**整数、且要精确花**（长身 1 点 / 炮塔 3 点），
 *     连续条只能看比例，看不出"到底够不够建一座塔" ✗
 *   · 格子能一眼数出来："亮了 2 格 = 还差 1 点就能建塔" ✓
 *   · PvZ 式卡牌玩法里，资源用"格子/槽"表达更符合直觉
 *
 * 【超过窗口怎么办】
 *   格子数固定（默认 20 格），能量超过就全部填满，
 *   真实数值由旁边的数字显示（如"能量 25"），不会丢信息 ✓
 * ===================================================================== */
public class EnergyUI : MonoBehaviour
{
    [Header("依赖")]
    [SerializeField] EnergyManager energy;

    [Header("外观")]
    [SerializeField] Color filledColor = new Color(0.62f, 0.42f, 1f, 1f);   // 已填充：紫（呼应紫水晶）
    [SerializeField] Color emptyColor = new Color(0.16f, 0.16f, 0.24f, 0.85f); // 空格：暗紫灰
    [SerializeField] Color textColor = new Color(0.95f, 0.93f, 1f, 1f);

    [Header("格子布局")]
    // 格子数量（窗口宽度）：20 格 = 一眼能数清，又不占太多屏幕
    [SerializeField] int cellCount = 20;
    [SerializeField] float cellWidth = 10f;   // 每格宽
    [SerializeField] float cellHeight = 20f;  // 每格高
    [SerializeField] float cellSpacing = 2f;  // 格间距
    [SerializeField] float textWidth = 76f;   // 右侧数字区宽度

    // 格子 Image 缓存（按需创建，不每帧 new）
    readonly List<Image> cells = new List<Image>();
    Text valueText;

    void Start()
    {
        if (energy == null) energy = FindObjectOfType<EnergyManager>();
        Build();
        if (energy != null)
        {
            energy.OnEnergyChanged += OnChanged;
            OnChanged(energy.DefenseEnergy);
        }
    }

    void OnDestroy()
    {
        if (energy != null) energy.OnEnergyChanged -= OnChanged;
    }

    void Build()
    {
        for (int i = transform.childCount - 1; i >= 0; i--) Destroy(transform.GetChild(i).gameObject);
        cells.Clear();

        // ---- 根节点：锚右上角 ----
        // 总宽 = 格子区 + 间距 + 数字区
        float cellsWidth = cellCount * cellWidth + (cellCount - 1) * cellSpacing;
        var root = GetComponent<RectTransform>();
        if (root == null) root = gameObject.AddComponent<RectTransform>();
        root.anchorMin = new Vector2(1f, 1f);
        root.anchorMax = new Vector2(1f, 1f);
        root.pivot = new Vector2(1f, 1f);
        root.anchoredPosition = new Vector2(-24f, -24f);
        root.sizeDelta = new Vector2(cellsWidth + 8f + textWidth, cellHeight);

        // ---- 格子容器：用 HorizontalLayoutGroup 自动排布 ----
        // 【为什么用 LayoutGroup】格子数改了、间距改了，位置自动重算，
        //   不用手写循环算 x 坐标（少一处可能算错的地方）✓
        var cellsGO = new GameObject("Cells", typeof(RectTransform));
        cellsGO.transform.SetParent(transform, false);
        var cellsRt = cellsGO.GetComponent<RectTransform>();
        cellsRt.anchorMin = new Vector2(0f, 0.5f);
        cellsRt.anchorMax = new Vector2(0f, 0.5f);
        cellsRt.pivot = new Vector2(0f, 0.5f);
        cellsRt.anchoredPosition = Vector2.zero;
        cellsRt.sizeDelta = new Vector2(cellsWidth, cellHeight);

        var layout = cellsGO.AddComponent<HorizontalLayoutGroup>();
        layout.spacing = cellSpacing;
        layout.childAlignment = TextAnchor.MiddleLeft;
        layout.childControlWidth = false;   // 用每格自己的 sizeDelta，不让布局强改
        layout.childControlHeight = false;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = false;

        // ---- 逐格创建 ----
        for (int i = 0; i < cellCount; i++)
        {
            var cellGO = new GameObject($"Cell_{i}", typeof(RectTransform), typeof(Image));
            cellGO.transform.SetParent(cellsGO.transform, false);
            var cellRt = cellGO.GetComponent<RectTransform>();
            cellRt.sizeDelta = new Vector2(cellWidth, cellHeight);

            var img = cellGO.GetComponent<Image>();
            img.sprite = UIHelpers.RoundSpriteSmall();
            img.type = Image.Type.Sliced;
            img.color = emptyColor;

            cells.Add(img);
        }

        // ---- 数字（在格子右侧）----
        var textGO = new GameObject("Value", typeof(RectTransform));
        textGO.transform.SetParent(transform, false);
        var textRt = textGO.GetComponent<RectTransform>();
        textRt.anchorMin = new Vector2(1f, 0.5f);
        textRt.anchorMax = new Vector2(1f, 0.5f);
        textRt.pivot = new Vector2(1f, 0.5f);
        textRt.anchoredPosition = Vector2.zero;
        textRt.sizeDelta = new Vector2(textWidth, cellHeight);
        valueText = textGO.AddComponent<Text>();
        valueText.font = UIHelpers.CJKFont();
        valueText.fontSize = 15;
        valueText.fontStyle = FontStyle.Bold;
        valueText.alignment = TextAnchor.MiddleRight;
        valueText.color = textColor;
    }

    /// <summary>
    /// 能量变化：把前 value 格点亮，其余保持暗色。
    /// 【为什么只刷颜色不改布局】格子数量固定，只改变"每格什么颜色"，
    ///   不触发 LayoutGroup 重排，开销最小 ✓
    /// </summary>
    void OnChanged(int value)
    {
        for (int i = 0; i < cells.Count; i++)
        {
            cells[i].color = (i < value) ? filledColor : emptyColor;
        }

        if (valueText != null) valueText.text = $"能量 {value}";
    }
}
