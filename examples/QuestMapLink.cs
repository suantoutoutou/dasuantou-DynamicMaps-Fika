#nullable enable
using System;
using Suantou.DynamicMaps;
using UnityEngine;

namespace QuestPreview.Integration;

// Call on the Unity main thread. Keep one instance per active quest target.
// Construct only after checking the map mod version. This is not a BepInEx plugin.
public sealed class QuestMapLink : IDisposable
{
    const string Owner="com.volcano.questpreview";
    readonly IMapApi api;
    readonly PinRequest pin;
    IDisposable? window, marker, preview;
    long? drawn;
    bool disposed, attached;
    QuestMapLink(IMapApi api, PinRequest pin){this.api=api;this.pin=pin;}

    public static QuestMapLink? Show(string locationId,Vector3 world,string label)
    {
        var api=Plugin.Api;
        if(api==null||!api.IsReady||api.FindMap(locationId)==null)return null;
        var link=new QuestMapLink(api,new(Owner,locationId,world,label));
        if(!api.IsMainMapOpen)
        {
            link.window=api.TryOpenMain(Owner,locationId,world,zoom:3);
            if(link.window==null)return null;
        }
        else if(api.TryFocus(locationId,world,zoom:3)==FocusResult.Rejected)return null;
        api.StateChanged+=link.Refresh;
        link.attached=true;
        link.Refresh();
        return link;
    }

    public void Preview(RectTransform parent,Action<bool> complete)
    {
        if(disposed)return;
        preview?.Dispose();
        preview=api.RequestPreview(new(Owner,pin.LocationId,parent,420,260,pin.World,pin.Label),complete);
        if(preview==null)complete(false);
    }

    void Refresh()
    {
        if(disposed)return;
        if(!api.IsMainMapOpen){Dispose();return;}
        var v=api.Current;
        if(v!=null && drawn==v.ViewId)return;
        marker?.Dispose();marker=null;drawn=null;
        if(v==null||!string.Equals(v.ActiveLocationId,pin.LocationId,StringComparison.OrdinalIgnoreCase))return;
        marker=api.TryAddPin(v.ViewId,pin);
        if(marker!=null)drawn=v.ViewId;
    }
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        if(attached)api.StateChanged-=Refresh;
        preview?.Dispose();marker?.Dispose();window?.Dispose();
    }
}
