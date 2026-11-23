using UnityEngine;
using UnityEditor;

/* =====================================================================
 * 能量球光晕 OrbGlowSetup（编辑器专用）—— 第 5 版
 * ---------------------------------------------------------------------
 * =====================================================================
 * 【前四次全部失败的完整记录】（每次都是真实的坑）
 * =====================================================================
 * ✗ 1. Mesh Sphere + "Legacy Shaders/Particles/Additive"
 *      → 巨大粉色球
 *      因为：URP 下没有这个 shader，Unity 回退 Missing 材质（粉色）✗
 *
 * ✗ 2. ParticleSystem + Sprites/Default（没设混合模式）
 *      → 粉色方块
 *      因为：没设 _SrcBlend/_DstBlend，没设 mainTexture ✗
 *
 * ✗ 3. 粒子补齐混合模式（照抄 BaseEnergyParticles）
 *      → 仍不对
 *      因为：prefab 里粒子运行时自动播放，编辑器脚本 Stop 管不到 ✗
 *
 * ✗ 4. 改模型材质加自发光（emissiveFactor）
 *      → 整个球变粉色
 *      因为：new Material(src) 复制 glTFast 材质后，
 *            glTFast 的 shader 依赖内部 CBUFFER/keyword 状态，
 *            复制品无法正常工作 → Missing 效果（粉色）✗
 *
 * ✓ 5. 本方案：**用项目里已经验证可用的 URP Lit shader，
 *      新建一个独立的 .mat 资产**，套在一个独立的光晕球上。
 *      · 不复制、不修改模型材质 → 模型保持原样 ✓
 *      · 用和 M_Energy/M_Core 等 7 个现有材质**完全相同的 shader guid**
 *        （933532a4fcc9baf4fa0491de14d08ed7 = URP/Lit），它们都能正常显示 ✓
 *      · 材质设为"加色透明"（Surface=Transparent, SrcBlend=SrcAlpha, DstBlend=One）
 *        → 淡淡一层辉光，不遮挡球体本身 ✓
 * ===================================================================== */
public static class OrbGlowSetup
{
    const string MenuRoot = "SnakeBastion/";
    const string PrefabPath = "Assets/_Game/Prefabs/EnergyOrb.prefab";
    const string MatDir = "Assets/_Game/Materials";
    const string MatPath = "Assets/_Game/Materials/M_OrbGlow.mat";
    const string GlowChildName = "Glow";

    // 【关键】URP/Lit 的 shader guid —— 项目里 7 个材质都用它，全部正常显示
    const string UrpLitGuid = "933532a4fcc9baf4fa0491de14d08ed7";

    // ---- 可调参数 ----
    // 【光晕的世界直径】必须**比本体大**才看得见。
    //   本体直径 = 模型 2.0 × 根 scale。根 scale 会变（玩家调过 0.27 → 0.15），
    //   所以这里不用绝对值，改成"本体的倍数"，脚本运行时按实际根 scale 算。
    //   1.2 倍 = 刚好包在外面的一层薄光 ✓（玩家选的比例）
    const float GlowDiameterRatio = 1.2f;
    // 模型原始直径（a_crystal_planet.glb 的包围盒是 2×2×2）
    const float ModelRawDiameter = 2.0f;
    // 【透明度】普通 Alpha 混合模式下，alpha = "光晕色占多少比例"
    //   0.12 = 只有 12% 光晕色、88% 背景（太透，玩家反馈"看不到光晕"）
    //   0.22 = 22%（在 Additive 模式下会糊住球，但在 Alpha 模式下可以先试这个）
    //   推荐区间 0.15 ~ 0.22
    //   ⚠️ 这个值只是"脚本重跑时写入材质的默认值"。
    //      日常微调请直接改 M_OrbGlow.mat 的 Base Color 的 A（不用重跑脚本）✓
    static readonly Color GlowColor = new Color(0.45f, 0.8f, 1f, 0.12f);

    [MenuItem(MenuRoot + "47. 给能量球加淡光晕（URP Lit 加色球）", false, 47)]
    public static void Apply()
    {
        if (Application.isPlaying)
        {
            Debug.LogWarning("【光晕】请先退出 Play 模式。");
            return;
        }

        // ===== ① 先找 shader（找不到就直接退出，绝不留粉色垃圾）=====
        Shader litShader = FindUrpLit();
        if (litShader == null)
        {
            Debug.LogError("【光晕】找不到 URP/Lit shader，中止（避免产生粉色材质）。");
            return;
        }
        Debug.Log($"【光晕】使用 shader：{litShader.name}");

        // ===== ② 创建/更新材质资产 =====
        Material mat = CreateOrUpdateGlowMaterial(litShader);
        if (mat == null)
        {
            Debug.LogError("【光晕】材质创建失败。");
            return;
        }

        // ===== ③ 往 prefab 里加光晕球 =====
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        if (prefab == null)
        {
            Debug.LogError($"【光晕】找不到 {PrefabPath}");
            return;
        }
        if (Selection.activeObject == prefab) Selection.activeObject = null;

        GameObject root = PrefabUtility.LoadPrefabContents(PrefabPath);
        try
        {
            // 幂等：删旧 Glow
            Transform old = root.transform.Find(GlowChildName);
            if (old != null) Object.DestroyImmediate(old.gameObject);

            float parentScale = Mathf.Max(0.001f, root.transform.localScale.x);

            // 【缩放换算：按"本体的倍数"算，自动适应根 scale 的变化】
            //   本体世界直径 = 模型原始直径(2.0) × 根 scale
            //   目标光晕直径 = 本体直径 × GlowDiameterRatio
            //   Unity 内置 Sphere 直径 = 1，放在根下：世界直径 = localScale × parentScale
            //
            //   所以：
            //     localScale = (2.0 × parentScale × Ratio) / parentScale
            //                = 2.0 × Ratio        ← parentScale 约掉了！
            //
            //   【为什么这样最稳】根 scale 从 0.27 改到 0.15，local 依然是 2.4，
            //   光晕永远保持本体的 1.2 倍，不用每次改脚本 ✓
            float bodyDiaWorld = ModelRawDiameter * parentScale;
            float glowDiaWorld = bodyDiaWorld * GlowDiameterRatio;
            float local = glowDiaWorld / parentScale;   // = ModelRawDiameter × Ratio

            Debug.Log($"【光晕】根scale={parentScale:F2} → 本体直径{bodyDiaWorld:F3} " +
                      $"× {GlowDiameterRatio} = 光晕直径{glowDiaWorld:F3}，localScale={local:F3}");

            var glow = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            glow.name = GlowChildName;
            glow.transform.SetParent(root.transform, false);
            glow.transform.localPosition = Vector3.zero;
            glow.transform.localRotation = Quaternion.identity;
            glow.transform.localScale = Vector3.one * local;

            // 去掉碰撞体
            var col = glow.GetComponent<Collider>();
            if (col != null) Object.DestroyImmediate(col);

            var mr = glow.GetComponent<MeshRenderer>();
            mr.sharedMaterial = mat;       // 【用资产，不用运行时实例】
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;

            Debug.Log($"【光晕】localScale={local:F3}（根 {parentScale:F2} × 局部 {local:F3} " +
                      $"= 世界直径 {parentScale * local:F3}）");

            PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);

            Debug.Log("【光晕】完成 ✓\n" +
                      $"  · 材质：{MatPath}（URP/Lit + 加色透明）\n" +
                      $"  · 光晕 = 本体直径 × {GlowDiameterRatio}，颜色淡蓝 α={GlowColor.a}\n" +
                      "  · 没动模型材质 —— glTFast 的 shader 保持原样\n" +
                      "想调：\n" +
                      $"  · 比例 → 改代码里 GlowDiameterRatio（当前 {GlowDiameterRatio}）\n" +
                      "  · 浓淡 → 改 M_OrbGlow 的 _BaseColor 的 A\n" +
                      "  · 换色 → 改 M_OrbGlow 的 _BaseColor RGB");
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
            Selection.activeObject = null;
        }
    }

    /// <summary>找 URP/Lit shader：先用硬编码 guid 反查，再退到名字查找。</summary>
    static Shader FindUrpLit()
    {
        // ① 优先用项目里已验证的 guid
        string path = AssetDatabase.GUIDToAssetPath(UrpLitGuid);
        if (!string.IsNullOrEmpty(path))
        {
            var s = AssetDatabase.LoadAssetAtPath<Shader>(path);
            if (s != null) return s;
        }

        // ② 退回名字查找
        foreach (string name in new[] { "Universal Render Pipeline/Lit", "Universal Render Pipeline/Simple Lit", "Standard" })
        {
            var s = Shader.Find(name);
            if (s != null) return s;
        }
        return null;
    }

    /// <summary>
    /// 创建或更新光晕材质。
    ///
    /// 【为什么用 URP Lit 做加色而不是 Unlit】
    ///   项目里所有 .mat 都用 URP Lit（已验证可用）。
    ///   加色效果靠改混合模式实现，不依赖 shader 本身：
    ///     _Surface = 1        → 透明模式（URP 认这个标记）
    ///     _SrcBlend = SrcAlpha, _DstBlend = One  → 标准加色
    ///     _ZWrite = 0         → 不写深度，避免遮挡后面的东西
    ///     _Cull = 0           → 双面渲染（从里面看也可见）
    /// </summary>
    static Material CreateOrUpdateGlowMaterial(Shader shader)
    {
        Material mat = AssetDatabase.LoadAssetAtPath<Material>(MatPath);

        if (mat == null)
        {
            mat = new Material(shader) { name = "M_OrbGlow" };
            AssetDatabase.CreateAsset(mat, MatPath);
        }
        else
        {
            mat.shader = shader;
        }

        // 颜色（含 alpha）
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", GlowColor);
        if (mat.HasProperty("_Color")) mat.SetColor("_Color", GlowColor);

        // ===== 混合模式：普通透明（Alpha Blend），不是加色 =====
        // 【为什么从加色改成普通透明】
        //   加色混合（SrcAlpha + One）= "颜色叠加"，源颜色不按 alpha 稀释，
        //   结果是球壳看起来是**实心不透明**的，挡住里面的球 ✗
        //   普通透明（SrcAlpha + OneMinusSrcAlpha）才会按 alpha 真正变透明，
        //   能透过光晕看到里面的球体 ✓
        //
        // 【_Blend 必须设 0】URP Lit 里 _Blend=1(Additive) 会让 shader
        //   内部走加色分支、**忽略我们设的 _SrcBlend/_DstBlend** ✗
        //   （这就是上一版设了 SrcAlpha 却变成不透明的原因）
        if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 1f);      // 1 = Transparent
        if (mat.HasProperty("_Blend")) mat.SetFloat("_Blend", 0f);          // 0 = Alpha（不是 Additive）
        if (mat.HasProperty("_SrcBlend")) mat.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
        if (mat.HasProperty("_DstBlend")) mat.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        if (mat.HasProperty("_SrcBlendAlpha")) mat.SetFloat("_SrcBlendAlpha", (float)UnityEngine.Rendering.BlendMode.One);
        if (mat.HasProperty("_DstBlendAlpha")) mat.SetFloat("_DstBlendAlpha", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        if (mat.HasProperty("_ZWrite")) mat.SetFloat("_ZWrite", 0f);
        // 【_ZTest = LEqual（默认）】普通透明必须让它参与深度测试 ——
        //   否则光晕球后半部分会盖在球体前面，看起来糊住整个球 ✗
        //   LEqual = 只画比已有物体更近的部分，球壳后半自动被球体遮住 ✓
        if (mat.HasProperty("_ZTest")) mat.SetFloat("_ZTest", (float)UnityEngine.Rendering.CompareFunction.LessEqual);
        if (mat.HasProperty("_Cull")) mat.SetFloat("_Cull", (float)UnityEngine.Rendering.CullMode.Off);

        // 金属度/粗糙度：让它像"发光气体"，不受光照影响
        if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0f);
        if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0f);

        mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
        mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");

        EditorUtility.SetDirty(mat);
        AssetDatabase.SaveAssets();

        return mat;
    }
}
