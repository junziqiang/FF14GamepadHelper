using System;

using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FF14GamepadHelper.Core;
using FF14GamepadHelper.Windows;

namespace FF14GamepadHelper;

/// <summary>
/// 插件的入口类。Dalamud 加载 DLL 后会找到唯一实现 <see cref="IDalamudPlugin"/> 的类，
/// 注入服务，然后调用构造函数；卸载/热重载/关闭游戏时调用 <see cref="Dispose"/>。
/// <para>
/// 职责范围：
/// <list type="bullet">
/// <item>读取/保存配置；</item>
/// <item>创建控制器与窗口，并在 <c>Dispose</c> 中按相反顺序释放；</item>
/// <item>注册 <c>/gph</c> 命令；</item>
/// <item>把窗口绘制挂到 Dalamud 的 UI 事件上。</item>
/// </list>
/// 实际的目标选择与目标接管逻辑都在 <see cref="GamepadHelperController"/> 中，本类保持尽量“薄”。
/// </para>
/// </summary>
public sealed class Plugin : IDalamudPlugin
{
    /// <summary>插件名。用于日志、窗口命名空间；也对应配置文件名 FF14GamepadHelper.json。</summary>
    public const string PluginName = "FF14手柄助手";

    /// <summary>主命令。可以用 /gph 或 /gph 子命令控制插件。</summary>
    private const string CommandName = "/gph";

    /// <summary>把布尔值转成中文的“开/关”，用于启动时的配置摘要日志。</summary>
    private static string OnOff(bool value) => value ? "开" : "关";

    // ---------------------------------------------------------------------
    // Dalamud 服务（由 [PluginService] 属性注入）。
    // 这些属性会在插件构造函数执行之前被 Dalamud 填好，因此构造函数里可以直接使用。
    // 注意：被注入的属性必须标 [PluginService]，不能只标在字段上。
    // ---------------------------------------------------------------------

    /// <summary>插件接口：配置、日志、UI 事件、程序集位置等都从这里获得。</summary>
    [PluginService]
    public static IDalamudPluginInterface PluginInterface { get; private set; } = null!;

    /// <summary>命令服务：注册与移除 /gph。</summary>
    [PluginService]
    public static ICommandManager CommandManager { get; private set; } = null!;

    /// <summary>客户端状态：是否登录、是否在 PvP 区域、是否在拍照模式等。</summary>
    [PluginService]
    public static IClientState ClientState { get; private set; } = null!;

    /// <summary>本地玩家状态：职业、等级等。</summary>
    [PluginService]
    public static IPlayerState PlayerState { get; private set; } = null!;

    /// <summary>小队列表：遍历队员及其血量、状态、职业。</summary>
    [PluginService]
    public static IPartyList PartyList { get; private set; } = null!;

    /// <summary>场景对象表：读取本地玩家、根据 EntityId 查找队友对象。</summary>
    [PluginService]
    public static IObjectTable ObjectTable { get; private set; } = null!;

    /// <summary>Excel 数据表：读取技能名称。</summary>
    [PluginService]
    public static IDataManager DataManager { get; private set; } = null!;

    /// <summary>Framework：每帧更新事件，用于刷新界面预览，以及完成“即刻咏唱后继续那次复活”的收尾。</summary>
    [PluginService]
    public static IFramework Framework { get; private set; } = null!;

    /// <summary>条件服务：判断是否在战斗中（ConditionFlag.InCombat）。</summary>
    [PluginService]
    public static ICondition Condition { get; private set; } = null!;

    /// <summary>日志：在 Dalamud 日志窗口 / dalamud.log 中输出排查信息。</summary>
    [PluginService]
    public static IPluginLog Log { get; private set; } = null!;

    /// <summary>聊天框：用于命令的反馈文本。</summary>
    [PluginService]
    public static IChatGui ChatGui { get; private set; } = null!;

    /// <summary>游戏接口钩子服务：用于给 ActionManager.UseAction 安装目标接管钩子。</summary>
    [PluginService]
    public static IGameInteropProvider GameInteropProvider { get; private set; } = null!;

    private readonly Configuration configuration;
    private readonly WindowSystem windowSystem = new(PluginName);
    private readonly GamepadHelperController controller;
    private readonly MainWindow mainWindow;
    private readonly ConfigWindow configWindow;

    /// <summary>
    /// 构造函数：创建配置、控制器、窗口并注册命令与 UI 事件。
    /// 这里的每个“订阅”都会在 <see cref="Dispose"/> 中有对应的取消订阅。
    /// </summary>
    public Plugin()
    {
        // 1. 读取配置。首次加载时 GetPluginConfig() 返回 null，使用默认值。
        //    Normalize() 会把超出范围的阈值修正（例如配置文件被手动改成了 0 或 200）。
        this.configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        this.configuration.Normalize();

        // 2. 创建控制器和窗口。控制器只创建一次，窗口只读取它发布的 UiState。
        this.controller = new GamepadHelperController(
            this.configuration,
            Framework,
            ClientState,
            PlayerState,
            PartyList,
            ObjectTable,
            Condition,
            DataManager,
            Log,
            GameInteropProvider);

        this.configWindow = new ConfigWindow(this.configuration, this.controller);
        this.mainWindow = new MainWindow(this.controller, this.configuration, () => this.configWindow.Toggle());
        this.windowSystem.AddWindow(this.mainWindow);
        this.windowSystem.AddWindow(this.configWindow);

        // 3. 命令：所有子命令都不区分大小写（OnCommand 里统一转小写）。
        CommandManager.AddHandler(CommandName, new CommandInfo(this.OnCommand)
        {
            HelpMessage = "打开/关闭 FF14手柄助手 窗口。子命令：on（开启总开关）、off（关闭总开关）、toggle（切换总开关）、config（设置窗口）、status（查看当前状态）",
            ShowInHelp = true,
        });

        // 4. UI 事件：窗口绘制、打开主界面/设置界面。
        //    如果不在 Dispose 里 -=，允许重新加载插件时会重复绘制/重复响应。
        PluginInterface.UiBuilder.Draw += this.windowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi += this.ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi += this.ToggleMainUi;

        // 5. 把本次加载实际使用的配置写进日志，方便在游戏内确认配置有没有生效。
        Log.Information(
            "[FF14手柄助手] 当前配置：总开关={Enabled}，接管复活={AutoRaise}，接管治疗={AutoHeal}，治疗阈值<{HealThresholdPercent}%，仅战斗中接管={OnlyInCombat}，30米距离检查={RangeCheck}，复活前自动使用即刻咏唱={UseSwiftcastForRaise}，无小队时扫描附近倒地玩家={RaiseWithoutParty}。",
            OnOff(this.configuration.Enabled),
            OnOff(this.configuration.AutoRaise),
            OnOff(this.configuration.AutoHeal),
            this.configuration.HealThresholdPercent,
            OnOff(this.configuration.OnlyInCombat),
            OnOff(this.configuration.RangeCheck),
            OnOff(this.configuration.UseSwiftcastForRaise),
            OnOff(this.configuration.RaiseWithoutParty));
        Log.Information(
            "[FF14手柄助手] 目标优先级：复活={RaisePriority}；治疗={HealPriority}；治疗选人方式={HealMode}；已按职业关闭治疗技能接管的职业数={DisabledJobCount}。",
            PriorityRules.FormatOrder(this.configuration.RaisePriority),
            PriorityRules.FormatOrder(this.configuration.HealPriority),
            this.configuration.HealSelectionMode == HealPriorityMode.RoleOrderFirst
                ? "先按职能顺序，再选最低血量"
                : "先选最低血量，同血量再按职能顺序",
            this.configuration.DisabledHealActionsByJob.Count);

        Log.Information("[FF14手柄助手] 插件已加载。输入 /gph 打开窗口。");
    }

    /// <summary>
    /// 处理 /gph 命令。args 是命令后面的全部文本（不含命令本身）。
    /// </summary>
    private void OnCommand(string command, string args)
    {
        // Trim 去掉首尾空格；ToLowerInvariant 让 ON/On/on 都等价，避免用户输入困扰。
        var argument = args.Trim().ToLowerInvariant();

        switch (argument)
        {
            case "":
            case "ui":
            case "window":
                // 无参数：切换主窗口显示。窗口隐藏不等于关闭插件。
                this.mainWindow.Toggle();
                break;

            case "on":
                this.SetEnabled(true);
                break;

            case "off":
                this.SetEnabled(false);
                break;

            case "toggle":
                this.SetEnabled(!this.configuration.Enabled);
                break;

            case "config":
            case "settings":
                this.configWindow.Toggle();
                break;

            case "status":
                this.PrintStatus();
                break;

            case "help":
            case "?":
                this.PrintHelp();
                break;

            default:
                ChatGui.Print(
                    $"[FF14手柄助手] 无法识别子命令“{argument}”。用法：/gph [on|off|toggle|config|status]",
                    PluginName);
                break;
        }
    }

    /// <summary>
    /// 设置总开关并立即保存，同时在聊天框反馈。
    /// 总开关也保存在配置中，游戏重启后保持上次状态。
    /// </summary>
    private void SetEnabled(bool enabled)
    {
        this.configuration.Enabled = enabled;
        this.configuration.Save();

        ChatGui.Print(
            enabled
                ? "[FF14手柄助手] 已开启技能目标接管：按下治疗/复活技能时由插件选择目标。"
                : "[FF14手柄助手] 已关闭技能目标接管：按下的技能将使用游戏原本的目标（窗口与设置仍然可用）。",
            PluginName);
        Log.Information("[FF14手柄助手] 总开关已由命令设置为：{State}。", enabled ? "开启" : "关闭");
    }

    /// <summary>
    /// 把控制器最近一次计算的状态输出到聊天框，方便不方便看窗口时确认。
    /// </summary>
    private void PrintStatus()
    {
        var state = this.controller.UiState;
        var message = $"[FF14手柄助手] 状态：{state.StatusText}";
        ChatGui.Print(message, PluginName);
    }

    /// <summary>在聊天框打印简短用法。</summary>
    private void PrintHelp()
    {
        ChatGui.Print(
            "[FF14手柄助手] /gph（主窗口） | on（开启） | off（关闭） | toggle（切换） | config（设置） | status（状态）",
            PluginName);
    }

    /// <summary>打开/关闭主窗口。由命令或 Dalamud 的“打开主界面”入口（/xlplugins）调用。</summary>
    public void ToggleMainUi()
    {
        this.mainWindow.Toggle();
    }

    /// <summary>打开/关闭设置窗口。由命令或 Dalamud 的“打开配置”入口调用。</summary>
    public void ToggleConfigUi()
    {
        this.configWindow.Toggle();
    }

    /// <summary>
    /// 插件卸载时调用。释放顺序与创建顺序相反：
    /// 先停止新的游戏事件与 UI 绘制，再移除命令，再释放控制器和窗口资源。
    /// 任何漏掉的取消订阅都会导致热重载后出现“重复的 Update 回调 / 重复绘制的窗口”，
    /// 所以请逐条对照构造函数检查。
    /// </summary>
    public void Dispose()
    {
        // 1. 先断开 UI 事件，避免窗口/控制器释放后仍被绘制。
        PluginInterface.UiBuilder.Draw -= this.windowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi -= this.ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi -= this.ToggleMainUi;

        // 2. 移除命令，避免插件卸载后 /gph 仍然存在。
        CommandManager.RemoveHandler(CommandName);

        // 3. 移除技能目标接管钩子并停止 Framework 订阅，之后它不会再接管技能，也不会读取小队状态。
        this.controller.Dispose();

        // 4. 移除并释放窗口。
        this.windowSystem.RemoveAllWindows();
        this.mainWindow.Dispose();
        this.configWindow.Dispose();

        Log.Information("[FF14手柄助手] 插件已卸载。");
    }
}
