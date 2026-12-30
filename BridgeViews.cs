using UnityEngine;
using Comfort.Common;
using EFT;
using Fika.Core.Main.Utils;
using Fika.Core.Networking;
namespace Suantou.DynamicMaps;
public sealed partial class Plugin
{
    private sealed partial class Bridge
    {
        private Panel? lobby;
        private Lease? window;
        private bool busy,drag,inMenuRaid;
        private static bool CanBrowseRaid(string? id)=>owner!=null&&RuleRaidStarted(owner.LocalGameInstance)&&
            owner.MyPlayer!=null&&owner.MyPlayer.IsInventoryOpened&&Same(owner.MyPlayer.Location,id)&&
            !TutorialSessionActive&&!lastFull;
        private bool ContextOk=>inMenuRaid?CanBrowseRaid(lobby?.Location):!InSession;
        private Vector2 mouse;
        private long focusView;
        private int focusLevel;
        private float focusZoom;
        private Vector3? target;
        private static bool InSession=>owner!=null||TutorialSessionActive||FikaBackendUtils.IsTutorial||
            FikaGlobals.NetworkManager!=null||Singleton<GameWorld>.Instantiated;
        private static bool ZoomOk(float? z)=>z==null||z is >=.35f and <=20;
        private static int Level(MapPack p,Vector3? point,int? floor)=>floor??(point.HasValue?p.Floor(point.Value):p.DefaultLevel);
        private bool Usable(MapPack? p,Vector3? v,int? f,float? z)=>Allowed&&p!=null&&Has(p,f)&&ZoomOk(z)&&(!v.HasValue||Valid(p,v.Value));
        public IDisposable? TryOpenMain(string ownerId,string locationId,Vector3? world=null,int? floorId=null,float? zoom=null)
        {
            if(!Main||busy||notifying||!Owner(ownerId)||!Allowed||IsMainMapOpen)return null;
            bool raid=InSession;if(raid&&!CanBrowseRaid(locationId))return null;
            var p=Find(locationId);
            if(!Usable(p,world,floorId,zoom))return null;
            var h=new Lease(Close);
            inMenuRaid=raid;window=h;
            if(!Switch(p!,locationId,world,Level(p!,world,floorId),zoom??(world==null?1:3))){window=null;inMenuRaid=false;return null;}
            return window==h?h:null;
        }
        public void CloseMain(IDisposable handle){if(Main&&window!=null&&ReferenceEquals(handle,window))window.Dispose();}
        private void Close()
        {
            window=null;inMenuRaid=false;var old=lobby;lobby=null;drag=false;old?.Destroy();
            Publish(null,null,0,null,0,false);
        }
        private bool Switch(MapPack p,string id,Vector3? v,int level,float zoom)
        {
            if(busy)return false;
            busy=true;
            var next=new Panel();
            try{
                next.Build(p,id,level,v,zoom,null);
                var previous=lobby;lobby=next;drag=false;previous?.Destroy();
                Publish(p,id,level,next.Canvas,next.Scale,inMenuRaid);return true;
            }catch(Exception ex){next.Destroy();log.LogWarning("DynamicMaps browser: "+ex.Message);return false;}
            finally{busy=false;}
        }
        public FocusResult TryFocus(string locationId,Vector3? world=null,int? floorId=null,float? zoom=null)
        {
            var p=Find(locationId);
            if(busy||notifying||Current is not {} v||!Usable(p,world,floorId,zoom))return FocusResult.Rejected;
            int level=Level(p!,world,floorId);
            if(lobby!=null){
                if(!ContextOk||inMenuRaid&&!Same(lobby.Location,locationId))return FocusResult.Rejected;
                if(Same(locationId,lobby.Location)&&level==lobby.Floor){
                    lobby.Arrange(world,zoom??lobby.Zoom);Publish(p,locationId,level,lobby.Canvas,lobby.Scale,inMenuRaid);
                    return FocusResult.Completed;
                }
                return Switch(p!,locationId,world,level,zoom??(world==null?1:3))?FocusResult.Completed:FocusResult.Rejected;
            }
            if(!v.InRaid||!Same(locationId,v.ActiveLocationId))return FocusResult.Rejected;
            focusView=v.ViewId;target=world;focusLevel=level;focusZoom=zoom??fullZoom;return FocusResult.Accepted;
        }
        internal void ApplyFocus(float fit)
        {
            if(focusView==0)return;
            var id=focusView;focusView=0;
            if(Current?.ViewId!=id||surface!=fullMapRect||!Same(view?.ActiveLocationId,activeAlias))return;
            selectedFullFloor=focusLevel;followFullFloor=draggingMap=false;
            fullZoom=Math.Clamp(focusZoom,.35f,Safe(maxFullZoom.Value,12,1,20));
            fullPan=target is {} pt?-Project(pt.x,pt.z)*(fit*fullZoom):Vector2.zero;
            focusApplied=true;appliedId=id;
        }
        private bool focusApplied;
        private void InputLobby(Panel b)
        {
            if(!Application.isFocused)return;
            if(Input.GetKeyDown(KeyCode.Escape)){window?.Dispose();return;}
            int step=Input.GetKeyDown(KeyCode.RightArrow)?1:Input.GetKeyDown(KeyCode.LeftArrow)?-1:0;
            if(step!=0&&!inMenuRaid){
                var list=mapPacks.Values.Distinct().OrderBy(x=>x.Id,StringComparer.Ordinal).ToArray();
                int ix=Array.IndexOf(list,b.Map);
                var next=list[(ix+list.Length+step)%list.Length];
                Switch(next,next.Aliases[0],null,next.DefaultLevel,1);return;
            }
            int up=Input.GetKeyDown(KeyCode.UpArrow)?1:Input.GetKeyDown(KeyCode.DownArrow)?-1:0;
            if(up!=0){
                var levels=b.Map.Levels;
                int index=Array.FindIndex(levels,l=>l.Level==b.Floor);
                var pan=b.Pan;
                if(Switch(b.Map,b.Location,null,levels[(index+up+levels.Length)%levels.Length].Level,b.Zoom)&&lobby!=null){
                    lobby.Pan=pan;lobby.Apply();
                }
                return;
            }
            Vector2 pos=new(Input.mousePosition.x-Screen.width*.5f,Input.mousePosition.y-Screen.height*.5f);
            if(Input.GetMouseButtonDown(0)){
                var delta=pos-b.CloseAt;
                if(Math.Abs(delta.x)<=44&&Math.Abs(delta.y)<=17){window?.Dispose();return;}
                drag=true;mouse=pos;
            }
            if(!Input.GetMouseButton(0))drag=false;
            if(drag){b.Pan+=pos-mouse;mouse=pos;b.Apply();}
            float wheel=Input.mouseScrollDelta.y;
            if(wheel!=0&&float.IsFinite(wheel)){
                float z=Math.Clamp(b.Zoom*Mathf.Pow(1.2f,wheel),.35f,20);
                b.Pan=pos+(b.Pan-pos)*(z/b.Zoom);b.Scale*=z/b.Zoom;b.Zoom=z;b.Apply();
            }
        }
        private sealed class Pending(PreviewRequest req,Action<bool> callback,bool raid)
        {
            public readonly PreviewRequest R=req;
            public readonly bool Raid=raid;
            public Panel? Panel;
            public Action<bool>? Done=callback;
        }
        private readonly List<Pending> previews=new();
        private bool PreviewAllowed(PreviewRequest r,bool raid)=>Allowed&&r.Parent!=null&&r.Parent.gameObject.activeInHierarchy&&
            raid==InSession&&(!raid||CanBrowseRaid(r.LocationId)||currentMap!=null&&Same(activeAlias,r.LocationId)&&
            (TutorialSessionActive||RuleRaidStarted(owner?.LocalGameInstance)))&&
            (r.Area==null||showQuestAreas.Value);
        private void Cancel(Pending task,bool failed=false)
        {
            if(!previews.Remove(task))return;
            task.Panel?.Destroy();var cb=task.Done;task.Done=null;
            if(failed&&cb!=null)Callback(cb,false);
        }
        private static void Callback(Action<bool> cb,bool ok)
        {
            try{cb(ok);}catch(Exception e){log.LogWarning("DynamicMaps preview callback: "+e.Message);}
        }
        public IDisposable? RequestPreview(PreviewRequest request,Action<bool> onReady)
        {
            if(!Main||request==null||onReady==null||!Owner(request.OwnerId)||!Allowed||request.Parent==null||
                request.WidthPx is <32 or >4096||request.HeightPx is <32 or >4096||
                !(request.GroundOpacity>=0&&request.GroundOpacity<=1)||request.Mode is not (PreviewMode.Detail or PreviewMode.Overview))return null;
            var p=Find(request.LocationId);bool raid=InSession;
            if(!Usable(p,request.World,request.FloorId,request.ZoomFactor)||!PreviewAllowed(request,raid))return null;
            if(request.Area is {} a){
                if(!Same(a.LocationId,request.LocationId)||a.OwnerId!=request.OwnerId||!ValidArea(p!,a))return null;
                request=request with{Area=a with{RingsXZ=a.RingsXZ.Select(r=>(IReadOnlyList<Vector2>)r.ToArray()).ToArray()}};
            }
            for(int i=previews.Count-1;i>=0;i--){
                var prev=previews[i];
                if(prev.R.Parent==request.Parent&&prev.R.OwnerId==request.OwnerId)Cancel(prev);
            }
            if(previews.Count>=4)return null;
            var task=new Pending(request,onReady,raid);previews.Add(task);
            return new Lease(()=>Cancel(task));
        }
        private void Pump()
        {
            if(previews.Count==0)return;
            for(int j=previews.Count-1;j>=0;j--)if(previews[j].Panel!=null&&!PreviewAllowed(previews[j].R,previews[j].Raid))Cancel(previews[j]);
            
            for(int i=previews.Count-1;i>=0;i--){
                var t=previews[i];var r=t.R;
                if(!PreviewAllowed(r,t.Raid)||Find(r.LocationId) is not {} p){Cancel(t,true);return;}
                if(t.Panel!=null){if(t.Panel.Root==null){Cancel(t);return;}t.Panel.Animate();continue;}

                try{
                    var point=r.Area?.CenterWorld??r.World;
                    int level=Level(p,point,r.FloorId??r.Area?.FloorId);
                    if(point.HasValue&&level!=(r.Area?.FloorId??p.Floor(point.Value))&&!showCrossFloor.Value){Cancel(t,true);return;}
                    t.Panel=new Panel();
                    t.Panel.Build(p,r.LocationId,level,point,r.Mode==PreviewMode.Detail&&point!=null?Math.Clamp(4*r.ZoomFactor,.35f,20):r.ZoomFactor,r);
                    if(r.Mode==PreviewMode.Overview)t.Panel.Arrange(null,r.ZoomFactor);
                    var cb=t.Done;t.Done=null;if(cb!=null)Callback(cb,true);return;
                }catch(Exception e){log.LogWarning("DynamicMaps preview: "+e.Message);Cancel(t,true);return;}
            }
        }
        public void Tick()
        {
            if(lobby!=null){
                if(!Allowed||!ContextOk||lobby.Root==null)window?.Dispose();
                else InputLobby(lobby);
            }
            if(lobby!=null)Publish(lobby.Map,lobby.Location,lobby.Floor,lobby.Canvas,lobby.Scale,inMenuRaid);
            else if(lastFull&&fullMapRect!=null&&currentMap!=null)
                Publish(currentMap,activeAlias,selectedFullFloor,fullMapRect,fullMapRect.sizeDelta.x/currentMap.Size.x,true);
            else if(view!=null||wasOpen||ready!=IsReady)Publish(null,null,0,null,0,false);
            if(focusApplied){focusApplied=false;if(view!=null&&view.ViewId==appliedId)Notify();}
            Pump();
        }
        private long appliedId;
        public void Abort(Exception ex)
        {
            log.LogWarning("DynamicMaps API disabled for this session: "+ex.Message);
            bridge=null;window?.Dispose();foreach(var x in previews.ToArray())Cancel(x,true);ClearMarks();view=null;
        }
    }
}

