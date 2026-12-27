namespace FF14GamepadHelper.Core;

/// <summary>
/// 判断“当前是否算有小队队友”的纯规则。
/// <para>
/// 真实玩家小队来自 <c>IPartyList</c>；剧情辅助器、亲信战友、冒险者小队等
/// NPC 队友不在这个列表里，需要另外统计。两边的规则集中放在这里，便于纯规则测试覆盖。
/// </para>
/// </summary>
public static class PartyCompositionRules
{
    /// <summary>
    /// 是否拥有至少一名可接管的队友。
    /// 单人时玩家小队列表可能为空（0）或只包含自己（1），这两种都不算玩家小队；
    /// 只要首领/任务中有 NPC 队友，同样算“有小队”，治疗和复活都按小队规则接管。
    /// </summary>
    /// <param name="playerPartyMemberCount">IPartyList 的长度（含自己）。</param>
    /// <param name="npcPartyMemberCount">对象表中属于剧情 NPC 队友的数量。</param>
    public static bool HasParty(int playerPartyMemberCount, int npcPartyMemberCount)
    {
        return playerPartyMemberCount > 1 || npcPartyMemberCount > 0;
    }
}
