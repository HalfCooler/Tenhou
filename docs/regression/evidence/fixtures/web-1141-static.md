# Desktop 4K 1141 静态出站夹具

来源：`Facts/Desktop4K/Origin/1141.js`，SHA-256 `a2997e3553a101ec4b6648f62cf2a56b5d5dcb8a6fa7656d341c886176daebe1`。<br>
这些是原版客户端会发出的形态，不是官方服务端抓包。官方 Web 入站帧序 UNKNOWN。禁止把 Windows 抓包顺序填进本夹具当黄金样本。

仓库内无 Desktop 4K 官方对局抓包。`DESKTOP4K.md` 写明局域网恢复映射不推断官方帧序。

## 连接与登录

连接：`wss://b-wk.mjv.jp`（L93）。入站必须能 `JSON.parse`（L93）。

游客或重登（L91）：

```json
{"tag":"HELO","name":"NoName","sx":"M"}
```

已存 ID（L91）：

```json
{"tag":"HELO","name":"IDXXXXXXXX-XXXXXXXX","sx":"M"}
```

本地仍有恢复标识时（L91，随后删除本地项）：

```json
{"tag":"HELO","name":"IDXXXXXXXX-XXXXXXXX","sx":"M","gpid":"<gpid>"}
```

心跳与月间轮询（L92），原文，不是 JSON：

```text
<Z/>
<PXR v="9"/>
```

月间类别切换（L268）：

```text
<PXR V="9"/>
```

主动离开（L93 `Yb.Bf`）：

```text
<BYE/>
```

1141.js 全文无 `AUTH`、无 `auth`。

## 登录后分支（L312 `Nb.HELO`）

- `closing`：`location.reload()`
- 观战 `S.wg`：`{"tag":"WG","id":"…","tw":…}`
- `nintei`：弹认定，不在本夹具展开
- URL `?L[1-9]ddd`：`{"tag":"LOBBY","id":"1234"}`
- URL `?Cdddddddd`：`{"tag":"CS","lobby":"Cdddddddd"}` 且 `<PXR V="-1"/>`
- 否则 `S.B=0`，进入默认大厅 UI，本函数不再发 LOBBY

## 预约与取消（L216）

```json
{"tag":"JOIN","t":"0,81"}
{"tag":"JOIN"}
```

REJOIN（L313）：收到后回 `{"tag":"JOIN","t":"<原 t>"}`。

## 开局与局间

GO（L313–314）：保存 `gpid`，发送 `{"tag":"GOK"}`。<br>
TAIKYOKU 弹窗确认（L90）：`{"tag":"NEXTREADY"}`。

## 打牌（L157、L293–300）

```json
{"tag":"D","p":33}
{"tag":"REACH"}
{"tag":"N","type":1,"hai0":1,"hai1":2}
{"tag":"N"}
{"tag":"N","type":10}
```

对局中入站大写 `D` 被丢弃（L93），因为本地已动画。<br>
立直先发无 `hai` 的 `REACH`，与 Windows 抓包 `<REACH hai="…"/>` 不同。官方 Web 是否接受无 hai：UNKNOWN。

## 注册与资料外入口

游戏连接之外（L202–203）：

```text
https://b.mjv.jp/regid?q=1&uname=<encoded>
https://b.mjv.jp/regid?uname=<encoded>
```

成功时期望 `res=1012` 且返回 `id`。<br>
大会报名（L250）：`https://b.mjv.jp/csreg?lobby=…&uname=…`。

ID 输入：`/^ID[0-9A-F]{8}\-[0-9a-zA-Z]{8}$/`，拒绝 `ID00000000` 占位（L203）。

## 名字

出站 HELO `name` 为 JSON 字符串。入站 `uname` 与 `UN.n*` 使用 `decodeURIComponent`（L219、L295）。
