using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using Fika.Core.Main.Components;
using Fika.Core.Main.GameMode;
using Fika.Core.Main.Utils;
using HarmonyLib;
using UnityEngine;

namespace Suantou.DynamicMaps;

// BasePlugin.AddComponent registers this IL2CPP component on the BepInEx
// manager. One independent late-frame driver owns tutorial rendering; the
// native GameWorld observer below only supplies a short-lived candidate.
public sealed class TutorialHudDriver : MonoBehaviour
{
    public TutorialHudDriver(IntPtr pointer) : base(pointer) { }
    public void LateUpdate() { Plugin.WarmHudFont(); Plugin.TickTutorialHud(); Plugin.ApiLateUpdate(); }
}

public sealed partial class Plugin
{
    private static bool tutorialSession, tutorialFault, tutorialSafetyLatched;
    private static bool TutorialSessionActive => tutorialSession;
    private static bool tutorialDriverSeen;
    private static int tutorialLastUpdateFrame=int.MinValue, tutorialHintFrame=int.MinValue;
    private static GameWorld? tutorialWorldHint;
    private static float tutorialLastSeenAt, tutorialNextProbe, tutorialNextHintProbe, tutorialNextStatus, tutorialNextHudSample;
    private static string tutorialStatus="";
    private static readonly Queue<float> tutorialEntryTimes=new(), tutorialBuildTimes=new();
    private static ConfigEntry<bool> tutorialEnabled=null!;
    private static ConfigEntry<KeyCode> tutorialFullMapKey=null!;
    private const string TutorialLocationId="68236e8153654e8c1200798a";
    private const float TutorialRebuildWindow=5f, TutorialExitGrace=2.5f;
    private const int TutorialRebuildLimit=2;
    private static bool NativeTutorialId(string? id)=>!string.IsNullOrEmpty(id)&&(IsTutorialAlias(id)||id.Equals(TutorialLocationId,StringComparison.OrdinalIgnoreCase));
    private static void InitTutorialConfig(ConfigFile cfg)
    {
        tutorialEnabled=cfg.Bind("Tutorial","Enabled",true,"Experimental local tutorial map only. Disable if its native HUD causes trouble; regular Fika maps are unaffected.");
        tutorialFullMapKey=cfg.Bind("Tutorial","HoldFullMap",KeyCode.K,"Hold to show the tutorial map. M remains the game's tape playback key. Independent of the ordinary raid key.");
    }
    private static KeyCode RaidFullMapKey(bool observing)=>TutorialSessionActive?tutorialFullMapKey.Value:observing?spectatorMapKey.Value:fullMapKey.Value;
    private void InstallTutorialDriver(Harmony harmony)
    {
        try
        {
            AddComponent<TutorialHudDriver>();
            bridge=new Bridge();
            log.LogInfo("DynamicMaps: tutorial LateUpdate driver registered; Enabled="+tutorialEnabled.Value+"; key="+tutorialFullMapKey.Value);
        }
        catch(Exception ex){log.LogWarning("DynamicMaps: tutorial driver registration failed: "+ex);return;}
        try
        {
            // Optional fallback for a native tutorial that is not registered in
            // Singleton<GameWorld>. No reset, texture, render or destroy here.
            var update=AccessTools.DeclaredMethod(typeof(GameWorld),"Update",Type.EmptyTypes)??throw new MissingMethodException("GameWorld.Update");
            harmony.Patch(update,postfix:new HarmonyMethod(typeof(Plugin),nameof(ObserveTutorialWorld)));
            log.LogInfo("DynamicMaps: tutorial native world hint observer installed (read only)");
        }
        catch(Exception ex){log.LogWarning("DynamicMaps: tutorial hint observer unavailable; singleton path retained: "+ex.Message);}
    }
    public static void ObserveTutorialWorld(GameWorld __instance)
    {
        if(!active||!tutorialEnabled.Value||tutorialSafetyLatched||ReferenceEquals(__instance,null))return;
        try
        {
            // Normal established co-op world needs no native tutorial probes.
            if(!FikaBackendUtils.IsTutorial&&!TutorialSessionActive)
            {
                if(owner!=null&&currentMap!=null&&!IsTutorialAlias(activeAlias))return;
                if(Time.realtimeSinceStartup<tutorialNextHintProbe)return;
                tutorialNextHintProbe=Time.realtimeSinceStartup+.25f;
            }
            // Do not retain an ordinary world even if the tutorial flag lingers.
            if(!NativeTutorialId(__instance.LocationId))return;
            tutorialWorldHint=__instance;tutorialHintFrame=Time.frameCount;
        }
        catch { /* Driver reports readiness; no hot-path log spam. */ }
    }
    private static bool TryTutorialWork(Queue<float> times,float now)
    {
        while(times.Count>0&&now-times.Peek()>=TutorialRebuildWindow)times.Dequeue();
        if(times.Count>=TutorialRebuildLimit)return false;
        times.Enqueue(now);return true;
    }
    private static void ReportTutorial(string state,string details,float now)
    {
        // A stable state is logged once. Rapid changes are coalesced; never log
        // each frame or each candidate world callback.
        if(tutorialStatus==state||now<tutorialNextStatus)return;
        tutorialStatus=state;tutorialNextStatus=now+.75f;
        log.LogInfo("DynamicMaps: tutorial status="+state+"; "+details);
    }
    private static void DisableTutorialHud(string reason,bool circuitBreaker)
    {
        if(tutorialFault&&(!circuitBreaker||tutorialSafetyLatched))return;
        tutorialFault=true;
        if(circuitBreaker)tutorialSafetyLatched=true;
        try{ClearHud();currentMap=null;}
        catch(Exception ex){log.LogWarning("DynamicMaps: tutorial fault cleanup: "+ex.Message);}
        log.LogWarning("DynamicMaps: tutorial HUD disabled; "+reason+(circuitBreaker?"; rebuild protection latched until game restart":""));
    }
    private static bool AllowTutorialHudBuild()
    {
        if(tutorialFault||tutorialSafetyLatched)return false;
        if(TryTutorialWork(tutorialBuildTimes,Time.realtimeSinceStartup))return true;
        DisableTutorialHud("third HUD creation within 5 seconds",true);return false;
    }
    // No Unity overloaded equality or GetInstanceID is used to own a tutorial
    // session. The exact world alias and a live MainPlayer establish readiness;
    // a short gap during native initialization cannot retire the session.
    private static bool ReadTutorialCandidate(GameWorld? world,out Player? p,out string location)
    {
        p=null;location="";
        if(ReferenceEquals(world,null))return false;
        try
        {
            location=world!.LocationId??"";
            if(!NativeTutorialId(location))
            {
                // Only fall back to the player's alias if no world ID exists.
                if(!string.IsNullOrWhiteSpace(location))return false;
                var candidate=world.MainPlayer;
                if(ReferenceEquals(candidate,null)||!NativeTutorialId(candidate!.Location))return false;
                location=candidate.Location;p=candidate;
            }
            else p=world.MainPlayer;
            if(!ReferenceEquals(p,null)&&p!.IsAI)p=null;
            return true;
        }
        catch { p=null;return NativeTutorialId(location); }
    }
    internal static void TickTutorialHud()
    {
        if(!active)return;
        float now=Time.realtimeSinceStartup;
        int frame=Time.frameCount;
        if(tutorialLastUpdateFrame==frame)return;
        tutorialLastUpdateFrame=frame;
        if(!tutorialDriverSeen){tutorialDriverSeen=true;log.LogInfo("DynamicMaps: tutorial LateUpdate driver alive");}
        try
        {
            bool flag=FikaBackendUtils.IsTutorial;
            long hintAge=(long)frame-tutorialHintFrame;
            bool recentHint=!ReferenceEquals(tutorialWorldHint,null)&&hintAge>=0&&hintAge<=2;
            if(!TutorialSessionActive&&!flag&&!recentHint)return;
            if(!TutorialSessionActive&&now<tutorialNextProbe)return;
            if(!TutorialSessionActive)tutorialNextProbe=now+.25f;
            if(!tutorialEnabled.Value)
            {
                if(TutorialSessionActive&&root!=null&&root.activeSelf)Hide();
                ReportTutorial("disabled-config","[Tutorial] Enabled=false",now);
                // A disabled session still needs to be retired when leaving.
                if(!TutorialSessionActive)return;
            }
            Player? p=null;string location="";bool matched=false;
            try
            {
                if(Singleton<GameWorld>.Instantiated)
                    matched=ReadTutorialCandidate(Singleton<GameWorld>.Instance,out p,out location);
            }
            catch { /* Optional recent native world hint below. */ }
            if((!matched||ReferenceEquals(p,null))&&recentHint)
            {
                if(ReadTutorialCandidate(tutorialWorldHint,out var hintedPlayer,out var hintedLocation))
                { matched=true;p=hintedPlayer;location=hintedLocation; }
            }
            if(!matched)
            {
                if(TutorialSessionActive)
                {
                    if(root!=null&&root.activeSelf)Hide();
                    if(now-tutorialLastSeenAt>=TutorialExitGrace)FinishTutorialSession("native tutorial no longer present");
                }
                else if(flag)ReportTutorial("waiting-world","Fika tutorial flag true; no exact Sandbox_start world yet",now);
                return;
            }
            tutorialLastSeenAt=now;
            if(!tutorialEnabled.Value)return;
            if(tutorialSafetyLatched){ReportTutorial("safety-latched","restart game to retry tutorial HUD",now);return;}
            if(ReferenceEquals(p,null))
            { if(TutorialSessionActive&&root!=null&&root.activeSelf)Hide();ReportTutorial("waiting-player","world="+location+"; MainPlayer not ready",now);return; }
            if(!TutorialSessionActive)
            {
                tutorialSession=true;tutorialFault=false;
                if(!TryTutorialWork(tutorialEntryTimes,now)){DisableTutorialHud("third tutorial entry within 5 seconds",true);return;}
                ResetRaid(null);
                log.LogInfo("DynamicMaps: tutorial native HUD entered; driver=LateUpdate; world="+location+"; player location="+p!.Location+"; pack present="+mapPacks.ContainsKey("Sandbox_start"));
                log.LogInfo("DynamicMaps: tutorial native local player ready; position="+p.Position+"; full map key="+tutorialFullMapKey.Value);
            }
            if(tutorialFault)return;
            if(!mapPacks.ContainsKey("Sandbox_start"))
            { ReportTutorial("missing-pack","install dedicated tutorial_Atlas under Assets/AtlasMaps, then restart game",now);return; }
            if(!enabled.Value||p!.HealthController==null||!p.HealthController.IsAlive||faulted)
            { if(root!=null&&root.activeSelf)Hide();ReportTutorial("waiting-health","General.Enabled="+enabled.Value+"; native player not alive/ready or HUD faulted",now);return; }
            EnsureRaidUiLanguage();
            if(SuppressHudForNativeUi(p,false)){ReportTutorial("native-ui-hidden:"+hudBlockReason,"reason="+hudBlockReason,now);return;}
            long started=System.Diagnostics.Stopwatch.GetTimestamp();BeginMapPerfFrame();
            try{RenderRaidHud(p,"Sandbox_start",null,null,null,started);}
            finally{FinishMapPerfFrame(started);}
            if(tutorialFault||now<tutorialNextHudSample)return;
            tutorialNextHudSample=now+.5f; // sample native visibility twice per second, not per frame
            if(root!=null&&root.activeInHierarchy)
            {
                if(miniView!=null&&miniView.activeInHierarchy)ReportTutorial("minimap-visible","root active; F9visible="+visible+"; loadedFloor="+shownFloor+"; texture="+(mapImage!=null&&mapImage.texture!=null),now);
                else if(fullView!=null&&fullView.activeInHierarchy)ReportTutorial("fullmap-visible","key="+tutorialFullMapKey.Value,now);
                else ReportTutorial("no-active-view","root active but both map panels hidden",now);
            }
            else ReportTutorial("map-hidden","F9visible="+visible+"; withinBounds="+InMap(p.Position)+"; position="+p.Position,now);
        }
        catch(Exception ex)
        {
            if(TutorialSessionActive)DisableTutorialHud("native render error: "+ex,false);
            else ReportTutorial("probe-error",ex.GetType().Name+": "+ex.Message,now);
        }
    }
    private static void FinishTutorialSession(string reason)
    {
        if(!TutorialSessionActive)return;
        tutorialSession=false;tutorialWorldHint=null;tutorialHintFrame=int.MinValue;
        try{ClearHud();currentMap=null;ResetMarkers();ResetHudVisibility();}
        catch(Exception ex){log.LogWarning("DynamicMaps: tutorial cleanup: "+ex.Message);}
        finally{currentMap=null;tutorialFault=false;owner=null;}
        tutorialStatus="";tutorialNextProbe=tutorialNextHudSample=0;
        log.LogInfo("DynamicMaps: tutorial native HUD exited; "+reason);
        // Keep rolling budgets and any safety latch across native world changes.
    }
    private static bool CanResumeCoopAfterTutorial(CoopHandler handler)
    {
        if(!TutorialSessionActive&&!FikaBackendUtils.IsTutorial)return true;
        try
        {
            if(handler.LocalGameInstance is not CoopGame game||game.Status!=GameStatus.Started)return false;
            var p=handler.MyPlayer;
            var world=Singleton<GameWorld>.Instance;
            if(p==null||!p.IsYourPlayer||p.IsAI||string.IsNullOrEmpty(p.Location)||NativeTutorialId(p.Location)||world==null)return false;
            var worldId=world.LocationId;
            if(string.IsNullOrEmpty(worldId)||NativeTutorialId(worldId))return false;
            if(TutorialSessionActive)FinishTutorialSession("started ordinary co-op world");
            return true;
        }
        catch{return false;}
    }
}
