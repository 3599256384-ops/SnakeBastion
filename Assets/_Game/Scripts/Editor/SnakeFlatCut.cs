using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;

/* =====================================================================
 * 蛇模型「平口切割」工具 SnakeFlatCut（编辑器专用）
 * ---------------------------------------------------------------------
 * 把整条骨骼蒙皮蛇，用【垂直于长轴的平面】切成若干段，
 * 每个切口都是平整的横截面 → 段与段拼接时严丝合缝、没有锯齿。
 *
 * 【为什么从"按骨骼权重分组"改成"平面切割"】
 *   上一版按每个三角形"权重最大的骨骼"分组，边界是沿着三角形边缘走的，
 *   于是切口呈锯齿状（模型表面本来就是一节节金属环 + 斜向三角形）✗
 *   一节节重复拼接时，锯齿很难对齐，割裂感很强。
 *
 *   平口切割的做法：
 *     · 定一个平面 x = cutPos
 *     · 完全在左边的三角形 → 归左段；完全在右边 → 归右段
 *     · **跨越平面的三角形 → 用平面把它真正切开**（求交点、生成新顶点）
 *     · 于是切口是一条整齐的直线/平面，两段能贴住 ✓
 *
 * 【为什么"头往后面切一点也没关系"】
 *   用户明确说：宁可头段短一点，也要平滑连接。
 *   所以头/尾的切点可以往内挪，保证中间身段全是规整的平口段。
 *
 * 【切割轴自动检测】
 *   GLB 里有坐标轴修正矩阵（Sketchfab 导出常见），导入 Unity 后长轴可能变。
 *   所以不硬编码 X，而是读导入后 mesh 的包围盒，取跨度最大的那根轴 ✓
 *
 * 【切面封盖】
 *   切开后横截面是空的会露内部。本工具给每个切口生成一个"盖子"
 *   （用切口上所有交点算个中心点，扇形三角化），颜色取原材质，
 *   这样从斜上方看不会看到空心 ✓
 * ===================================================================== */
public static class SnakeFlatCut
{
    const string MenuRoot = "SnakeBastion/";
    const string SrcPath = "Assets/_Game/Models/12_Snake/MedusaSnake.glb";
    const string OutDir = "Assets/_Game/Models/12_Snake/FlatCut";
    const string PrefabDir = "Assets/_Game/Prefabs";

    // 中间身段切成几段（切得越多，每段越短、越接近一个格子）
    const int bodySegmentCount = 12;

    [MenuItem(MenuRoot + "27. 平口切割蛇模型（头/身/尾，切口平整）", false, 27)]
    public static void Cut()
    {
        // ---- ① 确保 mesh 可读 ----
        EnsureReadable(SrcPath);

        GameObject srcAsset = AssetDatabase.LoadAssetAtPath<GameObject>(SrcPath);
        if (srcAsset == null)
        {
            Debug.LogError($"【平口切】找不到源模型：{SrcPath}");
            return;
        }

        GameObject temp = (GameObject)PrefabUtility.InstantiatePrefab(srcAsset);
        if (temp == null) temp = Object.Instantiate(srcAsset);

        // 找 mesh：glTFast 导入的是 SkinnedMeshRenderer（sharedMesh 挂在它身上，没有 MeshFilter），
        //   而普通 FBX 走 MeshFilter + MeshRenderer。两种都要兼容，否则会误报"找不到 mesh" ✗
        //   （上一版 SnakeMeshSplitter 用的就是 SkinnedMeshRenderer，已验证能读到数据）
        Mesh srcMesh = null;
        Material sharedMat = null;

        SkinnedMeshRenderer smr = temp.GetComponentInChildren<SkinnedMeshRenderer>(true);
        if (smr != null && smr.sharedMesh != null)
        {
            srcMesh = smr.sharedMesh;
            if (smr.sharedMaterials != null && smr.sharedMaterials.Length > 0)
                sharedMat = smr.sharedMaterials[0];
        }

        if (srcMesh == null)
        {
            MeshFilter[] filters = temp.GetComponentsInChildren<MeshFilter>(true);
            foreach (MeshFilter mf in filters)
            {
                if (mf.sharedMesh == null) continue;
                srcMesh = mf.sharedMesh;
                Renderer r = mf.GetComponent<Renderer>();
                if (r != null && r.sharedMaterials.Length > 0) sharedMat = r.sharedMaterials[0];
                break;
            }
        }

        if (srcMesh == null)
        {
            Debug.LogError("【平口切】模型里没有找到带 mesh 的 SkinnedMeshRenderer / MeshFilter。" +
                           "\n请确认 MedusaSnake.glb 已成功导入（Project 里能看到 3D 预览）。");
            Object.DestroyImmediate(temp);
            return;
        }

        Mesh mesh = Object.Instantiate(srcMesh);
        Vector3[] verts = mesh.vertices;
        int[] tris = mesh.triangles;

        if (verts.Length == 0 || tris.Length == 0)
        {
            Debug.LogError("【平口切】顶点/三角形为空 —— mesh 不可读（isReadable=false）。");
            Object.DestroyImmediate(temp);
            return;
        }

        // ---- ② 自动检测长轴 ----
        Vector3 min = verts[0], max = verts[0];
        foreach (Vector3 v in verts)
        {
            min = Vector3.Min(min, v);
            max = Vector3.Max(max, v);
        }
        Vector3 size = max - min;

        int axis = 0;                       // 0=X, 1=Y, 2=Z
        float longest = size.x;
        if (size.y > longest) { longest = size.y; axis = 1; }
        if (size.z > longest) { longest = size.z; axis = 2; }

        float aMin = axis == 0 ? min.x : axis == 1 ? min.y : min.z;
        float aMax = axis == 0 ? max.x : axis == 1 ? max.y : max.z;
        string axisName = axis == 0 ? "X" : axis == 1 ? "Y" : "Z";

        Debug.Log($"【平口切】长轴 = {axisName}，范围 {aMin:0.###} ~ {aMax:0.###}（跨度 {longest:0.###}）；" +
                  $"顶点 {verts.Length} / 三角形 {tris.Length / 3}");

        // ---- ③ 计算切点 ----
        // 布局（沿长轴从小到大）：
        //   [尾部区间] [  N 个身段  ] [头部区间]
        // 头尾各留 12% 给"头/尾"段，中间 76% 平分成 N 个身段。
        // 用户说"头往后面切一点没关系" → 头段区间可以再放宽一点，这里取 14%。
        float span = aMax - aMin;
        float headRatio = 0.14f;
        float tailRatio = 0.12f;

        float tailEnd = aMin + span * tailRatio;          // 尾段 / 身段 分界
        float headStart = aMax - span * headRatio;        // 身段 / 头段 分界

        var boundaries = new List<float> { aMin, tailEnd };
        int n = Mathf.Max(1, bodySegmentCount);
        for (int i = 1; i < n; i++)
        {
            boundaries.Add(Mathf.Lerp(tailEnd, headStart, (float)i / n));
        }
        boundaries.Add(headStart);
        boundaries.Add(aMax);

        Debug.Log($"【平口切】切 {boundaries.Count - 1} 段：尾 1 段 + 身 {n} 段 + 头 1 段；" +
                  $"身段单段长 {(headStart - tailEnd) / n:0.####}");

        // ---- ④ 逐段做平面切割 ----
        EnsureFolder(OutDir);

        var produced = new List<Mesh>();
        for (int s = 0; s < boundaries.Count - 1; s++)
        {
            float lo = boundaries[s];
            float hi = boundaries[s + 1];

            Mesh piece = ClipToSlab(mesh, lo, hi, axis, $"FlatSeg_{s:00}");
            if (piece == null || piece.vertexCount == 0)
            {
                Debug.LogWarning($"【平口切】第 {s} 段为空，跳过。");
                continue;
            }

            // 归零：让每段以自身中心为原点（摆格子时不会偏移）
            CenterMesh(piece);

            string path = $"{OutDir}/FlatSeg_{s:00}.asset";
            SaveMeshAsset(piece, path);
            produced.Add(AssetDatabase.LoadAssetAtPath<Mesh>(path));
        }

        // ---- ⑤ 生成 prefab ----
        // 命名规则：
        //   第 0 段 = 尾，最后一段 = 头（长轴从尾指向头，需按实际确认，见下方说明）
        //   中间取正中的一段作为"标准身段"
        int last = produced.Count - 1;
        Mesh bodyMesh = produced.Count > 2 ? produced[produced.Count / 2] : null;

        CreatePrefab(produced.Count > 0 ? produced[0] : null, sharedMat, $"{PrefabDir}/Snake_Flat_Tail.prefab");
        CreatePrefab(bodyMesh, sharedMat, $"{PrefabDir}/Snake_Flat_Body.prefab");
        CreatePrefab(last >= 0 ? produced[last] : null, sharedMat, $"{PrefabDir}/Snake_Flat_Head.prefab");

        // ---- ⑥ 清理 ----
        Object.DestroyImmediate(mesh);
        Object.DestroyImmediate(temp);

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        Debug.Log($"【平口切】完成 ✓ 共 {produced.Count} 段，输出到 {OutDir}/。\n" +
                  $"  · Snake_Flat_Body.prefab = 可无限重复的标准身段（平口）\n" +
                  $"  · 头/尾各一个 prefab\n" +
                  $"  ⚠ 请点菜单 28 并排预览，确认【哪一端是头】：\n" +
                  $"    如果头尾反了，把脚本里 CreatePrefab 的 produced[0] 与 produced[last] 对调即可。\n" +
                  "点菜单 28 预览切割结果。");
    }

    [MenuItem(MenuRoot + "28. 并排预览平口分段", false, 28)]
    public static void Preview()
    {
        GameObject old = GameObject.Find("SnakeFlatPreview");
        if (old != null) Undo.DestroyObjectImmediate(old);

        string[] guids = AssetDatabase.FindAssets("t:Mesh", new[] { OutDir });
        if (guids.Length == 0)
        {
            Debug.LogWarning("【预览】还没有平口分段，请先执行菜单 27。");
            return;
        }

        Material mat = null;
        GameObject headPrefab = AssetDatabase.LoadAssetAtPath<GameObject>($"{PrefabDir}/Snake_Flat_Head.prefab");
        if (headPrefab != null)
        {
            Renderer r = headPrefab.GetComponent<Renderer>();
            if (r != null) mat = r.sharedMaterial;
        }

        var root = new GameObject("SnakeFlatPreview");
        Undo.RegisterCreatedObjectUndo(root, "Create Snake Flat Preview");

        // 按名字排序：FlatSeg_00, 01, 02 ... 顺序沿着长轴
        var paths = guids.Select(g => AssetDatabase.GUIDToAssetPath(g))
                         .OrderBy(p => p, System.StringComparer.Ordinal)
                         .ToArray();

        for (int i = 0; i < paths.Length; i++)
        {
            Mesh m = AssetDatabase.LoadAssetAtPath<Mesh>(paths[i]);
            if (m == null) continue;

            var go = new GameObject(System.IO.Path.GetFileNameWithoutExtension(paths[i]),
                typeof(MeshFilter), typeof(MeshRenderer));
            go.transform.SetParent(root.transform, false);
            go.transform.position = new Vector3(i * 1.0f, 0f, 0f);

            go.GetComponent<MeshFilter>().sharedMesh = m;
            var mr = go.GetComponent<MeshRenderer>();
            if (mat != null) mr.sharedMaterial = mat;
        }

        EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
        Debug.Log($"【预览】已把 {paths.Length} 段沿 X 轴并排摆开（间隔 1 单位）。" +
                  "看哪一端有眼睛/嘴巴 = 头。看完删掉 SnakeFlatPreview 即可。");
    }

    // ===== 核心：平面切割 =====

    /// <summary>
    /// 从源 mesh 里切出「长轴坐标 ∈ [lo, hi]」的那一片，两端都是平口。
    ///
    /// 【算法：Sutherland–Hodgman 多边形裁剪，做两次】
    ///   每个三角形是一个 3 顶点多边形：
    ///     ① 用平面 axis >= lo 裁剪（丢掉更靠近尾的部分）
    ///     ② 用平面 axis <= hi 裁剪（丢掉更靠近头的部分）
    ///   裁剪时，跨越平面的边会被求出**新交点**（含 UV/法线插值），
    ///   所以切口是数学上精确的平面，没有锯齿 ✓
    ///
    ///   裁剪结果可能是 3~4 边形，扇形三角化后再加入输出列表。
    ///
    /// 【为什么带 UV/法线一起插值】
    ///   新生成的交点顶点必须也有正确的 UV，否则切口处贴图会拉伸/错乱 ✗
    /// </summary>
    static Mesh ClipToSlab(Mesh src, float lo, float hi, int axis, string name)
    {
        var srcV = new List<Vector3>(); src.GetVertices(srcV);
        var srcN = new List<Vector3>(); src.GetNormals(srcN);
        var srcT = new List<Vector4>(); src.GetTangents(srcT);
        var srcUV = new List<Vector2>(); src.GetUVs(0, srcUV);

        int[] srcTris = src.triangles;

        var outV = new List<Vector3>();
        var outN = new List<Vector3>();
        var outT = new List<Vector4>();
        var outUV = new List<Vector2>();
        var outTris = new List<int>();

        // 切面上的交点收集（用于生成封盖）
        var loCap = new List<Vert>();
        var hiCap = new List<Vert>();

        for (int t = 0; t < srcTris.Length; t += 3)
        {
            var poly = new List<Vert>
            {
                MakeVert(srcTris[t],     srcV, srcN, srcT, srcUV),
                MakeVert(srcTris[t + 1], srcV, srcN, srcT, srcUV),
                MakeVert(srcTris[t + 2], srcV, srcN, srcT, srcUV),
            };

            poly = ClipPlane(poly, axis, lo, true);   // 保留 >= lo
            if (poly.Count < 3) continue;
            poly = ClipPlane(poly, axis, hi, false);  // 保留 <= hi
            if (poly.Count < 3) continue;

            // 扇形三角化
            int baseIdx = outV.Count;
            foreach (Vert v in poly)
            {
                outV.Add(v.pos);
                outN.Add(v.normal);
                outT.Add(v.tangent);
                outUV.Add(v.uv);

                // 落在切面附近的顶点，收集起来做封盖
                float a = AxisValue(v.pos, axis);
                if (Mathf.Abs(a - lo) < 1e-4f) loCap.Add(v);
                if (Mathf.Abs(a - hi) < 1e-4f) hiCap.Add(v);
            }
            for (int k = 1; k < poly.Count - 1; k++)
            {
                outTris.Add(baseIdx);
                outTris.Add(baseIdx + k);
                outTris.Add(baseIdx + k + 1);
            }
        }

        // 封盖：用切面上的点算中心，扇形补一圈三角形，遮住空心
        AddCap(loCap, axis, lo, false, outV, outN, outT, outUV, outTris);
        AddCap(hiCap, axis, hi, true, outV, outN, outT, outUV, outTris);

        if (outV.Count == 0 || outTris.Count == 0) return null;

        var result = new Mesh { name = name };
        result.SetVertices(outV);
        result.SetNormals(outN);
        result.SetTangents(outT);
        result.SetUVs(0, outUV);
        result.SetTriangles(outTris, 0);
        result.RecalculateBounds();
        return result;
    }

    /// <summary>用一个平面裁多边形。keepGreater=true 保留 axis>=plane，否则保留 axis<=plane。</summary>
    static List<Vert> ClipPlane(List<Vert> poly, int axis, float plane, bool keepGreater)
    {
        var res = new List<Vert>();
        for (int i = 0; i < poly.Count; i++)
        {
            Vert cur = poly[i];
            Vert nxt = poly[(i + 1) % poly.Count];

            float a = AxisValue(cur.pos, axis);
            float b = AxisValue(nxt.pos, axis);

            bool curIn = keepGreater ? (a >= plane) : (a <= plane);
            bool nxtIn = keepGreater ? (b >= plane) : (b <= plane);

            if (curIn) res.Add(cur);

            // 一进一出 → 求交点
            if (curIn != nxtIn)
            {
                float denom = b - a;
                float t = Mathf.Abs(denom) < 1e-8f ? 0f : (plane - a) / denom;
                t = Mathf.Clamp01(t);
                res.Add(LerpVert(cur, nxt, t));
            }
        }
        return res;
    }

    /// <summary>给切面补一个盖子（扇形三角化），避免看到空心。</summary>
    static void AddCap(List<Vert> cap, int axis, float plane, bool front,
                       List<Vector3> outV, List<Vector3> outN, List<Vector4> outT,
                       List<Vector2> outUV, List<int> outTris)
    {
        // 少于 3 个不同点没法构成面
        if (cap == null || cap.Count < 3) return;

        // 去重（很多三角形共享交点）
        var uniq = new List<Vert>();
        foreach (Vert v in cap)
        {
            bool dup = false;
            foreach (Vert u in uniq)
            {
                if ((u.pos - v.pos).sqrMagnitude < 1e-10f) { dup = true; break; }
            }
            if (!dup) uniq.Add(v);
        }
        if (uniq.Count < 3) return;

        // 中心点
        Vector3 center = Vector3.zero;
        foreach (Vert v in uniq) center += v.pos;
        center /= uniq.Count;

        // 按切面内的角度排序，保证扇形不自交
        uniq.Sort((p, q) => AngleKey(p.pos - center, axis).CompareTo(AngleKey(q.pos - center, axis)));

        Vector3 capNormal = new Vector3(
            axis == 0 ? (front ? 1f : -1f) : 0f,
            axis == 1 ? (front ? 1f : -1f) : 0f,
            axis == 2 ? (front ? 1f : -1f) : 0f);

        int ci = outV.Count;
        outV.Add(center); outN.Add(capNormal); outT.Add(new Vector4(1, 0, 0, 1)); outUV.Add(Vector2.one * 0.5f);

        int start = outV.Count;
        foreach (Vert v in uniq)
        {
            outV.Add(v.pos);
            outN.Add(capNormal);
            outT.Add(new Vector4(1, 0, 0, 1));
            outUV.Add(v.uv);
        }

        for (int i = 0; i < uniq.Count; i++)
        {
            int a = start + i;
            int b = start + (i + 1) % uniq.Count;
            if (front) { outTris.Add(ci); outTris.Add(a); outTris.Add(b); }
            else { outTris.Add(ci); outTris.Add(b); outTris.Add(a); }
        }
    }

    /// <summary>算一个点在"切面平面内"的极角，用于封盖扇形排序。</summary>
    static float AngleKey(Vector3 d, int axis)
    {
        return axis == 0 ? Mathf.Atan2(d.z, d.y)
             : axis == 1 ? Mathf.Atan2(d.x, d.z)
                         : Mathf.Atan2(d.y, d.x);
    }

    // ===== 顶点数据结构 =====
    struct Vert
    {
        public Vector3 pos;
        public Vector3 normal;
        public Vector4 tangent;
        public Vector2 uv;
    }

    static Vert MakeVert(int i, List<Vector3> v, List<Vector3> n, List<Vector4> t, List<Vector2> uv)
    {
        return new Vert
        {
            pos = i < v.Count ? v[i] : Vector3.zero,
            normal = i < n.Count ? n[i] : Vector3.up,
            tangent = i < t.Count ? t[i] : new Vector4(1, 0, 0, 1),
            uv = i < uv.Count ? uv[i] : Vector2.zero,
        };
    }

    static Vert LerpVert(Vert a, Vert b, float t)
    {
        return new Vert
        {
            pos = Vector3.Lerp(a.pos, b.pos, t),
            normal = Vector3.Lerp(a.normal, b.normal, t).normalized,
            tangent = Vector4.Lerp(a.tangent, b.tangent, t),
            uv = Vector2.Lerp(a.uv, b.uv, t),
        };
    }

    static float AxisValue(Vector3 v, int axis) => axis == 0 ? v.x : axis == 1 ? v.y : v.z;

    // ===== 辅助 =====

    /// <summary>把 mesh 顶点整体平移，使包围盒中心落在原点。</summary>
    static void CenterMesh(Mesh m)
    {
        Bounds b = m.bounds;
        Vector3 c = b.center;
        Vector3[] vs = m.vertices;
        for (int i = 0; i < vs.Length; i++) vs[i] -= c;
        m.SetVertices(vs);
        m.RecalculateBounds();
    }

    static void SaveMeshAsset(Mesh m, string path)
    {
        Mesh existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        if (existing == null) AssetDatabase.CreateAsset(m, path);
        else { EditorUtility.CopySerialized(m, existing); Object.DestroyImmediate(m); }
    }

    static void CreatePrefab(Mesh m, Material mat, string path)
    {
        if (m == null) { Debug.LogWarning($"【平口切】跳过 {path}：mesh 为空"); return; }
        var go = new GameObject(System.IO.Path.GetFileNameWithoutExtension(path),
            typeof(MeshFilter), typeof(MeshRenderer));
        go.GetComponent<MeshFilter>().sharedMesh = m;
        var mr = go.GetComponent<MeshRenderer>();
        if (mat != null) mr.sharedMaterial = mat;
        PrefabUtility.SaveAsPrefabAsset(go, path);
        Object.DestroyImmediate(go);
    }

    static void EnsureReadable(string assetPath)
    {
        var importer = AssetImporter.GetAtPath(assetPath) as ModelImporter;
        if (importer != null && !importer.isReadable)
        {
            importer.isReadable = true;
            importer.SaveAndReimport();
        }
    }

    static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = System.IO.Path.GetDirectoryName(path).Replace('\\', '/');
        string leaf = System.IO.Path.GetFileName(path);
        if (!string.IsNullOrEmpty(parent) && !AssetDatabase.IsValidFolder(parent)) EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, leaf);
    }
}
