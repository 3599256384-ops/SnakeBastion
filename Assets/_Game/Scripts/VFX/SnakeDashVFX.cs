using UnityEngine;

/* =====================================================================
 * 冲刺风效 —— SnakeDashVFX（极简版）
 * ---------------------------------------------------------------------
 * 一个粒子特效，跟着蛇头走。冲刺时开，不冲刺时关。就这么简单。
 *
 * 【为什么不用 TrailRenderer / LineRenderer】
 *   都试过了，问题一堆：
 *     · TrailRenderer 的顶点存在物体局部空间，物体每帧被平移到蛇头时，
 *       所有顶点跟着一起平移 → 整条拖尾压成一个点，看起来"红一下就没了" ✗
 *     · LineRenderer 要自己维护位置队列，代码复杂且还要处理淘汰、阈值、坐标系
 *   而"粒子从蛇头喷出来"这个效果，粒子系统天然就做得到，
 *   粒子用 World 空间，生成后就留在原处 → 自然形成一条"风痕" ✓
 *
 * 【为什么是独立物体，不挂在蛇头节点下】
 *   蛇头 prefab 的 localScale = (1.5, 1.3, 1.65)，且 SnakeController 每帧还会重写
 *   localScale（生长动画 × 血量缩放）。挂上去粒子会被拉伸失真 ✗
 *   独立物体 scale = 1，每帧只同步位置，最干净 ✓
 * ===================================================================== */
public class SnakeDashVFX : MonoBehaviour
{
    /// <summary>冲刺风效参数（由 SnakeController 持有并传入，方便在 Inspector 调）。</summary>
    [System.Serializable]
    public struct Config
    {
        public Color color;         // 粒子颜色（淡青，像风）
        public float size;          // 粒子大小
        public float rate;          // 冲刺时每秒喷多少
        public float lifetime;      // 粒子存活时长（决定"风痕"能拖多长）
        public float speed;         // 粒子初速
        public float radius;        // 发射半径（从蛇头周围多大范围喷出）
        public Texture2D texture;   // 贴图（留空会回退到项目自带的 flare_01）
        // 粒子沿运动方向的拉伸倍数：
        //   1 = 不拉伸（圆点）；3~6 = 拉成"速度线"，像风划过 ✓
        //   这是做出"线条感"的关键 —— 换贴图只能让它变柔和，拉长才能变成风。
        public float stretch;
        // 拉伸方向的速度缩放：粒子移动越快，拉得越长（更有速度感）
        public float stretchSpeedScale;

        public static Config Default => new Config
        {
            // 【尺寸/数量都放大】（玩家反馈：颜色偏淡、范围偏小、不明显）
            //   · size 0.5 → 1.1：粒子直径翻倍，一眼能看到
            //   · rate 90 → 160：更密，"风"的感觉更足
            //   · radius 0.3 → 0.55：发射范围更大，盖住蛇头周围
            //   · lifetime 0.4 → 0.5：拖得更长
            //   · speed 3.5 → 4.5：喷得更远
            //   · alpha 0.85 → 1.0：不透明，颜色更实
            color = new Color(0.78f, 0.96f, 1f, 1f),
            size = 1.1f,
            rate = 160f,
            lifetime = 0.5f,
            speed = 4.5f,
            radius = 0.55f,
            texture = null,
            stretch = 4f,               // 拉成 4 倍长条 → 线形
            stretchSpeedScale = 0.35f,
        };
    }

    SnakeController snake;
    Config cfg;
    ParticleSystem ps;
    ParticleSystem.EmissionModule emission;
    bool built;

    public void ApplyConfig(SnakeController owner, Config config)
    {
        snake = owner;
        cfg = config;
        Build();
    }

    void Start()
    {
        if (snake == null) snake = FindObjectOfType<SnakeController>();
        if (!built)
        {
            if (cfg.rate <= 0f) cfg = Config.Default;   // 没配过就用默认
            Build();
        }
    }

    void Build()
    {
        if (built) return;
        built = true;

        transform.localScale = Vector3.one;
        transform.rotation = Quaternion.identity;

        ps = GetComponent<ParticleSystem>();
        if (ps == null) ps = gameObject.AddComponent<ParticleSystem>();

        // 【必须先 Stop 再改 duration】
        //   ParticleSystem 一旦在播放，main.duration 是只读的 —— 直接赋值会报
        //   "Setting the duration while system is still playing is not supported" ✗
        //   StopEmittingAndClear = 停止发射并清空已有粒子，之后才能安全改参数。
        //   （这是每次启动都刷 2 条警告的原因之一）
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        var main = ps.main;
        main.duration = 1f;
        main.loop = true;
        main.startLifetime = cfg.lifetime;
        main.startSpeed = cfg.speed;
        main.startSize = cfg.size;
        main.startColor = cfg.color;
        main.gravityModifier = 0f;                    // 无重力：风不该往下掉
        main.simulationSpace = ParticleSystemSimulationSpace.World;  // 世界空间：粒子留在原地形成风痕
        main.maxParticles = 300;
        // 冲刺结束后不要立刻销毁已有粒子，让它们自然淡出
        main.stopAction = ParticleSystemStopAction.None;

        emission = ps.emission;
        emission.rateOverTime = 0f;      // 默认不喷，冲刺时才开

        // 【发射形状：半球，朝"身后"喷】
        //   为什么不用 Sphere（全向）：全向喷看起来像爆炸/光环，不像风 ✗
        //   用 Cone 朝后方，配合 StretchedBillboard 拉伸，就是"风从身边划过"的样子 ✓
        //   注意：这里方向是局部 -Z，由 Update 里的 transform.rotation 对齐蛇头反向。
        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = 35f;                    // 锥角：越大越散
        shape.radius = cfg.radius;            // 底面半径
        shape.rotation = new Vector3(-90f, 0f, 0f);  // 让锥体指向局部 -Z（后方）

        // 大小随生命周期缩小（喷出来大、消失时小）
        var sizeOverLife = ps.sizeOverLifetime;
        sizeOverLife.enabled = true;
        sizeOverLife.size = new ParticleSystem.MinMaxCurve(1f,
            AnimationCurve.EaseInOut(0f, 1f, 1f, 0.15f));

        // 颜色随生命周期淡出
        var colOverLife = ps.colorOverLifetime;
        colOverLife.enabled = true;
        var fade = new Gradient();
        fade.SetKeys(
            new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0f, 1f) });
        colOverLife.color = new ParticleSystem.MinMaxGradient(fade);

        // 渲染：用项目已验证可用的 Sprites/Default
        var renderer = ps.GetComponent<ParticleSystemRenderer>();
        if (renderer != null)
        {
            Shader sh = Shader.Find("Sprites/Default");
            if (sh == null) sh = Shader.Find("Legacy Shaders/Particles/Alpha Blended");
            if (sh == null) sh = Shader.Find("Universal Render Pipeline/Unlit");
            if (sh != null)
            {
                var mat = new Material(sh) { name = "DashParticleMat" };
                mat.SetColor("_Color", Color.white);

                // 贴图：优先用 cfg 里配的；没配就自动加载项目自带的 flare_01
                //   【为什么要默认贴图】没有贴图时粒子是**硬边白方块**（截图里那个样子），
                //   配上柔和圆光贴图才有"风"的质感 ✓
                Texture2D tex = cfg.texture != null ? cfg.texture : LoadDefaultTexture();
                if (tex != null)
                {
                    mat.SetTexture("_MainTex", tex);
                    mat.SetTexture("_BaseMap", tex);
                }

                mat.renderQueue = 3000;    // 透明队列，别被地面挡住
                renderer.material = mat;
            }

            // 【关键：拉成速度线，而不是圆点】
            //   Stretch = 粒子按自身速度方向拉伸，
            //   配合 lengthScale / velocityScale 控制"速度越快越细长"，才能做出风的线条感 ✓
            //   用 Billboard 永远是圆点/方块，怎么调都不像风 ✗
            //   注意枚举名是 ParticleSystemRenderMode.Stretch（不是 StretchedBillboard）
            renderer.renderMode = ParticleSystemRenderMode.Stretch;
            renderer.lengthScale = cfg.stretch;                 // 拉伸倍数
            renderer.velocityScale = cfg.stretchSpeedScale;     // 速度对长度的影响
            renderer.cameraVelocityScale = 0f;                  // 不因相机移动而拉伸

            renderer.sortingOrder = 11;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }

        // 【不要 Stop()】Stop 会让系统进入 stopped 状态，之后调 rateOverTime 也不恢复 ✗
        ps.Play();
        ps.Clear();
    }

    void Update()
    {
        if (snake == null || !built) return;

        // 跟着蛇头走（只跟位置，scale 恒为 1）
        Vector3 head = snake.HeadViewWorldPos;
        transform.position = head;

        // 【朝向：让锥形粒子朝"蛇身后方"喷】
        //   shape 的锥体指向局部 -Z，所以把物体的 forward 设成"蛇头的反方向"，
        //   粒子就会向后喷出，形成"风从身边划过"的效果 ✓
        Vector3 dir = snake.MoveDirectionWorld;
        if (dir.sqrMagnitude > 0.0001f)
        {
            transform.rotation = Quaternion.LookRotation(-dir, Vector3.up);
        }

        // 冲刺 → 喷；不冲刺 → 不喷（已喷出的粒子会自然淡出消失）
        emission.rateOverTime = snake.IsDashing ? cfg.rate : 0f;
    }

    // 默认贴图缓存（static：全局只加载一次）
    static Texture2D cachedDefaultTex;
    static bool defaultTexTried;

    /// <summary>
    /// 加载项目自带的柔和光晕贴图（Kenney Particle Pack 的 flare_01）。
    ///
    /// 【为什么用 Resources.Load 而不是序列化引用】
    ///   贴图在 Assets/_Game/VFX/Textures/ 下，不在 Resources 目录里，
    ///   Resources.Load 加载不到。所以这里用 UnityEditor 的 AssetDatabase（仅编辑器）
    ///   + 兜底：运行时如果拿不到，就用程序化生成的柔光贴图。
    ///
    /// 【为什么还要"程序化生成"兜底】
    ///   直接依赖美术资源路径很脆（改名/移动就失效）。
    ///   程序化生成一张"中心亮、边缘透明"的径向渐变图，一定能拿到，
    ///   视觉上就是柔和圆光，足够做出风的质感 ✓
    /// </summary>
    static Texture2D LoadDefaultTexture()
    {
        if (defaultTexTried) return cachedDefaultTex;
        defaultTexTried = true;

        // ① 先试 Resources（如果以后把贴图放进 Resources 目录就能直接命中）
        cachedDefaultTex = Resources.Load<Texture2D>("VFX/flare_01");
        if (cachedDefaultTex != null) return cachedDefaultTex;

        // ② 程序化生成径向渐变柔光（不依赖任何外部资源，最稳）
        cachedDefaultTex = GenerateSoftCircle(64);
        return cachedDefaultTex;
    }

    /// <summary>
    /// 程序化生成一张"中心白、向外渐隐到透明"的柔光贴图。
    ///
    /// 【原理】对每个像素算到中心的距离 d（0~1），alpha = 1 - smoothstep(0, 1, d)。
    ///   smoothstep 让边缘过渡更自然（不是线性硬切），看起来像真正的光晕 ✓
    /// 【为什么是 64×64】粒子本来就小，64 足够；再大只是浪费显存和采样。
    /// </summary>
    static Texture2D GenerateSoftCircle(int size)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = "DashSoftCircle",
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
                float d = Mathf.Sqrt(dx * dx + dy * dy);      // 0（中心）→ 1（边缘）

                // smoothstep 反向：中心 1、边缘 0
                float a = 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(d));
                a *= a;                                       // 再平方：让边缘更透，中心更集中
                px[y * size + x] = new Color(1f, 1f, 1f, a);
            }
        }

        tex.SetPixels(px);
        tex.Apply();
        return tex;
    }

    void OnDestroy()
    {
        if (ps != null)
        {
            var r = ps.GetComponent<ParticleSystemRenderer>();
            if (r != null && r.material != null) Destroy(r.material);
        }
    }
}
