using System.Text.Json;
using BepInEx.Configuration;
using EFT;
using EFT.Interactive;
using UnityEngine;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    private sealed record LootReferencePoint(string Kind,float X,float Y,float Z,string[] Items,string Note="",string Pin="",string Class="",int? Deck=null);
    private sealed record LootReferenceIndex(int Version,string Source,Dictionary<string,string> Names,Dictionary<string,LootReferencePoint[]> Maps);
    private static ConfigEntry<bool> showKeySpawns=null!,showSpecialSpawns=null!,showEasterEggs=null!;
    private static readonly Color KeySpawnTint=new(1f,.78f,.35f,1f),SpecialSpawnTint=new(.75f,.63f,1f,1f),EasterEggTint=new(1f,.54f,.86f,1f);
    private static LootReferenceIndex? lootReference;
    private static readonly Dictionary<string,string> eggZones=new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<MarkerSample> keySpawnSamples=new(),specialSpawnSamples=new(),eggSamples=new();
    private static readonly HashSet<int> seenEggTriggers=new();
    private static bool keySpawnsReady,specialSpawnsReady,loggedReferenceIssue;
    private static int eggLastPass=-1,eggLastCount=-1;
    private static float nextEggRead;
    private static void InitReferencePoints(ConfigFile cfg)
    {
        showKeySpawns=cfg.Bind("ReferencePoints","ShowKeySpawns",false,"Both maps (minimap clips to local view). Loose key/keycard and fixed Terminal container references from the local SPT database. Not live loot.");
        showSpecialSpawns=cfg.Bind("ReferencePoints","ShowSpecialQuestSpawns",false,"Both maps (minimap clips to local view). Possible loose QuestItem template spawn points and Terminal / Icebreaker progression references; not a guarantee of current raid availability or quest eligibility.");
        showEasterEggs=cfg.Bind("ReferencePoints","ShowEasterEggs",false,"Both maps (minimap clips to local view). Native cached trigger locations for the Is This a Reference? quest, independent of quest acceptance. Spoilers.");
    }
    private static void LoadReferencePoints()
    {
        try
        {
            var path=Path.Combine(assets,"ReferenceLoot.json");
            if(File.Exists(path))lootReference=JsonSerializer.Deserialize<LootReferenceIndex>(File.ReadAllText(path));
            if(lootReference?.Version!=1)lootReference=null;
            eggZones.Clear();
            if(raidMetadata!=null&&raidMetadata.QuestZones.TryGetValue("66d9cbb67b491f9d5304f6e6",out var quest))
                foreach(var zone in quest.Zones)if(!string.IsNullOrWhiteSpace(zone.Zone)&&!string.IsNullOrWhiteSpace(zone.Text))eggZones[zone.Zone]=PlainUiText(zone.Text);
            log.LogInfo($"DynamicMaps: reference loot maps={lootReference?.Maps.Count??0}; easter egg trigger IDs={eggZones.Count}; default off");
        }catch(Exception ex){log.LogWarning("DynamicMaps: optional reference point data: "+ex.Message);}
    }
    private static void ResetReferencePoints()
    {
        ResetHiddenCaches();keySpawnSamples.Clear();specialSpawnSamples.Clear();eggSamples.Clear();seenEggTriggers.Clear();
        keySpawnsReady=specialSpawnsReady=loggedReferenceIssue=false;eggLastPass=eggLastCount=-1;nextEggRead=0;
    }
    private static bool IsReferenceKind(MarkerKind kind)=>kind is MarkerKind.KeySpawn or MarkerKind.SpecialSpawn or MarkerKind.EasterEgg or MarkerKind.BuriedBarrel or MarkerKind.BuriedCrate;
    private static void BuildLootReferences(string kind,List<MarkerSample> output,MarkerKind marker,Color tint)
    {
        output.Clear();
        if(lootReference==null||!lootReference.Maps.TryGetValue(activeAlias.ToLowerInvariant(),out var list))return;
        foreach(var point in list)
        {
            if(point.Kind!=kind||point.Items==null||point.Items.Length==0||output.Count>=512)continue;
            var p=new Vector3(point.X,point.Y,point.Z);if(!InMap(p))continue;
            if(marker==MarkerKind.SpecialSpawn&&activeAlias.Equals("icebreaker",StringComparison.OrdinalIgnoreCase)&&!string.IsNullOrEmpty(point.Pin)){
                var color=point.Class=="board"?new Color(.35f,.86f,1f,1f):point.Class=="flare"?new Color(.35f,1f,.55f,1f):tint;
                output.Add(new(p,float.NaN,marker,point.Class=="candidate"?"":point.Pin,color,point.Deck??FloorAt(p),point.Pin+"\n"+point.Note));
                continue;
            }
            var names=point.Items.Select(i=>lootReference.Names.TryGetValue(i,out var n)?PlainUiText(n):"未知模板 "+i).Distinct().ToArray();
            string heading=marker==MarkerKind.KeySpawn?"钥匙/钥匙类物品 · 可能刷新":"特殊任务物品 · 可能刷新";
            if(marker==MarkerKind.SpecialSpawn&&activeAlias.Equals("terminal",StringComparison.OrdinalIgnoreCase))
            {
                if(point.Items.Contains("6819f8df28294ec0730db6b4"))heading="终点站炸药 · 候选刷新点";
                else if(point.Items.Contains("590c2e1186f77425357b6124"))heading="终点站工具组 · 固定刷新参考点";
            }
            if(!string.IsNullOrWhiteSpace(point.Note))heading="固定刷新参考 · "+point.Note;
            string detail=heading+"\n"+string.Join("\n",names.Take(10));
            if(names.Length>10)detail+="\n另有 "+(names.Length-10)+" 种候选";
            detail+=string.IsNullOrWhiteSpace(point.Note)?"\nSPT 数据库散落物品参考点\n不代表本局已刷新或可拾取":"\nSPT 固定配置，未读取本局物品状态";
            output.Add(new(p,float.NaN,marker,"",tint,FloorAt(p),detail));
        }
        log.LogInfo($"DynamicMaps: reference {kind} map={activeAlias}; points={output.Count}");
    }
    private static void RefreshReferencePoints(float now)
    {
        // Called once for either visible map. No new world searches or loot enumeration.
        // Build static map-specific marker samples once, after enabling their layer.
        bool needKeys=showKeySpawns.Value&&!keySpawnsReady,needSpecial=showSpecialSpawns.Value&&!specialSpawnsReady;
        bool needEgg=showEasterEggs.Value&&eggZones.Count>0&&now>=nextEggRead;
        if(!needKeys&&!needSpecial&&!needEgg)return;
        if(!TryClaimDetailWork())return;
        long started=PerfStart();
        try
        {
            // At most one newly requested layer per frame; reuse for both overlays.
            if(needKeys){keySpawnsReady=true;BuildLootReferences("key",keySpawnSamples,MarkerKind.KeySpawn,KeySpawnTint);return;}
            if(needSpecial){specialSpawnsReady=true;BuildLootReferences("quest",specialSpawnSamples,MarkerKind.SpecialSpawn,SpecialSpawnTint);return;}
            nextEggRead=now+2f;
            var triggers=liveTriggers;
            if(eggLastPass==scenePasses&&eggLastCount==triggers.Count)return;
            // The existing incremental index publishes newly discovered triggers. A cache
            // generation/count change is enough to refresh the optional Easter egg layer.
            eggLastPass=scenePasses;eggLastCount=triggers.Count;eggSamples.Clear();seenEggTriggers.Clear();
            foreach(var trigger in triggers)
            {
                if(eggSamples.Count>=128)break;
                try
                {
                    if(trigger==null||!seenEggTriggers.Add(trigger.GetInstanceID()))continue;
                    string id=trigger.Id??"";
                    if(!eggZones.TryGetValue(id,out var detail))
                    {
                        var place=trigger.TryCast<PlaceItemTrigger>();if(place==null||!eggZones.TryGetValue(place.TriggerId??"",out detail))continue;
                        id=place.TriggerId??"";
                    }
                    var pos=trigger.transform.position;
                    bool triggerActive=trigger.gameObject.activeInHierarchy;
                    var collider=triggerActive?trigger.GetComponent<Collider>():null;if(collider!=null&&collider.enabled&&InMap(collider.bounds.center))pos=collider.bounds.center;
                    if(!InMap(pos))continue;
                    if(eggSamples.Any(s=>HorizontalDistanceSquared(s.Position,pos)<.5f*.5f&&Math.Abs(s.Position.y-pos.y)<1f))continue;
                    eggSamples.Add(new(pos,float.NaN,MarkerKind.EasterEgg,"",EasterEggTint,FloorAt(pos),"地图彩蛋 · 这是什么梗？\n"+detail+"\n本局原生任务触发点；不要求已接任务"+(triggerActive?"":"\n未激活触发对象 · 位置参考")));
                }catch(Exception ex){if(!loggedReferenceIssue){loggedReferenceIssue=true;log.LogWarning("DynamicMaps: egg trigger skipped: "+ex.Message);}}
            }
            if(eggSamples.Count>0)log.LogInfo($"DynamicMaps: easter eggs map={activeAlias}; pass={scenePasses}; matched={eggSamples.Count}");
        }catch(Exception ex){if(!loggedReferenceIssue){loggedReferenceIssue=true;log.LogWarning("DynamicMaps: reference points unavailable: "+ex.Message);}}
        finally{RecordMapWork(PerfPart.ReferencePoints,started);}
    }
    private static IEnumerable<MarkerSample> ReferenceSamples()
    {
        foreach(var s in HiddenCacheSamples())yield return s;
        if(showKeySpawns.Value)foreach(var s in keySpawnSamples)yield return s;
        if(showSpecialSpawns.Value)foreach(var s in specialSpawnSamples)yield return s;
        if(showEasterEggs.Value)foreach(var s in eggSamples)yield return s;
    }
}
