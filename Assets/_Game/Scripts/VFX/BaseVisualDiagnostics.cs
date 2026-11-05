using UnityEngine;

/* =====================================================================
 * 基地视觉诊断 BaseVisualDiagnostics
 * ---------------------------------------------------------------------
 * 用途：Play 时把光晕 / 粒子的真实状态打印到 Console，用来定位
 *       "明明生成了却看不见" 这类问题。
 *
 * 【为什么需要这个】
 *   在编辑器里看场景文件、看 Inspector 都不准 ——
 *   很多值是在运行时才计算出来的（比如 Quad 的尺寸、粒子的世界位置）。
 *   而且"看不见"的原因有很多种：
 *     · 位置不对（飞到高空 / 埋在地里）
 *     · 尺寸不对（太小 / 是 0）
 *     · 材质不对（贴图丢了 / 混合模式错）
 *     · 被别的物体挡住
 *   只有把真实数值打出来，才能判断是哪一种 ✗
 *
 * 【怎么用】Play 后看 Console，会打印一大段诊断信息。
 * ===================================================================== */
public class BaseVisualDiagnostics : MonoBehaviour
{
    [SerializeField] bool logOnStart = true;
    [SerializeField] float logInterval = 5f;   // 每隔几秒重复打印一次（0 = 只打印一次）

    float timer;

    void Start()
    {
        if (logOnStart) Dump();
    }

    void Update()
    {
        if (logInterval <= 0f) return;

        timer += Time.deltaTime;
        if (timer < logInterval) return;
        timer = 0f;
        Dump();
    }

    void Dump()
    {
        Debug.Log("========== 基地视觉诊断 ==========");

        DumpRenderer("BaseGroundGlow/GlowQuad");
        DumpParticles("BaseEnergyParticles/EnergyParticles");

        Debug.Log("==================================");
    }

    /// <summary>打印一个渲染器的位置、尺寸、材质信息。</summary>
    void DumpRenderer(string pathHint)
    {
        // 按名字找（不用路径，因为层级可能变）
        string name = pathHint.Contains("/") ? pathHint.Split('/')[1] : pathHint;

        GameObject go = GameObject.Find(name);
        if (go == null)
        {
            Debug.LogWarning($"  [{name}] ✗ 场景里找不到这个物体");
            return;
        }

        Transform t = go.transform;
        Debug.Log($"  [{name}]\n" +
                  $"    激活：{go.activeInHierarchy}\n" +
                  $"    世界位置：{t.position}\n" +
                  $"    世界缩放：{t.lossyScale}\n" +
                  $"    旋转：{t.eulerAngles}");

        Renderer r = go.GetComponent<Renderer>();
        if (r == null)
        {
            Debug.LogWarning($"    ✗ 没有 Renderer");
            return;
        }

        Debug.Log($"    可见：{r.isVisible}\n" +
                  $"    包围盒中心：{r.bounds.center}\n" +
                  $"    包围盒尺寸：{r.bounds.size}");

        Material mat = r.sharedMaterial;
        if (mat == null)
        {
            Debug.LogWarning($"    ✗ 材质是 null");
            return;
        }

        Texture mainTex = mat.HasProperty("_MainTex") ? mat.GetTexture("_MainTex") : null;
        Color col = mat.HasProperty("_Color") ? mat.GetColor("_Color") : Color.magenta;

        Debug.Log($"    材质：{mat.name}（shader: {mat.shader?.name}）\n" +
                  $"    _MainTex：{(mainTex != null ? mainTex.name : "null")}\n" +
                  $"    _Color：{col}\n" +
                  $"    renderQueue：{mat.renderQueue}");
    }

    /// <summary>打印粒子系统的关键参数。</summary>
    void DumpParticles(string pathHint)
    {
        string name = pathHint.Contains("/") ? pathHint.Split('/')[1] : pathHint;

        GameObject go = GameObject.Find(name);
        if (go == null)
        {
            Debug.LogWarning($"  [{name}] ✗ 场景里找不到这个物体");
            return;
        }

        ParticleSystem ps = go.GetComponent<ParticleSystem>();
        if (ps == null)
        {
            Debug.LogWarning($"  [{name}] ✗ 没有 ParticleSystem 组件");
            return;
        }

        var main = ps.main;
        var emission = ps.emission;

        Debug.Log($"  [{name}]\n" +
                  $"    激活：{go.activeInHierarchy}\n" +
                  $"    世界位置：{go.transform.position}\n" +
                  $"    正在播放：{ps.isPlaying}\n" +
                  $"    当前粒子数：{ps.particleCount}\n" +
                  $"    rateOverTime：{emission.rateOverTime.constant}\n" +
                  $"    startSize：{main.startSize.constantMin}~{main.startSize.constantMax}\n" +
                  $"    startSpeed：{main.startSpeed.constantMin}~{main.startSpeed.constantMax}\n" +
                  $"    startLifetime：{main.startLifetime.constantMin}~{main.startLifetime.constantMax}\n" +
                  $"    simulationSpace：{main.simulationSpace}");

        ParticleSystemRenderer pr = go.GetComponent<ParticleSystemRenderer>();
        if (pr != null)
        {
            Material pm = pr.sharedMaterial;
            Debug.Log($"    渲染器材质：{(pm != null ? pm.name : "null")}\n" +
                      $"    渲染模式：{pr.renderMode}\n" +
                      $"    材质贴图：{(pm != null && pm.HasProperty("_MainTex") ? (pm.GetTexture("_MainTex")?.name ?? "null") : "无")}");
        }
    }
}
