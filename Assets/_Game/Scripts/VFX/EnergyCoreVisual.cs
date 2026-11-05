using UnityEngine;

/* =====================================================================
 * 能量核心视觉 EnergyCoreVisual
 * ---------------------------------------------------------------------
 * 挂在基地中心那个"发光球体"上，负责三件事：
 *   1. 缓慢自转（让"能量在流动"的观感更强）
 *   2. 上下浮动（轻微的呼吸感，不是死板的悬空）
 *   3. 受击时把 shader 的 _HitFlash 拉起来（配合 CoreManager 的闪红）
 *
 * 【为什么不把旋转/浮动写在 CoreManager 里】
 *   职责分离：CoreManager 管"核心血量/基地格子/游戏规则"，
 *   这个脚本只管"那个球看起来怎么动"。
 *   以后换视觉（比如换成粒子），只要删掉这个脚本，不影响游戏逻辑 ✓
 *
 * 【为什么用 MaterialPropertyBlock 而不是 material.SetFloat】
 *   直接改 material 会**复制一份材质实例**，破坏 SRP Batcher 合批，
 *   而且每次 Play 都会多一份材质（内存泄漏的常见来源）✗
 *   MaterialPropertyBlock 只是"覆盖某次绘制的属性"，不复制材质 ✓
 * ===================================================================== */
public class EnergyCoreVisual : MonoBehaviour
{
    [Header("自转")]
    [SerializeField] float spinSpeed = 25f;          // 每秒旋转角度
    [SerializeField] Vector3 spinAxis = Vector3.up;  // 旋转轴

    [Header("浮动")]
    [SerializeField] float bobAmplitude = 0.12f;     // 上下浮动幅度（世界单位）
    [SerializeField] float bobSpeed = 0.8f;          // 浮动速度（每秒循环次数）
    [SerializeField] float baseHeight = 0.9f;        // 基准高度（离地）

    [Header("受击闪红")]
    // 闪红持续时间：和 CoreManager.hitFlashDuration 保持一致即可
    [SerializeField] float flashDuration = 0.15f;
    [SerializeField] float flashFadeSpeed = 6f;      // 褪色速度（越大越快）

    // shader 属性 ID（缓存，避免每帧字符串查找）
    static readonly int HitFlashId = Shader.PropertyToID("_HitFlash");

    Renderer[] renderers;
    MaterialPropertyBlock mpb;

    float currentFlash;   // 当前闪红强度 0~1
    Vector3 originPos;    // 初始位置（浮动以此为基准）

    void Awake()
    {
        // 【必须在 Awake 里收集】因为 CoreManager 可能在 Start 里就会触发闪红，
        // 而 Start 的执行顺序不确定 —— 用 Awake 保证"我一定比 Start 先准备好" ✓
        renderers = GetComponentsInChildren<Renderer>();
        mpb = new MaterialPropertyBlock();

        originPos = transform.position;
        originPos.y = baseHeight;
        transform.position = originPos;
    }

    void Update()
    {
        // ① 自转
        transform.Rotate(spinAxis.normalized, spinSpeed * Time.deltaTime, Space.Self);

        // ② 上下浮动（从基准高度算，不累加，避免漂移）
        float bob = Mathf.Sin(Time.time * bobSpeed * Mathf.PI * 2f) * bobAmplitude;
        transform.position = new Vector3(originPos.x, originPos.y + bob, originPos.z);

        // ③ 闪红衰减
        if (currentFlash > 0f)
        {
            currentFlash = Mathf.Max(0f, currentFlash - Time.deltaTime * flashFadeSpeed);
            ApplyFlash();
        }
    }

    /// <summary>
    /// 触发一次闪红。由 CoreManager 在核心受击时调用。
    /// </summary>
    public void TriggerFlash()
    {
        currentFlash = 1f;
        ApplyFlash();
    }

    /// <summary>把当前的闪红强度写进所有渲染器。</summary>
    void ApplyFlash()
    {
        if (renderers == null || mpb == null) return;

        mpb.Clear();
        mpb.SetFloat(HitFlashId, currentFlash);

        for (int i = 0; i < renderers.Length; i++)
        {
            if (renderers[i] != null) renderers[i].SetPropertyBlock(mpb);
        }
    }

    /// <summary>
    /// 供 CoreManager 查询：这个视觉是否已经准备好（Awake 跑过了）。
    /// 避免"核心第一次挨打时 renderers 还是 null"的边界情况。
    /// </summary>
    public bool IsReady => renderers != null && renderers.Length > 0;
}
