# 2026-12-25 停机交接与独立复查入口

**暂停实施。下一轮先审查，特别是测试是否能证明其声明。** 先读本页、[台账](TRACKER.md) 的 Q03/L01/W01 和下面列出的函数。无需一开始加载全部证据、原版脚本或整份 diff。原计划中的自动分派提示暂不执行。

## 版本和范围

- 分支 origin-xml。原 XML 设计基线 0c178ea，蜂群开工前 c42024e，停机时原样快照 86854e0。两者间 117 个文件，新增 16985 行，删除 3599 行，含 70 个原先未跟踪文件。快照只为复查和恢复，未验收、未推送。后续文档提交只整理交接和 Markdown 换行。
- 10:02 按用户要求停止本轮 Grok、Node、K4 测试宿主及原生探针。未重新执行构建或产品测试。忽略目录 .local-tests 整体移出仓库，本机归档位于 %LOCALAPPDATA%\Tenhou\ReviewArchive\20261225-1002\.local-tests。含本地登录 ID、测试数据库与旧构建，勿上传或直接当新版本运行。新测请使用独立空目录，按 [CHECKS.md](CHECKS.md) 重建。未动原有用户数据和其他共享构建目录。
- 台账历史为 16 DONE、Q03 BLOCKED、L01/W01 REVIEW、6 TODO。历史 DONE 是原执行者记录。I01 的旧平台清理、V02 到 V04 的变体实现、E01/E02 验收交付均未完成。V01 仅有契约。D02 真实旧房间样本仍被拒绝切换，勿用真实数据试迁。

## 证据按时间分开看

| 记录 | 能证明的范围 |
|---|---|
| 首轮 Q03 | 旧 K4 使用 native_* 被拒，Web 对 GO 的大厅标识报错。旧报告保留在 evidence 下 |
| 返工源码 | OriginLobbyChecks 已改用 IssueLocalId，Platform.Tables 的 GO 经 OriginWireLobby 输出。并未证明 Web 整局通过 |
| 上一次 K4 | 用户报告 exit=1。相同日志路径已被新一轮复用，不能据此断言上轮失败原因或认定超时 |
| 09:58 的 q03-rework-k2.txt | 末行为 All checks passed.，属于 Grok 当时的服务端测试 |
| 09:58:16 启动的 q03-rework-k4.txt | type 1、9、17、25 共 14 条原生交接 PASS。末行为 PASS resumed L0000 final action, settlement, return and re-reserve。随后进入 PlayNativeReturn，10:02 人工中止。无完整 K4 通过或自然退出结论 |

## 首轮复查建议

1. **先查测试判据。** 读 Tenhou.Server/tests/src/OriginLobbyChecks.cs 的 OriginLobbyChecks、FinishContest、PlayNativeReturn、PlayRanked、RunOriginClient，以及 Tenhou.Client.Windows/tests/src/client_protocol_check.cpp 的 service 与 service_return。普通探针在初始化后退出。上表末行属于服务端夹具，后面的原生探针另打完整四麻，超时上限 600 秒。检查 FinishContest 最后一个参数 nativeClient is null 对实际断言的影响。C++ 二次预约在 send 后立即打印 PASS 并关连接，没有等待服务器接受。核实有效回执或服务器状态后才能认定复排成功。
2. **区分等待、辅助客户端故障与产品故障。** 检查三名辅助客户端在 TCP 关闭、动作未回执、鸣牌、流局、终局时的状态，尤其 tcp.Available 为零、Task.WhenAny 与取消顺序。尚无死锁定论。先复现固定终局和返厅，再决定是否跑完整 K4。每次单独保存运行编号、版本、退出码、各席最后消息与局数，脱敏。勿重复覆盖失败日志或单纯放宽超时。
3. **核对产品路径。** 对比 Platform.cs、Platform.OriginLobby.cs、Platform.Tables.cs 和 Windows 对应处理，确认身份、GO 大厅号、返厅和预约清理。用新构建独立复测 Desktop 4K 原版预约至返厅，检查 F13/F14 真实混合传输。当前仍含 TENHOU-PLATFORM、CAPS、SESSION，与 I01 尚待清理一致。
4. **独立检查早期成果。** 对照基线检查 Program.cs 的测试删除和注册、PlatformJsonChecks 覆盖、SQLite 提交失败与重启、FIFO 跨队撤票及容量释放、Windows 动画与恢复。按风险列问题、文件行号、复现与证据缺口。审查结果交给用户决定下一步，不直接恢复蜂群。

按需缩小范围，避免一次读取整个仓库。

```powershell
git status --short --branch
git diff --stat c42024e 86854e0
git diff c42024e 86854e0 -- Tenhou.Server/tests/src/Program.cs
rg -n 'PlayNativeReturn|FinishContest|RunOriginClient|PlayRanked' Tenhou.Server/tests/src/OriginLobbyChecks.cs
rg -n 'service_return|requeued|ranked handoff' Tenhou.Client.Windows/tests/src/client_protocol_check.cpp
```
