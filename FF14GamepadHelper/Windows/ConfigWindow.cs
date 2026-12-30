using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using FF14GamepadHelper.Core;
using Glasswork;
using Glasswork.Backend;
using Glasswork.Dalamud;

namespace FF14GamepadHelper.Windows;

/// <summary>
/// 技能与策略窗口：只列出技能卡片和开关；技能策略在独立的可移动浮动窗口中编辑，
/// 插件级设置位于单独的 <see cref="PreferencesWindow"/>。
/// 使用 Glasswork 玻璃材质与控件；配色、磨砂、字号和文字对比度由 GlassAppearance 统一创建。
/// <para>
/// 每个技能组只保存自己的一份策略；调整某个技能不会影响其他技能（共享技能组会在使用它的职业间共用同一份设置）。
/// 所有修改立即写入配置并自动保存。
/// </para>
/// </summary>
public sealed class ConfigWindow : Window, IDisposable
{
    private readonly Configuration configuration;
    private readonly GamepadHelperController controller;
    private readonly GlassworkHost glassHost;

    private int selectedJobProfileIndex;
    private bool userSelectedJobProfile;
    private int skillFilter;

    // 策略编辑器各分区的逻辑高度：首次给一个宽松估计，渲染后按内容自动贴合。
    private float sortSectionHeight = 260f;
    private float jobOrderSectionHeight = 420f;

    private readonly PolicyDialogWindow policyDialog;

    public ConfigWindow(Configuration configuration, GamepadHelperController controller, GlassworkHost glassHost)
        : base("技能与策略###FF14GamepadHelperConfig", ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar)
    {
        this.configuration = configuration;
        this.controller = controller;
        this.glassHost = glassHost;
        this.AllowBackgroundBlur = false;
        this.policyDialog = new PolicyDialogWindow(
            configuration,
            glassHost,
            this.DrawPolicyEditorContent,
            () => this.IsOpen);

        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(760, 600),
            MaximumSize = new Vector2(1400, 1000),
        };
        this.Size = new Vector2(960, 900);
        this.SizeCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>技能设置浮动窗口；由插件注册到 WindowSystem。</summary>
    public PolicyDialogWindow PolicyDialog => this.policyDialog;

    /// <summary>打开技能与策略窗口并请求聚焦。</summary>
    public void Open()
    {
        this.IsOpen = true;
        this.RequestFocus = true;
    }

    /// <summary>绘制技能与策略窗口。</summary>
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
        Gw.Heading("技能与策略"u8);
        Gw.Divider();

        var changed = this.DrawSkillsPage(config, look);

        if (changed)
        {
            config.Normalize();
            config.Save();
        }
    }

    /// <summary>技能列表：职业/筛选、启用统计、技能卡片；策略编辑在点击“设置”后弹出。</summary>
    private bool DrawSkillsPage(Configuration config, Look look)
    {
        var changed = false;
        var jobProfiles = ActionCatalog.GetJobProfiles();
        if (jobProfiles.Count == 0)
        {
            Gw.TextWrapped("当前插件没有可配置的技能组。"u8, TextRole.Body, look.SecondaryLabel);
            return false;
        }

        var currentJobId = this.controller.UiState.JobId;
        var currentLevel = this.controller.UiState.PlayerLevel;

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

        var jobLabels = jobProfiles.Select(profile => profile.DisplayName).ToArray();
        ImGui.SetNextItemWidth(340f * Frame.Scale);
        if (Gw.ComboBox(ref this.selectedJobProfileIndex, jobLabels, "职业"u8, true, "搜索职业"u8, "没有匹配的职业"u8))
        {
            this.userSelectedJobProfile = true;
        }

        if (this.selectedJobProfileIndex < 0 || this.selectedJobProfileIndex >= jobProfiles.Count)
        {
            this.selectedJobProfileIndex = 0;
        }

        var selectedProfile = jobProfiles[this.selectedJobProfileIndex];
        var groups = ActionCatalog.GetGroupsForJob(selectedProfile.JobId);
        if (currentJobId != 0 && currentJobId != selectedProfile.JobId)
        {
            Gw.TextWrapped(
                $"当前角色职业是 {this.controller.UiState.JobAbbreviation} Lv{currentLevel}；这里修改的是 {selectedProfile.DisplayName} 的配置。",
                TextRole.Callout,
                look.SecondaryLabel);
        }

        // 筛选胶囊（仿照截图里的“列表 / 分组”分段）。
        // 不再与职业下拉/提示文字共用一行：窗口变窄时不会被挤出可视区域。
        var filter = this.skillFilter;
        if (Gw.Segmented(ref filter, new[] { "全部", "已启用" }))
        {
            this.skillFilter = filter;
        }

        Gw.Text(
            $"已启用 {config.CountEnabledGroups(selectedProfile.JobId)} / {groups.Count} 个技能组",
            TextRole.Callout,
            look.SecondaryLabel);

        if (ButtonWithHoverFrame("全部启用", ButtonStyle.Tinted, look))
        {
            config.SetAllGroupsEnabled(selectedProfile.JobId, true);
            changed = true;
        }

        ImGui.SameLine();
        if (ButtonWithHoverFrame("全部关闭", ButtonStyle.Tinted, look))
        {
            config.SetAllGroupsEnabled(selectedProfile.JobId, false);
            changed = true;
        }

        ImGui.SameLine();
        if (ButtonWithHoverFrame("恢复推荐默认", ButtonStyle.Tinted, look))
        {
            config.RestoreJobDefaults(selectedProfile.JobId);
            changed = true;
        }

        var visibleCount = 0;
        for (var i = 0; i < groups.Count; i++)
        {
            if (this.skillFilter == 0 || config.IsGroupEnabled(groups[i]))
            {
                visibleCount++;
            }
        }

        if (visibleCount == 0)
        {
            Gw.TextWrapped("这个筛选下没有技能组。"u8, TextRole.Body, look.SecondaryLabel);
            return changed;
        }

        if (ImGui.BeginChild("##FF14GamepadHelperSkillCards", new Vector2(0f, 0f), false, ImGuiWindowFlags.NoBackground))
        {
            for (var i = 0; i < groups.Count; i++)
            {
                var group = groups[i];
                if (this.skillFilter == 1 && !config.IsGroupEnabled(group))
                {
                    continue;
                }

                changed |= this.DrawSkillCard(group, config, look, currentJobId == selectedProfile.JobId && currentLevel < group.Level);
            }
        }

        ImGui.EndChild();
        return changed;
    }

    /// <summary>一个技能卡片：名称、策略摘要、启用开关与“设置”按钮。</summary>
    private bool DrawSkillCard(ActionGroup group, Configuration config, Look look, bool notLearned)
    {
        var changed = false;
        if (Gw.BeginCard(10f))
        {
            var summary = TargetPolicyDefaults.Describe(config.GetGroupPolicy(group));
            var subtitle = $"{ActionCatalog.GetCategoryDisplayName(group.Category)} · Lv{group.Level}"
                + (notLearned ? " · 未学会" : string.Empty)
                + $" · {summary}";
            Gw.BeginRow(group.Name, subtitle, $"skillCard{group.Id}");

            var enabled = config.IsGroupEnabled(group);
            if (Gw.Toggle(ref enabled, "##enabled"))
            {
                config.SetGroupEnabled(group, enabled);
                changed = true;
            }

            ImGui.SameLine();
            if (ButtonWithHoverFrame($"设置##settings{group.Id}", ButtonStyle.Tinted, look))
            {
                this.policyDialog.Open(group);
            }

            Gw.EndRow();
        }

        Gw.EndCard();
        return changed;
    }

    /// <summary>“插件设置”页面：界面（磨砂/字号）、技能接管规则、风险提醒与恢复全部默认。</summary>
    /// <summary>绘制某个技能组的策略编辑内容（由技能设置浮动窗口承载，不在主页面展示）。</summary>
    private bool DrawPolicyEditorContent(ActionGroup group, Look look)
    {
        var config = this.configuration;
        var working = config.GetGroupPolicy(group).Normalized(group.Category);
        var policyChanged = false;
        var resetRequested = false;
        var isTankSkill = group.JobIds.Any(jobId => JobRules.GetRole(jobId) == PartyRole.Tank);
        // ----- 固定给 T -----
        var tankLabels = TargetPolicyDefaults.AllTankPreferences
            .Select(TargetPolicyDefaults.GetTankPreferenceDisplayName)
            .ToArray();
        var tankIndex = Array.IndexOf(TargetPolicyDefaults.AllTankPreferences, working.TankPreference);
        if (tankIndex < 0)
        {
            tankIndex = 0;
        }

        ImGui.SetNextItemWidth(220f * Frame.Scale);
        if (Gw.ComboBox(ref tankIndex, tankLabels, "固定给 T"u8))
        {
            working.TankPreference = TargetPolicyDefaults.AllTankPreferences[Math.Clamp(tankIndex, 0, TargetPolicyDefaults.AllTankPreferences.Length - 1)];
            policyChanged = true;
        }

        ImGui.SameLine();
        var tankHelp = "优先给 T：有合格 T 就只选 T，没有则回退。\n只给 T：没有合格 T 则取消。";
        if (isTankSkill)
        {
            tankHelp += "\n自己是 T：开关开启时，职业顺序优先另一位 T。";
        }

        Gw.IconButton(
            "\uF059",
            ButtonStyle.Plain,
            ButtonSize.Regular,
            tankHelp,
            look.SecondaryLabel);

        var hint = TankPreferenceHint(working.TankPreference);
        if (!string.IsNullOrEmpty(hint))
        {
            Gw.TextWrapped(hint, TextRole.Callout, look.SecondaryLabel);
        }

        if (isTankSkill)
        {
            Gw.BeginRow("自己是 T 时优先另一位 T", id: "preferOtherTank");
            var preferOtherTank = working.PreferOtherTank;
            if (Gw.Toggle(ref preferOtherTank, "##preferOtherTank"))
            {
                working.PreferOtherTank = preferOtherTank;
                policyChanged = true;
            }

            Gw.EndRow();
        }

        Gw.Divider();

        // 排序依据和各个顺序编辑器里的文字加粗；绘制完这些分区后恢复原来的字重。
        var regularType = look.Type;
        look.Type = GlassAppearance.CreateBoldFrameType(regularType);

        // ----- 排序依据 -----
        DrawFramedSection("##FF14GamepadHelperSortSection", ref this.sortSectionHeight, look, () =>
        {
            Gw.Text("排序依据（从上到下依次比较）", TextRole.Callout, look.SecondaryLabel);
            for (var i = 0; i < working.SortOrder.Count; i++)
            {
                var key = working.SortOrder[i];
                var removed = false;

                DrawRowHoverWash(look);
                Gw.BeginRow(
                    $"{i + 1}. {TargetPolicyDefaults.GetSortKeyDisplayName(key)}",
                    id: $"sort{key}");

                if (ButtonWithHoverFrame($"上移##sortUp{key}", ButtonStyle.Plain, look) && i > 0)
                {
                    (working.SortOrder[i - 1], working.SortOrder[i]) = (working.SortOrder[i], working.SortOrder[i - 1]);
                    policyChanged = true;
                }

                ImGui.SameLine();
                if (ButtonWithHoverFrame($"下移##sortDown{key}", ButtonStyle.Plain, look) && i < working.SortOrder.Count - 1)
                {
                    (working.SortOrder[i + 1], working.SortOrder[i]) = (working.SortOrder[i], working.SortOrder[i + 1]);
                    policyChanged = true;
                }

                if (working.SortOrder.Count > 1)
                {
                    ImGui.SameLine();
                    if (ButtonWithHoverFrame($"移除##sortRemove{key}", ButtonStyle.Plain, look))
                    {
                        working.SortOrder.RemoveAt(i);
                        policyChanged = true;
                        removed = true;
                    }
                }

                Gw.EndRow();
                if (removed)
                {
                    break;
                }
            }

            // ----- 可添加的排序依据 -----
            var missingKeys = TargetPolicyDefaults.AllSortKeys
                .Where(key => !working.SortOrder.Contains(key))
                .ToArray();
            if (missingKeys.Length > 0)
            {
                Gw.Text("添加排序依据：", TextRole.Callout, look.SecondaryLabel);
                ImGui.SameLine();
                for (var i = 0; i < missingKeys.Length; i++)
                {
                    var key = missingKeys[i];
                    if (i > 0)
                    {
                        ImGui.SameLine();
                    }

                    if (ButtonWithHoverFrame($"{TargetPolicyDefaults.GetSortKeyShortName(key)}##sortAdd{key}", ButtonStyle.Tinted, look))
                    {
                        working.SortOrder.Add(key);
                        policyChanged = true;
                    }
                }
            }
        });

        // ----- 各排序依据的具体顺序 -----
        var jobOrderActive = working.SortOrder.Contains(TargetSortKey.JobOrder);
        if (jobOrderActive || working.ExcludedJobs.Count > 0)
        {
            DrawFramedSection("##FF14GamepadHelperJobOrderSection", ref this.jobOrderSectionHeight, look, () =>
            {
                Gw.Text(
                    jobOrderActive ? "职业顺序（前面的优先）" : "职业顺序（未加入排序；删除仍生效）",
                    TextRole.Callout,
                    look.SecondaryLabel);
                DrawJobOrderEditor(working.JobOrder, working.ExcludedJobs, ref policyChanged, look);
            });
        }

        look.Type = regularType;

        Gw.Divider();

        // ----- 血量阈值 -----
        Gw.BeginRow("启用血量阈值", id: "thresholdOn");
        var useThreshold = working.UseThreshold;
        if (Gw.Toggle(ref useThreshold, "##useThreshold"))
        {
            working.UseThreshold = useThreshold;
            policyChanged = true;
        }

        Gw.EndRow();

        if (working.UseThreshold)
        {
            Gw.BeginRow("阈值（%）", id: "thresholdValue");
            ImGui.SetNextItemWidth(220f * Frame.Scale);
            var threshold = working.ThresholdPercent;
            if (Gw.Slider(ref threshold, 1, 100, "##threshold", 1, "0"))
            {
                working.ThresholdPercent = threshold;
                policyChanged = true;
            }

            Gw.EndRow();
        }

        if (ButtonWithHoverFrame("恢复此技能默认策略", ButtonStyle.Tinted, look))
        {
            resetRequested = true;
        }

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

    /// <summary>
    /// 比普通按钮更容易看清悬停状态：悬停时在胶囊边界外再画一圈强调色描边。
    /// Glasswork 的 Plain 按钮本来有椭圆悬停底色，Tinted 按钮没有悬停底色变化；
    /// 描边让两种按钮的反馈都更明显。本窗口的 Tinted/Plain 操作按钮统一走这个方法。
    /// </summary>
    private static bool ButtonWithHoverFrame(string label, ButtonStyle style, Look look)
    {
        var pressed = Gw.Button(label, style, ButtonSize.Regular);
        if (ImGui.IsItemHovered())
        {
            var accent = look.Accent;
            var color = ImGui.GetColorU32(new Vector4(accent.R, accent.G, accent.B, accent.A));
            // Glasswork 的按钮命中区高度是 MinHit，而实际胶囊高度是 ControlHeight；
            // 以命中区中心为基准，按真实按钮尺寸（并预留悬停放大）绘制描边。
            var hitMin = ImGui.GetItemRectMin();
            var hitMax = ImGui.GetItemRectMax();
            var center = (hitMin + hitMax) * 0.5f;
            var lift = 1f + look.HoverLift;
            var halfSize = new Vector2(
                (hitMax.X - hitMin.X) * 0.5f * lift,
                look.ControlHeight * Frame.Scale * 0.5f * lift);
            var min = center - halfSize;
            var max = center + halfSize;
            var rounding = halfSize.Y;
            ImGui.GetWindowDrawList().AddRect(
                min,
                max,
                color,
                rounding,
                ImDrawFlags.None,
                MathF.Max(2f, 2f * Frame.Scale));
        }

        return pressed;
    }

    /// <summary>
    /// 用简单矩形边框包住一个策略设置分区。内部放在透明子窗口中，沿用子窗口的内边距，
    /// 使内容不贴边；下一帧按实际内容高度自动贴合。边框与主窗口的“控制”/表格框一致：
    /// 无填充、直角、沿用 Look.PanelBorder 颜色与粗细。
    /// </summary>
    private static void DrawFramedSection(string id, ref float heightLogical, Look look, Action drawContent)
    {
        var width = ImGui.GetContentRegionAvail().X;
        var topLeft = ImGui.GetCursorScreenPos();
        var heightPx = MathF.Max(60f, heightLogical) * Frame.Scale;

        if (ImGui.BeginChild(
                id,
                new Vector2(width, heightPx),
                false,
                ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            drawContent();

            var style = ImGui.GetStyle();
            var measured = ImGui.GetCursorPosY() - style.ItemSpacing.Y + style.WindowPadding.Y;
            heightLogical = MathF.Ceiling(measured / Frame.Scale) + 1f;
        }

        ImGui.EndChild();
        DrawOutline(topLeft, topLeft + new Vector2(width, heightPx), look);
    }

    /// <summary>在当前窗口绘制一个无填充的矩形边框。</summary>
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

    /// <summary>
    /// 给当前正在布局的一行画悬停底色；高度与 Glasswork 的无副标题行一致，
    /// 宽度铺满内容区并沿用表格行的内缩和圆角，让鼠标经过排序依据/顺序行时整行高亮。
    /// </summary>
    private static void DrawRowHoverWash(Look look)
    {
        if (!ImGui.IsWindowHovered())
        {
            return;
        }

        var mouse = ImGui.GetMousePos();
        var topLeft = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var rowHeight = MathF.Max(
            look.RowHeight,
            look.Type.LineHeight(TextRole.Body) + 2f * look.SpaceSmall) * Frame.Scale;
        var inset = look.SpaceExtraSmall * Frame.Scale;
        var rowTop = topLeft.Y;
        var rowBottom = rowTop + rowHeight;
        if (mouse.X < topLeft.X + inset || mouse.X > topLeft.X + width - inset || mouse.Y < rowTop || mouse.Y > rowBottom)
        {
            return;
        }

        var fill = look.SecondaryFill;
        var color = ImGui.GetColorU32(new Vector4(fill.R, fill.G, fill.B, fill.A));
        ImGui.GetWindowDrawList().AddRectFilled(
            new Vector2(topLeft.X + inset, rowTop),
            new Vector2(topLeft.X + width - inset, rowBottom),
            color,
            look.RadiusSmall * Frame.Scale,
            ImDrawFlags.None);
    }

    private static string TankPreferenceHint(TankPreference preference)
    {
        return preference switch
        {
            TankPreference.PreferTank => "没有合格 T 时回退到全部候选。",
            TankPreference.TankOnly => "没有合格 T 时取消本次按键。",
            _ => string.Empty,
        };
    }

    /// <summary>绘制全部职业顺序（带滚动条的 Glasswork 表格）；已删除的职业可在这里恢复。</summary>
    private static void DrawJobOrderEditor(List<uint> order, List<uint> excludedJobs, ref bool changed, Look look)
    {
        const GwTableFlags tableFlags = GwTableFlags.ScrollY | GwTableFlags.Zebra;
        if (!Gw.BeginTable("##FF14GamepadHelperJobOrder"u8, 3, tableFlags, new Vector2(0f, 180f)))
        {
            return;
        }

        Gw.TableColumn("序号"u8, 56f, false);
        Gw.TableColumn("职业"u8, 1.6f, true);
        Gw.TableColumn("调整"u8, 330f, false);
        Gw.TableHeaders();

        var visibleRow = 0;
        for (var i = 0; i < order.Count; i++)
        {
            var jobId = order[i];
            if (excludedJobs.Contains(jobId))
            {
                continue;
            }

            Gw.TableRow(visibleRow, false);

            Gw.TableCell();
            Gw.Text($"{visibleRow + 1}", TextRole.Callout, look.SecondaryLabel);

            Gw.TableCell();
            Gw.Text(ActionCatalog.GetJobDisplayName(jobId), TextRole.Body);

            Gw.TableCell();
            var previous = FindPreviousIncluded(order, excludedJobs, i);
            var next = FindNextIncluded(order, excludedJobs, i);
            if (ButtonWithHoverFrame($"上移##jobUp{jobId}", ButtonStyle.Plain, look) && previous >= 0)
            {
                (order[previous], order[i]) = (order[i], order[previous]);
                changed = true;
            }

            ImGui.SameLine();
            if (ButtonWithHoverFrame($"下移##jobDown{jobId}", ButtonStyle.Plain, look) && next >= 0)
            {
                (order[next], order[i]) = (order[i], order[next]);
                changed = true;
            }

            ImGui.SameLine();
            if (ButtonWithHoverFrame($"删除##jobRemove{jobId}", ButtonStyle.Plain, look))
            {
                excludedJobs.Add(jobId);
                changed = true;
            }

            visibleRow++;
        }

        Gw.EndTable();

        if (excludedJobs.Count > 0)
        {
            Gw.Text("已删除的职业（可恢复）", TextRole.Callout, look.SecondaryLabel);
            if (Gw.BeginTable("##FF14GamepadHelperExcludedJobs"u8, 2, tableFlags, new Vector2(0f, 120f)))
            {
                Gw.TableColumn("职业"u8, 1.6f, true);
                Gw.TableColumn("恢复"u8, 120f, false);
                Gw.TableHeaders();

                var excludedRow = 0;
                for (var i = 0; i < order.Count; i++)
                {
                    var jobId = order[i];
                    if (!excludedJobs.Contains(jobId))
                    {
                        continue;
                    }

                    Gw.TableRow(excludedRow, false);

                    Gw.TableCell();
                    Gw.Text(ActionCatalog.GetJobDisplayName(jobId), TextRole.Body);

                    Gw.TableCell();
                    if (ButtonWithHoverFrame($"恢复##jobRestore{jobId}", ButtonStyle.Tinted, look))
                    {
                        excludedJobs.Remove(jobId);
                        changed = true;
                    }

                    excludedRow++;
                }

                Gw.EndTable();
            }
        }
    }

    private static int FindPreviousIncluded(List<uint> order, List<uint> excludedJobs, int index)
    {
        for (var i = index - 1; i >= 0; i--)
        {
            if (!excludedJobs.Contains(order[i]))
            {
                return i;
            }
        }

        return -1;
    }

    private static int FindNextIncluded(List<uint> order, List<uint> excludedJobs, int index)
    {
        for (var i = index + 1; i < order.Count; i++)
        {
            if (!excludedJobs.Contains(order[i]))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>窗口本身不持有需要手动释放的资源；保留 Dispose 是为了与主窗口、插件的释放顺序一致。</summary>
    public void Dispose()
    {
        this.policyDialog.Dispose();
    }
}
