# 第三方大厅与自建协议改造方案

首批实现已接通 JSON 传输、统一大厅入口和启动自动再开。现行 JSON 牌桌消息通过适配器消费现有状态和演出。以下方案中涉及规则层事件结构、牌桌快照和入场时序的调整属于后续工作。 [现行协议](../Tenhou.Server/PLATFORM-PROTOCOL.md)

第三方入口采用独立的自建协议。以客户端大厅和牌桌需要的状态、动作与演出时序来定义报文，再改造服务端提供这些数据。客户端复用项目现有大厅、牌桌和演出组件，按已取证的交互顺序调整节奏，保留项目自己的样式和玩法入口。官方登录入口继续由官方协议适配器服务。

## 原版证据

行为基准是仓库内的 Windows `130/0005`。本次重新计算 `Tenhou.Client.Origin/tenhou/tenhou.exe` 的 SHA-256 为 `96164cdb63e043541c27572a22b895072a8f9a0a0ee97d877a3cb340e327ffe6`。重建端代码基线为 `bd71c76`。

| 事项 | 证据与已确认行为 |
| --- | --- |
| 桌型与人数位置 | `0x43F590` 从界面状态生成桌型，切厅后的 `JOIN` 发送十进制 `房号,玩法掩码`。`0x428DD2` 之后的四麻计数索引按页左移 4 位，食断无东风使用偏移 `3`。重建端 `kSlots` 已保存桌型与人数索引。自建服务支持的标准桌型沿用这组索引。 [原版索引](../../Tenhou.Client.Origin/tenhou/tenhou.exe.txt#L69303) · [原版 JOIN 发送](../../Tenhou.Client.Origin/tenhou/tenhou.exe.txt#L103043) · [重建端索引](../../Tenhou.Client/src/offline_lobby.cpp#L14) |
| 入场屏障 | `一般 三食断赤速 东风战.jsonl` 的原始帧序号 `15`–`20` 为 `GO → GOK → UN → TAIKYOKU → NEXTREADY → INIT`。完整个室再开样本的首次入桌也遵循该相对顺序，中间插入一帧 `CHAT`。反汇编可分别定位 `GOK` 和 `NEXTREADY` 的发送点。 [原版 GOK](../../Tenhou.Client.Origin/tenhou/tenhou.exe.txt#L162558) · [原版 NEXTREADY](../../Tenhou.Client.Origin/tenhou/tenhou.exe.txt#L204404) · [原始采集索引](ORIGIN.md) |
| 恢复与终局 | 归档中的原版再开使用有效 `gpid` 直入 `GO → SAIKAI → REINIT`。正常终局由 `owari` 进入终局页，确认后新建连接。自建端使用自己的会话令牌、恢复帧和原连接回厅。 [官方协议与样本范围](OFFICIAL-PROTOCOL.md#断线再开与快照恢复) · [自建协议](../Tenhou.Server/PROTOCOL.md#自建服务大厅) |

原版在收到 `GO gpid` 后保存恢复提示，启动时读取并自动发起再开。首次开桌演出对照上述原始样本，再开使用恢复局面所需的状态。自建协议采用相同的启动交互，恢复凭据和状态由自建服务管理。 [原版启动读取](../../Tenhou.Client.Origin/tenhou/tenhou.exe.c#L62849) · [原版写回](../../Tenhou.Client.Origin/tenhou/tenhou.exe.c#L63579) · [原始样本记录](ORIGIN-SESSION-CAPTURE.md)

## 现有耦合

- 客户端已有两条自建大厅路径。默认 `MatchmakingView` 负责动态目录、人机和好友房，`--service-lobby` 通过 `OfflineLobbyView` 接通段位场、个室、大会和多项预约。新大厅在同一会话同时提供这些入口，显示由目录、资格和会场状态驱动。旧 `JOIN` 的参数在两条路径分别表示队列 ID 和玩法位掩码。新协议分别使用预约 ID、队列 ID、房间 ID 和可读的规则选项。 [登录入口](../../Tenhou.Client/src/application.cpp#L583) · [大厅视图选择](../../Tenhou.Client/src/lobby_view.cpp#L472) · [旧平台协议](../Tenhou.Server/PROTOCOL.md)
- 服务端已经有独立的 `IMatch`、`GetActions` 和 `MatchAction`，可复用规则、合法动作和结算。立直规则的 `MatchEvent` 却直接生成旧式摸打标签、副露编码和立直提示，变体也用字符串字典和串接字段表达快照。应由规则层直接产生结构化领域事件，再按玩家视角投影成自建消息。过渡期如需输出旧格式，转换放在旧协议出口。 [规则接口](../../Tenhou.Server/src/Rules/Contracts.cs#L15) · [立直事件](../../Tenhou.Server/src/Rules/Riichi/RiichiMatch.cs#L98) · [变体状态](../../Tenhou.Server/src/Rules/Common/VariantMatch.cs#L323) · [旧投影](../../Tenhou.Server/src/Protocol/MatchPresentation.cs#L26)
- `OnlineTableSequencer` 仍读取 `NetworkMessage`、旧标签和 `snapshot.official`。客户端应把入场、发牌、摸打、副露、和牌、恢复和终局作为有类型的表现输入。官方适配器把旧帧翻译到这层，自建适配器直接解码自建模型。客户端统一将服务端绝对座位转换为本地视角。 [旧演出分派](../../Tenhou.Client/src/online_sequencer.cpp#L671) · [在线牌桌状态](../../Tenhou.Client/src/online_game.hpp#L26)

## 启动再开

1. 自建服务在第一次登录成功时签发随机、可撤销的 `resume_token`，绑定服务端会话和账号或访客身份。客户端原子保存凭据及目标服务地址，Windows 上可用当前用户范围的 DPAPI 保护凭据。牌桌 ID 和上次事件序号只用作定位提示，服务端以令牌查找真实会话、席位和当前对局。首次登录即保存，可覆盖服务端刚分配席位、客户端还没收到开桌消息就退出的情况。远程连接通过经过身份验证的加密传输发送登录和恢复凭据。 [Windows DPAPI](https://learn.microsoft.com/en-us/windows/win32/api/dpapi/nf-dpapi-cryptprotectdata)
2. 正常启动优先使用最近一次在线会话的恢复记录，直接向保存的服务端发 `ResumeSession`，不受欢迎页当前选项、输入框或新默认大厅影响。服务端确认后返回活动牌桌快照、待确认的终局或当前大厅。快照包含服务端阶段、本家视角、结算状态、当前动作窗口、剩余时间和事件边界。恢复中先禁止输入，完成状态对齐再开放可用动作。活动桌进入恢复演出，终局页接受确认后返回原会场。
3. 网络超时、服务器暂不可用或会话仍在线时保留恢复记录，并允许重试。服务端明确确认凭据失效、撤销或身份不符后才撤下该凭据，提示登录原服务和原身份。服务端若确认没有活动桌，可进入原会场。退出客户端保留恢复入口，明确登出撤销恢复凭据，牌桌结束确认只移除活动桌提示。避免与“退出对局”及投票消息混用。
4. 迁移时区分协议与认证两种兼容。旧平台本地文件已经保存 `SESSION token`，但服务器只凭它恢复 `NoName`，注册账号仍需验密码。更新后的服务端可以补发新凭据，并复用原 `Session`、`TableRecord` 和玩家席位。旧访客可用现存令牌迁移。对已部署且未更新的旧服务，访客可通过临时旧协议适配器再开，注册账号仍需一次正常认证，无法靠客户端单改实现首次免登录。升级时应让现有登录会话提前领取新凭据，避免把升级前的注册凭据直接提升成新的免密凭据。 [旧认证与模式限制](../../Tenhou.Server/src/Application/Platform.cs#L205) · [已有持久化](../../Tenhou.Server/src/Application/Platform.cs#L158) · [旧客户端令牌写入](../../Tenhou.Client/src/network_client.cpp#L825)

## 报文模型

按用户行为定义消息。客户端发意图，服务端验证后返回明确的结果和可见状态。大厅状态标明可预约桌型、规则选项、资格和不可用原因。客户端用这些字段驱动控件、说明和状态反馈，服务端以同样的规则再次验证预约。

| 业务 | 客户端请求举例 | 服务端消息举例 |
| --- | --- | --- |
| 会话 | `LoginAsGuest`、`LoginWithPassword`、`RegisterAccount`、`ResumeSession`、`Logout` | `SessionOpened`、`SessionResumed`、`SessionResumeRejected` |
| 大厅、练习和好友房 | `EnterLobby`、`ReserveMatch`、`CancelReservation`、`StartPractice`、`CreateFriendRoom`、`JoinFriendRoom`、`UpdateRoomRules` | `LobbySnapshot`、`LobbyCountsChanged`、`ReservationsChanged`、`FriendRoomSnapshot` |
| 大会与资料 | `RegisterForContest`、`RequestPlayerStatistics` | `ContestSnapshot`、`ContestRegistrationConfirmed`、`PlayerStatistics` |
| 入场与局间 | `AcknowledgeMatchAssignment`、`AcknowledgeMatchIntro`、`RequestNextRound` | `MatchAssigned`、`MatchIntroStarted`、`RoundStarted`、`ActionWindowOpened` |
| 行牌 | `DiscardTile`、`DeclareRiichi`、`CallChi`、`CallPon`、`DeclareConcealedKan`、`DeclareAddedKan`、`ExtractNorth`、`ClaimRon`、`PassCall` | `TileDrawn`、`TileDiscarded`、`RiichiDeclared`、`RiichiAccepted`、`PonCalled`、`NorthExtracted`、`RoundSettled` |
| 四川和国标 | `ExchangeThreeTiles`、`ChooseMissingSuit`、`DeclareTsumo` | `TilesExchanged`、`MissingSuitsRevealed`、`FlowerReplaced`、`PlayerRetiredFromRound` |
| 结束、再开与退出 | `RequestMatchSnapshot`、`AcknowledgeMatchResult`、`RequestExitVote`、`CastExitVote`、`RequestReplay` | `MatchSnapshot`、`MatchEnded`、`ExitVoteUpdated`、`MatchAbandoned`、`ReplayAvailable` |

以碰为例。客户端请求带上两张参与副露的手牌实体 ID 和被碰的弃牌事件序号。服务端投影后的事件给出来源座位、被碰的实体和组成副露的全部实体，客户端可直接驱动碰牌动画。

```json
{
  "type": "CallPon",
  "request_id": "9d45f0ff-e8e2-497a-8aa8-7100da35a52b",
  "match_id": "match-42",
  "action_window_id": "window-83",
  "discard_event_seq": 221,
  "hand_tile_ids": [60, 61]
}
```

```json
{
  "type": "PonCalled",
  "match_id": "match-42",
  "event_seq": 223,
  "seat": 1,
  "from_seat": 0,
  "discard_event_seq": 221,
  "claimed_tile_id": 62,
  "meld_tile_ids": [60, 61, 62]
}
```

- 每个改变状态的请求带 `request_id`。认领动作时服务端校验当前 `action_window_id` 和合法选项，并处理同窗口多人的优先顺序。立直请求一次提交所选弃牌，由服务分阶段发布宣言、弃牌与立直确认，保留原版演出需要的顺序。超时、过期窗口及重复提交应返回业务结果。重连后重发同一请求要能识别已提交结果，尤其是已付点、已登记或已开桌的请求。
- 日常对局使用有序事件。开桌、再开和缺口恢复使用有版本的完整快照。`event_seq` 用于去重和发现缺口。需要遮盖的摸牌事件对各席占同一个序号，仅拿到手牌的一方有实体 ID。只发给本人的动作选项独立携带其窗口和状态版本，避免把正常隐私过滤误判成事件丢失。服务端在发送前投影暗手、暗杠、暗摸、换牌和定缺选择，快照和牌谱也按各自的可见规则输出。
- 庄家、场风、局数、本场、供托、点数、牌墙游标、规则选项及结算收据直接提供有单位、有类型的字段。座位统一用绝对编号，三麻缺席位明确表示。规则选项与资料都由自建域提供，段位场、个室和大会统计按自建账号与范围读取。已有官方本地个室统计键 `PFPV3/PFPV4` 只由官方适配器提供给其资料上下文。 [共用视图目前的资料读入](../../Tenhou.Client/src/offline_lobby_view.cpp#L749)

## 序列化、演出与实施次序

**序列化。** 首版采用 UTF-8 JSON，TCP 上用固定四字节大端长度分帧。连接初始明确协商协议版本，按消息类型解码并限制帧大小、嵌套深度和队列容量。服务端用 `System.Text.Json` 序列化强类型 DTO，客户端用成熟 C++ JSON 库解成对应结构，双端共享报文契约与回环样本。牌谱等大块数据独立分块。先测实际对局、峰值大厅广播、恢复快照的字节数、序列化耗时和队列积压，再根据结果评估 Protobuf 等二进制编码。消息名和字段语义应在更换编码时保持一致。 [JSON 标准](https://www.rfc-editor.org/rfc/rfc8259) · [System.Text.Json 源生成](https://learn.microsoft.com/en-us/dotnet/standard/serialization/system-text-json/source-generation)

**演出。** 服务端按入场、首局、行动、结算和回厅等业务阶段推进，客户端按状态驱动本地过场、发牌、理牌、音效及结算。首局先确认席位和庄家，再播入场并确认；随后发局面快照并按服务端动作窗口开放输入和倒计时。客户端的动画帧率和音效资源由本地演出组件处理。恢复时按已确认阶段续接，活动局面直接对齐，已播过的演出不再触发。服务端处理无动画、重复确认、多人准备、准备时断线与超时。现有自建 `PREPARE/INIT → STARTREADY → START` 和 `3200 ms` 服务端发牌阶段是迁移前行为。 [当前服务端时序](../../Tenhou.Server/src/Application/Platform.Tables.cs#L227) · [客户端入场表现](../../Tenhou.Client/src/online_sequencer.cpp#L691)

1. 先做双端编解码、会话与启动再开，再接大厅快照、队列和预约。覆盖生产欢迎页启动、账号切换、服务重启、凭据失效和认错旧模式等情况。
2. 做一条标准立直端到端链路，覆盖三／四麻、练习与真人、从入场到终局回厅。改造服务端事件源与客户端表现输入，逐项验收摸切、碰杠、立直、和牌、流局、时钟及断线。迁移时保留已有持久化牌桌的读入能力。
3. 将好友房、大会、四川和国标接到同一套独立协议，验证各自的隐私、局间阶段、退出与牌谱。既有外部牌谱文件格式可由导入导出适配器支持。是否保留旧自建服务兼容入口只影响迁移期；新版第三方对局从登录到回厅均使用自建消息，官方报文只出现在官方连接以及明确启用的临时旧协议适配器内。

## 验收范围

| 范围 | 调研覆盖 | 实施验收 |
| --- | --- | --- |
| 静态取证 | 核对原版二进制指纹、再开调用点、已归档双向帧和当前两端实现。 | 按原版证据确认入场到首次操作、结算和回厅的顺序，核对自建消息到领域事件和表现状态的映射。 |
| 自动化 | 前一轮 Release 构建、客户端 CTest 9/9 和服务端 C++ 联跑通过。它们覆盖的是现行协议与演出基线。 | 增加新旧格式回放、真实客户端启动再开、不同席位的暗牌投影、动作防重、旧存档恢复、完整三／四麻与两种变体。逐项比较 JSON 大小与处理耗时。 |
| 实窗 | 使用已有归档。 | 用同类桌型比较官方入口和新自建入口的导航、入场、发牌、动作开放、结算与回厅节奏。覆盖自建的好友房、四川和国标入口。 |

首批联跑覆盖了 JSON 客户端注册、段位大厅与练习面板的往返、好友房创建与离开、立直练习弃牌及按凭据恢复原桌。服务端自动化覆盖注册会话跨重启、切厅、并发恢复拒绝和登出撤销。实际启动 `tenhou_rebuild.exe` 时，把欢迎页保存为官方入口并填入另一个自建地址，重启本地服务后仍向原服务发送 `ResumeSession`，处理恢复帧并进入牌桌。

### 标准三／四人立直结构化协议与时序对齐验收

- **静态取证**：核对原版 `130/0005` 原始采集 `一般 三食断赤速 东风战.jsonl`（`#15–#21` 为 `GO → GOK → UN → TAIKYOKU → NEXTREADY → INIT → 首摸`，`#106–#110` 为局间 `AGARI → NEXTREADY → INIT`，`#464–#465` 为终局 `PROF → AGARI(owari)`）。服务端 `RiichiMatch` 已改为直接产出结构化领域事件，`Wire.ToLegacyRiichi` 仅用于 v1 兼容与 `mjlog` 导出；客户端 `platform_wire`、`OnlineGame`、`OnlineActions`、`Settlement` 与 `OnlineTableSequencer` 已接入强类型 `TableEvent` 与 `MatchSnapshot`，移除了现代立直路径对旧摸打标签、16 位副露编码 `m`、`PREPARE`/`START` 3200 ms 发牌屏障以及 `snapshot.official` 特判的依赖。
- **自动化**：Release 构建通过（`Tenhou.Client` 与 `Tenhou.Client.Tests` 均 `/W4 /WX` 零告警）；`Tenhou.Server.Tests`（含 `--native-client` 旧版回归）全量通过，覆盖标准三人／四人完整结构化 JSON 对局、无旧帧泄漏断言、他家暗摸与快照隐私投影、跨服务重启在 `intro`/`play`/`complete` 三阶段的 `MatchSnapshot` 再开及回厅；`Tenhou.Client.Tests` CTest `9/9` 通过；真实 C++ `NetworkClient` 联跑 `tenhou_platform_session_check` 验证标准三人完整对局回厅及标准四人弃牌后断线再开直至终局回厅。
- **实窗**：实启 Release `tenhou_rebuild.exe`（`--config-dir` 下欢迎页预设为官方入口与错误自建地址），在重启本地自建服务后自动向原服务发送 `ResumeSession` 并通过 `MatchSnapshot` 恢复活动牌桌、保持窗口正常运行。逐帧对照官方入口与自建入口的动画节奏及四川／国标协议迁移保留在后续阶段。
