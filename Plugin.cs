using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using EFT;
using Fika.Core.Main.Components;
using Fika.Core.Main.GameMode;
using Fika.Core.Main.Utils;
using FikaFreeCamera = Fika.Core.Main.FreeCamera.FreeCamera;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.UI;
using UObject = UnityEngine.Object;

namespace Suantou.DynamicMaps;

[BepInPlugin(Id, "dasuantou-DynamicMaps", "1.2.0")]
[BepInDependency("com.fika.core")]
[BepInDependency("com.suantou.selfrevive", BepInDependency.DependencyFlags.SoftDependency)]
public sealed partial class Plugin : BasePlugin
{
    public const string Id = "com.suantou.dynamicmaps";
    private static ManualLogSource log = null!;
    private static ConfigEntry<bool> enabled = null!, circle = null!, headingUp = null!, showDoors = null!, rememberMiniZoom = null!;
    private static ConfigEntry<float> size = null!, top = null!, right = null!, initialRange = null!, lastMiniRange = null!;
    private static ConfigEntry<KeyCode> toggleKey = null!, zoomIn = null!, zoomOut = null!, floorKey = null!, diagnosticKey = null!, fullMapKey = null!;
    private static ConfigEntry<KeyCode> miniGrowKey = null!, miniShrinkKey = null!, miniGrowAltKey = null!, miniShrinkAltKey = null!;
    private static bool active, visible = true, faulted;
    private static float range;
    // No gameplay zoom cap. Numerical guard only: prevent enormous/zero Unity transforms.
    private const float MinViewWidth=.25f, MaxViewWidth=100000f;
    private static CoopHandler? owner;
    private static GameObject? root;
    private static RectTransform? panel, mapRect, arrowRect;
    private static RawImage? mapImage, fullMapImage;
    private static GameObject? miniView, fullView;
    private static RectTransform? fullPanel, fullMapRect, fullArrowRect;
    private static readonly List<DoorSlot> miniDoors = new(), fullDoors = new();
    private static bool lastFull;
    private static Sprite? maskSprite;
    private static readonly Dictionary<string, Texture2D> textures = new();
    private static string assets = "";
    private static int shownFloor = int.MinValue, fullShownFloor = int.MinValue, manualFloor = AutoFloor;
    
    private static bool lastCircle;
    private static string? lastUnsupported;
    private static bool loggedOutside;

    public override void Load()
    {
        log = Log;
        // Policy must be active on the true Fika host, including headless builds.
        // Register packets before any early graphics/asset return.
        try { InitMultiplayerRules(Config); InstallRuleHooks(new Harmony(Id+".rules")); }
        catch(Exception ex){ Log.LogWarning("DynamicMaps: multiplayer policy initialization: "+ex.Message); }
        if (Application.isBatchMode || FikaBackendUtils.IsHeadless)
        {
            Log.LogInfo("DynamicMaps: 1.2.0 headless policy only; no HUD or map assets loaded.");
            return;
        }
        enabled = Config.Bind("General", "Enabled", true, "Enable map HUD for private SPT/Fika raids; the host rules observer stays active when disabled.");
        apiEnabled = Config.Bind("Integrations","EnableMapApi",true,"Allow local map previews and temporary objective overlays from companion mods.");
        circle = Config.Bind("HUD", "Circle", true, "Circular mask; set false for a rectangular fallback.");
        headingUp = Config.Bind("HUD", "HeadingUp", true, "Rotate map with player view; false keeps source map upright.");
        size = Config.Bind("HUD", "SizeAt1080p", 260f, "Map diameter/side in pixels at 1080p, scaled with screen height.");
        top = Config.Bind("HUD", "TopOffsetAt1080p", 110f, "Distance from screen top at 1080p.");
        right = Config.Bind("HUD", "RightOffsetAt1080p", 32f, "Distance from screen right at 1080p.");
        initialRange = Config.Bind("HUD", "ViewWidthMeters", 60f, "Default minimap width in world meters when no remembered zoom is available or RememberMinimapZoom is false. +/- changes content (0.25-100000 m).");
        rememberMiniZoom = Config.Bind("HUD", "RememberMinimapZoom", true, "Remember the last minimap content zoom globally across raids, locations and client restarts. Does not change full-map zoom or panel size.");
        lastMiniRange = Config.Bind("HUD", "LastViewWidthMeters", 0f, "Last minimap view width saved by zoom keys; 0 means use ViewWidthMeters. Set to 0 to reset the remembered zoom before the next raid.");
        showDoors = Config.Bind("Markers", "ShowKeyDoors", true, "Show known locked doors, vehicles, safes and stashes and live Labyrinth key/puzzle doors; cross-floor visibility follows ShowCrossFloor.");
        fullMapKey = Config.Bind("Keys", "HoldFullMap", KeyCode.M, "Hold to show the entire selected floor; release to return to minimap.");
        toggleKey = Config.Bind("Keys", "Toggle", KeyCode.F9, "Show/hide minimap.");
        zoomIn = Config.Bind("Keys", "ZoomIn", KeyCode.PageUp, "Zoom in.");
        zoomOut = Config.Bind("Keys", "ZoomOut", KeyCode.PageDown, "Zoom out.");
        miniGrowKey = Config.Bind("Keys", "IncreaseMinimapSize", KeyCode.Equals, "Shared minimap +/= key: zoom map content; hold Ctrl to increase panel size instead.");
        miniShrinkKey = Config.Bind("Keys", "DecreaseMinimapSize", KeyCode.Minus, "Shared minimap - key: zoom map content out; hold Ctrl to decrease panel size instead.");
        miniGrowAltKey = Config.Bind("Keys", "IncreaseMinimapSizeAlt", KeyCode.KeypadPlus, "Alternative zoom-in key; hold Ctrl to increase panel size instead.");
        miniShrinkAltKey = Config.Bind("Keys", "DecreaseMinimapSizeAlt", KeyCode.KeypadMinus, "Alternative zoom-out key; hold Ctrl to decrease panel size instead.");
        floorKey = Config.Bind("Keys", "CycleFloor", KeyCode.None, "Optional key: cycle the current map levels and automatic.");
        diagnosticKey = Config.Bind("Keys", "LogPosition", KeyCode.None, "Optional key to log local position and projected map position for calibration.");
        InitUiLanguage(Config);
        InitInteractionConfig(Config);
        InitMarkerConfig(Config);
        InitFloorMarkers(Config);
        InitRaidDetails(Config);
        InitNavigationConfig(Config);
        InitSpectatorConfig(Config);
        InitSpectatorSelection(Config);
        InitLabyrinthDetails(Config);
        InitMapPerf(Config);
        InitSceneCache(Config);
        InitRenderingPerformance(Config);
        InitWorkshopConfig(Config);
        InitAtlasConfig(Config);
        InitFloorFocus(Config);
        InitHudVisibility(Config);
        InitExtractionHudPriority(Config);
        InitTutorialConfig(Config);
        InitMapPings(Config);
        InitHazardConfig(Config);
        InitBtrStopConfig(Config);
        InitLegendConfig(Config);
        InitLegendFilters(Config);
        InitReferencePoints(Config);
        InitHiddenCacheConfig(Config);
        InitLandmarkConfig(Config);
        InitGridConfig(Config);
        assets = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!, "Assets");
        if (!enabled.Value) { Log.LogInfo("DynamicMaps: HUD disabled by configuration; multiplayer policy retained."); return; }
        var harmony = new Harmony(Id);
        try
        {
            foreach (var name in new[]{"arrow", "circle", "lock", "dot", "dead", "exit", "transit", "switch", "quest", "btr", "pin", "btrstop", "minepoint", "trap", "keyspawn", "specialspawn", "easteregg", "buriedbarrel", "buriedcrate", "airdrop"})
                if (!File.Exists(Path.Combine(assets, name + ".png"))) throw new FileNotFoundException("Missing map asset: " + name + ".png");
            ReadRaidMetadata();
            ReadTransitMetadata();
            ReadRouteIndex();
            LoadMapPacks();
            LoadLandmarks();
            LoadReferencePoints();
            LoadHiddenCaches();
            var update = AccessTools.DeclaredMethod(typeof(CoopHandler), "Update", Type.EmptyTypes) ?? throw new MissingMethodException("CoopHandler.Update");
            var destroy = AccessTools.DeclaredMethod(typeof(CoopHandler), "OnDestroy", Type.EmptyTypes) ?? throw new MissingMethodException("CoopHandler.OnDestroy");
            // Observers only: never skip native methods or remove SelfRevive's existing Update patch.
            var existing = Harmony.GetPatchInfo(update)?.Owners;
            if (existing != null && existing.Any()) Log.LogInfo("DynamicMaps: Update observer coexists with: " + string.Join(", ", existing));
            harmony.Patch(update, postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterUpdate)));
            harmony.Patch(destroy, postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterDestroy)));
            if (Harmony.GetPatchInfo(update)?.Owners.Contains(Id) != true || Harmony.GetPatchInfo(destroy)?.Owners.Contains(Id) != true)
                throw new InvalidOperationException("Hook verification failed");
            active = true;
            Log.LogInfo("DynamicMaps: 1.2.0 Satellite / SPT 5.0.x + Fika / 60 non-default floors with background dimming / protocol 2 (unchanged).");
            InstallSpectatorHook(harmony);
            InstallMapPingHook(harmony);
            InstallTutorialDriver(harmony);
            Log.LogInfo("DynamicMaps: 2/2 observers installed. Multi-map; interactive map, dynamic markers and full-map navigation.");
        }
        catch (Exception ex) { active = false; try { harmony.UnpatchSelf(); } catch {} Log.LogError("DynamicMaps: disabled: " + ex); }
    }

    private static float Safe(float value, float fallback, float min, float max) => float.IsFinite(value) ? Math.Clamp(value,min,max) : fallback;
    private static float RestoreMiniZoom()
    {
        float fallback=Safe(initialRange.Value,60,MinViewWidth,MaxViewWidth);
        float saved=lastMiniRange.Value;
        return rememberMiniZoom.Value&&float.IsFinite(saved)&&saved>0f
            ?Safe(saved,fallback,MinViewWidth,MaxViewWidth):fallback;
    }
    private static void SaveMiniZoom()
    {
        // Called only after an actual discrete zoom-key change, never during rendering.
        // BepInEx config entries persist through the usual SaveOnConfigSet mechanism.
        if(!rememberMiniZoom.Value||lastMiniRange.Value==range)return;
        try { lastMiniRange.Value=range; }
        catch(Exception ex){log.LogWarning("DynamicMaps: minimap zoom save: "+ex.Message);}
    }
    private static bool Pressed(ConfigEntry<KeyCode> key) => Application.isFocused && key.Value != KeyCode.None && Input.GetKeyDown(key.Value);
    private static bool hudHidden;
    private static void Hide(bool restoreCursor=true)
    {
        if(hudHidden&&!lastFull&&inputNode==null&&!cursorReady&&!cursorChanged)return;
        ResetExtractionHudPriority();nextMiniOverlay=0;mapPerfActive=false;
        EndInteraction(restoreCursor);lastFull=false;
        if(root!=null&&root.activeSelf)root.SetActive(false);
        hudHidden=true;
    }
    private static void ClearHud()
    {
        pendingHud?.Dispose();pendingHud=null;
        Hide();
        if (root != null) UObject.Destroy(root);
        if (maskSprite != null) UObject.Destroy(maskSprite);
        foreach (var tex in textures.Values) if (tex != null) UObject.Destroy(tex);
        textures.Clear(); ClearAtlasTextureCache(); root = null; panel = mapRect = arrowRect = null; mapImage = null; maskSprite = null;
        miniView = fullView = null; fullPanel = fullMapRect = fullArrowRect = null; fullMapImage = null;
        miniDoors.Clear(); fullDoors.Clear(); lastFull = false;
        shownFloor = fullShownFloor = int.MinValue;
        ClearMarkerHud();
        ClearFloorMarkerHud();
        ClearInteractionHud();
        ClearNavigationHud();
        ClearAtlasHud();
        ClearFloorFocus();
        ClearHazardHud();
        ClearBtrStopHud();
        ClearLegendHud();
        ClearLandmarkHud();
        ClearGridHud();
        ClearPingDistanceHud();
    }
    private static void ResetRaid(CoopHandler? h)
    {
        ClearHud(); currentMap=null; spectatorView=false; owner = h; visible = true; faulted = false; manualFloor = AutoFloor;
        range = RestoreMiniZoom(); lastUnsupported = null;
        ResetMarkers();
        ResetHudVisibility();
        uiLanguageResolved=false; // new raid: read the actual client locale before creating UI
    }
    public static void AfterDestroy(CoopHandler __instance)
    {
        if(TutorialSessionActive)return;
        try { if (owner == __instance) { ClearHud(); currentMap=null; spectatorView=false; owner = null; ResetHudVisibility(); ResetMarkers(); } }
        catch (Exception ex) { log.LogWarning("DynamicMaps: cleanup: " + ex.Message); }
    }
    public static void AfterUpdate(CoopHandler __instance)
    {
        if (!active || !CanResumeCoopAfterTutorial(__instance)) return;
        long mapUpdateStarted=System.Diagnostics.Stopwatch.GetTimestamp();
        BeginMapPerfFrame();
        try
        {
            if (owner != __instance) ResetRaid(__instance);
            if (faulted) return;
            var p = __instance.MyPlayer;
            if (!enabled.Value || FikaBackendUtils.IsHeadless || __instance.LocalGameInstance is not CoopGame game || game.Status != GameStatus.Started ||
                p == null || !p.IsYourPlayer || p.IsAI || p.HealthController == null || __instance.ExtractedPlayers == null) { Hide(); return; }
            EnsureRaidUiLanguage();
            var spectator=FindActiveSpectator(__instance);
            bool observing=spectator!=null;
            if(spectatorView!=observing) { EndInteraction(); lastFull=false; spectatorView=observing; log.LogInfo("DynamicMaps: spectator camera view="+observing); }
            if(!observing && (FikaBackendUtils.IsSpectator || !__instance.ShouldSync || p.Downed || !p.HealthController.IsAlive || __instance.ExtractedPlayers.Contains(p.NetId))) { Hide(); return; }
            if(SuppressHudForNativeUi(p,observing))return;
            string map = p.Location ?? "";
            if(IsTutorialAlias(map)) { Hide(); return; } // Native tutorial owns its own HUD.
            RenderRaidHud(p,map,__instance,game,spectator,mapUpdateStarted);
        }
        catch (Exception ex)
        {
            if(TryRollbackAtlas(ex))return;
            faulted = true; try { ClearHud(); } catch {} log.LogError("DynamicMaps: HUD disabled for this raid: " + ex);
        }
        finally { FinishMapPerfFrame(mapUpdateStarted); }
    }
    // Shared rendering only. Native tutorial uses no Fika actor/exfil state or networking.
    private static void RenderRaidHud(Player p,string map,CoopHandler? handler,CoopGame? game,FikaFreeCamera? spectator,long mapUpdateStarted)
    {
        bool observing=spectator!=null;
        // Explicit local survey only, before map selection so an unknown map can be surveyed.
        if(handler!=null&&!observing&&workshopEnabled.Value&&Pressed(workshopKey)) MaybeCaptureWorkshopTile(map,p.Position);
        long selectionStart=currentMap==null||activeAlias!=map?PerfStart():0;
        if (!SelectMap(map)) return;
        RecordMapWork(PerfPart.MapSelection,selectionStart);
        if (Pressed(toggleKey)) visible = !visible;
        var holdKey=RaidFullMapKey(observing);
        bool full = Application.isFocused && holdKey != KeyCode.None && Input.GetKey(holdKey);
        if (!full) { if(!Application.isFocused && lastFull) cancelFullUntilRelease=true; if(lastFull||cursorReady||cursorChanged||inputNode!=null)EndInteraction(); if(Application.isFocused) { suppressUntilRelease=false; cancelFullUntilRelease=false; } }
        if(full && cancelFullUntilRelease) full=false;
        if (!visible && !full) { Hide(); return; }
        if (!full && visible) UpdateMiniControls();
        if (!full && Pressed(floorKey)) manualFloor = StepFloor(manualFloor,1,true);
        var pos = observing?spectator!.transform.position:p.Position;
        float yaw = observing?spectator!.transform.eulerAngles.y:p.Rotation.x;
        if (!float.IsFinite(pos.x) || !float.IsFinite(pos.y) || !float.IsFinite(pos.z) || !float.IsFinite(yaw)) { Hide(); return; }
        // Bounds are from older source map revisions. Hide on out-of-range positions rather than misleading navigation.
        bool withinMap=InMap(pos);
        if(!withinMap && (!loggedOutside||Pressed(diagnosticKey))) { loggedOutside=true; log.LogWarning($"DynamicMaps: outside calibrated bounds map={map}; x={pos.x:F2} y={pos.y:F2} z={pos.z:F2}; no local arrow"); }
        if(!withinMap && (!full || (currentMap!.Factory&&!observing))) { Hide(); return; }
        var actualPosition=pos;
        if(!withinMap) pos=new Vector3(WorldCenter.x,pos.y,WorldCenter.y); // Full map remains browsable; do not draw a false camera marker.
        bool rebuiltHud=pendingHud!=null||root==null||lastCircle!=circle.Value;
        if (rebuiltHud)
        {
            if(pendingHud==null||root==null||lastCircle!=circle.Value)
            {
                if(TutorialSessionActive&&!AllowTutorialHudBuild())return;
                ClearHud();lastCircle=circle.Value;
                pendingHud=BuildHud(FloorAt(pos),full).GetEnumerator();
            }
            // Never publish a partially constructed HUD. ClearHud cancels on reset or map switch.
            mapPerfActive=true;
            long slice=System.Diagnostics.Stopwatch.GetTimestamp();
            do
            {
                long start=PerfStart();
                if(!pendingHud.MoveNext()){pendingHud.Dispose();pendingHud=null;break;}
                RecordMapWork(pendingHud.Current,start);
                // Keep native image decoding and heavy UI stages on separate frames.
                if(pendingHud.Current is PerfPart.HudHazards or PerfPart.TextureLoad)break;
            }while(System.Diagnostics.Stopwatch.GetElapsedTime(slice).TotalMilliseconds<2.0);
            if(pendingHud!=null)return;
        }
        if (root == null) return;
        hudHidden=false;
        if (!root.activeSelf) root.SetActive(true);
        mapPerfActive=true;
        float pixels = Layout();
        int actualFloor = FloorAt(pos);
        int autoDisplayFloor=StableAutomaticFloor(actualFloor,Time.realtimeSinceStartup);
        int badgeActualFloor=withinMap?actualFloor:AutoFloor;
        int floor = manualFloor == AutoFloor ? autoDisplayFloor : manualFloor;
        string miniTexture=AtlasTexture(floor,false);
        bool miniFloorChanged=shownFloor!=floor||shownMiniTexture!=miniTexture;
        if (miniFloorChanged&&!full)
        {
            var textureStarted=PerfStart();
            var tex = GetAtlasTexture(floor,false); RecordMapWork(PerfPart.TextureLoad,textureStarted); shownMiniTexture=miniTexture;
            mapImage!.texture = tex; shownFloor = floor;
            log.LogInfo($"DynamicMaps: {currentMap!.Id} floor={floor}; x={pos.x:F2}, y={pos.y:F2}, z={pos.z:F2}");
        }
        Vector2 mapPosition = Project(pos.x,pos.z);
        float heading = MapHeading(yaw);
        float rotation = headingUp.Value ? -heading : 0f;
        float scale = pixels / range;
        mapRect!.sizeDelta = ImageSize * scale;
        mapRect.localRotation = Quaternion.Euler(0,0,rotation);
        mapRect.anchoredPosition = Rotate(-mapPosition,rotation)*scale;
        float selfRotation=headingUp.Value ? 0f : heading;
        arrowRect!.localRotation = Quaternion.Euler(0,0,selfRotation);
        bool showMini=!full&&!MiniObscuresExtractionUi(pixels,rebuiltHud||lastFull);
        bool miniRestored=showMini&&!miniView!.activeSelf;
        if (miniView!.activeSelf != showMini) miniView.SetActive(showMini);
        if (fullView!.activeSelf != full) fullView.SetActive(full);
        float factor = Math.Max(.25f,Screen.height/1080f);
        if(handler!=null && game!=null && p is Fika.Core.Main.Players.FikaPlayer me)
        {
            RefreshMarkers(handler,me,game);
            RefreshMapPings();
            RefreshReferencePoints(Time.realtimeSinceStartup);
            RefreshHiddenCaches();
        }
        float miniSelfPx=22f*factor*(floor!=actualFloor&&showCrossFloor.Value?OtherFloorScale:1f);
        arrowRect.sizeDelta=new Vector2(miniSelfPx,miniSelfPx);
        UpdateFloorBadge(ref miniSelfBadge,arrowRect.transform,actualFloor,floor,actualFloor,miniSelfPx,factor,-selfRotation);
        // Keep self/camera transform per-frame; marker samples are already cached.
        if(!full)UpdateMiniPinDistance(scale,floor,actualFloor,pos,mapPosition,rotation,withinMap,factor);
        if(!full && MiniOverlayDue(Time.realtimeSinceStartup,rebuiltHud||lastFull||miniFloorChanged||miniRestored,scale))
        {
            var overlayStarted=PerfStart();
            UpdateDoors(miniDoors, floor, badgeActualFloor, scale, 17f*factor, rotation,mapPosition,range);
            RenderMarkers(miniActors,mapRect!,floor,badgeActualFloor,scale,rotation,false,mapPosition,range);
            PlaceMiniLandmarks(floor,scale,rotation,mapPosition,factor);
            RecordMapWork(PerfPart.MiniOverlay,overlayStarted);
        }
        if (full)
        {
            var fullStarted=PerfStart();
            if (!lastFull) { selectedFullFloor=actualFloor; followFullFloor=true; ResetFullNavigation(); }
            if (followFullFloor) selectedFullFloor=autoDisplayFloor;
            if (Pressed(floorKey) || Input.GetKeyDown(KeyCode.UpArrow)) { selectedFullFloor=StepFloor(selectedFullFloor,1); followFullFloor=false; }
            if(Input.GetKeyDown(KeyCode.DownArrow)) { selectedFullFloor=StepFloor(selectedFullFloor,-1); followFullFloor=false; }
            // Fixed viewport, shared translation/scale for map, all markers and hover tests.
            float fit=LayoutFullViewport(factor);
            UpdateFullInteraction(fit, actualFloor);
            UpdateHeadingButton();
            UpdateCrossFloorHud(factor);
            UpdateBtrStopHud(factor);
            UpdateLandmarkHud(factor);
            LayoutGridHud(factor);
            UpdateLegendHud(factor);
            bridge?.ApplyFocus(fit);
            float fullScale=UpdateFullNavigation(fit,factor,mapPosition,actualFloor,withinMap);
            fullMapRect!.sizeDelta=ImageSize*fullScale;
            fullMapRect.anchoredPosition=fullPan;
            UpdateFullGrid(fullScale);
            int displayFloor=selectedFullFloor;
            HandleMapPing(fullScale,displayFloor,pos,p);
            UpdateLatestPinDistance(fullScale,displayFloor,actualFloor,pos,withinMap,factor);
            string largeTexture=AtlasTexture(displayFloor,true);
            if (fullShownFloor != displayFloor || shownLargeTexture!=largeTexture) {
                var textureStarted=PerfStart();
                fullMapImage!.texture=GetAtlasTexture(displayFloor,true); RecordMapWork(PerfPart.TextureLoad,textureStarted); fullShownFloor=displayFloor; shownLargeTexture=largeTexture;
                log.LogInfo("DynamicMaps: full map floor="+displayFloor+"; actual="+actualFloor);
            }
            fullArrowRect!.gameObject.SetActive(withinMap); // Self remains available even when every legend category is off.
            fullArrowRect.anchoredPosition = mapPosition*fullScale;
            float ownPx=26f*factor*(displayFloor!=actualFloor?OtherFloorScale:1f);
            fullArrowRect.sizeDelta = new Vector2(ownPx,ownPx);
            fullArrowRect.localRotation = Quaternion.Euler(0,0,heading);
            UpdateFloorBadge(ref fullSelfBadge,fullArrowRect.transform,actualFloor,displayFloor,actualFloor,ownPx,factor,-heading);
            if(FullOverlayDue(Time.realtimeSinceStartup,rebuiltHud||!lastFull,displayFloor,badgeActualFloor,fullScale,fullPan,mapPosition))
            {
                UpdateDoors(fullDoors, displayFloor, badgeActualFloor, fullScale, 22f*factor, 0f);
                RenderMarkers(fullActors,fullMapRect!,displayFloor,badgeActualFloor,fullScale,0f,true,mapPosition,range);
                fullArrowRect.SetAsLastSibling();
            }
            HandleCorpseSelection(fullScale,displayFloor,factor);
            if(handler!=null)HandleSpectatorSelection(spectator,handler,fullScale,displayFloor,factor);
            UpdateFullTooltip(fullScale, displayFloor, badgeActualFloor);
            RecordMapWork(PerfPart.FullOverlay,fullStarted);
        }
        UpdateHazardHud(floor,full?selectedFullFloor:floor);
        UpdateFloorFocus(full,full?selectedFullFloor:floor);
        TrimAtlasTextures();
        if(handler!=null)AdvanceSceneCache(Time.realtimeSinceStartup,mapUpdateStarted);
        if (full != lastFull) { lastFull = full; log.LogInfo("DynamicMaps: full map " + (full ? "opened" : "closed")); }
        if (Pressed(diagnosticKey)) {var actualProjection=Project(actualPosition.x,actualPosition.z);log.LogInfo($"DynamicMaps: map={map}, world=({actualPosition.x:F2},{actualPosition.y:F2},{actualPosition.z:F2}), withinCalibrationMargin={withinMap}, yaw={yaw:F1}, projected=({actualProjection.x:F2},{actualProjection.y:F2}), floor={floor}, range={range:F1}");}
    }
    private static IEnumerable<PerfPart> CreateDoors(Transform parent, List<DoorSlot> output)
    {
        var tex = GetTexture("lock");
        foreach (var door in currentMap!.Doors)
        {
            Raw("KeyDoor: " + door.Name,parent,tex,Color.white,out var rect);
            output.Add(new DoorSlot{Icon=rect,Floor=door.FloorOverride??FloorAt(door.Position),Position=Project(door.Position.x,door.Position.z)});
            if((output.Count&7)==0)yield return PerfPart.HudDoors;
        }
    }
    private static void UpdateDoors(List<DoorSlot> markers,int floor,int actualFloor,float scale,float iconSize,float rotation,Vector2? playerPosition=null,float viewWidth=0f)
    {
        if(playerPosition.HasValue)miniDoorPositions.Clear();
        for (int i=0;i<currentMap!.Doors.Length;i++)
        {
            var slot=markers[i];var marker=slot.Icon;
            int targetFloor=slot.Floor;
            bool show=showDoors.Value && ShowMarkerFloor(targetFloor,floor);
            // Minimap: don't update clipped doors on the far side of the map.
            var position=slot.Position;
            if(show&&playerPosition.HasValue){float radius=viewWidth*.78f;show=(position-playerPosition.Value).sqrMagnitude<=radius*radius;}
            else if(show&&fullPanel!=null)show=Hit(fullPan+position*scale,Vector2.zero,fullPanel.sizeDelta+new Vector2(100f,100f));
            if (slot.Visible!=show){marker.gameObject.SetActive(show);slot.Visible=show;}
            if (!show) continue;
            float px=iconSize*(targetFloor!=floor?OtherFloorScale:1f);
            marker.sizeDelta=new Vector2(px,px);
            marker.anchoredPosition=position*scale;
            if(playerPosition.HasValue)miniDoorPositions.Add(position*scale);
            // Icon stays upright in heading-up minimap; parent holds world rotation.
            marker.localRotation=Quaternion.Euler(0,0,-rotation);
            UpdateFloorBadge(ref slot.Badge,marker.transform,targetFloor,floor,actualFloor,px,Math.Max(.25f,Screen.height/1080f),0f);
        }
    }
    private static Vector2 Project(float x,float z) => currentMap!.Rotation switch { 90f=>new(-(z-WorldCenter.y),x-WorldCenter.x),180f=>new(-(x-WorldCenter.x),-(z-WorldCenter.y)),270f=>new(z-WorldCenter.y,-(x-WorldCenter.x)),_=>new(x-WorldCenter.x,z-WorldCenter.y) };
    private static Vector2 Rotate(Vector2 v,float deg)
    {
        float a=deg*Mathf.Deg2Rad, c=Mathf.Cos(a), s=Mathf.Sin(a);
        return new Vector2(v.x*c-v.y*s,v.x*s+v.y*c);
    }
    private static Texture2D GetTexture(string name)=>GetTextureBytes(name,null);
    private static Texture2D GetTextureBytes(string name,byte[]? verified)
    {
        if (textures.TryGetValue(name,out var cached) && cached != null) {if(IsAtlasTextureName(name))atlasCacheHits++;TouchAtlasTexture(name);return cached;}
        bool atlasImage=IsAtlasTextureName(name);if(atlasImage)atlasCacheMisses++;
        long decodeStarted=atlasImage?PerfStart():0;
        var bytes = verified??File.ReadAllBytes(TexturePath(name));
        var tex = new Texture2D(2,2,TextureFormat.RGBA32,false);
        try
        {
            if (!ImageConversion.LoadImage(tex,new Il2CppStructArray<byte>(bytes),name != "circle")) throw new InvalidDataException("Invalid texture: " + name);
            tex.wrapMode = TextureWrapMode.Clamp; tex.filterMode = FilterMode.Bilinear;
            textures[name]=tex; TouchAtlasTexture(name); return tex;
        }
        catch { UObject.Destroy(tex); throw; }
        finally {RecordMapWork(PerfPart.TextureDecode,decodeStarted);}
    }
    private static GameObject RectObject(string name, Transform? parent)
    {
        var types = new Il2CppReferenceArray<Il2CppSystem.Type>(1);
        types[0] = Il2CppType.Of<RectTransform>();
        var obj = new GameObject(name,types);
        if (parent != null) obj.transform.SetParent(parent,false);
        return obj;
    }
    private static RectTransform Center(GameObject go)
    {
        var r=go.GetComponent<RectTransform>();
        r.anchorMin=r.anchorMax=r.pivot=new Vector2(.5f,.5f); r.anchoredPosition=Vector2.zero;
        return r;
    }
    private static RawImage Raw(string name,Transform parent,Texture tex,Color color,out RectTransform rect)
    {
        var go=RectObject(name,parent); rect=Center(go);
        var image=go.AddComponent<RawImage>(); image.texture=tex; image.color=color; image.raycastTarget=false;
        return image;
    }
    private static IEnumerator<PerfPart>? pendingHud;
    private static IEnumerable<PerfPart> BuildHud(int initialFloor,bool full)
    {
        root=RectObject("Suantou.DynamicMaps.HUD",null);
        root.SetActive(false);
        var canvas=root.AddComponent<Canvas>(); canvas.renderMode=RenderMode.ScreenSpaceOverlay; canvas.sortingOrder=100;
        // No GraphicRaycaster: full map uses manual hit tests and a temporary native input node.
        var clip=RectObject("Clip",root.transform); miniView=clip; panel=clip.GetComponent<RectTransform>();
        panel.anchorMin=panel.anchorMax=panel.pivot=new Vector2(1,1);
        if (lastCircle)
        {
            var mask=clip.AddComponent<Image>(); var tex=GetTexture("circle");
            maskSprite=Sprite.Create(tex,new Rect(0,0,tex.width,tex.height),new Vector2(.5f,.5f),100f);
            mask.sprite=maskSprite; mask.raycastTarget=false; mask.color=Color.white;
            clip.AddComponent<Mask>().showMaskGraphic=false;
        }
        else clip.AddComponent<RectMask2D>();
        Raw("Background",clip.transform,Texture2D.whiteTexture,new Color(.075f,.10f,.12f,.96f),out var bg);
        bg.anchorMin=Vector2.zero; bg.anchorMax=Vector2.one; bg.offsetMin=bg.offsetMax=Vector2.zero;
        mapImage=Raw("MapLayer",clip.transform,Texture2D.whiteTexture,Color.white,out var map); mapRect=map;
        yield return PerfPart.HudBuild;
        foreach(var part in CreateDoors(mapRect,miniDoors))yield return part;
        yield return PerfPart.HudDoors;
        Raw("Player",clip.transform,GetTexture("arrow"),Color.white,out var arrow); arrowRect=arrow;
        fullView=RectObject("FullMap",root.transform); fullPanel=Center(fullView);
        fullView.AddComponent<RectMask2D>();
        Raw("Full map viewport background",fullView.transform,Texture2D.whiteTexture,new Color(.075f,.10f,.12f,.96f),out var fullBg);
        fullBg.anchorMin=Vector2.zero; fullBg.anchorMax=Vector2.one; fullBg.offsetMin=fullBg.offsetMax=Vector2.zero;
        fullMapImage=Raw("FullMapLayer",fullView.transform,Texture2D.whiteTexture,Color.white,out var fm); fullMapRect=fm;
        yield return PerfPart.HudBuild;
        foreach(var part in CreateDoors(fullMapRect,fullDoors))yield return part;
        yield return PerfPart.HudDoors;
        Raw("FullPlayer",fm.transform,GetTexture("arrow"),Color.white,out var fa); fullArrowRect=fa;
        yield return PerfPart.HudBuild;
        try{uiFont=SharedHudFont();}catch(Exception ex){log.LogWarning("DynamicMaps: font unavailable: "+ex.Message);}
        yield return PerfPart.HudFont;
        CreateInteractionHud(0);
        yield return PerfPart.HudInteraction;
        CreateInteractionHud(1);
        yield return PerfPart.HudLabels;
        CreateInteractionHud(2);
        yield return PerfPart.HudTooltip;
        CreateHeadingButton();
        yield return PerfPart.HudHeading;
        CreateNavigationHud();
        yield return PerfPart.HudNavigation;
        CreateAtlasHud();
        yield return PerfPart.HudAtlas;
        CreateCrossFloorHud();
        yield return PerfPart.HudCrossFloor;
        CreateHazardHud();
        yield return PerfPart.HudHazards;
        CreateBtrStopHud();
        yield return PerfPart.HudBtrStop;
        foreach(var part in CreateLegendHud())yield return part;
        yield return PerfPart.HudLegend;
        CreateLandmarkHud();
        yield return PerfPart.HudLandmark;
        CreateGridHud();
        yield return PerfPart.HudGrid;
        fullView.SetActive(false);
        // Warm the same texture cache before the first marker refresh; re-evaluate
        // floor, zoom and input on publication in case they changed during staging.
        GetAtlasTexture(manualFloor==AutoFloor?initialFloor:manualFloor,full);
        yield return PerfPart.TextureLoad;
        log.LogInfo("DynamicMaps: "+currentMap!.Id+" HUD created; shape="+(lastCircle?"circle":"square"));
    }
    private static void UpdateMiniControls()
    {
        // Use the same configurable +/- keys for content zoom and Ctrl+window resize.
        // Retain the existing config keys so upgrading does not discard user bindings.
        if (!Application.isFocused) return;
        bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
        bool grow = Pressed(miniGrowKey) || Pressed(miniGrowAltKey) ||
            (miniGrowKey.Value == KeyCode.Equals && Input.GetKeyDown(KeyCode.Plus));
        bool shrink = Pressed(miniShrinkKey) || Pressed(miniShrinkAltKey);
        if (ctrl)
        {
            // Exclusive branch: resizing never changes world coverage, even if a zoom alias is also pressed.
            if (grow == shrink) return;
            float old = Safe(size.Value,260,120,600), next = Math.Clamp(old+(grow?20f:-20f),120f,600f);
            if (Math.Abs(next-old)<.1f) return;
            try { size.Value=next; log.LogInfo($"DynamicMaps: minimap size={next:F0} at 1080p; view width unchanged={range:F1}m"); }
            catch(Exception ex){log.LogWarning("DynamicMaps: minimap size setting: "+ex.Message);}
            return;
        }
        // Existing PageUp/PageDown bindings remain optional zoom aliases; OR prevents a double step.
        bool closer = grow || Pressed(zoomIn);
        bool farther = shrink || Pressed(zoomOut);
        if (closer == farther) return;
        float previousRange=range;
        range = Safe(closer ? range/1.25f : range*1.25f,60,MinViewWidth,MaxViewWidth);
        if(range==previousRange)return;
        SaveMiniZoom();
        log.LogDebug($"DynamicMaps: minimap view width={range:F2}m");
    }
    private static float Layout()
    {
        float factor=Math.Max(.25f,Screen.height/1080f);
        float px=Math.Min(Safe(size.Value,260,120,600)*factor, Math.Min(Screen.width,Screen.height)*.75f);
        panel!.sizeDelta=new Vector2(px,px);
        panel.anchoredPosition=new Vector2(-Math.Min(Safe(right.Value,32,0,1500)*factor,Math.Max(0,Screen.width-px)), -Math.Min(Safe(top.Value,110,0,1500)*factor,Math.Max(0,Screen.height-px)));
        return px;
    }
}
