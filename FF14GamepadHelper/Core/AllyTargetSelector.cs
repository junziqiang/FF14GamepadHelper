using System.Collections.Generic;

namespace FF14GamepadHelper.Core;

/// <summary>
/// 纯规则的目标选择器：输入一份小队快照，输出当前应该复活/治疗的目标。
/// <para>
/// 这里不读取游戏内存，也不施放技能，所以规则可以脱离游戏单独验证。
/// 控制器（<see cref="GamepadHelperController"/>）负责把真实游戏数据做成快照，
/// 再把结果交给本类计算。
/// </para>
/// <para>
/// 规则摘要（与需求对应）：
/// <list type="bullet">
/// <item>复活：只考虑已经倒地、且没有复活标记的队员；按用户配置的职能顺序（默认奶妈 → T → DPS）选择。</item>
/// <item>治疗：只考虑存活且未满血的队员；默认先选血量百分比最低者，百分比相同时按用户配置的职能顺序（默认 T → DPS → 奶妈）。
/// 也可以配置为先按职能顺序、同一职能内再比较血量百分比。</item>
/// <item>优先级完全相同时，按小队列表顺序（PartyIndex 较小者优先），保证结果稳定。</item>
/// </list>
/// </para>
/// </summary>
public static class AllyTargetSelector
{
    /// <summary>
    /// 选择下一个复活目标。
    /// </summary>
    /// <param name="members">当前小队成员快照，允许为空集合。</param>
    /// <param name="requireInRange">
    /// true 时跳过不在 30 米内的目标；false 时只按职业优先级选择，距离交给游戏判断。
    /// </param>
    /// <param name="rolePriority">
    /// 用户配置的职能优先级顺序。为 null 或格式无效时使用默认顺序：奶妈 → T → DPS。
    /// </param>
    /// <returns>应该复活的目标；没有符合条件的目标时返回 null。</returns>
    public static PartyMemberSnapshot? SelectRaiseTarget(
        IReadOnlyList<PartyMemberSnapshot> members,
        bool requireInRange,
        IReadOnlyList<PartyRole>? rolePriority = null)
    {
        PartyMemberSnapshot? best = null;

        // 遍历全部队员（包括剧情 NPC 队友），逐个比较；人数很少，不需要复杂的数据结构。
        for (var i = 0; i < members.Count; i++)
        {
            var candidate = members[i];

            // 只有“确实死亡”的队友才需要复活。
            if (!candidate.IsDead)
            {
                continue;
            }

            // 已经有复活标记（状态 148）的目标跳过：
            // 说明已经有人对他读条或已经拉起来，等待标记生效即可。
            if (candidate.HasRaiseStatus)
            {
                continue;
            }

            // 开启距离检查时，太远的目标无法施法，直接跳过，
            // 让规则继续考虑下一个优先级的目标。
            if (requireInRange && !candidate.InRange)
            {
                continue;
            }

            // 取不到目标 ID 时无法调用 UseAction；跳过，避免对 0 号目标施法。
            if (candidate.TargetId == 0)
            {
                continue;
            }

            if (best == null || CompareForRaise(candidate, best, rolePriority) < 0)
            {
                best = candidate;
            }
        }

        return best;
    }

    /// <summary>
    /// 选择下一个治疗目标。
    /// </summary>
    /// <param name="members">当前小队成员快照，允许为空集合。</param>
    /// <param name="requireInRange">true 时跳过不在 30 米内的目标。</param>
    /// <param name="thresholdPercent">
    /// 血量阈值（1–100）。只有血量百分比 **严格低于** 该值的目标才会被选中。
    /// 默认 100 表示“只要有人没满血就治疗”。
    /// </param>
    /// <param name="rolePriority">
    /// 用户配置的职能优先级顺序。为 null 或格式无效时使用默认顺序：T → DPS → 奶妈。
    /// </param>
    /// <param name="mode">
    /// 治疗选人方式：默认先比较血量百分比、同血量再比较职能；也可以先比较职能、同职能再比较血量。
    /// </param>
    /// <returns>应该治疗的目标；全员满血、全部不符合阈值或没有可施法目标时返回 null。</returns>
    public static PartyMemberSnapshot? SelectHealTarget(
        IReadOnlyList<PartyMemberSnapshot> members,
        bool requireInRange,
        int thresholdPercent,
        IReadOnlyList<PartyRole>? rolePriority = null,
        HealPriorityMode mode = HealPriorityMode.LowestHpFirst)
    {
        PartyMemberSnapshot? best = null;

        for (var i = 0; i < members.Count; i++)
        {
            var candidate = members[i];

            // 已经倒地的队友不能通过治疗技能救活，交给复活规则处理。
            if (candidate.IsDead || candidate.MaxHp == 0)
            {
                continue;
            }

            // 满血的目标不治疗。这也是“全员满血不施放治疗”的直接实现：
            // 每个人都会在这里被跳过，最终返回 null。
            if (candidate.CurrentHp >= candidate.MaxHp)
            {
                continue;
            }

            if (requireInRange && !candidate.InRange)
            {
                continue;
            }

            if (candidate.TargetId == 0)
            {
                continue;
            }

            // 用整数比较“当前血量 * 100 / 最大血量 < 阈值”，避免浮点误差导致
            // 99.99999% 和 100% 判断不一致。thresholdPercent 最大 100，
            // currentHp <= maxHp <= uint.MaxValue，所以乘积不会溢出 ulong。
            var scaledHp = (ulong)candidate.CurrentHp * 100UL;
            var scaledThreshold = (ulong)candidate.MaxHp * (ulong)thresholdPercent;
            if (scaledHp >= scaledThreshold)
            {
                continue;
            }

            if (best == null || CompareForHeal(candidate, best, rolePriority, mode) < 0)
            {
                best = candidate;
            }
        }

        return best;
    }

    /// <summary>
    /// 比较两个目标在“复活优先级”上的高低。
    /// 返回值小于 0 表示 a 比 b 更应优先被复活。
    /// <para>优先级：用户配置的职能顺序（默认 奶妈 → T → DPS）；同职能时小队顺序靠前者优先。</para>
    /// </summary>
    /// <param name="rolePriority">职能顺序；为 null 或无效时使用默认复活顺序。</param>
    public static int CompareForRaise(
        PartyMemberSnapshot a,
        PartyMemberSnapshot b,
        IReadOnlyList<PartyRole>? rolePriority = null)
    {
        var roleCompare = RaiseRoleRank(a.Role, rolePriority).CompareTo(RaiseRoleRank(b.Role, rolePriority));
        if (roleCompare != 0)
        {
            return roleCompare;
        }

        return a.PartyIndex.CompareTo(b.PartyIndex);
    }

    /// <summary>
    /// 比较两个目标在“治疗优先级”上的高低。
    /// 返回值小于 0 表示 a 比 b 更应优先被治疗。
    /// <para>
    /// 默认顺序：血量百分比更低者 → 用户配置的职能顺序（默认 T → DPS → 奶妈）→ 小队顺序。
    /// 当 <paramref name="mode"/> 为 <see cref="HealPriorityMode.RoleOrderFirst"/> 时，
    /// 改为：用户配置的职能顺序 → 血量百分比更低者 → 小队顺序。
    /// 百分比比较使用交叉相乘：a.CurrentHp / a.MaxHp 与 b.CurrentHp / b.MaxHp
    /// 等价于比较 a.CurrentHp * b.MaxHp 与 b.CurrentHp * a.MaxHp。
    /// </para>
    /// </summary>
    /// <param name="rolePriority">职能顺序；为 null 或无效时使用默认治疗顺序。</param>
    /// <param name="mode">先比较血量还是先比较职能。</param>
    public static int CompareForHeal(
        PartyMemberSnapshot a,
        PartyMemberSnapshot b,
        IReadOnlyList<PartyRole>? rolePriority = null,
        HealPriorityMode mode = HealPriorityMode.LowestHpFirst)
    {
        // 两个 MaxHp 都应当大于 0；调用方已过滤，但这里再做防御。
        var left = (ulong)a.CurrentHp * b.MaxHp;
        var right = (ulong)b.CurrentHp * a.MaxHp;
        var hpCompare = left.CompareTo(right);
        var roleCompare = HealRoleRank(a.Role, rolePriority).CompareTo(HealRoleRank(b.Role, rolePriority));

        if (mode == HealPriorityMode.RoleOrderFirst)
        {
            // 先按用户设置的职能顺序；同一职能内再选血量更低的。
            if (roleCompare != 0)
            {
                return roleCompare;
            }

            if (hpCompare != 0)
            {
                return hpCompare;
            }
        }
        else
        {
            // 默认：比例更小（left < right）的人优先；比例相同再看职能。
            if (hpCompare != 0)
            {
                return hpCompare;
            }

            if (roleCompare != 0)
            {
                return roleCompare;
            }
        }

        return a.PartyIndex.CompareTo(b.PartyIndex);
    }

    /// <summary>
    /// 复活时某职能的优先级名次：数字越小越优先。
    /// 顺序来自用户配置；默认是 奶妈 → T → DPS。
    /// </summary>
    public static int RaiseRoleRank(PartyRole role, IReadOnlyList<PartyRole>? rolePriority = null)
    {
        return PriorityRules.GetRoleRank(role, rolePriority, forRaise: true);
    }

    /// <summary>
    /// 治疗时某职能的优先级名次：数字越小越优先。
    /// 顺序来自用户配置；默认是 T → DPS → 奶妈（注意与默认复活顺序不同）。
    /// </summary>
    public static int HealRoleRank(PartyRole role, IReadOnlyList<PartyRole>? rolePriority = null)
    {
        return PriorityRules.GetRoleRank(role, rolePriority, forRaise: false);
    }
}
