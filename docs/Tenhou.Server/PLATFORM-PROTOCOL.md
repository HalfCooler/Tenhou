# 自建服务协议 v2

新版第三方入口使用 UTF-8 JSON。每帧是四字节大端无符号长度加 JSON 正文，正文上限 64 KiB。连接第一帧决定分帧方式。服务端同一端口继续接受带 NUL 结尾的 [v1](PROTOCOL.md) 客户端。新版客户端可通过 `--legacy-service` 手动连接旧服务。

JSON 信封含整数 `version: 2`、字符串 `type` 和对象 `data`。现阶段 `data` 使用字符串字段，沿用部分内部牌桌状态格式。客户端使用 nlohmann/json，服务端使用 `System.Text.Json` 的源生成上下文。

## 会话与大厅

| 请求 | 字段与服务端行为 |
| --- | --- |
| `LoginAsGuest` | `sx`、`presentation`，可带旧访客 `token` 迁移。 |
| `RegisterAccount` | `account`、`nickname`、`password`、`sx`、`presentation`。 |
| `LoginWithPassword` | `account`、`password`、`sx`、`presentation`。 |
| `ResumeSession` | `resume_token`、`presentation`。服务端从存档查出身份、席位及当前会场。 |
| `SwitchLobbyPanel` | `panel` 为 `ranked` 或 `practice`。服务端只允许空闲切换，返回 `LobbyPanelChanged`。好友房内须先离房才能切回段位大厅。 |
| `Logout` | 空对象。服务端撤销凭据，返回 `LoggedOut`。 |

`SessionEstablished` 返回 `resume_token`、`panel`、`seated` 与 `request_cursor`，随后发送大厅数据。`seated` 表示已有牌桌或待确认的终局，服务端会紧跟恢复消息。`SessionResumeRejected` 的 `reason` 可为 `InvalidCredential` 或 `SessionInUse`。恢复凭据由服务端随机签发，服务端仅存哈希。旧平台注册账号升级后首次需要认证以领取恢复凭据。当前传输沿用 TCP，凭据出机需要加密隧道或另行配置受信任的加密传输。

客户端将最近的服务地址、端口、账号和恢复凭据一起保存在配置目录的 `platform-resume.dat`，使用 Windows 当前用户 DPAPI。正常启动直接按该记录再开。超时、服务不可达和会话仍在线会重试并保留记录。明确失效或服务端确认登出后清理凭据。

## 标准三人／四人立直结构化对局

新版 JSON v2 连接上的标准三人／四人立直（练习、段位场、个室与大会）已切换为强类型结构化事件与快照，不再传输旧式摸打标签（`T/U/V/W`、`D/E/F/G`）、16 位副露编码 `m`、`t` 位掩码或旧式 `PREPARE`/`STARTREADY`/`START`（3200 ms 服务端发牌等待）。所有座位号在报文中统一为绝对编号 `0..3`（三麻缺席位 `3` 在 `seat_mask=7` 及 `players[3].present=false` 中明确标出），点数采用实际点值（如 `25000`、`35000`），客户端按 `viewer_seat` 旋转至本地视角。

### 入场、发牌、结算与回厅时序

对齐 Windows 原版 `130/0005` 原始采集（`GO → GOK → UN + TAIKYOKU → NEXTREADY → INIT → 首摸` 与终局结算后回厅）：

1. **入场分配**：服务端发 `MatchAssigned`（含 `match_id`、`viewer_seat`、`player_count`、`seat_mask`、`display_flags`、`red_tiles`、`length`、`local_time_ms`、`ranked`、`exit_allowed` 等），客户端回 `AcknowledgeMatchAssignment`。
2. **开局入场演出**：全员确认后服务端进入 `intro` 阶段，下发 `MatchPlayers` 与 `MatchIntroStarted`（含首局绝对庄家 `dealer`）。客户端播放本地入场演出并在结束后回 `AcknowledgeMatchIntro`（无演出模式立即确认）。
3. **首局发牌与行牌**：全员确认后服务端进入 `play` 阶段，立即下发 `RoundStarted`、首张 `TileDrawn`、私有 `ActionWindowOpened`（显式合法动作 `kind` 与 `tile_ids`）与 `ActionClockChanged`。客户端本地播放配牌动画并队列化后续行牌事件。
4. **行牌与单步立直**：客户端提交 `DiscardTile`、`DeclareRiichi`（单条请求带所选弃牌，服务端按序发布 `RiichiDeclared`、`TileDiscarded` 与 `RiichiAccepted`）、`CallChi`、`CallPon`、`DeclareOpenKan`、`DeclareConcealedKan`、`DeclareAddedKan`、`ExtractNorth`、`ClaimRon`、`ClaimTsumo`、`AbortForNineTerminals` 或 `PassCall`，均携带 `match_id` 与 `window_id`。服务端下发明确类型事件：`TileDrawn`（仅本人或明牌桌携带 `tile_id`）、`TileDiscarded`、`RiichiDeclared`、`RiichiAccepted`、`ChiCalled`、`PonCalled`、`OpenKanCalled`、`ConcealedKanDeclared`、`AddedKanDeclared`、`NorthExtracted`、`DoraIndicatorRevealed`。
5. **局间结算与终局回厅**：和牌或流局下发 `WinningHandSettled` / `DrawSettled`（含结构化副露、役种、实际点数前后差值与终局 `final_standings`）。非终局进入 `next` 阶段等待 `RequestNextRound`；终局随后下发 `MatchEnded` 并进入 `complete` 阶段，客户端确认终局后发送 `AcknowledgeMatchResult` 在原连接返回大厅。

### 断线再开快照

再开或窗口过期恢复时，服务端不再重放历史帧，而是直接下发按视角隐私投影的完整 `MatchSnapshot`（含当前阶段 `gok`/`intro`/`play`/`next`/`complete`、`event_seq`、`assigned`、`players`、当前局 `round`（含牌墙游标 `normal_draws`/`replacements`/`pending_replacement`、河牌标记、结构化副露、结算收据）、`paused`/`offline_seats`、当前 `action_window` 与 `clock`）。客户端直接对齐局面，不重播已完成演出。

变体玩法（四川血战、国标）目前仍沿用 `VariantMatchAssigned` / `VariantMatchSnapshot` 适配器；旧版 v1 XML 与 `mjlog` 牌谱导出转换收敛在服务端 `Wire.ToLegacyRiichi` 旧协议出口。后续迁移计划见 [第三方大厅与自建协议改造方案](../Tenhou.Client/THIRD-PARTY-LOBBY-RESEARCH.md)。
