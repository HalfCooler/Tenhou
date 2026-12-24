# 回归原版 XML 语义重构方案

## 1. 目标与核心原则

将 `Tenhou.Server`、`Tenhou.Client.Windows` 与 Desktop 4K（`1141.js`）三端的第三方协议从“XML + JSON v2 + Desktop 特供混合层”收敛回**单一的原版 XML 语义**：

1. **语义统一**：
   - 标准三/四人立直对局、大厅与断线重连 **100% 沿用官方原版 XML 语义**（`GO` / `GOK` / `UN` / `TAIKYOKU` / `SAIKAI` / `NEXTREADY` / `INIT` / `REINIT` / `T-W` / `D-G` / `N` / `REACH` / `DORA` / `AGARI` / `RYUUKYOKU` / `PROF` / `BYE`）。
   - 官方未提供的平台能力（游客/账号 `SESSION` 与 `resume_token`、大厅面板切换 `SWITCHPANEL`、登出 `LOGOUT`、好友房 `ROOM*`、改名 `SETNAME`、暂停 `PAUSED`、解散投票 `EXIT`/`EXITVOTE`/`TABLEEND`、四川/国标变体 `VGO`/`VSTATE`/`VACT`）继续以**同风格扁平扩展标签**承载。
2. **线格式随入口同构映射**：
   - **TCP 10080（Windows）**：UTF-8 扁平 XML + NUL 分隔（`<TAG k="v" .../>\0`），与官方服务器帧格式一致。
   - **WebSocket `/4/game`（Desktop 4K）**：与 XML 一一对应的扁平 JSON 对象（`{"tag":"TAG","k":"v",...}`），与 `1141.js` 原生 WebSocket 协议同构。
   - 服务端内部只操作统一的 `WireMessage(Tag, Attributes)`，仅在 `Peer` 传输出口/入口做无损编解码。
3. **保留真正有价值的现代化资产**：
   - 服务端领域层（`Tenhou.Server/src/Rules/` 的 `IMatch`、`RiichiEvents`、`JsonStore`）保持强类型不变；
   - `resume_token` 随机凭据（服务端存哈希 + Windows 客户端 DPAPI 持久化 `platform-resume.dat`）保留；
   - 在 [PROTOCOL.md](file:///c:/Users/qq183/Desktop/Repositories/Tenhou/docs/Tenhou.Server/PROTOCOL.md) 维护一份完整的**协议语义翻译表**，解决可读性问题。

---

## 2. 确认的设计决策

1. **彻底移除 TCP 端口上的 4 字节大端 JSON v2 分帧**
   - 直接移除，同步移除客户端 `--legacy-service` 参数。当前服务端与客户端在同一仓库内同步演进，无需保留历史 v2 兼容包袱。
2. **断线重连统一收敛为标准原版 `REINIT`**
   - `Tenhou.Client.Windows`（[online_game.cpp](file:///c:/Users/qq183/Desktop/Repositories/Tenhou/Tenhou.Client.Windows/src/online_game.cpp#L220-L366)）和 `1141.js`（`Nb.REINIT = Nb.INIT`）均原生支持 `REINIT`。服务端统一生成标准 `REINIT`（加当前未决尾帧），即可同时砍掉 `MatchSnapshot`、`DesktopRestore` 以及 [ResourceHost.cs](file:///c:/Users/qq183/Desktop/Repositories/Tenhou/Tenhou.Server/src/Web/ResourceHost.cs#L116-L126) 里的 `DesktopLan.fold` 注入。
3. **立直指令回归原版两步（`REACH` + `D`）**
   - `1141.js` 和 `Tenhou.Client.Windows` 官方路径原生就是先发 `REACH` 再发 `D`；回归后两端对局逻辑完全一致，不再需要 `lan.js` 拦截 `REACH` 本地伪造回显。

---

## 3. 分阶段实施计划

```mermaid
flowchart LR
    P1["Phase 1: 服务端统一出口与 REINIT"] --> P2["Phase 2: Desktop 4K lan.js 瘦身"]
    P1 --> P3["Phase 3: Windows 端移除 v2 双轨"]
    P2 --> P4["Phase 4: 协议翻译表与文档收口"]
    P3 --> P4
```

### Phase 1：服务端协议层与传输出口收口（`Tenhou.Server`）

**目标**：消除 `Modern` / `Browser` / legacy 三分支，所有入口统一走 `WireMessage`。

1. **扩展 [Wire.cs](file:///c:/Users/qq183/Desktop/Repositories/Tenhou/Tenhou.Server/src/Protocol/Wire.cs)**
   - 新增 `EncodeFlatJson(WireMessage)` 与 `ParseFlatJson(string)`：实现 `WireMessage(Tag, Attributes)` ↔ `{"tag":"TAG","k":"v"}` 无损互转（同样限制 64 KiB / 256 字段 / 仅扁平标量值，兼容 `1141.js` 的心跳 `<Z/>`）。
   - 新增 `BuildReinit(RiichiMatch, viewer, window)`：从 `RiichiMatch` 状态按视角投影生成标准原版 `REINIT` 属性（`seed`、`ten`、`oya`、`hai`、`m0..m3`、`kawa0..kawa3` 含立直/摸切标记），并处理尾帧（当前待打/待鸣提示 `t`）。
2. **简化 [TcpHost.cs](file:///c:/Users/qq183/Desktop/Repositories/Tenhou/Tenhou.Server/src/Protocol/TcpHost.cs)**
   - 移除 `Peer.Modern`、`SendJson` 与 TCP 4 字节大端长度分帧逻辑；
   - `Peer` 仅区分 `Browser`（WebSocket 文本帧，扁平 JSON）与 TCP（NUL 分隔 XML）；
   - `Peer.Send(WireMessage)` 按传输类型自动调用 `Wire.Encode` 或 `Wire.EncodeFlatJson`。
3. **统一 [Platform.cs](file:///c:/Users/qq183/Desktop/Repositories/Tenhou/Tenhou.Server/src/Application/Platform.cs)、[Platform.Commands.cs](file:///c:/Users/qq183/Desktop/Repositories/Tenhou/Tenhou.Server/src/Application/Platform.Commands.cs) 与 [Platform.Tables.cs](file:///c:/Users/qq183/Desktop/Repositories/Tenhou/Tenhou.Server/src/Application/Platform.Tables.cs)**
   - 将 v2 保留命令收编为扁平标签：`RESUME`（凭据恢复）、`SWITCHPANEL`、`LOGOUT`、`SETNAME`、`ROOMREAD`，其余登录/建房/排队继续使用 `HELO`/`CAPS`/`ROOM*`/`JOIN`/`CHAT`；
   - 消除 `Platform.Tables.cs` 中全部 `modernPeer` / `modernPeer.Browser` 分支：
     - 立直开桌与局间推进统一走 `GO` → `GOK` → `UN` + `TAIKYOKU` → `NEXTREADY` → `INIT` → 摸打/鸣牌/立直/结算 → `BYE`；
     - 保留多响仅在最后一胡下发 `owari` 的保护（避免 `1141.js` 提前关连接）以及 `REACH step=2` 携带 `ten`（`1141.js` 扣立直棒显示）；
     - `Restore()` 统一走 `GO` → `UN` → `SAIKAI` → `REINIT`（+ 必要尾帧）流程，删除 `BuildMatchSnapshot`、`DesktopRestore`、`DesktopFrame`。
4. **删除冗余文件**
   - 删除 [PlatformRiichiWire.cs](file:///c:/Users/qq183/Desktop/Repositories/Tenhou/Tenhou.Server/src/Protocol/PlatformRiichiWire.cs)（481 行）与 [PlatformWire.cs](file:///c:/Users/qq183/Desktop/Repositories/Tenhou/Tenhou.Server/src/Protocol/PlatformWire.cs)（217 行）。
5. **服务端测试验证**
   - 将 `PlatformJsonChecks.cs` 重构为统一协议测试：覆盖 TCP XML 与 WebSocket 扁平 JSON 双入口、会话凭据恢复、好友房、三/四麻立直完整对局、多响与 `REINIT` 断线重连；
   - 运行全部服务端测试（`Program.cs`、`OriginLobbyChecks.cs`、`SichuanChecks.cs`、`VariantChecks.cs`）。

---

### Phase 2：Desktop 4K 适配层瘦身（`ResourceHost.cs` + `lan.js`）

**目标**：移除所有对局协议翻译与恢复注入 hack，让 `lan.js` 回归纯“局域网大厅 UI + 会话桥”。

1. **清理 [ResourceHost.cs](file:///c:/Users/qq183/Desktop/Repositories/Tenhou/Tenhou.Server/src/Web/ResourceHost.cs)**
   - 移除 `Nb.REINIT=Nb.INIT;` 处注入的 `window.DesktopLan.fold` 和 `window.DesktopLan.replay`（保留必要的资源路径、画布档位、三麻余牌数修正与缩放补丁）。
2. **瘦身 [lan.js](file:///c:/Users/qq183/Desktop/Repositories/Tenhou/Tenhou.Server/wwwroot/desktop/lan.js)**（预计 397 行 → ~160–180 行）
   - **删除**：`commands`/`calls` 映射表、`act()` 动作校验转换、`assign()`/`players()` 拼装、`restore()` 折叠重放、`ActionWindowOpened`/`DesktopEvent`/`DesktopRestore` 处理、`REACH` 本地拦截与 `localDiscard` 去重逻辑；
   - **保留**：
     - 局域网大厅 Shadow DOM 面板（游客昵称、创建/加入好友房、准备/取消、人机练习）；
     - 会话恢复（`sessionStorage.lanToken` 走 `RESUME` / `SESSION`）；
     - 局内「解散」按钮与 `EXITVOTE` 弹窗、`PAUSED` 提示、断网自动探测刷新；
     - **直通路径**：所有标准对局消息（`GO`、`UN`、`TAIKYOKU`、`SAIKAI`、`INIT`、`REINIT`、`T-W`/`D-G`、`N`、`REACH`、`DORA`、`AGARI`、`RYUUKYOKU`、`PROF`）及上行动作（`GOK`、`NEXTREADY`、`D`、`N`、`REACH`、`BYE`）零翻译直通 `1141.js`。
3. **浏览器端回归验证**
   - 运行既有 Playwright 套件：
     - `node Facts/Desktop4K/Tools/match-test.cjs http://127.0.0.1:5085 3 east`
     - `node Facts/Desktop4K/Tools/match-test.cjs http://127.0.0.1:5085 3 south --calls`
     - `node Facts/Desktop4K/Tools/match-test.cjs http://127.0.0.1:5085 4 east --calls`
     - `node Facts/Desktop4K/Tools/web-test.cjs`

---

### Phase 3：Windows 客户端移除 v2 双轨（`Tenhou.Client.Windows`）

**目标**：官方服、自建服、离线回放 100% 共用同一套 XML 协议解析与对局演出管线。

1. **精简 [platform_wire.hpp](file:///c:/Users/qq183/Desktop/Repositories/Tenhou/Tenhou.Client.Windows/src/platform_wire.hpp) / [platform_wire.cpp](file:///c:/Users/qq183/Desktop/Repositories/Tenhou/Tenhou.Client.Windows/src/platform_wire.cpp)**
   - 移除 `PlatformFramer`、`EncodePlatformFrame`、`DecodePlatformPayload`、`EncodePlatformStructuredAction`、`kMessages`/`kCalls` 等约 700 行 JSON v2 编解码代码；
   - 仅保留 DPAPI 会话恢复持久化（`PlatformResume`、`ValidResumeToken`、`ReadPlatformResume`、`SavePlatformResume`、`RemovePlatformResume`，可更名为 `platform_resume.hpp/cpp`）。
2. **清理核心模块中的 `Structured*` 双轨分支**
   - [table_event.hpp](file:///c:/Users/qq183/Desktop/Repositories/Tenhou/Tenhou.Client.Windows/src/table_event.hpp)：移除全部 `Structured*` 事件结构体；
   - `network_client.cpp` / `network_protocol.cpp` / `network_protocol_lobby.cpp` / `network_protocol_wire.cpp`：自建服统一走 XML 帧收发器；移除 `--legacy-service`；自建服自动恢复改发 `<RESUME token="..."/>`；
   - `online_game.cpp` / `online_sequencer.cpp` / `online_actions.cpp` / `settlement.cpp`：移除全部 `structured_` 路径，统一由原版 XML 事件驱动。
3. **验证**
   - MSVC C++17 `/W4 /WX /utf-8 /EHsc` 零警告全量编译；
   - 更新并跑通 `platform_session_check.cpp`、`client_protocol_check.cpp`、`lobby_check.cpp`、`official_capture_check.cpp`、`variant_check.cpp` 等全部客户端单测。

---

### Phase 4：协议语义翻译表与文档收口

1. **升级 [docs/Tenhou.Server/PROTOCOL.md](file:///c:/Users/qq183/Desktop/Repositories/Tenhou/docs/Tenhou.Server/PROTOCOL.md)**
   - 补全**可读性翻译表**：
     - 线格式对照（TCP XML ↔ WebSocket 扁平 JSON）；
     - 原版对局标签与字段语义速查（`T/U/V/W`、`D/E/F/G`、`m` 16 位副露编码、`t` 提示位掩码、`sc`/`owari` 百点与相对座位、`REINIT` 河牌标记）；
     - 平台扩展标签清单（`SESSION`、`RESUME`、`RESUMEREJECTED`、`SWITCHPANEL`、`PANEL`、`LOGOUT`、`SETNAME`、`ROOM*`、`PAUSED`、`EXITVOTE`、`VGO`/`VSTATE`/`VACT`）。
2. **清理过时文档**
   - 移除或归档 [docs/Tenhou.Server/PLATFORM-PROTOCOL.md](file:///c:/Users/qq183/Desktop/Repositories/Tenhou/docs/Tenhou.Server/PLATFORM-PROTOCOL.md)；
   - 同步更新 [docs/Tenhou.Server/ARCHITECTURE.md](file:///c:/Users/qq183/Desktop/Repositories/Tenhou/docs/Tenhou.Server/ARCHITECTURE.md)、[docs/Tenhou.Server/WEB.md](file:///c:/Users/qq183/Desktop/Repositories/Tenhou/docs/Tenhou.Server/WEB.md) 与 [docs/Tenhou.Client.Windows/ARCHITECTURE.md](file:///c:/Users/qq183/Desktop/Repositories/Tenhou/docs/Tenhou.Client.Windows/ARCHITECTURE.md)。

---

## 4. 关键风险与验证红线

| 风险点 | 应对方式 |
| --- | --- |
| **`REINIT` 格式偏差导致断线恢复错位** | 严格对照 [online_game.cpp](file:///c:/Users/qq183/Desktop/Repositories/Tenhou/Tenhou.Client.Windows/src/online_game.cpp#L220-L366) 与 `1141.js` 的 `Nb.INIT` 解析规则（副露 `m0..m3` 逆序/正序、河牌 `kawa0..kawa3` 的立直与摸切标记、三麻空位处理），并在服务端测试和 Playwright 刷新恢复测试中双向验证 |
| **`1141.js` 多响提前断链** | 保留 `owari` 仅在多响最后一条 `AGARI` 下发的规则，并确保 `REACH step=2` 带 `ten` 字段 |
| **四川 / 国标变体玩法受影响** | `VGO` / `VSTATE` / `VACT` 本身已是扁平 XML 语义，不改其数据结构，通过 `SichuanChecks`、`VariantChecks`、`variant_check` 回归保护 |
| **原版细节回归主线受阻** | Phase 1–3 按阶段独立编译验证，每步均可独立提交与回滚；完成后自建服与官方服 100% 同源，反而加速后续原版演出回归 |
