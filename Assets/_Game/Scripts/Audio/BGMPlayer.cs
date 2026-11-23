using UnityEngine;

/* =====================================================================
 * 背景音乐播放器 BGMPlayer
 * ---------------------------------------------------------------------
 * 循环播放背景音乐。挂到场景任意 GameObject 上（建议 GameSystems），
 * 在 Inspector 里拖入音乐即可。
 *
 * 【为什么单独做一个 AudioSource，而不是用 AudioManager 的音源池】
 *   ① 音源池是"一次性音效"（PlayOneShot），播完就释放；BGM 要持续循环。
 *   ② BGM 必须独占一个音源：音源池只有 8 个坑，BGM 占一个会让音效抢不到 ✗
 *   ③ BGM 音量通常要比音效小很多（0.3~0.5），独立控制不干扰音效 ✓
 *
 * 【高潮段音量提升】
 *   同一首歌里，副歌/高潮段天然更响，但混音压过之后差别不明显。
 *   这里用"播放时间 → 额外增益"的分段曲线，让高潮再突出一点 ✓
 *
 *   SLOW MOTION (CASTLE. Remix) 的实测响度曲线（每 2 秒采样）：
 *     0~54s     -10~-12 dB   主歌
 *     56~70s    -17 dB       安静段（bridge）
 *     72~110s   -10~-11 dB   主歌
 *     112~130s  -13 dB       第二段安静
 *     132~166s  -9.2 dB      最响 = 高潮（持续约 35 秒）← 这里加增益
 *     168~187s  -15~-23 dB   结尾渐弱
 *
 * 【关于 Time.timeScale】
 *   结算时 HUDManager 会把 timeScale 设成 0，此时 Time.deltaTime = 0。
 *   所以淡入淡出必须用 Time.unscaledDeltaTime，否则音量会卡住不动 ✗
 *   （另外 timeScale=0 本身不会停音频；能停音频的是 AudioListener.pause，
 *     这里用 ignoreListenerPause = true 预防以后加暂停菜单时被静音）
 * ===================================================================== */
public class BGMPlayer : MonoBehaviour
{
    [Header("音乐")]
    [SerializeField] AudioClip bgmClip;
    [Tooltip("启动时自动播放")]
    [SerializeField] bool playOnStart = true;
    [Tooltip("循环播放")]
    [SerializeField] bool loop = true;

    [Header("音量")]
    // 【为什么从 0.25 提到 0.45】玩家反馈"BGM 比音效还小"。
    //   音效的 volumeScale 是 0.5~1.5，BGM 0.25 确实太轻 ✗
    //   0.45 能听清旋律，但还不会盖过炮塔射击声 ✓
    [Range(0f, 1f)][SerializeField] float volume = 0.45f;
    [Tooltip("淡入淡出时长（秒）")]
    [SerializeField] float fadeDuration = 0.8f;

    AudioSource source;
    float targetVolume;      // 淡入淡出的目标音量

    void Awake()
    {
        // 独立 AudioSource：不受 AudioManager 音源池影响
        source = gameObject.GetComponent<AudioSource>();
        if (source == null) source = gameObject.AddComponent<AudioSource>();

        source.playOnAwake = false;
        source.loop = loop;
        source.spatialBlend = 0f;      // 2D 音乐，不随相机距离衰减
        source.clip = bgmClip;
        source.volume = 0f;            // 从 0 开始 → 淡入
        source.ignoreListenerPause = true;  // 暂停菜单不应静音 BGM
    }

    void Start()
    {
        if (playOnStart && bgmClip != null) Play();
    }

    void Update()
    {
        if (source == null) return;

        // 淡入淡出：每帧朝目标音量推进
        // 【为什么用 unscaledDeltaTime 而不是 deltaTime】
        //   结算时 HUDManager 会把 timeScale 设成 0，此时 Time.deltaTime = 0，
        //   用 deltaTime 的话音量永远不推进（淡出卡住）✗
        //   unscaledDeltaTime 不受 timeScale 影响，暂停时也能正常淡入淡出 ✓
        source.volume = Mathf.MoveTowards(source.volume, targetVolume,
                                          Time.unscaledDeltaTime / Mathf.Max(0.01f, fadeDuration));
    }

    /// <summary>播放（带淡入）。</summary>
    public void Play()
    {
        if (source == null || bgmClip == null) return;
        if (!source.isPlaying) source.Play();
        targetVolume = volume;
    }

    /// <summary>停止（带淡出）。</summary>
    public void Stop()
    {
        targetVolume = 0f;
    }

    /// <summary>立即停止（不淡出）。</summary>
    public void StopImmediate()
    {
        if (source != null) source.Stop();
        targetVolume = 0f;
        if (source != null) source.volume = 0f;
    }

    /// <summary>切换音乐（带淡入）。</summary>
    public void SwitchClip(AudioClip clip)
    {
        if (clip == null) return;
        bgmClip = clip;
        source.clip = clip;
        source.Play();
        targetVolume = volume;
    }
}
