using EFT.Airdrop;
using EFT.SynchronizableObjects;
using HarmonyLib;
using UnityEngine;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    // Observe only the already-existing Fika host synchronization event. No scene
    // scan, no flight prediction, no inventory access, and no changes to native state.
    private const int RuleAirdropLimit=64;
    private const string AirdropWireIdentity="SDM/AIRDROP/V1";
    private static readonly Color AirdropTint=new(.35f,.90f,1f,1f);
    private static readonly Dictionary<(int ObjectId,int UniqueId),Vector3> landedRuleAirdrops=new();
    private static readonly HashSet<(int ObjectId,int UniqueId)> knownRuleAirdrops=new();
    private static readonly List<(int ObjectId,int UniqueId)> retiredRuleAirdrops=new();
    private static readonly List<MarkerSample> discoveredAirdropSamples=new();

    private static void InstallAirdropDiscoveryHook(Harmony harmony)
    {
        try
        {
            var method=AccessTools.Method(typeof(ServerAirDrop),nameof(ServerAirDrop.UpdateOfflineClientLogic));
            if(method==null)throw new MissingMethodException("ServerAirDrop.UpdateOfflineClientLogic");
            harmony.Patch(method,postfix:new HarmonyMethod(typeof(Plugin),nameof(AfterRuleAirdropUpdate)){priority=HarmonyLib.Priority.Last});
            log.LogInfo("DynamicMaps: landed airdrop observer ready (host only)");
        }
        catch(Exception ex){log.LogWarning("DynamicMaps: optional airdrop observer unavailable: "+ex.Message);}
    }
    public static void AfterRuleAirdropUpdate(ServerAirDrop __instance)
    {
        try
        {
            if(!RulesAreHost||ruleHandler==null||ruleLocation.Length==0||__instance==null)return;
            var packet=__instance._offlineSyncPacket;
            if(packet==null||packet.ObjectType!=SynchronizableObjectType.AirDrop)return;
            var data=packet.PacketData.AirdropDataPacket;
            var key=(packet.ObjectId,data.UniqueId);
            if(knownRuleAirdrops.Contains(key))return;
            // Outdated is a native packet flag, not a verified crate-despawn event.
            // A final landed update is still a valid record of the supply drop.
            if(data.FallingStage!=EAirdropFallingStage.Landed)return;
            var pos=packet.Position;
            if(!IsFinite(pos)||pos.sqrMagnitude<.0001f||Math.Abs(pos.x)>1000000||Math.Abs(pos.y)>1000000||Math.Abs(pos.z)>1000000)return;
            if(!landedRuleAirdrops.ContainsKey(key))
            {
                if(landedRuleAirdrops.Count+knownRuleAirdrops.Count>=RuleAirdropLimit)return;
                log.LogInfo($"DynamicMaps: native landed airdrop candidate id={key.Item1}/{key.Item2}");
            }
            landedRuleAirdrops[key]=pos;
        }
        catch(Exception ex){WarnRules(ex);}
    }
    private static void ResetRuleAirdrops()
    {
        landedRuleAirdrops.Clear();knownRuleAirdrops.Clear();retiredRuleAirdrops.Clear();discoveredAirdropSamples.Clear();
    }
    private static void DiscoverTeamAirdrops()
    {
        // Uses precisely the living human positions collected for corpse discovery.
        // No dependency on a map window, F9, graphics or local legend selections.
        if(discoveredAirdropSamples.Count>=RuleAirdropLimit||ruleTeamPositions.Count==0)return;
        retiredRuleAirdrops.Clear();
        foreach(var pair in landedRuleAirdrops)
        {
            foreach(var teammate in ruleTeamPositions)
            {
                if((pair.Value-teammate).sqrMagnitude>CorpseDiscoveryRadius*CorpseDiscoveryRadius)continue;
                if(discoveredAirdropSamples.Count>=RuleAirdropLimit)break;
                AddDiscoveredAirdrop(pair.Value);
                knownRuleAirdrops.Add(pair.Key);retiredRuleAirdrops.Add(pair.Key);
                log.LogInfo("DynamicMaps: airdrop discovered by team; total="+discoveredAirdropSamples.Count);
                break;
            }
        }
        foreach(var key in retiredRuleAirdrops)landedRuleAirdrops.Remove(key);
    }
    private static void AddDiscoveredAirdrop(Vector3 pos)
    {
        if(discoveredAirdropSamples.Count>=RuleAirdropLimit)return;
        discoveredAirdropSamples.Add(new(pos,float.NaN,MarkerKind.Airdrop,"空投",AirdropTint,null,"空投补给箱\n已落地；队伍在5米内发现\n不代表仍有物资或未被搜索",SharedDiscovered:true));
        ruleDiscoveryLog.Add(new(pos,AirdropWireIdentity));
        nextFullOverlay=nextMiniOverlay=0;
    }
    private static IEnumerable<MarkerSample> VisibleAirdropSamples()=>ruleHandler==owner?discoveredAirdropSamples:Array.Empty<MarkerSample>();
}
