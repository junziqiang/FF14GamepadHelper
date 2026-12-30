using System;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using FF14GamepadHelper.Core;
using Glasswork;
using Glasswork.Backend;
using Glasswork.Dalamud;

namespace FF14GamepadHelper.Windows;

/// <summary>
/// 技能专属策略的浮动设置窗口。
/// <para>
/// 与设置窗口一样使用 Glasswork 玻璃外观；顶部标题区域可以按住拖动，右上角有独立的关闭按钮。
/// 窗口本身不持有编辑器逻辑，具体内容由设置窗口通过回调提供，避免策略编辑代码出现两份。
/// </para>
/// </summary>
public sealed class PolicyDialogWindow : Window, IDisposable
{
    private readonly Configuration configuration;
    private readonly GlassworkHost glassHost;
    private readonly Func<ActionGroup, Look, bool> drawEditor;
    private readonly Func<bool> parentIsOpen;

    private ActionGroup? group;

    public PolicyDialogWindow(
        Configuration configuration,
        GlassworkHost glassHost,
        Func<ActionGroup, Look, bool> drawEditor,
        Func<bool> parentIsOpen)
        : base("技能设置##FF14GamepadHelperPolicyDialog", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar)
    {
        this.configuration = configuration;
        this.glassHost = glassHost;
        this.drawEditor = drawEditor;
        this.parentIsOpen = parentIsOpen;
        this.AllowBackgroundBlur = false;

        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(540f, 440f),
            MaximumSize = new Vector2(960f, 900f),
        };
        this.Size = new Vector2(700f, 720f);
        this.SizeCondition = ImGuiCond.FirstUseEver;
        this.Position = new Vector2(240f, 130f);
        this.PositionCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>打开指定技能组的设置窗口。</summary>
    public void Open(ActionGroup actionGroup)
    {
        this.group = actionGroup;
        this.IsOpen = true;
        this.RequestFocus = true;
    }

    /// <summary>关闭技能设置窗口并清空当前技能。</summary>
    public void CloseDialog()
    {
        this.IsOpen = false;
        this.group = null;
    }

    public override void Draw()
    {
        if (this.group == null || !this.parentIsOpen())
        {
            this.CloseDialog();
            return;
        }

        var look = this.glassHost.Look;
        this.glassHost.DrawWindowBackground(18f, GlassAppearance.WindowBackgroundAmount, look.IsLight);

        var headerTop = ImGui.GetCursorScreenPos();
        var region = ImGui.GetContentRegionAvail();
        // 字号设置最高可到 140%，标题栏高度随 Title 行高增长，避免放大后标题被裁切。
        var headerHeight = Math.Max(42f * Frame.Scale, (look.Type.LineHeight(TextRole.Title) + 10f) * Frame.Scale);
        var closeWidth = 38f * Frame.Scale;

        // 自定义标题拖动区：NoTitleBar 窗口没有系统标题栏，这里提供明确的拖动区域。
        // 关闭按钮所在的右侧留空，避免拖动与关闭按钮抢点击。
        ImGui.SetCursorScreenPos(headerTop);
        ImGui.InvisibleButton(
            "##FF14GamepadHelperPolicyDialogDrag",
            new Vector2(Math.Max(1f, region.X - closeWidth), headerHeight));
        if (ImGui.IsItemActive())
        {
            ImGui.SetWindowPos(ImGui.GetWindowPos() + ImGui.GetIO().MouseDelta, ImGuiCond.None);
        }

        ImGui.SetCursorScreenPos(headerTop + new Vector2(0f, 4f * Frame.Scale));
        Gw.Text($"「{this.group.Name}」策略", TextRole.Title, look.Label);

        ImGui.SetCursorScreenPos(new Vector2(headerTop.X + region.X - closeWidth, headerTop.Y));
        if (Gw.IconButton("\uF00D", ButtonStyle.Plain, ButtonSize.Regular, "关闭"u8, look.Label))
        {
            this.CloseDialog();
            return;
        }

        // 标题栏之下是内容区；底部为固定的“完成”按钮留出空间。
        ImGui.SetCursorScreenPos(headerTop + new Vector2(0f, headerHeight + 6f * Frame.Scale));
        var footerHeight = 46f * Frame.Scale;
        var contentHeight = Math.Max(80f * Frame.Scale, ImGui.GetContentRegionAvail().Y - footerHeight);
        var changed = false;
        if (ImGui.BeginChild(
                "##FF14GamepadHelperPolicyDialogContent",
                new Vector2(0f, contentHeight),
                false,
                ImGuiWindowFlags.NoBackground))
        {
            changed = this.drawEditor(this.group, look);
        }

        ImGui.EndChild();

        if (Gw.Button("完成"u8, ButtonStyle.Prominent))
        {
            this.CloseDialog();
        }

        if (changed)
        {
            this.configuration.Normalize();
            this.configuration.Save();
        }
    }

    /// <summary>窗口本身没有需要手动释放的资源；保留 Dispose 是为了与设置窗口的释放顺序一致。</summary>
    public void Dispose()
    {
    }
}
