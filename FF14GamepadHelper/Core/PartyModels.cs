using System;
using System.Collections.Generic;

namespace FF14GamepadHelper.Core;

/// <summary>
/// 小队成员在战斗中的三种职能。FF14 的每个职业都属于其中一种。
/// </summary>
public enum PartyRole
{
    /// <summary>防护职业（T / Tank）。</summary>
    Tank,

    /// <summary>治疗职业（奶妈 / Healer）。</summary>
    Healer,

    /// <summary>输出职业（DPS）。</summary>
    Dps,
}

/// <summary>
/// 某一瞬间从小队数据中读取出来的一名成员快照（包括真实玩家队友和剧情 NPC 队友）。
/// <para>
/// “快照”意味着它只是数据副本：保存下来以后，即使队员之后移动、掉血或下线，
/// 这个对象里的数值也不会自己变化。插件每个 tick 会重新生成一份快照。
/// </para>
/// <para>
/// 该类不依赖任何游戏内部对象，所以目标选择规则可以在普通 C# 环境下单独测试。
/// </para>
/// </summary>
public sealed class PartyMemberSnapshot
{
    /// <summary>
    /// 用于规则完全相同时保持顺序稳定的编号（从 0 开始）。
    /// 玩家小队成员使用 Dalamud 小队列表下标；追加的剧情 NPC 队友接在后面依次编号。
    /// </summary>
    public int PartyIndex { get; init; }

    /// <summary>角色名（游戏内显示名）。</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>职业 ID，例如白魔法师是 24、学者是 28。</summary>
    public uint JobId { get; init; }

    /// <summary>职业缩写，例如 WHM、SCH。用于界面显示。</summary>
    public string JobAbbreviation { get; init; } = string.Empty;

    /// <summary>该职业的职能分类。</summary>
    public PartyRole Role { get; init; }

    /// <summary>当前体力值。</summary>
    public uint CurrentHp { get; init; }

    /// <summary>最大体力值。</summary>
    public uint MaxHp { get; init; }

    /// <summary>是否已经倒地（当前体力为 0）。</summary>
    public bool IsDead { get; init; }

    /// <summary>是否带有“已被复活”的状态标记（状态 ID 148）。</summary>
    public bool HasRaiseStatus { get; init; }

    /// <summary>是否在玩家当前位置 30 米范围内。</summary>
    public bool InRange { get; init; }

    /// <summary>与本地玩家之间的三维距离（单位：米/游戏内的 yalm）。</summary>
    public float Distance { get; init; }

    /// <summary>
    /// 游戏对象 ID，传给 <c>ActionManager.UseAction</c> 作为目标。
    /// 为 0 表示当前无法可靠取得该对象（例如目标刚好消失），此时不会对其施法。
    /// </summary>
    public ulong TargetId { get; init; }

    /// <summary>是否是本地玩家自己。</summary>
    public bool IsSelf { get; init; }

    /// <summary>
    /// 当前血量百分比。只用于界面显示；目标选择使用整数交叉相乘比较，避免浮点误差。
    /// 最大体力为 0 时返回 0，避免除以零。
    /// </summary>
    public double HpPercent => this.MaxHp == 0 ? 0d : this.CurrentHp * 100d / this.MaxHp;
}

/// <summary>
/// 供主窗口显示的只读状态。由控制器在每次更新时整体替换，
/// 这样界面层不需要知道如何读取游戏内存，也不需要关心施法细节。
/// </summary>
public sealed class UiState
{
    /// <summary>没有角色或还没有数据时的空白状态。</summary>
    public static readonly UiState Empty = new();

    /// <summary>最近一次更新时小队成员的快照。</summary>
    public IReadOnlyList<PartyMemberSnapshot> Members { get; init; } = Array.Empty<PartyMemberSnapshot>();

    /// <summary>本地玩家当前职业 ID；未登录或尚未加载时为 0。用于按职业显示治疗技能开关和计数。</summary>
    public uint JobId { get; init; }

    /// <summary>按规则当前应当复活的目标；没有则为 null。</summary>
    public PartyMemberSnapshot? RaiseTarget { get; init; }

    /// <summary>按规则当前应当治疗的目标；没有则为 null。</summary>
    public PartyMemberSnapshot? HealTarget { get; init; }

    /// <summary>本地玩家的职业缩写。</summary>
    public string JobAbbreviation { get; init; } = "-";

    /// <summary>本地玩家的有效等级（考虑等级同步后的等级）。</summary>
    public int PlayerLevel { get; init; }

    /// <summary>当前职业将要使用的复活技能 ID；0 表示当前职业/等级不提供。</summary>
    public uint RaiseActionId { get; init; }

    /// <summary>当前职业将要使用的治疗技能 ID；0 表示当前职业/等级不提供。</summary>
    public uint HealActionId { get; init; }

    /// <summary>复活技能的游戏内名称，用于界面显示。</summary>
    public string RaiseActionName { get; init; } = string.Empty;

    /// <summary>治疗技能的游戏内名称，用于界面显示。</summary>
    public string HealActionName { get; init; } = string.Empty;

    /// <summary>当前状态的中文说明：为什么施法/没有施法。</summary>
    public string StatusText { get; init; } = string.Empty;
}
