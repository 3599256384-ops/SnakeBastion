using UnityEngine;
using UnityEditor;

/* =====================================================================
 * 炮塔卡片图标生成 TurretCardIconSetup（编辑器专用）
 * ---------------------------------------------------------------------
 * 把 Snake_Turret.prefab 渲染成一张 PNG 缩略图，设成 Sprite，
 * 并自动填进 TurretCardBar 的卡片配置（cards[0].icon）。
 *
 * 【为什么用"编辑器渲染成 PNG"，而不是运行时 RenderTexture】
 *   ① 运行时渲染每帧都要多一次相机 pass，卡片上的图是**静态**的，没必要 ✗
 *   ② URP 下手动 camera.Render() 需要 ScriptableRenderContext，坑多
 *   ③ 编辑器里用 PreviewRenderUtility 是 Unity 官方给"资源预览"准备的工具，
 *     和 Project 窗口缩略图同源，URP 下工作正常 ✓
 *   ④ 产物是普通 PNG 资源，打包后零额外开销 ✓
 *
 * 【"正位"怎么理解】相机放在模型的"前上方 3/4 角"（.55, .75, -1 方向），
 *   这是游戏图标最常用的角度：既看得到正面朝向，又有立体感。
 *   如果觉得角度不对，改 previewDir 即可。
 *
 * 【透明背景】清屏色设成全透明，生成的 PNG 只含炮塔本身，
 *   卡片底色/边框不受影响 ✓
 * ===================================================================== */
public static class TurretCardIconSetup
{
    const string MenuRoot = "SnakeBastion/";
    const string TurretPrefabPath = "Assets/_Game/Prefabs/Snake_Turret.prefab";
    const string OutDir = "Assets/_Game/UI";
    const string OutPath = OutDir + "/TurretIcon_Default.png";

    // 输出分辨率：卡片图标区约 78px（cardWidth 150 × 0.52），
    // 输出 256 让高 DPI 屏幕也清晰 ✓
    const int Size = 256;

    // 相机相对"模型中心"的方向（前上方 3/4 角）
    static readonly Vector3 PreviewDir = new Vector3(0.55f, 0.75f, -1f);

    [MenuItem(MenuRoot + "41. 生成炮塔卡片图标（渲染真实模型）", false, 41)]
    public static void Run()
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(TurretPrefabPath);
        if (prefab == null)
        {
            Debug.LogError($"【卡片图标】找不到炮塔 prefab：{TurretPrefabPath}\n" +
                           "请先执行菜单 36 生成 Snake_Turret.prefab。");
            return;
        }

        Texture2D tex = RenderPreview(prefab);
        if (tex == null)
        {
            Debug.LogError("【卡片图标】渲染失败，请把 Console 的报错发我。");
            return;
        }

        EnsureFolder(OutDir);
        byte[] png = tex.EncodeToPNG();
        Object.DestroyImmediate(tex);

        // 覆盖写（幂等）
        System.IO.File.WriteAllBytes(OutPath, png);
        AssetDatabase.ImportAsset(OutPath, ImportAssetOptions.ForceSynchronousImport);

        // ---- 设成 Sprite（UI Image 要用 Sprite，不是 Texture）----
        TextureImporter imp = AssetImporter.GetAtPath(OutPath) as TextureImporter;
        if (imp != null)
        {
            imp.textureType = TextureImporterType.Sprite;
            imp.spriteImportMode = SpriteImportMode.Single;
            imp.alphaIsTransparency = true;
            imp.mipmapEnabled = false;
            imp.wrapMode = TextureWrapMode.Clamp;
            imp.filterMode = FilterMode.Bilinear;
            imp.maxTextureSize = Mathf.Max(Size, imp.maxTextureSize);
            imp.SaveAndReimport();
        }

        Sprite sprite = AssetDatabase.LoadAssetAtPath<Sprite>(OutPath);
        if (sprite == null)
        {
            Debug.LogError($"【卡片图标】PNG 已生成，但没能读成 Sprite：{OutPath}");
            return;
        }

        // ---- 自动填进卡片配置 ----
        int filled = FillCardIcons(sprite);

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        Debug.Log($"【卡片图标】完成 ✓\n" +
                  $"  · PNG：{OutPath}（{Size}×{Size}，透明背景）\n" +
                  $"  · 已填进 {filled} 张卡片\n" +
                  $"  · 角度：相机方向 {PreviewDir}（前上方 3/4 角）\n" +
                  "  · 想换角度/大小：改脚本顶部的 PreviewDir / Size 后重跑本菜单\n" +
                  "  · 想换图案：直接替换该 PNG 即可（保持 Sprite 类型）");
    }

    /// <summary>
    /// 用 PreviewRenderUtility 把 prefab 渲染成 Texture2D。
    /// 【为什么要算包围盒】炮塔由"底座 + 炮台"两个子物体拼成，
    ///   高度和中心都不是原点；写死相机距离会导致构图偏上/偏下 ✗
    /// </summary>
    static Texture2D RenderPreview(GameObject prefab)
    {
        var utility = new PreviewRenderUtility();
        GameObject instance = null;

        try
        {
            instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            instance.hideFlags = HideFlags.HideAndDontSave;

            // ---- 算包围盒（决定相机距离和看向哪里）----
            Bounds bounds = new Bounds(Vector3.zero, Vector3.one);
            bool hasBounds = false;

            foreach (Renderer r in instance.GetComponentsInChildren<Renderer>())
            {
                if (r == null) continue;
                if (!hasBounds) { bounds = r.bounds; hasBounds = true; }
                else bounds.Encapsulate(r.bounds);
            }
            if (!hasBounds) bounds = new Bounds(instance.transform.position, Vector3.one);

            float radius = Mathf.Max(0.05f, bounds.extents.magnitude);
            Camera cam = utility.camera;
            float fovRad = cam.fieldOfView * 0.5f * Mathf.Deg2Rad;
            // 1.25 是留边系数：模型不要顶满画面
            float dist = radius * 1.25f / Mathf.Tan(fovRad);

            // ---- 相机摆放 ----
            Vector3 dir = PreviewDir.normalized;
            cam.transform.position = bounds.center + dir * dist;
            cam.transform.LookAt(bounds.center);
            cam.nearClipPlane = Mathf.Max(0.01f, dist - radius * 3f);
            cam.farClipPlane = dist + radius * 3f;

            // ---- 透明背景 ----
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0f, 0f, 0f, 0f);

            utility.AddSingleGO(instance);

            // ---- 渲染 ----
            utility.BeginPreview(new Rect(0, 0, Size, Size), GUIStyle.none);
            cam.Render();
            Texture result = utility.EndPreview();
            if (result == null)
            {
                Debug.LogError("【卡片图标】PreviewRenderUtility 返回空纹理。");
                return null;
            }

            // EndPreview 返回的是共享 RT，必须拷到自己的 Texture2D 才能编码成 PNG
            RenderTexture rt = RenderTexture.GetTemporary(Size, Size, 24, RenderTextureFormat.ARGB32);
            Graphics.Blit(result, rt);
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = rt;

            var tex = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
            tex.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
            tex.Apply();

            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);

            // ---- 兜底检查：如果渲染出来全透明，说明有问题，早点报出来 ----
            if (IsFullyTransparent(tex))
            {
                Debug.LogWarning("【卡片图标】渲染结果全透明 —— 可能是 URP 下光线/裁剪问题。" +
                                 "图标会显示为空白，请把这条警告发我。");
            }

            return tex;
        }
        catch (System.Exception e)
        {
            Debug.LogError("【卡片图标】渲染时异常：" + e);
            return null;
        }
        finally
        {
            if (instance != null) Object.DestroyImmediate(instance);
            utility.Cleanup();
        }
    }

    /// <summary>抽样检查是否全透明（每 16 像素取一个点，够用且快）。</summary>
    static bool IsFullyTransparent(Texture2D tex)
    {
        Color32[] px = tex.GetPixels32();
        for (int i = 0; i < px.Length; i += 16)
        {
            if (px[i].a > 8) return false;
        }
        return true;
    }

    /// <summary>把所有未填图标的卡片都填上这张 Sprite。返回填了几张。</summary>
    static int FillCardIcons(Sprite sprite)
    {
        TurretCardBar bar = Object.FindObjectOfType<TurretCardBar>();
        if (bar == null)
        {
            Debug.LogWarning("【卡片图标】场景里没找到 TurretCardBar，需要手动把 Sprite 拖到卡片的 Icon 字段。");
            return 0;
        }

        var so = new SerializedObject(bar);
        SerializedProperty cards = so.FindProperty("cards");
        if (cards == null || !cards.isArray || cards.arraySize == 0)
        {
            Debug.LogWarning("【卡片图标】TurretCardBar 的 cards 列表为空。");
            return 0;
        }

        int filled = 0;
        for (int i = 0; i < cards.arraySize; i++)
        {
            SerializedProperty elem = cards.GetArrayElementAtIndex(i);
            SerializedProperty iconProp = elem.FindPropertyRelative("icon");
            if (iconProp == null) continue;

            // 已经手动填过的不覆盖（尊重手动配置）
            if (iconProp.objectReferenceValue != null) continue;

            iconProp.objectReferenceValue = sprite;
            filled++;
        }

        if (filled > 0)
        {
            so.ApplyModifiedProperties();
            EditorUtility.SetDirty(bar);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(
                UnityEditor.SceneManagement.EditorSceneManager.GetActiveScene());
        }

        return filled;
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
