using UnityEngine;
namespace Suantou.DynamicMaps;

public sealed record MapInfo(string MapId,string DisplayName,IReadOnlyList<string> LocationIds);
public sealed record MainView(long ViewId,MapInfo Map,bool InRaid,string? ActiveLocationId)
{
    public int FloorId {get;init;}
}
public sealed record PinRequest(string OwnerId,string LocationId,Vector3 World,string Label);
public sealed record FloorInfo(int FloorId,string DisplayName,int SortOrder,bool IsDefault);
public enum TravelKind { Extract, Transit }
public enum Roles { Unknown, PMC, Scav, Both }
public sealed record TravelPoint(TravelKind Kind,string DisplayName,Vector3 World,string PointId,
    string SourceLocationId,int FloorId,string? ExitId=null,Roles AllowedRoles=Roles.Unknown,
    bool? RequiresCoop=null,string? DestinationLocationId=null,string? LocaleKey=null,bool? IsEnabled=null,string? Hint=null);
public sealed record AreaRequest(string OwnerId,string LocationId,string Label,Vector3 CenterWorld,
    bool IsExact,IReadOnlyList<IReadOnlyList<Vector2>> RingsXZ,int? FloorId=null,
    float? RadiusMeters=null,Color? Tint=null,bool Pulse=false);
public enum PreviewMode { Detail, Overview }
public sealed record PreviewRequest(string OwnerId,string LocationId,RectTransform Parent,int WidthPx,int HeightPx,
    Vector3? World=null,string Label="",PreviewMode Mode=PreviewMode.Detail,int? FloorId=null,
    float ZoomFactor=1,float GroundOpacity=1,AreaRequest? Area=null);
public enum FocusResult { Rejected, Accepted, Completed }
public interface IMapApi
{
    int ApiVersion { get; }
    bool IsReady { get; }
    IReadOnlyList<MapInfo> GetMaps();
    MapInfo? FindMap(string locationId);
    bool IsMainMapOpen { get; }
    MainView? Current { get; }
    event Action? StateChanged;
    IDisposable? TryAddPin(long viewId,PinRequest pin);
    IDisposable? TryAddArea(long viewId,AreaRequest area);
    IDisposable? TryOpenMain(string ownerId,string locationId,Vector3? world=null,int? floorId=null,float? zoom=null);
    void CloseMain(IDisposable handle);
    FocusResult TryFocus(string locationId,Vector3? world=null,int? floorId=null,float? zoom=null);
    IReadOnlyList<FloorInfo> GetFloors(string mapId);
    int? ResolveFloor(string mapId,Vector3 world);
    IReadOnlyList<TravelPoint> GetTravelPoints(string locationId);
    bool TryWorldToUV(string mapId,Vector3 world,out Vector2 uv);
    bool TryUVToWorld(string mapId,Vector2 uv,float height,out Vector3 world);
    IDisposable? RequestPreview(PreviewRequest request,Action<bool> onReady);
}
