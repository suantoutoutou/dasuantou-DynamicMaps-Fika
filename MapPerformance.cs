using BepInEx.Configuration;
using UnityEngine;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    private static ConfigEntry<bool> logMapPerformance=null!;
    private static ConfigEntry<float> slowMapThreshold=null!,miniOverlayHz=null!;
    private static float nextSlowMapLog,nextPerfSummary,nextMiniOverlay;
    private static bool DetailWorkClaimedThisFrame,mapPerfActive;
    private static bool? previousPerfActive;
    private static float lastMiniOverlayScale;
    private static string lastMapScan="";
    private static double lastMapScanMs;
    private static int gcWindow0,gcWindow1,gcWindow2,lastSceneNodes,lastSceneGc0,lastSceneGc1,lastSceneGc2;
    private static int atlasCacheHits,atlasCacheMisses;
    private enum PerfPart { Actors, Exits, Switches, Quests, Btr, BtrStops, Transit, Labrys, Labyrinth, MiniOverlay, FullOverlay, TextureLoad, TextureDecode, SceneCache, ReferencePoints, HudBuild, HudDoors, HudHazards, HudLegend, HudFont, HudInteraction, HudLabels, HudTooltip, HudHeading, HudNavigation, HudAtlas, HudCrossFloor, HudBtrStop, HudLandmark, HudGrid, MapSelection }
    private struct PerfStat
    {
        public int Count;
        public double Total,Max;
        public void Add(double ms){Count++;Total+=ms;Max=Math.Max(Max,ms);}
        public string Text=>Count==0?"-":$"{Count}/{Total/Count:F2}/{Max:F2}";
    }
    private static readonly PerfStat[] perfParts=new PerfStat[Enum.GetValues<PerfPart>().Length];
    private static readonly Dictionary<string,PerfStat> perfScans=new(StringComparer.Ordinal);
    private static PerfStat activeUpdates,idleUpdates,activeFrameDeltas,idleFrameDeltas;
    private static PerfPart slowestPart;
    private static double slowestPartMs;
    private static void InitMapPerf(ConfigFile cfg)
    {
        logMapPerformance=cfg.Bind("Diagnostics","LogMapPerformance",true,"All maps: periodic summaries and rate-limited slow DynamicMaps postfix timings, not total game/GPU frame time.");
        slowMapThreshold=cfg.Bind("Diagnostics","SlowMapUpdateMilliseconds",8f,"Log slow map postfix updates (2-100 ms), at most one per 3 seconds. Summaries include smaller spikes too.");
        miniOverlayHz=cfg.Bind("Performance","MinimapOverlayHz",30f,"Refresh minimap marker/door UI at 15-60 Hz; player camera/map movement stays per-frame. Full map overlay has its own rate.");
    }
    private static void ResetMapPerf()
    {
        nextSlowMapLog=nextPerfSummary=nextMiniOverlay=0;
        previousPerfActive=null;lastMiniOverlayScale=0;
        ClearPerfWindow();BeginMapPerfFrame();
    }
    private static void ClearPerfWindow()
    {
        Array.Clear(perfParts);perfScans.Clear();activeUpdates=default;idleUpdates=default;activeFrameDeltas=default;idleFrameDeltas=default;atlasCacheHits=atlasCacheMisses=0;gcWindow0=GC.CollectionCount(0);gcWindow1=GC.CollectionCount(1);gcWindow2=GC.CollectionCount(2);
    }
    private static void BeginMapPerfFrame()
    {
        DetailWorkClaimedThisFrame=false;mapPerfActive=false;
        lastMapScan="";lastMapScanMs=0;slowestPartMs=0;lastSceneNodes=lastSceneGc0=lastSceneGc1=lastSceneGc2=0;
    }
    // Do not pile multiple slow state rebuilds onto the same frame.
    private static bool TryClaimDetailWork()
    {
        if(DetailWorkClaimedThisFrame)return false;
        DetailWorkClaimedThisFrame=true;return true;
    }
    private static long PerfStart()=>logMapPerformance.Value?System.Diagnostics.Stopwatch.GetTimestamp():0;
    private static void RecordMapWork(PerfPart part,long started)
    {
        if(started==0)return;
        double ms=System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        perfParts[(int)part].Add(ms);
        if(ms>=12 && (int)part>=(int)PerfPart.HudBuild)
            log.LogInfo($"DynamicMaps: startup part={part}; ms={ms:F2}; map={activeAlias}");
        if(ms>slowestPartMs){slowestPart=part;slowestPartMs=ms;}
    }
    private static void RecordMapScan(string name,long started)
    {
        if(started==0||!logMapPerformance.Value)return;
        lastMapScan=name;lastMapScanMs=System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        perfScans.TryGetValue(name,out var s);s.Add(lastMapScanMs);perfScans[name]=s;
    }
    private static bool MiniOverlayDue(float now,bool force,float scale)
    {
        if(!force&&scale==lastMiniOverlayScale&&now<nextMiniOverlay)return false;
        lastMiniOverlayScale=scale;
        nextMiniOverlay=now+1f/Safe(miniOverlayHz.Value,30f,15f,60f);return true;
    }
    private static void FinishMapPerfFrame(long started)
    {
        // Diagnostics must never interfere with native gameplay or cleanup.
        try
        {
            if(currentMap==null||!logMapPerformance.Value)return;
            float now=Time.realtimeSinceStartup;
            double ms=System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if(mapPerfActive)activeUpdates.Add(ms);else idleUpdates.Add(ms);
            // Unity delta describes the preceding frame and includes game work beyond this postfix.
            float delta=Time.unscaledDeltaTime*1000f;
            if(float.IsFinite(delta)&&delta>=0&&previousPerfActive.HasValue)
            {
                if(previousPerfActive.Value)activeFrameDeltas.Add(delta);else idleFrameDeltas.Add(delta);
            }
            bool changed=previousPerfActive!=mapPerfActive;
            if(changed)
            {
                previousPerfActive=mapPerfActive;
                log.LogInfo($"DynamicMaps: perf map={activeAlias}; hud={(mapPerfActive?"active":"idle")}; F9visible={visible}");
            }
            if(nextPerfSummary==0)nextPerfSummary=now+20f;
            if(now>=nextPerfSummary)
            {
                nextPerfSummary=now+20f;
                var parts=new List<string>();
                for(int i=0;i<perfParts.Length;i++)if(perfParts[i].Count>0)parts.Add($"{(PerfPart)i}={perfParts[i].Text}");
                var scans=string.Join(",",perfScans.Select(x=>$"{x.Key}={x.Value.Text}"));
                log.LogInfo($"DynamicMaps: perf map={activeAlias}; summary count/avgMs/maxMs; active={activeUpdates.Text}; idle={idleUpdates.Text}; frameDeltaActive={activeFrameDeltas.Text}; frameDeltaIdle={idleFrameDeltas.Text}; parts=[{string.Join(",",parts)}]; scans=[{scans}]; cachePass={scenePasses}; cacheBuilding={buildingSceneIndex!=null}; cacheNodes={walkNodes}; atlasHits={atlasCacheHits}; atlasMisses={atlasCacheMisses}; managedGc={GC.CollectionCount(0)-gcWindow0}/{GC.CollectionCount(1)-gcWindow1}/{GC.CollectionCount(2)-gcWindow2}");
                ClearPerfWindow();
            }
            if(ms<Safe(slowMapThreshold.Value,8f,2f,100f)||now<nextSlowMapLog)return;
            nextSlowMapLog=now+3f;
            log.LogInfo($"DynamicMaps: perf map={activeAlias}; mapUpdateMs={ms:F2}; hud={(mapPerfActive?"active":"idle")}; sceneScan={(lastMapScan.Length==0?"none":lastMapScan)}; scanMs={lastMapScanMs:F2}; slowestPart={(slowestPartMs>0?slowestPart.ToString():"other")}; partMs={slowestPartMs:F2}; precedingFrameDeltaMs={Time.unscaledDeltaTime*1000f:F2}; sliceNodes={lastSceneNodes}; sliceManagedGc={lastSceneGc0}/{lastSceneGc1}/{lastSceneGc2}");
        }
        catch { }
    }
}
