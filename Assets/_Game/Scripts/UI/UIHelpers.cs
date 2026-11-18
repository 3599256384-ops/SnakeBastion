using UnityEngine;

/* =====================================================================
 * UI 共享工具 UIHelpers
 * ---------------------------------------------------------------------
 * 多个 UI 组件（能量条 / 核心血条 / 波次提醒）都要用到的公共能力，
 * 抽到这一个静态类里，避免每个组件各写一份（项目里反复强调"判定只写一遍"）。
 *
 * 【为什么是 static 类而不是 MonoBehaviour】
 *   这些是纯工具函数（造 Sprite、取字体），不挂场景、不存状态，
 *   用 static 最省事，任何组件都能直接调用。
 * ===================================================================== */
public static class UIHelpers
{
    // 程序化圆角 Sprite 缓存（全局一份，多处复用，不重复造）
    static Sprite roundSpriteSmall;   // 小圆角，细条用
    static Sprite roundSpriteLarge;   // 大圆角，面板用

    // 中文字体缓存
    static Font cjkFont;

    /// <summary>取一张白底小圆角 Sprite（用 Image.color 着色，任意尺寸拉伸四角不变形）。</summary>
    public static Sprite RoundSpriteSmall()
    {
        if (roundSpriteSmall == null) roundSpriteSmall = MakeRoundSprite(16, 4);
        return roundSpriteSmall;
    }

    /// <summary>取一张白底大圆角 Sprite（面板/底板用）。</summary>
    public static Sprite RoundSpriteLarge()
    {
        if (roundSpriteLarge == null) roundSpriteLarge = MakeRoundSprite(32, 10);
        return roundSpriteLarge;
    }

    /// <summary>
    /// 程序化生成一张圆角矩形 Sprite（白底）。
    ///
    /// 【为什么用程序化 Sprite 而不是美术贴图】
    ///   · 零资源依赖，改圆角/尺寸只改参数
    ///   · 设了 border（九宫格 Sliced），任意拉伸四角不变形 —— 这是做条状 UI 最省事、效果最好的办法
    ///   · 白底 + Image.color 着色，一张 Sprite 通吃所有颜色
    /// </summary>
    static Sprite MakeRoundSprite(int size, int radius)
    {
        radius = Mathf.Clamp(radius, 1, size / 2);
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        tex.name = $"Round_{size}";
        Color[] px = new Color[size * size];

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                // 只对"四角"做圆形裁剪，中间区域全白
                bool inCornerX = x < radius || x >= size - radius;
                bool inCornerY = y < radius || y >= size - radius;
                if (inCornerX && inCornerY)
                {
                    int cx = x < radius ? radius : size - radius - 1;
                    int cy = y < radius ? radius : size - radius - 1;
                    int dx = x - cx, dy = y - cy;
                    px[y * size + x] = (dx * dx + dy * dy <= radius * radius)
                        ? Color.white
                        : new Color(1f, 1f, 1f, 0f);
                }
                else
                {
                    px[y * size + x] = Color.white;
                }
            }
        }

        tex.SetPixels(px);
        tex.Apply();

        var sprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f),
                                   100f, 0, SpriteMeshType.FullRect,
                                   new Vector4(radius, radius, radius, radius));
        sprite.name = $"Round_{size}";
        return sprite;
    }

    /// <summary>
    /// 取中文字体（Unity 内置字体不含中文，某些机器会画方块）。
    /// 依次尝试系统里的微软雅黑 / 黑体 / 宋体，都失败则退回默认字体（英文数字仍正常）。
    /// </summary>
    public static Font CJKFont()
    {
        if (cjkFont != null) return cjkFont;
        string[] candidates = { "Microsoft YaHei", "SimHei", "SimSun" };
        for (int i = 0; i < candidates.Length; i++)
        {
            cjkFont = Font.CreateDynamicFontFromOSFont(candidates[i], 16);
            if (cjkFont != null) return cjkFont;
        }
        cjkFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        return cjkFont;
    }
}
