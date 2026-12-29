using System;
using System.Collections.Generic;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using FF14GamepadHelper.Core;

namespace FF14GamepadHelper.Windows;

/// <summary>
/// 插件主窗口：显示当前职业、全局开关、当前职业的技能组与所用策略，以及小队/附近玩家列表。
/// <para>
/// 这个窗口不直接读取游戏状态，也不施法；它只显示
/// <see cref="GamepadHelperController.UiState"/>（由控制器每 100 毫秒更新一次）。
/// 打开/关闭窗口本身不影响技能接管；关闭窗口只是隐藏界面。
/// </para>
/// </summary>
public sealed class MainWindow : Window, IDisposable
{
    private static readonly Vector4 DeadColor = new(0.55f, 0.55f, 0.55f, 1f);
    private static readonly Vector4 WaitColor = new(0.95f, 0.80f, 0.35f, 1f);
    private static readonly Vector4 GoodColor = new(0.55f, 0.90f, 0.55f, 1f);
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

        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(680, 460),
            MaximumSize = new Vector2(1300, 960),
        };
        this.Size = new Vector2(860, 680);
        this.SizeCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>每帧绘制窗口内容。</summary>
    public override void Draw()
    {
        var state = this.controller.UiState;
        var config = this.configuration;

        // ---------- 顶部：总开关和快捷按钮 ----------
        var enabled = config.Enabled;
        if (ImGui.Checkbox("总开关：启用技能目标接管", ref enabled))
        {
            config.Enabled = enabled;
            config.Save();
        }

        ImGui.SameLine();
        if (ImGui.Button("打开设置"))
        {
            this.openConfig();
        }

        ImGui.SameLine();
        if (ImGui.Button("隐藏窗口"))
        {
            // 隐藏窗口 ≠ 关闭插件：控制器仍会处理你按下的已启用技能。
            // 想真正停止接管，请关掉总开关或使用 /gph off。
            this.IsOpen = false;
        }

        ImGui.Separator();

        // ---------- 当前职业与技能组 ----------
        ImGui.Text($"当前职业：{state.JobAbbreviation}    等级（考虑等级同步）：{state.PlayerLevel}");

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

        ImGui.TextColored(
            SubTextColor,
            $"当前等级可用技能组：{availableGroups} / {totalGroups}；其中已启用接管：{enabledAvailableGroups} 个。可在设置中按技能组单独开关并绑定策略。");

        ImGui.TextColored(
            SubTextColor,
            $"仅战斗中：{OnOff(config.OnlyInCombat)}    30 米距离检查：{OnOff(config.RangeCheck)}    " +
            $"复活前使用即刻咏唱：{OnOff(config.UseSwiftcastForRaise)}    无小队时扫描附近倒地玩家：{OnOff(config.RaiseWithoutParty)}");

        ImGui.Separator();

        // ---------- 当前状态（为什么施法/为什么没施法） ----------
        ImGui.TextWrapped($"当前状态：{state.StatusText}");

        ImGui.Separator();

        // ---------- 当前职业的技能组 ----------
        ImGui.Text("当前职业的技能组（状态 / 类别 / 名称 / 本技能策略 / 等级）");
        this.DrawSkillGroupTable(state);

        ImGui.Separator();

        // ---------- 小队列表 ----------
        ImGui.Text("小队成员 / 附近倒地玩家（无小队时）");
        this.DrawPartyTable(state);

        ImGui.Separator();

        // ---------- 说明文字 ----------
        ImGui.TextWrapped(
            "工作方式：FF14手柄助手 不会自己循环施法。只有你按下已启用接管的指向性队友技能时，它才会按该技能组绑定的目标策略过滤并替换目标；" +
            "如果策略没有选中任何目标（例如全员满血、没有人倒地、不满足血量阈值或距离条件）或 MP 不足，会取消你这次按下的技能，而不是让游戏回退到默认目标。没有候选时不会自动帮你换一个别的技能。");

        ImGui.TextWrapped(
            "目标策略：每个技能组都有自己专属的策略，不再共享公共策略。策略由排序依据（血量、职能顺序、DPS 类型、DPS 职业、仇恨）和“固定给 T / 优先给 T / 只给 T”组成。" +
            "例如：复活默认按“奶妈 → T → DPS”选择倒地且没有复活标记的队友；治疗默认先选血量百分比最低的队友；辅助可以单独设为固定给 T。");

        ImGui.TextWrapped(
            "治疗、护盾、辅助与复活的目标来自小队成员（包括剧情辅助器 NPC 队友）；没有小队时，只有复活类技能会在 30 米内扫描附近倒地玩家，其他技能全部交给游戏。");

        ImGui.TextWrapped(
            "即刻咏唱与蓝量：只有“复活”类别会尝试自动使用即刻咏唱，且必须在按下时 MP 足够；任何被接管技能 MP 不足都会取消本次按键。");

        ImGui.TextWrapped(
            "操作：/gph 打开或隐藏本窗口；/gph on|off|toggle 控制总开关；/gph config 打开设置；" +
            "/gph status 在聊天框输出当前状态；/gph help 查看用法。关闭窗口不会停止插件。");
    }

    /// <summary>绘制当前职业的技能组表格：状态、类别、技能组、策略、等级。</summary>
    private void DrawSkillGroupTable(UiState state)
    {
        if (state.ActionGroups.Count == 0)
        {
            ImGui.TextWrapped("当前职业没有插件支持的指向性队友技能组。");
            return;
        }

        const ImGuiTableFlags tableFlags =
            ImGuiTableFlags.Borders |
            ImGuiTableFlags.RowBg |
            ImGuiTableFlags.ScrollY |
            ImGuiTableFlags.SizingFixedFit;

        if (!ImGui.BeginTable("##FF14GamepadHelperSkillGroups", 5, tableFlags, new Vector2(0f, 220f)))
        {
            return;
        }

        try
        {
            ImGui.TableSetupColumn("状态", ImGuiTableColumnFlags.WidthFixed, 96f);
            ImGui.TableSetupColumn("类别", ImGuiTableColumnFlags.WidthFixed, 92f);
            ImGui.TableSetupColumn("技能组", ImGuiTableColumnFlags.WidthStretch, 1.8f);
            ImGui.TableSetupColumn("本技能策略", ImGuiTableColumnFlags.WidthFixed, 220f);
            ImGui.TableSetupColumn("等级", ImGuiTableColumnFlags.WidthFixed, 64f);
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableHeadersRow();

            for (var i = 0; i < state.ActionGroups.Count; i++)
            {
                var entry = state.ActionGroups[i];
                ImGui.TableNextRow();

                ImGui.TableNextColumn();
                string statusText;
                Vector4 statusColor;
                if (entry.Enabled && entry.Available)
                {
                    statusText = "已接管";
                    statusColor = GoodColor;
                }
                else if (entry.Enabled)
                {
                    statusText = "已启用·未学会";
                    statusColor = WaitColor;
                }
                else
                {
                    statusText = "未启用";
                    statusColor = SubTextColor;
                }

                ImGui.TextColored(statusColor, statusText);

                ImGui.TableNextColumn();
                ImGui.Text(entry.CategoryName);

                ImGui.TableNextColumn();
                ImGui.Text(entry.Name);

                ImGui.TableNextColumn();
                ImGui.Text(entry.PolicyName);

                ImGui.TableNextColumn();
                ImGui.Text(entry.Level.ToString());
            }
        }
        finally
        {
            ImGui.EndTable();
        }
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

        var showEnmity = false;
        for (var i = 0; i < state.Members.Count; i++)
        {
            if (state.Members[i].Enmity != 0)
            {
                showEnmity = true;
                break;
            }
        }

        const ImGuiTableFlags tableFlags =
            ImGuiTableFlags.Borders |
            ImGuiTableFlags.RowBg |
            ImGuiTableFlags.ScrollY |
            ImGuiTableFlags.SizingFixedFit;

        if (!ImGui.BeginTable("##FF14GamepadHelperPartyTable", showEnmity ? 8 : 7, tableFlags, new Vector2(0f, 200f)))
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
            if (showEnmity)
            {
                ImGui.TableSetupColumn("仇恨", ImGuiTableColumnFlags.WidthFixed, 64f);
            }

            ImGui.TableSetupColumn("标记", ImGuiTableColumnFlags.WidthFixed, 190f);
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableHeadersRow();

            for (var i = 0; i < state.Members.Count; i++)
            {
                var member = state.Members[i];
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

                if (showEnmity)
                {
                    ImGui.TableNextColumn();
                    ImGui.TextColored(member.Enmity > 0 ? new Vector4(1f, 1f, 1f, 1f) : WaitColor, member.Enmity > 0 ? member.Enmity.ToString() : "—");
                }

                ImGui.TableNextColumn();
                this.DrawMarkers(member);
            }
        }
        finally
        {
            ImGui.EndTable();
        }
    }

    /// <summary>
    /// 在“标记”列显示该成员当前参与的状态：倒地、已有复活标记、超出 30 米、或目标不可用。
    /// 这里不显示“如果按下某个技能会选中谁”：目标取决于你按下的具体技能组和策略，
    /// 实时预览需要模拟每个技能组的策略，容易造成“预览和实际按下的技能不一致”的误解。
    /// </summary>
    private void DrawMarkers(PartyMemberSnapshot member)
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
