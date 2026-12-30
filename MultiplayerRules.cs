using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using Fika.Core.Main.Components;
using Fika.Core.Main.GameMode;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Modding;
using Fika.Core.Modding.Events;
using Fika.Core.Networking;
using Fika.Core.Networking.LiteNetLib;
using Fika.Core.Networking.LiteNetLib.Utils;
using HarmonyLib;
using UnityEngine;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    // Fika 3.0 custom Serializable packets. NEVER broadcast client requests:
    // Fika forwards broadcast data before invoking a registered packet handler.
    // The host replies only to the requesting peer, with an unpredictable request
    // token. Old clients are not sent unknown packets. Opt in on upgraded clients
    // only after confirming the actual host (including headless) has 0.9.1.
    private const int RuleProtocol=2, LegacyRuleProtocol=1, RuleBatch=32, RuleBodyLimit=2048, RuleDiscoveryLimit=RuleBodyLimit+RuleAirdropLimit;
    private const float RulePollSeconds=1.5f, RuleLeaseSeconds=6f, RuleRequestTimeout=4f, CorpseDiscoveryRadius=5f;
    private static ConfigEntry<bool> allowEnemyMarkers=null!,enableHostRuleSync=null!;
    private static IFikaNetworkManager? ruleManager;
    private static CoopHandler? ruleHandler;
    private static bool ruleFirstReplyLogged, ruleRegistered, ruleReceived, ruleRemoteAllow, ruleLastAllow, ruleWarned;
    private static float syncConfirmUntil, ruleNextWaitLog;
    private static long ruleEpoch, ruleRemoteEpoch, ruleRequestToken;
    private static float ruleRequestStarted, ruleNextPoll, ruleLastResponse, ruleNextDiscovery, ruleNextSlowLog, ruleNextTick, ruleNextBodyIndex, ruleNextPerfSummary;
    private static int rulePerfCount;
    private static double rulePerfTotal,rulePerfMax;
    private static string ruleLocation="";
    private static readonly List<MarkerSample> discoveredCorpseSamples=new();
    private static readonly HashSet<string> discoveredProfiles=new(StringComparer.Ordinal);
    private static readonly HashSet<int> ruleSeenActors=new();
    private sealed record BodyCandidate(Corpse Body,string Identity);
    private static readonly Dictionary<string,BodyCandidate> ruleBodies=new(StringComparer.Ordinal);
    private static readonly List<string> retiredRuleBodies=new();
    private static readonly List<Vector3> ruleTeamPositions=new(20);
    private static readonly Dictionary<NetPeer,float> rulePeerLastRequest=new();
    // The original packet names and field order are retained. Protocol 1 gets
    // only corpses; protocol 2 uses an append-only mixed discovery cursor.
    private sealed record RuleCorpse(Vector3 Position,string Identity);
    private static readonly List<RuleCorpse> ruleDiscoveryLog=new();

    private struct RuleRequest : INetSerializable
    {
        public int Version;
        public long Token, Epoch;
        public int Known;
        public string Map;
        public readonly void Serialize(NetDataWriter w){w.Put(Version);w.Put(Token);w.Put(Epoch);w.Put(Known);w.Put(Map??"",80);}
        public void Deserialize(NetDataReader r){Version=r.GetInt();Token=r.GetLong();Epoch=r.GetLong();Known=r.GetInt();Map=r.GetString(80);}
    }
    private struct RuleSnapshot : INetSerializable
    {
        public int Version, Offset;
        public long Token, Epoch;
        public bool Allow;
        public string Map;
        public RuleCorpse[] Bodies;
        public readonly void Serialize(NetDataWriter w)
        {
            w.Put(Version);w.Put(Token);w.Put(Epoch);w.Put(Allow);w.Put(Map??"",80);w.Put(Offset);
            int n=Math.Min(Bodies?.Length??0,RuleBatch);w.Put(n);
            for(int i=0;i<n;i++){var b=Bodies![i];w.Put(b.Position.x);w.Put(b.Position.y);w.Put(b.Position.z);w.Put(b.Identity??"",400);}
        }
        public void Deserialize(NetDataReader r)
        {
            Version=r.GetInt();Token=r.GetLong();Epoch=r.GetLong();Allow=r.GetBool();Map=r.GetString(80);Offset=r.GetInt();int n=r.GetInt();
            if(n<0||n>RuleBatch)throw new InvalidDataException("Invalid DynamicMaps rule batch");
            Bodies=new RuleCorpse[n];for(int i=0;i<n;i++)Bodies[i]=new(new Vector3(r.GetFloat(),r.GetFloat(),r.GetFloat()),r.GetString(400));
        }
    }

    private static void InitMultiplayerRules(ConfigFile cfg)
    {
        allowEnemyMarkers=cfg.Bind("MultiplayerRules","AllowEnemyMarkers",true,"Only the actual raid host controls this. False: no non-team living actors; only corpses discovered within 5m by a living teammate. Headless uses its own config.");
        enableHostRuleSync=cfg.Bind("MultiplayerRules","EnableHostRuleSync",false,"CLIENT opt-in: set true ONLY when the actual Fika host also has DynamicMaps 0.9.1 or compatible. Fika 3.0 rejects unregistered custom packet types. Until a valid reply, clients hide all enemies and undiscovered corpses. Host always answers compatible requests.");
        FikaEventDispatcher.SubscribeEvent<FikaNetworkManagerCreatedEvent>(OnRulesNetworkCreated);
        FikaEventDispatcher.SubscribeEvent<FikaNetworkManagerDestroyedEvent>(OnRulesNetworkDestroyed);
        FikaEventDispatcher.SubscribeEvent<PeerDisconnectedEvent>(OnRulesPeerDisconnected);
        log.LogInfo("DynamicMaps: multiplayer rules initialized; client opt-in="+enableHostRuleSync.Value+"; host allow enemies="+allowEnemyMarkers.Value);
    }
    private static void InstallRuleHooks(Harmony harmony)
    {
        // This independent observer deliberately loads no map images, Canvas, or scene cache.
        var update=AccessTools.DeclaredMethod(typeof(CoopHandler),"Update",Type.EmptyTypes)??throw new MissingMethodException("CoopHandler.Update");
        var destroy=AccessTools.DeclaredMethod(typeof(CoopHandler),"OnDestroy",Type.EmptyTypes)??throw new MissingMethodException("CoopHandler.OnDestroy");
        harmony.Patch(update,postfix:new HarmonyMethod(typeof(Plugin),nameof(AfterRuleUpdate)){priority=HarmonyLib.Priority.First});
        harmony.Patch(destroy,postfix:new HarmonyMethod(typeof(Plugin),nameof(AfterRuleDestroy)));
        // Optional fast path: record actual spawned bodies before their Player
        // wrapper can disappear. Existing player registries backfill missed hooks.
        try
        {
            var corpse=AccessTools.DeclaredMethod(typeof(FikaPlayer),nameof(FikaPlayer.CreateCorpse),Type.EmptyTypes);
            if(corpse==null)throw new MissingMethodException("FikaPlayer.CreateCorpse()");
            harmony.Patch(corpse,postfix:new HarmonyMethod(typeof(Plugin),nameof(AfterRuleCorpseCreated)));
        }catch(Exception ex){log.LogWarning("DynamicMaps: corpse creation observer unavailable; using native player registry backfill: "+ex.Message);}
        InstallAirdropDiscoveryHook(harmony);
        log.LogInfo("DynamicMaps: policy/discovery observer installed independently of HUD");
    }
    public static void AfterRuleUpdate(CoopHandler __instance)=>TickMultiplayerRules(__instance);
    public static void AfterRuleDestroy(CoopHandler __instance)=>EndRuleHandler(__instance);
    private static void OnRulesNetworkCreated(FikaNetworkManagerCreatedEvent e){try{AttachRulesManager(e.Manager);}catch(Exception ex){WarnRules(ex);}}
    private static void OnRulesNetworkDestroyed(FikaNetworkManagerDestroyedEvent e){try{if(ReferenceEquals(ruleManager,e.Manager)){ruleManager=null;ruleRegistered=false;ResetRuleRaid(null,"");}}catch(Exception ex){WarnRules(ex);}}
    private static void OnRulesPeerDisconnected(PeerDisconnectedEvent e)
    {
        try{if(!ReferenceEquals(ruleManager,e.NetworkManager))return;rulePeerLastRequest.Remove(e.Peer);if(ruleManager is FikaClient){ruleReceived=false;ruleLastAllow=false;ruleRequestToken=0;ruleNextPoll=0;InvalidateRuleDisplay();}}catch(Exception ex){WarnRules(ex);}
    }
    private static float registrationDue,registrationDelay;
    private static void AttachRulesManager(IFikaNetworkManager manager)
    {
        if(!ReferenceEquals(ruleManager,manager))
        {registrationDue=registrationDelay=0;ruleManager=manager;ruleRegistered=false;ruleWarned=false;ResetRuleRaid(null,"");}
        if(ruleRegistered||registrationDue>0&&Time.realtimeSinceStartup<registrationDue)return;
        // Register both packet types on each side, including harmless wrong-direction
        // handlers. Only the actual FikaServer can answer requests; client claims
        // cannot add discoveries or modify the host setting.
        try {
            manager.RegisterPacket<RuleRequest,NetPeer>(OnRuleRequest);
            manager.RegisterPacket<RuleSnapshot,NetPeer>(OnRuleSnapshot);
        } catch {
            registrationDelay=Math.Min(30f,Math.Max(1f,registrationDelay*2));
            registrationDue=Time.realtimeSinceStartup+registrationDelay;
            throw;
        }
        registrationDelay=registrationDue=0;
        ruleRegistered=true;
        log.LogInfo("DynamicMaps: rules packet registration ready; authority="+(manager is FikaServer?"host":"client"));
    }
    private static long NewRuleToken()
    {
        Span<byte> bytes=stackalloc byte[8];System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
        long value=BitConverter.ToInt64(bytes)&long.MaxValue;return value==0?1:value;
    }
    private static void ResetRuleRaid(CoopHandler? handler,string map)
    {
        ruleFirstReplyLogged=false;ruleHandler=handler;ruleLocation=map;ruleEpoch=NewRuleToken();ruleRemoteEpoch=ruleRequestToken=0;
        syncConfirmUntil=ruleNextWaitLog=0;
        ruleReceived=ruleRemoteAllow=ruleLastAllow=false;ruleRequestStarted=ruleNextPoll=ruleLastResponse=ruleNextDiscovery=ruleNextSlowLog=ruleNextTick=ruleNextBodyIndex=ruleNextPerfSummary=0;
        rulePerfCount=0;rulePerfTotal=rulePerfMax=0;
        rulePeerLastRequest.Clear();ruleDiscoveryLog.Clear();ResetRuleAirdrops();discoveredCorpseSamples.Clear();discoveredProfiles.Clear();ruleSeenActors.Clear();ruleTeamPositions.Clear();ruleBodies.Clear();retiredRuleBodies.Clear();
        InvalidateRuleDisplay();
    }
    private static void EndRuleHandler(CoopHandler handler){if(ruleHandler==handler)ResetRuleRaid(null,"");}
    private static bool RulesAreHost=>ruleManager is FikaServer;
    private static bool RulesAllowEnemies=>!TutorialSessionActive&&ruleLastAllow&&ruleHandler==owner;
    private static bool ComputeRulesAllowEnemies(float now)=>RulesAreHost?allowEnemyMarkers.Value:ruleManager is FikaClient&&enableHostRuleSync.Value&&ruleReceived&&now-ruleLastResponse<=RuleLeaseSeconds&&ruleRemoteAllow;
    private static bool EnemyLegendKey(string key)=>key is "bear" or "usec" or "pmc" or "scav" or "raider" or "russian" or "civilian" or "rogue" or "blackdivision" or "infected" or "boss" or "follower" or "other" or "santa";
    private static bool LegendRuleLocked(string key)=>EnemyLegendKey(key)&&!RulesAllowEnemies;
    private static bool RulePermitsMarker(MarkerSample s)
    {
        if(RulesAllowEnemies)return true;
        if(s.Kind==MarkerKind.Corpse)return s.SharedDiscovered&&ruleHandler==owner;
        return s.Kind is not (MarkerKind.Pmc or MarkerKind.Bear or MarkerKind.Usec or MarkerKind.Scav or MarkerKind.Raider or MarkerKind.Russian or MarkerKind.Civilian or MarkerKind.Rogue or MarkerKind.BlackDivision or MarkerKind.Infected or MarkerKind.Boss or MarkerKind.Follower or MarkerKind.Santa or MarkerKind.Other);
    }
    private static IEnumerable<MarkerSample> VisibleCorpseSamples()=>RulesAllowEnemies?corpseCache.Values:ruleHandler==owner?discoveredCorpseSamples:Array.Empty<MarkerSample>();
    private static bool TryVisibleCorpse(int id,out MarkerSample sample)
    {
        if(RulesAllowEnemies){if(corpseCache.TryGetValue(id,out var c)&&SampleVisible(c)){sample=c;return true;}}
        else if(id>0&&id<=discoveredCorpseSamples.Count){var c=discoveredCorpseSamples[id-1];if(SampleVisible(c)){sample=c;return true;}}
        sample=null!;return false;
    }
    private static void InvalidateRuleDisplay()
    {
        nextMiniOverlay=nextFullOverlay=nextActorScan=0;ResetCorpseSelection();ResetSpectatorSelection();fullHoveredSamples.Clear();ClearFullLabelLayout();
    }
    private static void WarnRules(Exception ex){if(!ruleWarned){ruleWarned=true;log.LogWarning("DynamicMaps: multiplayer rules issue; clients remain restricted without a valid host response: "+ex.Message);}}
    private static string RuleStatusText()
    {
        if(TutorialSessionActive)return "教程模式：本地地图";
        if(RulesAreHost)return allowEnemyMarkers.Value?"主机规则：自由（点击切换）":"主机规则：仅友方（点击切换）";
        if(!enableHostRuleSync.Value)return ruleManager is FikaClient?(syncConfirmUntil>Time.realtimeSinceStartup?"仅同版本主机！再次点击启用同步":"主机规则：未启用同步 · 点击启用"):"主机规则：未启用同步 · 仅友方";
        if(!ruleReceived||Time.realtimeSinceStartup-ruleLastResponse>RuleLeaseSeconds)return "主机规则：等待同步 · 仅友方";
        return ruleRemoteAllow?"主机规则：自由筛选":"主机规则：仅友方 / 发现尸体";
    }
    private static void HandleRuleButton()
    {
        if(TutorialSessionActive)return;
        if(RulesAreHost){ToggleHostRule();return;}
        if(ruleManager is not FikaClient||enableHostRuleSync.Value)return;
        float now=Time.realtimeSinceStartup;
        if(syncConfirmUntil<=now){syncConfirmUntil=now+8f;return;}
        // The user explicitly confirms the actual raid host also has our compatible plugin.
        // Do not probe unknown packet types on vanilla Fika hosts.
        try{enableHostRuleSync.Value=true;syncConfirmUntil=0;ruleRequestToken=0;ruleNextPoll=0;ruleNextWaitLog=0;
            log.LogInfo("DynamicMaps: client host-rule sync enabled by explicit confirmation");InvalidateRuleDisplay();}
        catch(Exception ex){WarnRules(ex);}
    }
    private static void ToggleHostRule()
    {
        if(!RulesAreHost)return;
        try{allowEnemyMarkers.Value=!allowEnemyMarkers.Value;ruleLastAllow=allowEnemyMarkers.Value;InvalidateRuleDisplay();log.LogInfo("DynamicMaps: host AllowEnemyMarkers="+allowEnemyMarkers.Value);}catch(Exception ex){WarnRules(ex);}
    }
    // Fika Headless 2 hosts HeadlessGame, a sibling of CoopGame.
    // Check the common game state. Authority remains exclusively FikaServer.
    private static bool RuleRaidStarted(IFikaGame? game)
        => game?.GameController?.GameInstance?.Status == GameStatus.Started;
    private static void TickMultiplayerRules(CoopHandler handler)
    {
        try
        {
            float now=Time.realtimeSinceStartup;if(now<ruleNextTick)return;ruleNextTick=now+.10f;
            var manager=FikaGlobals.NetworkManager;
            if(manager==null){if(ruleManager!=null){ruleManager=null;ruleRegistered=false;ResetRuleRaid(null,"");}return;}
            if(!ReferenceEquals(ruleManager,manager)||!ruleRegistered)AttachRulesManager(manager);
            if(!ruleRegistered)return;
            if(!RuleRaidStarted(handler.LocalGameInstance)){if(ruleHandler==handler)ResetRuleRaid(null,"");return;}
            var world=Singleton<GameWorld>.Instance;if(world==null)return;
            string nativeMap=world.LocationId??"";if(string.IsNullOrWhiteSpace(nativeMap))nativeMap=handler.MyPlayer?.Location??"";
            string map=nativeMap.Trim().ToLowerInvariant();if(map.Length==0||map.Length>80)return;
            if(ruleHandler!=handler||ruleLocation!=map)
            {
                ResetRuleRaid(handler,map);
                log.LogInfo($"DynamicMaps: rule raid ready; game={handler.LocalGameInstance.GetType().Name}; host={RulesAreHost}; map={map}");
            }
            bool allowed=ComputeRulesAllowEnemies(now);if(ruleLastAllow!=allowed){ruleLastAllow=allowed;InvalidateRuleDisplay();log.LogInfo("DynamicMaps: effective enemy markers="+allowed+"; host="+RulesAreHost);}
            if(RulesAreHost)
            {
                if(now>=ruleNextDiscovery)
                {
                    ruleNextDiscovery=now+.25f;long start=System.Diagnostics.Stopwatch.GetTimestamp();
                    DiscoverTeamCorpses(handler,world,now);
                    double ms=System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;rulePerfCount++;rulePerfTotal+=ms;rulePerfMax=Math.Max(rulePerfMax,ms);
                    if(ms>8&&now>=ruleNextSlowLog){ruleNextSlowLog=now+10;log.LogInfo($"DynamicMaps: rule discovery slow {ms:F2}ms; corpses={discoveredCorpseSamples.Count}");}
                }
                if(ruleNextPerfSummary==0)ruleNextPerfSummary=now+20f;
                if(now>=ruleNextPerfSummary){log.LogInfo($"DynamicMaps: rules perf map={ruleLocation}; discoveryCalls={rulePerfCount}; avgMs={rulePerfTotal/Math.Max(1,rulePerfCount):F2}; maxMs={rulePerfMax:F2}; candidates={ruleBodies.Count}; discovered={discoveredCorpseSamples.Count}");rulePerfCount=0;rulePerfTotal=rulePerfMax=0;ruleNextPerfSummary=now+20f;}
            }
            else if(manager is FikaClient client&&enableHostRuleSync.Value&&client.Started&&client.ServerConnection!=null&&now>=ruleNextPoll&&(ruleRequestToken==0||now-ruleRequestStarted>=RuleRequestTimeout))
            {
                ruleNextPoll=now+RulePollSeconds;ruleRequestStarted=now;ruleRequestToken=NewRuleToken();
                var request=new RuleRequest{Version=RuleProtocol,Token=ruleRequestToken,Epoch=ruleRemoteEpoch,Known=ruleDiscoveryLog.Count,Map=ruleLocation};
                manager.SendData(ref request,DeliveryMethod.ReliableOrdered,broadcast:false);
                if((!ruleReceived||now-ruleLastResponse>RuleLeaseSeconds)&&now>=ruleNextWaitLog)
                {ruleNextWaitLog=now+10f;log.LogInfo($"DynamicMaps: waiting for host policy; map={ruleLocation}; protocol={RuleProtocol}; sync enabled; client connected");}
            }

        }catch(Exception ex){WarnRules(ex);}
    }
    private static void OnRuleRequest(RuleRequest req,NetPeer peer)
    {
        try
        {
            if(ruleManager is not FikaServer server||!ruleRegistered||ruleHandler==null||peer==null||(req.Version!=RuleProtocol&&req.Version!=LegacyRuleProtocol)||req.Token==0||req.Map!=ruleLocation||ruleLocation.Length==0)return;
            float now=Time.realtimeSinceStartup;if(rulePeerLastRequest.TryGetValue(peer,out float prev)&&now-prev<.25f)return;rulePeerLastRequest[peer]=now;
            bool legacy=req.Version==LegacyRuleProtocol;
            int count=legacy?discoveredCorpseSamples.Count:ruleDiscoveryLog.Count;
            int offset=req.Epoch==ruleEpoch&&req.Known>=0&&req.Known<=count?req.Known:0;
            int n=Math.Min(RuleBatch,count-offset);var bodies=new RuleCorpse[n];
            for(int i=0;i<n;i++)
            {
                if(legacy){var s=discoveredCorpseSamples[offset+i];bodies[i]=new(s.Position,s.Tooltip);}
                else bodies[i]=ruleDiscoveryLog[offset+i];
            }
            var response=new RuleSnapshot{Version=req.Version,Token=req.Token,Epoch=ruleEpoch,Allow=allowEnemyMarkers.Value,Map=ruleLocation,Offset=offset,Bodies=bodies};
            // No broadcast. Only peers explicitly requesting a supported protocol receive it.
            server.SendDataToPeer(ref response,DeliveryMethod.ReliableOrdered,peer);
            if(!ruleFirstReplyLogged)
            {
                ruleFirstReplyLogged=true;
                log.LogInfo($"DynamicMaps: first policy reply sent; map={ruleLocation}; protocol={req.Version}; allow={response.Allow}");
            }
        }catch(Exception ex){WarnRules(ex);}
    }
    private static void OnRuleSnapshot(RuleSnapshot msg,NetPeer peer)
    {
        try
        {
            if(ruleManager is not FikaClient client||!enableHostRuleSync.Value||peer==null||!ReferenceEquals(peer,client.ServerConnection)||msg.Version!=RuleProtocol||msg.Token==0||msg.Token!=ruleRequestToken||msg.Map!=ruleLocation||msg.Epoch==0||msg.Bodies==null)return;
            bool fresh=msg.Epoch!=ruleRemoteEpoch||(msg.Offset==0&&ruleDiscoveryLog.Count>0);int expected=fresh?0:ruleDiscoveryLog.Count;
            if(msg.Offset!=expected||msg.Offset<0||msg.Offset+msg.Bodies.Length>RuleDiscoveryLimit)return;
            foreach(var b in msg.Bodies)if(!IsFinite(b.Position)||Math.Abs(b.Position.x)>1000000||Math.Abs(b.Position.y)>1000000||Math.Abs(b.Position.z)>1000000||string.IsNullOrWhiteSpace(b.Identity)||b.Identity.Length>400)return;
            bool previousEffective=ruleLastAllow;bool changed=!ruleReceived||ruleRemoteAllow!=msg.Allow||fresh;
            // Validate the whole batch before committing its append-only cursor.
            int drops=fresh?0:discoveredAirdropSamples.Count, corpses=fresh?0:discoveredCorpseSamples.Count;
            foreach(var b in msg.Bodies){if(b.Identity==AirdropWireIdentity)drops++;else corpses++;}
            if(drops>RuleAirdropLimit||corpses>RuleBodyLimit)return;
            if(fresh){discoveredCorpseSamples.Clear();ResetRuleAirdrops();ruleDiscoveryLog.Clear();ruleRemoteEpoch=msg.Epoch;}
            foreach(var b in msg.Bodies)
            {
                if(b.Identity==AirdropWireIdentity)AddDiscoveredAirdrop(b.Position);
                else AddDiscoveredCorpse(b.Position,PlainUiText(b.Identity));
            }
            ruleReceived=true;ruleRemoteAllow=msg.Allow;ruleLastResponse=Time.realtimeSinceStartup;ruleRequestToken=0;ruleRequestStarted=0;ruleLastAllow=ComputeRulesAllowEnemies(ruleLastResponse);
            if(changed||previousEffective!=ruleLastAllow){InvalidateRuleDisplay();log.LogInfo($"DynamicMaps: host policy synchronized; allow={msg.Allow}; discovered={discoveredCorpseSamples.Count}");}
            if(msg.Bodies.Length==RuleBatch)ruleNextPoll=Math.Min(ruleNextPoll,ruleLastResponse+.25f);
            // If the host reset its epoch while this client retained an old cursor,
            // the first valid offset-zero snapshot clears that old raid's bodies.
        }catch(Exception ex){WarnRules(ex);}
    }
    private static void AddDiscoveredCorpse(Vector3 pos,string detail)
    {
        if(discoveredCorpseSamples.Count>=RuleBodyLimit)return;
        int id=discoveredCorpseSamples.Count+1;
        discoveredCorpseSamples.Add(new(pos,float.NaN,MarkerKind.Corpse,"",CorpseTint,null,detail,CorpseId:id,SharedDiscovered:true));
        ruleDiscoveryLog.Add(new(pos,detail));
        nextFullOverlay=nextMiniOverlay=0;
    }
    public static void AfterRuleCorpseCreated(FikaPlayer __instance,Corpse __result)
    {
        try{if(RulesAreHost&&ruleHandler!=null)RememberRuleBody(__instance,__result);}catch(Exception ex){WarnRules(ex);}
    }
    private static void RememberRuleBody(Player p,Corpse? body)
    {
        if(p==null||body==null||ruleBodies.Count>=RuleBodyLimit)return;
        string profile=p.ProfileId??"";if(profile.Length==0||discoveredProfiles.Contains(profile)||ruleBodies.ContainsKey(profile))return;
        string corpseProfile=body.PlayerProfileID??"";if(corpseProfile.Length>0&&corpseProfile!=profile)return;
        string detail=ReadCorpseIdentity(p).Replace("位置：最后记录的死亡位置","位置：队伍在5米内发现时的尸体位置")+"\n已由队伍发现（主机同步）";
        detail=PlainUiText(detail);if(detail.Length>400)detail=detail[..400];
        ruleBodies.Add(profile,new(body,detail));
    }
    private static void BackfillRuleBodies(CoopHandler handler,GameWorld world)
    {
        ruleSeenActors.Clear();
        void ReadDead(Player p)
        {
            try
            {
                if(p==null||!ruleSeenActors.Add(p.GetInstanceID())||p.HealthController==null||p.HealthController.IsAlive)return;
                string profile=p.ProfileId??"";if(profile.Length==0||discoveredProfiles.Contains(profile)||ruleBodies.ContainsKey(profile))return;
                var body=p.Corpse;
                if(body==null&&p is FikaPlayer fp&&world.ObservedPlayersCorpses!=null&&world.ObservedPlayersCorpses.TryGetValue(fp.NetId,out var observed))body=observed;
                RememberRuleBody(p,body);
            }catch{}
        }
        if(handler.Players!=null)foreach(var p in handler.Players.Values)ReadDead(p);
        var all=world.AllPlayersEverExisted;if(all!=null)
        {
            var e=all.GetEnumerator();try{while(((Il2CppSystem.Collections.IEnumerator)e).MoveNext())ReadDead(e.Current);}finally{((Il2CppSystem.IDisposable)e)?.Dispose();}
        }
    }
    private static void DiscoverTeamCorpses(CoopHandler handler,GameWorld world,float now)
    {
        // Host-owned, already-maintained player registries, NOT a hierarchy scan.
        // Real living player positions only. A spectator camera, headless dummy,
        // AI or extracted/downed participant cannot discover a body.
        ruleTeamPositions.Clear();ruleSeenActors.Clear();
        void AddHuman(FikaPlayer p)
        {
            try{if(p==null||p.IsAI||p.IsObservedAI||p.Downed||p.HealthController==null||!p.HealthController.IsAlive||handler.ExtractedPlayers.Contains(p.NetId)||!ruleSeenActors.Add(p.GetInstanceID()))return;
                if((Application.isBatchMode||FikaBackendUtils.IsHeadless||FikaBackendUtils.IsSpectator)&&p.IsYourPlayer)return;
                var pos=p.Position;if(IsFinite(pos))ruleTeamPositions.Add(pos);}catch{}
        }
        if(handler.MyPlayer!=null)AddHuman(handler.MyPlayer);
        if(handler.HumanPlayers!=null)foreach(var p in handler.HumanPlayers)AddHuman(p);
        if(ruleTeamPositions.Count==0)return;
        DiscoverTeamAirdrops();
        if(discoveredCorpseSamples.Count>=RuleBodyLimit)return;
        // No loot enumeration and no repeat hierarchy scan. Native corpse creation
        // is the fast path; the existing Fika/player registry is a conservative fallback.
        if(now>=ruleNextBodyIndex){ruleNextBodyIndex=now+2f;BackfillRuleBodies(handler,world);}
        retiredRuleBodies.Clear();
        foreach(var pair in ruleBodies)
        {
            try
            {
                var body=pair.Value.Body;
                if(body==null){retiredRuleBodies.Add(pair.Key);continue;}
                // Pooling can reuse an object for a different profile: do not reveal it.
                string corpseProfile=body.PlayerProfileID??"";if(corpseProfile.Length>0&&corpseProfile!=pair.Key){retiredRuleBodies.Add(pair.Key);continue;}
                if(!body.gameObject.activeInHierarchy)continue;
                var pos=body.transform.position;if(!IsFinite(pos)||Math.Abs(pos.x)>1000000||Math.Abs(pos.y)>1000000||Math.Abs(pos.z)>1000000)continue;
                foreach(var teammate in ruleTeamPositions)
                {
                    if((pos-teammate).sqrMagnitude>CorpseDiscoveryRadius*CorpseDiscoveryRadius)continue;
                    if(discoveredCorpseSamples.Count>=RuleBodyLimit)break;
                    AddDiscoveredCorpse(pos,pair.Value.Identity);discoveredProfiles.Add(pair.Key);retiredRuleBodies.Add(pair.Key);break;
                }
            }catch{}
        }
        foreach(string id in retiredRuleBodies)ruleBodies.Remove(id);
    }
}
