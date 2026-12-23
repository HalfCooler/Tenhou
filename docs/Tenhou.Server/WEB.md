# 浏览器好友桌

## 本机试玩

从仓库根目录执行 `dotnet run --project Tenhou.Server --no-launch-profile`，打开 <http://127.0.0.1:5085/play/>。选三麻或四麻、东风或半庄，点「人机练习」即可开局。构建用 .NET 11 SDK，发布包依赖 .NET 11 ASP.NET Core Runtime。

## 局域网联机

1. 执行 `.\Build-Tenhou.ps1 -Target Server -Publish`，进入 `build/publish/Tenhou.Server/`。使用前先停掉占用同一数据目录或端口的服务。
2. 笔记本启用热点，或让各设备加入同一个可信局域网。双击 `start-lan.cmd`，选热点或局域网网卡。它只在本次运行中替换网页监听地址，保留 TCP 配置和原来的 server.json。
3. 每位玩家在浏览器打开窗口打印的同一个 `http://<所选地址>:5085/play/`。保持启动窗口开启。手机访问不到时，检查所选地址、防火墙是否允许该可信网络的入站连接，以及热点是否隔离设备。连接使用明文 HTTP 和 WebSocket，只用于可信网络。
4. 可以填写昵称。房主创建好友房，其他玩家输入四位房号加入。全员点「准备」，满员后自动开局。浏览器创建的房间不会超时补人机。
5. 点击手牌打出，副露、拔北、立直和和牌等按服务端可选动作显示。立直按钮附带打出的牌。结算后各自点「下一局」，终局返回原房间，重新准备即可再战。解散需要过半数同意。
6. 断网时保留原标签页，恢复连接后自动续打。同一标签页刷新可用 sessionStorage 恢复，关闭标签页或切换浏览器可能丢失访客身份。结束后在服务端窗口按 Ctrl+C。

三麻默认每人 35,000 点，目标 40,000 点，去二至八万，不可吃，支持拔北。四麻默认每人 25,000 点，目标 30,000 点。沿用 `RiichiMatch.Settlement.cs` 中的终局判定，未达目标可连续加赛，没有限制在额外一风。测试策略频繁流局时，东风战也可能持续很多局。

## 实现与配置

- `/` 跳转到 `/play/`。第三方牌桌使用 `wwwroot/play` 内的本地 HTML、CSS 和 JS，独立绘制牌面，无需原版快照或外网。
- `/play/ws` 使用同源 WebSocket，每条文本消息对应一个平台 v2 JSON 信封。与 TCP 共用 Peer、单读者事件队列、房间、规则和存档。浏览器接收按座位过滤的 MatchSnapshot，界面只提交服务端下发的动作和窗口号。三麻忽略协议中留空的第四席。
- 原有 `/4/` 和 `/ws` 继续用于 Desktop 4K 1141 的登录页和资源验证，未接入好友对局。构建时将 `Facts/Desktop4K/Origin/` 的本地文件与 Windows 客户端资源包复制到输出目录。缺少 1141.js 时不挂载这组路由。[原版取证](../../Facts/Desktop4K/docs/DESKTOP4K.md)
- `server.json` 里的 `tcpEnabled`、`httpEnabled`、`webSocketEnabled` 分别控制 TCP、网页、WebSocket。网页和两个 WebSocket 端点共用 `webUrl`，缺省时只开 TCP。默认配置只监听回环地址。可用 `--web-ip IPv4` 指定单个网卡地址。使用同一配置和 `--stop` 停服。

## 回归验证

先启动独立测试实例。以下命令从仓库根目录执行，需要 Chrome 和[工具目录](../../Facts/Desktop4K/Tools/README.md)的 playwright-core。测试会创建临时访客、房间和牌谱，建议使用独立数据目录。

```powershell
node Facts/Desktop4K/Tools/match-test.cjs http://127.0.0.1:5085 3 east
node Facts/Desktop4K/Tools/match-test.cjs http://127.0.0.1:5085 3 south --calls
node Facts/Desktop4K/Tools/match-test.cjs http://127.0.0.1:5085 4 east --calls
node Facts/Desktop4K/Tools/web-test.cjs
```

前三条驱动独立的 Chrome 上下文，操作页面按钮，检查不同视口、座位、手牌可见性、点数守恒、刷新续打、终局与返房。加 `--calls` 后优先尝试副露。随机牌山下每次覆盖的动作和局数会不同。最后一条仅验证原版资源路径。
