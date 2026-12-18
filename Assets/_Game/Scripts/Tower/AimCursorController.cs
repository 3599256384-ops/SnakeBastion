using UnityEngine;
using UnityEngine.EventSystems;

/* =====================================================================
 * 鼠标光标管理 AimCursorController
 * ---------------------------------------------------------------------
 * 根据"当前该用什么光标"自动切换系统光标：
 *   · 有炮塔 + 鼠标不在 UI 上 → 瞄准光标（准星）
 *   · 没有炮塔 / 鼠标在 UI 上（比如卡片栏）→ 普通光标
 *
 * 【为什么做成独立组件而不是塞进 TurretSystem】
 *   光标是"输入反馈"，和"炮塔怎么开火"是两件事。
 *   独立组件的另一个好处：以后做"建造模式也用瞄准光标"，
 *   只要改这里的判断条件，不用碰炮塔逻辑 ✓
 *
 * 【为什么"鼠标在 UI 上"要恢复普通光标】（玩家明确要求）
 *   玩家把鼠标移到炮塔卡片上时，是在"选卡"，不是在射击。
 *   这时候显示准星会让人误以为"现在点下去会开火" ✗
 *   用普通光标才符合"我在操作界面"的心理预期 ✓
 *
 * 【准星贴图怎么来】
 *   程序化生成 —— 画一个圆环 + 中心点，32×32。
 *   不用外部图片的原因：零资源依赖，且颜色/粗细可调（见 BuildCrosshair）✓
 * ===================================================================== */
public class AimCursorController : MonoBehaviour
{
    [Header("依赖")]
    [SerializeField] SnakeController snake;   // 读"有没有炮塔"
    [SerializeField] TurretSystem turrets;    // 读"现在能不能开火"

    [Header("外观")]
    [SerializeField] Color crosshairColor = new Color(1f, 0.35f, 0.2f, 0.9f);  // 橙红准星
    [SerializeField] int crosshairSize = 32;
    [SerializeField] float crosshairThickness = 2f;

    // 运行时
    Texture2D crosshairTex;
    bool showingCrosshair;

    void Start()
    {
        if (snake == null) snake = FindObjectOfType<SnakeController>();
        if (turrets == null) turrets = FindObjectOfType<TurretSystem>();

        crosshairTex = BuildCrosshair();
        // 准星的中心点要对准鼠标实际位置（hotspot = 贴图中心）
        Cursor.SetCursor(null, Vector2.zero, CursorMode.Auto);
    }

    void Update()
    {
        bool wantCrosshair = ShouldShowCrosshair();

        if (wantCrosshair == showingCrosshair) return;   // 状态没变：不重复调用（SetCursor 有开销）
        showingCrosshair = wantCrosshair;

        if (wantCrosshair)
        {
            Vector2 hot = new Vector2(crosshairSize * 0.5f, crosshairSize * 0.5f);
            Cursor.SetCursor(crosshairTex, hot, CursorMode.Auto);
        }
        else
        {
            // null = 恢复系统默认光标
            Cursor.SetCursor(null, Vector2.zero, CursorMode.Auto);
        }
    }

    void OnDisable()
    {
        // 【为什么必须要这一句】组件被禁用/对象被销毁时如果不恢复，
        //   光标会一直停在准星上，退出游戏后才恢复 —— 那是很糟的体验 ✗
        Cursor.SetCursor(null, Vector2.zero, CursorMode.Auto);
        showingCrosshair = false;
    }

    /// <summary>
    /// 当前应该显示准星吗？
    ///
    /// 【只有"瞄准状态"才显示准星】（玩家明确要求）
    ///   瞄准状态 = 按住 Shift 驻守，进入炮塔第一视角手动瞄准。
    ///   其余时候（第三人称、移动中、自动锁敌）都是普通光标：
    ///     · 移动时炮塔自动打，玩家不需要瞄 → 准星反而误导"我要自己开火"
    ///     · 鼠标在 UI 上时是在选卡片 → 必须普通光标
    ///   所以这里统一由 TurretSystem.IsFirstPersonView 决定，
    ///   和"能不能开火"的判断分开（自动锁敌也会开火，但不该显示准星）。
    /// </summary>
    bool ShouldShowCrosshair()
    {
        if (turrets == null) return false;

        // 【第一视角下不再设置系统准星】
        //   第一视角已经改成 FPS 式：鼠标被锁定隐藏，
        //   准星由 TurretFirstPersonCamera 在屏幕中心自己画（OnGUI）。
        //   如果这里再 SetCursor，会和锁定/隐藏打架，还会在中心准星旁边多出一个 ✗
        //   所以第一视角下这里什么都不做（返回 false → 恢复系统光标）。
        if (turrets.IsFirstPersonView) return false;

        // 非第一视角（第三人称 / 移动中自动锁敌）→ 一律普通光标
        // 【为什么不再看 CanShoot】
        //   移动时自动锁敌也会开火，但玩家没在瞄准；
        //   显示准星会误导"我要自己打"，所以只要不是瞄准状态就用普通箭头 ✓
        return false;
    }

    /// <summary>
    /// 鼠标是否在可交互的 UI 上（按钮、卡片等）。
    /// 【为什么用这个而不是 EventSystem.IsPointerOverGameObject】
    ///   后者对"纯显示"的 HUD（血条、能量条）也会返回 true，
    ///   导致鼠标移到 HUD 上时光标变回箭头 —— 那是玩家反馈过的问题 ✗
    ///   这里只认带 Selectable 的可交互元素。
    /// </summary>
    static bool IsPointerOverInteractiveUI()
    {
        var es = EventSystem.current;
        if (es == null) return false;

        var data = new PointerEventData(es);
        data.position = Input.mousePosition;

        var results = new System.Collections.Generic.List<RaycastResult>();
        es.RaycastAll(data, results);

        for (int i = 0; i < results.Count; i++)
        {
            GameObject go = results[i].gameObject;
            if (go == null) continue;

            // 只检查最上层那一个 UI 元素
            if (go.GetComponentInParent<UnityEngine.UI.Selectable>(true) != null)
                return true;
            break;
        }
        return false;
    }

    /// <summary>
    /// 程序化生成准星贴图：一个圆环 + 中心点。
    ///
    /// 【为什么不用十字线】
    ///   十字线在"俯视地面"的视角下容易和网格/地面纹理混在一起；
    ///   圆环 + 中心点辨识度更高，也更像"瞄准镜" ✓
    /// </summary>
    Texture2D BuildCrosshair()
    {
        int size = Mathf.Max(16, crosshairSize);
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = "AimCrosshair",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
        };

        var px = new Color[size * size];
        float half = (size - 1) * 0.5f;
        float outer = half - 1f;                       // 圆环外半径
        float inner = outer - crosshairThickness;      // 圆环内半径
        float dotR = 1.8f;                             // 中心点半径

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = x - half;
                float dy = y - half;
                float d = Mathf.Sqrt(dx * dx + dy * dy);

                // 圆环：内外半径之间不透明
                bool onRing = d <= outer && d >= inner;
                // 中心点
                bool onDot = d <= dotR;

                px[y * size + x] = (onRing || onDot) ? crosshairColor : new Color(0, 0, 0, 0);
            }
        }

        tex.SetPixels(px);
        tex.Apply();
        return tex;
    }
}
