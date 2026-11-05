using UnityEngine;

/* =====================================================================
 * 边界符文光圈 BoundaryRuneField
 * ---------------------------------------------------------------------
 * 用一个"覆盖整张地图的大 Quad" + 程序化 Shader，画出贴合边界的符文光圈。
 *
 * 【为什么是"一个大 Quad"而不是"四条边各一个"】
 *   之前用 4 条拉伸的 Quad，问题是：
 *     · 四个角落会重叠，亮度叠加 → 角落特别亮（一眼看出是"拼的"）
 *     · 环的转弯处接不上，看起来像"四条线段"而不是"一个圈"
 *   用一个大 Quad + 极坐标/距离场，边界是**数学上连续的**，
 *   四个角自然过渡，完全看不出接缝 ✓
 *
 * 【性能】
 *   1 个 Quad（2 个三角形）+ 1 个片元着色器。
 *   大部分像素会 discard（只在边界附近绘制），实际开销很小。
 * ===================================================================== */
[ExecuteAlways]
public class BoundaryRuneField : MonoBehaviour
{
    [Header("依赖")]
    [SerializeField] GridManager grid;          // 读地图尺寸（留空自动找）

    [Header("尺寸")]
    // 光圈向地图外延伸多少格（shader 里还会再乘一次衰减）
    [SerializeField] float outwardExtent = 1.5f;
    // 离地高度：稍微抬高避免和地面 Z-fighting
    [SerializeField] float height = 0.08f;

    [Header("外观")]
    [SerializeField] Color glowColor = new Color(0.45f, 0.95f, 0.9f, 1f);
    [SerializeField] Color coreColor = new Color(0.85f, 1f, 0.95f, 1f);
    [SerializeField] float intensity = 1.8f;

    [Header("环")]
    [SerializeField] float ringWidth = 0.02f;
    [SerializeField] float ringSoftness = 0.015f;
    [SerializeField] float innerRingOffset = 0.05f;

    [Header("符文")]
    [SerializeField] float runeCount = 64f;
    [SerializeField] float runeLength = 0.025f;
    [SerializeField] float runeSpeed = 0.15f;
    [SerializeField] float runeIntensity = 0.8f;

    [Header("脉动")]
    [SerializeField] float pulseSpeed = 0.8f;
    [SerializeField] float pulseAmount = 0.35f;

    [Header("衰减")]
    [SerializeField] float fadeDistance = 0.12f;

    // —— 运行时 ——
    MeshRenderer quadRenderer;
    Material runeMaterial;
    Mesh quadMesh;

    // shader 属性 ID 缓存
    static readonly int MapHalfSizeId = Shader.PropertyToID("_MapHalfSize");
    static readonly int GlowColorId = Shader.PropertyToID("_GlowColor");
    static readonly int CoreColorId = Shader.PropertyToID("_CoreColor");
    static readonly int IntensityId = Shader.PropertyToID("_Intensity");
    static readonly int RingWidthId = Shader.PropertyToID("_RingWidth");
    static readonly int RingSoftnessId = Shader.PropertyToID("_RingSoftness");
    static readonly int InnerRingOffsetId = Shader.PropertyToID("_InnerRingOffset");
    static readonly int RuneCountId = Shader.PropertyToID("_RuneCount");
    static readonly int RuneLengthId = Shader.PropertyToID("_RuneLength");
    static readonly int RuneSpeedId = Shader.PropertyToID("_RuneSpeed");
    static readonly int RuneIntensityId = Shader.PropertyToID("_RuneIntensity");
    static readonly int PulseSpeedId = Shader.PropertyToID("_PulseSpeed");
    static readonly int PulseAmountId = Shader.PropertyToID("_PulseAmount");
    static readonly int FadeDistanceId = Shader.PropertyToID("_FadeDistance");

    void OnEnable()
    {
        Build();
    }

    void OnDisable()
    {
        Cleanup();
    }

    void Update()
    {
        // 每帧同步参数（支持编辑模式下实时调参）
        SyncProperties();
    }

    /// <summary>创建那个覆盖地图的大 Quad。</summary>
    public void Build()
    {
        if (grid == null) grid = FindObjectOfType<GridManager>();
        if (grid == null) return;

        Cleanup();

        // ---- 材质 ----
        Shader shader = Shader.Find("Custom/BoundaryRune");
        if (shader == null)
        {
            Debug.LogWarning("【符文光圈】找不到 Shader \"Custom/BoundaryRune\"，" +
                             "请确认 Assets/_Game/Shaders/BoundaryRune.shader 存在且编译通过。");
            return;
        }
        runeMaterial = new Material(shader) { name = "BoundaryRuneMat" };

        // ---- 网格：1×1 的 Quad（手写，避免 CreatePrimitive 的副作用）----
        quadMesh = BuildQuadMesh();

        // ---- 渲染器 ----
        var go = new GameObject("RuneQuad", typeof(MeshFilter), typeof(MeshRenderer));
        go.transform.SetParent(transform, false);
        go.transform.localPosition = Vector3.zero;
        go.transform.localRotation = Quaternion.identity;

        var mf = go.GetComponent<MeshFilter>();
        mf.sharedMesh = quadMesh;

        quadRenderer = go.GetComponent<MeshRenderer>();
        quadRenderer.sharedMaterial = runeMaterial;
        quadRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        quadRenderer.receiveShadows = false;

        // ---- 缩放：覆盖"地图 + 外扩"的整个范围 ----
        // Quad 原始尺寸 1×1，所以直接缩放成目标尺寸
        float halfSize = grid.Width * grid.CellSize * 0.5f;
        float extent = (halfSize + outwardExtent * grid.CellSize) * 2f;
        go.transform.localScale = new Vector3(extent, extent, 1f);

        // 抬高 + 平躺（Quad 默认竖直，绕 X 转 90° 变水平）
        go.transform.position = new Vector3(0f, height, 0f);
        go.transform.rotation = Quaternion.Euler(90f, 0f, 0f);

        SyncProperties();
    }

    /// <summary>把 Inspector 参数同步到材质。</summary>
    void SyncProperties()
    {
        if (runeMaterial == null || grid == null) return;

        float halfSize = grid.Width * grid.CellSize * 0.5f;

        runeMaterial.SetFloat(MapHalfSizeId, halfSize);
        runeMaterial.SetColor(GlowColorId, glowColor);
        runeMaterial.SetColor(CoreColorId, coreColor);
        runeMaterial.SetFloat(IntensityId, intensity);
        runeMaterial.SetFloat(RingWidthId, ringWidth);
        runeMaterial.SetFloat(RingSoftnessId, ringSoftness);
        runeMaterial.SetFloat(InnerRingOffsetId, innerRingOffset);
        runeMaterial.SetFloat(RuneCountId, runeCount);
        runeMaterial.SetFloat(RuneLengthId, runeLength);
        runeMaterial.SetFloat(RuneSpeedId, runeSpeed);
        runeMaterial.SetFloat(RuneIntensityId, runeIntensity);
        runeMaterial.SetFloat(PulseSpeedId, pulseSpeed);
        runeMaterial.SetFloat(PulseAmountId, pulseAmount);
        runeMaterial.SetFloat(FadeDistanceId, fadeDistance);
    }

    void Cleanup()
    {
        if (runeMaterial != null)
        {
            if (Application.isPlaying) Destroy(runeMaterial);
            else DestroyImmediate(runeMaterial);
            runeMaterial = null;
        }
        if (quadMesh != null)
        {
            if (Application.isPlaying) Destroy(quadMesh);
            else DestroyImmediate(quadMesh);
            quadMesh = null;
        }
        quadRenderer = null;

        // 清掉子物体
        for (int i = transform.childCount - 1; i >= 0; i--)
        {
            Transform c = transform.GetChild(i);
            if (Application.isPlaying) Destroy(c.gameObject);
            else DestroyImmediate(c.gameObject);
        }
    }

    /// <summary>手写 1×1 Quad 网格（4 顶点 2 三角形）。</summary>
    static Mesh BuildQuadMesh()
    {
        var mesh = new Mesh { name = "RuneQuadMesh" };
        mesh.vertices = new Vector3[]
        {
            new Vector3(-0.5f, -0.5f, 0f),
            new Vector3( 0.5f, -0.5f, 0f),
            new Vector3( 0.5f,  0.5f, 0f),
            new Vector3(-0.5f,  0.5f, 0f),
        };
        mesh.uv = new Vector2[]
        {
            new Vector2(0f, 0f), new Vector2(1f, 0f),
            new Vector2(1f, 1f), new Vector2(0f, 1f),
        };
        mesh.triangles = new int[] { 0, 2, 1, 0, 3, 2 };
        mesh.RecalculateBounds();
        return mesh;
    }
}
