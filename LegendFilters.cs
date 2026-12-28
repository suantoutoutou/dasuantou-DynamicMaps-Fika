using BepInEx.Configuration;
using UnityEngine;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    // Existing config entries are the master switches. Keep per-faction and per-exit
    // display filters separate so hiding BEAR doesn't hide USEC or affect scanning.
    private static ConfigEntry<string> hiddenLegendKinds=null!;
    private static ConfigFile legendConfig=null!;
    private static readonly HashSet<string> hiddenLegend=new(StringComparer.Ordinal);
    private static void InitLegendFilters(ConfigFile cfg)
    {
        legendConfig=cfg;
        hiddenLegendKinds=cfg.Bind("FullMap","HiddenLegendCategories","","Individual faction and exit visibility overrides; persisted. Empty means show all enabled master categories.");
        hiddenLegend.Clear();foreach(var k in hiddenLegendKinds.Value.Split(','))if(IsIndividualFilter(k.Trim()))hiddenLegend.Add(k.Trim());
    }
    private static ConfigEntry<bool>? LegendMaster(string key)=>key switch
    {
        "human"=>showHumans,"bear" or "usec" or "pmc"=>showPmc,"scav"=>showScav,"boss"=>showBoss,"follower"=>showFollowers,"santa"=>showSanta,
        "raider" or "russian" or "civilian" or "rogue" or "blackdivision" or "infected" or "other"=>showOther,
        "corpse"=>showCorpses,"doors"=>showDoors,"quest"=>showQuests,"switch"=>showSwitches,"exitavailable" or "exitconditional" or "exitclosed"=>showExits,
        "transit"=>showTransits,"btr"=>showBtr,"btrstop"=>showBtrStops,"ping"=>showMapPings,"hazards"=>showHazards,"trap"=>showLabyrinthTraps,
        "crossfloor"=>showCrossFloor,"landmark"=>showLandmarks,"keyspawn"=>showKeySpawns,"specialspawn"=>showSpecialSpawns,"easteregg"=>showEasterEggs,"buriedbarrel"=>showBuriedBarrels,"buriedcrate"=>showBuriedCrates,"airdrop"=>showAirdrops,_=>null
    };
    private static bool IsIndividualFilter(string key)=>key is "bear" or "usec" or "pmc" or "raider" or "russian" or "civilian" or "rogue" or "blackdivision" or "infected" or "other" or "exitavailable" or "exitconditional" or "exitclosed";
    private static bool LegendEnabled(string key)=>!LegendRuleLocked(key)&&(LegendMaster(key)?.Value??true)&&!hiddenLegend.Contains(key);
    private static void ToggleLegendFilter(string key)
    {
        if(LegendRuleLocked(key)||LegendMaster(key) is not ConfigEntry<bool> master)return;
        try
        {
            if(IsIndividualFilter(key))
            {
                if(!master.Value)
                {
                    // If a legacy master was off, enabling one row must not also
                    // reveal every sibling in that group. Preserve their hidden state.
                    string[] siblings=key is "bear" or "usec" or "pmc"?new[]{"bear","usec","pmc"}:
                        key is "exitavailable" or "exitconditional" or "exitclosed"?new[]{"exitavailable","exitconditional","exitclosed"}:
                        new[]{"raider","russian","civilian","rogue","blackdivision","infected","other"};
                    foreach(var sibling in siblings)if(sibling!=key)hiddenLegend.Add(sibling);
                    master.Value=true;hiddenLegend.Remove(key);
                }
                else if(!hiddenLegend.Add(key))hiddenLegend.Remove(key);
                hiddenLegendKinds.Value=string.Join(",",hiddenLegend.OrderBy(x=>x,StringComparer.Ordinal));
            }
            else if(key=="btrstop")ToggleBtrStops();
            else master.Value=!master.Value;
            RefreshLegendVisibility();
            if(key=="easteregg"){eggLastPass=eggLastCount=-1;nextEggRead=0;}
            if(key=="corpse"&&!showCorpses.Value)ResetCorpseSelection();
            log.LogInfo($"DynamicMaps: legend filter {key}={LegendEnabled(key)}");
        }catch(Exception ex){log.LogWarning("DynamicMaps: legend filter setting: "+ex.Message);}
    }
    private enum LegendPreset { AllOn, AllOff, Defaults }
    private static bool ReferenceFilter(string key)=>key is "keyspawn" or "specialspawn" or "easteregg" or "buriedbarrel" or "buriedcrate";
    private static void RefreshLegendVisibility()
    {
        // Re-enable reads promptly, but keep the same shared scene index and its
        // per-frame detail-work arbitration. No forced full hierarchy rebuild.
        nextFullOverlay=nextMiniOverlay=0;
        nextExitScan=nextSwitchRead=nextQuestRead=nextBtrRead=nextBtrStopScan=nextTransitScan=nextUnlockRead=nextLabyrinthRead=nextLabyrinthExit=nextEggRead=0;
        ResetCorpseSelection();ResetSpectatorSelection();fullHoveredSamples.Clear();ClearFullLabelLayout();
    }
    private static void ApplyLegendPreset(LegendPreset preset)
    {
        // Save once, not once per entry. Rule locks remain an independent hard
        // visibility gate; bulk-on may store preferences but cannot reveal enemies.
        bool save=legendConfig.SaveOnConfigSet;
        try
        {
            legendConfig.SaveOnConfigSet=false;
            var seen=new HashSet<ConfigEntry<bool>>();
            foreach(var item in LegendItems())
                if(LegendMaster(item.Filter) is ConfigEntry<bool> master&&seen.Add(master))
                    master.Value=preset==LegendPreset.AllOn||(preset==LegendPreset.Defaults&&!ReferenceFilter(item.Filter));
            hiddenLegend.Clear();hiddenLegendKinds.Value="";
            RefreshLegendVisibility();
            log.LogInfo("DynamicMaps: legend preset="+preset);
        }
        catch(Exception ex){log.LogWarning("DynamicMaps: bulk legend setting: "+ex.Message);}
        finally{legendConfig.SaveOnConfigSet=save;try{if(save)legendConfig.Save();}catch(Exception ex){log.LogWarning("DynamicMaps: bulk legend save: "+ex.Message);}}
    }
    private static bool SampleVisible(MarkerSample sample)
    {
        if(!ShowKind(sample.Kind)||!RulePermitsMarker(sample))return false;
        string key=sample.Kind switch
        {
            MarkerKind.Bear=>"bear",MarkerKind.Usec=>"usec",MarkerKind.Pmc=>"pmc",MarkerKind.Raider=>"raider",MarkerKind.Russian=>"russian",MarkerKind.Civilian=>"civilian",
            MarkerKind.Rogue=>"rogue",MarkerKind.BlackDivision=>"blackdivision",MarkerKind.Infected=>"infected",MarkerKind.Other=>"other",
            // Same native status palette used by ScanExits and Labyrinth secret exit.
            MarkerKind.Exit=>sample.Tint.g>.85f&&sample.Tint.r<.5f?"exitavailable":sample.Tint.r<.7f?"exitclosed":"exitconditional",_=>""
        };
        return key.Length==0||!hiddenLegend.Contains(key);
    }
}
