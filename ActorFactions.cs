using UnityEngine;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    // Use explicit WildSpawnType names before side fallback. Raiders, Rogues, military
    // and civilians can use PMC-like equipment/sides; they are not ordinary PMCs.
    private static readonly Color BearTint=new(1f,.28f,.25f,1f), UsecTint=new(.32f,.52f,1f,1f),
        RaiderTint=new(1f,.36f,.68f,1f), RussianTint=new(.24f,.92f,.49f,1f),
        CivilianTint=new(.90f,.91f,.79f,1f), RogueTint=new(.70f,.94f,.21f,1f),
        BlackDivisionTint=new(.63f,.38f,.23f,1f), InfectedTint=new(.52f,.66f,.29f,1f);
    private static (MarkerKind,Color) ClassifyAiRole(string role,string side)
    {
        switch(role.ToLowerInvariant())
        {
            case "pmcbear":return (MarkerKind.Bear,BearTint);
            case "pmcusec":return (MarkerKind.Usec,UsecTint);
            case "pmcbot":return (MarkerKind.Raider,RaiderTint);
            case "vsrf":case "vsrfsniper":case "vsrffight":return (MarkerKind.Russian,RussianTint);
            case "civilian":return (MarkerKind.Civilian,CivilianTint);
            case "exusec":case "exusecfree":return (MarkerKind.Rogue,RogueTint);
            case "blackdivision":case "pmcbotblackdiv":case "pmcbotblackdivseason":return (MarkerKind.BlackDivision,BlackDivisionTint);
            case "assault":case "assaultgroup":case "marksman":case "cursedassault":case "crazyassaultevent":case "assaulttutorial":return (MarkerKind.Scav,ScavTint);
        }
        if(role.StartsWith("infected",StringComparison.OrdinalIgnoreCase))return (MarkerKind.Infected,InfectedTint);
        if(side.Equals("Bear",StringComparison.OrdinalIgnoreCase))return (MarkerKind.Bear,BearTint);
        if(side.Equals("Usec",StringComparison.OrdinalIgnoreCase))return (MarkerKind.Usec,UsecTint);
        if(role.StartsWith("pmc",StringComparison.OrdinalIgnoreCase))return (MarkerKind.Pmc,PmcTint);
        return (MarkerKind.Other,OtherTint);
    }
    private static bool IsActorDirectionKind(MarkerKind k)=>k is MarkerKind.Pmc or MarkerKind.Bear or MarkerKind.Usec or MarkerKind.Scav or MarkerKind.Raider or MarkerKind.Russian or MarkerKind.Civilian or MarkerKind.Rogue or MarkerKind.BlackDivision or MarkerKind.Infected or MarkerKind.Boss or MarkerKind.Follower or MarkerKind.Other;
    private static string ActorCategory(MarkerKind k)=>k switch
    {
        MarkerKind.Human=>"队友",MarkerKind.Bear=>"BEAR · AI PMC",MarkerKind.Usec=>"USEC · AI PMC",MarkerKind.Pmc=>"PMC（阵营未知）",
        MarkerKind.Scav=>"Scav",MarkerKind.Raider=>"Raider · 掠夺者",MarkerKind.Russian=>"俄军 · VSRF",MarkerKind.Civilian=>"平民",
        MarkerKind.Rogue=>"Rogue · 叛变 USEC",MarkerKind.BlackDivision=>"黑色部门 · Black Division",MarkerKind.Infected=>"感染者",
        MarkerKind.Boss=>"Boss",MarkerKind.Follower=>"Boss 随从",MarkerKind.Santa=>"圣诞老人 / Santa",_=>"其他 AI"
    };
}
