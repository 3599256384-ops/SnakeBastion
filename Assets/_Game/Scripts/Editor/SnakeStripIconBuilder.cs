using UnityEngine;
using UnityEditor;
using System.IO;

/* =====================================================================
 * 蛇身图片生成 SnakeStripIconBuilder（编辑器专用）
 * ---------------------------------------------------------------------
 * 把蛇的 头 / 身 / 尾 三个预制体离屏渲染成 PNG，供选节面板使用。
 *
 * 【第一版失败原因（已修）】
 *   第一版把相机固定在模型正上方 6 米、orthographicSize 写死 0.62，
 *   结果三张图全是空白（367 字节，0% 不透明）—— 相机根本没拍到模型。
 *   原因：不同预制体的缩放/包围盒差别很大（尾段 localScale = 1, 2.15, 2.75），
 *   写死的正交尺寸和相机距离不可能对所有模型都成立 ✗
 *
 * 【修正做法：按包围盒自动取景】
 *   1. 实例化模型后，遍历所有 Renderer 求世界空间包围盒；
 *   2. 相机正交尺寸 = 包围盒最大边 × 0.55（留一点边距）；
 *   3. 相机放在包围盒中心的正上方，距离 = 包围盒尺寸 × 3（保证在裁剪范围内）；
 *   4. 如果包围盒为空（Renderer 都没找到），直接报错而不是生成空白图。
 *   这样任何尺寸的模型都能正确入画 ✓
 * ===================================================================== */
public static class SnakeStripIconBuilder
{
    const string MenuRoot = "SnakeBastion/";
    const string HeadPrefab = "Assets/_Game/Prefabs/Snake_Flat_Head.prefab";
    const string BodyPrefab = "Assets/_Game/Prefabs/Snake_Flat_Body.prefab";
    const string TailPrefab = "Assets/_Game/Prefabs/Snake_Flat_Tail.prefab";

    const string IconDir = "Assets/_Game/Resources/Icons";
    const int IconSize = 128;
    const int UserLayer = 30;   // 31 已被 SkillIconBuilder 占用

    [MenuItem(MenuRoot + "59. 生成蛇身选节图片（头/身/尾）", false, 59)]
    public static void BuildIcons()
    {
        if (Application.isPlaying)
        {
            Debug.LogWarning("【蛇身图片】请先退出 Play 模式。");
            return;
        }

        EnsureDir();
        int iconLayer = EnsureIconLayer();

        bool a = RenderOne(HeadPrefab, "Snake_Head", iconLayer);
        bool b = RenderOne(BodyPrefab, "Snake_Body", iconLayer);
        bool c = RenderOne(TailPrefab, "Snake_Tail", iconLayer);

        AssetDatabase.Refresh();

        if (a && b && c)
            Debug.Log("【蛇身图片】生成完成 ✓  三张图已写入 Resources/Icons/（Snake_Head/Body/Tail.png）");
        else
            Debug.LogWarning("【蛇身图片】有图片生成失败，请看上面的错误信息。");
    }

    static bool RenderOne(string prefabPath, string outName, int iconLayer)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
        if (prefab == null)
        {
            Debug.LogError($"【蛇身图片】找不到预制体：{prefabPath}");
            return false;
        }

        var root = new GameObject("__StripRoot");
        root.transform.position = new Vector3(8000f, 8000f, 8000f);
        var camGO = new GameObject("__StripCam");
        var lightGO = new GameObject("__StripLight");
        GameObject model = null;
        RenderTexture rt = null;

        try
        {
            model = (GameObject)PrefabUtility.InstantiatePrefab(prefab, root.transform);
            model.transform.localPosition = Vector3.zero;
            model.transform.localRotation = Quaternion.identity;
            SetLayerRecursive(model, iconLayer);

            // ---- 求世界空间包围盒（这是修正的核心）----
            if (!TryGetWorldBounds(model, out Bounds bounds))
            {
                Debug.LogError($"【蛇身图片】{outName}：模型里找不到任何 Renderer，无法取景。");
                return false;
            }

            float maxSide = Mathf.Max(bounds.size.x, bounds.size.y, bounds.size.z);
            if (maxSide < 0.0001f)
            {
                Debug.LogError($"【蛇身图片】{outName}：包围盒尺寸为 0，无法取景。");
                return false;
            }

            Debug.Log($"【蛇身图片】{outName}：包围盒 size={bounds.size} center={bounds.center}");

            // ---- 灯光 ----
            var light = lightGO.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.6f;
            light.color = Color.white;
            lightGO.transform.rotation = Quaternion.Euler(50f, 130f, 0f);
            lightGO.layer = iconLayer;

            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.55f, 0.6f, 0.68f);

            // ---- 相机：正上方俯视，正交尺寸按包围盒算 ----
            var cam = camGO.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
            cam.orthographic = true;
            // 留 10% 边距，保证模型完整入画
            cam.orthographicSize = maxSide * 0.55f;
            cam.nearClipPlane = 0.01f;
            // 远裁剪要够长：相机在包围盒上方 maxSide*3 处，模型最深处在 maxSide*3 + maxSide 以内
            cam.farClipPlane = maxSide * 10f + 10f;
            cam.cullingMask = 1 << iconLayer;

            // 相机放在包围盒中心正上方往下看（俯视）
            camGO.transform.position = bounds.center + Vector3.up * (maxSide * 3f);
            camGO.transform.rotation = Quaternion.Euler(90f, 0f, 0f);

            rt = new RenderTexture(IconSize, IconSize, 24, RenderTextureFormat.ARGB32);
            rt.antiAliasing = 4;
            rt.Create();

            cam.targetTexture = rt;
            cam.Render();

            var prev = RenderTexture.active;
            RenderTexture.active = rt;

            var tex = new Texture2D(IconSize, IconSize, TextureFormat.RGBA32, false);
            tex.ReadPixels(new Rect(0, 0, IconSize, IconSize), 0, 0);
            tex.Apply();

            RenderTexture.active = prev;

            // ---- 生成后自检：全透明说明没拍到，直接报错而不是静默写空白图 ----
            Color32[] px = tex.GetPixels32();
            int opaque = 0;
            for (int i = 0; i < px.Length; i++)
            {
                if (px[i].a > 8) { opaque++; if (opaque > 40) break; }
            }
            if (opaque <= 40)
            {
                Debug.LogError($"【蛇身图片】{outName}：渲染结果是空白的（几乎全透明）。" +
                               $"包围盒 size={bounds.size}，orthographicSize={cam.orthographicSize}，" +
                               "请检查模型是否在相机视野内、或 Renderer 是否被禁用。");
                Object.DestroyImmediate(tex);
                return false;
            }

            string path = $"{IconDir}/{outName}.png";
            File.WriteAllBytes(Path.Combine(Directory.GetCurrentDirectory(), path), tex.EncodeToPNG());
            Object.DestroyImmediate(tex);

            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);

            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer != null)
            {
                importer.textureType = TextureImporterType.Sprite;
                importer.spriteImportMode = SpriteImportMode.Single;
                importer.alphaIsTransparency = true;
                importer.mipmapEnabled = false;
                importer.filterMode = FilterMode.Bilinear;
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                importer.maxTextureSize = 256;
                // 【开启 Read/Write】运行时要采样判断"这张图是不是空白"，
                //   没开这个开关 GetPixel 会抛异常（只能走兜底分支）。
                importer.isReadable = true;
                importer.SaveAndReimport();
            }

            return true;
        }
        catch (System.Exception ex)
        {
            Debug.LogError($"【蛇身图片】渲染 {outName} 失败：{ex}");
            return false;
        }
        finally
        {
            // 先解绑再释放，否则报 Releasing render texture 警告
            if (camGO != null)
            {
                var c = camGO.GetComponent<Camera>();
                if (c != null) c.targetTexture = null;
            }
            if (rt != null) { rt.Release(); Object.DestroyImmediate(rt); }
            if (model != null) Object.DestroyImmediate(model);
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(camGO);
            Object.DestroyImmediate(lightGO);
        }
    }

    /// <summary>遍历所有 Renderer 求世界空间包围盒。找不到就返回 false。</summary>
    static bool TryGetWorldBounds(GameObject go, out Bounds bounds)
    {
        var renderers = go.GetComponentsInChildren<Renderer>(true);
        if (renderers == null || renderers.Length == 0)
        {
            bounds = default;
            return false;
        }

        bounds = renderers[0].bounds;
        for (int i = 1; i < renderers.Length; i++)
        {
            bounds.Encapsulate(renderers[i].bounds);
        }
        return true;
    }

    static int EnsureIconLayer()
    {
        string existing = LayerMask.LayerToName(UserLayer);
        if (string.IsNullOrEmpty(existing))
        {
            var tagManager = new SerializedObject(
                AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset")[0]);
            var layers = tagManager.FindProperty("layers");
            if (layers != null && UserLayer < layers.arraySize)
            {
                layers.GetArrayElementAtIndex(UserLayer).stringValue = "SnakeStrip";
                tagManager.ApplyModifiedProperties();
            }
        }
        return UserLayer;
    }

    static void SetLayerRecursive(GameObject go, int layer)
    {
        if (go == null) return;
        go.layer = layer;
        foreach (Transform child in go.transform)
        {
            SetLayerRecursive(child.gameObject, layer);
        }
    }

    static void EnsureDir()
    {
        if (!AssetDatabase.IsValidFolder("Assets/_Game/Resources"))
            AssetDatabase.CreateFolder("Assets/_Game", "Resources");
        if (!AssetDatabase.IsValidFolder(IconDir))
            AssetDatabase.CreateFolder("Assets/_Game/Resources", "Icons");
    }
}
