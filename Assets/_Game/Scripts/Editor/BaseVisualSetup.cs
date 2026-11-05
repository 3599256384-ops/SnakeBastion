using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;

/* =====================================================================
 * 基地视觉增强工具 BaseVisualSetup（编辑器专用）
 * ---------------------------------------------------------------------
 * 一键给 3×3 基地加上：
 *   ① 中心发光能量核（自转 + 浮动 + 脉动 + 受击闪红）
 *   ② 地面光晕（淡青色能量场，缓慢脉动）
 *   ③ 上升粒子（细小的光点缓缓飘起）
 *
 * 并自动把 CoreManager.energyCore 接好。
 * ===================================================================== */
public static class BaseVisualSetup
{
    const string MenuRoot = "SnakeBastion/";
    const string EnergyCoreName = "EnergyCore";
    const string GroundGlowName = "BaseGroundGlow";
    const string ParticlesName = "BaseEnergyParticles";

    [MenuItem(MenuRoot + "24. 基地视觉增强（能量核 + 光晕 + 粒子）", false, 24)]
    public static void SetupBaseVisuals()
    {
        if (!CheckEditable()) return;

        GridManager grid = Object.FindObjectOfType<GridManager>();
        CoreManager core = Object.FindObjectOfType<CoreManager>();
        if (grid == null || core == null)
        {
            Debug.LogError("【基地视觉】场景里需要同时有 GridManager 和 CoreManager。");
            return;
        }

        // 幂等：清掉旧的三件套
        foreach (string name in new[] { EnergyCoreName, GroundGlowName, ParticlesName })
        {
            GameObject old = GameObject.Find(name);
            if (old != null) Undo.DestroyObjectImmediate(old);
        }

        Vector2Int centerGrid = core.ResolveCoreGrid();
        Vector3 centerWorld = grid.GridToWorld(centerGrid);
        float cell = grid.CellSize;

        // ============================================================
        // ① 中心能量核
        // ============================================================
        var coreGO = new GameObject(EnergyCoreName);
        Undo.RegisterCreatedObjectUndo(coreGO, "Create Energy Core");
        coreGO.transform.position = centerWorld;

        // 球体：手写 Sphere 网格太大，这里用 Unity 内置 Sphere
        // （编辑器里 CreatePrimitive 是安全的，不存在运行时的 DestroyImmediate 问题）
        var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        sphere.name = "Sphere";
        sphere.transform.SetParent(coreGO.transform, false);

        // 去掉碰撞体：能量核只是视觉，不该参与物理（项目规则：不用物理碰撞）
        var collider = sphere.GetComponent<Collider>();
        if (collider != null) Object.DestroyImmediate(collider);

        // 尺寸：基地边长的一半左右（3 格基地 → 球直径约 1.4）
        float diameter = cell * 1.4f;
        sphere.transform.localScale = Vector3.one * diameter;

        // 材质：EnergyCore shader
        Shader coreShader = Shader.Find("Custom/EnergyCore");
        if (coreShader == null)
        {
            Debug.LogWarning("【基地视觉】找不到 Custom/EnergyCore shader，能量核将用默认材质（不会发光）。");
        }
        else
        {
            var mat = new Material(coreShader) { name = "M_EnergyCore" };
            const string matPath = "Assets/_Game/Materials/M_EnergyCore.mat";

            // 存成资源，方便以后调参（重复执行时覆盖）
            AssetDatabase.DeleteAsset(matPath);
            AssetDatabase.CreateAsset(mat, matPath);

            sphere.GetComponent<Renderer>().sharedMaterial = mat;
        }

        // 视觉控制器（自转 + 浮动 + 闪红）
        var visual = coreGO.AddComponent<EnergyCoreVisual>();
        var vso = new SerializedObject(visual);
        SerializedProperty pBaseHeight = vso.FindProperty("baseHeight");
        if (pBaseHeight != null) pBaseHeight.floatValue = cell * 0.9f;
        vso.ApplyModifiedProperties();

        // 接线到 CoreManager（受击时让球也闪红）
        var cso = new SerializedObject(core);
        SerializedProperty pEnergyCore = cso.FindProperty("energyCore");
        if (pEnergyCore != null) pEnergyCore.objectReferenceValue = visual;
        cso.ApplyModifiedProperties();

        // ============================================================
        // ② 地面光晕
        // ============================================================
        var glowGO = new GameObject(GroundGlowName);
        Undo.RegisterCreatedObjectUndo(glowGO, "Create Base Ground Glow");
        glowGO.transform.position = centerWorld;

        var glow = glowGO.AddComponent<BaseGroundGlow>();
        var gso = new SerializedObject(glow);
        SetRef(gso, "grid", grid);
        SetRef(gso, "core", core);
        gso.ApplyModifiedProperties();
        glow.Rebuild();

        // ============================================================
        // ③ 上升粒子
        // ============================================================
        var psGO = new GameObject(ParticlesName);
        Undo.RegisterCreatedObjectUndo(psGO, "Create Base Energy Particles");
        psGO.transform.position = centerWorld;

        var particles = psGO.AddComponent<BaseEnergyParticles>();
        var pso = new SerializedObject(particles);
        SetRef(pso, "grid", grid);
        SetRef(pso, "core", core);
        pso.ApplyModifiedProperties();
        particles.Rebuild();

        EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());

        Debug.Log($"【基地视觉】完成：\n" +
                  $"  · 中心能量核（{EnergyCoreName}）：自转 + 浮动 + 脉动，受击会闪红\n" +
                  $"  · 地面光晕（{GroundGlowName}）：淡青色能量场，缓慢呼吸\n" +
                  $"  · 上升粒子（{ParticlesName}）：细小光点缓缓飘起\n" +
                  $"  · 已把能量核接到 CoreManager.energyCore（受击联动）\n" +
                  "请按 Ctrl+S 保存，然后 Play 看效果。");
    }

    /// <summary>给 SerializedObject 里的某个引用字段赋值（字段不存在就跳过）。</summary>
    static void SetRef(SerializedObject so, string fieldName, Object value)
    {
        SerializedProperty p = so.FindProperty(fieldName);
        if (p != null) p.objectReferenceValue = value;
    }

    static bool CheckEditable()
    {
        if (!EditorApplication.isPlayingOrWillChangePlaymode) return true;
        EditorUtility.DisplayDialog("蛇阵围城",
            "请先退出播放模式（Play）再执行。", "知道了");
        return false;
    }
}
