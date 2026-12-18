using UnityEngine;
using UnityEditor;
using UnityEngine.SceneManagement;
using UnityEditor.SceneManagement;

/* =====================================================================
 * 炮塔第一视角接线 TurretFirstPersonSetup（编辑器专用）
 * ---------------------------------------------------------------------
 * 在 Main 场景的 MainCamera 上挂 TurretFirstPersonCamera，并串好引用。
 *
 * 【为什么不新建一台相机】
 *   第一视角和第三人称共用同一台相机，只是"谁在控制它"的问题：
 *     · 第三人称：FollowCamera 控制
 *     · 第一视角：TurretFirstPersonCamera 控制（同时禁用 FollowCamera）
 *   两台相机会导致 RenderType/深度/后处理全要配置两份，而且切换时画面会闪。
 *   共用一台最简单可靠 ✓
 * ===================================================================== */
public static class TurretFirstPersonSetup
{
    const string MenuRoot = "SnakeBastion/";
    const string SceneName = "Main";
    // 【注意】场景里的相机物体叫 "Main Camera"（中间有空格），不是 "MainCamera" ✗
    //   第一版写成无空格的名字，导致菜单找不到相机、组件根本没挂上 →
    //   "按 Shift 视角没变化"的根因就是这个。
    //   这里改成优先按 FollowCamera 组件找（不依赖物体名，最可靠），
    //   找不到再退回按名字找。
    const string HostName = "Main Camera";

    [MenuItem(MenuRoot + "60. 接线炮塔第一视角（Shift）", false, 60)]
    public static void Create()
    {
        if (Application.isPlaying)
        {
            Debug.LogWarning("【第一视角】请先退出 Play 模式。");
            return;
        }

        string active = SceneManager.GetActiveScene().name;
        if (active != SceneName)
        {
            Debug.LogError($"【第一视角】当前场景是「{active}」，请先打开 {SceneName} 场景。");
            return;
        }

        // 【优先按组件找，不依赖物体名】
        //   场景里相机叫 "Main Camera"（有空格），写死名字容易错。
        //   FollowCamera 一定挂在跟随相机上，按它找最可靠。
        GameObject camGO = null;
        FollowCamera followCam = Object.FindObjectOfType<FollowCamera>();
        if (followCam != null) camGO = followCam.gameObject;
        if (camGO == null) camGO = GameObject.Find(HostName);
        if (camGO == null)
        {
            Debug.LogError("【第一视角】场景里找不到相机（既没有 FollowCamera 组件，也没有名为 " +
                           HostName + " 的物体）。");
            return;
        }

        Camera cam = camGO.GetComponent<Camera>();
        if (cam == null)
        {
            Debug.LogError("【第一视角】MainCamera 上没有 Camera 组件。");
            return;
        }

        // 幂等：已存在就复用
        var fp = camGO.GetComponent<TurretFirstPersonCamera>();
        bool created = false;
        if (fp == null)
        {
            fp = camGO.AddComponent<TurretFirstPersonCamera>();
            created = true;
        }

        // 串引用
        var so = new SerializedObject(fp);

        var snakeProp = so.FindProperty("snake");
        if (snakeProp != null && snakeProp.objectReferenceValue == null)
        {
            var s = Object.FindObjectOfType<SnakeController>();
            if (s != null) snakeProp.objectReferenceValue = s;
        }

        var turretProp = so.FindProperty("turrets");
        if (turretProp != null && turretProp.objectReferenceValue == null)
        {
            var t = Object.FindObjectOfType<TurretSystem>();
            if (t != null) turretProp.objectReferenceValue = t;
        }

        var camProp = so.FindProperty("cam");
        if (camProp != null && camProp.objectReferenceValue == null)
        {
            camProp.objectReferenceValue = cam;
        }

        so.ApplyModifiedProperties();

        EditorUtility.SetDirty(fp);
        EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
        Selection.activeObject = camGO;

        Debug.Log("【第一视角】完成 ✓\n" +
                  "  · 已挂到 MainCamera 上（与 FollowCamera 共用同一台相机）\n" +
                  "  · 触发：按住 Shift 驻守时自动进入第一视角\n" +
                  "  · 移动时：自动锁敌（低射速）；驻守时：鼠标瞄准 + 左键连射 + 后坐力\n" +
                  "  · 松开 Shift 自动切回第三人称\n" +
                  "⚠️ 记得 Ctrl+S 保存 Main 场景！");
    }
}
