using System.Text.Json;
using BepInEx.Configuration;
using EFT.Interactive;
using UnityEngine;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    // These are static-container IDs, not loot item IDs or database positions.
    private sealed record HiddenCacheIndex(int Version,string Source,Dictionary<string,Dictionary<string,string>> Maps);
    private static HiddenCacheIndex? hiddenCacheIndex;
    private static ConfigEntry<bool> showBuriedBarrels=null!,showBuriedCrates=null!;
    private static readonly Color BuriedBarrelTint=new(.36f,.77f,1f,1f),BuriedCrateTint=new(.81f,.64f,.40f,1f);
    private static readonly List<MarkerSample> buriedBarrelSamples=new(),buriedCrateSamples=new();
    private static readonly HashSet<string> matchedCacheIds=new(StringComparer.OrdinalIgnoreCase);
    private static IReadOnlyList<LootableContainer>? stashContainerList;
    private static int stashCursor,stashLoggedCount=-1,stashLoggedPass=-1;
    private static bool stashWarning;
    private static float nextStashSlice;
    private static void InitHiddenCacheConfig(ConfigFile cfg)
    {
        showBuriedBarrels=cfg.Bind("ReferencePoints","ShowBuriedBarrels",false,"Both maps (minimap clips to local view). Possible buried barrel caches, identified by static container ID and native scene position. Not a guarantee of spawned or unlooted contents.");
        showBuriedCrates=cfg.Bind("ReferencePoints","ShowBuriedCrates",false,"Both maps (minimap clips to local view). Possible wooden ground caches, independent of the barrel layer.");
    }
    private static void LoadHiddenCaches()
    {
        try
        {
            var path=Path.Combine(assets,"HiddenCaches.json");
            hiddenCacheIndex=File.Exists(path)?JsonSerializer.Deserialize<HiddenCacheIndex>(File.ReadAllText(path)):null;
            if(hiddenCacheIndex?.Version!=1)hiddenCacheIndex=null;
            log.LogInfo($"DynamicMaps: buried cache reference maps={hiddenCacheIndex?.Maps.Count??0}; IDs={hiddenCacheIndex?.Maps.Values.Sum(v=>v.Count)??0}; default off");
        }catch(Exception ex){hiddenCacheIndex=null;log.LogWarning("DynamicMaps: optional buried cache references unavailable: "+ex.Message);}
    }
    private static Dictionary<string,string>? HiddenCacheMap()=>hiddenCacheIndex!=null&&hiddenCacheIndex.Maps.TryGetValue(activeAlias.ToLowerInvariant(),out var ids)?ids:null;
    private static void ResetHiddenCaches()
    {
        stashContainerList=null;stashCursor=0;nextStashSlice=0;stashLoggedCount=stashLoggedPass=-1;stashWarning=false;
        matchedCacheIds.Clear();buriedBarrelSamples.Clear();buriedCrateSamples.Clear();
    }
    // Uses the existing SceneCache traversal. No FindObjects*, no new hierarchy walk,
    // no reading of inventories. Match only known map-specific container IDs.
    private static void RefreshHiddenCaches()
    {
        if(!showBuriedBarrels.Value&&!showBuriedCrates.Value)return;
        var ids=HiddenCacheMap();if(ids==null||ids.Count==0)return;
        var boxes=SceneObjects<LootableContainer>();
        if(!ReferenceEquals(stashContainerList,boxes))
        {
            stashContainerList=boxes;stashCursor=0;stashLoggedCount=stashLoggedPass=-1;
            matchedCacheIds.Clear();buriedBarrelSamples.Clear();buriedCrateSamples.Clear();
        }
        if(stashCursor>=boxes.Count)
        {
            if(scenePasses>0&&(stashLoggedCount!=boxes.Count||stashLoggedPass!=scenePasses))
            {
                stashLoggedCount=boxes.Count;stashLoggedPass=scenePasses;
                log.LogInfo($"DynamicMaps: buried caches map={activeAlias}; pass={scenePasses}; containers={boxes.Count}; barrel={buriedBarrelSamples.Count}; wood={buriedCrateSamples.Count}; candidates={ids.Count}");
            }
            return;
        }
        float now=Time.realtimeSinceStartup;if(now<nextStashSlice||!TryClaimDetailWork())return;
        nextStashSlice=now+1f/30f;
        long started=System.Diagnostics.Stopwatch.GetTimestamp();
        long perf=PerfStart();
        try
        {
            // Incremental read of the already indexed components. Native accesses
            // are cooperative (one call can overrun), at most 24 per overlay refresh.
            int end=Math.Min(boxes.Count,stashCursor+24);
            while(stashCursor<end&&System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds<.40)
            {
                var box=boxes[stashCursor++];
                try
                {
                    if(box==null)continue;
                    string id=(box.Id??"").Trim().ToLowerInvariant();
                    if(id.Length==0||!ids.TryGetValue(id,out var kind)||matchedCacheIds.Contains(id))continue;
                    Vector3 pos=box.transform.position;
                    if(!InMap(pos)||pos.sqrMagnitude<.0001f)continue;
                    bool barrel=kind=="barrel";if(!barrel&&kind!="wood")continue;
                    var marker=barrel?MarkerKind.BuriedBarrel:MarkerKind.BuriedCrate;
                    var tint=barrel?BuriedBarrelTint:BuriedCrateTint;
                    string name=barrel?"物资埋藏桶（蓝色桶）":"物资埋藏箱（木箱）";
                    string detail=name+" · 参考位置\n原生场景容器坐标\n不保证本局生成、未被搜刮或存在物资";
                    (barrel?buriedBarrelSamples:buriedCrateSamples).Add(new(pos,float.NaN,marker,"",tint,FloorAt(pos),detail));
                    matchedCacheIds.Add(id);
                }catch(Exception ex){if(!stashWarning){stashWarning=true;log.LogWarning("DynamicMaps: buried cache object skipped: "+ex.Message);}}
            }
        }
        finally{RecordMapWork(PerfPart.ReferencePoints,perf);}
    }
    private static IEnumerable<MarkerSample> HiddenCacheSamples()
    {
        if(showBuriedBarrels.Value)foreach(var s in buriedBarrelSamples)yield return s;
        if(showBuriedCrates.Value)foreach(var s in buriedCrateSamples)yield return s;
    }
}
