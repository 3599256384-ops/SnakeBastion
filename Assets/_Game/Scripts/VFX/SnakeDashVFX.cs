using UnityEngine;

/* =====================================================================
 * 冲刺风效 —— SnakeDashVFX
 * ---------------------------------------------------------------------
 * 冲刺时在蛇头后方拖出一条"风"的痕迹 + 喷出速度线粒子。
 *
 * 【为什么是"拖尾 + 粒子"，而不是改蛇身模型】
 *   · 改模型（拉伸/变细）会破坏已经调好的跟随手感 ✗
 *   · 拖尾和粒子是**纯附加视觉**，不改蛇的任何 transform，零风险 ✓
 *   这也是游戏里表现速度最常见的做法（赛车尾迹、冲刺残影）。
 *
 * 【为什么用 TrailRenderer 而不是自己做残影】
 *   TrailRenderer 是 Unity 内置组件，按顶点历史画条带，
 *   拖尾长度/宽度/颜色曲线全都能配，比自己每帧生成残影便宜得多 ✓
 *
 * 【为什么强度跟着冲刺曲线走】
 *   冲刺是"升→峰→滑行"，如果拖尾一开就满强度、
 *   结束时突然消失，会和速度曲线脱节、显得假 ✗
 *   这里每帧读 SnakeController 的冲刺强度，让拖尾透明度跟着速度一起淡出 ✓
 *
 * 【怎么持久化调参】（重要）
 *   本组件由 SnakeController 在运行时 AddComponent 到蛇头（蛇头是 Instantiate 出来的，
 *   编辑器里没有真实实例可挂）。运行时挂的组件**没法在 Inspector 里预先调参** ✗
 *   所以真正的配置入口在 SnakeController 上（dashVFX : SnakeDashVFX.Config 字段组），
 *   由 SnakeController 调用 ApplyConfig() 传进来 ✓
 *   本类不带 [SerializeField] 可调字段（那样改了也没人看得到），一律以传入的 config 为准。
 * ===================================================================== */
public class SnakeDashVFX : MonoBehaviour
{
    [Header("依赖")]
    [SerializeField] SnakeController snake;

    /// <summary>
    /// 冲刺风效的全部可调参数（由 SnakeController 持有并传入）。
    ///
    /// 【为什么用一个结构体而不是十几个散参数】
    ///   散参数调用会变成"12 个位置参数"，极容易传错顺序、也完全看不出哪个是什么 ✗
    ///   用结构体 + 字段名，调用处一眼可读，加参数也不破坏调用点 ✓
    /// </summary>
    [System.Serializable]
    public struct Config
    {
        // 【注意：这里不用 [Header]】
        //   [Header] 在"结构体内部字段"上的支持不稳定（Unity 各版本表现不一），
        //   可能不显示、也可能报警告。所以只用字段名的语义让它自解释 ✓
        public Color trailStartColor;      // 拖尾起点色（淡青，像风）
        public Color trailEndColor;        // 拖尾终点色（透明收尾）
        public float trailTime;            // 拖尾存留时长（短=利落）
        public float trailStartWidth;      // 起点宽度
        public float trailEndWidth;        // 终点宽度（收成尖，像风刃）

        public Texture2D particleTexture;  // 粒子贴图（建议 flare_01.png）
        public Color particleColor;        // 粒子颜色
        public float particleRate;         // 满强度时每秒喷多少
        public float particleLifetime;     // 粒子存活时长
        public float particleSize;         // 粒子大小
        public float particleSpeed;        // 粒子初速

        /// <summary>一套能直接用的默认值（SnakeController 的字段初始值用它）。</summary>
        public static Config Default => new Config
        {
            // 【配色/尺寸都往"看得见"调】
            //   上一版实测看不到：拖尾宽度 0.22 被 widthMultiplier 乘成 0.02、
            //   颜色 alpha 0.75 又不发光，在明亮地面上几乎不可见 ✗
            //   现在：更亮更饱和的青白 + 更粗 + 更长 + 粒子更多
            trailStartColor = new Color(0.7f, 0.95f, 1f, 0.95f),   // 近白青，高不透明度
            trailEndColor = new Color(0.4f, 0.8f, 1f, 0f),          // 尾巴淡出
            trailTime = 0.35f,          // 0.22 → 0.35：留得更久，0.6 秒冲刺里能看清
            trailStartWidth = 0.45f,    // 0.22 → 0.45：明显变粗
            trailEndWidth = 0.05f,
            particleTexture = null,     // 留空用白点；建议在 Inspector 拖 flare_01.png
            particleColor = new Color(0.8f, 0.95f, 1f, 0.9f),
            particleRate = 120f,        // 60 → 120：更密
            particleLifetime = 0.45f,
            particleSize = 0.2f,        // 0.12 → 0.2：更大
            particleSpeed = 2f,         // 1.2 → 2：喷得更快
        };
    }

    Config cfg;

    TrailRenderer trail;
    ParticleSystem ps;
    ParticleSystem.EmissionModule emission;

    float currentIntensity;   // 0~1：当前冲刺强度（1 = 峰值）

    /// <summary>
    /// 由 SnakeController 在 AddComponent 之后立刻调用，把 Inspector 上配好的参数灌进来。
    ///
    /// 【为什么要这个入口】组件是运行时挂到蛇头的，玩家改不了它的 Inspector；
    ///   把配置放到 SnakeController（场景对象，可持久调参）再由这里灌入，
    ///   就同时得到"自动挂载"和"可调参"两个好处 ✓
    /// </summary>
    public void ApplyConfig(SnakeController owner, Config config)
    {
        snake = owner;
        cfg = config;

        // 【关键：不要在这里 Destroy 再重建】
        //   Destroy() 是**延迟到帧末**才真正销毁，而紧接着 BuildTrail() 里的
        //   GetComponent<TrailRenderer>() 拿到的仍然是那个"待销毁"的旧组件 →
        //   配置写进了旧组件，帧末旧组件被销毁，拖尾就彻底没了 ✗
        //   （这就是"完全看不到风效"的真正原因）
        //
        //   正确做法：组件只创建一次，之后只更新参数（幂等）。
        EnsureTrail();
        EnsureParticles();
        ApplyTrailConfig();
        ApplyParticleConfig();
    }

    /// <summary>确保 TrailRenderer 存在（只创建，不销毁）。</summary>
    void EnsureTrail()
    {
        if (trail == null) trail = gameObject.GetComponent<TrailRenderer>();
        if (trail == null) trail = gameObject.AddComponent<TrailRenderer>();
    }

    /// <summary>确保 ParticleSystem 存在（只创建，不销毁）。</summary>
    void EnsureParticles()
    {
        if (ps == null) ps = gameObject.GetComponent<ParticleSystem>();
        if (ps == null) ps = gameObject.AddComponent<ParticleSystem>();
    }

    void Start()
    {
        if (snake == null) snake = FindObjectOfType<SnakeController>();

        // 没走 ApplyConfig（比如手动挂本组件的场合）：用默认配置
        if (trail == null && ps == null)
        {
            cfg = Config.Default;
            ApplyConfig(snake, cfg);
        }
    }

    /// <summary>把 cfg 里的拖尾参数写进 TrailRenderer（不创建组件，由 EnsureTrail 负责）。</summary>
    void ApplyTrailConfig()
    {
        if (trail == null) return;

        trail.time = cfg.trailTime;
        trail.startWidth = cfg.trailStartWidth;
        trail.endWidth = cfg.trailEndWidth;
        // 【顶点间距要小】冲刺时每帧位移约 0.17 单位（3.5× 速度），
        //   间距设 0.06 只在帧率稳定时才够；改成 0.02 保证任何帧率都连续 ✓
        trail.minVertexDistance = 0.02f;
        trail.autodestruct = false;
        trail.emitting = false;            // 默认不喷，冲刺时才开

        // 【对齐方式必须是 View！】这是"完全看不见"的真正原因之一：
        //   · View     = 条带永远正对相机 → 俯视 2D 视角下才是"一条宽带" ✓
        //   · TransformZ = 条带侧对相机 → 俯视时厚度接近 0，等于完全透明 ✗
        //   之前我误判成"View 会变细"，改成了 TransformZ，结果把拖尾彻底弄没了。
        trail.alignment = LineAlignment.View;
        trail.textureMode = LineTextureMode.Stretch;

        // 【为什么用 Sprites/Default】拖尾是纯色条带，不需要光照；
        //   用 URP Lit 会让它受光影响、颜色变暗，看不出"风"的通透感 ✗
        //   （项目里 BaseEnergyParticles 也用这个 shader 且能正常显示，已验证可用）
        if (trail.sharedMaterial == null)
        {
            Shader sh = Shader.Find("Sprites/Default");
            if (sh == null) sh = Shader.Find("Universal Render Pipeline/Unlit");
            if (sh == null) sh = Shader.Find("Legacy Shaders/Particles/Alpha Blended");
            if (sh != null)
            {
                var mat = new Material(sh) { name = "DashTrailMat" };
                mat.SetColor("_Color", Color.white);   // Sprites/Default 用 _Color 整体着色
                // 【关键：强制走透明队列 3000】
                //   如果不设，材质默认队列可能是不透明（2000），
                //   和地面/蛇身抢深度时会被判"在后面"而整条不画 ✗
                mat.renderQueue = 3000;
                trail.material = mat;
            }
        }

        trail.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        trail.receiveShadows = false;

        // 【渲染顺序调大】让拖尾盖在场景之上（同队列内按 sortingOrder 排）
        //   俯视视角下蛇身贴地，拖尾和它在同一高度，容易被挤出画面
        trail.sortingOrder = 10;

        // 颜色渐变：起点亮、终点透明（自然消散）
        var grad = new Gradient();
        grad.SetKeys(
            new[] {
                new GradientColorKey(cfg.trailStartColor, 0f),
                new GradientColorKey(cfg.trailStartColor, 1f)
            },
            new[] {
                new GradientAlphaKey(cfg.trailStartColor.a, 0f),
                new GradientAlphaKey(cfg.trailEndColor.a, 1f)
            });
        trail.colorGradient = grad;
    }

    /// <summary>把 cfg 里的粒子参数写进 ParticleSystem（不创建组件）。</summary>
    void ApplyParticleConfig()
    {
        if (ps == null) return;

        var main = ps.main;
        main.duration = 1f;
        main.loop = true;
        main.startLifetime = cfg.particleLifetime;
        main.startSpeed = cfg.particleSpeed;
        main.startSize = cfg.particleSize;
        main.startColor = cfg.particleColor;
        main.gravityModifier = 0f;             // 无重力：速度线不该往下掉
        main.simulationSpace = ParticleSystemSimulationSpace.World;  // 世界空间：粒子留在原地形成"风痕"
        main.maxParticles = 200;

        var emissionModule = ps.emission;
        emissionModule.rateOverTime = 0f;      // 默认不喷，靠强度控制
        emission = emissionModule;

        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Sphere;
        shape.radius = 0.15f;

        // 大小随生命周期衰减（喷出来大、消失时小）
        var sizeOverLife = ps.sizeOverLifetime;
        sizeOverLife.enabled = true;
        sizeOverLife.size = new ParticleSystem.MinMaxCurve(1f,
            AnimationCurve.EaseInOut(0f, 1f, 1f, 0.2f));

        // 颜色随生命周期淡出
        var colOverLife = ps.colorOverLifetime;
        colOverLife.enabled = true;
        var fade = new Gradient();
        fade.SetKeys(
            new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(0.8f, 0f), new GradientAlphaKey(0f, 1f) });
        colOverLife.color = new ParticleSystem.MinMaxGradient(fade);

        // 贴图
        var renderer = ps.GetComponent<ParticleSystemRenderer>();
        if (renderer != null)
        {
            // 【用 Sprites/Default 而不是 URP Particles/Unlit】
            //   URP 的粒子 shader 需要专门的材质属性（_BaseMap + 正确的 Keyword），
            //   代码里手搓容易漏 Keyword → 粒子变成全透明，完全看不见 ✗
            //   Sprites/Default 是已验证可用的（BaseEnergyParticles 就用它）✓
            Shader sh = Shader.Find("Sprites/Default");
            if (sh == null) sh = Shader.Find("Legacy Shaders/Particles/Alpha Blended");
            if (sh == null) sh = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            if (sh != null)
            {
                var mat = new Material(sh) { name = "DashParticleMat" };
                mat.SetColor("_Color", Color.white);
                if (cfg.particleTexture != null)
                {
                    mat.SetTexture("_MainTex", cfg.particleTexture);
                    mat.SetTexture("_BaseMap", cfg.particleTexture);
                }
                mat.renderQueue = 3000;    // 透明队列，避免被不透明物件遮住
                renderer.material = mat;
            }

            renderer.renderMode = ParticleSystemRenderMode.Billboard;  // 永远正对相机（俯视也能看见）
            renderer.sortingOrder = 11;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            // 【必须有材质】ParticleSystemRenderer 默认材质在 URP 下常是粉色/不可见
            renderer.enabled = true;
        }

        // 【不要 Stop()！】这是粒子完全看不到的原因：
        //   Stop() 会让整个 ParticleSystem 进入 stopped 状态，
        //   之后即使把 emission.rateOverTime 调大，系统也不会自动恢复播放 ✗
        //   正确做法：保持 Play()，靠 rateOverTime = 0 来控制"不喷"。
        //   （rateOverTime = 0 时粒子系统仍在运行，但一个粒子都不生成，视觉上等于关闭）
        ps.Play();
        // 立刻清掉可能残留的旧粒子，避免第一次冲刺时突然冒一堆
        ps.Clear();
    }

    void Update()
    {
        if (snake == null) return;

        // 【强度跟速度曲线走】冲刺强度 = 当前倍率在 [1, 峰值] 区间里的归一化位置
        //   这样加速时拖尾渐显、滑行时渐隐，和速度完全同步 ✓
        bool dashing = snake.IsDashing;
        float target = dashing ? snake.DashIntensity01 : 0f;

        // 平滑一下：避免开关瞬间跳变（冲刺刚开始/结束那一帧）
        currentIntensity = Mathf.Lerp(currentIntensity, target, 1f - Mathf.Exp(-14f * Time.deltaTime));

        if (trail != null)
        {
            trail.emitting = currentIntensity > 0.05f;

            // 【不要用 widthMultiplier】
            //   widthMultiplier 是**乘在 startWidth/endWidth 上的**：
            //     强度 0.1 时，实际宽度 = 0.22 × 0.1 = 0.022 → 几乎看不见 ✗
            //   改成"宽度随强度在 40%~100% 之间变化"，保底也不会细到消失 ✓
            float w = Mathf.Lerp(0.4f, 1f, currentIntensity);
            trail.widthMultiplier = w;
        }

        if (ps != null)
        {
            emission.rateOverTime = cfg.particleRate * currentIntensity;
        }
    }

    void OnDestroy()
    {
        // 运行时创建的材质要手动释放，否则反复进出 Play 会泄漏
        if (trail != null && trail.material != null) Destroy(trail.material);
        if (ps != null)
        {
            var r = ps.GetComponent<ParticleSystemRenderer>();
            if (r != null && r.material != null) Destroy(r.material);
        }
    }
}
