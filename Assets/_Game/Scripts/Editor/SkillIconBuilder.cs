using UnityEngine;
using UnityEditor;
using System.IO;

/* =====================================================================
 * 技能图标生成 SkillIconBuilder（编辑器专用）
 * ---------------------------------------------------------------------
 * 用蛇尾模型（Snake_Flat_Tail.prefab）**离屏渲染**一张图标 PNG，
 * 存到 Assets/_Game/Resources/Icons/Skill_TailWhip.png，并设为 Sprite。
 *
 * 【为什么用"离屏渲染"而不是截图/手绘】
 *   ① 游戏里已经有蛇尾模型，直接渲染 = 图标和游戏里长得一模一样 ✓
 *   ② 不用找美术资源、不用手绘，改模型时重跑一次图标自动跟着变 ✓
 *   ③ 透明背景（PNG 带 alpha），能直接摆在卡片上 ✓
 *
 * 【怎么做到的】
 *   临时建一个相机 + 一盏灯 + 模型实例，把相机渲染到 RenderTexture，
 *   再把 RenderTexture 读回 Texture2D，编码成 PNG 写到磁盘。
 *   全过程在一个方法里完成，结束立刻清理临时对象 ✓
 *
 * 【为什么要处理"朝向"】
 *   蛇尾模型的长轴沿 +X，而相机默认看 +Z —— 正对着会看到一个窄条。
 *   所以把相机/模型摆成一个能看清"尾巴轮廓"的角度 ✓
 * ===================================================================== */
public static class SkillIconBuilder
{
    const string MenuRoot = "SnakeBastion/";
    const string TailPrefabPath = "Assets/_Game/Prefabs/Snake_Flat_Tail.prefab";
    // 【为什么放 Resources 下】SkillCardBar 运行时用 Resources.Load<Sprite>("Icons/Skill_TailWhip")
    //   加载图标，只有 Resources 目录里的资源能被这样按路径加载 ✓
    //   放别的地方就得手动拖 Inspector，容易漏 ✗
    const string IconDir = "Assets/_Game/Resources/Icons";
    const string IconPath = "Assets/_Game/Resources/Icons/Skill_TailWhip.png";

    const int IconSize = 256;

    [MenuItem(MenuRoot + "58. 生成甩尾技能图标（蛇尾）", false, 58)]
    public static void BuildIcon()
    {
        if (Application.isPlaying)
        {
            Debug.LogWarning("【技能图标】请先退出 Play 模式。");
            return;
        }

        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(TailPrefabPath);
        if (prefab == null)
        {
            Debug.LogError($"【技能图标】找不到 {TailPrefabPath}");
            return;
        }

        EnsureDir();

        // ===== 临时场景对象 =====
        // ===== 【用专用 Layer 隔离，只渲染模型本身】=====
        // 【踩过的坑：图标里拍进了整个场景（核心基地、能量球、地面…）】
        //   原因：PrefabUtility.InstantiatePrefab 把模型放进了**当前场景**，
        //   相机在场景里就拍到了周围所有物体 ✗
        //   【修法】给模型和灯单独一个 Layer，相机 cullingMask 只包含这一层。
        //   比"把相机搬到很远的地方"可靠 —— 远处也可能撞上别的东西。
        int iconLayer = EnsureIconLayer();

        // 用一个远离场景原点的位置（双保险：即使 Layer 有问题也不会拍到场景中心）
        var root = new GameObject("__IconRenderRoot");
        root.transform.position = new Vector3(5000f, 5000f, 5000f);
        var camGO = new GameObject("__IconCam");
        var lightGO = new GameObject("__IconLight");
        GameObject model = null;
        RenderTexture rt = null;

        try
        {
            // ---- 模型实例 ----
            model = (GameObject)PrefabUtility.InstantiatePrefab(prefab, root.transform);
            model.transform.localPosition = Vector3.zero;
            // 【为什么要转】蛇尾模型的长轴沿 **+X**，而相机看向 **+Z** ——
            //   不转的话只能看到窄窄的侧面轮廓，图标几乎认不出是什么 ✗
            //   绕 Y 转 -35° 并略微俯视，能看到"尾巴的三维形状 + 侧面细节"，
            //   比正对或纯侧视都更有辨识度 ✓
            model.transform.localRotation = Quaternion.identity;
            model.transform.localEulerAngles = new Vector3(-18f, -35f, 0f);

            // 【关键】模型整棵子树都设到 iconLayer，相机才只拍到它
            SetLayerRecursive(model, iconLayer);

            // ---- 灯：正面打光，否则模型是黑的 ----
            var light = lightGO.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.4f;
            light.color = Color.white;
            lightGO.transform.rotation = Quaternion.Euler(35f, 145f, 0f);
            // 灯也放到这个 Layer（虽然灯不参与 cullingMask，保持一致更清晰）
            lightGO.layer = iconLayer;

            // 补一盏环境光：避免背光面全黑（图标的可读性优先）
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.45f, 0.5f, 0.58f);

            // ---- 相机 ----
            var cam = camGO.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            // 透明背景：alpha = 0，这样 PNG 摆在卡片上没有黑底 ✓
            cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
            cam.orthographic = true;
            cam.orthographicSize = 1.6f;         // 根据模型尺寸调：完整包住尾巴
            cam.nearClipPlane = 0.01f;
            cam.farClipPlane = 50f;
            // 【核心：只渲染 iconLayer】其它层全部屏蔽，场景里的东西不会入镜 ✓
            cam.cullingMask = 1 << iconLayer;
            camGO.transform.position = new Vector3(5000f, 5000f, 4994f);
            camGO.transform.rotation = Quaternion.identity;   // 看 +Z

            // ---- 相机位置与模型位置的关系 ----
            // 【为什么两个都放在 5000 附近】root 已经在 (5000,5000,5000)，
            //   相机放在 z 方向往前 6 → 模型正好在相机正前方 6 米处 ✓
            //   （不要再把 root 改回原点，否则会跑到场景中心和原有物体重叠）
            //   相机看 +Z，模型在 (5000,5000,5000)，相机在 (5000,5000,4994) → 正好 ±3 米内可见

            // ---- 渲染到 RenderTexture ----
            rt = new RenderTexture(IconSize, IconSize, 24, RenderTextureFormat.ARGB32);
            rt.antiAliasing = 4;   // 抗锯齿：图标边缘更干净
            rt.Create();

            cam.targetTexture = rt;
            cam.Render();

            // ---- 读回 Texture2D ----
            var prev = RenderTexture.active;
            RenderTexture.active = rt;

            var tex = new Texture2D(IconSize, IconSize, TextureFormat.RGBA32, false);
            tex.ReadPixels(new Rect(0, 0, IconSize, IconSize), 0, 0);
            tex.Apply();

            RenderTexture.active = prev;

            // ---- 写 PNG ----
            byte[] png = tex.EncodeToPNG();
            string fullPath = Path.Combine(Directory.GetCurrentDirectory(), IconPath);
            File.WriteAllBytes(fullPath, png);
            Object.DestroyImmediate(tex);

            AssetDatabase.Refresh();

            // ---- 设为 Sprite 并调整导入设置 ----
            var importer = AssetImporter.GetAtPath(IconPath) as TextureImporter;
            if (importer != null)
            {
                importer.textureType = TextureImporterType.Sprite;
                importer.spriteImportMode = SpriteImportMode.Single;
                importer.alphaIsTransparency = true;
                importer.mipmapEnabled = false;
                importer.filterMode = FilterMode.Bilinear;
                // 【关键：不压缩】图标很小，压缩会糊；Andriod/iOS 的压缩格式在 PC 上也不需要
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                importer.maxTextureSize = 256;
                importer.SaveAndReimport();
            }

            Debug.Log($"【技能图标】生成完成 ✓\n" +
                      $"  · 文件：{IconPath}（{IconSize}×{IconSize}，透明背景）\n" +
                      $"  · 来源：{TailPrefabPath} 离屏渲染\n" +
                      "  · 已设为 Sprite，可直接拖到 SkillCardBar 的 Icon 字段\n" +
                      "想换角度：改 BuildIcon 里的模型旋角/相机 orthographicSize 后重跑");
        }
        catch (System.Exception ex)
        {
            Debug.LogError($"【技能图标】生成失败：{ex.Message}");
        }
        finally
        {
            // ---- 清理临时对象（无论成功失败都必须清）----
            //
            // 【踩过的坑：控制台报 "Releasing render texture that is set as Camera.targetTexture!"】
            //   原因：直接 DestroyImmediate(RT) 时，相机的 targetTexture 还指着它。
            //   Unity 检测到"这块 RT 还挂在相机上却被释放"，就警告 ✗
            //   【修法】先 camera.targetTexture = null 断开引用，再 Release/Destroy ✓
            //   而且必须先解绑再销毁相机 —— 否则相机被销毁时也会触发同类警告。
            if (camGO != null)
            {
                var cam = camGO.GetComponent<Camera>();
                if (cam != null) cam.targetTexture = null;
            }

            if (rt != null)
            {
                rt.Release();
                Object.DestroyImmediate(rt);
            }
            if (model != null) Object.DestroyImmediate(model);
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(camGO);
            Object.DestroyImmediate(lightGO);
        }
    }

    /// <summary>
    /// 确保有一个专用于图标渲染的 Layer，返回它的索引。
    ///
    /// 【为什么要动 Layer】
    ///   模型实例化后和场景里所有物体在同一层，相机不管怎么摆都可能拍到别的东西
    ///   （实测就拍进了核心基地、能量球、地面）✗
    ///   给模型单独一层 + 相机只渲染这层 = 100% 只拍到模型 ✓
    ///
    /// 【为什么用 31 号层】31 是内置层里的最后一个空位，项目约定不用它做别的用途
    ///   （0=Default, 1~7=Unity 内置, 8~31=用户自定义）。
    ///   如果以后被占用了，改 UserLayer 常量即可。
    /// </summary>
    const int UserLayer = 31;

    static int EnsureIconLayer()
    {
        // 检查该层是否已有名字（被占用）
        string existing = LayerMask.LayerToName(UserLayer);
        if (string.IsNullOrEmpty(existing))
        {
            // 空层：设置名字，方便在 Inspector 里识别
            var tagManager = new SerializedObject(
                AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset")[0]);
            var layers = tagManager.FindProperty("layers");
            if (layers != null && UserLayer < layers.arraySize)
            {
                layers.GetArrayElementAtIndex(UserLayer).stringValue = "IconRender";
                tagManager.ApplyModifiedProperties();
            }
        }
        return UserLayer;
    }

    /// <summary>把物体及所有子物体设到指定 Layer（模型通常是多级父子结构）。</summary>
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
