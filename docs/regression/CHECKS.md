# 构建、验证与发布手册

命令取自 0c178ea。PowerShell 从仓库根目录执行。每条单独采集输出与 $LASTEXITCODE，脚本异常也算失败。先确认构建产物属于当前版本。目标改名后在同一任务更新本页及台账，不得用旧二进制代替。集成人独占共享构建目录；并行工作区各自拥有输出、数据目录和端口。

## K1 构建基线

需要 .NET 11 SDK、MSVC x64、Windows SDK、CMake 3.24+，NMake 使用纯 ASCII 路径。先核对本机环境和 Build-Tenhou.ps1 的帮助。干净重建仅在独立构建工作区清理，不能清掉其他工作者的产物。

```powershell
git rev-parse HEAD
git status --short
dotnet --list-sdks
cmake --version
Get-FileHash .\Facts\Desktop4K\Origin\1141.js -Algorithm SHA256
.\Build-Tenhou.ps1 -Help
.\Build-Tenhou.ps1 -Tests
```

## K2 服务端

```powershell
dotnet .\build\Tenhou.Server.Tests\Tenhou.Server.Tests.dll
```

核对 T/Program.cs 确实调用新增测试，检查异常、跳过和执行数。存储与队列用例在无网络层也能直接驱动。任何未接入入口的测试文件都不算已测。

## K3 Windows

```powershell
ctest --test-dir .\Tenhou.Client.Windows\obj\native\Tests\Release --output-on-failure --no-tests=error
.\build\Tenhou.Client.Windows.Tests\tenhou_resource_check.exe .\build\Tenhou.Client.Windows.Tests\resources .\Tenhou.Client.Windows\assets
```

如输出目录不同，查实际 CTestTestfile.cmake 和 WT/Tests.cmake。登记协议、大厅、表现、变体和资源测试数量，检查是否误删测试目标。

## K4 跨语言集成

```powershell
dotnet .\build\Tenhou.Server.Tests\Tenhou.Server.Tests.dll --native-client .\build\Tenhou.Client.Windows.Tests\tenhou_protocol_check.exe
```

此处是协议测试程序。真实 Windows 客户端必须另做整局。涉及规则变化时按 readme.md 核实 oracle 目标已经生成再运行对应测试。

## K5 Web 与混合对局

使用独立配置副本。参照 Tenhou.Server/server.json，listen 与 webUrl 仅绑定回环，dataDirectory 指向独立空目录，路径相对配置文件。先检查端口未占用。以下示例假定已创建 .local-tests/server.json，使用 10080 和 5085。不得提交本地配置或数据库。服务端在独立终端启动，测试后只关闭自己启动的进程。

```powershell
dotnet .\build\Tenhou.Server\Tenhou.Server.dll --config .\.local-tests\server.json
```

准备 Chrome、Node 和 Facts/Desktop4K/Tools/.tools/node_modules/playwright-core。在隔离数据目录签发四个本地 ID，按座位顺序用逗号拼接后放入环境变量 W01_LOGIN_IDS，不把 ID 写入仓库或报告。各次运行使用独立账号或新数据目录，第二桌 INIT 后关闭客户端会保留未完成的对局。先运行三麻、四麻正常确认返厅，再加 --reconnect-first 复测单席刷新。其余玩家在第一席再次发出 JOIN 后才确认终局。成功须看到第二桌 GO 和 INIT。

```powershell
node .\Facts\Desktop4K\Tools\lobby-test.cjs http://127.0.0.1:5085 3 east
node .\Facts\Desktop4K\Tools\lobby-test.cjs http://127.0.0.1:5085 3 east --reconnect-first
node .\Facts\Desktop4K\Tools\lobby-test.cjs http://127.0.0.1:5085 4 east
node .\Facts\Desktop4K\Tools\lobby-test.cjs http://127.0.0.1:5085 4 east --reconnect-first
```

--realtime 只改变速度。使用内部处理器、注入脚本或绕过界面的运行必须标为驱动测试。真实 UI 路径只能通过可见控件操作。混合局至少有一席真实 Windows 和一席真实 Desktop 4K，其余也由目标客户端参与。不得以协议桩、服务器机器人或修改原版脚本代替。检查网络请求只去本地，资源与游戏流各自成功。

## K6 静态清场

```powershell
git diff --check
git status --short
git diff 0c178ea -- Facts/Desktop4K/Origin/
rg -n 'PlatformFramer|FramePlatformJson|EncodePlatform(Frame|Barrier|StructuredAction)|DecodePlatform(Frame|Payload)|QueuePlatform|ReceivePlatform|PlatformCommand|PlatformEvent|TableEvent(Kind)?|MatchSnapshot|platform_json|legacy-service|platform_wire|table_event' Tenhou.Client.Windows
rg -n 'TENHOU-PLATFORM|CAPS|SESSION|RESUME|resume_token|SWITCHPANEL|EXITVOTE|TABLEEND|MatchWaitMs|Matchmake\(|JsonStore|VGO|VSTATE|VACT' Tenhou.Server/src Tenhou.Server/wwwroot Tenhou.Client.Windows/src
```

rg 返回 1 表示未匹配，2 表示执行错误。首组 C04 清零旧专属生产代码和构建引用，第二组按阶段核查，不能误删原版标签、离线迁移、无关常量或合法扩展。每个保留项记录路径、用途和测试。补查未跟踪的新文件及构建脚本，git diff 不覆盖未跟踪文件。原版资源相对基线若已有用户修改，记录起始哈希并保证本轮不再更改。

## 发布矩阵

复制本表到 evidence/results.md。每格填 PASS、FAIL 或 BLOCKED 和证据链接，初始为未测。单端与混合局都必须完成登录、L0000 预约、整局、终局、返厅和第二次预约，验证结算只写一次。每格记录座位组成、局数、结束原因、真实 UI 或驱动、加速倍率和异常。不得把一次东风算作半庄。

| 模式 | 全 Windows | 全 Desktop 4K | 混合 |
|---|---|---|---|
| 三麻东风 | 未测 | 未测 | 未测 |
| 三麻半庄 | 未测 | 未测 | 未测 |
| 四麻东风 | 未测 | 未测 | 未测 |
| 四麻半庄 | 未测 | 未测 | 未测 |

另建边界清单，每项独立给证据，不要求随机整局碰巧出现。允许在测试环境用固定牌山复现规则场景，不能把它写成自然对局。

| 类别 | 必测 | 可观察结果 |
|---|---|---|
| 传输 | TCP 分片粘包、超限、错误 UTF-8、重复属性、旧 v2、Web 扁平与 XML 混合 | 合法帧只处理一次，非法帧不推进业务，连接错误有边界 |
| 身份 | 游客、发证、同名不同 ID、错 ID、重复登录、跨账户 gpid、过期恢复 | 不串号、不泄露凭据，失败有明确响应 |
| 大厅 | FIFO.md F01 至 F16、非 L0000、旧房间指令 | 无人机、无超员、无重复入桌、无超时凑桌 |
| 立直 | 两步立直、鸣牌、杠、抢杠、多响、拔北、流局、终局 | 逐席手牌可见性、点棒、状态、动作和消息次数一致 |
| 恢复 | 出牌前后、两步立直之间、鸣牌窗口、提交后断网、进程重启 | 同桌同席、未决动作可继续、无历史动画重播 |
| 数据 | 空库、迁移、重复导入、提交故障、重复结算、备份还原 | 人数、局数、座位、牌谱、战绩逐项对账 |
| 变体 | 四川与国标双向测试、合法性、暗牌过滤、恢复、终局 | 逐帧对照 V01，普通动作不依赖全量状态 |
| 原版与 UI | 三视口、纯 UI 全流程、官方离线夹具、资源哈希 | 不改原始脚本，无外连，无注入替代可见操作 |
