using System.Collections.Generic;

namespace FF14GamepadHelper.Core;

/// <summary>
/// 职能顺序的纯数据规则：默认顺序、配置合法性检查、名次计算和界面文本。
/// <para>
/// 这里的优先级指的是<b>目标队员的职能顺序</b>，不是施法者职业，也不是技能之间的先后。
/// 具体的候选过滤和排序方式由 <see cref="TargetPolicy"/> 决定。
/// </para>
/// </summary>
public static class PriorityRules
{
    private static readonly PartyRole[] DefaultRaiseRoles =
        { PartyRole.Healer, PartyRole.Tank, PartyRole.Dps };

    private static readonly PartyRole[] DefaultHealRoles =
        { PartyRole.Tank, PartyRole.Dps, PartyRole.Healer };

    private static readonly PartyRole[] DefaultSupportRoles =
        { PartyRole.Tank, PartyRole.Healer, PartyRole.Dps };

    /// <summary>默认的复活职能顺序（只读，不要修改返回的集合）。</summary>
    public static IReadOnlyList<PartyRole> DefaultRaiseOrder => DefaultRaiseRoles;

    /// <summary>默认的治疗职能顺序（只读，不要修改返回的集合）。</summary>
    public static IReadOnlyList<PartyRole> DefaultHealOrder => DefaultHealRoles;

    /// <summary>默认的护盾/辅助/减伤职能顺序（只读，不要修改返回的集合）。</summary>
    public static IReadOnlyList<PartyRole> DefaultSupportOrder => DefaultSupportRoles;

    /// <summary>判断一份职能顺序是否恰好包含 T、奶妈、DPS 各一次。</summary>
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
    /// 返回一份可用于比较的职能顺序副本。缺失、重复或损坏时回退到
    /// <paramref name="fallback"/>。
    /// </summary>
    public static List<PartyRole> NormalizeOrder(
        IReadOnlyList<PartyRole>? rolePriority,
        IReadOnlyList<PartyRole> fallback)
    {
        var source = IsValidOrder(rolePriority) ? rolePriority! : fallback;
        return new List<PartyRole>(source);
    }

    /// <summary>计算职能的优先级名次：0 最优先，1 次之，2 最后。</summary>
    public static int GetRoleRank(
        PartyRole role,
        IReadOnlyList<PartyRole>? rolePriority,
        IReadOnlyList<PartyRole> fallback)
    {
        var effective = IsValidOrder(rolePriority) ? rolePriority! : fallback;

        for (var i = 0; i < effective.Count; i++)
        {
            if (effective[i] == role)
            {
                return i;
            }
        }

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
