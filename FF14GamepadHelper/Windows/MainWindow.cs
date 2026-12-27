using System;
using System.Collections.Generic;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using FF14GamepadHelper.Core;

namespace FF14GamepadHelper.Windows;

/// <summary>
/// 插件主窗口：显示当前职业、开关状态、规则预览和小队/附近玩家列表。
/// <para>
/// 这个窗口不直接读取游戏状态，也不施法；它只显示
/// <see cref="GamepadHelperController.UiState"/>（由控制器每 100 毫秒更新一次）。
/// 打开/关闭窗口本身不影响技能接管：关闭窗口只是隐藏界面，插件仍会处理你按下的治疗/复活技能。
/// </para>
/// </summary>
public sealed class MainWindow : Window, IDisposable
{
    // 常用颜色（RGBA，0–1）。颜色只是辅助，文字标记本身已经说明了状态。
    private static readonly Vector4 DeadColor = new(0.55f, 0.55f, 0.55f, 1f);
    private static readonly Vector4 RaiseColor = new(0.55f, 0.85f, 1f, 1f);
    private static readonly Vector4 HealColor = new(0.55f, 0.90f, 0.55f, 1f);
    private static readonly Vector4 WaitColor = new(0.95f, 0.80f, 0.35f, 1f);
    private static readonly Vector4 SubTextColor = new(0.75f, 0.75f, 0.80f, 1f);

    private readonly GamepadHelperController controller;
    private readonly Configuration configuration;
    private readonly Action openConfig;

    /// <summary>
    /// 构造主窗口。
    /// </summary>
    /// <param name="controller">提供 <see cref="GamepadHelperController.UiState"/> 的控制器。</param>
    /// <param name="configuration">配置对象；主窗口里的总开关会直接修改并保存它。</param>
    /// <param name="openConfig">打开设置窗口的回调（由 <see cref="Plugin"/> 传入，避免窗口之间互相持有引用）。</param>
    public MainWindow(GamepadHelperController controller, Configuration configuration, Action openConfig)
        : base("FF14手柄助手 — 技能目标接管##FF14GamepadHelperMain", ImGuiWindowFlags.NoCollapse)
    {
        this.controller = controller;
        this.configuration = configuration;
        this.openConfig = openConfig;

        // 给窗口一个合适的初始大小；之后允许用户自由拖动/缩放，尺寸会被 Dalamud 记住。
        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(640, 420),
            MaximumSize = new Vector2(1200, 900),
        };
        this.Size = new Vector2(760, 560);
        this.SizeCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>
    /// 每帧绘制窗口内容。ImGui 的“同一个 Begin/End 必须成对”规则由 Dalamud 的
    /// <see cref="Window"/> 基类管理；这里只需要实现内容本身。
    /// </summary>
    public override void Draw()
    {
        var state = this.controller.UiState;
        var config = this.configuration;

        // ---------- 顶部：总开关和快捷按钮 ----------
        var enabled = config.Enabled;
        if (ImGui.Checkbox("总开关：启用技能目标接管", ref enabled))
        {
            config.Enabled = enabled;
            config.Save(); // 立即写回 FF14GamepadHelper.json，重启游戏后保持
        }

        ImGui.SameLine();

        if (ImGui.Button("打开设置"))
        {
            this.openConfig();
        }

        ImGui.SameLine();

        if (ImGui.Button("隐藏窗口"))
        {
            // 隐藏窗口 ≠ 关闭插件：控制器仍然每 100 毫秒刷新预览，仍会接管你按下的技能。
            // 想真正停止接管，请取消“总开关”或使用 /gph off。
            this.IsOpen = false;
        }

        ImGui.Separator();

        // ---------- 当前职业与技能 ----------
        ImGui.Text($"当前职业：{state.JobAbbreviation}    等级（考虑等级同步）：{state.PlayerLevel}");
        ImGui.Text(
            $"复活代表技能（按等级）：{FormatAction(state.RaiseActionId, state.RaiseActionName)}    " +
            $"治疗预览技能（首个仍接管的已启用技能）：{FormatAction(state.HealActionId, state.HealActionName)}");
        ImGui.TextColored(
            SubTextColor,
            $"当前职业已启用治疗接管：{config.CountEnabledHealActions(state.JobId)} / {ActionCatalog.GetHealActionIds(state.JobId).Count}（可在设置中逐个开关）");

        ImGui.TextColored(
            SubTextColor,
            $"接管复活：{OnOff(config.AutoRaise)}    接管治疗：{OnOff(config.AutoHeal)}    " +
            $"仅战斗中：{YesNo(config.OnlyInCombat)}");

        ImGui.TextColored(
            SubTextColor,
            $"治疗阈值：血量 < {config.HealThresholdPercent}%    30 米距离检查：{OnOff(config.RangeCheck)}");

        ImGui.TextColored(
            SubTextColor,
            $"复活前使用即刻咏唱：{OnOff(config.UseSwiftcastForRaise)}    无小队时扫描附近倒地玩家：{OnOff(config.RaiseWithoutParty)}");

        ImGui.TextColored(
            SubTextColor,
            $"复活职能优先级：{PriorityRules.FormatOrder(config.RaisePriority)}    治疗职能优先级：{PriorityRules.FormatOrder(config.HealPriority)}");
        ImGui.TextColored(
            SubTextColor,
            $"治疗选人方式：{HealModeLabel(config.HealSelectionMode)}");

        ImGui.TextColored(
            SubTextColor,
            "你按下技能时才会判断目标与 MP；MP 不足时本次按键会被取消，也不会使用即刻咏唱。");

        ImGui.Separator();

        // ---------- 当前状态（为什么施法/为什么没施法） ----------
        ImGui.TextWrapped($"当前状态：{state.StatusText}");

        ImGui.Spacing();

        // ---------- 规则预览 ----------
        // 即使总开关或接管开关关闭，这里也照样显示规则会选中谁，
        // 方便调整配置时确认“如果我打开，会打谁”。这只是预览，插件不会自行施放。
        ImGui.Text("规则预览（关闭开关时也会显示，仅用于确认优先级）：");
        ImGui.TextColored(HealColor, $"按下复活时会选：{DescribeTarget(state.RaiseTarget)}");
        ImGui.TextColored(HealColor, $"按下治疗时会选：{DescribeTarget(state.HealTarget)}");

        ImGui.Separator();

        // ---------- 小队列表 ----------
        ImGui.Text("小队成员 / 附近倒地玩家（无小队时）");
        this.DrawPartyTable(state);

        ImGui.Separator();

        // ---------- 说明文字 ----------
        // TextWrapped 会根据窗口宽度自动换行，避免长句被截断。
        ImGui.TextWrapped(
            "工作方式：FF14手柄助手 不会自己循环施法。只有你按下治疗或复活技能时，它才会按规则替换目标；" +
            "如果规则判断没有合适目标（例如全员满血）或 MP 不足，会取消你这次按下的技能。");
        ImGui.TextWrapped(
            $"复活规则：优先 {PriorityRules.FormatOrder(config.RaisePriority)}；已经有复活标记（状态 148）的玩家会被跳过，继续看下一个优先级。" +
            "没有组成小队时，会寻找 30 米内倒地且没有复活标记的其他玩家；支持所有拥有单体复活技能的职业。");
        var healRuleText = config.HealSelectionMode == HealPriorityMode.RoleOrderFirst
            ? $"先按职能顺序（{PriorityRules.FormatOrder(config.HealPriority)}）选人，同一职能内再选血量百分比最低者"
            : $"优先血量百分比最低的队友，百分比相同时按职能顺序（{PriorityRules.FormatOrder(config.HealPriority)}）";
        ImGui.TextWrapped(
            $"治疗规则：{healRuleText}；全员满血时会取消这次治疗。" +
            "治疗只作用于小队成员（包括剧情 NPC 队友），不会治疗附近的陌生人。每个职业的治疗技能可在设置中逐个关闭接管。");
        ImGui.TextWrapped(
            "即刻咏唱与蓝量：按下复活且配置允许、即刻咏唱可用、尚未带有该状态时，会先使用即刻咏唱；" +
            "复活或治疗所需 MP 不足时，本次按键会被取消（复活时也不会使用即刻咏唱）。");
        ImGui.TextWrapped(
            "操作：/gph 打开或隐藏本窗口；/gph on|off|toggle 控制总开关；/gph config 打开设置；" +
            "/gph status 在聊天框输出当前状态。关闭窗口不会停止插件。");
    }

    /// <summary>
    /// 绘制小队表格：序号、名字、职业、职能、血量、距离、标记。
    /// 表格数据全部来自 <paramref name="state"/> 的快照，因此绘制期间不会读取游戏状态。
    /// </summary>
    private void DrawPartyTable(UiState state)
    {
        if (state.Members.Count == 0)
        {
            ImGui.TextWrapped("当前没有可显示的成员（未加入小队且附近没有倒地玩家，或角色/小队尚未加载完成）。");
            return;
        }

        // BeginTable 返回 false 表示表格没有成功开始（例如被裁剪/折叠），此时不能调用 EndTable。
        // 所以用 if 包住整个表格，并在 if 内部保证每个 return 前都走到 EndTable。
        const ImGuiTableFlags tableFlags =
            ImGuiTableFlags.Borders |
            ImGuiTableFlags.RowBg |
            ImGuiTableFlags.ScrollY |
            ImGuiTableFlags.SizingFixedFit;

        if (!ImGui.BeginTable("##FF14GamepadHelperPartyTable", 7, tableFlags, new Vector2(0f, 220f)))
        {
            return;
        }

        try
        {
            ImGui.TableSetupColumn("序号", ImGuiTableColumnFlags.WidthFixed, 36f);
            ImGui.TableSetupColumn("名字", ImGuiTableColumnFlags.WidthStretch, 1.8f);
            ImGui.TableSetupColumn("职业", ImGuiTableColumnFlags.WidthFixed, 50f);
            ImGui.TableSetupColumn("职能", ImGuiTableColumnFlags.WidthFixed, 50f);
            ImGui.TableSetupColumn("血量", ImGuiTableColumnFlags.WidthFixed, 132f);
            ImGui.TableSetupColumn("距离", ImGuiTableColumnFlags.WidthFixed, 64f);
            ImGui.TableSetupColumn("标记", ImGuiTableColumnFlags.WidthFixed, 170f);
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableHeadersRow();

            foreach (var member in state.Members)
            {
                ImGui.TableNextRow();

                ImGui.TableNextColumn();
                ImGui.Text((member.PartyIndex + 1).ToString());

                ImGui.TableNextColumn();
                var nameColor = member.IsDead ? DeadColor : new Vector4(1f, 1f, 1f, 1f);
                ImGui.TextColored(
                    nameColor,
                    member.IsSelf ? $"{member.Name}（你）" : member.Name);

                ImGui.TableNextColumn();
                ImGui.Text(string.IsNullOrEmpty(member.JobAbbreviation)
                    ? $"#{member.JobId}"
                    : member.JobAbbreviation);

                ImGui.TableNextColumn();
                ImGui.Text(RoleLabel(member.Role));

                ImGui.TableNextColumn();
                ImGui.Text(member.MaxHp == 0
                    ? "—"
                    : $"{member.HpPercent:0.0}%  ({member.CurrentHp}/{member.MaxHp})");

                ImGui.TableNextColumn();
                ImGui.TextColored(
                    member.InRange ? new Vector4(1f, 1f, 1f, 1f) : WaitColor,
                    $"{member.Distance:0.0} m");

                ImGui.TableNextColumn();
                this.DrawMarkers(member, state);
            }
        }
        finally
        {
            // 无论上面是否发生异常，只要 BeginTable 成功，就必须调用 EndTable。
            ImGui.EndTable();
        }
    }

    /// <summary>
    /// 在“标记”列显示该成员当前参与的状态：倒地、已有复活标记、被规则选为复活/治疗目标、
    /// 超出 30 米、或无法取得目标对象。多个标记用 “ / ” 分隔。
    /// </summary>
    private void DrawMarkers(PartyMemberSnapshot member, UiState state)
    {
        var marks = new List<string>(4);

        if (member.IsDead)
        {
            marks.Add("倒地");
        }

        if (member.HasRaiseStatus)
        {
            marks.Add("已有复活标记");
        }

        // 注意：状态对象直接引用快照列表中的成员对象，所以这里的 ReferenceEquals 可靠。
        if (ReferenceEquals(member, state.RaiseTarget))
        {
            marks.Add("复活目标");
        }

        if (ReferenceEquals(member, state.HealTarget))
        {
            marks.Add("治疗目标");
        }

        if (!member.InRange)
        {
            marks.Add("超出30m");
        }

        if (member.TargetId == 0)
        {
            marks.Add("目标不可用");
        }

        Vector4 color;
        if (member.IsDead)
        {
            color = member.HasRaiseStatus ? WaitColor : DeadColor;
        }
        else if (ReferenceEquals(member, state.RaiseTarget) || ReferenceEquals(member, state.HealTarget))
        {
            color = ReferenceEquals(member, state.RaiseTarget) ? RaiseColor : HealColor;
        }
        else if (!member.InRange || member.TargetId == 0)
        {
            color = WaitColor;
        }
        else
        {
            color = new Vector4(1f, 1f, 1f, 1f);
        }

        ImGui.TextColored(color, marks.Count > 0 ? string.Join(" / ", marks) : "—");
    }

    /// <summary>
    /// 把规则预览中的目标转换为界面文本：名字、职业、血量百分比、距离。
    /// 没有目标时返回“无（没有符合条件的队友）”。
    /// </summary>
    private static string DescribeTarget(PartyMemberSnapshot? target)
    {
        if (target == null)
        {
            return "无（没有符合条件的目标）";
        }

        return $"{target.Name}（{RoleLabel(target.Role)}，{target.HpPercent:0.0}%，{target.Distance:0.0} m）";
    }

    /// <summary>把技能 ID + 名称格式化为“名称 (#ID)”；未学会/不能使用时给出明确文字。</summary>
    private static string FormatAction(uint actionId, string actionName)
    {
        if (actionId == 0)
        {
            return "当前等级未学会";
        }

        return string.IsNullOrWhiteSpace(actionName)
            ? $"技能 #{actionId}"
            : $"{actionName} (#{actionId})";
    }

    /// <summary>把职能翻译成界面上的短名称。</summary>
    private static string RoleLabel(PartyRole role)
    {
        return role switch
        {
            PartyRole.Tank => "T",
            PartyRole.Healer => "奶妈",
            _ => "DPS",
        };
    }

    private static string HealModeLabel(HealPriorityMode mode)
    {
        return mode == HealPriorityMode.RoleOrderFirst
            ? "先按职能顺序，同一职能内选血量最低"
            : "先选血量最低，同血量再按职能顺序";
    }

    private static string OnOff(bool value) => value ? "开" : "关";

    private static string YesNo(bool value) => value ? "是" : "否";

    /// <summary>
    /// 窗口本身没有需要手动释放的系统资源（字体、纹理等由 Dalamud 管理）。
    /// 保留 Dispose 是为了与 <see cref="Plugin.Dispose"/> 的显式释放顺序保持一致。
    /// </summary>
    public void Dispose()
    {
    }
}
