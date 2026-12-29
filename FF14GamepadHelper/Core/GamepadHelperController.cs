using System;
using System.Collections.Generic;
using System.Globalization;

using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace FF14GamepadHelper.Core;

/// <summary>
/// FF14手柄助手 的“大脑”：在玩家真正按下指向性队友技能时，按技能组和目标策略接管目标。
/// <para>
/// 这个类<b>不会</b>在后台替你放技能。它的工作方式是：
/// <list type="number">
/// <item>通过 <c>Hook&lt;ActionManager.Delegates.UseAction&gt;</c> 监听玩家按下技能的那一刻；</item>
/// <item>用 <see cref="ActionCatalog"/> 的完整动作表把动作 ID（包括派生形态）归到技能组；</item>
/// <item>检查总开关、技能组开关、职业与等级、距离与战斗状态；</item>
/// <item>用该技能组自己的 <see cref="TargetPolicy"/> 和 <see cref="AllyTargetSelector"/> 选队友；</item>
/// <item>施法前检查 MP；复活类别在满足条件时可以先放即刻咏唱，并在下一次更新只续放玩家按下的那一次复活。</item>
/// </list>
/// </para>
/// <para>
/// 线程模型：框架回调和钩子回调都在游戏主线程执行，<see cref="UiState"/> 也在同一线程读写，
/// 因此不需要加锁。不要从后台线程调用钩子 Original 或读取 Dalamud 服务。
/// </para>
/// <para>
/// 设计取舍：
/// <list type="bullet">
/// <item>只接管玩家主动按下的技能；没有玩家操作时不会自动施放任何技能；</item>
/// <item>总开关、技能组开关任一关闭都会原样放行；</item>
/// <item>没有小队时只允许复活扫描附近玩家，其他指向性队友技能一律放行；</item>
/// <item>没有符合策略的目标时取消这次支持的按键，不交给游戏自带的默认选目标；</item>
/// <item>MP 不足时完全拦截这次施法，复活也不会先放即刻咏唱；</item>
/// <item>即刻咏唱只在“玩家按下复活类别技能、并且游戏允许”时自动使用；</item>
/// <item>固定搭档（ContentId 匹配）暂时隐藏；相关代码保留以便后续恢复。</item>
/// </list>
/// </para>
/// </summary>
public sealed unsafe class GamepadHelperController : IDisposable
{
    /// <summary>界面状态的刷新间隔（毫秒）。</summary>
    private const long UpdateIntervalMs = 100;

    /// <summary>同一条错误日志最少间隔这么久才重复记录一次（毫秒），防止刷屏。</summary>
    private const long ErrorLogIntervalMs = 5000;

    /// <summary>一次“按下技能”的反馈在界面上至少保留这么久（毫秒）。</summary>
    private const long StatusMessageLifetimeMs = 5000;

    /// <summary>即刻咏唱后等待下一次更新去继续复活的超时时间（毫秒）。</summary>
    private const long PendingRaiseLifetimeMs = 1500;

    private readonly Configuration configuration;
    private readonly IFramework framework;
    private readonly IClientState clientState;
    private readonly IPlayerState playerState;
    private readonly IObjectTable objectTable;
    private readonly ICondition condition;
    private readonly IDataManager dataManager;
    private readonly IPluginLog log;
    private readonly PartySnapshotBuilder snapshotBuilder;

    /// <summary>技能名称缓存：技能 ID → 游戏内本地化名称。主线程使用，不需要锁。</summary>
    private readonly Dictionary<uint, string> actionNameCache = new();

    /// <summary>技能 MP 消耗缓存：技能 ID → 消耗的 MP。主线程使用，不需要锁。</summary>
    private readonly Dictionary<uint, int> actionMpCostCache = new();

    /// <summary>游戏 ActionManager.UseAction 的钩子；安装失败时为 null。</summary>
    private Hook<ActionManager.Delegates.UseAction>? useActionHook;

    /// <summary>钩子是否已安装并启用。安装失败时插件只保留界面状态显示。</summary>
    private bool hookReady;

    /// <summary>钩子安装失败时的中文原因；为空表示没有这类错误。</summary>
    private string hookError = string.Empty;

    /// <summary>
    /// 玩家按下复活、我们已成功使用即刻咏唱后，等待下一次更新继续这一次复活。
    /// 只会保存“玩家刚刚按下的那一次复活”，不是自动战斗循环。
    /// </summary>
    private PendingRaise? pendingRaise;

    /// <summary>最近一次接管操作的中文反馈，显示在窗口中。</summary>
    private string hookMessage = string.Empty;

    /// <summary>最近一次接管反馈发生的时间（Environment.TickCount64 毫秒）。</summary>
    private long hookMessageAt;

    private long lastEvaluateAt;
    private long lastErrorLogAt;
    private long lastHookErrorLogAt;
    private bool disposed;

    /// <summary>当前界面要显示的状态快照。每次更新整体替换，窗口不会读到一半新一半旧的数据。</summary>
    public UiState UiState { get; private set; } = UiState.Empty;

    /// <summary>给设置窗口和命令用的配置对象。</summary>
    public Configuration Configuration => this.configuration;

    /// <summary>
    /// 创建控制器。所有 Dalamud 服务都由 <see cref="Plugin"/> 通过构造参数传入，
    /// 让依赖关系在代码中一目了然，也方便测试时替换。
    /// </summary>
    public GamepadHelperController(
        Configuration configuration,
        IFramework framework,
        IClientState clientState,
        IPlayerState playerState,
        IPartyList partyList,
        IObjectTable objectTable,
        ICondition condition,
        IDataManager dataManager,
        IPluginLog log,
        IGameInteropProvider gameInteropProvider)
    {
        this.configuration = configuration;
        this.framework = framework;
        this.clientState = clientState;
        this.playerState = playerState;
        this.objectTable = objectTable;
        this.condition = condition;
        this.dataManager = dataManager;
        this.log = log;
        this.snapshotBuilder = new PartySnapshotBuilder(partyList, objectTable, playerState);

        // 安装钩子。钩子是“玩家按下技能时把目标换掉”的关键，因此失败时要让用户知道：
        // 插件仍然可以显示技能组状态，但按下的技能会使用游戏原本的目标，不会悄悄失效。
        Hook<ActionManager.Delegates.UseAction>? hook = null;
        try
        {
            hook = gameInteropProvider.HookFromAddress<ActionManager.Delegates.UseAction>(
                ActionManager.Addresses.UseAction.Value,
                this.UseActionDetour);
            hook.Enable();
            this.useActionHook = hook;
            this.hookReady = true;
            this.log.Information("[FF14手柄助手] 技能目标接管已启用：按下已启用接管的指向性队友技能时按策略替换目标。");
        }
        catch (Exception ex)
        {
            hook?.Dispose();
            this.useActionHook = null;
            this.hookReady = false;
            this.hookError = "技能目标接管初始化失败：插件仍会显示技能组状态，但按下的技能会使用游戏原本的目标。";
            this.log.Error(ex, "[FF14手柄助手] 无法安装 ActionManager.UseAction 钩子");
        }

        this.framework.Update += this.OnFrameworkUpdate;
    }

    /// <summary>
    /// 由 <see cref="IFramework.Update"/> 每帧触发。这里只做节流和异常保护，
    /// 真正的逻辑在 <see cref="Update"/> 中。
    /// </summary>
    private void OnFrameworkUpdate(IFramework framework)
    {
        if (this.disposed)
        {
            return;
        }

        var now = Environment.TickCount64;
        if (now - this.lastEvaluateAt < UpdateIntervalMs)
        {
            return;
        }

        this.lastEvaluateAt = now;

        try
        {
            this.Update(now);
        }
        catch (Exception ex)
        {
            // 异常绝不能冒泡到游戏主循环，否则会直接影响战斗。限频记录并给出界面提示。
            if (now - this.lastErrorLogAt >= ErrorLogIntervalMs)
            {
                this.lastErrorLogAt = now;
                this.log.Error(ex, "[FF14手柄助手] 刷新界面状态时发生异常");
            }

            this.UiState = new UiState
            {
                Members = UiState.Empty.Members,
                StatusText = "刷新 FF14手柄助手 技能组状态时发生异常，详情请查看插件日志（/xllog）。",
            };
        }
    }

    /// <summary>
    /// 生成界面状态。注意：这里不施放任何技能（只有“已按下复活 + 已使用即刻咏唱”时才会在
    /// <see cref="ProcessPendingRaise"/> 中继续那一次复活）。
    /// </summary>
    private void Update(long now)
    {
        // 先处理“玩家已按下复活、即刻咏唱也已经放出去”的收尾。
        this.ProcessPendingRaise(now);

        if (!this.clientState.IsLoggedIn || !this.playerState.IsLoaded)
        {
            this.UiState = new UiState { StatusText = "尚未登录游戏，或角色数据还没有加载完成。" };
            return;
        }

        if (this.clientState.IsGPosing)
        {
            this.UiState = new UiState { StatusText = "正在 GPose 中，不会接管技能。" };
            return;
        }

        if (this.IsInCutsceneOrTransition())
        {
            this.UiState = new UiState { StatusText = "正在切换区域或观看过场动画，不会接管技能。" };
            return;
        }

        var localPlayer = this.objectTable.LocalPlayer;
        if (localPlayer == null)
        {
            this.UiState = new UiState { StatusText = "暂时读不到自己的角色数据，请稍候。" };
            return;
        }

        var (jobId, level, jobAbbreviation) = this.snapshotBuilder.GetLocalPlayerSummary();
        var inParty = this.snapshotBuilder.IsInParty;
        var partyMembers = this.snapshotBuilder.Build();

        // 没组队时：附近倒地玩家只用于复活扫描和界面展示；其他指向性队友技能在无小队时会放行。
        var nearbyDeadPlayers = inParty
            ? Array.Empty<PartyMemberSnapshot>()
            : this.snapshotBuilder.BuildNearbyDeadPlayers();

        IReadOnlyList<PartyMemberSnapshot> members = partyMembers;
        if (!inParty && nearbyDeadPlayers.Count > 0)
        {
            var combined = new List<PartyMemberSnapshot>(nearbyDeadPlayers.Count + partyMembers.Count);
            combined.AddRange(nearbyDeadPlayers);
            combined.AddRange(partyMembers);
            members = combined;
        }

        var actionGroups = this.BuildActionGroupEntries(jobId, level);
        var statusText = this.BuildIdleStatus(now, inParty, jobId, level);

        this.Publish(members, jobId, jobAbbreviation, level, actionGroups, statusText);
    }

    /// <summary>为当前职业生成主窗口/设置窗口要显示的技能组摘要。</summary>
    private IReadOnlyList<UiActionGroupEntry> BuildActionGroupEntries(uint jobId, int level)
    {
        var groups = ActionCatalog.GetGroupsForJob(jobId);
        var entries = new List<UiActionGroupEntry>(groups.Count);
        for (var i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            entries.Add(new UiActionGroupEntry
            {
                GroupId = group.Id,
                Name = group.Name,
                CategoryName = ActionCatalog.GetCategoryDisplayName(group.Category),
                PolicyName = TargetPolicyDefaults.Describe(this.configuration.GetGroupPolicy(group)),
                Level = group.Level,
                Enabled = this.configuration.IsGroupEnabled(group),
                Available = ActionCatalog.IsGroupAvailableForJob(group, jobId, level),
            });
        }

        return entries;
    }

    /// <summary>
    /// 构造“当前没有正在进行的操作时”界面显示的中文状态。
    /// 这里只解释当前状态，不参与技能施放。
    /// </summary>
    private string BuildIdleStatus(long now, bool inParty, uint jobId, int level)
    {
        if (!string.IsNullOrEmpty(this.hookError))
        {
            return this.hookError;
        }

        if (!this.hookReady)
        {
            return "技能目标接管尚未就绪：当前只显示技能组状态，按下的技能会按游戏原本的目标执行。";
        }

        if (!this.configuration.Enabled)
        {
            return "总开关已关闭：按下的技能会使用游戏原本的目标。";
        }

        var groups = ActionCatalog.GetGroupsForJob(jobId);
        if (groups.Count == 0)
        {
            return "当前职业没有插件支持的指向性队友技能：不会接管任何技能。";
        }

        // 最近一次按技能的反馈优先保留几秒，让玩家能看清“到底选了谁/为什么没选”。
        if (now - this.hookMessageAt <= StatusMessageLifetimeMs && !string.IsNullOrEmpty(this.hookMessage))
        {
            return this.hookMessage;
        }

        if (this.configuration.OnlyInCombat && !this.condition[ConditionFlag.InCombat])
        {
            return "当前不在战斗中（已开启“仅在战斗中接管”），按下的技能会交给游戏原本的逻辑。";
        }

        if (!inParty)
        {
            return this.HasEnabledSoloRaise(jobId, level)
                ? "待机（无小队）：按下已启用的复活技能时，会在 30 米内扫描倒地且没有复活标记的玩家；其他指向性队友技能交给游戏。不会自动放技能。"
                : "待机（无小队）：当前不会接管技能；只有开启的复活扫描会在无小队时接管。不会自动放技能。";
        }

        var enabledAvailable = 0;
        for (var i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            if (ActionCatalog.IsGroupAvailableForJob(group, jobId, level)
                && this.configuration.IsGroupEnabled(group))
            {
                enabledAvailable++;
            }
        }

        if (enabledAvailable == 0)
        {
            return "待机：当前等级还没有已启用的技能组。请在设置页启用要接管的技能组。";
        }

        return "待机：按下已启用接管的技能时，会按技能组绑定的目标策略替换目标。不会自动放技能。";
    }

    /// <summary>是否存在“无小队时也能扫描附近倒地玩家”的已启用复活技能组。</summary>
    private bool HasEnabledSoloRaise(uint jobId, int level)
    {
        if (!this.configuration.RaiseWithoutParty)
        {
            return false;
        }

        var groups = ActionCatalog.GetGroupsForJob(jobId);
        for (var i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            if (group.Category == AllyActionCategory.Raise
                && ActionCatalog.IsGroupAvailableForJob(group, jobId, level)
                && this.configuration.IsGroupEnabled(group))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 钩住 <c>ActionManager.UseAction</c>。这是整个插件的关键入口：
    /// 玩家按下技能（手柄/热键/宏）时，游戏会调用它；我们在这里决定是原样放行还是替换目标。
    /// </summary>
    private bool UseActionDetour(
        ActionManager* self,
        ActionType actionType,
        uint actionId,
        ulong targetId,
        uint extraParam,
        ActionManager.UseActionMode mode,
        uint comboRouteId,
        bool* outOptAreaTargeted)
    {
        var hook = this.useActionHook;
        if (hook == null || this.disposed)
        {
            return false;
        }

        // 只管普通“技能”；道具、冲刺、疾跑、派生结果之外的触发按钮等一律不碰。
        // 注意：星极超流（会变为苏生之炎）/ 出卡 I–III 本身不进入接管表；它们生成的苏生之炎 / 出卡结果才在 TargetActionIds 中。
        if (actionType != ActionType.Action || !ActionCatalog.TryGetInterceptGroup(actionId, out var group))
        {
            return hook.Original(self, actionType, actionId, targetId, extraParam, mode, comboRouteId, outOptAreaTargeted);
        }

        var now = Environment.TickCount64;
        var actionName = this.GetActionName(actionId);
        var categoryLabel = ActionCatalog.GetCategoryDisplayName(group.Category);

        // 入口日志：只要按下的是可接管表中的动作，就先记录一行。
        // 这样即使后续被放行或取消，也能在日志里确认钩子确实收到了这次按键。
        this.log.Information(
            "[FF14手柄助手] 收到可接管技能：{Category}「{ActionName}」#{ActionId}（技能组「{GroupName}」），传入目标 ID={TargetId}。",
            categoryLabel,
            actionName,
            actionId,
            group.Name,
            targetId);

        // 玩家又按下了一个相关技能：之前“即刻咏唱后自动继续复活”的待办作废，
        // 让这次新按键成为当前操作。
        if (this.pendingRaise is { } oldPending)
        {
            this.log.Information(
                "[FF14手柄助手] 收到新的可接管技能 #{ActionId}，取消上一笔等待续放的复活「{OldActionName}」#{OldActionId}（目标 {OldTargetName}）。",
                actionId,
                this.GetActionName(oldPending.ActionId),
                oldPending.ActionId,
                oldPending.TargetName);
            this.pendingRaise = null;
        }

        // 关闭、过场、PVP、类别开关、技能组开关、单人等情况：完全不改变游戏行为。
        if (this.ShouldLetGameHandle(group, out var passThroughReason))
        {
            this.LogPassThrough(actionId, actionName, group, passThroughReason);
            return hook.Original(self, actionType, actionId, targetId, extraParam, mode, comboRouteId, outOptAreaTargeted);
        }

        var localPlayer = this.objectTable.LocalPlayer;
        if (localPlayer == null || localPlayer.CurrentHp == 0)
        {
            // 读不到自己或自己已经倒地：没有判断意义，交给游戏处理。
            var localReason = localPlayer == null ? "暂时读不到自己的角色数据" : "自己当前已倒地";
            this.LogPassThrough(actionId, actionName, group, localReason);
            return hook.Original(self, actionType, actionId, targetId, extraParam, mode, comboRouteId, outOptAreaTargeted);
        }

        var policy = this.configuration.GetGroupPolicy(group);
        var policySummary = TargetPolicyDefaults.Describe(policy);

        // 选择目标。这里可能因为数据不可读或异常而决定“放行”；如果确定没有目标则拦截。
        AllyTargetSelection selection;
        string? targetPassThroughReason;
        try
        {
            selection = this.SelectTargetForPressedAction(group, policy, out targetPassThroughReason);
            if (targetPassThroughReason != null)
            {
                this.LogPassThrough(actionId, actionName, group, targetPassThroughReason);
                return hook.Original(self, actionType, actionId, targetId, extraParam, mode, comboRouteId, outOptAreaTargeted);
            }
        }
        catch (Exception ex)
        {
            this.HandleHookError(now, ex);
            return hook.Original(self, actionType, actionId, targetId, extraParam, mode, comboRouteId, outOptAreaTargeted);
        }

        var target = selection.Target;
        if (target == null)
        {
            // 组已启用但没有任何符合策略的候选：取消本次按键，而不是让游戏按原来的目标或随机目标施放。
            var reason = this.BuildNoTargetReason(group, policy, selection.CandidateCount);
            this.RecordHookMessage(now, $"已取消「{group.Name}」：{reason}。");
            this.LogCancel(actionId, actionName, group, policy, selection.CandidateCount, reason);
            return false;
        }

        // 法力检查：必须在任何“使用技能”的动作之前，包括即刻咏唱。
        // MP 消耗从技能表读取并换算：只有 PrimaryCostType == 3 才是 MP，
        // 且 PrimaryCostValue 以 100 MP 为单位（例如复活 24 即 2400 MP）。
        var requiredMp = Math.Max(0, this.GetActionMpCost(actionId));
        if (localPlayer.CurrentMp < (uint)requiredMp)
        {
            var reason = $"法力不足：「{actionName}」需要 {requiredMp} MP，当前只有 {localPlayer.CurrentMp} MP；不会使用即刻咏唱";
            this.RecordHookMessage(now, $"已取消{categoryLabel}「{actionName}」：{reason}。");
            this.LogCancel(actionId, actionName, group, policy, selection.CandidateCount, reason);
            return false;
        }

        // 从这里开始，我们要真正调用游戏原函数，需要小心处理“已经调用过 Original”的情况，
        // 避免出现异常时把同一个技能放两次。
        var originalInvoked = false;
        try
        {
            // 复活前自动使用即刻咏唱。注意：只在“玩家按下的就是复活类别技能”时才考虑，
            // 治疗、护盾、辅助和法力不足的情况都不会触发。
            var shouldUseSwiftcast = false;
            var swiftcastSkipReason = string.Empty;
            if (group.Category == AllyActionCategory.Raise)
            {
                shouldUseSwiftcast = this.CanUseSwiftcastNow(localPlayer, actionId, self, out swiftcastSkipReason);
                if (!shouldUseSwiftcast)
                {
                    this.log.Information(
                        "[FF14手柄助手] 本次复活「{ActionName}」#{ActionId}（技能组「{GroupName}」，策略「{PolicyName}」）不自动使用即刻咏唱：{Reason}；将继续按策略目标尝试。",
                        actionName,
                        actionId,
                        group.Name,
                        policySummary,
                        swiftcastSkipReason);
                }
            }

            var targetHpText = FormatHp(target);

            if (shouldUseSwiftcast)
            {
                var swiftcastName = this.GetActionName(JobRules.SwiftcastActionId);
                var areaTargeted = false;
                originalInvoked = true;
                var swiftcastSuccess = hook.Original(
                    self,
                    ActionType.Action,
                    JobRules.SwiftcastActionId,
                    localPlayer.GameObjectId,
                    0,
                    ActionManager.UseActionMode.None,
                    0,
                    &areaTargeted);

                if (swiftcastSuccess)
                {
                    // 不立刻在同一帧里继续复活：下一帧再放，既避开了游戏的动作锁定，
                    // 也让玩家在界面上看到“先咏唱、再复活”的两步过程。
                    this.pendingRaise = new PendingRaise(
                        actionId,
                        group.Id,
                        group.Name,
                        policySummary,
                        selection.CandidateCount,
                        target.TargetId,
                        target.Name,
                        targetHpText,
                        extraParam,
                        mode,
                        comboRouteId,
                        now + PendingRaiseLifetimeMs);
                    var message = $"你按下了复活「{actionName}」，已先使用即刻咏唱；下一次更新会自动对 {target.Name} 继续复活。";
                    this.RecordHookMessage(now, message);
                    this.log.Information(
                        "[FF14手柄助手] 为复活 {Name} 先使用了即刻咏唱「{SwiftcastName}」；下一次更新继续复活「{ActionName}」#{ActionId}（技能组「{GroupName}」，策略「{PolicyName}」，候选 {CandidateCount} 人）",
                        target.Name,
                        swiftcastName,
                        actionName,
                        actionId,
                        group.Name,
                        policySummary,
                        selection.CandidateCount);
                    return false;
                }

                // 即刻咏唱没放出去（目标/状态/冷却变化等）：不放弃，直接走普通复活，至少让玩家按下的技能生效。
                this.log.Warning("[FF14手柄助手] 尝试在复活前使用即刻咏唱失败，将直接尝试按策略目标施放复活。");
            }

            originalInvoked = true;
            var success = hook.Original(
                self,
                actionType,
                actionId,
                target.TargetId,
                extraParam,
                mode,
                comboRouteId,
                outOptAreaTargeted);

            var resultMessage = success
                ? $"已接管{categoryLabel}「{group.Name}」：{actionName} → {target.Name}（策略：{policySummary}）。"
                : $"已接管{categoryLabel}「{group.Name}」：{actionName} → {target.Name}（策略：{policySummary}），但游戏拒绝了这次施放。";
            this.RecordHookMessage(now, resultMessage);
            if (success)
            {
                this.log.Information(
                    "[FF14手柄助手] 接管{Category}「{ActionName}」#{ActionId}（技能组「{GroupName}」，策略「{PolicyName}」，候选 {CandidateCount} 人） → {TargetName} (ID={TargetId}，HP {TargetHp}%)：游戏接受了这次施放请求。",
                    categoryLabel,
                    actionName,
                    actionId,
                    group.Name,
                    policySummary,
                    selection.CandidateCount,
                    target.Name,
                    target.TargetId,
                    targetHpText);
            }
            else
            {
                this.log.Warning(
                    "[FF14手柄助手] 接管{Category}「{ActionName}」#{ActionId}（技能组「{GroupName}」，策略「{PolicyName}」，候选 {CandidateCount} 人） → {TargetName} (ID={TargetId}，HP {TargetHp}%)：游戏拒绝了这次施放请求。",
                    categoryLabel,
                    actionName,
                    actionId,
                    group.Name,
                    policySummary,
                    selection.CandidateCount,
                    target.Name,
                    target.TargetId,
                    targetHpText);
            }

            return success;
        }
        catch (Exception ex)
        {
            this.HandleHookError(now, ex);
            if (originalInvoked)
            {
                // 已经调用过游戏原函数，绝不能再次调用，否则可能导致重复施法。
                return false;
            }

            // 还没有调用原函数，交回游戏原本的逻辑，至少不吞掉玩家的按键。
            return hook.Original(self, actionType, actionId, targetId, extraParam, mode, comboRouteId, outOptAreaTargeted);
        }
    }

    /// <summary>
    /// 判断是否要把玩家这次按键完全交给游戏原逻辑（不做任何目标修改）。
    /// </summary>
    private bool ShouldLetGameHandle(ActionGroup group, out string reason)
    {
        reason = string.Empty;

        if (!this.configuration.Enabled)
        {
            reason = "总开关已关闭";
            return true;
        }

        if (!this.clientState.IsLoggedIn || !this.playerState.IsLoaded)
        {
            reason = "尚未登录游戏，或角色数据还没有加载完成";
            return true;
        }

        if (this.clientState.IsPvP)
        {
            reason = "当前在 PvP 区域";
            return true;
        }

        if (this.clientState.IsGPosing)
        {
            reason = "当前在 GPose 中";
            return true;
        }

        if (this.IsInCutsceneOrTransition())
        {
            reason = "当前在切换区域或观看过场动画";
            return true;
        }

        if (this.configuration.OnlyInCombat && !this.condition[ConditionFlag.InCombat])
        {
            reason = "已开启“仅在战斗中接管”，当前不在战斗中";
            return true;
        }

        var (jobId, level, _) = this.snapshotBuilder.GetLocalPlayerSummary();
        if (!ActionCatalog.IsGroupAvailableForJob(group, jobId, level))
        {
            reason = "当前职业或等级尚未学会该技能组";
            return true;
        }

        if (!this.configuration.IsGroupEnabled(group))
        {
            reason = "该技能组已关闭接管";
            return true;
        }

        var inParty = this.snapshotBuilder.IsInParty;

        // 单人时只有复活扫描可以接管；其余指向性队友技能放行，让玩家自己决定（例如自疗、上buff）。
        if (!inParty)
        {
            if (group.Category != AllyActionCategory.Raise)
            {
                reason = "没有小队时不接管该技能组（仅复活扫描可在无小队时接管）";
                return true;
            }

            if (!this.configuration.RaiseWithoutParty)
            {
                reason = "没有小队，且已关闭“无小队时扫描附近倒地玩家”";
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 为玩家按下的技能选择目标。
    /// <paramref name="passThroughReason"/> 不为 null 表示当前数据不完整或情况不适合由插件判断，
    /// 调用方应该把这个原因写进日志，并原样调用游戏原函数；为 null 且返回空结果则表示“按规则没有目标”，应该拦截这次按键。
    /// </summary>
    private AllyTargetSelection SelectTargetForPressedAction(ActionGroup group, TargetPolicy policy, out string? passThroughReason)
    {
        passThroughReason = null;

        if (this.snapshotBuilder.IsInParty)
        {
            var partyMembers = this.snapshotBuilder.Build();
            if (partyMembers.Count == 0)
            {
                // 界面和后端数据还没准备好，不擅自取消玩家的按键。
                passThroughReason = "小队成员数据暂时不可用";
                return AllyTargetSelection.None;
            }

            return AllyTargetSelector.Select(
                partyMembers,
                group.Category,
                policy,
                group.CanTargetSelf,
                this.configuration.RangeCheck);
        }

        // 只有复活能在无小队时进入这里（ShouldLetGameHandle 已经检查过）。
        // 扫描阶段已经只保留 30 米内的倒地玩家，因此这里强制检查距离。
        return AllyTargetSelector.Select(
            this.snapshotBuilder.BuildNearbyDeadPlayers(),
            group.Category,
            policy,
            group.CanTargetSelf,
            true);
    }

    /// <summary>组已启用但没有候选时，生成日志/界面用的原因。</summary>
    private string BuildNoTargetReason(ActionGroup group, TargetPolicy policy, int candidateCount)
    {
        var categoryReason = group.Category switch
        {
            AllyActionCategory.Raise => "没有符合策略的复活目标（需要有人倒地、没有复活标记，且满足距离与策略）",
            AllyActionCategory.Heal => "没有符合策略的治疗目标（需要队友存活、血量低于阈值，且满足距离与策略）",
            _ => "没有符合策略的队友目标（需要目标存活、满足距离与阈值，以及策略条件）",
        };

        return $"{categoryReason}；策略「{TargetPolicyDefaults.Describe(policy)}」，通过硬性过滤的候选 {candidateCount} 人";
    }

    /// <summary>
    /// 判断现在是否应该为一次即将执行的复活先使用即刻咏唱。
    /// 必须确认：选项开启、没在读条、职业/等级能用、没有该状态、复活本身不在冷却中、即刻咏唱也不在冷却中。
    /// </summary>
    private bool CanUseSwiftcastNow(
        IBattleChara localPlayer,
        uint raiseActionId,
        ActionManager* actionManager,
        out string skipReason)
    {
        if (!this.configuration.UseSwiftcastForRaise)
        {
            skipReason = "设置“复活前自动使用即刻咏唱”已关闭";
            return false;
        }

        if (localPlayer.IsCasting)
        {
            skipReason = "角色正在读条";
            return false;
        }

        var (jobId, level, _) = this.snapshotBuilder.GetLocalPlayerSummary();
        if (!JobRules.CanUseSwiftcast(jobId, level))
        {
            skipReason = "当前职业或等级不满足即刻咏唱条件";
            return false;
        }

        if (HasStatus(localPlayer, JobRules.SwiftcastStatusId))
        {
            skipReason = "角色已经带有即刻咏唱状态";
            return false;
        }

        // 如果复活本身还在冷却（例如玩家连按、当前 GCD/复活动画还没结束），
        // 就不要把即刻咏唱浪费掉；让普通的 UseAction 去排队/失败即可。
        if (!actionManager->IsActionOffCooldown(ActionType.Action, raiseActionId))
        {
            skipReason = "复活技能自身尚在冷却或当前不可用";
            return false;
        }

        if (!actionManager->IsActionOffCooldown(ActionType.Action, JobRules.SwiftcastActionId))
        {
            skipReason = "即刻咏唱尚在冷却";
            return false;
        }

        skipReason = string.Empty;
        return true;
    }

    /// <summary>
    /// 完成“先即刻咏唱、再继续玩家刚才按下的复活”的第二步。
    /// 它只处理已保存的一次复活请求，不会自行发起新的施法。
    /// </summary>
    private void ProcessPendingRaise(long now)
    {
        if (this.pendingRaise is not { } pending)
        {
            return;
        }

        if (!this.configuration.Enabled)
        {
            this.pendingRaise = null;
            this.RecordHookMessage(now, "已取消即刻咏唱后的自动复活：总开关已关闭。");
            this.log.Information("[FF14手柄助手] 取消等待续放的复活：总开关已关闭。");
            return;
        }

        if (!ActionCatalog.TryGetInterceptGroup(pending.ActionId, out var pendingGroup)
            || pendingGroup.Category != AllyActionCategory.Raise
            || !this.configuration.IsGroupEnabled(pendingGroup))
        {
            this.pendingRaise = null;
            this.RecordHookMessage(now, "已取消即刻咏唱后的自动复活：对应技能组已关闭接管。");
            this.log.Information("[FF14手柄助手] 取消等待续放的复活：技能组「{GroupName}」已关闭接管。", pending.GroupName);
            return;
        }

        if (now >= pending.ExpiresAt)
        {
            this.pendingRaise = null;
            this.RecordHookMessage(now, "已取消即刻咏唱后的自动复活：等待超时，本次没有再次施放复活。");
            this.log.Warning(
                "[FF14手柄助手] 即刻咏唱后等待继续复活超时（{TimeoutMs} 毫秒），已取消对 {TargetName} 的复活「{ActionName}」#{ActionId}。",
                PendingRaiseLifetimeMs,
                pending.TargetName,
                this.GetActionName(pending.ActionId),
                pending.ActionId);
            return;
        }

        if (!this.clientState.IsLoggedIn || !this.playerState.IsLoaded || this.clientState.IsGPosing || this.IsInCutsceneOrTransition())
        {
            var unavailableReason = !this.clientState.IsLoggedIn
                ? "尚未登录游戏"
                : !this.playerState.IsLoaded
                    ? "角色数据还没有加载完成"
                    : this.clientState.IsGPosing
                        ? "当前在 GPose 中"
                        : "当前在切换区域或观看过场动画";
            this.pendingRaise = null;
            this.RecordHookMessage(now, $"已取消即刻咏唱后的自动复活：{unavailableReason}。");
            this.log.Information("[FF14手柄助手] 取消等待续放的复活：{Reason}。", unavailableReason);
            return;
        }

        var localPlayer = this.objectTable.LocalPlayer;
        if (localPlayer == null || localPlayer.CurrentHp == 0)
        {
            var localReason = localPlayer == null ? "暂时读不到自己的角色数据" : "自己当前已倒地";
            this.pendingRaise = null;
            this.RecordHookMessage(now, $"已取消即刻咏唱后的自动复活：{localReason}。");
            this.log.Information("[FF14手柄助手] 取消等待续放的复活：{Reason}。", localReason);
            return;
        }

        if (localPlayer.IsCasting)
        {
            this.pendingRaise = null;
            this.RecordHookMessage(now, "已取消即刻咏唱后的自动复活：角色正在读条，避免打断你的操作。");
            this.log.Information("[FF14手柄助手] 取消等待续放的复活：角色正在读条，避免打断玩家操作。");
            return;
        }

        var hook = this.useActionHook;
        var actionManager = ActionManager.Instance();
        if (hook == null || actionManager == null)
        {
            this.pendingRaise = null;
            this.RecordHookMessage(now, "已取消即刻咏唱后的自动复活：钩子或 ActionManager 不可用。");
            this.log.Warning("[FF14手柄助手] 即刻咏唱后无法继续复活：钩子或 ActionManager 不可用。");
            return;
        }

        // 再次检查 MP：虽然按下时够，但中间可能被其他技能消耗（虽然这个时间窗口很短）。
        var requiredMp = Math.Max(0, this.GetActionMpCost(pending.ActionId));
        if (localPlayer.CurrentMp < (uint)requiredMp)
        {
            this.pendingRaise = null;
            var message = $"即刻咏唱已生效，但复活需要 {requiredMp} MP，当前只有 {localPlayer.CurrentMp} MP，已取消继续复活。";
            this.RecordHookMessage(now, message);
            this.log.Warning("[FF14手柄助手] {Message}", message);
            return;
        }

        // 先清空待办，再调用游戏原函数，避免钩子内部再次进入时重复处理。
        this.pendingRaise = null;

        try
        {
            var areaTargeted = false;
            var success = hook.Original(
                actionManager,
                ActionType.Action,
                pending.ActionId,
                pending.TargetId,
                pending.ExtraParam,
                pending.Mode,
                pending.ComboRouteId,
                &areaTargeted);

            if (success)
            {
                var message = $"即刻咏唱已生效，已按你的按键继续对 {pending.TargetName} 施放复活。";
                this.RecordHookMessage(now, message);
                this.log.Information(
                    "[FF14手柄助手] 即刻咏唱后继续复活 {Name} (#{ActionId}，技能组「{GroupName}」，策略「{PolicyName}」，候选 {CandidateCount} 人，HP {TargetHp}%) 成功。",
                    pending.TargetName,
                    pending.ActionId,
                    pending.GroupName,
                    pending.PolicyName,
                    pending.CandidateCount,
                    pending.TargetHpText);
            }
            else
            {
                var message = $"即刻咏唱已生效，但游戏拒绝了继续复活 {pending.TargetName} 的请求（目标可能已失效、超出距离或状态发生变化）。";
                this.RecordHookMessage(now, message);
                this.log.Warning(
                    "[FF14手柄助手] 即刻咏唱后继续复活 {Name} (#{ActionId}，技能组「{GroupName}」，策略「{PolicyName}」) 被游戏拒绝。",
                    pending.TargetName,
                    pending.ActionId,
                    pending.GroupName,
                    pending.PolicyName);
            }
        }
        catch (Exception ex)
        {
            this.RecordHookMessage(now, "即刻咏唱后继续复活时发生异常，详见插件日志。");
            if (now - this.lastHookErrorLogAt >= ErrorLogIntervalMs)
            {
                this.lastHookErrorLogAt = now;
                this.log.Error(ex, "[FF14手柄助手] 即刻咏唱后继续复活时发生异常");
            }
        }
    }

    /// <summary>把血量百分比格式化为日志字符串；使用固定的小数点避免系统区域设置影响输出。</summary>
    private static string FormatHp(PartyMemberSnapshot target)
    {
        return (target.HpPercent / 100d).ToString("P1", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 记录一条要显示给玩家的短反馈，并更新时间戳。
    /// </summary>
    private void RecordHookMessage(long now, string message)
    {
        this.hookMessage = message;
        this.hookMessageAt = now;
    }

    /// <summary>
    /// 以 Information 级别记录“本次按键原样放行”，并带上具体原因。
    /// 这类日志专门用于在游戏内确认：为什么按了技能却没有被接管。
    /// </summary>
    private void LogPassThrough(uint actionId, string actionName, ActionGroup group, string reason)
    {
        this.log.Information(
            "[FF14手柄助手] 放行本次{Category}「{ActionName}」#{ActionId}（技能组「{GroupName}」）：{Reason}；由游戏按原本目标逻辑执行。",
            ActionCatalog.GetCategoryDisplayName(group.Category),
            actionName,
            actionId,
            group.Name,
            reason);
    }

    /// <summary>
    /// 以 Information 级别记录“本次按键被插件取消”，例如没有合法目标或 MP 不足。
    /// </summary>
    private void LogCancel(
        uint actionId,
        string actionName,
        ActionGroup group,
        TargetPolicy policy,
        int candidateCount,
        string reason)
    {
        var policySummary = TargetPolicyDefaults.Describe(policy);
        this.log.Information(
            "[FF14手柄助手] 取消本次{Category}「{ActionName}」#{ActionId}（技能组「{GroupName}」，策略「{PolicyName}」，候选 {CandidateCount} 人）：{Reason}。",
            ActionCatalog.GetCategoryDisplayName(group.Category),
            actionName,
            actionId,
            group.Name,
            policySummary,
            candidateCount,
            reason);
    }

    /// <summary>
    /// 钩子回调异常的统一处理：限频写错误日志，并在界面上告诉玩家“这次没有成功接管”。
    /// </summary>
    private void HandleHookError(long now, Exception ex)
    {
        this.RecordHookMessage(now, "目标接管时发生异常，本次已按游戏原本的逻辑处理；详情请查看插件日志。");

        if (now - this.lastHookErrorLogAt >= ErrorLogIntervalMs)
        {
            this.lastHookErrorLogAt = now;
            this.log.Error(ex, "[FF14手柄助手] 技能目标接管回调发生异常");
        }
    }

    /// <summary>
    /// 是否处于切图/过场等不应该接管技能的阶段。
    /// </summary>
    private bool IsInCutsceneOrTransition()
    {
        return this.condition.Any(
            ConditionFlag.BetweenAreas,
            ConditionFlag.BetweenAreas51,
            ConditionFlag.WatchingCutscene,
            ConditionFlag.WatchingCutscene78,
            ConditionFlag.OccupiedInCutSceneEvent);
    }

    /// <summary>
    /// 把当前评估结果写入 <see cref="UiState"/>。
    /// 每次整体替换对象，界面拿到的始终是完整一致的快照。
    /// </summary>
    private void Publish(
        IReadOnlyList<PartyMemberSnapshot> members,
        uint jobId,
        string jobAbbreviation,
        int level,
        IReadOnlyList<UiActionGroupEntry> actionGroups,
        string statusText)
    {
        this.UiState = new UiState
        {
            Members = members,
            JobId = jobId,
            JobAbbreviation = jobAbbreviation,
            PlayerLevel = level,
            ActionGroups = actionGroups,
            StatusText = statusText,
        };
    }

    /// <summary>
    /// 从游戏数据表读取技能名称。名字会按照客户端语言（中文客户端显示中文）返回。
    /// 读取失败时退回“技能 #ID”，不让界面显示空白。
    /// </summary>
    public string GetActionName(uint actionId)
    {
        if (actionId == 0)
        {
            return string.Empty;
        }

        if (this.actionNameCache.TryGetValue(actionId, out var cached))
        {
            return cached;
        }

        string name;
        try
        {
            var actionRow = this.dataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>().GetRow(actionId);
            name = actionRow.Name.ToString();
            if (string.IsNullOrWhiteSpace(name))
            {
                name = $"技能 #{actionId}";
            }
        }
        catch (Exception)
        {
            // 数据表读取失败不应影响目标选择或施法；界面上显示一个可辨认的占位名即可。
            name = $"技能 #{actionId}";
        }

        this.actionNameCache[actionId] = name;
        return name;
    }

    /// <summary>
    /// 从游戏数据表读取技能的 MP 消耗（已换算为实际 MP 数值）。
    /// <para>
    /// 技能表中的 <c>PrimaryCostValue</c> 只有 <c>PrimaryCostType == 3</c> 时才是 MP，
    /// 且以 100 MP 为单位（例如复活为 24，即 2400 MP）。治疗百合、以太超流、蛇胆等其他资源不是 MP，
    /// 返回 0，不参与法力检查。读取失败同样按 0 处理，此时不会因为读取错误而永久阻止施法，
    /// 最终由游戏的 UseAction 决定是否允许。
    /// </para>
    /// </summary>
    private int GetActionMpCost(uint actionId)
    {
        if (actionId == 0)
        {
            return 0;
        }

        if (this.actionMpCostCache.TryGetValue(actionId, out var cached))
        {
            return cached;
        }

        var cost = 0;
        try
        {
            var actionRow = this.dataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>().GetRow(actionId);
            cost = JobRules.ConvertPrimaryCostToMp(actionRow.PrimaryCostType, actionRow.PrimaryCostValue);
        }
        catch (Exception)
        {
            cost = 0;
        }

        this.actionMpCostCache[actionId] = cost;
        return cost;
    }

    /// <summary>
    /// 检查角色身上是否带有指定状态（生效中）。
    /// 用于判断“即刻咏唱”状态，避免在状态仍然存在时重复使用技能。
    /// </summary>
    private static bool HasStatus(IBattleChara character, uint statusId)
    {
        foreach (var status in character.StatusList)
        {
            if (status.StatusId == statusId && status.RemainingTime > 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 移除钩子、取消 Framework 订阅并清空缓存。由 <see cref="Plugin.Dispose"/> 调用且只调用一次。
    /// </summary>
    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        this.framework.Update -= this.OnFrameworkUpdate;

        var hook = this.useActionHook;
        this.useActionHook = null;
        this.hookReady = false;
        if (hook != null)
        {
            try
            {
                hook.Disable();
            }
            catch (Exception ex)
            {
                this.log.Error(ex, "[FF14手柄助手] 禁用技能目标接管钩子时发生异常");
            }

            try
            {
                hook.Dispose();
            }
            catch (Exception ex)
            {
                this.log.Error(ex, "[FF14手柄助手] 释放技能目标接管钩子时发生异常");
            }
        }

        this.pendingRaise = null;
        this.actionNameCache.Clear();
        this.actionMpCostCache.Clear();
        this.log.Information("[FF14手柄助手] 技能目标接管已停用：更新已停止，钩子与缓存已释放。");
    }

    /// <summary>
    /// 玩家按下复活、并且我们已成功使用即刻咏唱后，需要保存到下一次更新的信息。
    /// 除了动作和目标外，还保存技能组、策略名与候选数，便于续放日志保持一致。
    /// </summary>
    private readonly record struct PendingRaise(
        uint ActionId,
        string GroupId,
        string GroupName,
        string PolicyName,
        int CandidateCount,
        ulong TargetId,
        string TargetName,
        string TargetHpText,
        uint ExtraParam,
        ActionManager.UseActionMode Mode,
        uint ComboRouteId,
        long ExpiresAt);
}
