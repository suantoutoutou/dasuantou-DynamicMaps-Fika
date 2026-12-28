using System.Text.Json;
using EFT.Interactive;
using UnityEngine;
using UObject=UnityEngine.Object;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    private sealed record TransitDefinition(int Id,string Destination,string Label,string Condition,string NameKey,string DescriptionKey);
    private static readonly Dictionary<string,TransitDefinition[]> transitMetadata=new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<MarkerSample> liveTransitSamples=new(),transitUnlockSamples=new();
    private static float nextTransitScan,nextUnlockRead;
    private static IReadOnlyList<WorldInteractiveObject> labrysUnlockObjects=>SceneObjects<WorldInteractiveObject>();
    private static readonly HashSet<string> liveTransitNames=new(StringComparer.Ordinal);
    private static bool loggedTransitError,loggedUnlockError;
    private static int lastTransitCount=-1;
    private static readonly HashSet<string> loggedTransitObjects=new(StringComparer.Ordinal);
    private const string LabrysKeyId="679b9819a2f2dd4da9023512";

    private static void ReadTransitMetadata()
    {
        transitMetadata.Clear();
        try {
            var data=JsonSerializer.Deserialize<Dictionary<string,TransitDefinition[]>>(File.ReadAllText(Path.Combine(assets,"TransitDetails.json")));
            if(data!=null)foreach(var pair in data)transitMetadata[pair.Key]=pair.Value;
            log.LogInfo($"DynamicMaps: transit condition catalog maps={transitMetadata.Count}; routes={transitMetadata.Values.Sum(x=>x.Length)}");
        } catch(Exception ex){log.LogWarning("DynamicMaps: optional transit condition catalog unavailable: "+ex.Message);}
    }
    private static void ResetTransitMarkers()
    {
        liveTransitSamples.Clear();transitUnlockSamples.Clear();loggedTransitObjects.Clear();liveTransitNames.Clear();nextTransitScan=nextUnlockRead=0;
        loggedTransitError=loggedUnlockError=false;lastTransitCount=-1;
    }
    private static string DestinationLabel(string location)=>location.Trim().ToLowerInvariant() switch {
        "bigmap" or "customs"=>"前往海关", "woods"=>"前往森林", "shoreline"=>"前往海岸线", "interchange"=>"前往立交桥",
        "rezervbase" or "reserve"=>"前往储备站", "factory4_day" or "factory4_night" or "factory"=>"前往工厂", "lighthouse"=>"前往灯塔",
        "tarkovstreets"=>"前往塔科夫街区", "sandbox" or "sandbox_high"=>"前往中心区", "laboratory"=>"前往实验室",
        "terminal"=>"前往终点站", "labyrinth"=>"前往迷宫", "icebreaker"=>"前往破冰船", _=>"前往 "+location };
    private static bool Shoreline=>activeAlias.Equals("shoreline",StringComparison.OrdinalIgnoreCase);
    private static int TransitFloor(Vector3 p,bool labyrinth)
    {
        // User confirmed Shoreline -> Labyrinth entrance is in the underground level.
        // Only this exact route / matching key device gets the specific floor override.
        if(Shoreline&&labyrinth&&currentMap!.Levels.Any(l=>l.Level==-1))return -1;
        return FloorAt(p);
    }
    private static bool TransitPosition(Vector3 native,out Vector3 pos,out bool outside)
    {
        pos=native;outside=false;if(!IsFinite(native)||currentMap==null)return false;
        if(InMap(native))return true;
        pos=new(Math.Clamp(native.x,currentMap.MinX,currentMap.MaxX),native.y,Math.Clamp(native.z,currentMap.MinZ,currentMap.MaxZ));
        outside=true;return HorizontalDistanceSquared(native,pos)<=150f*150f;
    }
    // SPT 5.0 / 48982: Sandbox and Sandbox_high contain SAN_TRANSIT_2
    // with active=false. A scene object or a static reference is not proof of an enabled route.
    private static bool IsGroundZeroRouteMap => activeAlias.Equals("sandbox",StringComparison.OrdinalIgnoreCase)
        || activeAlias.Equals("sandbox_high",StringComparison.OrdinalIgnoreCase);
    private static bool IsDisabledGroundZeroLab(int id,string destination)=>IsGroundZeroRouteMap&&id==2
        &&(destination.Equals("laboratory",StringComparison.OrdinalIgnoreCase)||destination.Equals("laboratory_dark",StringComparison.OrdinalIgnoreCase));
    private static bool IsDisabledGroundZeroReference(MarkerSample sample)=>IsGroundZeroRouteMap
        &&(TransitNamePrefix(sample.Name) is "前往实验室" or "Transit to The Lab" or "To The Lab");
    private static IEnumerable<MarkerSample> VisibleTransitSamples()
    {
        foreach(var sample in liveTransitSamples)yield return sample;
        if(currentMap==null)yield break;
        // Prefer native locations over stale community positions for the same destination.
        foreach(var sample in currentMap.Transits)
            if(!IsDisabledGroundZeroReference(sample)&&!liveTransitNames.Contains(TransitNamePrefix(sample.Name)))yield return sample;
    }
    private static string TransitNamePrefix(string s){int i=s.IndexOf('·');return (i<0?s:s[..i]).Trim();}
    private static void RefreshTransitMarkers(float now)
    {
        if(!showTransits.Value){liveTransitSamples.Clear();liveTransitNames.Clear();nextTransitScan=0;}
        else if(now>=nextTransitScan&&TryClaimDetailWork())
        {
            nextTransitScan=now+3f;var started=PerfStart();
            try{ScanNativeTransits();}
            catch(Exception ex){if(!loggedTransitError){loggedTransitError=true;log.LogWarning("DynamicMaps: native transit scan unavailable; reference markers retained: "+ex.Message);}}
            finally{RecordMapWork(PerfPart.Transit,started);}
        }
        if(!Shoreline||!showSwitches.Value){transitUnlockSamples.Clear();nextUnlockRead=0;return;}
        if(now>=nextUnlockRead&&TryClaimDetailWork())
        {
            nextUnlockRead=now+2f;var started=PerfStart();
            try{ReadLabrysUnlock();}catch(Exception ex){if(!loggedUnlockError){loggedUnlockError=true;log.LogWarning("DynamicMaps: Labrys state read unavailable: "+ex.Message);}}
            finally{RecordMapWork(PerfPart.Labrys,started);}
        }
    }
    private static void ScanNativeTransits()
    {
        var samples=new List<MarkerSample>();var seen=new HashSet<int>();int scene=0;
        transitMetadata.TryGetValue(activeAlias,out var definitions);
        // Include inactive scene objects: a key-locked transit may not be active yet.
        // Never enable them, claim access, or invoke the transit controller.
        foreach(var point in SceneObjects<TransitPoint>())
        {
            try {
                if(point==null||!seen.Add(point.GetInstanceID()))continue;
                scene++;
                var parameters=point.parameters;
                if(parameters==null){
                    // Uninitialized/locked object: log evidence, never guess destination from proximity.
                    if(loggedTransitObjects.Add("uninitialized:"+point.GetInstanceID()))log.LogInfo($"DynamicMaps: uninitialized transit object map={activeAlias}; name={point.name}; position={point.transform.position}");
                    continue;
                }
                int id=parameters.id;string destination=parameters.location??"";
                var def=definitions?.FirstOrDefault(x=>x.Id==id);
                if(def!=null&&destination.Length>0&&!def.Destination.Equals(destination,StringComparison.OrdinalIgnoreCase))def=null;
                if(destination.Length==0)destination=def?.Destination??"";
                if(destination.Length==0)continue;
                if(IsDisabledGroundZeroLab(id,destination))continue;
                if(InLabyrinth()||activeAlias.Equals("Icebreaker",StringComparison.OrdinalIgnoreCase)){
                    // The SPT templates for these two scenes carry unrelated transit lists.
                    if(!point.gameObject.activeInHierarchy)continue;
                }
                if(activeAlias.Equals("interchange",StringComparison.OrdinalIgnoreCase)&&id==42)continue;
                if(destination.Equals("laboratory_dark",StringComparison.OrdinalIgnoreCase)&&
                   definitions?.Any(d=>d.Id==id&&d.Destination=="laboratory")==true){destination="laboratory";def=definitions.First(d=>d.Id==id);}
                // Use the actual scene transform; collider center when available and sane.
                Vector3 native=point.transform.position;
                try {var col=point.GetComponent<Collider>();
                    if(col!=null&&col.enabled&&point.gameObject.activeInHierarchy){var b=col.bounds;if(IsFinite(b.center)&&IsFinite(b.size)&&b.size.x>.1f&&b.size.z>.1f&&b.size.x<100&&b.size.z<100)native=b.center;}}
                catch { /* Scene origin remains a valid fallback. */ }
                if(!TransitPosition(native,out var pos,out var outside)){if(loggedTransitObjects.Add("out:"+id))log.LogWarning($"DynamicMaps: transit {id} outside map at {native.x:F2},{native.y:F2},{native.z:F2}");continue;}
                bool labyrinth=destination.Equals("Labyrinth",StringComparison.OrdinalIgnoreCase);
                int floor=currentMap?.Transits.FirstOrDefault(t=>TransitNamePrefix(t.Name)==DestinationLabel(destination))?.FloorOverride??TransitFloor(native,labyrinth);
                string label=def?.Label??DestinationLabel(destination);
                string detail=label+"\n转移点";
                string condition=PlainUiText(def?.Condition??"");
                if(condition.Length>0)detail+="\n条件："+condition;
                detail+="\n实际可用性以游戏为准";
                if(outside)detail+="\n图外：图标仅指示方向";
                if(showTechnicalDetails.Value)detail+=$"\nID: {id}; {destination}; native={native.x:F2},{native.y:F2},{native.z:F2}";
                if(samples.Count<128)samples.Add(new(pos,float.NaN,MarkerKind.Transit,label+(condition.StartsWith("仅 PMC",StringComparison.Ordinal)?" · PMC":"")+" · 转移点"+(outside?" [图外]":""),TransitTint,floor,detail,null,outside));
                if(loggedTransitObjects.Add($"{id}:{point.GetInstanceID()}"))log.LogInfo($"DynamicMaps: native transit map={activeAlias}; id={id}; destination={destination}; native=({native.x:F2},{native.y:F2},{native.z:F2}); floor={floor}; active={point.gameObject.activeInHierarchy}");
            }catch(Exception ex){if(!loggedTransitError){loggedTransitError=true;log.LogWarning("DynamicMaps: one transit skipped: "+ex.Message);}}
        }
        liveTransitSamples.Clear();liveTransitSamples.AddRange(samples);liveTransitNames.Clear();foreach(var sample in samples)liveTransitNames.Add(TransitNamePrefix(sample.Name));
        if(lastTransitCount!=samples.Count){lastTransitCount=samples.Count;log.LogInfo($"DynamicMaps: transit scan map={activeAlias}; scene={scene}; live={samples.Count}; static={currentMap!.Transits.Length}");}
    }
    private static void ReadLabrysUnlock()
    {
        var samples=new List<MarkerSample>();
        foreach(var obj in labrysUnlockObjects)
        {
            try {
                if(obj==null||!string.Equals(obj.KeyId,LabrysKeyId,StringComparison.OrdinalIgnoreCase))continue;
                Vector3 native=obj.transform.position;if(!TransitPosition(native,out var pos,out var outside))continue;
                string name="迷宫入口解锁装置";string detail=name+"\n需要：Labrys 访问钥匙卡\n状态："+SwitchState(obj.DoorState.ToString());
                if(outside)detail+="\n图外：图标仅指示方向";
                if(showTechnicalDetails.Value)detail+="\nID: "+obj.Id;
                if(samples.Count<32)samples.Add(new(pos,float.NaN,MarkerKind.Switch,name+(outside?" [图外]":""),SwitchTint,TransitFloor(native,true),detail,null,outside));
                if(loggedTransitObjects.Add("labrys:"+obj.GetInstanceID()))log.LogInfo($"DynamicMaps: Labrys unlock match id={obj.Id}; native=({native.x:F2},{native.y:F2},{native.z:F2})");
            }catch(Exception ex){if(!loggedUnlockError){loggedUnlockError=true;log.LogWarning("DynamicMaps: one Labrys interactive skipped: "+ex.Message);}}
        }
        transitUnlockSamples.Clear();transitUnlockSamples.AddRange(samples);
    }
}
