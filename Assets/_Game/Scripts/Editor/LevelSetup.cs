using UnityEngine;
using UnityEditor;
using System.Collections.Generic;

/* =====================================================================
 * 关卡资产生成 LevelSetup（编辑器专用）
 * ---------------------------------------------------------------------
 * 一键生成 2 个关卡资产（Level_01 / Level_02）到 Assets/_Game/Levels/。
 *
 * 【为什么用脚本生成而不是手动右键 Create】
 *   ① 每关的波次配置要一个个填，手动填很累、也容易填错
 *   ② 脚本里写清楚"第2关比第1关难在哪"，比藏在资产里更直观
 *   ③ 想重新调数值，改这个脚本重跑即可（幂等：先删旧的）
 *
 * 【两关的难度差异（玩家要求：只改敌人质量和数量）】
 *   第 1 关：3 波，共 46 敌。以普通兵为主，破坏者少量混入。
 *            目标：让玩家熟悉操控、能量、炮塔。
 *   第 2 关：3 波，共 78 敌。数量增加 + 破坏者比例提高。
 *            目标：迫使玩家认真布置炮塔、利用冲刺。
 *
 *   关卡能力（冲刺/炮塔）两关都有，不做限制 —— 这是玩家明确要求的。
 * ===================================================================== */
public static class LevelSetup
{
    const string MenuRoot = "SnakeBastion/";
    const string LevelDir = "Assets/_Game/Levels";

    [MenuItem(MenuRoot + "48. 生成关卡资产（第 1、2 关）", false, 48)]
    public static void CreateLevels()
    {
        if (Application.isPlaying)
        {
            Debug.LogWarning("【关卡】请先退出 Play 模式。");
            return;
        }

        EnsureFolder();

        // ---- 第 1 关 ----
        var lv1 = CreateOrUpdate("Level_01", level =>
        {
            level.levelName = "第 1 关";
            level.description = "熟悉蛇的操控与炮塔建造";
            level.order = 1;
            level.requirePreviousCleared = false;
            level.prepTime = 25f;      // 第一关给足时间熟悉

            level.waves = new List<WaveConfig>
            {
                // 第 1 波：纯普通兵，数量少，让玩家上手
                new WaveConfig {
                    count = 10, spawnInterval = 2.2f, delayAfter = 16f,
                    archetypeIndex = 0, mixArchetypeIndex = 0, mixChance = 0f,
                },
                // 第 2 波：数量增加，开始混入少量破坏者（20%）
                new WaveConfig {
                    count = 15, spawnInterval = 1.8f, delayAfter = 15f,
                    archetypeIndex = 0, mixArchetypeIndex = 1, mixChance = 0.2f,
                },
                // 第 3 波：数量最多，破坏者 30%
                new WaveConfig {
                    count = 21, spawnInterval = 1.5f, delayAfter = 12f,
                    archetypeIndex = 0, mixArchetypeIndex = 1, mixChance = 0.3f,
                },
            };
        });

        // ---- 第 2 关 ----
        var lv2 = CreateOrUpdate("Level_02", level =>
        {
            level.levelName = "第 2 关";
            level.description = "敌潮更密，破坏者也更多";
            level.order = 2;
            level.requirePreviousCleared = true;   // 要打完第 1 关才解锁
            level.prepTime = 20f;

            level.waves = new List<WaveConfig>
            {
                // 第 1 波：起点就比 第1关 的第1波 多（16 vs 10），密度也更高
                new WaveConfig {
                    count = 16, spawnInterval = 1.8f, delayAfter = 15f,
                    archetypeIndex = 0, mixArchetypeIndex = 1, mixChance = 0.2f,
                },
                // 第 2 波：破坏者比例提到 40%
                new WaveConfig {
                    count = 26, spawnInterval = 1.4f, delayAfter = 14f,
                    archetypeIndex = 0, mixArchetypeIndex = 1, mixChance = 0.4f,
                },
                // 第 3 波：破坏者占一半，压力最大
                new WaveConfig {
                    count = 36, spawnInterval = 1.1f, delayAfter = 12f,
                    archetypeIndex = 0, mixArchetypeIndex = 1, mixChance = 0.5f,
                },
            };
        });

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        Debug.Log($"【关卡】生成完成 ✓\n" +
                  $"  · {LevelDir}/Level_01.asset — {lv1.levelName}，{lv1.WaveCount} 波 / 共 {lv1.TotalEnemies} 敌\n" +
                  $"  · {LevelDir}/Level_02.asset — {lv2.levelName}，{lv2.WaveCount} 波 / 共 {lv2.TotalEnemies} 敌\n" +
                  "难度差异：数量 ↑ + 破坏者比例 ↑（冲刺/炮塔两关都有）\n" +
                  "后面加第 3 关时，复制 CreateOrUpdate 的那一段改数值即可。");
    }

    /// <summary>清空所有关卡进度（测试解锁流程用）。</summary>
    [MenuItem(MenuRoot + "49. 清空关卡进度（测试解锁）", false, 49)]
    public static void ResetProgress()
    {
        GameProgress.ResetAll();
        Debug.Log("【关卡】已清空所有通关记录 —— 第 2 关会重新变成未解锁状态。");
    }

    static void EnsureFolder()
    {
        if (!AssetDatabase.IsValidFolder(LevelDir))
        {
            AssetDatabase.CreateFolder("Assets/_Game", "Levels");
        }
    }

    /// <summary>
    /// 创建或更新一个关卡资产（幂等）。
    /// 【为什么用 Action 传配置】这样每关的数值写在调用处，read 起来是连续的；
    ///   不用先 Create 再逐个字段赋值。
    /// </summary>
    static LevelConfig CreateOrUpdate(string fileName, System.Action<LevelConfig> configure)
    {
        string path = $"{LevelDir}/{fileName}.asset";
        LevelConfig level = AssetDatabase.LoadAssetAtPath<LevelConfig>(path);

        if (level == null)
        {
            level = ScriptableObject.CreateInstance<LevelConfig>();
            AssetDatabase.CreateAsset(level, path);
        }

        configure(level);
        EditorUtility.SetDirty(level);
        return level;
    }
}
