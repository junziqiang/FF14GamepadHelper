using System;
using System.Collections.Generic;
using System.Numerics;

using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.ClientState.Party;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel;

namespace FF14GamepadHelper.Core;

/// <summary>
/// 把 Dalamud 的游戏对象转换成纯数据快照。
/// <para>
/// 这是插件里唯一读取“小队/角色/状态”的类，所有对游戏状态的读取都集中在
/// <see cref="Build"/> 和 <see cref="GetLocalPlayerSummary"/> 中。
/// 它使用 Dalamud 的高层服务（IPartyList、IObjectTable、IPlayerState），
/// 不直接操作游戏内存指针，因此安全且易于维护。
/// </para>
/// <para>
/// 除了 IPartyList 中的玩家队友，剧情辅助器、亲信战友、冒险者小队等
/// <c>BattleNpcSubKind.NpcPartyMember</c> 也会被当作队友纳入快照。
/// </para>
/// <para>
/// 线程注意：这些服务只能在游戏主线程（Framework 线程 / ImGui Draw）中调用；
/// 控制器是在 <c>IFramework.Update</c> 回调里调用本类的，所以满足该要求。
/// </para>
/// </summary>
public sealed class PartySnapshotBuilder
{
    private readonly IPartyList partyList;
    private readonly IObjectTable objectTable;
    private readonly IPlayerState playerState;

    /// <summary>
    /// 构造快照生成器。依赖通过构造函数传入，便于阅读和以后替换成测试替身。
    /// </summary>
    public PartySnapshotBuilder(IPartyList partyList, IObjectTable objectTable, IPlayerState playerState)
    {
        this.partyList = partyList;
        this.objectTable = objectTable;
        this.playerState = playerState;
    }

    /// <summary>
    /// 当前是否拥有队友：真实玩家小队或剧情 NPC 队友都算。
    /// 单人时 IPartyList 的长度可能是 0，也可能只包含自己（1），两种情况都不算玩家小队；
    /// 此时只要对象表中存在剧情 NPC 队友，仍然算“有小队”。
    /// </summary>
    public bool IsInParty => PartyCompositionRules.HasParty(this.partyList.Length, this.CountNpcPartyMembers());

    /// <summary>
    /// 读取当前小队，生成成员快照列表：包括玩家小队成员、剧情 NPC 队友，以及必要时的玩家自己。
    /// 没有任何成员（既没有玩家小队，也没有 NPC 队友）或角色未加载时返回空列表。
    /// <para>
    /// NPC 队友由 <c>BattleNpcSubKind.NpcPartyMember</c> 识别（覆盖剧情辅助器、亲信战友、冒险者小队）。
    /// 它们不在 IPartyList 中，因此从对象表枚举后追加到真实小队成员之后，并重新编号。
    /// 若 IPartyList 为空但存在 NPC 队友，会先把玩家自己放在 0 号，方便自疗和界面预览。
    /// </para>
    /// </summary>
    public IReadOnlyList<PartyMemberSnapshot> Build()
    {
        // PlayerState 未加载时，其他服务的数据不可靠，先返回空列表。
        if (!this.playerState.IsLoaded)
        {
            return Array.Empty<PartyMemberSnapshot>();
        }

        var localPlayer = this.objectTable.LocalPlayer;
        if (localPlayer == null)
        {
            return Array.Empty<PartyMemberSnapshot>();
        }

        // 读取“T 的目标”的仇恨列表（只有本地当前目标等于某位 T 的目标时才有数据）。
        var enmityByEntity = this.ReadTankTargetEnmity(localPlayer);

        var memberCount = this.partyList.Length;
        var result = new List<PartyMemberSnapshot>(memberCount);
        var hasSelf = false;
        var knownTargetIds = new HashSet<ulong>();
        if (localPlayer.GameObjectId != 0)
        {
            knownTargetIds.Add(localPlayer.GameObjectId);
        }

        for (var index = 0; index < memberCount; index++)
        {
            // IPartyList 的索引器返回可空成员；跳过无效槽位（例如队员刚离开）。
            var member = this.partyList[index];
            if (member == null)
            {
                continue;
            }

            var distance = Vector3.Distance(localPlayer.Position, member.Position);
            var jobId = ActionCatalog.NormalizeJobId(member.ClassJob.RowId);
            var isSelf = IsSameCharacter(member, localPlayer);

            // 目标 ID 是 UseAction 的第三参数。对“自己”直接使用 LocalPlayer 的 GameObjectId；
            // 对其他人，先用 EntityId 在对象表中查找（比依赖 IPartyMember.GameObject 更明确），
            // 找不到时再退回 IPartyMember.GameObject。
            ulong targetId;
            if (isSelf)
            {
                targetId = localPlayer.GameObjectId;
            }
            else
            {
                targetId = this.objectTable.SearchByEntityId(member.EntityId)?.GameObjectId
                           ?? member.GameObject?.GameObjectId
                           ?? 0UL;
            }

            if (isSelf)
            {
                hasSelf = true;
            }

            if (targetId != 0)
            {
                knownTargetIds.Add(targetId);
            }

            result.Add(new PartyMemberSnapshot
            {
                PartyIndex = index,
                Name = member.Name.TextValue,
                JobId = jobId,
                JobAbbreviation = SafeJobAbbreviation(member),
                Role = JobRules.GetRole(jobId),
                CurrentHp = member.CurrentHP,
                MaxHp = member.MaxHP,
                IsDead = member.CurrentHP == 0,
                HasRaiseStatus = HasRaiseStatus(member),
                InRange = distance <= JobRules.MaxTargetRange,
                Distance = distance,
                TargetId = targetId,
                IsSelf = isSelf,
                ContentId = isSelf ? this.playerState.ContentId : member.ContentId,
                EntityId = member.EntityId,
                Enmity = enmityByEntity != null && enmityByEntity.TryGetValue(member.EntityId, out var enmity) ? enmity : 0,
            });
        }

        // 关键：剧情辅助器 / 亲信战友等 NPC 队友并不在 IPartyList 中。
        // 通过 BattleNpcSubKind.NpcPartyMember 识别它们，并用 GameObjectId 去重，
        // 避免某些小队模式中 NPC 已经出现在 IPartyList 时被重复加入。
        var npcMembers = new List<(IBattleNpc Npc, float Distance)>();
        foreach (var gameObject in this.objectTable)
        {
            if (gameObject is not IBattleNpc npc
                || npc.BattleNpcKind != BattleNpcSubKind.NpcPartyMember)
            {
                continue;
            }

            if (npc.GameObjectId == 0 || knownTargetIds.Contains(npc.GameObjectId))
            {
                continue;
            }

            knownTargetIds.Add(npc.GameObjectId);
            npcMembers.Add((npc, Vector3.Distance(localPlayer.Position, npc.Position)));
        }

        // 真正单人（没有任何队友）时保持原来的空列表行为，治疗不会被接管。
        if (result.Count == 0 && npcMembers.Count == 0)
        {
            return Array.Empty<PartyMemberSnapshot>();
        }

        // 纯 NPC 队友（IPartyList 为空）时，先把自己补为 0 号；
        // 这样玩家自己也可以作为治疗候选，界面预览也能看到自己。
        if (result.Count == 0)
        {
            result.Add(this.CreateLocalPlayerSnapshot(localPlayer, 0, enmityByEntity));
        }
        else if (!hasSelf)
        {
            // IPartyList 本应包含自己；极端情况下缺失时补在玩家小队成员之后，
            // 不改变已有玩家的编号。
            result.Add(this.CreateLocalPlayerSnapshot(localPlayer, result.Count, enmityByEntity));
        }

        for (var i = 0; i < npcMembers.Count; i++)
        {
            var (npc, distance) = npcMembers[i];
            var jobId = ActionCatalog.NormalizeJobId(npc.ClassJob.RowId);

            result.Add(new PartyMemberSnapshot
            {
                PartyIndex = result.Count,
                Name = npc.Name.TextValue,
                JobId = jobId,
                JobAbbreviation = SafeJobAbbreviation(npc),
                Role = JobRules.GetRole(jobId),
                CurrentHp = npc.CurrentHp,
                MaxHp = npc.MaxHp,
                IsDead = npc.CurrentHp == 0,
                HasRaiseStatus = HasRaiseStatus(npc),
                InRange = distance <= JobRules.MaxTargetRange,
                Distance = distance,
                TargetId = npc.GameObjectId,
                IsSelf = false,
                ContentId = 0,
                EntityId = npc.EntityId,
                Enmity = 0,
            });
        }

        return result;
    }

    /// <summary>
    /// 扫描附近玩家，返回复活技能范围（30 米）内倒地、且身上没有复活标记的其他玩家。
    /// 这份列表只在“既没有玩家小队，也没有 NPC 队友”时用于复活目标选择；
    /// 治疗接管不会使用它。
    /// <para>
    /// 列表按距离从近到远排序后重新编号，因此同职能时距离更近的玩家优先。
    /// 范围在这里直接按技能最大距离过滤，不受“30 米距离检查”设置影响，
    /// 以满足“只在复活技能范围内寻找目标”的要求。
    /// </para>
    /// </summary>
    public IReadOnlyList<PartyMemberSnapshot> BuildNearbyDeadPlayers()
    {
        if (!this.playerState.IsLoaded)
        {
            return Array.Empty<PartyMemberSnapshot>();
        }

        var localPlayer = this.objectTable.LocalPlayer;
        if (localPlayer == null)
        {
            return Array.Empty<PartyMemberSnapshot>();
        }

        var localPosition = localPlayer.Position;
        var ordered = new List<(IBattleChara Character, float Distance)>();

        foreach (var character in this.objectTable.PlayerObjects)
        {
            // 跳过自己、已经消失的对象，以及还活着或已经带有复活标记的玩家。
            if (character.GameObjectId == 0 || character.GameObjectId == localPlayer.GameObjectId)
            {
                continue;
            }

            if (character.CurrentHp != 0)
            {
                continue;
            }

            if (HasRaiseStatus(character))
            {
                continue;
            }

            var distance = Vector3.Distance(localPosition, character.Position);
            if (distance > JobRules.MaxTargetRange)
            {
                continue;
            }

            ordered.Add((character, distance));
        }

        // 距离近的排前面；距离相同时用 GameObjectId 保证结果稳定。
        ordered.Sort(static (a, b) =>
        {
            var distanceCompare = a.Distance.CompareTo(b.Distance);
            return distanceCompare != 0
                ? distanceCompare
                : a.Character.GameObjectId.CompareTo(b.Character.GameObjectId);
        });

        var result = new List<PartyMemberSnapshot>(ordered.Count);
        for (var index = 0; index < ordered.Count; index++)
        {
            var (character, distance) = ordered[index];
            var jobId = ActionCatalog.NormalizeJobId(character.ClassJob.RowId);

            result.Add(new PartyMemberSnapshot
            {
                PartyIndex = index,
                Name = character.Name.TextValue,
                JobId = jobId,
                JobAbbreviation = SafeJobAbbreviation(character),
                Role = JobRules.GetRole(jobId),
                CurrentHp = character.CurrentHp,
                MaxHp = character.MaxHp,
                IsDead = true,
                HasRaiseStatus = false,
                InRange = true,
                Distance = distance,
                TargetId = character.GameObjectId,
                IsSelf = false,
                ContentId = 0,
                EntityId = character.EntityId,
                Enmity = 0,
            });
        }

        return result;
    }

    /// <summary>
    /// 为本地玩家生成快照。只有 IPartyList 为空但有 NPC 队友（或极端情况下 IPartyList 缺少自己）时
    /// 才需要单独构造。距离恒为 0，且自己一定在复活/治疗范围内。
    /// </summary>
    private PartyMemberSnapshot CreateLocalPlayerSnapshot(
        IPlayerCharacter localPlayer,
        int partyIndex,
        Dictionary<uint, int>? enmityByEntity)
    {
        var jobId = ActionCatalog.NormalizeJobId(localPlayer.ClassJob.RowId);
        return new PartyMemberSnapshot
        {
            PartyIndex = partyIndex,
            Name = localPlayer.Name.TextValue,
            JobId = jobId,
            JobAbbreviation = SafeJobAbbreviation(localPlayer),
            Role = JobRules.GetRole(jobId),
            CurrentHp = localPlayer.CurrentHp,
            MaxHp = localPlayer.MaxHp,
            IsDead = localPlayer.CurrentHp == 0,
            HasRaiseStatus = HasRaiseStatus(localPlayer),
            InRange = true,
            Distance = 0f,
            TargetId = localPlayer.GameObjectId,
            IsSelf = true,
            ContentId = this.playerState.ContentId,
            EntityId = localPlayer.EntityId,
            Enmity = enmityByEntity != null && enmityByEntity.TryGetValue(localPlayer.EntityId, out var enmity) ? enmity : 0,
        };
    }

    /// <summary>
    /// 读取“T 的仇恨”：当本地玩家的当前目标与某位小队员 T 的当前目标相同（通常都选中 Boss）时，
    /// 使用 UIState.Hate（当前目标的仇恨排名，成员 EntityId → 仇恨值）返回每个队员的仇恨值。
    /// 否则返回 null（没有可用数据，排序依据中的“仇恨”会相当于跳过）。
    /// </summary>
    private unsafe Dictionary<uint, int>? ReadTankTargetEnmity(IPlayerCharacter localPlayer)
    {
        if (this.partyList.Length == 0)
        {
            return null;
        }

        var localTargetId = localPlayer.TargetObjectId;
        if (localTargetId == 0)
        {
            return null;
        }

        var targetIsTankTarget = false;
        for (var i = 0; i < this.partyList.Length; i++)
        {
            var member = this.partyList[i];
            if (member == null || JobRules.GetRole(member.ClassJob.RowId) != PartyRole.Tank)
            {
                continue;
            }

            var gameObject = member.GameObject;
            if (gameObject != null && gameObject.TargetObjectId != 0 && gameObject.TargetObjectId == localTargetId)
            {
                targetIsTankTarget = true;
                break;
            }
        }

        if (!targetIsTankTarget)
        {
            return null;
        }

        var uiState = UIState.Instance();
        if (uiState == null)
        {
            return null;
        }

        var hate = uiState->Hate;
        var count = Math.Clamp(hate.HateArrayLength, 0, 32);
        if (count == 0)
        {
            return null;
        }

        var result = new Dictionary<uint, int>(count);
        for (var i = 0; i < count; i++)
        {
            var info = hate.HateInfo[i];
            if (!result.ContainsKey(info.EntityId))
            {
                result[info.EntityId] = info.Enmity;
            }
        }

        return result;
    }

    /// <summary>
    /// 统计对象表中属于剧情 NPC 队友的数量。
    /// BattleNpcSubKind.NpcPartyMember 覆盖剧情辅助器、亲信战友和冒险者小队。
    /// 未登录或角色数据尚未加载时返回 0，避免加载过程中误判为“有队伍”。
    /// </summary>
    private int CountNpcPartyMembers()
    {
        if (!this.playerState.IsLoaded)
        {
            return 0;
        }

        var count = 0;
        foreach (var gameObject in this.objectTable)
        {
            if (gameObject is IBattleNpc npc
                && npc.BattleNpcKind == BattleNpcSubKind.NpcPartyMember)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// 读取本地玩家的职业、有效等级与职业缩写。
    /// “有效等级”会考虑等级同步（例如 100 级进入 50 级副本时按 50 级判断技能）。
    /// </summary>
    public (uint JobId, int Level, string JobAbbreviation) GetLocalPlayerSummary()
    {
        if (!this.playerState.IsLoaded || !this.playerState.ClassJob.IsValid)
        {
            return (0, 0, "-");
        }

        var rawJobId = this.playerState.ClassJob.RowId;
        var jobId = ActionCatalog.NormalizeJobId(rawJobId);

        // 使用 EffectiveLevel 而不是 Level：被等级同步时，高等级技能可能无法使用。
        var level = this.playerState.EffectiveLevel;

        string abbreviation;
        if (!ActionCatalog.TryGetJobAbbreviation(jobId, out abbreviation))
        {
            try
            {
                abbreviation = this.playerState.ClassJob.Value.Abbreviation.ToString();
            }
            catch (Exception)
            {
                // 极端情况下游戏数据正在切换，显示 ID 即可，不影响目标选择。
                abbreviation = $"#{jobId}";
            }
        }

        return (jobId, level, abbreviation);
    }

    /// <summary>
    /// 判断小队成员快照中是否带有“等待复活”标记（状态 ID 148）。
    /// RemainingTime 大于 0 才算有效，避免把刚刚消失的残留状态当成复活标记。
    /// </summary>
    private static bool HasRaiseStatus(IPartyMember member)
    {
        foreach (var status in member.Statuses)
        {
            if (status.StatusId == JobRules.RaiseStatusId && status.RemainingTime > 0f)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 判断附近玩家是否带有“等待复活”标记（状态 ID 148）。
    /// 规则与小队成员相同：RemainingTime 大于 0 才算有效。
    /// </summary>
    private static bool HasRaiseStatus(IBattleChara character)
    {
        foreach (var status in character.StatusList)
        {
            if (status.StatusId == JobRules.RaiseStatusId && status.RemainingTime > 0f)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 安全地读取附近玩家的职业缩写；失败时退回显示 ClassJob ID。
    /// </summary>
    private static string SafeJobAbbreviation(IBattleChara character)
    {
        var jobId = ActionCatalog.NormalizeJobId(character.ClassJob.RowId);
        if (ActionCatalog.TryGetJobAbbreviation(jobId, out var abbreviation))
        {
            return abbreviation;
        }

        try
        {
            return character.ClassJob.IsValid
                ? character.ClassJob.Value.Abbreviation.ToString()
                : $"#{jobId}";
        }
        catch (Exception)
        {
            return $"#{jobId}";
        }
    }

    /// <summary>
    /// 安全地读取职业缩写。理论上 ClassJob 行一定有效，但角色切换瞬间可能读到默认值，
    /// 所以这里做保护，失败时退回显示 ClassJob ID。
    /// </summary>
    private static string SafeJobAbbreviation(IPartyMember member)
    {
        var jobId = ActionCatalog.NormalizeJobId(member.ClassJob.RowId);
        if (ActionCatalog.TryGetJobAbbreviation(jobId, out var abbreviation))
        {
            return abbreviation;
        }

        try
        {
            return member.ClassJob.IsValid
                ? member.ClassJob.Value.Abbreviation.ToString()
                : $"#{jobId}";
        }
        catch (Exception)
        {
            return $"#{jobId}";
        }
    }

    /// <summary>
    /// 判断小队成员是不是本地玩家自己。
    /// 优先比较 ContentId（同一角色跨区也唯一）；ContentId 由 IPlayerState 提供；
    /// ContentId 为 0 时再比较 EntityId。
    /// </summary>
    private bool IsSameCharacter(IPartyMember member, IPlayerCharacter localPlayer)
    {
        if (member.ContentId != 0 && this.playerState.ContentId != 0 && member.ContentId == this.playerState.ContentId)
        {
            return true;
        }

        return member.EntityId != 0 && member.EntityId == localPlayer.EntityId;
    }
}
