using UnityEngine;
using UnityEditor;

/* =====================================================================
 * 能量球换模型 EnergyOrbVisualSetup（编辑器专用）
 * ---------------------------------------------------------------------
 * 把 EnergyOrb.prefab 里的"内置 Sphere + 纯色材质"换成
 * Kenney Tower Defense Kit 的 detail-crystal.glb（CC0）。
 *
 * 【为什么是"改 prefab 内容"而不是新建 prefab】
 *   EnergyManager 用 SimplePool.Get(orbPrefab) 取球，场景里已经把
 *   orbPrefab 指向 EnergyOrb.prefab。原地改造这个 prefab，
 *   场景引用、对象池配置全都不用动 ✓
 *
 * 【为什么要保留一个"根物体 + 子模型"结构】
 *   glb 的根节点往往带导入器的坐标轴修正（旋转/缩放），
 *   直接把 glb 当根节点会和 EnergyManager 的 floatHeight / 悬浮动画打架 ✗
 *   包一层空根节点：位置、高度、缩放都归它管，glb 只当纯视觉子物体 ✓
 *
 * 【为什么缩放要交给 Inspector】
 *   水晶模型的原始尺寸和旧 Sphere(0.6) 完全不同，
 *   不写死、留一个 orbScale 字段，美术/玩家可在 prefab 里随手调。
 * ===================================================================== */
public static class EnergyOrbVisualSetup
{
    const string MenuRoot = "SnakeBastion/";
    // 【换用玩家新下载的 magic_orb.glb】
    //   · 全部纹理内嵌（不依赖外部 colormap.png，比上次 Kenney 水晶省心）
    //   · 带骨骼动画（30 节点 / 4 mesh / 4 材质），Sketchfab 风格魔法球
    //   · 部分材质 alphaMode=BLEND（半透明水晶层），这是模型本身的设计
    const string SourcePath = "Assets/_Game/Models/16_MagicOrb/magic_orb.glb";
    const string PrefabPath = "Assets/_Game/Prefabs/EnergyOrb.prefab";

    // 【为什么是 1.6】
    //   实测 magic_orb.glb 原始包围盒 0.24 × 0.37 × 0.24，最大边 0.366，
    //   比之前的 detail-crystal(0.425) 还小一点。
    //   乘 1.6 → 约 0.59，和旧 Sphere(0.6) 相当，在 59×59 大地图俯视下看得清 ✓
    //   模型原始尺寸用 glb 的 POSITION accessor min/max 量出来，不靠猜。
    const float DefaultScale = 1.6f;

    [MenuItem(MenuRoot + "34. 能量球换成魔法球（magic_orb）", false, 34)]
    public static void Apply()
    {
        if (!System.IO.File.Exists(SourcePath))
        {
            Debug.LogError($"【能量球】文件不存在：{SourcePath}");
            return;
        }

        // 【关键：先把所有可能相关的选中清空】
        //   SerializedObjectNotCreatableException / GameObjectInspector.OnDisable NRE
        //   的根因是"正在 Inspector 里查看的对象被替换/重新导入"。
        //   不仅 EnergyOrb.prefab，glb 本身被选中时重新导入也会触发，所以两个都清。
        GameObject existing = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        Object glb = AssetDatabase.LoadMainAssetAtPath(SourcePath);
        if (Selection.activeObject == existing || Selection.activeObject == glb ||
            (glb != null && Selection.activeObject != null &&
             AssetDatabase.GetAssetPath(Selection.activeObject) == SourcePath))
        {
            Selection.activeObject = null;
        }

        // 【不要无条件 ForceSynchronousImport】
        //   21MB 的 glb 若正被 Inspector 选中，强制重导入会让它的 SerializedObject 失效 ✗
        //   改为：先直接 Load；只有返回 null（确实还没导入）才补一次导入。
        GameObject src = AssetDatabase.LoadAssetAtPath<GameObject>(SourcePath);
        if (src == null)
        {
            AssetDatabase.ImportAsset(SourcePath, ImportAssetOptions.ForceSynchronousImport);
            src = AssetDatabase.LoadAssetAtPath<GameObject>(SourcePath);
        }
        if (src == null)
        {
            Debug.LogError($"【能量球】找不到模型 {SourcePath}\n" +
                           "请确认 magic_orb.glb 已导入（Project 里能看到 3D 预览）。\n" +
                           "若 Console 有 Failed to import，先看 Inspector 里的错误详情。");
            return;
        }

        // 用 delayCall 把 prefab 写入推迟到下一帧：
        //   这样 Inspector 有足够时间完成当前帧的清理，避免覆盖保存时对象还被引用 ✗→✓
        EditorApplication.delayCall += () => DoApply(src);
    }

    /// <summary>真正执行 prefab 覆盖（由 delayCall 在下一帧调用）。</summary>
    static void DoApply(GameObject src)
    {
        // 再清一次选中，保险
        Selection.activeObject = null;

        // ---- 根节点：只挂 Transform，承载位置/高度/缩放 ----
        var root = new GameObject("EnergyOrb");
        root.transform.localScale = Vector3.one * DefaultScale;

        // ---- 子物体：水晶模型本体 ----
        GameObject model = (GameObject)PrefabUtility.InstantiatePrefab(src, root.transform);
        model.name = "Crystal";
        model.transform.localPosition = Vector3.zero;
        model.transform.localRotation = Quaternion.identity;
        model.transform.localScale = Vector3.one;

        // ---- 去掉碰撞体（项目规则：不用物理碰撞）----
        foreach (Collider c in root.GetComponentsInChildren<Collider>(true))
        {
            Object.DestroyImmediate(c);
        }

        // ---- 原地覆盖保存（保留 GUID，场景引用不断）----
        GameObject saved = PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
        Object.DestroyImmediate(root);

        if (saved == null)
        {
            Debug.LogError("【能量球】prefab 保存失败。");
            return;
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Selection.activeObject = null;

        Debug.Log($"【能量球】已换成魔法球 ✓\n" +
                  $"  · 资源：{SourcePath}（玩家提供 magic_orb.glb，纹理全部内嵌）\n" +
                  $"  · prefab：{PrefabPath}（原地覆盖，场景引用不变）\n" +
                  $"  · 根节点缩放 {DefaultScale}：大小在 Inspector 里调 EnergyOrb 的 Scale\n" +
                  "  · 悬浮高度仍在 EnergyManager 的 Float Height 里调\n" +
                  "请 Ctrl+S 保存，然后 Play 看效果。");
    }

    [MenuItem(MenuRoot + "35. 能量球回退到旧 Sphere", false, 35)]
    public static void Revert()
    {
        // 兜底：万一水晶不合适，一键回到原来的纯色球体
        var existing = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        if (existing != null && Selection.activeObject == existing) Selection.activeObject = null;

        var root = new GameObject("EnergyOrb");
        root.transform.localScale = Vector3.one * 0.6f;

        // 内置 Sphere 网格
        Mesh sphere = Resources.GetBuiltinResource<Mesh>("Sphere.fbx");
        var go = new GameObject("Sphere", typeof(MeshFilter), typeof(MeshRenderer));
        go.transform.SetParent(root.transform, false);
        go.GetComponent<MeshFilter>().sharedMesh = sphere;

        Shader sh = Shader.Find("Universal Render Pipeline/Lit");
        if (sh == null) sh = Shader.Find("Standard");
        var mat = new Material(sh) { name = "EnergyOrbMat" };
        mat.SetColor("_BaseColor", new Color(0.2f, 0.9f, 1f, 1f));
        mat.SetColor("_Color", new Color(0.2f, 0.9f, 1f, 1f));
        go.GetComponent<MeshRenderer>().sharedMaterial = mat;

        GameObject saved = PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
        Object.DestroyImmediate(root);
        if (saved == null) { Debug.LogError("【能量球】回退失败。"); return; }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Selection.activeObject = null;
        Debug.Log("【能量球】已回退到旧的青色 Sphere ✓");
    }
}
