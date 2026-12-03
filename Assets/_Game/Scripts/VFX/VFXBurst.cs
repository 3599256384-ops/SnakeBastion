using UnityEngine;

/* =====================================================================
 * 撞击特效 命中特效池 VFXBurst（静态工具）
 * ---------------------------------------------------------------------
 * 在指定世界坐标"炸"出一小团粒子，短暂显示后自动回收。
 *
 * 【为什么做成静态工具 + 对象池，而不是每次 new GameObject】
 *   冲刺撞击可能连续发生（一秒钟撞好几只敌人）。
 *   每次都 Instantiate + Destroy 一个粒子系统会持续制造 GC 垃圾，
 *   还会反复重建材质/贴图 → 卡顿 ✗
 *   这里预建固定数量（默认 8 个）的粒子系统轮流复用 ✓
 *
 * 【为什么用粒子而不是 Mesh】
 *   前面做能量球光晕时踩过坑：URP 下很多 shader 找不到会变成粉色。
 *   这里用**项目里已验证可用**的组合：
 *     · 粒子系统（BaseEnergyParticles / SnakeDashVFX 都在用，正常显示）
 *     · Sprites/Default shader + _SrcBlend/_DstBlend 显式设混合模式
 *     · 程序化生成的硬边圆点贴图
 *   这三样是踩过坑之后确认能用的组合 ✓
 * ===================================================================== */
public static class VFXBurst
{
    // 预建的粒子系统数量（同时最多几团特效）
    const int PoolSize = 8;

    static ParticleSystem[] pool;
    static int cursor;
    static Texture2D dotTex;

    /// <summary>
    /// 在 worldPos 处播放一次撞击特效。
    /// color 决定粒子颜色（咬敌人用暖橙红，撞地形可以用青色等）。
    /// </summary>
    public static void Play(Vector3 worldPos, Color color, int count = 18, float size = 0.28f, float speed = 4.5f)
    {
        EnsurePool();

        ParticleSystem ps = pool[cursor];
        cursor = (cursor + 1) % PoolSize;

        if (ps == null) return;

        // 位置
        ps.transform.position = worldPos;

        // 每次调用都要重设参数（池里的系统是复用的，上一轮的参数不能留）
        var main = ps.main;
        // 【注意】改 duration / loop 这类"结构参数"前必须先 Stop，
        //   否则会报 "Setting the duration while system is still playing" ✗
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        main.duration = 0.5f;
        main.loop = false;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.22f, 0.42f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(speed * 0.5f, speed);
        main.startSize = new ParticleSystem.MinMaxCurve(size * 0.6f, size * 1.3f);
        main.startColor = color;
        main.gravityModifier = 0.6f;     // 轻微下落，像碎屑
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = 64;

        // 爆发式发射：一次性喷 count 个，不持续
        var em = ps.emission;
        em.enabled = true;
        em.rateOverTime = 0f;
        em.SetBursts(new[]
        {
            new ParticleSystem.Burst(0f, (short)count)
        });

        // 形状：球体全向炸开
        var shape = ps.shape;
        shape.enabled = true;
        shape.shapeType = ParticleSystemShapeType.Sphere;
        shape.radius = 0.12f;

        // 大小随生命缩小
        var sizeLife = ps.sizeOverLifetime;
        sizeLife.enabled = true;
        sizeLife.size = new ParticleSystem.MinMaxCurve(1f,
            AnimationCurve.EaseInOut(0f, 1f, 1f, 0.1f));

        // 颜色淡出
        var colLife = ps.colorOverLifetime;
        colLife.enabled = true;
        var grad = new Gradient();
        grad.SetKeys(
            new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0f, 1f) });
        colLife.color = new ParticleSystem.MinMaxGradient(grad);

        ps.Play();
    }

    // ===== 内部：懒加载建池 =====
    static void EnsurePool()
    {
        if (pool != null && pool.Length == PoolSize) return;

        pool = new ParticleSystem[PoolSize];
        cursor = 0;

        // 【为什么挂到一个隐藏的根物体下】场景里不建根会满地都是散落的粒子系统，
        //   Hierarchy 又脏又难找。统一放 "VFX_Bursts" 下便于管理 ✓
        GameObject root = GameObject.Find("VFX_Bursts");
        if (root == null)
        {
            root = new GameObject("VFX_Bursts");
            Object.DontDestroyOnLoad(root);   // 跨场景（主菜单→游戏）都要用
        }

        Shader sh = Shader.Find("Sprites/Default");
        if (sh == null) sh = Shader.Find("Legacy Shaders/Particles/Alpha Blended");
        if (sh == null)
        {
            Debug.LogError("【特效】找不到可用 shader，撞击特效不可用。");
            return;
        }

        for (int i = 0; i < PoolSize; i++)
        {
            var go = new GameObject($"Burst_{i}");
            go.transform.SetParent(root.transform, false);

            var ps = go.AddComponent<ParticleSystem>();
            // 先停，避免下面设参数时报 duration 警告
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            // 播放完自动停（不循环）
            var main = ps.main;
            main.loop = false;
            // 【注意】playOnAwake 在 ParticleSystem 上，不在 MainModule 里 ✗
            ps.playOnAwake = false;

            // ---- 渲染设置：照抄项目里已验证可用的组合 ----
            var renderer = go.GetComponent<ParticleSystemRenderer>();
            if (renderer != null)
            {
                var mat = new Material(sh) { name = "HitBurstMat" };
                // 【关键】必须显式设混合模式，否则粒子会渲染成粉色/实色方块 ✗
                mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.One);
                if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);

                // 【关键】必须有贴图，否则粒子是纯白方块 ✗
                if (dotTex == null) dotTex = MakeHardDot(32);
                mat.SetTexture("_MainTex", dotTex);
                mat.mainTexture = dotTex;

                mat.renderQueue = 3000;
                renderer.material = mat;

                renderer.renderMode = ParticleSystemRenderMode.Billboard;
                renderer.sortingOrder = 20;   // 盖在蛇身/敌人之上
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
            }

            pool[i] = ps;
        }
    }

    /// <summary>程序化生成"硬边小圆点"贴图（和 BaseEnergyParticles 同款做法）。</summary>
    static Texture2D MakeHardDot(int size)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = "HitBurstDot",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
        };

        float half = (size - 1) * 0.5f;
        var px = new Color[size * size];

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = (x - half) / half;
                float dy = (y - half) / half;
                float d = Mathf.Sqrt(dx * dx + dy * dy);
                // 硬边：0.75 以内实心，0.75~0.95 快速过渡（抗锯齿）
                float a = 1f - Mathf.SmoothStep(0.75f, 0.95f, d);
                px[y * size + x] = new Color(1f, 1f, 1f, a);
            }
        }

        tex.SetPixels(px);
        tex.Apply();
        return tex;
    }
}
