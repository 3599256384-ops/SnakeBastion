using System.Collections.Generic;
using System.Linq;
using Unity.Collections;   // GetBonesPerVertex/GetAllBoneWeights 返回 NativeArray<T>，需要该命名空间
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;

/* =====================================================================
 * 蛇模型切分工具 SnakeMeshSplitter（编辑器专用）
 * ---------------------------------------------------------------------
 * 把一条「骨骼蒙皮的整蛇」切成「头 / 身段 / 尾」三个独立静态网格，
 * 这样就能直接替换 SnakeNode.prefab 里的 Cube，保留现有分节逻辑。
 *
 * 【为什么必须切，而不是用骨骼驱动】
 *   现有玩法 A 是「按空格无限生长」：每长一节就 Instantiate 一个新节点。
 *   但骨骼数量是固定的（这条蛇只有 17 根尾骨 + 1 根头骨），
 *   骨骼驱动做不出「凭空多一节」—— 长到第 18 节就没骨头可用了 ✗
 *   切开之后：身段变成一个可无限复制的静态 mesh，生长 = Instantiate ✓
 *   而且「按格子隐藏/显示某一节」也变回最简单的 SetActive(true/false) ✓
 *
 * 【切分依据：骨骼权重】（核心原理）
 *   这条蛇是 SkinnedMesh：2992 个顶点共享同一个 mesh，
 *   每个顶点都记着 JOINTS_0（我属于哪几根骨骼）+ WEIGHTS_0（各占多少权重）。
 *   于是每个三角形也能按「三个顶点权重最大的骨骼」投票归到某一节。
 *   把同一节的三角形挑出来 → 就是一个独立网格 ✓
 *
 *   为什么不用「按坐标切」：蛇是直的，按 X 坐标切也能分，
 *   但头部的下巴/舌头/眼睛是伸出去的，坐标会交叉，切歪 ✗
 *   按骨骼权重分是模型作者本来就划好的语义边界，最准 ✓
 *
 * 【为什么切完要「归零」】（很容易漏的一步）
 *   bind pose（模型静止姿态）里，每节顶点都在自己的绝对位置，
 *   比如第 8 节在 x≈0.5 处。直接拿去摆格子，所有段都会挤在一起/偏移 ✗
 *   所以每段要把自己的顶点整体减去「本段包围盒中心」，
 *   让每段以自身为原点，摆到格子里才对 ✓
 *
 * 【为什么切完要丢弃蒙皮数据】
 *   切成独立 GameObject 后不再需要骨骼：顶点直接是静态的，
 *   boneWeights / bindposes 不复制，渲染开销反而更低 ✓
 *
 * 【断面说明】
 *   原本是连续曲面，切开后横截面是空的。这条蛇本身就是「一节节金属环」
 *   拼的，断面不突兀；后续若需要，可给每段加封盖面（本脚本暂不生成）。
 * ===================================================================== */
public static class SnakeMeshSplitter
{
    const string MenuRoot = "SnakeBastion/";

    // 源模型（用户下载的 CC-BY 美杜莎蛇，从 Sketchfab 导出的 GLB）
    const string SrcPath = "Assets/_Game/Models/12_Snake/MedusaSnake.glb";

    // 切出来的网格资源存放目录
    const string MeshOutDir = "Assets/_Game/Models/12_Snake/Split";

    // 三个可直接用的 prefab 存放目录（和现有 Prefab 放一起）
    const string PrefabDir = "Assets/_Game/Prefabs";

    // 并排预览时，每段之间隔多远（世界单位）
    const float PreviewSpacing = 1.2f;

    // —— 骨骼名字里的关键词，用来判断「这段属于头还是尾尖」——
    // 头部：头骨、下巴、舌头、牙齿、眼睛、socket（这些都是蛇头的一部分，要合并）
    static readonly string[] HeadKeywords =
        { "head", "jaw", "tongue", "teeth", "eye" };

    // 尾尖：第 17 节尾骨、四根尖刺、尾光特效
    static readonly string[] TailKeywords =
        { "tail_17", "spike", "tailglow" };

    [MenuItem(MenuRoot + "25. 切分美杜莎蛇（头 / 身 / 尾）", false, 25)]
    public static void Split()
    {
        // ---- ① 加载源模型 ----
        // 【关键】GLB 导入的 mesh 默认 isReadable=false，CPU 读不到 vertices/boneWeights，
        //   直接切会得到空数组。所以在实例化之前先把导入器改成可读，再强制重导入。
        EnsureReadable(SrcPath);

        GameObject srcAsset = AssetDatabase.LoadAssetAtPath<GameObject>(SrcPath);
        if (srcAsset == null)
        {
            Debug.LogError($"【切蛇】找不到源模型：{SrcPath}");
            return;
        }

        // 临时实例化一份（不进场景，算完立刻销毁）
        // 【为什么要实例化】SkinnedMeshRenderer.bones[] 是「场景实例」才有的数据，
        //   直接看 Project 里的资源拿不到骨骼 Transform 数组。
        GameObject temp = (GameObject)PrefabUtility.InstantiatePrefab(srcAsset);
        if (temp == null) temp = Object.Instantiate(srcAsset);

        SkinnedMeshRenderer smr = temp.GetComponentInChildren<SkinnedMeshRenderer>();
        if (smr == null)
        {
            Debug.LogError("【切蛇】模型里没有 SkinnedMeshRenderer —— 可能不是蒙皮模型，切分方式要改。");
            Object.DestroyImmediate(temp);
            return;
        }

        Mesh srcMesh = smr.sharedMesh;
        Material[] mats = smr.sharedMaterials;
        Transform[] bones = smr.bones;

        if (srcMesh == null || bones == null || bones.Length == 0)
        {
            Debug.LogError("【切蛇】mesh 或骨骼数组为空。");
            Object.DestroyImmediate(temp);
            return;
        }

        // 复制一份 mesh 再读：避免改动导入器生成的原始资源，也保证顶点数据可读
        Mesh mesh = Object.Instantiate(srcMesh);

        Vector3[] verts = mesh.vertices;
        int[] tris = mesh.triangles;

        if (verts.Length == 0 || tris.Length == 0)
        {
            Debug.LogError("【切蛇】顶点/三角形为空 —— 导入的 mesh 可能不可读（isReadable=false）。\n" +
                           "请在 Project 里选中 MedusaSnake.glb，检查导入设置里是否有 Read/Write 选项并打开。");
            Object.DestroyImmediate(temp);
            return;
        }

        // ---- 读骨骼权重（Unity 2019.3+ 的新版 API）----
        // 【为什么不用旧 mesh.boneWeights】BoneWeight 最多记 4 根骨骼，
        //   且已被标记为 obsolete（编译会有警告）。新版用 NativeArray 存任意数量，
        //   再配合 bonesPerVertex 告诉每个顶点用到了几根 ✓
        //
        // 【注意方法名】Unity 2022.3 是 GetAllBoneWeights()，
        //   不是 GetAllBoneWeightsArray()（后者是更新版本才有的，写错会 CS1061）。
        byte[] bonesPerVertex;
        BoneWeight1[] allWeights;
        try
        {
            // 手动从 NativeArray 复制到托管数组：
            // 不依赖 .ToArray() 扩展方法（不同 Unity 小版本可能没有），兼容性最好 ✓
            var bpv = mesh.GetBonesPerVertex();
            bonesPerVertex = new byte[bpv.Length];
            for (int k = 0; k < bpv.Length; k++) bonesPerVertex[k] = bpv[k];

            var aw = mesh.GetAllBoneWeights();
            allWeights = new BoneWeight1[aw.Length];
            for (int k = 0; k < aw.Length; k++) allWeights[k] = aw[k];
        }
        catch (System.Exception e)
        {
            Debug.LogError($"【切蛇】读骨骼权重失败：{e.Message}");
            Object.DestroyImmediate(temp);
            return;
        }

        if (bonesPerVertex.Length != verts.Length || allWeights.Length == 0)
        {
            Debug.LogError("【切蛇】骨骼权重数据异常（长度不匹配或为空），无法按权重切分。");
            Object.DestroyImmediate(temp);
            return;
        }

        // 每个顶点"权重最大的那根骨骼"索引，后面投票直接用
        // 先算出每个顶点的权重起始偏移（bonesPerVertex 是前缀和式的计数）
        int[] weightStart = new int[verts.Length];
        int cursor = 0;
        for (int v = 0; v < verts.Length; v++)
        {
            weightStart[v] = cursor;
            cursor += bonesPerVertex[v];
        }

        int[] mainBoneOfVertex = new int[verts.Length];
        for (int v = 0; v < verts.Length; v++)
        {
            int start = weightStart[v];
            int cnt = bonesPerVertex[v];
            int bestBone = 0;
            float bestW = -1f;
            for (int k = 0; k < cnt; k++)
            {
                BoneWeight1 bw = allWeights[start + k];
                if (bw.weight > bestW)
                {
                    bestW = bw.weight;
                    bestBone = bw.boneIndex;
                }
            }
            mainBoneOfVertex[v] = (bestW > 0f && bestBone >= 0 && bestBone < bones.Length)
                ? bestBone
                : 0;
        }

        Debug.Log($"【切蛇】源数据：{verts.Length} 顶点 / {tris.Length / 3} 三角形 / {bones.Length} 骨骼 / {mats.Length} 材质 / {allWeights.Length} 条权重");

        // ---- ② 按骨骼权重给三角形分组 ----
        // key = 骨骼索引（bones 数组下标），value = 属于这根骨骼的三角形顶点索引
        var groups = new Dictionary<int, List<int>>();

        for (int t = 0; t < tris.Length; t += 3)
        {
            // 三个顶点投票：谁的主骨骼出现最多，这个三角形就归谁
            int bone = VoteBone(tris[t], tris[t + 1], tris[t + 2], mainBoneOfVertex);

            if (!groups.ContainsKey(bone)) groups[bone] = new List<int>();
            groups[bone].Add(tris[t]);
            groups[bone].Add(tris[t + 1]);
            groups[bone].Add(tris[t + 2]);
        }

        // ---- ③ 分类：头 / 尾尖 / 身段 ----
        var headTris = new List<int>();      // 头部所有三角形合并
        var tailTris = new List<int>();      // 尾尖所有三角形合并
        var bodySegments = new List<Segment>();  // 每根身骨单独一段，方便用户挑「标准身段」

        foreach (var kv in groups.OrderBy(k => k.Key))
        {
            int boneIndex = kv.Key;
            string boneName = boneIndex < bones.Length && bones[boneIndex] != null
                ? bones[boneIndex].name
                : $"Bone_{boneIndex}";

            string lower = boneName.ToLowerInvariant();

            if (HeadKeywords.Any(k => lower.Contains(k)))
            {
                headTris.AddRange(kv.Value);
            }
            else if (TailKeywords.Any(k => lower.Contains(k)))
            {
                tailTris.AddRange(kv.Value);
            }
            else
            {
                // 身段：按骨骼索引顺序排好，越靠前的越接近蛇头
                bodySegments.Add(new Segment
                {
                    boneIndex = boneIndex,
                    name = Sanitize(boneName),
                    tris = kv.Value,
                });
            }
        }

        bodySegments.Sort((a, b) => a.boneIndex.CompareTo(b.boneIndex));

        // ---- ④ 建目录 ----
        EnsureFolder(MeshOutDir);

        // ---- ⑤ 生成网格资源 ----
        // 头：合并成一个 mesh
        Mesh headMesh = BuildStaticMesh(mesh, headTris, "Snake_Head_Mesh");
        // 尾：合并成一个 mesh
        Mesh tailMesh = BuildStaticMesh(mesh, tailTris, "Snake_Tail_Mesh");

        // 身：每一节都单独存一个（用户可以在 Project 里逐节点开预览，挑最顺眼的一节）
        var bodyMeshes = new List<Mesh>();
        for (int i = 0; i < bodySegments.Count; i++)
        {
            Segment seg = bodySegments[i];
            Mesh m = BuildStaticMesh(mesh, seg.tris, $"Seg_{i:00}_{seg.name}");
            if (m == null) continue;

            string path = $"{MeshOutDir}/Seg_{i:00}_{seg.name}.asset";
            SaveMeshAsset(m, path);
            bodyMeshes.Add(m);

            Debug.Log($"  · 身段 {i:00}（{seg.name}）：{seg.tris.Count / 3} 三角形");
        }

        SaveMeshAsset(headMesh, $"{MeshOutDir}/Snake_Head_Mesh.asset");
        SaveMeshAsset(tailMesh, $"{MeshOutDir}/Snake_Tail_Mesh.asset");

        // ---- ⑥ 挑「标准身段」并生成 3 个可直接用的 prefab ----
        // 取正中间那节：通常最规整、不带尖刺/发光特效，最适合无限重复
        Mesh standardBody = bodyMeshes.Count > 0
            ? bodyMeshes[bodyMeshes.Count / 2]
            : null;

        Material sharedMat = mats != null && mats.Length > 0 ? mats[0] : null;

        CreatePrefab(headMesh, sharedMat, $"{PrefabDir}/Snake_Head.prefab");
        CreatePrefab(tailMesh, sharedMat, $"{PrefabDir}/Snake_Tail.prefab");
        CreatePrefab(standardBody, sharedMat, $"{PrefabDir}/Snake_Body.prefab");

        // ---- ⑦ 清理 ----
        Object.DestroyImmediate(mesh);
        Object.DestroyImmediate(temp);

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        Debug.Log($"【切蛇】完成 ✓\n" +
                  $"  · 头：{headTris.Count / 3} 三角形\n" +
                  $"  · 尾：{tailTris.Count / 3} 三角形\n" +
                  $"  · 身段：{bodySegments.Count} 节（标准身段取第 {bodyMeshes.Count / 2} 节）\n" +
                  $"  · 输出：{MeshOutDir}/ 下的 .asset + {PrefabDir}/Snake_Head|Body|Tail.prefab\n" +
                  "点菜单 26 可以在场景里并排预览所有分段。");
    }

    [MenuItem(MenuRoot + "26. 并排预览切分后的蛇段", false, 26)]
    public static void PreviewSegments()
    {
        // 幂等：先删旧预览
        GameObject old = GameObject.Find("SnakeSplitPreview");
        if (old != null) Undo.DestroyObjectImmediate(old);

        string[] guids = AssetDatabase.FindAssets("t:Mesh", new[] { MeshOutDir });
        if (guids.Length == 0)
        {
            Debug.LogWarning("【预览】还没有切好的分段，请先执行菜单 25。");
            return;
        }

        // 找源材质（用已生成的 prefab 上的材质，保证和切出来的段一致）
        Material mat = null;
        GameObject headPrefab = AssetDatabase.LoadAssetAtPath<GameObject>($"{PrefabDir}/Snake_Head.prefab");
        if (headPrefab != null)
        {
            var r = headPrefab.GetComponent<Renderer>();
            if (r != null) mat = r.sharedMaterial;
        }

        var root = new GameObject("SnakeSplitPreview");
        Undo.RegisterCreatedObjectUndo(root, "Create Snake Split Preview");

        // 按名字排序，头在最前、身段按编号、尾在最后
        var items = guids
            .Select(g => AssetDatabase.GUIDToAssetPath(g))
            .OrderBy(p => p, System.StringComparer.Ordinal)
            .ToArray();

        for (int i = 0; i < items.Length; i++)
        {
            Mesh m = AssetDatabase.LoadAssetAtPath<Mesh>(items[i]);
            if (m == null) continue;

            var go = new GameObject(System.IO.Path.GetFileNameWithoutExtension(items[i]),
                typeof(MeshFilter), typeof(MeshRenderer));
            go.transform.SetParent(root.transform, false);
            go.transform.position = new Vector3(i * PreviewSpacing, 0f, 0f);

            go.GetComponent<MeshFilter>().sharedMesh = m;
            var mr = go.GetComponent<MeshRenderer>();
            if (mat != null) mr.sharedMaterial = mat;
        }

        EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());

        Debug.Log($"【预览】已把 {items.Length} 个分段沿 X 轴并排摆开（间隔 {PreviewSpacing} 单位）。" +
                  "选中 SnakeSplitPreview 看整体，逐段点开看细节。" +
                  "看完记得删掉这个预览物体。");
    }

    // ===== 辅助 =====

    struct Segment
    {
        public int boneIndex;
        public string name;
        public List<int> tris;
    }

    /// <summary>
    /// 三个顶点投票，决定这个三角形归哪根骨骼。
    /// 【为什么投票而不是只看第一个顶点】关节处的三角形横跨两节，
    /// 只看一个顶点会随机归到左边或右边，导致段边缘参差。投票更稳 ✓
    /// </summary>
    static int VoteBone(int a, int b, int c, int[] mainBoneOfVertex)
    {
        int len = mainBoneOfVertex.Length;
        int[] votes =
        {
            (a >= 0 && a < len) ? mainBoneOfVertex[a] : 0,
            (b >= 0 && b < len) ? mainBoneOfVertex[b] : 0,
            (c >= 0 && c < len) ? mainBoneOfVertex[c] : 0,
        };

        // 出现次数最多的胜出；平局时取第一个顶点的（确定性，避免每次结果不同）
        int best = votes[0];
        int bestCount = 0;
        for (int i = 0; i < 3; i++)
        {
            int cnt = votes.Count(v => v == votes[i]);
            if (cnt > bestCount)
            {
                bestCount = cnt;
                best = votes[i];
            }
        }
        return best;
    }

    /// <summary>
    /// 用原 mesh 的顶点属性 + 一组三角形索引，生成一个「压缩 + 归零」的静态 mesh。
    ///
    /// 【压缩】只保留被这组三角形引用到的顶点（remap 索引），
    ///   不然每个段都带全部 2992 个顶点，20 段就 6 万个顶点，白白占资源 ✗
    /// 【归零】把本段所有顶点减去包围盒中心，让段以自身为原点 ✓
    /// 【全属性复制】position / normal / tangent / 8 组 UV 全都带上，
    ///   否则法线错乱、贴图花色对不上（这条蛇有 TEXCOORD_0~6，共 7 组 UV）✗
    /// </summary>
    static Mesh BuildStaticMesh(Mesh src, List<int> triIndices, string meshName)
    {
        if (triIndices == null || triIndices.Count == 0) return null;

        // 原属性（用 List 版 API，兼容通道数不固定的情况）
        var srcVerts = new List<Vector3>(); src.GetVertices(srcVerts);
        var srcNormals = new List<Vector3>(); src.GetNormals(srcNormals);
        var srcTangents = new List<Vector4>(); src.GetTangents(srcTangents);

        var srcUVs = new List<Vector2>[8];
        for (int ch = 0; ch < 8; ch++)
        {
            var l = new List<Vector2>();
            src.GetUVs(ch, l);
            srcUVs[ch] = l;
        }

        // remap：旧顶点索引 → 新顶点索引
        var remap = new Dictionary<int, int>();
        var newVerts = new List<Vector3>();
        var newNormals = new List<Vector3>();
        var newTangents = new List<Vector4>();
        var newUVs = new List<Vector2>[8];
        for (int ch = 0; ch < 8; ch++) newUVs[ch] = new List<Vector2>();

        var newTris = new List<int>(triIndices.Count);

        foreach (int oldIdx in triIndices)
        {
            int newIdx;
            if (!remap.TryGetValue(oldIdx, out newIdx))
            {
                newIdx = newVerts.Count;
                remap[oldIdx] = newIdx;

                newVerts.Add(oldIdx < srcVerts.Count ? srcVerts[oldIdx] : Vector3.zero);
                newNormals.Add(oldIdx < srcNormals.Count ? srcNormals[oldIdx] : Vector3.up);
                newTangents.Add(oldIdx < srcTangents.Count ? srcTangents[oldIdx] : new Vector4(1, 0, 0, 1));

                for (int ch = 0; ch < 8; ch++)
                {
                    var l = srcUVs[ch];
                    newUVs[ch].Add(oldIdx < l.Count ? l[oldIdx] : Vector2.zero);
                }
            }
            newTris.Add(newIdx);
        }

        // 归零：算包围盒中心，所有顶点减掉它
        Vector3 min = newVerts[0], max = newVerts[0];
        foreach (Vector3 v in newVerts)
        {
            min = Vector3.Min(min, v);
            max = Vector3.Max(max, v);
        }
        Vector3 center = (min + max) * 0.5f;
        for (int i = 0; i < newVerts.Count; i++) newVerts[i] -= center;

        var result = new Mesh { name = meshName };
        result.SetVertices(newVerts);
        if (newNormals.Count == newVerts.Count) result.SetNormals(newNormals);
        if (newTangents.Count == newVerts.Count) result.SetTangents(newTangents);
        for (int ch = 0; ch < 8; ch++)
        {
            if (newUVs[ch].Count == newVerts.Count) result.SetUVs(ch, newUVs[ch]);
        }
        result.SetTriangles(newTris, 0);
        result.RecalculateBounds();
        // 法线已复制，不再 RecalculateNormals（会抹掉模型原有的硬边/平滑组）

        return result;
    }

    /// <summary>把 mesh 存成 .asset（重复执行时覆盖，保持幂等）。</summary>
    static void SaveMeshAsset(Mesh m, string path)
    {
        if (m == null) return;
        Mesh existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        if (existing == null)
        {
            AssetDatabase.CreateAsset(m, path);
        }
        else
        {
            // 用 EditorUtility.CopySerialized 覆盖内容，保留 guid（场景引用不会断）
            EditorUtility.CopySerialized(m, existing);
            Object.DestroyImmediate(m);
        }
    }

    /// <summary>生成一个最简单的静态 prefab：MeshFilter + MeshRenderer。</summary>
    static void CreatePrefab(Mesh m, Material mat, string path)
    {
        if (m == null)
        {
            Debug.LogWarning($"【切蛇】跳过 prefab {path}：mesh 为空。");
            return;
        }

        EnsureFolder(System.IO.Path.GetDirectoryName(path).Replace('\\', '/'));

        var go = new GameObject(System.IO.Path.GetFileNameWithoutExtension(path),
            typeof(MeshFilter), typeof(MeshRenderer));
        go.GetComponent<MeshFilter>().sharedMesh = m;
        var mr = go.GetComponent<MeshRenderer>();
        if (mat != null) mr.sharedMaterial = mat;

        PrefabUtility.SaveAsPrefabAsset(go, path);
        Object.DestroyImmediate(go);
    }

    /// <summary>
    /// 确保导入的 mesh 是 CPU 可读的（isReadable = true）。
    ///
    /// 【为什么必须做】Unity 为了省内存，模型资源导入后默认把顶点数据只留在显存，
    ///   C# 里读 mesh.vertices 会得到空数组。切分脚本必须在 CPU 端遍历顶点/骨骼权重，
    ///   所以要先改导入设置。这也是很多"模型切分/导出工具"第一次跑就失败的原因 ✗
    ///
    /// 【代价】运行时内存里会多一份顶点副本。等切分完成、确认 prefab 没问题后，
    ///   可以手动把 isReadable 改回 false（切出来的 .asset 是独立的，不受影响）。
    /// </summary>
    static void EnsureReadable(string assetPath)
    {
        var importer = AssetImporter.GetAtPath(assetPath) as ModelImporter;
        if (importer != null && !importer.isReadable)
        {
            importer.isReadable = true;
            importer.SaveAndReimport();
            Debug.Log("【切蛇】已把源模型的 Mesh 设为 Readable（切分需要 CPU 读顶点）。");
        }
        // glTFast 导入的 glb 可能不走 ModelImporter。若后面读顶点仍为空，
        // 说明是这种情况 —— 脚本会给出明确报错，届时改用「从 glb 二进制直接解析」的方案。
    }

    /// <summary>确保目录存在（AssetDatabase 的目录也有 guid，不能直接 new Directory）。</summary>
    static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;

        string parent = System.IO.Path.GetDirectoryName(path).Replace('\\', '/');
        string leaf = System.IO.Path.GetFileName(path);
        if (!string.IsNullOrEmpty(parent) && !AssetDatabase.IsValidFolder(parent)) EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, leaf);
    }

    /// <summary>去掉文件名里不合法的字符。</summary>
    static string Sanitize(string s)
    {
        foreach (char c in System.IO.Path.GetInvalidFileNameChars())
            s = s.Replace(c, '_');
        return s.Replace(' ', '_');
    }
}
