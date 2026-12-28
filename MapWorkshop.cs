using BepInEx.Configuration;
using System.Text.Json;
using UnityEngine;
using UnityEngine.SceneManagement;
using UObject=UnityEngine.Object;

namespace Suantou.DynamicMaps;

public sealed partial class Plugin
{
    // A strictly opt-in raw survey capture. This is NOT an automatic map update,
    // does not replace the active camera, and never changes world objects/colliders.
    // A render may omit streamed/cullable scenery or fail with the game's render pipeline.
    private static ConfigEntry<bool> workshopEnabled=null!;
    private static ConfigEntry<KeyCode> workshopKey=null!;
    private static ConfigEntry<float> workshopSpan=null!,workshopTopY=null!,workshopDepth=null!;
    private static ConfigEntry<int> workshopPixels=null!;
    private static ConfigEntry<string> workshopLayer=null!;
    private static float nextWorkshopCapture;
    private static void InitWorkshopConfig(ConfigFile cfg)
    {
        workshopEnabled=cfg.Bind("Workshop","Enabled",false,"EXPERIMENTAL: allow one raw top-down survey tile per deliberate key press in a private Fika raid. May briefly stall rendering. Off by default.");
        workshopKey=cfg.Bind("Workshop","CaptureKey",KeyCode.None,"Optional capture key, e.g. F11. Do not share with gameplay controls.");
        workshopSpan=cfg.Bind("Workshop","TileMeters",256f,"Square grid tile width in world meters (32-512). Keep fixed for a survey.");
        workshopPixels=cfg.Bind("Workshop","TilePixels",1024,"Square image dimension (256-2048). Keep fixed for a survey.");
        workshopTopY=cfg.Bind("Workshop","CameraWorldY",300f,"Absolute top-down camera world Y, not relative to player. Keep fixed per survey layer; choose a lower plane for a floor-slice experiment.");
        workshopDepth=cfg.Bind("Workshop","DepthMeters",600f,"Render depth below camera (1-1200). Do not assume clipping is a verified floor plan.");
        workshopLayer=cfg.Bind("Workshop","LayerTag","overview","Name of draft survey layer (ASCII letters/digits/underscore/hyphen). Separate surveys by map alias, tag, top Y and depth.");
    }
    private static void MaybeCaptureWorkshopTile(string alias,Vector3 position)
    {
        if(!workshopEnabled.Value||!Pressed(workshopKey)||!IsFinite(position)||string.IsNullOrWhiteSpace(alias)||Time.realtimeSinceStartup<nextWorkshopCapture)return;
        if(spectatorView||Cursor.visible||(fullMapKey.Value!=KeyCode.None&&Input.GetKey(fullMapKey.Value)))return;
        nextWorkshopCapture=Time.realtimeSinceStartup+10f;
        GameObject? go=null;Camera? camera=null;RenderTexture? target=null;Texture2D? image=null;RenderTexture? previous=null;
        bool changedActive=false;
        try
        {
            var main=Camera.main;
            if(main==null)throw new InvalidOperationException("Main camera unavailable; no capture produced");
            float span=Safe(workshopSpan.Value,256,32,512),topY=Safe(workshopTopY.Value,300,-1000,3000),depth=Safe(workshopDepth.Value,600,1,1200);
            int pixels=Math.Clamp(workshopPixels.Value,256,2048);
            int ix=(int)Math.Floor(position.x/span),iz=(int)Math.Floor(position.z/span);
            float minX=ix*span,minZ=iz*span,centerX=minX+span*.5f,centerZ=minZ+span*.5f;
            // Positive X goes right, positive Z goes up; bounds describe pixel edges exactly.
            go=new GameObject("Suantou.MapWorkshop.TemporaryCamera");camera=go.AddComponent<Camera>();camera.enabled=false;
            camera.transform.position=new Vector3(centerX,topY,centerZ);camera.transform.rotation=Quaternion.Euler(90f,0f,0f);
            camera.orthographic=true;camera.orthographicSize=span*.5f;camera.aspect=1f;
            camera.nearClipPlane=.05f;camera.farClipPlane=depth;
            camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.035f,.045f,.055f,1f);camera.cullingMask=main.cullingMask;
            target=RenderTexture.GetTemporary(pixels,pixels,24,RenderTextureFormat.ARGB32);camera.targetTexture=target;
            previous=RenderTexture.active;changedActive=true;
            camera.Render();RenderTexture.active=target;
            image=new Texture2D(pixels,pixels,TextureFormat.RGB24,false);image.ReadPixels(new Rect(0,0,pixels,pixels),0,0,false);image.Apply(false,false);
            var png=ImageConversion.EncodeToPNG(image);
            if(png==null||png.Length<32)throw new InvalidDataException("Empty PNG returned by Unity");
            byte[] bytes=new byte[png.Length];for(int i=0;i<bytes.Length;i++)bytes[i]=png[i];
            if(bytes[0]!=137||bytes[1]!=80||bytes[2]!=78||bytes[3]!=71)throw new InvalidDataException("Invalid PNG returned by Unity");
            string safeAlias=WorkshopSafeName(alias),tag=WorkshopSafeName(workshopLayer.Value);
            string folder=Path.Combine(Path.GetDirectoryName(assets)!,"WorkshopCaptures",safeAlias,tag);Directory.CreateDirectory(folder);
            string stem=$"tile_{ix}_{iz}_{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}";
            string pngName=stem+".png";
            var scenes=new List<string>();
            for(int i=0;i<SceneManager.sceneCount;i++){var scene=SceneManager.GetSceneAt(i);if(scene.isLoaded)scenes.Add(scene.name);}
            var metadata=new {schema=1,location=alias,layerTag=tag,tileX=ix,tileZ=iz,tileMeters=span,pixels,cameraWorldY=topY,depthMeters=depth,orientation="x-right,z-up",image=pngName,utc=DateTime.UtcNow.ToString("O"),bounds=new {minX,minZ,maxX=minX+span,maxZ=minZ+span},observer=new {x=position.x,y=position.y,z=position.z},loadedScenes=scenes,notes="Raw experimental rendering; streamed or occluded geometry may be absent; not validated map artwork."};
            string json=JsonSerializer.Serialize(metadata,new JsonSerializerOptions{WriteIndented=true});
            File.WriteAllBytes(Path.Combine(folder,pngName),bytes);
            File.WriteAllText(Path.Combine(folder,stem+".json"),json);
            log.LogInfo($"DynamicMaps: workshop raw capture saved {safeAlias}/{tag}/{stem}; bounds=({minX:F1},{minZ:F1}) span={span:F1}; topY={topY:F1}. Check image completeness; not installed as map.");
        }
        catch(Exception ex){log.LogWarning("DynamicMaps: workshop capture failed (HUD unchanged): "+ex.Message);}
        finally
        {
            // Restore the prior render target before releasing the temporary one.
            try{if(changedActive)RenderTexture.active=previous;}catch(Exception ex){log.LogWarning("DynamicMaps: workshop restore render target: "+ex.Message);}
            try{if(camera!=null)camera.targetTexture=null;}catch{}
            try{if(target!=null)RenderTexture.ReleaseTemporary(target);}catch{}
            try{if(image!=null)UObject.Destroy(image);}catch{}
            try{if(go!=null)UObject.Destroy(go);}catch{}
        }
    }
    private static string WorkshopSafeName(string value)
    {
        string safe=new(value.Where(c=>(c>='a'&&c<='z')||(c>='A'&&c<='Z')||(c>='0'&&c<='9')||c=='_'||c=='-').Take(64).ToArray());
        return safe.Length==0?"unknown":safe;
    }
}
