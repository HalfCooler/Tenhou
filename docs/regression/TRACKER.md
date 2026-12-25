# 实施台账

由集成人单写。初始状态全为 TODO，任务卡已编写不代表实现已完成。启动时填执行者和基线，完成后填结果版本及报告相对链接。跨轮保留上次记录。不可仅凭提交消息置 DONE。

| ID | 组 | 任务 | 前置 | 角色 | 状态 | 执行者与版本 | 证据或阻塞 |
|---|---|---|---|---|---|---|---|
| B01 | P0 | 冻结两端消息表 | — | 协议 | DONE | swarm-B01 @ c42024e；集成人审查 2026-12-24 | [frames.md](evidence/frames.md)、[B01.md](evidence/B01.md)、fixtures/。抽查 8 份抓包、1141.js AUTH 缺失、lan.js 原文转 Z、Windows AUTH/PXR 分支均相符。Web 官方帧序等 UNKNOWN 保留，不阻塞本地兼容实现 |
| B02 | P0 | 固定构建基线 | — | 验证 | DONE | swarm-B02 @ c42024e；集成人复测 2026-12-24 | [baseline.md](evidence/baseline.md)、[B02.md](evidence/B02.md)。集成人复跑 K2=36 PASS、K3=9/9+资源检查、K4=54 PASS，退出码 0。Get-FileHash 缺失已用 .NET SHA256 复核。旧生产 DLL 时间戳早于本轮 -Tests，K5 需另编非测试产物 |
| B03 | P0 | 从好友房脚本拆出测试驱动 | B01 | Web | DONE | swarm-B03 @ c42024e + B01；集成人复测 2026-12-24 | [web-baseline.md](evidence/web-baseline.md)、[B03.md](evidence/B03.md)。集成人复跑：房号参数退出 1；lobby-test 缺入口退出 1 且未回退好友房；旧 match-test 三麻退出 0，6 局、REINIT 1、BYE 3。旧路径是好友房驱动测试，不是 L0000 或真实 UI |
| C01 | P1 | 删除旧网络入口 | B01 B02 | Windows | DONE | swarm-C01 @ c42024e + B01/B02；集成人复测 2026-12-24 | [C01.md](evidence/C01.md)。集成人重编 Windows 测试与客户端：offline 分帧/凭据通过，CTest 9/9，资源检查通过，`--legacy-service` 以退出码 1 拒绝。platform_wire 仅暂留 C02 仍引用的 Barrier/StructuredAction |
| C02 | P1 | 删除旧对局状态与动作编码 | C01 | Windows | DONE | swarm-C02 @ c42024e + C01；集成人复测 2026-12-24 | [C02.md](evidence/C02.md)。集成人重编后 `--offline` 10 组 XML 夹具通过，CTest 9/9，资源检查通过。写集内已无 structured 分派。`NetworkMessage::structured` 与 TableEvent 动画字段留给 C03 |
| C03 | P1 | 移除结构化动画路径 | C02 | Windows | DONE | swarm-C03 @ c42024e + C02；集成人复测 2026-12-24 | [C03.md](evidence/C03.md)。集成人重编后 presenter/presentation 通过，CTest 9/9，C02 `--offline` 通过。sequencer 已无 TableEvent。REINIT 不重播历史动画，正常 INIT 开场 |
| C04 | P1 | 删除文件并封闭旧入口 | C03 | Windows | DONE | swarm-C04 @ c42024e + C03；集成人复测 2026-12-24 | [C04.md](evidence/C04.md)。旧文件已删，K6 第一组无命中。集成人此前 K1=0。本轮复跑 K3=9/9 + 资源检查，K6 第一组退出码 1。A01 返工后隔离 K4 退出码 0：native 101/201/301 与 ranked handoff 通过。K6 第二组旧握手/房间/变体命中留给 A02/L01/W01/I01/V01 |
| D01 | P2 | 建立 SQLite 模型 | B02 | 存储 | DONE | swarm-D01 @ c42024e + B02；集成人复测 2026-12-24 | [D01.md](evidence/D01.md)。集成人复编服务端与独立 runner，7 项 PASS。在线仍走 JsonStore。Q01 完成后已登记进 Program.cs，隔离 K2 退出码 0 |
| D02 | P2 | 离线迁移旧数据 | D01 | 存储 | DONE | swarm-D02 @ c42024e + D01；集成人复测 2026-12-24 | [migration.md](evidence/migration.md)、[D02.md](evidence/D02.md)。集成人复跑 10 项 PASS。真实 B03 副本 preview/import 退出码 2，好友房保持 legacy_room 并阻止切换；源哈希不变；拒绝写入 build 数据目录。当前真实样本均不可切换 |
| D03 | P2 | 切换在线读写和故障恢复 | D02 | 存储 | DONE | swarm-D03 @ c42024e + D02；集成人复测 2026-12-24 | [D03.md](evidence/D03.md)。集成人复跑隔离 K2 退出码 0，含 D03 五类检查：JSON 目录拒绝、提交前无桌、提交后重启同席、重复结算一次、重启恢复墙牌座位时钟。真实样本哈希未变。运行时已走 SQLite，JsonStore 仅留离线导入 |
| A01 | P3 | 实现自建身份和原版握手 | B01 D03 | 认证 | DONE | swarm-A01 返工 @ c42024e + B01/D03；集成人复测 2026-12-24 | [A01.md](evidence/A01.md)。生产 TCP 默认仍回 `TENHOU-PLATFORM`+CAPS，现役 `tid=w0` 兼容用例通过。原版 Windows HELO/AUTH/PXR 保留，仅隔离测试打开 `AllowOriginWindowsHelo`。集成人重编 `.local-tests/a01-c04-integrator` 后复跑隔离 K2=0、K4=0。A01 登录正反例全部通过。官方 AUTH/发证/Web 帧序仍 UNKNOWN。A02 切换客户端后须把生产默认改到原版 Windows HELO |
| A02 | P3 | Windows 接入原版登录与资料 | A01 C04 | Windows | DONE | swarm-A02 @ c42024e + A01/C04；集成人复测 2026-12-24 | [A02.md](evidence/A02.md)。集成人重编服务端测试、Windows 测试后：隔离 K2=0，K3=10/10 + 资源检查，A02 离线与隔离实服登录/拒绝/重复登录/同名不同 ID 通过。自建路径拒绝平台 HELO，无 CAPS 兜底。隔离 K4=1：原版登录后探针仍等旧 `catalog_ready`，停在 LN。native 整局挂到 L01/I01。官方 AUTH/发证仍 UNKNOWN |
| A03 | P3 | 恢复原桌与未决动作 | A02 | 恢复 | DONE | swarm-A03 返工 @ c42024e + A02；集成人复测 2026-12-24 | [A03.md](evidence/A03.md)。集成人重编 `.local-tests/a03-rework-integrator` 后隔离 K2=0，K3=11/11 + 资源检查。K2 实际打出：终局提交后 gpid 回大厅、出牌前后、REACH 与 D 之间、鸣牌、拔北、抢杠。恢复后核对点棒/牌河/立直/副露/宝牌/本场/供托/手番。Web 官方恢复帧序仍 UNKNOWN，W01 后复测。K4 native 整局仍挂 L01/I01 |
| Q01 | P4 | 实现独立 FIFO 调度器 | B01 B02 | 匹配 | DONE | swarm-Q01 @ c42024e + B01/B02；集成人复测 2026-12-24 | [Q01.md](evidence/Q01.md)。集成人复跑独立入口 ALL，15 项 PASS。已登记 Program.cs；隔离 K2 含存储 7 项与 FIFO 15 项，退出码 0。F13/F14 与 MatchmakeOrigin 接线留给 Q02/I01 |
| Q02 | P4 | 接管 MatchmakeOrigin 与容量释放 | Q01 A03 | 匹配 | DONE | swarm-Q02 @ c42024e + Q01/A03；集成人复测 2026-12-24 | [Q02.md](evidence/Q02.md)。集成人重编 `.local-tests/q02-integrator` 后隔离 K2=0。无 Tick 驱动实际打出 PASS F01–F12、F15、F16；F16 四种子各 1000 事件。`TickOrigin` 不再定时凑桌。成桌仍走 D03 `CommitTable`，提交失败不发 GO。F13/F14 留给 I01。旧房间匹配留给 Q03 |
| Q03 | P4 | 只开放 L0000 | Q02 | 大厅 | ACTIVE | swarm-Q03 @ c42024e + Q02；集成人复测 2026-12-25 | [Q03.md](evidence/Q03.md)。集成人重编 `.local-tests/q03-integrator` 后隔离 K2=0：原版无 rid 的 `JOIN t=0,1/0,17`、F14、错误桌型/资格/取消重排/返厅再预约、旧房间与练习队列拒绝均通过。OriginLobbyChecks 未删。联调未过：K4 `--service native_1_0` 被拒「请输入 19 位登录 ID 或 NoName」；实况 GO 为 `lobby="L0000"`，原版样本是 `lobby="0"`。Q03 未 DONE，已退回返工 |
| L01 | P4 | Windows 原版大厅与返厅 | A03 | Windows | REVIEW | swarm-L01 @ c42024e + A03；集成人复测 2026-12-25 | [L01.md](evidence/L01.md)。K3 此前 12/12。Q03 后隔离 K4=1：`OriginLobbyChecks` 仍用 `native_*` 非 19 位账号启动 `--service`，探针未进入原版预约。L01 未 DONE |
| W01 | P4 | 移除 Desktop 好友房和握手模拟 | B03 A03 | Web | REVIEW | swarm-W01 @ c42024e + B03/A03；集成人复测 2026-12-25 | [W01.md](evidence/W01.md)。隔离 `w01-check` 再跑退出码 0。合格 ID 已能发出 `JOIN t=0,81` 并收到 GO，不再报 `Invalid field: rid`。`lobby-test.cjs` 退出码 1：GO `lobby="L0000"`，驱动按原版要求 `lobby="0"`。1141 已进入 Round 1，但预约至返厅未完成。W01 未 DONE |
| I01 | P4 | 原子切换并删除旧平台协议 | Q03 L01 W01 | 集成 | TODO | — | — |
| V01 | P5 | 冻结变体字段契约 | B01 C04 | 变体 | DONE | swarm-V01 @ c42024e + B01/C04；集成人审查 2026-12-24 | [variants.md](evidence/variants.md)、[V01.md](evidence/V01.md)、fixtures/variant-*.md。集成人复跑 `tenhou_variant_check` 退出码 0，并复跑 `.local-tests/v01-dump`：原版 D/N 往返与花牌/越界拒绝全部通过。ui-fixtures 与四川开局、血战退场、荒牌、终局及国标开局/终局样例相符。普通动作目标路径不依赖全量 VSTATE；CURRENT 仍走 VGO/VSTATE/VACT。扩展标签用名保持 HYPOTHESIS。官方变体协议与花牌编号 UNKNOWN。集成人确认本契约为 V02/V03 共同输入 |
| V02 | P5 | 服务端逐动作投影和解码 | V01 I01 | 变体服务 | TODO | — | — |
| V03 | P5 | Windows 增量状态与动作 | V01 I01 | 变体客户端 | TODO | — | — |
| V04 | P5 | 闭合变体双向链路 | V02 V03 | 集成 | TODO | — | — |
| E01 | P6 | 完整发布矩阵 | V04 | 验证 | TODO | — | — |
| E02 | P6 | 交付与回滚演练 | E01 | 集成 | TODO | — | — |

## 决策变更

新增记录使用 日期 / 任务 / 原行为 / 新行为 / 依据 / 受影响测试 / 审核者。不得覆盖历史条目。

- 2026-12-24 / A01 / 全部 TCP `tid=w0` HELO 走原版 Windows 路径 / 生产默认 TCP 仍回 `TENHOU-PLATFORM`+CAPS；原版 Windows 处理保留，仅隔离测试打开 `AllowOriginWindowsHelo` / 现役 Windows 客户端在 A02 前固定发送 `tid=w0` 并期待 CAPS；K4 曾失败 / `NativeTidHeloKeepsPlatformHandshake`、隔离 K2、隔离 K4 / 集成人
- 2026-12-24 / 集成 / `.gitignore` 增加 `tests/`，新测试文件对 git 不可见 / 只忽略 `.local-tests/`，恢复新测试文件可见 / 交付必须包含 D01/D02/Q01/D03/A01 新增测试 / `git status --short -- Tenhou.Server/tests` / 集成人
- 2026-12-24 / V01 / 变体普通动作与恢复均走 CURRENT `VGO`/`VSTATE`/`VACT` / 冻结目标契约：普通摸打与 N 复用原版标签，定缺/换三张/补花/血战续行/结算/恢复单列扩展；扩展用名待实现验证 / 任务卡要求先冻结共同向量，官方无四川国标协议 / `tenhou_variant_check`、v01-dump 往返、ui-fixtures 对照 / 集成人
- 2026-12-24 / A02 / 生产 TCP `tid=w0` 回 `TENHOU-PLATFORM`+CAPS / 生产 TCP `tid=w0` 回原版 Windows HELO/AUTH/PXR；无 `tid` 的旧握手保留到 I01 / A02 切换 Windows 自建登录 / A01AuthChecks、隔离 K2、K3、实服登录 / 集成人
- 2026-12-24 / A02 / K4 native 探针走旧公共队列整局 / A02 后 K4 失败：原版登录进入 LN，探针仍等 `catalog_ready`。native 整局挂到 L01/I01，不把该失败写成 A02 登录回退 / 计划规定 P3/P4 对端整局在 I01 验收 / 隔离 K4 退出码 1，错误 `Receive failed after LN` / 集成人
- 2026-12-24 / A03 / 恢复窗口测试在随机牌山未出现时跳过 / 固定牌山确定性覆盖出牌、立直、鸣牌、拔北、抢杠和终局提交后；`TestForcedWall` 仅测试注入，Start 后清空 / 任务卡要求覆盖这些窗口，跳过不算验收 / 隔离 K2 实际打出对应 PASS 行 / 集成人
- 2026-12-25 / Q03 / 隔离 K2 已通过原版 JOIN.t 与 F14 / Q03 退回 ACTIVE：K4 探针账号仍是 `native_*`，L0000 的 GO `lobby` 仍发内部名 `L0000` 而非原版 `0` / L01 要求 K4，W01 要求预约至返厅；B01 样本 GO `lobby="0"` / 隔离 K2=0，隔离 K4=1，`lobby-test.cjs` 退出码 1 / 集成人

## 交接记录模板

复制到 evidence/任务编号.md。避免写入真实身份、目录中的凭据和原始连接转储。

```text
任务与结果状态 =
起始版本 / 工作区差异 / 结果版本 =
实际读写文件 =
完成的行为与不变量 =
测试名 / 命令 / 环境 / 退出码 / 通过、失败、跳过数 =
输入样例与期望 / 实际 / 证据路径 =
尚未验证的行为与原因 =
未解决依赖 / 最小复现 / 下一步 =
新接口及接手任务 =
审核者 / 合并后复测 =
```
