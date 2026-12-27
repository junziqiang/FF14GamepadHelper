using System.Collections.Generic;

namespace FF14GamepadHelper.Core;

/// <summary>
/// 选择治疗目标时，血量与职能优先级的先后关系。
/// </summary>
public enum HealPriorityMode
{
    /// <summary>默认：先选血量百分比最低的队友；百分比相同时再按职能顺序。</summary>
    LowestHpFirst = 0,

    /// <summary>先按配置的职能顺序选人；同一职能内再选血量百分比最低的。</summary>
    RoleOrderFirst = 1,
}

/// <summary>
/// 目标优先级的纯数据规则：默认顺序、配置合法性检查、职能名次计算和界面文本。
/// <para>
/// 优先级指的是<b>目标队员的职能顺序</b>，不是施法者职业，也不是技能选择顺序。
/// 插件按每个队员的职能（T / 奶妈 / DPS）归入用户配置的顺序；同职能内再按小队顺序
/// （复活）或血量百分比（治疗，视模式而定）比较。
/// </para>
/// </summary>
public static class PriorityRules
{
    /// <summary>复活的默认职能优先级：奶妈 → T → DPS。</summary>
    private static readonly PartyRole[] DefaultRaiseRoles =
        { PartyRole.Healer, PartyRole.Tank, PartyRole.Dps };

    /// <summary>治疗的默认职能优先级（用于同血量时）：T → DPS → 奶妈。</summary>
    private static readonly PartyRole[] DefaultHealRoles =
        { PartyRole.Tank, PartyRole.Dps, PartyRole.Healer };

    /// <summary>默认的复活职能顺序（只读，不要修改返回的集合）。</summary>
    public static IReadOnlyList<PartyRole> DefaultRaiseOrder => DefaultRaiseRoles;

    /// <summary>默认的治疗职能顺序（只读，不要修改返回的集合）。</summary>
    public static IReadOnlyList<PartyRole> DefaultHealOrder => DefaultHealRoles;

    /// <summary>
    /// 判断一份职能顺序是否恰好包含 T、奶妈、DPS 各一次。
    /// 这样界面上不会出现重复或缺失的职能，比较时也一定能够找出名次。
    /// </summary>
    public static bool IsValidOrder(IReadOnlyList<PartyRole>? rolePriority)
    {
        if (rolePriority == null || rolePriority.Count != 3)
        {
            return false;
        }

        var seen = 0;
        for (var i = 0; i < rolePriority.Count; i++)
        {
            var role = rolePriority[i];
            if (role != PartyRole.Tank && role != PartyRole.Healer && role != PartyRole.Dps)
            {
                return false;
            }

            var bit = 1 << (int)role;
            if ((seen & bit) != 0)
            {
                return false;
            }

            seen |= bit;
        }

        return seen == 0b111;
    }

    /// <summary>
    /// 返回一份可用于比较的职能顺序副本。配置损坏、缺失或重复时回退到该用途的默认顺序。
    /// </summary>
    /// <param name="rolePriority">配置里读出的顺序，可能为 null。</param>
    /// <param name="forRaise">true 表示复活顺序，false 表示治疗顺序。</param>
    public static List<PartyRole> NormalizeOrder(IReadOnlyList<PartyRole>? rolePriority, bool forRaise)
    {
        var source = IsValidOrder(rolePriority)
            ? rolePriority!
            : forRaise ? DefaultRaiseOrder : DefaultHealOrder;

        return new List<PartyRole>(source);
    }

    /// <summary>
    /// 计算职能的优先级名次：0 最优先，1 次之，2 最后。
    /// 如果传入的顺序无效，使用该用途的默认顺序。
    /// </summary>
    public static int GetRoleRank(PartyRole role, IReadOnlyList<PartyRole>? rolePriority, bool forRaise)
    {
        var effective = IsValidOrder(rolePriority)
            ? rolePriority!
            : forRaise ? DefaultRaiseOrder : DefaultHealOrder;

        for (var i = 0; i < effective.Count; i++)
        {
            if (effective[i] == role)
            {
                return i;
            }
        }

        // 正常情况下不会到达这里（三个职能都在合法顺序中）。返回默认顺序的名次作为兜底。
        var fallback = forRaise ? DefaultRaiseOrder : DefaultHealOrder;
        for (var i = 0; i < fallback.Count; i++)
        {
            if (fallback[i] == role)
            {
                return i;
            }
        }

        return fallback.Count;
    }

    /// <summary>职能在界面和日志里使用的短名称。</summary>
    public static string RoleDisplayName(PartyRole role)
    {
        return role switch
        {
            PartyRole.Tank => "T",
            PartyRole.Healer => "奶妈",
            _ => "DPS",
        };
    }

    /// <summary>把一份顺序格式化为“奶妈 → T → DPS”这样的文本。</summary>
    public static string FormatOrder(IReadOnlyList<PartyRole> rolePriority)
    {
        var text = string.Empty;
        for (var i = 0; i < rolePriority.Count; i++)
        {
            if (i > 0)
            {
                text += " → ";
            }

            text += RoleDisplayName(rolePriority[i]);
        }

        return text;
    }
}
