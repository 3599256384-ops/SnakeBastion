using System.Collections.Generic;
using UnityEngine;

/* =====================================================================
 * 音效管理器 AudioManager
 * ---------------------------------------------------------------------
 * 职责：游戏里所有音效的统一出口。
 *   1. 用一小组 AudioSource 轮转播放（"音源池"），不每次 new AudioSource
 *   2. 提供一组语义化接口：PlayShoot() / PlayHit() / PlayEnemyDeath() ...
 *      业务代码只关心"发生了什么事"，不关心用哪个 clip、多大音量
 *
 * 【为什么要有这一层，而不是每个脚本各自挂 AudioSource】
 *   - 音量、音频源数量、是否静音都只有一处配置；
 *   - 所有音效集中在一个列表里，策划（你）换音效只改 Inspector，不碰代码；
 *   - 以后加"总音量设置""3D 空间音效"也只改这里。
 *   这个套路叫"服务定位器 / 单例管理器"，是 Unity 项目里最常见的结构之一。
 *
 * 【为什么用轮转池而不是 PlayOneShot 一个 source】
 *   PlayOneShot 可以叠音，但所有声音挤在同一个 AudioSource 上时，
 *   我们无法控制并发数量（连打 30 发子弹会瞬间起 30 个声音，混成一团噪音）。
 *   用 8 个 AudioSource 轮转：超过并发上限时自然"挤掉"最早的那个，
 *   听感上更像"有上限的音效系统"，也避免了音频通道爆掉。
 *
 * 【所有 clip 都允许留空】
 *   配了 clip 就播，没配就静默 —— 所以这个组件可以在没有任何音频资源时直接挂上，
 *   不会报错。这也是我们"先搭框架、后填资源"的开发方式。
 *
 * 【单例写法】
 *   Instance 是静态属性，任何脚本 AudioManager.Play(...) 都能拿到。
 *   找不到实例时返回 null，调用方用 AudioManager.Instance?.PlayXxx() 就能安全跳过
 *   （?. 是空条件运算符：左边为 null 时不执行右边，也不会抛异常）。
 * ===================================================================== */
public class AudioManager : MonoBehaviour
{
    /// <summary>全局单例。场景里没挂 AudioManager 时为 null，调用方需用 ?. 安全调用。</summary>
    public static AudioManager Instance { get; private set; }

    [Header("音效（留空 = 该事件静默）")]
    [Tooltip("炮塔发射")]
    [SerializeField] AudioClip shootClip;
    [Tooltip("子弹命中敌人")]
    [SerializeField] AudioClip hitClip;
    [Tooltip("敌人死亡")]
    [SerializeField] AudioClip enemyDeathClip;
    [Tooltip("敌人啃蛇身")]
    [SerializeField] AudioClip biteClip;
    [Tooltip("敌人啃核心（每口）")]
    [SerializeField] AudioClip coreHitClip;
    [Tooltip("吃能量球")]
    [SerializeField] AudioClip pickupClip;
    [Tooltip("建造炮塔")]
    [SerializeField] AudioClip buildClip;
    [Tooltip("能量不足 / 操作失败")]
    [SerializeField] AudioClip errorClip;
    [Tooltip("蛇撞到障碍（眩晕）")]
    [SerializeField] AudioClip stunClip;
    [Tooltip("W 键冲刺（推进器点火音，播放时提高 pitch 缩短到 ~0.6 秒）")]
    [SerializeField] AudioClip dashClip;
    [Tooltip("胜利")]
    [SerializeField] AudioClip victoryClip;
    [Tooltip("失败")]
    [SerializeField] AudioClip defeatClip;

    [Header("音量（0~1）")]
    [SerializeField] float masterVolume = 0.8f;
    [SerializeField] float sfxVolume = 1f;

    [Header("音源池")]
    // 同时最多能响多少个声音。8 对"打起来"的场面足够，再多会显得吵。
    [SerializeField] int sourcePoolSize = 8;
    // 同一个音效在 minRepeatInterval 秒内重复触发时，第二次会被忽略。
    // 为什么要它：炮塔射速 2 发/秒、8 座塔同时开火 = 每秒 16 次射击音，
    // 不做节流会糊成一片"白噪音"，反而听不清。
    [SerializeField] float minRepeatInterval = 0.03f;

    // —— 运行时 ——
    AudioSource[] pool;              // 复用的音源数组（轮转使用）
    int poolCursor;                  // 当前轮到第几个
    // 每种音效最后一次播放的时间（用 clip 的实例 ID 当键，避免为每种音效单独写字段）
    readonly Dictionary<int, float> lastPlayTime = new Dictionary<int, float>();

    void Awake()
    {
        // 单例：如果场景里已经有别的 AudioManager（比如重载场景时旧实例还没销毁），
        // 后出现的这个就销毁自己，保证全局只有一份。
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;

        BuildPool();
    }

    void OnDestroy()
    {
        // 退出/重载时把静态引用清掉，否则下次进场景时 Instance 会指向已销毁的对象
        if (Instance == this) Instance = null;
    }

    /// <summary>创建音源池：一次性建好 N 个 AudioSource，之后轮转复用。</summary>
    void BuildPool()
    {
        int size = Mathf.Max(1, sourcePoolSize);
        pool = new AudioSource[size];

        for (int i = 0; i < size; i++)
        {
            var go = new GameObject($"SFX_{i}");
            go.transform.SetParent(transform, false);

            var src = go.AddComponent<AudioSource>();
            src.playOnAwake = false;   // 关键：否则每个音源一创建就自动播一次
            src.loop = false;
            src.spatialBlend = 0f;     // 0 = 纯 2D 音效（不随镜头远近变化）
            pool[i] = src;
        }
    }

    /// <summary>
    /// 播放一个音效（内部统一入口）。
    /// clip 为 null 直接返回：这就是"留空 = 静默"的实现。
    ///
    /// 【pitch 参数的两种用法】
    ///   · pitchJitter &gt; 0：随机微抖动（默认用法，避免机关枪复读感）
    ///   · pitchJitter &lt; 0：绝对值作为**固定音高**（-1.6 = 固定 pitch 1.6）
    ///     冲刺音就是靠这个把 2.5 秒的推进器音压到 ~0.6 秒 ✓
    /// </summary>
    void Play(AudioClip clip, float volumeScale = 1f, float pitchJitter = 0f)
    {
        if (clip == null || pool == null || pool.Length == 0) return;

        // 节流：同一个音效太密集时跳过（见 minRepeatInterval 注释）
        int key = clip.GetInstanceID();
        float now = Time.unscaledTime; // 用 unscaledTime：结算时 timeScale=0 也要能播"胜利/失败"音
        if (lastPlayTime.TryGetValue(key, out float last) && now - last < minRepeatInterval) return;
        lastPlayTime[key] = now;

        AudioSource src = pool[poolCursor];
        poolCursor = (poolCursor + 1) % pool.Length; // 轮转：用完这一个就换下一个

        // 音高：正数=随机微抖动（同一 clip 连播不复读）；负数=固定音高（如冲刺音压短时长）
        if (pitchJitter < 0f)
            src.pitch = -pitchJitter;
        else
            src.pitch = pitchJitter > 0f ? 1f + Random.Range(-pitchJitter, pitchJitter) : 1f;
        // 音量上限放宽到 2：冲刺音需要比普通音效更响（volumeScale > 1）才能突出，
        //   Clamp01 会把它卡死在 1.0 ✗
        //   【为什么安全】masterVolume / sfxVolume 默认都是 1，其它音效 volumeScale 都 ≤ 1，
        //   所以只有显式写 > 1 的冲刺音会超过 1.0，不会整体爆音 ✓
        src.PlayOneShot(clip, Mathf.Clamp(masterVolume * sfxVolume * volumeScale, 0f, 2f));
    }

    // ===== 对外的语义化接口 =====
    // 业务代码只写 AudioManager.Instance?.PlayShoot()，不关心用哪个 clip。

    /// <summary>炮塔发射。</summary>
    public void PlayShoot() => Play(shootClip, 0.7f, 0.08f);

    /// <summary>子弹命中敌人。</summary>
    public void PlayHit() => Play(hitClip, 0.5f, 0.1f);

    /// <summary>敌人死亡。</summary>
    public void PlayEnemyDeath() => Play(enemyDeathClip, 0.8f, 0.1f);

    /// <summary>敌人啃蛇身。</summary>
    public void PlayBite() => Play(biteClip, 0.6f, 0.12f);

    /// <summary>敌人啃核心。</summary>
    public void PlayCoreHit() => Play(coreHitClip, 0.9f, 0.06f);

    /// <summary>吃能量球。</summary>
    public void PlayPickup() => Play(pickupClip, 0.7f, 0.05f);

    /// <summary>建造炮塔。</summary>
    public void PlayBuild() => Play(buildClip, 0.9f);

    /// <summary>操作失败（能量不足等）。</summary>
    public void PlayError() => Play(errorClip, 0.6f);

    /// <summary>蛇撞到障碍眩晕。</summary>
    public void PlayStun() => Play(stunClip, 0.5f, 0.1f);

    /// <summary>
    /// W 键冲刺。
    /// 【pitch = 1.6】响尾蛇 rattle 原音约 1.4 秒，冲刺 0.6 秒。
    ///   1.4 ÷ 1.6 ≈ 0.9 秒，接近冲刺时长；
    ///   同时音高升高让"咔哒咔哒"更急促，像蛇被激怒后快速摆动尾巴 ✓
    /// 【音量 1.5】冲刺是玩家主动触发的高光时刻，要比普通音效更响才够"爽"。
    ///   （音量上限已放宽到 2，见 Play 方法）✓
    ///   （pitch 传负数表示固定音高，见 Play 方法注释）
    /// </summary>
    public void PlayDash() => Play(dashClip, 1.85f, -1.6f);

    /// <summary>胜利。</summary>
    public void PlayVictory() => Play(victoryClip, 1f);

    /// <summary>失败。</summary>
    public void PlayDefeat() => Play(defeatClip, 1f);
}
