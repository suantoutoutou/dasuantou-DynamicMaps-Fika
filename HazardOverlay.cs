using System.Security.Cryptography;
using System.Text.Json;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.UI;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    private static ConfigEntry<bool> showHazards=null!;
    private static RawImage? miniHazard,fullHazard;
    private static readonly HashSet<string> staticHazardTypes=new(StringComparer.OrdinalIgnoreCase);
    private static void InitHazardConfig(ConfigFile cfg)
    {
        showHazards=cfg.Bind("Markers","ShowHazards",true,"Ground overlay: gold = boundary, blue-grey = fence, red = mine, amber = sniper. Reference only.");
        // 0.7.7 deliberately ignores the obsolete NativeHazardBounds setting.
    }
    private static void ClearHazardHud(){miniHazard=fullHazard=null;staticHazardTypes.Clear();}
    private static void CreateHazardHud()
    {
        var pack=currentMap;
        // An in-place update may leave a valid older overlay on disk.
        if(pack==null||!pack.AllowsHazardOverlay)return;
        // The overlay is already projected into the selected scan bounds.
        
        try {
            string rel=Path.Combine("HazardOverlays",pack.Id),dir=Path.Combine(assets,rel),manifest=Path.Combine(dir,"manifest.json"),file=Path.Combine(dir,"overlay.png");
            if(!File.Exists(manifest)||!File.Exists(file)){return;}
            using var doc=JsonDocument.Parse(File.ReadAllText(manifest));var j=doc.RootElement;
            var bounds=j.GetProperty("bounds");var min=Horizontal(bounds.GetProperty("Min"));var max=Horizontal(bounds.GetProperty("Max"));
            if(j.GetProperty("schema").GetInt32()!=1||j.GetProperty("pack").GetString()!=pack.Id||j.GetProperty("rotation").GetSingle()!=pack.Rotation||min!=(pack.MinX,pack.MinZ)||max!=(pack.MaxX,pack.MaxZ))throw new InvalidDataException("Hazard calibration differs from selected pack");
            var verified=File.ReadAllBytes(file);
            if(!Convert.ToHexString(SHA256.HashData(verified)).Equals(j.GetProperty("sha256").GetString(),StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Hazard overlay checksum mismatch");
            ValidateAtlasCanvas(pack,file);var tex=GetTextureBytes(Path.Combine(rel,"overlay"),verified);
            miniHazard=Raw("Reference hazards",mapRect!.transform,tex,Color.white,out var m);
            fullHazard=Raw("Reference hazards",fullMapRect!.transform,tex,Color.white,out var f);
            foreach(var r in new[]{m,f}){r.anchorMin=Vector2.zero;r.anchorMax=Vector2.one;r.offsetMin=r.offsetMax=Vector2.zero;r.SetAsFirstSibling();}
            foreach(var group in j.GetProperty("groups").EnumerateObject())if(group.Value.GetString() is string value)staticHazardTypes.Add(value);
            if(j.TryGetProperty("supplemental",out var supplemental)&&supplemental.ValueKind==JsonValueKind.Array)foreach(var item in supplemental.EnumerateArray())if(item.TryGetProperty("kind",out var kind)&&kind.GetString() is string k)staticHazardTypes.Add(k);
            string renderer=j.TryGetProperty("renderer",out var rInfo)?rInfo.GetString()??"legacy":"legacy";
            log.LogInfo("DynamicMaps: local reference hazard overlay ready: "+pack.Id+"; renderer="+renderer+"; "+string.Join(",",staticHazardTypes));
        }catch(Exception e){log.LogWarning("DynamicMaps: reference hazard overlay skipped: "+e.Message);}
    }
    private static void UpdateHazardHud(int miniFloor,int fullFloor)
    {
        bool on=showHazards.Value&&currentMap!=null;
        // Local legacy tactical PNGs already contain the original warning shapes.
        // Do not double-paint their alpha with the separate HD overlay.
        bool Show(int level,bool full)=>on&&level==currentMap!.DefaultLevel&&(!currentMap.LegacySimple||AtlasTexture(level,full)!=FloorTexture(level));
        if(miniHazard!=null)miniHazard.gameObject.SetActive(Show(miniFloor,false));
        if(fullHazard!=null)fullHazard.gameObject.SetActive(Show(fullFloor,true));
    }
}
