using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.UI;
using UObject=UnityEngine.Object;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    private static ConfigEntry<bool> enableAtlas=null!,miniDetailed=null!,largeDetailed=null!,allowReferenceAtlas=null!;
    private static readonly Dictionary<string,MapPack> legacyPacks=new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> brokenDetailTextures=new(StringComparer.OrdinalIgnoreCase);
    private static RectTransform? atlasStyleButton,atlasMiniStyleButton;
    private static Text? atlasStyleLabel,atlasMiniStyleLabel;
    private static string? shownMiniTexture,shownLargeTexture;
    private static bool atlasTextureDirty;
    private static ConfigEntry<int> atlasCacheMiB=null!;
    private static readonly Dictionary<string,long> atlasLastUse=new(StringComparer.Ordinal);
    private static long atlasUseClock;
    private const int AtlasCacheCount=4;
    private static bool IsAtlasTextureName(string name)=>name.StartsWith("AtlasMaps"+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    private static void TouchAtlasTexture(string name){if(IsAtlasTextureName(name)){atlasLastUse[name]=++atlasUseClock;atlasTextureDirty=true;}}
    private static void ClearAtlasTextureCache(){atlasLastUse.Clear();atlasUseClock=0;atlasTextureDirty=false;}

    private static void InitAtlasConfig(ConfigFile cfg)
    {
        atlasCacheMiB=cfg.Bind("Performance","AtlasTextureCacheMiB",192,"Approximate RGBA memory budget for up to four current/recent Atlas map textures (64-512 MiB); displayed layers are always protected. Does not include icons or hazard overlays.");
        enableAtlas=cfg.Bind("MapEngine","EnableAtlasPacks",true,"Load validated offline AtlasMaps packs. Restart to apply. False keeps the 0.6.4 map registry.");
        allowReferenceAtlas=cfg.Bind("MapEngine","AllowReferencePreview",true,"Load provisional reference maps for private testing. Set false and restart to retain legacy maps.");
        miniDetailed=cfg.Bind("MapEngine","MinimapDetailed",true,"Prefer detailed artwork on minimap when available; the full-map minimap-style button changes this preference.");
        largeDetailed=cfg.Bind("MapEngine","FullMapDetailed",true,"Prefer detailed artwork on full map when available. The full map style button changes this preference.");
        // Previous releases defaulted to tactical art. Migrate once so old cfg
        // files receive the new detailed-first defaults, then respect user choices.
        var applied=cfg.Bind("MapEngine","DetailedDefaultsApplied073",false,"One-time 0.7.3 detailed-first preference migration. Leave true to preserve subsequent choices.");
        if(!applied.Value)
        {
            try{miniDetailed.Value=true;largeDetailed.Value=true;applied.Value=true;log.LogInfo("DynamicMaps: 0.7.3 detailed-first style defaults applied once");}
            catch(Exception ex){log.LogWarning("DynamicMaps: style default migration: "+ex.Message);}
        }
    }
    private static void ValidateAtlasCanvas(MapPack pack,string path)
    {
        var (w,h)=path.EndsWith(".jpg",StringComparison.OrdinalIgnoreCase)?ScanSize(path):CustomPngSize(path);
        if(w>4096||h>4096)throw new InvalidDataException("Atlas exceeds 4096px texture limit: "+path);
        double aspect=(double)pack.Size.x/pack.Size.y;
        // Same world bounds and rotation, different raster resolution allowed. A small
        // pixel-rounding tolerance is harmless, a stretched or cropped layer is not.
        if(Math.Abs(w/(double)h/aspect-1)>Math.Max(.015,1.5/Math.Min(w,h)))throw new InvalidDataException("Atlas image aspect does not match calibrated world bounds: "+path);
    }
    private static void LoadAtlasPacks()
    {
        brokenDetailTextures.Clear();
        if(!enableAtlas.Value&&mapPacks.Count>0)return;
        string folder=Path.Combine(assets,"AtlasMaps");
        if(!Directory.Exists(folder))return;
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(string dir in Directory.EnumerateDirectories(folder).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase))
        {
            try {
                if(!File.Exists(Path.Combine(dir,"SOURCE.txt")))throw new InvalidDataException("Missing source and calibration record");
                var pack=ReadPack(dir,atlas:true);
                if(pack.ReferencePreview&&!allowReferenceAtlas.Value){log.LogInfo("DynamicMaps: reference preview skipped: "+pack.Id);continue;}
                RequireIndependentTutorial(pack);
                bool factoryAlias=pack.Aliases.Any(a=>a.Equals("factory4_day",StringComparison.OrdinalIgnoreCase)||a.Equals("factory4_night",StringComparison.OrdinalIgnoreCase));
                if(pack.Aliases.Any(a=>string.IsNullOrWhiteSpace(a)||seen.Contains(a))||pack.Aliases.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=pack.Aliases.Length)throw new InvalidDataException("Duplicate atlas alias");
                if(factoryAlias){
                    // Older Factory packs have no static lock list. Keep their fallback and transit overrides.
                    if(pack.Id!="factory_Atlas"||pack.Aliases.Length!=2||
                       !new[]{"factory4_day","factory4_night"}.All(a=>pack.Aliases.Contains(a,StringComparer.OrdinalIgnoreCase))||
                       !pack.Levels.Select(l=>l.Level).SequenceEqual(new[]{-1,0,1,2})||factoryReference==null)
                        throw new InvalidDataException("Expected Factory scan with both aliases and four floors");
                    pack.Factory=true;if(pack.Doors.Length==0)pack.Doors=factoryReference.Doors;if(pack.Transits.Length==0)pack.Transits=factoryReference.Transits;
                    if(pack.ExitReferences.Length==0)pack.ExitReferences=factoryReference.ExitReferences;
                }
                foreach(string a in pack.Aliases){seen.Add(a);mapPacks[a]=pack;}
                log.LogInfo($"DynamicMaps: atlas ready: {pack.Id}; aliases={string.Join(",",pack.Aliases)}; floors={pack.Levels.Length}; detail={pack.Levels.Count(x=>x.DetailTexture!=null)}; referencePreview={pack.ReferencePreview}");
            }catch(Exception ex){log.LogWarning("DynamicMaps: atlas rejected; legacy retained: "+Path.GetFileName(dir)+": "+ex.Message);}
        }
    }
    private static string AtlasTexture(int floor,bool full)
    {
        var pack=currentMap!;var level=pack.Levels[FloorIndex(floor)];
        if(pack.Atlas&&(full?largeDetailed.Value:miniDetailed.Value)&&level.DetailTexture is string alternate&&!brokenDetailTextures.Contains(alternate))return alternate;
        return level.Texture;
    }
    private static Texture2D GetAtlasTexture(int floor,bool full)
    {
        string name=AtlasTexture(floor,full),fallback=FloorTexture(floor);
        atlasTextureDirty=true;
        try{return GetTexture(name);}
        catch(Exception ex)when(name!=fallback){brokenDetailTextures.Add(name);log.LogWarning("DynamicMaps: detail texture failed; using tactical: "+ex.Message);return GetTexture(fallback);}
    }
    private static void TrimAtlasTextures()
    {
        if(currentMap?.Atlas!=true||!atlasTextureDirty)return;
        atlasTextureDirty=false;
        // LRU of recently viewed layers: never destroy either displayed texture.
        // Count and conservative RGBA byte budget bound the additional cache.
        var mini=mapImage==null?null:mapImage.texture;
        var large=fullMapImage==null?null:fullMapImage.texture;
        var entries=textures.Where(x=>IsAtlasTextureName(x.Key)&&x.Value!=null).ToArray();
        long bytes=entries.Sum(x=>(long)x.Value.width*x.Value.height*4);
        long budget=(long)Math.Clamp(atlasCacheMiB.Value,64,512)*1024*1024;int count=entries.Length;
        foreach(var entry in entries.OrderBy(x=>atlasLastUse.TryGetValue(x.Key,out long used)?used:0))
        {
            if(count<=AtlasCacheCount&&bytes<=budget)break;
            if(entry.Value==mini||entry.Value==large||entry.Key==shownFocusTexture)continue;
            bytes-=(long)entry.Value.width*entry.Value.height*4;count--;
            textures.Remove(entry.Key);atlasLastUse.Remove(entry.Key);UObject.Destroy(entry.Value);
        }
    }
    private static bool TryRollbackAtlas(Exception ex)
    {
        var pack=currentMap;if(pack?.Atlas!=true)return false;
        // Disable the entire failed atlas for this client session; next frame selects
        // the untouched legacy registry. Unknown maps stay hidden, never borrow artwork.
        foreach(string alias in pack.Aliases){if(legacyPacks.TryGetValue(alias,out var old))mapPacks[alias]=old;else mapPacks.Remove(alias);}
        log.LogWarning("DynamicMaps: atlas disabled for session; legacy fallback: "+pack.Id+": "+ex);
        try{ClearHud();currentMap=null;ResetMarkers();return true;}catch{return false;}
    }
    private static void ClearAtlasHud(){atlasStyleButton=atlasMiniStyleButton=null;atlasStyleLabel=atlasMiniStyleLabel=null;shownMiniTexture=shownLargeTexture=null;atlasTextureDirty=false;}
    private static void CreateAtlasHud()
    {
        var pack=currentMap;
        if(uiFont==null||fullView==null||pack==null||!pack.Atlas||!pack.Levels.Any(l=>l.DetailTexture!=null))return;
        atlasStyleButton=CreateStyleButton("Atlas full map style",out atlasStyleLabel);
        atlasMiniStyleButton=CreateStyleButton("Atlas minimap style",out atlasMiniStyleLabel);
    }
    private static RectTransform CreateStyleButton(string name,out Text? label)
    {
        var go=RectObject(name,fullView!.transform);var button=Center(go);
        Raw("Style background",go.transform,Texture2D.whiteTexture,new Color(.08f,.11f,.13f,.95f),out var bg);
        bg.anchorMin=Vector2.zero;bg.anchorMax=Vector2.one;bg.offsetMin=bg.offsetMax=Vector2.zero;
        label=Label("Style label",go.transform,16,out var r); if(uiEnglish){label.resizeTextForBestFit=true;label.resizeTextMinSize=8;label.resizeTextMaxSize=16;label.horizontalOverflow=HorizontalWrapMode.Wrap;label.verticalOverflow=VerticalWrapMode.Truncate;}r.anchorMin=Vector2.zero;r.anchorMax=Vector2.one;r.offsetMin=r.offsetMax=Vector2.zero;
        return button;
    }
    private static string StyleDescription(MapLevel level,bool detailed)
    {
        bool available=level.DetailTexture is string s&&!brokenDetailTextures.Contains(s);
        if(currentMap!.LegacySimple&&level.DetailTexture==null)return "高清（无简图）";
        return detailed?(available?currentMap!.DetailLabel:"简洁 (备用)"):"简洁";
    }
    private static void LayoutAtlasStyle(float f)
    {
        if(atlasStyleButton==null||atlasStyleLabel==null||atlasMiniStyleButton==null||atlasMiniStyleLabel==null||centerMapButton==null||currentMap==null)return;
        atlasStyleButton.sizeDelta=atlasMiniStyleButton.sizeDelta=centerMapButton.sizeDelta;
        var step=new Vector2(0,centerMapButton.sizeDelta.y+6*f);
        atlasStyleButton.anchoredPosition=centerMapButton.anchoredPosition-step;
        atlasMiniStyleButton.anchoredPosition=atlasStyleButton.anchoredPosition-step;
        int font=Math.Max(11,Mathf.RoundToInt(15*f));
        atlasStyleLabel.fontSize=atlasMiniStyleLabel.fontSize=font;
        atlasStyleLabel.text=Ui("大地图："+StyleDescription(currentMap.Levels[FloorIndex(selectedFullFloor)],largeDetailed.Value));
        atlasMiniStyleLabel.text=Ui("小地图："+StyleDescription(currentMap.Levels[FloorIndex(shownFloor)],miniDetailed.Value));
    }
    private static bool OverMiniAtlasStyle(Vector2 mouse)=>atlasMiniStyleButton!=null&&Hit(mouse,atlasMiniStyleButton.anchoredPosition,atlasMiniStyleButton.sizeDelta);
    private static bool OverAtlasStyle(Vector2 mouse)=>(atlasStyleButton!=null&&Hit(mouse,atlasStyleButton.anchoredPosition,atlasStyleButton.sizeDelta))||OverMiniAtlasStyle(mouse);
    private static void ToggleAtlasStyle(bool minimap)
    {
        try
        {
            var preference=minimap?miniDetailed:largeDetailed;
            preference.Value=!preference.Value;
            log.LogInfo("DynamicMaps: "+(minimap?"minimap":"full map")+" detail preference="+preference.Value);
        }
        catch(Exception ex){log.LogWarning("DynamicMaps: map style setting: "+ex.Message);}
    }
}
