using UnityEngine;
using UnityEngine.UI;

/* =====================================================================
 * 蛇长 / 状态 UI —— SnakeInfoUI
 * ---------------------------------------------------------------------
 * 能量条下方的两行小字：蛇长（左）、当前状态（右：驻守/移动/眩晕）。
 *
 * 【为什么独立成组件】
 *   蛇长和状态是"玩家自己"的信息，逻辑上独立于能量、核心、波次，
 *   单独组件方便以后加"蛇头朝向指示""下一步预览"等扩展。
 * ===================================================================== */
public class SnakeInfoUI : MonoBehaviour
{
    [Header("依赖")]
    [SerializeField] SnakeController snake;

    [Header("外观")]
    [SerializeField] Color normalColor = new Color(0.9f, 0.9f, 0.9f, 1f);
    [SerializeField] Color stunColor = new Color(1f, 0.55f, 0.55f, 1f);
    [SerializeField] Color stationaryColor = new Color(0.5f, 1f, 0.7f, 1f);
    // 冲刺：亮青，和驻守绿、眩晕红区分开，一眼能认出是"主动能力"而不是状态异常
    [SerializeField] Color dashColor = new Color(0.35f, 0.9f, 1f, 1f);
    [SerializeField] int fontSize = 14;

    Text snakeText;
    Text statusText;

    void Start()
    {
        if (snake == null) snake = FindObjectOfType<SnakeController>();
        Build();
    }

    void Build()
    {
        for (int i = transform.childCount - 1; i >= 0; i--) Destroy(transform.GetChild(i).gameObject);

        // 自身锚右上角，放到能量条下方（能量条在 -24,-24 且高 24，这里再往下 8）
        var self = GetComponent<RectTransform>();
        if (self == null) self = gameObject.AddComponent<RectTransform>();
        self.anchorMin = new Vector2(1f, 1f);
        self.anchorMax = new Vector2(1f, 1f);
        self.pivot = new Vector2(1f, 1f);
        self.anchoredPosition = new Vector2(-24f, -24f - 24f - 8f);
        self.sizeDelta = new Vector2(300f, 24f);

        // 蛇长：左对齐
        var snakeGO = new GameObject("Len", typeof(RectTransform));
        snakeGO.transform.SetParent(transform, false);
        var snakeRt = snakeGO.GetComponent<RectTransform>();
        snakeRt.anchorMin = new Vector2(0f, 0.5f);
        snakeRt.anchorMax = new Vector2(0f, 0.5f);
        snakeRt.pivot = new Vector2(0f, 0.5f);
        snakeRt.anchoredPosition = Vector2.zero;
        snakeRt.sizeDelta = new Vector2(140f, 24f);
        snakeText = snakeGO.AddComponent<Text>();
        snakeText.font = UIHelpers.CJKFont();
        snakeText.fontSize = fontSize;
        snakeText.alignment = TextAnchor.MiddleLeft;
        snakeText.color = normalColor;

        // 状态：右对齐（紧跟蛇长右侧）
        var statusGO = new GameObject("Status", typeof(RectTransform));
        statusGO.transform.SetParent(transform, false);
        var statusRt = statusGO.GetComponent<RectTransform>();
        statusRt.anchorMin = new Vector2(1f, 0.5f);
        statusRt.anchorMax = new Vector2(1f, 0.5f);
        statusRt.pivot = new Vector2(1f, 0.5f);
        statusRt.anchoredPosition = Vector2.zero;
        statusRt.sizeDelta = new Vector2(200f, 24f);
        statusText = statusGO.AddComponent<Text>();
        statusText.font = UIHelpers.CJKFont();
        statusText.fontSize = fontSize;
        statusText.alignment = TextAnchor.MiddleRight;
        statusText.color = normalColor;
    }

    void Update()
    {
        if (snake == null) return;

        if (snakeText != null) snakeText.text = $"蛇长 {snake.NodeCount} 节";

        if (statusText != null)
        {
            if (snake.IsStunned)
            {
                string hit = string.IsNullOrEmpty(snake.LastBlockReason) ? "障碍" : snake.LastBlockReason;
                statusText.text = $"状态：眩晕（{hit}）";
                statusText.color = stunColor;
            }
            else if (snake.IsStationary)
            {
                statusText.text = "状态：驻守";
                statusText.color = stationaryColor;
            }
            else if (snake.IsDashing)
            {
                // 冲刺优先级高于"移动"：这是玩家主动触发的高光状态，要显眼
                statusText.text = "状态：冲刺！";
                statusText.color = dashColor;
            }
            else
            {
                statusText.text = "状态：移动";
                statusText.color = normalColor;
            }
        }
    }
}
