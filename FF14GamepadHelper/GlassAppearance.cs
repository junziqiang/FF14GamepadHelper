using System;

using Glasswork;

namespace FF14GamepadHelper;

/// <summary>
/// 插件统一的 Glasswork 外观：深绿黑玻璃、金色描边、紫色强调，以及用户可调的磨砂与字号。
/// 启动时创建一次；用户在“插件设置”里修改界面选项后重新创建并赋给 <c>GlassworkHost.Look</c>。
/// </summary>
internal static class GlassAppearance
{
    /// <summary>每个窗口背景玻璃的着色量（0–1；0.5 为预设）。</summary>
    public const float WindowBackgroundAmount = 0.60f;

    /// <summary>按当前配置创建 Glasswork Look。</summary>
    public static Look Create(Configuration configuration)
    {
        var look = Look.Liquid();

        // 更深的绿黑玻璃 + 金色描边 + 紫色强调：页面越暗，亮色文字越清晰。
        look.Background = Color.FromHex(0x040A07);
        look.SecondaryBackground = Color.FromHex(0x0A1813, 0.94f);
        look.TertiaryBackground = Color.FromHex(0x0E211A);
        look = look.WithAccent(Color.FromHex(0xA855F7));
        look.PanelBorder = Color.FromHex(0xC9B45A, 0.95f);
        look.PanelBorderWidth = 1.5f;
        look.RadiusSmall = 8f;
        look.RadiusMedium = 12f;
        look.RadiusLarge = 18f;
        look.RadiusExtraLarge = 24f;
        look.CapsuleControls = true;
        look.GlassAmount = 0.50f;

        // 黑玻璃上默认的灰色小字对比不足：主文字改近白，次要文字提亮为浅灰绿。
        look.Label = Color.FromHex(0xF7FBF7);
        look.SecondaryLabel = Color.FromHex(0xDCE8DE);
        look.TertiaryLabel = Color.FromHex(0xC3D2C7);

        // 按钮悬停反馈：Plain 按钮的椭圆底色来自 SecondaryFill，这里提高亮度和不透明度；
        // Tinted 按钮的底色透明度也来自同一个字段（见 Glasswork 的按钮绘制逻辑）。
        look.SecondaryFill = Color.FromHex(0xC4BDD3, 0.34f);
        look.HoverLift = 0.06f;

        var fontPercent = Math.Clamp(
            configuration.UiFontPercent,
            Configuration.MinUiFontPercent,
            Configuration.MaxUiFontPercent);
        look.Type.TextScale = fontPercent / 100f;

        look.Glass = new GlassStyle
        {
            Saturation = 0.30f, // 保留一些背景色彩，但不过分抢文字
            Lift = 0.02f,       // 基本不提亮，避免整体发灰
            Tint = 0.15f,       // 加深玻璃的黑色烟熏感，提高页面文字可读性
            // 磨砂关闭时设为 -1，把材质自带 Frost 叠加后压到 0（背景清晰、不模糊）；
            // 开启时用 0，保留材质自身的磨砂程度。
            Frost = configuration.UseFrostedGlass ? 0f : -1f,
        };

        look.ReduceTransparency = false;
        look.IncreaseContrast = false;
        return look;
    }

    /// <summary>
    /// 返回一份用于策略编辑器边框内文字的 TypeScale：把正文和子标题从 Regular 提到 Semibold。
    /// 需要先在 Plugin 中为 Semibold 字重注册真实的粗体字体文件；否则 Glasswork 会退回游戏字体。
    /// </summary>
    public static TypeScale CreateBoldFrameType(TypeScale baseType)
    {
        var bold = baseType.Clone();
        bold.Set(TextRole.Body, baseType.Size(TextRole.Body), FontWeight.Semibold);
        bold.Set(TextRole.Callout, baseType.Size(TextRole.Callout), FontWeight.Semibold);
        return bold;
    }
}
