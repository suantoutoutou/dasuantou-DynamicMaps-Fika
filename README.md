# 蒜头动态地图 · Dynamic Maps for Fika

## 1.2.0 · 地图预览接口与性能优化

新增公开 API、独立地图窗口、临时钉、范围、只读预览、楼层和路线查询。优化加载时重复 HUD 清理与网络消息注册异常重试。开发者见 API.zh-CN.md 和 examples/QuestMapLink.cs（安装包内为 Developer/QuestMapLink.cs）。普通玩家无需安装示例。只有接入 API 的客户端插件主动请求时才打开独立窗口，本包不含 QuestPreview。
This release adds a local map API and reduces redundant cleanup and packet registration retries. See API.zh-CN.md. No QuestPreview binaries are included.

### 1.2.0 · HUD 初始化和装甲列车修订

游戏启动时预加载共享字体。地图界面和预览共用字体，楼层选择和提示面板分步创建。小地图跳过远处标记和不显示的名称、任务范围控件。灯塔与储备站列车读取到站时间范围，发车时间以游戏提示为准。已保留街区、灯塔和中心区雷区修订。
The HUD and preview share one preloaded font. Floor controls and tooltips build in stages. The minimap avoids off-screen work and unused labels. Train arrival windows use native settings. Follow in-game announcements for departure.

### 1.2.0 地图修订 / Map revision

- 首次打开时分帧创建界面、门和图例，分开记录各阶段耗时。场景对象减少时重新检查索引，扫描超时后短暂让出更新帧。
- 街区保留旧版雷区色块与红叉。灯塔通路斜纹区域按点位分布绘制，仅作提醒，不代表触发边界、爆炸半径或安全路线。中心区采用扫描点位，旧图层仍支持原有玩家标注。
- HUD construction is staged across updates. Scene traversal accounts for disappearing children. Streets combines legacy areas and point markers. The Lighthouse corridor is an approximate visual guide drawn around scanned points. Ground Zero uses scan positions. Shading does not establish trigger limits or safe paths.

**SPT 5.0.x · Fika required · English / 简体中文 · 14 locations / 74 layers**

[Releases](https://github.com/suantoutoutou/dasuantou-DynamicMaps-Fika/releases) · [Report a problem / 反馈](https://github.com/suantoutoutou/dasuantou-DynamicMaps-Fika/issues)

Hold **M** to find the right stairwell, check an extract or point out a route to a teammate. The minimap returns when you release the key. The full map and minimap share filters. The game language selects Chinese or English.

**Private SPT + Fika raids only.** This plugin can reveal AI positions and facing. Agree on the rules with your group. Never install it in the live EFT client. The host setting governs this plugin's display only.

[中文功能对比与安装说明](#中文说明) · [Installation](#installation)

## How it compares

**Trying to meet a teammate on Reserve?** Hold **M**, look for the arrow and floor number beside their marker, then use **Alt + wheel** to find the stairs. Middle-click the landing to send a native Fika ping. A dashed line on both maps shows your horizontal distance to your latest pin. You can also call out the numbered **100 m grid** square under the cursor.

- **[mpstark’s Dynamic Maps 1.4.1](https://github.com/acidphantasm/SPT-DynamicMaps/releases/tag/1.4.1)** integrates with the inventory map and supports out-of-raid browsing, a minimap, automatic floors, key ownership and wishlist markers. Both mods include Terminal and Icebreaker. This plugin requires Fika and uses an in-raid overlay with Fums’ satellite scans. It adds a separate **K** tutorial route by XTYCHO so **M** stays available for the tape.
- **[Fums’ Satellite 2.0.2 for SPT 5](https://github.com/MrFums/Satellite/releases/tag/v2.0.2-spt5)** includes all three locations, floor shading and off-floor indicators. It offers a live browser map, loot search and raid replay. Here the map runs inside the game. Install this plugin on participating clients and the raid host, including headless where used. It needs no additional SPT server mod or separate Satellite install.

### What the squad can do

In the two base releases above, we found no equivalent to sending a native Fika ping from the map with a distance line to your latest pin, switching the spectator camera by double-clicking a teammate, or sharing discoveries under the 5 m rule. Third-party add-ons can change what each mod offers.

- **Spectate from the map.** While spectating, double-click an eligible teammate to follow their Fika camera. Fika still decides who you can watch.
- **Play with enemy markers off.** The raid host can hide live enemies. In this mode a living squad member has to come within **5 m** to discover a body. Landed airdrops also use proximity discovery. Sharing discovery records with joiners requires compatible host rule sync, which is opt-in for joiners.
- **Check specific locations.** Enable key or special item references in the legend. They show where to look even when an item has already been taken.

| Location | What to look for |
| --- | --- |
| Icebreaker | One fixed green flare reference near spawn and seven possible spots. Check the three code boards on decks **−3, +3 and +4**. Read the digits in the raid. |
| Terminal | Three tool kit references and six possible SZ-1 explosive spots. Check the RUAF body for the armory key, the weapon box on the fallen ATM for the Black Division keycard and the safe after draining the pump station for the pier gate key. Door markers show where to use the keys. |
| Labyrinth | mpstark’s map labels trap switches. This plugin also reads trap objects in the raid, including trapdoors, barbed wire and firing devices. Markers show positions. Areas of effect and safe paths are outside their scope. |
| Easter eggs | The optional reference layer can show the relevant in-raid triggers even before you accept the quest. |

<details>
<summary>Compare all 14 locations · 查看全部地图分层对照</summary>

| Location / 地图 | 蒜头 1.0.0 | mpstark 1.4.1 |
| --- | ---: | ---: |
| Customs / 海关 | 6 | 5 |
| Factory / 工厂 | 4 | 4 |
| Ground Zero / 中心区 | 5 | 4 |
| Icebreaker / 破冰船 | 11 | 14 |
| Interchange / 立交桥 | 4 | 3 |
| Lighthouse / 灯塔 | 11 | 1 |
| Reserve / 储备站 | 8 | 2 |
| Shoreline / 海岸线 | 7 | 4 |
| Streets of Tarkov / 塔科夫街区 | 8 | 6 |
| Terminal / 终点站 | 2 | 1 |
| The Lab / 实验室 | 3 | 3 |
| The Labyrinth / 迷宫 | 1 | 1 |
| Tutorial / 新手教程 | 1 | — |
| Woods / 森林 | 3 | 3 |
| **Total / 合计** | **74** | **51** |

We counted selectable layers in the base release ZIPs linked above, once per map definition, without add-ons. The tutorial counts as one overview here. The totals cover 14 map entries here and 13 in Dynamic Maps. A dash means no dedicated map entry. Authors split buildings and decks differently. Satellite selects floors by building, so we left it out of the layer totals.

蒜头版有 14 个地图条目，mpstark 版有 13 个。按两个基础安装包的地图配置统计，同一地图的别名合并计算，不含扩展。教程路线总览计一层，横线表示未找到独立教程图。楼层和甲板的划分方式各有不同。Satellite 按建筑选层，因此没有列入层数对比。

</details>

## Installation

1. Install SPT and a matching Fika client first. Version 1.2.0 was built with SPT 5.0.1 and Fika.Core 3.0.0. Tested locally on Streets, Lighthouse and Reserve. Multiplayer testing for this build remains pending. Compatibility with future 5.0 patches depends on their game, interop and Fika APIs.
2. Close the game. For upgrades, move the old `BepInEx/plugins/Suantou.DynamicMaps` outside the game first. You can keep the config.
3. Extract **dasuantou-DynamicMaps-1.2.0.zip** to the game root beside `EscapeFromTarkov.exe`. The final path is `BepInEx/plugins/Suantou.DynamicMaps/Suantou.DynamicMaps.dll` with `Assets` next to it. GitHub source archives contain code only. No server mod or separate Satellite download is needed.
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

### 和 mpstark 的 Dynamic Maps、Satellite 有什么区别？

**拿储备站举例。** 队友说“我在你楼上”，你能在箭头旁看到具体楼层。按住 **M**，用 **Alt + 滚轮** 找到对应楼梯，中键点一下楼梯口，队友就能收到 Fika 标点。大小地图上的虚线显示自己到最后一个个人标点的水平直线距离。也可以打开 100 米网格，悬停报格号。

- **[mpstark 的 Dynamic Maps 1.4.1](https://github.com/acidphantasm/SPT-DynamicMaps/releases/tag/1.4.1)** 能在背包地图和局外查图，有小地图、自动切层、钥匙持有状态和愿望单标记。两边都收录了终点站和破冰船。蒜头版用 Fums 的卫星扫描图，储备站分 8 层、灯塔 11 层、终点站 2 层。对方分别为 2、1、1 层，破冰船则是对方 14 层、我们 11 层。教程按 **K** 看 XTYCHO 路线图，**M** 留给录音。[查看逐图对照](#how-it-compares)
- **[Satellite 2.0.2（SPT 5）](https://github.com/MrFums/Satellite/releases/tag/v2.0.2-spt5)** 也有终点站、破冰船和教程，支持楼层压暗、跨层提示、浏览器查物资和战局回放。蒜头版把导航和组队操作放在游戏内，观战时双击队友图标即可切到 Fika 允许的视角。关闭敌人显示后，存活队员靠近 5 米内才会发现尸体，落地空投也按距离发现。加入者要先与兼容主机同步才能共享发现记录。

核对以上两个基础版时，没找到与地图中键发送 Fika 标点并显示个人测距线、双击切换观战视角、队伍按 5 米规则共享发现记录相同的操作。第三方扩展可能提供额外功能。

**几个容易找错的位置**

- 破冰船标出出生区附近 1 个固定绿弹参考点和 7 个候选点。密码板在甲板 **−3、+3、+4**，当局数字要到现场读。
- 终点站有 3 个工具组参考点和 6 个 SZ-1 炸药候选点。军械库外的 RUAF 士兵尸体、倒下的 ATM 上的武器箱、泵站排水后的保险箱，分别对应军械库钥匙、黑色军团钥匙卡和码头大门钥匙。钥匙图标指向找钥匙的位置，锁头指向用钥匙的位置。
- 迷宫里，mpstark 标出了陷阱开关。蒜头版还会读取本局的陷阱门、铁丝网和射击装置等对象，标出位置。图标不表示伤害范围。另有可单独开启的地图彩蛋图层，没接对应任务也可以查看。

### 安装与使用

仅用于私人 SPT + Fika 战局。模组可按主机规则显示 AI 位置和朝向，请先和队友商量好玩法。禁止装入官服客户端。

1. 下载顶部的玩家包，退出游戏，把压缩包里的 BepInEx 合并到游戏根目录。旧版用户先将旧插件目录移出游戏，配置可以保留。无需改服务端，也不用另装 Satellite。
2. 按住 **M** 查看大地图，教程按 **K**。**F9** 开关小地图，**F6** 切换敌人朝向。加减号调缩放，配合 Ctrl 调整小地图框。大地图左键拖动，滚轮缩放，Alt 加滚轮切层。中键标点，右键仅在本机删除。
3. 大地图左下角筛选图例。跨层箭头告诉你目标在楼上还是楼下。黄锁对应门或保险箱，钥匙图标对应刷新位置。撤离资格、转移条件和实际物资以本局为准。
4. 实际战局主机或无头客户端用 AllowEnemyMarkers 决定是否显示敌人。加入者先确认主机安装同版本，再打开 EnableHostRuleSync。未同步或主机关闭时，人物标记仅显示自己、队友和存活队友在 5 米内发现的尸体。
5. 标点默认通过 Fika 分享位置、昵称和颜色。关闭 ShareViaFika 可仅在本机标点。可选规则同步通过 Fika 与主机交换地图和战局标识、请求序号、显示规则、已发现尸体和空投记录。无站外统计或联网更新检查。

1.2.0 使用 SPT 5.0.1 和 Fika.Core 3.0.0 编译，已在街区、灯塔和储备站本机实测，多人联机仍待验证。公开版重绘了部分警戒图层，边界和危险区仅供参考。反馈时请附地图、楼层、阵营、主机或加入者身份、版本和截图。共享日志前请遮盖个人信息。

## Build from source

Use the .NET 10 SDK on Windows and your own SPT installation with Fika. Launch the game once to generate `BepInEx/interop`, then exit it. From the repository root run

```powershell
dotnet build .\Suantou.DynamicMaps.csproj -c Release -p:GameDir="D:\Games\SPT"
```

Replace the example path with your SPT root. The project uses installed BepInEx, SPT, Fika and interop assemblies and embeds EnglishUi.json. Output is `bin/Release/net10.0/Suantou.DynamicMaps.dll`. To try your build, replace just the DLL in a matching player installation. The player release supplies the offline map assets. No game assemblies or private development folders are included here.

## Credits and terms

**Map scans by Fums (Satellite), CC BY-NC 4.0** · [Source](https://github.com/MrFums/Satellite/releases/tag/v2.0.2-spt5). Stitched, scaled, oriented, composited and masked by floor. Tutorial overview by [XTYCHO](https://x.com/xTychoYT/status/1989702480079311334), cropped and calibrated under CC BY-NC-SA 4.0.

[Original code license](LICENSE.md) · [Third-party notices](THIRD_PARTY_NOTICES.md). Free distribution only. Public modifications of the original code require corresponding source under the same license. Third-party terms remain separate. AI tools assisted code development, documentation and thumbnail design. No affiliation with Battlestate Games.