# B01 两端消息表

基线 `c42024e3f0f526759b7544008f0ee22f0c7bac2b`。本表冻结 Windows 原版 XML 与 Desktop 4K 1141 的可观察协议，供 A01、Q03、L01、W01 使用。当前自建服务器与 `lan.js` 只记 CURRENT，不能自证官方行为。推测不写入黄金样本。

`Facts/Desktop4K/Origin/1141.js` 实测 SHA-256 `a2997e3553a101ec4b6648f62cf2a56b5d5dcb8a6fa7656d341c886176daebe1`，与任务给定值一致。本轮未连接官方服务器。官方抓包只引用脱敏后的标签、方向、字段名与非身份数值。

## 证据级别

| 级别 | 含义 |
|---|---|
| ORIGIN | 原版客户端代码、官方抓包或官方协议静态文档 |
| CURRENT | 当前自建服务器、Windows 重建端或 `lan.js` |
| HYPOTHESIS | 由客户端处理器或 Windows 样本外推、尚无本端官方帧序 |
| UNKNOWN | 缺少官方证据 |

方向：`C→S` 客户端发出，`S→C` 服务端发出。Windows 传输为 TCP + NUL 分帧 XML。Web 原版为 `wss://b-wk.mjv.jp`：有 `tag` 的对象发扁平 JSON，无 `tag` 的字符串原样发送；入站 `JSON.parse`。

夹具：

- [fixtures/windows-origin-redacted.md](fixtures/windows-origin-redacted.md)
- [fixtures/web-1141-static.md](fixtures/web-1141-static.md)
- [fixtures/current-platform.md](fixtures/current-platform.md)

---

## 0. 分端差异（禁止互相套用）

| 项 | Windows | Web 1141 | 级别 |
|---|---|---|---|
| 连接后首包 | 多数抓包为 `<Z />` 再 `<HELO … tid="w0" />`。`一般 三食断赤速 东风战.jsonl` 首帧为 HELO，随后才出现心跳 Z | 连接打开后直接 `JSON.stringify(HELO)`。心跳稍后发原文 `<Z/>` | ORIGIN |
| AUTH | 入站 HELO 带 `auth` 才发 `<AUTH val="…"/>`，随后 `<PXR V="…" />`。8 份抓包均无 `auth`、无 AUTH | 1141.js 无 `AUTH`/`auth` 字面量 | Windows：ORIGIN 静态 + 抓包缺样本；Web：ORIGIN 客户端不发送 |
| 登录后资料 | HELO 后发 `PXR V`，大厅/预约心跳再发 `PXR v` | 月间页切换发原文 `<PXR V="…"/>`；心跳在 `Yb.Fb` 非零时发 `<PXR v="…"/>`。大会入口 HELO 后发 `<PXR V="-1" />` | ORIGIN |
| 名字 | 出站 HELO `name` 走 XML 转义。入站 `uname` 走 `%HH` 解码。官方 HELO 属性按引号原值读取，含裸 `&` | 出站 JSON `name`。入站 `uname`/`n0..n3` 走 `decodeURIComponent` | ORIGIN |
| 注册 ID 形态 | 欢迎页：`NoName` 或 `ID` + 8 位字母数字 + `-` + 8 位字母数字 | 输入校验：`/^ID[0-9A-F]{8}\-[0-9a-zA-Z]{8}$/`，并拒绝 `ID00000000` 前缀占位 | ORIGIN |
| gpid | 再开 HELO 在 `name` 与 `sx` 之间插入 `gpid`。有效则跳过普通 HELO/LN，直接 GO | 本地存储 `C.Tb`；登录时写入 HELO JSON 的 `gpid` 并立刻删除本地项。GO 带 `gpid` 时写回 | ORIGIN 客户端。Web 官方恢复帧序 UNKNOWN |
| ID 发放 | 重建欢迎页官方模式只接受已有 ID 或 NoName，不提供官方注册入口 | 游戏连接之外：`https://b.mjv.jp/regid?q=1&uname=` 再 `regid?uname=`，成功 `res=1012` 且回 `id` | Web ORIGIN。Windows 官方发放入口 UNKNOWN |
| 资料查询 | 游戏连接上的 HELO 字段 + `PXR`/`RANKING` | 同上，另有 HTTP 牌谱/观战列表，不走游戏登录 | ORIGIN 客户端。官方服务端字段全集 UNKNOWN（无 Web 抓包） |

---

## 1. 连接

| ID | 端 | 方向 | 状态 | 触发条件 | 原始示例 | 字段类型与可选性 | 下一状态 | 失败响应 | 来源 | 级别 |
|---|---|---|---|---|---|---|---|---|---|---|
| C-W1 | Windows | C→S | TCP 已连接 | 官方连接成功 | `<Z />` | 无属性。NUL 结尾 | 仍待 HELO | 无独立失败帧；传输失败关连接 | 抓包 `一般 食断赤 东风战` seq 3；`network_client.cpp` `Connect` 约 L772–773 | ORIGIN |
| C-W2 | Windows | C→S | 已发或未发 Z | `LobbySession::Connected` | `<HELO name="NoName" sx="M" tid="w0" />` | `name` 字符串必填；`sx`=`M`/`F`；`tid` 固定 `w0`；`gpid` 仅再开 | AwaitHelo | 本地拒绝非法 ID/性别，不发网 | `network_protocol.cpp` `Connected` L21–57 | ORIGIN（重建发送路径与抓包一致） |
| C-W3 | Windows | S→C | AwaitHelo | 普通登录成功 | `<HELO uname="…" PF4="…" PF3="…" expire="…" expiredays="…" opt="…" />` | `uname` 必填；`auth`/`closing`/`nintei` 可选；PF* 为逗号列表 | 无 auth 则 AwaitLobby；有 auth 先 AUTH | `closing` 非空拒绝；AwaitHelo 中 ERR 拒绝 | 抓包入站 HELO 键；`Apply` L720–742 | ORIGIN |
| C-W4 | Windows | — | 任意已连接 | 心跳周期 | `<Z />` | 无属性 | 不变 | 空闲超时关连接（重建策略） | 抓包多次 Z；`network_client.cpp` L1037–1041 | ORIGIN 出站；官方是否回 Z 在抓包中未见入站 Z |
| C-W5 | Windows | S→C | 已连接 | 服务端结束会话 | `<BYE />` 无 `who` | 无 `who` | Error / 断开 | 客户端 `Fail("Server ended session (BYE)")` | `network_protocol.cpp` L224 | ORIGIN 客户端处理。官方何时发无 who BYE：UNKNOWN |
| C-C1 | Windows | C→S / S→C | 自建 TCP | 当前平台登录 | C:`<HELO name="NoName" sx="M"/>` S:`<HELO uname="TENHOU-PLATFORM" version="1" caps="…"/>` | 平台 HELO 无官方 PF 字段 | 等待 CAPS | 非 HELO 且未认证 → ERR 400 并断开 | `Platform.cs` `Receive` L198–205；`PROTOCOL.md` L8 | CURRENT |
| C-B1 | Web | C→S | WS open | 1141 登录函数 `f()` | `{"tag":"HELO","name":"NoName","sx":"M"}` 或带已存 ID；有本地 gpid 则加 `gpid` | JSON 字符串字段。`sx` 默认 `M` | 等待入站 HELO | 连接失败弹 CONNECTION CLOSED | `1141.js` L91 `f()`、L93 `Yb.S` | ORIGIN |
| C-B2 | Web | C→S | 已连接 | 1s 定时，计数模 10（或模 2） | `<Z/>` | 原文 XML，无 JSON 包装 | 不变 | 无 | `1141.js` L92 `setInterval` … `g.send("<Z/>")` | ORIGIN |
| C-B3 | Web | S→C | 等待 HELO | 官方登录应答 | 客户端按 JSON 读 `uname`/`expire`/`PF4`/`PF3`/`closing`/`nintei` | 官方实际 JSON 键全集无抓包 | 见登录节 | `closing` 则 `location.reload()` | `1141.js` L312 `Nb.HELO`；L219 `Z.Rd` | ORIGIN 客户端消费。官方载荷 UNKNOWN |
| C-B4 | Web | C→S | 自建 `/4/game` | `lan.js` 拦截 1141 | 1141 仍发 JSON HELO；桥接改为 `HELO NoName` 或 `RESUME` | 丢弃 1141 的真实 name/gpid | 等平台 HELO/SESSION | 解析失败 | `lan.js` `send` L58–69；`ResourceHost.cs` L103 | CURRENT |
| C-B5 | Web | S→C | 自建 WS | 平台回帧 | `Peer.Send` 对 Browser 走 `EncodeFlatJson` | 扁平 JSON，值皆字符串 | — | 非文本帧关闭 | `TcpHost.cs` L37–42；`Wire.ParseIncoming` L218–223 | CURRENT |
| C-B6 | Web | C→S | 自建 WS | 1141 发 `<Z/>` | `lan.js` 把任意 `<` 开头文本改成 `{"tag":"Z"}` | PXR/BYE 原文也会被收成 Z | — | — | `lan.js` L59–61 | CURRENT。W01 必须拆除 |

---

## 2. 游客

| ID | 端 | 方向 | 状态 | 触发条件 | 原始示例 | 字段 | 下一状态 | 失败响应 | 来源 | 级别 |
|---|---|---|---|---|---|---|---|---|---|---|
| G-W1 | Windows | C→S | 欢迎页选 NoName | 官方或本地允许 NoName | `<HELO name="NoName" sx="M" tid="w0" />` | `name` 精确 `NoName` | AwaitHelo | 本地拒绝其它游客名 | `Connected` L24–34；`welcome_view_model.cpp` L80–88 | ORIGIN 客户端约束 |
| G-W2 | Windows | S→C | AwaitHelo | 官方接受游客 | 抓包无 NoName 样本 | 官方 `uname` 是否仍为显示名 UNKNOWN | 预期入厅 | 官方拒绝码 UNKNOWN | 8 份抓包均为注册 ID | UNKNOWN |
| G-W3 | Windows | — | 入厅后 | 重建把非 NoName 视为可进段位视图 | — | `ranked_allowed = identity != "NoName"` | Lobby | 资格仍看桌型 | `network_protocol_lobby.cpp` `ApplyOfficialLobby` L232 | CURRENT 重建。官方游客能否预约：UNKNOWN |
| G-C1 | Windows | C→S | 自建 | NoName HELO + CAPS | 见 CURRENT 夹具 | 游客无密码 | SESSION | NoName 不能 `register=1` | `Platform.Authenticate` L236–240 | CURRENT |
| G-B1 | Web | C→S | 点 guestok | 清本地 ID 后登录 | `Yb.S({tag:"HELO",name:"NoName",sx:"M"})` 当 `S.bc` | 固定 NoName/M | 等 HELO | — | `1141.js` L91 `S.bc?…NoName`；L203 guestok | ORIGIN |
| G-B2 | Web | S→C | 游客 HELO 后 | 官方回包 | 无 Web 抓包 | UNKNOWN | 客户端 `S.B=0` 进默认大厅 UI | ERR 1001/1002 等会关登录 UI | `1141.js` L288 `Nb.ERR` | 客户端 ORIGIN；官方游客应答 UNKNOWN |
| G-B3 | Web | C→S | 自建 | lan.js 强制 NoName | `post('HELO',{name:'NoName',sx:'M'})` | 忽略用户 ID | 平台游客会话 | — | `lan.js` L67 | CURRENT |

---

## 3. 注册与登录

### 3.1 身份场景对照

| 场景 | Windows | Web | 级别 |
|---|---|---|---|
| 游客 | 客户端发 `NoName`。官方应答无抓包 | 客户端发 `NoName`。官方应答无抓包 | 出站 ORIGIN；官方应答 UNKNOWN |
| 注册 ID 登录 | 抓包：HELO `name=ID…` → HELO 资料 → PXR V → LN/RANKING。无 AUTH | 客户端把本地 ID 写入 HELO JSON。官方应答无抓包 | Windows ORIGIN；Web 出站 ORIGIN、入站 UNKNOWN |
| 无效 ID | 客户端错误表 `ERR 1003`。无抓包 | `Nb.ERR` 对 1003 关登录 UI。无抓包 | ORIGIN 静态映射；线上帧 UNKNOWN |
| 重复登录 | 错误表 `1004` 已在线、`2001` 其他客户端。无抓包 | 1004 关登录 UI。无抓包 | ORIGIN 静态；线上帧 UNKNOWN |
| 普通登录 | 见 3.2。无 gpid | HELO 无 gpid；默认 `S.B=0`，不发 LOBBY | Windows ORIGIN；Web ORIGIN 客户端 |
| 带 gpid 恢复 | 有效：HELO(gpid)→GO，无普通 HELO/LN。见恢复节 | 客户端会带 gpid。官方是否直发 GO：UNKNOWN | Windows ORIGIN；Web HYPOTHESIS |
| 过期回大厅 | 失效 gpid：服务端改发普通 HELO，客户端清恢复并入厅 | 客户端若收到普通 HELO 会走 `Nb.HELO` 入厅。官方是否如此：UNKNOWN | Windows ORIGIN；Web HYPOTHESIS |

### 3.2 登录帧

| ID | 端 | 方向 | 状态 | 触发条件 | 原始示例 | 字段 | 下一状态 | 失败响应 | 来源 | 级别 |
|---|---|---|---|---|---|---|---|---|---|---|
| L-W1 | Windows | C→S | AwaitHelo | 注册 ID 普通登录 | `<HELO name="IDXXXXXXXX-XXXXXXXX" sx="M" tid="w0" />` | 19 字符 ID | 等 HELO | — | 抓包脱敏；`Connected` L56–57 | ORIGIN |
| L-W2 | Windows | S→C | AwaitHelo | 官方接受 | HELO 含 `uname,PF4,PF3,expire,expiredays,opt`，常见 `ratingscale`/`rr` | 皆字符串。本批抓包无 `auth` | AwaitLobby | `closing` 拒绝 | 抓包入站 HELO 键列表 | ORIGIN |
| L-W3 | Windows | C→S | 收到带 auth 的 HELO | `attributes.count("auth")` | `<AUTH val="{AuthenticationResponse(auth)}"/>` 然后 `<PXR V="{月间类别}"/>` | `val` 字符串。17 字节 `dddddddd-hhhhhhhh` 走表变换，否则原样回传 | 无 AUTH 成功回执等待 | 非法 token 本地 Fail | `Apply` L738–742；`AuthenticationResponse` L199–217 | ORIGIN 静态。抓包未出现 |
| L-W4 | Windows | C→S | 收到无 auth 的 HELO | 官方分支 | 只发 `<PXR V="{preferred_monthly_profile}"/>` | `V` 大写，十进制类别 | 等 LN | — | 抓包 seq：HELO 后即 PXR V；`RequestOfficialProfile` L186–189 | ORIGIN |
| L-W5 | Windows | S→C | AwaitLobby | 大厅计数 | `<LN n="…" j="…" g="…" />` | 压缩计数或重建期望 | Lobby | 缺向量时重建清零 | 抓包；`Apply` L770–774 | ORIGIN |
| L-W6 | Windows | S→C | 登录失败 | 官方 ERR | `<ERR code="1003"/>` 等 | `code` 数字；可选 `text` | 拒绝会话 | 见 `FormatServerError` | `network_protocol_wire.cpp` L268–311；`Apply` L204–222 | ORIGIN 静态表。抓包无 ERR |
| L-W7 | Windows | C→S | 自建 | HELO 后必须 CAPS | `<CAPS version="1" token="…" sx="M" …/>` | 平台专用 | SESSION | 版本不符抛错 | `Apply` L744–760；`Platform.Authenticate` L218 | CURRENT |
| L-B1 | Web | C→S | 点 idcont / OK | 本地已存合法 ID | `{"tag":"HELO","name":"<ID>","sx":"M"}` | ID 正则见上 | 等 HELO | 本地格式失败不连接 | `1141.js` L91、L203 | ORIGIN |
| L-B2 | Web | S→C | 入站 HELO | 无 closing/nintei/观战 | 读 `uname` 等后 `Z.Rd` | `uname` 经 decodeURIComponent | 大厅 UI | `nintei` 弹认定；`?Ldddd` 发 LOBBY；`?Cdddddddd` 发 CS + `PXR V=-1` | `1141.js` L312 | ORIGIN 客户端 |
| L-B3 | Web | C→S | HELO 且 URL `?L[1-9][0-9]{3}` | 进入个室 | `{"tag":"LOBBY","id":"1234"}` | `id` 为捕获的四位 | 个室 | 当前服务器不处理 LOBBY | `1141.js` L312 | ORIGIN 出站。官方 LOBBY 应答 UNKNOWN |
| L-B4 | Web | — | 注册按钮 | 游戏连接之外 | `GET https://b.mjv.jp/regid?q=1&uname=` 然后 `regid?uname=` | HTTP，非游戏帧。成功 `res=1012` 写本地 ID | 回到登录 UI | `res!=0` 走 `Nb.ERR` | `1141.js` L202–203 | ORIGIN |
| L-B5 | Web | — | 大会报名 | 游戏连接之外 | `https://b.mjv.jp/csreg?lobby=&uname=` | HTTP | 成功 1027 后重登 | — | `1141.js` L250 | ORIGIN |
| L-C1 | 两端 | S→C | 自建 HELO 后未 CAPS | 再发业务帧 | — | — | 断开 | `Authentication required` / ERR 400 | `Platform.Receive` L205 | CURRENT |
| L-C2 | 两端 | — | 自建重复登录 | 同账号第二连接 | — | — | 拒绝 | `该账号已在其他窗口登录` | `Authenticate` L248 | CURRENT。不是官方 1004/2001 |

Windows 官方注册/发证：重建端无官方注册 UI；错误表有 `1012` 注册完成、`1005` 已注册、`1007` 注册失败。发放是否走游戏连接：UNKNOWN。

---

## 4. 资料

| ID | 端 | 方向 | 状态 | 触发条件 | 原始示例 | 字段 | 下一状态 | 失败响应 | 来源 | 级别 |
|---|---|---|---|---|---|---|---|---|---|---|
| P-W1 | Windows | C→S | 刚接受官方 HELO | 登录初始化 | `<PXR V="9" />` 等 | `V` 大写十进制。个室样本见 `V="-1"` | 等 RANKING/LN | — | 抓包；`RequestOfficialProfile` | ORIGIN |
| P-W2 | Windows | C→S | Lobby 或 Matching | 心跳 | `<Z />` 后 `<PXR v="9" />` | `v` 小写 | 不变 | — | 抓包；`OfficialProfilePoll` L192–193；`network_client.cpp` L1039–1041 | ORIGIN |
| P-W3 | Windows | S→C | 已请求月间 | PXR 之后 | `<RANKING v2="1,0,0,0,66.8,,0,…" />` | 15 或 21 项逗号列表 | 不变 | 长度不符则重建丢弃月间 | 抓包；`ReadOfficialMonthly` L112–132 | ORIGIN |
| P-W4 | Windows | S→C | 登录 HELO | 全期间资料 | `PF4`/`PF3` 14 段左右列表 | 段级、积分、Rate、得点、名次次数等 | 入厅时填资料 | 字段不足则空资料 | 抓包；`ReadOfficialLifetime` L99–109 | ORIGIN |
| P-W5 | Windows | S→C | 终局前后 | 段位场常见 | `<PROF lobby="0" type="81" add="…" />` | `add` 11 分量；`lobby=0` 不做本地累加 | 可仍在结算 | — | 抓包；OFFICIAL-PROTOCOL 资料节 | ORIGIN |
| P-W6 | Windows | C→S | 切厅后 | 普通会场 | 切厅成功后再 `PXR V` | 段位用偏好类别，否则 `-1` | — | — | `Apply` L227–230 | ORIGIN 重建路径，与个室抓包 `PXR V=-1` 相符 |
| P-B1 | Web | C→S | 月间类别变化 | `Rc.le` | `<PXR V="…"/>` 原文 | 与 Windows 同样大写 V | 等 RANKING | — | `1141.js` L268 | ORIGIN |
| P-B2 | Web | C→S | 心跳且 `Yb.Fb` 真 | 定时器 | `<PXR v="…"/>` 原文 | 小写 v | 不变 | — | `1141.js` L92 | ORIGIN |
| P-B3 | Web | S→C | 入站 RANKING | 非 rankingcs | `Rc.le` 读 `v2` 15/21 项 | JSON 字段 `v2` | 不变 | — | `1141.js` L312 `RANKING` | ORIGIN 客户端。官方 Web 是否同样回 RANKING：UNKNOWN |
| P-B4 | Web | S→C | 入站 HELO | `Z.Rd` | 读 PF4/PF3/expire/expiredays/opt 及雀庄 PF6xx | 字符串 | 大厅 | — | `1141.js` L219 | ORIGIN 客户端 |
| P-C1 | 两端 | C→S | 自建已登录 | 客户端若发 PXR | 当前 `Command` 不识别 PXR | — | 无桌则抛 `No active table` | ERR 400 断开 | `Platform.Commands.cs` L111；`Platform.Receive` 无 PXR 分支 | CURRENT |
| P-C2 | Windows | S→C | 自建 origin 大厅 | 登录后 | `PROFILE` + `CHAT lobby/epoch` + 十进制 `LN` | 非官方压缩 LN，非 PF 字段 | Lobby | — | `Platform.Profile` L334–358；`OriginSnapshot` L91–99 | CURRENT |
| P-B5 | Web | S→C | 自建 | lan.js 见 PROFILE | 直接丢弃，不转给 1141 | — | — | — | `lan.js` L110–112 | CURRENT |

资料查询是否依赖游戏连接以外入口：Windows 月间/全期间走游戏连接 HELO+PXR（ORIGIN）。Web 同样在游戏连接上消费 HELO/PXR/RANKING（ORIGIN 客户端）；注册与大会报名走 HTTP（ORIGIN）。Windows 官方是否另有 HTTP 资料口：UNKNOWN。

---

## 5. 预约

| ID | 端 | 方向 | 状态 | 触发条件 | 原始示例 | 字段 | 下一状态 | 失败响应 | 来源 | 级别 |
|---|---|---|---|---|---|---|---|---|---|---|
| J-W1 | Windows | C→S | Lobby | 选择桌型 | `<JOIN t="0,81" />` | `t`=`大厅号,type` 十进制。段位大厅号 `0` | Matching | 本地未确认大厅则不发 | 抓包；`SubmitOriginLobby` L410–423 | ORIGIN |
| J-W2 | Windows | C→S | Lobby | 连续点不同桌型 | 先 `<JOIN t="0,89" />` 再 `<JOIN t="0,81" />` | 可多 type | Matching | — | `一般 三食断赤速` seq 13–14 | ORIGIN |
| J-W3 | Windows | C→S | 个室已确认 | 预约 | `<JOIN t="4409,17" />` | 大厅号为个室号 | Matching | — | 个室抓包 seq 14 | ORIGIN |
| J-W4 | Windows | S→C | Matching | 官方续票 | `<REJOIN t="…" />` 后客户端回 `<JOIN t="同一 t" />` | `t` 可含非数字后缀 | 保持 Matching 或转恢复 | 非法 t 本地 Fail | 个室短样本 seq 4–5；`Apply` L559–587 | ORIGIN |
| J-W5 | Windows | S→C | Matching | 成桌 | `<GO type="81" lobby="0" gpid="…" />` | 官方 GO 含 type/lobby，段位/个室样本带 gpid；试打样本无 gpid | 回 GOK | — | 抓包 | ORIGIN |
| J-W6 | Windows | — | 预约中 | 官方是否回专用排队确认 | 抓包 JOIN 后直接等到 GO 或继续心跳 | 无 QUEUED/RESERVATIONS | — | 拒绝帧 UNKNOWN | 抓包 | ORIGIN 未见确认帧；拒绝形态 UNKNOWN |
| J-B1 | Web | C→S | 大厅 UI 选桌 | `h()` | `{"tag":"JOIN","t":"<S.B>,<type>"}` | JSON。`S.B` 为当前大厅号 | 本地记预约 | 无资格则按钮禁用 | `1141.js` L216 `h()` | ORIGIN |
| J-B2 | Web | S→C | 预约后 | REJOIN | 回 `{"tag":"JOIN","t":f.t}` | 原样回送 | — | — | `1141.js` L313 `Nb.REJOIN` | ORIGIN |
| J-B3 | Web | C→S | 自建 | lan.js 见 JOIN.t | 改写成练习队列 `0,101/103…` | 丢掉原大厅号与完整 type | 好友/练习 | — | `lan.js` L71–74、L79–81 | CURRENT |
| J-C1 | Windows | C→S | 自建 origin | JOIN 带 lobby/epoch/rid | `<JOIN t="0,81" lobby="L0000" epoch="1" rid="1" />` | 平台附加字段 | 等 RESERVATIONS | `STALE_LOBBY`/`ACCOUNT_REQUIRED`/`INELIGIBLE`/`UNSUPPORTED_TYPE` | `OriginCommand` L153–178；`ReservationRejection` L61–88 | CURRENT |
| J-C2 | 两端 | — | 自建 L0000 | 游客预约 | — | 游客无账户 | 留厅 | `ACCOUNT_REQUIRED` | `ReservationRejection` L76 | CURRENT。官方游客资格 UNKNOWN |

---

## 6. 取消

| ID | 端 | 方向 | 状态 | 触发条件 | 原始示例 | 字段 | 下一状态 | 失败响应 | 来源 | 级别 |
|---|---|---|---|---|---|---|---|---|---|---|
| X-W1 | Windows | C→S | Matching | 用户取消 | `<JOIN />` | 无 `t` | 本地先回 Lobby | 官方是否确认、是否撤全部票：抓包无 `<JOIN />` | `SubmitOriginLobby` L425–428 | ORIGIN 出站（重建）。官方应答 UNKNOWN |
| X-W2 | Windows | C→S | 自建 origin | 取消 | `<JOIN lobby="…" epoch="…" rid="…" />` | 无 t 表示撤全部 | Cancelling 等 RESERVATIONS | 重复取消 CURRENT 为空操作 | `OriginCommand` L155–157 | CURRENT |
| X-B1 | Web | C→S | 已预约 | 再点取消/`c19` | `{"tag":"JOIN"}` | 无 `t` | 本地清按钮状态 | 官方应答 UNKNOWN | `1141.js` L216 `Yb.S({tag:"JOIN"})` | ORIGIN 出站 |
| X-B2 | Web | C→S | 自建 | lan.js 转发无 t 的 JOIN | `post('JOIN')` | 无平台 rid | 当前非 origin 路径：`Queued=false` | origin 路径缺 rid 会抛错 | `lan.js` L76–77；`Platform.Commands` L80 | CURRENT |
| X-C1 | 两端 | — | 官方取消后人数 | LN 是否立即刷新 | 抓包无取消样本 | — | UNKNOWN | UNKNOWN | — | UNKNOWN |

---

## 7. 开局

| ID | 端 | 方向 | 状态 | 触发条件 | 原始示例 | 字段 | 下一状态 | 失败响应 | 来源 | 级别 |
|---|---|---|---|---|---|---|---|---|---|---|
| S-W1 | Windows | S→C | Matching 或恢复 AwaitHelo | 成桌或有效 gpid | `<GO type="17" lobby="4409" gpid="…" />` | `type`/`lobby` 十进制字符串；`gpid` 可选 | 回 GOK | 特殊三麻 `type&0x810==0x810` 重建官方分支丢弃 | 抓包；`Apply` L593–704 | ORIGIN |
| S-W2 | Windows | C→S | 收到 GO | 互动局 | `<GOK />` | 无属性 | 等 UN/TAIKYOKU | — | 抓包 | ORIGIN |
| S-W3 | Windows | S→C | GO 后 | 座位 | `<UN n0="…" n1="…" n2="…" n3="…" dan="…" rate="…" sx="…" />` | 名字 `%` 编码；空名表示缺席 | 可早于 TAIKYOKU | — | 抓包 | ORIGIN |
| S-W4 | Windows | S→C | 开局 | 对局开始 | `<TAIKYOKU oya="2" log="…" />` | `oya` 本家视角 0–3；`log` 可选 | 等 NEXTREADY | — | 抓包 | ORIGIN |
| S-W5 | Windows | C→S | 首次 TAIKYOKU | 入场确认 | `<NEXTREADY />` | 无属性 | 等 INIT | — | 抓包 seq 19；`Apply` L705–707 | ORIGIN |
| S-W6 | Windows | S→C | NEXTREADY 后 | 第一局 | `<INIT seed="…" ten="…" oya="…" hai="…" />` | `hai` 为本家 13 张实体；`ten` 百点；三麻可见 `ten` 含 0 | Game | — | 抓包 | ORIGIN |
| S-B1 | Web | S→C | 入站 GO | 非牌谱 | 存 `gpid`，`U.a=1`，发 `{"tag":"GOK"}` | JSON GO 字段 `type`/`lobby`/`gpid`/`csrule`/`kansen` | 对局 | — | `1141.js` L313–314 `Nb.GO` | ORIGIN 客户端 |
| S-B2 | Web | C→S | TAIKYOKU 弹窗 OK | `U.a==1` | `{"tag":"NEXTREADY"}` | JSON | 等 INIT | — | `1141.js` L90 `R.c6` | ORIGIN |
| S-B3 | Web | S→C | UN/TAIKYOKU/INIT | 1141 处理器 | 与 Windows 同标签；座位由 `Qb` 旋转 | 入站须为 JSON 对象 | 对局 | 非 JSON 入站被吞 | `1141.js` L93 `JSON.parse`；L89 `Qb`；L295–297 | ORIGIN 客户端。官方 Web 开局帧序 UNKNOWN |
| S-C1 | 两端 | S→C | 自建开桌 | `Identity` | GO 带 `table`/`ranked`/`exit`，origin 再加 `lobby`/`reservation`；且 CURRENT 先 UN 语义在 Identity 里对非 VGO 只发 GO | 官方样本顺序是 GO→GOK→UN→TAIKYOKU | 等 GOK | — | `Platform.Tables.Identity` L75–88；抓包顺序 | CURRENT 与 ORIGIN 顺序不同 |
| S-C2 | 两端 | S→C | 自建对局投影 | 摸打等 | 仍投影 T/D/N/INIT 等；INIT 用单 `hai` | 另加内部 `window`（VGO 路径） | — | — | `Wire.Project` L129–178 | CURRENT |
| S-B4 | Web | S→C | 自建 | lan.js 白名单 | 只把 GO/UN/TAIKYOKU/… 转给 1141 | LN/PXR/RANKING 被丢 | — | — | `lan.js` L183–187 | CURRENT |

官方开局失败（人数不足一直等待、中途 GO 失败）的线上帧：UNKNOWN。

---

## 8. 打牌

| ID | 端 | 方向 | 状态 | 触发条件 | 原始示例 | 字段 | 下一状态 | 失败响应 | 来源 | 级别 |
|---|---|---|---|---|---|---|---|---|---|---|
| M-W1 | Windows | S→C | Game | 摸牌 | 本家 `<T90 t="48"/>`；他家仅 `<U/>` `<V/>` `<W/>` | 标签含座位字母+可选实体；`t` 可选动作掩码 | 等动作 | — | 抓包；OFFICIAL-PROTOCOL | ORIGIN |
| M-W2 | Windows | C→S | 本家舍牌 | 选牌 | `<D p="33" />` | `p` 实体 0–135 | 等回执 | — | 抓包 | ORIGIN |
| M-W3 | Windows | S→C | 舍牌回执 | 本家 | 大写 `<D18/>`；他家摸切可小写 `<e63 t="1"/>` | 可带 `t` | 继续 | — | 抓包；`Wire.Project` 注释 L157–158 | ORIGIN |
| M-W4 | Windows | C→S | 立直 | 两步 | `<REACH hai="55" />` 再 `<D p="同一实体" />` | `hai` 实体 | 等 REACH step1/2 | — | 抓包出站 REACH；`online_actions.cpp` L157 | ORIGIN |
| M-W5 | Windows | S→C | 立直 | 宣言/成立 | `<REACH who="0" step="1"/>` 然后 `<REACH who="0" ten="…" step="2"/>` | `ten` 可选百点列表 | 继续 | — | 抓包 | ORIGIN |
| M-W6 | Windows | C→S | 鸣牌/跳过 | 提示窗 | `<N type="1" hai0="…" hai1="…"/>` / `<N type="10"/>` / `<N />` | type 1–7,9,10；跳过无属性 | 等 N 事件 | — | 抓包 `<N />`、`<N type="10"/>`；`online_actions.cpp` | ORIGIN |
| M-W7 | Windows | S→C | 副露/宝牌/振听 | 局中 | `<N who="…" m="…"/>` `<DORA hai="…"/>` `<FURITEN show="0|1"/>` | `m` 16 位编码 | 继续 | — | 抓包；OFFICIAL-PROTOCOL | ORIGIN |
| M-W8 | Windows | S→C | 局末 | 和/流局 | `<AGARI …/>` `<RYUUKYOKU …/>` | `sc` 百点对；可有 `owari` | 可 NEXTREADY 或终局 | — | 抓包 | ORIGIN |
| M-W9 | Windows | C→S | 局间 | 确认 | `<NEXTREADY />` | 无属性 | 等下一 INIT | — | 抓包 | ORIGIN |
| M-B1 | Web | C→S | 本家舍牌 | `R.c21` | `{"tag":"D","p":<实体>}` | JSON 数值 `p` | 本地先动画 | — | `1141.js` L299 `c21` | ORIGIN |
| M-B2 | Web | S→C | 入站大写 D | `U.a==1` | 对局中丢弃入站 `tag=="D"` | 本家回执被本地动画替代 | — | — | `1141.js` L93 `1==U.a&&"D"==c.tag` | ORIGIN |
| M-B3 | Web | C→S | 立直 | 提示位 32 | 先 `{"tag":"REACH"}`（样本处理器无 hai），再选牌发 D | 与 Windows `REACH hai` 不同 | 等 step | — | `1141.js` L157 `k[2]={tag:"REACH"}` | ORIGIN 客户端。官方是否要求 hai：UNKNOWN |
| M-B4 | Web | C→S | 鸣牌 | 按钮 | `{"tag":"N","type":…,"hai0":…,"hai1":…}` 或仅 `{"tag":"N"}` | type 数值 | — | — | `1141.js` L157–160、L293 | ORIGIN |
| M-B5 | Web | C→S | 自摸/荣和自动 | `t` 位 | 自摸可自动 `N type=7`；荣和延时 `N type=6` | — | — | — | `1141.js` L298–300 | ORIGIN |
| M-C1 | 两端 | C→S | 自建 Game | D/N/REACH | 与原版标签相同；REACH 可无 hai 或带 hai | 非法动作 ERR 400 断开 | — | `Platform.Commands` L133–163 | CURRENT |
| M-C2 | 两端 | S→C | 自建 | 有动作窗 | 可能发 `CLOCK` | 官方协议不下发 CLOCK | — | `Platform.Tables.Clock` L248–253 | CURRENT。官方无此帧：ORIGIN（OFFICIAL-PROTOCOL） |
| M-B6 | Web | S→C | 自建 | lan.js | CLOCK/Z 丢弃；对局标签转发 | 入站已是 JSON | — | `lan.js` L110–112、L183–187 | CURRENT |

官方非法动作、超时自动切牌的服务端帧：Windows 客户端有本地超时出牌（ORIGIN 静态）；服务端是否另发通知 UNKNOWN。

---

## 9. 恢复

| ID | 端 | 方向 | 状态 | 触发条件 | 原始示例 | 字段 | 下一状态 | 失败响应 | 来源 | 级别 |
|---|---|---|---|---|---|---|---|---|---|---|
| R-W1 | Windows | C→S | 新 TCP | 本地有 gpid | `<Z />` + `<HELO name="…" gpid="…" sx="M" tid="w0" />` | `gpid` 字符串 | AwaitHelo，期望 GO | — | 个室完整重连 seq 36–37 | ORIGIN |
| R-W2 | Windows | S→C | 有效 gpid | 对局仍在 | 直接 `<GO type="…" lobby="…" gpid="…" />`，无普通 HELO/LN | 同开局 GO | GOK | — | 同上 seq 38；`Apply` L625–626 允许 AwaitHelo 收 GO | ORIGIN |
| R-W3 | Windows | S→C | GOK 后 | 恢复 | `<UN …/>` `<SAIKAI ba="…" oya="…" sc="…"/>` `<REINIT …/>` | SAIKAI 的 `ba`/`sc` 可选（短样本仅 `oya`） | 等 REINIT；客户端不发 NEXTREADY/REINIT | — | 抓包；`official_capture_check.cpp` 断言 SAIKAI 不回 REINIT | ORIGIN |
| R-W4 | Windows | S→C | 已在局内 | 进程重拉但套接字观察点所见 | 有样本在重连观察窗首帧即为 `<REINIT …/>`，未见 GO/SAIKAI | REINIT 含 hai/kawa/m | Game | — | `上级 三食断赤` seq 30；`上级 食断赤` seq 397 | ORIGIN。是否省略了未捕获的 GO：该窗未见出站 HELO |
| R-W5 | Windows | S→C | 失效 gpid | 对局已不在 | 普通 `<HELO uname=… PF…/>` 然后 LN | 同普通登录 | 清 gpid，入厅 | — | 个室完整重连 seq 4–5 | ORIGIN |
| R-W6 | Windows | S→C | 恢复后 | 他家离线 | `<BYE who="3"/>` | `who` 座位 | 继续 | — | 个室完整重连 seq 49、51 | ORIGIN |
| R-W7 | Windows | C→S | 恢复后再开 | 出牌 | `<D p="131"/>` | 同普通打牌 | Game | — | 同上 seq 46 | ORIGIN |
| R-B1 | Web | C→S | 刷新/重登 | 本地仍有 gpid | HELO JSON 含 `gpid`，随即删本地项 | JSON 字段 | 等服务端 | — | `1141.js` L91 | ORIGIN 出站 |
| R-B2 | Web | S→C | GO 带 gpid | 写回本地 | `E[C.Tb]=f.gpid` | — | 发 GOK | — | `1141.js` L313 | ORIGIN 客户端 |
| R-B3 | Web | S→C | 恢复序列 | 1141 有 SAIKAI/REINIT 处理器 | 处理器存在不等于官方帧序 | — | — | — | `1141.js` L296、L304–305 | ORIGIN 客户端能力。官方 Web 顺序 UNKNOWN |
| R-B4 | Web | — | 文档所述 GO→UN→SAIKAI→REINIT | 本地好友映射说明 | — | — | — | — | `DESKTOP4K.md` L56、L58 写明不推断官方帧序 | HYPOTHESIS，不得当黄金样本 |
| R-C1 | 两端 | C→S | 自建 | 恢复入口是 CAPS `resume=1` 或 RESUME token | 不使用 gpid | 平台 token | SESSION seated=1 后 Restore | RESUMEREJECTED | `Platform.AttachSession` L275–309；`ResumePlatformSession` L258–272 | CURRENT |
| R-C2 | 两端 | S→C | 自建已入桌恢复 | Restore | GO（Identity）→ UN → SAIKAI → REINIT → 可选尾帧 | 无官方 gpid | 继续 | 跨模式恢复拒绝 | `Platform.Tables.Restore` L255–301 | CURRENT |
| R-C3 | Windows | C→S | 自建 | 重连发 RESUME | `<RESUME token="…" presentation="0"/>` | 平台 | — | — | `network_client.cpp` L766–770 | CURRENT |

跨账号 gpid、过期时长、官方拒绝恢复时的 ERR：UNKNOWN。

---

## 10. 返厅

| ID | 端 | 方向 | 状态 | 触发条件 | 原始示例 | 字段 | 下一状态 | 失败响应 | 来源 | 级别 |
|---|---|---|---|---|---|---|---|---|---|---|
| T-W1 | Windows | S→C | 终局 | 段位场样本 | `<PROF …/>` 再 `<AGARI … owari="…"/>` | `owari` 8 或 16 项 | MatchComplete；原版关套接字 | — | 抓包；`network_client.cpp` L875–879 | ORIGIN |
| T-W2 | Windows | C→S | 终局后新 TCP | 用户 END / 重建 return | `<Z />` + 无 gpid 的 `<HELO …/>` | 同普通登录 | AwaitHelo | — | 抓包终局后 HELO；`network_client.cpp` L1050–1056 | ORIGIN |
| T-W3 | Windows | S→C / C→S | 返厅登录 | 普通 HELO 后 | HELO → `PXR V` → LN → RANKING | 同登录 | Lobby | — | 抓包 seq 467–471 | ORIGIN |
| T-W4 | Windows | C→S | 试打中途退出 | GO 无 gpid | `<BYE />` 再无 gpid `<HELO …/>` 同套接字 | BYE 无 who | AwaitReturn，忽略在途牌局帧直到 HELO | — | 试打没终局 seq 602–606；`ExitGame` L827–840 | ORIGIN |
| T-W5 | Windows | S→C | 试打退出后 | 服务端 | 普通 HELO，不是 GO | — | 再 PXR/LN | — | 同上 | ORIGIN |
| T-B1 | Web | S→C | 结算带 owari | 1141 | 追加本地 OWARI 并 `Yb.Z()` 关游戏连接 | 入站须含 `owari` | 连接关闭 | — | `1141.js` L292 `f(a)`；DESKTOP4K L51 | ORIGIN 客户端 |
| T-B2 | Web | C→S | 主动离开 | `Yb.Bf` | `<BYE/>` 原文 | 无 who | 关连接或回 UI | — | `1141.js` L93 `Bf` | ORIGIN 出站。官方对局中 BYE 的服务端反应 UNKNOWN |
| T-B3 | Web | — | 终局后再入 | 需重新 HELO | 无 Web 抓包 | — | UNKNOWN | UNKNOWN | — | UNKNOWN |
| T-C1 | 两端 | C→S | 自建终局 | BYE | 仅当 `Match.IsComplete` | 否则抛错断开 | origin 则 `Lobby()` 发 CHAT/LN | `Match is not complete` | `Platform.Commands` L101–108 | CURRENT |
| T-C2 | Web | S→C | 自建 TABLEEND | lan.js | `location.reload()` | 平台帧 | 刷新页 | — | `lan.js` L167–169 | CURRENT |
| T-W6 | Windows | C→S | 自建 origin 终局 return | `<BYE />` | 等 CHAT 确认返厅 | AwaitReturn | — | `SubmitLobby` return L531–535 | CURRENT |

---

## 11. 名字转义、大小写、gpid

| 项 | 观察 | 来源 | 级别 |
|---|---|---|---|
| Windows 出站属性 | `Escape`：`& " < >` | `network_protocol_internal.hpp` L26–35；`Connected` L56–57 | CURRENT 重建，与 XML 惯例一致 |
| Windows 入站官方 HELO | 不解析实体，取引号内原值 | `ParseNetworkMessage` L144–145 | ORIGIN 注释指向原版 |
| Windows 入站 uname/聊天 | `%HH` 解码，`+` 保持 | `DecodeNetworkText` L113–124；`Apply` L726 | ORIGIN |
| Windows 标签大小写 | 标签大小写敏感；PXR 的 `V`/`v` 不同义 | 抓包与 `RequestOfficialProfile` / `OfficialProfilePoll` | ORIGIN |
| Web 出站 | JSON 字符串，不走 XML 实体；PXR/Z/BYE 为原文 XML | `1141.js` L92–93 | ORIGIN |
| Web 入站名字 | `decodeURIComponent(uname)` 与 `n0..n3` | `1141.js` L219、L295 | ORIGIN |
| 当前服务 UN 名字 | `Uri.EscapeDataString` | `Platform.Tables.SendPlayers` L61 | CURRENT |
| 当前服务 ID | `NormalizeId` 转小写；允许 `_`；长度 3–32；拒绝 `noname` | `State.cs` L19–24 | CURRENT。与官方 `ID…-…` 形态不同 |
| gpid 不是账户证明 | 计划已决定；本表只记录它是再开标识 | REGRESSION_PLAN §2 | 决策，不是官方新证据 |

---

## 12. 当前实现与官方差异（CURRENT，供下游，不当黄金样本）

1. 登录：官方 HELO 资料应答 vs 平台 `TENHOU-PLATFORM` + CAPS + SESSION。
2. 无 AUTH/PXR/gpid 处理；PXR 在已登录无桌时会变成 `No active table`。
3. 大厅：官方压缩 LN + 无 RESERVATIONS；自建十进制 LN + RESERVATIONS + epoch/rid。
4. 开局：官方 GO→GOK→UN→TAIKYOKU→NEXTREADY→INIT；自建 Identity 先发 GO（带 table 等），UN 在 GOK 之后的 intro。
5. 恢复：官方 gpid；自建 resume_token / CAPS resume。
6. Web：1141 要 JSON 入站和原文 Z/PXR/BYE；`lan.js` 伪造握手、吞 PXR/BYE、改写 JOIN。
7. 自建错误是 ERR 400 + 文本并断开；官方是数字 ERR，部分非致命。

---

## 13. UNKNOWN 与下游阻塞

阻塞判定：该项不定则对应任务无法按原版契约验收。可先做本地兼容、但必须保留缺口的，标为不阻塞并写明。

| 未知项 | 阻塞 A01 | 阻塞 Q03 | 阻塞 L01 | 阻塞 W01 | 说明 |
|---|---|---|---|---|---|
| 官方 HELO 何时带 `auth`、AUTH 成功/失败应答 | 是 | 否 | 否 | 否 | 抓包全无 auth。A01 不能把“永不 AUTH”写成官方事实 |
| 官方无效 ID / 重复登录的线上 ERR 原文 | 是 | 否 | 部分 | 部分 | 仅有客户端错误表 |
| 官方游客登录应答与段位预约资格 | 是 | 是 | 是 | 是 | 无 NoName 抓包 |
| Windows 官方 ID 发放是否另有入口 | 是 | 否 | 否 | 否 | Web HTTP 入口已 ORIGIN |
| 官方取消 `<JOIN/>` 后的确认与人数 | 否 | 是 | 是 | 是 | 仅有客户端出站 |
| 官方预约拒绝帧 | 否 | 是 | 是 | 是 | 抓包只有成功 GO |
| 官方非 L0000 / 错误桌型拒绝 | 否 | 是 | 是 | 否 | Q03 要明确拒绝 |
| Web 官方游戏入站 JSON 字段全集与 HELO 载荷 | 是 | 否 | 否 | 是 | 无 Web 抓包 |
| Web 官方是否发送/要求 AUTH | 是 | 否 | 否 | 是 | 客户端不发送 |
| Web 官方恢复帧序 | 否 | 否 | 否 | 是 | 不得套用 Windows 抓包 |
| Web 官方终局后再入顺序 | 否 | 否 | 否 | 是 | 无抓包 |
| Web 官方对 `<BYE/>` `<PXR …/>` 原文的服务端处理 | 否 | 否 | 否 | 是 | W01 要原文到达处理器 |
| 官方 Web `LOBBY id` 应答 | 否 | 部分 | 否 | 是 | 个室入口 |
| 局内无 GO 的 REINIT 是否完整恢复入口 | 否 | 否 | 部分 | 部分 | 有 Windows 样本，缺出站上下文 |
| 官方是否回心跳 Z | 否 | 否 | 否 | 否 | 抓包只见出站 Z |

不阻塞但必须保留的缺口：大会 CS 全流程、观战、官方牌谱浏览、特殊三麻 `0x810`、Windows 注册 UI。

---

## 14. 场景覆盖

| 场景 | Windows | Web |
|---|---|---|
| 连接 | 已记录 ORIGIN + CURRENT | 已记录 ORIGIN 客户端 + CURRENT；官方入站载荷 UNKNOWN |
| 游客 | 出站 ORIGIN；官方应答 UNKNOWN | 出站 ORIGIN；官方应答 UNKNOWN |
| 注册与登录 | 注册 ID 普通登录 ORIGIN；AUTH/无效/重复/游客应答 UNKNOWN 或仅静态表 | 出站与 HTTP 注册 ORIGIN；官方登录应答 UNKNOWN |
| 资料 | ORIGIN 抓包 + 客户端 | 客户端 ORIGIN；官方回帧 UNKNOWN |
| 预约 | ORIGIN 抓包 | 出站 ORIGIN；官方确认 UNKNOWN |
| 取消 | 出站 ORIGIN；应答 UNKNOWN | 出站 ORIGIN；应答 UNKNOWN |
| 开局 | ORIGIN 抓包 | 客户端 ORIGIN；官方帧序 UNKNOWN |
| 打牌 | ORIGIN 抓包 | 客户端 ORIGIN；官方回执细节 UNKNOWN |
| 恢复 | ORIGIN 抓包（有效/失效 gpid、SAIKAI/REINIT） | 出站 gpid ORIGIN；官方顺序 UNKNOWN |
| 返厅 | ORIGIN 抓包（终局重登、试打 BYE+HELO） | 客户端关连接 ORIGIN；再入 UNKNOWN |

身份子场景见 §3.1。当前服务器行为均单列 CURRENT。
