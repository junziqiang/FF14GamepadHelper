using System;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Glasswork;
using Glasswork.Backend;
using Glasswork.Dalamud;

namespace FF14GamepadHelper.Windows;

/// <summary>
/// 插件级设置窗口：只放界面与技能接管规则，不列技能。
/// 由主窗口右上角齿轮打开；技能列表在独立的技能窗口中。
/// </summary>
public sealed class PreferencesWindow : Window, IDisposable
{
    private readonly Configuration configuration;
    private readonly GlassworkHost glassHost;

    public PreferencesWindow(Configuration configuration, GlassworkHost glassHost)
        : base("插件设置###FF14GamepadHelperPreferences", ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar)
    {
        this.configuration = configuration;
        this.glassHost = glassHost;
        this.AllowBackgroundBlur = false;

        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(640, 500),
            MaximumSize = new Vector2(1000, 900),
        };
        this.Size = new Vector2(760, 680);
        this.SizeCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>打开插件设置并请求聚焦。</summary>
    public void Open()
    {
        this.IsOpen = true;
        this.RequestFocus = true;
    }

    public override void Draw()
    {
        this.glassHost.DrawWindowBackground(22f, GlassAppearance.WindowBackgroundAmount, this.glassHost.Look.IsLight);

        var config = this.configuration;
        var look = this.glassHost.Look;

        var top = ImGui.GetCursorScreenPos();
        var closeWidth = 34f * Frame.Scale;
        var right = top.X + ImGui.GetContentRegionAvail().X;
        ImGui.SetCursorScreenPos(new Vector2(Math.Max(top.X, right - closeWidth), top.Y));
        if (Gw.IconButton("\uF00D", ButtonStyle.Plain, ButtonSize.Regular, "关闭"u8, look.Label))
        {
            this.IsOpen = false;
        }

        ImGui.SetCursorScreenPos(top);
        Gw.Heading("插件设置"u8);
        Gw.Divider();

        var changed = false;
        if (ImGui.BeginChild("##FF14GamepadHelperPreferencesScroll", new Vector2(0f, 0f), false, ImGuiWindowFlags.NoBackground))
        {
            changed |= DrawInterfaceSettings(config);
            Gw.Divider();
            changed |= DrawBehaviorSettings(config);
            Gw.Divider();
            Gw.TextWrapped(
                "替换目标与自动即刻咏唱属于自动化辅助，请自行评估账号风险。"u8,
                TextRole.Callout,
                look.SecondaryLabel);

            if (Gw.Button("恢复全部默认设置"u8, ButtonStyle.Destructive))
            {
                config.ResetToDefaults();
                changed = true;
            }
        }

        ImGui.EndChild();

        if (changed)
        {
            config.Normalize();
            config.Save();

            // Look 是所有窗口共用的：磨砂与字号一旦变化，主窗口、技能窗口和两个浮动窗口一起更新。
            this.glassHost.Look = GlassAppearance.Create(config);
        }
    }

    private static bool DrawInterfaceSettings(Configuration config)
    {
        var changed = false;

        if (Gw.BeginSection("界面"u8, ""u8))
        {
            Gw.BeginRow("磨砂效果"u8, id: "frostedGlass");
            var frosted = config.UseFrostedGlass;
            if (Gw.Toggle(ref frosted, "##FF14GamepadHelperFrostedGlass"))
            {
                config.UseFrostedGlass = frosted;
                changed = true;
            }

            Gw.EndRow();

            Gw.BeginRow("字号（%）"u8, id: "uiFontPercent");
            ImGui.SetNextItemWidth(220f * Frame.Scale);
            var fontPercent = config.UiFontPercent;
            if (Gw.Slider(
                    ref fontPercent,
                    Configuration.MinUiFontPercent,
                    Configuration.MaxUiFontPercent,
                    "##FF14GamepadHelperUiFontPercent",
                    5,
                    "0"))
            {
                config.UiFontPercent = fontPercent;
                changed = true;
            }

            Gw.EndRow();
        }

        Gw.EndSection();
        return changed;
    }

    private static bool DrawBehaviorSettings(Configuration config)
    {
        var changed = false;

        if (Gw.BeginSection("技能接管规则"u8, ""u8))
        {
            changed |= ToggleRow("仅在战斗中接管技能", config.OnlyInCombat, v => config.OnlyInCombat = v, "onlyInCombat");
            changed |= ToggleRow("30 米距离检查", config.RangeCheck, v => config.RangeCheck = v, "rangeCheck");
            changed |= ToggleRow("复活前自动使用即刻咏唱", config.UseSwiftcastForRaise, v => config.UseSwiftcastForRaise = v, "swiftcast");
            changed |= ToggleRow("无小队时扫描附近倒地玩家", config.RaiseWithoutParty, v => config.RaiseWithoutParty = v, "soloRaise");
        }

        Gw.EndSection();
        return changed;
    }

    private static bool ToggleRow(string title, bool current, Action<bool> assign, string id)
    {
        Gw.BeginRow(title, id: id);
        var value = current;
        var changed = Gw.Toggle(ref value, "##" + id);
        Gw.EndRow();
        if (changed)
        {
            assign(value);
        }

        return changed;
    }

    /// <summary>窗口本身没有要手动释放的资源。</summary>
    public void Dispose()
    {
    }
}
