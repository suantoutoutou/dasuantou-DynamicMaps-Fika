using EFT;
using UnityEngine;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    private static int? pressedCorpseId, selectedCorpseId;
    private static Vector2 corpsePressPosition;
    private static bool corpsePressDragged;
    private static void ResetCorpseSelection(){pressedCorpseId=selectedCorpseId=null;corpsePressDragged=false;}
    private static string ReadCorpseIdentity(Player other)
    {
        string name="身份未知",category="阵营未知",role="";
        try{var n=PlainUiText(other.Profile?.Nickname??"");if(!string.IsNullOrWhiteSpace(n))name=n.Length>80?n[..80]:n;}catch{}
        try{role=other.Profile?.Info?.Settings?.Role.ToString()??"";var (kind,_)=Classify(other,role);category=kind==MarkerKind.Human?"玩家 · "+other.Side:ActorCategory(kind);}catch{}
        return "尸体所属："+name+"\n阵营："+category+(role.Length>0?"\n角色："+role:"")+"\n位置：最后记录的死亡位置";
    }
    private static int? CorpseAtMapMouse(Vector2 mouse,float scale,int floor,float factor)
    {
        if(fullPanel==null||!Hit(mouse,Vector2.zero,fullPanel.sizeDelta)||OverFullControls(mouse)||!showCorpses.Value)return null;
        int? target=null;float best=float.PositiveInfinity;
        foreach(var sample in fullHoveredSamples)
        {
            if(sample.Kind!=MarkerKind.Corpse||!sample.CorpseId.HasValue||!SampleVisible(sample))continue;
            int level=sample.FloorOverride??FloorAt(sample.Position);if(!ShowMarkerFloor(level,floor))continue;
            var center=fullPan+Project(sample.Position.x,sample.Position.z)*scale;
            if(!Hit(center,Vector2.zero,fullPanel.sizeDelta))continue;
            float r=Math.Max(6f,10f*factor*(level==floor?1f:OtherFloorScale));float d=(center-mouse).sqrMagnitude;
            if(d<=r*r&&d<best){best=d;target=sample.CorpseId;}
        }
        return target;
    }
    private static void HandleCorpseSelection(float scale,int floor,float factor)
    {
        if(!cursorReady||cancelFullUntilRelease||dragFloor||!Application.isFocused){ResetCorpseSelection();return;}
        var mouse=MouseCentered();float tolerance=Math.Max(4f,6f*factor);
        if(Input.GetMouseButtonDown(0))
        {
            pressedCorpseId=CorpseAtMapMouse(mouse,scale,floor,factor);corpsePressPosition=mouse;corpsePressDragged=false;
            if(!pressedCorpseId.HasValue)selectedCorpseId=null;
        }
        if(pressedCorpseId.HasValue&&(mouse-corpsePressPosition).sqrMagnitude>tolerance*tolerance)corpsePressDragged=true;
        if(!Input.GetMouseButtonUp(0))return;
        int? target=pressedCorpseId;pressedCorpseId=null;
        if(!target.HasValue||corpsePressDragged||CorpseAtMapMouse(mouse,scale,floor,factor)!=target)return;
        selectedCorpseId=target;
    }
    // Only reveal the clicked body, while the pointer remains on its icon. Never
    // attach a corpse to the native living-actor spectator selection.
    private static string CorpseTooltip(MarkerSample sample)
        =>sample.CorpseId.HasValue&&selectedCorpseId==sample.CorpseId?sample.Tooltip:(sample.SharedDiscovered?"队伍已发现尸体（发现时位置）":"尸体（最后记录位置）")+"\n左键点击：查看所属人物";
}

