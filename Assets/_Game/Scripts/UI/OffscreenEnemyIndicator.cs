using System.Collections.Generic;
using UnityEngine;

/* =====================================================================
 * 屏幕边缘敌人指示器 OffscreenEnemyIndicator
 * ---------------------------------------------------------------------
 * 【解决的问题】
 *   地图 29×29，而跟随相机只能看到其中一块。敌人从地图边缘走过来时，玩家在画面里
 *   根本看不到它们 —— 可是"敌人从哪边来、离核心还有多少米"恰恰是塔防里最关键的决策信息
 *   （该往哪边长墙、炮塔该造在哪一侧）。没有它，大地图反而比小地图更难受。
 *
 * 【做法】对每一个"不在屏幕内"的敌人，在屏幕边缘对应方向上画一个箭头：
 *   1. 用 Camera.WorldToScreenPoint 把敌人世界坐标换算成屏幕坐标；
 *   2. 在屏幕内 → 不画（已经看得见）；在屏幕外或相机背后 → 从屏幕中心朝它那条方向贴到边缘；
 *   3. 箭头颜色按"离核心还有多少米"渐变：越近越红（威胁大），越远越淡；
 *   4. 位置挨得很近的多个敌人合并成一个箭头，并在旁边标数量 + 到核心的米数。
 *
 * 【为什么用 OnGUI + 程序化三角形贴图】
 *   零资源：不用美术出箭头图片、不用建 Canvas、不用导入 TMP（AGENTS.md 也禁止引入第三方包），
 *   只要把这个组件挂到任意物体上就能用。以后要换成正式 UI，把 OnGUI 换成 Canvas + Image 即可，
 *   下面"选址 + 聚类"的逻辑可以原样保留。
 *
 * 【为什么威胁度用"世界距离（米）"而不是格子距离】
 *   格子逻辑已取消：蛇自由移动、敌人用连续世界坐标、地面格线也关掉了。
 *   现在直接用 XZ 平面欧氏距离，斜向进攻时比曼哈顿距离更准确 ✓
 *   1 格 = 1 世界单位，所以既有的 threatDistance 数值可以原样保留。
 * ===================================================================== */
public class OffscreenEnemyIndicator : MonoBehaviour
{
    [Header("依赖")]
    [SerializeField] Camera targetCamera;   // 做世界→屏幕换算；留空自动取 Camera.main
    [SerializeField] CoreManager core;      // 只用于算"离核心还有多少米"；留空自动找
    [SerializeField] GridManager grid;      // 把核心格转成世界坐标；留空自动找

    [Header("显示")]
    [SerializeField] float edgeMargin = 48f;    // 指示器离屏幕边缘留多少像素（防止箭头被切掉一半）
    [SerializeField] float arrowSize = 34f;     // 箭头边长（像素，正方形，三角形在内部）
    [SerializeField] float mergeDistance = 46f; // 两个指示器距离小于这个像素值就合并成一个并标数量
    // 威胁度渐变的基准距离（**世界单位/米**）：≥ 这个值显示为"最不紧张"。
    // 【为什么从"格"改成"米"】格子逻辑已取消，蛇/敌人都用连续世界坐标；
    //   1 格 = 1 世界单位，所以数值 18 不用变，只是语义变了 ✓
    [SerializeField] float threatDistance = 18f;
    // 是否在箭头旁标出"到核心还有多少米"。
    // 默认开：格子数取消后，玩家需要一个新的量化威胁指标 ✓
    [SerializeField] bool showDistanceToCore = true;

    [Header("颜色")]
    [SerializeField] Color farColor = new Color(1f, 0.9f, 0.45f, 0.6f);   // 远处：淡黄、偏透明
    [SerializeField] Color nearColor = new Color(1f, 0.25f, 0.2f, 0.95f); // 近处：红、更实

    /// <summary>一个屏幕边缘指示器（聚类后的结果）。</summary>
    struct Indicator
    {
        public Vector2 screenPos;  // 贴边后的 GUI 空间位置（像素，原点左上）
        public Vector2 dir;        // 从屏幕中心指向敌人的单位方向（GUI 空间，y 向下；用于朝向与文字偏移）
        public float threat;       // 威胁度 0~1：0 = 离核心最远，1 = 已经贴脸
        // 到核心的**世界距离（米，XZ 平面欧氏距离）**；合并时取最小的 = 最紧急的那个。
        // < 0 表示未知（没接核心）。
        public float distanceToCore;
        public int count;          // 这个指示器合并了几个敌人
    }

    // 复用的聚类结果列表：每帧 Clear 再填，不产生新分配（热路径 GC 习惯，与项目其它脚本一致）
    readonly List<Indicator> indicators = new List<Indicator>();

    Texture2D arrowTexture;   // 程序化生成的白色三角形；绘制时用 GUI.color 染色
    GUIStyle labelStyle;      // 标注文字的样式（懒加载：GUIStyle 要用 GUI.skin，只能在 OnGUI 里建）
    Font cjkFont;             // 动态取的中文字体（内置字体不含“格”这类汉字，见 LabelStyle）

    void Start()
    {
        if (targetCamera == null) targetCamera = Camera.main;

        if (targetCamera == null)
        {
            Debug.LogWarning("OffscreenEnemyIndicator：找不到摄像机（Camera.main 也为空），指示器已停用。");
            enabled = false;
            return;
        }

        // 依赖兜底：本组件是后加到场景的，新序列化字段在场景 YAML 里不存在，载入时是 null
        if (core == null) core = FindObjectOfType<CoreManager>();
        if (grid == null) grid = FindObjectOfType<GridManager>();
    }

    void OnDestroy()
    {
        // 运行时程序化创建的贴图与字体都要手动释放，否则反复进出 Play 模式会一直堆积
        if (arrowTexture != null) Destroy(arrowTexture);
        if (cjkFont != null) Destroy(cjkFont);
    }

    void OnGUI()
    {
        // IMGUI 每一帧会被调用多次（Layout、Repaint，以及各种输入事件）。
        // 这里画的是贴图、不做布局，所以只在 Repaint 那一遍干活，其余事件直接返回 —— 省掉多余计算。
        if (Event.current.type != EventType.Repaint) return;

        EnsureArrowTexture();
        CollectIndicators();
        DrawIndicators();
    }

    /// <summary>
    /// 把场上所有“屏幕外”的敌人转成边缘指示器，并把位置相近的合并。
    /// 屏幕内（或相机背后且已进入视野）的敌人不产生指示器：它们玩家已经看得见。
    /// </summary>
    void CollectIndicators()
    {
        indicators.Clear();

        Vector2 screenCenter = new Vector2(Screen.width, Screen.height) * 0.5f;

        // 复用敌人注册表：不用 FindObjectsOfType（那只会在每帧产生临时数组）
        List<EnemyAI> enemies = EnemyAI.Active;

        for (int i = 0; i < enemies.Count; i++)
        {
            EnemyAI enemy = enemies[i];
            if (enemy == null || enemy.IsDead) continue;

            Vector3 sp = targetCamera.WorldToScreenPoint(enemy.transform.position);

            // 【关键换算】把坐标从“屏幕空间”换到“GUI 空间”：
            //   WorldToScreenPoint/Screen 的原点在【左下】、y 轴【向上】；
            //   OnGUI 的原点在【左上】、y 轴【向下】。
            // 上一版直接把屏幕坐标当 GUI 坐标画，于是竖直方向整个镜像了 ——
            // 敌人明明在屏幕上方，箭头却画到下面。y 必须翻转：guiY = Screen.height - screenY。
            Vector2 gui = new Vector2(sp.x, Screen.height - sp.y);

            // 在相机背后时，投影坐标是绕屏幕中心“镜像”过的（透视除法的 w 为负）
            // 再镜像一次就还原成它实际所在的方向，指示器才不会指反。
            bool behindCamera = sp.z < 0f;
            if (behindCamera) gui = new Vector2(Screen.width - gui.x, Screen.height - gui.y);

            // 已经在屏幕里：不画。
            // 注意同时要求“不在相机背后”：背后的点会被投影到画面内，但其实看不见。
            if (!behindCamera &&
                gui.x >= 0f && gui.x <= Screen.width &&
                gui.y >= 0f && gui.y <= Screen.height) continue;

            Vector2 dir = gui - screenCenter;
            // 退化情况：敌人正好落在屏幕中心，方向没有意义 —— 给一个“朝上”的兜底方向。
            // 注意这是 GUI 空间（y 向下），所以“上”是 (0, -1)，不是 Vector2.up。
            if (dir.sqrMagnitude < 0.0001f) dir = new Vector2(0f, -1f);
            dir.Normalize();

            // 沿这个方向等比缩放到屏幕边界上。
            // 为什么不用“逐轴 clamp”：逐轴夹紧会让指示器挤到角落、方向也失真；
            // 按方向等比缩放则保证方向准确、且正好落在边框上。
            float halfW = Mathf.Max(1f, Screen.width * 0.5f - edgeMargin);
            float halfH = Mathf.Max(1f, Screen.height * 0.5f - edgeMargin);
            float scale = Mathf.Min(halfW / Mathf.Max(0.0001f, Mathf.Abs(dir.x)),
                                    halfH / Mathf.Max(0.0001f, Mathf.Abs(dir.y)));
            Vector2 edgePos = screenCenter + dir * scale;

            Indicator ind;
            ind.screenPos = edgePos;
            ind.dir = dir;             // 朝向只为绘制服务，这里只存方向；角度在画的时候现算（少存一份可能不同步的数据）
            ind.threat = ThreatOf(enemy);
            ind.distanceToCore = DistanceToCore(enemy);
            ind.count = 1;

            MergeOrAdd(ind);
        }
    }

    /// <summary>
    /// 敌人到核心的**世界距离（米）**，XZ 平面欧氏距离；没接核心时返回 -1。
    ///
    /// 【为什么从"格子曼哈顿距离"改成"世界欧氏距离"】
    ///   格子逻辑已取消，蛇和敌人都用连续世界坐标，玩家也不再需要"几格"这种离散概念。
    ///   直接用两点真实距离，斜向进攻时也更准确（曼哈顿会把斜线算远）✓
    ///   1 格 = 1 世界单位，所以 threatDistance 的数值不用改。
    ///
    /// 【为什么忽略 Y】地面是平的，敌人/核心都贴地；带 Y 会引入固定偏差。
    /// </summary>
    float DistanceToCore(EnemyAI enemy)
    {
        if (core == null || grid == null) return -1f;

        Vector3 coreWorld = grid.GridToWorld(core.ResolveCoreGrid());
        Vector3 enemyWorld = enemy.transform.position;

        float dx = enemyWorld.x - coreWorld.x;
        float dz = enemyWorld.z - coreWorld.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    /// <summary>
    /// 威胁度 0~1：离核心越近越接近 1（箭头越红）。
    /// 没接核心时返回中间值（指示器照常出现，只是没有颜色分级）。
    /// </summary>
    float ThreatOf(EnemyAI enemy)
    {
        float dist = DistanceToCore(enemy);
        if (dist < 0f) return 0.5f;

        return 1f - Mathf.Clamp01(dist / Mathf.Max(1f, threatDistance));
    }

    /// <summary>
    /// 与已有指示器离得很近就合并（数量 +1、取更紧张的颜色），否则新增一个。
    /// 为什么合并：一波敌人从同一侧来时，多个箭头会在边缘糊成一团，反而看不清有几只、多紧急。
    /// </summary>
    void MergeOrAdd(Indicator ind)
    {
        for (int i = 0; i < indicators.Count; i++)
        {
            Indicator exist = indicators[i];
            if (Vector2.Distance(exist.screenPos, ind.screenPos) > mergeDistance) continue;

            exist.count++;
            exist.threat = Mathf.Max(exist.threat, ind.threat); // 保留更紧张的那个颜色

            // 距离也取"最紧急"的那个（最小，单位米）；< 0 表示未知（没接核心），不能参与比较
            if (exist.distanceToCore < 0f) exist.distanceToCore = ind.distanceToCore;
            else if (ind.distanceToCore >= 0f) exist.distanceToCore = Mathf.Min(exist.distanceToCore, ind.distanceToCore);

            indicators[i] = exist;
            return;
        }

        indicators.Add(ind);
    }

    /// <summary>把收集到的指示器画出来：三角形箭头 + （合并过的话）数量文字。</summary>
    void DrawIndicators()
    {
        Matrix4x4 savedMatrix = GUI.matrix;

        for (int i = 0; i < indicators.Count; i++)
        {
            Indicator ind = indicators[i];

            Rect rect = new Rect(ind.screenPos.x - arrowSize * 0.5f,
                                 ind.screenPos.y - arrowSize * 0.5f,
                                 arrowSize, arrowSize);

            GUI.color = Color.Lerp(farColor, nearColor, ind.threat);

            // 箭头朝向：贴图本身是“朝上”的（顶点在上），GUI 旋转顺时针为正，
            // 所以 angle = atan2(dir.x, -dir.y)：朝上 0°、朝右 90°、朝下 180°、朝左 -90°。
            // 由方向现算而不是在结构里存一份，避免两处数据不同步。
            float angle = Mathf.Atan2(ind.dir.x, -ind.dir.y) * Mathf.Rad2Deg;
            GUIUtility.RotateAroundPivot(angle, ind.screenPos);
            GUI.DrawTexture(rect, arrowTexture);
            GUI.matrix = savedMatrix;

            GUI.color = Color.white;

            if (showDistanceToCore || ind.count > 1) DrawLabel(ind);
        }
    }

    /// <summary>
    /// 在箭头内侧（朝屏幕中心那一侧）标注信息：合并数量（若 &gt; 1）和"到核心还有多少米"。
    /// 放内侧而不是外侧：外侧就是屏幕边缘，文字会被切掉。
    /// 为什么画两遍：IMGUI 的 Label 没有描边/阴影，在花哨的游戏画面上会看不清；
    /// 先用深色偏移 (1,1) 画一遍当阴影，再用白色画一遍，就得到清晰的描边效果（零资源的老办法）。
    /// </summary>
    void DrawLabel(Indicator ind)
    {
        // 【米数取整】世界单位就是"米"（1 格 = 1 单位），显示整数更清爽；
        //   用 CeilToInt 让"还有 0.3 米"显示成 1m，比 0m 更符合"快到了"的直觉。
        string text = (ind.count > 1 ? $"×{ind.count}  " : string.Empty)
                    + (showDistanceToCore && ind.distanceToCore >= 0f
                        ? $"{Mathf.CeilToInt(ind.distanceToCore)}m"
                        : string.Empty);

        if (string.IsNullOrEmpty(text)) return; // 既没数量也没距离（没接核心）就什么都不画

        GUIStyle style = LabelStyle();

        Vector2 labelCenter = ind.screenPos - ind.dir * (arrowSize * 1.3f); // 往屏幕中心方向挪一个多身位
        Rect rect = new Rect(labelCenter.x - arrowSize * 1.5f, labelCenter.y - arrowSize * 0.6f,
                             arrowSize * 3f, arrowSize * 1.2f);

        GUI.color = new Color(0f, 0f, 0f, 0.75f);                                       // 阴影
        GUI.Label(new Rect(rect.x + 1f, rect.y + 1f, rect.width, rect.height), text, style);
        GUI.color = Color.white;                                                        // 正文
        GUI.Label(rect, text, style);
    }

    /// <summary>
    /// 标注文字的样式（懒加载：GUIStyle 要用到 GUI.skin，只能在 OnGUI 里首次创建）。
    /// 字体也要动态取系统中文字体：Unity 内置的 GUI 字体不含“格”这类汉字，
    /// 某些机器上会画成方块（HUDManager 里也有一份同样的取字体逻辑；
    /// 等以后 UI 脚本多了，可以把它抽成一个共用的工具类，现在先各自保留，避免动到别人的文件）。
    /// </summary>
    GUIStyle LabelStyle()
    {
        if (labelStyle == null)
        {
            labelStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = Mathf.Max(11, Mathf.RoundToInt(arrowSize * 0.5f)),
                alignment = TextAnchor.MiddleCenter,
                richText = false
            };
            labelStyle.font = CreateCJKFont(labelStyle.fontSize);
        }
        return labelStyle;
    }

    /// <summary>
    /// 取一个能显示中文的系统字体；都取不到就返回 null（沿用 GUIStyle 原字体，数字仍然正常）。
    /// 只创建一次并缓存，销毁时由 OnDestroy 释放。
    /// </summary>
    Font CreateCJKFont(int size)
    {
        if (cjkFont != null) return cjkFont;

        string[] candidates = { "Microsoft YaHei", "SimHei", "SimSun" };
        for (int i = 0; i < candidates.Length; i++)
        {
            cjkFont = Font.CreateDynamicFontFromOSFont(candidates[i], size);
            if (cjkFont != null) return cjkFont;
        }

        return null;
    }

    /// <summary>
    /// 程序化生成一个“朝上”的白色三角形贴图（绘制时用 GUI.color 染色）。
    /// 为什么自己做贴图而不是用文字箭头（如 ▲）：字形在不同系统/字体下形状与基线差别很大，
    /// 还得额外处理字体；程序化贴图尺寸、形状、抗锯齿边缘完全可控，也不依赖任何资源文件。
    /// </summary>
    void EnsureArrowTexture()
    {
        if (arrowTexture != null) return;

        const int size = 32;
        arrowTexture = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = "OffscreenArrow",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear
        };

        Color32[] pixels = new Color32[size * size];
        float half = size * 0.5f;

        for (int y = 0; y < size; y++)
        {
            // t：0 = 贴图底边（三角形最宽处），1 = 顶边（收成尖）
            // 注意贴图的 y=0 是“下边”，画到屏幕上时也对应矩形下边，所以顶点在上、箭头朝上。
            float t = (float)y / (size - 1);
            float halfWidth = half * (1f - t);

            for (int x = 0; x < size; x++)
            {
                float dx = Mathf.Abs(x + 0.5f - half);
                // 1 像素羽化当抗锯齿：完全在内部 → alpha 1，正好落在斜边上 → 约 0.5
                float alpha = Mathf.Clamp01(halfWidth - dx + 0.5f);
                pixels[y * size + x] = new Color32(255, 255, 255, (byte)(alpha * 255f));
            }
        }

        arrowTexture.SetPixels32(pixels);
        arrowTexture.Apply(); // 不调用 Apply 的话贴图内容不会真正上传到 GPU
    }
}
