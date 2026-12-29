using System;
using System.Collections.Generic;

namespace FF14GamepadHelper.Core;

/// <summary>可接管队友/自身的指向性技能分类。</summary>
public enum AllyActionCategory
{
    Raise,
    Heal,
    ShieldMitigation,
    SupportBuff,
    Dispel,
    Utility,
}

/// <summary>
/// 一个技能组：基础动作、变形/派生动作、可用职业、分类以及默认开关和策略。
/// <para>
/// 同一个技能组共用一份用户设置。例如“医术”同时包含学者的 190 和秘术师/召唤师的 16230；
/// “诊断”同时包含基础诊断 24284 和均衡状态下的派生动作 24291。
/// </para>
/// </summary>
public sealed class ActionGroup
{
    /// <summary>稳定 ID，例如 g125。配置中保存的就是它。</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>设置界面显示的名称。</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>技能分类。</summary>
    public AllyActionCategory Category { get; init; }

    /// <summary>属于该组的全部动作 ID，包括只用来识别技能组的变形基础动作。</summary>
    public IReadOnlyList<uint> AllActionIds { get; init; } = Array.Empty<uint>();

    /// <summary>真正需要插件重选目标时才拦截的动作 ID。</summary>
    public IReadOnlyList<uint> TargetActionIds { get; init; } = Array.Empty<uint>();

    /// <summary>可以使用该技能组的职业（基础职业已并入对应进阶职业，不再单独出现）。</summary>
    public IReadOnlyList<uint> JobIds { get; init; } = Array.Empty<uint>();

    /// <summary>学会该组基础技能所需的等级。</summary>
    public int Level { get; init; }

    /// <summary>新装插件或重置配置时是否默认启用。</summary>
    public bool DefaultEnabled { get; init; }

    /// <summary>游戏允许该组技能以自己为目标时为 true。</summary>
    public bool CanTargetSelf { get; init; } = true;
}

/// <summary>设置界面职业下拉框使用的一项。</summary>
public readonly record struct JobActionProfile(uint JobId, string DisplayName);

/// <summary>
/// 全职业“指向性队友技能”技能组表。
/// <para>
/// 骨架来自 FF14 国服 2026.11.25 客户端 Action 表与职业技能菜单，筛选条件为
/// IsPlayerAction、!IsPvP、CanTargetParty、!CanTargetHostile、ClassJobCategory 含战斗职业。
/// 另收录 4 个只用于识别变形技能组、本身不需要选队友的基础动作（25822、37019、37020、37021）。
/// </para>
/// <para>
/// 数据：60 个技能组、70 个动作 ID（57 个旧版清单意义上的常规动作 + 9 个派生动作 + 4 个变形基础动作）。
/// 旧版 5 个复活 + 18 个治疗默认保持启用，其余新技能组默认关闭。
/// 这里只有纯数据，不访问游戏内存，可直接被测试项目编译。
/// </para>
/// </summary>
public static class ActionCatalog
{
    private static readonly uint[] TankJobs = { 19, 21, 32, 37 };
    private static readonly uint[] HealerJobs = { 24, 28, 33, 40 };

    private static readonly ActionGroup[] Groups = BuildGroups();
    private static readonly Dictionary<string, ActionGroup> GroupsById = new(System.StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<uint, ActionGroup> GroupsByAnyAction = new();
    private static readonly Dictionary<uint, ActionGroup> GroupsByTargetAction = new();
    private static readonly Dictionary<uint, IReadOnlyList<ActionGroup>> GroupsByJob = new();
    private static readonly JobActionProfile[] JobProfiles;

    private static readonly uint[] JobProfileOrder =
    {
        19, 21, 32, 37,             // 防护职业（剑术师/斧术师已并入）
        24, 28, 33, 40,             // 治疗职业（幻术师已并入白魔法师）
        25, 27, 35, 23, 38, 36,     // 有指向性技能的进攻职业（咒术师/秘术师已并入）
    };

    private static readonly Dictionary<uint, string> JobDisplayNames = new()
    {
        [20] = "武僧（MNK）",
        [22] = "龙骑士（DRG）",
        [30] = "忍者（NIN）",
        [31] = "机工士（MCH）",
        [34] = "武士（SAM）",
        [39] = "钐镰客（RPR）",
        [41] = "蝰蛇剑士（VPR）",
        [42] = "绘灵法师（PCT）",
        [19] = "骑士（PLD）",
        [21] = "战士（WAR）",
        [23] = "吟游诗人（BRD）",
        [24] = "白魔法师（WHM）",
        [25] = "黑魔法师（BLM）",
        [27] = "召唤师（SMN）",
        [28] = "学者（SCH）",
        [32] = "暗黑骑士（DRK）",
        [33] = "占星术士（AST）",
        [35] = "赤魔法师（RDM）",
        [36] = "青魔法师（BLU）",
        [37] = "绝枪战士（GNB）",
        [38] = "舞者（DNC）",
        [40] = "贤者（SGE）",
    };

    /// <summary>进阶职业的缩写；基础职业通过 <see cref="NormalizeJobId"/> 映射到进阶职业后查表。</summary>
    private static readonly Dictionary<uint, string> JobAbbreviations = new()
    {
        [19] = "PLD",
        [21] = "WAR",
        [32] = "DRK",
        [37] = "GNB",
        [24] = "WHM",
        [28] = "SCH",
        [33] = "AST",
        [40] = "SGE",
        [20] = "MNK",
        [22] = "DRG",
        [30] = "NIN",
        [34] = "SAM",
        [39] = "RPR",
        [41] = "VPR",
        [23] = "BRD",
        [31] = "MCH",
        [38] = "DNC",
        [25] = "BLM",
        [27] = "SMN",
        [35] = "RDM",
        [42] = "PCT",
        [36] = "BLU",
    };

    static ActionCatalog()
    {
        var byJob = new Dictionary<uint, List<ActionGroup>>();

        foreach (var group in Groups)
        {
            GroupsById[group.Id] = group;

            var targetIds = new HashSet<uint>();
            foreach (var actionId in group.TargetActionIds)
            {
                targetIds.Add(actionId);
            }

            foreach (var actionId in group.AllActionIds)
            {
                if (!GroupsByAnyAction.TryAdd(actionId, group))
                {
                    throw new InvalidOperationException($"动作 ID {actionId} 同时出现在多个技能组中。");
                }

                if (targetIds.Contains(actionId))
                {
                    if (!GroupsByTargetAction.TryAdd(actionId, group))
                    {
                        throw new InvalidOperationException($"需要选目标动作 ID {actionId} 同时出现在多个技能组中。");
                    }
                }
            }

            foreach (var jobId in group.JobIds)
            {
                if (!byJob.TryGetValue(jobId, out var list))
                {
                    list = new List<ActionGroup>();
                    byJob[jobId] = list;
                }

                list.Add(group);
            }
        }

        var profiles = new List<JobActionProfile>();
        foreach (var jobId in JobProfileOrder)
        {
            if (byJob.TryGetValue(jobId, out var list))
            {
                GroupsByJob[jobId] = list;
                profiles.Add(new JobActionProfile(jobId, JobDisplayNames[jobId]));
            }
        }

        JobProfiles = profiles.ToArray();
    }

    /// <summary>全部技能组（按防护职业、治疗职业、进攻职业、职能技能、青魔法师的顺序排列）。</summary>
    public static IReadOnlyList<ActionGroup> AllGroups => Groups;

    /// <summary>当前可用职业列表（只包含至少有一个技能组的职业）。</summary>
    public static IReadOnlyList<JobActionProfile> GetJobProfiles()
    {
        return JobProfiles;
    }

    /// <summary>
    /// 把所有基础职业映射到对应的进阶职业（基础职业不再单独显示/配置）：
    /// 剑术师 1→骑士 19、斧术师 3→战士 21、格斗家 2→武僧 20、枪术师 4→龙骑士 22、
    /// 双剑师 29→忍者 30、弓箭手 5→吟游诗人 23、咒术师 7→黑魔法师 25、
    /// 秘术师 26→召唤师 27、幻术师 6→白魔法师 24。
    /// 其他职业（含进阶职业与青魔法师）保持原样。
    /// </summary>
    public static uint NormalizeJobId(uint jobId)
    {
        return jobId switch
        {
            1 => 19,
            2 => 20,
            3 => 21,
            4 => 22,
            5 => 23,
            6 => 24,
            7 => 25,
            26 => 27,
            29 => 30,
            _ => jobId,
        };
    }

    /// <summary>
    /// 取进阶职业的缩写（例如幻术师 6 归一化为白魔法师后返回 WHM）。
    /// 不在内置表中的职业返回 false；调用方可回退到游戏表里的缩写或 ID。
    /// </summary>
    public static bool TryGetJobAbbreviation(uint jobId, out string abbreviation)
    {
        return JobAbbreviations.TryGetValue(NormalizeJobId(jobId), out abbreviation!);
    }

    /// <summary>某个职业可用的全部技能组（不按当前等级过滤；基础职业按对应进阶职业查询）。</summary>
    public static IReadOnlyList<ActionGroup> GetGroupsForJob(uint jobId)
    {
        return GroupsByJob.TryGetValue(NormalizeJobId(jobId), out var groups) ? groups : Array.Empty<ActionGroup>();
    }

    /// <summary>按稳定 ID 查找技能组。</summary>
    public static ActionGroup? GetGroupById(string? groupId)
    {
        if (string.IsNullOrWhiteSpace(groupId))
        {
            return null;
        }

        return GroupsById.TryGetValue(groupId, out var group) ? group : null;
    }

    /// <summary>动作 ID（包括变形基础动作和派生动作）对应哪个技能组。</summary>
    public static bool TryGetGroupByAction(uint actionId, out ActionGroup group)
    {
        if (GroupsByAnyAction.TryGetValue(actionId, out var found))
        {
            group = found;
            return true;
        }

        group = null!;
        return false;
    }

    /// <summary>
    /// 动作 ID 是否需要插件重选目标（真正的指向性动作）。只用于识别变形的前置动作不在此列。
    /// </summary>
    public static bool TryGetInterceptGroup(uint actionId, out ActionGroup group)
    {
        if (GroupsByTargetAction.TryGetValue(actionId, out var found))
        {
            group = found;
            return true;
        }

        group = null!;
        return false;
    }

    /// <summary>当前职业与等级能否使用该技能组的基础技能。</summary>
    public static bool IsGroupAvailableForJob(ActionGroup group, uint jobId, int level)
    {
        level = level < 0 ? 0 : level;
        if (level < group.Level)
        {
            return false;
        }

        jobId = NormalizeJobId(jobId);
        for (var i = 0; i < group.JobIds.Count; i++)
        {
            if (group.JobIds[i] == jobId)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>职业名称（界面用）。</summary>
    public static string GetJobDisplayName(uint jobId)
    {
        jobId = NormalizeJobId(jobId);
        return JobDisplayNames.TryGetValue(jobId, out var name) ? name : $"未知职业（{jobId}）";
    }

    /// <summary>分类名称（界面用）。</summary>
    public static string GetCategoryDisplayName(AllyActionCategory category)
    {
        return category switch
        {
            AllyActionCategory.Raise => "复活",
            AllyActionCategory.Heal => "治疗",
            AllyActionCategory.ShieldMitigation => "护盾与减伤",
            AllyActionCategory.SupportBuff => "辅助增益",
            AllyActionCategory.Dispel => "驱散",
            AllyActionCategory.Utility => "位移与特殊",
            _ => category.ToString(),
        };
    }

    private static ActionGroup[] BuildGroups()
    {
        return new[]
        {
            // 防护职业
            Make("保护", AllyActionCategory.Utility, new uint[] { 19 }, 45, false, new uint[] { 27 }, canTargetSelf: false),
            Make("深仁厚泽", AllyActionCategory.Heal, new uint[] { 19 }, 58, true, new uint[] { 3541 }),
            Make("干预", AllyActionCategory.ShieldMitigation, new uint[] { 19 }, 62, false, new uint[] { 7382 }),
            Make("原初的勇猛", AllyActionCategory.ShieldMitigation, new uint[] { 21 }, 76, false, new uint[] { 16464 }),
            Make("至黑之夜", AllyActionCategory.ShieldMitigation, new uint[] { 32 }, 70, false, new uint[] { 7393 }),
            Make("献奉", AllyActionCategory.ShieldMitigation, new uint[] { 32 }, 82, false, new uint[] { 25754 }),
            Make("极光", AllyActionCategory.Heal, new uint[] { 37 }, 45, false, new uint[] { 16151 }),
            Make("石之心", AllyActionCategory.ShieldMitigation, new uint[] { 37 }, 68, false, new uint[] { 16161 }),
            Make("刚玉之心", AllyActionCategory.ShieldMitigation, new uint[] { 37 }, 82, false, new uint[] { 25758 }),

            // 白魔法师（幻术师已并入白魔法师）
            Make("治疗", AllyActionCategory.Heal, new uint[] { 24 }, 2, true, new uint[] { 120 }),
            Make("复活", AllyActionCategory.Raise, new uint[] { 24 }, 12, true, new uint[] { 125 }),
            Make("救疗", AllyActionCategory.Heal, new uint[] { 24 }, 30, true, new uint[] { 135 }),
            Make("再生", AllyActionCategory.Heal, new uint[] { 24 }, 35, false, new uint[] { 137 }),
            Make("愈疗", AllyActionCategory.Heal, new uint[] { 24 }, 40, false, new uint[] { 131 }),
            Make("天赐祝福", AllyActionCategory.Heal, new uint[] { 24 }, 50, true, new uint[] { 140 }),
            Make("安慰之心", AllyActionCategory.Heal, new uint[] { 24 }, 52, true, new uint[] { 16531 }),
            Make("神名", AllyActionCategory.Heal, new uint[] { 24 }, 60, true, new uint[] { 3570 }),
            Make("神祝祷", AllyActionCategory.ShieldMitigation, new uint[] { 24 }, 66, false, new uint[] { 7432 }),
            Make("水流幕", AllyActionCategory.ShieldMitigation, new uint[] { 24 }, 86, false, new uint[] { 25861 }),

            // 召唤师 / 学者（秘术师已并入召唤师；两职业共享医术/复生）
            Make("医术", AllyActionCategory.Heal, new uint[] { 27, 28 }, 4, true, new uint[] { 190, 16230 }),
            Make("复生", AllyActionCategory.Raise, new uint[] { 27, 28 }, 12, true, new uint[] { 173 }),
            Make("鼓舞激励之策", AllyActionCategory.Heal, new uint[] { 28 }, 30, true, new uint[] { 185, 37015 }),
            Make("生命活性法", AllyActionCategory.Heal, new uint[] { 28 }, 45, true, new uint[] { 189 }),
            Make("展开战术", AllyActionCategory.SupportBuff, new uint[] { 28 }, 56, false, new uint[] { 3585 }),
            Make("深谋远虑之策", AllyActionCategory.Heal, new uint[] { 28 }, 62, true, new uint[] { 7434 }),
            Make("以太契约", AllyActionCategory.Heal, new uint[] { 28 }, 70, false, new uint[] { 7437 }),
            Make("生命回生法", AllyActionCategory.Heal, new uint[] { 28 }, 86, false, new uint[] { 25867 }),

            // 占星术士
            Make("吉星", AllyActionCategory.Heal, new uint[] { 33 }, 2, true, new uint[] { 3594 }),
            Make("生辰", AllyActionCategory.Raise, new uint[] { 33 }, 12, true, new uint[] { 3603 }),
            Make("先天禀赋", AllyActionCategory.Heal, new uint[] { 33 }, 15, true, new uint[] { 3614 }),
            Make("福星", AllyActionCategory.Heal, new uint[] { 33 }, 26, true, new uint[] { 3610 }),
            Make("吉星相位", AllyActionCategory.Heal, new uint[] { 33 }, 34, false, new uint[] { 3595 }),
            Make("星位合图", AllyActionCategory.SupportBuff, new uint[] { 33 }, 50, false, new uint[] { 3612 }, canTargetSelf: false),
            Make("天星交错", AllyActionCategory.Heal, new uint[] { 33 }, 74, false, new uint[] { 16556 }),
            Make("擢升", AllyActionCategory.ShieldMitigation, new uint[] { 33 }, 86, false, new uint[] { 25873 }),
            Make("出卡I", AllyActionCategory.SupportBuff, new uint[] { 33 }, 30, false, new uint[] { 37023, 37026 }, allActions: new uint[] { 37019, 37023, 37026 }),
            Make("出卡II", AllyActionCategory.SupportBuff, new uint[] { 33 }, 30, false, new uint[] { 37024, 37027 }, allActions: new uint[] { 37020, 37024, 37027 }),
            Make("出卡III", AllyActionCategory.SupportBuff, new uint[] { 33 }, 30, false, new uint[] { 37025, 37028 }, allActions: new uint[] { 37021, 37025, 37028 }),

            // 贤者
            Make("诊断", AllyActionCategory.Heal, new uint[] { 40 }, 2, true, new uint[] { 24284, 24291 }),
            Make("心关", AllyActionCategory.SupportBuff, new uint[] { 40 }, 4, false, new uint[] { 24285 }),
            Make("复苏", AllyActionCategory.Raise, new uint[] { 40 }, 12, true, new uint[] { 24287 }),
            Make("灵橡清汁", AllyActionCategory.Heal, new uint[] { 40 }, 45, true, new uint[] { 24296 }),
            Make("白牛清汁", AllyActionCategory.Heal, new uint[] { 40 }, 62, true, new uint[] { 24303 }),
            Make("输血", AllyActionCategory.ShieldMitigation, new uint[] { 40 }, 70, false, new uint[] { 24305 }),
            Make("混合", AllyActionCategory.SupportBuff, new uint[] { 40 }, 86, false, new uint[] { 24317 }),

            // 进攻职业
            Make("光阴神的礼赞凯歌", AllyActionCategory.Dispel, new uint[] { 23 }, 35, false, new uint[] { 3561 }),
            // 咒术师已并入黑魔法师
            Make("以太步", AllyActionCategory.Utility, new uint[] { 25 }, 50, false, new uint[] { 155 }, canTargetSelf: false),
            Make("赤治疗", AllyActionCategory.Heal, new uint[] { 35 }, 54, true, new uint[] { 7514 }),
            Make("赤复活", AllyActionCategory.Raise, new uint[] { 35 }, 64, true, new uint[] { 7523 }),
            Make("闭式舞姿", AllyActionCategory.SupportBuff, new uint[] { 38 }, 60, false, new uint[] { 16006 }, canTargetSelf: false),
            // 星极超流 25822 是不死鸟附体下会变为苏生之炎 25830 的基础动作：
            // 真正需要选队友的是苏生之炎，因此组名与实际学会等级 80 都按苏生之炎；25822 仅用于识别/容纳该变形。
            Make("苏生之炎", AllyActionCategory.Heal, new uint[] { 27 }, 80, false, new uint[] { 25830 }, allActions: new uint[] { 25822, 25830 }),

            // 职能技能（全部对应进阶职业共享）
            Make("退避", AllyActionCategory.Utility, TankJobs, 48, false, new uint[] { 7537 }, canTargetSelf: false),
            Make("康复", AllyActionCategory.Dispel, HealerJobs, 10, false, new uint[] { 7568 }),
            Make("营救", AllyActionCategory.Utility, HealerJobs, 48, false, new uint[] { 7571 }, canTargetSelf: false),

            // 青魔法师
            Make("融合", AllyActionCategory.Heal, new uint[] { 36 }, 1, false, new uint[] { 11409 }),
            Make("绒绒治疗", AllyActionCategory.Heal, new uint[] { 36 }, 1, true, new uint[] { 18303 }),
            Make("防御指示", AllyActionCategory.Utility, new uint[] { 36 }, 1, false, new uint[] { 18306 }, canTargetSelf: false),
            Make("仙人盾", AllyActionCategory.ShieldMitigation, new uint[] { 36 }, 1, false, new uint[] { 18315 }),
            Make("天使低语", AllyActionCategory.Raise, new uint[] { 36 }, 1, false, new uint[] { 18317 }),
            Make("以太复制", AllyActionCategory.SupportBuff, new uint[] { 36 }, 1, false, new uint[] { 18322 }, canTargetSelf: false),
        };
    }

    private static ActionGroup Make(
        string name,
        AllyActionCategory category,
        uint[] jobIds,
        int level,
        bool defaultEnabled,
        uint[] targetActionIds,
        bool canTargetSelf = true,
        uint[]? allActions = null)
    {
        var all = allActions ?? targetActionIds;
        var id = "g" + all[0];

        return new ActionGroup
        {
            Id = id,
            Name = name,
            Category = category,
            AllActionIds = all,
            TargetActionIds = targetActionIds,
            JobIds = jobIds,
            Level = level,
            DefaultEnabled = defaultEnabled,
            CanTargetSelf = canTargetSelf,
        };
    }
}
