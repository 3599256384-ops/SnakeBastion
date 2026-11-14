using UnityEngine;

/* =====================================================================
 * 地面材质控制器 GridGroundController
 * ---------------------------------------------------------------------
 * 职责：把"地图尺寸"告诉地面 shader，让 shader 能算边缘淡出。
 *
 * 【为什么需要这个脚本】
 *   shader 里要画"边缘柔和淡出"，就必须知道"地图边界在哪"。
 *   但 shader 不知道游戏逻辑（它只看到一个被拉伸的 Plane），
 *   所以必须由脚本每帧/每次尺寸变化时把 _MapHalfSize 写进去。
 *
 * 【为什么不在 shader 里硬编码 59】
 *   地图尺寸是会变的（29 → 59 已经改过一次，以后可能还会改）。
 *   硬编码意味着"改地图尺寸必须记得改 shader"，迟早会漏 ✗
 *   用脚本自动同步，改 GridManager 的尺寸就够了 ✓
 * ===================================================================== */
[ExecuteAlways]
public class GridGroundController : MonoBehaviour
{
    [Header("依赖")]
    [SerializeField] GridManager grid;              // 读地图尺寸（留空自动找）
    [SerializeField] Renderer groundRenderer;       // 地面物体的渲染器（留空自动找自己）

    [Header("贴图")]
    // 地面贴图的平铺密度：数值越大，泥土纹理看起来越"细碎"
    // 59×59 的地图建议 2~4；调太小会糊、太大像噪点
    [SerializeField] float textureTiling = 3f;
    // 贴图强度：0 = 纯色，1 = 完整细节
    [Range(0f, 1f)][SerializeField] float textureStrength = 1f;

    [Header("法线贴图")]
    // 法线贴图：让泥土和石头有"凹凸光影"，比单纯提高分辨率更能提升真实感。
    // 留空 = 不用法线（地面是平的）。
    [SerializeField] Texture2D normalTex;
    // 凹凸强度：0 = 平的，1 = 正常，2 = 夸张
    [Range(0f, 2f)][SerializeField] float normalStrength = 1f;

    [Header("粗糙度 / AO")]
    // 粗糙度贴图：控制"哪里更哑光、哪里更亮"。
    //   泥土整体很哑光，所以这张图的作用是让"湿润处/石头表面"有一点点反光差异。
    //   留空 = 全部按完全粗糙处理（无高光）。
    [SerializeField] Texture2D roughnessTex;
    // AO（环境光遮蔽）贴图：让石头的缝隙、凹陷处变暗。
    //   实时光照算不出"这个小缝里有多少光"，AO 是预先烘焙好的，直接乘上去。
    //   留空 = 无 AO（缝隙不变暗）。
    [SerializeField] Texture2D aoTex;
    // AO 强度：0 = 关闭，1 = 完整
    [Range(0f, 1f)][SerializeField] float aoStrength = 1f;

    [Header("格线")]
    // 【设计目标：不亮、不发光、和泥土同色系，但看得出格子】
    //   做法：用"乘法压暗"而不是"叠加亮色"。
    //     · 线 = 地面色 × 这个系数 → 色相完全不变，只是变暗 ✓
    //     · 所以线看起来就是"泥土上的一道阴影缝"，不是"画上去的线" ✓
    //   踩过的坑：
    //     · 用亮白线 (0.9,0.85,0.7) → 发光感、非常突兀 ✗
    //     · 用绿线 (0.55,0.85,0.55) → 色相差太大，割裂 ✗
    [SerializeField] Color lineDarkenFactor = new Color(0.55f, 0.5f, 0.42f, 1f);
    // 线宽：0.012 = 一个格子的 1.2%，1080p 下约 1.5~2 像素（细但看得见）
    [Range(0.001f, 0.1f)][SerializeField] float lineWidth = 0.012f;
    // 压暗强度：0 = 完全不画格线（格子逻辑已取消，玩家要求去掉视觉格线）✓
    //   之前 0.35 是"淡淡的阴影缝"；现在改为 0，地面保持纯 PBR 泥土。
    //   想找回淡淡的格子感，改回 0.2~0.35 即可。
    [Range(0f, 1f)][SerializeField] float lineOpacity = 0f;
    // 柔化宽度：越小线越锐利
    [Range(0.0001f, 0.05f)][SerializeField] float lineSoftness = 0.004f;

    [Header("边缘淡出")]
    // 从地图半径的百分之几开始淡出（0.85 = 85% 处开始）
    [Range(0f, 1f)][SerializeField] float edgeFadeStart = 0.85f;
    [Range(0f, 1f)][SerializeField] float edgeFadeEnd = 1f;
    [SerializeField] Color edgeFadeColor = new Color(0.18f, 0.22f, 0.15f, 1f);

    // shader 属性的哈希（避免每帧用字符串查找）
    static readonly int MapHalfSizeId = Shader.PropertyToID("_MapHalfSize");
    static readonly int TilingId = Shader.PropertyToID("_Tiling");
    static readonly int TextureStrengthId = Shader.PropertyToID("_TextureStrength");
    static readonly int NormalTexId = Shader.PropertyToID("_NormalTex");
    static readonly int NormalStrengthId = Shader.PropertyToID("_NormalStrength");
    static readonly int RoughnessTexId = Shader.PropertyToID("_RoughnessTex");
    static readonly int AOTexId = Shader.PropertyToID("_AOTex");
    static readonly int AOStrengthId = Shader.PropertyToID("_AOStrength");
    static readonly int LineColorId = Shader.PropertyToID("_LineColor");
    static readonly int LineWidthId = Shader.PropertyToID("_LineWidth");
    static readonly int LineOpacityId = Shader.PropertyToID("_LineOpacity");
    static readonly int LineSoftnessId = Shader.PropertyToID("_LineSoftness");
    static readonly int EdgeFadeStartId = Shader.PropertyToID("_EdgeFadeStart");
    static readonly int EdgeFadeEndId = Shader.PropertyToID("_EdgeFadeEnd");
    static readonly int EdgeFadeColorId = Shader.PropertyToID("_EdgeFadeColor");

    MaterialPropertyBlock mpb;   // 用属性块改材质，不复制材质实例（同 SnakeController 的做法）

    void OnEnable()
    {
        Apply();
    }

    void Update()
    {
        // 编辑模式下改参数也能立刻看到效果（不用 Play）
        Apply();
    }

    /// <summary>把当前参数写进材质。</summary>
    public void Apply()
    {
        if (grid == null) grid = FindObjectOfType<GridManager>();
        if (grid == null) return;

        if (groundRenderer == null) groundRenderer = GetComponent<Renderer>();
        if (groundRenderer == null) return;

        if (mpb == null) mpb = new MaterialPropertyBlock();

        // 地图半宽（世界单位）：59 格 × 1 = 59，半宽 29.5
        float halfSize = grid.Width * grid.CellSize * 0.5f;

        groundRenderer.GetPropertyBlock(mpb);
        mpb.SetFloat(MapHalfSizeId, halfSize);
        mpb.SetFloat(TilingId, textureTiling);
        mpb.SetFloat(TextureStrengthId, textureStrength);

        // 法线贴图：没配就不传（shader 会退回"平的"效果）
        if (normalTex != null)
        {
            mpb.SetTexture(NormalTexId, normalTex);
            mpb.SetFloat(NormalStrengthId, normalStrength);
        }
        else
        {
            mpb.SetFloat(NormalStrengthId, 0f);
        }

        // 粗糙度贴图：没配就不传（shader 默认按"完全粗糙"处理，无高光）
        if (roughnessTex != null)
        {
            mpb.SetTexture(RoughnessTexId, roughnessTex);
        }

        // AO 贴图：没配就不传（shader 默认 ao = 1，即无遮蔽）
        if (aoTex != null)
        {
            mpb.SetTexture(AOTexId, aoTex);
            mpb.SetFloat(AOStrengthId, aoStrength);
        }
        else
        {
            mpb.SetFloat(AOStrengthId, 0f);
        }

        mpb.SetColor(LineColorId, lineDarkenFactor);
        mpb.SetFloat(LineWidthId, lineWidth);
        mpb.SetFloat(LineOpacityId, lineOpacity);
        mpb.SetFloat(LineSoftnessId, lineSoftness);
        mpb.SetFloat(EdgeFadeStartId, edgeFadeStart);
        mpb.SetFloat(EdgeFadeEndId, edgeFadeEnd);
        mpb.SetColor(EdgeFadeColorId, edgeFadeColor);
        groundRenderer.SetPropertyBlock(mpb);
    }
}
