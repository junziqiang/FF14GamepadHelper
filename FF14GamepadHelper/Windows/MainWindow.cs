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
/// 插件主窗口：使用 Glasswork 玻璃材质显示总开关、当前状态与当前职业技能组。
/// <para>
/// 这个窗口不直接读取游戏状态，也不施法；它只显示
/// <see cref="GamepadHelperController.UiState"/>（由控制器每 100 毫秒更新一次）。
/// </para>
/// </summary>
public sealed class MainWindow : Window, IDisposable
{
    private readonly GamepadHelperController controller;
    private readonly Configuration configuration;
    private readonly GlassworkHost glassHost;
    private readonly Action openSkillSettings;
    private readonly Action openPluginSettings;

    /// <summary>“控制”面板的逻辑高度；内容测量后用于下一帧自动贴合，避免使用 Glasswork 卡片背景。</summary>
    private float controlPanelHeight = 180f;

    public MainWindow(
        GamepadHelperController controller,
        Configuration configuration,
        GlassworkHost glassHost,
        Action openSkillSettings,
        Action openPluginSettings)
        : base("FF14手柄助手 — 技能目标接管##FF14GamepadHelperMain", ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar)
    {
        this.controller = controller;
        this.configuration = configuration;
        this.glassHost = glassHost;
        this.openSkillSettings = openSkillSettings;
        this.openPluginSettings = openPluginSettings;
        this.AllowBackgroundBlur = false;

        this.SizeConstraints = new WindowSizeConstraints
        {
            // 字号默认已放大；给主窗口留出足够的横向空间，避免表格文字被裁切。
            MinimumSize = new Vector2(900, 560),
            MaximumSize = new Vector2(1400, 1000),
        };
        this.Size = new Vector2(1040, 800);
        this.SizeCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>每帧绘制窗口内容。</summary>
    public override void Draw()
    {
        this.glassHost.DrawWindowBackground(22f, GlassAppearance.WindowBackgroundAmount, this.glassHost.Look.IsLight);

        var state = this.controller.UiState;
        var config = this.configuration;
        var look = this.glassHost.Look;

        var top = ImGui.GetCursorScreenPos();
        var iconWidth = 34f * Frame.Scale;
        var iconGap = 6f * Frame.Scale;
        var right = top.X + ImGui.GetContentRegionAvail().X;
        var closeX = Math.Max(top.X, right - iconWidth);
        var settingsX = Math.Max(top.X, closeX - iconGap - iconWidth);
        ImGui.SetCursorScreenPos(new Vector2(settingsX, top.Y));
        if (Gw.IconButton("\uF013", ButtonStyle.Plain, ButtonSize.Regular, "插件设置"u8, look.Label))
        {
            this.openPluginSettings();
        }

        ImGui.SetCursorScreenPos(new Vector2(closeX, top.Y));
        if (Gw.IconButton("\uF00D", ButtonStyle.Plain, ButtonSize.Regular, "隐藏窗口"u8, look.Label))
        {
            this.IsOpen = false;
        }

        ImGui.SetCursorScreenPos(top);
        Gw.Heading("FF14手柄助手"u8);

        // 内容放入带内边距的滚动子区域，让滚动条位于窗口圆角边框之内，而不是压住外框。
        if (ImGui.BeginChild("##FF14GamepadHelperMainScroll", new Vector2(0f, 0f), false, ImGuiWindowFlags.NoBackground))
        {
        // ---------- 总开关与快捷按钮 ----------
        this.DrawControlPanel(config, look);

        // ---------- 当前状态 ----------
        var totalGroups = state.ActionGroups.Count;
        var availableGroups = 0;
        var enabledAvailableGroups = 0;
        for (var i = 0; i < totalGroups; i++)
        {
            var entry = state.ActionGroups[i];
            if (entry.Available)
            {
                availableGroups++;
                if (entry.Enabled)
                {
                    enabledAvailableGroups++;
                }
            }
        }

        Gw.Text("当前状态"u8, TextRole.Headline, look.Label);
        Gw.Text(
            $"当前职业：{state.JobAbbreviation}    Lv{state.PlayerLevel}    可用 {availableGroups}/{totalGroups} 组    已启用 {enabledAvailableGroups} 组",
            TextRole.Body);
        Gw.TextWrapped(state.StatusText, TextRole.Body);

        // ---------- 当前职业的技能组 ----------
        Gw.Divider();
        Gw.Text("当前职业的技能组"u8, TextRole.Headline, look.Label);
        this.DrawSkillGroupTable(state, look);

        }

        ImGui.EndChild();
    }

    /// <summary>
    /// “控制”区域只画一个长方形线条，不使用 Glasswork 卡片/玻璃面板效果。
    /// 内容放在透明子窗口中自动测量高度，子窗口的默认内边距用来避免文字紧贴边框。
    /// </summary>
    private void DrawControlPanel(Configuration config, Look look)
    {
        var contentWidth = ImGui.GetContentRegionAvail().X;
        var panelTopLeft = ImGui.GetCursorScreenPos();
        var panelHeight = MathF.Max(80f, this.controlPanelHeight) * Frame.Scale;

        if (ImGui.BeginChild(
                "##FF14GamepadHelperMainControlPanel",
                new Vector2(contentWidth, panelHeight),
                false,
                ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoScrollbar))
        {
            Gw.Text("控制"u8, TextRole.Headline, look.Label);

            var enabled = config.Enabled;
            Gw.BeginRow("总开关"u8, id: "mainEnabled");
            if (Gw.Toggle(ref enabled, "##mainEnabled"))
            {
                config.Enabled = enabled;
                config.Save();
            }

            Gw.EndRow();

            if (Gw.Button("技能与策略"u8, ButtonStyle.Prominent))
            {
                this.openSkillSettings();
            }

            // 正常换行后的光标已经多出一个 ItemSpacing；减掉它并补上底部 WindowPadding 即为贴合高度。
            var style = ImGui.GetStyle();
            var measured = ImGui.GetCursorPosY() - style.ItemSpacing.Y + style.WindowPadding.Y;
            this.controlPanelHeight = MathF.Ceiling(measured / Frame.Scale) + 1f;
        }

        ImGui.EndChild();
        DrawOutline(panelTopLeft, panelTopLeft + new Vector2(contentWidth, panelHeight), look);
    }

    /// <summary>在当前位置直接画一个无填充的矩形边框（颜色与粗细沿用 Look 的面板边框）。</summary>
    private static void DrawOutline(Vector2 min, Vector2 max, Look look)
    {
        var border = look.PanelBorder;
        var color = ImGui.GetColorU32(new Vector4(border.R, border.G, border.B, border.A));
        ImGui.GetWindowDrawList().AddRect(
            min,
            max,
            color,
            0f,
            ImDrawFlags.None,
            look.PanelBorderWidth * Frame.Scale);
    }

    /// <summary>绘制当前职业的技能组表格：状态、类别、技能组、本技能策略、等级。</summary>
    private void DrawSkillGroupTable(UiState state, Look look)
    {
        if (state.ActionGroups.Count == 0)
        {
            Gw.TextWrapped("当前职业没有插件支持的指向性队友技能组。"u8, TextRole.Body, look.SecondaryLabel);
            return;
        }

        // 表格放在独立的滚动子区域里，滚动条位于边框内侧；外层只画一个长方形线条。
        var frameTopLeft = ImGui.GetCursorScreenPos();
        var frameSize = new Vector2(ImGui.GetContentRegionAvail().X, 200f * Frame.Scale);
        if (!ImGui.BeginChild("##FF14GamepadHelperSkillGroupsScroll", frameSize, false, ImGuiWindowFlags.NoBackground))
        {
            return;
        }

        // Borderless：不画表格的玻璃面板；仅保留行底色，外框由 DrawOutline 统一绘制。
        if (!Gw.BeginTable("##FF14GamepadHelperSkillGroups"u8, 5, GwTableFlags.Zebra | GwTableFlags.Borderless, new Vector2(0f, 0f)))
        {
            ImGui.EndChild();
            DrawOutline(frameTopLeft, frameTopLeft + frameSize, look);
            return;
        }

        Gw.TableColumn("状态"u8, 0.9f, true);
        Gw.TableColumn("类别"u8, 0.8f, true);
        Gw.TableColumn("技能组"u8, 1.6f, true);
        Gw.TableColumn("本技能策略"u8, 2.0f, true);
        Gw.TableColumn("等级"u8, 64f, false);
        Gw.TableHeaders();

        for (var i = 0; i < state.ActionGroups.Count; i++)
        {
            var entry = state.ActionGroups[i];
            Gw.TableRow(i, false);

            Gw.TableCell();
            string statusText;
            Color statusColor;
            if (entry.Enabled && entry.Available)
            {
                statusText = "已接管";
                statusColor = look.Success;
            }
            else if (entry.Enabled)
            {
                statusText = "未学会";
                statusColor = look.Warning;
            }
            else
            {
                statusText = "未启用";
                statusColor = look.SecondaryLabel;
            }

            Gw.Text(statusText, TextRole.Callout, statusColor);

            Gw.TableCell();
            Gw.Text(entry.CategoryName, TextRole.Callout, look.SecondaryLabel);

            Gw.TableCell();
            Gw.Text(entry.Name, TextRole.Body);

            Gw.TableCell();
            Gw.Text(entry.PolicyName, TextRole.Callout, look.SecondaryLabel);

            Gw.TableCell();
            Gw.Text(entry.Level.ToString(), TextRole.Callout, look.SecondaryLabel);
        }

        Gw.EndTable();
        ImGui.EndChild();
        DrawOutline(frameTopLeft, frameTopLeft + frameSize, look);
    }

    /// <summary>窗口本身没有需要手动释放的资源；保留 Dispose 是为了与插件的显式释放顺序一致。</summary>
    public void Dispose()
    {
    }
}
