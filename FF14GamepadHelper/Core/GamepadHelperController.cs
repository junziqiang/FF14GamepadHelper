using System;
using System.Collections.Generic;

using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace FF14GamepadHelper.Core;

/// <summary>
/// FF14手柄助手 的“大脑”：负责预览按规则选出的目标，并在玩家真正按下治疗/复活技能时接管目标。
/// <para>
/// 和第一版“定时自动施法”不同，这个类<b>不会</b>在后台替你放技能。它的工作方式是：
/// <list type="number">
/// <item>每 100 毫秒（节流）读取一次小队/附近玩家状态，用 <see cref="AllyTargetSelector"/> 算出“如果现在按技能，应该选谁”，只是给界面预览；</item>
/// <item>通过 <c>Hook&lt;ActionManager.Delegates.UseAction&gt;</c> 监听玩家按下技能的那一刻；</item>
/// <item>如果按下的是 <see cref="ActionCatalog"/> 认识的单体治疗/复活技能，就按规则选出目标，把游戏这次施法的目标换成选中的队友；</item>
/// <item>施法前检查法力（MP），不足时拦截这次施法，也不会为了复活去使用即刻咏唱；</item>
/// <item>如果按下的是复活且满足条件，会先放即时咏唱，然后在下一次更新时自动继续这次复活（只继续玩家已经按下的那一次）。</item>
/// </list>
/// </para>
/// <para>
/// 线程模型：框架回调和钩子回调都在游戏主线程执行，<see cref="UiState"/> 也在同一线程读写，
/// 因此不需要加锁。不要从后台线程调用钩子 Original 或读取 Dalamud 服务。
/// </para>
/// <para>
/// 设计取舍（详见设计文档）：
/// <list type="bullet">
/// <item>只接管玩家主动按下的技能；没有玩家操作时不会自动施放治疗或复活；</item>
/// <item>“接管治疗/接管复活”开关关闭、战斗外/过场中、队伍数据不可读等情况会原样交还给游戏；</item>
/// <item>没有符合规则的目标时会取消这次支持技能（例如全员满血时按下治疗），但符合条件时仍会把目标换成规则选中的队友；</item>
/// <item>MP 不足时完全拦截这次施法，复活也不会先放即刻咏唱；</item>
/// <item>复活优先于治疗这条旧规则在“接管”模式下不再需要全局比较：玩家按下哪个技能，就只为哪个技能选目标；</item>
/// <item>即刻咏唱只在“玩家按下复活”且它确实可以使用时自动使用；其他能力技不会自动使用。</item>
/// </list>
/// </para>
/// </summary>
public sealed unsafe class GamepadHelperController : IDisposable
{
    /// <summary>界面预览的刷新间隔（毫秒）。</summary>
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

    /// <summary>钩子是否已安装并启用。安装失败时插件只保留预览功能。</summary>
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
        // 插件仍然可以显示规则预览，但按下的技能会使用游戏原本的目标，不会悄悄失效。
        Hook<ActionManager.Delegates.UseAction>? hook = null;
        try
        {
            hook = gameInteropProvider.HookFromAddress<ActionManager.Delegates.UseAction>(
                ActionManager.Addresses.UseAction.Value,
                this.UseActionDetour);
            hook.Enable();
            this.useActionHook = hook;
            this.hookReady = true;
            this.log.Information("[FF14手柄助手] 技能目标接管已启用：按下治疗/复活技能时按规则替换目标。");
        }
        catch (Exception ex)
        {
            hook?.Dispose();
            this.useActionHook = null;
            this.hookReady = false;
            this.hookError = "技能目标接管初始化失败：插件仍会显示规则预览，但按下的技能会使用游戏原本的目标。";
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
                this.log.Error(ex, "[FF14手柄助手] 刷新界面预览时发生异常");
            }

            this.UiState = new UiState
            {
                Members = UiState.Empty.Members,
                StatusText = "刷新 FF14手柄助手 时发生异常，详情请查看插件日志（/xllog）。",
            };
        }
    }

    /// <summary>
    /// 生成界面预览。注意：这里不施放任何技能（只有“已按下复活 + 已使用即刻咏唱”时才会在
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
        var actions = JobRules.GetActionSet(jobId, level);

        // 主窗口只显示一个治疗代表技能用于预览。按职业关闭部分技能后，预览应使用
        // 该职业第一个仍接管中的治疗技能；如果全关了，就不显示治疗目标预览（避免
        // 出现“明明关掉了所有治疗接管，却仍提示会接管”的误导）。这只影响界面显示，
        // 实际按键是否放行仍由 ShouldLetGameHandle 按具体按下技能逐个判断。
        uint previewHealActionId = 0;
        foreach (var healActionId in ActionCatalog.GetHealActionIds(jobId))
        {
            if (this.configuration.IsHealActionEnabledForJob(jobId, healActionId))
            {
                previewHealActionId = healActionId;
                break;
            }
        }

        var previewActions = new JobActionSet(actions.RaiseActionId, previewHealActionId);
        var raiseActionName = this.GetActionName(actions.RaiseActionId);
        var healActionName = this.GetActionName(previewHealActionId);

        var inParty = this.snapshotBuilder.IsInParty;
        IReadOnlyList<PartyMemberSnapshot> partyMembers = this.snapshotBuilder.Build();

        // 没组队时：扫描附近倒地玩家。这些只用于“复活”的预览和接管；治疗依然只作用于小队。
        IReadOnlyList<PartyMemberSnapshot> nearbyDeadPlayers = inParty
            ? Array.Empty<PartyMemberSnapshot>()
            : this.snapshotBuilder.BuildNearbyDeadPlayers();

        // 界面展示：无小队时，把附近倒地玩家排在前面，因为这就是当前复活规则的候选对象。
        IReadOnlyList<PartyMemberSnapshot> members = partyMembers;
        if (!inParty && nearbyDeadPlayers.Count > 0)
        {
            var combined = new List<PartyMemberSnapshot>(nearbyDeadPlayers.Count + partyMembers.Count);
            combined.AddRange(nearbyDeadPlayers);
            combined.AddRange(partyMembers);
            members = combined;
        }

        // 只预览“当前职业/等级确实拥有对应技能”的目标；没有该技能时界面显示为空，避免误导。
        PartyMemberSnapshot? raiseTarget = null;
        if (actions.RaiseActionId != 0)
        {
            // 在队伍中：按配置决定是否过滤 30 米；没有小队：扫描阶段已经只保留 30 米内的目标。
            IReadOnlyList<PartyMemberSnapshot> raiseCandidates = inParty ? partyMembers : nearbyDeadPlayers;
            raiseTarget = AllyTargetSelector.SelectRaiseTarget(
                raiseCandidates,
                inParty ? this.configuration.RangeCheck : true,
                this.configuration.RaisePriority);
        }

        PartyMemberSnapshot? healTarget = null;
        if (previewHealActionId != 0 && inParty)
        {
            // 治疗只作用于小队成员，所以单人时不会显示“治疗附近陌生人”。
            healTarget = AllyTargetSelector.SelectHealTarget(
                partyMembers,
                this.configuration.RangeCheck,
                this.configuration.HealThresholdPercent,
                this.configuration.HealPriority,
                this.configuration.HealSelectionMode);
        }

        var statusText = this.BuildIdleStatus(now, inParty, actions);

        var effectiveRaiseTarget = raiseTarget;
        var effectiveHealTarget = healTarget;
        this.Publish(
            members,
            effectiveRaiseTarget,
            effectiveHealTarget,
            jobId,
            jobAbbreviation,
            level,
            previewActions,
            raiseActionName,
            healActionName,
            statusText);
    }

    /// <summary>
    /// 构造“当前没有正在进行的操作时”界面显示的中文状态。
    /// 这里只解释当前状态，不参与技能施放。
    /// </summary>
    private string BuildIdleStatus(long now, bool inParty, JobActionSet actions)
    {
        if (!string.IsNullOrEmpty(this.hookError))
        {
            return this.hookError;
        }

        if (!this.hookReady)
        {
            return "技能目标接管尚未就绪：当前只显示规则预览，按下的技能会按游戏原本的目标执行。";
        }

        if (!this.configuration.Enabled)
        {
            return "总开关已关闭：按下的技能会使用游戏原本的目标，插件只做预览。";
        }

        if (actions.RaiseActionId == 0 && actions.HealActionId == 0)
        {
            return "当前职业/等级没有插件支持的单体治疗或复活技能：不会接管任何技能，只显示规则预览。";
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
            return "待机（无小队）：治疗不会被接管；按下复活技能时，会在 30 米内扫描倒地且没有复活标记的玩家并按优先级选目标。不会自动放技能。";
        }

        return "待机：按下你职业的单体治疗或复活技能后，插件会按规则替换目标。不会自动放技能。";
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

        // 只管普通“技能”；道具、冲刺、疾跑等一律不碰。
        if (actionType != ActionType.Action || !ActionCatalog.TryClassify(actionId, out var kind))
        {
            return hook.Original(self, actionType, actionId, targetId, extraParam, mode, comboRouteId, outOptAreaTargeted);
        }

        var now = Environment.TickCount64;
        var actionName = this.GetActionName(actionId);
        var kindLabel = kind == ActionKind.Raise ? "复活" : "治疗";

        // 入口日志：只要按下的是白名单里的技能，就先记录一行。
        // 这样即使后续被放行或取消，也能在日志里确认钩子确实收到了这次按键。
        this.log.Information(
            "[FF14手柄助手] 收到受支持技能：{KindLabel}「{ActionName}」#{ActionId}，传入目标 ID={TargetId}。",
            kindLabel,
            actionName,
            actionId,
            targetId);

        // 玩家又按下了一个相关技能：之前“即刻咏唱后自动继续复活”的待办作废，
        // 让这次新按键成为当前操作。
        if (this.pendingRaise is { } oldPending)
        {
            this.log.Information(
                "[FF14手柄助手] 收到新的受支持技能 #{ActionId}，取消上一笔等待续放的复活「{OldActionName}」#{OldActionId}（目标 {OldTargetName}）。",
                actionId,
                this.GetActionName(oldPending.ActionId),
                oldPending.ActionId,
                oldPending.TargetName);
            this.pendingRaise = null;
        }

        // 关闭、过场、PVP、无对应开关、单人治疗等情况：完全不改变游戏行为。
        if (this.ShouldLetGameHandle(kind, actionId, out var passThroughReason))
        {
            this.LogPassThrough(actionId, actionName, kindLabel, passThroughReason);
            return hook.Original(self, actionType, actionId, targetId, extraParam, mode, comboRouteId, outOptAreaTargeted);
        }

        var localPlayer = this.objectTable.LocalPlayer;
        if (localPlayer == null || localPlayer.CurrentHp == 0)
        {
            // 读不到自己或自己已经倒地：没有判断意义，交给游戏处理。
            var localReason = localPlayer == null ? "暂时读不到自己的角色数据" : "自己当前已倒地";
            this.LogPassThrough(actionId, actionName, kindLabel, localReason);
            return hook.Original(self, actionType, actionId, targetId, extraParam, mode, comboRouteId, outOptAreaTargeted);
        }

        // 选择目标。这里可能因为数据不可读或异常而决定“放行”；如果确定没有目标则拦截。
        PartyMemberSnapshot? target;
        try
        {
            target = this.SelectTargetForPressedAction(kind, out var targetPassThroughReason);
            if (targetPassThroughReason != null)
            {
                this.LogPassThrough(actionId, actionName, kindLabel, targetPassThroughReason);
                return hook.Original(self, actionType, actionId, targetId, extraParam, mode, comboRouteId, outOptAreaTargeted);
            }
        }
        catch (Exception ex)
        {
            this.HandleHookError(now, ex);
            return hook.Original(self, actionType, actionId, targetId, extraParam, mode, comboRouteId, outOptAreaTargeted);
        }

        if (target == null)
        {
            // 规则判断后没有合法目标（例如全员满血、没人倒地、都带复活标记、超出 30 米）。
            // 这时取消本次按键，而不是让游戏按原来的目标施放。
            var reason = kind == ActionKind.Raise
                ? "没有符合规则的目标（需要有人倒地、没有复活标记，且在 30 米内）"
                : "没有符合规则的目标（需要队友存活、血量低于阈值，且在 30 米内）";
            this.RecordHookMessage(now, $"已取消{kindLabel}：{reason}。");
            this.LogCancel(actionId, actionName, kindLabel, reason);
            return false;
        }

        // 法力检查：必须在任何“使用技能”的动作之前，包括即刻咏唱。
        // MP 消耗从技能表读取并换算：只有 PrimaryCostType == 3 才是 MP，
        // 且 PrimaryCostValue 以 100 MP 为单位（例如复活 24 即 2400 MP）。
        var requiredMp = Math.Max(0, this.GetActionMpCost(actionId));
        if (localPlayer.CurrentMp < (uint)requiredMp)
        {
            var message = $"已取消{kindLabel}：法力不足，「{actionName}」需要 {requiredMp} MP，当前只有 {localPlayer.CurrentMp} MP。";
            this.RecordHookMessage(now, message);
            this.LogCancel(
                actionId,
                actionName,
                kindLabel,
                $"法力不足：「{actionName}」需要 {requiredMp} MP，当前只有 {localPlayer.CurrentMp} MP；不会使用即刻咏唱");
            return false;
        }

        // 从这里开始，我们要真正调用游戏原函数，需要小心处理“已经调用过 Original”的情况，
        // 避免出现异常时把同一个技能放两次。
        var originalInvoked = false;
        try
        {
            // 复活前自动使用即刻咏唱。注意：只在“玩家按下的就是复活”时才考虑，
            // 治疗、以及法力不足的情况都不会触发。
            var shouldUseSwiftcast = false;
            var swiftcastSkipReason = string.Empty;
            if (kind == ActionKind.Raise)
            {
                shouldUseSwiftcast = this.CanUseSwiftcastNow(localPlayer, actionId, self, out swiftcastSkipReason);
                if (!shouldUseSwiftcast)
                {
                    this.log.Information(
                        "[FF14手柄助手] 本次{KindLabel}「{ActionName}」#{ActionId} 不自动使用即刻咏唱：{Reason}；将继续按规则目标尝试。",
                        kindLabel,
                        actionName,
                        actionId,
                        swiftcastSkipReason);
                }
            }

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
                        target.TargetId,
                        target.Name,
                        extraParam,
                        mode,
                        comboRouteId,
                        now + PendingRaiseLifetimeMs);
                    var message = $"你按下了复活「{actionName}」，已先使用即刻咏唱；下一次更新会自动对 {target.Name} 继续复活。";
                    this.RecordHookMessage(now, message);
                    this.log.Information(
                        "[FF14手柄助手] 为复活 {Name} 先使用了即刻咏唱「{SwiftcastName}」；下一次更新继续复活 {ActionName} (#{ActionId})",
                        target.Name,
                        swiftcastName,
                        actionName,
                        actionId);
                    return false;
                }

                // 即刻咏唱没放出去（目标/状态/冷却变化等）：不放弃，直接走普通复活，至少让玩家按下的技能生效。
                this.log.Warning("[FF14手柄助手] 尝试在复活前使用即刻咏唱失败，将直接尝试按规则目标施放复活。");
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
                ? $"已接管{kindLabel}：{actionName} → {target.Name}（目标已按规则替换）。"
                : $"已接管{kindLabel}：{actionName} → {target.Name}，但游戏拒绝了这次施放。";
            this.RecordHookMessage(now, resultMessage);
            if (success)
            {
                this.log.Information(
                    "[FF14手柄助手] 接管{KindLabel}「{ActionName}」#{ActionId} → {TargetName} (ID={TargetId})：游戏接受了这次施放请求。",
                    kindLabel,
                    actionName,
                    actionId,
                    target.Name,
                    target.TargetId);
            }
            else
            {
                this.log.Warning(
                    "[FF14手柄助手] 接管{KindLabel}「{ActionName}」#{ActionId} → {TargetName} (ID={TargetId})：游戏拒绝了这次施放请求。",
                    kindLabel,
                    actionName,
                    actionId,
                    target.Name,
                    target.TargetId);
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
    /// <paramref name="reason"/> 为 true 时给出中文原因，供日志记录和排查。
    /// </summary>
    private bool ShouldLetGameHandle(ActionKind kind, uint actionId, out string reason)
    {
        reason = string.Empty;

        if (!this.configuration.Enabled)
        {
            reason = "总开关已关闭";
            return true;
        }

        if (kind == ActionKind.Raise && !this.configuration.AutoRaise)
        {
            reason = "设置“接管复活”已关闭";
            return true;
        }

        if (kind == ActionKind.Heal && !this.configuration.AutoHeal)
        {
            reason = "设置“接管治疗”已关闭";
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

        if (kind == ActionKind.Heal)
        {
            var (jobId, _, _) = this.snapshotBuilder.GetLocalPlayerSummary();
            if (!ActionCatalog.IsHealActionSupportedByJob(jobId, actionId))
            {
                reason = "当前职业不支持接管该治疗技能";
                return true;
            }

            if (!this.configuration.IsHealActionEnabledForJob(jobId, actionId))
            {
                reason = "该治疗技能在当前职业下已关闭接管";
                return true;
            }
        }

        var inParty = this.snapshotBuilder.IsInParty;

        // 单人时治疗不接管，让玩家自己决定（例如自疗、清怪）。复活可以在单人时扫描附近玩家，由 RaiseWithoutParty 控制。
        if (kind == ActionKind.Heal && !inParty)
        {
            reason = "没有小队时不接管治疗";
            return true;
        }

        if (kind == ActionKind.Raise && !inParty && !this.configuration.RaiseWithoutParty)
        {
            reason = "没有小队，且已关闭“无小队时扫描附近倒地玩家”";
            return true;
        }

        return false;
    }

    /// <summary>
    /// 为玩家按下的技能选择目标。
    /// <param name="passThroughReason">不为 null 表示当前数据不完整或情况不适合由插件判断，
    /// 调用方应该把这个原因写进日志，并原样调用游戏原函数；为 null 且返回 null 则表示“按规则没有目标”，应该拦截这次按键。</param>
    /// </summary>
    private PartyMemberSnapshot? SelectTargetForPressedAction(ActionKind kind, out string? passThroughReason)
    {
        passThroughReason = null;

        var inParty = this.snapshotBuilder.IsInParty;

        if (inParty)
        {
            var partyMembers = this.snapshotBuilder.Build();
            if (partyMembers.Count == 0)
            {
                // 界面和后端数据还没准备好，不擅自取消玩家的按键。
                passThroughReason = "小队成员数据暂时不可用";
                return null;
            }

            return kind == ActionKind.Raise
                ? AllyTargetSelector.SelectRaiseTarget(partyMembers, this.configuration.RangeCheck, this.configuration.RaisePriority)
                : AllyTargetSelector.SelectHealTarget(
                    partyMembers,
                    this.configuration.RangeCheck,
                    this.configuration.HealThresholdPercent,
                    this.configuration.HealPriority,
                    this.configuration.HealSelectionMode);
        }

        if (kind == ActionKind.Heal)
        {
            // 单人治疗在 ShouldLetGameHandle 中已被放行；这里是防御性处理。
            passThroughReason = "没有小队时不接管治疗";
            return null;
        }

        // 没有小队时，复活扫描 30 米内其他倒地玩家；范围强制检查（用户的明确要求）。
        return AllyTargetSelector.SelectRaiseTarget(
            this.snapshotBuilder.BuildNearbyDeadPlayers(),
            true,
            this.configuration.RaisePriority);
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

        if (!this.configuration.Enabled || !this.configuration.AutoRaise)
        {
            this.pendingRaise = null;
            this.RecordHookMessage(now, "已取消即刻咏唱后的自动复活：总开关或“接管复活”已关闭。");
            this.log.Information("[FF14手柄助手] 取消等待续放的复活：总开关或“接管复活”已关闭。");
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
                    "[FF14手柄助手] 即刻咏唱后继续复活 {Name} (#{ActionId}) 成功。",
                    pending.TargetName,
                    pending.ActionId);
            }
            else
            {
                var message = $"即刻咏唱已生效，但游戏拒绝了继续复活 {pending.TargetName} 的请求（目标可能已失效、超出距离或状态发生变化）。";
                this.RecordHookMessage(now, message);
                this.log.Warning(
                    "[FF14手柄助手] 即刻咏唱后继续复活 {Name} (#{ActionId}) 被游戏拒绝。",
                    pending.TargetName,
                    pending.ActionId);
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
    private void LogPassThrough(uint actionId, string actionName, string kindLabel, string reason)
    {
        this.log.Information(
            "[FF14手柄助手] 放行本次{KindLabel}「{ActionName}」#{ActionId}：{Reason}；由游戏按原本目标逻辑执行。",
            kindLabel,
            actionName,
            actionId,
            reason);
    }

    /// <summary>
    /// 以 Information 级别记录“本次按键被插件取消”，例如没有合法目标或 MP 不足。
    /// </summary>
    private void LogCancel(uint actionId, string actionName, string kindLabel, string reason)
    {
        this.log.Information(
            "[FF14手柄助手] 取消本次{KindLabel}「{ActionName}」#{ActionId}：{Reason}。",
            kindLabel,
            actionName,
            actionId,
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
        PartyMemberSnapshot? raiseTarget,
        PartyMemberSnapshot? healTarget,
        uint jobId,
        string jobAbbreviation,
        int level,
        JobActionSet actions,
        string raiseActionName,
        string healActionName,
        string statusText)
    {
        this.UiState = new UiState
        {
            Members = members,
            RaiseTarget = raiseTarget,
            HealTarget = healTarget,
            JobId = jobId,
            JobAbbreviation = jobAbbreviation,
            PlayerLevel = level,
            RaiseActionId = actions.RaiseActionId,
            HealActionId = actions.HealActionId,
            RaiseActionName = raiseActionName,
            HealActionName = healActionName,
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
        this.log.Information("[FF14手柄助手] 技能目标接管已停用：预览更新已停止，钩子与缓存已释放。");
    }

    /// <summary>
    /// 玩家按下复活、并且我们已成功使用即刻咏唱后，需要保存到下一次更新的信息。
    /// </summary>
    private readonly record struct PendingRaise(
        uint ActionId,
        ulong TargetId,
        string TargetName,
        uint ExtraParam,
        ActionManager.UseActionMode Mode,
        uint ComboRouteId,
        long ExpiresAt);
}
