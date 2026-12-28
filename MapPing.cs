using System.Collections.Concurrent;
using BepInEx.Configuration;
using EFT;
using Fika.Core;
using Fika.Core.Main.Factories;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Networking;
using Fika.Core.Networking.LiteNetLib;
using Fika.Core.Networking.Packets.Generic.SubPackets;
using HarmonyLib;
using UnityEngine;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    private sealed record ReceivedPing(Vector3 Position,Color Tint,string Nickname);
    private static readonly ConcurrentQueue<ReceivedPing> incomingPings=new();
    private static readonly List<MarkerSample> mapPings=new();
    private static ConfigEntry<bool> showMapPings=null!,shareMapPings=null!;
    private static float nextMapPing;
    private static bool pingReceiveHook,loggedPingIssue;
    private static readonly Color MapPingColor=new(.28f,.92f,1f,1f);
    private static void InitMapPings(ConfigFile cfg)
    {
        showMapPings=cfg.Bind("MapPings","Enabled",true,"Middle mouse in the interactive full map creates a persistent waypoint for this raid; right-click a pin to remove it locally.");
        InitPingDistanceConfig(cfg);
        shareMapPings=cfg.Bind("MapPings","ShareViaFika",true,"Send through native Fika point pings when alive or actively spectating a started raid. No custom packets.");
    }
    private static void InstallMapPingHook(Harmony harmony)
    {
        try {
            var method=AccessTools.Method(typeof(PingFactory),nameof(PingFactory.ReceivePing));
            if(method==null)throw new MissingMethodException("PingFactory.ReceivePing");
            harmony.Patch(method,postfix:new HarmonyMethod(typeof(Plugin),nameof(AfterNativePing)));
            pingReceiveHook=true;log.LogInfo("DynamicMaps: native Fika point-ping observer installed");
        } catch(Exception e){pingReceiveHook=false;log.LogWarning("DynamicMaps: incoming map pings unavailable: "+e.Message);}
    }
    // Observe native reception only. Never intercept/modify packets or retransmit incoming pings.
    public static void AfterNativePing(Vector3 __0,PingFactory.EPingType __1,Color __2,string __3)
    {
        try {if(owner==null||currentMap==null||__1!=PingFactory.EPingType.Point||!IsFinite(__0)||incomingPings.Count>=128)return;
            incomingPings.Enqueue(new(__0,__2,__3??"队友"));}catch{}
    }
    private static void ResetMapPings()
    {
        mapPings.Clear();while(incomingPings.TryDequeue(out _)){}nextMapPing=0;loggedPingIssue=false;
    }
    private const int MaxMapPings=128;
    private static void AddMapPing(Vector3 pos,int floor,Color tint,string name,bool approximate,bool own=false)
    {
        if(!InMap(pos)||mapPings.Count>=MaxMapPings)return;
        name=PlainUiText(name);if(name.Length>36)name=name[..36];
        if(!float.IsFinite(tint.r)||!float.IsFinite(tint.g)||!float.IsFinite(tint.b))tint=MapPingColor;
        tint=new Color(Math.Clamp(tint.r,0f,1f),Math.Clamp(tint.g,0f,1f),Math.Clamp(tint.b,0f,1f),1);
        string description=name+"\n地图标点 · 右键移除（本机）"+(approximate?"\n标点高度为楼层估算，不代表实际地面高度":"");
        // Ignore duplicate same-sender pins within half a meter on the same floor.
        if(mapPings.Any(p=>p.OwnPing==own&&p.FloorOverride==floor&&p.Name==name&&(p.Position-pos).sqrMagnitude<.25f))return;
        mapPings.Add(new MarkerSample(pos,float.NaN,MarkerKind.Ping,name,tint,floor,description,OwnPing:own));
    }
    private static IEnumerable<MarkerSample> CurrentMapPings()
    {
        if(!showMapPings.Value)yield break;
        foreach(var p in mapPings)yield return p;
    }
    private static void RefreshMapPings()
    {
        while(incomingPings.TryDequeue(out var p))
            if(InMap(p.Position))AddMapPing(p.Position,FloorAt(p.Position),p.Tint,p.Nickname+" · 标点",false);
    }
    private static void RemoveMapPing(Vector2 mouse,float scale,int selectedFloor)
    {
        float factor=Math.Max(.25f,Screen.height/1080f),best=float.PositiveInfinity;int index=-1;
        for(int i=mapPings.Count-1;i>=0;i--)
        {
            var p=mapPings[i];int level=p.FloorOverride??FloorAt(p.Position);
            if(!ShowMarkerFloor(level,selectedFloor))continue;
            Vector2 center=fullPan+Project(p.Position.x,p.Position.z)*scale;
            if(!Hit(center,Vector2.zero,fullPanel!.sizeDelta))continue;
            float distance=(center-mouse).sqrMagnitude;
            float radius=18f*factor*(level==selectedFloor?1f:OtherFloorScale);
            // When pins overlap exactly prefer the selected floor, then the newest.
            if(distance>radius*radius)continue;
            float score=distance+(level==selectedFloor?0f:1f);
            if(score<best){best=score;index=i;}
        }
        if(index<0)return;
        mapPings.RemoveAt(index);log.LogInfo("DynamicMaps: map waypoint removed locally");
    }
    // Inverse of Project: centered projected coordinates -> world X/Z.
    private static Vector2 Unproject(Vector2 p)
    {
        Vector2 q=currentMap!.Rotation switch {90f=>new(p.y,-p.x),180f=>new(-p.x,-p.y),270f=>new(-p.y,p.x),_=>p};
        return q+WorldCenter;
    }
    private static bool TryPingHeight(Vector2 world,int selected,float playerY,out Vector3 pos)
    {
        // Map artwork does not encode exact surface elevation. Prefer actual local Y when it
        // resolves to the requested level; otherwise choose a verified region height.
        var map=currentMap!;pos=new(world.x,playerY,world.y);
        if(IsFinite(pos)&&map.Floor(pos)==selected)return true;
        var level=map.Levels.FirstOrDefault(l=>l.Level==selected);
        if(level==null)return false;
        foreach(var box in level.Bounds.OrderByDescending(b=>b.Priority).ThenBy(b=>b.Volume)){
            if(world.x<box.Min.x||world.x>box.Max.x||world.y<box.Min.z||world.y>box.Max.z)continue;
            float lo=box.Min.y,hi=box.Max.y;if(hi-lo<=.002f)continue;
            foreach(float y in new[]{Math.Clamp(playerY,lo+.001f,hi-.001f),(lo+hi)*.5f,lo+Math.Min(1f,(hi-lo)*.5f),hi-Math.Min(1f,(hi-lo)*.5f)}){
                if(!float.IsFinite(y)||Math.Abs(y)>1000f)continue;
                var p=new Vector3(world.x,y,world.y);
                if(map.Floor(p)==selected){pos=p;return true;}
            }
        }
        // Legacy Factory uses height thresholds instead of region boxes.
        if(map.Factory){float y=selected switch {-1=>-2f,0=>1f,1=>4f,2=>7f,_=>playerY};pos=new(world.x,y,world.y);return map.Floor(pos)==selected;}
        pos=new(world.x,playerY,world.y);return false;
    }
    private static void HandleMapPing(float scale,int selectedFloor,Vector3 playerPos,Player me)
    {
        if(!showMapPings.Value||!cursorReady||cancelFullUntilRelease||dragFloor||draggingMap||fullPanel==null||currentMap==null)return;
        bool remove=Input.GetMouseButtonDown(1);
        if(!remove&&!Input.GetMouseButtonDown(2))return;
        Vector2 mouse=MouseCentered();float now=Time.realtimeSinceStartup;
        if(!Hit(mouse,Vector2.zero,fullPanel.sizeDelta)||OverFullControls(mouse)||!float.IsFinite(scale)||scale<=0)return;
        if(remove){RemoveMapPing(mouse,scale,selectedFloor);return;}
        if(now<nextMapPing||mapPings.Count>=MaxMapPings)return;
        Vector2 image=(mouse-fullPan)/scale;
        if(!Hit(image,Vector2.zero,ImageSize))return;
        Vector2 world=Unproject(image);
        bool verifiedFloor=TryPingHeight(world,selectedFloor,playerPos.y,out var pos);
        if(!IsFinite(pos)||!InMap(pos))return;
        nextMapPing=now+.65f;
        bool shared=false;
        bool canShare=spectatorView||(me.HealthController!=null&&me.HealthController.IsAlive);
        if(!TutorialSessionActive&&shareMapPings.Value&&verifiedFloor&&canShare)
        {
            try {
                var network=FikaGlobals.NetworkManager;
                if(network!=null&&(network is not FikaClient client||(client.Started&&client.ServerConnection!=null))&&FikaPlugin.Instance.Settings.UsePingSystem.Value)
                {
                    string nick=me.Profile?.Nickname??"Player";
                    var packet=new PingPacket(pos,PingFactory.EPingType.Point,MapPingColor,nick,"");
                    network.SendGenericPacket(in packet,DeliveryMethod.ReliableOrdered,true);
                    shared=true;
                }
            }catch(Exception e){if(!loggedPingIssue){loggedPingIssue=true;log.LogWarning("DynamicMaps: Fika ping send failed; local marker kept: "+e.Message);}}
        }
        AddMapPing(pos,selectedFloor,MapPingColor,shared?"我的标点 · Fika":"我的标点 · 本地",true,own:true);
        log.LogInfo($"DynamicMaps: map waypoint floor={selectedFloor}; position={pos}; shared={shared}; receiveHook={pingReceiveHook}; heightEstimated=true");
    }
}
