using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using EFT.Vehicle;
using UnityEngine;
using UnityEngine.UI;
using UObject=UnityEngine.Object;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    // Names and stop IDs: uploaded SPT 5.0 database/locales/global/ch.json,
    // Trading/Dialog/PlayerTaxi/<map>/pN/Name. IDs also cross-checked against
    // globals.config.BTRSettings.MapsConfigs route pathPoints (exclude enter/exit-only IDs).
    // Coordinates are never inferred from names or fabricated from a route.
    private static readonly Dictionary<string,string[]> BtrStopNames=new(StringComparer.OrdinalIgnoreCase)
    {
        ["Woods"]=["Scav地堡","沉陷的村庄","路口","锯木厂","USEC检查站","Emercom营地","旧锯木厂","列车停放处"],
        ["TarkovStreets"]=["Rodina影院","电车","市中心","倒塌的吊车","废弃Scav检查站","Pinewood酒店"],
        ["Lighthouse"]=["北部检查站","污水厂 1 号厂房","污水厂 2 号厂房","村庄路口","建筑工地","UN 检查站","通往灯塔的路","南部大路"]
    };
    private static ConfigEntry<bool> showBtrStops=null!;
    private static ConfigEntry<KeyCode> btrStopKey=null!;
    private static readonly List<MarkerSample> btrStopSamples=new();
    private static readonly Color BtrStopTint=new(.72f,1f,.38f,1f);
    private static RectTransform? btrStopButton;
    private static Text? btrStopButtonText;
    private static float nextBtrStopScan;
    private static int lastBtrStopCount=-1;
    private static bool loggedBtrStopError;
    private static void InitBtrStopConfig(ConfigFile cfg)
    {
        showBtrStops=cfg.Bind("Markers","ShowBTRStops",true,"Show named native BTR path destinations on both maps; independent of the live BTR icon.");
        btrStopKey=cfg.Bind("Keys","ToggleBTRStops",KeyCode.F7,"Toggle BTR stop markers. Choose None or another key if it conflicts with another mod.");
    }
    private static string[]? BtrStopMap()
    {
        if(currentMap==null)return null;
        foreach(var alias in currentMap.Aliases)if(BtrStopNames.TryGetValue(alias,out var names))return names;
        return null;
    }
    private static void ResetBtrStops(){btrStopSamples.Clear();nextBtrStopScan=0;lastBtrStopCount=-1;loggedBtrStopError=false;}
    private static void ToggleBtrStops()
    {
        try{showBtrStops.Value=!showBtrStops.Value;nextBtrStopScan=0;log.LogInfo("DynamicMaps: BTR stops="+showBtrStops.Value);}catch(Exception e){log.LogWarning("DynamicMaps: BTR stops setting: "+e.Message);}
    }
    private static void RefreshBtrStops(float now)
    {
        var names=BtrStopMap();if(names==null||!showBtrStops.Value||now<nextBtrStopScan||!TryClaimDetailWork())return;
        nextBtrStopScan=now+20f;var workStarted=PerfStart();
        try
        {
            var stops=new Dictionary<string,MarkerSample>(StringComparer.OrdinalIgnoreCase);
            void ReadStop(PathDestination d)
            {
                if(d==null)return;
                string id=d.id??"";
                if(id.Length<2||char.ToLowerInvariant(id[0])!='p'||!int.TryParse(id[1..],out int n)||n<1||n>names.Length)return;
                Vector3 pos=d.transform.position;if(!InMap(pos)||stops.ContainsKey(id))return;
                string name=names[n-1];
                stops.Add(id,new(pos,float.NaN,MarkerKind.BtrStop,name,BtrStopTint,currentMap!.DefaultLevel,"BTR 停靠站 · "+name+"\n游戏场景站点；不保证本局车辆一定停靠"));
            }
            // Direct accessors verified in the uploaded Assembly-CSharp.dll: controller.MapPathsConfiguration,
            // MapPathConfig.PathDestinations (Il2Cpp List<PathDestination>), PathPartBase.id.
            try
            {
                var config=Singleton<GameWorld>.Instance?.BtrController?.MapPathsConfiguration;
                if(config!=null&&config.PathDestinations!=null)
                {
                    var list=config.PathDestinations;
                    for(int i=0;i<list.Count;i++)ReadStop(list[i]);
                }
            }
            catch(Exception ex){if(!loggedBtrStopError){loggedBtrStopError=true;log.LogWarning("DynamicMaps: BTR config not ready; trying scene components: "+ex.Message);}}
            // Remote clients may not yet have a controller config. Only use live scene components.
            if(stops.Count<names.Length)
            {
                foreach(var d in SceneObjects<PathDestination>())if(d!=null&&d.gameObject.activeInHierarchy)ReadStop(d);
            }
            btrStopSamples.Clear();btrStopSamples.AddRange(stops.Values);
            if(lastBtrStopCount!=stops.Count){lastBtrStopCount=stops.Count;log.LogInfo($"DynamicMaps: BTR stops scene={stops.Count}/{names.Length}; map={currentMap!.Id}");}
            nextBtrStopScan=now+(stops.Count==names.Length?120f:5f);
        }
        catch(Exception ex)
        {
            if(!loggedBtrStopError){loggedBtrStopError=true;log.LogWarning("DynamicMaps: BTR station source unavailable; no guessed coordinates: "+ex.Message);}
        }
        finally{RecordMapWork(PerfPart.BtrStops,workStarted);}
    }
    private static void ClearBtrStopHud(){btrStopButton=null;btrStopButtonText=null;}
    private static void CreateBtrStopHud()
    {
        if(uiFont==null||fullView==null||BtrStopMap()==null)return;
        btrStopButton=CreateStyleButton("BTR stops toggle",out btrStopButtonText);
    }
    private static bool OverBtrStops(Vector2 mouse)=>btrStopButton!=null&&btrStopButton.gameObject.activeSelf&&Hit(mouse,btrStopButton.anchoredPosition,btrStopButton.sizeDelta);
    private static void UpdateBtrStopHud(float f)
    {
        if(btrStopButton==null||btrStopButtonText==null||headingButton==null)return;
        var above=crossFloorButton??headingButton;
        btrStopButton.sizeDelta=above.sizeDelta;btrStopButton.anchoredPosition=above.anchoredPosition-new Vector2(0,above.sizeDelta.y+6*f);
        if(cursorReady&&OverBtrStops(MouseCentered())&&Input.GetMouseButtonDown(0))ToggleBtrStops();
        btrStopButtonText.fontSize=Math.Max(11,Mathf.RoundToInt(15*f));
        btrStopButtonText.text=Ui(showBtrStops.Value?"BTR 站点：开":"BTR 站点：关");
        btrStopButtonText.color=showBtrStops.Value?new Color(1,.82f,.26f,1):Color.white;
    }
}
