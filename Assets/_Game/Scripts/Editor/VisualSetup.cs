using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;

/* =====================================================================
 * 场景视觉配置工具 VisualSetup（编辑器专用）
 * ---------------------------------------------------------------------
 * 一键完成"地面材质 + 边界符文光圈"的配置。
 *
 * 【为什么拆成两个菜单】
 *   地面和光圈是独立的两个东西，分别调参更方便。
 *   但通常要一起装，所以还有一个"全部应用"。
 * ===================================================================== */
public static class VisualSetup
{
    const string MenuRoot = "SnakeBastion/";
    const string GroundTexPath = "Assets/_Game/Textures/Ground/Ground068_Color.jpg";
    const string GroundNormalPath = "Assets/_Game/Textures/Ground/Ground068_Normal.jpg";
    const string GroundRoughnessPath = "Assets/_Game/Textures/Ground/Ground068_Roughness.jpg";
    const string GroundAOPath = "Assets/_Game/Textures/Ground/Ground068_AO.jpg";

    [MenuItem(MenuRoot + "12. 应用地面材质（泥土贴图 + 网格线）", false, 12)]
    public static void ApplyGroundMaterial()
    {
        if (!CheckEditable()) return;

        GameObject plane = GameObject.Find("Plane");
        if (plane == null)
        {
            Debug.LogError("【地面】场景里没找到名为 Plane 的地面物体。");
            return;
        }

        // ① 加载贴图并设为可平铺
        Texture2D tex = AssetDatabase.LoadAssetAtPath<Texture2D>(GroundTexPath);
        if (tex == null)
        {
            Debug.LogError($"【地面】找不到贴图：{GroundTexPath}\n" +
                           "请确认 Ground068_Color.jpg 已导入到该路径。");
            return;
        }

        // ② 修改贴图导入设置：Wrap Mode 必须是 Repeat，否则平铺会出问题
        string texPath = AssetDatabase.GetAssetPath(tex);
        var importer = AssetImporter.GetAtPath(texPath) as TextureImporter;
        if (importer != null && importer.wrapMode != TextureWrapMode.Repeat)
        {
            importer.wrapMode = TextureWrapMode.Repeat;
            importer.SaveAndReimport();
            Debug.Log("【地面】已把贴图的 Wrap Mode 设为 Repeat（平铺必需）。");
        }

        // ②.5 加载法线贴图，并确保它被当作 Normal Map 导入
        Texture2D normalTex = AssetDatabase.LoadAssetAtPath<Texture2D>(GroundNormalPath);
        if (normalTex != null)
        {
            var nImporter = AssetImporter.GetAtPath(GroundNormalPath) as TextureImporter;
            if (nImporter != null)
            {
                bool changed = false;

                // 类型必须是 Normal Map，否则 Unity 不会做 sRGB→线性 的正确转换
                if (nImporter.textureType != TextureImporterType.NormalMap)
                {
                    nImporter.textureType = TextureImporterType.NormalMap;
                    changed = true;
                }

                // 平铺同样需要 Repeat
                if (nImporter.wrapMode != TextureWrapMode.Repeat)
                {
                    nImporter.wrapMode = TextureWrapMode.Repeat;
                    changed = true;
                }

                if (changed)
                {
                    nImporter.SaveAndReimport();
                    Debug.Log("【地面】法线贴图已设为 Normal Map 类型 + Repeat。");
                }
            }
        }
        else
        {
            Debug.LogWarning($"【地面】找不到法线贴图：{GroundNormalPath}（地面会是平的）。");
        }

        // ②.6 加载粗糙度与 AO 贴图（都是灰度数据，必须 sRGB = false + Repeat）
        Texture2D roughnessTex = LoadLinearRepeat(GroundRoughnessPath, "粗糙度");
        Texture2D aoTex = LoadLinearRepeat(GroundAOPath, "AO");

        // ③ 找/建材质
        const string matPath = "Assets/_Game/Materials/M_GridGround.mat";
        Material mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
        if (mat == null)
        {
            Shader shader = Shader.Find("Custom/GridGround");
            if (shader == null)
            {
                Debug.LogError("【地面】找不到 Shader \"Custom/GridGround\"。");
                return;
            }
            mat = new Material(shader);
            AssetDatabase.CreateAsset(mat, matPath);
        }

        // ④ 把贴图挂到材质的 _MainTex
        Undo.RecordObject(mat, "Set Ground Texture");
        mat.SetTexture("_MainTex", tex);
        EditorUtility.SetDirty(mat);
        AssetDatabase.SaveAssets();

        // ⑤ 确保 Plane 用的是这个材质
        var renderer = plane.GetComponent<Renderer>();
        if (renderer != null)
        {
            Undo.RecordObject(renderer, "Assign Ground Material");
            renderer.sharedMaterial = mat;
            EditorUtility.SetDirty(renderer);
        }

        // ⑥ 挂控制器（把地图尺寸传给 shader）
        var ctrl = plane.GetComponent<GridGroundController>();
        if (ctrl == null)
        {
            ctrl = Undo.AddComponent<GridGroundController>(plane);
        }

        // 接线
        var so = new SerializedObject(ctrl);
        SerializedProperty pGrid = so.FindProperty("grid");
        SerializedProperty pRenderer = so.FindProperty("groundRenderer");
        SerializedProperty pNormal = so.FindProperty("normalTex");
        SerializedProperty pRough = so.FindProperty("roughnessTex");
        SerializedProperty pAO = so.FindProperty("aoTex");
        if (pGrid != null) pGrid.objectReferenceValue = Object.FindObjectOfType<GridManager>();
        if (pRenderer != null) pRenderer.objectReferenceValue = renderer;
        if (pNormal != null && normalTex != null) pNormal.objectReferenceValue = normalTex;
        if (pRough != null && roughnessTex != null) pRough.objectReferenceValue = roughnessTex;
        if (pAO != null && aoTex != null) pAO.objectReferenceValue = aoTex;
        so.ApplyModifiedProperties();

        ctrl.Apply();

        EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());

        Debug.Log("【地面】泥土材质已应用：颜色 + 法线凹凸 + 粗糙度 + AO + 网格线 + 边缘淡出。" +
                  "调参提示：Texture Tiling（贴图密度）、Normal Strength（凹凸强度）、" +
                  "AO Strength（缝隙阴影强度）、Line Opacity（格线明显程度）。" +
                  "请按 Ctrl+S 保存。");
    }

    /// <summary>
    /// 加载一张"数据型贴图"（粗糙度、AO 等灰度数据），并确保导入设置正确：
    ///   · sRGB = false：这些是**数据**不是颜色，不能做 sRGB→线性 转换
    ///     （如果按颜色处理，数值会被 gamma 曲线扭曲，粗糙度/AO 全都会偏）
    ///   · Wrap Mode = Repeat：平铺必需
    /// 返回 null 表示文件不存在（调用方会跳过，shader 用默认值）。
    /// </summary>
    static Texture2D LoadLinearRepeat(string path, string label)
    {
        Texture2D tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        if (tex == null)
        {
            Debug.LogWarning($"【地面】找不到{label}贴图：{path}（将使用默认值）。");
            return null;
        }

        var importer = AssetImporter.GetAtPath(path) as TextureImporter;
        if (importer == null) return tex;

        bool changed = false;

        // 数据贴图：sRGB 必须关闭
        if (importer.sRGBTexture)
        {
            importer.sRGBTexture = false;
            changed = true;
        }

        // 平铺必需
        if (importer.wrapMode != TextureWrapMode.Repeat)
        {
            importer.wrapMode = TextureWrapMode.Repeat;
            changed = true;
        }

        // 单通道数据：告诉 Unity 只读 R 通道（省显存，也避免读到压缩噪声）
        if (importer.textureType != TextureImporterType.Default)
        {
            importer.textureType = TextureImporterType.Default;
            changed = true;
        }

        if (changed)
        {
            importer.SaveAndReimport();
            Debug.Log($"【地面】{label}贴图已设为 线性数据 + Repeat。");
        }

        return tex;
    }

    [MenuItem(MenuRoot + "13. 创建边界符文光圈", false, 13)]
    public static void CreateBoundaryRune()
    {
        if (!CheckEditable()) return;

        GridManager grid = Object.FindObjectOfType<GridManager>();
        if (grid == null)
        {
            Debug.LogError("【符文光圈】场景里没找到 GridManager。");
            return;
        }

        // 清理旧的（包括之前那版简陋的 BoundaryGlow）
        foreach (string oldName in new[] { "BoundaryGlow", "BoundaryRune" })
        {
            GameObject old = GameObject.Find(oldName);
            if (old != null)
            {
                Undo.DestroyObjectImmediate(old);
                Debug.Log($"【符文光圈】已清理旧物体 {oldName}");
            }
        }

        var go = new GameObject("BoundaryRune");
        Undo.RegisterCreatedObjectUndo(go, "Create Boundary Rune");

        var field = go.AddComponent<BoundaryRuneField>();

        var so = new SerializedObject(field);
        SerializedProperty pGrid = so.FindProperty("grid");
        if (pGrid != null) pGrid.objectReferenceValue = grid;
        so.ApplyModifiedProperties();

        field.Build();

        EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());

        Debug.Log("【符文光圈】已创建（程序化符文 + 双环 + 呼吸脉动 + 向外辉光）。" +
                  "选中 BoundaryRune 物体可以调颜色、环宽、符文数量、脉动速度。" +
                  "请按 Ctrl+S 保存。");
    }

    [MenuItem(MenuRoot + "14. 一键应用全部视觉效果（地面 + 光圈）", false, 14)]
    public static void ApplyAllVisuals()
    {
        ApplyGroundMaterial();
        CreateBoundaryRune();
    }

    static bool CheckEditable()
    {
        if (!EditorApplication.isPlayingOrWillChangePlaymode) return true;
        EditorUtility.DisplayDialog("蛇阵围城",
            "请先退出播放模式（Play）再执行。\n播放中对场景的修改不会被保存。", "知道了");
        return false;
    }
}
