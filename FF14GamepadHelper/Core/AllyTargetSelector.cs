using System;
using System.Collections.Generic;

namespace FF14GamepadHelper.Core;

/// <summary>一次目标选择的结果：选中的目标（没有则为 null）以及通过硬性过滤的候选数量。</summary>
public readonly record struct AllyTargetSelection(PartyMemberSnapshot? Target, int CandidateCount)
{
    public static AllyTargetSelection None => new(null, 0);
}

/// <summary>
/// 指向性队友技能的纯规则选人器。输入小队快照、技能分类和该技能组专属的策略，输出应选中的目标。
/// <para>
/// 不读取游戏内存、不施放技能，因此可以脱离游戏单独测试。
/// 控制器负责把游戏数据做成快照，并按“动作 ID → 技能组 → 该技能自己的策略”的路径调用这里。
/// </para>
/// </summary>
public static class AllyTargetSelector
{
    /// <summary>
    /// 按技能自己的策略选择目标。
    /// </summary>
    /// <param name="members">小队成员快照，允许为空。</param>
    /// <param name="category">技能分类：决定目标是倒地还是存活等硬性条件。</param>
    /// <param name="policy">技能组自己的策略（内部会先规范化，不修改传入对象）。</param>
    /// <param name="canTargetSelf">游戏动作是否允许以自己为目标。</param>
    /// <param name="requireInRange">是否过滤不在 30 米内的目标。</param>
    public static AllyTargetSelection Select(
        IReadOnlyList<PartyMemberSnapshot> members,
        AllyActionCategory category,
        TargetPolicy policy,
        bool canTargetSelf,
        bool requireInRange)
    {
        if (members == null || members.Count == 0 || policy == null)
        {
            return AllyTargetSelection.None;
        }

        var normalized = policy.Normalized(category);
        var eligible = new List<PartyMemberSnapshot>(members.Count);
        PartyMemberSnapshot? partnerMatch = null;
        var candidateCount = 0;

        for (var i = 0; i < members.Count; i++)
        {
            var candidate = members[i];
            if (!IsEligible(candidate, category, normalized, canTargetSelf, requireInRange))
            {
                continue;
            }

            // 固定搭档当前暂时隐藏：Normalize 会把 FixedPartnerMode 清为 None，因此这段逻辑
            // 在正常配置路径不会触发；保留它以便后续恢复固定搭档功能。
            var isFixedPartner = TargetPolicyDefaults.FixedPartnerEnabled
                && normalized.FixedPartnerMode != FixedPartnerMode.None
                && normalized.FixedPartnerContentId != 0
                && candidate.ContentId == normalized.FixedPartnerContentId;

            if (normalized.FixedPartnerMode == FixedPartnerMode.PartnerOnly)
            {
                if (!isFixedPartner)
                {
                    continue;
                }

                candidateCount++;
                if (partnerMatch == null || candidate.PartyIndex < partnerMatch.PartyIndex)
                {
                    partnerMatch = candidate;
                }

                continue;
            }

            candidateCount++;
            eligible.Add(candidate);

            if (isFixedPartner && partnerMatch == null)
            {
                partnerMatch = candidate;
            }
        }

        if (normalized.FixedPartnerMode == FixedPartnerMode.PartnerOnly)
        {
            return new AllyTargetSelection(partnerMatch, candidateCount);
        }

        if (TargetPolicyDefaults.FixedPartnerEnabled
            && normalized.FixedPartnerMode == FixedPartnerMode.PreferPartner
            && partnerMatch != null)
        {
            return new AllyTargetSelection(partnerMatch, candidateCount);
        }

        if (candidateCount == 0)
        {
            return AllyTargetSelection.None;
        }

        // 固定给 T：先按“优先 / 只给 T”筛候选；排序依据仍然在剩余候选里起作用。
        if (normalized.TankPreference != TankPreference.None)
        {
            var tanks = new List<PartyMemberSnapshot>();
            for (var i = 0; i < eligible.Count; i++)
            {
                if (eligible[i].Role == PartyRole.Tank)
                {
                    tanks.Add(eligible[i]);
                }
            }

            if (normalized.TankPreference == TankPreference.TankOnly)
            {
                if (tanks.Count == 0)
                {
                    return new AllyTargetSelection(null, candidateCount);
                }

                eligible = tanks;
            }
            else if (tanks.Count > 0)
            {
                eligible = tanks;
            }
        }

        PartyMemberSnapshot? best = null;
        for (var i = 0; i < eligible.Count; i++)
        {
            var candidate = eligible[i];
            if (best == null || Compare(candidate, best, normalized) < 0)
            {
                best = candidate;
            }
        }

        return new AllyTargetSelection(best, candidateCount);
    }

    private static bool IsEligible(
        PartyMemberSnapshot candidate,
        AllyActionCategory category,
        TargetPolicy policy,
        bool canTargetSelf,
        bool requireInRange)
    {
        if (candidate.TargetId == 0)
        {
            return false;
        }

        if (!canTargetSelf && candidate.IsSelf)
        {
            return false;
        }

        if (requireInRange && !candidate.InRange)
        {
            return false;
        }

        if (category == AllyActionCategory.Raise)
        {
            return candidate.IsDead && !candidate.HasRaiseStatus;
        }

        if (candidate.IsDead || candidate.MaxHp == 0)
        {
            return false;
        }

        // 治疗类永远只对受伤目标生效；其他类别只有开启阈值时才过滤。
        if (category == AllyActionCategory.Heal || policy.UseThreshold)
        {
            if (candidate.CurrentHp >= candidate.MaxHp)
            {
                return false;
            }

            if (policy.UseThreshold)
            {
                var threshold = Math.Clamp(policy.ThresholdPercent, 1, 100);
                var scaledHp = (ulong)candidate.CurrentHp * 100UL;
                var scaledThreshold = (ulong)candidate.MaxHp * (ulong)threshold;
                if (scaledHp >= scaledThreshold)
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>按策略里的排序依据依次比较；全部相同则按小队顺序保持稳定。</summary>
    private static int Compare(PartyMemberSnapshot a, PartyMemberSnapshot b, TargetPolicy policy)
    {
        for (var i = 0; i < policy.SortOrder.Count; i++)
        {
            var key = policy.SortOrder[i];
            int compare = key switch
            {
                TargetSortKey.LowestHp => CompareHp(a, b),
                TargetSortKey.RoleOrder => CompareRole(a, b, policy.RoleOrder),
                TargetSortKey.DpsCategory => CompareDpsCategory(a, b, policy.DpsCategoryOrder),
                TargetSortKey.DpsJob => CompareDpsJob(a, b, policy.DpsJobOrder),
                TargetSortKey.Enmity => b.Enmity.CompareTo(a.Enmity),
                _ => 0,
            };

            if (compare != 0)
            {
                return compare;
            }
        }

        return a.PartyIndex.CompareTo(b.PartyIndex);
    }

    private static int CompareHp(PartyMemberSnapshot a, PartyMemberSnapshot b)
    {
        // 两个 MaxHp 都应当大于 0；调用方已过滤。
        return ((ulong)a.CurrentHp * b.MaxHp).CompareTo((ulong)b.CurrentHp * a.MaxHp);
    }

    private static int CompareRole(PartyMemberSnapshot a, PartyMemberSnapshot b, IReadOnlyList<PartyRole> roleOrder)
    {
        return PriorityRules
            .GetRoleRank(a.Role, roleOrder, roleOrder)
            .CompareTo(PriorityRules.GetRoleRank(b.Role, roleOrder, roleOrder));
    }

    private static int CompareDpsCategory(
        PartyMemberSnapshot a,
        PartyMemberSnapshot b,
        IReadOnlyList<DpsCategory> categoryOrder)
    {
        return GetDpsCategoryRank(a, categoryOrder).CompareTo(GetDpsCategoryRank(b, categoryOrder));
    }

    private static int GetDpsCategoryRank(PartyMemberSnapshot member, IReadOnlyList<DpsCategory> categoryOrder)
    {
        // 非 DPS 或未知职业排在所有 DPS 大类之后；同为非 DPS 时相等，继续下一项排序依据。
        if (!JobRules.TryGetDpsCategory(member.JobId, out var category))
        {
            return categoryOrder.Count;
        }

        for (var i = 0; i < categoryOrder.Count; i++)
        {
            if (categoryOrder[i] == category)
            {
                return i;
            }
        }

        return categoryOrder.Count;
    }

    private static int CompareDpsJob(PartyMemberSnapshot a, PartyMemberSnapshot b, IReadOnlyList<uint> jobOrder)
    {
        return GetDpsJobRank(a, jobOrder).CompareTo(GetDpsJobRank(b, jobOrder));
    }

    private static int GetDpsJobRank(PartyMemberSnapshot member, IReadOnlyList<uint> jobOrder)
    {
        // 只对名单中的 DPS 职业排位；T、奶妈与未知职业排最后。
        var jobId = ActionCatalog.NormalizeJobId(member.JobId);
        for (var i = 0; i < jobOrder.Count; i++)
        {
            if (jobOrder[i] == jobId)
            {
                return i;
            }
        }

        return jobOrder.Count;
    }
}
