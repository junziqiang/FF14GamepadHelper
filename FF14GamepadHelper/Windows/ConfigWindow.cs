using System;
using System.Collections.Generic;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using FF14GamepadHelper.Core;

namespace FF14GamepadHelper.Windows;

/// <summary>
/// 设置窗口：修改 FF14手柄助手 的开关、目标职能优先级、按职业的治疗技能开关、
/// 治疗阈值、即刻咏唱/无小队复活策略和距离策略。
/// <para>
/// 每项设置都直接对应 <see cref="Configuration"/> 里一个字段，并共享同一份配置对象
/// （由 <see cref="Plugin"/> 创建）。这里的修改会立即生效；只要有一项变化，就调用
/// <see cref="Configuration.Save"/> 写入 JSON，避免出现“改了但忘记保存”的情况。
/// </para>
/// </summary>
public sealed class ConfigWindow : Window, IDisposable
{
    private static readonly Vector4 HintColor = new(0.75f, 0.75f, 0.80f, 1f);
    private static readonly Vector4 WarningColor = new(0.95f, 0.80f, 0.35f, 1f);

    private readonly Configuration configuration;
    private readonly GamepadHelperController controller;

    private int selectedJobProfileIndex;
    private bool userSelectedJobProfile;

    /// <summary>
    /// 构造设置窗口。<paramref name="configuration"/> 与主窗口、控制器使用的是同一个对象，
    /// 所以这里的改动在所有地方立即可见。
    /// </summary>
    public ConfigWindow(Configuration configuration, GamepadHelperController controller)
        : base("FF14手柄助手 设置###FF14GamepadHelperConfig", ImGuiWindowFlags.NoCollapse)
    {
        this.configuration = configuration;
        this.controller = controller;

        // 设置项较多，给一个固定初始尺寸，并允许用户调整。内容超出时窗口会显示滚动条。
        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(480, 360),
            MaximumSize = new Vector2(760, 900),
        };
        this.Size = new Vector2(580, 700);
        this.SizeCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>
    /// 绘制设置内容。
    /// </summary>
    public override void Draw()
    {
        var config = this.configuration;

        // 复制到局部变量后再画控件：这样“用户是否修改”只取决于控件返回值，
        // 不会因为读写同一字段而产生难以理解的顺序问题。
        var enabled = config.Enabled;
        var autoRaise = config.AutoRaise;
        var autoHeal = config.AutoHeal;
        var threshold = config.HealThresholdPercent;
        var onlyInCombat = config.OnlyInCombat;
        var rangeCheck = config.RangeCheck;
        var useSwiftcastForRaise = config.UseSwiftcastForRaise;
        var raiseWithoutParty = config.RaiseWithoutParty;
        var raiseOrder = new List<PartyRole>(config.RaisePriority);
        var healOrder = new List<PartyRole>(config.HealPriority);
        var healRoleFirst = config.HealSelectionMode == HealPriorityMode.RoleOrderFirst;

        var changed = false;

        ImGui.TextWrapped("修改会立即生效并自动保存到 FF14GamepadHelper.json。关闭窗口不会停止插件；总开关关闭时，插件只显示规则预览，不会接管技能。");
        ImGui.TextWrapped("FF14手柄助手 不会自动循环施放技能：它只在你按下治疗/复活技能的那一刻接管目标。");
        ImGui.Separator();

        ImGui.Text("主要开关");
        changed |= ImGui.Checkbox("总开关：启用技能目标接管", ref enabled);
        ImGui.TextColored(HintColor, "关闭后，主窗口的规则预览仍会显示，但按下的技能会使用游戏原本的目标。");

        ImGui.Spacing();
        changed |= ImGui.Checkbox("接管复活", ref autoRaise);
        ImGui.TextColored(
            HintColor,
            $"你按下复活技能时，按 {PriorityRules.FormatOrder(raiseOrder)} 选择目标；带有复活标记的玩家会被跳过。所有拥有单体复活技能的职业都支持。");

        ImGui.Spacing();
        changed |= ImGui.Checkbox("接管治疗", ref autoHeal);
        ImGui.TextColored(
            HintColor,
            healRoleFirst
                ? $"你按下治疗技能时，先按 {PriorityRules.FormatOrder(healOrder)} 选择职能，再在同一职能内选血量百分比最低者；全员满血时会取消这次治疗。"
                : $"你按下治疗技能时，选择血量百分比最低的队友；百分比相同时按 {PriorityRules.FormatOrder(healOrder)}；全员满血时会取消这次治疗。");

        ImGui.Spacing();
        changed |= ImGui.Checkbox("复活前自动使用即刻咏唱", ref useSwiftcastForRaise);
        ImGui.TextColored(
            HintColor,
            "你按下复活且蓝量足够时，先使用即刻咏唱缩短复活读条；技能在冷却中或已带有该状态时会直接读条复活。其他技能不会自动使用即刻咏唱。");

        ImGui.Spacing();
        changed |= ImGui.Checkbox("无小队时扫描附近倒地玩家", ref raiseWithoutParty);
        ImGui.TextColored(
            HintColor,
            "没有组成小队时，按下复活技能会扫描 30 米内倒地且没有复活标记的其他玩家，按优先级选择目标；治疗始终只针对小队成员（包括剧情 NPC 队友）。");

        ImGui.Separator();
        ImGui.Text("目标职能优先级");
        ImGui.TextColored(
            HintColor,
            "这里调整的是“选哪个队友”的职能顺序（T / 奶妈 / DPS 各出现一次），不细分具体职业。按上移/下移后立即保存。");

        ImGui.Spacing();
        ImGui.Text("复活目标优先级");
        DrawRoleOrderEditor("FF14GamepadHelperRaisePriority", raiseOrder, ref changed);

        ImGui.Spacing();
        ImGui.Text("治疗目标职能优先级");
        DrawRoleOrderEditor("FF14GamepadHelperHealPriority", healOrder, ref changed);

        ImGui.Spacing();
        changed |= ImGui.Checkbox("治疗时先按上面的职能顺序（取消勾选：先选血量百分比最低的队友）", ref healRoleFirst);
        ImGui.TextColored(
            HintColor,
            healRoleFirst
                ? "当前：先按职能顺序选人；同一职能内选血量百分比最低者。"
                : "当前：先选血量百分比最低者；血量百分比相同时，再按上面的职能顺序。");
        ImGui.TextColored(HintColor, "关闭“接管治疗”时，这里的选择仍会用于主窗口的规则预览。");

        ImGui.Separator();
        ImGui.Text("按职业选择要接管的治疗技能");
        ImGui.TextColored(
            HintColor,
            "只列出该职业支持接管的单体治疗技能。取消勾选后，这个技能会交还游戏原本的目标逻辑；同一个技能在不同职业下分别保存开关。复活技能由上面的“接管复活”统一控制。");

        var jobProfiles = ActionCatalog.GetJobHealProfiles();
        if (jobProfiles.Count > 0)
        {
            var currentJobId = this.controller.UiState.JobId;

            // 玩家还没有手动选过职业时，跟随当前角色职业；手动选择后保留选择，方便提前配置其他职业。
            if (!this.userSelectedJobProfile)
            {
                this.selectedJobProfileIndex = 0;
                for (var i = 0; i < jobProfiles.Count; i++)
                {
                    if (jobProfiles[i].JobId == currentJobId)
                    {
                        this.selectedJobProfileIndex = i;
                        break;
                    }
                }
            }

            if (this.selectedJobProfileIndex < 0 || this.selectedJobProfileIndex >= jobProfiles.Count)
            {
                this.selectedJobProfileIndex = 0;
            }

            var selectedProfile = jobProfiles[this.selectedJobProfileIndex];
            ImGui.SetNextItemWidth(280f);
            if (ImGui.BeginCombo("要调整的职业", selectedProfile.DisplayName))
            {
                for (var i = 0; i < jobProfiles.Count; i++)
                {
                    var profile = jobProfiles[i];
                    var isSelected = i == this.selectedJobProfileIndex;
                    if (ImGui.Selectable($"{profile.DisplayName}##FF14GamepadHelperJob{profile.JobId}", isSelected))
                    {
                        this.selectedJobProfileIndex = i;
                        this.userSelectedJobProfile = true;
                    }

                    if (isSelected)
                    {
                        ImGui.SetItemDefaultFocus();
                    }
                }

                ImGui.EndCombo();
            }

            if (currentJobId != 0 && currentJobId != selectedProfile.JobId)
            {
                ImGui.TextColored(
                    HintColor,
                    $"当前角色职业是 {this.controller.UiState.JobAbbreviation}；这里的勾选只对所选职业生效，切换职业后按新职业自己的开关判断。");
            }

            ImGui.TextColored(
                HintColor,
                $"已启用 {config.CountEnabledHealActions(selectedProfile.JobId)} / {selectedProfile.HealActionIds.Count} 个治疗技能。");

            for (var i = 0; i < selectedProfile.HealActionIds.Count; i++)
            {
                var actionId = selectedProfile.HealActionIds[i];
                var actionEnabled = config.IsHealActionEnabledForJob(selectedProfile.JobId, actionId);
                var actionName = this.controller.GetActionName(actionId);
                if (ImGui.Checkbox(
                        $"接管 {actionName}（#{actionId}）##FF14GamepadHelperJob{selectedProfile.JobId}Action{actionId}",
                        ref actionEnabled))
                {
                    config.SetHealActionEnabled(selectedProfile.JobId, actionId, actionEnabled);
                    changed = true;
                }
            }
        }
        else
        {
            ImGui.TextWrapped("没有可配置的职业治疗技能。");
        }

        ImGui.Separator();
        ImGui.Text("治疗阈值与距离");
        changed |= ImGui.SliderInt("血量阈值（%）", ref threshold, 1, 100);

        // 阈值只影响治疗目标的选择；复活只看是否倒地，不受此设置影响。
        // 注意条件使用“严格低于”，因此 100 表示只要没满血就治疗。
        ImGui.TextColored(
            HintColor,
            $"当前：按下治疗时，只有血量严格低于 {threshold}% 的队友才会被选择。设为 100 表示只要没满血就治疗。");

        ImGui.Spacing();
        changed |= ImGui.Checkbox("仅在战斗中接管技能", ref onlyInCombat);
        ImGui.TextColored(HintColor, "开启后，非战斗状态（条件 InCombat 为假）按下的技能会交给游戏原本的目标。");

        ImGui.Spacing();
        changed |= ImGui.Checkbox("30 米距离检查", ref rangeCheck);
        ImGui.TextColored(
            HintColor,
            "开启后跳过 30 米外的目标，让规则继续考虑下一个优先级的队友；关闭后，队伍中的复活/治疗只按优先级选人，距离交给游戏判断（可能因超出距离而施法失败）。无小队扫描附近玩家时始终限制在 30 米内。");

        ImGui.Separator();

        var reset = ImGui.Button("恢复默认设置");
        ImGui.SameLine();
        if (ImGui.Button("关闭窗口"))
        {
            this.IsOpen = false;
        }

        // “恢复默认设置”放在最下面，点击后覆盖本次绘制中的所有局部改动。
        // 这里直接 return，避免后面的 changed 分支把旧值又写回去。
        if (reset)
        {
            config.ResetToDefaults();
            config.Normalize();
            config.Save();
            return;
        }

        // 只有真的发生修改才写回并保存，避免每帧都写磁盘。
        if (changed)
        {
            config.Enabled = enabled;
            config.AutoRaise = autoRaise;
            config.AutoHeal = autoHeal;
            config.HealThresholdPercent = threshold;
            config.OnlyInCombat = onlyInCombat;
            config.RangeCheck = rangeCheck;
            config.UseSwiftcastForRaise = useSwiftcastForRaise;
            config.RaiseWithoutParty = raiseWithoutParty;
            config.RaisePriority = raiseOrder;
            config.HealPriority = healOrder;
            config.HealSelectionMode = healRoleFirst
                ? HealPriorityMode.RoleOrderFirst
                : HealPriorityMode.LowestHpFirst;
            config.Normalize();
            config.Save();
        }

        ImGui.Separator();
        ImGui.TextColored(WarningColor, "使用提醒");
        ImGui.TextWrapped(
            "在你按下治疗/复活技能时替换目标（并在复活前可能自动使用即刻咏唱）属于自动化辅助，可能违反游戏服务条款及第三方插件的相关规定，存在账号风险。" +
            "请自行评估是否使用；如果只想在用手柄时获得提示，可以关闭“接管复活/接管治疗”，仅查看主窗口的规则预览。");
        ImGui.TextWrapped(
            "法力检查：复活或治疗所需的 MP 不足时，本次按键会被取消，也不会使用即刻咏唱。该检查始终生效。");
    }

    /// <summary>
    /// 绘制一份职能顺序：每一项显示名次，并提供上移/下移按钮。
    /// 修改的是 <paramref name="order"/> 这个局部副本，由调用方统一在 changed 分支保存。
    /// </summary>
    private static void DrawRoleOrderEditor(string id, List<PartyRole> order, ref bool changed)
    {
        ImGui.PushID(id);
        for (var i = 0; i < order.Count; i++)
        {
            ImGui.PushID(i);
            ImGui.Text($"{i + 1}. {PriorityRules.RoleDisplayName(order[i])}");
            ImGui.SameLine();
            if (ImGui.SmallButton("上移") && i > 0)
            {
                var previous = order[i - 1];
                order[i - 1] = order[i];
                order[i] = previous;
                changed = true;
            }

            ImGui.SameLine();
            if (ImGui.SmallButton("下移") && i < order.Count - 1)
            {
                var next = order[i + 1];
                order[i + 1] = order[i];
                order[i] = next;
                changed = true;
            }

            ImGui.PopID();
        }

        ImGui.PopID();
    }

    /// <summary>
    /// 窗口本身不持有需要手动释放的资源；保留 Dispose 是为了与主窗口、插件的释放顺序一致。
    /// </summary>
    public void Dispose()
    {
    }
}
