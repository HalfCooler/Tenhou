# B02 构建与测试基线

记录时间：2026-12-24。执行角色：验证。起点版本：`c42024e3f0f526759b7544008f0ee22f0c7bac2b`。本文件只记录现状，不修改生产代码、测试断言或台账。

## 1. 版本与工作区

| 项 | 实测 |
|---|---|
| HEAD | `c42024e3f0f526759b7544008f0ee22f0c7bac2b` |
| 分支 | `origin-xml`，相对 `origin/origin-xml` ahead 1 |
| `origin/origin-xml` | `0c178ea69dfbb6d7c780f2974e217bbdfe3ef457` |
| 最近提交说明 | `Regress XML backup` |
| 起始 `git status --short` | ` M docs/regression/TRACKER.md`（集成人将 B01/B02 标为 ACTIVE；B02 未改该文件） |
| 结束时额外未跟踪 | `.local-tests/`（本卡日志）、`docs/regression/evidence/`（含 B01 已写文件与本卡新增） |
| Origin 是否入库 | `Facts/Desktop4K/Origin/` 被 `.gitignore` 第 11 行忽略；`git ls-files` 无条目 |
| `git diff 0c178ea -- Facts/Desktop4K/Origin/` | 空，退出码 0 |

用户线索称“工作区干净”。复核结果：除集成人改动的 `TRACKER.md` 外无已跟踪生产差异；起始时并非完全干净。

## 2. 工具版本

| 工具 | 命令 | 退出码 | 结果 |
|---|---|---|---|
| Git HEAD | `git rev-parse HEAD` | 0 | `c42024e3f0f526759b7544008f0ee22f0c7bac2b` |
| 工作区 | `git status --short` | 0 | 见上表 |
| .NET SDK | `dotnet --list-sdks` | 0 | `10.0.303`、`11.0.101`；`dotnet --version` = `11.0.101` |
| CMake | `cmake --version` | 0 | `4.5.0-rc1` |
| CTest | `ctest --version` | 0 | `4.5.0-rc1` |
| Get-FileHash | `Get-FileHash .\Facts\Desktop4K\Origin\1141.js -Algorithm SHA256` | 1 | 当前 PowerShell 无此 cmdlet |
| 原版脚本哈希 | .NET `SHA256` 计算同一文件 | 0 | `a2997e3553a101ec4b6648f62cf2a56b5d5dcb8a6fa7656d341c886176daebe1` |
| 构建帮助 | `.\Build-Tenhou.ps1 -Help` | 0 | 列出 `-Tests` 等参数 |
| MSVC | vswhere 发现 VS 18 Community | 0 | `VsDevCmd.bat` 存在；工具集 `14.52.37025` |
| Windows SDK | Include 目录 | — | `10.0.28000.0` |
| Node | `node --version` | 0 | `v26.8.2` |
| npm | `npm --version` | 0 | `11.19.1` |
| Python | `python --version` | 0 | `3.13.3` |
| Chrome | `C:\Program Files\Google\Chrome\Application\chrome.exe` | — | FileVersion `159.0.8154.113` |
| playwright-core | `Facts/Desktop4K/Tools/.tools/node_modules/playwright-core` | — | 存在，版本 `1.66.1` |
| rg | 宿主提供的 `rg.exe` | 0 | K6 可用 |

`global.json` 要求 SDK `11.0.100` 且 `rollForward: latestFeature`。本机用 `11.0.101` 构建成功。

## 3. 原版脚本

- 路径：`Facts/Desktop4K/Origin/1141.js`
- 存在：是
- SHA-256（.NET）：`a2997e3553a101ec4b6648f62cf2a56b5d5dcb8a6fa7656d341c886176daebe1`
- 与任务线索一致
- 本卡未改 Origin；测试后复算哈希不变
- CHECKS.md 指定的 `Get-FileHash` 在本 shell 失败，记为工具缺口；哈希本身已用 .NET 复核

同目录可见 `index.html`、`inflate_min.js`、图片、字体和语言文件。这些文件不入库。

## 4. 隔离测试配置模板

模板：[`server.isolated.template.json`](server.isolated.template.json)

用法（不要提交本地副本或数据库）：

1. 复制到 `.local-tests/server.json`
2. 确认 `listen` 与 `webUrl` 只绑回环
3. `dataDirectory` 相对配置文件解析，因此会落到 `.local-tests/data`，与 `Tenhou.Server/data` 及用户现有目录分开
4. 启动前检查 `10080` 与 `5085` 未被占用
5. 需要网页快照时使用带 Origin 复制的服务端产物，不要用 `-Tests` 产物冒充

本卡实测：

| 检查 | 结果 |
|---|---|
| 端口 10080 | 测试前、测试后均空闲 |
| 端口 5085 | 测试前、测试后均空闲 |
| 端口 61941 / 61942（launchSettings） | 空闲 |
| `Tenhou.Server/data` | 不存在；K2/K4 后仍不存在 |
| `Tenhou.Server/server.local.json` | 不存在 |
| `.local-tests` 是否 gitignore | 否（`git check-ignore` 退出码 1） |
| 服务端单测数据目录 | `%TEMP%\tenhou-dotnet-test-*`、`tenhou-origin-lobby-*`、`tenhou-platform-xml-*`、`tenhou-multiplayer-*`、`Tenhou 启停 test *` |
| 服务端单测端口 | 先绑 `127.0.0.1:0` 再取临时端口；K2 见到 `59108`/`59117`/`59131`/`59132`/`59146`，K4 见到 `53462`/`51891`/`51956`/`51957`/`51981` |

K2/K4 未占用默认 `10080`/`5085`，也未写入仓库内数据目录。`.local-tests/` 目前只放本卡日志，未创建真实 `server.json` 或数据库。

## 5. K1 构建基线

每条从仓库根目录单独执行。

| 命令 | 退出码 | 结果 |
|---|---|---|
| `git rev-parse HEAD` | 0 | 见第 1 节 |
| `git status --short` | 0 | 起始仅 `TRACKER.md` 修改 |
| `dotnet --list-sdks` | 0 | 10.0.303 与 11.0.101 |
| `cmake --version` | 0 | 4.5.0-rc1 |
| `Get-FileHash .\Facts\Desktop4K\Origin\1141.js -Algorithm SHA256` | 1 | cmdlet 不存在 |
| .NET SHA256 复核同一文件 | 0 | 哈希见第 3 节 |
| `.\Build-Tenhou.ps1 -Help` | 0 | 帮助文本正常 |
| `.\Build-Tenhou.ps1 -Tests` | 0 | 约 140 s；Windows 测试目标与服务端测试均成功，0 warning / 0 error |

构建产物时间均在本轮 `2026-12-24 16:31`–`16:33`：

- `build/Tenhou.Server.Tests/Tenhou.Server.Tests.dll`
- `build/Tenhou.Client.Windows.Tests/tenhou_protocol_check.exe`
- `build/Tenhou.Client.Windows.Tests/tenhou_resource_check.exe`
- CTest 文件：`Tenhou.Client.Windows/obj/native/Tests/Release/CTestTestfile.cmake`

注意：

- `-Tests` 把服务端产物放到 `build/Tenhou.Server.Tests/`，该目录没有 `wwwroot` 快照。K2/K4 日志出现 `Desktop 4K 1141 snapshot missing from ...\build\Tenhou.Server.Tests\wwwroot`。这是测试构建的内容集，不是 Origin 文件缺失。
- 先前留下的 `build/Tenhou.Server/Tenhou.Server.dll` 时间戳为 `2026-12-24 11:37:59`，早于本轮测试构建。`build/Tenhou.Server/wwwroot/snapshot/1141.js` 存在。K5 若启动服务，应重新做非 `-Tests` 的服务端构建，不能把旧生产 DLL 当成本轮产物。
- `tenhou_text_samples.exe` 在测试输出目录的时间戳为 `11:02:49`，它不是 CTest 项。

K1 结论：构建通过。`Get-FileHash` 记工具缺口，不记构建失败。

## 6. K2 服务端

命令：`dotnet .\build\Tenhou.Server.Tests\Tenhou.Server.Tests.dll`

| 项 | 值 |
|---|---|
| 退出码 | 0 |
| 用时 | 约 12.5 s |
| `PASS ` 行 | 36 |
| 跳过 | 0 |
| 失败 | 0 |
| 结束语 | `All checks passed.` |

`T/Program.cs` 的 `Main` 实际调用：

1. `VariantChecks.Scoring()` / `VariantChecks.Games()`（内含 `SichuanChecks.Run()`）
2. `Rules(oracle)`
3. `Integration(nativeClient)`
4. `OriginLobbyChecks(nativeClient)`
5. `PlatformProtocolChecks()`
6. `Multiplayer()`
7. `Lifecycle()`

未传 `--oracle`，因此没有 `PASS native rule differential`。规则对照未跑，不是失败。

K2 的 36 条 PASS 行：

- 变体整局 8（四川 4 + 国标 4）
- 四川专项 6
- 立直规则重放 12
- TCP 目录/好友房/恢复 1
- 原版大厅 TCP 1
- 竞赛终局续打 1
- 竞赛返厅与重启 1
- XML resume/panel/logout 1
- WebSocket 扁平 JSON 好友房 1
- XML 三麻整局 1
- XML 四麻 REINIT 1
- 四人四川好友房 1
- 真实进程启停 1

另有非 PASS 摘要：`MCR fixture coverage: 130 hands, 82 fan types, 0 differences`。

## 7. K3 Windows

| 命令 | 退出码 | 通过 | 失败 | 跳过 |
|---|---|---|---|---|
| `ctest --test-dir .\Tenhou.Client.Windows\obj\native\Tests\Release --output-on-failure --no-tests=error` | 0 | 9 | 0 | 0 |
| `.\build\Tenhou.Client.Windows.Tests\tenhou_resource_check.exe .\build\Tenhou.Client.Windows.Tests\resources .\Tenhou.Client.Windows\assets` | 0 | 1 | 0 | 0 |

CTest 9 项全部 Passed：

| # | 名称 | 用时 |
|---|---|---|
| 1 | `client_presenter` | 0.09 s |
| 2 | `client_phase_d` | 0.09 s |
| 3 | `client_offline_lobby` | 0.02 s |
| 4 | `client_official_captures` | 0.69 s |
| 5 | `client_text_composition` | 2.75 s |
| 6 | `client_text_catalog` | 0.02 s |
| 7 | `client_variants` | 0.03 s |
| 8 | `client_presentation` | 23.08 s |
| 9 | `client_resources` | 1.69 s |

已注册 CTest 共 9。已构建但未进 CTest 的目标：

| 目标 | 原因 |
|---|---|
| `tenhou_protocol_check` | 由 K4 `--native-client` 调用 |
| `tenhou_platform_session_check` | 文档要求活服务 + 隔离配置目录；本卡未启动常驻服务，故未跑 |
| `tenhou_variant_ui_check` | 手动工具 |
| `tenhou_text_samples` | 手动工具 |
| `tenhou_lobby_check` | 手动工具 |
| `tenhou_render_bench` | 手动工具 |

资源检查输出：`PASS client asset bytes, embedded resources, display images and PNG overrides, legacy paths, sound aliases/PCM, both BGM tracks, playback selection and overrides`

## 8. K4 跨语言集成

命令：`dotnet .\build\Tenhou.Server.Tests\Tenhou.Server.Tests.dll --native-client .\build\Tenhou.Client.Windows.Tests\tenhou_protocol_check.exe`

| 项 | 值 |
|---|---|
| 退出码 | 0 |
| 用时 | 约 55.5 s |
| `PASS ` 行 | 54 |
| 跳过 | 0 |
| 失败 | 0 |
| 结束语 | `All checks passed.` |

相对 K2 新增 18 条 PASS：

- `native client queue 101` 立直整局，11 actions
- `native client queue 201` 四川整局，142 actions
- `native client queue 301` 国标整局，97 actions
- 原版大厅真人交接：type 1/9 各 4 席，type 17/25 各 3 席，共 14
- `native completed-table recovery and contest return` 1

`tenhou_protocol_check` 在非 `--service` 模式下走旧公共队列 `SubmitLobby(..., "match", queue_id)`。队列 101/201/301 会进入 `Matchmake()`：公共队列只取 1 名真人，其余席由“人机”补齐。这是基线行为，不是新 FIFO。

未跑：`--oracle .\build\Tenhou.Server.Tests\tenhou_rule_oracle.exe`。K1 命令未带 `-NativeReference`，oracle 目标本轮未生成。

## 9. K5 Web 与混合对局（按 B02 范围）

B02 不要求跑完整局，也未启动会连官方的流程。未执行 `match-test.cjs`，未启动常驻服务。

| 项 | 结果 |
|---|---|
| 10080 / 5085 | 空闲 |
| 隔离配置模板 | 已写 `server.isolated.template.json` |
| Chrome | 可用，159.0.8154.113 |
| Node | 可用，v26.8.2 |
| playwright-core | 可用，1.66.1 |
| `match-test.cjs` | 文件存在 |
| 完整局 / 混合局 | SKIPPED：超出 B02 必须范围；旧脚本依赖好友房 DOM |

旧脚本前置（供 B03/W01）：

- 打开 `http://127.0.0.1:5085/4/`
- 点击「游客登录」
- 房主 `#create`，其他人填 `#code` 后 `#join`，再点 `#ready`
- 监听 `ROOM` / `ROOMREAD`
- 注入 `latest.js` 探针并改写 `requestAnimationFrame`
- 默认 12 倍速；`--realtime` 才是正常速度
- 终局后断言回到原房间号

这些步骤不能直接当作新 L0000 大厅测试。

## 10. K6 静态清场快照

本卡只记录命中，不清零。

| 命令 | 退出码 | 结果 |
|---|---|---|
| `git diff --check` | 0 | 仅有 `TRACKER.md` 的 LF/CRLF 提示 |
| `git status --short` | 0 | 见第 1 节；结束时另有未跟踪 evidence 与 `.local-tests/` |
| `git diff 0c178ea -- Facts/Desktop4K/Origin/` | 0 | 无差异 |
| 第一组 `rg` 旧 Windows 协议符号 | 0 | 169 行，19 个文件 |
| 第二组 `rg` 平台/房间/变体符号 | 0 | 98 行，15 个文件 |

第一组命中文件：`CMakeLists.txt`、`application.cpp`、`platform_session_check.cpp`、`network_client.*`、`network_protocol*`、`offline_lobby_view.*`、`online_actions.*`、`online_game.*`、`online_sequencer.cpp`、`platform_wire.*`、`settlement.cpp`、`table_event.hpp`。

第二组命中文件：`lan.js`、`Program.cs`、`ServerSettings.cs`、`JsonStore.cs`、`MatchPresentation.cs`、`Platform.Tables.cs`、`Platform.cs`、`Platform.Commands.cs`、`lobby_view.cpp`、`network_protocol.cpp`、`network_client.hpp`、`network_client.cpp`、`online_sequencer.cpp`、`platform_wire.cpp`、`variant_state.cpp`。

保留项说明（基线，不是清场完成）：

- `VGO`/`VSTATE`/`VACT` 仍是四川/国标现行协议
- `JsonStore` 仍是在线存储
- `Matchmake(` 仍是旧公共队列/好友房成桌
- `MatchWaitMs` 仍用于好友房等待
- Windows `RESUME` 日志字符串 `ONLINE RESUME PREPARATION` 与平台 `RESUME` 命令同时存在，后续清场要分开判断
- 官方路径测试仍使用原版标签，不能按第二组命中直接删除

## 11. 旧测试到后续测试的映射

标记约定：`SESSION` = 旧平台握手；`好友房` = ROOM/练习面板/准备/解散；`竞赛` = C 大厅；`机器人` = 公共队列单真人补“人机”或规则层 `ChooseBotAction`。

### 11.1 服务端入口

| 旧测试 | 文件 / 注册 | 当前结果 | SESSION | 好友房 | 竞赛 | 机器人 | 后续映射 |
|---|---|---|---|---|---|---|---|
| MCR 130 手计分 | `VariantChecks.Scoring` | PASS | 否 | 否 | 否 | 否 | V01/V02 保留规则对照 |
| 四川/国标 8 局重放 | `VariantChecks.Games` | PASS | 否 | 否 | 否 | 规则层选动作 | V02/V04 改为逐动作协议，规则层选动作可留 |
| 四川专项 6 组 | `SichuanChecks.Run` | PASS | 否 | 否 | 否 | 规则层 | 保留为规则测试 |
| 立直 3/4 人各 6 seed | `Program.Rules` | PASS | 否 | 否 | 否 | `ChooseBotAction` 推演 | 保留规则；oracle 需 `-NativeReference` |
| TCP 目录、幂等开房、单人开桌、JSON 持久化、重启 REINIT、EXIT | `Program.Integration` | PASS | 是：HELO/CAPS/SESSION | 是：`ROOMCREATE`/`JOIN t=room,0` | 否 | 房间路径可不满员等待；本用例 `MatchWaitMs=0` | I01 删除旧握手；Q03 将好友房改为拒绝；恢复改走 A03 原版序列 |
| 原版大厅 TCP：跨档预约、资格、竞赛报名/截止、取消与 GO、重连 | `OriginLobbyChecks` | PASS | 是 | 否 | 是 | 断言段位桌不补机器人 | Q02/Q03 保留并改 FIFO；竞赛用例在 Q03 映射为拒绝或注明退役 |
| 竞赛终局、牌谱、返 C 大厅、重启 | `FinishContest` + 重启断言 | PASS | 是 | 否 | 是 | 夹具用规则层动作生成终局 | Q03：竞赛入口退役后改为拒绝；恢复样本可留给 A03 |
| XML resume、SWITCHPANEL、logout | `PlatformProtocolChecks` 前半 | PASS | 是：CAPS/SESSION/`resume_token`/`RESUME` | 是：`SWITCHPANEL practice` | 否 | 否 | A01/I01 删除 SESSION/RESUME；W01 删除 lan.js 同类路径 |
| WebSocket 扁平 JSON、Z、好友房 | `PlatformProtocolChecks` | PASS | 是 | 是：`ROOMCREATE` | 否 | 否 | W01 保留扁平 JSON 与 Z，删除好友房；A01 改原版握手 |
| XML `JOIN t=0,103` 三麻整局 | `PlatformProtocolChecks` | PASS | 是 | 旧公共队列 | 否 | 是：公共队列 1 真人 + 人机 | Q03 后改为 L0000 真人桌；不得再靠机器人开桌 |
| XML `JOIN t=0,101` 四麻、REINIT、隐私 | `PlatformProtocolChecks` | PASS | 是：含 `resume_token` | 旧公共队列 | 否 | 是 | A03 保留 REINIT/隐私；匹配改 FIFO |
| 四人四川好友房、同步换牌定缺、过半解散 | `Program.Multiplayer` | PASS | 是 | 是：`ROOMCREATE`/`ROOMJOIN`/`EXITVOTE` | 否 | 否：四真人 | Q03/V04：好友房与解散投票退役；变体改独立测试桌工厂 |
| 真实进程启停、Unicode 路径、损坏 state 拒绝 | `Program.Lifecycle` | PASS | 否 | 否 | 否 | 否 | D03 后改为 SQLite 损坏拒绝；启停保留 |

### 11.2 Windows / 跨语言

| 旧测试 | 入口 | 当前结果 | SESSION | 好友房 | 竞赛 | 机器人 | 后续映射 |
|---|---|---|---|---|---|---|---|
| `client_presenter` | CTest | PASS | 否 | 否 | 否 | 否 | C03 后保留动画/几何 |
| `client_phase_d` | CTest | PASS | 否 | UI 含练习/房间号状态 | 否 | 否 | L01 删除自建房间设置；设置存储可留 |
| `client_offline_lobby` | CTest | PASS | 夹具 HELO `TENHOU-PLATFORM` | 否 | 是：夹具进 C 大厅 | 否 | L01/A02 改原版 HELO；竞赛夹具随 Q03 调整 |
| `client_official_captures` | CTest | PASS | 否：官方路径 | 含官方个室/练习回放 | 否 | 否 | 必须保留官方离线夹具 |
| `client_text_composition` | CTest | PASS | 否 | 否 | 否 | 否 | 保留 |
| `client_text_catalog` | CTest | PASS | 否 | 否 | 否 | 否 | 保留 |
| `client_variants` | CTest | PASS | 否 | 否 | 否 | 否 | V03 改为增量状态 |
| `client_presentation` | CTest | PASS | 夹具含平台 HELO | 含练习退出 | 是：恢复竞赛结算 | 否 | C03/L01 更新夹具，保留演出 |
| `client_resources` + 发布目录资源检查 | CTest 与 K3 第二条 | PASS | 否 | 否 | 否 | 否 | 保留 |
| `tenhou_protocol_check` 队列 101/201/301 | K4 | PASS | 走当前 native 登录 | 公共队列 | 否 | 是 | C02/L01 改原版预约；V04 变体不再走旧队列号 |
| `tenhou_protocol_check --service` | K4 / OriginLobby | PASS | 是 | 否 | 否 | 断言无“人机”名 | Q02 后继续作为真人段位交接 |
| `tenhou_protocol_check --service-return` | K4 | PASS | 是 | 否 | 是：回到 `C00112233` | 否 | Q03 后退役或改 L0000 返厅 |
| `tenhou_platform_session_check` | 已构建，未跑 | SKIPPED | 是：保存 resume | 是：切练习、开好友房 | 否 | 练习局依赖公共/练习队列补位 | C01 起改为原版登录；好友房步骤删除 |
| `match-test.cjs` 三麻/四麻 | 未跑 | SKIPPED | Web 游客 + lan.js SESSION | 是：创建/加入/准备/回房 | 否 | 满员真人，不靠机器人 | B03 拆驱动；W01 改 L0000 |

### 11.3 依赖汇总

必须带着旧前置才能在基线复现的测试：

- **SESSION / CAPS / resume_token / RESUME**：`Program.Client.Login`、`PlatformJsonChecks`、`OriginLobbyChecks`、`platform_session_check`、`lan.js`、Windows `network_client` 自建路径
- **好友房**：`Integration`、`Multiplayer`、`PlatformProtocolChecks` 的 WebSocket 段、`platform_session_check`、`match-test.cjs`、`phase_d_check` 的房间号 UI
- **竞赛**：`OriginLobbyChecks`、`offline_lobby_check`、`presentation_check` 的恢复竞赛结算、`--service-return`
- **机器人**：`Rules`/`VariantChecks` 的规则推演；`PlatformProtocolChecks` 与 `client_protocol_check` 的 101/103/201/301 公共队列；`Matchmake()` 对 `Room==0` 只取 1 名真人

FIFO 对照：当前 `MatchmakeOrigin()` 仍按访客字典加全量分组排序，并由 `TickOrigin()` 调用。这与 FIFO.md 的独立队列尚未对齐，留给 Q01/Q02。基线测试通过只说明旧行为可运行。

## 12. 原有失败与最小复现

本轮实际执行的 K1 构建、K2、K3、K4 **没有失败用例**。

已记录的非通过项：

| ID | 类型 | 命令或对象 | 退出码 | 原因 | 最小复现 |
|---|---|---|---|---|---|
| T-GetFileHash | 工具缺口 | `Get-FileHash .\Facts\Desktop4K\Origin\1141.js -Algorithm SHA256` | 1 | 当前 shell 无此 cmdlet | 在同一 PowerShell 重跑该命令 |
| T-Oracle | 跳过 | `--oracle` / `-NativeReference` | — | K1 未要求生成 oracle | 需另跑 `.\Build-Tenhou.ps1 -Target Server -Tests -NativeReference` |
| T-PlatformSession | 跳过 | `tenhou_platform_session_check.exe` | — | 不在 CTest；需要活服务和隔离目录 | 用隔离配置启动本地服务后按 TESTS.md 调用 |
| T-K5-Match | 跳过 | `match-test.cjs` | — | B02 不跑完整局；脚本依赖好友房 | 留给 B03 |
| T-Wwwroot-Tests | 观察 | K2/K4 日志 | 0 | `-Tests` 产物不含 Desktop 快照 | 查看 `build/Tenhou.Server.Tests/wwwroot` |

没有为通过基线而修改生产代码、删除测试或放宽资格。

## 13. 未验证范围

- 真实 Windows 客户端整局、真实 Desktop 4K UI 整局、混合桌
- 官方服务器连接
- SQLite / 迁移
- 新 FIFO 不变量 F01–F16
- `-NativeReference` 规则对照
- `web-test.cjs`
- 生产服务端本轮重新构建后的启动

## 14. 本卡写入

- `docs/regression/evidence/baseline.md`（本文件）
- `docs/regression/evidence/B02.md`
- `docs/regression/evidence/server.isolated.template.json`
- `.local-tests/logs/` 下的命令日志（未跟踪，不含凭据）
