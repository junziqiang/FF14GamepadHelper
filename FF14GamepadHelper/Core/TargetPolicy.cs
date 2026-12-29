using System;
using System.Collections.Generic;
using System.Linq;

namespace FF14GamepadHelper.Core;

/// <summary>是否优先/只选择防护职业（T）。</summary>
public enum TankPreference
{
    /// <summary>不额外限定，完全按排序依据选人。</summary>
    None = 0,

    /// <summary>有合格 T 时只在 T 中选；没有合格 T 时回退到全部候选。</summary>
    PreferTank = 1,

    /// <summary>只选合格 T；没有合格 T 时没有目标（取消本次按键）。</summary>
    TankOnly = 2,
}

/// <summary>一个技能组自己使用的排序依据。列表中的顺序就是比较顺序。</summary>
public enum TargetSortKey
{
    /// <summary>血量百分比从低到高。</summary>
    LowestHp = 0,

    /// <summary>职能顺序：T / 奶妈 / DPS 的排列。</summary>
    RoleOrder = 1,

    /// <summary>DPS 大类顺序：近战 / 远敏 / 法师。T 与奶妈排在此依据最后。</summary>
    DpsCategory = 2,

    /// <summary>DPS 具体职业顺序。T、奶妈及不在名单中的职业排在此依据最后。</summary>
    DpsJob = 3,

    /// <summary>仇恨从高到低（取 T 的目标的仇恨列表，见文档说明）。</summary>
    Enmity = 4,
}

/// <summary>
/// 固定搭档模式。当前设置界面暂时隐藏固定搭档，只保留数据与选人逻辑以便后续恢复；
/// <see cref="TargetPolicyDefaults.FixedPartnerEnabled"/> 为 false 时 Normalize 会清空这些字段。
/// </summary>
public enum FixedPartnerMode
{
    None = 0,
    PreferPartner = 1,
    PartnerOnly = 2,
}

/// <summary>
/// 一个技能组专属的目标策略。每个技能组只保存自己的一份，不再有共享策略模板。
/// <para>
/// 这里只保存数据；真正过滤和排序目标的是 <see cref="AllyTargetSelector"/>。
/// </para>
/// </summary>
public sealed class TargetPolicy
{
    /// <summary>排序依据，按顺序依次比较；第一项不同就直接决定，全部相同再按小队顺序。</summary>
    public List<TargetSortKey> SortOrder { get; set; } = new();

    /// <summary>职能顺序：从最优先到最不优先，必须恰好包含 T / 奶妈 / DPS 各一次。</summary>
    public List<PartyRole> RoleOrder { get; set; } = new(PriorityRules.DefaultSupportOrder);

    /// <summary>DPS 大类顺序：近战 / 远敏 / 法师。</summary>
    public List<DpsCategory> DpsCategoryOrder { get; set; } = new(JobRules.DefaultDpsCategoryOrder);

    /// <summary>DPS 具体职业顺序；包含全部进阶 DPS 职业（基础职业已并入），前面的优先。</summary>
    public List<uint> DpsJobOrder { get; set; } = new(JobRules.DefaultDpsJobOrder);

    /// <summary>是否只接管血量百分比严格低于 <see cref="ThresholdPercent"/> 的目标。</summary>
    public bool UseThreshold { get; set; }

    /// <summary>血量阈值（1–100）。</summary>
    public int ThresholdPercent { get; set; } = 100;

    /// <summary>固定给 T 的偏好。</summary>
    public TankPreference TankPreference { get; set; } = TankPreference.None;

    /// <summary>固定搭档模式（当前隐藏，保留字段与逻辑）。</summary>
    public FixedPartnerMode FixedPartnerMode { get; set; } = FixedPartnerMode.None;

    /// <summary>固定搭档的 ContentId；0 表示未指定（当前隐藏）。</summary>
    public ulong FixedPartnerContentId { get; set; }

    /// <summary>固定搭档显示名（当前隐藏）。</summary>
    public string FixedPartnerName { get; set; } = string.Empty;

    /// <summary>深拷贝一份策略数据。</summary>
    public TargetPolicy Clone()
    {
        return new TargetPolicy
        {
            SortOrder = this.SortOrder != null ? new List<TargetSortKey>(this.SortOrder) : new List<TargetSortKey>(),
            RoleOrder = this.RoleOrder != null ? new List<PartyRole>(this.RoleOrder) : new List<PartyRole>(),
            DpsCategoryOrder = this.DpsCategoryOrder != null ? new List<DpsCategory>(this.DpsCategoryOrder) : new List<DpsCategory>(),
            DpsJobOrder = this.DpsJobOrder != null ? new List<uint>(this.DpsJobOrder) : new List<uint>(),
            UseThreshold = this.UseThreshold,
            ThresholdPercent = this.ThresholdPercent,
            TankPreference = this.TankPreference,
            FixedPartnerMode = this.FixedPartnerMode,
            FixedPartnerContentId = this.FixedPartnerContentId,
            FixedPartnerName = this.FixedPartnerName,
        };
    }

    /// <summary>深拷贝并修正为一个可用于比较的策略。</summary>
    public TargetPolicy Normalized(AllyActionCategory category)
    {
        var copy = this.Clone();
        TargetPolicyDefaults.Normalize(copy, category);
        return copy;
    }
}

/// <summary>每技能策略的默认值、显示名、规范化与摘要。</summary>
public static class TargetPolicyDefaults
{
    /// <summary>
    /// 固定搭档相关功能的显示开关（当前暂时隐藏，保留代码与数据字段以便后续恢复）。
    /// 改为 true 后会清除 Normalize 的隐藏清理；设置界面仍需按开关重新加入固定搭档控件。
    /// 使用 static readonly 而不是 const，避免编译器把隐藏分支当作不可达代码。
    /// </summary>
    public static readonly bool FixedPartnerEnabled = false;

    /// <summary>设置界面与日志使用的排序依据全集（按建议的展示顺序）。</summary>
    public static readonly TargetSortKey[] AllSortKeys =
    {
        TargetSortKey.LowestHp,
        TargetSortKey.RoleOrder,
        TargetSortKey.DpsCategory,
        TargetSortKey.DpsJob,
        TargetSortKey.Enmity,
    };

    /// <summary>设置界面使用的固定给 T 选项。</summary>
    public static readonly TankPreference[] AllTankPreferences =
    {
        TankPreference.None,
        TankPreference.PreferTank,
        TankPreference.TankOnly,
    };

    /// <summary>创建一个技能组默认策略。</summary>
    /// <remarks>
    /// 复活：职能顺序 → 血量；治疗：血量 → 职能顺序，并启用 100% 阈值；
    /// 其他：职能顺序 → 血量。DPS 类型、DPS 职业与仇恨默认不参与排序，需要用户自行添加。
    /// </remarks>
    public static TargetPolicy CreateDefault(AllyActionCategory category)
    {
        var roleOrder = category switch
        {
            AllyActionCategory.Raise => PriorityRules.DefaultRaiseOrder,
            AllyActionCategory.Heal => PriorityRules.DefaultHealOrder,
            _ => PriorityRules.DefaultSupportOrder,
        };

        var sortOrder = category switch
        {
            AllyActionCategory.Heal => new List<TargetSortKey> { TargetSortKey.LowestHp, TargetSortKey.RoleOrder },
            _ => new List<TargetSortKey> { TargetSortKey.RoleOrder, TargetSortKey.LowestHp },
        };

        return new TargetPolicy
        {
            SortOrder = sortOrder,
            RoleOrder = new List<PartyRole>(roleOrder),
            DpsCategoryOrder = new List<DpsCategory>(JobRules.DefaultDpsCategoryOrder),
            DpsJobOrder = new List<uint>(JobRules.DefaultDpsJobOrder),
            UseThreshold = category == AllyActionCategory.Heal,
            ThresholdPercent = 100,
            TankPreference = TankPreference.None,
        };
    }

    /// <summary>把策略字段修正为合法值（原地修改）。</summary>
    public static void Normalize(TargetPolicy policy, AllyActionCategory category)
    {
        var defaults = CreateDefault(category);

        var order = new List<TargetSortKey>();
        if (policy.SortOrder != null)
        {
            for (var i = 0; i < policy.SortOrder.Count; i++)
            {
                var key = policy.SortOrder[i];
                if (Enum.IsDefined(typeof(TargetSortKey), key) && !order.Contains(key))
                {
                    order.Add(key);
                }
            }
        }

        if (order.Count == 0)
        {
            order.AddRange(defaults.SortOrder);
        }

        policy.SortOrder = order;
        policy.RoleOrder = PriorityRules.NormalizeOrder(policy.RoleOrder, defaults.RoleOrder);
        policy.DpsCategoryOrder = JobRules.NormalizeDpsCategoryOrder(policy.DpsCategoryOrder);
        policy.DpsJobOrder = JobRules.NormalizeDpsJobOrder(policy.DpsJobOrder);
        policy.ThresholdPercent = Math.Clamp(policy.ThresholdPercent, 1, 100);

        if (!Enum.IsDefined(typeof(TankPreference), policy.TankPreference))
        {
            policy.TankPreference = TankPreference.None;
        }

        if (!FixedPartnerEnabled)
        {
            policy.FixedPartnerMode = FixedPartnerMode.None;
            policy.FixedPartnerContentId = 0;
            policy.FixedPartnerName = string.Empty;
        }
        else
        {
            if (!Enum.IsDefined(typeof(FixedPartnerMode), policy.FixedPartnerMode))
            {
                policy.FixedPartnerMode = FixedPartnerMode.None;
            }

            policy.FixedPartnerName = string.IsNullOrWhiteSpace(policy.FixedPartnerName)
                ? string.Empty
                : policy.FixedPartnerName.Trim();
            if (policy.FixedPartnerContentId == 0)
            {
                policy.FixedPartnerName = string.Empty;
            }
        }
    }

    /// <summary>比较两份已规范化的策略是否内容相同（用于判断覆盖值是否只是默认值）。</summary>
    public static bool EqualsValue(TargetPolicy? left, TargetPolicy? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left == null || right == null)
        {
            return false;
        }

        return left.SortOrder.SequenceEqual(right.SortOrder)
            && left.RoleOrder.SequenceEqual(right.RoleOrder)
            && left.DpsCategoryOrder.SequenceEqual(right.DpsCategoryOrder)
            && left.DpsJobOrder.SequenceEqual(right.DpsJobOrder)
            && left.UseThreshold == right.UseThreshold
            && left.ThresholdPercent == right.ThresholdPercent
            && left.TankPreference == right.TankPreference
            && left.FixedPartnerMode == right.FixedPartnerMode
            && left.FixedPartnerContentId == right.FixedPartnerContentId
            && left.FixedPartnerName == right.FixedPartnerName;
    }

    /// <summary>排序依据的中文显示名（界面/摘要用）。</summary>
    public static string GetSortKeyDisplayName(TargetSortKey key)
    {
        return key switch
        {
            TargetSortKey.LowestHp => "血量从低到高",
            TargetSortKey.RoleOrder => "职能顺序",
            TargetSortKey.DpsCategory => "DPS 类型（近战 / 远敏 / 法师）",
            TargetSortKey.DpsJob => "DPS 职业顺序",
            TargetSortKey.Enmity => "仇恨从高到低（T 的仇恨）",
            _ => key.ToString(),
        };
    }

    /// <summary>摘要里使用的短名称。</summary>
    public static string GetSortKeyShortName(TargetSortKey key)
    {
        return key switch
        {
            TargetSortKey.LowestHp => "血量",
            TargetSortKey.RoleOrder => "职能",
            TargetSortKey.DpsCategory => "DPS类型",
            TargetSortKey.DpsJob => "DPS职业",
            TargetSortKey.Enmity => "仇恨",
            _ => "?",
        };
    }

    /// <summary>固定给 T 的显示名。</summary>
    public static string GetTankPreferenceDisplayName(TankPreference preference)
    {
        return preference switch
        {
            TankPreference.PreferTank => "优先给 T",
            TankPreference.TankOnly => "只给 T",
            _ => "不指定",
        };
    }

    /// <summary>生成一行策略摘要，例如“只给 T · 职能 → 血量”。</summary>
    public static string Describe(TargetPolicy policy)
    {
        var sort = policy.SortOrder == null || policy.SortOrder.Count == 0
            ? "按小队顺序"
            : string.Join(" → ", policy.SortOrder.Select(GetSortKeyShortName));

        return policy.TankPreference switch
        {
            TankPreference.PreferTank => $"{GetTankPreferenceDisplayName(policy.TankPreference)} · {sort}",
            TankPreference.TankOnly => $"{GetTankPreferenceDisplayName(policy.TankPreference)} · {sort}",
            _ => sort,
        };
    }
}
