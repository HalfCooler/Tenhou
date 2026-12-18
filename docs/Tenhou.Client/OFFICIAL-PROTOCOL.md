# 天凤 Windows 官方连接协议

本文记录 `Tenhou.Client` 的官方连接分支，涵盖登录、资料、切厅、预约、在线三／四人立直、再开和终局。原版行为基准为仓库中的 Windows `130/0005`，`Tenhou.Client.Origin/tenhou/tenhou.exe` 的 SHA-256 为 `96164cdb63e043541c27572a22b895072a8f9a0a0ee97d877a3cb340e327ffe6`。重建端以 `bd71c76` 为核对基线。[原版采集与样本](ORIGIN.md) · [自建服务协议](../Tenhou.Server/PROTOCOL.md)

下文用 `C → S` 表示客户端发送，`S → C` 表示服务端发送。标签示例省略末尾的 `00` 字节，`{…}` 表示字段占位。涉及原版与重建端差异的地方按各自行为注明。

## 传输与登录

- 欢迎页的官方选项连接 `b.tenhou.net:10080`，使用明文 TCP。Windows 原版反汇编中可定位主机名 `b.tenhou.net` 和端口 `0x2760`。两端用单个 NUL 字节 `00` 分帧，TCP 可将一帧拆成多次到达，也可一次送达多帧。原版出站发送点会把 NUL 计入发送长度。[官方入口](../../Tenhou.Client/src/application.cpp#L594) · [原版主机](../../Tenhou.Client.Origin/tenhou/tenhou.exe.txt#L163637) · [原版端口](../../Tenhou.Client.Origin/tenhou/tenhou.exe.txt#L37048) · [分帧观察点](ORIGIN.md#观察点和证据范围)
- 一帧为单个带属性的类 XML 标签，可用 `/>` 或 `>` 结束。重建端跳过空帧，单帧内容上限为 64 KiB，并校验 UTF-8、属性和标签边界。官方 `HELO` 的属性按引号内原值读取，包括裸 `&`，其他帧走实体解码。用户名、聊天和认证书等字段按各自调用点做 `%HH` 解码，`+` 保留原字符。[报文解析与分帧](../../Tenhou.Client/src/network_protocol_wire.cpp#L128)
- TCP 连接成功后，`C → S` 先发 `<Z />`，再发 `<HELO name="{id}" sx="{M 或 F}" tid="w0" />`。官方欢迎页接受 `NoName` 或 `ID` + 8 位字母数字 + `-` + 8 位字母数字。再开时在 `name` 与 `sx` 之间插入 `gpid="{id}"`。原版成功连接后设有 15 秒定时器，重建端默认也以 15 秒发送 `<Z />`，在大厅或预约中再紧跟 `<PXR v="{类别}" />`。[登录输入](../../Tenhou.Client/src/welcome_view_model.cpp#L80) · [原版连接通知](../../Tenhou.Client.Origin/tenhou/tenhou.exe.c#L62063) · [原版定时器](../../Tenhou.Client.Origin/tenhou/tenhou.exe.c#L19938) · [重建端发送](../../Tenhou.Client/src/network_client.cpp#L751) · [重建端定时器](../../Tenhou.Client/src/network_client.cpp#L917)

### 普通登录顺序

| 方向 | 报文 | 会话处理 |
| --- | --- | --- |
| `C → S` | `Z`，`HELO` | 进入 `AwaitHelo`。 |
| `S → C` | `HELO uname="…"`，可选 `auth`、`closing`、`nintei` 和资料字段 | 解码 `uname` 和 `nintei`，`closing` 非空时拒绝继续。接受普通 `HELO` 后进入 `AwaitLobby`。 |
| `C → S` | 可选 `<AUTH val="{响应}"/>`，随后 `<PXR V="{月间类别}" />` | 仅在入站 `HELO` 带 `auth` 时回 `AUTH`。重建端依次入队，无独立的 `AUTH` 成功回执等待阶段。 |
| `S → C` | `LN`，一般分支也接受带属性的 `CS` | `LN` 建立官方大厅及资料、计数。`CS` 可结束 `AwaitLobby`，官方大会页面需要额外的数据接入。 |

认证转换由原版 `FUN_004cb090` 和重建端 `AuthenticationResponse` 实现。`8 位十进制-8 位十六进制` 格式保留前缀和连字符。用前缀的第 3～8 个字符前置 `2` 组成十进制数，对 `60 - 前缀最后一个字符的 ASCII 值` 取余，所得下标从固定 12 项表取值，与十六进制后缀异或，再输出 8 位小写十六进制。符合重建端字符校验且不符合长度或连字符位置的令牌原样返回。现有归档的原始 `HELO` 样本没有 `auth`，此路径有原版静态证据。[原版 HELO 与 AUTH 分支](../../Tenhou.Client.Origin/tenhou/tenhou.exe.c#L63830) · [原版认证转换](../../Tenhou.Client.Origin/tenhou/tenhou.exe.c#L136929) · [重建端认证与常量表](../../Tenhou.Client/src/network_protocol_wire.cpp#L199) · [重建端登录状态机](../../Tenhou.Client/src/network_protocol.cpp#L552)

### 错误与超时

`S → C` 的 `<ERR code="{数字}" />` 由 `FormatServerError` 映射。重建端建立会话后，将 `0`、`1012`～`1014`、`1017`～`1020`、`1026`～`1028`、`2002`、`2003` 作为非致命通知。`AwaitHelo`／`AwaitLobby` 中的 `ERR`、未知代码或非空 `text` 按会话拒绝处理。入站无 `who` 的 `BYE` 表示服务端结束会话，带 `who` 的牌局 `BYE` 表示对应座位离线。[原版错误通知](../../Tenhou.Client.Origin/tenhou/tenhou.exe.c#L63966) · [重建端错误映射](../../Tenhou.Client/src/network_protocol_wire.cpp#L271) · [会话分支](../../Tenhou.Client/src/network_protocol.cpp#L65)

重建端默认握手／分帧／发送期限为 10 秒，已建立会话的接收空闲期限为 60 秒。已收到 `GO` 并进入 `AwaitRecovery` 时，恢复期限用空闲值。进行中且未完成的对局发生传输故障时，生产入口启用自动再连，重试间隔为 1、2、4、5 秒，之后维持 5 秒，整个重试窗口为 60 秒。大厅排队走 `origin_lobby`，通用 `matching_ms` 的超时分支在此模式下不启用。这些是重建端的策略。[默认配置](../../Tenhou.Client/src/network_client.hpp#L8) · [自动重试](../../Tenhou.Client/src/network_client.cpp#L521) · [超时分支](../../Tenhou.Client/src/network_client.cpp#L910)

## 大厅、资料与预约

| 方向 | 事项 | 报文与处理 |
| --- | --- | --- |
| `S → C` | 桌型人数 | `LN n="…" j="…" g="…"`，依次更新大厅人数、待配人数、对局计数。各向量按对应计数表位置写入。重建端对缺失或空的向量清零。 |
| `C → S` | 选择月间资料 | `<PXR V="{类别}" />`。`V` 大写用于登录初始化、切换类别或切厅后的重新请求，普通个室使用 `-1`。 |
| `C → S` | 周期轮询 | `<PXR v="{类别}" />`，`v` 小写。 |
| `S → C` | 月间资料 | `RANKING v2="…"`，兼容 `RANK v2="…"`。重建端把有效响应归入当前请求类别，要求已建立大厅且类别非负。 |
| `C → S` | 移动普通会场 | `<CHAT text="%2Flobby%20{十进制房号}" />`，如 `4409`，`0` 对应 `L0000`。 |
| `S → C` | 确认普通会场 | 带 `lobby` 的 `CHAT`。大厅已建立且牌局未开始时，重建端把合法房号规范化为 `L0000` 或 `Ldddd`，更新大厅并解除切换状态。普通 `CHAT` 可携带 `uname`、`text` 用于显示。 |
| `C → S` | 预约 | `<JOIN t="{房号},{type}" />`，例如段位场 `0,81`、个室 `4409,17`。重建端本地记录规则与预约，收到 `GO` 时取消预约。 |
| `C → S` | 取消预约 | `<JOIN />`，重建端取消已有预约并回到大厅。 |
| `S → C → S` | 续接票据 | 收到 `<REJOIN t="{票据}" />` 就回 `<JOIN t="{原票据}" />`。`t` 可包含非数字后缀，重建端按不透明票据回送。预约中保持匹配，其他允许阶段切到 `AwaitRecovery`。 |
| `C → S` | 请求移动至大会 | `<CS lobby="Cdddddddd" />`。原版静态证据和重建端发送路径均存在，下文列出大会后续覆盖范围。 |

`LN` 使用原版 `FUN_004c6630` 的压缩计数。`A`～`Z` 对应 0～25，`a`～`z` 对应 26～51，连续字母以 52 进位。`-` 标记负数，十进制数字串表示逗号个数，展开后空项为零。例如 `B2C` 展开为 `1,,2`，解析结果是 `[1, 0, 2]`。人数和桌数用不同的索引表，重建端的 `kSlots` 保存桌型到 `LN` 索引的对应关系。[原版计数解码](../../Tenhou.Client.Origin/tenhou/tenhou.exe.c#L132974) · [原版 LN 计数索引](../../Tenhou.Client.Origin/tenhou/tenhou.exe.txt#L69303) · [重建端解码](../../Tenhou.Client/src/network_protocol_wire.cpp#L224) · [桌型目录](../../Tenhou.Client/src/offline_lobby.cpp#L14)

`JOIN t` 的规则部分和 `GO type` 都用十进制传输。已确认的位包括 `0x02` 无赤、`0x04` 无食断、`0x08` 东南、`0x10` 三麻、`0x40` 速、`0x1000` 光。段位场的一般、上级、特上、凤凰按对应档次叠加 `0x00`、`0x80`、`0x20`、`0xA0`。`17` 是已采集的个室三食断赤东风战，`81` 是一般三食断赤速东风战，`137`、`153` 分别见于已采集的上级四麻、三麻东南战。雀庄试打的 `1024`（若东祝 0）与 `1552`（三若东祝 5）走各自已验证的预约入口。[原版规则号取值](../../Tenhou.Client.Origin/tenhou/tenhou.exe.txt#L104400) · [原版切厅](../../Tenhou.Client.Origin/tenhou/tenhou.exe.txt#L66559) · [原版 JOIN](../../Tenhou.Client.Origin/tenhou/tenhou.exe.txt#L103043) · [原版 REJOIN](../../Tenhou.Client.Origin/tenhou/tenhou.exe.c#L63808) · [重建端预约](../../Tenhou.Client/src/network_protocol_lobby.cpp#L393)

### 资料字段

| 来源 | 重建端读取的字段 |
| --- | --- |
| `HELO expire`、`expiredays`、`opt` | 会员有效期、剩余天数和光桌选项。非 `NoName` 被视为可使用段位场的账号，具体预约资格还由桌型条件判定。 |
| `HELO PF4`、`PF3` | 四麻／三麻全期间资料。依次读取段级、积分、Rate、累计得点、1 至 4 位次数、飞出、局数、和牌、放铳、副露和立直次数。段级对应的升级目标由客户端查表。 |
| `HELO PF601` 等雀庄资料 | 读取 `PF601/602/603/611/612/613/623/633`，配对 `PF01C/02C/03C/11C/12C/13C/23C/33C`。记录开头为累计祝仪和得点，配对字段提供 Rate。 |
| `RANKING v2` 或 `RANK v2` | 15 项为普通月间资料，21 项为雀庄月间资料。按从零开始的索引，`0..3` 为名次次数，`4` 为累计得点，`6..14` 为名次指标，`5` 当前未使用。21 项时 `15` 为累计收支、`16` 为累计祝仪、`17..20` 为追加的名次指标。 |
| 终盘 `PROF lobby="…" add="…"` | 非零房号的 `add` 按 11 个全期间统计分量累加到 `config.ini` 的 `[STATUS] PFPV3`／`PFPV4`，分量顺序从累计得点开始，与 `PF3`／`PF4` 的统计尾段一致。段位大厅 `lobby="0"` 不做这项本地累加。 |

月间类别默认 `1`，可由 `[REBUILD] ProfileMonthly` 恢复。段位类别使用 `7,3,1,15,11,9,17,25` 加适用的段位档次位，雀庄类别为 `0x421,0x221,0x621,0x429,0x229,0x629,0x631,0x639`，即便常量以十六进制表示，`PXR` 仍发十进制。[原版 PXR 大小写](../../Tenhou.Client.Origin/tenhou/tenhou.exe.txt#L85506) · [原版 PROF 累加](../../Tenhou.Client.Origin/tenhou/tenhou.exe.c#L92620) · [重建端资料解析](../../Tenhou.Client/src/network_protocol_lobby.cpp#L67) · [重建端官方大厅更新](../../Tenhou.Client/src/network_protocol_lobby.cpp#L217) · [月间类别](../../Tenhou.Client/src/offline_lobby.hpp#L45)

## 开桌与行牌

### 开桌顺序

```text
S → C   GO type="{规则}" lobby="{房号}" [gpid="{再开标识}"]
C → S   GOK
S → C   UN                         玩家与座位信息
S → C   TAIKYOKU [oya="{庄家}"]    可带 log
C → S   NEXTREADY                  首次入桌准备
S → C   INIT                       第一局快照
```

`GO` 将大厅会话转入牌桌，必须回 `<GOK />`。`UN` 可提前到达或用于更新个别座位。首次 `TAIKYOKU` 触发一次 `<NEXTREADY />`，生产界面在入场演出确认后发送，无演出模式由会话直接返回。和牌、流局之后到下一局也复用 `<NEXTREADY />`，服务端以新 `INIT` 推进。再开收到 `SAIKAI` 的时序见后文。[原版 GOK](../../Tenhou.Client.Origin/tenhou/tenhou.exe.txt#L162558) · [原版 NEXTREADY](../../Tenhou.Client.Origin/tenhou/tenhou.exe.txt#L204404) · [重建端开桌应答](../../Tenhou.Client/src/network_protocol.cpp#L473) · [演出后的确认](../../Tenhou.Client/src/network_client.cpp#L1078)

### 服务端牌局事件

牌号是 `0..135` 的实体 ID，`id / 4` 是 34 种牌的序号（整数除法），低两位区分同种牌的四张实体。座位号为本家视角的 `0..3`，本家为 `0`，`oya`、`who`、`fromWho` 直接用该编号。三麻仍有四个槽位，重建端由 `UN` 的非空名字确定缺席位，并跳过该位轮转。[在线牌桌状态](../../Tenhou.Client/src/online_game.cpp#L155) · [座位工具](../../Tenhou.Client/src/game_seats.hpp)

| 报文 | 主要字段与语义 |
| --- | --- |
| `UN`／`BYE who="…"` | `UN n0..n3` 为名字，`dan` 为段级，`sx` 为语音性别信息。收到某席名字时标记在线，带座位的 `BYE` 标记离线。 |
| `INIT` | `seed` 六项为从零开始的局索引、本场、供托、两个骰子与首个宝牌指示牌。`oya` 为庄家，`ten` 为四席点数，单位为百点，`hai` 为本家 13 张实体牌，`chip` 可选，为四席祝仪。在线初始手牌使用单个 `hai` 字段。 |
| `T`／`U`／`V`／`W` | 按槽位依次表示 0／1／2／3 摸牌。<code>&lt;T123 /&gt;</code> 表示本家摸到实体 123，其他座位在通常的隐藏手牌流中仅发标签字母。 |
| `D`／`E`／`F`／`G` | 同样按槽位依次表示打牌，数字后缀为弃牌实体。对手标签小写时标记为摸切，本家通过比较摸入与打出实体判定。可带 `t` 行为提示。 |
| `N who="…" m="…"` | `who` 为动作席，`m` 为 16 位副露编码，可含 `t` 提示抢杠等应答。吃、碰、杠及拔北复用与牌谱相同的解码器。 |
| `DORA hai="…"` | 增添一个宝牌指示牌。 |
| `REACH who="…" step="…"` | `step="1"` 声明立直，弃牌后 `step="2"` 确认，扣 1000 点并增加供托。若附 `ten`，按服务端四席点数更新。 |
| `FURITEN show="…"` | `show` 为 `0` 或 `1`，更新振听显示。 |

`m` 的低两位为相对来源，绝对槽位按 `(who + (m & 3)) % 4` 得出。按解码分支顺序，`0x04` 是吃，`0x08` 是碰，`0x10` 是加杠，`0x20` 是拔北，否则按来源是否为自身区分暗杠和大明杠。具体牌种和副本位由 `DecodeReplayMeld` 展开。[原版副露解码](../../Tenhou.Client.Origin/tenhou/tenhou.exe.c#L50218) · [重建端副露解码](../../Tenhou.Client/src/replay.cpp#L607) · [重建端摸打语义](../../Tenhou.Client/src/online_game.cpp#L488)

### 客户端动作

`t` 是服务端在摸打或副露事件上给出的动作位掩码。重建端结合手牌、轮次、立直、食替及牌山状态生成可选动作。选择提交后等待服务端事件确认，待确认动作期间禁止再次提交，旧的操作版本也会被拒绝。未带 `t` 的本家摸牌仍会生成合法弃牌，官方模式下暗杠、加杠候选由本地状态生成。[原版弃牌](../../Tenhou.Client.Origin/tenhou/tenhou.exe.txt#L203524) · [原版立直](../../Tenhou.Client.Origin/tenhou/tenhou.exe.txt#L205306) · [原版拔北](../../Tenhou.Client.Origin/tenhou/tenhou.exe.c#L84184) · [重建端动作生成](../../Tenhou.Client/src/online_actions.cpp#L118) · [服务端事件确认](../../Tenhou.Client/src/online_actions.cpp#L251)

| 动作 | 对应 `t` 位值 | `C → S` |
| --- | --- | --- |
| 弃牌 | — | `<D p="{实体}" />` |
| 立直 | `32` | `<REACH hai="{实体}" />`，随后 `<D p="{同一实体}" />` |
| 碰 | `1` | `<N type="1" hai0="{手牌实体}" hai1="{手牌实体}" />` |
| 大明杠 | `2` | `<N type="2" />` |
| 吃 | `4` | `<N type="3" hai0="{手牌实体}" hai1="{手牌实体}" />` |
| 暗杠／加杠 | 本地判定 | `<N type="4" hai="{实体}" />`／`<N type="5" hai="{实体}" />` |
| 荣和／自摸 | `8`／`16` | `<N type="6" />`／`<N type="7" />` |
| 九种九牌 | `64` | `<N type="9" />` |
| 拔北 | `128` | `<N type="10" />`，官方模式省略 `hai` |
| 跳过 | 遭遇可响应事件 | `<N />` |

### 打牌与操作限时（`WC_ITEM_COUNT` / `0xfb8`）

官方协议不下发 `<CLOCK>`，打牌与鸣牌提示倒计时由客户端本地子窗口 `WC_ITEM_COUNT`（控件 ID `0xfb8`）驱动。基准仍为 Windows `130/0005`（`tenhou.exe` SHA-256 `96164cdb63e043541c27572a22b895072a8f9a0a0ee97d877a3cb340e327ffe6`）。

- **时限常量与每局重置**：收到 `GO type` 时计算快慢场：`fast = ((type & 0x600) == 0) ? ((type & 0x40) != 0) : ((~type & 8) != 0)`。普通场为 `5000ms + 10000ms`（`5+10`），速桌（`0x40`）为 `3000ms + 5000ms`（`3+5`）；若带 `csrule` 则按自定义字段覆盖。每次 `INIT`／`REINIT` 将本局保留时间池重置为上限。[原版时限初始化](../../Tenhou.Client.Origin/tenhou/tenhou.exe.c#L92022-L92047) · [原版每局重置](../../Tenhou.Client.Origin/tenhou/tenhou.exe.c#L97457-L97473)
- **触发时机与保留时间回复**：本家摸牌（`<T..>`）、本家吃碰后打牌（`<N who="0">`）、他家舍牌／加杠／拔北鸣牌提示（含取消按钮 `0xfb7`）及点击立直后均创建 `0xfb8`（1000ms 周期 `WM_TIMER`）。仅本家摸牌置位 `can_add_reserve=1`：若在首次 1000ms 滴答前（`base_ms > show_threshold_ms`）完成操作并关闭 `0xfb8`，保留时间池 `+1000ms`（不超过上限）。[原版摸牌创建](../../Tenhou.Client.Origin/tenhou/tenhou.exe.c#L99464-L99544) · [原版副露创建](../../Tenhou.Client.Origin/tenhou/tenhou.exe.c#L98288-L98316) · [原版立直重建](../../Tenhou.Client.Origin/tenhou/tenhou.exe.c#L84100-L84180) · [原版 WM_CLOSE 回复](../../Tenhou.Client.Origin/tenhou/tenhou.exe.c#L114197-L114203)
- **显示位置与字体样式**：首秒隐藏（`base_ms <= base_limit - 1000` 后显示，立直重建为 `base_limit - 250`），格式为 `%d+%d`（无保留时间池的结算倒计时 `0xbc5` 为 `%-2d`）。使用 1px 黑色四邻域描边 + 白色正文（原版字号 `-12`、`MS UI Gothic` 回落 `DEFAULT_GUI_FONT`）。无取消按钮 `0xfb7` 时锚定在 `TEHAI0` 最右侧可见牌（摸牌即摸入牌，鸣牌后打牌即最右侧手牌）右上角外侧 `(tile.right + 2, tile.top)`；存在取消按钮 `0xfb7` 时锚定在 `(btn.right + 2, btn.bottom - 10)`。[原版绘制与计时](../../Tenhou.Client.Origin/tenhou/tenhou.exe.c#L114062-L114282) · [原版格式参数汇编](../../Tenhou.Client.Origin/tenhou/tenhou.exe.txt#L276548-L276605)
- **两秒告警音效与超时自动动作**：每次 1000ms 滴答先扣 `base_ms` 再扣保留池；总剩余时间 `0 <= total_ms <= 2000`（即 `0+2`／`0+1`／`0+0` 或 `2+0`／`1+0`／`0+0`）每秒播放资源 `0x6c`（`108`）一次；总时间跌破 `0` 时触发 `WM_COMMAND 0xfb8`：存在 `0xfb7`（跳过）时自动跳过，否则从右向左扫描 `TEHAI0` 自动打出最右侧合法手牌（摸牌优先，鸣牌或立直后跳过禁出牌）。[原版超时分发](../../Tenhou.Client.Origin/tenhou/tenhou.exe.c#L84264-L84290) · [原版超时传参汇编](../../Tenhou.Client.Origin/tenhou/tenhou.exe.txt#L205892-L205899) · [重建端计时器](../../Tenhou.Client/src/online_sequencer.cpp#L268-L455)
- **待验证项**：`csrule` 自定义大会分阶段时限（东一／非终局／终局三档）尚未接入重建端官方分支，当前保留标准 `5+10`／`3+5` 路径；本批次未新启原版或重建端实窗对照超时流程。

## 结算、重开连接与退出

`AGARI` 的主要字段有 `who`、`fromWho`、`machi`、`hai`、`m`、`ten`、`yaku`／`yakuman` 及 `doraHai`／`doraHaiUra`。此处 `ten` 为符、和牌分值、满贯档次，`yaku` 为役 ID／番数对，`yakuman` 为役满 ID 列表。复数和牌以多条 `AGARI` 送达。`RYUUKYOKU` 可用 `type` 标示流局原因，并以 `hai0..hai3` 披露对应手牌。[结算报文解析](../../Tenhou.Client/src/settlement.cpp#L128)

`sc` 在四个槽位上依次给出 `(点数基值, 点数差分)`，两者均为百点，重建端点数为两者之和乘 100。带祝仪的 16 项 `sc` 再附四对 `(祝仪基值, 祝仪差分)`。`AGARI chip` 单独给祝仪役种及计数对。`owari` 为终局标记，前八项按座位给出 `(最终点数, 顺位积分)`，最终点数的单位也是百点，顺位积分可为小数。16 项时后八项为祝仪相关数据，重建端取后半段每对的第一项显示最终祝仪，并读取可选的 `ratio` 两项用于换算收支 `G`。[点数更新](../../Tenhou.Client/src/online_game.cpp#L58) · [终局与祝仪](../../Tenhou.Client/src/settlement.cpp#L244)

| 场景 | 已确认的处理 |
| --- | --- |
| `PROF` 与终局回执 | 归档的段位场有 `PROF → AGARI(owari)`，试打样本也有直接 `AGARI(owari)`。`PROF` 可以更新资料，前置 `PROF` 保持当前动作与牌局，`owari` 完成终局。 |
| `owari` 后点 `END` | 重建端清除已保存的 `gpid`，关闭旧 TCP 并保留终局状态。点 `END` 后开新 TCP，从 `<Z />`、无 `gpid` 的 `<HELO … />` 重新入大厅。 |
| 允许退出的试打中途离桌 | 官方 `GO` 缺少 `gpid` 时，重建端开放退出。沿当前 TCP 依次发送 `<BYE />`、无 `gpid` 的 `<HELO … />`，进入 `AwaitReturn`。等待 `HELO` 期间跳过在途的旧牌局事件，随后按登录应答回大厅。 |

[原版终局关闭套接字](../../Tenhou.Client.Origin/tenhou/tenhou.exe.c#L97924) · [原版 END 回大厅](../../Tenhou.Client.Origin/tenhou/tenhou.exe.c#L62817) · [重建端终局处理](../../Tenhou.Client/src/network_client.cpp#L793) · [重建端 END](../../Tenhou.Client/src/network_client.cpp#L959) · [重建端试打退出](../../Tenhou.Client/src/network_protocol.cpp#L659)

## 断线再开与快照恢复

- 原版在 `GO gpid` 有效时保存 `[STATUS] GPID`，下次启动读到后立即清除配置项并自动尝试再开。重建端在 `config.ini` 的 `[OfficialRecovery]` 按服务端和账号隔离恢复提示，键为 `official-session-<port>-<hash>.txt`，值为 `gpid`。重建端在发起登录时读取提示，可在进程内自动再连。收到普通 `HELO`、终局或主动离桌时会清除提示。[原版再开入口](ORIGIN.md#观察点和证据范围) · [重建端恢复键](../../Tenhou.Client/src/application.cpp#L617) · [提示读写](../../Tenhou.Client/src/network_client.cpp#L632)
- **有效 `gpid`**。`C → S` 发 `Z` 和带 `gpid` 的 `HELO`。样本中服务端跳过普通 `HELO` 和 `LN`，直接发带房号和规则的 `GO`。客户端回 `GOK`，然后处理 `UN`、`SAIKAI`、`REINIT`。`SAIKAI` 可携带 `oya`、`ba`（本场与供托）、`sc`，进入／维持 `AwaitRecovery`。已验证路径等待服务端主动下发 `REINIT`，重建端收到 `SAIKAI` 时也不会发送 `NEXTREADY`。[恢复状态机](../../Tenhou.Client/src/network_protocol.cpp#L396) · [原版再开与恢复样本检查](../../Tenhou.Client.Tests/src/official_capture_check.cpp#L445)
- **失效 `gpid`**。服务端改发普通 `HELO`，重建端立即放弃恢复、清除提示，走普通入厅流程。`REINIT` 也可在已有连接的牌局里到达，归档有三麻与四麻实例。恢复中的 `INIT` 则由重建端按新局快照接管。[HELO 回落](../../Tenhou.Client/src/network_protocol.cpp#L552) · [恢复阶段切换](../../Tenhou.Client/src/network_protocol.cpp#L505)

`REINIT` 用 `seed`、`ten`、`oya`、`hai` 重建局面，`seed[5…]` 是当前全部可见宝牌指示牌。`kawa0..kawa3` 为各席牌河，`m0..m3` 为各席副露编码。重建端接受河牌中的 `255` 立直标记和 `254` 摸切标记，均作用于随后的弃牌，末尾单独的 `255` 可表示已宣言、待弃牌的立直。恢复点数和供托以快照为准，重放标记时不重复扣点。三麻按原版逆序应用 `mN`，恢复拔北顺序。恢复帧本身清空旧操作，客户端等待后续有回合或动作信息的事件再提供操作。现有完整再开样本覆盖恢复后出牌和碰提示，河牌标记的组合仍需更多官方样本核对。[原版副露恢复循环](../../Tenhou.Client.Origin/tenhou/tenhou.exe.c#L97600) · [原版河牌标记](../../Tenhou.Client.Origin/tenhou/tenhou.exe.c#L97763) · [重建端快照恢复](../../Tenhou.Client/src/online_game.cpp#L205) · [恢复后的操作屏障](../../Tenhou.Client/src/online_actions.cpp#L251)

## 证据与覆盖范围

| 样本 | 可定位的原版报文 |
| --- | --- |
| `一般 三食断赤速 东风战.jsonl` | `#3–#18` 登录、`PXR V/v`、多桌型预约、`GO` 与 `TAIKYOKU`。`#464–#470` 为 `PROF`、终局、重新登录及 `LN`。 |
| `上级 三食断赤 东南战.jsonl` | `#9–#13` 开桌，`#30` 为正在进行的会话中的三麻 `REINIT`，`#589–#595` 为终局与返厅。 |
| `上级 食断赤 东南战.jsonl` | `#397` 为四麻 `REINIT`，`#550–#554` 为 `GO → GOK → UN → SAIKAI → REINIT`，`#2020–#2026` 为终局与返厅。 |
| `个室 三食断赤 东风战（完整断线重连再开）.jsonl` | `#3–#16` 失效 `gpid` 回落、移动个室和预约。`#36–#42` 有效 `gpid` 直入恢复，之后有恢复后操作及带 `who` 的 `BYE`。 |
| `试打 雀庄战 三若东祝 5.jsonl` | `#3–#7` 试打 `1552` 开桌，`#818` 含 16 项 `sc`、16 项 `owari`、`chip` 和 `ratio`。 |
| `试打 雀庄战 若东祝 0（没终局）.jsonl` | `#6–#10` 试打 `1024` 开桌，`#602–#606` 为中途 `BYE → HELO → PXR → LN`。 |

上表的编号为仓库 [原版归档](../Tenhou.Client.Origin/origin-capture/) 的 JSONL `seq`，方向按原版进程观察点记录。归档保留 Windows 原版实窗会话的应用层消息。套接字何时关闭或重建，则由原版静态调用点及重建端回环检查确认。[采集观察点](ORIGIN.md#观察点和证据范围)

| 验证层 | 本次覆盖 |
| --- | --- |
| 静态核对 | 重新计算原版 EXE 指纹，核对原版分帧、`FD_CONNECT`、认证、`PXR`、切厅、`JOIN`／`REJOIN`、`PROF`、恢复副露顺序以及终局与返厅调用点。同步核对当前生产入口和会话状态机。 |
| 自动化 | Release 构建通过。`client_official_captures` 回放上表 6 份原始采集，并以本机 TCP 验证失效／有效 `gpid`、终局关闭与新建套接字、试打原连接退出及再次入桌。`client_offline_lobby` 覆盖官方 `HELO`、15／21 项月间资料及非致命 `ERR` 等。另有 6 项采集脚本单元测试通过。 |
| 实窗对照 | 本次复核既有原版实窗归档与原版回环采集记录，未新启原版或重建端实窗，也未登录官方服务器。 |

### 已知边界

- 官方模式的大会路径能发 `CS lobby`，入站 `CS` 当前保留在通用会话属性中。大会的配置、报名、排行榜 `RANKING rankingcs` 与预约确认尚未完成官方端到端接入。当前大厅的 `CSREG`、`epoch`、`rid` 和 `RESERVATIONS` 属于自建服务扩展。官方账号注册、观战与在线牌谱浏览也未纳入这批重建连接验证。[官方与自建大厅分支](../../Tenhou.Client/src/network_protocol_lobby.cpp#L393) · [通用 CS 处理](../../Tenhou.Client/src/network_protocol.cpp#L600)
- 当前官方分支支持所列标准三／四麻及两种雀庄试打。`(type & 0x810) == 0x810` 的特殊三麻（如サンマβ）被官方分支过滤，其余归档清单中未勾选的桌型仍待补采。`REJOIN` 回送有原版静态证据和合成回归，完整再开原始样本走的是 `gpid` 直入路径。原版另有从菜单选择分支发送 `<REINIT />` 的路径，其中一组菜单项会先写 `[STATUS] FLAGS0`。菜单操作与服务器回帧的对应关系待实窗采集。[原版 REINIT 请求调用点](../../Tenhou.Client.Origin/tenhou/tenhou.exe.c#L27269) · [官方特殊规则筛选](../../Tenhou.Client/src/network_protocol.cpp#L426) · [REJOIN 合成检查](../../Tenhou.Client.Tests/src/official_capture_check.cpp#L332) · [待采集桌型](ORIGIN.md)

复跑与连接协议直接相关的检查。

```powershell
.\Build-Tenhou -Target Tenhou.Client.Tests
ctest --test-dir .\Tenhou.Client.Tests\obj\native\Release -R '^(client_official_captures|client_offline_lobby)$' --output-on-failure
python -B -m unittest discover -s scripts/tests -v
```
