// FF14手柄助手 纯规则测试（不依赖 Dalamud、不读取游戏内存、不进入游戏）。
// 运行方式（在仓库根目录）：
//   dotnet run -c Release --project FF14GamepadHelper.Tests
// 输出全部 PASS 且最后为 0 failures 即表示规则符合预期。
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
    bool isSelf = false)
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
        TargetId = targetId,
        IsSelf = isSelf,
    };
}

// ---------- 职业分类与技能表 ----------
Check(JobRules.GetRole(19) == PartyRole.Tank, "PLD 是 T");
Check(JobRules.GetRole(21) == PartyRole.Tank, "WAR 是 T");
Check(JobRules.GetRole(24) == PartyRole.Healer, "WHM 是奶妈");
Check(JobRules.GetRole(28) == PartyRole.Healer, "SCH 是奶妈");
Check(JobRules.GetRole(33) == PartyRole.Healer, "AST 是奶妈");
Check(JobRules.GetRole(40) == PartyRole.Healer, "SGE 是奶妈");
Check(JobRules.GetRole(25) == PartyRole.Dps, "BLM 是 DPS");
Check(JobRules.IsHealerJob(24) && !JobRules.IsHealerJob(19), "IsHealerJob 判断正确");

// ---------- MP 消耗换算 ----------
Check(
    JobRules.ConvertPrimaryCostToMp(3, 24) == 2400
    && JobRules.ConvertPrimaryCostToMp(3, 40) == 4000
    && JobRules.ConvertPrimaryCostToMp(3, 4) == 400
    && JobRules.ConvertPrimaryCostToMp(3, 10) == 1000
    && JobRules.ConvertPrimaryCostToMp(3, 9) == 900
    && JobRules.ConvertPrimaryCostToMp(3, 5) == 500
    && JobRules.ConvertPrimaryCostToMp(3, 2) == 200,
    "MP 消耗按技能表值 ×100 换算（复活 2400、深仁厚泽 4000、治疗 400 等）");
Check(
    JobRules.ConvertPrimaryCostToMp(30, 1) == 0
    && JobRules.ConvertPrimaryCostToMp(57, 1) == 0
    && JobRules.ConvertPrimaryCostToMp(68, 1) == 0
    && JobRules.ConvertPrimaryCostToMp(0, 0) == 0
    && JobRules.ConvertPrimaryCostToMp(3, 0) == 0,
    "以太超流/治疗百合/蛇胆等非 MP 资源与 0 消耗不计入 MP 检查");

// ---------- 即刻咏唱 ----------
Check(JobRules.SwiftcastActionId == 7561 && JobRules.SwiftcastStatusId == 167, "即刻咏唱技能 ID 与状态 ID 常量正确");
Check(JobRules.CanUseSwiftcast(24, 18), "18 级奶妈可以使用即刻咏唱");
Check(!JobRules.CanUseSwiftcast(24, 17), "17 级奶妈还不能使用即刻咏唱");
Check(!JobRules.CanUseSwiftcast(21, 90), "战士（没有复活技能）不会由插件自动使用即刻咏唱");
Check(JobRules.CanUseSwiftcast(40, 90) && JobRules.CanUseSwiftcast(6, 18), "贤者与幻术师可以使用即刻咏唱");
Check(JobRules.CanUseSwiftcast(35, 18) && JobRules.CanUseSwiftcast(27, 18) && JobRules.CanUseSwiftcast(26, 18), "赤魔、召唤、秘术达到 18 级后可自动使用即刻咏唱");
Check(!JobRules.CanUseSwiftcast(19, 90) && !JobRules.CanUseSwiftcast(36, 90), "骑士与青魔没有复活，不会自动使用即刻咏唱");

Check(JobRules.GetActionSet(24, 12).RaiseActionId == 125, "WHM 12 级学会 Raise");
Check(JobRules.GetActionSet(24, 11).RaiseActionId == 0, "WHM 11 级没有 Raise");
Check(JobRules.GetActionSet(24, 30).HealActionId == 135, "WHM 30 级使用 Cure II");
Check(JobRules.GetActionSet(24, 29).HealActionId == 120, "WHM 29 级使用 Cure");
Check(JobRules.GetActionSet(28, 30).HealActionId == 185, "SCH 30 级使用 Adloquium");
Check(JobRules.GetActionSet(28, 29).HealActionId == 190, "SCH 29 级使用 Physick");
Check(JobRules.GetActionSet(28, 12).RaiseActionId == 173, "SCH Raise 是 173");
Check(JobRules.GetActionSet(33, 26).HealActionId == 3610, "AST 26 级使用 Benefic II");
Check(JobRules.GetActionSet(33, 25).HealActionId == 3594, "AST 25 级使用 Benefic");
Check(JobRules.GetActionSet(33, 12).RaiseActionId == 3603, "AST Ascend 是 3603");
Check(JobRules.GetActionSet(40, 12).RaiseActionId == 24287, "SGE Egeiro 是 24287");
Check(JobRules.GetActionSet(40, 2).HealActionId == 24284, "SGE 2 级 Diagnosis");
Check(JobRules.GetActionSet(6, 12).RaiseActionId == 125, "CNJ 12 级学会 Raise");
Check(JobRules.GetActionSet(25, 90) == new JobActionSet(0, 0), "黑魔法师等无支持技能的职业技能为空");

// 非奶妈职业：召唤师、赤魔法师、骑士、青魔法师也能使用插件。
Check(JobRules.GetActionSet(27, 12).RaiseActionId == 173 && JobRules.GetActionSet(27, 4).HealActionId == 190, "召唤师使用 Resurrection + Physick");
Check(JobRules.GetActionSet(26, 12).RaiseActionId == 173, "秘术师 12 级学会 Resurrection");
Check(JobRules.GetActionSet(35, 64).RaiseActionId == 7523 && JobRules.GetActionSet(35, 63).RaiseActionId == 0, "赤魔法师 64 级学会 Verraise，63 级还不会");
Check(JobRules.GetActionSet(35, 54).HealActionId == 7514 && JobRules.GetActionSet(35, 53).HealActionId == 0, "赤魔法师 54 级学会 Vercure，53 级还不会");
Check(JobRules.GetActionSet(19, 58).HealActionId == 3541 && JobRules.GetActionSet(19, 57).HealActionId == 0 && JobRules.GetActionSet(19, 58).RaiseActionId == 0, "骑士 58 级可用 Clemency 且没有复活技能");
Check(JobRules.GetActionSet(36, 1).HealActionId == 18303, "青魔法师 1 级可用 Pom Cure");

// ---------- 按下技能时的接管表 ----------
ActionKind? KindOf(uint id) => ActionCatalog.TryClassify(id, out var kind) ? kind : null;

Check(KindOf(125) == ActionKind.Raise && KindOf(173) == ActionKind.Raise && KindOf(3603) == ActionKind.Raise && KindOf(24287) == ActionKind.Raise && KindOf(7523) == ActionKind.Raise, "复活技能全部识别（125/173/3603/24287/7523）");
Check(KindOf(120) == ActionKind.Heal && KindOf(135) == ActionKind.Heal && KindOf(140) == ActionKind.Heal && KindOf(16531) == ActionKind.Heal && KindOf(3570) == ActionKind.Heal, "白魔法师治疗技能识别");
Check(KindOf(190) == ActionKind.Heal && KindOf(185) == ActionKind.Heal && KindOf(189) == ActionKind.Heal && KindOf(7434) == ActionKind.Heal, "学者/召唤师治疗技能识别");
Check(KindOf(3594) == ActionKind.Heal && KindOf(3610) == ActionKind.Heal && KindOf(3614) == ActionKind.Heal, "占星术士治疗技能识别");
Check(KindOf(24284) == ActionKind.Heal && KindOf(24296) == ActionKind.Heal && KindOf(24303) == ActionKind.Heal, "贤者治疗技能识别");
Check(KindOf(3541) == ActionKind.Heal && KindOf(7514) == ActionKind.Heal && KindOf(18303) == ActionKind.Heal, "骑士/赤魔/青魔法师治疗技能识别");
Check(KindOf(7561) == null, "即刻咏唱本身不属于治疗/复活接管表");
Check(KindOf(0) == null && KindOf(25868) == null, "未知或未支持的技能不接管");

// ---------- 复活优先级 ----------
var dps2 = Member(3, PartyRole.Dps, 0, 1000, dead: true);
var dps1 = Member(2, PartyRole.Dps, 0, 1000, dead: true);
var tank = Member(1, PartyRole.Tank, 0, 1000, dead: true);
var healer = Member(0, PartyRole.Healer, 0, 1000, dead: true);

var party = new[] { dps2, dps1, tank, healer };
var raise = AllyTargetSelector.SelectRaiseTarget(party, true);
Check(ReferenceEquals(raise, healer), "多人倒地：奶妈优先于 T 和 DPS");

party = new[] { dps2, dps1, tank, Member(4, PartyRole.Healer, 0, 1000, dead: true, hasRaise: true) };
raise = AllyTargetSelector.SelectRaiseTarget(party, true);
Check(ReferenceEquals(raise, tank), "已有复活标记的奶妈被跳过，改复活 T");

party = new[] { dps2, dps1, tank };
raise = AllyTargetSelector.SelectRaiseTarget(party, true);
Check(ReferenceEquals(raise, tank), "T 优先于 DPS");

party = new[] { dps2, dps1, tank, Member(4, PartyRole.Healer, 0, 1000, dead: true, hasRaise: true) };
raise = AllyTargetSelector.SelectRaiseTarget(party, false);
Check(ReferenceEquals(raise, tank), "关闭距离检查不回退到有复活标记的目标");

party = new[] { dps2, dps1 };
raise = AllyTargetSelector.SelectRaiseTarget(party, true);
Check(ReferenceEquals(raise, dps1), "两个 DPS 倒地时，小队顺序靠前的优先");

party = new[] { Member(0, PartyRole.Healer, 0, 1000, dead: true, inRange: false), tank };
raise = AllyTargetSelector.SelectRaiseTarget(party, true);
Check(ReferenceEquals(raise, tank), "距离检查开启时，跳过 30m 外的奶妈，选择可施法的 T");

party = new[] { Member(0, PartyRole.Healer, 0, 1000, dead: true, inRange: false), tank };
raise = AllyTargetSelector.SelectRaiseTarget(party, false);
Check(ReferenceEquals(raise, party[0]), "距离检查关闭时，仍按职业优先级选奶妈");

party = new[] { Member(0, PartyRole.Healer, 0, 1000, dead: true, targetId: 0), tank };
raise = AllyTargetSelector.SelectRaiseTarget(party, true);
Check(ReferenceEquals(raise, tank), "取不到目标 ID 时跳过该队友");

party = new[] { Member(0, PartyRole.Healer, 0, 1000, dead: true, hasRaise: true), Member(1, PartyRole.Tank, 0, 1000, dead: true, hasRaise: true) };
raise = AllyTargetSelector.SelectRaiseTarget(party, true);
Check(raise == null, "所有倒地队友都有复活标记时，不复活任何人");

party = new[] { Member(0, PartyRole.Healer, 0, 1000, dead: true) };
raise = AllyTargetSelector.SelectRaiseTarget(Array.Empty<PartyMemberSnapshot>(), true);
Check(raise == null, "空小队返回 null");
raise = AllyTargetSelector.SelectRaiseTarget(new[] { Member(0, PartyRole.Dps, 500, 1000) }, true);
Check(raise == null, "没有倒地队友时不复活");

// ---------- 治疗的优先级 ----------
var healTank = Member(0, PartyRole.Tank, 300, 1000);
var healDps = Member(1, PartyRole.Dps, 500, 1000);
var healHealer = Member(2, PartyRole.Healer, 800, 1000);
var healParty = new[] { healTank, healDps, healHealer };

var heal = AllyTargetSelector.SelectHealTarget(healParty, true, 100);
Check(ReferenceEquals(heal, healTank), "治疗血量百分比最低的队友");

healParty = new[]
{
    Member(0, PartyRole.Healer, 500, 1000),
    Member(1, PartyRole.Dps, 500, 1000),
    Member(2, PartyRole.Tank, 500, 1000),
};
heal = AllyTargetSelector.SelectHealTarget(healParty, true, 100);
Check(ReferenceEquals(heal, healParty[2]), "血量百分比相同：T 优先");

healParty = new[]
{
    Member(0, PartyRole.Healer, 500, 1000),
    Member(1, PartyRole.Dps, 500, 1000),
};
heal = AllyTargetSelector.SelectHealTarget(healParty, true, 100);
Check(ReferenceEquals(heal, healParty[1]), "血量百分比相同且没有 T：DPS 优先于奶妈");

healParty = new[]
{
    Member(0, PartyRole.Dps, 500, 1000),
    Member(1, PartyRole.Dps, 500, 1000),
};
heal = AllyTargetSelector.SelectHealTarget(healParty, true, 100);
Check(ReferenceEquals(heal, healParty[0]), "血量与职能都相同：小队顺序靠前的优先");

healParty = new[]
{
    Member(0, PartyRole.Tank, 1000, 1000),
    Member(1, PartyRole.Healer, 1000, 1000),
};
heal = AllyTargetSelector.SelectHealTarget(healParty, true, 100);
Check(heal == null, "全员满血：不选择治疗目标");

healParty = new[]
{
    Member(0, PartyRole.Tank, 600, 1000),
    Member(1, PartyRole.Dps, 599, 1000),
};
heal = AllyTargetSelector.SelectHealTarget(healParty, true, 60);
Check(heal != null && heal.PartyIndex == 1, "阈值 60%：60% 不治疗，59.9% 治疗");

heal = AllyTargetSelector.SelectHealTarget(new[] { Member(0, PartyRole.Dps, 599, 1000) }, true, 60);
Check(heal != null, "阈值 60%：59.9% 应被选中");
heal = AllyTargetSelector.SelectHealTarget(new[] { Member(0, PartyRole.Dps, 600, 1000) }, true, 60);
Check(heal == null, "阈值 60%：60.0% 不治疗（严格低于）");
heal = AllyTargetSelector.SelectHealTarget(new[] { Member(0, PartyRole.Dps, 700, 1000) }, true, 60);
Check(heal == null, "阈值 60%：70% 不治疗");

heal = AllyTargetSelector.SelectHealTarget(new[]
{
    Member(0, PartyRole.Tank, 0, 1000, dead: true),
    Member(1, PartyRole.Healer, 900, 1000),
}, true, 100);
Check(heal != null && heal.PartyIndex == 1, "倒地的队友被跳过，优先治疗唯一活着的队友");

heal = AllyTargetSelector.SelectHealTarget(new[] { Member(0, PartyRole.Healer, 1, 3), Member(1, PartyRole.Tank, 2, 6) }, true, 100);
Check(heal != null && heal.PartyIndex == 1, "1/3 与 2/6 百分比相同：T 优先于奶妈");

heal = AllyTargetSelector.SelectHealTarget(new[] { Member(0, PartyRole.Healer, 500, 1000, inRange: false), Member(1, PartyRole.Dps, 900, 1000) }, true, 100);
Check(heal != null && heal.PartyIndex == 1, "距离检查开启时，跳过 30m 外的低血量队友");

heal = AllyTargetSelector.SelectHealTarget(new[] { Member(0, PartyRole.Healer, 500, 1000, inRange: false), Member(1, PartyRole.Dps, 900, 1000) }, false, 100);
Check(heal != null && heal.PartyIndex == 0, "距离检查关闭时，仍选择最低血量队友");

heal = AllyTargetSelector.SelectHealTarget(new[] { Member(0, PartyRole.Dps, 500, 1000, targetId: 0), Member(1, PartyRole.Dps, 900, 1000) }, true, 100);
Check(heal != null && heal.PartyIndex == 1, "目标 ID 为 0 的队友被跳过");

heal = AllyTargetSelector.SelectHealTarget(new[] { Member(0, PartyRole.Tank, 0, 0) }, true, 100);
Check(heal == null, "MaxHp 为 0 的异常数据不治疗");

// ---------- 用户可配置的职能优先级与治疗方式 ----------
Check(
    PriorityRules.IsValidOrder(PriorityRules.DefaultRaiseOrder)
    && PriorityRules.IsValidOrder(PriorityRules.DefaultHealOrder)
    && !PriorityRules.IsValidOrder(null)
    && !PriorityRules.IsValidOrder(new[] { PartyRole.Tank, PartyRole.Dps })
    && !PriorityRules.IsValidOrder(new[] { PartyRole.Tank, PartyRole.Dps, PartyRole.Dps }),
    "职能优先级必须恰好包含 T、奶妈、DPS 各一次");

var normalizedRaise = PriorityRules.NormalizeOrder(null, true);
var normalizedHeal = PriorityRules.NormalizeOrder(new[] { PartyRole.Healer, PartyRole.Healer, PartyRole.Dps }, false);
Check(
    PriorityRules.FormatOrder(normalizedRaise) == "奶妈 → T → DPS"
    && PriorityRules.FormatOrder(normalizedHeal) == "T → DPS → 奶妈",
    "缺失或重复的职能顺序会回退到对应的默认顺序");

Check(
    PriorityRules.FormatOrder(new[] { PartyRole.Healer, PartyRole.Tank, PartyRole.Dps }) == "奶妈 → T → DPS"
    && PriorityRules.GetRoleRank(PartyRole.Dps, new[] { PartyRole.Dps, PartyRole.Tank, PartyRole.Healer }, true) == 0
    && PriorityRules.GetRoleRank(PartyRole.Healer, null, false) == 2,
    "职能顺序文本和名次按配置计算（默认复活/治疗顺序不同）");

var customRaiseOrder = new[] { PartyRole.Dps, PartyRole.Tank, PartyRole.Healer };
raise = AllyTargetSelector.SelectRaiseTarget(new[] { healer, tank, dps1 }, true, customRaiseOrder);
Check(ReferenceEquals(raise, dps1), "自定义复活优先级：DPS 可以排到最前");
Check(AllyTargetSelector.CompareForRaise(dps1, healer, customRaiseOrder) < 0, "CompareForRaise 使用自定义职能顺序");

var priorityTank = Member(0, PartyRole.Tank, 400, 1000);
var priorityDps = Member(1, PartyRole.Dps, 500, 1000);
var priorityHealer = Member(2, PartyRole.Healer, 900, 1000);
var priorityHealParty = new[] { priorityTank, priorityDps, priorityHealer };
var customHealOrder = new[] { PartyRole.Healer, PartyRole.Dps, PartyRole.Tank };

heal = AllyTargetSelector.SelectHealTarget(priorityHealParty, true, 100, customHealOrder, HealPriorityMode.LowestHpFirst);
Check(ReferenceEquals(heal, priorityTank), "默认治疗方式：先选血量百分比最低，自定义职能顺序只作为同血量次序");

heal = AllyTargetSelector.SelectHealTarget(priorityHealParty, true, 100, customHealOrder, HealPriorityMode.RoleOrderFirst);
Check(ReferenceEquals(heal, priorityHealer), "治疗方式改为先按职能顺序：即使不是最低血量，最优先职能也可被选中");
Check(AllyTargetSelector.CompareForHeal(priorityHealer, priorityTank, customHealOrder, HealPriorityMode.RoleOrderFirst) < 0, "CompareForHeal 支持自定义顺序和先职能模式");

heal = AllyTargetSelector.SelectHealTarget(
    new[] { Member(0, PartyRole.Tank, 500, 1000), Member(1, PartyRole.Healer, 500, 1000) },
    true,
    100,
    customHealOrder,
    HealPriorityMode.LowestHpFirst);
Check(heal != null && heal.PartyIndex == 1, "血量百分比相同时按自定义职能顺序（奶妈先于 T）");

heal = AllyTargetSelector.SelectHealTarget(
    new[]
    {
        Member(0, PartyRole.Dps, 300, 1000),
        Member(1, PartyRole.Healer, 700, 1000),
        Member(2, PartyRole.Healer, 600, 1000),
    },
    true,
    100,
    customHealOrder,
    HealPriorityMode.RoleOrderFirst);
Check(heal != null && heal.PartyIndex == 2, "先按职能顺序时，同一职能内仍选血量百分比更低者");

// ---------- 按职业列出的治疗技能清单 ----------
var jobProfiles = ActionCatalog.GetJobHealProfiles();
Check(jobProfiles.Count == 10, "职业治疗技能配置共 10 个职业");
Check(
    ActionCatalog.GetHealActionIds(24).Count == 5
    && ActionCatalog.GetHealActionIds(28).Count == 4
    && ActionCatalog.GetHealActionIds(33).Count == 3
    && ActionCatalog.GetHealActionIds(40).Count == 3
    && ActionCatalog.GetHealActionIds(26).Count == 1
    && ActionCatalog.GetHealActionIds(21).Count == 0,
    "治疗技能清单按职业列出，不支持的职业为空");
Check(
    ActionCatalog.IsHealActionSupportedByJob(24, 120)
    && !ActionCatalog.IsHealActionSupportedByJob(28, 120)
    && ActionCatalog.IsHealActionSupportedByJob(28, 185)
    && ActionCatalog.IsHealActionSupportedByJob(26, 190)
    && ActionCatalog.IsHealActionSupportedByJob(27, 190)
    && ActionCatalog.IsHealActionSupportedByJob(28, 190)
    && ActionCatalog.IsHealActionSupportedByJob(19, 3541)
    && ActionCatalog.IsHealActionSupportedByJob(35, 7514)
    && ActionCatalog.IsHealActionSupportedByJob(36, 18303)
    && !ActionCatalog.IsHealActionSupportedByJob(24, 125),
    "同一治疗技能可在多个职业下分别出现，复活技能和其他职业技能不混入清单");

var profilesValid = true;
for (var i = 0; i < jobProfiles.Count; i++)
{
    var profile = jobProfiles[i];
    if (profile.HealActionIds.Count == 0)
    {
        profilesValid = false;
    }

    for (var j = 0; j < profile.HealActionIds.Count; j++)
    {
        if (!ActionCatalog.TryClassify(profile.HealActionIds[j], out var profileKind) || profileKind != ActionKind.Heal)
        {
            profilesValid = false;
        }
    }
}

Check(profilesValid, "所有职业治疗技能清单中的技能都属于全局治疗技能表");

// ---------- 对比函数 ----------
Check(AllyTargetSelector.CompareForRaise(healer, tank) < 0 && AllyTargetSelector.CompareForRaise(tank, dps1) < 0, "复活比较：Healer < Tank < DPS");
Check(AllyTargetSelector.CompareForHeal(healTank, healDps) < 0 && AllyTargetSelector.CompareForHeal(healDps, healHealer) < 0, "治疗比较：同血量 Tank < DPS < Healer");

// ---------- 玩家小队 / 剧情 NPC 队友 ----------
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
heal = AllyTargetSelector.SelectHealTarget(new[] { selfHealer, npcTank, npcDps }, true, 100);
Check(ReferenceEquals(heal, npcTank), "剧情 NPC 队友参与治疗选择：同血量时 NPC 坦克优先于自己（奶妈）");

var npcTankHigh = Member(1, PartyRole.Tank, 900, 1000, targetId: 2001);
var selfHealerLow = Member(0, PartyRole.Healer, 400, 1000, targetId: 2000, isSelf: true);
heal = AllyTargetSelector.SelectHealTarget(new[] { selfHealerLow, npcTankHigh, npcDps }, true, 100);
Check(ReferenceEquals(heal, selfHealerLow), "剧情 NPC 队友存在时，玩家自己也可以成为治疗目标");

var npcHealerDead = Member(1, PartyRole.Healer, 0, 1000, dead: true, targetId: 3001);
var npcTankDead = Member(2, PartyRole.Tank, 0, 1000, dead: true, targetId: 3002);
raise = AllyTargetSelector.SelectRaiseTarget(new[] { selfHealer, npcHealerDead, npcTankDead }, true);
Check(ReferenceEquals(raise, npcHealerDead), "剧情 NPC 队友倒地时参与复活选择：NPC 奶妈优先于 NPC 坦克");

Console.WriteLine($"\n{checks} checks, {failures} failures");
return failures == 0 ? 0 : 1;
