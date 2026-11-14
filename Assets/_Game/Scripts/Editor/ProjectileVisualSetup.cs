using UnityEngine;
using UnityEditor;

/* =====================================================================
 * 子弹模型接线 ProjectileVisualSetup（编辑器专用）
 * ---------------------------------------------------------------------
 * 把玩家提供的 crystal_orb.glb 包成 Bullet_Crystal.prefab，
 * 挂上 TurretProjectile 组件，并接到 TurretSystem.projectilePrefab。
 *
 * 【为什么包一层 prefab，不直接用 glb】
 *   ① glb 根节点带导入器坐标轴修正，包一层空根节点让缩放归我们管 ✓
 *   ② 需要挂 TurretProjectile 脚本（游戏运行时组件）
 *   ③ 需要去掉碰撞体（项目规则：不用物理碰撞，子弹靠距离判定命中）
 *
 * 【尺寸换算】
 *   crystal_orb.glb 原始包围盒 ≈ 2.58 单位（最大边）。
 *   旧程序化方块子弹是 0.18。乘 0.07 → 约 0.18，和原来视觉大小一致 ✓
 *   不写死在代码里，留 ProjectileScale 常量方便调整。
 * ===================================================================== */
public static class ProjectileVisualSetup
{
    const string MenuRoot = "SnakeBastion/";
    const string SourcePath = "Assets/_Game/Models/17_Projectile/crystal_orb.glb";
    const string PrefabPath = "Assets/_Game/Prefabs/Bullet_Crystal.prefab";

    // 模型 2.58 × 0.07 ≈ 0.18，和旧子弹一致
    const float ProjectileScale = 0.07f;

    // 自发光紫水晶材质（持久保存成 .mat，方便在 Inspector 里调颜色/亮度）
    const string CoreMatPath = "Assets/_Game/Materials/Bullet_Crystal_Core.mat";
    const string ShellMatPath = "Assets/_Game/Materials/Bullet_Crystal_Shell.mat";

    /// <summary>
    /// 创建/取用一层紫水晶材质。
    ///
    /// 【为什么要替换材质，而不是用 glb 自带的】
    ///   crystal_orb.glb 是从 Blender 自动转换的（Sketchfab 标 "Converted format"），
    ///   紫色原本来自 Blender 的材质节点 + 环境反射，转换后只剩：
    ///     · ball      : 灰白 + metallic 0.98 + roughness 0.067 → 没环境可反射 = 全黑
    ///     · material  : baseColor(0,0,0,0.25) + transmission 1.0 → Unity 里变黑色玻璃壳
    ///   文件里没有贴图、没有顶点色，所以**换 glTF/USDZ 也没用**（都是同一份转换产物）✗
    ///   直接在 Unity 里做一套自发光紫色材质最可控、零额外工具 ✓
    /// </summary>
    static Material GetOrCreateMat(string path, Color baseColor, Color emission, bool transparent)
    {
        Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        Shader sh = Shader.Find("Universal Render Pipeline/Lit");
        if (sh == null) sh = Shader.Find("Standard");

        if (mat == null)
        {
            mat = new Material(sh) { name = System.IO.Path.GetFileNameWithoutExtension(path) };
            AssetDatabase.CreateAsset(mat, path);
        }
        else
        {
            mat.shader = sh;
        }

        mat.SetColor("_BaseColor", baseColor);
        mat.SetColor("_Color", baseColor);          // 兼容 Built-in
        mat.SetFloat("_Metallic", 0.25f);
        mat.SetFloat("_Smoothness", 0.75f);

        // 自发光：这是"不黑"的关键 —— 不依赖环境光照，自己就亮 ✓
        mat.EnableKeyword("_EMISSION");
        mat.SetColor("_EmissionColor", emission);
        mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;

        if (transparent)
        {
            // 外层玻璃壳：半透明，避免把内核完全挡住
            mat.SetFloat("_Surface", 1f);          // 1 = Transparent (URP Lit)
            mat.SetFloat("_Blend", 0f);
            mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            mat.SetInt("_ZWrite", 0);
            mat.renderQueue = 3000;
        }
        else
        {
            mat.SetFloat("_Surface", 0f);          // 0 = Opaque
            mat.renderQueue = -1;
        }

        EditorUtility.SetDirty(mat);
        return mat;
    }

    [MenuItem(MenuRoot + "39. 生成水晶子弹 prefab", false, 39)]
    public static void Make()
    {
        if (!System.IO.File.Exists(SourcePath))
        {
            Debug.LogError($"【子弹】文件不存在：{SourcePath}");
            return;
        }

        // 同步导入（避免大 glb 后台导入中 Load 返回 null）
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
        var root = new GameObject("Bullet_Crystal");
        root.transform.localScale = Vector3.one * ProjectileScale;

        // ---- 子物体：水晶模型本体 ----
        GameObject model = (GameObject)PrefabUtility.InstantiatePrefab(src, root.transform);
        model.name = "Model";
        model.transform.localPosition = Vector3.zero;
        model.transform.localRotation = Quaternion.identity;
        model.transform.localScale = Vector3.one;

        // 【完全解包】嵌套 PrefabInstance 的子 Renderer 改 sharedMaterials 可能被 Unity
        //   判为"非法覆盖"而保存不进去。解包成普通物体后，材质引用能稳稳写进 prefab ✓
        PrefabUtility.UnpackPrefabInstance(model, PrefabUnpackMode.Completely,
                                          InteractionMode.AutomatedAction);

        // ---- 去掉碰撞体（子弹靠距离判定命中，不用物理）----
        foreach (Collider c in root.GetComponentsInChildren<Collider>(true))
        {
            Object.DestroyImmediate(c);
        }

        // ---- 替换材质：把"黑球"变成紫水晶 ----
        //   【为什么用 sharedMaterials 数组】模型有 2 个 mesh（内核 + 外壳），
        //     直接赋单个材质会错位；按每个 Renderer 原有的材质槽数量补齐 ✓
        //   【为什么两层不同颜色】内核亮紫发光、外壳半透明淡紫，
        //     接近原预览图里"紫色晶体从玻璃球里透出来"的层次感。
        EnsureFolder("Assets/_Game/Materials");
        Material core = GetOrCreateMat(
            CoreMatPath,
            new Color(0.42f, 0.16f, 0.62f, 1f),
            new Color(0.85f, 0.35f, 1.30f, 1f),   // >1 让 URP 下更亮
            false);
        Material shell = GetOrCreateMat(
            ShellMatPath,
            new Color(0.55f, 0.35f, 0.78f, 0.35f),
            new Color(0.25f, 0.10f, 0.45f, 1f),
            true);

        int rendererCount = 0;
        foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
        {
            Material[] slots = r.sharedMaterials;
            if (slots == null || slots.Length == 0) continue;

            // 第 0 槽（内核 ball）用亮紫实心，第 1 槽（外壳 material）用半透明
            for (int k = 0; k < slots.Length; k++)
            {
                slots[k] = (k == 0) ? core : shell;
            }
            r.sharedMaterials = slots;
            rendererCount++;
        }

        // ---- 挂飞行脚本 ----
        // 【为什么必须挂】TurretSystem.Fire 里会 GetComponent<TurretProjectile>()，
        //   拿不到就直接回收子弹并报警，一发都打不出去 ✗
        if (root.GetComponent<TurretProjectile>() == null)
        {
            root.AddComponent<TurretProjectile>();
        }

        GameObject saved = PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
        Object.DestroyImmediate(root);
        if (saved == null) { Debug.LogError("【子弹】prefab 保存失败。"); return; }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Selection.activeObject = null;

        Debug.Log($"【子弹】prefab 已生成 ✓\n" +
                  $"  · 资源：{SourcePath}（Crystal Orb by tamminen, CC BY）\n" +
                  $"  · 缩放 {ProjectileScale}（模型 2.58 → 约 0.18，和旧子弹一致）\n" +
                  $"  · 已替换 {rendererCount} 个 Renderer 的材质为自发光紫水晶（修黑球）\n" +
                  $"  · 材质：{CoreMatPath} / {ShellMatPath}（可在 Inspector 调颜色）\n" +
                  $"  · 已挂 TurretProjectile 组件、去掉碰撞体\n" +
                  $"  · prefab：{PrefabPath}\n" +
                  "  · 下一步：执行菜单 40 接线到 TurretSystem");
    }

    [MenuItem(MenuRoot + "40. 接线水晶子弹到 TurretSystem", false, 40)]
    public static void Wire()
    {
        TurretSystem turret = Object.FindObjectOfType<TurretSystem>();
        if (turret == null) { Debug.LogError("【子弹】场景里没找到 TurretSystem。"); return; }

        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        if (prefab == null) { Debug.LogError("【子弹】找不到 Bullet_Crystal.prefab，请先执行菜单 39。"); return; }

        var so = new SerializedObject(turret);
        SerializedProperty p = so.FindProperty("projectilePrefab");
        if (p == null) { Debug.LogError("【子弹】projectilePrefab 字段不存在（脚本可能还没编译）。"); return; }

        p.objectReferenceValue = prefab;

        // 【关掉金色染色】TintBullet 会把整个材质盖成纯金，紫水晶会变金球 ✗
        //   美术子弹自带材质，不需要染色；程序化方块子弹才需要。
        SerializedProperty tint = so.FindProperty("tintProjectile");
        if (tint != null) tint.boolValue = false;

        so.ApplyModifiedProperties();

        EditorUtility.SetDirty(turret);
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(
            UnityEditor.SceneManagement.EditorSceneManager.GetActiveScene());

        Debug.Log("【子弹】接线完成 ✓\n" +
                  "  · TurretSystem.projectilePrefab = Bullet_Crystal\n" +
                  "  · tintProjectile 已关（保留紫水晶材质，不被金色覆盖）\n" +
                  "  · 颜色在两个 .mat 里调；大小调 prefab 根节点 Scale\n" +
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
