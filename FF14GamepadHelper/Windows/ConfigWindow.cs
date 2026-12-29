using System;
using System.Collections.Generic;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using FF14GamepadHelper.Core;

namespace FF14GamepadHelper.Windows;

/// <summary>
/// 设置窗口：一个页面内完成“职业 → 技能开关 → 该技能自己的策略”的配置。
/// <para>
/// 不再有共享策略模板或独立策略管理页：每个技能组只保存自己的一份策略，
/// 调整某个技能不会影响其他技能（共享技能组会在所有使用它的职业间共用同一份设置）。
/// </para>
/// <para>
/// 所有设置都会立即写入内存中的 <see cref="Configuration"/> 并自动保存到
/// FF14GamepadHelper.json。没有“应用”按钮，也不会出现“改了但忘记保存”的情况。
/// </para>
/// <para>
/// 本类只绘制界面和修改配置，不读取战斗数据、不选目标、不施放技能。
/// </para>
/// </summary>
public sealed class ConfigWindow : Window, IDisposable
{
    private static readonly Vector4 NormalColor = new(1f, 1f, 1f, 1f);
    private static readonly Vector4 HintColor = new(0.75f, 0.78f, 0.84f, 1f);
    private static readonly Vector4 AccentColor = new(0.55f, 0.80f, 1f, 1f);
    private static readonly Vector4 WarningColor = new(0.95f, 0.80f, 0.35f, 1f);
    private static readonly Vector4 GoodColor = new(0.55f, 0.90f, 0.55f, 1f);

    private readonly Configuration configuration;
    private readonly GamepadHelperController controller;

    private int selectedJobProfileIndex;
    private bool userSelectedJobProfile;

    /// <summary>当前正在编辑策略的技能组 ID。</summary>
    private string? selectedGroupId;

    public ConfigWindow(Configuration configuration, GamepadHelperController controller)
        : base("FF14手柄助手 设置###FF14GamepadHelperConfig", ImGuiWindowFlags.NoCollapse)
    {
        this.configuration = configuration;
        this.controller = controller;

        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(700, 520),
            MaximumSize = new Vector2(1100, 1000),
        };
        this.Size = new Vector2(880, 900);
        this.SizeCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>绘制整个设置窗口。</summary>
    public override void Draw()
    {
        var config = this.configuration;
        var changed = false;

        ImGui.TextColored(AccentColor, "FF14手柄助手 · 设置");
        ImGui.TextWrapped("修改立即生效并自动保存。插件只在你按下指向性队友技能时，按该技能自己的策略替换目标；不会自动循环施法。");
        ImGui.Spacing();

        var enabled = config.Enabled;
        if (ImGui.Checkbox("总开关：启用技能目标接管", ref enabled))
        {
            config.Enabled = enabled;
            changed = true;
        }

        ImGui.SameLine();
        ImGui.TextColored(config.Enabled ? GoodColor : HintColor, config.Enabled ? "已启用" : "已暂停");
        ImGui.SameLine();
        if (ImGui.Button("关闭窗口##top"))
        {
            this.IsOpen = false;
        }

        if (ImGui.CollapsingHeader("通用规则##FF14GamepadHelperGeneral"))
        {
            DrawGeneralSettings(config, ref changed);
        }

        ImGui.Separator();
        changed |= this.DrawSkillSection();

        ImGui.Separator();
        ImGui.TextColored(WarningColor, "使用提醒");
        ImGui.TextWrapped(
            "在你按下已启用的技能时替换目标（复活前可能自动使用即刻咏唱）属于自动化辅助，可能违反游戏服务条款及第三方插件的相关规定，存在账号风险。" +
            "请只启用你需要的技能并自行评估风险。");
        ImGui.TextWrapped("MP 不足时本次按键会被取消，复活也不会使用即刻咏唱；该检查始终生效。");
        ImGui.Spacing();

        var reset = ImGui.Button("恢复全部默认设置");
        ImGui.SameLine();
        if (ImGui.Button("关闭窗口##bottom"))
        {
            this.IsOpen = false;
        }

        // “恢复全部默认设置”放在最后：先覆盖配置，再直接保存并返回，避免把本次绘制中的旧局部值写回去。
        if (reset)
        {
            config.ResetToDefaults();
            config.Normalize();
            config.Save();
            this.selectedGroupId = null;
            return;
        }

        if (changed)
        {
            config.Normalize();
            config.Save();
        }
    }

    private static void DrawGeneralSettings(Configuration config, ref bool changed)
    {
        var onlyInCombat = config.OnlyInCombat;
        if (ImGui.Checkbox("仅在战斗中接管技能", ref onlyInCombat))
        {
            config.OnlyInCombat = onlyInCombat;
            changed = true;
        }

        ImGui.TextColored(HintColor, "开启后，非战斗状态按下的所有技能都会交给游戏原本的目标（包括复活扫描）。");
        ImGui.Spacing();

        var rangeCheck = config.RangeCheck;
        if (ImGui.Checkbox("30 米距离检查", ref rangeCheck))
        {
            config.RangeCheck = rangeCheck;
            changed = true;
        }

        ImGui.TextColored(HintColor, "开启后跳过 30 米外的目标，让规则继续考虑下一个优先级的队友；关闭后只按策略选人，距离交给游戏判断。无小队扫描附近玩家时始终限制在 30 米内。");
        ImGui.Spacing();

        var useSwiftcast = config.UseSwiftcastForRaise;
        if (ImGui.Checkbox("复活前自动使用即刻咏唱", ref useSwiftcast))
        {
            config.UseSwiftcastForRaise = useSwiftcast;
            changed = true;
        }

        ImGui.TextColored(HintColor, "只有玩家按下的技能属于“复活”类别、蓝量足够且即刻咏唱可用时才会自动使用；其他类别不会自动使用即刻咏唱。");
        ImGui.Spacing();

        var raiseWithoutParty = config.RaiseWithoutParty;
        if (ImGui.Checkbox("无小队时扫描附近倒地玩家", ref raiseWithoutParty))
        {
            config.RaiseWithoutParty = raiseWithoutParty;
            changed = true;
        }

        ImGui.TextColored(HintColor, "没有小队时，只有复活类技能会在 30 米内扫描倒地且没有复活标记的玩家；其他指向性队友技能在无小队时全部交给游戏。");
    }

    /// <summary>职业选择、技能组列表，以及选中技能的专属策略编辑器。</summary>
    private bool DrawSkillSection()
    {
        var config = this.configuration;
        var changed = false;

        ImGui.TextColored(AccentColor, "技能与策略");
        ImGui.TextColored(HintColor, "每个技能组有自己的开关和策略；在下方选中一个技能后直接调整它的策略。共享技能组（如“医术”“复生”“退避”）在使用它的职业间共用同一份配置。");

        var jobProfiles = ActionCatalog.GetJobProfiles();
        if (jobProfiles.Count == 0)
        {
            ImGui.TextWrapped("当前插件没有可配置的技能组。");
            return false;
        }

        var currentJobId = this.controller.UiState.JobId;
        var currentLevel = this.controller.UiState.PlayerLevel;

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
        ImGui.SetNextItemWidth(320f);
        if (ImGui.BeginCombo("职业##FF14GamepadHelperJobCombo", selectedProfile.DisplayName))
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

        var groups = ActionCatalog.GetGroupsForJob(selectedProfile.JobId);
        if (currentJobId != 0 && currentJobId != selectedProfile.JobId)
        {
            ImGui.TextColored(
                HintColor,
                $"当前角色职业是 {this.controller.UiState.JobAbbreviation} Lv{currentLevel}；这里修改的是 {selectedProfile.DisplayName} 的配置。");
        }

        ImGui.TextColored(
            HintColor,
            $"已启用 {config.CountEnabledGroups(selectedProfile.JobId)} / {groups.Count} 个技能组。“Lv·未学会”只表示当前角色暂时还不能使用；开关与策略仍可预先配置。");

        if (ImGui.Button("启用该职业全部"))
        {
            config.SetAllGroupsEnabled(selectedProfile.JobId, true);
            changed = true;
        }

        ImGui.SameLine();
        if (ImGui.Button("关闭该职业全部"))
        {
            config.SetAllGroupsEnabled(selectedProfile.JobId, false);
            changed = true;
        }

        ImGui.SameLine();
        if (ImGui.Button("恢复该职业推荐默认"))
        {
            config.RestoreJobDefaults(selectedProfile.JobId);
            changed = true;
        }

        ImGui.Spacing();

        if (groups.Count == 0)
        {
            ImGui.TextWrapped("这个职业没有指向性队友技能组。");
            return changed;
        }

        // 保证当前有选中的技能组。
        ActionGroup? selectedGroup = null;
        for (var i = 0; i < groups.Count; i++)
        {
            if (groups[i].Id == this.selectedGroupId)
            {
                selectedGroup = groups[i];
                break;
            }
        }

        if (selectedGroup == null)
        {
            this.selectedGroupId = groups[0].Id;
            selectedGroup = groups[0];
        }

        const ImGuiTableFlags tableFlags =
            ImGuiTableFlags.Borders |
            ImGuiTableFlags.RowBg |
            ImGuiTableFlags.ScrollY |
            ImGuiTableFlags.SizingFixedFit;

        if (ImGui.BeginTable("##FF14GamepadHelperSkillTable", 5, tableFlags, new Vector2(0f, 200f)))
        {
            try
            {
                ImGui.TableSetupColumn("接管", ImGuiTableColumnFlags.WidthFixed, 44f);
                ImGui.TableSetupColumn("技能", ImGuiTableColumnFlags.WidthStretch, 1.6f);
                ImGui.TableSetupColumn("类别", ImGuiTableColumnFlags.WidthFixed, 88f);
                ImGui.TableSetupColumn("策略", ImGuiTableColumnFlags.WidthStretch, 2.0f);
                ImGui.TableSetupColumn("等级", ImGuiTableColumnFlags.WidthFixed, 86f);
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableHeadersRow();

                for (var i = 0; i < groups.Count; i++)
                {
                    var group = groups[i];
                    ImGui.PushID(group.Id);
                    ImGui.TableNextRow();

                    ImGui.TableNextColumn();
                    var groupEnabled = config.IsGroupEnabled(group);
                    if (ImGui.Checkbox("##enabled", ref groupEnabled))
                    {
                        config.SetGroupEnabled(group, groupEnabled);
                        changed = true;
                    }

                    ImGui.TableNextColumn();
                    var isSelected = group.Id == this.selectedGroupId;
                    if (ImGui.Selectable($"{group.Name}##select", isSelected))
                    {
                        this.selectedGroupId = group.Id;
                        selectedGroup = group;
                    }

                    ImGui.TableNextColumn();
                    ImGui.TextColored(HintColor, ActionCatalog.GetCategoryDisplayName(group.Category));

                    ImGui.TableNextColumn();
                    ImGui.TextColored(HintColor, TargetPolicyDefaults.Describe(config.GetGroupPolicy(group)));

                    ImGui.TableNextColumn();
                    var notLearned = currentJobId == selectedProfile.JobId && currentLevel < group.Level;
                    ImGui.TextColored(
                        notLearned ? HintColor : NormalColor,
                        notLearned ? $"Lv{group.Level}·未学会" : $"Lv{group.Level}");

                    ImGui.PopID();
                }
            }
            finally
            {
                ImGui.EndTable();
            }
        }

        ImGui.Spacing();
        changed |= this.DrawPolicyEditor(selectedGroup);
        return changed;
    }

    /// <summary>绘制当前选中技能组的专属策略编辑器。</summary>
    private bool DrawPolicyEditor(ActionGroup group)
    {
        var config = this.configuration;
        var working = config.GetGroupPolicy(group).Normalized(group.Category);
        var policyChanged = false;
        var resetRequested = false;

        ImGui.TextColored(AccentColor, $"「{group.Name}」的策略");
        ImGui.SameLine();
        ImGui.TextColored(HintColor, $"（{ActionCatalog.GetCategoryDisplayName(group.Category)} · Lv{group.Level}；只对本技能生效）");
        ImGui.Separator();

        if (ImGui.BeginChild("##FF14GamepadHelperPolicyEditor", new Vector2(0f, 320f), true))
        {
            // ----- 固定给 T -----
            ImGui.Text("固定给 T");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(150f);
            if (ImGui.BeginCombo("##FF14GamepadHelperTankPreference", TargetPolicyDefaults.GetTankPreferenceDisplayName(working.TankPreference)))
            {
                for (var i = 0; i < TargetPolicyDefaults.AllTankPreferences.Length; i++)
                {
                    var preference = TargetPolicyDefaults.AllTankPreferences[i];
                    var isSelected = preference == working.TankPreference;
                    if (ImGui.Selectable($"{TargetPolicyDefaults.GetTankPreferenceDisplayName(preference)}##tankPref{preference}", isSelected))
                    {
                        working.TankPreference = preference;
                        policyChanged = true;
                    }

                    if (isSelected)
                    {
                        ImGui.SetItemDefaultFocus();
                    }
                }

                ImGui.EndCombo();
            }

            ImGui.TextColored(HintColor, TankPreferenceHint(working.TankPreference));

            // ----- 排序依据 -----
            ImGui.Spacing();
            ImGui.Text("排序依据（从上到下依次比较；全部相同再按小队顺序）");
            for (var i = 0; i < working.SortOrder.Count; i++)
            {
                ImGui.PushID(i);
                ImGui.Text($"{i + 1}. {TargetPolicyDefaults.GetSortKeyDisplayName(working.SortOrder[i])}");
                ImGui.SameLine();
                if (ImGui.SmallButton("上移") && i > 0)
                {
                    (working.SortOrder[i - 1], working.SortOrder[i]) = (working.SortOrder[i], working.SortOrder[i - 1]);
                    policyChanged = true;
                }

                ImGui.SameLine();
                if (ImGui.SmallButton("下移") && i < working.SortOrder.Count - 1)
                {
                    (working.SortOrder[i + 1], working.SortOrder[i]) = (working.SortOrder[i], working.SortOrder[i + 1]);
                    policyChanged = true;
                }

                if (working.SortOrder.Count > 1)
                {
                    ImGui.SameLine();
                    if (ImGui.SmallButton("移除"))
                    {
                        working.SortOrder.RemoveAt(i);
                        policyChanged = true;
                        ImGui.PopID();
                        break;
                    }
                }

                ImGui.PopID();
            }

            var hasMissingSortKey = false;
            for (var i = 0; i < TargetPolicyDefaults.AllSortKeys.Length; i++)
            {
                if (!working.SortOrder.Contains(TargetPolicyDefaults.AllSortKeys[i]))
                {
                    hasMissingSortKey = true;
                    break;
                }
            }

            if (hasMissingSortKey)
            {
                ImGui.SetNextItemWidth(240f);
                if (ImGui.BeginCombo("##FF14GamepadHelperAddSort", "添加排序依据…"))
                {
                    for (var i = 0; i < TargetPolicyDefaults.AllSortKeys.Length; i++)
                    {
                        var key = TargetPolicyDefaults.AllSortKeys[i];
                        if (working.SortOrder.Contains(key))
                        {
                            continue;
                        }

                        if (ImGui.Selectable($"{TargetPolicyDefaults.GetSortKeyDisplayName(key)}##addSort{key}", false))
                        {
                            working.SortOrder.Add(key);
                            policyChanged = true;
                        }
                    }

                    ImGui.EndCombo();
                }
            }

            ImGui.TextColored(HintColor, "说明：装等排序暂不支持（游戏不提供队友的装备品级）；固定搭档功能暂时隐藏，相关代码保留。");

            // ----- 各排序依据的具体顺序 -----
            if (working.SortOrder.Contains(TargetSortKey.RoleOrder))
            {
                ImGui.Spacing();
                ImGui.Text("职能顺序（T / 奶妈 / DPS）");
                DrawRoleOrderEditor("##FF14GamepadHelperRoleOrder", working.RoleOrder, ref policyChanged);
            }

            if (working.SortOrder.Contains(TargetSortKey.DpsCategory))
            {
                ImGui.Spacing();
                ImGui.Text("DPS 类型顺序（近战 / 远敏 / 法师）");
                DrawDpsCategoryOrderEditor("##FF14GamepadHelperDpsCategoryOrder", working.DpsCategoryOrder, ref policyChanged);
            }

            if (working.SortOrder.Contains(TargetSortKey.DpsJob))
            {
                ImGui.Spacing();
                ImGui.Text("DPS 职业顺序（前面的优先）");
                DrawDpsJobOrderEditor("##FF14GamepadHelperDpsJobOrder", working.DpsJobOrder, ref policyChanged);
            }

            if (working.SortOrder.Contains(TargetSortKey.Enmity))
            {
                ImGui.Spacing();
                ImGui.TextColored(
                    HintColor,
                    "仇恨：取“当前目标”的仇恨列表。只有你的当前目标与某位 T 的目标一致（通常都选中 Boss）时才有数据；否则所有队员的仇恨都按 0 处理，相当于跳过这一依据。");
            }

            // ----- 血量阈值 -----
            ImGui.Spacing();
            ImGui.Text("血量阈值");
            var useThreshold = working.UseThreshold;
            if (ImGui.Checkbox("只选择血量百分比严格低于阈值的队友##FF14GamepadHelperUseThreshold", ref useThreshold))
            {
                working.UseThreshold = useThreshold;
                policyChanged = true;
            }

            var threshold = working.ThresholdPercent;
            ImGui.SetNextItemWidth(220f);
            if (ImGui.SliderInt("阈值（%）##FF14GamepadHelperThreshold", ref threshold, 1, 100))
            {
                working.ThresholdPercent = threshold;
                policyChanged = true;
            }

            ImGui.TextColored(
                HintColor,
                "治疗类技能始终跳过满血目标；勾选上面的阈值后，还会跳过血量不低于阈值的队友。复活只看是否倒地且没有复活标记，不受阈值影响。其他类别只有勾选阈值后才按血量过滤。");

            ImGui.Spacing();
            ImGui.Separator();
            if (ImGui.Button("恢复此技能默认策略##FF14GamepadHelperResetPolicy"))
            {
                resetRequested = true;
            }

            ImGui.SameLine();
            ImGui.TextColored(HintColor, $"当前：{TargetPolicyDefaults.Describe(working)}");
        }

        ImGui.EndChild();

        if (resetRequested)
        {
            config.ResetGroupPolicy(group);
            return true;
        }

        if (policyChanged)
        {
            config.SetGroupPolicy(group, working);
            return true;
        }

        return false;
    }

    private static string TankPreferenceHint(TankPreference preference)
    {
        return preference switch
        {
            TankPreference.PreferTank => "有符合条件（存活 / 距离 / 阈值）的 T 时，只在 T 中按排序依据选择；没有合格 T 时回退到全部候选。",
            TankPreference.TankOnly => "只选择符合条件（存活 / 距离 / 阈值）的 T；没有合格 T 时本次按键取消，不回退。",
            _ => "不额外限定 T，完全按下面的排序依据选人。",
        };
    }

    /// <summary>绘制一份职能顺序：每一项显示名次，并提供上移/下移按钮。</summary>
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
                (order[i - 1], order[i]) = (order[i], order[i - 1]);
                changed = true;
            }

            ImGui.SameLine();
            if (ImGui.SmallButton("下移") && i < order.Count - 1)
            {
                (order[i + 1], order[i]) = (order[i], order[i + 1]);
                changed = true;
            }

            ImGui.PopID();
        }

        ImGui.PopID();
    }

    /// <summary>绘制 DPS 大类顺序（近战 / 远敏 / 法师）。</summary>
    private static void DrawDpsCategoryOrderEditor(string id, List<DpsCategory> order, ref bool changed)
    {
        ImGui.PushID(id);
        for (var i = 0; i < order.Count; i++)
        {
            ImGui.PushID(i);
            ImGui.Text($"{i + 1}. {JobRules.GetDpsCategoryDisplayName(order[i])}");
            ImGui.SameLine();
            if (ImGui.SmallButton("上移") && i > 0)
            {
                (order[i - 1], order[i]) = (order[i], order[i - 1]);
                changed = true;
            }

            ImGui.SameLine();
            if (ImGui.SmallButton("下移") && i < order.Count - 1)
            {
                (order[i + 1], order[i]) = (order[i], order[i + 1]);
                changed = true;
            }

            ImGui.PopID();
        }

        ImGui.PopID();
    }

    /// <summary>绘制 DPS 职业顺序（列表较长，用带滚动条的子区域显示）。</summary>
    private static void DrawDpsJobOrderEditor(string id, List<uint> order, ref bool changed)
    {
        ImGui.PushID(id);
        if (ImGui.BeginChild("##dpsJobList", new Vector2(0f, 150f), true))
        {
            for (var i = 0; i < order.Count; i++)
            {
                ImGui.PushID(i);
                ImGui.Text($"{i + 1}. {ActionCatalog.GetJobDisplayName(order[i])}");
                ImGui.SameLine();
                if (ImGui.SmallButton("上移") && i > 0)
                {
                    (order[i - 1], order[i]) = (order[i], order[i - 1]);
                    changed = true;
                }

                ImGui.SameLine();
                if (ImGui.SmallButton("下移") && i < order.Count - 1)
                {
                    (order[i + 1], order[i]) = (order[i], order[i + 1]);
                    changed = true;
                }

                ImGui.PopID();
            }
        }

        ImGui.EndChild();
        ImGui.PopID();
    }

    /// <summary>窗口本身不持有需要手动释放的资源；保留 Dispose 是为了与主窗口、插件的释放顺序一致。</summary>
    public void Dispose()
    {
    }
}
