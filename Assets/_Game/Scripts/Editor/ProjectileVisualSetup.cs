using UnityEngine;
using UnityEditor;

/* =====================================================================
 * 子弹模型接线 ProjectileVisualSetup（编辑器专用）
 * ---------------------------------------------------------------------
 * 把玩家提供的 fireball_vfx.glb 包成 Bullet_Fireball.prefab，
 * 挂上 TurretProjectile 组件，并接到 TurretSystem.projectilePrefab。
 *
 * 【模型更替历史】
 *   · crystal_orb.glb  ：Sketchfab 转换产物，紫色靠 transmission+环境反射，导入变黑球 ✗
 *   · fireball.glb     ：192 碎片 + 376 通道动画 + emissive_strength 扩展，
 *                        glTFast 不一定还原，且 192 mesh × 预热数 太重 ✗
 *   · fireball_vfx.glb ：最终版 —— 2 mesh / 2 材质 / 无动画 / 无扩展，
 *                        红橙自发光直接写在 glTF 材质里，最省事 ✓
 *
 * 【新模型结构（实测 glb JSON）】
 *   · 包围盒 1.98 × 1.98 × 1.99，根节点带 matrix（坐标轴修正）
 *   · mat[0] baseColor(0.8,0.71,0) + emissive(1,0.15,0)
 *   · mat[1] baseColor(0.8,0.004,0) + emissive(1,0.06,0)
 *   · 无贴图、无顶点色、无动画 —— 颜色是常量，不依赖环境 ✓
 *
 * 【为什么仍保留"增强自发光"开关】
 *   URP Lit 的 _EmissionColor 能稳定发光，且能调亮度；
 *   但 glTFast 导入的原材质已经能看，所以这个开关只是"想更亮时用"。
 *   想看模型原始效果：把 UseEnhancedEmission 设 false 后重跑菜单 39。
 *
 * 【尺寸换算】
 *   1.98 × 0.13 ≈ 0.26 单位（和之前的火球观感一致，比旧方块 0.18 略大）。
 * ===================================================================== */
public static class ProjectileVisualSetup
{
    const string MenuRoot = "SnakeBastion/";
    const string SourcePath = "Assets/_Game/Models/18_Fireball/fireball_vfx.glb";
    const string PrefabPath = "Assets/_Game/Prefabs/Bullet_Fireball.prefab";

    // 1.98 × 0.13 ≈ 0.26 单位（比旧方块 0.18 略大，火球该有存在感）
    const float ProjectileScale = 0.13f;

    // 可选的增强自发光材质（默认开）。glTFast 可能不还原 emissiveStrength=9.92，
    // 这时火球会偏暗，用这个 URP 材质把亮度补回来。
    const string EmissiveMatPath = "Assets/_Game/Materials/Bullet_Fireball_Emissive.mat";
    const bool UseEnhancedEmission = true;

    [MenuItem(MenuRoot + "39. 生成火球子弹 prefab", false, 39)]
    public static void Make()
    {
        if (!System.IO.File.Exists(SourcePath))
        {
            Debug.LogError($"【子弹】文件不存在：{SourcePath}");
            return;
        }

        // 同步导入（1.1MB / 192 mesh，后台导入可能没完成）
        GameObject src = AssetDatabase.LoadAssetAtPath<GameObject>(SourcePath);
        if (src == null)
        {
            AssetDatabase.ImportAsset(SourcePath, ImportAssetOptions.ForceSynchronousImport);
            src = AssetDatabase.LoadAssetAtPath<GameObject>(SourcePath);
        }
        if (src == null)
        {
            Debug.LogError($"【子弹】找不到模型 {SourcePath}，请确认已导入。");
            return;
        }

        GameObject existing = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        if (existing != null && Selection.activeObject == existing) Selection.activeObject = null;

        // ---- 根节点：承载缩放 + 飞行脚本 ----
        var root = new GameObject("Bullet_Fireball");
        root.transform.localScale = Vector3.one * ProjectileScale;

        // ---- 子物体：火球模型本体 ----
        GameObject model = (GameObject)PrefabUtility.InstantiatePrefab(src, root.transform);
        model.name = "Model";
        model.transform.localPosition = Vector3.zero;
        model.transform.localRotation = Quaternion.identity;
        model.transform.localScale = Vector3.one;

        // 【完全解包】192 个碎片是嵌套 PrefabInstance，
        //   解包后才能稳定地改材质 / 保证对象池实例化时结构完整 ✓
        PrefabUtility.UnpackPrefabInstance(model, PrefabUnpackMode.Completely,
                                          InteractionMode.AutomatedAction);

        // ---- 去掉碰撞体（子弹靠距离判定命中，不用物理）----
        foreach (Collider c in root.GetComponentsInChildren<Collider>(true))
        {
            Object.DestroyImmediate(c);
        }

        // ---- 可选：增强自发光 ----
        // 【为什么是"增强"而不是"替换成纯色"】
        //   保留 glb 原有的红色，只把 _EmissionColor 提亮，
        //   192 个碎片的形状/动画完全不动 ✓
        int rendererCount = 0;
        if (UseEnhancedEmission)
        {
            EnsureFolder("Assets/_Game/Materials");
            Material em = GetOrCreateEmissiveMat();
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
            {
                Material[] slots = r.sharedMaterials;
                if (slots == null || slots.Length == 0) continue;

                for (int k = 0; k < slots.Length; k++)
                {
                    // 直接指向持久 .mat 资源。
                    // 【为什么不用 new Material(em) 复制】编辑器里 new 出来的临时材质
                    //   不是 AssetDatabase 资源，SaveAsPrefabAsset 时引用会失效/丢失 ✗
                    //   192 个碎片本来就共用同一个材质，共享一份正好，还省 draw call ✓
                    slots[k] = em;
                }
                r.sharedMaterials = slots;
                rendererCount++;
            }
        }

        // ---- 挂飞行脚本 ----
        // 【为什么必须挂】TurretSystem.Fire 会 GetComponent<TurretProjectile>()，
        //   拿不到就直接回收并报警，一发都打不出去 ✗
        if (root.GetComponent<TurretProjectile>() == null)
        {
            root.AddComponent<TurretProjectile>();
        }

        // ---- 动画 ----
        //   fireball_vfx.glb 没有动画（2 个静态 mesh）；如果以后换成带动画的火球，
        //   这里统一把 Animator 设成 AlwaysAnimate，避免飞出视野后动画冻结 ✗
        foreach (Animator a in root.GetComponentsInChildren<Animator>(true))
        {
            a.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        }

        GameObject saved = PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
        Object.DestroyImmediate(root);
        if (saved == null) { Debug.LogError("【子弹】prefab 保存失败。"); return; }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Selection.activeObject = null;

        Debug.Log($"【子弹】火球 prefab 已生成 ✓\n" +
                  $"  · 资源：{SourcePath}（fireball_vfx.glb，2 mesh，红橙自发光材质）\n" +
                  $"  · 缩放 {ProjectileScale}（原始 1.98 → 约 0.26 单位）\n" +
                  $"  · 增强自发光：{rendererCount} 个 Renderer（材质 {EmissiveMatPath}）\n" +
                  $"  · 已挂 TurretProjectile、去碰撞体\n" +
                  $"  · prefab：{PrefabPath}\n" +
                  "  · 下一步：执行菜单 40 接线到 TurretSystem");
    }

    /// <summary>创建/取用增强自发光材质：保留红色，只把亮度提上去。</summary>
    static Material GetOrCreateEmissiveMat()
    {
        Material mat = AssetDatabase.LoadAssetAtPath<Material>(EmissiveMatPath);
        Shader sh = Shader.Find("Universal Render Pipeline/Lit");
        if (sh == null) sh = Shader.Find("Standard");

        if (mat == null)
        {
            mat = new Material(sh) { name = "Bullet_Fireball_Emissive" };
            AssetDatabase.CreateAsset(mat, EmissiveMatPath);
        }
        else
        {
            mat.shader = sh;
        }

        // 火球：橙红底 + 高亮自发光（不依赖环境光，夜里也亮）
        mat.SetColor("_BaseColor", new Color(1f, 0.28f, 0.05f, 1f));
        mat.SetColor("_Color", new Color(1f, 0.28f, 0.05f, 1f));
        mat.SetFloat("_Metallic", 0f);
        mat.SetFloat("_Smoothness", 0.3f);
        mat.SetFloat("_Surface", 0f);      // Opaque
        mat.EnableKeyword("_EMISSION");
        mat.SetColor("_EmissionColor", new Color(2.2f, 0.75f, 0.12f, 1f));
        mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;

        EditorUtility.SetDirty(mat);
        return mat;
    }

    [MenuItem(MenuRoot + "40. 接线火球子弹到 TurretSystem", false, 40)]
    public static void Wire()
    {
        TurretSystem turret = Object.FindObjectOfType<TurretSystem>();
        if (turret == null) { Debug.LogError("【子弹】场景里没找到 TurretSystem。"); return; }

        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        if (prefab == null) { Debug.LogError("【子弹】找不到 Bullet_Fireball.prefab，请先执行菜单 39。"); return; }

        var so = new SerializedObject(turret);
        SerializedProperty p = so.FindProperty("projectilePrefab");
        if (p == null) { Debug.LogError("【子弹】projectilePrefab 字段不存在（脚本可能还没编译）。"); return; }

        p.objectReferenceValue = prefab;

        // 【关掉金色染色】TintBullet 会把整个材质盖成纯金，火球会变金球 ✗
        SerializedProperty tint = so.FindProperty("tintProjectile");
        if (tint != null) tint.boolValue = false;

        so.ApplyModifiedProperties();

        EditorUtility.SetDirty(turret);
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(
            UnityEditor.SceneManagement.EditorSceneManager.GetActiveScene());

        Debug.Log("【子弹】接线完成 ✓\n" +
                  "  · TurretSystem.projectilePrefab = Bullet_Fireball\n" +
                  "  · tintProjectile 已关（保留火球自发光）\n" +
                  "  · 大小调 prefab 根节点 Scale；亮度调 Bullet_Fireball_Emissive.mat\n" +
                  "请按 Ctrl+S 保存，然后 Play。");
    }

    /// <summary>确保文件夹存在（AssetDatabase 不会自动建父目录）。</summary>
    static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = System.IO.Path.GetDirectoryName(path).Replace('\\', '/');
        string leaf = System.IO.Path.GetFileName(path);
        if (!AssetDatabase.IsValidFolder(parent)) EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, leaf);
    }
}
