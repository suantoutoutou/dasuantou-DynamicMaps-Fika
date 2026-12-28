using BepInEx.Configuration;
using EFT.Interactive.SecretExfiltrations;
using Fika.Core.Main.GameMode;
using Fika.Core.Main.Players;
using HarmonyLib;
using System.Text.Json;
using UnityEngine;

namespace Suantou.DynamicMaps;
public sealed partial class Plugin
{
    private sealed record ExitRoute(string Kind,string Key,string Side,float[]? P,string Label,string Hint,string Item,int? Floor,bool NativeOnly=false,bool Center=false)
    {
        public bool Secret=>Kind is "secret" or "dynamic";
        public bool Applies(bool scav)=>Side=="B"||Side=="C"||Side==(scav?"S":"P");
        public Vector3? Location=>P is {Length:3}?new Vector3(P[0],P[2],P[1]):null;
        public bool Matches(string key)=>Key.Equals(key.Trim(),StringComparison.OrdinalIgnoreCase);
        public string Group=>Side switch {"C"=>"PMC + Scav","S"=>"Scav","P"=>"PMC",_=>"PMC / Scav"};
    }
    private static readonly Dictionary<string,ExitRoute[]> exitIndex=new(StringComparer.OrdinalIgnoreCase);
    private static ExitRoute[] SceneRoutes()=>exitIndex.TryGetValue(activeAlias,out var list)?list:Array.Empty<ExitRoute>();
    private static bool RouteSecretsPresent()=>SceneRoutes().Any(r=>r.Secret);
    private static void ReadRouteIndex()
    {
        exitIndex.Clear();
        try{
            var json=File.ReadAllText(Path.Combine(assets,"ExitRoutes.json"));
            var index=JsonSerializer.Deserialize<Dictionary<string,ExitRoute[]>>(json);
            if(index!=null)foreach(var (a,rows) in index)
                exitIndex[a]=rows.Where(r=>r.Kind is "exit" or "secret" or "dynamic" or "story").ToArray();
        }catch(Exception ex){log.LogWarning("DynamicMaps: exit references unavailable: "+ex.Message);}
    }
    private static ConfigEntry<bool> showExitReferences=null!;
    private static readonly HashSet<string> mappedExits=new(StringComparer.OrdinalIgnoreCase);
    private static bool warnedSecret;
    private static void WarnSecret(Exception e){
        if(warnedSecret)return;
        warnedSecret=true;log.LogWarning("DynamicMaps: using static secret exit references: "+e.Message);
    }
    private static bool SameRouteSpot(Vector3 a, Vector3 b)=>Math.Abs(a.y-b.y)<4.5f && HorizontalDistanceSquared(a,b)<16f;
    private static void ScanExits(CoopGame game,FikaPlayer me)
    {
        exitSamples.Clear();mappedExits.Clear();
        string side=me.Side.ToString();
        bool scav=side=="Savage"||side=="Scav";
        var routes=SceneRoutes().Where(r=>r.Applies(scav)).ToArray();
        try{ReadNormalExits(game,me,routes);}catch(Exception e){
            if(!exitsFault)log.LogWarning("DynamicMaps: normal exit read failed, retaining references: "+e.Message);
            exitsFault=true;
        }
        if(side is not ("Savage" or "Scav" or "Bear" or "Usec" or "BEAR" or "USEC"))return;
        if(routes.Any(r=>r.Secret)&&!InLabyrinth())
        {
            var seen=new HashSet<int>();
            void Add(SecretExfiltrationPoint point,bool selected)
            {
                try{
                    if(point==null||!seen.Add(point.GetInstanceID()))return;
                    string key=point.Settings?.Name??"";
                    var r=routes.FirstOrDefault(r=>r.Secret&&(r.Matches(key)||r.Matches(point.name??"")||
                        (r.Key=="interchange_secret_extraction_quest"&&(key.Equals("ex_interchange_secret_basement",StringComparison.OrdinalIgnoreCase)||key.Equals("interchange_secret_extraction",StringComparison.OrdinalIgnoreCase)))));
                    // Never guess which of the two Voron exits is present from the shared note.
                    if(r==null&&(key.Length==0||activeAlias.Equals("Interchange",StringComparison.OrdinalIgnoreCase))){
                        var matches=routes.Where(x=>x.Secret&&x.Item.Length>0&&x.Item==point.SecretTransferItemRequirement?.Id).Take(2).ToArray();
                        if(matches.Length==1)r=matches[0];
                    }
                    if(r==null||mappedExits.Contains(r.Key)||mappedExits.Contains(key.Trim()))return;
                    var pos=point.transform.position;
                    if(!InMap(pos)||pos.sqrMagnitude<.001f)return;
                    if(r.Location is Vector3 expected&&HorizontalDistanceSquared(expected,pos)>10000f&&!selected)return;
                    bool native=selected&&point.gameObject.activeInHierarchy&&key.Length>0;
                    string status=native?point.Status.ToString():"";
                    string state=status switch {"RegularMode"=>"常规","Countdown"=>"撤离倒计时","UncompleteRequirements"=>"条件未满足","Hidden"=>"未发现（秘密撤离）","NotPresent"=>"未开放/未发现",_=>"秘密撤离（参考）"};
                    if(status.Length==0&&!showExitReferences.Value)return;
                    var detail=native?ExitDetails(point,r.Key,r.Label,state,me.Profile?.Id??""):r.Label+"\n"+state;
                    if(showExitDetails.Value)detail+="\n"+r.Group+" · "+r.Hint;
                    if(!native)detail+="\n本局可用性以游戏为准";
                    Color tint=status=="RegularMode"?new(.35f,.90f,.55f,1f):status=="NotPresent"?new(.52f,.55f,.58f,1f):new(1f,.78f,.28f,1f);
                    if(exitSamples.Count<MaxMarkers){
                        exitSamples.Add(new(pos,float.NaN,MarkerKind.Exit,r.Label+" · "+state,tint,r.Floor??FloorAt(pos),detail));
                        mappedExits.Add(r.Key);
                    }
                }catch(Exception e){WarnSecret(e);}
            }
            try{
                var manager=game.GameController?.ExfilManager;
                if(manager!=null&&AccessTools.Field(manager.GetType(),"_secretExfiltrationPoints")?.GetValue(manager) is SecretExfiltrationPoint[] selected)
                    foreach(var p in selected)Add(p,true);
            }catch(Exception e){WarnSecret(e);}
            if(showExitReferences.Value)foreach(var p in SceneObjects<SecretExfiltrationPoint>())Add(p,false);
        }
        if(!showExitReferences.Value)return;
        foreach(var r in routes)
        {
            if(r.NativeOnly||mappedExits.Contains(r.Key)||r.Location is not Vector3 p||!InMap(p)||exitSamples.Count>=MaxMarkers)continue;
            if(r.Secret&&InLabyrinth())continue;
            if(exitSamples.Any(s=>s.Name.StartsWith(r.Label+" ·",StringComparison.Ordinal)&&SameRouteSpot(s.Position,p)))continue;
            string label=r.Kind=="story"?"剧情撤离（参考）":r.Secret?"秘密撤离（参考）":"撤离参考";
            var detail=r.Label+"\n"+r.Group+" · "+label+(showExitDetails.Value&&r.Hint.Length>0?"\n"+r.Hint:"")+"\n本局未确认，不能据此判断开放";
            Color color=r.Secret?new(1f,.78f,.28f,1f):new(.55f,.59f,.62f,1f);
            exitSamples.Add(new(p,float.NaN,MarkerKind.Exit,r.Label+" · "+label,color,r.Floor??FloorAt(p),detail));
        }
    }
}
