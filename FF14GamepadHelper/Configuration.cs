using System;
using System.Collections.Generic;

using Dalamud.Configuration;
using FF14GamepadHelper.Core;

namespace FF14GamepadHelper;

/// <summary>
/// 插件的用户配置。
/// <para>
/// Dalamud 会把实现 <see cref="IPluginConfiguration"/> 的类保存为 JSON 文件，
/// 位置约为 <c>%APPDATA%\XIVLauncherCN\pluginConfigs\FF14GamepadHelper.json</c>
/// （国际服客户端则是 <c>%APPDATA%\XIVLauncher\...</c>）。
/// 请保留 <see cref="Version"/> 属性：以后修改配置结构时，可以用它做迁移。
/// </para>
/// </summary>
[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    /// <summary>
    /// 配置结构版本。初次发布时为 0；以后如果要改动字段含义，可以递增它并做迁移。
    /// </summary>
    public int Version { get; set; } = 0;

    /// <summary>
    /// 总开关。关闭后插件仍会加载并显示窗口和规则预览，但不会接管任何技能，
    /// 你按下的技能会按游戏原本的目标施放。可以用 <c>/gph off</c> / <c>/gph on</c> 快速切换。
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// 是否接管复活技能。开启后，你按下复活技能时由插件按规则替换目标；
    /// 关闭后，复活技能按游戏原本的目标逻辑执行。
    /// </summary>
    public bool AutoRaise { get; set; } = true;

    /// <summary>
    /// 是否接管治疗技能。开启后，你按下治疗技能时由插件按规则替换目标；
    /// 关闭后，治疗技能按游戏原本的目标逻辑执行。
    /// </summary>
    public bool AutoHeal { get; set; } = true;

    /// <summary>
    /// 复活目标按职能排列的优先级顺序（从最优先到最不优先）。
    /// 默认值保持原有行为：奶妈 → T → DPS。设置窗口里可以用上移/下移调整。
    /// </summary>
    public List<PartyRole> RaisePriority { get; set; } = new(PriorityRules.DefaultRaiseOrder);

    /// <summary>
    /// 治疗目标按职能排列的优先级顺序（从最优先到最不优先）。
    /// 它是否先于血量百分比生效，由 <see cref="HealSelectionMode"/> 决定；默认只在同血量时作为次序：
    /// T → DPS → 奶妈。
    /// </summary>
    public List<PartyRole> HealPriority { get; set; } = new(PriorityRules.DefaultHealOrder);

    /// <summary>
    /// 治疗时先比较血量百分比还是先比较职能顺序。默认先选血量最低者（原行为）。
    /// </summary>
    public HealPriorityMode HealSelectionMode { get; set; } = HealPriorityMode.LowestHpFirst;

    /// <summary>
    /// 治疗接管时使用的血量阈值（百分比，1–100）。
    /// 只有目标血量百分比 **严格低于** 这个值才会被治疗。
    /// 默认 100：只要有人没有满血就治疗（与需求一致）。
    /// </summary>
    public int HealThresholdPercent { get; set; } = 100;

    /// <summary>
    /// 是否只在战斗中接管技能。默认关闭，也就是非战斗时按下技能也会按规则替换目标。
    /// </summary>
    public bool OnlyInCombat { get; set; } = false;

    /// <summary>
    /// 是否只选择 30 米范围内的目标。
    /// 默认开启：如果优先级最高的队友太远而无法施法，会跳到下一个可施法的目标，
    /// 而不是反复尝试对超远目标读条。关闭后选择规则只看优先级，距离交给游戏判定。
    /// </summary>
    public bool RangeCheck { get; set; } = true;

    /// <summary>
    /// 复活时是否先用“即刻咏唱”（Swiftcast，技能 ID 7561）来缩短复活读条。
    /// 默认开启：只有在蓝量足够、有复活目标、即刻咏唱可用且尚未带有该状态时才会使用。
    /// 关闭后复活仍会施放，但需要完整读条。
    /// </summary>
    public bool UseSwiftcastForRaise { get; set; } = true;

    /// <summary>
    /// 没有组成小队时，是否扫描附近 30 米内倒地且没有复活标记的其他玩家并接管复活。
    /// 默认开启；治疗接管始终只作用于小队成员，不会治疗附近陌生人。
    /// </summary>
    public bool RaiseWithoutParty { get; set; } = true;

    /// <summary>
    /// 每个职业被用户关闭接管的治疗技能 ID 清单。键是职业 ID，值是该职业下不接管的技能 ID。
    /// <para>
    /// 没有列出的技能默认启用；技能被多个职业共用时仍按职业分别保存。例如学者关闭“医术”
    /// 不会自动关闭召唤师的“医术”，切换职业后按新职业自己的清单判断。
    /// </para>
    /// </summary>
    public Dictionary<uint, List<uint>> DisabledHealActionsByJob { get; set; } = new();

    /// <summary>
    /// 把非法配置值修正到合理范围。读取配置后应当调用一次。
    /// </summary>
    public void Normalize()
    {
        this.HealThresholdPercent = Math.Clamp(this.HealThresholdPercent, 1, 100);

        // 优先级必须恰好是 T/奶妈/DPS 各一次；缺失、重复或损坏时回退到默认顺序。
        this.RaisePriority = PriorityRules.NormalizeOrder(this.RaisePriority, forRaise: true);
        this.HealPriority = PriorityRules.NormalizeOrder(this.HealPriority, forRaise: false);

        if (!Enum.IsDefined(typeof(HealPriorityMode), this.HealSelectionMode))
        {
            this.HealSelectionMode = HealPriorityMode.LowestHpFirst;
        }

        // 只保留“该职业确实支持的治疗技能”，去重并丢弃空项，防止手动修改配置文件后出现无效 ID。
        var cleaned = new Dictionary<uint, List<uint>>();
        if (this.DisabledHealActionsByJob != null)
        {
            foreach (var pair in this.DisabledHealActionsByJob)
            {
                var jobId = pair.Key;
                var source = pair.Value;
                if (source == null)
                {
                    continue;
                }

                var supported = ActionCatalog.GetHealActionIds(jobId);
                if (supported.Count == 0)
                {
                    continue;
                }

                var actionIds = new List<uint>();
                foreach (var actionId in source)
                {
                    if (actionIds.Contains(actionId) || !ActionCatalog.IsHealActionSupportedByJob(jobId, actionId))
                    {
                        continue;
                    }

                    actionIds.Add(actionId);
                }

                if (actionIds.Count > 0)
                {
                    cleaned[jobId] = actionIds;
                }
            }
        }

        this.DisabledHealActionsByJob = cleaned;
    }

    /// <summary>
    /// 恢复默认设置。只修改内存中的值；调用方需要再调用 <see cref="Save"/> 才会写回文件。
    /// </summary>
    public void ResetToDefaults()
    {
        this.Enabled = true;
        this.AutoRaise = true;
        this.AutoHeal = true;
        this.HealThresholdPercent = 100;
        this.OnlyInCombat = false;
        this.RangeCheck = true;
        this.UseSwiftcastForRaise = true;
        this.RaiseWithoutParty = true;
        this.RaisePriority = new List<PartyRole>(PriorityRules.DefaultRaiseOrder);
        this.HealPriority = new List<PartyRole>(PriorityRules.DefaultHealOrder);
        this.HealSelectionMode = HealPriorityMode.LowestHpFirst;
        this.DisabledHealActionsByJob = new Dictionary<uint, List<uint>>();
    }

    /// <summary>
    /// 当前职业下某个治疗技能是否允许被插件接管。不属于该职业技能清单或已被用户关闭时返回 false。
    /// </summary>
    public bool IsHealActionEnabledForJob(uint jobId, uint actionId)
    {
        if (!ActionCatalog.IsHealActionSupportedByJob(jobId, actionId))
        {
            return false;
        }

        return !this.DisabledHealActionsByJob.TryGetValue(jobId, out var disabled)
            || !disabled.Contains(actionId);
    }

    /// <summary>
    /// 设置当前职业某个治疗技能的接管开关。只修改内存中的配置，调用方需要接着调用 <see cref="Save"/>。
    /// </summary>
    public void SetHealActionEnabled(uint jobId, uint actionId, bool enabled)
    {
        if (!ActionCatalog.IsHealActionSupportedByJob(jobId, actionId))
        {
            return;
        }

        if (!this.DisabledHealActionsByJob.TryGetValue(jobId, out var disabled))
        {
            if (enabled)
            {
                return;
            }

            disabled = new List<uint>();
            this.DisabledHealActionsByJob[jobId] = disabled;
        }

        disabled.Remove(actionId);
        if (!enabled)
        {
            disabled.Add(actionId);
        }

        if (disabled.Count == 0)
        {
            this.DisabledHealActionsByJob.Remove(jobId);
        }
    }

    /// <summary>统计当前职业已启用接管的治疗技能数量，用于主窗口显示。</summary>
    public int CountEnabledHealActions(uint jobId)
    {
        var actionIds = ActionCatalog.GetHealActionIds(jobId);
        var count = 0;
        for (var i = 0; i < actionIds.Count; i++)
        {
            if (this.IsHealActionEnabledForJob(jobId, actionIds[i]))
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// 把当前配置写入 Dalamud 的配置文件。修改配置后调用它，重启游戏后仍然生效。
    /// </summary>
    public void Save()
    {
        Plugin.PluginInterface.SavePluginConfig(this);
    }
}
