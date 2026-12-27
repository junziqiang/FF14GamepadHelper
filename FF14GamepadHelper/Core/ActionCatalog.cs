using System;
using System.Collections.Generic;

namespace FF14GamepadHelper.Core;

/// <summary>
/// 一个被插件接管的技能属于哪一类。
/// </summary>
public enum ActionKind
{
    /// <summary>治疗技能：目标是存活的队友，按血量百分比最低等规则选择。</summary>
    Heal,

    /// <summary>复活技能：目标是倒地且没有复活标记的队友，按职业优先级选择。</summary>
    Raise,
}

/// <summary>
/// 某个职业支持的单体治疗技能清单，用于设置界面按职业列出可勾选的技能。
/// </summary>
public readonly record struct JobHealProfile(uint JobId, string DisplayName, IReadOnlyList<uint> HealActionIds);

/// <summary>
/// 支持接管的“单体治疗 / 复活”技能表。
/// <para>
/// 设计目的：插件不再只认“奶妈职业”，而是认“你按下的技能 ID”。
/// 只要某个职业拥有这里列出的治疗或复活技能，按下技能时就会按统一规则重新选择目标。
/// 例如：赤魔法师的赤复活 / 赤治疗、召唤师的复生 / 医术、
/// 骑士的深仁厚泽、青魔法师的绒绒治疗，以及各奶妈的常用单体治疗与复活。
/// </para>
/// <para>
/// 范围：直接恢复 HP 的单体技能（包括能力技）；不包含群体治疗、群体复活、
/// 持续恢复（HoT）、纯护盾和需要先使用连击/量谱准备的特殊技能。
/// 技能 ID 来自 FFXIV 客户端数据和 BossMod（7.5 版本）的技能表。
/// 如果游戏版本更新后技能 ID 变化，只需要维护这个文件。
/// </para>
/// <para>
/// 这里全是纯数据判断，不访问游戏内存，因此可以被单元测试直接覆盖。
/// </para>
/// </summary>
public static class ActionCatalog
{
    /// <summary>
    /// 单体治疗技能 ID 集合。
    /// <list type="bullet">
    /// <item>幻术师 / 白魔法师：120 治疗、135 救疗、140 天赐祝福、16531 安慰之心、3570 神名</item>
    /// <item>秘术师 / 学者 / 召唤师：190 医术；学者还有 185 鼓舞激励之策、189 生命活性法、7434 深谋远虑之策</item>
    /// <item>占星术士：3594 吉星、3610 福星、3614 先天禀赋</item>
    /// <item>贤者：24284 诊断、24296 灵橡清汁、24303 白牛清汁</item>
    /// <item>骑士：3541 深仁厚泽</item>
    /// <item>赤魔法师：7514 赤治疗</item>
    /// <item>青魔法师：18303 绒绒治疗</item>
    /// </list>
    /// </summary>
    private static readonly HashSet<uint> HealActionIds = new()
    {
        120, 135, 140, 16531, 3570, // 幻术师 / 白魔法师
        190, 185, 189, 7434,        // 秘术师 / 学者 / 召唤师
        3594, 3610, 3614,           // 占星术士
        24284, 24296, 24303,        // 贤者
        3541,                       // 骑士 深仁厚泽
        7514,                       // 赤魔法师 赤治疗
        18303,                      // 青魔法师 绒绒治疗
    };

    /// <summary>
    /// 复活技能 ID 集合。
    /// <list type="bullet">
    /// <item>125 复活：幻术师 / 白魔法师</item>
    /// <item>173 复生：秘术师 / 学者 / 召唤师</item>
    /// <item>3603 生辰：占星术士</item>
    /// <item>24287 复苏：贤者</item>
    /// <item>7523 赤复活：赤魔法师</item>
    /// </list>
    /// </summary>
    private static readonly HashSet<uint> RaiseActionIds = new()
    {
        125, 173, 3603, 24287, 7523,
    };

    /// <summary>
    /// 设置界面“按职业选择接管的治疗技能”使用的职业清单。
    /// <para>
    /// 每个职业单独列出自己能使用、且属于本插件支持范围的治疗技能；同一个技能被多个职业共用时
    /// （例如医术同时出现在秘术师、学者、召唤师下），它们在设置界面里分别显示，配置也按职业分别保存。
    /// </para>
    /// </summary>
    private static readonly JobHealProfile[] JobHealProfiles =
    {
        new(6, "幻术师（CNJ）", new uint[] { 120, 135, 140, 16531, 3570 }),
        new(24, "白魔法师（WHM）", new uint[] { 120, 135, 140, 16531, 3570 }),
        new(28, "学者（SCH）", new uint[] { 190, 185, 189, 7434 }),
        new(33, "占星术士（AST）", new uint[] { 3594, 3610, 3614 }),
        new(40, "贤者（SGE）", new uint[] { 24284, 24296, 24303 }),
        new(26, "秘术师（ACN）", new uint[] { 190 }),
        new(27, "召唤师（SMN）", new uint[] { 190 }),
        new(35, "赤魔法师（RDM）", new uint[] { 7514 }),
        new(19, "骑士（PLD）", new uint[] { 3541 }),
        new(36, "青魔法师（BLU）", new uint[] { 18303 }),
    };

    /// <summary>设置界面可选择的职业及其支持的治疗技能，按界面展示顺序返回。</summary>
    public static IReadOnlyList<JobHealProfile> GetJobHealProfiles()
    {
        return JobHealProfiles;
    }

    /// <summary>
    /// 返回某个职业支持接管的所有单体治疗技能 ID；该职业没有支持的治疗技能时返回空集合。
    /// </summary>
    public static IReadOnlyList<uint> GetHealActionIds(uint jobId)
    {
        for (var i = 0; i < JobHealProfiles.Length; i++)
        {
            if (JobHealProfiles[i].JobId == jobId)
            {
                return JobHealProfiles[i].HealActionIds;
            }
        }

        return Array.Empty<uint>();
    }

    /// <summary>判断某个治疗技能 ID 是否属于指定职业的支持清单。</summary>
    public static bool IsHealActionSupportedByJob(uint jobId, uint actionId)
    {
        var actionIds = GetHealActionIds(jobId);
        for (var i = 0; i < actionIds.Count; i++)
        {
            if (actionIds[i] == actionId)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 判断一个技能 ID 是否属于插件支持的治疗或复活技能。
    /// </summary>
    /// <param name="actionId">游戏技能 ID。</param>
    /// <param name="kind">识别成功时返回治疗或复活类别；失败时为默认值。</param>
    /// <returns>成功识别时返回 true；其他技能返回 false，插件会让它按游戏原本逻辑执行。</returns>
    public static bool TryClassify(uint actionId, out ActionKind kind)
    {
        // 先判断复活：复活类技能数量少，而且规则与治疗不同。
        if (RaiseActionIds.Contains(actionId))
        {
            kind = ActionKind.Raise;
            return true;
        }

        if (HealActionIds.Contains(actionId))
        {
            kind = ActionKind.Heal;
            return true;
        }

        kind = default;
        return false;
    }
}
