using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using EFT.GameTriggers;
using EFT.Interactive;
using EFT.Interactive.SecretExfiltrations;
using EFT.Vehicle;
using CommonAssets.Scripts.Game.LabyrinthEvent;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.SceneManagement;
using RaidSwitch=EFT.Interactive.Switch;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    // One read-only hierarchy walk for every supported raid. All Unity calls remain
    // on the main thread; the budget is cooperative, not a preemptive timeout.
    private static ConfigEntry<float> sceneCacheBudget=null!;
    private const int SceneStepsPerSlice=128;
    private const float RootPollSeconds=30f;
    private static ConfigEntry<KeyCode> refreshSceneCacheKey=null!;
    private static readonly Dictionary<int,GameObject> indexedRoots=new();
    private static readonly List<int> retiredRoots=new();
    private static int currentRootId;
    private static GameObject? currentRoot;
    private static int walkNewRoots,walkSkippedRoots,walkComponentsRead;
    private static bool walkFull;
    private sealed class SceneBucket<T> where T:Component
    {
        public readonly List<T> Items=new();
        public readonly HashSet<int> Ids=new();
        public void Add(T item){if(Ids.Add(item.GetInstanceID()))Items.Add(item);}
    }
    private sealed class RaidSceneIndex
    {
        private readonly Dictionary<Type,object> buckets=new();
        public readonly SceneBucket<WorldInteractiveObject> LabrysCandidates=new();
        public IReadOnlyList<T> Get<T>() where T:Component=>buckets.TryGetValue(typeof(T),out var b)?((SceneBucket<T>)b).Items:Array.Empty<T>();
        public void Add<T>(T item) where T:Component
        {
            if(!buckets.TryGetValue(typeof(T),out var b))buckets.Add(typeof(T),b=new SceneBucket<T>());
            ((SceneBucket<T>)b).Add(item);
        }
        public void AddAs<T>(MonoBehaviour c) where T:Component
        {
            var item=c.TryCast<T>();if(item!=null)Add(item);
        }
    }
    private struct WalkNode(Transform transform)
    {
        public readonly Transform Transform=transform;
        public int Child,ChildCount=-1;
    }
    private static RaidSceneIndex sceneIndex=new();
    private static RaidSceneIndex? buildingSceneIndex;
    private static readonly List<Scene> walkScenes=new();
    private static readonly List<WalkNode> walkStack=new(128);
    private static Il2CppReferenceArray<GameObject>? walkRoots;
    private static Il2CppSystem.Collections.Generic.List<MonoBehaviour>? walkComponents;
    private static int walkScene,walkRoot,walkNodes,walkErrors,scenePasses,lastSceneCount;
    private static float nextScenePass,nextSceneCountCheck;
    private static bool walkShoreline,walkSecrets,walkLabyrinth,walkBtr,walkStashes,walkHadRootError,sceneCacheWarning;
    private static double walkTotalMs,walkMaxMs;
    private static int scanCooldown;
    private static int labrysProbeCursor;
    private static float nextLabrysProbe;
    private static IReadOnlyList<T> SceneObjects<T>() where T:Component=>sceneIndex.Get<T>();
    private static void InitSceneCache(ConfigFile cfg)
    {
        sceneCacheBudget=cfg.Bind("Performance","SceneCacheBudgetMilliseconds",0.75f,"All maps: cooperative main-thread hierarchy indexing budget per eligible frame (0.25-2 ms). Individual native calls may exceed it. No global object searches.");
        refreshSceneCacheKey=cfg.Bind("Performance","RefreshSceneCacheKey",KeyCode.None,"Optional explicit full reindex for missing markers, e.g. F8. No periodic full reindex. Leave None to disable.");
    }
    private static void ResetSceneCache()
    {
        scanCooldown=0;sceneIndex=new();buildingSceneIndex=null;walkScenes.Clear();walkStack.Clear();walkRoots=null;walkComponents=null;
        walkScene=walkRoot=walkNodes=walkErrors=scenePasses=lastSceneCount=0;nextScenePass=nextSceneCountCheck=0;
        walkHadRootError=sceneCacheWarning=false;walkTotalMs=walkMaxMs=0;indexedRoots.Clear();retiredRoots.Clear();currentRoot=null;currentRootId=0;walkNewRoots=walkSkippedRoots=walkComponentsRead=0;walkFull=true;labrysProbeCursor=0;nextLabrysProbe=0;
    }
    private static void SceneCacheWarn(Exception ex)
    {
        walkErrors++;
        if(!sceneCacheWarning){sceneCacheWarning=true;log.LogWarning("DynamicMaps: scene cache skipped an unavailable scene/object; direct and reference markers retained: "+ex.Message);}
    }
    private static void AddWalkScene(Scene scene)
    {
        if(!scene.isLoaded||!scene.IsValid()||walkScenes.Any(s=>s.handle.Equals(scene.handle)))return;
        walkScenes.Add(scene);
    }
    private static void BeginScenePass(bool full)
    {
        walkScenes.Clear();walkStack.Clear();walkRoots=null;walkScene=walkRoot=walkNodes=walkErrors=0;walkHadRootError=false;walkTotalMs=walkMaxMs=0;
        walkFull=full;walkNewRoots=walkSkippedRoots=walkComponentsRead=0;currentRoot=null;currentRootId=0;
        // Keep only living root references. No traversal of old children on normal polls.
        retiredRoots.Clear();foreach(var pair in indexedRoots)if(pair.Value==null)retiredRoots.Add(pair.Key);
        foreach(int id in retiredRoots)indexedRoots.Remove(id);
        lastSceneCount=SceneManager.sceneCount;
        // Prioritize the active scene without omitting other loaded/additive scenes.
        try{AddWalkScene(SceneManager.GetActiveScene());}catch(Exception ex){SceneCacheWarn(ex);}
        for(int i=0;i<lastSceneCount;i++)try{AddWalkScene(SceneManager.GetSceneAt(i));}catch(Exception ex){walkHadRootError=true;SceneCacheWarn(ex);}
        // Fika/GameWorld may live in a persistent scene not enumerated by sceneCount.
        try{if(owner!=null)AddWalkScene(owner.gameObject.scene);}catch(Exception ex){SceneCacheWarn(ex);}
        try{var world=Singleton<GameWorld>.Instance;if(world!=null)AddWalkScene(world.gameObject.scene);}catch(Exception ex){SceneCacheWarn(ex);}
        walkShoreline=Shoreline;walkLabyrinth=InLabyrinth();walkSecrets=walkLabyrinth||RouteSecretsPresent();walkBtr=BtrStopMap()!=null;walkStashes=HiddenCacheMap()!=null;
        buildingSceneIndex=full?new RaidSceneIndex():sceneIndex;
        // First pass and new roots publish incrementally. An explicit rebuild retains
        // the last index until complete; no periodic whole-scene replacement.
        if(scenePasses==0)sceneIndex=buildingSceneIndex;
        if(full)indexedRoots.Clear();
    }
    private static void IndexSceneNode(GameObject go,RaidSceneIndex index)
    {
        // Reuse the native list instead of allocating an array per hierarchy node.
        walkComponents??=new Il2CppSystem.Collections.Generic.List<MonoBehaviour>();
        var components=walkComponents;components.Clear();
        go.GetComponents<MonoBehaviour>(components);
        int count=components.Count;walkComponentsRead+=count;
        for(int i=0;i<count;i++)
        {
            var c=components[i];if(c==null)continue;
            try
            {
                // Keep inactive objects in the index; each consumer applies the
                // same active-state/position checks as before (locked transits included).
                index.AddAs<RaidSwitch>(c);index.AddAs<TriggerWithId>(c);index.AddAs<TransitPoint>(c);
                if(walkShoreline)
                {
                    var obj=c.TryCast<WorldInteractiveObject>();
                    // Negative matches never schedule another expensive global query.
                    if(obj!=null)
                    {
                        index.LabrysCandidates.Add(obj);
                        if(string.Equals(obj.KeyId,LabrysKeyId,StringComparison.OrdinalIgnoreCase))index.Add(obj);
                    }
                }
                if(walkBtr){index.AddAs<BTRView>(c);index.AddAs<PathDestination>(c);}
                // One additional component cast on maps with known buried containers;
                // reuse the existing budgeted walk, including inactive scene objects.
                if(walkStashes)index.AddAs<LootableContainer>(c);
                if(walkSecrets)index.AddAs<SecretExfiltrationPoint>(c);
                if(walkLabyrinth)
                {
                    index.AddAs<TrapSyncable>(c);index.AddAs<DamageTrigger>(c);index.AddAs<HandlerShoot>(c);
                    index.AddAs<HandlerExplosion>(c);index.AddAs<HandlerDamage>(c);index.AddAs<TriggerZone>(c);
                    index.AddAs<Door>(c);index.AddAs<HandlerRequirements>(c);index.AddAs<HandlerRequirementsWithFailedTrigger>(c);
                    index.AddAs<HandlerInteractable>(c);
                }
            }catch(Exception ex){SceneCacheWarn(ex);}
        }
        components.Clear();
    }
    // At most one root acquisition per slice. Descend a child at a time rather
    // than pushing thousands of child transforms in a single unbounded loop.
    private static bool WalkSceneStep(RaidSceneIndex index,out bool rootAcquired)
    {
        rootAcquired=false;
        if(walkStack.Count>0)
        {
            int top=walkStack.Count-1;var node=walkStack[top];
            if(node.Transform==null){walkStack.RemoveAt(top);return true;}
            if(node.ChildCount<0)
            {
                try
                {
                    var go=node.Transform.gameObject;
                    if(root!=null&&go==root){walkStack.RemoveAt(top);return true;}
                    node.ChildCount=node.Transform.childCount;walkNodes++;
                    IndexSceneNode(go,index);
                }catch(Exception ex){node.ChildCount=Math.Max(0,node.ChildCount);SceneCacheWarn(ex);}
                walkStack[top]=node;return true;
            }
            if(node.Child>=node.ChildCount){walkStack.RemoveAt(top);return true;}
            // Objects can despawn between slices. Rewind by the number removed, with a
            // non-increasing bound so a busy spawner cannot keep a pass alive forever.
            try
            {
                int live=node.Transform.childCount;
                if(live<node.ChildCount)
                {
                    node.Child=Math.Max(0,node.Child-(node.ChildCount-live));
                    node.ChildCount=live;
                }
                if(node.Child>=live){walkStack.RemoveAt(top);return true;}
                int child=node.Child++;walkStack[top]=node;
                var t=node.Transform.GetChild(child);
                if(t!=null)walkStack.Add(new(t));
            }
            catch(Exception ex){walkStack.RemoveAt(top);SceneCacheWarn(ex);}
            return true;
        }
        if(currentRoot!=null){indexedRoots[currentRootId]=currentRoot;currentRoot=null;}
        if(walkRoots!=null)
        {
            if(walkRoot<walkRoots.Length)
            {
                var go=walkRoots[walkRoot++];
                try
                {
                    if(go!=null)
                    {
                        int id=go.GetInstanceID();
                        if(indexedRoots.TryGetValue(id,out var known)&&known!=null&&known==go){walkSkippedRoots++;return true;}
                        if(root!=null&&go==root)return true;
                        currentRoot=go;currentRootId=id;walkNewRoots++;walkStack.Add(new(go.transform));
                    }
                }catch(Exception ex){SceneCacheWarn(ex);}
                return true;
            }
            walkRoots=null;
        }
        if(walkScene>=walkScenes.Count)return false;
        var scene=walkScenes[walkScene++];walkRoot=0;rootAcquired=true;
        try{if(scene.IsValid()&&scene.isLoaded)walkRoots=scene.GetRootGameObjects();else walkHadRootError=true;}
        catch(Exception ex){walkHadRootError=true;SceneCacheWarn(ex);}
        return true;
    }
    private static void ProbeLabrysCandidates(float now,long frameStarted)
    {
        if(!Shoreline||now<nextLabrysProbe||sceneIndex.Get<WorldInteractiveObject>().Count>0)return;
        var items=sceneIndex.LabrysCandidates.Items;long started=System.Diagnostics.Stopwatch.GetTimestamp();
        int end=Math.Min(items.Count,labrysProbeCursor+16);
        while(labrysProbeCursor<end&&System.Diagnostics.Stopwatch.GetElapsedTime(frameStarted).TotalMilliseconds<4.0&&System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds<.25)
        {
            var obj=items[labrysProbeCursor++];
            try{if(obj!=null&&string.Equals(obj.KeyId,LabrysKeyId,StringComparison.OrdinalIgnoreCase))sceneIndex.Add(obj);}catch(Exception ex){SceneCacheWarn(ex);}
        }
        if(labrysProbeCursor>=items.Count){labrysProbeCursor=0;nextLabrysProbe=now+60f;}
        if(logMapPerformance.Value){RecordMapScan("LabrysCandidates",started);RecordMapWork(PerfPart.SceneCache,started);}
    }
    private static void AdvanceSceneCache(float now,long frameStarted)
    {
        // Called only on the active map path, never while F9/Tab/CG suppresses HUD.
        // Do not add work to a frame already occupied by a long plugin update.
        if(Pressed(refreshSceneCacheKey)&&buildingSceneIndex==null){nextScenePass=now;walkFull=true;}
        if(scanCooldown>0){scanCooldown--;return;}
        if(System.Diagnostics.Stopwatch.GetElapsedTime(frameStarted).TotalMilliseconds>2.0)return;
        if(buildingSceneIndex==null&&now>=nextSceneCountCheck)
        {
            nextSceneCountCheck=now+5f;
            try{if(SceneManager.sceneCount!=lastSceneCount)nextScenePass=Math.Min(nextScenePass,now);}catch(Exception ex){SceneCacheWarn(ex);}
        }
        if(buildingSceneIndex==null&&now<nextScenePass)
        {
            ProbeLabrysCandidates(now,frameStarted);
            return;
        }
        long started=System.Diagnostics.Stopwatch.GetTimestamp();bool finished=false,rootAcquired=false;
        int gc0=GC.CollectionCount(0),gc1=GC.CollectionCount(1),gc2=GC.CollectionCount(2),nodesBefore=walkNodes;
        try
        {
            if(buildingSceneIndex==null){BeginScenePass(scenePasses==0||walkFull);nodesBefore=0;}
            var index=buildingSceneIndex!;
            double budget=Safe(sceneCacheBudget.Value,.75f,.25f,2f);
            if(Time.unscaledDeltaTime>.020f)budget=Math.Min(budget,.25);
            // A long frame can precede a burst of Unity lifecycle work. Leave more
            // room for it, without starving the index on sustained low FPS.
            int stepLimit=Time.unscaledDeltaTime>.040f ? SceneStepsPerSlice/4 : SceneStepsPerSlice;
            budget=Math.Min(budget,2.25-System.Diagnostics.Stopwatch.GetElapsedTime(frameStarted).TotalMilliseconds);
            for(int steps=0;steps<stepLimit;steps++)
            {
                if(System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds>=budget)break;
                if(steps>0&&walkStack.Count==0&&walkRoots==null)break;
                if(!WalkSceneStep(index,out rootAcquired)){finished=true;break;}
                if(rootAcquired)break;
            }
        }
        catch(Exception ex){walkHadRootError=true;SceneCacheWarn(ex);finished=true;}
        finally
        {
            double ms=System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if(ms>4)scanCooldown=2;
            walkTotalMs+=ms;walkMaxMs=Math.Max(walkMaxMs,ms);
            if(logMapPerformance.Value){RecordMapScan(rootAcquired?"SceneRoots":"SceneSlice",started);RecordMapWork(PerfPart.SceneCache,started);
                lastSceneGc0=GC.CollectionCount(0)-gc0;lastSceneGc1=GC.CollectionCount(1)-gc1;lastSceneGc2=GC.CollectionCount(2)-gc2;lastSceneNodes=Math.Max(0,walkNodes-nodesBefore);}
        }
        if(!finished)return;
        // A failed refresh must not replace a good prior index with partial data.
        if(buildingSceneIndex!=null&&(!walkHadRootError||scenePasses==0))sceneIndex=buildingSceneIndex;
        else if(walkFull)indexedRoots.Clear(); // retry roots only after a failed explicit rebuild
        buildingSceneIndex=null;walkRoots=null;walkStack.Clear();walkScenes.Clear();scenePasses++;
        nextScenePass=now+RootPollSeconds;bool wasFull=walkFull;walkFull=false;labrysProbeCursor=0;nextLabrysProbe=now;
        log.LogInfo($"DynamicMaps: scene cache map={activeAlias}; pass={scenePasses}; mode={(wasFull?"full":"incremental")}; newRoots={walkNewRoots}; skippedRoots={walkSkippedRoots}; components={walkComponentsRead}; nodes={walkNodes}; errors={walkErrors}; incomplete={walkHadRootError}; totalMs={walkTotalMs:F2}; maxSliceMs={walkMaxMs:F2}; switches={SceneObjects<RaidSwitch>().Count}; quests={SceneObjects<TriggerWithId>().Count}; transits={SceneObjects<TransitPoint>().Count}; labrys={SceneObjects<WorldInteractiveObject>().Count}; btr={SceneObjects<BTRView>().Count}; stops={SceneObjects<PathDestination>().Count}; traps={SceneObjects<TrapSyncable>().Count}; doors={SceneObjects<Door>().Count}; stashContainers={SceneObjects<LootableContainer>().Count}");
    }
}
