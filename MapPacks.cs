using System.Text.Json;
using System.Buffers.Binary;
using UnityEngine;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    private const int AutoFloor = int.MinValue;
    private sealed record MapBox(Vector3 Min, Vector3 Max, int Priority=0,float[][]? Polygons=null)
    {
        public bool Contains(Vector3 p,bool halfOpen=false)
        {
            if(!(p.x>=Min.x&&p.x<=Max.x&&p.y>=Min.y&&(halfOpen?p.y<Max.y:p.y<=Max.y)&&p.z>=Min.z&&p.z<=Max.z))return false;
            if(Polygons==null)return true;
            bool inside=false;
            foreach(var loop in Polygons)for(int i=0,j=loop.Length-2;i<loop.Length;j=i,i+=2)
            {
                float az=loop[i+1],bz=loop[j+1];
                if((az>p.z)!=(bz>p.z)&&p.x<(loop[j]-loop[i])*(p.z-az)/(bz-az)+loop[i])inside=!inside;
            }
            return inside;
        }
        public double Volume => (double)(Max.x-Min.x)*(Max.y-Min.y)*(Max.z-Min.z);
    }
    private static float[][]? ReadFloorPolygons(JsonElement j,bool atlas)
    {
        if(!atlas||!j.TryGetProperty("Polygons",out var raw))return null;
        if(raw.ValueKind!=JsonValueKind.Array||raw.GetArrayLength()<1||raw.GetArrayLength()>128)throw new InvalidDataException("Invalid floor polygons");
        var loops=new List<float[]>();
        foreach(var r in raw.EnumerateArray()){
            if(r.ValueKind!=JsonValueKind.Array||r.GetArrayLength()<6||r.GetArrayLength()>20000||r.GetArrayLength()%2!=0)throw new InvalidDataException("Invalid polygon loop");
            var loop=r.EnumerateArray().Select(v=>v.GetSingle()).ToArray();if(loop.Any(x=>!float.IsFinite(x)||Math.Abs(x)>1000000))throw new InvalidDataException("Nonfinite floor polygon");loops.Add(loop);
        }
        return loops.ToArray();
    }
    private sealed record MapLevel(int Level,string Label,string Texture,MapBox[] Bounds,string? DetailTexture=null,string? FocusTexture=null);
    private sealed record MapDoor(string Name,Vector3 Position,string KeyChinese,string KeyEnglish,int? FloorOverride=null,string KeyId="");
    private sealed record MapExit(string English,Vector3 Position);
    private sealed record LocalName(string Chinese,string English);
    private sealed class MapPack
    {
        public string Name="", Id="";
        public string[] Aliases=[];
        public float Rotation, MinX, MaxX, MinZ, MaxZ;
        public int DefaultLevel;
        public MapLevel[] Levels=[];
        public MapDoor[] Doors=[];
        public MapExit[] ExitReferences=[];
        public MarkerSample[] Transits=[], Switches=[];
        public bool Factory, Atlas, ReferencePreview, LegacySimple, DisableHazardOverlay;
        public bool AllowsHazardOverlay => Atlas && !DisableHazardOverlay;
        public string DetailLabel="高清";
        public Vector2 Center => new((MinX+MaxX)*.5f,(MinZ+MaxZ)*.5f);
        public Vector2 Size => Rotation==90||Rotation==270?new(MaxZ-MinZ,MaxX-MinX):new(MaxX-MinX,MaxZ-MinZ);
        // Spatial bins only for scanned polygon maps. Existing atlas/legacy floor
        // classification is unchanged; avoid a full polygon walk for each actor.
        private Dictionary<(int X,int Z),List<(int Level,MapBox Box)>>? floorBins;
        private readonly List<(int Level,MapBox Box)> broadRegions=new();
        private static int Bin(float a)=>(int)Math.Floor(a/64.0);
        public void BuildFloorIndex()
        {
            if(!Levels.Any(l=>l.Bounds.Any(b=>b.Polygons!=null)))return;
            floorBins=new();broadRegions.Clear();
            foreach(var l in Levels)foreach(var b in l.Bounds)
            {
                if(b.Polygons!=null&&(Math.Abs(b.Min.x)>1000000||Math.Abs(b.Max.x)>1000000||Math.Abs(b.Min.z)>1000000||Math.Abs(b.Max.z)>1000000))throw new InvalidDataException("Floor polygon bounds outside supported range");
                int x0=Bin(b.Min.x),x1=Bin(b.Max.x),z0=Bin(b.Min.z),z1=Bin(b.Max.z);
                if(b.Polygons==null||(long)(x1-x0+1)*(z1-z0+1)>256){broadRegions.Add((l.Level,b));continue;}
                for(int x=x0;x<=x1;x++)for(int z=z0;z<=z1;z++){
                    if(!floorBins.TryGetValue((x,z),out var list))floorBins[(x,z)]=list=new();list.Add((l.Level,b));
                }
            }
        }
        public int Floor(Vector3 p)
        {
            if(Factory) return p.y < -1 ? -1 : p.y < 3 ? 0 : p.y < 6 ? 1 : 2;
            // Match the most specific 3D region, not just altitude. Default ground often overlaps upper floors.
            double smallest=double.PositiveInfinity; int selected=DefaultLevel,priority=int.MinValue;
            void Consider(int level,MapBox b){
                int candidatePriority=Atlas?b.Priority:0;
                if(b.Contains(p,Atlas)&&(candidatePriority>priority||(candidatePriority==priority&&b.Volume<smallest))){smallest=b.Volume;selected=level;priority=candidatePriority;}
            }
            if(floorBins!=null){
                foreach(var entry in broadRegions)Consider(entry.Level,entry.Box);
                if(floorBins.TryGetValue((Bin(p.x),Bin(p.z)),out var list))foreach(var entry in list)Consider(entry.Level,entry.Box);
            }else foreach(var l in Levels)foreach(var b in l.Bounds)Consider(l.Level,b);
            return selected;
        }
    }
    private static MapPack? currentMap, factoryReference;
    private static readonly Dictionary<string,MapPack> mapPacks=new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string,LocalName> keyNames=new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string,LocalName> exitNames=new(StringComparer.Ordinal);
    private static readonly Dictionary<string,string> mapNames=new(StringComparer.OrdinalIgnoreCase) {
        ["Customs_TarkovDev"]="海关",["GroundZero_TarkovDev"]="中心区",["Interchange_TarkovDev"]="立交桥",["Labs_TarkovDev"]="实验室",["Labyrinth"]="迷宫",["Lighthouse_TarkovData"]="灯塔",["Reserve_TarkovData"]="储备站",["Shoreline_TarkovData"]="海岸线",["Streets_TarkovData"]="塔科夫街区",["Woods_TarkovData"]="森林" };
    private static Vector2 WorldCenter => currentMap!.Center;
    private static Vector2 ImageSize => currentMap!.Size;
    private static int FloorAt(Vector3 p) => currentMap!.Floor(p);
    private static float MapHeading(float yaw) => currentMap!.Rotation-yaw;
    private static int FloorIndex(int floor) { int i=Array.FindIndex(currentMap!.Levels,l=>l.Level==floor); return Math.Max(0,i); }
    private static int StepFloor(int floor,int direction,bool includeAuto=false)
    {
        var levels=currentMap!.Levels;
        if(floor==AutoFloor) return levels[0].Level;
        int i=FloorIndex(floor)+direction;
        if(includeAuto && i>=levels.Length) return AutoFloor;
        return levels[(i+levels.Length)%levels.Length].Level;
    }
    private static string FloorTexture(int floor)=>currentMap!.Levels[FloorIndex(floor)].Texture;
    private static string FloorLabel(int floor)=>currentMap!.Levels[FloorIndex(floor)].Label;
    private static Vector3 MapPoint(JsonElement j)=>new(j.GetProperty("x").GetSingle(),j.GetProperty("z").GetSingle(),j.GetProperty("y").GetSingle());
    private static (float x,float z) Horizontal(JsonElement j)=>(j.GetProperty("x").GetSingle(),j.GetProperty("y").GetSingle());
    private static string? Str(JsonElement j,string field)=>j.TryGetProperty(field,out var s)&&s.ValueKind==JsonValueKind.String?s.GetString():null;
    private static string LevelLabel(int level)=>level<0?$"地下层 B{-level}":level==0?"一楼 1F":$"{level+1}楼 {level+1}F";
    private static string TransitLabel(string english)=>english.ToLowerInvariant() switch {
        "transit to woods"=>"前往森林", "transit to customs"=>"前往海关", "transit to reserve"=>"前往储备站", "transit to factory"=>"前往工厂", "transit to interchange"=>"前往立交桥", "transit to shoreline"=>"前往海岸线", "transit to lighthouse"=>"前往灯塔", "transit to streets of tarkov"=>"前往塔科夫街区", "transit to ground zero"=>"前往中心区", "transit to the lab"=>"前往实验室", "transit to terminal"=>"前往终点站", "transit to labyrinth" or "transit to the labyrinth"=>"前往迷宫", "transit to icebreaker"=>"前往破冰船", _=>english };
    private static bool IsFinite(Vector3 p)=>float.IsFinite(p.x)&&float.IsFinite(p.y)&&float.IsFinite(p.z);
    private static bool IsTutorialAlias(string alias)=>alias.Equals("Sandbox_start",StringComparison.OrdinalIgnoreCase);
    private static void RequireIndependentTutorial(MapPack pack)
    {
        // The starting/tutorial map has its own scene preset, not the normal/high Ground Zero.
        if(pack.Aliases.Any(IsTutorialAlias)&&pack.Aliases.Length!=1)throw new InvalidDataException("Sandbox_start requires a separate calibrated map pack");
    }
    private static void Register(MapPack pack)
    {
        RequireIndependentTutorial(pack);
        foreach(string alias in pack.Aliases)
            if(string.IsNullOrWhiteSpace(alias)||mapPacks.ContainsKey(alias)) throw new InvalidDataException("Duplicate/empty location alias: "+alias);
        foreach(string alias in pack.Aliases) mapPacks.Add(alias,pack);
    }
    private static void ReadNames()
    {
        string path=Path.Combine(assets,"MapNames.json");
        if(!File.Exists(path)) return;
        try {
            using var doc=JsonDocument.Parse(File.ReadAllText(path));
            foreach(var group in new[]{("Keys",keyNames),("Exits",exitNames)})
                foreach(var pair in doc.RootElement.GetProperty(group.Item1).EnumerateObject()) {
                    var v=pair.Value; group.Item2[pair.Name]=new(Str(v,"ch")??"",Str(v,"en")??"");
                }
        } catch(Exception ex) {log.LogWarning("DynamicMaps: optional locale names unavailable: "+ex.Message);}
    }
    private static void LoadMapPacks()
    {
        mapPacks.Clear(); legacyPacks.Clear(); keyNames.Clear();exitNames.Clear();ReadNames();
        // Keep the already tested Factory assets, doors, exit aliases and floor overrides exactly as before.
        var factory=new MapPack {Id="factory",Name="工厂",Factory=true,Aliases=["factory4_day","factory4_night"],Rotation=90,MinX=-65,MaxX=77.6f,MinZ=-64.5f,MaxZ=67.2f,DefaultLevel=0,
            Levels=[new(-1,"地下层 B1","basement",[]),new(0,"一楼 1F","ground",[]),new(1,"二楼 2F","second",[]),new(2,"三楼 3F","third",[])],
            Doors=[new("上锁的办公室",new(29.1163082f,9.08f,36.51697f),"工厂紧急出口钥匙","Factory emergency exit key"),new("医疗帐篷",new(-19.077774f,1.44520187f,-48.57139f),"工厂紧急出口钥匙","Factory emergency exit key"),new("地下室钥匙门",new(66.8279953f,-1.60700011f,-29.3244076f),"工厂紧急出口钥匙","Factory emergency exit key"),new("TerraGroup 储藏室",new(-20.4309616f,-1.51576364f,44.06125f),"TerraGroup 仓库钥匙卡","TerraGroup storage room keycard")],Transits=factoryTransitSamples};
        factoryReference=factory;
        if(factory.Levels.All(l=>File.Exists(Path.Combine(assets,l.Texture+".png")))) Register(factory);
        string rootDir=Path.Combine(assets,"Maps");
        if(Directory.Exists(rootDir)) foreach(string dir in Directory.EnumerateDirectories(rootDir).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase))
        {
            try { var pack=ReadPack(dir); Register(pack); log.LogInfo($"DynamicMaps: map pack ready: {pack.Id}; aliases={string.Join(",",pack.Aliases)}; floors={pack.Levels.Length}; doors={pack.Doors.Length}; transits={pack.Transits.Length}; switches={pack.Switches.Length}; exit references={pack.ExitReferences.Length}"); }
            catch(Exception ex) {log.LogWarning("DynamicMaps: skipped map pack "+Path.GetFileName(dir)+": "+ex.Message);}
        }
        // Custom packs are independent from pinned assets. Only complete validated packs
        // replace their own aliases; invalid replacements leave the original map untouched.
        string customRoot=Path.Combine(assets,"CustomMaps");var customAliases=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(Directory.Exists(customRoot))foreach(string dir in Directory.EnumerateDirectories(customRoot).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase)){
            try {
                if(!File.Exists(Path.Combine(dir,"SOURCE.txt")))throw new InvalidDataException("Custom map requires SOURCE.txt (author/license/calibration)");
                var pack=ReadPack(dir,true);
                RequireIndependentTutorial(pack);
                if(pack.Aliases.Any(a=>string.IsNullOrWhiteSpace(a)||customAliases.Contains(a)||a.Equals("factory4_day",StringComparison.OrdinalIgnoreCase)||a.Equals("factory4_night",StringComparison.OrdinalIgnoreCase))||pack.Aliases.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=pack.Aliases.Length)throw new InvalidDataException("Duplicate/invalid/protected custom alias");
                foreach(var alias in pack.Aliases){customAliases.Add(alias);mapPacks[alias]=pack;}
                log.LogInfo($"DynamicMaps: custom map ready: {pack.Id}; aliases={string.Join(",",pack.Aliases)}; floors={pack.Levels.Length}");
            }catch(Exception ex){log.LogWarning("DynamicMaps: custom pack rejected; original retained: "+Path.GetFileName(dir)+": "+ex.Message);}
        }
        foreach(var entry in mapPacks)legacyPacks[entry.Key]=entry.Value;
        LoadAtlasPacks();
        if(mapPacks.Count==0) throw new InvalidDataException("No complete map packs installed");
        log.LogInfo($"DynamicMaps: map packs={mapPacks.Values.Distinct().Count()}, location aliases={mapPacks.Count}");
    }
    private static (int Width,int Height) CustomPngSize(string file)
    {
        Span<byte> header=stackalloc byte[24];using var stream=File.OpenRead(file);stream.ReadExactly(header);
        if(!header[..8].SequenceEqual(new byte[]{137,80,78,71,13,10,26,10})||!header[12..16].SequenceEqual(new byte[]{73,72,68,82}))throw new InvalidDataException("Invalid PNG header: "+file);
        int w=BinaryPrimitives.ReadInt32BigEndian(header[16..20]),h=BinaryPrimitives.ReadInt32BigEndian(header[20..24]);
        if(w<32||h<32||w>8192||h>8192)throw new InvalidDataException("Invalid custom PNG dimensions: "+file);
        return(w,h);
    }
    private static MapPack ReadPack(string dir,bool custom=false,bool atlas=false)
    {
        string id=Path.GetFileName(dir);
        using var doc=JsonDocument.Parse(File.ReadAllText(Path.Combine(dir,"map.jsonc")),new JsonDocumentOptions{CommentHandling=JsonCommentHandling.Skip,AllowTrailingCommas=true});
        var j=doc.RootElement;var b=j.GetProperty("Bounds");var min=Horizontal(b.GetProperty("Min"));var max=Horizontal(b.GetProperty("Max"));
        var pack=new MapPack {Id=id,Name=mapNames.TryGetValue(id,out var name)?name:Str(j,"DisplayName")??id,Rotation=j.GetProperty("CoordinateRotation").GetSingle(),MinX=min.x,MaxX=max.x,MinZ=min.z,MaxZ=max.z,DefaultLevel=j.GetProperty("DefaultLevel").GetInt32(),Aliases=j.GetProperty("MapInternalNames").EnumerateArray().Select(v=>v.GetString()??"").ToArray()};
        if(!float.IsFinite(pack.MinX)||!float.IsFinite(pack.MaxX)||!float.IsFinite(pack.MinZ)||!float.IsFinite(pack.MaxZ)||pack.MaxX<=pack.MinX||pack.MaxZ<=pack.MinZ||pack.Rotation is not (0 or 90 or 180 or 270)||pack.Aliases.Length==0)throw new InvalidDataException("Invalid map bounds/rotation/aliases");
        pack.Atlas=atlas;
        if(atlas){
            if(!j.TryGetProperty("AtlasSchema",out var schema)||schema.GetInt32()!=1)throw new InvalidDataException("Unsupported atlas schema");
            pack.LegacySimple=j.TryGetProperty("LegacySimple",out var legacySimple)&&legacySimple.ValueKind==JsonValueKind.True;
            pack.ReferencePreview=j.TryGetProperty("ReferencePreview",out var preview)&&preview.ValueKind==JsonValueKind.True;
            pack.DisableHazardOverlay=j.TryGetProperty("DisableHazardOverlay",out var disabled)&&disabled.ValueKind==JsonValueKind.True;
            pack.DetailLabel=Str(j,"DetailLabel")??"高清";
            if(pack.DetailLabel.Length>12||string.IsNullOrWhiteSpace(pack.DetailLabel))throw new InvalidDataException("Invalid detail style label");
        }
        var levels=new List<MapLevel>();
        (int Width,int Height)? customSize=null;
        foreach(var layer in j.GetProperty("Layers").EnumerateObject())
        {
            var v=layer.Value; int level=v.GetProperty("Level").GetInt32(); var imageBounds=v.GetProperty("ImageBounds");
            if(Horizontal(imageBounds.GetProperty("Min"))!=min||Horizontal(imageBounds.GetProperty("Max"))!=max)throw new InvalidDataException("Non-aligned layer image bounds require a different renderer");
            string image=Path.GetFileNameWithoutExtension((Str(v,"ImagePath")??"").Replace('\\','/'));
            if(string.IsNullOrWhiteSpace(image)||image.Any(c=>!(char.IsLetterOrDigit(c)||c=='_'||c=='-')))throw new InvalidDataException("Invalid image basename");
            string texture=Path.Combine(atlas?"AtlasMaps":custom?"CustomMaps":"Maps",id,"Layers",image);
            if(atlas&&string.Equals(Path.GetExtension(Str(v,"ImagePath")),".jpg",StringComparison.OrdinalIgnoreCase))texture+=".jpg";
            string png=TexturePath(texture);
            if(!File.Exists(png))throw new FileNotFoundException("Missing layer image "+texture);
            string? detailTexture=null;
            if(atlas){
                ValidateAtlasCanvas(pack,png);
                if(Str(v,"DetailImagePath") is string detail){
                    string basename=Path.GetFileNameWithoutExtension(detail.Replace('\\','/'));
                    if(string.IsNullOrWhiteSpace(basename)||basename.Any(c=>!(char.IsLetterOrDigit(c)||c=='_'||c=='-')))throw new InvalidDataException("Invalid detail image name");
                    detailTexture=Path.Combine("AtlasMaps",id,"Layers",basename);
                    ValidateAtlasCanvas(pack,Path.Combine(assets,detailTexture+".png"));
                }
            }else if(custom){var sz=CustomPngSize(png);if(customSize.HasValue&&customSize.Value!=sz)throw new InvalidDataException("Custom layers must share one PNG canvas");customSize=sz;}
            var boxes=v.GetProperty("GameBounds").EnumerateArray().Select(x=>new MapBox(MapPoint(x.GetProperty("Min")),MapPoint(x.GetProperty("Max")),atlas&&x.TryGetProperty("Priority",out var pr)?pr.GetInt32():0,ReadFloorPolygons(x,atlas))).ToArray();
            if(boxes.Length==0||boxes.Any(x=>!IsFinite(x.Min)||!IsFinite(x.Max)||x.Max.x<=x.Min.x||x.Max.y<=x.Min.y||x.Max.z<=x.Min.z))throw new InvalidDataException("Invalid floor region "+layer.Name);
            // Only accept the companion mask for the selected storey. Old packs omit it.
            string? focus=atlas&&level!=pack.DefaultLevel&&Str(v,"FocusPath")==$"Layers/focus_{level}.png"
                ?Path.Combine("AtlasMaps",id,"Layers",$"focus_{level}"):null;
            levels.Add(new(level,(custom||atlas)?(Str(v,"Label")??LevelLabel(level)):LevelLabel(level),texture,boxes,detailTexture,focus));
        }
        pack.Levels=levels.OrderBy(l=>l.Level).ToArray();
        if(pack.Levels.Length==0||pack.Levels.Length>(atlas?32:12)||pack.Levels.Select(l=>l.Level).Distinct().Count()!=pack.Levels.Length||!pack.Levels.Any(l=>l.Level==pack.DefaultLevel))throw new InvalidDataException("Invalid floor levels");
        pack.BuildFloorIndex();
        var doors=new List<MapDoor>();var exits=new List<MapExit>();var transits=new List<MarkerSample>();var switches=new List<MarkerSample>();
        if(j.TryGetProperty("StaticMarkers",out var markers)) foreach(var m in markers.EnumerateArray())
        {
            string cat=(Str(m,"Category")??"").Replace(" ","");string text=Str(m,"Text")??"";if(text.Length==0||!m.TryGetProperty("Position",out var point))continue;
            Vector3 p=MapPoint(point); if(!IsFinite(p))continue;
            // Some reference exits slightly exceed map artwork. Allow a narrow border margin.
            if(!cat.Equals("Extract",StringComparison.OrdinalIgnoreCase)&&(p.x<min.x-4||p.x>max.x+4||p.z<min.z-4||p.z>max.z+4))continue;
            if(cat.Equals("LockedDoor",StringComparison.OrdinalIgnoreCase)) {
                string key=Str(m,"AssociatedItemId")??"";keyNames.TryGetValue(key,out var ln);
                int? floor=null;
                if(atlas && m.TryGetProperty("LockFloor",out var levelHint)){
                    if(!levelHint.TryGetInt32(out int lv)||!pack.Levels.Any(l=>l.Level==lv))throw new InvalidDataException("Invalid lock floor in "+id);
                    floor=lv;
                }
                doors.Add(new(text,p,string.IsNullOrWhiteSpace(ln?.Chinese)?(string.IsNullOrWhiteSpace(ln?.English)?"未收录钥匙名称":ln!.English):ln!.Chinese,string.IsNullOrWhiteSpace(ln?.English)?key:ln!.English,floor,key));
            } else if(cat.Equals("Extract",StringComparison.OrdinalIgnoreCase))exits.Add(new(text,p));
            else if(cat.Equals("Transit",StringComparison.OrdinalIgnoreCase)){
                int floor=m.TryGetProperty("Level",out var fl)&&fl.ValueKind==JsonValueKind.Number?fl.GetInt32():pack.Floor(p);
                if(!pack.Levels.Any(l=>l.Level==floor))throw new InvalidDataException("Invalid transit floor");
                string rule=Str(m,"Hint")??"";
                transits.Add(new(p,float.NaN,MarkerKind.Transit,TransitLabel(text)+(rule.StartsWith("仅 PMC",StringComparison.Ordinal)?" · PMC":"")+" · 转移点（参考）",TransitTint,floor,TransitLabel(text)+(rule.Length==0?"":"\n"+rule)+"\n静态地图转移点参考；不代表当前可用",RefTransitId:m.TryGetProperty("TransitId",out var tid)&&tid.ValueKind==JsonValueKind.Number&&tid.TryGetInt32(out int num)?num:null));
            }
            else if(cat.Equals("Switch",StringComparison.OrdinalIgnoreCase))switches.Add(new(p,float.NaN,MarkerKind.Switch,SwitchLabel(text),SwitchTint,pack.Floor(p),SwitchLabel(text)+"\n"+text+"\n社区地图参考位置；未确认实时对象或状态"));
        }
        pack.Doors=doors.ToArray();pack.ExitReferences=exits.ToArray();pack.Transits=transits.ToArray();pack.Switches=switches.ToArray();return pack;
    }
    private static bool SelectMap(string alias)
    {
        if(!mapPacks.TryGetValue(alias,out var pack))
        {
            Hide();
            if(lastUnsupported!=alias){lastUnsupported=alias;log.LogInfo(IsTutorialAlias(alias)?"DynamicMaps: Sandbox_start is a separate tutorial/start map; dedicated artwork not installed; Ground Zero will not be reused":"DynamicMaps: map not supported: "+alias);}
            return false;
        }
        if(currentMap!=pack || !activeAlias.Equals(alias,StringComparison.OrdinalIgnoreCase)) {
            ClearHud();currentMap=pack;loggedOutside=false;manualFloor=AutoFloor;range=RestoreMiniZoom();ResetMarkers();
            log.LogInfo($"DynamicMaps: active map={alias}; pack={pack.Id}; rotation={pack.Rotation}; floors={string.Join(",",pack.Levels.Select(l=>l.Level))}; referencePreview={pack.ReferencePreview}");
        }
        activeAlias=alias;lastUnsupported=null;return true;
    }
    private static LocalName ExitName(string key)
    {
        if(exitNames.TryGetValue(key,out var exact))return exact;
        // Only use case-insensitive fallback when unambiguous. Gate 0 and Gate_o remain distinct.
        var match=exitNames.Where(x=>x.Key.Equals(key,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return match.Length==1?match[0].Value:new(key,key);
    }
    private static string NormalExit(string value)
    {
        value=value.Trim().ToLowerInvariant();
        foreach(string suffix in new[]{" (co-op)"," (flare)"," v-ex"}) if(value.EndsWith(suffix,StringComparison.Ordinal))value=value[..^suffix.Length].TrimEnd();
        return value;
    }
    private static MapExit? FindExitReference(string english,Vector3 live)
    {
        string normalized=NormalExit(english);
        if(string.IsNullOrWhiteSpace(normalized))return null;
        return currentMap!.ExitReferences.Where(x=>NormalExit(x.English)==normalized).OrderBy(x=>Math.Pow((double)x.Position.x-live.x,2)+Math.Pow((double)x.Position.z-live.z,2)).FirstOrDefault();
    }
}
