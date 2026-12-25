# 当前自建平台夹具（CURRENT）

这些帧来自当前 `Tenhou.Server` 与客户端/桥接代码，只描述现状。不得当作官方黄金样本。

测试里出现的密码、昵称是仓库夹具字面量，不是官方账号。

## TCP 登录

`Platform.Receive` L198–205，`PlatformJsonChecks.Login`：

```text
C→S  <HELO name="NoName" sx="M" />
S→C  <HELO uname="TENHOU-PLATFORM" version="1" caps="catalog,rooms,queue,recovery,presentation,origin-lobby" />
C→S  <CAPS version="1" token="" sx="M" presentation="0" lobby="origin" />
S→C  <SESSION token="…" resume_token="…" panel="ranked" seated="0" rid="…" />
```

注册账号走 CAPS 的 `password` / `register` / `nickname`。`Account.NormalizeId` 把 ID 转成小写，形态不是官方 `ID…-…`。

心跳：任意阶段 `<Z/>` 或 `{"tag":"Z"}`，服务端回 `Z`（`Platform.Receive` L198）。

未 CAPS 的业务帧：`Authentication required`，随后 ERR 400 并断开（L205–215）。

## Origin 大厅

`Platform.OriginLobby.OriginSnapshot`：

```text
S→C  PROFILE …
S→C  CHAT lobby="L0000" epoch="1" rid="" seated="0"
S→C  RESERVATIONS …
S→C  LN n="…" j="…" g="…"     # 十进制，不是官方压缩计数
```

预约（测试 `OriginLobbyChecks`）：

```text
C→S  <JOIN t="0,81" lobby="L0000" epoch="1" rid="1" />
S→C  <RESERVATIONS lobby="L0000" epoch="1" types="81" rid="1" code="" />
```

无账户：`code="ACCOUNT_REQUIRED"`。无 `t` 的 JOIN 清空该连接全部预约。

当前服务端不处理 `AUTH`、`PXR`、`gpid`。已登录且无牌桌时，未识别标签落到 `No active table`。

## 开局与恢复

`Platform.Tables.Identity` 对标准立直先发 `GO`，并附加 `table`/`ranked`/`exit`，origin 桌再加 `lobby`/`reservation`。<br>
恢复：`RESUME` 或 CAPS `resume=1`，然后 `GO` → `UN` → `SAIKAI` → `REINIT`（`Restore` L255–301）。不使用官方 gpid。

终局后客户端 `BYE`，仅当对局已完成；origin 模式再发大厅快照（`Platform.Commands` L101–108）。

## Web 桥

`ResourceHost.MapDesktop` 把 1141 游戏套接字换成 `DesktopLan`。<br>
`lan.js`：

- 任意 `<…` 原文改成 `{"tag":"Z"}`，因此 1141 的 `<PXR …/>` 与 `<BYE/>` 到不了对应处理器
- HELO 被换成 NoName 或 RESUME
- `JOIN t` 被改写成练习队列
- 入站只转发部分对局标签；`PROF`/`LN`/`PROFILE` 等被丢弃
- `TABLEEND` 后 `location.reload()`

`Wire.ParseIncoming(..., browser:true)` 已能同时接受 XML 原文与扁平 JSON（`Wire.cs` L218–223）。W01 应优先验证直连，而不是继续让桥接改写。
