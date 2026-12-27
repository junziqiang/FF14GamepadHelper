using System.Collections.Generic;

namespace FF14GamepadHelper.Core;

/// <summary>
/// 一个职业在当前等级下的“默认复活/治疗技能”。
/// 0 表示该技能在当前等级/职业下不可用。
/// <para>
/// 这只是给界面预览用的一组代表技能；真正接管哪些技能，
/// 由 <see cref="ActionCatalog"/> 中的完整技能表决定。
/// </para>
/// </summary>
public readonly record struct JobActionSet(uint RaiseActionId, uint HealActionId);

/// <summary>
/// 职业与技能规则：哪些职业是 T/奶妈/DPS，哪些职业有复活/治疗技能，
/// 以及各职业在界面上默认显示哪个复活/治疗技能。
/// <para>
/// 这里只做“查表”，不读取游戏状态，也不执行施法，方便阅读和单独测试。
/// 技能 ID 来自游戏客户端数据与 BossMod 的实现（版本 7.5 的客户端数据）；
/// 如果游戏后续调整技能，只需要维护此文件。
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
    /// 防护职业的 ClassJob ID：剑术师、斧术师、骑士、战士、暗黑骑士、绝枪战士。
    /// </summary>
    private static readonly HashSet<uint> TankJobIds = new() { 1, 3, 19, 21, 32, 37 };

    /// <summary>
    /// 治疗职业的 ClassJob ID：幻术师、白魔法师、学者、占星术士、贤者。
    /// 注意这里包含基础职业“幻术师”，方便低等级角色也能使用。
    /// </summary>
    private static readonly HashSet<uint> HealerJobIds = new() { 6, 24, 28, 33, 40 };

    /// <summary>
    /// 拥有复活技能、因此可以在复活前使用即刻咏唱的职业：
    /// 奶妈职业 + 秘术师(26) + 召唤师(27) + 赤魔法师(35)。
    /// </summary>
    private static readonly HashSet<uint> RaiseCapableJobIds = new() { 6, 24, 26, 27, 28, 33, 35, 40 };

    /// <summary>
    /// 根据 ClassJob ID 判断职能。除了明确的 T 和奶妈，其余战斗职业都视为 DPS。
    /// </summary>
    public static PartyRole GetRole(uint jobId)
    {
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
        return HealerJobIds.Contains(jobId);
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
        return RaiseCapableJobIds.Contains(jobId) && level >= SwiftcastMinLevel;
    }

    /// <summary>
    /// 根据职业和等级选择界面上默认展示的复活/治疗技能。
    /// <para>
    /// 选择原则：
    /// 1. 复活技能使用该职业当前已学会的技能；
    /// 2. 治疗技能优先使用“当前等级已学会的更高等级单体治疗”，
    ///    低等级时退回基础治疗，保证低等级副本也能工作。
    /// 实际按下技能时，插件会根据技能 ID 在 <see cref="ActionCatalog"/> 中判断它属于复活还是治疗。
    /// </para>
    /// </summary>
    public static JobActionSet GetActionSet(uint jobId, int level)
    {
        // 等级不可能是负数；这里做一个保护，防止异常数据导致奇怪的结果。
        level = level < 0 ? 0 : level;

        return jobId switch
        {
            // 幻术师（CNJ）：低等级基础职业。复活 125（复活），治疗 120（治疗）。
            6 => new JobActionSet(
                RaiseActionId: level >= 12 ? 125u : 0u,
                HealActionId: level >= 2 ? 120u : 0u),

            // 白魔法师（WHM）：复活 125（复活），治疗 135（救疗，30 级）/ 120（治疗，2 级）。
            24 => new JobActionSet(
                RaiseActionId: level >= 12 ? 125u : 0u,
                HealActionId: level >= 30 ? 135u : level >= 2 ? 120u : 0u),

            // 学者（SCH）：复活 173（复生），治疗 185（鼓舞激励之策，30 级）/ 190（医术，4 级）。
            28 => new JobActionSet(
                RaiseActionId: level >= 12 ? 173u : 0u,
                HealActionId: level >= 30 ? 185u : level >= 4 ? 190u : 0u),

            // 占星术士（AST）：复活 3603（生辰），治疗 3610（福星，26 级）/ 3594（吉星，2 级）。
            33 => new JobActionSet(
                RaiseActionId: level >= 12 ? 3603u : 0u,
                HealActionId: level >= 26 ? 3610u : level >= 2 ? 3594u : 0u),

            // 贤者（SGE）：复活 24287（复苏），治疗 24284（诊断，2 级）。
            40 => new JobActionSet(
                RaiseActionId: level >= 12 ? 24287u : 0u,
                HealActionId: level >= 2 ? 24284u : 0u),

            // 秘术师（ACN，基础职业 26）与召唤师（SMN，27）：共用复活 173、治疗 190。
            // 召唤师虽然被归为 DPS 职能，但也拥有治疗/复活技能。
            26 => new JobActionSet(
                RaiseActionId: level >= 12 ? 173u : 0u,
                HealActionId: level >= 4 ? 190u : 0u),
            27 => new JobActionSet(
                RaiseActionId: level >= 12 ? 173u : 0u,
                HealActionId: level >= 4 ? 190u : 0u),

            // 赤魔法师（RDM，35）：复活 7523（赤复活，64 级），治疗 7514（赤治疗，54 级）。
            35 => new JobActionSet(
                RaiseActionId: level >= 64 ? 7523u : 0u,
                HealActionId: level >= 54 ? 7514u : 0u),

            // 骑士（PLD，19）：没有复活技能，治疗 3541（深仁厚泽，58 级）。
            19 => new JobActionSet(
                RaiseActionId: 0u,
                HealActionId: level >= 58 ? 3541u : 0u),

            // 青魔法师（BLU，36）：没有复活技能，治疗 18303（绒绒治疗，1 级）。
            36 => new JobActionSet(
                RaiseActionId: 0u,
                HealActionId: level >= 1 ? 18303u : 0u),

            // 其他职业（如黑魔法师、武僧）没有本插件支持的单体治疗/复活技能。
            _ => new JobActionSet(0, 0),
        };
    }
}
