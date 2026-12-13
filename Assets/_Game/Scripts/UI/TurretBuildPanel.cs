using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/* =====================================================================
 * 蛇身选节面板 TurretBuildPanel
 * ---------------------------------------------------------------------
 * 【要解决的问题】
 *   改成第三人称背后视角后，蛇身离镜头很近、节与节互相遮挡，
 *   用鼠标点场景里某一节几乎点不准 —— 想建第 3 节，结果点到第 5 节。
 *
 * 【做法：把蛇"搬"到炮塔卡片的位置，用图片拼一条可点的蛇】
 *   点炮塔卡片 → 卡片栏暂时隐藏 → 同一位置显示一条蛇（头/身/尾图片拼接）
 *   → 点某一节 → 真实蛇身同一索引建塔 → 面板消失、卡片栏恢复。
 *
 * 【为什么用图片而不是 3D 模型】
 *   图片由 SnakeStripIconBuilder（菜单 59）用真实预制体离屏渲染得到，
 *   外观和游戏里的蛇一致，但点击判定是纯 UI 的，绝对精确 ✓
 *   3D 模型方案要 RenderTexture 或 World Space Canvas + 专用相机，
 *   射线穿两层相机容易点歪 —— 而"点得准"正是这个功能的第一诉求。
 * ===================================================================== */
public class TurretBuildPanel : MonoBehaviour
{
    [Header("依赖")]
    [SerializeField] SnakeController snake;
    [SerializeField] EnergyManager energy;
    [Tooltip("选节时隐藏的卡片栏（留空自动找）")]
    [SerializeField] TurretCardBar cardBar;

    [Header("布局（默认贴合炮塔卡片栏的位置与尺寸）")]
    [SerializeField] float panelWidth = 300f;
    [SerializeField] float panelHeight = 132f;
    [SerializeField] float bottomMargin = 16f;
    [SerializeField] float leftMargin = 16f;

    [Header("每一节的尺寸")]
    [SerializeField] float nodeSize = 30f;         // 单节图片的边长
    [SerializeField] float nodeGap = 0f;           // 节与节之间的空隙
    [SerializeField] float minNodeSize = 8f;       // 节太多时最小缩到多少

    [Header("颜色")]
    [SerializeField] Color panelBg = new Color(0.06f, 0.07f, 0.1f, 0.95f);
    [SerializeField] Color tintNormal = Color.white;
    [SerializeField] Color tintBlocked = new Color(0.45f, 0.25f, 0.25f);  // 头尾：偏红
    [SerializeField] Color tintTower = new Color(1f, 0.85f, 0.3f);        // 已是炮塔：金
    [SerializeField] Color tintHover = new Color(0.45f, 0.9f, 1f);        // 悬停：青蓝

    // —— 运行时 ——
    GameObject panelRoot;
    RectTransform nodesRoot;
    Text hintText;
    readonly List<Image> nodeImages = new List<Image>();
    int hoverIndex = -1;
    bool visible;
    int lastNodeCount = -1;

    // 三张蛇身图片（延迟加载，没生成过就是 null → 退回纯色块）
    Sprite spriteHead, spriteBody, spriteTail;

    public bool IsShowing => visible;

    void Awake()
    {
        if (snake == null) snake = FindObjectOfType<SnakeController>();
        if (energy == null) energy = FindObjectOfType<EnergyManager>();
        if (cardBar == null) cardBar = FindObjectOfType<TurretCardBar>();

        LoadSprites();
        BuildPanel();
        Hide();
    }

    /// <summary>加载菜单 59 生成的蛇身图片。加载不到不是错误，会退回纯色块。</summary>
    void LoadSprites()
    {
        spriteHead = Resources.Load<Sprite>("Icons/Snake_Head");
        spriteBody = Resources.Load<Sprite>("Icons/Snake_Body");
        spriteTail = Resources.Load<Sprite>("Icons/Snake_Tail");

        // 【为什么要检查是否"空白图"】
        //   第一版菜单 59 因为相机没拍到模型，生成了三张全透明的 PNG。
        //   Resources.Load 能成功拿到 Sprite（不是 null），
        //   但画出来什么都没有 —— 面板上就是一片空白，玩家完全不知道能点哪 ✗
        //   所以这里额外判断"这张图里有没有不透明像素"，没有就当没有图。
        if (spriteBody != null && !HasVisiblePixels(spriteBody))
        {
            Debug.LogWarning("[选节面板] 蛇身图片是空白的（全透明），可能是菜单 59 渲染失败。" +
                             "已改用纯色块占位，请重新运行菜单 59。");
            spriteHead = null;
            spriteBody = null;
            spriteTail = null;
        }

        if (spriteBody == null)
        {
            Debug.Log("[选节面板] 未找到可用的蛇身图片（Resources/Icons/Snake_*）。" +
                      "使用纯色块占位。如需真实外观请运行菜单 59 生成。");
        }
    }

    /// <summary>
    /// 判断一张 Sprite 的贴图里有没有"看得见"的像素（alpha > 8）。
    /// 【为什么采样而不是全量遍历】128×128 全遍历对启动开销偏大，
    ///   这里按网格采样约 400 个点，足够判断"是不是空白图"。
    /// </summary>
    static bool HasVisiblePixels(Sprite sp)
    {
        if (sp == null || sp.texture == null) return false;

        Texture2D tex = sp.texture;
        int w = tex.width, h = tex.height;
        if (w < 2 || h < 2) return false;

        try
        {
            int stepX = Mathf.Max(1, w / 20);
            int stepY = Mathf.Max(1, h / 20);
            int hits = 0;
            for (int y = 0; y < h; y += stepY)
            {
                for (int x = 0; x < w; x += stepX)
                {
                    if (tex.GetPixel(x, y).a > 0.03f)
                    {
                        hits++;
                        if (hits > 5) return true;   // 有几个可见点就认为有效
                    }
                }
            }
            return false;
        }
        catch
        {
            // 贴图不可读（未开启 Read/Write）：无法判断，乐观认为有效，避免误伤正常图
            return true;
        }
    }

    void BuildPanel()
    {
        panelRoot = new GameObject("TurretBuildPanel", typeof(RectTransform), typeof(CanvasGroup));
        panelRoot.transform.SetParent(transform, false);

        var rt = panelRoot.GetComponent<RectTransform>();
        // 【关键：锚在左下角，和炮塔卡片栏同一位置】
        rt.anchorMin = new Vector2(0f, 0f);
        rt.anchorMax = new Vector2(0f, 0f);
        rt.pivot = new Vector2(0f, 0f);
        rt.anchoredPosition = new Vector2(leftMargin, bottomMargin);
        rt.sizeDelta = new Vector2(panelWidth, panelHeight);

        var bg = panelRoot.AddComponent<Image>();
        bg.color = panelBg;
        bg.sprite = UIHelpers.RoundSpriteLarge();
        bg.type = Image.Type.Sliced;
        bg.raycastTarget = true;   // 挡住穿透点击

        // 提示文字
        var hintGO = new GameObject("Hint", typeof(RectTransform), typeof(Text));
        hintGO.transform.SetParent(panelRoot.transform, false);
        var hintRt = hintGO.GetComponent<RectTransform>();
        hintRt.anchorMin = new Vector2(0f, 1f);
        hintRt.anchorMax = new Vector2(1f, 1f);
        hintRt.pivot = new Vector2(0.5f, 1f);
        hintRt.anchoredPosition = new Vector2(0f, -5f);
        hintRt.sizeDelta = new Vector2(-12f, 22f);
        hintText = hintGO.GetComponent<Text>();
        hintText.text = "点一节建塔　右键取消";
        hintText.font = UIHelpers.CJKFont();
        hintText.fontSize = 13;
        hintText.alignment = TextAnchor.MiddleCenter;
        hintText.color = new Color(0.82f, 0.86f, 0.9f);
        hintText.raycastTarget = false;

        // 节的容器
        var nodesGO = new GameObject("Nodes", typeof(RectTransform));
        nodesGO.transform.SetParent(panelRoot.transform, false);
        nodesRoot = nodesGO.GetComponent<RectTransform>();
        nodesRoot.anchorMin = new Vector2(0.5f, 0f);
        nodesRoot.anchorMax = new Vector2(0.5f, 0f);
        nodesRoot.pivot = new Vector2(0.5f, 0f);
        nodesRoot.anchoredPosition = new Vector2(0f, 14f);
        nodesRoot.sizeDelta = new Vector2(panelWidth - 16f, nodeSize);
    }

    public void Show()
    {
        if (snake == null) snake = FindObjectOfType<SnakeController>();
        if (snake == null) return;
        if (spriteBody == null) LoadSprites();   // 可能在游戏运行中才生成好

        // 【选节时把炮塔卡片藏起来，选完再恢复】
        if (cardBar != null) cardBar.SetBarVisible(false);

        RebuildNodes();
        SetVisible(true);
    }

    public void Hide()
    {
        SetVisible(false);
        // 面板收起 → 卡片栏恢复
        if (cardBar != null) cardBar.SetBarVisible(true);
    }

    void SetVisible(bool v)
    {
        visible = v;
        if (panelRoot == null) return;
        var cg = panelRoot.GetComponent<CanvasGroup>();
        if (cg != null)
        {
            cg.alpha = v ? 1f : 0f;
            cg.blocksRaycasts = v;
            cg.interactable = v;
        }
    }

    /// <summary>按当前蛇身节数重建整排节图。</summary>
    void RebuildNodes()
    {
        for (int i = nodesRoot.childCount - 1; i >= 0; i--)
        {
            Destroy(nodesRoot.GetChild(i).gameObject);
        }
        nodeImages.Clear();
        hoverIndex = -1;

        int count = snake.NodeCount;
        if (count <= 0) return;

        // 自适应尺寸：节太多就缩小，保证塞进面板
        float totalW = nodesRoot.rect.width;
        float size = nodeSize;
        float gap = nodeGap;
        float need = count * size + (count - 1) * gap;
        if (need > totalW)
        {
            size = Mathf.Max(minNodeSize, (totalW - (count - 1) * gap) / count);
        }
        float startX = -(count * size + (count - 1) * gap) * 0.5f + size * 0.5f;

        for (int i = 0; i < count; i++)
        {
            int index = i;

            var go = new GameObject($"Seg_{i}", typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(nodesRoot, false);

            var rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0f);
            rt.anchorMax = new Vector2(0.5f, 0f);
            rt.pivot = new Vector2(0.5f, 0f);
            rt.anchoredPosition = new Vector2(startX + i * (size + gap), 0f);
            rt.sizeDelta = new Vector2(size, size);

            var img = go.GetComponent<Image>();
            Sprite sp = SpriteFor(index, count);
            if (sp != null)
            {
                img.sprite = sp;
                img.type = Image.Type.Simple;
                img.preserveAspect = true;
            }
            else
            {
                // 没生成图片时的占位
                img.sprite = UIHelpers.RoundSpriteSmall();
                img.type = Image.Type.Sliced;
            }
            img.color = TintOf(index);

            var btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            btn.onClick.AddListener(() => OnSegClicked(index));

            var hov = go.AddComponent<SegHover>();
            hov.panel = this;
            hov.index = index;

            nodeImages.Add(img);
        }

        RefreshTints();
    }

    /// <summary>某一节用哪张图：头 / 身 / 尾。</summary>
    Sprite SpriteFor(int index, int count)
    {
        if (index == 0) return spriteHead;
        if (index == count - 1) return spriteTail;
        return spriteBody;
    }

    /// <summary>某一节的基础颜色。</summary>
    Color TintOf(int index)
    {
        int last = snake.NodeCount - 1;
        if (index == 0 || index == last) return tintBlocked;

        var nodes = snake.Nodes;
        if (nodes != null && index < nodes.Count && nodes[index].type == SnakeNodeType.Tower)
            return tintTower;

        return tintNormal;
    }

    public void RefreshTints()
    {
        for (int i = 0; i < nodeImages.Count; i++)
        {
            Color c = (i == hoverIndex) ? tintHover : TintOf(i);
            if (nodeImages[i] != null) nodeImages[i].color = c;
        }
    }

    void OnSegClicked(int index)
    {
        if (snake == null) return;

        if (snake.TryUpgradeNodeToTurret(index))
        {
            // 【防止"建塔瞬间开火"】
            //   点面板时鼠标左键是按住状态；炮塔一建好，TurretSystem 下一帧就会把
            //   "按住左键"当成开火指令打出一发 ✗
            //   这里通知它屏蔽开火，直到玩家松开鼠标 ✓
            if (turretSystem == null) turretSystem = FindObjectOfType<TurretSystem>();
            if (turretSystem != null) turretSystem.SuppressFireUntilMouseUp();

            // 建成：面板收起 + 卡片恢复
            Hide();
            if (cardBar != null) cardBar.OnTurretBuiltFromPanel();
        }
        else
        {
            // 失败（能量不足/已是炮塔/头尾）：保持打开，让玩家换一节
            RefreshTints();
        }
    }

    TurretSystem turretSystem;   // 缓存（场景里可能后于本组件存在）

    public void OnHoverEnter(int index) { hoverIndex = index; RefreshTints(); }
    public void OnHoverExit(int index) { if (hoverIndex == index) { hoverIndex = -1; RefreshTints(); } }

    void Update()
    {
        if (!visible || snake == null) return;

        int cur = snake.NodeCount;
        if (cur != lastNodeCount)
        {
            lastNodeCount = cur;
            RebuildNodes();
        }

        // 右键取消
        if (Input.GetMouseButtonDown(1))
        {
            Hide();
            if (cardBar != null) cardBar.OnTurretBuildCancelled();
        }
    }

    void OnEnable() { lastNodeCount = -1; }
}

/// <summary>轻量悬停检测：鼠标进出某一节时通知面板。</summary>
public class SegHover : MonoBehaviour,
    UnityEngine.EventSystems.IPointerEnterHandler,
    UnityEngine.EventSystems.IPointerExitHandler
{
    public TurretBuildPanel panel;
    public int index;

    public void OnPointerEnter(UnityEngine.EventSystems.PointerEventData e)
    {
        if (panel != null) panel.OnHoverEnter(index);
    }

    public void OnPointerExit(UnityEngine.EventSystems.PointerEventData e)
    {
        if (panel != null) panel.OnHoverExit(index);
    }
}
