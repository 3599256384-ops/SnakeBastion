using UnityEngine;

/* =====================================================================
 * 基地地面光晕 BaseGroundGlow
 * ---------------------------------------------------------------------
 * 在 3×3 基地的地面上铺一层"淡青色光晕"，像能量场。
 *
 * 【为什么单独做一个 Quad，而不是给地面 shader 加分支】
 *   地面 shader（GridGround）负责"整张地图"的材质，
 *   往里加"基地光晕"会让它越来越臃肿，而且改基地尺寸就要改地面 shader ✗
 *   单独一个半透明 Quad 盖在地面上，职责清晰、可以随时删掉 ✓
 *
 * 【为什么高度要很小（0.02）】
 *   太高会和地面产生"悬浮"的观感，太低会 Z-fighting（深度冲突闪烁）。
 *   0.02 单位（= 2% 格宽）在俯视角下几乎看不出高度差，又足够避免闪烁 ✓
 *
 * 【为什么用 Additive 混合】
 *   光晕应该"叠加"在地面上（让地面变亮），而不是"覆盖"地面（挡住泥土纹理）。
 *   Additive 就是做这件事的 ✓
 * ===================================================================== */
[ExecuteAlways]
public class BaseGroundGlow : MonoBehaviour
{
    [Header("依赖")]
    [SerializeField] GridManager grid;
    [SerializeField] CoreManager core;

    [Header("外观")]
    [SerializeField] Color glowColor = new Color(0.25f, 0.9f, 1f, 1f);
    // 亮度：光晕要"看得出"才有效，默认调到 1.6（原来 0.9 太淡，几乎看不见）
    [Range(0f, 3f)][SerializeField] float intensity = 1.6f;
    // 离地高度：必须很小（0.02），否则光晕会"浮在空中"。
    // 【踩过的坑】这个字段曾经被场景数据污染成 59（和 GridManager.height 撞了名），
    //   结果光晕被放到 59 单位高空，完全看不见 ✗
    //   现在用 OnValidate 做范围保护，防止再被写坏。
    [SerializeField] float height = 0.02f;
    // 光晕比基地大多少（格）：数值越大，光晕向外扩散得越远。
    // 【为什么从 0.8 调到 2.0】
    //   0.8 时光晕几乎贴着基地边缘，看起来像"基地底座"而不是"能量场" ✗
    //   2.0 时向四周各扩出 2 格 → 明显是一片"能量区域"，视觉存在感强得多 ✓
    [SerializeField] float extraMargin = 2.0f;

    [Header("脉动")]
    [SerializeField] bool pulse = true;
    [SerializeField] float pulseSpeed = 0.5f;
    [Range(0f, 1f)][SerializeField] float pulseAmount = 0.3f;

    /// <summary>
    /// 自愈：编辑器里改参数时检查数值是否合理。
    /// 【为什么需要】height 曾经被写成 59（光晕飞到高空看不见），
    /// 加这个保护后，下次不管被什么写坏，一改 Inspector 就会自动纠正 ✓
    /// </summary>
    void OnValidate()
    {
        if (height < 0f || height > 0.5f)
        {
            height = 0.02f;
        }
    }

    // —— 运行时 ——
    MeshRenderer quadRenderer;
    Material glowMaterial;
    Mesh quadMesh;

    static readonly int ColorId = Shader.PropertyToID("_Color");
    static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

    void OnEnable() { Rebuild(); }
    void OnDisable() { Cleanup(); }

    void Update()
    {
        if (!pulse || glowMaterial == null || !Application.isPlaying) return;

        float wave = (Mathf.Sin(Time.time * pulseSpeed * Mathf.PI * 2f) + 1f) * 0.5f;
        float k = intensity * (1f - pulseAmount + pulseAmount * wave);

        Color c = glowColor;
        c.a *= k;

        glowMaterial.SetColor(ColorId, c);
        glowMaterial.SetColor(BaseColorId, c);
    }

    /// <summary>重建光晕 Quad（改基地尺寸后调用即可刷新）。</summary>
    public void Rebuild()
    {
        if (grid == null) grid = FindObjectOfType<GridManager>();
        if (core == null) core = FindObjectOfType<CoreManager>();
        if (grid == null || core == null) return;

        Cleanup();

        // 材质：Sprites/Default 支持透明 + 顶点色，不需要额外资源
        Shader shader = Shader.Find("Sprites/Default");
        if (shader == null) shader = Shader.Find("Unlit/Color");

        glowMaterial = new Material(shader) { name = "BaseGroundGlowMat" };

        // Additive 混合：叠加发光，不遮挡地面
        glowMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        glowMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.One);
        glowMaterial.renderQueue = 3000;   // Transparent 队列

        // 【关键】必须给一张"中心亮、边缘透明"的径向渐变贴图。
        //
        //   不挂贴图时，Sprites/Default 用纯白贴图 → 整个 Quad 是一片**纯色方块**，
        //   没有"光晕"的柔和边缘，看起来就像"地上铺了块青色塑料板" ✗
        //   （这也是玩家反馈"看不到光圈"的原因之一：它其实在，但像个方块，
        //     和地面网格混在一起分不出来）
        //
        //   贴图是**程序化生成**的（64×64 的径向渐变），不依赖任何外部资源 ✓
        Texture2D radial = GetRadialGradientTexture();
        if (radial != null)
        {
            glowMaterial.SetTexture("_MainTex", radial);
            glowMaterial.mainTexture = radial;
        }

        Color c = glowColor;
        c.a *= intensity;
        glowMaterial.SetColor(ColorId, c);
        glowMaterial.SetColor(BaseColorId, c);

        // 网格：手写 1×1 Quad（不用 CreatePrimitive，运行时会报 DestroyImmediate 错误）
        quadMesh = BuildQuadMesh();

        var go = new GameObject("GlowQuad", typeof(MeshFilter), typeof(MeshRenderer));
        go.transform.SetParent(transform, false);
        go.GetComponent<MeshFilter>().sharedMesh = quadMesh;

        quadRenderer = go.GetComponent<MeshRenderer>();
        quadRenderer.sharedMaterial = glowMaterial;
        quadRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        quadRenderer.receiveShadows = false;

        // 尺寸：基地边长 + 两倍 margin，然后平躺在地面上
        float side = core.BaseSize * grid.CellSize + extraMargin * 2f;

        // 【关键】用 ResolveCoreGrid()，不能用 core.CoreGrid
        //   CoreGrid 的默认值是 (-1,-1)，真正的"取地图中心"逻辑在 Start() 里，
        //   而编辑器模式下 Start 不执行 → 光晕会被放到地图外 ✗
        //   （和 BaseMarkerGizmo 踩的是同一个坑）
        Vector2Int centerGrid = core.ResolveCoreGrid();
        go.transform.position = grid.GridToWorld(centerGrid) + Vector3.up * height;
        go.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
        go.transform.localScale = new Vector3(side, side, 1f);
    }

    void Cleanup()
    {
        if (glowMaterial != null)
        {
            if (Application.isPlaying) Destroy(glowMaterial);
            else DestroyImmediate(glowMaterial);
            glowMaterial = null;
        }

        if (quadMesh != null)
        {
            if (Application.isPlaying) Destroy(quadMesh);
            else DestroyImmediate(quadMesh);
            quadMesh = null;
        }

        for (int i = transform.childCount - 1; i >= 0; i--)
        {
            Transform c = transform.GetChild(i);
            if (Application.isPlaying) Destroy(c.gameObject);
            else DestroyImmediate(c.gameObject);
        }

        quadRenderer = null;
    }

    /// <summary>
    /// 生成一张"径向渐变"贴图：中心不透明，边缘完全透明。
    ///
    /// 【为什么程序化生成而不是用现成图片】
    ///   现成图片要额外导入、还要管导入设置（Wrap Mode / sRGB）。
    ///   而这个渐变只有 64×64、算法三行，生成一次缓存起来就行 —— 零资源依赖 ✓
    ///
    /// 【算法】
    ///   对每个像素算"到中心的归一化距离 d"（0 = 中心，1 = 边缘），
    ///   然后 alpha = 1 - d，再用 smoothstep 让边缘过渡更柔和。
    ///   这样中心亮、边缘渐隐，看起来才像"光晕"而不是"方块" ✓
    /// </summary>
    static Texture2D cachedRadialTex;

    static Texture2D GetRadialGradientTexture()
    {
        if (cachedRadialTex != null) return cachedRadialTex;

        const int size = 64;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = "RadialGradient",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            hideFlags = HideFlags.DontSave,
        };

        var pixels = new Color32[size * size];
        float half = size * 0.5f;

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = (x + 0.5f - half) / half;
                float dy = (y + 0.5f - half) / half;
                float d = Mathf.Sqrt(dx * dx + dy * dy);   // 0 = 中心，1 = 边缘

                // smoothstep(1, 0, d)：d=0 时为 1（不透明），d=1 时为 0（透明）
                float a = Mathf.SmoothStep(1f, 0f, Mathf.Clamp01(d));

                // 二次方衰减：中心更集中，边缘更淡 → 更像"光晕"
                a = a * a;

                pixels[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
            }
        }

        tex.SetPixels32(pixels);
        tex.Apply(false, false);

        cachedRadialTex = tex;
        return cachedRadialTex;
    }

    /// <summary>
    /// 手写 1×1 Quad 网格（4 顶点 2 三角形）。
    /// </summary>
    static Mesh BuildQuadMesh()
    {
        var mesh = new Mesh { name = "BaseGlowQuadMesh" };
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
