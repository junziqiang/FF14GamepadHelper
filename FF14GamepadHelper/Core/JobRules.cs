using System.Collections.Generic;
using System.Linq;

namespace FF14GamepadHelper.Core;

/// <summary>
/// 职业与通用动作规则：哪些职业是 T/奶妈/DPS，哪些职业可以在复活前使用即刻咏唱，
/// 以及 MP 消耗的单位换算。
/// <para>
/// 这里只做“查表”，不读取游戏状态，也不执行施法，方便阅读和单独测试。
/// 哪些指向性技能可以被接管、按什么等级和职业开放，由
/// <see cref="ActionCatalog"/> 中的技能组表管理。
/// </para>
/// </summary>
public static class JobRules
{
    /// <summary>游戏状态“已被复活/等待复活”的状态 ID（Raise）。</summary>
    public const uint RaiseStatusId = 148;

    /// <summary>单体治疗与复活技能的最大目标距离（游戏内单位，通常称为“米”）。</summary>
    public const float MaxTargetRange = 30f;

    /// <summary>即刻咏唱（Swiftcast）的技能 ID；拥有复活技能的法系职业可以使用。</summary>
    public const uint SwiftcastActionId = 7561;

    /// <summary>即刻咏唱生效时角色身上的状态 ID，用于避免在状态已经存在时重复施放。</summary>
    public const uint SwiftcastStatusId = 167;

    /// <summary>学会即刻咏唱所需的最低等级。</summary>
    public const int SwiftcastMinLevel = 18;

    /// <summary>技能表 <c>PrimaryCostType</c> 中表示 MP 消耗的值。</summary>
    public const byte MpCostType = 3;

    /// <summary>技能表中的 MP 消耗以 100 MP 为单位保存。</summary>
    public const int MpCostUnit = 100;

    /// <summary>
    /// 把技能表里的主消耗换算成实际 MP 数值。
    /// <para>
    /// 只有 <c>PrimaryCostType == 3</c> 才是 MP，且 <c>PrimaryCostValue</c> 以 100 MP 为单位
    /// （例如复活为 24，即 2400 MP）。治疗百合、以太超流、蛇胆等其他资源不是 MP，返回 0，
    /// 不会参与“当前 MP 是否足够”的检查。
    /// </para>
    /// </summary>
    public static int ConvertPrimaryCostToMp(byte primaryCostType, ushort primaryCostValue)
    {
        return primaryCostType == MpCostType ? primaryCostValue * MpCostUnit : 0;
    }

    /// <summary>
    /// 防护职业的 ClassJob ID：骑士、战士、暗黑骑士、绝枪战士。
    /// 基础职业（剑术师/斧术师等）会先经 <see cref="ActionCatalog.NormalizeJobId"/> 归一化到进阶职业。
    /// </summary>
    private static readonly HashSet<uint> TankJobIds = new() { 19, 21, 32, 37 };

    /// <summary>
    /// 治疗职业的 ClassJob ID：白魔法师、学者、占星术士、贤者。
    /// 基础职业幻术师会先归一化为白魔法师。
    /// </summary>
    private static readonly HashSet<uint> HealerJobIds = new() { 24, 28, 33, 40 };

    /// <summary>
    /// 拥有复活技能、因此可以在复活前使用即刻咏唱的职业：
    /// 奶妈职业 + 召唤师(27) + 赤魔法师(35)；秘术师会归一化为召唤师。
    /// </summary>
    private static readonly HashSet<uint> RaiseCapableJobIds = new() { 24, 27, 28, 33, 35, 40 };

    /// <summary>默认职业顺序中的防护职业部分。</summary>
    private static readonly uint[] TankJobOrder =
    {
        19, 21, 32, 37,
    };

    /// <summary>默认职业顺序中的治疗职业部分。</summary>
    private static readonly uint[] HealerJobOrder =
    {
        24, 28, 33, 40,
    };

    /// <summary>默认职业顺序中的进攻职业部分：按“近战 → 远敏 → 法师”分组。</summary>
    private static readonly uint[] DpsJobGroupOrder =
    {
        // 近战
        22, 20, 30, 34, 39, 41,
        // 远敏
        23, 31, 38,
        // 法师
        25, 27, 35, 42, 36,
    };

    private static readonly uint[] DefaultSupportJobOrderArray =
        TankJobOrder.Concat(HealerJobOrder).Concat(DpsJobGroupOrder).ToArray();

    private static readonly uint[] DefaultRaiseJobOrderArray =
        HealerJobOrder.Concat(TankJobOrder).Concat(DpsJobGroupOrder).ToArray();

    private static readonly uint[] DefaultHealJobOrderArray =
        TankJobOrder.Concat(DpsJobGroupOrder).Concat(HealerJobOrder).ToArray();

    private static readonly HashSet<uint> AllJobOrderIds = new(DefaultSupportJobOrderArray);

    /// <summary>默认职业顺序：复活为奶妈优先，治疗为 T 优先，其余为 T、奶妈优先。</summary>
    public static IReadOnlyList<uint> GetDefaultJobOrder(AllyActionCategory category)
    {
        return category switch
        {
            AllyActionCategory.Raise => DefaultRaiseJobOrderArray,
            AllyActionCategory.Heal => DefaultHealJobOrderArray,
            _ => DefaultSupportJobOrderArray,
        };
    }

    /// <summary>
    /// 返回一份完整的全部职业顺序：保留用户顺序里的合法职业，去重，
    /// 再把缺失职业按 <paramref name="fallback"/> 追加到末尾；缺失项按默认辅助顺序补齐。
    /// </summary>
    public static List<uint> NormalizeJobOrder(IReadOnlyList<uint>? order, IReadOnlyList<uint>? fallback)
    {
        var defaults = new List<uint>(DefaultSupportJobOrderArray.Length);
        if (fallback != null)
        {
            for (var i = 0; i < fallback.Count; i++)
            {
                var jobId = fallback[i];
                if (AllJobOrderIds.Contains(jobId) && !defaults.Contains(jobId))
                {
                    defaults.Add(jobId);
                }
            }
        }

        for (var i = 0; i < DefaultSupportJobOrderArray.Length; i++)
        {
            if (!defaults.Contains(DefaultSupportJobOrderArray[i]))
            {
                defaults.Add(DefaultSupportJobOrderArray[i]);
            }
        }

        var result = new List<uint>(defaults.Count);
        if (order != null)
        {
            for (var i = 0; i < order.Count; i++)
            {
                var jobId = order[i];
                if (AllJobOrderIds.Contains(jobId) && !result.Contains(jobId))
                {
                    result.Add(jobId);
                }
            }
        }

        for (var i = 0; i < defaults.Count; i++)
        {
            if (!result.Contains(defaults[i]))
            {
                result.Add(defaults[i]);
            }
        }

        return result;
    }

    /// <summary>规范“不考虑的职业”列表：只保留已知职业并去重。</summary>
    public static List<uint> NormalizeExcludedJobs(IReadOnlyList<uint>? jobs)
    {
        var result = new List<uint>();
        if (jobs == null)
        {
            return result;
        }

        for (var i = 0; i < jobs.Count; i++)
        {
            var jobId = jobs[i];
            if (AllJobOrderIds.Contains(jobId) && !result.Contains(jobId))
            {
                result.Add(jobId);
            }
        }

        return result;
    }

    /// <summary>
    /// 根据 ClassJob ID 判断职能。除了明确的 T 和奶妈，其余战斗职业都视为 DPS。
    /// </summary>
    public static PartyRole GetRole(uint jobId)
    {
        jobId = ActionCatalog.NormalizeJobId(jobId);
        if (TankJobIds.Contains(jobId))
        {
            return PartyRole.Tank;
        }

        if (HealerJobIds.Contains(jobId))
        {
            return PartyRole.Healer;
        }

        return PartyRole.Dps;
    }

    /// <summary>
    /// 判断该职业是否属于治疗职业（用于“复活/治疗时的职能优先级”）。
    /// 插件现在也会接管拥有治疗/复活技能的非奶妈职业（如赤魔法师、召唤师、骑士、青魔法师），
    /// 因此不要再用这个方法限制“哪些职业能用插件”。
    /// </summary>
    public static bool IsHealerJob(uint jobId)
    {
        return HealerJobIds.Contains(ActionCatalog.NormalizeJobId(jobId));
    }

    /// <summary>
    /// 该职业在当前（等级同步后的）等级下是否可以在复活前使用即刻咏唱。
    /// <para>
    /// 这里只判断职业和等级；技能是否冷却完毕、角色是否已经带有状态，
    /// 由控制器在运行时通过 ActionManager 和角色状态检查。
    /// </para>
    /// </summary>
    public static bool CanUseSwiftcast(uint jobId, int level)
    {
        return RaiseCapableJobIds.Contains(ActionCatalog.NormalizeJobId(jobId)) && level >= SwiftcastMinLevel;
    }

}
