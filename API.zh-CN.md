# dasuantou 动态地图 1.2.0 · QuestPreview 联调指南

本版为私下联调构建。API v1，SPT 5.0.1、Fika.Core 3.0.0、BepInEx IL2CPP、.NET 10。无须反射私有字段。地图插件不引用 QuestPreview。两边都使用地图 DLL 中的同一份类型。

## 1 · 第一次接入

| 项目 | 值 |
|---|---|
| 游戏安装位置 | BepInEx/plugins/Suantou.DynamicMaps/Suantou.DynamicMaps.dll |
| BepInEx GUID | com.suantou.dynamicmaps |
| 命名空间 | Suantou.DynamicMaps |
| 公共入口 | Suantou.DynamicMaps.Plugin.Api，类型 IMapApi? |
| 最低地图版本 | 1.2.0，ApiVersion 为 1 |
| 调用方标识 | com.volcano.questpreview |
| 联调地点 | Woods → woods_Atlas，ZB-014 的门，Unity 坐标 (448.62, -13.27, 65.58) |

完整包直接解压到私人 SPT 游戏根目录。关闭游戏后移出旧插件目录，保留原配置。仅有开发包时，需要完整 1.1.0 的 Assets，替换原 DLL 即可。不要同时装两份 DLL，不要把示例编译出的 Integration.dll 装进游戏。无头端只处理房主规则，Api 为空。多人环境建议主机和加入者使用相同版本。

在自己的项目引用 Suantou.DynamicMaps.dll，设置 Private=false。引用游戏现有的 UnityEngine、BepInEx 和 IL2CPP 程序集。不要复制声明再次编译。可选依赖建议先在 BepInEx 检查 GUID 和版本，再加载独立的适配器程序集，避免未安装地图时主插件入口提前解析地图类型。进入任务页或下一帧再获取 Api。不要在静态构造时缓存 null。

提供的 QuestMapLink.cs 是可直接编译的调用端示例。Integration.csproj 和 NuGet.Config 与该文件同目录。开发包的 DLL 就在旁边，完整包可从上一级引用。用实际游戏路径执行

~~~powershell
dotnet build Integration.csproj -c Release -p:GameDir="E:\tkf"
~~~

~~~csharp
// 常驻字段，切换目标、返回、禁用、离开战局时释放
QuestPreview.Integration.QuestMapLink? link;
void OnGreenPinClicked()
{
    link?.Dispose();
    link = QuestPreview.Integration.QuestMapLink.Show(
        "Woods", new UnityEngine.Vector3(448.62f, -13.27f, 65.58f), "ZB-014");
    // 返回 null 时保留任务文字或提示玩家手动开图
}
void OnBack() { link?.Dispose(); link = null; }
~~~

## 2 · 视图生命周期

所有调用、订阅、通知及 Dispose 都在 Unity 主线程进行。只在有需求时调用，不要每帧打开地图或请求纹理。API 仅管理本地显示，不发送 Fika 标点，不提供玩家、敌人、出生点或实时撤离权限。调用方应只提交本地任务目标。OwnerId 用于区分调用方，不是身份认证。

| 成员 | 行为 |
|---|---|
| IsReady | 已完成本机地图注册且启用 API。地图关闭时仍可查资料。 |
| GetMaps() / FindMap(locationId) | 只查询内存，未知地点返回 null。MapInfo 提供 MapId、DisplayName、LocationIds。 |
| IsMainMapOpen | 独立地图窗口或正常按键大地图。小地图和提示框不计入。 |
| Current | 可画标记时为 MainView，含 ViewId、Map、InRaid、ActiveLocationId、FloorId。隐藏、受限或未就绪时为空。 |
| StateChanged | 状态更新后通知。先订阅再主动读取一次，避免错过已打开的地图。回调中可增删钉，不要递归切图。 |
| TryOpenMain(ownerId, locationId, world?, floorId?, zoom?) | 同步打开独立窗口，成功返回 IDisposable，失败返回 null。已有窗口时用 TryFocus。 |
| CloseMain(handle) | 只接受当前独立窗口自己的句柄。Dispose 等效。不可关掉玩家自己按 M 打开的地图。 |
| TryFocus(locationId, world?, floorId?, zoom?) | 已打开的独立窗口同步返回 Completed。按键大地图排入下一帧返回 Accepted，成功应用后通知，关图可取消。其他情况返回 Rejected。 |

局外可以直接选图。独立窗口用左右键换地图，上下键换层，拖动平移，滚轮缩放，Esc 或右上角关闭。局内只接受当前真实地点，日夜工厂及不同中心区不混用。玩家已打开背包时可请求同图独立窗口，关闭背包时收起。正常游玩时由玩家按住 M 打开大地图，教程是 K。不会强行接管战斗输入。加载过渡期可能拒绝请求，保留原任务 UI。

独立窗口第一次读取未缓存底图会同步解码，建议只在点击时打开。缩放参数为适配比例的 0.35 到 20 倍，原生大地图还受玩家配置上限限制。重开、切图、改变楼层、图层重建或访问权限变化时重新读取 ViewId，清理旧句柄并按需重画。普通平移缩放不改变编号。不要在 StateChanged 里无条件反复 TryFocus。

## 3 · 临时钉与范围

~~~csharp
using Suantou.DynamicMaps;
using UnityEngine;
// api 为 IMapApi，view 为本次读取的非空 Current
var world = new Vector3(448.62f, -13.27f, 65.58f);
var pin = api.TryAddPin(view.ViewId,
    new PinRequest("com.volcano.questpreview", "Woods", world, "ZB-014"));
var area = api.TryAddArea(view.ViewId,
    new AreaRequest("com.volcano.questpreview", "Woods", "调查范围",
        world, false, [], RadiusMeters: 18f, Pulse: true));
// 目标更换或关闭时分别释放
pin?.Dispose();
area?.Dispose();
~~~

坐标是 Unity 世界坐标，单位米，Y 是高度，X/Z 是地面。不要把未知位置填成零点。地点不匹配、过期编号、NaN、越界、无权限、超配额会返回 null。每次成功返回独立句柄，可重复释放。添加和移除不发 StateChanged，不改玩家标记和小地图。每个视图上限 64 个标记、512 条区域线段。纯文本最多显示 60 个 UTF-16 单元。跨层显示开启时异层仅显示楼层标记。

AreaRequest.RingsXZ 为多组世界米制 Vector2(X,Z) 轮廓，每组至少 3 点，自动闭合，最多 16 组、256 个顶点。只画轮廓，不填充。空轮廓加正 RadiusMeters 绘制圆形，最大 5000 米。都未提供则仅画中心。IsExact=false 加近似符号。Tint 为可选颜色，Pulse 让中心钉呼吸。FloorId 可指定实际层号。使用者自己提供区域数据。

## 4 · 局外和局内提示框

~~~csharp
// parent 为调用方持有的已激活 RectTransform，预览以父节点中心为锚点
var pending = api.RequestPreview(new PreviewRequest(
    "com.volcano.questpreview", "Woods", parent, 420, 260,
    World: world, Label: "ZB-014", Mode: PreviewMode.Detail),
    ok => { if (!ok) ShowTextFallback(); });
if (pending == null) ShowTextFallback();
// 鼠标离开、父界面关闭或替换时调用 pending?.Dispose()
~~~

预览在指定父节点下建立独立只读视图，不拦鼠标、不挪动主图、不占用小地图。尺寸为父 Canvas 本地 UI 单位，32–4096。Detail 默认以目标为中心放大 4 倍，Overview 默认整图。ZoomFactor 默认 1，GroundOpacity 为底图透明度 0–1。可传 FloorId 或 Area，Area 优先于 World。主图无需打开。

同步拒绝返回 null 且不回调。已接受的请求在 LateUpdate 处理，每帧最多创建一张，成功回调 true，创建失败回调 false，主动取消或同 OwnerId 同父节点替换后不再回调旧结果。不同父节点可同时请求总览与近景，最多 4 个预览。关闭父节点、权限变化或跨战局会回收。不要直接销毁地图子物体。建议悬停稳定后再提交。

## 5 · 坐标、楼层与路线

| 方法 | 说明 |
|---|---|
| GetFloors(mapId) | 返回 FloorId、DisplayName、SortOrder、IsDefault。FloorId 是 int，可为负数，不能把数组下标当成层号。 |
| ResolveFloor(mapId, world) | 使用同一套三维边界、优先级、多边形和工厂规则。区域未命中采用地图默认层，越界或未知返回 null。 |
| TryWorldToUV(mapId, world, out uv) | 原始整幅底图归一化 UV，左下角 (0,0)，向右、向上为正，不包含平移缩放和局部裁剪。 |
| TryUVToWorld(mapId, uv, height, out world) | 反算地平面坐标，高度由调用者给出。UV 超界返回 false。 |
| GetTravelPoints(locationId) | 按出发地点返回静态撤离与转移参考，未知地点返回空集合。 |

TravelPoint 提供 Kind、DisplayName、World、PointId、SourceLocationId、FloorId、AllowedRoles、RequiresCoop、DestinationLocationId、LocaleKey、Hint。PointId 用于同版列表去重。普通撤离的 LocaleKey 保存原始出口名称键。没有确证的任务 ExitId、IsEnabled 和合作要求保留 null，不用物品模板 ID 充当出口 ID。合作撤离的角色为 Both 且 RequiresCoop=true，未知身份为 Unknown。转移目的地以 TransitId 在本地图资料中匹配。名称和提示可能包含中文。静态参考不代表当局开放。地图不会新增可进入的 EFT 地点。

## 6 · 故障处理和验收

检查 BepInEx/LogOutput.log 中的 1.2.0 加载记录、地图加载结果和 API 警告。General.Enabled 与 Integrations.EnableMapApi 需要开启，任务图例关闭会拒绝标记和预览，区域还受 Markers.ShowQuestAreas 控制。不要修改玩家设置来强制显示。

联调建议先点森林 ZB-014，然后森林 → 海关 → 森林，确认不重复；检查预览快速替换、背包关闭、日夜工厂隔离、玩家原有标记保留和独立窗口输入。以上为实机验收建议。自动测试使用 Unity 替身，不能证明真实 UI、鼠标焦点、显存、地图美术对齐或联机行为。
