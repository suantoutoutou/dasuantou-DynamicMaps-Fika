using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using Fika.Core.Main.Components;
using Fika.Core.Main.GameMode;
using Fika.Core.Main.Players;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    private enum MarkerKind { Human, Pmc, Bear, Usec, Scav, Raider, Russian, Civilian, Rogue, BlackDivision, Infected, Boss, Follower, Santa, Corpse, Other, Exit, Transit, Switch, Quest, Btr, BtrStop, MinePoint, Ping, LabyrinthTrap, LabyrinthDoor, KeySpawn, SpecialSpawn, EasterEgg, BuriedBarrel, BuriedCrate, Airdrop }
    private sealed record MarkerSample(Vector3 Position, float Yaw, MarkerKind Kind, string Name, Color Tint, int? FloorOverride = null, string Tooltip = "", Vector2? Area = null, bool OutsideArtwork = false, int? ActorId = null, int? CorpseId = null, bool OwnPing = false, bool SharedDiscovered = false, int? RefTransitId=null);
    private sealed class MarkerSlot
    {
        public RectTransform Root = null!, IconRect = null!, AreaRect = null!;
        public RawImage AreaImage = null!;
        public bool AreaShown;
        public string? TextureKey;
        public Color LastTint=Color.white;
        public float LastSize;
        public RawImage Icon = null!;
        public Text? Label;
        public FloorBadge? Badge;
        public string MeasuredName="";
        public int MeasuredFont;
        public float MeasuredLimit, MeasuredWidth;
    }
    private static ConfigEntry<bool> showHumans=null!, showPmc=null!, showScav=null!, showBoss=null!, showFollowers=null!, showSanta=null!, showCorpses=null!, showAirdrops=null!, showOther=null!, showExits=null!, showTransits=null!, showEnemyHeading=null!, showMarkerNames=null!;
    private static ConfigEntry<KeyCode> enemyHeadingKey=null!;
    private static ConfigEntry<float> markerRefresh=null!;
    private static readonly List<MarkerSlot> miniActors=new(), fullActors=new();
    private static readonly Dictionary<int,MarkerSample> corpseCache=new();
    private static readonly Dictionary<int,string> actorIdentities=new();
    private static readonly List<MarkerSample> actorSamples=new(), exitSamples=new();
    private static readonly HashSet<int> seenActors=new();
    private static readonly HashSet<string> loggedExitKeys=new(StringComparer.OrdinalIgnoreCase);
    private static float nextActorScan, nextExitScan;
    private static bool actorsFault, exitsFault, markerFault, loggedActors, loggedExits, loggedActorRead;
    private static bool enemyHeading, loggedSanta;
    private static RectTransform? headingButton;
    private static Text? headingLabel;
    private static bool headingClickUsed;
    private const int MaxMarkers=256, MaxRenderMarkers=512;
    private static readonly List<MarkerSample> fullHoveredSamples=new();
    private static readonly Color HumanTint=new(.30f,.78f,1f,1f), PmcTint=new(.92f,.72f,.95f,1f), ScavTint=new(1f,.61f,.20f,1f), BossTint=new(.80f,.40f,1f,1f), FollowerTint=new(.95f,.78f,.40f,1f), CorpseTint=new(.66f,.69f,.73f,1f), OtherTint=new(.95f,.45f,.25f,1f), SantaTint=new(.25f,1f,.72f,1f);

    private static void InitMarkerConfig(ConfigFile cfg)
    {
        showHumans=cfg.Bind("Markers","ShowTeammates",true,"Show other human players in the private cooperative raid.");
        showPmc=cfg.Bind("Markers","ShowAIPMC",true,"AI PMC markers.");
        showScav=cfg.Bind("Markers","ShowScav",true,"Scav AI markers.");
        showBoss=cfg.Bind("Markers","ShowBoss",true,"Known boss role markers.");
        showSanta=cfg.Bind("Markers","ShowSanta",true,"Special Christmas gifter marker (mint dot; not a hostility indicator).");
        showFollowers=cfg.Bind("Markers","ShowBossFollowers",true,"Boss follower role markers.");
        showCorpses=cfg.Bind("Markers","ShowCorpses",true,"Show corpses: last observed death positions in free mode; team-discovered positions under restricted host rules.");
        showAirdrops=cfg.Bind("Markers","ShowAirdrops",true,"Show only landed airdrops discovered within 5m by a living teammate, synchronized by the raid host.");
        showOther=cfg.Bind("Markers","ShowOtherAI",true,"Unclassified AI roles.");
        showExits=cfg.Bind("Markers","ShowExits",true,"Fika extraction points and secret exits.");
        showExitReferences=cfg.Bind("Markers","ShowExitReferences",true,"Include same-side SPT references when unconfirmed by the active raid. Never changes eligibility.");
        showTransits=cfg.Bind("Markers","ShowTransits",true,"Show native scene transfer points (including condition-locked points) and static reference fallback.");
        showEnemyHeading=cfg.Bind("Markers","ShowEnemyHeading",true,"Enemy direction arrows instead of dots. Body/look yaw, not aim or line of sight.");
        showMarkerNames=cfg.Bind("Markers","ShowNamesOnFullMap",true,"Show human/boss/exit/transit names on full map only.");
        enemyHeadingKey=cfg.Bind("Keys","ToggleEnemyHeading",KeyCode.F6,"Toggle enemy direction arrows for this raid; choose another key if occupied.");
        markerRefresh=cfg.Bind("Markers","RefreshSeconds",.15f,"Read interval in seconds (0.10-1.0). UI uses cached world positions.");
    }
    private static void ClearMarkerHud()
    {
        miniActors.Clear(); fullActors.Clear(); fullHoveredSamples.Clear(); ClearFullLabelLayout(); headingButton=null; headingLabel=null; headingClickUsed=false;
    }
    private static void ResetMarkers()
    {
        ResetSceneCache(); ResetReferencePoints(); ResetAutomaticFloor(); actorSamples.Clear(); exitSamples.Clear(); ResetRaidDetails(); ResetBtrStops(); ResetTransitMarkers(); ResetMapPings(); ResetLabyrinthDetails(); ResetSpectatorSelection(); corpseCache.Clear(); actorIdentities.Clear(); ResetCorpseSelection(); seenActors.Clear(); loggedExitKeys.Clear();
        nextActorScan=nextExitScan=0; actorsFault=exitsFault=markerFault=loggedActors=loggedExits=loggedActorRead=false;
        enemyHeading=showEnemyHeading.Value; loggedSanta=false;
    }
    private static bool InMap(Vector3 p) => float.IsFinite(p.x)&&float.IsFinite(p.y)&&float.IsFinite(p.z)&&currentMap!=null&&p.x>=currentMap.MinX-4&&p.x<=currentMap.MaxX+4&&p.z>=currentMap.MinZ-4&&p.z<=currentMap.MaxZ+4;
    private static (MarkerKind,Color) Classify(Player p,string role)
    {
        if(!p.IsAI && !(p is FikaPlayer observed && observed.IsObservedAI)) return (MarkerKind.Human,HumanTint);
        if(role.Equals("gifter",StringComparison.OrdinalIgnoreCase)) return (MarkerKind.Santa,SantaTint);
        if(role.StartsWith("follower",StringComparison.OrdinalIgnoreCase)||role.Equals("sectantWarrior",StringComparison.OrdinalIgnoreCase)||role.Equals("bossBoarSniper",StringComparison.OrdinalIgnoreCase)) return (MarkerKind.Follower,FollowerTint);
        if(role.StartsWith("boss",StringComparison.OrdinalIgnoreCase)||role.Equals("sectantPriest",StringComparison.OrdinalIgnoreCase)||role.Equals("infectedTagilla",StringComparison.OrdinalIgnoreCase)) return (MarkerKind.Boss,BossTint);
        return ClassifyAiRole(role,p.Side.ToString());
    }
    private static void ReadActor(Player other, FikaPlayer me, CoopHandler handler)
    {
        try
        {
            if(other==null || other==me || other.IsYourPlayer) return;
            int id=other.GetInstanceID(); if(!seenActors.Add(id)) return;
            // The Fika dictionary also includes observed remote players. Avoid showing extracted clients.
            if(other is FikaPlayer fp && handler.ExtractedPlayers.Contains(fp.NetId)) { corpseCache.Remove(id); actorIdentities.Remove(id); return; }
            var health=other.HealthController; if(health==null) return;
            Vector3 position=other.Position; if(!InMap(position)) return;
            if(!health.IsAlive)
            {
                if(corpseCache.Count<MaxMarkers && !corpseCache.ContainsKey(id))
                {
                    string identity=ReadCorpseIdentity(other);
                    if(identity.StartsWith("尸体所属：身份未知",StringComparison.Ordinal)&&actorIdentities.TryGetValue(id,out var known))identity=known;
                    corpseCache[id]=new(position,float.NaN,MarkerKind.Corpse,"",CorpseTint,FloorAt(position),identity,CorpseId:id);
                }
                return;
            }
            corpseCache.Remove(id);
            string role=other.Profile.Info.Settings.Role.ToString();
            var (kind,tint)=Classify(other,role);
            if(!actorIdentities.ContainsKey(id)&&actorIdentities.Count<MaxMarkers*4)actorIdentities[id]=ReadCorpseIdentity(other);
            if(kind==MarkerKind.Santa && !loggedSanta) { loggedSanta=true; log.LogInfo("DynamicMaps: Santa role verified: "+role); }
            if(!RulesAllowEnemies&&kind!=MarkerKind.Human)return;
            float yaw=other.Rotation.x;
            string name=kind==MarkerKind.Human?(other.Profile?.Nickname??"Player"):kind==MarkerKind.Boss?role:kind==MarkerKind.Santa?"圣诞老人 / Santa":"";
            if(name.Length>40) name=name.Substring(0,40);
            string detail=kind==MarkerKind.Human?name+" · 队友（"+other.Side+"）":ActorCategory(kind)+(kind==MarkerKind.Boss?" · "+role:kind==MarkerKind.Other?" · "+role:"");
            if(actorSamples.Count<MaxMarkers) actorSamples.Add(new(position,yaw,kind,name,tint,null,detail,ActorId:id));
        }
        catch(Exception ex) { if(!loggedActorRead) { loggedActorRead=true; log.LogWarning("DynamicMaps: one actor could not be read: "+ex.Message); } }
    }
    private static void ScanActors(CoopHandler handler,FikaPlayer me)
    {
        actorSamples.Clear(); seenActors.Clear();
        if(handler.HumanPlayers!=null)foreach(var teammate in handler.HumanPlayers)ReadActor(teammate,me,handler);
        // AllPlayersEverExisted covers host-local bots; managed Fika registry covers observed clients.
        var world=Singleton<GameWorld>.Instance;
        if(world!=null && world.AllPlayersEverExisted!=null)
        {
            var e=world.AllPlayersEverExisted.GetEnumerator();
            try { while(((Il2CppSystem.Collections.IEnumerator)e).MoveNext()) ReadActor(e.Current,me,handler); }
            finally { ((Il2CppSystem.IDisposable)e)?.Dispose(); }
        }
        if(handler.Players!=null) foreach(var other in handler.Players.Values) ReadActor(other,me,handler);
        if(!loggedActors && seenActors.Count>0) { loggedActors=true; log.LogInfo($"DynamicMaps: actor source verified; read={seenActors.Count}, alive={actorSamples.Count}, corpses={corpseCache.Count}"); }
    }
    private static void ReadNormalExits(CoopGame game,FikaPlayer me,ExitRoute[] routes)
    {
        exitSamples.Clear();
        // Use Fika's already-selected normal exits. Do not call claim/init or alter requirements.
        var controller=game.GameController;
        if(controller==null) return;
        var manager=controller.ExfilManager;
        if(manager==null) return;
        var field=AccessTools.Field(manager.GetType(),"_exfiltrationPoints")??throw new MissingFieldException("FikaExfilManager._exfiltrationPoints");
        var points=field.GetValue(manager) as ExfiltrationPoint[];
        if(points==null) return;
        foreach(var point in points)
        {
            if(point==null) continue;
            var nativePos=point.transform.position;
            string key=point.Settings.Name??point.name??"";
            var route=routes.FirstOrDefault(r=>r.Matches(key));
            if(route==null&&SceneRoutes().Any(r=>r.Matches(key)))continue;
            if(route?.NativeOnly==true&&point.Status.ToString()=="NotPresent")continue;
            var known=currentMap!.Factory?FactoryExitFor(key):null;
            var local=ExitName(key);
            var reference=currentMap.Factory?null:FindExitReference(local.English,nativePos);
            // The trigger origin may be above/below its walkable floor. Keep live X/Z;
            // use the reference coordinate only when the live position is unusable.
            var pos=nativePos;
            Vector3? referencePos=route?.Location??known?.Reference??reference?.Position;
            bool fallback=!InMap(pos)&&referencePos.HasValue&&InMap(referencePos.Value);
            if(fallback) pos=referencePos!.Value;
            else if(route?.Center==true&&point.gameObject.activeInHierarchy){
                try{
                    var col=point.GetComponent<Collider>();
                    if(col!=null&&col.enabled&&col.bounds.size.sqrMagnitude>.01f&&InMap(col.bounds.center)
                       &&HorizontalDistanceSquared(pos,col.bounds.center)<144f)pos=col.bounds.center;
                }catch{ /* keep live position */ }
            }
            bool outside=!InMap(pos);
            // Do not stretch old artwork or pretend an off-map exit is inside it. A labelled
            // edge indicator preserves direction for nearby exits beyond the old bounds.
            if(outside)
            {
                if(!IsFinite(pos))continue;
                var edge=new Vector3(Math.Clamp(pos.x,currentMap.MinX,currentMap.MaxX),pos.y,Math.Clamp(pos.z,currentMap.MinZ,currentMap.MaxZ));
                if(HorizontalDistanceSquared(pos,edge)>150f*150f){if(loggedExitKeys.Add(key))log.LogWarning($"DynamicMaps: exit skipped: {key}; native=({nativePos.x:F2},{nativePos.y:F2},{nativePos.z:F2}) too far outside artwork");continue;}
                pos=edge;
            }
            string status=point.Status.ToString();
            Color tint=status=="RegularMode"?new(.35f,.90f,.55f,1f):status=="NotPresent"?new(.52f,.55f,.58f,1f):new(1f,.78f,.28f,1f);
            string state=status switch {"RegularMode"=>"常规", "NotPresent"=>"未开放", "Countdown"=>"撤离倒计时", "UncompleteRequirements"=>"条件未满足", _=>status};
            string name=route?.Label??known?.Chinese??(string.IsNullOrWhiteSpace(local.Chinese)?key:local.Chinese);
            int floor=route?.Floor??known?.Floor??FloorAt(referencePos.HasValue&&InMap(referencePos.Value)?referencePos.Value:pos);
            if(loggedExitKeys.Add(key)) log.LogInfo($"DynamicMaps: exit mapped: {key} -> {name}; native=({nativePos.x:F2},{nativePos.y:F2},{nativePos.z:F2}); rawFloor={FloorAt(nativePos)}; displayFloor={floor}; coordinate={(outside?"edge indicator":fallback?"reference":"live")}; floorSource={(known!=null?"factory override":referencePos.HasValue&&InMap(referencePos.Value)?"source name match":"live bounds")}; status={status}");
            string detail=ExitDetails(point,key,name,state,me.Profile?.Id??"");
            mappedExits.Add(key.Trim());
            if(route!=null&&showExitDetails.Value){
                detail+="\n"+route.Group;
                if(route.Hint.Length>0&&(route.Secret||route.Key is "ex_customs_pmc_zb1013" or "ex_interchange_pmc_saferoom" or "E2" or "E1" or "E9_sniper" or "Sniper_exit" or "Nakatani_stairs_free_exit" or "Heli" or "scav_e2" or "Gate m" or "Cellars"))detail+=" · "+route.Hint;
            }
            string timing=ExitTiming(point,game,key,status);
            if(timing.Length>0)detail+="\n"+timing;
            if(outside)detail+="\n图外撤离：图标仅指示方向"+(showTechnicalDetails.Value?$"\n原生坐标：{nativePos.x:F1}, {nativePos.y:F1}, {nativePos.z:F1}":"");
            if(exitSamples.Count<MaxMarkers) exitSamples.Add(new(pos,float.NaN,MarkerKind.Exit,name+" · "+state+(outside?" [图外]":""),tint,floor,detail,null,outside));
        }
        if(!loggedExits) { loggedExits=true; log.LogInfo("DynamicMaps: normal Fika exits read="+exitSamples.Count); }
    }
    private static void RefreshMarkers(CoopHandler handler,FikaPlayer me,CoopGame game)
    {
        if(markerFault) return;
        float now=Time.realtimeSinceStartup;
        if(Pressed(enemyHeadingKey)) ToggleHeading();
        if(Pressed(btrStopKey)&&BtrStopMap()!=null)ToggleBtrStops();
        RefreshBtrStops(now);
        RefreshRaidDetails(me,now);
        RefreshTransitMarkers(now);
        if(!actorsFault && now>=nextActorScan)
        {
            nextActorScan=now+Safe(markerRefresh.Value,.15f,.10f,1f);
            var started=PerfStart();
            try { ScanActors(handler,me); } catch(Exception ex) { actorsFault=true; actorSamples.Clear(); corpseCache.Clear(); log.LogWarning("DynamicMaps: actor markers disabled for this raid: "+ex.Message); }
            finally{RecordMapWork(PerfPart.Actors,started);}
        }
        if(showExits.Value&&now>=nextExitScan&&TryClaimDetailWork())
        {
            nextExitScan=now+1f;
            var started=PerfStart();
            try { ScanExits(game,me); } catch(Exception ex) { if(!exitsFault)log.LogWarning("DynamicMaps: exit markers incomplete: "+ex.Message); exitsFault=true; }
            finally{RecordMapWork(PerfPart.Exits,started);}
        }
        RefreshLabyrinthDetails(game,me,now);
    }
    private static bool ShowKind(MarkerKind k) => k switch {MarkerKind.Human=>showHumans.Value, MarkerKind.Pmc or MarkerKind.Bear or MarkerKind.Usec=>showPmc.Value, MarkerKind.Scav=>showScav.Value, MarkerKind.Boss=>showBoss.Value, MarkerKind.Follower=>showFollowers.Value, MarkerKind.Santa=>showSanta.Value, MarkerKind.Corpse=>showCorpses.Value, MarkerKind.Other or MarkerKind.Raider or MarkerKind.Russian or MarkerKind.Civilian or MarkerKind.Rogue or MarkerKind.BlackDivision or MarkerKind.Infected=>showOther.Value, MarkerKind.Exit=>showExits.Value,MarkerKind.Transit=>showTransits.Value,MarkerKind.Switch=>showSwitches.Value,MarkerKind.Quest=>showQuests.Value,MarkerKind.Btr=>showBtr.Value,MarkerKind.BtrStop=>showBtrStops.Value,MarkerKind.MinePoint=>showHazards.Value,MarkerKind.Ping=>showMapPings.Value,MarkerKind.LabyrinthTrap=>showLabyrinthTraps.Value,MarkerKind.LabyrinthDoor=>showDoors.Value,MarkerKind.KeySpawn=>showKeySpawns.Value,MarkerKind.SpecialSpawn=>showSpecialSpawns.Value,MarkerKind.EasterEgg=>showEasterEggs.Value,MarkerKind.BuriedBarrel=>showBuriedBarrels.Value,MarkerKind.BuriedCrate=>showBuriedCrates.Value,MarkerKind.Airdrop=>showAirdrops.Value,_=>false};
    private static MarkerSlot NewSlot(Transform parent,bool full)
    {
        var go=RectObject("Dynamic marker",parent); var slot=new MarkerSlot {Root=Center(go)};
        if(full)
        {
            slot.AreaImage=Raw("Quest area bounds",go.transform,Texture2D.whiteTexture,new Color(0,0,0,0),out var area);
            slot.AreaRect=area;area.gameObject.SetActive(false);
        }
        slot.Icon=Raw("Icon",go.transform,GetTexture("dot"),Color.white,out var r); slot.IconRect=r;
        if(full&&uiFont!=null)
        {
            slot.Label=Label("Marker name",go.transform,13,out _); slot.Label.supportRichText=false;
            // Thin dark outline for light satellite terrain; optional, never disable markers if unavailable.
            try { var outline=slot.Label.gameObject.AddComponent<UnityEngine.UI.Outline>();
                outline.effectColor=new Color(0,0,0,.95f); outline.effectDistance=new Vector2(1,-1); outline.useGraphicAlpha=true;
            } catch(Exception ex) { log.LogDebug("DynamicMaps: optional label outline: "+ex.Message); }
        }
        return slot;
    }
    private static void RenderMarkers(List<MarkerSlot> pool,RectTransform parent,int floor,int actualFloor,float scale,float mapRotation,bool full,Vector2 playerPos,float viewWidth)
    {
        if(full){fullHoveredSamples.Clear();ClearFullLabelLayout();}
        else miniActorPositions.Clear();
        if(markerFault){if(full)HideLandmarkSlots();return;}
        try
        {
            int n=0; float factor=Math.Max(.25f,Screen.height/1080f);
            var samples=TutorialSessionActive?CurrentMapPings():CurrentMapPings().Concat(VisibleAirdropSamples()).Concat(exitSamples).Concat(labyrinthSecretSamples).Concat(labyrinthDoorSamples).Concat(labyrinthTrapSamples).Concat(btrSamples).Concat(btrStopSamples).Concat(ReferenceMinePoints()).Concat(VisibleTransitSamples()).Concat(transitUnlockSamples).Concat(questSamples).Concat(switchSamples).Concat(actorSamples).Concat(VisibleCorpseSamples()).Concat(ReferenceSamples());
            float miniRadiusSquared=viewWidth*.78f;miniRadiusSquared*=miniRadiusSquared;
            foreach(var sample in samples)
            {
                if(n>=MaxRenderMarkers)break;
                // Reject clipped markers before floor resolution and legend/rule checks.
                if(!full&&sample.OutsideArtwork)continue;
                var position=Project(sample.Position.x,sample.Position.z);
                if(!full&&(position-playerPos).sqrMagnitude>miniRadiusSquared)continue;
                if(!SampleVisible(sample))continue;
                if(sample.SharedDiscovered&&!InMap(sample.Position))continue;
                int targetFloor=sample.FloorOverride??FloorAt(sample.Position);
                if(!ShowMarkerFloor(targetFloor,floor))continue;
                bool otherViewFloor=targetFloor!=floor;
                if(full&&fullPanel!=null&&!Hit(fullPan+position*scale,Vector2.zero,fullPanel.sizeDelta+new Vector2(100*factor,100*factor)))continue;
                if(n==pool.Count) pool.Add(NewSlot(parent,full));
                var slot=pool[n++]; if(!slot.Root.gameObject.activeSelf) slot.Root.gameObject.SetActive(true);
                slot.Root.anchoredPosition=position*scale;
                if(full)fullHoveredSamples.Add(sample);else miniActorPositions.Add(position*scale);
                bool showArea=!otherViewFloor&&sample.Area.HasValue&&(full&&sample.Kind==MarkerKind.Quest&&showQuestAreas.Value);
                if(showArea!=slot.AreaShown){slot.AreaRect.gameObject.SetActive(showArea);slot.AreaShown=showArea;}
                if(showArea){Vector2 a=sample.Area!.Value;slot.AreaRect.sizeDelta=(currentMap!.Rotation is 90 or 270?new Vector2(a.y,a.x):a)*scale;slot.AreaImage.color=new Color(sample.Tint.r,sample.Tint.g,sample.Tint.b,.18f);}
                bool arrow=float.IsFinite(sample.Yaw)&&(sample.Kind==MarkerKind.Human||(enemyHeading&&IsActorDirectionKind(sample.Kind)));
                string texture=arrow?"arrow":sample.Kind switch {MarkerKind.Corpse=>"dead",MarkerKind.Exit=>"exit",MarkerKind.Transit=>"transit",MarkerKind.Switch=>"switch",MarkerKind.Quest=>"quest",MarkerKind.Btr=>"btr",MarkerKind.BtrStop=>"btrstop",MarkerKind.MinePoint=>"minepoint",MarkerKind.LabyrinthTrap=>"trap",MarkerKind.LabyrinthDoor=>"lock",MarkerKind.Ping=>"pin",MarkerKind.KeySpawn=>"keyspawn",MarkerKind.SpecialSpawn=>"specialspawn",MarkerKind.EasterEgg=>"easteregg",MarkerKind.BuriedBarrel=>"buriedbarrel",MarkerKind.BuriedCrate=>"buriedcrate",MarkerKind.Airdrop=>"airdrop",_=>"dot"};
                if(slot.TextureKey!=texture){slot.Icon.texture=GetTexture(texture);slot.TextureKey=texture;}
                if(slot.LastTint!=sample.Tint){slot.Icon.color=sample.Tint;slot.LastTint=sample.Tint;}
                float px=(sample.Kind==MarkerKind.Btr?28:sample.Kind==MarkerKind.Boss?20:sample.Kind is MarkerKind.Exit or MarkerKind.Transit or MarkerKind.Switch or MarkerKind.Quest or MarkerKind.Ping or MarkerKind.BtrStop or MarkerKind.MinePoint or MarkerKind.LabyrinthTrap or MarkerKind.LabyrinthDoor or MarkerKind.Airdrop?19:15)*factor*(full?1.12f:1f);
                if(IsReferenceKind(sample.Kind))px=15f*factor;
                if(otherViewFloor)px*=OtherFloorScale;
                if(slot.LastSize!=px){slot.IconRect.sizeDelta=new Vector2(px,px);slot.LastSize=px;}
                UpdateFloorBadge(ref slot.Badge,slot.Root.transform,targetFloor,floor,actualFloor,px,factor,-mapRotation);
                slot.IconRect.localRotation=Quaternion.Euler(0,0,arrow?MapHeading(sample.Yaw):-mapRotation);
                if(full && fullPanel!=null)
                {
                    Vector2 center=fullPan+position*scale;
                    ReserveMarkerIcon(center,px,factor);
                    ReserveFloorBadge(center,px,factor,slot.Badge);
                    if((!otherViewFloor || sample.Kind is MarkerKind.Exit or MarkerKind.Transit) && slot.Label!=null && sample.Kind!=MarkerKind.Ping && showMarkerNames.Value && sample.Name.Length>0 && Hit(center,Vector2.zero,fullPanel.sizeDelta))
                        QueueFullLabel(slot,sample,center,px,n,factor,actualFloor);
                    else if(slot.Label!=null && slot.Label.gameObject.activeSelf)slot.Label.gameObject.SetActive(false);
                }
                else if(slot.Label!=null && slot.Label.gameObject.activeSelf)slot.Label.gameObject.SetActive(false);
            }
            if(full && fullPanel!=null){ PlaceFullLabels(factor); PlaceLandmarks(floor,scale,factor); }
            for(int i=n;i<pool.Count;i++) if(pool[i].Root.gameObject.activeSelf) pool[i].Root.gameObject.SetActive(false);
        }
        catch(Exception ex) { if(full)HideLandmarkSlots(); markerFault=true; fullHoveredSamples.Clear(); foreach(var slot in miniActors.Concat(fullActors)) if(slot.Root!=null) slot.Root.gameObject.SetActive(false); log.LogWarning("DynamicMaps: dynamic marker rendering disabled; base map retained: "+ex.Message); }
    }
    private static void ToggleHeading() { enemyHeading=!enemyHeading; log.LogInfo("DynamicMaps: enemy heading="+enemyHeading); }
    private static void CreateHeadingButton()
    {
        if(uiFont==null) return;
        var go=RectObject("Enemy direction toggle",fullView!.transform); headingButton=Center(go);
        Raw("Toggle background",go.transform,Texture2D.whiteTexture,new Color(.08f,.11f,.13f,.95f),out var r);
        r.anchorMin=Vector2.zero;r.anchorMax=Vector2.one;r.offsetMin=r.offsetMax=Vector2.zero;
        headingLabel=Label("Toggle label",go.transform,16,out var labelRect); if(uiEnglish){headingLabel.resizeTextForBestFit=true;headingLabel.resizeTextMinSize=8;headingLabel.resizeTextMaxSize=16;headingLabel.horizontalOverflow=HorizontalWrapMode.Wrap;headingLabel.verticalOverflow=VerticalWrapMode.Truncate;} labelRect.anchorMin=Vector2.zero;labelRect.anchorMax=Vector2.one;labelRect.offsetMin=labelRect.offsetMax=Vector2.zero;
    }
    private static void UpdateHeadingButton()
    {
        if(headingButton==null||headingLabel==null||fullPanel==null) return;
        float f=Math.Max(.25f,Screen.height/1080f);
        headingButton.sizeDelta=new Vector2(Math.Min(178*f,fullPanel.sizeDelta.x*.45f),36*f);
        headingButton.anchoredPosition=new Vector2(-fullPanel.sizeDelta.x*.5f+headingButton.sizeDelta.x*.5f+10*f,fullPanel.sizeDelta.y*.5f-headingButton.sizeDelta.y*.5f-10*f);
        headingLabel.fontSize=Math.Max(11,Mathf.RoundToInt(15*f));
        headingClickUsed=cursorReady&&Hit(MouseCentered(),headingButton.anchoredPosition,headingButton.sizeDelta);
        if(headingClickUsed&&Input.GetMouseButtonDown(0)) ToggleHeading();
        headingLabel.text=Ui(enemyHeading?"敌人朝向：开":"敌人朝向：关");
        headingLabel.color=enemyHeading?new Color(1,.82f,.26f,1):Color.white;
    }
}
