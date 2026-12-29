using System.Text.Json;
using System.Text.RegularExpressions;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using EFT.Vehicle;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Fika.Core.Main.Players;
using UnityEngine;
using UObject=UnityEngine.Object;
using RaidSwitch=EFT.Interactive.Switch;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    // Offline metadata extracted from the user's installed SPT database. Positions always
    // come from live scene objects or explicitly labelled community reference markers.
    private sealed record QuestZone(string Zone,string Condition,string Parent,string Kind,string Text);
    private sealed record QuestItemObjective(string Template,string Condition,string Parent,string Name,string Text="");
    private sealed record QuestDefinition(string Name,QuestZone[] Zones,QuestItemObjective[] Items,string NameSource="");
    private sealed record ExitRule(string Kind,string Id,int Count,string Tip);
    private sealed record RaidMetadata(Dictionary<string,QuestDefinition> QuestZones,Dictionary<string,Dictionary<string,ExitRule[]>> ExitRules,Dictionary<string,string> Tips,Dictionary<string,string> Items);
    private static RaidMetadata? raidMetadata;
    private static readonly Dictionary<string,string> localizedTips=new(StringComparer.OrdinalIgnoreCase);
    private static ConfigEntry<bool> showSwitches=null!,showLightSwitches=null!,showOtherSwitches=null!,showTechnicalDetails=null!,showQuests=null!,showQuestAreas=null!,showBtr=null!,showExitDetails=null!;
    private static readonly Color SwitchTint=new(1f,.83f,.27f,1f), QuestTint=new(.36f,.83f,1f,1f), BtrTint=new(.40f,1f,.49f,1f);
    private static readonly List<MarkerSample> switchSamples=new(),questSamples=new(),btrSamples=new();
    private static IReadOnlyList<RaidSwitch> liveSwitches=>SceneObjects<RaidSwitch>();
    private static IReadOnlyList<TriggerWithId> liveTriggers=>SceneObjects<TriggerWithId>();
    private static readonly Dictionary<string,List<string>> switchLinks=new(StringComparer.Ordinal);
    private static float nextSwitchRead,nextQuestRead,nextBtrRead,nextBtrSearch;
    private static BTRView? cachedBtr;
    private static bool loggedSwitchScan,loggedQuestScan,loggedBtr,loggedSwitchError,loggedQuestError,loggedBtrError,loggedRequirementError;
    private static string activeAlias="";

    private static void InitRaidDetails(ConfigFile cfg)
    {
        showSwitches=cfg.Bind("Markers","ShowSwitches",true,"Show essential map switches and true exit-linked devices on supported maps.");
        showLightSwitches=cfg.Bind("Markers","ShowLightSwitches",false,"Show ordinary lighting switches. Off by default; power/exit switches and quest targets are retained.");
        showOtherSwitches=cfg.Bind("Markers","ShowOtherSwitches",false,"Show nonessential/unknown interactives (ordinary elevators, card readers, generic Use/Move). Exit-linked devices and known critical switches are retained; lighting is controlled separately.");
        showTechnicalDetails=cfg.Bind("Markers","ShowTechnicalDetails",false,"Show internal switch and quest IDs in tooltips for debugging only.");
        showQuests=cfg.Bind("Markers","ShowQuestObjectives",true,"Show live trigger positions matching the local player's started quests. Not all quest items/objectives have a trigger.");
        showQuestAreas=cfg.Bind("Markers","ShowQuestAreas",true,"Show approximate collider bounding rectangles for matched quest triggers on full map.");
        showBtr=cfg.Bind("Markers","ShowBTR",true,"Show the active BTRView position on maps where it exists; never a guessed route.");
        showExitDetails=cfg.Bind("Markers","ShowExitDetails",true,"Show concise native requirements and labelled database fallback in full-map tooltips.");
    }
    private static void ReadRaidMetadata()
    {
        try {
            raidMetadata=JsonSerializer.Deserialize<RaidMetadata>(File.ReadAllText(Path.Combine(assets,"RaidDetails.json")));
            localizedTips.Clear();
            if(raidMetadata!=null){foreach(var pair in raidMetadata.Tips)if(!localizedTips.ContainsKey(pair.Key))localizedTips[pair.Key]=pair.Value;}
            if(raidMetadata!=null) log.LogInfo($"DynamicMaps: raid metadata quests={raidMetadata.QuestZones.Count}; exit maps={raidMetadata.ExitRules.Count}");
        } catch(Exception ex) {raidMetadata=null;localizedTips.Clear();log.LogWarning("DynamicMaps: optional quest/exit metadata unavailable: "+ex.Message);}
    }
    private static void ResetRaidDetails()
    {
        switchSamples.Clear(); questSamples.Clear(); btrSamples.Clear(); switchLinks.Clear(); cachedBtr=null;
        nextSwitchRead=nextQuestRead=nextBtrRead=nextBtrSearch=0;
        loggedSwitchScan=loggedQuestScan=loggedBtr=loggedSwitchError=loggedQuestError=loggedBtrError=loggedRequirementError=false;
    }
    // Unity legacy Text has rich text disabled; never expose TMP markup to the player.
    private static readonly Regex UiTags=new(@"</?(?:color|b|i|s|strike|strikethrough|u|size|font|font-weight|mark|alpha|align|width|voffset|space|nobr|noparse|link|style|cspace|mspace|indent|line-height|lowercase|uppercase|smallcaps|sub|sup|sprite)(?:\s*=[^<>]*|\s+[^<>]*)?\s*/?>",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    private static readonly Regex StrikeAmount=new(@"<s(?:\s+[^<>]*)?>\s*([0-9][0-9, ]*)\s*</s>",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    private static string PlainUiText(string? text)
    {
        if(string.IsNullOrWhiteSpace(text))return "";
        if(text.IndexOf('<')<0)return text.Replace("\r","").Trim();
        return UiTags.Replace(Regex.Replace(text,@"<br\s*/?>","\n",RegexOptions.IgnoreCase),"").Replace("\r","").Trim();
    }
    private static string TipText(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return "";
        return PlainUiText(localizedTips.TryGetValue(value.Trim(),out var localized)?localized:value);
    }
    private static string SwitchKey(string? value)=>Regex.Replace((value??"").ToLowerInvariant(),@"[^a-z0-9\u3400-\u9fff]", "");
    private static bool IsLightSwitch(params string[] candidates)
    {
        foreach(var value in candidates){string k=SwitchKey(value);if(k.Contains("togglelight")||k.Contains("lighttoggle")||k.Contains("lightswitch")||k.Contains("switchlight")||k.Contains("照明开关")||k.Contains("灯光开关")||k is "开灯" or "关灯" or "开关灯")return true;}
        return false;
    }
    // Exact community names and native context-menu keys, not generic words guessed
    // to mean a specific mechanism. Use = a generic interaction unless identified.
    private static string KnownSwitchLabel(string? raw)
    {
        string k=SwitchKey(raw);
        if(IsLightSwitch(raw??""))return "照明开关";
        return k switch {
            "zb013switch" or "tippowercustomslever" or "exfilcustomslever"=>"ZB-1013 电源开关",
            "mainpowerswitch" or "tippowermall"=>"主电源开关",
            "saferoomurinalswitch" or "tipmoveurinal"=>"翻开小便池后刷 #11SR",
            "2ndflooralarmconsole"=>"二楼警报控制台", "1stflooralarmconsole"=>"一楼警报控制台",
            "insidesaferoomexfilswitch"=>"安全屋内关门撤离按钮",
            "object14containerswitch" or "tippowersomething"=>"14 号集装箱电源开关",
            "bunkerhermeticdoorpower" or "exfilbunkerpower"=>"地堡密封门电源",
            "d2powerswitch" or "tippowerd2" or "exfilbunkerd2power"=>"D-2 电源开关",
            "d2openswitch" or "tippressd2" or "exfilbunkerd2button"=>"D-2 开门开关",
            "medicalblockelevatorpower"=>"医疗区电梯电源", "mainelevatorpowerbutton"=>"主电梯电源按钮",
            "openparkinggate"=>"停车场闸门开关", "waterlevelswitch" or "exfilbuttonpump"=>"水泵/水位开关",
            "disableparkinggatealarm" or "tipdisablealarm"=>"关闭警报开关",
            "alarmswitch"=>"警报开关", "firetrapswitch"=>"火焰陷阱开关", "toxicpooltrapswitch"=>"毒池陷阱开关",
            "shotguntrapswitch"=>"霰弹陷阱开关", "toxicpuddleswitch"=>"毒水开关", "steamtrapswitch"=>"蒸汽陷阱开关",
            "callbutton" or "callbutton1" or "exfilbuttoncall" or "exfilelevatorcall"=>"电梯呼叫按钮",
            "floorbutton" or "floorbutton1" or "exfilelevatorfloor"=>"电梯楼层按钮",
            "exfilbuttonelevator"=>"电梯开门按钮", "exfilelevatorpower"=>"电梯电源开关",
            "exfilbuttonfloor" or "errorbutton"=>"交互按钮", "exfilbuttongates" or "exfilgatesopen"=>"大门开关",
            "exfilbuttonannouncer"=>"广播关闭开关", "power"=>"电源开关", "reset"=>"重置开关",
            "outerswitcher"=>"外部开关", "innerswitcher"=>"内部开关", "railingdoor1"=>"栏杆门开关",
            "safeswitch"=>"黑卡交互（用途未确认）", "safeswitcher"=>"开启交互装置", "enablepanelswitch"=>"通行证交互装置",
            "tipclosedoorandleave"=>"关门离开开关", "exfilswitch"=>"密闭门开关",
            _=>""};
    }
    private static bool ContainsChinese(string value)=>value.Any(c=>c>=0x3400&&c<=0x9fff);
    private static bool GenericInteraction(string value)=>SwitchKey(value) is "" or "use" or "move" or "interact" or "open" or "close" or "switch" or "button" or "使用" or "移动" or "互动" or "打开" or "关闭" or "开关";
    private static string SwitchLabel(string name)
    {
        string known=KnownSwitchLabel(name);if(known.Length>0)return known;
        string tip=TipText(name);return ContainsChinese(tip)&&!GenericInteraction(tip)?tip:"交互装置";
    }
    // Explicit allow-list of useful independent mechanisms. Do not promote an
    // unknown button simply because it is close to a community marker.
    private static bool EssentialSwitch(string label)=>label is
        "ZB-1013 电源开关" or "主电源开关" or "翻开小便池后刷 #11SR" or "二楼警报控制台" or "一楼警报控制台" or
        "安全屋内关门撤离按钮" or "14 号集装箱电源开关" or "地堡密封门电源" or "D-2 电源开关" or "D-2 开门开关" or
        "医疗区电梯电源" or "主电梯电源按钮" or "停车场闸门开关" or "水泵/水位开关" or "关闭警报开关" or
        "警报开关" or "火焰陷阱开关" or "毒池陷阱开关" or "霰弹陷阱开关" or "毒水开关" or "蒸汽陷阱开关" or
        "电梯电源开关" or "大门开关" or "广播关闭开关" or "关门离开开关" or "密闭门开关";
    private static bool ShouldShowSwitch(string label,bool linked=false)
    {
        if(IsLightSwitch(label))return showLightSwitches.Value;
        return linked||EssentialSwitch(label)||showOtherSwitches.Value;
    }
    private static MarkerSample StaticSwitchForUi(MarkerSample sample)=>showTechnicalDetails.Value?sample:sample with {Tooltip=sample.Name+"\n地图参考位置"};
    private static string LiveSwitchLabel(string name,string id,string rawTip,string rawExitTip,string parent)
    {
        if(activeAlias.Equals("interchange",StringComparison.OrdinalIgnoreCase)){
            if(id.EndsWith("Shopping_Mall_DesignStuff_00060",StringComparison.OrdinalIgnoreCase))return "安全屋内关门撤离按钮";
            if(id.EndsWith("Shopping_Mall_DesignStuff_00061",StringComparison.OrdinalIgnoreCase))return "14 号集装箱电源开关";
            if(id.EndsWith("Shopping_Mall_DesignStuff_00064",StringComparison.OrdinalIgnoreCase))return "翻开小便池后刷 #11SR";
        }
        if(activeAlias.Equals("tarkovstreets",StringComparison.OrdinalIgnoreCase)&&id.Equals("switch_City_NW_03_DesignStuff_00006",StringComparison.OrdinalIgnoreCase))return "电梯交互按钮";
        foreach(var raw in new[]{rawTip,rawExitTip,name,id}){
            // TIP_MOVE_URINAL is only an independent useful switch at Interchange.
            // Reused generic Move prompts elsewhere are not proof of a safe-room mechanism.
            string known=KnownSwitchLabel(raw);
            if(known=="翻开小便池后刷 #11SR"&&!activeAlias.Equals("interchange",StringComparison.OrdinalIgnoreCase))continue;
            if(known.Length>0&&known!="交互按钮")return known;
        }
        foreach(var raw in new[]{id,name,parent}){string k=SwitchKey(raw);if(k.Contains("elevator")||k.Contains("liftbutton")||k.Contains("callbutton")||k.Contains("floorbutton"))return "电梯交互按钮";}
        foreach(var raw in new[]{rawTip,rawExitTip,name}){string localized=TipText(raw);if(ContainsChinese(localized)&&!GenericInteraction(localized))return localized;}
        return "交互装置（未识别）";
    }
    private static string SwitchState(string raw)=>raw switch {"Shut"=>"关闭", "Open"=>"打开", "Locked"=>"锁定", "Interacting"=>"交互中", "Breaching"=>"破门中", "Destroyed"=>"损坏", _=>"未识别（"+raw+"）"};
    private static bool OpaqueQuestId(string? value)=>string.IsNullOrWhiteSpace(value)||Regex.IsMatch(value.Trim(),@"^[a-fA-F0-9]{24}(?:\s+(?:name|description))?$",RegexOptions.IgnoreCase);
    private static string QuestTitle(QuestDefinition def)=>OpaqueQuestId(def.Name)?"任务目标":PlainUiText(def.Name);
    private static string TrimLabel(string s,int max=48){if(uiEnglish)s=Ui(s);return s.Length>max?s[..max]+"…":s;}
    private static float HorizontalDistanceSquared(Vector3 a,Vector3 b)=>(a.x-b.x)*(a.x-b.x)+(a.z-b.z)*(a.z-b.z);
    private static void RefreshRaidDetails(FikaPlayer me,float now)
    {
        if((showSwitches.Value||showExitDetails.Value||showQuests.Value)&&now>=nextSwitchRead&&TryClaimDetailWork())
        {
            nextSwitchRead=now+2f;var started=PerfStart();
            try {ScanSwitches(now);}catch(Exception ex){switchSamples.Clear();switchLinks.Clear();if(!loggedSwitchError){loggedSwitchError=true;log.LogWarning("DynamicMaps: live switches unavailable; static references retained: "+ex.Message);}switchSamples.AddRange(currentMap!.Switches.Where(x=>ShouldShowSwitch(x.Name)).Select(StaticSwitchForUi));}
            finally{RecordMapWork(PerfPart.Switches,started);}
        }
        if(!showSwitches.Value&&!showExitDetails.Value&&!showQuests.Value){switchSamples.Clear();switchLinks.Clear();}
        if(showQuests.Value&&raidMetadata!=null&&now>=nextQuestRead&&TryClaimDetailWork())
        {
            nextQuestRead=now+3f;var started=PerfStart();
            try {ScanQuests(me,now);}catch(Exception ex){questSamples.Clear();if(!loggedQuestError){loggedQuestError=true;log.LogWarning("DynamicMaps: quest objectives unavailable: "+ex.Message);}}
            finally{RecordMapWork(PerfPart.Quests,started);}
        }
        if(!showQuests.Value)questSamples.Clear();
        if(showBtr.Value&&now>=nextBtrRead)
        {
            // Non-BTR maps do not perform repeated global vehicle discovery.
            nextBtrRead=now+(BtrStopMap()!=null||cachedBtr!=null?Safe(markerRefresh.Value,.15f,.10f,1f):5f);var started=PerfStart();
            try {ScanBtr(now);}catch(Exception ex){nextBtrRead=now+3f;btrSamples.Clear();cachedBtr=null;if(!loggedBtrError){loggedBtrError=true;log.LogWarning("DynamicMaps: BTR read failed (other markers unaffected): "+ex.Message);}}
            finally{RecordMapWork(PerfPart.Btr,started);}
        }
        if(!showBtr.Value)btrSamples.Clear();
    }
    private static void ScanSwitches(float now)
    {
        switchSamples.Clear();switchLinks.Clear();
        var references=currentMap!.Switches;
        var matched=new HashSet<int>();var seen=new HashSet<int>();int liveCount=0,hiddenLights=0,hiddenOther=0;
        foreach(var sw in liveSwitches)
        {
            try {
                if(sw==null||!sw.gameObject.activeInHierarchy||!seen.Add(sw.GetInstanceID()))continue;
                var p=sw.transform.position;if(!IsFinite(p))continue;
                string rawName=sw.name??"";string id=sw.Id??"";string rawTip=sw.ContextMenuTip??"";string rawExitTip=sw.ExtractionZoneTip??"";
                var exit=sw.ExfiltrationPoint;
                // Keep the complete liveSwitches list for quest matching: filtering is
                // only about yellow switch markers, never about quest eligibility.
                bool light=IsLightSwitch(rawTip)||(exit==null&&KnownSwitchLabel(rawTip).Length==0&&IsLightSwitch(rawName,id));
                if(light&&!showLightSwitches.Value){hiddenLights++;continue;}
                string parent=sw.transform.parent!=null?sw.transform.parent.name??"":"";
                string name=light?"照明开关":LiveSwitchLabel(rawName,id,rawTip,rawExitTip,parent);
                bool linked=exit!=null;
                if(!ShouldShowSwitch(name,linked)){hiddenOther++;continue;}
                // Deduplicate only compatible visible labels; an unrelated nearby
                // ambient button must not erase a known static power switch.
                int nearest=-1;float best=16f;
                for(int i=0;i<references.Length;i++){
                    if(matched.Contains(i)||!ShouldShowSwitch(references[i].Name)||Math.Abs(references[i].Position.y-p.y)>3f)continue;
                    if(!string.Equals(name,references[i].Name,StringComparison.Ordinal))continue;
                    float d=HorizontalDistanceSquared(references[i].Position,p);if(d<best){best=d;nearest=i;}
                }
                if(nearest>=0)matched.Add(nearest);
                if(linked&&!EssentialSwitch(name)&&(name=="交互装置（未识别）"||GenericInteraction(name)))name="撤离相关开关";
                if(linked){string key=exit!.Settings.Name??"";if(key.Length>0){if(!switchLinks.TryGetValue(key,out var names))switchLinks[key]=names=new();if(!names.Contains(name))names.Add(name);}}
                if(!InMap(p))continue;
                string state=SwitchState(sw.DoorState.ToString());
                string detail=name+"\n状态："+state;
                if(name=="重置开关")detail+="\n原生重置交互；具体重置对象未确认"+(linked?"\n关联撤离点："+ExitName(exit!.Settings.Name??"").Chinese:"");
                if(showTechnicalDetails.Value){
                    if(rawTip.Length>0)detail+="\n操作键："+rawTip;
                    if(rawExitTip.Length>0)detail+="\n撤离提示："+rawExitTip;
                    if(id.Length>0)detail+="\nID: "+id;
                }
                switchSamples.Add(new(p,float.NaN,MarkerKind.Switch,TrimLabel(name),SwitchTint,null,detail));liveCount++;
            }catch(Exception ex){if(!loggedSwitchError){loggedSwitchError=true;log.LogWarning("DynamicMaps: one switch skipped: "+ex.Message);}}
        }
        for(int i=0;i<references.Length;i++)if(!matched.Contains(i)&&ShouldShowSwitch(references[i].Name))switchSamples.Add(StaticSwitchForUi(references[i]));
        if(!loggedSwitchScan){loggedSwitchScan=true;log.LogInfo($"DynamicMaps: switches scene={liveSwitches.Count}, in map={liveCount}, hidden lights={hiddenLights}, hidden nonessential={hiddenOther}, static fallback={switchSamples.Count-liveCount}");}
    }
    private static bool IsCompleted(EFT.Quests.QuestStatusData q,string id)
    {
        // MongoID(string) and HashSet<MongoID>.Contains exist in the uploaded interop.
        return id.Length==24 && id.All(Uri.IsHexDigit) && q.CompletedConditions!=null && q.CompletedConditions.Contains(new MongoID(id));
    }
    private static void ScanQuests(FikaPlayer me,float now)
    {
        questSamples.Clear();var profile=me.Profile;if(profile==null||profile.QuestsData==null||raidMetadata==null)return;
        var active=new Dictionary<string,List<string>>(StringComparer.Ordinal);var activeItems=new Dictionary<string,List<string>>(StringComparer.OrdinalIgnoreCase);int activeQuests=0;
        var quests=profile.QuestsData;
        for(int i=0;i<quests.Count;i++)
        {
            var q=quests[i];if(q==null||q.Status.ToString()!="Started"||string.IsNullOrEmpty(q.Id)||!raidMetadata.QuestZones.TryGetValue(q.Id,out var def))continue;
            activeQuests++;
            foreach(var zone in def.Zones)
            {
                if(IsCompleted(q,zone.Condition)||IsCompleted(q,zone.Parent))continue;
                if(!active.TryGetValue(zone.Zone,out var descriptions))active[zone.Zone]=descriptions=new();
                string goal=GoalLabel(q.Id,zone.Condition,zone.Text);
                string title=EnglishField("quest/"+q.Id,QuestTitle(def));
                bool useGoalInLabel=(def.NameSource=="objective"||def.NameSource=="chapter")&&goal.Length>0;
                var text=title+" · "+(useGoalInLabel?goal:zone.Kind)+(goal.Length>0&&!useGoalInLabel?"\n"+goal:"");
                if(!descriptions.Contains(text))descriptions.Add(text);
            }
            foreach(var item in def.Items)
            {
                if(IsCompleted(q,item.Condition)||IsCompleted(q,item.Parent))continue;
                if(!activeItems.TryGetValue(item.Template,out var descriptions))activeItems[item.Template]=descriptions=new();
                string title=EnglishField("quest/"+q.Id,QuestTitle(def)),goal=GoalLabel(q.Id,item.Condition,item.Text),itemName=ItemLabel(item.Template,OpaqueQuestId(item.Name)?"任务物品":item.Name);
                string text=title+" · 寻找："+itemName+(goal.Length>0?"\n"+goal:"");
                if(!descriptions.Contains(text))descriptions.Add(text);
            }
        }
        if(active.Count==0&&activeItems.Count==0)return;
        var seen=new HashSet<int>();
        foreach(var trigger in liveTriggers)
        {
            try {
                if(trigger==null||!trigger.gameObject.activeInHierarchy||!seen.Add(trigger.GetInstanceID()))continue;
                string id=trigger.Id??"";
                if(!active.TryGetValue(id,out var descriptions)){var place=trigger.TryCast<PlaceItemTrigger>();if(place!=null){id=place.TriggerId??"";active.TryGetValue(id,out descriptions);}}
                if(descriptions==null||descriptions.Count==0)continue;
                Vector3 p=trigger.transform.position;Vector2? area=null;
                // Collider.bounds is an axis-aligned bounding box, not the exact trigger shape.
                var col=trigger.GetComponent<Collider>();
                if(col!=null && col.enabled){var b=col.bounds;var sz=b.size;if(InMap(b.center)&&IsFinite(sz)&&sz.x>.25f&&sz.z>.25f&&sz.x<200&&sz.z<200){p=b.center;area=new Vector2(sz.x,sz.z);}}
                if(!InMap(p))continue;
                string label=TrimLabel(descriptions[0].Split('\n')[0],36)+(descriptions.Count>1?$" +{descriptions.Count-1}":"");
                string detail=string.Join("\n",descriptions.Take(5))+(descriptions.Count>5?"\n…":"");
                if(area.HasValue)detail+="\n标记区域为近似范围";
                else detail+="\n前往标记位置";
                if(showTechnicalDetails.Value)detail+="\n区域 ID："+id;
                questSamples.Add(new(p,float.NaN,MarkerKind.Quest,label,QuestTint,null,detail,area));
            }catch(Exception ex){if(!loggedQuestError){loggedQuestError=true;log.LogWarning("DynamicMaps: one quest trigger skipped: "+ex.Message);}}
        }
        int matchedZones=questSamples.Count;
        // A subset of zone conditions point directly at interactive switches.
        foreach(var sw in liveSwitches)
        {
            try {
                if(sw==null||!sw.gameObject.activeInHierarchy||!seen.Add(sw.GetInstanceID()))continue;
                string id=sw.Id??"";if(!active.TryGetValue(id,out var descriptions)&&!active.TryGetValue(sw.name??"",out descriptions))continue;
                var p=sw.transform.position;if(!InMap(p))continue;
                questSamples.Add(new(p,float.NaN,MarkerKind.Quest,TrimLabel(descriptions[0].Split('\n')[0],36),QuestTint,null,string.Join("\n",descriptions.Take(5))+"\n与标记对象交互"+(showTechnicalDetails.Value?"\n区域 ID："+id:"")));
            }catch(Exception ex){if(!loggedQuestError){loggedQuestError=true;log.LogWarning("DynamicMaps: one quest switch skipped: "+ex.Message);}}
        }
        int beforeItems=questSamples.Count;
        if(activeItems.Count>0)
        {
            try {
                var world=Singleton<GameWorld>.Instance;var set=world!=null?world.QuestItemsList:null;
                if(set!=null&&set.Count>0&&set.Count<4096)
                {
                    var items=new Il2CppReferenceArray<LootItem>(set.Count);set.CopyTo(items);
                    foreach(var loot in items)
                    {
                        try {
                            if(loot==null||!loot.gameObject.activeInHierarchy||loot.Item==null||!loot.Item.QuestItem||!seen.Add(loot.GetInstanceID()))continue;
                            if(!activeItems.TryGetValue(loot.TemplateId??"",out var descriptions))continue;
                            var p=loot.transform.position;if(!InMap(p))continue;
                            questSamples.Add(new(p,float.NaN,MarkerKind.Quest,TrimLabel(descriptions[0].Split('\n')[0],36),QuestTint,null,"进行中任务 · 实时任务物品\n"+string.Join("\n",descriptions.Take(5))));
                        }catch(Exception ex){if(!loggedQuestError){loggedQuestError=true;log.LogWarning("DynamicMaps: one quest item skipped: "+ex.Message);}}
                    }
                }
            }catch(Exception ex){if(!loggedQuestError){loggedQuestError=true;log.LogWarning("DynamicMaps: live quest-item collection unavailable: "+ex.Message);}}
        }
        if(!loggedQuestScan){loggedQuestScan=true;log.LogInfo($"DynamicMaps: quest scan started={activeQuests}, known zone ids={active.Count}, scene triggers={liveTriggers.Count}, matched zones={matchedZones}, quest items={questSamples.Count-beforeItems}");}
    }
    private static void ScanBtr(float now)
    {
        btrSamples.Clear();
        var world=Singleton<GameWorld>.Instance;
        // Native world controller on host, active BTRView in the scene as client fallback.
        var view=world!=null?world.BtrController?.BtrView:null;
        if(view!=null&&view.gameObject.activeInHierarchy)cachedBtr=view;
        if(BtrStopMap()!=null&&(cachedBtr==null||!cachedBtr.gameObject.activeInHierarchy)&&now>=nextBtrSearch)
        {
            nextBtrSearch=now+3f;cachedBtr=null;
            foreach(var v in SceneObjects<BTRView>())if(v!=null&&v.gameObject.activeInHierarchy&&InMap(v.transform.position)){cachedBtr=v;break;}
        }
        if(cachedBtr==null||!cachedBtr.gameObject.activeInHierarchy)return;
        var pos=cachedBtr.transform.position;if(!InMap(pos))return;
        btrSamples.Add(new(pos,float.NaN,MarkerKind.Btr,"BTR",BtrTint,null,"BTR · 实时车辆坐标\n状态："+cachedBtr.BtrState));
        if(!loggedBtr){loggedBtr=true;log.LogInfo($"DynamicMaps: BTR live view read; world=({pos.x:F1},{pos.y:F1},{pos.z:F1})");}
    }
    private static string RequirementItem(string id)
    {
        if(raidMetadata!=null&&raidMetadata.Items.TryGetValue(id,out var itemName))return PlainUiText(itemName);
        if(uiEnglish&&uiTranslations.TryGetValue("item/"+id,out var translatedItem))return PlainUiText(translatedItem);
        if(keyNames.TryGetValue(id,out var key))return string.IsNullOrWhiteSpace(key.Chinese)?key.English:key.Chinese;
        return OpaqueQuestId(id)?(id.Length>0?"指定物品":""):id;
    }
    private static bool GenericItemHint(string text,string item)=>text.Length==0||text==item||text=="携带 "+item||text=="携带"+item||text=="需要 "+item||text=="需要"+item||text=="携带指定物品 "+item||text=="TIP IS HARDCODED";
    private static string UsefulHint(string? text,string item="")
    {
        string t=PlainUiText(text);
        if(GenericItemHint(t,item)||Regex.IsMatch(t,@"^[\s()（）0-9.,:+-]+$")||Regex.IsMatch(t,@"^(?:TIP|EXFIL|EXIT|INTERACTIVES)[_/]",RegexOptions.IgnoreCase)||t.Contains("{0}")||t.Contains("{1}"))return "";
        return t;
    }
    private static string SlotLabel(string slot)=>slot switch {"Backpack"=>"背包","ArmorVest"=>"护甲","TacticalVest"=>"胸挂","Headwear"=>"头盔","FaceCover"=>"面罩","FirstPrimaryWeapon"=>"主武器","SecondPrimaryWeapon"=>"副武器","Holster"=>"手枪",_=>ContainsChinese(slot)?slot:""};
    private static string RuleText(string kind,string id,int count,string tip,string nativeTip="",string slot="",string linkedSwitch="")
    {
        string item=RequirementItem(id),local=TipText(tip),hint=UsefulHint(nativeTip,item),fallback=UsefulHint(local,item),slotName=SlotLabel(slot);
        if(kind=="None")return "";
        if(kind=="TransferItem")
        {
            // A crossed-out number is the base price, not an extra requirement.
            // Extract the current price only from a recognizable native format.
            var strike=StrikeAmount.Match(nativeTip);
            if(strike.Success)
            {
                string currentText=PlainUiText(StrikeAmount.Replace(nativeTip,""));
                currentText=Regex.Replace(currentText,@"[（(]\s*[）)]","").Trim();
                var amount=Regex.Match(currentText,@"(?:^|[（(])\s*([0-9][0-9, ]*)\s*[）)]?\s*$");
                if(amount.Success&&int.TryParse(amount.Groups[1].Value.Replace(",","").Replace(" ",""),out int current)&&current>=0&&int.TryParse(strike.Groups[1].Value.Replace(",","").Replace(" ",""),out int original)&&original>0)
                    return "交付/支付："+current+" "+(item.Length>0?item:"指定物品");
            }
            // With no explicit base price, a positive numeric-only native currency
            // tip can still provide the current amount. (0) is otherwise often a placeholder.
            if(item is "卢布" or "美元" or "欧元"){
                var amount=Regex.Match(PlainUiText(nativeTip),@"^[（(]?\s*([0-9][0-9, ]*)\s*[）)]?$");
                if(amount.Success&&int.TryParse(amount.Groups[1].Value.Replace(",","").Replace(" ",""),out int current)&&current>0)return "交付/支付："+current+" "+item;
            }
            return "交付/支付："+(count>0?count+" ":"")+(item.Length>0?item:"指定物品");
        }
        if(kind=="WorldEvent"){
            if(linkedSwitch.Length>0){
                string action="操作："+linkedSwitch;
                // Keep distinct native instructions (call/wait for elevator, lock
                // yourself inside, etc.) while suppressing generic power/open text.
                bool Extra(string t)=>t.Length>0&&!action.Contains(t,StringComparison.Ordinal)&&t is not ("打开" or "使用" or "恢复供电" or "打开电源" or "需要电力" or "没有电");
                if(Extra(hint))action+="\n"+hint;
                if(Extra(fallback))action+="\n"+fallback;
                return action;
            }
            if(hint.Length>0)return hint;
            if(fallback.Length>0)return fallback;
            return "启动相关开关或满足地图事件";
        }
        if(kind=="ScavCooperation")return "与另一阵营（PMC / Scav）合作撤离";
        // Prefer real game text for nuanced gear requirements. Never show raw
        // enum names, numeric placeholders, or technical keys to ordinary users.
        if(kind is "Empty" or "NotEmpty" or "EmptyOrSize" or "Reference"){
            if(hint.Length>0)return hint;
            if(fallback.Length>0)return fallback;
        }
        string desc=kind switch {
            "Empty"=>slotName.Length>0?"卸下"+slotName:"满足空装备栏条件",
            "NotEmpty"=>slotName.Length>0?"装备"+slotName:"指定装备栏需有物品",
            "EmptyOrSize"=>slotName.Length>0?slotName+"为空或符合尺寸限制":"装备栏为空或符合尺寸限制",
            "HasItem"=>"携带："+(count>1?count+" ":"")+(item.Length>0?item:"指定物品"),
            "WearsItem"=>"装备："+(item.Length>0?item:(slotName.Length>0?slotName:"指定物品")),
            "SkillLevel"=>"满足技能等级要求", "Train"=>"等待列车发车", "Timer"=>"满足撤离时间条件",
            "Reference"=>"满足关联撤离条件", "SecretTransferItem"=>"携带指定物品",_=>"特殊条件，以游戏提示为准"};
        if(hint.Length>0&&!desc.Contains(hint,StringComparison.Ordinal))return desc+"\n"+hint;
        if(fallback.Length>0&&!desc.Contains(fallback,StringComparison.Ordinal))return desc+"\n"+fallback;
        return desc;
    }
    private static string ExitSwitchHint(string key)
    {
        // Existing exact exit-key/community matches, not invented live state.
        string reference=(activeAlias.ToLowerInvariant(),key) switch {
            ("bigmap","ex_customs_pmc_zb1013")=>"ZB-1013 电源开关",
            ("interchange","ex_interchange_pmc_saferoom")=>"送电 → 商场 2F 小便池后刷 #11SR → 停车场安全屋内关门",
            ("rezervbase","EXFIL_Bunker_D2")=>"D-2 电源开关、D-2 开门开关",
            ("rezervbase","EXFIL_Bunker")=>"地堡密封门电源",
            ("laboratory","lab_Elevator_Med")=>"医疗区电梯电源",
            ("laboratory","lab_Elevator_Main")=>"主电梯电源按钮",
            ("laboratory","lab_Under_Storage_Collector")=>"水位开关",
            ("laboratory","lab_Parking_Gate")=>"停车场闸门开关",
            _=>""};
        if(reference.Length>0)return reference;
        if(activeAlias.Equals("bigmap",StringComparison.OrdinalIgnoreCase))return "";
        if(switchLinks.TryGetValue(key,out var linked)){
            var useful=linked.Where(x=>EssentialSwitch(x)||x is "电梯呼叫按钮" or "电梯开门按钮" or "电梯楼层按钮").Distinct().Take(4).ToArray();
            if(useful.Length>0)return string.Join("、",useful);
        }
        return "";
    }
    private static string ExitDetails(ExfiltrationPoint point,string key,string name,string state,string profileId)
    {
        string result=name+"\n状态："+state;
        if(!showExitDetails.Value)return result;
        var rules=new List<string>();bool native=false;string linked=ExitSwitchHint(key);
        void Add(string text){foreach(var line in text.Split('\n')){string t=line.Trim();if(t.Length>0&&!rules.Contains(t))rules.Add(t);}}
        try {
            var rs=point.Requirements;
            if(rs!=null){native=true;var paidItems=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(var r in rs)if(r!=null&&r.Requirement.ToString()=="TransferItem"&&!string.IsNullOrWhiteSpace(r.Id))paidItems.Add(r.Id);
                foreach(var r in rs){if(r==null)continue;string type=r.Requirement.ToString();if(type=="None"||(type=="HasItem"&&r.Count<=1&&paidItems.Contains(r.Id??"")))continue;string nativeTip="";
                try{if(profileId.Length>0)nativeTip=r.GetLocalizedTip(profileId)??"";}catch{}
                Add(RuleText(type,r.Id??"",r.Count,r.RequirementTip??"",nativeTip,$"{r.RequiredSlot}",linked));}}
        }catch(Exception ex){native=false;rules.Clear();if(!loggedRequirementError){loggedRequirementError=true;log.LogWarning("DynamicMaps: native exit details unavailable; database fallback: "+ex.Message);}}
        // Only label the source when using fallback data, not on every normal tip.
        if((!native||(rules.Count==0&&state=="条件未满足"))&&raidMetadata!=null&&raidMetadata.ExitRules.TryGetValue(activeAlias.ToLowerInvariant(),out var map)&&map.TryGetValue(key,out var fallback))
            {native=false;foreach(var r in fallback)Add(RuleText(r.Kind,r.Id,r.Count,r.Tip,"","",linked));}
        if(name.Contains("信号弹")||key.Contains("flare",StringComparison.OrdinalIgnoreCase))Add("信号弹撤离：颜色及触发区以游戏提示为准");
        if(rules.Count>0)result+="\n"+(!native?"参考条件：\n":"")+string.Join("\n",rules.Take(6));
        else if(state=="条件未满足")result+="\n具体条件以游戏提示为准";
        if(showTechnicalDetails.Value)result+="\nID: "+key;
        return result;
    }
}
