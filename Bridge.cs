using UnityEngine;
using Comfort.Common;
using EFT;
using Fika.Core.Main.Utils;
using BepInEx.Configuration;
namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    private static ConfigEntry<bool> apiEnabled=null!;
    private static Bridge? bridge;
    public static IMapApi? Api=>bridge;
    internal static void ApiLateUpdate()
    {
        if(bridge==null)return;
        try{bridge.Tick();}
        catch(Exception e){bridge.Abort(e);}
    }
    private sealed partial class Bridge:IMapApi
    {
        private readonly int thread=Environment.CurrentManagedThreadId;
        private bool Main=>thread==Environment.CurrentManagedThreadId;
        public int ApiVersion=>1;
        public bool IsReady=>Main&&ReferenceEquals(this,bridge)&&active&&enabled.Value&&apiEnabled.Value&&!faulted;
        private bool Allowed=>IsReady&&LegendEnabled("quest")&&hudBlockReason?.StartsWith("cutscene:",StringComparison.Ordinal)!=true;
        private static bool Same(string? a,string? b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
        private static bool Owner(string? id)=>!string.IsNullOrWhiteSpace(id)&&id.Length<=96;
        private static bool Valid(MapPack p,Vector3 v)=>IsFinite(v)&&Math.Abs(v.y)<100000&&v.x>=p.MinX&&v.x<=p.MaxX&&v.z>=p.MinZ&&v.z<=p.MaxZ;
        private static Vector2 ProjectOn(MapPack p,Vector3 v)
        {
            float x=v.x-p.Center.x,z=v.z-p.Center.y;
            return p.Rotation switch {90=>new(-z,x),180=>new(-x,-z),270=>new(z,-x),_=>new(x,z)};
        }
        private static MapInfo Info(MapPack p)=>new(p.Id,p.Name,Array.AsReadOnly((string[])p.Aliases.Clone()));
        private MapPack? Find(string id)=>IsReady&&!string.IsNullOrEmpty(id)?mapPacks.GetValueOrDefault(id):null;
        private MapPack? Pack(string id)=>Find(id)??(IsReady?mapPacks.Values.FirstOrDefault(x=>Same(x.Id,id)):null);
        public MapInfo? FindMap(string locationId)=>Find(locationId) is {} p?Info(p):null;
        public IReadOnlyList<MapInfo> GetMaps()=>IsReady?mapPacks.Values.Distinct().Select(Info).ToArray():[];
        public IReadOnlyList<FloorInfo> GetFloors(string mapId)=>Pack(mapId) is {} p?
            p.Levels.Select((l,i)=>new FloorInfo(l.Level,l.Label,i,l.Level==p.DefaultLevel)).ToArray():[];
        public int? ResolveFloor(string mapId,Vector3 world)=>Pack(mapId) is {} p&&Valid(p,world)?p.Floor(world):null;
        public bool TryWorldToUV(string mapId,Vector3 world,out Vector2 uv)
        {
            uv=default;if(Pack(mapId) is not {} p||!Valid(p,world))return false;
            var v=ProjectOn(p,world);uv=new(.5f+v.x/p.Size.x,.5f+v.y/p.Size.y);return true;
        }
        public bool TryUVToWorld(string mapId,Vector2 uv,float height,out Vector3 world)
        {
            world=default;if(Pack(mapId) is not {} p||!float.IsFinite(uv.x)||!float.IsFinite(uv.y)||
                uv.x is <0 or >1||uv.y is <0 or >1||!float.IsFinite(height)||Math.Abs(height)>=100000)return false;
            float x=(uv.x-.5f)*p.Size.x,z=(uv.y-.5f)*p.Size.y;
            (float a,float b)=p.Rotation switch {90=>(z,-x),180=>(-x,-z),270=>(-z,x),_=>(x,z)};
            world=new(Math.Clamp(a+p.Center.x,p.MinX,p.MaxX),height,Math.Clamp(b+p.Center.y,p.MinZ,p.MaxZ));return true;
        }
        public IReadOnlyList<TravelPoint> GetTravelPoints(string locationId)
        {
            if(Find(locationId) is not {} p)return [];
            var rows=new List<TravelPoint>();var src=p.Aliases.First(x=>Same(x,locationId));
            foreach(var r in exitIndex.GetValueOrDefault(src)??[])
            {
                if(r.Location is not {} v||!IsFinite(v))continue;
                rows.Add(new(TravelKind.Extract,r.Label,v,$"{src}/exit/{r.Key}/{rows.Count}",src,r.Floor??p.Floor(v),
                    null,r.Side switch {"P"=>Roles.PMC,"S"=>Roles.Scav,"B" or "C"=>Roles.Both,_=>Roles.Unknown},
                    r.Side=="C"?true:null,LocaleKey:r.Key,Hint:r.Hint));
            }
            foreach(var m in p.Transits)
            {
                var d=transitMetadata.GetValueOrDefault(src)?.FirstOrDefault(t=>t.Id==m.RefTransitId);
                rows.Add(new(TravelKind.Transit,d?.Label??m.Name,m.Position,$"{src}/transit/{m.RefTransitId}/{rows.Count}",
                    src,m.FloorOverride??p.Floor(m.Position),AllowedRoles:m.Name.Contains("· PMC")?Roles.PMC:Roles.Unknown,
                    DestinationLocationId:d?.Destination,LocaleKey:d?.NameKey,Hint:d?.Condition));
            }
            return rows.AsReadOnly();
        }

        private sealed class Lease(Action release):IDisposable
        {
            private readonly int creator=Environment.CurrentManagedThreadId;
            private Action? action=release;
            public void Dispose(){if(creator==Environment.CurrentManagedThreadId)Interlocked.Exchange(ref action,null)?.Invoke();}
        }
        private long serial;
        private MainView? view;
        private RectTransform? surface;
        private float scale;
        private bool ready,areaEnabled,cross,wasAllowed;
        private bool notifying,again;
        public event Action? StateChanged;
        public bool IsMainMapOpen=>Main&&(lobby!=null||lastFull&&root!=null&&root.activeInHierarchy&&fullView!=null&&fullView.activeInHierarchy);
        public MainView? Current=>Allowed&&IsMainMapOpen&&(!inMenuRaid||CanBrowseRaid(lobby?.Location))&&surface!=null&&surface.gameObject.activeInHierarchy?view:null;
        private void Notify()
        {
            if(notifying){again=true;return;}
            notifying=true;
            try{
                for(int i=0;i<4;i++){
                    again=false;
                    if(StateChanged is {} handlers)foreach(Action h in handlers.GetInvocationList())
                        try{h();}catch(Exception e){log.LogWarning("DynamicMaps API listener: "+e.Message);}
                    if(!again)break;
                }
            }finally{notifying=false;}
        }
        private bool wasOpen;
        private void Publish(MapPack? p,string? location,int floor,RectTransform? node,float pixels,bool raid)
        {
            bool open=IsMainMapOpen,can=Allowed&&open&&p!=null&&node!=null;
            bool changed=wasAllowed!=Allowed||wasOpen!=open||ready!=IsReady||areaEnabled!=showQuestAreas.Value||cross!=showCrossFloor.Value;
            wasAllowed=Allowed;wasOpen=open;ready=IsReady;areaEnabled=showQuestAreas.Value;cross=showCrossFloor.Value;
            if(!can){
                if(view==null&&!changed)return;
                ClearMarks();surface=null;view=null;Notify();return;
            }
            if(changed||view==null||surface!=node||view.InRaid!=raid||!Same(location,view.ActiveLocationId)||view.FloorId!=floor||view.Map.MapId!=p!.Id){
                ClearMarks();surface=node;scale=pixels;
                view=new(++serial,Info(p!),raid,location){FloorId=floor};Notify();
            }
            if(scale!=pixels||pulsing>0){bool resize=scale!=pixels;scale=pixels;foreach(var x in marks)if(resize||x.Pulse)x.Layout(pixels);}
        }
        private bool Matches(long id,string owner,string location,Vector3 world,out MapPack p)
        {
            p=Find(location)!;
            return Owner(owner)&&p!=null&&Valid(p,world)&&Current is {} v&&v.ViewId==id&&
                Same(location,v.ActiveLocationId)&&marks.Count<64;
        }
        public IDisposable? TryAddPin(long viewId,PinRequest pin)
        {
            if(pin==null||!Matches(viewId,pin.OwnerId,pin.LocationId,pin.World,out var p))return null;
            return Add(p,pin.World,pin.Label,null);
        }
        public IDisposable? TryAddArea(long viewId,AreaRequest area)
        {
            if(area==null||!Matches(viewId,area.OwnerId,area.LocationId,area.CenterWorld,out var p)||!ValidArea(p,area))return null;
            return Add(p,area.CenterWorld,area.Label,area);
        }
        private readonly List<Mark> marks=new();
        private int pulsing,segments;
        private IDisposable? Add(MapPack p,Vector3 world,string label,AreaRequest? area)
        {
            var level=area?.FloorId??p.Floor(world);
            if(view!.FloorId!=level&&!cross)return null;
            var x=new Mark();
            try{
                x.Build(p,surface!,world,label,area,level!=view.FloorId?level:null);
                if(segments+x.Lines>512){x.Destroy();return null;}
                x.Layout(scale);marks.Add(x);segments+=x.Lines;if(x.Pulse)pulsing++;
                return new Lease(()=>{if(marks.Remove(x)){segments-=x.Lines;if(x.Pulse)pulsing--;x.Destroy();}});
            }catch(Exception e){x.Destroy();log.LogWarning("DynamicMaps pin: "+e.Message);return null;}
        }
        private void ClearMarks(){foreach(var m in marks)m.Destroy();marks.Clear();segments=pulsing=0;}
    }
}
