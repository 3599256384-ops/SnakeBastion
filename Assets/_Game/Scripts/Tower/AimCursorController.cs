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
    /// 【为什么直接问 TurretSystem.CanShoot，而不是自己再判断一遍】
    ///   上一版这里自己写了"有炮塔 + 不在 UI 上"的判断，
    ///   TurretSystem 里又写了一遍 —— 两处逻辑一旦不一致，
    ///   就会出现"光标是准星但打不出子弹"或"能打但光标是普通箭头" ✗
    ///   现在两边读同一个属性，**光标形态和能否射击永远一致** ✓
    /// </summary>
    bool ShouldShowCrosshair()
    {
        if (turrets == null) return false;
        return turrets.CanShoot;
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
