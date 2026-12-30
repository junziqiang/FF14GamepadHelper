using System;
using System.Collections.Generic;

using FF14GamepadHelper.Core;

namespace FF14GamepadHelper;

/// <summary>
/// 插件的用户配置数据、默认值与校验。
/// <para>
/// Dalamud 会把该类保存为 JSON 文件，位置约为
/// <c>%APPDATA%\XIVLauncherCN\pluginConfigs\FF14GamepadHelper.json</c>
/// （国际服客户端则是 <c>%APPDATA%\XIVLauncher\...</c>）。
/// </para>
/// <para>
/// 每个技能组都有自己的开关与目标策略（<see cref="GroupPolicies"/>），不再有共享策略模板。
/// 不保留旧版本配置的迁移逻辑：配置结构变化后，旧文件里的同名字段会被忽略，缺失字段使用默认值。
/// </para>
/// </summary>
[Serializable]
public sealed partial class Configuration
{
    /// <summary>
    /// Dalamud 的 <c>IPluginConfiguration</c> 要求提供该字段；当前版本不再用它做旧配置迁移，
    /// 固定写为 1 即可。
    /// </summary>
    public int Version { get; set; } = 1;

    /// <summary>
    /// 总开关。关闭后插件仍会加载并显示窗口，但不会接管任何技能，
    /// 你按下的技能会按游戏原本的目标施放。可以用 <c>/gph off</c> / <c>/gph on</c> 快速切换。
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>是否只在战斗中接管技能。对全部技能组生效，默认关闭。</summary>
    public bool OnlyInCombat { get; set; } = false;

    /// <summary>
    /// 是否只选择 30 米范围内的目标。对全部技能组生效，默认开启。
    /// 关闭后选择规则只看优先级和策略，距离交给游戏判定。
    /// </summary>
    public bool RangeCheck { get; set; } = true;

    /// <summary>复活时是否先用“即刻咏唱”缩短读条，默认开启。</summary>
    public bool UseSwiftcastForRaise { get; set; } = true;

    /// <summary>没有小队时，是否扫描附近 30 米内倒地且没有复活状态的玩家并接管复活。</summary>
    public bool RaiseWithoutParty { get; set; } = true;

    /// <summary>
    /// 是否在玻璃背景上启用磨砂（背景模糊）效果。默认关闭，保持背景清晰；
    /// 可在“插件设置”页面切换。
    /// </summary>
    public bool UseFrostedGlass { get; set; } = false;

    /// <summary>界面整体字号百分比（100–150），默认 140。</summary>
    public int UiFontPercent { get; set; } = DefaultUiFontPercent;

    /// <summary>
    /// 界面默认值的迁移版本：0 表示旧默认（120%），1 表示当前默认（140%）。
    /// 仅在 Normalize 中做一次迁移；之后用户手动选择的值不会被覆盖。
    /// </summary>
    public int UiDefaultsVersion { get; set; }

    public const int MinUiFontPercent = 100;
    public const int MaxUiFontPercent = 150;
    public const int DefaultUiFontPercent = 140;

    /// <summary>
    /// 技能组的启用覆盖值，键是技能组 ID（如 g125）。没有列出的技能组使用其默认值
    /// （旧版 23 个默认启用，其余新技能默认关闭）。
    /// </summary>
    public Dictionary<string, bool> GroupEnabled { get; set; } = new();

    /// <summary>
    /// 每个技能组自己的目标策略覆盖值，键是技能组 ID。没有列出的技能组使用按类别生成的默认策略；
    /// 与默认策略相同的覆盖值会在 <see cref="Normalize"/> 时移除。
    /// </summary>
    public Dictionary<string, TargetPolicy> GroupPolicies { get; set; } = new();

    // ---------------------------------------------------------------------
    // 技能组 / 策略的读写辅助
    // ---------------------------------------------------------------------

    /// <summary>某个技能组是否启用接管（未显式配置时使用默认值）。</summary>
    public bool IsGroupEnabled(ActionGroup group)
    {
        return this.GroupEnabled.TryGetValue(group.Id, out var enabled)
            ? enabled
            : group.DefaultEnabled;
    }

    /// <summary>设置技能组的接管开关。只修改内存，调用方随后调用 Save。</summary>
    public void SetGroupEnabled(ActionGroup group, bool enabled)
    {
        if (group.DefaultEnabled == enabled)
        {
            this.GroupEnabled.Remove(group.Id);
        }
        else
        {
            this.GroupEnabled[group.Id] = enabled;
        }
    }

    /// <summary>恢复某个技能组的默认接管状态（不改策略）。</summary>
    public void ResetGroupEnabled(ActionGroup group)
    {
        this.GroupEnabled.Remove(group.Id);
    }

    /// <summary>该技能组是否保存过区别于默认值的专属策略。</summary>
    public bool HasCustomGroupPolicy(ActionGroup group)
    {
        return this.GroupPolicies.ContainsKey(group.Id);
    }

    /// <summary>
    /// 技能组当前使用的策略。没有保存过专属策略时返回一份按类别生成的默认策略副本
    /// （每次调用都是新对象，修改它不会影响配置）。
    /// </summary>
    public TargetPolicy GetGroupPolicy(ActionGroup group)
    {
        if (this.GroupPolicies.TryGetValue(group.Id, out var policy) && policy != null)
        {
            return policy;
        }

        return TargetPolicyDefaults.CreateDefault(group.Category);
    }

    /// <summary>保存某个技能组的专属策略（深拷贝）。</summary>
    public void SetGroupPolicy(ActionGroup group, TargetPolicy policy)
    {
        if (policy == null)
        {
            return;
        }

        this.GroupPolicies[group.Id] = policy.Clone();
    }

    /// <summary>删除该技能组的专属策略，恢复为按类别生成的默认策略。</summary>
    public void ResetGroupPolicy(ActionGroup group)
    {
        this.GroupPolicies.Remove(group.Id);
    }

    /// <summary>统计某职业已启用的技能组数量（不按当前等级过滤，设置页用）。</summary>
    public int CountEnabledGroups(uint jobId)
    {
        var groups = ActionCatalog.GetGroupsForJob(jobId);
        var count = 0;
        for (var i = 0; i < groups.Count; i++)
        {
            if (this.IsGroupEnabled(groups[i]))
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>统计某职业当前等级已学会且已启用接管的技能组数量（主窗口用）。</summary>
    public int CountEnabledGroupsAvailable(uint jobId, int level)
    {
        var groups = ActionCatalog.GetGroupsForJob(jobId);
        var count = 0;
        for (var i = 0; i < groups.Count; i++)
        {
            if (ActionCatalog.IsGroupAvailableForJob(groups[i], jobId, level) && this.IsGroupEnabled(groups[i]))
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>一次开启或关闭当前职业显示的全部技能组（会同时影响共享这些组的其他职业）。</summary>
    public void SetAllGroupsEnabled(uint jobId, bool enabled)
    {
        var groups = ActionCatalog.GetGroupsForJob(jobId);
        for (var i = 0; i < groups.Count; i++)
        {
            this.SetGroupEnabled(groups[i], enabled);
        }
    }

    /// <summary>
    /// 把某职业的技能组开关与专属策略恢复为推荐默认。
    /// 只删除该职业涉及的覆盖值，不会影响未显示的技能组。
    /// </summary>
    public void RestoreJobDefaults(uint jobId)
    {
        var groups = ActionCatalog.GetGroupsForJob(jobId);
        for (var i = 0; i < groups.Count; i++)
        {
            this.ResetGroupEnabled(groups[i]);
            this.ResetGroupPolicy(groups[i]);
        }
    }

    // ---------------------------------------------------------------------
    // 校验
    // ---------------------------------------------------------------------

    /// <summary>
    /// 把非法配置值修正到合理范围，并清理指向不存在技能组的覆盖值。
    /// 读取配置后应当调用一次；每次在设置页修改后也调用一次再保存。
    /// </summary>
    public void Normalize()
    {
        if (this.UiDefaultsVersion < 1)
        {
            this.UiFontPercent = DefaultUiFontPercent;
            this.UiDefaultsVersion = 1;
        }

        this.UiFontPercent = Math.Clamp(this.UiFontPercent, MinUiFontPercent, MaxUiFontPercent);
        this.GroupEnabled ??= new Dictionary<string, bool>();
        this.GroupPolicies ??= new Dictionary<string, TargetPolicy>();

        var cleanedEnabled = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var pair in this.GroupEnabled)
        {
            var group = ActionCatalog.GetGroupById(pair.Key);
            if (group == null)
            {
                continue;
            }

            if (pair.Value != group.DefaultEnabled)
            {
                cleanedEnabled[group.Id] = pair.Value;
            }
        }

        this.GroupEnabled = cleanedEnabled;

        var cleanedPolicies = new Dictionary<string, TargetPolicy>(StringComparer.Ordinal);
        foreach (var pair in this.GroupPolicies)
        {
            var group = ActionCatalog.GetGroupById(pair.Key);
            var policy = pair.Value;
            if (group == null || policy == null)
            {
                continue;
            }

            TargetPolicyDefaults.Normalize(policy, group.Category);
            var defaults = TargetPolicyDefaults.CreateDefault(group.Category);
            if (!TargetPolicyDefaults.EqualsValue(policy, defaults))
            {
                cleanedPolicies[group.Id] = policy;
            }
        }

        this.GroupPolicies = cleanedPolicies;
    }

    /// <summary>
    /// 恢复默认设置。只修改内存中的值；调用方需要再调用 Save 才会写回文件。
    /// </summary>
    public void ResetToDefaults()
    {
        this.Enabled = true;
        this.OnlyInCombat = false;
        this.RangeCheck = true;
        this.UseSwiftcastForRaise = true;
        this.RaiseWithoutParty = true;
        this.UseFrostedGlass = false;
        this.UiFontPercent = DefaultUiFontPercent;
        this.UiDefaultsVersion = 1;
        this.GroupEnabled = new Dictionary<string, bool>();
        this.GroupPolicies = new Dictionary<string, TargetPolicy>();
    }
}
