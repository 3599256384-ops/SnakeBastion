using UnityEngine;

/* =====================================================================
 * 基地能量粒子 BaseEnergyParticles
 * ---------------------------------------------------------------------
 * 在 3×3 基地范围内，持续有细小的光粒缓慢上升 → 强化"能量场"的感觉。
 *
 * 【为什么用 ParticleSystem 而不是自己写粒子循环】
 *   Unity 的 ParticleSystem 是 GPU 加速的，几万个粒子也只有很小开销；
 *   自己写 GameObject 池会慢几十倍，还要管生命周期 ✗
 *
 * 【关键参数为什么这样定】
 *   · rateOverTime = 18：3×3 区域不大，太多粒子会糊成一片
 *   · startSpeed 小（0.3~0.8）：能量应该"缓缓上升"，快了像喷泉
 *   · startLifetime 2~3.5 秒：正好从地面升到基地上方
 *   · 用 Size over Lifetime 让它"出生时小、中途最大、消失时变小" → 有生命感
 *   · 用 Color over Lifetime 让透明度渐隐 → 不会突然消失
 *
 * 【为什么用代码生成而不是做成 Prefab】
 *   代码生成的好处是"参数全在一个地方、随基地尺寸自动适配"，
 *   而且不用在 Project 里维护一个 Prefab 资源 ✓
 * ===================================================================== */
[ExecuteAlways]
public class BaseEnergyParticles : MonoBehaviour
{
    [Header("依赖")]
    [SerializeField] GridManager grid;
    [SerializeField] CoreManager core;

    [Header("外观")]
    [SerializeField] Color particleColor = new Color(0.45f, 0.95f, 1f, 1f);
    // 【关键】粒子要"小"才像粒子，大就变成"泡泡"了 ✗
    //   0.35 太大 → 每个粒子像肥皂泡
    //   0.08 才是"细小的光点"，配合高生成率看起来像"能量在上升" ✓
    [SerializeField] float particleSize = 0.08f;
    // 生成速率：小粒子需要更多数量才有"能量流动"的感觉
    //   35 → 120（大约 3.4 倍）
    [SerializeField] float spawnRate = 120f;
    // 粒子数量的上限（防止性能爆炸）
    [SerializeField] int maxParticles = 400;

    [Header("运动")]
    // 上升速度：小粒子可以飘得更快一点，看起来更"活跃"
    [SerializeField] float riseSpeed = 1.1f;
    [SerializeField] float lifetimeMin = 1.8f;
    [SerializeField] float lifetimeMax = 3.2f;
    [SerializeField] float maxHeight = 3.5f;

    ParticleSystem ps;

    void OnEnable() { Rebuild(); }
    void OnDisable() { Cleanup(); }

    /// <summary>重建粒子系统（改基地尺寸后调用即可刷新）。</summary>
    public void Rebuild()
    {
        if (grid == null) grid = FindObjectOfType<GridManager>();
        if (core == null) core = FindObjectOfType<CoreManager>();
        if (grid == null || core == null) return;

        Cleanup();

        var go = new GameObject("EnergyParticles");
        go.transform.SetParent(transform, false);
        // 【关键】用 ResolveCoreGrid()，不能用 core.CoreGrid
        //   CoreGrid 默认 (-1,-1)，"取地图中心"的逻辑在 Start() 里，
        //   编辑器模式下 Start 不执行 → 粒子系统会被放到地图外 ✗
        Vector2Int centerGrid = core.ResolveCoreGrid();
        go.transform.position = grid.GridToWorld(centerGrid);

        ps = go.AddComponent<ParticleSystem>();

        // 【必须先 Stop 再改 duration】
        //   ParticleSystem 一旦在播放，main.duration 是只读的 —— 直接赋值会报
        //   "Setting the duration while system is still playing is not supported" ✗
        //   AddComponent 后系统处于播放态，所以要先 Stop + Clear。
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        // ---- 主模块 ----
        var main = ps.main;
        main.duration = 5f;
        main.loop = true;
        main.startLifetime = new ParticleSystem.MinMaxCurve(lifetimeMin, lifetimeMax);
        main.startSpeed = new ParticleSystem.MinMaxCurve(riseSpeed * 0.6f, riseSpeed * 1.4f);
        main.startSize = new ParticleSystem.MinMaxCurve(particleSize * 0.5f, particleSize * 1.5f);
        main.startColor = particleColor;
        main.maxParticles = maxParticles;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.gravityModifier = -0.02f;   // 轻微负重力：让它"往上飘"而不是下落

        // ---- 发射形状：盒子，覆盖整个基地 ----
        var emission = ps.emission;
        emission.rateOverTime = spawnRate;

        var shape = ps.shape;
        shape.enabled = true;
        shape.shapeType = ParticleSystemShapeType.Box;
        float side = core.BaseSize * grid.CellSize * 0.85f;   // 稍微内缩，别撒到基地外
        shape.scale = new Vector3(side, 0.1f, side);
        shape.position = new Vector3(0f, 0.1f, 0f);

        // ---- 生命周期内：大小变化 ----
        // 【为什么曲线要这样改】
        //   旧的"0.2 → 1 → 0.3"是"从小长大再缩小"，看起来像**泡泡在膨胀** ✗
        //   粒子的正确做法是"**出生即最大、然后慢慢缩小消失**"：
        //   这样像"火星往上飘然后熄灭"，而不是"吹泡泡" ✓
        var sizeOverLife = ps.sizeOverLifetime;
        sizeOverLife.enabled = true;
        sizeOverLife.size = new ParticleSystem.MinMaxCurve(1f,
            new AnimationCurve(
                new Keyframe(0f, 1f),      // 出生就是最大
                new Keyframe(0.5f, 0.7f),
                new Keyframe(1f, 0.15f))); // 消失前几乎为 0

        // ---- 生命周期内：透明度渐隐 ----
        var colorOverLife = ps.colorOverLifetime;
        colorOverLife.enabled = true;
        var gradient = new Gradient();
        gradient.SetKeys(
            new GradientColorKey[]
            {
                new GradientColorKey(particleColor, 0f),
                new GradientColorKey(particleColor, 1f),
            },
            new GradientAlphaKey[]
            {
                new GradientAlphaKey(0f, 0f),      // 出生透明
                new GradientAlphaKey(0.9f, 0.25f), // 快速变亮
                new GradientAlphaKey(0.5f, 0.7f),
                new GradientAlphaKey(0f, 1f),      // 消失前透明
            });
        colorOverLife.color = new ParticleSystem.MinMaxGradient(gradient);

        // ---- 限制上升高度：用 Velocity over Lifetime 让它在顶部减速 ----
        // （简单做法：不限制，靠 lifetime × speed 自然停在 maxHeight 附近）
        // 想让粒子"到顶就消失"，把 lifetimeMax 调到 maxHeight / riseSpeed 即可。

        // ---- 渲染：用默认的粒子材质（不依赖任何外部资源）----
        var renderer = go.GetComponent<ParticleSystemRenderer>();
        if (renderer != null)
        {
            renderer.renderMode = ParticleSystemRenderMode.Billboard;
            renderer.material = GetDefaultParticleMaterial();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }

        ps.Play();
    }

    /// <summary>
    /// 取一个"能用的粒子材质"。
    /// 优先用 Unity 内置的 Default-Particle，没有就退回 Sprites/Default。
    /// 用 Additive 混合让粒子像"光点"而不是"白色圆片"。
    /// </summary>
    static Material cachedParticleMaterial;

    static Material GetDefaultParticleMaterial()
    {
        if (cachedParticleMaterial != null) return cachedParticleMaterial;

        Shader shader = Shader.Find("Sprites/Default");
        if (shader == null) shader = Shader.Find("Legacy Shaders/Particles/Additive");

        cachedParticleMaterial = new Material(shader) { name = "BaseEnergyParticleMat" };
        cachedParticleMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        cachedParticleMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.One);
        cachedParticleMaterial.hideFlags = HideFlags.DontSave;

        // 【关键】必须挂一张"圆形光点"贴图。
        // 不挂的话，粒子会渲染成**方块**（Sprites/Default 默认用纯白贴图）✗
        // 这里用**程序化生成的"硬边小圆点"**，而不是柔和的 circle_02：
        //   circle_02 是"柔和光晕"，粒子用了会像泡泡 ✗
        //   硬边小圆点 + 小尺寸 + 高数量 = 像"能量碎屑/火星"✓
        Texture2D dotTex = GetDotTexture();
        if (dotTex != null)
        {
            cachedParticleMaterial.SetTexture("_MainTex", dotTex);
            cachedParticleMaterial.mainTexture = dotTex;
        }

        return cachedParticleMaterial;
    }

    /// <summary>
    /// 生成一张"硬边小圆点"贴图（32×32）。
    ///
    /// 【和光晕贴图的区别】
    ///   光晕：中心亮 → 边缘**缓慢**变透明（大范围渐变）
    ///   粒子：中心实心 → 边缘**快速**变透明（小范围抗锯齿）
    ///   如果把光晕贴图用在粒子上，每个粒子都会带一圈大光晕 → 看起来像泡泡 ✗
    ///
    /// 【算法】
    ///   d = 到中心的距离
    ///   d < 0.75：完全不透明（实心圆）
    ///   d 在 0.75~1.0：快速过渡（抗锯齿）
    ///   d > 1.0：完全透明
    /// </summary>
    static Texture2D cachedDotTex;

    static Texture2D GetDotTexture()
    {
        if (cachedDotTex != null) return cachedDotTex;

        const int size = 32;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = "ParticleDot",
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
                float d = Mathf.Sqrt(dx * dx + dy * dy);

                // 实心到 0.7，然后 0.7~1.0 之间快速淡出（抗锯齿）
                float a = 1f - Mathf.SmoothStep(0.7f, 1.0f, d);

                pixels[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
            }
        }

        tex.SetPixels32(pixels);
        tex.Apply(false, false);

        cachedDotTex = tex;
        return cachedDotTex;
    }

    void Cleanup()
    {
        for (int i = transform.childCount - 1; i >= 0; i--)
        {
            Transform c = transform.GetChild(i);
            if (Application.isPlaying) Destroy(c.gameObject);
            else DestroyImmediate(c.gameObject);
        }
        ps = null;
    }
}
