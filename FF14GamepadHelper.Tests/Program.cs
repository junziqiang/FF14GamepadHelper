// FF14手柄助手 纯规则测试（不依赖 Dalamud、不读取游戏内存、不进入游戏）。
// 运行方式（在插件仓库根目录）：
//   dotnet run -c Release --project FF14GamepadHelper.Tests
// 输出全部 PASS 且最后为 0 failures 即表示规则符合预期。
using FF14GamepadHelper;
using FF14GamepadHelper.Core;

var failures = 0;
var checks = 0;

void Check(bool condition, string name)
{
    checks++;
    if (!condition)
    {
        failures++;
        Console.WriteLine($"FAIL: {name}");
    }
    else
    {
        Console.WriteLine($"PASS: {name}");
    }
}

PartyMemberSnapshot Member(
    int index,
    PartyRole role,
    uint hp,
    uint maxHp,
    bool dead = false,
    bool hasRaise = false,
    bool inRange = true,
    ulong targetId = 1000,
    bool isSelf = false,
    ulong contentId = 0,
    uint jobId = 0,
    int enmity = 0)
{
    return new PartyMemberSnapshot
    {
        PartyIndex = index,
        Name = $"P{index}",
        Role = role,
        CurrentHp = hp,
        MaxHp = maxHp,
        IsDead = dead,
        HasRaiseStatus = hasRaise,
        InRange = inRange,
        TargetId = targetId == 1000 ? (ulong)(100 + index) : targetId,
        IsSelf = isSelf,
        ContentId = contentId,
        JobId = jobId,
        JobAbbreviation = $"J{jobId}",
        Enmity = enmity,
    };
}

TargetPolicy RaisePolicy(Action<TargetPolicy>? configure = null)
{
    var policy = TargetPolicyDefaults.CreateDefault(AllyActionCategory.Raise);
    configure?.Invoke(policy);
    return policy;
}

TargetPolicy HealPolicy(Action<TargetPolicy>? configure = null)
{
    var policy = TargetPolicyDefaults.CreateDefault(AllyActionCategory.Heal);
    configure?.Invoke(policy);
    return policy;
}

TargetPolicy SupportPolicy(Action<TargetPolicy>? configure = null)
{
    var policy = TargetPolicyDefaults.CreateDefault(AllyActionCategory.SupportBuff);
    configure?.Invoke(policy);
    return policy;
}

AllyTargetSelection SelectAlly(
    IReadOnlyList<PartyMemberSnapshot> members,
    AllyActionCategory category,
    TargetPolicy policy,
    bool canTargetSelf = true,
    bool requireInRange = true)
{
    return AllyTargetSelector.Select(members, category, policy, canTargetSelf, requireInRange);
}

// =====================================================================
// 职业分类与通用动作规则
// =====================================================================
Check(JobRules.GetRole(19) == PartyRole.Tank && JobRules.GetRole(21) == PartyRole.Tank, "PLD / WAR 是 T");
Check(JobRules.GetRole(32) == PartyRole.Tank && JobRules.GetRole(37) == PartyRole.Tank, "DRK / GNB 是 T");
Check(JobRules.GetRole(1) == PartyRole.Tank && JobRules.GetRole(3) == PartyRole.Tank, "基础职业剑术师 / 斧术师是 T");
Check(JobRules.GetRole(24) == PartyRole.Healer && JobRules.GetRole(6) == PartyRole.Healer, "白魔法师与幻术师都是奶妈");
Check(JobRules.GetRole(28) == PartyRole.Healer && JobRules.GetRole(33) == PartyRole.Healer && JobRules.GetRole(40) == PartyRole.Healer, "学者 / 占星 / 贤者是奶妈");
Check(JobRules.GetRole(25) == PartyRole.Dps && JobRules.GetRole(36) == PartyRole.Dps && JobRules.GetRole(35) == PartyRole.Dps, "BLM / BLU / RDM 是 DPS");
Check(JobRules.IsHealerJob(24) && JobRules.IsHealerJob(6) && !JobRules.IsHealerJob(19) && !JobRules.IsHealerJob(27), "IsHealerJob 判断正确");
Check(JobRules.RaiseStatusId == 148 && JobRules.MaxTargetRange == 30f, "复活标记 148 与 30 米距离常量正确");

Check(
    JobRules.ConvertPrimaryCostToMp(3, 24) == 2400
    && JobRules.ConvertPrimaryCostToMp(3, 40) == 4000
    && JobRules.ConvertPrimaryCostToMp(3, 4) == 400
    && JobRules.ConvertPrimaryCostToMp(3, 10) == 1000,
    "MP 消耗按技能表值 ×100 换算");
Check(
    JobRules.ConvertPrimaryCostToMp(30, 1) == 0
    && JobRules.ConvertPrimaryCostToMp(57, 1) == 0
    && JobRules.ConvertPrimaryCostToMp(0, 0) == 0
    && JobRules.ConvertPrimaryCostToMp(3, 0) == 0,
    "非 MP 资源与 0 消耗不计入 MP 检查");

Check(JobRules.SwiftcastActionId == 7561 && JobRules.SwiftcastStatusId == 167 && JobRules.SwiftcastMinLevel == 18, "即刻咏唱常量正确");
Check(JobRules.CanUseSwiftcast(24, 18) && !JobRules.CanUseSwiftcast(24, 17) && !JobRules.CanUseSwiftcast(24, -1), "奶妈 18 级才可使用即刻咏唱");
Check(JobRules.CanUseSwiftcast(40, 90) && JobRules.CanUseSwiftcast(6, 18), "贤者与幻术师可以使用即刻咏唱");
Check(JobRules.CanUseSwiftcast(35, 18) && JobRules.CanUseSwiftcast(27, 18) && JobRules.CanUseSwiftcast(26, 18), "赤魔 / 召唤 / 秘术达到等级后可自动使用即刻咏唱");
Check(!JobRules.CanUseSwiftcast(21, 90) && !JobRules.CanUseSwiftcast(19, 90) && !JobRules.CanUseSwiftcast(36, 90), "没有复活技能的职业不会自动使用即刻咏唱");

// ---------- DPS 大类 / 职业顺序 ----------
Check(JobRules.TryGetDpsCategory(22, out var drgCategory) && drgCategory == DpsCategory.Melee, "龙骑士是近战 DPS");
Check(JobRules.TryGetDpsCategory(2, out var pglCategory) && pglCategory == DpsCategory.Melee, "格斗家并入武僧后仍归为近战 DPS");
Check(JobRules.TryGetDpsCategory(23, out var brdCategory) && brdCategory == DpsCategory.RangedPhysical, "吟游诗人是远敏 DPS");
Check(JobRules.TryGetDpsCategory(38, out var dncCategory) && dncCategory == DpsCategory.RangedPhysical, "舞者是远敏 DPS");
Check(JobRules.TryGetDpsCategory(25, out var blmCategory) && blmCategory == DpsCategory.Caster, "黑魔法师是法师 DPS");
Check(JobRules.TryGetDpsCategory(42, out var pctCategory) && pctCategory == DpsCategory.Caster, "绘灵法师是法师 DPS");
Check(JobRules.TryGetDpsCategory(36, out var bluCategory) && bluCategory == DpsCategory.Caster, "青魔法师是法师 DPS");
Check(!JobRules.TryGetDpsCategory(19, out _) && !JobRules.TryGetDpsCategory(24, out _) && !JobRules.TryGetDpsCategory(6, out _), "T 与奶妈没有 DPS 大类");
Check(
    JobRules.DefaultDpsCategoryOrder.SequenceEqual(new[] { DpsCategory.Melee, DpsCategory.RangedPhysical, DpsCategory.Caster }),
    "默认 DPS 大类顺序为 近战 → 远敏 → 法师");
Check(
    JobRules.DefaultDpsJobOrder.Count == 14
    && JobRules.DefaultDpsJobOrder.Distinct().Count() == 14
    && JobRules.DefaultDpsJobOrder.All(id => ActionCatalog.NormalizeJobId(id) == id)
    && JobRules.DefaultDpsJobOrder.All(id => JobRules.TryGetDpsCategory(id, out _)),
    "默认 DPS 职业顺序包含 14 个不重复的进阶 DPS 职业（不含已并入的基础职业）");
Check(
    JobRules.DefaultDpsCategoryOrder.Select(JobRules.GetDpsCategoryDisplayName).SequenceEqual(new[] { "近战", "远敏", "法师" }),
    "DPS 大类中文名正确");

var normalizedCategories = JobRules.NormalizeDpsCategoryOrder(new[] { DpsCategory.Caster, DpsCategory.Caster, (DpsCategory)99, DpsCategory.Melee });
Check(
    normalizedCategories.SequenceEqual(new[] { DpsCategory.Caster, DpsCategory.Melee, DpsCategory.RangedPhysical }),
    "DPS 大类顺序去重、丢弃非法值并补全缺失大类");
Check(
    JobRules.NormalizeDpsCategoryOrder(null).SequenceEqual(JobRules.DefaultDpsCategoryOrder),
    "DPS 大类顺序为 null 时回退默认值");

var partialJobOrder = JobRules.NormalizeDpsJobOrder(new uint[] { 38, 22, 22, 999, 19 });
Check(
    partialJobOrder.Count == 14
    && partialJobOrder.Take(3).SequenceEqual(new uint[] { 38, 22, 20 })
    && !partialJobOrder.Contains(999)
    && !partialJobOrder.Contains(19)
    && partialJobOrder.Distinct().Count() == 14,
    "DPS 职业顺序保留合法自定义顺序、去重，并补齐其余 DPS 职业");
Check(
    JobRules.NormalizeDpsJobOrder(null).SequenceEqual(JobRules.DefaultDpsJobOrder),
    "DPS 职业顺序为 null 时回退默认顺序");

// =====================================================================
// 技能组表（ActionCatalog）
// =====================================================================
var allGroups = ActionCatalog.AllGroups;
Check(allGroups.Count == 60, "技能组总数为 60");
Check(ActionCatalog.GetJobProfiles().Count == 14, "设置页职业下拉共 14 个职业（全部基础职业已并入进阶职业）");
Check(
    ActionCatalog.GetJobProfiles().All(p => p.JobId is not (1 or 2 or 3 or 4 or 5 or 6 or 7 or 26 or 29))
    && ActionCatalog.GetJobProfiles().Any(p => p.JobId == 24 && p.DisplayName.Contains("白魔法师")),
    "职业档案不再包含任何基础职业，白魔法师等进阶职业保留");

var legacyHealIds = new uint[]
{
    120, 135, 140, 16531, 3570,
    190, 185, 189, 7434,
    3594, 3610, 3614,
    24284, 24296, 24303,
    3541, 7514, 18303,
};
var legacyRaiseIds = new uint[] { 125, 173, 3603, 24287, 7523 };
var legacyIds = legacyHealIds.Concat(legacyRaiseIds).ToArray();
Check(legacyHealIds.All(id => ActionCatalog.TryGetInterceptGroup(id, out var g) && g.Category == AllyActionCategory.Heal), "旧版 18 个治疗动作都映射到治疗类技能组");
Check(legacyRaiseIds.All(id => ActionCatalog.TryGetInterceptGroup(id, out var g) && g.Category == AllyActionCategory.Raise), "旧版 5 个复活动作都映射到复活类技能组");
Check(legacyIds.All(id => ActionCatalog.TryGetInterceptGroup(id, out var g) && g.DefaultEnabled), "旧版 23 个动作所在的技能组默认启用");
Check(allGroups.Count(g => g.DefaultEnabled) == 23, "默认启用的技能组恰好 23 个");
Check(allGroups.Count(g => g.Category == AllyActionCategory.Raise) == 6, "复活类技能组共 6 个");
Check(allGroups.Count(g => g.Category == AllyActionCategory.Heal) == 27, "治疗类技能组共 27 个");

var allActionIds = new HashSet<uint>();
var targetActionIds = new HashSet<uint>();
var groupsValid = true;
foreach (var group in allGroups)
{
    if (string.IsNullOrWhiteSpace(group.Id) || string.IsNullOrWhiteSpace(group.Name) || group.AllActionIds.Count == 0
        || group.TargetActionIds.Count == 0 || group.JobIds.Count == 0 || group.Level < 1)
    {
        groupsValid = false;
    }

    if (group.Id != "g" + group.AllActionIds[0])
    {
        groupsValid = false;
    }

    foreach (var id in group.AllActionIds)
    {
        if (!allActionIds.Add(id))
        {
            groupsValid = false;
        }
    }

    foreach (var id in group.TargetActionIds)
    {
        if (!group.AllActionIds.Contains(id) || !targetActionIds.Add(id))
        {
            groupsValid = false;
        }

        if (!ActionCatalog.TryGetInterceptGroup(id, out var found) || !ReferenceEquals(found, group))
        {
            groupsValid = false;
        }
    }

    if (ActionCatalog.GetGroupById(group.Id) is not { } byId || !ReferenceEquals(byId, group))
    {
        groupsValid = false;
    }

    foreach (var id in group.JobIds)
    {
        if (id is 1 or 2 or 3 or 4 or 5 or 6 or 7 or 26 or 29)
        {
            groupsValid = false;
        }

        if (!ActionCatalog.GetGroupsForJob(id).Any(g => ReferenceEquals(g, group)))
        {
            groupsValid = false;
        }
    }
}

Check(groupsValid, "技能组数据完整：ID 与首个动作对应、动作不重复、目标动作可反查、职业索引一致、没有残留基础职业 ID");
Check(allActionIds.Count == 70, "全表共 70 个动作 ID");
Check(targetActionIds.Count == 66, "需要重选目标的目标动作共 66 个");

Check(ActionCatalog.TryGetGroupByAction(25822, out var superflowBase) && superflowBase.Id == "g25822" && !ActionCatalog.TryGetInterceptGroup(25822, out _), "星极超流 25822 是基础动作：能被识别但不被拦截");
Check(
    ActionCatalog.TryGetInterceptGroup(25830, out var solarHeal)
    && solarHeal.Id == "g25822"
    && solarHeal.Name == "苏生之炎"
    && solarHeal.Level == 80
    && solarHeal.Category == AllyActionCategory.Heal
    && solarHeal.JobIds.SequenceEqual(new uint[] { 27 })
    && solarHeal.TargetActionIds.SequenceEqual(new uint[] { 25830 })
    && solarHeal.AllActionIds.SequenceEqual(new uint[] { 25822, 25830 })
    && !solarHeal.DefaultEnabled,
    "星极超流变为苏生之炎：组名为苏生之炎、等级 80、类别治疗、只拦截 25830 且默认关闭");
Check(ActionCatalog.TryGetGroupByAction(37019, out var card1Base) && !ActionCatalog.TryGetInterceptGroup(37019, out _), "出卡I 37019 是基础动作：能被识别但不被拦截");
Check(ActionCatalog.TryGetGroupByAction(37020, out _) && !ActionCatalog.TryGetInterceptGroup(37020, out _), "出卡II 37020 是基础动作：能被识别但不被拦截");
Check(ActionCatalog.TryGetGroupByAction(37021, out _) && !ActionCatalog.TryGetInterceptGroup(37021, out _), "出卡III 37021 是基础动作：能被识别但不被拦截");

Check(
    new (uint Derived, uint Base)[]
    {
        (24291, 24284),
        (37015, 185),
        (25830, 25822),
        (37023, 37019), (37026, 37019),
        (37024, 37020), (37027, 37020),
        (37025, 37021), (37028, 37021),
    }.All(pair =>
        ActionCatalog.TryGetInterceptGroup(pair.Derived, out var derivedGroup)
        && ActionCatalog.TryGetGroupByAction(pair.Base, out var baseGroup)
        && ReferenceEquals(derivedGroup, baseGroup)
        && derivedGroup.Category != AllyActionCategory.Raise),
    "9 个派生动作与基础动作共用同一技能组，且都不是复活类");

var baseActionGroups = allGroups.Where(g => g.AllActionIds.Count != g.TargetActionIds.Count).ToArray();
Check(
    baseActionGroups.Length == 4
    && baseActionGroups.All(g => g.Name is "出卡I" or "出卡II" or "出卡III" or "苏生之炎")
    && allGroups.Where(g => g.AllActionIds.Count == g.TargetActionIds.Count).All(g => g.AllActionIds.SequenceEqual(g.TargetActionIds)),
    "全部技能组排查：仅出卡I/II/III（玩家实际按出卡）与苏生之炎（星极超流变形）含有非目标基础动作，其余组动作集合一致");

Check(ActionCatalog.TryGetInterceptGroup(16230, out var smnPhysick) && smnPhysick.Id == "g190" && smnPhysick.Name == "医术", "召唤师/秘术师的医术 16230 归入医术组 g190");
Check(ActionCatalog.TryGetInterceptGroup(190, out var schPhysick) && ReferenceEquals(schPhysick, smnPhysick), "学者医术 190 与召唤师医术 16230 共用同一技能组");
Check(smnPhysick.JobIds.OrderBy(x => x).SequenceEqual(new uint[] { 27, 28 }), "医术组可用职业为召唤师/学者（秘术师已并入召唤师）");
Check(ActionCatalog.TryGetInterceptGroup(131, out var cure3) && cure3.Category == AllyActionCategory.Heal && !cure3.DefaultEnabled, "愈疗 131 入表且默认关闭");
Check(ActionCatalog.TryGetInterceptGroup(7537, out var shirk) && shirk.Category == AllyActionCategory.Utility && shirk.JobIds.OrderBy(x => x).SequenceEqual(new uint[] { 19, 21, 32, 37 }) && !shirk.DefaultEnabled, "退避 7537 为 4 个进阶防护职业共享技能组且默认关闭");
Check(ActionCatalog.TryGetInterceptGroup(7568, out var esuna) && esuna.JobIds.OrderBy(x => x).SequenceEqual(new uint[] { 24, 28, 33, 40 }), "康复 7568 为 4 个进阶治疗职业共享技能组");
Check(ActionCatalog.TryGetInterceptGroup(7571, out var rescue) && rescue.CanTargetSelf == false, "营救 7571 不可对自己使用");
Check(ActionCatalog.TryGetInterceptGroup(16006, out var dancePartner) && dancePartner.CanTargetSelf == false, "闭式舞姿 16006 不可对自己使用");
Check(ActionCatalog.TryGetInterceptGroup(24285, out var kardia) && kardia.CanTargetSelf, "心关 24285 可对自己使用");
Check(ActionCatalog.TryGetInterceptGroup(3612, out var synastry) && synastry.CanTargetSelf == false, "星位合图 3612 不可对自己使用");
Check(ActionCatalog.TryGetInterceptGroup(155, out var aetherial) && aetherial.JobIds.SequenceEqual(new uint[] { 25 }), "以太步 155 只保留黑魔法师（咒术师已并入）");
Check(ActionCatalog.TryGetInterceptGroup(1, out _) == false && ActionCatalog.TryGetInterceptGroup(0, out _) == false && ActionCatalog.TryGetInterceptGroup(25868, out _) == false, "不在表中的动作不接管");

// ---------- 全部基础职业并入进阶职业 ----------
var baseToJob = new (uint Base, uint Job)[]
{
    (1, 19),  // 剑术师 → 骑士
    (3, 21),  // 斧术师 → 战士
    (2, 20),  // 格斗家 → 武僧
    (4, 22),  // 枪术师 → 龙骑士
    (29, 30), // 双剑师 → 忍者
    (5, 23),  // 弓箭手 → 吟游诗人
    (7, 25),  // 咒术师 → 黑魔法师
    (26, 27), // 秘术师 → 召唤师（学者是另一进阶职业，仍保留）
    (6, 24),  // 幻术师 → 白魔法师
};
Check(baseToJob.All(pair => ActionCatalog.NormalizeJobId(pair.Base) == pair.Job), "全部基础职业都映射到对应进阶职业");
Check(baseToJob.All(pair => ActionCatalog.GetGroupsForJob(pair.Base).SequenceEqual(ActionCatalog.GetGroupsForJob(pair.Job))), "所有基础职业查询都返回对应进阶职业的同一份技能组列表");
Check(
    ActionCatalog.GetJobProfiles().All(p => baseToJob.All(pair => pair.Base != p.JobId))
    && ActionCatalog.GetJobProfiles().Select(p => p.JobId).SequenceEqual(new uint[] { 19, 21, 32, 37, 24, 28, 33, 40, 25, 27, 35, 23, 38, 36 }),
    "职业档案为 14 个进阶职业且顺序正确，不含任何基础职业");
Check(baseToJob.All(pair => ActionCatalog.GetJobDisplayName(pair.Base) == ActionCatalog.GetJobDisplayName(pair.Job)), "所有基础职业显示名都合并到对应进阶职业");
Check(
    ActionCatalog.GetJobDisplayName(1) == "骑士（PLD）"
    && ActionCatalog.GetJobDisplayName(2) == "武僧（MNK）"
    && ActionCatalog.GetJobDisplayName(3) == "战士（WAR）"
    && ActionCatalog.GetJobDisplayName(4) == "龙骑士（DRG）"
    && ActionCatalog.GetJobDisplayName(5) == "吟游诗人（BRD）"
    && ActionCatalog.GetJobDisplayName(7) == "黑魔法师（BLM）"
    && ActionCatalog.GetJobDisplayName(26) == "召唤师（SMN）"
    && ActionCatalog.GetJobDisplayName(29) == "忍者（NIN）",
    "剑术师/格斗家/斧术师/枪术师/弓箭手/咒术师/秘术师/双剑师显示名正确合并");
Check(
    ActionCatalog.TryGetJobAbbreviation(6, out var cnjAbbr) && cnjAbbr == "WHM"
    && ActionCatalog.TryGetJobAbbreviation(1, out var glaAbbr) && glaAbbr == "PLD"
    && ActionCatalog.TryGetJobAbbreviation(26, out var acnAbbr) && acnAbbr == "SMN"
    && ActionCatalog.TryGetJobAbbreviation(29, out var rogAbbr) && rogAbbr == "NIN",
    "基础职业缩写映射到对应进阶职业缩写");
Check(ActionCatalog.GetGroupsForJob(6).Count == 12 && ActionCatalog.GetGroupsForJob(6).SequenceEqual(ActionCatalog.GetGroupsForJob(24)), "幻术师查询返回与白魔法师完全相同的 12 个技能组");
Check(ActionCatalog.GetGroupsForJob(24).Count == 12, "白魔法师共 12 个技能组（治疗/复活/救疗等 + 康复/营救）");
Check(allGroups.Where(g => g.Id is "g120" or "g125" or "g135").All(g => g.JobIds.SequenceEqual(new uint[] { 24 })), "治疗/复活/救疗组只保留白魔法师职业 ID");
Check(ActionCatalog.IsGroupAvailableForJob(ActionCatalog.GetGroupById("g120")!, 6, 2) && !ActionCatalog.IsGroupAvailableForJob(ActionCatalog.GetGroupById("g120")!, 6, 1), "幻术师 2 级可用治疗组，1 级不可用");
Check(ActionCatalog.GetJobDisplayName(42) == "绘灵法师（PCT）" && ActionCatalog.GetJobDisplayName(999).Contains("未知职业"), "新增 DPS 职业显示名正确并处理未知职业");
Check(ActionCatalog.GetGroupsForJob(19).Count == 4 && ActionCatalog.GetGroupsForJob(40).Count == 9 && ActionCatalog.GetGroupsForJob(28).Count == 10 && ActionCatalog.GetGroupsForJob(35).Count == 2 && ActionCatalog.GetGroupsForJob(36).Count == 6, "各职业技能组数量保持正确");
Check(ActionCatalog.GetGroupsForJob(1).Count == 4 && ActionCatalog.GetGroupsForJob(3).Count == 2 && ActionCatalog.GetGroupsForJob(7).Count == 1 && ActionCatalog.GetGroupsForJob(26).Count == 3 && ActionCatalog.GetGroupsForJob(5).Count == 1, "已并入的基础职业按对应进阶职业统计技能组数量");
Check(ActionCatalog.GetGroupsForJob(2).Count == 0 && ActionCatalog.GetGroupsForJob(20).Count == 0 && ActionCatalog.GetGroupsForJob(999).Count == 0, "没有技能组的职业返回空列表（格斗家并入的武僧也没有本插件技能组）");
Check(ActionCatalog.GetGroupById("G120")?.Id == "g120" && ActionCatalog.GetGroupById("g99999") == null && ActionCatalog.GetGroupById(null) == null && ActionCatalog.GetGroupById(" ") == null, "GetGroupById 大小写不敏感，空值与未知 ID 返回 null");
Check(ActionCatalog.IsGroupAvailableForJob(ActionCatalog.GetGroupById("g190")!, 27, 4) && ActionCatalog.IsGroupAvailableForJob(ActionCatalog.GetGroupById("g190")!, 26, 4), "召唤师/秘术师 4 级可用医术组");
Check(!ActionCatalog.IsGroupAvailableForJob(ActionCatalog.GetGroupById("g7523")!, 35, 63) && ActionCatalog.IsGroupAvailableForJob(ActionCatalog.GetGroupById("g7523")!, 35, 64), "赤魔法师 64 级学会赤复活组");
Check(!ActionCatalog.IsGroupAvailableForJob(ActionCatalog.GetGroupById("g3541")!, 19, 57) && ActionCatalog.IsGroupAvailableForJob(ActionCatalog.GetGroupById("g3541")!, 19, 58), "骑士 58 级学会深仁厚泽组");
Check(
    ActionCatalog.GetCategoryDisplayName(AllyActionCategory.Raise) == "复活"
    && ActionCatalog.GetCategoryDisplayName(AllyActionCategory.Heal) == "治疗"
    && ActionCatalog.GetCategoryDisplayName(AllyActionCategory.ShieldMitigation) == "护盾与减伤"
    && ActionCatalog.GetCategoryDisplayName(AllyActionCategory.SupportBuff) == "辅助增益"
    && ActionCatalog.GetCategoryDisplayName(AllyActionCategory.Dispel) == "驱散"
    && ActionCatalog.GetCategoryDisplayName(AllyActionCategory.Utility) == "位移与特殊",
    "技能分类中文名正确");

// =====================================================================
// 职能顺序规则（PriorityRules）
// =====================================================================
Check(
    PriorityRules.IsValidOrder(PriorityRules.DefaultRaiseOrder)
    && PriorityRules.IsValidOrder(PriorityRules.DefaultHealOrder)
    && PriorityRules.IsValidOrder(PriorityRules.DefaultSupportOrder)
    && !PriorityRules.IsValidOrder(null)
    && !PriorityRules.IsValidOrder(new[] { PartyRole.Tank, PartyRole.Dps })
    && !PriorityRules.IsValidOrder(new[] { PartyRole.Tank, PartyRole.Dps, PartyRole.Dps })
    && !PriorityRules.IsValidOrder(new[] { PartyRole.Tank, PartyRole.Dps, (PartyRole)99 }),
    "职能顺序必须恰好包含 T、奶妈、DPS 各一次");
var normalizedRaise = PriorityRules.NormalizeOrder(null, PriorityRules.DefaultRaiseOrder);
var normalizedHeal = PriorityRules.NormalizeOrder(new[] { PartyRole.Healer, PartyRole.Healer, PartyRole.Dps }, PriorityRules.DefaultHealOrder);
Check(
    PriorityRules.FormatOrder(normalizedRaise) == "奶妈 → T → DPS"
    && PriorityRules.FormatOrder(normalizedHeal) == "T → DPS → 奶妈",
    "缺失或重复的职能顺序回退到传入的默认顺序");
Check(
    PriorityRules.FormatOrder(PriorityRules.DefaultRaiseOrder) == "奶妈 → T → DPS"
    && PriorityRules.FormatOrder(PriorityRules.DefaultHealOrder) == "T → DPS → 奶妈"
    && PriorityRules.FormatOrder(PriorityRules.DefaultSupportOrder) == "T → 奶妈 → DPS",
    "三套默认职能顺序分别为 复活 H→T→DPS、治疗 T→DPS→H、辅助 T→H→DPS");
Check(
    PriorityRules.GetRoleRank(PartyRole.Dps, new[] { PartyRole.Dps, PartyRole.Tank, PartyRole.Healer }, PriorityRules.DefaultRaiseOrder) == 0
    && PriorityRules.GetRoleRank(PartyRole.Healer, null, PriorityRules.DefaultHealOrder) == 2
    && PriorityRules.GetRoleRank(PartyRole.Tank, new[] { PartyRole.Tank, PartyRole.Dps }, PriorityRules.DefaultSupportOrder) == 0,
    "职能名次按合法顺序计算，非法顺序回退到默认顺序");
Check(PriorityRules.RoleDisplayName(PartyRole.Tank) == "T" && PriorityRules.RoleDisplayName(PartyRole.Healer) == "奶妈" && PriorityRules.RoleDisplayName(PartyRole.Dps) == "DPS", "职能显示名正确");

// =====================================================================
// 每技能策略（TargetPolicy / TargetPolicyDefaults）
// =====================================================================
Check(!TargetPolicyDefaults.FixedPartnerEnabled, "固定搭档功能仍处于隐藏状态");

var defaultRaise = TargetPolicyDefaults.CreateDefault(AllyActionCategory.Raise);
Check(
    defaultRaise.SortOrder.SequenceEqual(new[] { TargetSortKey.RoleOrder, TargetSortKey.LowestHp })
    && defaultRaise.RoleOrder.SequenceEqual(PriorityRules.DefaultRaiseOrder)
    && !defaultRaise.UseThreshold
    && defaultRaise.ThresholdPercent == 100
    && defaultRaise.TankPreference == TankPreference.None,
    "复活默认策略：职能顺序 → 血量，不启用阈值，不限定 T");
var defaultHeal = TargetPolicyDefaults.CreateDefault(AllyActionCategory.Heal);
Check(
    defaultHeal.SortOrder.SequenceEqual(new[] { TargetSortKey.LowestHp, TargetSortKey.RoleOrder })
    && defaultHeal.RoleOrder.SequenceEqual(PriorityRules.DefaultHealOrder)
    && defaultHeal.UseThreshold
    && defaultHeal.ThresholdPercent == 100,
    "治疗默认策略：血量 → 职能顺序，启用 100% 阈值");
var defaultSupport = TargetPolicyDefaults.CreateDefault(AllyActionCategory.SupportBuff);
Check(
    defaultSupport.SortOrder.SequenceEqual(new[] { TargetSortKey.RoleOrder, TargetSortKey.LowestHp })
    && defaultSupport.RoleOrder.SequenceEqual(PriorityRules.DefaultSupportOrder)
    && !defaultSupport.UseThreshold,
    "辅助/护盾默认策略：职能顺序 → 血量，不启用阈值");
Check(
    new[] { defaultRaise, defaultHeal, defaultSupport }.All(p => p.DpsCategoryOrder.SequenceEqual(JobRules.DefaultDpsCategoryOrder) && p.DpsJobOrder.Count == 14),
    "默认策略包含完整的 DPS 类型与职业顺序（DPS 依据默认不参与排序）");

var normalizedPolicy = defaultHeal.Clone();
normalizedPolicy.SortOrder = new List<TargetSortKey> { TargetSortKey.LowestHp, (TargetSortKey)99, TargetSortKey.LowestHp, TargetSortKey.DpsJob };
TargetPolicyDefaults.Normalize(normalizedPolicy, AllyActionCategory.Heal);
Check(normalizedPolicy.SortOrder.SequenceEqual(new[] { TargetSortKey.LowestHp, TargetSortKey.DpsJob }), "排序依据丢弃非法值与重复项并保留顺序");
normalizedPolicy.SortOrder = new List<TargetSortKey>();
TargetPolicyDefaults.Normalize(normalizedPolicy, AllyActionCategory.Heal);
Check(normalizedPolicy.SortOrder.SequenceEqual(defaultHeal.SortOrder), "排序依据为空时回退到该类别默认顺序");
normalizedPolicy.SortOrder = null!;
TargetPolicyDefaults.Normalize(normalizedPolicy, AllyActionCategory.Heal);
Check(normalizedPolicy.SortOrder.SequenceEqual(defaultHeal.SortOrder), "排序依据为 null 时回退到该类别默认顺序");

var clampPolicy = defaultSupport.Clone();
clampPolicy.ThresholdPercent = 500;
TargetPolicyDefaults.Normalize(clampPolicy, AllyActionCategory.SupportBuff);
Check(clampPolicy.ThresholdPercent == 100, "策略阈值上限 clamp 到 100");
clampPolicy.ThresholdPercent = 0;
TargetPolicyDefaults.Normalize(clampPolicy, AllyActionCategory.SupportBuff);
Check(clampPolicy.ThresholdPercent == 1, "策略阈值下限 clamp 到 1");

var malformedPolicy = defaultSupport.Clone();
malformedPolicy.RoleOrder = null!;
malformedPolicy.DpsCategoryOrder = new List<DpsCategory> { DpsCategory.Caster, DpsCategory.Caster, (DpsCategory)77 };
malformedPolicy.DpsJobOrder = new List<uint> { 38, 38, 999 };
malformedPolicy.TankPreference = (TankPreference)99;
malformedPolicy.FixedPartnerMode = FixedPartnerMode.PreferPartner;
malformedPolicy.FixedPartnerContentId = 12345;
malformedPolicy.FixedPartnerName = "  搭档  ";
TargetPolicyDefaults.Normalize(malformedPolicy, AllyActionCategory.SupportBuff);
Check(malformedPolicy.RoleOrder.SequenceEqual(PriorityRules.DefaultSupportOrder), "非法职能顺序回退到类别默认顺序");
Check(
    malformedPolicy.DpsCategoryOrder.SequenceEqual(new[] { DpsCategory.Caster, DpsCategory.Melee, DpsCategory.RangedPhysical })
    && malformedPolicy.DpsJobOrder.Count == 14
    && malformedPolicy.DpsJobOrder[0] == 38
    && malformedPolicy.DpsJobOrder.Distinct().Count() == 14,
    "DPS 大类/职业顺序规范化：去重、丢弃非法值并补全所有 DPS 职业");
Check(malformedPolicy.TankPreference == TankPreference.None, "非法的固定给 T 选项回退为不指定");
Check(
    malformedPolicy.FixedPartnerMode == FixedPartnerMode.None
    && malformedPolicy.FixedPartnerContentId == 0
    && malformedPolicy.FixedPartnerName == string.Empty,
    "固定搭档隐藏时清理搭档模式、ContentId 与名字");

var cloneSource = defaultSupport.Clone();
cloneSource.SortOrder = new List<TargetSortKey> { TargetSortKey.DpsJob, TargetSortKey.Enmity };
cloneSource.RoleOrder = new List<PartyRole> { PartyRole.Dps, PartyRole.Healer, PartyRole.Tank };
cloneSource.UseThreshold = true;
cloneSource.ThresholdPercent = 85;
cloneSource.TankPreference = TankPreference.TankOnly;
cloneSource.DpsJobOrder = new List<uint> { 23, 25 };
var clone = cloneSource.Clone();
Check(
    clone.SortOrder.SequenceEqual(cloneSource.SortOrder)
    && clone.RoleOrder.SequenceEqual(cloneSource.RoleOrder)
    && clone.DpsJobOrder.SequenceEqual(cloneSource.DpsJobOrder)
    && clone.UseThreshold == cloneSource.UseThreshold
    && clone.ThresholdPercent == 85
    && clone.TankPreference == TankPreference.TankOnly
    && !ReferenceEquals(clone.SortOrder, cloneSource.SortOrder)
    && !ReferenceEquals(clone.RoleOrder, cloneSource.RoleOrder)
    && !ReferenceEquals(clone.DpsJobOrder, cloneSource.DpsJobOrder),
    "Clone 深拷贝全部策略数据");
clone.RoleOrder[0] = PartyRole.Tank;
clone.DpsJobOrder[0] = 999;
Check(cloneSource.RoleOrder[0] == PartyRole.Dps && cloneSource.DpsJobOrder[0] == 23, "修改克隆策略不影响源策略");
Check(TargetPolicyDefaults.EqualsValue(defaultSupport, TargetPolicyDefaults.CreateDefault(AllyActionCategory.SupportBuff)), "内容相同的默认策略判定为相等");
clone.ThresholdPercent = 50;
Check(!TargetPolicyDefaults.EqualsValue(clone, cloneSource), "阈值不同判定为不相等");
Check(TargetPolicyDefaults.EqualsValue(defaultSupport, null) == false, "与 null 比较不相等");
Check(
    TargetPolicyDefaults.Describe(defaultHeal) == "血量 → 职能"
    && TargetPolicyDefaults.Describe(defaultSupport) == "职能 → 血量"
    && TargetPolicyDefaults.Describe(cloneSource) == "只给 T · DPS职业 → 仇恨"
    && TargetPolicyDefaults.Describe(SupportPolicy(p => p.TankPreference = TankPreference.PreferTank)) == "优先给 T · 职能 → 血量",
    "策略摘要生成正确");

// =====================================================================
// 目标选择器（AllyTargetSelector.Select）
// =====================================================================
Check(PartyMemberSnapshot_HpPercent(), "HpPercent 按当前/最大体力计算，MaxHp 为 0 时返回 0");
bool PartyMemberSnapshot_HpPercent()
{
    var a = Member(0, PartyRole.Dps, 500, 1000);
    var b = Member(1, PartyRole.Dps, 100, 0, dead: false);
    return Math.Abs(a.HpPercent - 50d) < 0.0001 && b.HpPercent == 0d;
}

// ---------- 复活 ----------
var deadDps2 = Member(3, PartyRole.Dps, 0, 1000, dead: true);
var deadDps1 = Member(2, PartyRole.Dps, 0, 1000, dead: true);
var deadTank = Member(1, PartyRole.Tank, 0, 1000, dead: true);
var deadHealer = Member(0, PartyRole.Healer, 0, 1000, dead: true);

var party = new[] { deadDps2, deadDps1, deadTank, deadHealer };
var pick = SelectAlly(party, AllyActionCategory.Raise, RaisePolicy());
Check(ReferenceEquals(pick.Target, deadHealer), "多人倒地：默认复活顺序奶妈优先于 T 和 DPS");
Check(pick.CandidateCount == 4, "候选数统计所有通过硬性过滤的成员（4 人）");

party = new[] { deadDps2, deadDps1, deadTank, Member(4, PartyRole.Healer, 0, 1000, dead: true, hasRaise: true) };
pick = SelectAlly(party, AllyActionCategory.Raise, RaisePolicy());
Check(ReferenceEquals(pick.Target, deadTank), "已有复活标记的奶妈被跳过，改复活 T");

party = new[] { deadDps2, deadDps1, deadTank };
pick = SelectAlly(party, AllyActionCategory.Raise, RaisePolicy());
Check(ReferenceEquals(pick.Target, deadTank), "T 优先于 DPS");

party = new[] { deadDps2, deadDps1 };
pick = SelectAlly(party, AllyActionCategory.Raise, RaisePolicy());
Check(ReferenceEquals(pick.Target, deadDps1), "两个 DPS 倒地时，小队顺序靠前的优先");

party = new[] { Member(0, PartyRole.Healer, 0, 1000, dead: true, inRange: false), deadTank };
pick = SelectAlly(party, AllyActionCategory.Raise, RaisePolicy(), requireInRange: true);
Check(ReferenceEquals(pick.Target, deadTank) && pick.CandidateCount == 1, "开启距离检查时跳过 30 米外的奶妈，选择可施法的 T");
pick = SelectAlly(party, AllyActionCategory.Raise, RaisePolicy(), requireInRange: false);
Check(ReferenceEquals(pick.Target, party[0]) && pick.CandidateCount == 2, "关闭距离检查时仍按职能优先级选奶妈");

party = new[] { Member(0, PartyRole.Healer, 0, 1000, dead: true, targetId: 0), deadTank };
pick = SelectAlly(party, AllyActionCategory.Raise, RaisePolicy());
Check(ReferenceEquals(pick.Target, deadTank), "目标 ID 为 0 的队友被跳过");

party = new[] { Member(0, PartyRole.Healer, 0, 1000, dead: true, hasRaise: true), Member(1, PartyRole.Tank, 0, 1000, dead: true, hasRaise: true) };
pick = SelectAlly(party, AllyActionCategory.Raise, RaisePolicy());
Check(pick.Target == null && pick.CandidateCount == 0, "所有倒地队友都有复活标记时不复活任何人");

pick = SelectAlly(Array.Empty<PartyMemberSnapshot>(), AllyActionCategory.Raise, RaisePolicy());
Check(pick.Target == null && pick.CandidateCount == 0, "空小队返回 null");
pick = SelectAlly(new[] { Member(0, PartyRole.Dps, 0, 1000) }, AllyActionCategory.Raise, RaisePolicy());
Check(pick.Target == null, "没有倒地队友时不复活");
pick = SelectAlly(party, AllyActionCategory.Raise, null!);
Check(pick.Target == null && pick.CandidateCount == 0, "策略为 null 时返回空结果");

var customRaiseOrder = new[] { PartyRole.Dps, PartyRole.Tank, PartyRole.Healer };
pick = SelectAlly(new[] { deadHealer, deadTank, deadDps1 }, AllyActionCategory.Raise, RaisePolicy(p => p.RoleOrder = new List<PartyRole>(customRaiseOrder)));
Check(ReferenceEquals(pick.Target, deadDps1), "自定义复活职能顺序：DPS 可以排到最前");
pick = SelectAlly(new[] { deadHealer, deadTank, deadDps1 }, AllyActionCategory.Raise, RaisePolicy(p => p.SortOrder = new List<TargetSortKey> { TargetSortKey.DpsJob, TargetSortKey.RoleOrder }));
Check(pick.Target != null, "复活策略可以加入 DPS 职业排序依据（T/奶妈排在 DPS 之后，不会丢失目标）");

var deadSelf = Member(0, PartyRole.Healer, 0, 1000, dead: true, isSelf: true);
pick = SelectAlly(new[] { deadSelf, deadTank }, AllyActionCategory.Raise, RaisePolicy(), canTargetSelf: false);
Check(ReferenceEquals(pick.Target, deadTank), "动作不可对自己使用时跳过倒地的自己");
pick = SelectAlly(new[] { deadSelf, deadTank }, AllyActionCategory.Raise, RaisePolicy(), canTargetSelf: true);
Check(ReferenceEquals(pick.Target, deadSelf), "复活类如果允许对自己使用，则自己也参与候选");

var raiseThreshold = RaisePolicy(p => { p.UseThreshold = true; p.ThresholdPercent = 10; });
pick = SelectAlly(new[] { deadHealer, deadTank }, AllyActionCategory.Raise, raiseThreshold);
Check(ReferenceEquals(pick.Target, deadHealer), "复活只看倒地与复活标记，不受策略阈值影响");

// ---------- 治疗 ----------
var healTank = Member(0, PartyRole.Tank, 300, 1000);
var healDps = Member(1, PartyRole.Dps, 500, 1000);
var healHealer = Member(2, PartyRole.Healer, 800, 1000);
var healParty = new[] { healTank, healDps, healHealer };

var healPick = SelectAlly(healParty, AllyActionCategory.Heal, HealPolicy());
Check(ReferenceEquals(healPick.Target, healTank) && healPick.CandidateCount == 3, "治疗默认选择血量百分比最低的队友");

healParty = new[]
{
    Member(0, PartyRole.Healer, 500, 1000),
    Member(1, PartyRole.Dps, 500, 1000),
    Member(2, PartyRole.Tank, 500, 1000),
};
healPick = SelectAlly(healParty, AllyActionCategory.Heal, HealPolicy());
Check(ReferenceEquals(healPick.Target, healParty[2]), "血量百分比相同：治疗默认职能顺序 T 优先");

healParty = new[]
{
    Member(0, PartyRole.Healer, 500, 1000),
    Member(1, PartyRole.Dps, 500, 1000),
};
healPick = SelectAlly(healParty, AllyActionCategory.Heal, HealPolicy());
Check(ReferenceEquals(healPick.Target, healParty[1]), "血量百分比相同且没有 T：治疗默认顺序 DPS 优先于奶妈");

healParty = new[]
{
    Member(0, PartyRole.Dps, 500, 1000),
    Member(1, PartyRole.Dps, 500, 1000),
};
healPick = SelectAlly(healParty, AllyActionCategory.Heal, HealPolicy());
Check(ReferenceEquals(healPick.Target, healParty[0]), "血量与职能都相同：小队顺序靠前的优先");

healPick = SelectAlly(new[] { Member(0, PartyRole.Tank, 1000, 1000), Member(1, PartyRole.Healer, 1000, 1000) }, AllyActionCategory.Heal, HealPolicy());
Check(healPick.Target == null && healPick.CandidateCount == 0, "全员满血：不选择治疗目标");

healPick = SelectAlly(new[] { Member(0, PartyRole.Tank, 600, 1000), Member(1, PartyRole.Dps, 599, 1000) }, AllyActionCategory.Heal, HealPolicy(p => p.ThresholdPercent = 60));
Check(healPick.Target != null && healPick.Target.PartyIndex == 1, "阈值 60%：60% 不治疗，59.9% 治疗");
healPick = SelectAlly(new[] { Member(0, PartyRole.Dps, 600, 1000) }, AllyActionCategory.Heal, HealPolicy(p => p.ThresholdPercent = 60));
Check(healPick.Target == null, "阈值 60%：60.0% 不治疗（严格低于）");
healPick = SelectAlly(new[] { Member(0, PartyRole.Dps, 700, 1000) }, AllyActionCategory.Heal, HealPolicy(p => p.ThresholdPercent = 60));
Check(healPick.Target == null, "阈值 60%：70% 不治疗");
healPick = SelectAlly(new[] { Member(0, PartyRole.Tank, 1000, 1000), Member(1, PartyRole.Dps, 500, 1000) }, AllyActionCategory.Heal, HealPolicy(p => p.UseThreshold = false));
Check(healPick.Target != null && healPick.Target.PartyIndex == 1, "治疗类关闭阈值仍跳过满血目标，选择受伤目标");

healPick = SelectAlly(new[] { Member(0, PartyRole.Tank, 0, 1000, dead: true), Member(1, PartyRole.Healer, 900, 1000) }, AllyActionCategory.Heal, HealPolicy());
Check(healPick.Target != null && healPick.Target.PartyIndex == 1, "倒地的队友被跳过，优先治疗唯一活着的队友");

healPick = SelectAlly(new[] { Member(0, PartyRole.Healer, 1, 3), Member(1, PartyRole.Tank, 2, 6) }, AllyActionCategory.Heal, HealPolicy());
Check(healPick.Target != null && healPick.Target.PartyIndex == 1, "1/3 与 2/6 百分比相同：T 优先于奶妈（整数交叉相乘比较）");

healPick = SelectAlly(new[] { Member(0, PartyRole.Healer, 500, 1000, inRange: false), Member(1, PartyRole.Dps, 900, 1000) }, AllyActionCategory.Heal, HealPolicy(), requireInRange: true);
Check(healPick.Target != null && healPick.Target.PartyIndex == 1, "距离检查开启时跳过 30 米外的低血量队友");
healPick = SelectAlly(new[] { Member(0, PartyRole.Healer, 500, 1000, inRange: false), Member(1, PartyRole.Dps, 900, 1000) }, AllyActionCategory.Heal, HealPolicy(), requireInRange: false);
Check(healPick.Target != null && healPick.Target.PartyIndex == 0, "距离检查关闭时仍选择最低血量队友");

healPick = SelectAlly(new[] { Member(0, PartyRole.Dps, 500, 1000, targetId: 0), Member(1, PartyRole.Dps, 900, 1000) }, AllyActionCategory.Heal, HealPolicy());
Check(healPick.Target != null && healPick.Target.PartyIndex == 1, "目标 ID 为 0 的队友被跳过");
healPick = SelectAlly(new[] { Member(0, PartyRole.Tank, 0, 0) }, AllyActionCategory.Heal, HealPolicy());
Check(healPick.Target == null, "MaxHp 为 0 的异常数据不治疗");

var hurtSelf = Member(0, PartyRole.Healer, 400, 1000, isSelf: true);
healPick = SelectAlly(new[] { hurtSelf, Member(1, PartyRole.Dps, 900, 1000) }, AllyActionCategory.Heal, HealPolicy(), canTargetSelf: true);
Check(ReferenceEquals(healPick.Target, hurtSelf), "允许对自己使用时，血量更低的自己可以被治疗");
healPick = SelectAlly(new[] { hurtSelf, Member(1, PartyRole.Dps, 900, 1000) }, AllyActionCategory.Heal, HealPolicy(), canTargetSelf: false);
Check(healPick.Target != null && healPick.Target.PartyIndex == 1, "不可对自己使用时跳过自己，改选其他受伤队友");
healPick = SelectAlly(new[] { hurtSelf, Member(1, PartyRole.Dps, 1000, 1000) }, AllyActionCategory.Heal, HealPolicy(), canTargetSelf: false);
Check(healPick.Target == null, "不可对自己使用且其他队友满血时不选择目标");

// 治疗先按职能顺序
var roleFirstOrder = new[] { PartyRole.Healer, PartyRole.Dps, PartyRole.Tank };
var roleFirstParty = new[]
{
    Member(0, PartyRole.Tank, 300, 1000),
    Member(1, PartyRole.Dps, 500, 1000),
    Member(2, PartyRole.Healer, 900, 1000),
};
healPick = SelectAlly(roleFirstParty, AllyActionCategory.Heal, HealPolicy(p =>
{
    p.RoleOrder = new List<PartyRole>(roleFirstOrder);
    p.SortOrder = new List<TargetSortKey> { TargetSortKey.RoleOrder, TargetSortKey.LowestHp };
}));
Check(ReferenceEquals(healPick.Target, roleFirstParty[2]), "治疗策略改为“职能 → 血量”：即使不是最低血量，最优先职能也可被选中");
healPick = SelectAlly(
    new[] { Member(0, PartyRole.Dps, 300, 1000), Member(1, PartyRole.Healer, 700, 1000), Member(2, PartyRole.Healer, 600, 1000) },
    AllyActionCategory.Heal,
    HealPolicy(p =>
    {
        p.RoleOrder = new List<PartyRole>(roleFirstOrder);
        p.SortOrder = new List<TargetSortKey> { TargetSortKey.RoleOrder, TargetSortKey.LowestHp };
    }));
Check(healPick.Target != null && healPick.Target.PartyIndex == 2, "先按职能顺序时，同一职能内仍选血量百分比更低者");
healPick = SelectAlly(
    new[] { Member(0, PartyRole.Tank, 500, 1000), Member(1, PartyRole.Healer, 500, 1000) },
    AllyActionCategory.Heal,
    HealPolicy(p => p.RoleOrder = new List<PartyRole>(roleFirstOrder)));
Check(healPick.Target != null && healPick.Target.PartyIndex == 1, "血量百分比相同时按策略里的自定义职能顺序（奶妈先于 T）");
healPick = SelectAlly(
    new[] { Member(0, PartyRole.Tank, 300, 1000), Member(1, PartyRole.Healer, 500, 1000) },
    AllyActionCategory.Heal,
    HealPolicy(p => p.RoleOrder = new List<PartyRole>(roleFirstOrder)));
Check(healPick.Target != null && healPick.Target.PartyIndex == 0, "最低血量优先时，血量是第一排序，自定义职能顺序只用于同血量");

// ---------- 辅助 / 护盾 / 驱散等类别 ----------
var supportParty = new[]
{
    Member(0, PartyRole.Dps, 1000, 1000),
    Member(1, PartyRole.Healer, 500, 1000),
    Member(2, PartyRole.Tank, 800, 1000),
};
var supportPick = SelectAlly(supportParty, AllyActionCategory.ShieldMitigation, SupportPolicy());
Check(ReferenceEquals(supportPick.Target, supportParty[2]), "辅助类默认不启用阈值：满血也可选，按职能顺序 T 优先");
supportPick = SelectAlly(supportParty, AllyActionCategory.ShieldMitigation, SupportPolicy(p => p.RoleOrder = new List<PartyRole> { PartyRole.Healer, PartyRole.Tank, PartyRole.Dps }));
Check(ReferenceEquals(supportPick.Target, supportParty[1]), "辅助类按策略自定义职能顺序选人");
supportPick = SelectAlly(supportParty, AllyActionCategory.SupportBuff, SupportPolicy(p => p.SortOrder = new List<TargetSortKey> { TargetSortKey.LowestHp, TargetSortKey.RoleOrder }));
Check(ReferenceEquals(supportPick.Target, supportParty[1]), "辅助类可选“血量 → 职能”排序");
supportPick = SelectAlly(new[] { Member(0, PartyRole.Tank, 1000, 1000), Member(1, PartyRole.Dps, 990, 1000) }, AllyActionCategory.ShieldMitigation, SupportPolicy(p => { p.UseThreshold = true; p.ThresholdPercent = 100; }));
Check(supportPick.Target != null && supportPick.Target.PartyIndex == 1, "辅助类启用阈值后跳过满血，选择低于阈值的目标");
supportPick = SelectAlly(new[] { Member(0, PartyRole.Tank, 1000, 1000) }, AllyActionCategory.ShieldMitigation, SupportPolicy(p => { p.UseThreshold = true; p.ThresholdPercent = 100; }));
Check(supportPick.Target == null, "辅助类启用阈值且全员满血时不选目标");
supportPick = SelectAlly(supportParty, AllyActionCategory.Dispel, SupportPolicy());
Check(supportPick.Target != null && supportPick.Target.PartyIndex == 2, "驱散类同样按策略从活着的队友中选择");
supportPick = SelectAlly(new[] { Member(0, PartyRole.Tank, 0, 1000, dead: true), Member(1, PartyRole.Dps, 500, 1000) }, AllyActionCategory.Utility, SupportPolicy());
Check(supportPick.Target != null && supportPick.Target.PartyIndex == 1, "特殊类跳过倒地队友");
supportPick = SelectAlly(new[] { Member(0, PartyRole.Tank, 0, 1000, dead: true) }, AllyActionCategory.Utility, SupportPolicy());
Check(supportPick.Target == null, "特殊类没有存活候选时返回 null");

// ---------- 固定给 T ----------
var tankPickParty = new[]
{
    Member(0, PartyRole.Dps, 100, 1000, jobId: 22),
    Member(1, PartyRole.Tank, 900, 1000, jobId: 19),
    Member(2, PartyRole.Healer, 500, 1000, jobId: 24),
};
supportPick = SelectAlly(tankPickParty, AllyActionCategory.SupportBuff, SupportPolicy(p =>
{
    p.RoleOrder = new List<PartyRole> { PartyRole.Dps, PartyRole.Healer, PartyRole.Tank };
    p.TankPreference = TankPreference.PreferTank;
}));
Check(ReferenceEquals(supportPick.Target, tankPickParty[1]), "固定给 T（优先）：即使策略把 DPS 排最前，也先选合格 T");
supportPick = SelectAlly(tankPickParty, AllyActionCategory.SupportBuff, SupportPolicy(p =>
{
    p.RoleOrder = new List<PartyRole> { PartyRole.Dps, PartyRole.Healer, PartyRole.Tank };
    p.TankPreference = TankPreference.TankOnly;
}));
Check(ReferenceEquals(supportPick.Target, tankPickParty[1]) && supportPick.CandidateCount == 3, "固定给 T（只给 T）：只选 T，候选数仍统计通过硬性过滤的 3 人");
var tankDeadParty = new[]
{
    Member(0, PartyRole.Dps, 500, 1000, jobId: 22),
    Member(1, PartyRole.Tank, 0, 1000, dead: true, jobId: 19),
};
supportPick = SelectAlly(tankDeadParty, AllyActionCategory.SupportBuff, SupportPolicy(p => p.TankPreference = TankPreference.PreferTank));
Check(supportPick.Target != null && supportPick.Target.PartyIndex == 0, "优先给 T：T 不合格（倒地）时回退到其他候选");
supportPick = SelectAlly(tankDeadParty, AllyActionCategory.SupportBuff, SupportPolicy(p => p.TankPreference = TankPreference.TankOnly));
Check(supportPick.Target == null, "只给 T：T 不合格时取消，不回退");
supportPick = SelectAlly(new[] { Member(0, PartyRole.Dps, 500, 1000), Member(1, PartyRole.Healer, 600, 1000) }, AllyActionCategory.SupportBuff, SupportPolicy(p => p.TankPreference = TankPreference.TankOnly));
Check(supportPick.Target == null, "只给 T：队伍里没有 T 时取消");
supportPick = SelectAlly(
    new[] { Member(0, PartyRole.Tank, 1000, 1000, inRange: false, jobId: 19), Member(1, PartyRole.Dps, 500, 1000, jobId: 22) },
    AllyActionCategory.SupportBuff,
    SupportPolicy(p => p.TankPreference = TankPreference.TankOnly),
    requireInRange: true);
Check(supportPick.Target == null, "只给 T：T 超出距离被硬性过滤后取消");
supportPick = SelectAlly(
    new[] { Member(0, PartyRole.Tank, 1000, 1000, jobId: 19), Member(1, PartyRole.Tank, 500, 1000, jobId: 21) },
    AllyActionCategory.SupportBuff,
    SupportPolicy(p => { p.TankPreference = TankPreference.PreferTank; p.SortOrder = new List<TargetSortKey> { TargetSortKey.LowestHp }; }));
Check(supportPick.Target != null && supportPick.Target.PartyIndex == 1, "多个合格 T：用排序依据（血量最低）在 T 之间选择");
supportPick = SelectAlly(tankPickParty, AllyActionCategory.SupportBuff, SupportPolicy());
Check(ReferenceEquals(supportPick.Target, tankPickParty[1]), "不指定固定给 T 时按普通策略选人（默认为 T）");

// ---------- DPS 大类顺序 ----------
var dpsParty = new[]
{
    Member(0, PartyRole.Tank, 900, 1000, jobId: 19),
    Member(1, PartyRole.Healer, 800, 1000, jobId: 24),
    Member(2, PartyRole.Dps, 700, 1000, jobId: 22),
    Member(3, PartyRole.Dps, 600, 1000, jobId: 23),
    Member(4, PartyRole.Dps, 500, 1000, jobId: 25),
};
supportPick = SelectAlly(dpsParty, AllyActionCategory.SupportBuff, SupportPolicy(p =>
{
    p.SortOrder = new List<TargetSortKey> { TargetSortKey.DpsCategory, TargetSortKey.LowestHp };
    p.DpsCategoryOrder = new List<DpsCategory> { DpsCategory.Caster, DpsCategory.RangedPhysical, DpsCategory.Melee };
}));
Check(supportPick.Target != null && supportPick.Target.PartyIndex == 4, "DPS 类型顺序（法师 → 远敏 → 近战）：先选法师 BLM，即使 T/奶妈存在");
supportPick = SelectAlly(dpsParty, AllyActionCategory.SupportBuff, SupportPolicy(p =>
{
    p.SortOrder = new List<TargetSortKey> { TargetSortKey.DpsCategory, TargetSortKey.LowestHp };
    p.DpsCategoryOrder = new List<DpsCategory> { DpsCategory.Melee, DpsCategory.RangedPhysical, DpsCategory.Caster };
}));
Check(supportPick.Target != null && supportPick.Target.PartyIndex == 2, "DPS 类型顺序（近战 → 远敏 → 法师）：先选近战 DRG");
supportPick = SelectAlly(dpsParty, AllyActionCategory.SupportBuff, SupportPolicy(p =>
{
    p.RoleOrder = new List<PartyRole> { PartyRole.Dps, PartyRole.Healer, PartyRole.Tank };
    p.SortOrder = new List<TargetSortKey> { TargetSortKey.RoleOrder, TargetSortKey.DpsCategory };
    p.DpsCategoryOrder = new List<DpsCategory> { DpsCategory.RangedPhysical, DpsCategory.Caster, DpsCategory.Melee };
}));
Check(supportPick.Target != null && supportPick.Target.PartyIndex == 3, "职能 → DPS 类型：角色优先，再在 DPS 内按远敏 → 法师 → 近战选 BRD");
supportPick = SelectAlly(dpsParty, AllyActionCategory.SupportBuff, SupportPolicy(p =>
{
    p.SortOrder = new List<TargetSortKey> { TargetSortKey.RoleOrder, TargetSortKey.DpsCategory };
}));
Check(supportPick.Target != null && supportPick.Target.PartyIndex == 0, "职能顺序在 DPS 类型之前时，默认 T 优先于任何 DPS");

// ---------- DPS 具体职业顺序 ----------
var dpsJobParty = new[]
{
    Member(0, PartyRole.Tank, 900, 1000, jobId: 19),
    Member(1, PartyRole.Healer, 800, 1000, jobId: 24),
    Member(2, PartyRole.Dps, 700, 1000, jobId: 22), // DRG
    Member(3, PartyRole.Dps, 600, 1000, jobId: 23), // BRD
    Member(4, PartyRole.Dps, 500, 1000, jobId: 25), // BLM
};
supportPick = SelectAlly(dpsJobParty, AllyActionCategory.SupportBuff, SupportPolicy(p =>
{
    p.SortOrder = new List<TargetSortKey> { TargetSortKey.RoleOrder, TargetSortKey.DpsJob };
    p.RoleOrder = new List<PartyRole> { PartyRole.Dps, PartyRole.Healer, PartyRole.Tank };
    p.DpsJobOrder = new List<uint> { 23, 25, 22 };
}));
Check(supportPick.Target != null && supportPick.Target.PartyIndex == 3, "DPS 职业顺序：角色/DPS 优先下 BRD 排第一则选 BRD");
supportPick = SelectAlly(dpsJobParty, AllyActionCategory.SupportBuff, SupportPolicy(p =>
{
    p.SortOrder = new List<TargetSortKey> { TargetSortKey.RoleOrder, TargetSortKey.DpsJob };
    p.RoleOrder = new List<PartyRole> { PartyRole.Dps, PartyRole.Healer, PartyRole.Tank };
    p.DpsJobOrder = new List<uint> { 25, 23, 22 };
}));
Check(supportPick.Target != null && supportPick.Target.PartyIndex == 4, "调整 DPS 职业顺序后按新顺序选 BLM");
supportPick = SelectAlly(dpsJobParty, AllyActionCategory.SupportBuff, SupportPolicy(p => p.SortOrder = new List<TargetSortKey> { TargetSortKey.DpsJob }));
Check(supportPick.Target != null && supportPick.Target.PartyIndex == 2, "只用 DPS 职业排序时，DPS 优先于 T/奶妈，默认顺序下近战 DRG 排最前");
supportPick = SelectAlly(new[] { Member(0, PartyRole.Tank, 900, 1000, jobId: 19), Member(1, PartyRole.Healer, 800, 1000, jobId: 24) }, AllyActionCategory.SupportBuff, SupportPolicy(p => p.SortOrder = new List<TargetSortKey> { TargetSortKey.DpsJob }));
Check(supportPick.Target != null && supportPick.Target.PartyIndex == 0, "只用 DPS 职业排序且没有 DPS 时，T 与奶妈同级并按小队顺序选择");
supportPick = SelectAlly(
    new[] { Member(0, PartyRole.Dps, 500, 1000, jobId: 30), Member(1, PartyRole.Dps, 500, 1000, jobId: 22) },
    AllyActionCategory.SupportBuff,
    SupportPolicy(p =>
    {
        p.SortOrder = new List<TargetSortKey> { TargetSortKey.DpsJob };
        p.DpsJobOrder = new List<uint> { 30, 22 };
    }));
Check(supportPick.Target != null && supportPick.Target.PartyIndex == 0, "DPS 职业顺序先列 30 时选 NIN（30）");
supportPick = SelectAlly(
    new[] { Member(0, PartyRole.Dps, 500, 1000, jobId: 30), Member(1, PartyRole.Dps, 500, 1000, jobId: 22) },
    AllyActionCategory.SupportBuff,
    SupportPolicy(p =>
    {
        p.SortOrder = new List<TargetSortKey> { TargetSortKey.DpsJob };
        p.DpsJobOrder = new List<uint> { 22, 30 };
    }));
Check(supportPick.Target != null && supportPick.Target.PartyIndex == 1, "DPS 职业顺序先列 22 时选 DRG（22）");

// ---------- 仇恨（T 的目标的仇恨列表）----------
var enmityParty = new[]
{
    Member(0, PartyRole.Tank, 900, 1000, jobId: 19, enmity: 100),
    Member(1, PartyRole.Healer, 800, 1000, jobId: 24, enmity: 200),
    Member(2, PartyRole.Dps, 700, 1000, jobId: 22, enmity: 500),
    Member(3, PartyRole.Dps, 600, 1000, jobId: 23, enmity: 300),
};
supportPick = SelectAlly(enmityParty, AllyActionCategory.SupportBuff, SupportPolicy(p =>
{
    p.SortOrder = new List<TargetSortKey> { TargetSortKey.Enmity, TargetSortKey.RoleOrder };
    p.RoleOrder = new List<PartyRole> { PartyRole.Tank, PartyRole.Healer, PartyRole.Dps };
}));
Check(ReferenceEquals(supportPick.Target, enmityParty[2]), "仇恨排序：仇恨最高的 DPS（500）优先于 T/奶妈，即使职能顺序把 T 排最前");
supportPick = SelectAlly(
    new[] { Member(0, PartyRole.Tank, 900, 1000, jobId: 19, enmity: 100), Member(1, PartyRole.Dps, 700, 1000, jobId: 22, enmity: 500), Member(2, PartyRole.Dps, 600, 1000, jobId: 23, enmity: 0) },
    AllyActionCategory.SupportBuff,
    SupportPolicy(p => p.SortOrder = new List<TargetSortKey> { TargetSortKey.Enmity }));
Check(supportPick.Target != null && supportPick.Target.PartyIndex == 1, "仇恨排序：0 仇恨的成员排在最高仇恨之后");
supportPick = SelectAlly(
    new[] { Member(0, PartyRole.Tank, 900, 1000, jobId: 19, enmity: 100), Member(1, PartyRole.Dps, 700, 1000, jobId: 22, enmity: 500), Member(2, PartyRole.Dps, 600, 1000, jobId: 23, enmity: 500) },
    AllyActionCategory.SupportBuff,
    SupportPolicy(p =>
    {
        p.SortOrder = new List<TargetSortKey> { TargetSortKey.Enmity, TargetSortKey.LowestHp };
    }));
Check(supportPick.Target != null && supportPick.Target.PartyIndex == 2, "仇恨相同时继续用下一项排序依据（血量最低）");
supportPick = SelectAlly(
    new[] { Member(0, PartyRole.Tank, 900, 1000, jobId: 19), Member(1, PartyRole.Dps, 700, 1000, jobId: 22) },
    AllyActionCategory.SupportBuff,
    SupportPolicy(p => p.SortOrder = new List<TargetSortKey> { TargetSortKey.Enmity }));
Check(supportPick.Target != null && supportPick.Target.PartyIndex == 0, "仇恨全部无数据（0）时相当于跳过该依据，按小队顺序选择");

// ---------- 排序依据的顺序 ----------
supportPick = SelectAlly(
    new[]
    {
        Member(0, PartyRole.Dps, 300, 1000, jobId: 22),
        Member(1, PartyRole.Dps, 900, 1000, jobId: 25),
    },
    AllyActionCategory.SupportBuff,
    SupportPolicy(p =>
    {
        p.SortOrder = new List<TargetSortKey> { TargetSortKey.LowestHp, TargetSortKey.DpsCategory };
        p.DpsCategoryOrder = new List<DpsCategory> { DpsCategory.Caster, DpsCategory.Melee, DpsCategory.RangedPhysical };
    }));
Check(supportPick.Target != null && supportPick.Target.PartyIndex == 0, "排序依据按列表顺序生效：血量在 DPS 类型之前时低血量近战优先");
supportPick = SelectAlly(
    new[]
    {
        Member(0, PartyRole.Dps, 300, 1000, jobId: 22),
        Member(1, PartyRole.Dps, 900, 1000, jobId: 25),
    },
    AllyActionCategory.SupportBuff,
    SupportPolicy(p =>
    {
        p.SortOrder = new List<TargetSortKey> { TargetSortKey.DpsCategory, TargetSortKey.LowestHp };
        p.DpsCategoryOrder = new List<DpsCategory> { DpsCategory.Caster, DpsCategory.Melee, DpsCategory.RangedPhysical };
    }));
Check(supportPick.Target != null && supportPick.Target.PartyIndex == 1, "排序依据按列表顺序生效：DPS 类型在血量之前时优先法师");
supportPick = SelectAlly(
    new[]
    {
        Member(0, PartyRole.Dps, 500, 1000, jobId: 22, enmity: 100),
        Member(1, PartyRole.Dps, 500, 1000, jobId: 23, enmity: 900),
        Member(2, PartyRole.Tank, 500, 1000, jobId: 19, enmity: 900),
    },
    AllyActionCategory.SupportBuff,
    SupportPolicy(p =>
    {
        p.SortOrder = new List<TargetSortKey> { TargetSortKey.Enmity, TargetSortKey.RoleOrder };
        p.RoleOrder = new List<PartyRole> { PartyRole.Tank, PartyRole.Healer, PartyRole.Dps };
    }));
Check(supportPick.Target != null && supportPick.Target.PartyIndex == 2, "仇恨相同时按下一项职能顺序（T 优先于 DPS）");

// 固定搭档当前隐藏：即使配置里手写了固定搭档模式，Normalize 也会清除，不会生效。
var hiddenPartnerPolicy = SupportPolicy(p =>
{
    p.FixedPartnerMode = FixedPartnerMode.PreferPartner;
    p.FixedPartnerContentId = 5555;
    p.FixedPartnerName = "搭档";
});
var partnerMember = Member(1, PartyRole.Dps, 1000, 1000, contentId: 5555, jobId: 22);
supportPick = SelectAlly(new[] { Member(0, PartyRole.Tank, 400, 1000, contentId: 1111, jobId: 19), partnerMember }, AllyActionCategory.SupportBuff, hiddenPartnerPolicy);
Check(supportPick.Target != null && supportPick.Target.PartyIndex == 0, "固定搭档当前隐藏：手写固定搭档模式不会生效，仍按普通策略选 T");

Check(SelectAlly(null!, AllyActionCategory.Heal, HealPolicy()).Target == null, "成员列表为 null 时返回空结果");
var badOrderPolicy = HealPolicy(p => { p.RoleOrder = new List<PartyRole> { PartyRole.Dps, PartyRole.Dps }; p.SortOrder = new List<TargetSortKey> { TargetSortKey.RoleOrder, TargetSortKey.LowestHp }; });
healPick = SelectAlly(new[] { Member(0, PartyRole.Tank, 500, 1000), Member(1, PartyRole.Healer, 500, 1000) }, AllyActionCategory.Heal, badOrderPolicy);
Check(healPick.Target != null && healPick.Target.PartyIndex == 0, "策略里的职能顺序非法时回退到该类别默认顺序（治疗默认 T 优先）");
var badRaiseOrder = RaisePolicy(p => p.RoleOrder = new List<PartyRole> { PartyRole.Tank });
pick = SelectAlly(new[] { deadHealer, deadTank }, AllyActionCategory.Raise, badRaiseOrder);
Check(ReferenceEquals(pick.Target, deadHealer), "复活策略职能顺序非法时回退到默认复活顺序（奶妈优先）");
var badSupportOrder = SupportPolicy(p => p.RoleOrder = new List<PartyRole>());
supportPick = SelectAlly(new[] { Member(0, PartyRole.Dps, 500, 1000), Member(1, PartyRole.Healer, 500, 1000), Member(2, PartyRole.Tank, 500, 1000) }, AllyActionCategory.Dispel, badSupportOrder);
Check(supportPick.Target != null && supportPick.Target.PartyIndex == 2, "辅助策略职能顺序非法时回退到默认辅助顺序（T 优先）");

healPick = SelectAlly(new[] { Member(0, PartyRole.Dps, 1, 100) }, AllyActionCategory.Heal, HealPolicy(p => p.ThresholdPercent = 1));
Check(healPick.Target == null, "阈值 1%：1% 不治疗（严格低于）");
healPick = SelectAlly(new[] { Member(0, PartyRole.Dps, 0, 100) }, AllyActionCategory.Heal, HealPolicy(p => p.ThresholdPercent = 1));
Check(healPick.Target != null, "0 HP 但 IsDead=false 的数据按受伤且低于阈值处理，可被选中");
healPick = SelectAlly(new[] { Member(0, PartyRole.Dps, 500, 1000) }, AllyActionCategory.Heal, HealPolicy(p => p.ThresholdPercent = 500));
Check(healPick.Target != null, "策略阈值超出 100 时按 100 clamp（500/1000 仍低于 100%）");
healPick = SelectAlly(new[] { Member(0, PartyRole.Dps, 999, 1000) }, AllyActionCategory.Heal, HealPolicy(p => p.ThresholdPercent = 0));
Check(healPick.Target == null, "策略阈值超出下限时按 1 clamp（99.9% 不低于 1%）");

// =====================================================================
// 玩家小队 / 剧情 NPC 队友
// =====================================================================
Check(
    !PartyCompositionRules.HasParty(0, 0)
    && !PartyCompositionRules.HasParty(1, 0)
    && PartyCompositionRules.HasParty(2, 0)
    && PartyCompositionRules.HasParty(0, 1)
    && PartyCompositionRules.HasParty(1, 1)
    && PartyCompositionRules.HasParty(1, 2),
    "有小队的判断：玩家小队人数 >1 或存在剧情 NPC 队友；纯单人（0 或仅自己）不算");

var npcTank = Member(1, PartyRole.Tank, 500, 1000, targetId: 2001);
var npcDps = Member(2, PartyRole.Dps, 1000, 1000, targetId: 2002);
var selfHealer = Member(0, PartyRole.Healer, 500, 1000, targetId: 2000, isSelf: true);
healPick = SelectAlly(new[] { selfHealer, npcTank, npcDps }, AllyActionCategory.Heal, HealPolicy());
Check(ReferenceEquals(healPick.Target, npcTank), "剧情 NPC 队友参与治疗选择：同血量时 NPC 坦克优先于自己（奶妈）");
var npcTankHigh = Member(1, PartyRole.Tank, 900, 1000, targetId: 2001);
var selfHealerLow = Member(0, PartyRole.Healer, 400, 1000, targetId: 2000, isSelf: true);
healPick = SelectAlly(new[] { selfHealerLow, npcTankHigh, npcDps }, AllyActionCategory.Heal, HealPolicy());
Check(ReferenceEquals(healPick.Target, selfHealerLow), "剧情 NPC 队友存在时，玩家自己也可以成为治疗目标");
var npcHealerDead = Member(1, PartyRole.Healer, 0, 1000, dead: true, targetId: 3001);
var npcTankDead = Member(2, PartyRole.Tank, 0, 1000, dead: true, targetId: 3002);
pick = SelectAlly(new[] { selfHealer, npcHealerDead, npcTankDead }, AllyActionCategory.Raise, RaisePolicy());
Check(ReferenceEquals(pick.Target, npcHealerDead), "剧情 NPC 队友倒地时参与复活选择：NPC 奶妈优先于 NPC 坦克");

// =====================================================================
// 配置模型（Configuration.Model.cs）
// =====================================================================
var g120Group = ActionCatalog.GetGroupById("g120")!;
var g125Group = ActionCatalog.GetGroupById("g125")!;
var g131Group = ActionCatalog.GetGroupById("g131")!;
var g3612Group = ActionCatalog.GetGroupById("g3612")!;

var fresh = new Configuration();
fresh.Normalize();
Check(fresh.Version == 1, "Configuration 保持 Dalamud 要求的 Version = 1");
Check(fresh.GroupEnabled.Count == 0 && fresh.GroupPolicies.Count == 0, "默认配置没有冗余的技能组覆盖值或自定义策略");
Check(fresh.Enabled && !fresh.OnlyInCombat && fresh.RangeCheck && fresh.UseSwiftcastForRaise && fresh.RaiseWithoutParty, "默认全局开关正确");
Check(fresh.IsGroupEnabled(g120Group) && fresh.IsGroupEnabled(g125Group), "默认启用旧版治疗/复活技能组");
Check(!fresh.IsGroupEnabled(g131Group), "新技能组（愈疗）默认关闭");
Check(fresh.CountEnabledGroups(24) == 6 && fresh.CountEnabledGroups(6) == 6, "白魔法师与幻术师都按合并后的 12 组统计，默认启用 6 组");
Check(fresh.CountEnabledGroups(999) == 0, "未知职业的启用组数为 0");
Check(fresh.CountEnabledGroupsAvailable(24, 1) == 0, "白魔法师 1 级没有可用的已启用技能组");
Check(fresh.CountEnabledGroupsAvailable(24, 2) == 1, "白魔法师 2 级有 1 个可用的已启用技能组（治疗）");
Check(fresh.CountEnabledGroupsAvailable(24, 12) == 2, "白魔法师 12 级有 2 个可用的已启用技能组（治疗/复活）");
Check(fresh.CountEnabledGroupsAvailable(6, 100) == 6, "幻术师查询同样按白魔法师等级与技能组统计");
Check(
    baseToJob.All(pair =>
        fresh.CountEnabledGroups(pair.Base) == fresh.CountEnabledGroups(pair.Job)
        && fresh.CountEnabledGroupsAvailable(pair.Base, 100) == fresh.CountEnabledGroupsAvailable(pair.Job, 100)),
    "配置统计对所有基础职业都与其进阶职业完全一致");

// 技能组开关
fresh.SetGroupEnabled(g120Group, false);
Check(fresh.GroupEnabled.TryGetValue("g120", out var g120Enabled) && !g120Enabled && !fresh.IsGroupEnabled(g120Group), "SetGroupEnabled(false) 写入覆盖值并生效");
fresh.SetGroupEnabled(g120Group, true);
Check(!fresh.GroupEnabled.ContainsKey("g120") && fresh.IsGroupEnabled(g120Group), "SetGroupEnabled 恢复默认值时移除冗余覆盖项");
fresh.SetGroupEnabled(g120Group, false);
fresh.ResetGroupEnabled(g120Group);
Check(!fresh.GroupEnabled.ContainsKey("g120") && fresh.IsGroupEnabled(g120Group), "ResetGroupEnabled 恢复技能组默认值");
fresh.SetAllGroupsEnabled(24, false);
Check(fresh.CountEnabledGroups(24) == 0 && fresh.GroupEnabled.Count == 6, "SetAllGroupsEnabled(false) 关闭白魔全部 12 组，只为默认启用的 6 组写入覆盖");
fresh.RestoreJobDefaults(24);
Check(fresh.CountEnabledGroups(24) == 6 && fresh.GroupEnabled.Count == 0, "RestoreJobDefaults 恢复正常并清空覆盖值");
fresh.SetAllGroupsEnabled(6, false);
Check(fresh.CountEnabledGroups(24) == 0, "SetAllGroupsEnabled(6) 与 SetAllGroupsEnabled(24) 等价");
fresh.RestoreJobDefaults(6);
Check(fresh.CountEnabledGroups(24) == 6 && fresh.GroupEnabled.Count == 0, "RestoreJobDefaults(6) 同样恢复白魔法师默认");

// 每技能专属策略
Check(fresh.GetGroupPolicy(g120Group) is { } g120DefaultPolicy
    && g120DefaultPolicy.SortOrder.SequenceEqual(new[] { TargetSortKey.LowestHp, TargetSortKey.RoleOrder })
    && g120DefaultPolicy.UseThreshold
    && g120DefaultPolicy.ThresholdPercent == 100, "未保存专属策略的治疗组使用默认“血量 → 职能”策略");
Check(fresh.GetGroupPolicy(g125Group).SortOrder.SequenceEqual(new[] { TargetSortKey.RoleOrder, TargetSortKey.LowestHp }), "复活组默认使用“职能 → 血量”策略");
Check(fresh.GetGroupPolicy(g3612Group).SortOrder.SequenceEqual(new[] { TargetSortKey.RoleOrder, TargetSortKey.LowestHp }), "星位合图默认使用辅助类“职能 → 血量”策略");
var firstDefaultRead = fresh.GetGroupPolicy(g120Group);
firstDefaultRead.ThresholdPercent = 10;
Check(fresh.GetGroupPolicy(g120Group).ThresholdPercent == 100, "读取默认策略返回新对象，修改它不会影响配置");

var customHeal = TargetPolicyDefaults.CreateDefault(AllyActionCategory.Heal);
customHeal.ThresholdPercent = 50;
customHeal.TankPreference = TankPreference.PreferTank;
fresh.SetGroupPolicy(g120Group, customHeal);
Check(fresh.HasCustomGroupPolicy(g120Group) && fresh.GetGroupPolicy(g120Group).ThresholdPercent == 50 && fresh.GetGroupPolicy(g120Group).TankPreference == TankPreference.PreferTank, "SetGroupPolicy 保存技能专属策略");
Check(fresh.GetGroupPolicy(g125Group).ThresholdPercent == 100 && !fresh.HasCustomGroupPolicy(g125Group), "修改治疗组的策略不影响其他技能组");
Check(!fresh.HasCustomGroupPolicy(g131Group), "未修改的技能组仍使用默认策略");
customHeal.ThresholdPercent = 99;
Check(fresh.GetGroupPolicy(g120Group).ThresholdPercent == 50, "SetGroupPolicy 深拷贝传入对象，外部修改不影响已保存策略");
fresh.Normalize();
Check(fresh.HasCustomGroupPolicy(g120Group), "Normalize 保留与默认策略不同的专属策略");
fresh.ResetGroupPolicy(g120Group);
Check(!fresh.HasCustomGroupPolicy(g120Group) && fresh.GetGroupPolicy(g120Group).ThresholdPercent == 100, "ResetGroupPolicy 恢复默认策略");
fresh.SetGroupPolicy(g120Group, TargetPolicyDefaults.CreateDefault(AllyActionCategory.Heal));
fresh.Normalize();
Check(!fresh.HasCustomGroupPolicy(g120Group), "Normalize 移除与默认策略完全相同的覆盖值");
fresh.SetGroupPolicy(g120Group, customHeal);
fresh.RestoreJobDefaults(24);
Check(!fresh.HasCustomGroupPolicy(g120Group) && fresh.GetGroupPolicy(g120Group).ThresholdPercent == 100, "RestoreJobDefaults 清空该职业技能组的专属策略");
fresh.SetGroupPolicy(g120Group, customHeal);
fresh.ResetToDefaults();
Check(fresh.GroupPolicies.Count == 0 && fresh.GroupEnabled.Count == 0 && fresh.Enabled && !fresh.OnlyInCombat && fresh.RangeCheck && fresh.UseSwiftcastForRaise && fresh.RaiseWithoutParty, "ResetToDefaults 清空专属策略与覆盖值并恢复全局默认");

// Normalize 清理无效覆盖值与非法字段
var cleanup = new Configuration();
cleanup.GroupEnabled["g120"] = false;
cleanup.GroupEnabled["no-such-group"] = true;
cleanup.GroupEnabled["g125"] = true; // 默认值，应移除
cleanup.GroupEnabled["g131"] = true; // 非默认值，保留
cleanup.Normalize();
Check(cleanup.GroupEnabled.Count == 2 && cleanup.GroupEnabled["g120"] == false && cleanup.GroupEnabled["g131"] == true && !cleanup.GroupEnabled.ContainsKey("g125") && !cleanup.GroupEnabled.ContainsKey("no-such-group"), "Normalize 丢弃未知/冗余的技能组开关覆盖");

var dirtyPolicy = TargetPolicyDefaults.CreateDefault(AllyActionCategory.Heal);
dirtyPolicy.SortOrder = new List<TargetSortKey> { (TargetSortKey)99, TargetSortKey.DpsJob, TargetSortKey.DpsJob };
dirtyPolicy.RoleOrder = new List<PartyRole> { PartyRole.Dps, PartyRole.Dps };
dirtyPolicy.DpsCategoryOrder = null!;
dirtyPolicy.DpsJobOrder = null!;
dirtyPolicy.ThresholdPercent = 999;
dirtyPolicy.TankPreference = TankPreference.TankOnly;
dirtyPolicy.FixedPartnerMode = FixedPartnerMode.PreferPartner;
dirtyPolicy.FixedPartnerContentId = 777;
dirtyPolicy.FixedPartnerName = "  搭档 ";
var dirtyConfig = new Configuration();
dirtyConfig.GroupPolicies["g120"] = dirtyPolicy;
dirtyConfig.GroupPolicies["no-such-group"] = TargetPolicyDefaults.CreateDefault(AllyActionCategory.Heal);
dirtyConfig.GroupPolicies["g125"] = null!;
dirtyConfig.Normalize();
Check(dirtyConfig.GroupPolicies.Count == 1 && dirtyConfig.GroupPolicies.ContainsKey("g120"), "Normalize 丢弃无效技能组与 null 的策略，并保留有效策略");
var cleanedPolicy = dirtyConfig.GetGroupPolicy(g120Group);
Check(
    cleanedPolicy.SortOrder.SequenceEqual(new[] { TargetSortKey.DpsJob })
    && cleanedPolicy.RoleOrder.SequenceEqual(PriorityRules.DefaultHealOrder)
    && cleanedPolicy.DpsCategoryOrder.SequenceEqual(JobRules.DefaultDpsCategoryOrder)
    && cleanedPolicy.DpsJobOrder.Count == 14
    && cleanedPolicy.ThresholdPercent == 100
    && cleanedPolicy.TankPreference == TankPreference.TankOnly
    && cleanedPolicy.FixedPartnerMode == FixedPartnerMode.None
    && cleanedPolicy.FixedPartnerContentId == 0
    && cleanedPolicy.FixedPartnerName == string.Empty,
    "Normalize 修正策略的排序依据/职能/DPS 顺序/阈值，保留合法选项并清理隐藏的固定搭档数据");
cleanup = new Configuration { GroupPolicies = null!, GroupEnabled = null! };
cleanup.Normalize();
Check(cleanup.GroupPolicies.Count == 0 && cleanup.GroupEnabled.Count == 0, "Normalize 把 null 的配置字典恢复为空字典");
Check(new Configuration().GetGroupPolicy(g120Group).SortOrder.SequenceEqual(new[] { TargetSortKey.LowestHp, TargetSortKey.RoleOrder }), "尚未 Normalize 的新配置也能取得可用默认策略");

Console.WriteLine($"\n{checks} checks, {failures} failures");
return failures == 0 ? 0 : 1;
