# 110CN 单机登录器与 SQLite 服务端交付纪要

记录 2026-12-11 至 2026-12-13 三轮本地会话的结论、成品和尚未验收的部分。本文是交付纪要。登录器行为以 `ClientTools/LauncherUI` 为准，存储行为以 [存储](../Modules/Storage.md) 和 [冒险团](../Modules/Adventure.md) 为准，进游戏选角以 [账号角色](../Modules/Entry.md) 为准。

三轮会话：

- 登录器评估与第一期实现，随后在 `dev` 上套用 100CN 界面并打出可拷走的包。
- 单机服务端重建、SQLite 存档、登录器接管启停，以及频道、冒险团名称、进入游戏三处运行故障。
- 逐项修复单机 SQLite 的运行故障，直到教程、进城、副本、冒险图鉴可用，并打出 0.1.0 单机包（见[第九轮](#第九轮教程任务110cn-城镇包体与冒险图鉴落库)起的三节）。

本地分支是 `feat/standalone_sqlite`。下列提交都只在本地，没有推送远端。

## 登录器

100CN 登录器目录后来放在 `artifacts/DNF100CNLauncher`。它的界面和操作可以参照，程序本身不能改造成 110CN 登录器：核心 DLL 和自带服务端带有保护壳，包内文件有签名清单，启动方式绑定 100CN 的注入宿主和自带服务端。110CN 客户端使用零注入的 TCLS 共享内存，服务端是本仓库的 `Serve100.Host`。

因此在已有的 `ClientTools/LauncherUI` 上重做。第一期本地提交 `e0bfae4`：

- 一键启停探测到的 `dist/WinServer110-*` 服务端，停止时先 `--request-stop`。
- 用 TCLS 共享内存拉起 `DNF.exe`。
- L1 资源包 MOD。用户确认客户端没有 `NpkIndex.etc`，NPK 按文件名从上到下读，并保留先读到的 img 路径；原版首包是 `sprite.NPK`。应用时按优先级命名为 `!mod_001_<包名>_<原名>.npk`，使 MOD 排在 `sprite.NPK` 之前。视频替换前备份，状态写在客户端 `extend` 下。游戏运行中不允许应用或还原。
- WebView2 界面按 100CN 登录器的舞台、状态条、开始游戏和设置/工具/MOD 弹窗组织。

可移动包发布到 `dist/new_launcher`。目标机器需要系统自带的 WebView2 Runtime，不需要再装 .NET 10。

随后切到 `dev`，把 100CN WebUi 的布局和素材接到已有 110CN 登录器上，提交 `f1f47ee`，并再次覆盖 `dist/new_launcher`。当时主程序约 123 MB，旁边仍有 `wwwroot`。

并入单机分支之后继续改了三处，提交分别是：

| 提交 | 内容 |
| --- | --- |
| `9b62717` | 开始游戏时，本机已有账号则直接登录，否则先注册再登录，再用网关票据按 TCLS 拉起客户端。窗口按屏幕工作区缩放，四边可拖动。发布目录只留一个可执行文件。 |
| `f106d9d` | 单体包打开后界面空白且无法拖动。界面资源先释放到本地目录，再交给 WebView2。 |
| `87efacd` | 控制面板接管单机端。默认服务端是登录器同目录的 `Server`。可以开始/关闭游戏、单独启停服务、选择目录、保存连接地址和账号、备份恢复 SQLite 存档、做启动检查和打开日志。 |

账号记录在 `%LOCALAPPDATA%\S9A1\LauncherUI\standalone-account.json`。客户端仍是同一套，切换服务端时改连接地址、账号和服务端目录。同一台机器上单机服务和可部署服务都使用 `28001` 与 `28019`，不能同时占用。

## 单机服务端

12 月 11 日把当时 `main` 的 `2715fcd` 重新发布进 `dist/WinServer110-20261211-0`，保留包内配置、PVF 和 MySQL 运行库。旧包里的 GM 技能点/特性点设置不在源码中，已按旧包行为补回并提交 `77cadea`：只改当前技能页，范围 0–65535，`-1` 表示该项不改，与当前值相同则拒绝。Host 与网关都按 win-x64 自包含 Release 替换，逐文件哈希与发布结果一致。手动更新步骤写在 `dist/手动更新服务端包流程.md`，该目录被 Git 忽略。本机打包的运行时是 .NET 10.0.11，旧包是 10.0.15。

12 月 12 日单机本地账号改为可选 SQLite，提交 `fe9d672`。仓库默认配置和云服仍使用 MySQL。单机在 `local.json` 中设置：

```json
{
  "Storage": {
    "Provider": "Sqlite",
    "Sqlite": { "Path": "saves/standalone.sqlite" }
  }
}
```

> 库名已在下文《本轮续修》中改为 `saves/DNFLocalServer.sqlite3`；旧库在目标库不存在时整库搬迁一次。

启动时自动建库。当时结构升到 local-entry v36，职业包含弓箭手。关闭时做 WAL checkpoint；转移存档要先停服，再复制 `saves/standalone.sqlite`。本地登录、选角、城镇、背包、商店和玩家邮件走 SQLite。公会、拍卖、团本账本和部分 110CN 扩展进度当时为空读，写入会拒绝。验证包括 Host Release 构建、smoke 23/23、独立库建库与冷读。游戏内登录当时未观察。

SQLite 成品在 `dist/WinServer110-SQLite-20261212`。`start.bat` 与 `stop.bat` 使用相对路径。最初监听 `127.0.0.1:7001` 和 `10019`，随后为了和可部署端共用同一套客户端，改为频道 `28001`、游戏 `28019`，附加频道口一并对齐。用户实际运行的目录是 `D:\MySpace\DNF\WinServer110-SQLite-20261212`。

## 三处运行故障

这三处都发生在上述 SQLite 目录，客户端由 `dist/new_launcher` 拉起。

1. **无限连接频道。** 客户端已经连上 `127.0.0.1:28001`，服务端反复下发频道目录，没有游戏连接。110CN 自动选频会跳过 `127.0.0.1`。登录器和 Host 改为自动使用带默认网关的本机 IPv4。当时选中的是 `192.168.0.167`，频道、游戏和附加频道都在这个地址监听。提交 `a9ecc16`。用户随后进入了创建角色界面。

2. **冒险团名称显示「请重试」。** 创建角色阶段的 `C1436` 名称检查返回错误码 3。名称本身合法。SQLite 存储没有实现冒险团保存，检查在校验名称之前就被拒绝。已补上 `ILocalAdventureStore`：local-entry 第 37 步创建 `local_account_adventure`，检查和创建都写入该表。临时库用「李剑出鞘」完成写入和读回。用户随后成功保存名称「利剑出鞘」。

3. **进入游戏显示网络连接中断。** 选角包 `C4` 被判定租约丢失后断开。角色「Me、魔神」创建在赛丽亚房间 `38/1` 的旧坐标 `450,234`。110CN 资源出生点是同一房间的 `561,234`。选角会把角色挪到资源出生点，SQLite 却不允许已经在房间内的角色改变坐标。该检查已与 MySQL 对齐：人已经在房间内时可以落到资源出生点，场景状态保持不变。用当时存档的副本复现，保存成功，坐标变为 `561,234`，角色版本从 0 变为 1。

后两处修复已替换运行目录中的 `Serve100.Infrastructure.dll`，并重新拉起 Host。修复结束时频道 `192.168.0.167:28001` 正在监听。角色和冒险团名称都还在，不需要重建。游戏内是否进入城镇尚未观察。

这两处源码改动在写本文时还未提交：

- `Server/src/Serve100.Infrastructure/Storage/Sqlite/SqliteStateStore.Adventure.cs`
- `Tool/LegacySqliteImport/PublishedSqlite/SqliteSchemaMigrations.cs`
- `Server/src/Serve100.Infrastructure/Storage/Sqlite/SqliteStateStore.LocalEntry.cs`
- `Docs/Modules/Adventure.md`

## 待验收

- 重新打开 `dist/new_launcher/DNF110CNLauncherUI.exe`（原名 `S9A1LauncherUI.exe`），进入已有角色「Me、魔神」，确认能够进入城镇。
- 控制面板的启停、存档备份和 MOD 应用仍以游戏内结果为准。此前自动验证覆盖了编译、端口监听和存档读写，没有覆盖客户端画面。
- 单机 SQLite 的 GM 页面可以打开，物品发放以及公会、拍卖、团本账本仍未按 SQLite 交付。

## 本轮续修：登录器标识与选角后黑屏

三项修复：登录器图标与产物名，单机库名与登录器配置目录，选角进游戏后的黑屏。前两项是交付形态调整，第三项是 SQLite 单机服务端的运行故障。

### 登录器标识

- 图标：`wwwroot/assets/DNF.ico` 通过 csproj 的 `ApplicationIcon` 写进 exe；窗口图标由 `LauncherIcon` 从同一份嵌入资源读取，键名走 `LauncherUiAssets` 已有的斜杠规范化。
- 产物名：`AssemblyName` 改为 `DNF110CNLauncherUI`，发布产物是 `DNF110CNLauncherUI.exe`。`Tool/Launcher-UI.ps1`、`Tool/Test-LauncherUIStartup.ps1`、`Tool/Publish-Original.ps1` 三处入口同步改名。
- 配置目录：新增 `LauncherPaths`，登录器全部私有状态放在可执行文件旁的 `.DNF110CNLauncher`：`settings.json`、`standalone-account.json`、`catalogs/`、`logs/`、`ui/`、`webview2/`。旧版写在 `%LOCALAPPDATA%\S9A1\LauncherUI` 的同名文件在首次运行时复制过来；只有 exe 目录不可写时才退回该用户目录。单实例互斥名改为 `Local\DNF110CNLauncherUI_<项目根摘要>`。
- 单机库名：默认存档改为 `saves/DNFLocalServer.sqlite3`，登录器的缺省值和存档备份命名同步；备份识别同时接受 `.sqlite3` 与旧的 `.sqlite`。

### 选角后黑屏的根因

之前的记录把这类问题归到「SQLite 字段类型与 MySQL 不同」。实际抓到的证据不是类型转换，而是**执行器没有接线**：

- 单机 SQLite 把持久化契约拆在两个 owner 上：`SqliteStateStore` 持有账号、资产、邮件等，`SqliteStandaloneStores` 持有公会、团本和 110CN 扩展契约。
- `Program.Executors.cs` 用 `assets is IClient110AttendanceEventsStore` 这类对象类型判定来接扩展执行器。MySQL 下 `ILocalAssetsStore` 就是唯一实现全部契约的 `MySqlStateStore`，判定成立；SQLite 下 `ILocalAssetsStore` 解析到 `SqliteStateStore`，判定恒为 false，于是 17 处 `assets is …` 判定和 6 处 `(IXStore)assets` 强制转换全都不成立，扩展执行器没有接进链条。
- 客户端选角成功后立刻发 `C680`（累积在线得好礼）。命令落到链条末端的 `FoundationExecutor`，抛出 `NotSupportedException: Gameplay command is PENDING`，Host 按未处理异常关闭游戏连接。`frames` 记录为 `DispatchFailed … PENDING` 紧跟一条 `ConnectionFailure`，客户端就停在背景黑屏、鼠标无响应。

修复：`Program.Executors.cs` 新增本地 `Store<T>()`，先向 DI 要契约，取不到再退回 `assets` 的对象判定；上面 23 处判定统一改用它。MySQL 下两条路径返回同一实例，行为不变；SQLite 下扩展开关由 DI 返回 `SqliteStandaloneStores`。`SqliteStandaloneStores` 里未实现的写入仍抛 `InvalidDataException`，执行器会把它转成业务拒绝并回失败 ACK（例如 C680 的 7 字节失败包），不再断开连接。

### 库名迁移

`SqliteRuntimeConfiguration` 缺省路径改为 `saves/DNFLocalServer.sqlite3`。目标库不存在且旧的 `saves/standalone.sqlite` 存在时整库搬迁一次（连带 `-wal`/`-shm`），目标库已存在则绝不覆盖。存档仍是同一个文件，只是改了名字。

### 第二轮：进城后立刻断线（C120）

上一轮修好后黑屏消失，但角色加载完成瞬间仍断线，切换频道也一样。日志给出同一个 opcode：`C120`（城镇同步）在 `DispatchFailed … Gameplay command is PENDING` 后紧跟 `ConnectionFailure`，三次连接都是同一条。

链条里能看到 `Client110AttendanceEventsExecutor`，说明 C680 的接线已经生效；缺的是另外两个执行器。`C120` 的处理器在同一次请求里还要跑回归系统投影，它提交 `Client110ReturnCommand(Project)`：

- `Client110ReturnExecutor` 和 `Client110MainMissionExecutor` 的接线条件是 `Store<IClient110ReturnStore>()`/`Store<IClient110MainMissionStore>()` 非空；
- 这两个契约此前**根本没有 DI 注册**。MySQL 下 `assets` 就是唯一实现全部契约的 `MySqlStateStore`，退回判定成立，问题被掩盖；单机 SQLite 下 `SqliteStandaloneStores` 虽然实现了它们，但没注册就取不到，`assets` 也不是它，于是两个执行器都没接线。
- `C120` 的回归投影提交命令后落到 `FoundationExecutor`，`Gameplay command is PENDING`，Host 关闭连接。切换频道走同一段进城同步，所以表现一样。

修复：在 `Program.Services` 的 110CN 契约注册块补上 `IClient110MainMissionStore` 和 `IClient110ReturnStore`（SQLite 指向 `SqliteStandaloneStores`，MySQL 指向 `MySqlStateStore`）。两条 store 的读取在单机侧返回「无资格/无记录」，`Project` 操作不写库，所以投影按未开启处理，不会误发奖励。

这轮也说明「按契约类型解析」还不够：**契约必须先在 DI 注册**，否则退回分支在 SQLite 下同样取不到。后续新增 110CN 扩展契约时，注册与执行器接线要一起加。

### 第三轮：Host 产物改成 110 标识

按「只改外部可见名称」的范围，把服务端 Host 的对外产物与进程名从 `Serve100.Host` 改成 `Serve110.Host`：

- `Serve100.Host.csproj` 增加 `AssemblyName=Serve110.Host` 和中文 `Product`/`AssemblyTitle`。项目名、命名空间和其余四个程序集（`Serve100.Game`、`Serve100.Protocol`、`Serve100.Infrastructure`、`Serve100.Tests`）保持 `Serve100`，避免与既有 `Client110*` 类型和 100CN 版本族标识冲突。
- `100CN`、`DNF100`、`Client100Profile.json`、`100级` 等内容与客户端版本族标识按要求保留：它们是真实版本区分和游戏内容，不是等级标注。
- 连带更新：`MySqlHostAccess.cs` 的 `InternalsVisibleTo`、`BuildIdentity.ps1` 的必需产物清单、`BuildIdentity.cs` 与 `ArchitectureTests` 的程序集名映射（新增 `ProjectArtifacts` 统一映射）、`Smoke-Default.ps1`、登录器的启动与包校验、`START_SERVER.bat`/`STOP_SERVER.bat`、`Start-Game.ps1` 等工具入口以及相关文档。
- 部署包是自包含发布，`Serve110.Host` 必须用 `dotnet publish -r win-x64 --self-contained` 产出 apphost、`deps.json` 与 `runtimeconfig.json`。框架依赖版 apphost 放进自包含目录会因为找不到共享运行时而直接退出；换程序集名后还必须同时部署重编的 `Serve100.Infrastructure.dll`，否则 `InternalsVisibleTo` 不匹配，启动即 `TypeLoadException`。

### 第四轮：结算断线闪退、开场教程与公告文案

按运行日志（`00ddf980…`）定位到三个服务端问题，另有一项需要玩家确认触发动作。

**打死 boss 结算时断线并闪退。** `C46` 结算报 `NotSupportedException: Dungeon rental points require a complete settlement proof`，Host 关闭连接，客户端随即闪退。原因是 `ILocalAssetsStore` 对「可选能力」提供默认实现并抛 `NotSupportedException`，只有 MySQL 覆写了 `PrepareDungeonRentalRewardAsync`；单机 SQLite 没覆写，于是打出租赁点奖励时走默认实现。结算执行器只把 `InvalidDataException` 当业务拒绝，`NotSupportedException` 直接穿透到 TcpServer。

修复两点：

- `SqliteStateStore` 覆写 `PrepareDungeonRentalRewardAsync`：先用 `LocalDungeonRentalRewardRules.Validate` 校验租赁点奖励的完整证明，再复用通用 gameplay 提交，把同一份结算计划写进一个事务。
- `LocalAssetsRules.ValidateGameplayPlan` 的租赁点检查从「必须完全不变」放宽为「只允许增加、不允许减少」：增加由结算证明约束，消费仍必须走专用购买证明。这样同一份计划在结算后的 prepared 证明复验也能通过。

**新建角色跳过开场教程。** `LocalEntryModule` 创建角色时把 `CompleteOpening` 固定成 `Client110Bridge`，执行器据此把模板的教程标记为已完成并把返回点写成赛丽亚房，客户端于是直接进城，开场教程与教程给的初始装备都没了。

修复：`LocalCreateCommand` 新增 `AllowAdvancedJobs`，110CN 桥接只用它放开弓箭手（职业 16），不再顺手完成开场；`CompleteOpening` 保留给测试和预置角色。正常创建的角色因此保留出生教程，由客户端 C143 完成开场。

**登录时弹出英文存储公告。** 公告内容是存储层内部说明 `SQLite standalone storage does not yet persist attendance events`。C1772（战令助力）在拒绝时把 `outcome.Reason` 原样当公告发出去，活动执行器的拒绝原因正是这句英文。修复：该模块统一走 `PlayerFacingReason`，内部英文说明只写日志，公告改成中文提示「该活动在单机存档下暂不可用。」

**尚未定位：登录后提示「玩家不存在」。** 该文案不在服务端源码里，客户端自己弹出。整轮日志里没有任何 `PENDING`/未处理异常，`C1395` 返回 Accepted，`C120` 进城同步正常，所以不是服务端报错。需要玩家给出触发动作（进城镇就弹、点冒险团、点好友/邮件、还是在角色列表点开始游戏）才能定位。

**「玩家不存在」的定位与处理。** 进城那一秒的帧里唯一失败的是 `C1800`（Arad 运行时）`LocalAradRuntimeRejected 3`。`LocalAradRuntimeExecutor` 的关键门槛是 `account.AdventureEconomy is not {} shop`，而这个目录在 `FoundationService` 里只对非 110CN 加载（`if(!isClient110)`），所以 110CN 产品（MySQL 与 SQLite 都一样）恒为 null；此外 `AdventureEconomy` 的绑定点原本只有 `MySqlStateStore`，SQLite 的账号快照根本没有这个字段。

处理：把冒险团经济目录的读取移出 `!isClient110` 门禁（读不到时 `RunLegacyCatalog` 只记一条 `Client110LegacyCatalogSkipped`，行为与之前一致），给 `SqliteStateStore` 补 `BindAdventureEconomy` 并在账号快照投影里带上它，同时加一条 `AdventureEconomyReady` 日志便于核对。实测这份 110CN PVF 提供该目录：

```
AdventureEconomyReady Offers=36 MaximumLevel=50 ClientUI=NOT_OBSERVED
```

因此 `C1800` 不再因为 `AdventureEconomy==null` 回错误码 3；冒险团购买、每日 Arad 与经济收益也随之可用。这条目录源自 100 级资源，若游戏内商品/价格与 110 版本不符，可把门禁改回去立即恢复原状。

### 第六轮：教程卡房间与全局断线

现象：新角色能进开场教程但走不到第二个房间；返回城镇、切换角色、重新登录选旧角色全部提示网络连接中断。日志给两处根因。

**全局断线的直接原因：C1800。** 上一轮把冒险团经济目录放开后，`C1800` 不再停在 `Fail(3)`，而是真的走到写入；SQLite 的 `PrepareAradAsync` 还是 `throw new NotSupportedException`，异常穿透到 TcpServer，每次进城都关连接。修复：按 MySQL 的做法走同一条 gameplay 提交——核心新增 `LocalAradMutation` 参数（前后各校验一次，`proposed.Adventure` 取计划值，`SaveAdventureAsync` 在事务内落库），`PrepareAradAsync` 委托核心。

**教程与战斗被拒：位置字段没有落库。** `SqliteStateStore` 的角色 UPDATE 只在 `communicator`/`teleport` 分支写 `town/area/x/y/direction`，其余计划只写 `state`。于是：

- 开场教程完成要按教程定义把角色落到返回点并清空 `RoomReturnPoint` → 写后自检读到旧坐标，抛 `Stored gameplay facts differ from the authorized complete mutation`，`C143` 被拒。
- 副本战斗会改变角色朝向 → 同样对不上，`C39` 被拒，所以走不到第二个房间。

修复：只要计划真的改了 `town/area/x/y/direction` 就写位置列，改了 `RoomReturnPoint` 就写返回点列；`communicator`/`teleport`/`tutorial` 保持原有必须写入的行为。注释写明了这个不变量：**计划改到的字段必须一起落库，否则写后自检会拒绝整次提交**。

### 第六轮验证

- Server Release 构建 0 警告 0 错误。
- `TEST.bat --group dungeon,assets,entry,storage`：248/249，唯一失败仍是既有的 `LocalDungeonSelectionReturnTests::…rollback…`（基线同错）。
- 部署并重启：`FoundationReady`，`192.168.0.167:28001` 与 `28019` 监听，`AdventureEconomyReady Offers=36 MaximumLevel=50`。

### 第四轮验证

- Server Release 构建 0 警告 0 错误。
- `TEST.bat --group dungeon,assets,entry`：247/248。唯一失败 `LocalDungeonSelectionReturnTests::…rollback…` 在基线提交 `a9ecc16` 的独立 worktree 上同样失败（同样的断言与行号），属于既有失败，不是本轮引入。
- 部署到运行目录并重启：`FoundationReady`，`192.168.0.167:28001` 监听。

### 验证

- Server Release 与登录器 Release 构建 0 警告 0 错误。
- `Tool/Commands/TEST.bat` 默认 smoke：23/23 通过，7801 断言（含构建身份与架构边界）。
- `Tool/Commands/TEST.bat --group storage,entry`：48/48 通过，2867 断言。
- 部署到用户运行目录后，首次启动把 `saves/standalone.sqlite` 迁成 `saves/DNFLocalServer.sqlite3`（233472 字节原样保留），`FoundationReady`，频道 `192.168.0.167:28001` 与游戏 `192.168.0.167:28019` 监听，随后 `--request-stop` 正常退出；替换的是 Host 与 Infrastructure 程序集。
- C680/C120 两轮修复后重新编译并部署，服务端回到 `FoundationReady`，`192.168.0.167:28001` 可连，登录器可直接开始游戏；改名后运行目录只保留 `Serve110.Host.*` 与三个 `Serve100.*` 程序集。
- 登录器产物 63.6 MB，`DNF.ico` 已是 exe 图标（`ExtractAssociatedIcon` 取到 32×32 的 DNF 图标）。

### 待验收

- 游戏内：登录器开始游戏、选角、进入城镇。`Server/runtime/logs/server/<RunId>/events.jsonl` 应出现 `Client110HoneyTimeSynced` 一类结果，不再出现 `Gameplay command is PENDING`；城镇同步 C120 与切换频道也应完成而不断线。
- 打开登录器确认窗口图标，并确认 exe 旁生成 `.DNF110CNLauncher`。
- 改名后登录器从同目录 `Server` 启动的是 `Serve110.Host.exe`；如果直接双击旧的 `Serve100.Host.exe` 会找不到（该文件已从运行目录移除）。
- 本轮请重点验：新建角色应先进开场教程并拿到初始装备；打死 boss 结算不应断线；登录时不应再出现英文存储公告。
- 「玩家不存在」提示需要提供触发动作才能定位。
- 公会、拍卖、团本账本和部分 110CN 扩展进度仍是空读或写入拒绝；这些功能本轮没有实现。
- 还有三个契约在单机 SQLite 下没有任何存储实现：`ILocalMedalGemStore`、`ILocalAdventurePurchaseStore`、`ILocalClient110AccountFlagStore`。它们的执行器在两种存储下都靠 `assets` 对象判定接线，SQLite 下仍判定不成立，相关请求会落到未处理命令并断开游戏连接。这是本轮之外的缺口，需要先决定这三项在单机是否保留再补存储。

## 第七轮：存储层归一与契约补齐

前六轮把单机 SQLite 一路修到能进城、能打副本，但转换本身仍漏进了业务与组合根：SQLite 把持久化契约拆在 `SqliteStateStore` 和 `SqliteStandaloneStores` 两个对象上，于是 `Program.Executors.cs` 用 `Store<T>()` 兜底对象判定，`Program.Services.cs` 里二十多处 `sqliteMode ? … : …` 分支，`FoundationService` 里又有 `is SqliteStateStore` 的绑定分支。本轮按「转换只发生在存储层」重做接线。

### 归一个持久化 owner

`SqliteStandaloneStores` 改为 [SqliteLocalStorage](../../Server/src/Serve100.Infrastructure/Storage/Sqlite/SqliteLocalStorage.cs)，直接继承 `SqliteStateStore`。一个实例同时满足账号/入口/资产契约和全部扩展契约，因此：

- `Program.Services` 只创建一次实例，注册 `IStateStore`，其余契约统一写成 `Store<T>() => (T)sp.GetRequiredService<IStateStore>()`；MySQL 与 SQLite 走同一行注册代码，不再有 `sqliteMode` 三元分支。
- `Program.Executors.cs` 撤回 main 版本，恢复 `assets is IClient110…Store` 判定：单机下 `ILocalAssetsStore` 的实例就是扩展契约的实现者，判定成立。
- `ArchitectureTests` 新增反射用例「every durable store contract has a SQLite implementation」，缺任何一个契约立即失败。

### 补齐此前完全没有实现的契约

反射比对 MySQL 与 SQLite 的实现面，除已记录的 `ILocalMedalGemStore`、`ILocalAdventurePurchaseStore`、`ILocalClient110AccountFlagStore` 之外还有 8 个从未在 SQLite 侧出现：`ILocalAccountStoryStore`、`ILocalAradDailyStore`、`ILocalAuctionMarketStore`、`ILocalGmRosterMailStore`、`ILocalMidsummer2021Store`、`ILocalRaidSharedDurableReceiptReader`、`ILocalRosterLayoutStore`、`ILocalSirocoQuestStore`，加上 `ILocalGuildStore` 共 12 个。缺少它们的执行器不会接线，对应命令落到 `FoundationExecutor` 抛 `PENDING` 并断开游戏连接。本轮全部补上：只读契约返回空结果，写入契约抛 `InvalidDataException`（业务拒绝），执行器回失败包而不是断线，也不会静默丢进度。

存储层内部说明同时改成中文玩家可见文案（例如「单机存档暂不支持冒险团购买」），不再把英文内部说明通过公告弹给玩家。

### 副本租赁点落库

租赁点此前从不读写，读到恒为 0，结算发租赁点时 `ValidateGameplayPlan` 又禁止变化，于是上一轮把业务校验放宽成「只允许增加」。本轮把放宽撤销（`LocalAssets.Validation.cs` 回到 main），改为在存储层按 MySQL 的口径处理：

- `local-entry` 新增第 38 步 `local_rental_balance(account,points)`，账号级余额 0～400。
- 资产读回把余额并进 `LocalAssetsSnapshot.RentalPoints`；写事务里余额变化按 MySQL 同样落表。
- `PrepareDungeonRentalRewardAsync` 与新增的 `PrepareWeaponRentalAsync` 走 `LocalDungeonRentalRewardRules.Validate` / `LocalWeaponRentalRules.ValidatePlan` 专用证明，再复用通用 gameplay 提交，通用计划校验前把租赁点还原成原值（与 MySQL 第 427 行一致）。

### 本轮验证

- Server Release 构建 0 警告 0 错误。
- `TEST.bat` 默认 smoke 24/24（含新增契约覆盖用例，7836 断言）；`--group storage,entry` 48/48；`--group dungeon,assets,entry,storage` 249/249。
- 用运行目录存档副本（741376 字节）在隔离根目录启动：迁移到 `local-entry=38` 并创建 `local_rental_balance`，`FoundationReady`，`AdventureEconomyReady Offers=36 MaximumLevel=50`，`--request-stop` 正常退出；随后把新程序集替换进 `J:\DNF\WinServer110-SQLite-20261212\Server` 再用同一副本启动复核，仍到 `FoundationReady`。
- 替换前把 Host/Infrastructure/Game/Protocol 程序集与存档备份到 `J:\DNF\WinServer110-SQLite-20261212\_backup-20261212-2035`。

### 仍然没有迁移的功能

以下仍是空读或业务拒绝（STORE 拒绝，不再断线）：公会、拍卖、团本账本与竞拍、在线累积/战令助力、成长支援、噩梦回廊、周常任务、主线任务、回归系统、勋章宝石、冒险团购买、账号属性升级、账号故事、仲夏活动、图纸锻造、卡牌升级、晶体循环、宠物附魔、符文合成、110CN 装备成长与兑换支付、未央系列、专家职业、货物运输、收藏箱、史诗图鉴、放逐者山脉、黑色炼狱、异面入侵、组队副本、离线 GM 发放与角色邮件。要开启某项功能，按 MySQL 对应文件的校验与还原步骤补进 `SqliteStateStore.LocalAssets.cs` 的通用提交即可，不要改业务层。其中阿拉德每日、角色列表排布和冒险图鉴已在本轮之后补上，见[第九轮](#第九轮教程任务110cn-城镇包体与冒险图鉴落库)和[第十轮](#第十轮客户端设置角色列表排序与图鉴引导任务)。

## 第八轮：本机地址选错网卡与登录器重连

用户实测三处故障：教程副本走不到第二个房间、切角色黑屏后回到当前角色、切频道连不上又退回原频道。用服务端完整帧抓包（`runtime/logs/frames.jsonl`）逐帧核对后定位到两件事，都不在存储层。

### 现象证据

- **教程**：`C143` 进副本 7115 / 地图 53127 被接受，`C191` 场景控制两次被回显，`C39` 战斗三次都有应答（`S2C 38` 掉落数为 0），随后 44 秒无战斗、角色死亡，`C42` 复活回城、`C36` 城镇坐标恢复都成功。**客户端从未发过第二个房间的 `C143`**，服务端没有拒绝任何请求。
- **切角色 / 切频道**：客户端每 3 秒重试一次，共 7 次，`C11`、`C17` 都成功，服务端回了 1205 字节的 `C18` 目录，然后**客户端从不打开新的游戏连接**（服务端连一条 Game 接入记录都没有）。把 `C18` 解出来核对：32 个频道、端口 `28011…28501` 全部正确，我用原始 TCP 逐个连接也都能连上。最后一次重试时客户端连回了原来的 `28013`，正是“回到原频道”。

### 根因：服务端通告的是虚拟机网卡，客户端重连却用真实网卡地址

`StandaloneAddress.Resolve` 只按网卡序号挑“有默认网关的以太网/无线网卡”，本机 VMware `VMnet8`（`192.168.200.160`）序号比 `WLAN 2`（`10.10.0.16`）靠前，于是登录器和 Host 都把 `192.168.200.160` 当作对外地址：TCLS 给客户端的是它，`C18` 通告的也是它。首连能通（同一台机器），但客户端切频道/切角色重连时用的是它自己认定的服务地址（`10.10.0.16`），那个地址上没有任何监听，于是连接在系统层就被拒绝——服务端连日志都不会留下，客户端重试耗尽后回退。

### 修复

- **地址选择**：`StandaloneAddress.Resolve` 先排除虚拟机/容器/隧道网卡（VMware、VirtualBox、Hyper-V/vEthernet、WSL、Docker、各类 VPN、蓝牙等），再按原来的网关+序号规则选择；物理网卡全部被排除时才退回原列表。显式配置的 `Server:Address`（本机真实网卡地址）优先于自动选择。
- **监听地址**：单机模式（`StandaloneNativeEntry`）所有频道/游戏监听改成 `0.0.0.0`，对外仍通告选中的本机地址。客户端无论连 `10.10.0.16`、`127.0.0.1` 还是其它本机网卡地址都能进来，不会再出现“连不上且无日志”。
- **来源校验**：接受连接的本机校验从“只认配置地址或回环”放宽为“本机任一已启用网卡地址”，仍然拒绝外部机器。
- **登录器**：`ReadConfiguredAddress` 读取服务端 `Server:Address` 并传给同一套选择逻辑；启动前校验改为接受 `0.0.0.0` 通配监听，并把**每个附加频道端口**都纳入校验（原来只查主游戏端口）。
- **TCLS 共享内存生命周期**：原来启动 12 秒后释放，现在保持到客户端进程退出。客户端切频道/切角色会重新按名字打开 `TCLS_SHAREDMEMEMORY{pid}` 取服务端地址，提前释放会让重连在客户端侧直接放弃。

### 部署

- 服务端程序集（Host/Infrastructure/Game/Protocol）已替换进 `J:\DNF\WinServer110-SQLite-20261212\Server`；启动日志变为 `Standalone endpoints: channel=10.10.0.16:28001`，`ListenerReady ... Address=0.0.0.0 Advertised=10.10.0.16`，`FoundationReady` 正常。
- 登录器重新发布为单文件 `DNF110CNLauncherUI.exe`（63.6 MB）。旧文件在运行时被重命名为 `DNF110CNLauncherUI.old-20261212.exe`，新文件已就位；**关闭正在运行的登录器再重新打开**即生效。

### 待验收

- 切频道、切角色应能真正连上新频道/新角色；服务端 `events.jsonl` 应出现新的 `Game Connected` 记录，不再只有频道握手。
- 教程副本能否走完仍需游戏内确认；若仍卡在第一个房间，说明问题在客户端清房/教程流程，下一轮按客户端行为定位（服务端已确认没有拒绝任何包）。

## 第九轮：教程任务、110CN 城镇包体与冒险图鉴落库

地址修好后用户实测这几类现象：教程副本结束后画面停在副本场景里；教程或复活回城后只有重连一次才恢复；进城或副本内点冒险团弹「玩家不存在」；冒险图鉴登记失败。定位过程中还暴露出两处同源缺口：C143 结束开场不接开场任务，阿拉德每日没有存储。六项都在服务端——两项在存储层（阿拉德每日、冒险图鉴），其余在包体或业务接线。

### N24 用了 100CN 的包体

服务端在教程结束、复活回城、传送、通讯和命运活动换场景时都用 `LocalEntryPackets.Town` 回城，那是 100CN 的 12 字节正文。110CN 的 N23/N24 是 U32 城镇/区域加一张多角色表，客户端按 110 结构读 12 字节正文，判定坏包并回报 `C217 plain=001800`（opcode 24 解析错误），画面就停在前一个场景。

修复：这五处改用 `Client110EntryPackets.Area/Town`，判据只有 `context.Client110Bridge`，业务分支和状态变化完全不动。涉及[LocalTutorialModule](../../Server/src/Serve100.Host/LocalTutorialModule.cs)、[LocalRevivalModule](../../Server/src/Serve100.Host/LocalRevivalModule.cs)、[LocalTeleportModule](../../Server/src/Serve100.Host/LocalTeleportModule.cs)、`LocalCommunicatorModule`、`LocalFateModule`。`ProjectCompletionAsync` 原本只在 110 桥接下换包体，这次补齐其余四个入口，避免同类问题换个触发点再犯。

### 教程结束没走完整入场投影

[LocalEntryModule](../../Server/src/Serve100.Host/LocalEntryModule.cs) 的 `IsInitialTownProjection` 只认 `LocalEntryTownLoading`/`TownEntered`/`OculusLoading`/`OculusEntered` 和攻坚加载/进入。开场教程结束时结果是 `LocalTutorialCompleted`，不在这一组里，于是客户端拿不到任务、成就、图鉴、装扮栏、副本与生活这一整组入场投影，只能靠重连再走一次进城同步补齐。

修复：把 `LocalTutorialCompleted` 加进同一判定。教程结束按「刚进城镇」处理，投影集合与正常进城一致。

### C143 结束开场没有接开场任务

客户端从教程副本返回城镇时用 `C143` 结束开场，而 `LocalTutorialModule.Routes` 只包裹了 opcode 39，143 落到原处理器，`AcceptDeferredOpeningQuestAsync` 不执行。开场任务链因此不开始，客户端一直没有可接任务。

修复：`Routes` 同时包裹 `Opcode:39 or 143`；完成结果为 `LocalTutorialCompleted` 且存在任务目录时补接被推迟的开场任务。

### 副本内冒险团回错误码 3

[LocalAradRuntimeExecutor](../../Server/src/Serve100.Game/LocalAradRuntimeExecutor.cs) 的 `C1800` 要求不在副本里，否则 `Fail(3)`，客户端把错误码 3 弹成「玩家不存在」。副本内打开冒险团本来只是查看。

修复：副本内（`run.Phase != Idle`）改走只读——读资产和冒险团快照，返回 `LocalAradRuntimeOutcome(0, …)`；大厅侧的每日资格、经济目录和区域校验保持原样。放宽的只是「副本内可查看」，不涉及任何写入或奖励。

### 阿拉德每日没有存储

`PrepareAradDailyAsync` 仍是 `Unavailable("阿拉德每日")`，C1805 被业务拒绝。修复：在[SqliteStateStore.Adventure.cs](../../Server/src/Serve100.Infrastructure/Storage/Sqlite/SqliteStateStore.Adventure.cs) 按 MySQL 口径实现——同一连接里重算 `LocalAradDailyRules.Plan`、核对 revision 与 state/award 完全一致，再 `SaveAdventureAsync` 落库并返回 prepared write；失败或取消整事务回滚。

### 冒险图鉴落库

图鉴状态在 MySQL 是账号级 JSON，SQLite 侧只有空读加拒绝，图鉴 I 登记不上，图鉴引导任务也没有可依据的状态。新增[SqliteStateStore.Client110AdventureCollection.cs](../../Server/src/Serve100.Infrastructure/Storage/Sqlite/SqliteStateStore.Client110AdventureCollection.cs)：

- 状态存 `foundation_state`，键 `client110-adv-collection:v1:account:<account>`；读取在同一事务里核对 owner/epoch/选中角色。
- 登记走 `PrepareGameplayChangeCore` 新增的 `extraWrite` 钩子：材料扣减、分组奖励和图鉴 JSON 一起提交，要么全成功要么全回滚；带 `extraWrite` 时关闭「无变化提前返回」，否则那次 JSON 不会落库。
- 启动时 `Program.cs` 把 PVF 的 `Client110AdventureCollectionCatalog` 绑到存储（`InitializeClient110AdventureCollection`），单机与 MySQL 用同一份目录，不再各自加载。

### 本轮验证

- Server Release 构建 0 警告 0 错误。
- `TEST.bat --group storage,entry` 48/48。
- 游戏内：教程能否走完、复活回城是否还停在副本、副本内冒险团能否打开，均由用户确认（UI 未观察填 `NOT_OBSERVED`）。

## 第十轮：客户端设置、角色列表排序与图鉴引导任务

### 客户端选项与快捷聊天每次都回到默认

110CN 客户端把游戏选项（506 字节）和两组快捷聊天分别上传，SQLite 的账号行里没有对应列，读取恒为空、写入被丢弃，所以每次切角色或重登都回到默认值。

修复：`local-entry` 第 39 步给 `local_entry_accounts` 追加 `client110_game_options`（长度 0 或 506）、`quick_chat_first`、`quick_chat_second`；[SqliteStateStore.LocalEntry.cs](../../Server/src/Serve100.Infrastructure/Storage/Sqlite/SqliteStateStore.LocalEntry.cs) 的账号快照读取与 prepared 写入带上这三列。列可空为旧库默认空值，升级只加列，不动其他账号事实。

### 角色列表顺序被重置

角色列表顺序和展示位在 MySQL 写在角色 gameplay 的 `RosterPosition`。SQLite 的 `PrepareRosterLayoutAsync` 是存根，写不进去，每次重登顺序复原。

修复：新增[SqliteStateStore.RosterLayout.cs](../../Server/src/Serve100.Infrastructure/Storage/Sqlite/SqliteStateStore.RosterLayout.cs)：

- 用 `LocalRosterLayoutRules.Apply` 得到计划，只更新真正变序的角色行；每个 UPDATE 都带 `owner/epoch/phase/selected_id IS NULL/revision` 围栏，受影响行数不是 1 即 `LocalEntryLeaseException`。
- 写后按完整账号事实回读比对，不一致即拒绝整次提交。
- 没有任何角色变序时返回 `UnchangedRosterLayout`，不写库、不申请 writer。

### 图鉴 II 无法完成

根因是任务 **21651**：`grade=guide`、`ClientAction`、`ObjectiveType="register adventure collection equip item"`、`Data=[100261068]`（破破旧旧的皮拖鞋）。角色接了任务但图鉴里已经登记过该装备时，服务端把目标推进到 0（日志 `Client110AdventureCollectionQuest quest=21651; objective=collection`），**却没有重新投影任务列表**，客户端仍按旧的 `Remaining:1` 显示，界面上没有可完成的地方。

修复：[Client110AdventureCollectionModule.cs](../../Server/src/Serve100.Host/Client110AdventureCollectionModule.cs) 推进目标后立刻调用 `Client110QuestsCommerceModule.ProjectQuestsInternalAsync` 重投影活跃/可接/已完成任务。触发点有两处——图鉴登记成功时和每次进城图鉴投影时，所以「先登记、后接任务」也能补完成，不需要玩家再登记一次。

### 本轮验证

- Server Release 构建 0 警告 0 错误。
- `TEST.bat --group storage,entry` 48/48（2867 断言，提交 `7ea483c`）。
- 客户端选项、快捷聊天、角色列表排序此前已由用户确认修复；图鉴 II 的界面结果待用户确认。

## 0.1.0 单机包与运行目录清理

按用户要求把本轮程序集部署进运行目录、清理历史运行记录，并打出一份版本号 `0.1.0` 的单机包。

### 部署与清理（`J:\DNF\WinServer110-SQLite-20261212`）

- 替换 `Serve110.Host`、`Serve100.Infrastructure`、`Serve100.Game`、`Serve100.Protocol` 四个程序集（含 pdb），逐个核对 SHA-256 与构件一致；登录器换成 0.1.0（`FileVersion 0.1.0.0`，`LauncherUI.csproj` 的 `Version` 为 `0.1.0`）。
- 删除：全部 `*.prev` 旧程序集、旧登录器 exe 备份、`_backup-20261212-2035` 程序集与存档备份、`runtime/logs/server` 下全部历史 run 目录、`runtime/logs/frames.jsonl`（466 MB 抓包）、`host.out.log`/`host.err.log`、`stop.request`。
- 保留：`saves/DNFLocalServer.sqlite3`（玩家存档，原样未动）和 `runtime/cache`（PVF 预解析缓存，可随时删，只是下次启动重建）。部署与清理期间服务端和登录器都已停止，没有残留进程。

### 单机包

- 目录 `J:\DNF\WinServer110-SQLite-0.1.0\`：`DNF110CNLauncherUI.exe`（0.1.0）、`Server\`（干净的 config/Data/GmWeb/程序集，`saves` 为空、无任何运行记录）、`版本说明.txt`。合计约 687 MB。
- 压缩包 `J:\DNF\WinServer110-SQLite-0.1.0.zip`，约 529 MB。
- 核对：包内四个程序集与运行目录的哈希逐一相同；`Storage.Sqlite.Path` 仍为 `saves/DNFLocalServer.sqlite3`；PVF 已包含，全新机器只需补匹配客户端。

## 第十一轮：设置页排版、窗口首屏与登录器/服务端共享配置

三项按用户要求一起改：系统设置「游戏」页排版、窗口打开时的空白与 4K 初始尺寸、登录器与服务端共用一份配置并让服务端直接读客户端目录的 `Script.pvf` 与 `sk.dat`。登录器版本升到 `0.1.1`。

### 设置页「游戏」栏排版

原因是两套网格混用：`.form-grid` 是 `120px 1fr auto`，先在「客户端」行里用了三列，随后「连接地址」「账号」两个控件又紧跟着排进同一个三列网格，于是「账号」标签落到第三列、账号输入框换到第二行第一列；「单机服务端」卡片是普通块级容器，`选择` 按钮掉在文字下方。

修复：`index.html` 的 `[data-page=game]` 改成统一的 `.settings-form` 行网格，每行 `88px | minmax(0,1fr) | 120px`——标签、输入框、操作列三列固定，客户端、单机服务端、连接地址、账号各占一行，「单机服务端」的三行说明放在中间列，两个 `选择` 按钮右对齐在操作列；`launcher.css` 新增 `.settings-form` 系列规则，第三列固定 120px 让没有按钮的行也保持同样的输入框宽度。`standalone-panel.js` 增补「资源 …\Client\Script.pvf（含 sk.dat）」一行和自动地址提示，`#connect-host-note` 只在单机自动地址时显示。

实测（登录器 2880×1638、150% 缩放，UI Automation 读元素矩形）：客户端、连接地址、账号三个输入框都是 x=1492、宽 1147、右边缘 2639，四个标签都是 x=1309；「单机服务端」说明三行从 x=1492 起，「选择」按钮都在操作列右对齐。

### 窗口首屏空白与 4K 初始尺寸

**首屏空白。** 窗口先显示，`Shown` 之后才建 WebView2 环境、释放界面资源、导航，这段时间窗口里没有内容；WebView2 未初始化前也没有设深色背景。修复：

- 窗体与 `WebView2.DefaultBackgroundColor` 都设成界面深色 `#0b0d16`，再加一块同色遮罩，居中显示「正在加载界面…」。
- `CoreWebView2Environment.CreateAsync` 和 `LauncherUiAssets.Materialize` 提前到构造函数里启动，和窗口显示并行；`InitializeWebViewAsync` 只等待这两个任务。
- 页面导航完成、或页面首次上报 `ready` 时撤掉遮罩；导航失败时在遮罩上显示 WebView2 错误码，不再留一块空白。

**4K 尺寸。** `FitWindowToScreen` 原来把缩放上限压在 1.2，4K 上只有 1920×1092。上限改为 1.8：3840×2160（工作区 2120 高、150% 缩放）下窗口 2880×1638，正好比原来大 50%；1080p 仍是约 1718×977，其它分辨率行为不变。实测本机 4K/150%：窗口 2880×1638。

### 登录器与服务端共用一份配置，PVF 直接读客户端

原来两边各存一份：登录器 `settings.json` 记客户端目录，服务端 `config/local.json` 的 `Resources:Pvf` 指向自己 `Data/Pvf` 下的 472 MB 副本；登录器启动服务端前只在副本缺失时复制一次。用户要求共用一份配置，服务端直接读登录器所选客户端目录的 `Script.pvf` 与 `sk.dat`。

- **共享键**：`Server/config/local.json` 新增 `Resources:ClientDirectory`。登录器在选定客户端、切换服务端、启动服务端时写入（`SharedServerConfig`，保留其它键、原子替换），启动时也从这里读回（优先级高于登录器自己的 `settings.json`）。只对单机 SQLite 包写入，可部署的 MySQL 包继续用它自己的 `Resources:Pvf`。
- **服务端**：`EffectiveConfiguration.PvfPath` 优先取 `Resources:ClientDirectory/Script.pvf`，存在才用；否则回退 `Resources:Pvf`（目录失效、旧包、没配客户端都不变）。`sk.dat` 一直取 PVF 同目录，所以 GM 目录缓存指纹和 `PvfResourceProvider` 的解码 sidecar 自动跟着换到客户端目录。
- **不再复制**：`Local110ServerController.StartAsync` 删除「从客户端复制 Script.pvf 到 Server/Data/Pvf」，改为写共享配置。
- **启动检查**：`PvfStartupIntegrity` 发现服务端 PVF 与客户端 PVF 是同一个文件时直接复用身份，不再把 472 MB 哈希两遍；`InputPreflight` 的 `ServerPvf` 改用 `effective.PvfPath`；Host 启动打印 `PvfSource`（实际路径 + `ClientResourceDirectory`），便于核对。
- **登录器预检**：启动检查的 `Script.pvf` 项改为「读取客户端目录的 Script.pvf 与 sk.dat / 使用服务端自带的副本 / 两者都缺」。

### 本轮验证

- Server Release 构建 0 警告 0 错误；`Server/BUILD.ps1` 生成 `build-verified.json` 与执行收据（开头 Reuse 步骤打出的“Framework source differs”是旧构建不可复用，随后已完整重编）。
- `TEST.bat` 默认 smoke 24/24，7838 断言。
- 部署到 `J:\DNF\WinServer110-SQLite-20261212`：替换 Host/Infrastructure/Game/Protocol 四个程序集和登录器（0.1.1 单文件 63,642,955 字节，SHA256 `8870ED6A…77A21D1`，产品版本 `0.1.1+7ec09e1`）。
- 新登录器首次启动即把 `Resources:ClientDirectory` 写进该目录的 `config/local.json`（其它键原样保留）。手动启动 Host 后日志给出 `PvfSource: J:\DNF\WinServer110-SQLite-20261212\Client\Script.pvf`、PVF 472886520 字节，19 秒到 `FoundationReady`，`--request-stop` 正常 `ServerRunStopped`，没有残留进程。
- 登录器打开后 UI Automation 能读到首屏 DOM（「开始游戏」「本地服务未启动」等）且没有「正在加载界面…」，说明遮罩已按预期撤掉；设置页排版按上面的矩形逐项核对。
- `Tool/Test-LauncherUIFrontend.cjs` 仍是既有失败：`launcher.js` 引用 `#confirm`，当前 `index.html` 没有这个 id，HEAD 同样如此，与本轮改动无关。

### 待验收

- 游戏内：登录器开始游戏、选角、进城，确认服务端读客户端 PVF 后玩法与之前一致。
- 4K 下窗口初始尺寸是否合适、设置页排版与首屏加载观感。
- `J:\DNF\WinServer110-SQLite-20261212\Server\Data\Pvf\Script.pvf`（472 MB）现在只是回退副本，确认客户端目录固定后可以删除；删除后若客户端目录失效，服务端会因为没有 PVF 拒绝启动。
- 回滚：删除 `config/local.json` 的 `Resources:ClientDirectory` 即回到服务端自带 PVF；登录器换回 0.1.0 exe 即回到旧排版与旧尺寸。`J:\DNF\WinServer110-SQLite-0.1.0` 包未重建。

## 第十二轮：使用说明、启动文案与存档定时备份

三项按用户要求：快捷工具里的入口与说明内容、启动遮罩文案、存档管理的定时备份与恢复规则。登录器版本升到 `0.1.2`。

### 快捷工具改为使用说明

- 「加入内测社区」改为「使用说明」，按钮直接 `data-open="help"` 打开说明弹窗，不再经 Host 转发 `open-community`；右上角的「使用帮助」仍然打开同一份说明。
- 说明弹窗从 3 步扩成四个分区：**第一次使用**（选客户端、开始游戏、进入游戏）、**存档与备份**（位置、15 分钟自动备份、12 份上限、72 小时临时备份、换电脑）、**快捷工具**（运行记录、本地服务、启动检查、存档/MOD、GM 控制台、导出诊断）、**设置与常见问题**（系统设置、端口占用、WebView2、PVF 版本、日志位置）。弹窗最高 86% 高度，内容区独立滚动，底部按钮固定可见。
- 实测：UI Automation 切到快捷工具页签后能读到「使用说明」，原来那项「加入内测社区」已不存在；弹窗四个分区标题、备份命名规则文本都能读到。

### 启动遮罩文案

遮罩文案「正在加载界面…」改为「正在启动登陆器……」，其余首屏逻辑不变（导航完成或页面 `ready` 后撤掉遮罩）。

### 存档定时备份与恢复

- **位置与命名**：备份直接放在存档目录 `Server/saves`，命名 `DNFLocalServer-yyMMddHHmmss.sqlite3.backup`；不再使用 `saves/backups` 和 `yyyyMMdd-HHmmss`。备份产物始终是单个 `.backup` 文件，不产生 `-wal`/`-shm`。
- **定时与上限**：登录器内 15 分钟定时器自动备份一次，每次生成后按文件名时间删除最旧的，正式备份只保留 12 份；临时备份不占这 12 个名额，单独按 72 小时清理。定时失败只写到状态文本，不弹窗打断游戏。
- **列表**：存档管理只列 `DNFLocalServer-*.backup`（正式和临时），其它 sqlite 文件和 sidecar 不会出现。页面打开期间登录器每 2 秒推一次状态自动刷新列表（打开/切换页签时告诉 Host 当前页），点「刷新列表」立即刷新一次。
- **在线备份**：登录器新增 `Microsoft.Data.Sqlite 10.0.9` 与 `SQLitePCLRaw.bundle_e_sqlite3 2.1.13`，用 `SqliteConnection.BackupDatabase` 从读写连接取一致快照。服务端运行中（WAL 里还有未 checkpoint 的已提交数据）也能得到完整备份，所以手动「备份存档」不再要求先停服；服务端停止时最后一个连接会顺手清掉残留的 `-wal`/`-shm`。
- **恢复**：先关闭游戏和本地服务。确认后先做一次 `wal_checkpoint(TRUNCATE)` 把 WAL 内容并回主库，再把当前存档改名为 `DNFLocalServer-yyMMddHHmmss.sqlite3.temp.backup`（只移动主库，`-wal`/`-shm` 直接删除，不备份），然后把所选备份复制到存档位置；复制失败会把临时备份挪回原位。随后删除超过 72 小时的临时备份（下一次备份或恢复时也会清理）。
- **顺带修复存档路径**：`StandaloneSavePath` 原来按 `local.json`→`server.json` 的顺序读取并让后者覆盖，于是被 `server.json` 里的旧路径 `saves/standalone.sqlite` 顶掉，存档页一直显示「尚未生成存档」，备份和恢复按钮都不可用。改为与 Host 一致的 `server.json`→`local.json`（local 覆盖 server）。

### 本轮验证

- 备份逻辑探针（临时副本，含 WAL 场景）：ALL PASS —— 另一个连接写入且未 checkpoint 时，备份仍包含这次提交；备份 `quick_check=ok`、19 张表；备份文件与源存档都不留 `-wal`/`-shm`；连续 14 次备份后正式备份保留 12 份并删掉最旧两份，临时备份不占名额；恢复改名后临时备份含 checkpoint 前的已提交数据且没有 sidecar；列表只含 `.backup`，其它 sqlite 文件不进入。
- 实机 UI（部署 0.1.2）：快捷工具 → 使用说明四个分区可读；存档页显示 `J:\DNF\WinServer110-SQLite-20261212\Server\saves\DNFLocalServer.sqlite3`；点「备份存档」立即生成 `DNFLocalServer-261213133936.sqlite3.backup`（1,294,336 字节）并出现在列表；选中后「恢复所选备份」弹出确认框，确认后当前存档改名为 `DNFLocalServer-261213134030.sqlite3.temp.backup`，备份复制回存档位置。
- 列表自动刷新实机验证：在 `saves` 目录外部新增一个 `.backup` 文件后 4 秒内列表多出一行，删除后 4 秒内恢复；「刷新列表」按钮也正常。手动备份后 `saves` 目录只剩 `.sqlite3` 与 `.backup`，没有 `-wal`/`-shm`。
- 定时器实机验证：登录器 13:39:20 启动，13:54:21 自动生成第一份备份（15 分钟）。
- 在恢复后的存档上启动 Host：15 秒 `FoundationReady`，`PvfSource` 仍指向客户端 `Script.pvf`，`--request-stop` 正常退出。
- 登录器 Release 构建 0 警告 0 错误；本轮没有改服务端源码，服务端程序集未重建。
- 部署到 `J:\DNF\WinServer110-SQLite-20261212` 的登录器为 0.1.2 单文件（64,839,710 字节，SHA256 `B904D716…00446FDD`，产品版本 `0.1.2+2633bd1`）。

### 待验收

- 游戏内正常游玩后，看「存档管理」是否每 15 分钟新增一份备份、最多保留 12 份（定时器与列表自动刷新均已实机确认）。
- 恢复后的进度是否符合所选备份；临时备份在 `saves` 目录里可见，72 小时后自动清理。
- 使用说明弹窗的排版与滚动观感。

## 第十三轮：0.1.2 单机包、启动动效、四位年份与自绘确认弹窗

用户验收 0.1.2 后要求：打包 0.1.2 单机包到 `J:\DNF`，并继续做三处修改。本轮把这三处改动做成 `0.1.3`（运行时目录），0.1.2 包保持验收时的构建。

### 0.1.2 单机包

- `J:\DNF\WinServer110-SQLite-0.1.2\`：`DNF110CNLauncherUI.exe`（0.1.2，SHA256 `B904D716…00446FDD`）、`Server\`（干净配置、空 `saves`、无 `runtime`）、`版本说明.txt`。
- 与 0.1.0 包的差别：**不再内置 472 MB 的 `Script.pvf` 副本**。服务端现在直接读登录器所选客户端目录的 `Script.pvf` 与 `sk.dat`，登录器启动时会写 `Resources:ClientDirectory`；`config/local.json` 已去掉上一台机器的客户端路径。包体因此从 687 MB 降到约 202 MB。
- 压缩包 `J:\DNF\WinServer110-SQLite-0.1.2.zip`，约 113.6 MB。0.1.0 目录未改动。

### 启动遮罩：字号与流光动效

- 第一版按「3 倍」做成 36pt 并在字号与颜色间做呼吸 + 省略号循环；用户反馈字号偏大、效果怪，于是改为 **28pt**，并把动效换成**流光溢彩**：
  - 文字用 `LinearGradientBrush` 直接绘制（不经过 Label），一组「暖金 → 香槟白 → 冰蓝 → 淡紫 → 玫瑰」的 40 段色带横跨整行文字，随时间横向流动。
  - 色带上再叠一条明暗扫光（亮度在 72%～100% 之间按正弦变化），看起来像光在字面上走，符合「正在载入」的感觉。
  - 45 ms 定时器只更新相位并重绘面板；面板用双缓冲避免闪烁。省略号固定为「……」，不再闪烁。
  - 加载失败时停止动画，改用 18pt 红色文字显示错误码。
- 实测：用 `PrintWindow` 抓真实窗口（2880×1638）确认字号与渐变（暖金→白→冰蓝→紫→粉），UIA 确认首屏在遮罩撤掉后正常出现。

### 备份命名改为四位年份

- 新备份命名 `DNFLocalServer-yyyyMMddHHmmss.sqlite3.backup`；实测生成了 `DNFLocalServer-20261213141825.sqlite3.backup` 与 `DNFLocalServer-20261213141829.sqlite3.temp.backup`。
- 仍能识别两位年份的旧备份（`yyMMddHHmmss`），已有文件不用改名。
- 顺带修复：列表和轮换原来按文件名字符串排序，两位/四位年份混在一起时 `"2026…"` 会排到 `"2612…"` 后面，导致新备份被当成最旧、轮换先删新文件。改为按文件名解析出的时间排序，实测列表顺序恢复为 14:18:29 → 14:18:25 → 14:05:53 → 13:58:50 → 13:54:21 → 13:40:30 → 13:39:36。

### 恢复确认改用登录器自己的弹窗

- 恢复存档不再用系统 `MessageBox`：Host 发 `{type:"confirm", id, title, text, ok, cancel}`，页面用已有的 `#confirm-dialog` 小模态显示，点按钮后回 `{action:"confirm-reply", id, ok}`；Host 用 `TaskCompletionSource` 等待（10 分钟超时按取消处理），确认后再核对一次服务和游戏是否已启动。
- 弹窗关闭后自动回到「存档管理」，直接看到新的临时备份。
- 实测：点「恢复所选备份」后页面出现「恢复存档 / 确定恢复 / 取消」和带备份名的确认文本；同一时刻登录器进程只有主窗口，没有任何系统对话框；点「确定恢复」后弹窗关闭、回到存档列表，存档按预期替换。

### 本轮验证

- 登录器 Release 构建 0 警告 0 错误；服务端源码未改。
- 0.1.2 包核对：登录器哈希与验收版本一致；`Server\saves` 为空、无 `runtime`、`config/local.json` 无 `Resources:ClientDirectory`；zip 可打开（365 项）。
- 实机：启动遮罩的流光渐变与 28pt 字号（`PrintWindow` 抓图确认）；手动备份与恢复生成的正式/临时备份都是四位年份；混合新旧命名时列表顺序正确；自绘确认弹窗完整走通。
- 运行时目录已更新为 0.1.3；0.1.2 包保持原样，供已验收版本留档。
- 部署到 `J:\DNF\WinServer110-SQLite-20261212` 的登录器为 0.1.3 单文件（64,849,438 字节，SHA256 `00AAB5A7…7923454D`，产品版本 `0.1.3+a6904ea`）。

### 待验收

- 启动遮罩的字号与流光动效实际观感。
- 四位年份命名与自绘确认弹窗在游戏内恢复流程中的表现。
- 是否需要按新改动再打一份 0.1.3 单机包。

## 第十四轮：动效提速、确认弹窗叠加与删除备份

0.1.3 验收后三处修复：流光再快一些、恢复确认不能关掉冒险工具箱、备份列表加删除。

### 流光提速

`shimmerBand` 每 45 ms 的增量从 0.014 提到 0.032，色带一圈从约 3.2 秒缩到约 1.4 秒，扫光同步变快；其余（28pt、渐变配色、双缓冲）不变。

### 确认弹窗叠在冒险工具箱上

原来确认弹窗走页面的 `$("confirm")`，它会先 `E(!0)` 隐藏并清空当前对话框，所以确认时冒险工具箱被关掉。改了页面的确认流程：

- `be()` 不再关闭当前窗口：若已有打开的对话框，就把 `#confirm-dialog` 直接显示在它上面（DOM 顺序在工具箱之后，天然在上层），并把下面的窗口设为 `inert`，防止确认期间误点。
- `se()` 关闭确认层后恢复下面的窗口和 `inert`；`E()`（Esc/关闭）遇到确认层时按「取消」处理，不连带关闭工具箱。
- Host 侧恢复成功后不再发 `open` 重开工具箱（原来会闪一下重开），列表靠每 2 秒的自动刷新更新。
- 实测截图：确认「恢复存档」时冒险工具箱、存档列表都还在，确认框居中叠在列表上层；同一时刻进程只有主窗口，没有系统对话框；点「取消」回到存档页。

### 删除所选备份

- 存档操作行右侧新增「删除所选备份」按钮（`margin-left:auto` 推到行尾）。
- 页面只在已选中一行时才发 `delete-backup` 消息；没选中时点击没有任何反应（也不弹窗）。
- Host 端再校验一次路径（必须是存档目录里的 `DNFLocalServer-*.backup`），然后用同一个自绘确认弹窗二次确认（标题「删除备份」，正文带文件名和「删除后无法恢复」）；确认后删除文件及其 `-wal`/`-shm`，状态栏提示并刷新列表。
- 实测：未选中点删除无任何动静；选中 `DNFLocalServer-261213133936.sqlite3.backup` 后弹出确认，点「删除」后文件从磁盘消失、列表少一行、工具箱保持打开。

### 0.1.3 单机包

`J:\DNF\WinServer110-SQLite-0.1.3\` 与同名 zip，结构同 0.1.2：验收版登录器（0.1.3）+ 干净 `Server\`（空 `saves`、无 `runtime`、不内置 PVF 副本）+ `版本说明.txt`。服务端程序集未改。包目录约 201.8 MB，zip 约 113.6 MB（365 项）。

### 本轮验证

- 登录器 Release 构建 0 警告 0 错误。
- 页面确认流程：截图确认叠加、取消恢复、未选中删除无反应、选中删除成功，均无系统对话框。
- 服务端源码未改，本轮未重启服务端。
- 运行时目录更新为 0.1.3 新构建（64,850,462 字节，SHA256 `44978535…16FACA8B`，产品版本 `0.1.3+91462a3`）；0.1.3 包内登录器与运行目录同一文件。

### 待验收

- 流光提速后的观感。
- 游戏内恢复/删除备份的实际效果。
- 0.1.3 包在新目录首次启动（选客户端 → 开始游戏）。

## 第十五轮：分散构建、控制器入口与启动器字样

用户确认 0.1.3 后要求：启动器不再固定打成单一文件，提供可选常规/单一文件构建（默认分散构建）；分散构建时游戏目录只保留 `Client`、`Server`、`LauncherUI`、`DNF110CNLauncherUI.exe` 四项，启动时不再解包资源；同时把界面和代码里的「登录器/登陆器」统一改成「启动器」。本轮只改代码和运行目录，版本号与打包等用户验收后再定。

### 构建命令

新增 `Tool/Build-Launcher.ps1`，默认分散构建：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Tool\Build-Launcher.ps1                 # 分散构建
powershell -NoProfile -ExecutionPolicy Bypass -File .\Tool\Build-Launcher.ps1 -Mode Single    # 单一文件
powershell -NoProfile -ExecutionPolicy Bypass -File .\Tool\Build-Launcher.ps1 -Target <游戏目录>
```

参数：`-Mode Split|Single`（默认 Split）、`-Output`（默认 `dist/launcher-<模式>-<时间>`）、`-Target`（装进游戏目录，保留 `LauncherUI` 里的设置/缓存/日志）、`-Version`、`-Force`。

### 分散构建布局

```
<游戏目录>\
  Client\                     客户端（用户提供）
  Server\                     单机服务端
  LauncherUI\                 启动器自己的东西
    app\                      程序、依赖和 .NET 运行时（自包含）
    ui\                       界面文件（散文件，启动时直接读）
    settings.json / catalogs\ / logs\ / webview2\
  DNF110CNLauncherUI.exe      控制器入口（自包含裁剪单文件，约 12.9 MB）
```

- 入口 exe 只做一件事：带上 `--root <游戏目录>` 启动 `LauncherUI\app\DNF110CNLauncherUI.exe`，然后退出；找不到程序时用系统消息框提示。它是新的 `ClientTools/LauncherEntry` 工程，裁剪 + 不变全球化，不依赖目标机器的 .NET。
- 分散构建发布会传 `-p:EmbedLauncherUi=false`，界面资源不嵌进程序；`LauncherUiAssets.ResolveUiRoot()` 发现 `LauncherUI\ui\index.html` 就直接用，**启动时不再解包**（运行后 `ui` 下没有 `.stamp`）。单一文件构建仍嵌入界面并按摘要释放。
- 程序仍在 `LauncherUI\app`，`LauncherPaths` 识别这一层：状态目录取上一级 `LauncherUI`，与单一文件布局一致。

### 状态目录改名与旧数据

- `LauncherPaths.DirectoryName` 从 `.DNF110CNLauncher` 改为 `LauncherUI`。
- 首次启动时，如果同级还有旧 `.DNF110CNLauncher`，直接改名为 `LauncherUI`；新目录已存在（分散构建升级）时，把 `settings.json`、`standalone-account.json`、`catalogs`、`logs` 补齐进去；旧 `%LOCALAPPDATA%\S9A1\LauncherUI` 只补缺，不覆盖同目录下更新的设置。

### 顺带修复

- **服务端目录解析用错根**：分散构建时 `AppContext.BaseDirectory` 是 `LauncherUI\app`，`GetStatus`/`ApplyKnown110Paths` 原来拿它算默认 `Server`，会得到 `LauncherUI\app\Server`，启动器显示「未找到单机服务端」。改为统一用 `--root` 解析出的游戏目录。
- **空存档路径崩溃**：服务端无效时存档路径为空，`StandaloneSavesView` 仍去列备份，`Path.GetFullPath("")` 抛异常，启动时弹出「操作失败」。`StandaloneSaveBackup` 的列表方法对空路径返回空列表。
- **启动异常日志**：`Program.Main` 捕获启动阶段异常并写 exe 旁的 `startup-error.log`，再继续抛出。

### 字样统一

启动器界面、帮助、提示、代码注释和 `ClientTools/LauncherUI/README.md` 里的「登录器」「登陆器」统一改为「启动器」，共 132 处；归档更新记录里的历史文件名 `台改登录器.exe` 保留原样（那是当时真实文件名）。加载文案改为「正在加载启动器……」。

### 本轮验证

- `Tool/Build-Launcher.ps1` 两种模式都能发布：分散构建产出 `DNF110CNLauncherUI.exe`（12.9 MB）+ `LauncherUI\app`（约 113 MB）+ `LauncherUI\ui`；单一文件构建产出一个约 61.8 MB 的 exe。
- 分散构建装到 `J:\DNF\WinServer110-SQLite-20261212`：`.DNF110CNLauncher` 改名为 `LauncherUI`，入口启动 `LauncherUI\app\DNF110CNLauncherUI.exe --root J:\DNF\...`，窗口标题为 `DNF 110CN · 本地启动器`，UI Automation 能读到首屏；设置页显示 `J:\DNF\WinServer110-SQLite-20261212\Server` 和客户端 `Script.pvf`，没有「未找到服务端」或启动异常；`LauncherUI\ui` 下没有 `.stamp`。
- 抓图确认分散构建的启动遮罩显示「正在加载启动器……」和流光效果（2880×1638）。
- 单一文件构建放到 `J:\DNF\single-test-game` 运行正常，自动创建 `LauncherUI`（含 ui/settings/webview2/logs），把同级旧 `.DNF110CNLauncher` 改名并沿用其中的 `settings.json`。
- 说明：本轮排查中，从仓库工作区（`G:\code\110cn`）直接运行自包含 exe 会因本机沙箱限制无法写 `%TEMP%` 而启动失败；同一 exe 放到 `J:\` 下正常。这是本机测试环境限制，不是构建产物问题，部署和验收都在 `J:\` 下进行。

### 待验收

- 游戏目录四项布局、控制器入口双击启动、启动速度（不再解包）。
- 界面与提示里的「启动器」字样是否符合预期。
- 单一文件模式是否仍需要保留（供分发时选择）。
- 验收通过后再定版本号并重新打包。

## 第十六轮：任务栏图标修复与 0.1.4 启动器包

用户验收分散构建后要求修任务栏图标，并打一份解包版和一份单文件版启动器放到 `dist`，版本号定为 0.1.4。

### 任务栏图标

分散构建把界面资源放在 `LauncherUI\ui`、不再嵌进程序，但 `LauncherIcon.Load()` 只查嵌入资源，取不到就返回 null，窗口没有设置图标，任务栏只能显示系统通用图标。单一文件构建因为带着嵌入资源，所以之前正常。

修复：按顺序取图标——嵌入资源（单一文件）→ `LauncherUI\ui\assets\DNF.ico`（分散构建）→ exe 自带的关联图标（兜底）。实测窗口的 `WM_GETICON` 大图标 48×48、小图标 16×16 都是 DNF 图标；任务栏截图里也能看到 DNF 图标。

### 0.1.4 启动器包（dist）

`LauncherUI.csproj` 和 `LauncherEntry.csproj` 的版本号改为 `0.1.4`，用 `Tool/Build-Launcher.ps1` 打出两份：

| 目录 | 内容 | 大小 |
| --- | --- | --- |
| `dist/DNF110CNLauncherUI-0.1.4-split` | `DNF110CNLauncherUI.exe`（入口）+ `LauncherUI\app` + `LauncherUI\ui` + `版本说明.txt` | 约 144.6 MB |
| `dist/DNF110CNLauncherUI-0.1.4-single` | `DNF110CNLauncherUI.exe`（单文件）+ `版本说明.txt` | 约 61.8 MB |

两份都另存了同名 zip（`dist/DNF110CNLauncherUI-0.1.4-split.zip`、`-single.zip`）。启动器包只含启动器本身，放到游戏目录（与 `Client`、`Server` 同级）即可使用；服务端和单机包不在本次范围内。

实际产物（构建提交 `6f5df89`，产品版本 `0.1.4+6f5df89`）：

| 产物 | 大小 | SHA256 |
| --- | --- | --- |
| `dist/DNF110CNLauncherUI-0.1.4-split/` | 144.6 MiB（入口 12,884 KB） | 入口 exe `7085ABEE…6597A44302` |
| `dist/DNF110CNLauncherUI-0.1.4-split.zip` | 64.6 MB | `EC865ACF…B5DF8A59768` |
| `dist/DNF110CNLauncherUI-0.1.4-single/DNF110CNLauncherUI.exe` | 61.85 MiB | `2CD76243…D78A682796` |
| `dist/DNF110CNLauncherUI-0.1.4-single.zip` | 55.3 MB | `9185227B…612C7FF84ED` |

### 本轮验证

- 两个工程 Release 构建 0 警告 0 错误；两份包的 exe 产品版本都是 `0.1.4+6f5df89`。
- 解包版装进 `J:\DNF\WinServer110-SQLite-20261212` 后启动正常：窗口 `WM_GETICON` 大图标 48×48、小图标 16×16 都是 DNF，任务栏截图里也是 DNF 图标；`LauncherUI\ui` 下没有 `.stamp`（未解包）。
- 单文件版在 `J:\` 下可直接运行（会创建 `LauncherUI`，界面按摘要释放）。

### 待验收

- 任务栏图标在双击控制器入口后是否正确显示。
- 两份 dist 包的内容与用法（解包版四项布局、单文件版一个 exe）。
