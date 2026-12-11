using UnityEngine;
using UnityEditor;
using UnityEngine.SceneManagement;
using UnityEditor.SceneManagement;

/* =====================================================================
 * 甩尾技能接线 TailWhipSetup（编辑器专用）
 * ---------------------------------------------------------------------
 * 在 Main 场景里把 TailWhipSkill 挂到 GameSystems 上，并串好引用。
 * ===================================================================== */
public static class TailWhipSetup
{
    const string MenuRoot = "SnakeBastion/";
    const string SceneName = "Main";
    const string HostName = "GameSystems";

    [MenuItem(MenuRoot + "56. 接线甩尾技能（Q）", false, 56)]
    public static void Wire()
    {
        if (Application.isPlaying)
        {
            Debug.LogWarning("【甩尾】请先退出 Play 模式。");
            return;
        }

        string active = SceneManager.GetActiveScene().name;
        if (active != SceneName)
        {
            Debug.LogError($"【甩尾】当前场景是「{active}」，请先打开 {SceneName} 场景。");
            return;
        }

        GameObject host = GameObject.Find(HostName);
        if (host == null)
        {
            Debug.LogError($"【甩尾】场景里找不到「{HostName}」。");
            return;
        }

        var skill = host.GetComponent<TailWhipSkill>();
        if (skill == null) skill = Undo.AddComponent<TailWhipSkill>(host);

        // 串引用（走 SerializedObject，编辑器下才会正确标记 dirty）
        var so = new SerializedObject(skill);

        var snakeProp = so.FindProperty("snake");
        if (snakeProp != null && snakeProp.objectReferenceValue == null)
        {
            var snake = Object.FindObjectOfType<SnakeController>();
            if (snake != null) snakeProp.objectReferenceValue = snake;
        }

        var energyProp = so.FindProperty("energy");
        if (energyProp != null && energyProp.objectReferenceValue == null)
        {
            var e = Object.FindObjectOfType<EnergyManager>();
            if (e != null) energyProp.objectReferenceValue = e;
        }

        so.ApplyModifiedProperties();

        // 反向：把 skill 也告诉蛇（让蛇能读到扫摆角度）
        var snakeCtrl = Object.FindObjectOfType<SnakeController>();
        if (snakeCtrl != null)
        {
            var snakeSo = new SerializedObject(snakeCtrl);
            var whipProp = snakeSo.FindProperty("tailWhip");
            if (whipProp != null && whipProp.objectReferenceValue == null)
            {
                whipProp.objectReferenceValue = skill;
                snakeSo.ApplyModifiedProperties();
                EditorUtility.SetDirty(snakeCtrl);
            }
        }

        EditorUtility.SetDirty(skill);
        EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
        Selection.activeObject = host;

        Debug.Log("【甩尾】完成 ✓\n" +
                  "  · 按键：Q\n" +
                  "  · 消耗：5 防守能量\n" +
                  "  · 效果：蛇身扇形扫摆 4 下，每下 1 伤害 + 击飞 2.2 米\n" +
                  "  · 范围：前方 130° 扇形，半径 4.5 格\n" +
                  "  · 视觉：整条蛇叠加偏航角（头 100% → 尾 60% 衰减），像鞭子甩出去\n" +
                  "想调：选中 GameSystems 改 TailWhipSkill 的参数\n" +
                  "⚠️ 记得 Ctrl+S 保存 Main 场景！");
    }
}
