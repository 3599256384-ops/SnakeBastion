using System.Collections.Generic;
using UnityEngine;

/* =====================================================================
 * 关卡配置 LevelConfig（ScriptableObject）
 * ---------------------------------------------------------------------
 * 每一关就是一份配置资产，放在 Assets/_Game/Levels/ 下。
 * 主菜单/选关界面读它的名字、描述、波次；进入游戏后 WaveManager 套用它的数据。
 *
 * 【为什么用 ScriptableObject 而不是塞在 WaveManager 的 Inspector 里】
 *   ① 一关一份文件 → 增删关卡 = 增删文件，互不干扰
 *   ② 多个场景可共用同一份数据（以后真做多地图时也适用）
 *   ③ 可以在 Project 里直接看到"我有几关"，一目了然 ✓
 *   ④ 改关卡不用动场景，也就不会把 Main.unity 搞得越来越乱
 *
 * 【为什么定义自己的波次结构，而不是复用 WaveManager.WaveConfig】
 *   WaveConfig 是"运行时给 WaveManager 用"的类型。关卡配置是"设计数据"，
 *   两者职责不同 —— 但字段几乎一样，所以这里直接复用 WaveConfig，
 *   避免维护两套容易不同步的结构 ✓
 * ===================================================================== */
[CreateAssetMenu(fileName = "Level_01", menuName = "SnakeBastion/关卡配置", order = 1)]
public class LevelConfig : ScriptableObject
{
    [Header("基本信息")]
    [Tooltip("关卡名（显示在选关界面上）")]
    public string levelName = "第 1 关";

    [Tooltip("一句话描述（显示在卡片下方）")]
    public string description = "熟悉蛇的操控与炮塔建造";

    [Tooltip("关卡序号（1 开始，用于排序）")]
    public int order = 1;

    [Header("解锁")]
    [Tooltip("是否需要通关前一关才解锁")]
    public bool requirePreviousCleared = false;

    // 【关卡差异只体现在"敌人质量和数量"上】（玩家要求）
    //   冲刺、炮塔这些能力每一关都有，不做开关 —— 所以这里不再有 allowDash/allowTurret。
    //   以后想在特定关卡限制某些能力（或反过来给新技能），
    //   再加回类似的开关字段即可；现在先不预留，避免"看着能配但实际没用"的误导 ✗

    [Header("波次")]
    [Tooltip("备战期长度（秒）")]
    public float prepTime = 20f;

    [Tooltip("本关的波次列表")]
    public List<WaveConfig> waves = new List<WaveConfig>
    {
        new WaveConfig { count = 10, spawnInterval = 2f, delayAfter = 15f },
        new WaveConfig { count = 16, spawnInterval = 1.5f, delayAfter = 13f },
        new WaveConfig { count = 20, spawnInterval = 1.2f, delayAfter = 12f },
    };

    /// <summary>波次数量（UI 显示"共 N 波"用）。</summary>
    public int WaveCount => waves != null ? waves.Count : 0;

    /// <summary>总敌人数（UI 显示难度参考）。</summary>
    public int TotalEnemies
    {
        get
        {
            if (waves == null) return 0;
            int sum = 0;
            for (int i = 0; i < waves.Count; i++)
            {
                if (waves[i] != null) sum += waves[i].count;
            }
            return sum;
        }
    }
}
