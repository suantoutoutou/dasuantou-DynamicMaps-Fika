# 蒜头动态地图 · Dynamic Maps for Fika

**SPT 5.0.x · Fika required · English / 简体中文 · 14 locations / 74 layers**

[Download the player ZIP / 下载玩家包](https://github.com/suantoutoutou/dasuantou-DynamicMaps-Fika/releases/download/v1.0.0/dasuantou-DynamicMaps-1.0.0.zip) · [Releases](https://github.com/suantoutoutou/dasuantou-DynamicMaps-Fika/releases) · [Report a problem / 反馈](https://github.com/suantoutoutou/dasuantou-DynamicMaps-Fika/issues)

Hold **M** to find the right stairwell, check an extract or point out a route to a teammate. The minimap returns when you release the key. The full map and minimap share filters. The game language selects Chinese or English.

**Private SPT + Fika raids only.** This plugin can reveal AI positions and facing. Agree on the rules with your group. Never install it in the live EFT client. The host setting governs this plugin's display only.

## Installation

1. Install SPT and a matching Fika client first. The co-op test used SPT 5.0.0 and Fika 3.0.0. The source builds against both 5.0.0 and 5.0.1 dependencies on game build 48982. Compatibility with future 5.0 patches depends on their game, interop and Fika APIs.
2. Close the game. For upgrades, move the old `BepInEx/plugins/Suantou.DynamicMaps` outside the game first. You can keep the config.
3. Extract **dasuantou-DynamicMaps-1.0.0.zip** to the game root beside `EscapeFromTarkov.exe`. The final path is `BepInEx/plugins/Suantou.DynamicMaps/Suantou.DynamicMaps.dll` with `Assets` next to it. GitHub source archives contain code only. No server mod or separate Satellite download is needed.
4. Install the same version on participating clients and the actual raid host, including the headless game client where applicable. To uninstall, remove that plugin directory with the game closed.

## Use in a raid

| Action | Default |
| --- | --- |
| Full map / tutorial overview | Hold M / hold K |
| Minimap / enemy facing | F9 / F6 |
| Minimap zoom / panel size | + or −, also Page Up or Page Down / Ctrl and + or − |
| Pan / zoom / change floors | Drag / scroll / Alt + scroll, arrows or floor slider |
| Place pin / remove locally | Middle-click / right-click a pin |
| Show body details / spectate eligible player | Click the cross / double-click the player while spectating |

Select a floor to dim the background. Switch back to automatic tracking when you start moving. The legend in the lower left can hide off-floor icons and toggle the 100 m grid, keys, tasks, BTR stops, switches and caches. Hover to inspect a marker. The dashed distance line refers to your latest remaining pin.

- **Route planning.** PMC and Scav extracts, conditional exits and transit markers are separate. The live raid decides whether you can leave. Set `[Markers] ShowExitReferences=false` to reduce static extract references.
- **Doors and items.** Locks mark doors or locked safes. Enable key spawn references to find the Terminal pump-room safe after draining the water. On Icebreaker, enable special item references for flare locations and the three possible clue boards. Read the digits in the raid.
- **Hazards.** Reference outlines and shades are approximate. Labyrinth trap markers use active raid objects. Loot references cannot report what is currently present. The tutorial is a local route overview.

## Multiplayer and privacy

Edit `BepInEx/config/com.suantou.dynamicmaps.cfg` after first launch with the game closed.

- The **actual raid host** controls `[MultiplayerRules] AllowEnemyMarkers` (default true). Set false for navigation without live enemy markers. In a headless setup configure the headless client.
- **Joining clients** default to `EnableHostRuleSync=false`. Enable only after confirming a compatible host. Fika can reject packets it doesn't recognize. Without a valid reply or when the host disallows enemies, actor markers are limited to yourself, teammates and bodies found within 5 m by a living teammate.
- Optional Fika rule requests and host replies exchange map and session identifiers, request tokens, visibility rules and discovery records for bodies and airdrops. The host responds to compatible requests. A middle-click pin sends a native Fika ping including position, nickname and color to raid peers by default. Set `[MapPings] ShareViaFika=false` for local pins. No third-party map service, analytics or update check.

## 中文说明

仅用于私人 SPT + Fika 战局。模组可按主机规则显示 AI 位置和朝向，请先和队友商量好玩法。禁止装入官服客户端。

1. 下载顶部的玩家包，退出游戏，把压缩包里的 BepInEx 合并到游戏根目录。旧版用户先将旧插件目录移出游戏，配置可以保留。无需改服务端，也不用另装 Satellite。
2. 按住 **M** 查看大地图，教程按 **K**。**F9** 开关小地图，**F6** 切换敌人朝向。加减号调缩放，配合 Ctrl 调整小地图框。大地图左键拖动，滚轮缩放，Alt 加滚轮切层。中键标点，右键仅在本机删除。
3. 大地图左下角筛选图例。跨层箭头告诉你目标在楼上还是楼下。黄锁对应门或保险箱，钥匙图标对应刷新位置。撤离资格、转移条件和实际物资以本局为准。
4. 实际战局主机或无头客户端用 AllowEnemyMarkers 决定是否显示敌人。加入者先确认主机安装同版本，再打开 EnableHostRuleSync。未同步或主机关闭时，人物标记仅显示自己、队友和存活队友在 5 米内发现的尸体。
5. 标点默认通过 Fika 分享位置、昵称和颜色。关闭 ShareViaFika 可仅在本机标点。可选规则同步通过 Fika 与主机交换地图和战局标识、请求序号、显示规则、已发现尸体和空投记录。无站外统计或联网更新检查。

联机测试使用 SPT 5.0.0 和 Fika 3.0.0。5.0.1 已通过依赖编译检查。公开版重绘了部分警戒图层，边界和危险区仅供参考。反馈时请附地图、楼层、阵营、主机或加入者身份、版本和截图。共享日志前请遮盖个人信息。

## Build from source

Use the .NET 10 SDK on Windows and your own SPT installation with Fika. Launch the game once to generate `BepInEx/interop`, then exit it. From the repository root run

```powershell
dotnet build .\Suantou.DynamicMaps.csproj -c Release -p:GameDir="D:\Games\SPT"
```

Replace the example path with your SPT root. The project uses installed BepInEx, SPT, Fika and interop assemblies and embeds EnglishUi.json. Output is `bin/Release/net10.0/Suantou.DynamicMaps.dll`. To try your build, replace just the DLL in a matching player installation. The player release supplies the offline map assets. No game assemblies or private development folders are included here.

## Credits and terms

**Map scans by Fums (Satellite), CC BY-NC 4.0** · [Source](https://github.com/MrFums/Satellite/releases/tag/v2.0.2-spt5). Stitched, scaled, oriented, composited and masked by floor. Tutorial overview by [XTYCHO](https://x.com/xTychoYT/status/1989702480079311334), cropped and calibrated under CC BY-NC-SA 4.0.

[Original code license](LICENSE.md) · [Third-party notices](THIRD_PARTY_NOTICES.md). Free distribution only. Public modifications of the original code require corresponding source under the same license. Third-party terms remain separate. AI tools assisted code development, documentation and thumbnail design. No affiliation with Battlestate Games.
