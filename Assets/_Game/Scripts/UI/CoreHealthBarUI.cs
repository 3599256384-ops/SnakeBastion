using UnityEngine;
using UnityEngine.UI;

/* =====================================================================
 * 核心血条 UI —— CoreHealthBarUI
 * ---------------------------------------------------------------------
 * 核心基地头顶的血条：绿→橙→红，带血量数字。
 *
 * 【为什么独立成组件】（开发笔记 6.4 "UI 应尽量贴近它所描述的物体"）
 *   核心血量是"局部状态"，视线跟着核心走，所以血条贴核心头顶。
 *   单独一个组件，改颜色/尺寸不影响其它 UI。
 *
 * 【为什么用 WorldToScreenPoint 投影而不是 World Space Canvas】
 *   屏幕投影最简单、随相机移动天然正确，且和能量条等 Screen Space UI 在同一个 Canvas 下，
 *   不用额外建 World Space Canvas、不用管深度排序。
 *
 * 【核心世界位置怎么拿】CoreManager 没暴露 view 的 transform，
 *   但可以用 grid.GridToWorld(core.ResolveCoreGrid()) 算出核心格心的世界坐标 ——
 *   这正是 ResolveCoreGrid 被抽成公开方法的原因之一。
 * ===================================================================== */
public class CoreHealthBarUI : MonoBehaviour
{
    [Header("依赖")]
    [SerializeField] CoreManager core;
    [SerializeField] GridManager grid;
    [SerializeField] Camera worldCamera;

    [Header("外观")]
    [SerializeField] Vector2 barSize = new Vector2(180f, 16f);
    [SerializeField] Vector2 screenOffset = new Vector2(0f, 46f); // 相对核心的屏幕上移量（像素）
    [SerializeField] Color bgColor = new Color(0f, 0f, 0f, 0.65f);

    RectTransform fillRect;
    Image fillImage;
    Text valueText;

    void Start()
    {
        if (core == null) core = FindObjectOfType<CoreManager>();
        if (grid == null) grid = FindObjectOfType<GridManager>();
        if (worldCamera == null) worldCamera = Camera.main;

        Build();
    }

    void Build()
    {
        for (int i = transform.childCount - 1; i >= 0; i--) Destroy(transform.GetChild(i).gameObject);

        var root = GetComponent<RectTransform>();
        if (root == null) root = gameObject.AddComponent<RectTransform>();
        // 【锚点必须在中心】ScreenPointToLocalPointInRectangle 返回的是"相对 Canvas 中心"的局部坐标，
        //   所以锚点也必须是中心 (0.5,0.5)，否则两种坐标系混用会偏移 ✗
        root.anchorMin = new Vector2(0.5f, 0.5f);
        root.anchorMax = new Vector2(0.5f, 0.5f);
        root.pivot = new Vector2(0.5f, 0.5f);
        root.sizeDelta = barSize;

        var bgImg = gameObject.AddComponent<Image>();
        bgImg.sprite = UIHelpers.RoundSpriteSmall();
        bgImg.type = Image.Type.Sliced;
        bgImg.color = bgColor;

        // 填充
        var fillGO = new GameObject("Fill", typeof(RectTransform));
        fillGO.transform.SetParent(transform, false);
        fillRect = fillGO.GetComponent<RectTransform>();
        fillRect.anchorMin = new Vector2(0f, 0f);
        fillRect.anchorMax = new Vector2(1f, 1f);
        fillRect.pivot = new Vector2(0f, 0.5f);
        fillRect.offsetMin = new Vector2(2f, 2f);
        fillRect.offsetMax = new Vector2(2f, -2f);
        fillImage = fillGO.AddComponent<Image>();
        fillImage.sprite = UIHelpers.RoundSpriteSmall();
        fillImage.type = Image.Type.Sliced;

        // 数字
        var textGO = new GameObject("Value", typeof(RectTransform));
        textGO.transform.SetParent(transform, false);
        var textRt = textGO.GetComponent<RectTransform>();
        textRt.anchorMin = Vector2.zero;
        textRt.anchorMax = Vector2.one;
        textRt.offsetMin = Vector2.zero;
        textRt.offsetMax = Vector2.zero;
        valueText = textGO.AddComponent<Text>();
        valueText.font = UIHelpers.CJKFont();
        valueText.fontSize = 12;
        valueText.fontStyle = FontStyle.Bold;
        valueText.alignment = TextAnchor.MiddleCenter;
        valueText.color = Color.white;
    }

    void Update()
    {
        if (core == null || grid == null || worldCamera == null || core.IsDead)
        {
            gameObject.SetActive(false);
            return;
        }

        // 核心格心世界坐标 → 屏幕坐标
        Vector3 world = grid.GridToWorld(core.ResolveCoreGrid());
        world.y += 1.2f;   // 抬到核心建筑上方一点
        Vector3 sp = worldCamera.WorldToScreenPoint(world);

        // 在相机背后（sp.z < 0）时 WorldToScreenPoint 给镜像坐标，必须隐藏
        if (sp.z < 0f)
        {
            gameObject.SetActive(false);
            return;
        }

        // 【关键】屏幕像素 ≠ Canvas 局部坐标
        //   CanvasScaler 做了缩放（参考分辨率 1920×1080），
        //   直接把 sp.x/sp.y 赋给 anchoredPosition，血条会飘到完全错误的位置 ✗
        //   必须用 ScreenPointToLocalPointInRectangle 换算成父 Canvas 的局部坐标 ✓
        RectTransform self = (RectTransform)transform;
        var canvasRt = self.parent as RectTransform;
        if (canvasRt == null) return;

        Vector2 screenPoint = new Vector2(sp.x, sp.y) + screenOffset;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                canvasRt, screenPoint, null, out Vector2 localPoint))
        {
            gameObject.SetActive(false);
            return;
        }

        gameObject.SetActive(true);
        self.anchoredPosition = localPoint;

        float ratio = Mathf.Clamp01((float)core.CurrentHp / Mathf.Max(1, core.MaxHp));
        fillRect.anchorMax = new Vector2(ratio, 1f);
        fillImage.color = BarColor(ratio);

        valueText.text = $"{core.CurrentHp} / {core.MaxHp}";
        if (core.IsUnderAttack) valueText.color = new Color(1f, 0.5f, 0.5f, 1f);
        else if (core.IsRegenerating) valueText.color = new Color(0.5f, 1f, 0.7f, 1f);
        else valueText.color = Color.white;
    }

    static Color BarColor(float ratio)
    {
        Color green = new Color(0.35f, 0.85f, 0.35f);
        Color orange = new Color(1f, 0.7f, 0.2f);
        Color red = new Color(1f, 0.25f, 0.2f);
        if (ratio > 0.6f) return Color.Lerp(orange, green, (ratio - 0.6f) / 0.4f);
        return Color.Lerp(red, orange, ratio / 0.6f);
    }
}
