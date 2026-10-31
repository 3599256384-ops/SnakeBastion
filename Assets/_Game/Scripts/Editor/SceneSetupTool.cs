using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;   // CanvasScaler / GraphicRaycaster（创建 UI Canvas 时要用）

/* =====================================================================
 * 开发辅助工具 SceneSetupTool（编辑器专用，不进入游戏包体）
 * ---------------------------------------------------------------------
 * 用途：把 DEV-004 / BUG-001 要求的场景数值，以及 DEV-003/005/006/007 新增组件的接线，
 *       通过 Unity 自己的 API 一次性写进当前打开的场景。
 *
 * 【为什么必须做成编辑器工具，而不是直接改 Assets/Scenes/Main.unity】
 *   场景 YAML 里已经存下的序列化值会覆盖脚本里的默认值——这正是 BUG-001 的成因：
 *   EnergyManager.cs 里把 orbCount 默认值改成 4 也无效，因为场景存的是 2。
 *   由 Unity 自己改就不会有“编辑器内存版本 vs 磁盘文件”谁赢的问题，
 *   而且全程带 Undo：不满意可以 Ctrl+Z 全部撤销。
 *
 * 【用法】Unity 菜单栏 → SnakeBastion
 *   0. 一键完成场景配置（推荐）—— 等价于依次执行第 1、2 项
 *   1. 应用地图与能量参数（DEV-004 + BUG-001）
 *   2. 补齐运行组件与接线（DEV-003/005/006/007）
 *   3. 修复 Pathfinding.cs 中文注释编码（BUG-002）—— 字节级 GBK→UTF-8 转换，
 *      代码一个字符都不改，转换前自动备份到工程根目录
 *   4. 校验场景配置（只读，不改任何东西）—— 逐项报告 ✓/✗；第 0 项执行完会自动跑一遍
 *   5. 应用备战期与波次间隔（节奏平衡）—— 把“开局备战 20 秒 + 波间建设期”写进场景
 *   执行完第 1、2、5 项请按 Ctrl+S 保存场景（本工具只标记场景为已修改，不替你自动保存）。
 *
 * 【放在 Editor 文件夹里意味着什么】
 *   名为 Editor 的文件夹会被 Unity 编进编辑器程序集（Assembly-CSharp-Editor），
 *   只在编辑器里生效，打包发布时完全不会包含，也不影响任何运行时脚本。
 * ===================================================================== */
public static class SceneSetupTool
{
    // —— 这些常量就是 DEV-004 / BUG-001 要写进场景的目标值 ——
    const int MapSize = 29;         // DEV-004：地图 29×29（核心自动落在 (14,14)）
    const int OrbCount = 4;         // BUG-001 / DEV-004：场上同时存在 4 个能量球
    const float GroundScale = 3f;   // Plane 网格是 10×10 世界单位，缩放 3 → 30×30，
                                    // 29×29 的格子中心范围是 ±14、含格边是 ±14.5，30 足够覆盖
    const string EnemyPrefabPath = "Assets/_Game/Prefabs/Enemy.prefab";

    // —— 节奏平衡（“开局敌人来得太快，玩家还没吃到能量”那次调整）要写进场景的目标值 ——
    const float PrepTime = 20f;     // 开局备战期（秒）：第一波之前场上没有任何敌人，专心吃能量、造炮塔
    // 每波清空后到下一波开始的建设期（秒），按波次顺序一一对应；
    // 场景里波数多于本表时，多出来的波沿用最后一个值（不会退化成 0 秒无缝衔接）
    static readonly float[] WaveDelayAfter = { 10f, 12f, 10f };

    // ===== 大地图配置（V3：解决"相机被地图边界限制得太死"）=====
    // 【为什么不直接改上面的 MapSize】
    //   菜单 0/1/4 用的是 29×29 那一套；保留原值，随时可以切回去对比，
    //   也不会让"校验场景配置"菜单误报。两套配置互不影响。
    //
    // 【为什么是 59 而不是 58】
    //   29 → 59 是"以中心格对称扩展"（每边各加 15 格），好处是：
    //     · 仍然是奇数 → 有唯一的正中心格，核心落位规则和原来完全一致；
    //     · 仍然是奇数 → 格子中心落在整数坐标、格线在半整数，
    //       地面网格材质的 _GridOffset 保持 0.5 不变，**不用改材质**。
    //   若改成 58（偶数），格线会从半整数变整数，_GridOffset 必须同步改成 0，
    //   否则整张网格会相对格子错开半格 —— 多一处容易漏改的地方。
    const int BigMapSize = 59;              // 边长 29 → 59（格子数 841 → 3481，约 4.1 倍）
    const float BigGroundScale = 6.5f;      // 内置 Plane 是 10×10 单位 × 6.5 = 65×65，
                                            // 覆盖 59×59（含格边 ±29.5）还能留出余量
    const int BigOrbCount = 40;             // 面积 ×4、球数 ×2：补给密度减半，但绝对数量足够跑图
    // 拉远上限。取值要和地图宽度对得上，否则拉到底时画面横向会超出地图、边缘露白。
    //   画面横向覆盖 ≈ 2 × 距离 × tan(fov/2) × 宽高比 = 2.05 × 距离（fov 60°、16:9 时）
    //   地图宽 59 → 完全不露白要求 距离 ≤ 28.7；这里给 36 是"能看很大一片"和"边缘露一点"的折中。
    //   想要严格不露白就改成 28；想看得更全就加大（后期加了边界模型后可以放心加到 45+）。
    const float BigCameraMaxDistance = 36f;

    const string MenuRoot = "SnakeBastion/";

    [MenuItem(MenuRoot + "0. 一键完成场景配置（推荐）", false, 0)]
    public static void ApplyAll()
    {
        if (!CheckEditable()) return;

        ApplyMapAndEnergyValues();
        EnsureGameplayComponents();

        Debug.Log("【蛇阵围城】一键配置完成：地图 29×29、能量球 4 个、地面已放大、运行组件已就位。" +
                  "请按 Ctrl+S 保存场景（不满意可以 Ctrl+Z 撤销）。");

        // 改完立刻自校验一遍：这样“点了菜单但没生效”能被当场发现，而不是等到运行时才察觉
        VerifyScene();
    }

    [MenuItem(MenuRoot + "4. 校验场景配置（只读，不改动任何东西）", false, 4)]
    public static void VerifyScene()
    {
        int passed = 0;
        int failed = 0;

        // —— 地图尺寸
        GridManager grid = Object.FindObjectOfType<GridManager>();
        if (grid == null)
        {
            Check("GridManager 存在", false, "场景里没找到 GridManager", ref passed, ref failed);
        }
        else
        {
            int w = GetInt(grid, "width");
            int h = GetInt(grid, "height");
            Check("GridManager 地图尺寸", w == MapSize && h == MapSize,
                  $"当前 {w}×{h}，期望 {MapSize}×{MapSize}", ref passed, ref failed);
        }

        // —— 能量球数量（BUG-001 的核心）
        EnergyManager energy = Object.FindObjectOfType<EnergyManager>();
        if (energy == null)
        {
            Check("EnergyManager 存在", false, "场景里没找到 EnergyManager", ref passed, ref failed);
        }
        else
        {
            int orbs = GetInt(energy, "orbCount");
            Check("EnergyManager.orbCount", orbs == OrbCount,
                  $"当前 {orbs}，期望 {OrbCount}（脚本默认值改不动它，必须改场景）", ref passed, ref failed);
        }

        // —— 地面尺寸
        GameObject plane = GameObject.Find("Plane");
        if (plane == null)
        {
            Check("地面 Plane 存在", false, "场景里没找到名为 Plane 的物体", ref passed, ref failed);
        }
        else
        {
            Vector3 s = plane.transform.localScale;
            bool ok = Mathf.Abs(s.x - GroundScale) < 0.001f && Mathf.Abs(s.z - GroundScale) < 0.001f;
            Check("地面 Plane 缩放", ok, $"当前 ({s.x}, {s.y}, {s.z})，期望 X/Z 都是 {GroundScale}", ref passed, ref failed);
        }

        // —— 新增组件与关键接线
        Camera cam = Object.FindObjectOfType<Camera>();
        FollowCamera follow = cam != null ? cam.GetComponent<FollowCamera>() : null;
        Check("FollowCamera 已挂到摄像机", follow != null,
              follow != null ? "已挂载" : "摄像机上没有 FollowCamera 组件", ref passed, ref failed);
        if (follow != null)
        {
            Check("FollowCamera.target 已接线", GetRef(follow, "target") != null,
                  "若为空可在 Inspector 手动拖 SnakeController（运行时也会自动查找）", ref passed, ref failed);
        }

        TurretSystem turret = Object.FindObjectOfType<TurretSystem>();
        Check("TurretSystem 已就位", turret != null,
              turret != null ? "已挂载（DEV-003 炮塔开火）" : "场景里没有 TurretSystem 组件", ref passed, ref failed);

        WaveManager wave = Object.FindObjectOfType<WaveManager>();
        Check("WaveManager 已就位", wave != null,
              wave != null ? "已挂载（DEV-006 波次）" : "场景里没有 WaveManager 组件", ref passed, ref failed);
        if (wave != null)
        {
            Check("WaveManager.enemyPrefab 已接线", GetRef(wave, "enemyPrefab") != null,
                  "为空则不会生成任何敌人（需要拖入 Assets/_Game/Prefabs/Enemy.prefab）", ref passed, ref failed);

            // 开局备战期：太短就是“敌人已到核心、玩家还没吃到能量”的那个问题（菜单 5 可以一键写入）
            float prep = GetFloat(wave, "prepTime");
            Check("WaveManager.prepTime（开局备战期）", Mathf.Abs(prep - PrepTime) < 0.001f,
                  $"当前 {prep:0.#} 秒，期望 {PrepTime:0.#} 秒", ref passed, ref failed);
        }

        HUDManager hud = Object.FindObjectOfType<HUDManager>();
        Check("HUDManager 已就位", hud != null,
              hud != null ? "已挂载（DEV-007 数值显示）" : "场景里没有 HUDManager 组件", ref passed, ref failed);

        Debug.Log($"【蛇阵围城】场景校验结束：通过 {passed} 项，未通过 {failed} 项。" +
                  (failed == 0 ? "一切就绪，可以进 Play 测试。" : "请按上面 ✗ 的提示处理（菜单 0 可以自动补齐大部分）。"));
    }

    [MenuItem(MenuRoot + "1. 应用地图与能量参数（DEV-004 + BUG-001）", false, 1)]
    public static void ApplyMapAndEnergyValues()
    {
        if (!CheckEditable()) return;

        // —— 地图尺寸：GridManager 的 width / height 是私有序列化字段，只能走 SerializedObject 改写
        GridManager grid = Object.FindObjectOfType<GridManager>();
        if (grid != null)
        {
            SetInt(grid, "width", MapSize);
            SetInt(grid, "height", MapSize);
            MarkDirty(grid);
            Debug.Log($"【蛇阵围城】GridManager 已设为 {MapSize}×{MapSize}；核心格保持 (-1,-1) 自动取中心，即 (14,14)。");
        }
        else
        {
            Debug.LogWarning("【蛇阵围城】场景里没找到 GridManager，地图尺寸未修改。");
        }

        // —— 能量球数量：BUG-001 的根因就是这里——场景存的是 2，脚本默认值覆盖不了它
        EnergyManager energy = Object.FindObjectOfType<EnergyManager>();
        if (energy != null)
        {
            SetInt(energy, "orbCount", OrbCount);
            MarkDirty(energy);
            Debug.Log($"【蛇阵围城】EnergyManager.orbCount 已设为 {OrbCount}（BUG-001 已修）。");
        }
        else
        {
            Debug.LogWarning("【蛇阵围城】场景里没找到 EnergyManager，能量球数量未修改。");
        }

        // —— 地面：放大到能覆盖 29×29；保持它原来的 Y 轴缩放不动
        GameObject plane = GameObject.Find("Plane");
        if (plane != null)
        {
            Undo.RecordObject(plane.transform, "Resize Grid Ground");
            plane.transform.localScale = new Vector3(GroundScale, plane.transform.localScale.y, GroundScale);
            EditorUtility.SetDirty(plane);
            MarkDirty(plane);
            Debug.Log($"【蛇阵围城】地面 Plane 的 Scale 已设为 ({GroundScale}, 原Y, {GroundScale})，覆盖 30×30 世界单位。");
        }
        else
        {
            Debug.LogWarning("【蛇阵围城】场景里没找到名为 Plane 的地面物体，请手动把它的 Scale X/Z 设为 3。");
        }
    }

    [MenuItem(MenuRoot + "2. 补齐运行组件与接线（DEV-003/005/006/007）", false, 2)]
    public static void EnsureGameplayComponents()
    {
        if (!CheckEditable()) return;

        SnakeController snake = Object.FindObjectOfType<SnakeController>();
        if (snake == null) Debug.LogWarning("【蛇阵围城】场景里没找到 SnakeController，部分接线会留空（运行时脚本会自动查找）。");

        // SnakeController 的能量账本引用：运行时虽然有自动查找兜底，但显式接线在 Inspector 里看得见，
        // 交接时一眼就知道谁依赖谁；也避免以后有人删掉兜底代码后突然空引用
        if (snake != null) SetRef(snake, "energy", Object.FindObjectOfType<EnergyManager>());

        // —— DEV-005：跟随相机挂在主摄像机上
        Camera cam = Object.FindObjectOfType<Camera>();
        if (cam != null)
        {
            FollowCamera follow = cam.GetComponent<FollowCamera>();
            if (follow == null) follow = Undo.AddComponent<FollowCamera>(cam.gameObject);
            SetRef(follow, "target", snake);
            MarkDirty(follow);
            Debug.Log("【蛇阵围城】摄像机已挂上 FollowCamera，并指向 SnakeController。");
        }
        else
        {
            Debug.LogWarning("【蛇阵围城】场景里没找到摄像机，FollowCamera 未添加。");
        }

        // —— DEV-003：炮塔系统（新建空物体承载）
        TurretSystem turret = EnsureComponent<TurretSystem>("TurretSystem");
        SetRef(turret, "snake", snake);
        MarkDirty(turret);

        // —— DEV-006：波次系统。必须先于 HUDManager 建好，HUD 才能引用到它
        WaveManager wave = EnsureComponent<WaveManager>("WaveManager");        SetRef(wave, "grid", Object.FindObjectOfType<GridManager>());
        SetRef(wave, "snake", snake);

        GameObject enemyPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(EnemyPrefabPath);
        if (enemyPrefab != null)
        {
            SetRef(wave, "enemyPrefab", enemyPrefab);
        }
        else
        {
            Debug.LogWarning($"【蛇阵围城】没在 {EnemyPrefabPath} 找到 Enemy 预制体，请手动拖给 WaveManager 的 Enemy Prefab 字段。");
        }
        MarkDirty(wave);

        // —— DEV-007：HUD
        HUDManager hud = EnsureComponent<HUDManager>("HUDManager");
        SetRef(hud, "energy", Object.FindObjectOfType<EnergyManager>());
        SetRef(hud, "core", Object.FindObjectOfType<CoreManager>());
        SetRef(hud, "snake", snake);
        SetRef(hud, "waveManager", wave);
        MarkDirty(hud);

        Debug.Log("【蛇阵围城】运行组件已就位：TurretSystem / WaveManager / HUDManager 各一个空物体，摄像机上是 FollowCamera。");
    }

    /// <summary>
    /// 把“开局备战期 + 波与波之间的建设期”这组节奏参数写进场景。
    /// 【为什么单独一项，而不是塞进第 0 项】第 0 项是“补齐接线”，它不该顺手把玩家自己在 Inspector
    /// 里调好的节奏数值覆盖掉；节奏是会被反复微调的平衡参数，所以给它一个显式的、可撤销的入口。
    /// </summary>
    [MenuItem(MenuRoot + "5. 应用备战期与波次间隔（节奏平衡）", false, 5)]
    public static void ApplyWavePacing()
    {
        if (!CheckEditable()) return;

        WaveManager wave = Object.FindObjectOfType<WaveManager>();
        if (wave == null)
        {
            Debug.LogWarning("【蛇阵围城】场景里没找到 WaveManager，备战期与波次间隔未修改。");
            return;
        }

        SetFloat(wave, "prepTime", PrepTime);

        // waves 是 List<WaveConfig>：只能按数组元素逐个改 delayAfter，
        // 场景里原有的 count / spawnInterval 保持不动（它们不属于本次调整）
        var so = new SerializedObject(wave);
        SerializedProperty wavesProp = so.FindProperty("waves");
        if (wavesProp == null || !wavesProp.isArray)
        {
            Debug.LogWarning("【蛇阵围城】WaveManager 上找不到 waves 序列化字段，波次间隔未修改。");
            return;
        }

        Undo.RecordObject(wave, "Set wave delayAfter"); // 先记撤销点，用户可 Ctrl+Z
        var summary = new StringBuilder();
        for (int i = 0; i < wavesProp.arraySize; i++)
        {
            SerializedProperty delay = wavesProp.GetArrayElementAtIndex(i).FindPropertyRelative("delayAfter");
            if (delay == null) continue;

            delay.floatValue = i < WaveDelayAfter.Length
                ? WaveDelayAfter[i]
                : WaveDelayAfter[WaveDelayAfter.Length - 1]; // 波数超预设：沿用最后一个值
            if (i > 0) summary.Append(" / ");
            summary.Append(delay.floatValue);
        }
        so.ApplyModifiedProperties();

        MarkDirty(wave);

        Debug.Log($"【蛇阵围城】节奏已更新：开局备战期 {PrepTime:0.#} 秒，共 {wavesProp.arraySize} 波、" +
                  $"波间建设期 {summary} 秒（第一波出场前玩家有一段没有敌人的时间吃能量、造炮塔）。" +
                  "请按 Ctrl+S 保存场景（不满意可以 Ctrl+Z 撤销）。");
    }

    [MenuItem(MenuRoot + "6. 应用大地图配置（58×58，解决相机边界限制）", false, 6)]
    public static void ApplyBigMap()
    {
        if (!CheckEditable()) return;

        // ① 地图尺寸：GridManager 是唯一的尺寸来源。
        //    核心位置、蛇的出生点、敌人出生点都是从它推算的，所以只改这里就够了。
        GridManager grid = Object.FindObjectOfType<GridManager>();
        if (grid == null)
        {
            Debug.LogError("【大地图】场景里没找到 GridManager，已中止（什么都没改）。");
            return;
        }
        SetInt(grid, "width", BigMapSize);
        SetInt(grid, "height", BigMapSize);
        MarkDirty(grid);

        // ② 地面：地图变大后必须同步放大，否则边缘会露出没有地面的空白
        GameObject plane = GameObject.Find("Plane");
        if (plane != null)
        {
            Undo.RecordObject(plane.transform, "Big Map Ground Scale");
            plane.transform.localScale = new Vector3(BigGroundScale, 1f, BigGroundScale);
            MarkDirty(plane);
        }
        else
        {
            Debug.LogWarning("【大地图】没找到名为 Plane 的地面物体，地面尺寸未修改（地图边缘可能会露空白）。");
        }

        // ③ 地面网格相位：**不需要改**。
        //    29 → 59 两侧都是奇数，格子中心依然落在整数坐标、格线在半整数，
        //    M_GridGround 的 _GridOffset = 0.5 继续适用。
        //    （这正是选 59 而不是 58 的好处：少一处容易漏改的地方。）

        // ④ 能量球：地图面积变成 4 倍，补给点也要增加，否则跑图太累
        EnergyManager energy = Object.FindObjectOfType<EnergyManager>();
        if (energy != null) SetInt(energy, "orbCount", BigOrbCount);

        // ⑤ 相机拉远上限：保证拉到最远时画面横向也不超出地图宽度
        FollowCamera cam = Object.FindObjectOfType<FollowCamera>();
        if (cam != null) SetFloat(cam, "maxDistance", BigCameraMaxDistance);

        Debug.Log($"【大地图】已应用：地图 {BigMapSize}×{BigMapSize}（格子数 ×4.1）、地面缩放到 " +
                  $"{BigGroundScale}（{BigGroundScale * 10f:0.#}×{BigGroundScale * 10f:0.#}）、" +
                  $"能量球 {BigOrbCount} 个、相机最远 {BigCameraMaxDistance}。" +
                  "网格相位无需修改（59 与 29 同为奇数）。请按 Ctrl+S 保存场景（不满意可 Ctrl+Z 撤销）。");
    }

    [MenuItem(MenuRoot + "7. 创建炮塔卡片 UI（Canvas + 底部卡片栏）", false, 7)]
    public static void CreateTurretCardUI()
    {
        if (!CheckEditable()) return;

        // ① 先检查是否已经存在，避免重复创建（幂等）
        //    注意要连**旧的 Canvas 和 EventSystem 一起清理**：
        //    只删 TurretCardBar 的话，Canvas 会越点越多（踩过的坑：场景里出现两个 UI_Canvas）。
        TurretCardBar existing = Object.FindObjectOfType<TurretCardBar>();
        if (existing != null)
        {
            if (!EditorUtility.DisplayDialog("蛇阵围城",
                "场景里已经有一个炮塔卡片栏了。\n要重新创建吗？（旧的 Canvas 和卡片会被清理）", "重建", "取消"))
            {
                return;
            }

            // 从卡片栏往上找它所属的 Canvas，整个删掉（连底下的旧卡片一起清）
            Canvas oldCanvas = existing.GetComponentInParent<Canvas>();
            if (oldCanvas != null)
            {
                Undo.DestroyObjectImmediate(oldCanvas.gameObject);
            }
            else
            {
                // 万一它没挂在 Canvas 下（手改过）：至少删掉自己
                Undo.DestroyObjectImmediate(existing.gameObject);
            }
        }

        // ①.5 再扫一遍场景，把**其它**残留的空 Canvas 也清掉
        //      （处理"之前点过多次菜单、留下多个 UI_Canvas"这种历史情况）
        Canvas[] allCanvases = Object.FindObjectsOfType<Canvas>();
        for (int i = 0; i < allCanvases.Length; i++)
        {
            Canvas c = allCanvases[i];
            if (c == null) continue;

            // 只清理我们自己创建的那种（名字是 UI_Canvas 且底下没有卡片栏的）
            if (c.gameObject.name == "UI_Canvas" && c.GetComponentInChildren<TurretCardBar>() == null)
            {
                Undo.DestroyObjectImmediate(c.gameObject);
            }
        }

        // ② Canvas：所有 uGUI 元素都必须挂在 Canvas 下，否则不会被渲染
        var canvasGO = new GameObject("UI_Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        Undo.RegisterCreatedObjectUndo(canvasGO, "Create UI Canvas");

        var canvas = canvasGO.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay; // 永远盖在 3D 画面上，不随相机移动

        // CanvasScaler：让 UI 随分辨率等比缩放（这是 uGUI 相对 IMGUI 最大的便利）
        var scaler = canvasGO.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        scaler.matchWidthOrHeight = 0.5f; // 宽高各占一半权重，横竖屏都不会太失真

        // ③ EventSystem：没有它，UI 的点击/悬停事件不会触发
        //    （这是新手最常见的"UI 点了没反应"原因）
        if (Object.FindObjectOfType<UnityEngine.EventSystems.EventSystem>() == null)
        {
            var esGO = new GameObject("EventSystem",
                typeof(UnityEngine.EventSystems.EventSystem),
                typeof(UnityEngine.EventSystems.StandaloneInputModule));
            Undo.RegisterCreatedObjectUndo(esGO, "Create EventSystem");
        }

        // ④ 卡片栏根节点：挂在 Canvas 下，铺满整个屏幕（卡片自己用锚点定位）
        var barGO = new GameObject("TurretCardBar", typeof(RectTransform));
        Undo.RegisterCreatedObjectUndo(barGO, "Create TurretCardBar");
        barGO.transform.SetParent(canvasGO.transform, false);

        var barRt = barGO.GetComponent<RectTransform>();
        barRt.anchorMin = Vector2.zero;
        barRt.anchorMax = Vector2.one;
        barRt.offsetMin = Vector2.zero;
        barRt.offsetMax = Vector2.zero;

        // ⑤ 挂脚本并接线
        var bar = barGO.AddComponent<TurretCardBar>();
        SnakeController snake = Object.FindObjectOfType<SnakeController>();
        EnergyManager energy = Object.FindObjectOfType<EnergyManager>();

        var so = new SerializedObject(bar);
        SerializedProperty pSnake = so.FindProperty("snake");
        SerializedProperty pEnergy = so.FindProperty("energy");
        if (pSnake != null) pSnake.objectReferenceValue = snake;
        if (pEnergy != null) pEnergy.objectReferenceValue = energy;
        so.ApplyModifiedProperties();

        MarkDirty(barGO);

        Debug.Log("【蛇阵围城】炮塔卡片 UI 已创建：Canvas + EventSystem + 底部卡片栏（炮塔 3 能量 / 长身 1 能量）。" +
                  "请按 Ctrl+S 保存场景，然后 Play 试试点击卡片。" +
                  (snake == null ? " ⚠ 没找到 SnakeController，请手动给卡片栏的 snake 字段接线。" : "") +
                  (energy == null ? " ⚠ 没找到 EnergyManager，卡片无法显示「能量不足」的灰态。" : ""));
    }

    [MenuItem(MenuRoot + "3. 修复 Pathfinding.cs 中文注释编码（BUG-002）", false, 3)]
    public static void FixPathfindingEncoding()
    {
        const string assetPath = "Assets/_Game/Scripts/Pathfinding/Pathfinding.cs";

        string fullPath = Path.Combine(Directory.GetParent(Application.dataPath).FullName, assetPath);
        // 备份放到工程根目录（Assets 之外）：既留了后路，又不会污染资源库、不会多出一个 .meta
        string backupPath = Path.Combine(Directory.GetParent(Application.dataPath).FullName,
                                         "Pathfinding.cs.gbk.bak");

        if (!File.Exists(fullPath))
        {
            Debug.LogWarning($"【蛇阵围城】没找到 {assetPath}，BUG-002 未处理。");
            return;
        }

        byte[] bytes = File.ReadAllBytes(fullPath);

        // 1) 已经是合法 UTF-8 就绝对不能再转：二次转换会把中文彻底毁掉
        if (IsValidUtf8(bytes))
        {
            Debug.Log("【蛇阵围城】Pathfinding.cs 已经是合法 UTF-8，无需转换（BUG-002 可能已经处理过）。");
            return;
        }

        // 2) 带 BOM 的文件（UTF-8 BOM / UTF-16）属于另一种情况，本工具不猜，交人工处理
        if (HasBom(bytes))
        {
            Debug.LogWarning("【蛇阵围城】Pathfinding.cs 带 BOM（可能是 UTF-16），不在本工具处理范围，" +
                             "请用编辑器“另存为 UTF-8”手动处理。");
            return;
        }

        // 3) 按 GBK（代码页 936，中文 Windows 的 ANSI）解码：
        //    ASCII 的代码部分逐字节不变，只有双字节的中文注释会被正确还原。
        //    这正是 BUG-002 的成因——GBK 字节被当成 UTF-8 读取，于是中文变成乱码。
        string text;
        try
        {
            text = Encoding.GetEncoding(936).GetString(bytes);
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"【蛇阵围城】本机不支持代码页 936（GBK），无法自动转换，请手动另存为 UTF-8。原因：{e.Message}");
            return;
        }

        // 4) 安全闸：解码后必须仍含已知的 ASCII 代码锚点，否则宁可不动，也不能把文件写坏
        if (!text.Contains("public static class Pathfinding"))
        {
            Debug.LogWarning("【蛇阵围城】按 GBK 解码后没找到预期的代码内容（可能不是 GBK 编码），" +
                             "已放弃转换，文件保持原样。");
            return;
        }

        // 5) 先备份原文件，再写回 UTF-8（不带 BOM）
        File.WriteAllBytes(backupPath, bytes);
        File.WriteAllText(fullPath, text, new UTF8Encoding(false));

        // 6) 让 Unity 重新导入这个脚本，注释乱码立刻消失
        AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);

        Debug.Log($"【蛇阵围城】BUG-002 已修复：中文注释按 GBK→UTF-8 正确还原，代码一个字符都没动。" +
                  $"原文件备份在 {backupPath}（确认没问题后可以删掉）。");
        EditorUtility.DisplayDialog("蛇阵围城",
            "Pathfinding.cs 的编码已修复为 UTF-8，原文件已备份到工程根目录。\n" +
            "如果这个文件正开在 VS / Rider / VSCode 里，请让它重新加载，别用旧内容覆盖。", "好的");
    }

    #region 工具方法

    /// <summary>
    /// 校验一项配置并把结果写进日志：通过用普通日志、不通过用警告（黄色），一眼能分辨。
    /// 用 ref 传计数而不是返回结构，是为了让调用处能一行一项地连续写下去，读起来像一张检查清单。
    /// </summary>
    static void Check(string label, bool passed, string detail, ref int passedCount, ref int failedCount)
    {
        if (passed)
        {
            passedCount++;
            Debug.Log($"【蛇阵围城】✓ {label}：{detail}");
        }
        else
        {
            failedCount++;
            Debug.LogWarning($"【蛇阵围城】✗ {label}：{detail}");
        }
    }

    /// <summary>读取一个私有 [SerializeField] 的 int 字段当前值（只读，不修改）。读不到返回 -1。</summary>
    static int GetInt(Object target, string fieldName)
    {
        SerializedProperty p = new SerializedObject(target).FindProperty(fieldName);
        return p != null ? p.intValue : -1;
    }

    /// <summary>读取一个私有 [SerializeField] 的 float 字段当前值（只读，不修改）。读不到返回 -1。</summary>
    static float GetFloat(Object target, string fieldName)
    {
        SerializedProperty p = new SerializedObject(target).FindProperty(fieldName);
        return p != null ? p.floatValue : -1f;
    }

    /// <summary>读取一个私有 [SerializeField] 的对象引用字段当前值（只读，不修改）。读不到返回 null。</summary>
    static Object GetRef(Object target, string fieldName)
    {
        SerializedProperty p = new SerializedObject(target).FindProperty(fieldName);
        return p != null ? p.objectReferenceValue : null;
    }

    /// <summary>
    /// 字节序列是否是可解码的合法 UTF-8。
    /// 用 throwOnInvalidBytes = true 的编码器：遇到非法字节直接抛异常，
    /// 而不是像默认那样悄悄替换成 '?'——那个替换会让我们误判“文件没问题”。
    /// </summary>
    static bool IsValidUtf8(byte[] bytes)
    {
        try
        {
            new UTF8Encoding(false, true).GetString(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false; // 有非法字节：不是 UTF-8（正是 BUG-002 的情况）
        }
    }

    /// <summary>
    /// 是否带 BOM：UTF-8 BOM(EF BB BF) / UTF-16 LE(FF FE) / UTF-16 BE(FE FF)。
    /// 带 BOM 的文件说明“编码已经被正确标记过”，不属于本工具要修的乱码场景。
    /// </summary>
    static bool HasBom(byte[] b)
    {
        if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return true; // UTF-8 BOM
        if (b.Length >= 2 && ((b[0] == 0xFF && b[1] == 0xFE) || (b[0] == 0xFE && b[1] == 0xFF))) return true; // UTF-16
        return false;
    }

    /// <summary>
    /// 只在“非播放模式”下允许改场景：播放中的对象改动退出播放后会被丢弃，
    /// 让用户白忙一场还不如直接拦住他并说明原因。
    /// </summary>
    static bool CheckEditable()
    {
        if (!EditorApplication.isPlayingOrWillChangePlaymode) return true;

        EditorUtility.DisplayDialog("蛇阵围城",
            "请先退出播放模式（Play）再执行场景配置。\n播放中对场景的修改不会被保存。", "知道了");
        return false;
    }

    /// <summary>
    /// 改写一个私有 [SerializeField] 的 int 字段。
    /// 走 SerializedObject 而不是反射：这是 Unity 认可的写法，会正确触发序列化与撤销记录。
    /// </summary>
    static void SetInt(Object target, string fieldName, int value)
    {
        var so = new SerializedObject(target);
        SerializedProperty p = so.FindProperty(fieldName);
        if (p == null)
        {
            Debug.LogWarning($"【蛇阵围城】{target.GetType().Name} 上找不到序列化字段 {fieldName}，已跳过。");
            return;
        }

        Undo.RecordObject(target, "Set " + fieldName); // 先记撤销点，用户可 Ctrl+Z
        p.intValue = value;
        so.ApplyModifiedProperties();
    }

    /// <summary>
    /// 改写一个私有 [SerializeField] 的 float 字段（与 SetInt 同一套写法：走 SerializedObject，
    /// 不反射，保证触发正确的序列化与撤销记录）。
    /// </summary>
    static void SetFloat(Object target, string fieldName, float value)
    {
        var so = new SerializedObject(target);
        SerializedProperty p = so.FindProperty(fieldName);
        if (p == null)
        {
            Debug.LogWarning($"【蛇阵围城】{target.GetType().Name} 上找不到序列化字段 {fieldName}，已跳过。");
            return;
        }

        Undo.RecordObject(target, "Set " + fieldName); // 先记撤销点，用户可 Ctrl+Z
        p.floatValue = value;
        so.ApplyModifiedProperties();
    }

    /// <summary>
    /// 给一个私有 [SerializeField] 的对象引用字段赋值（比如 FollowCamera.target）。
    /// value 为 null 时只警告、不写入：写成 null 等于把用户原本接好的线抹掉。
    /// </summary>
    static void SetRef(Object target, string fieldName, Object value)
    {
        if (target == null) return;

        var so = new SerializedObject(target);
        SerializedProperty p = so.FindProperty(fieldName);
        if (p == null)
        {
            Debug.LogWarning($"【蛇阵围城】{target.GetType().Name} 上找不到序列化字段 {fieldName}，已跳过。");
            return;
        }

        if (value == null)
        {
            Debug.LogWarning($"【蛇阵围城】{target.GetType().Name}.{fieldName} 的目标对象没找到，请在 Inspector 手动接线。");
            return;
        }

        Undo.RecordObject(target, "Set " + fieldName);
        p.objectReferenceValue = value;
        so.ApplyModifiedProperties();
    }

    /// <summary>
    /// 幂等地取得一个组件：场景里已经有就直接返回，没有就新建一个空物体挂上。
    /// 反复执行本工具不会叠加出好几个 TurretSystem / WaveManager。
    /// </summary>
    static T EnsureComponent<T>(string objectName) where T : Component
    {
        T existing = Object.FindObjectOfType<T>();
        if (existing != null) return existing;

        var go = new GameObject(objectName);
        Undo.RegisterCreatedObjectUndo(go, "Create " + objectName); // 让新建物体也能 Ctrl+Z 撤销
        T comp = Undo.AddComponent<T>(go);
        MarkDirty(go);

        Debug.Log($"【蛇阵围城】已创建物体 \"{objectName}\" 并挂上 {typeof(T).Name}。");
        return comp;
    }

    /// <summary>把组件所在的场景标记为“已修改”，让用户知道需要 Ctrl+S（本工具不自动保存）。</summary>
    static void MarkDirty(Component c)
    {
        if (c != null) EditorSceneManager.MarkSceneDirty(c.gameObject.scene);
    }

    /// <summary>把一个物体所在的场景标记为“已修改”。</summary>
    static void MarkDirty(GameObject go)
    {
        if (go != null) EditorSceneManager.MarkSceneDirty(go.scene);
    }

    #endregion
}
