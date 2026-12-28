using BepInEx.Configuration;
using CommonAssets.Scripts.Game.LabyrinthEvent;
using EFT.GameTriggers;
using EFT.Interactive;
using EFT.Interactive.SecretExfiltrations;
using Fika.Core.Main.GameMode;
using Fika.Core.Main.Players;
using HarmonyLib;
using UnityEngine;
using UObject=UnityEngine.Object;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    private const string LabyrinthSecretKey="labyrinth_secret_tagilla_key";
    private const string AriadneItem="67e183377c6c2011970f3149";
    private static ConfigEntry<bool> showLabyrinthTraps=null!;
    private static readonly Color LabyrinthTrapTint=new(1f,.68f,.32f,1f);
    private static readonly List<MarkerSample> labyrinthTrapSamples=new(), labyrinthDoorSamples=new(), labyrinthSecretSamples=new();
    private static float nextLabyrinthRead,nextLabyrinthExit;
    private static bool loggedLabyrinthError,loggedLabyrinthSummary,loggedLabyrinthExit;
    private static IReadOnlyList<TrapSyncable> labyrinthTraps=>SceneObjects<TrapSyncable>();
    private static IReadOnlyList<DamageTrigger> labyrinthDamage=>SceneObjects<DamageTrigger>();
    private static IReadOnlyList<HandlerShoot> labyrinthShoot=>SceneObjects<HandlerShoot>();
    private static IReadOnlyList<HandlerExplosion> labyrinthExplosions=>SceneObjects<HandlerExplosion>();
    private static IReadOnlyList<HandlerDamage> labyrinthDamageHandlers=>SceneObjects<HandlerDamage>();
    private static IReadOnlyList<TriggerZone> labyrinthZones=>SceneObjects<TriggerZone>();
    private static IReadOnlyList<Door> labyrinthDoors=>SceneObjects<Door>();
    private static IReadOnlyList<HandlerRequirements> labyrinthRequirements=>SceneObjects<HandlerRequirements>();
    private static IReadOnlyList<HandlerRequirementsWithFailedTrigger> labyrinthRequirementsWithFailure=>SceneObjects<HandlerRequirementsWithFailedTrigger>();
    private static IReadOnlyList<HandlerInteractable> labyrinthInteractions=>SceneObjects<HandlerInteractable>();
    private static IReadOnlyList<SecretExfiltrationPoint> labyrinthSceneExits=>SceneObjects<SecretExfiltrationPoint>();
    private static bool InLabyrinth()=>activeAlias.Equals("labyrinth",StringComparison.OrdinalIgnoreCase);
    private static void InitLabyrinthDetails(ConfigFile cfg)=>showLabyrinthTraps=cfg.Bind("Markers","ShowLabyrinthTraps",true,"Show discrete native trap positions in Labyrinth; no guessed hazard areas or modification to traps.");
    private static void ResetLabyrinthDetails()
    {
        labyrinthTrapSamples.Clear();labyrinthDoorSamples.Clear();labyrinthSecretSamples.Clear();
        nextLabyrinthRead=nextLabyrinthExit=0;loggedLabyrinthError=loggedLabyrinthSummary=loggedLabyrinthExit=false;
        ResetMapPerf();
    }
    private static void LabyrinthWarning(Exception ex)
    {
        if(!loggedLabyrinthError){loggedLabyrinthError=true;log.LogWarning("DynamicMaps: optional Labyrinth detail read failed; other markers retained: "+ex.Message);}
    }
    private static bool ActiveLabyrinthComponent(Behaviour b)=>b!=null&&b.enabled&&b.gameObject.activeInHierarchy;
    private static void RefreshLabyrinthDetails(CoopGame game,FikaPlayer me,float now)
    {
        if(!InLabyrinth())return;
        if(now>=nextLabyrinthRead&&TryClaimDetailWork())
        {
            nextLabyrinthRead=now+2f;var started=PerfStart();
            try{ReadLabyrinthTraps();}catch(Exception ex){LabyrinthWarning(ex);}
            try{ReadLabyrinthDoors();}catch(Exception ex){LabyrinthWarning(ex);}
            finally{RecordMapWork(PerfPart.Labyrinth,started);}
            if(!loggedLabyrinthSummary&&(labyrinthTrapSamples.Count>0||labyrinthDoorSamples.Count>0)){loggedLabyrinthSummary=true;log.LogInfo($"DynamicMaps: Labyrinth native details traps={labyrinthTrapSamples.Count}, key doors={labyrinthDoorSamples.Count}; scene sync traps={labyrinthTraps.Count}, damage={labyrinthDamage.Count}, shoot={labyrinthShoot.Count}, doors={labyrinthDoors.Count}, puzzle requirements={labyrinthRequirements.Count+labyrinthRequirementsWithFailure.Count}");}
        }
        if(now>=nextLabyrinthExit&&TryClaimDetailWork())
        {
            nextLabyrinthExit=now+1f;var started=PerfStart();
            try{ReadLabyrinthSecretExit(game,me);}catch(Exception ex){LabyrinthWarning(ex);}
            finally{RecordMapWork(PerfPart.Labyrinth,started);}
        }
    }
    private static void ReadLabyrinthTraps()
    {
        labyrinthTrapSamples.Clear();if(!showLabyrinthTraps.Value)return;
        void Add(Vector3 p,string label,string source)
        {
            if(!InMap(p)||labyrinthTrapSamples.Count>=96)return;
            // Suppress overlapping components at the same device, not all nearby traps.
            if(labyrinthTrapSamples.Any(s=>HorizontalDistanceSquared(s.Position,p)<.8f*.8f&&Math.Abs(s.Position.y-p.y)<1f))return;
            labyrinthTrapSamples.Add(new(p,float.NaN,MarkerKind.LabyrinthTrap,"",LabyrinthTrapTint,null,label+"\n"+source+"\n仅标示装置/触发点；不代表伤害范围或是否已触发"));
        }
        foreach(var trap in labyrinthTraps)try
        {
            if(trap==null||!trap.gameObject.activeInHierarchy)continue;
            string name=trap.TrapType.ToString() switch {"TrapDoor"=>"陷阱门","BarbedWire"=>"铁丝网陷阱",_=>""};
            if(name.Length>0)Add(trap.transform.position,name,"本局原生随机陷阱对象");
        }catch(Exception ex){LabyrinthWarning(ex);}
        foreach(var damage in labyrinthDamage)try
        {
            if(!ActiveLabyrinthComponent(damage))continue;
            var c=damage.Collider;if(c==null||!c.enabled||!c.gameObject.activeInHierarchy)continue;
            string type=damage.TryCast<FlameDamageTrigger>()!=null?"火焰陷阱":damage.TryCast<BarbedWire>()!=null?"铁丝网":"伤害触发点";
            Add(c.bounds.center,type,"原生启用的伤害碰撞体中心");
        }catch(Exception ex){LabyrinthWarning(ex);}
        foreach(var shoot in labyrinthShoot)try
        {
            if(!ActiveLabyrinthComponent(shoot)||shoot._isDone||shoot._origin==null)continue;
            Add(shoot._origin.position,"射击陷阱","原生射击装置位置；不是射击范围");
        }catch(Exception ex){LabyrinthWarning(ex);}
        // A damage handler itself need not be at the hazard. Only mark directly linked
        // trigger-zone colliders. Indirect chains and unmatched IDs remain unmarked.
        var damageIds=new HashSet<string>(StringComparer.Ordinal);
        var explosionIds=new HashSet<string>(StringComparer.Ordinal);
        foreach(var handler in labyrinthExplosions)try{if(ActiveLabyrinthComponent(handler)&&!handler._isDone&&!string.IsNullOrEmpty(handler._triggerId))explosionIds.Add(handler._triggerId);}catch(Exception ex){LabyrinthWarning(ex);}
        foreach(var handler in labyrinthDamageHandlers)try{if(ActiveLabyrinthComponent(handler)&&!string.IsNullOrEmpty(handler._triggerIdStartDamage))damageIds.Add(handler._triggerIdStartDamage);}catch(Exception ex){LabyrinthWarning(ex);}
        foreach(var zone in labyrinthZones)try
        {
            if(!ActiveLabyrinthComponent(zone))continue;
            string id=zone._triggerId??"";bool explosion=explosionIds.Contains(id);
            if(!explosion&&!damageIds.Contains(id))continue;
            var col=zone.GetComponent<Collider>();if(col==null||!col.enabled||!col.isTrigger)continue;
            Add(col.bounds.center,explosion?"爆炸陷阱触发点":"伤害陷阱触发点","与原生伤害事件直接关联的触发区中心");
        }catch(Exception ex){LabyrinthWarning(ex);}
    }
    private static bool ValidItemId(string? id)=>id!=null&&id.Length==24&&id.All(Uri.IsHexDigit);
    private static void ReadLabyrinthDoors()
    {
        labyrinthDoorSamples.Clear();if(!showDoors.Value)return;
        var itemsByOutput=new Dictionary<string,HashSet<string>>(StringComparer.Ordinal);
        void ReadRequirements(string output,Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<ITriggerRequirement>? requirements)
        {
            if(string.IsNullOrEmpty(output)||requirements==null)return;
            foreach(var requirement in requirements)
            {
                if(requirement==null)continue;
                var item=(requirement as Il2CppInterop.Runtime.InteropTypes.IIl2CppObjectBase)?.TryCast<ItemTriggerRequirement>();var id=item?._itemRequirementId;
                if(!ValidItemId(id))continue;
                if(!itemsByOutput.TryGetValue(output,out var ids))itemsByOutput[output]=ids=new(StringComparer.OrdinalIgnoreCase);
                ids.Add(id!);
            }
        }
        foreach(var req in labyrinthRequirements)try{if(ActiveLabyrinthComponent(req))ReadRequirements(req._outputTriggerId,req._triggerRequirement);}catch(Exception ex){LabyrinthWarning(ex);}
        foreach(var req in labyrinthRequirementsWithFailure)try{if(ActiveLabyrinthComponent(req))ReadRequirements(req._outputTriggerId,req._triggerRequirement);}catch(Exception ex){LabyrinthWarning(ex);}
        var puzzleKeys=new Dictionary<int,HashSet<string>>();
        foreach(var link in labyrinthInteractions)try
        {
            if(!ActiveLabyrinthComponent(link)||!itemsByOutput.TryGetValue(link._triggerId??"",out var ids))continue;
            var obj=link._interactable;
            var door=obj!=null?obj.TryCast<Door>():null;
            if(door==null&&!string.IsNullOrEmpty(link._interactableId))door=labyrinthDoors.FirstOrDefault(d=>d!=null&&d.Id==link._interactableId);
            if(door==null)continue;
            if(!puzzleKeys.TryGetValue(door.GetInstanceID(),out var keys))puzzleKeys[door.GetInstanceID()]=keys=new(StringComparer.OrdinalIgnoreCase);
            keys.UnionWith(ids);
        }catch(Exception ex){LabyrinthWarning(ex);}
        foreach(var door in labyrinthDoors)try
        {
            if(door==null||!door.gameObject.activeInHierarchy||!InMap(door.transform.position))continue;
            var keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if(ValidItemId(door.KeyId))keys.Add(door.KeyId);
            var card=door.TryCast<KeycardDoor>();if(card!=null&&card._additionalKeys!=null)foreach(var id in card._additionalKeys)if(ValidItemId(id))keys.Add(id);
            bool direct=keys.Count>0;
            puzzleKeys.TryGetValue(door.GetInstanceID(),out var linked);
            if(!direct&&(linked==null||linked.Count==0))continue;
            string detail=direct?"钥匙门":"解密门（物品条件）";
            if(direct)detail+="\n钥匙："+string.Join(" / ",keys.Select(RequirementItem));
            if(linked!=null&&linked.Count>0)detail+="\n关联物品条件："+string.Join(" / ",linked.Select(RequirementItem))+"\n实际解密顺序以游戏交互为准";
            detail+="\n状态："+SwitchState(door.DoorState.ToString());
            if(showTechnicalDetails.Value)detail+="\nID: "+door.Id;
            if(labyrinthDoorSamples.Count<128)labyrinthDoorSamples.Add(new(door.transform.position,float.NaN,MarkerKind.LabyrinthDoor,"",Color.white,null,detail));
        }catch(Exception ex){LabyrinthWarning(ex);}
    }
    private static void ReadLabyrinthSecretExit(CoopGame game,FikaPlayer me)
    {
        labyrinthSecretSamples.Clear();if(!showExits.Value)return;
        // This secret exit is separate from Fika's normal exit array. Never call
        // discovery, init, unlock, extraction or claim methods. Scope to this map/key.
        var manager=game.GameController?.ExfilManager;
        SecretExfiltrationPoint[]? selected=null;
        try{if(manager!=null)selected=AccessTools.Field(manager.GetType(),"_secretExfiltrationPoints")?.GetValue(manager) as SecretExfiltrationPoint[];}catch(Exception ex){LabyrinthWarning(ex);}
        var seen=new HashSet<int>();
        void Add(SecretExfiltrationPoint point,bool nativeSelection)
        {
            if(point==null||!seen.Add(point.GetInstanceID()))return;
            string key=point.Settings?.Name??"";
            // Some undiscovered points have not yet received their Settings. A known
            // unique native secret requirement item or exact scene name is sufficient.
            if(!key.Equals(LabyrinthSecretKey,StringComparison.OrdinalIgnoreCase))
            {
                if(!string.IsNullOrEmpty(key))return;
                if(!string.Equals(point.name,LabyrinthSecretKey,StringComparison.OrdinalIgnoreCase)&&!string.Equals(point.SecretTransferItemRequirement?.Id,AriadneItem,StringComparison.OrdinalIgnoreCase))return;
                key=LabyrinthSecretKey;nativeSelection=false;
            }
            nativeSelection=nativeSelection&&point.gameObject.activeInHierarchy;
            Vector3 pos=point.transform.position;if(!InMap(pos))return;
            string status=nativeSelection?point.Status.ToString():"Unknown";
            string state=!nativeSelection?"参考位置（实际状态待确认）":status switch {"RegularMode"=>"常规","NotPresent"=>"未开放/未发现","Countdown"=>"撤离倒计时","UncompleteRequirements"=>"条件未满足","Hidden"=>"未发现（秘密撤离）",_=>status};
            string name="阿里阿德涅之线";
            string detail=ExitDetails(point,key,name,state,me.Profile?.Id??"");
            if(showExitDetails.Value&&!detail.Contains("阿里阿德涅之线钥匙",StringComparison.Ordinal))detail+="\n携带/移交：阿里阿德涅之线钥匙（数据库条件）";
            if(!nativeSelection)detail+="\n场景参考点；实际发现及可用性以游戏为准";
            if(nativeSelection){string timing=ExitTiming(point,game,key,status);if(timing.Length>0)detail+="\n"+timing;}
            if(exitSamples.Any(s=>HorizontalDistanceSquared(s.Position,pos)<.25f*.25f&&s.Name.StartsWith(name,StringComparison.Ordinal)))return;
            Color tint=nativeSelection&&status=="RegularMode"?new(.35f,.90f,.55f,1f):new(1f,.78f,.28f,1f);
            labyrinthSecretSamples.Add(new(pos,float.NaN,MarkerKind.Exit,name+" · "+(nativeSelection?state:"秘密撤离（参考）"),tint,null,detail));
        }
        if(selected!=null)foreach(var point in selected)try{Add(point,true);}catch(Exception ex){LabyrinthWarning(ex);}
        if(labyrinthSecretSamples.Count==0)foreach(var point in labyrinthSceneExits)try{Add(point,false);}catch(Exception ex){LabyrinthWarning(ex);}
        if(!loggedLabyrinthExit&&labyrinthSecretSamples.Count>0){loggedLabyrinthExit=true;log.LogInfo("DynamicMaps: Labyrinth secret exit mapped; count="+labyrinthSecretSamples.Count);}
    }
}
