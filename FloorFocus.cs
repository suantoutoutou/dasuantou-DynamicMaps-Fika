using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.UI;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    private static ConfigEntry<int> floorBackgroundDim=null!,labBasementDim=null!;
    private static RawImage? miniFloorDim,fullFloorDim;
    private static string? shownFocusTexture;
    private static int lastFocusFloor=AutoFloor,lastFocusPercent=-1;
    private static bool lastFocusFull;
    private static readonly HashSet<string> unavailableFocus=new(StringComparer.Ordinal);

    private static void InitFloorFocus(ConfigFile cfg)
    {
        labBasementDim=cfg.Bind("MapEngine","LabBasementDimPercent",80,
            new ConfigDescription("实验室地下层背景压暗百分比。全局压暗为 0 时同时关闭。 / Lab technical floor only. Global 0 disables this too.",
                new AcceptableValueRange<int>(0,90)));
        floorBackgroundDim=cfg.Bind("MapEngine","FloorBackgroundDimPercent",55,
            new ConfigDescription("切换到局部楼层后压暗背景的百分比。0 为关闭。 / Dim the background outside the selected floor on both maps. 0 disables dimming.",
                new AcceptableValueRange<int>(0,90)));
    }

    private static void ClearFloorFocus()
    {
        miniFloorDim=fullFloorDim=null;
        shownFocusTexture=null;
        lastFocusFloor=AutoFloor;
        lastFocusPercent=-1;
        unavailableFocus.Clear();
    }

    private static RawImage AddFloorDim(RectTransform parent)
    {
        var overlay=Raw("Floor background",parent,Texture2D.whiteTexture,Color.clear,out var r);
        r.anchorMin=Vector2.zero;r.anchorMax=Vector2.one;
        r.offsetMin=r.offsetMax=Vector2.zero;
        r.SetAsFirstSibling();
        return overlay;
    }

    private static void UpdateFloorFocus(bool full,int floor)
    {
        int percent=Math.Clamp(floorBackgroundDim.Value,0,90);
        if(percent>0&&floor==-1&&currentMap?.Id=="the_lab_Atlas")
            percent=Math.Clamp(labBasementDim.Value,0,90);
        if(lastFocusFloor==floor&&lastFocusPercent==percent&&lastFocusFull==full)return;
        var previous=lastFocusFull?fullFloorDim:miniFloorDim;
        lastFocusFull=full;lastFocusFloor=floor;lastFocusPercent=percent;
        // The inactive view must not hold a texture eligible for LRU eviction.
        if(previous!=null){
            previous.gameObject.SetActive(false);
            previous.texture=null;
        }
        shownFocusTexture=null;
        var pack=currentMap;
        if(percent==0||pack==null||!pack.Atlas||floor==pack.DefaultLevel)return;
        var level=pack.Levels[FloorIndex(floor)];
        if(level.Level!=floor||level.FocusTexture is not string key||unavailableFocus.Contains(key))return;
        try{
            if(!textures.ContainsKey(key))ValidateAtlasCanvas(pack,TexturePath(key));
            var texture=GetTexture(key);
            var overlay=full?(fullFloorDim??=AddFloorDim(fullMapRect!)):(miniFloorDim??=AddFloorDim(mapRect!));
            overlay.texture=texture;
            overlay.color=new Color(0,0,0,percent/100f);
            overlay.gameObject.SetActive(true);
            shownFocusTexture=key;
        }catch(Exception ex){
            // A broken optional mask must never disable a valid atlas.
            unavailableFocus.Add(key);
            log.LogWarning("DynamicMaps: skipping floor mask "+key+": "+ex.Message);
        }
    }
}
