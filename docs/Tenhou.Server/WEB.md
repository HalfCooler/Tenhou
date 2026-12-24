# 浏览器好友桌

## 本机试玩

从仓库根目录执行 `dotnet run --project Tenhou.Server --no-launch-profile`，打开 <http://127.0.0.1:5085/4/>。点原版「游客登录」，在局域网面板选三麻或四麻、东风或半庄，点「人机练习」即可开局。构建用 .NET 11 SDK，发布包依赖 .NET 11 ASP.NET Core Runtime。

## 局域网联机

1. 执行 `.\Build-Tenhou.ps1 -Target Server -Publish`，进入 `build/publish/Tenhou.Server/`。使用前先停掉占用同一数据目录或端口的服务。
2. 笔记本启用热点，或让各设备加入同一个可信局域网。双击 `start-lan.cmd`，选热点或局域网网卡。它只在本次运行中替换网页监听地址，保留 TCP 配置和原来的 server.json。
3. 每位玩家在浏览器打开窗口打印的同一个 `http://<所选地址>:5085/4/`。保持启动窗口开启。手机访问不到时，检查所选地址、防火墙是否允许该可信网络的入站连接，以及热点是否隔离设备。连接使用明文 HTTP 和 WebSocket，只用于可信网络。
4. 点「游客登录」，可以填写昵称。房主创建好友房，其他玩家输入四位房号加入。全员点「准备」，满员后自动开局。浏览器创建的房间不会超时补人机。
5. 在 Desktop 4K 原版牌桌点击手牌打出，副露、拔北、立直和和牌等按服务端可选动作显示。立直后再选择打出的牌。结算后各自点「OK」，终局返回原房间，重新准备即可再战。解散需要过半数同意。
6. 断网时保留原标签页，恢复连接后自动续打。同一标签页刷新可用 sessionStorage 恢复，关闭标签页或切换浏览器可能丢失访客身份。结束后在服务端窗口按 Ctrl+C。

三麻默认每人 35,000 点，目标 40,000 点，去二至八万，不可吃，支持拔北。四麻默认每人 25,000 点，目标 30,000 点。沿用 `RiichiMatch.Settlement.cs` 中的终局判定，未达目标可连续加赛，没有限制在额外一风。测试策略频繁流局时，东风战也可能持续很多局。

## 实现与配置

- `/` 和旧书签 `/play/` 跳转到 `/4/`。局域网面板只用于访客、房间、准备和解散。手牌、牌河、牌山、操作按钮、动画、声音和结算使用 1141 原有路径。官方账号、段位、观战、牌谱服务未接入。
- `/4/game` 是本地游戏 WebSocket。1141 的游戏连接在本地响应中由 `/4/lan.js` 对接扁平 JSON，资源连接仍走 `/ws`。对局帧与 TCP XML 一一对应，标准摸打不再翻译。TCP 和网页使用同一个规则实例、事件队列及存档。每个座位只接收自己的私有信息。登录使用本地游客身份，无需输入官方 ID。
- 构建前需保留 `Facts/Desktop4K/Origin/` 中的 index.html、1141.js、inflate_min.js、图片、字体和语言文件。原文件默认不进 Git，下载脚本会跟随 latest，不能保证取得 1141。发布时还会复制 Windows 运行包的 packs 和 shadows。请保留整个发布目录。[取证和适配记录](../../Facts/Desktop4K/docs/DESKTOP4K.md)
- `server.json` 里的 `tcpEnabled`、`httpEnabled`、`webSocketEnabled` 分别控制 TCP、网页、WebSocket。网页和两个 WebSocket 端点共用 `webUrl`，缺省时只开 TCP。默认配置只监听回环地址。可用 `--web-ip IPv4` 指定单个网卡地址。使用同一配置和 `--stop` 停服。

## 回归验证

先启动独立测试实例。以下命令从仓库根目录执行，需要 Chrome 和[工具目录](../../Facts/Desktop4K/Tools/README.md)的 playwright-core。测试会创建临时访客、房间和牌谱，建议使用独立数据目录。

```powershell
node Facts/Desktop4K/Tools/match-test.cjs http://127.0.0.1:5085 3 east
node Facts/Desktop4K/Tools/match-test.cjs http://127.0.0.1:5085 3 south --calls
node Facts/Desktop4K/Tools/match-test.cjs http://127.0.0.1:5085 4 east --calls
node Facts/Desktop4K/Tools/web-test.cjs
```

前三条命令使用独立 Chrome 上下文。测试通过原版游客按钮及局域网面板开桌，在测试页读取 1141 的手牌槽和可选标记，调用其出牌处理器并点击原版鸣牌、准备及结算按钮。默认加快 requestAnimationFrame 时间戳，追加 `--realtime` 可按正常帧时运行。生产页面不加载这些测试钩子。

测试检查三麻去二至八万、对手摸牌隐藏、各座位结算旋转、终局点数合计、实际终局窗口和刷新后返房。`--calls` 优先尝试副露。随机牌山会影响每场覆盖的操作。最后一条仅验证登录入口和两档资源切换。截图保存在工具的 `.tools/` 目录。
