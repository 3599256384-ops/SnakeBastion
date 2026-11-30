using UnityEngine;

/* =====================================================================
 * 关卡进度 GameProgress（静态类）
 * ---------------------------------------------------------------------
 * 记录"玩家打到哪了"，以及"这次要玩哪一关"。
 *
 * 【为什么用 PlayerPrefs 而不是存文件】
 *   本项目只在"通关了第几关"这种小数据上需要持久化，
 *   PlayerPrefs 是 Unity 内置的键值存储，零依赖、跨平台、几行代码搞定 ✓
 *   存大存档（几十 MB）才需要自己写 JSON/二进制文件。
 *
 * 【为什么"当前选中关卡"存在静态变量而不是 PlayerPrefs】
 *   它只是"从选关界面传到游戏场景"的临时数据，
 *   游戏重启后应该回到选关界面、而不是自动进上一关。
 *   所以用静态变量（跨场景保留、重启清空）✓
 *   —— 这正是 SceneManager.LoadScene 之后数据传递的标准做法之一。
 * ===================================================================== */
public static class GameProgress
{
    // PlayerPrefs 的键名前缀：避免和别的项目/系统键冲突
    const string ClearedKeyPrefix = "SnakeBastion.Cleared.Level.";

    // —— 运行时（跨场景，重启清空）——

    /// <summary>本次要玩的关卡。选关界面设置，游戏场景读取。</summary>
    public static LevelConfig CurrentLevel { get; set; }

    /// <summary>
    /// 标记某关已通关（写入 PlayerPrefs）。
    /// 关卡用 order（序号）当键，而不是资产名 —— 资产改名不影响进度 ✓
    /// </summary>
    public static void MarkCleared(LevelConfig level)
    {
        if (level == null) return;
        PlayerPrefs.SetInt(ClearedKeyPrefix + level.order, 1);
        PlayerPrefs.Save();
    }

    /// <summary>某关是否已通关。</summary>
    public static bool IsCleared(LevelConfig level)
    {
        if (level == null) return false;
        return PlayerPrefs.GetInt(ClearedKeyPrefix + level.order, 0) == 1;
    }

    /// <summary>
    /// 某关是否已解锁。
    /// 规则：第 1 关永远解锁；后面的关卡要满足它自己的 requirePreviousCleared。
    /// 【为什么这是"每关自己的设定"而不是全局规则】
    ///   以后想加"隐藏关"或"直接从第 5 关开始试玩"时，改那一关的勾选即可，
    ///   不用动这里的代码 ✓
    /// </summary>
    public static bool IsUnlocked(LevelConfig level, LevelConfig previous)
    {
        if (level == null) return false;
        if (!level.requirePreviousCleared) return true;
        return IsCleared(previous);
    }

    /// <summary>清空所有进度（调试用，也可以在设置里加"重置进度"按钮）。</summary>
    public static void ResetAll()
    {
        foreach (var level in Resources.FindObjectsOfTypeAll<LevelConfig>())
        {
            if (level != null) PlayerPrefs.DeleteKey(ClearedKeyPrefix + level.order);
        }
        PlayerPrefs.Save();
    }
}
