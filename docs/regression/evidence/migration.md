# 旧 JsonStore 离线迁移

本文件记录 D02 导入工具的样本来源、预演结论、导入步骤和回滚方法。在线路径仍走 JsonStore。切换由 D03 负责，本工具不打开用户现有数据库，也不覆盖任何已有库文件。

## 样本来源

先搜索了仓库、`build/`、`.local-tests/`。结果：

| 路径 | 内容 | 是否真实运行产物 |
|---|---|---|
| `Tenhou.Server/data` | 不存在 | — |
| 仓库内 `*.sqlite` | 搜索时不存在用户库 | — |
| `.local-tests/b03/data` | `state.json`、`events.jsonl`、已结束好友房牌谱 | 是，B03 本地三麻好友房跑局 |
| `.local-tests/b03-integrator/data` | 同上，另一轮集成复跑 | 是 |
| `build/Tenhou.Server/data` | `state.json`、`events.jsonl`，一张未完成桌 | 是，构建目录里的本地服务数据 |

未发现带注册账号的真实用户库。注册账号、同名、非 ASCII、可切换段位局使用按当前 `JsonStore`/`ServerState` 结构构造的脱敏夹具。夹具口令哈希为重复十六进制假值，不是真实凭据。

真实样本只读复制到 `.local-tests/d02-*` 后再预演和导入。导入前后源文件哈希保持不变。

### 真实样本哈希（SHA-256）

`.local-tests/b03/data`

- `state.json` `04b50c88210abff291c45d7b8f7fd9c6f239857b06db001aef624e933aeec359`
- `events.jsonl` `bafce62bda92c93a6156959b4f1536b8b210b3b5ea502aba732a296f2f166159`
- `game-bc1d6b963301478db1b423be769625be.json` `f025e5a071c4e8b81e7ce280ef7fa9ae7424151c84d16ccb24b47962c4c843f4`
- `games/bc1d6b963301478db1b423be769625be.xml` `fe8fb0087005eb22cc6b07e7a06ff358857feeb164f83b1c58e89f00d794baf7`

`.local-tests/b03-integrator/data`

- `state.json` `a4f9ef9aa02052d594c7bad1835e826885d5194d7ec80e0b20b7594c5f14846c`
- `events.jsonl` `9ccc595f9bc1f7280900dec751ad289c0601a3150fbb69bb27fc1e2c9a72284f`
- `game-2f5281e8d7d945188583a473a6f81197.json` `c21b05f65fb1e386f0aa1ab964c1112643c4e47a50872269e647469a72638573`
- `games/2f5281e8d7d945188583a473a6f81197.xml` `0c877b73b70200617d20a727540af84fc8199de76ab358a0dca02aee735c316d`

`build/Tenhou.Server/data`

- `state.json` `a2e5eaf7e3e32fe28333fa02fedad4456fedcd60e57ce41fa15f49e0c6529e2a`
- `events.jsonl` `d958edaba28219c3a45b9c9037f30b93471fad5877c933cf30b001998018d9b0`

## 实际文件内容，不是假设

### `state.json`

权威快照。字段与 `ServerState` 一致：`accounts`、`sessions`、`rooms`、`tables`。

- B03 两份样本：`accounts=[]`，6 个游客会话，1 个残留好友房，`tables=[]`。已结束对局不在快照里。
- `build/Tenhou.Server/data`：1 个游客会话，`tables` 中有一张 `standard3`、`ranked=false`、`originLobby=""`、`stage=play`、仅 1 名真人的未完成桌。

会话里保存的是 `token` 和 `resumeTokenHash`，没有恢复口令原文。文档不记录这些值。

### `events.jsonl`

每行只有 `time`、`category`、`count`。类别包括 `ready`、`connected`、`disconnected`、`table_created`、`table_complete`。没有桌号、座位、牌山、命令或分数。**不能用日志重建牌局。** 导入时只计数，不入库。

### 牌谱

已结束对局落在：

- `game-<tableId>.json`：完整 `TableRecord`，含 `humans`、`commands`、`settled=true`
- `games/<tableId>.xml`：立直牌谱，终局带 `owari`

B03 样本的归档桌 `ranked=false`、`originLobby=""`，三名真人均来自好友房会话。导入分类为 `legacy_room`，不标成段位局。`owari` 分数按百分单位还原为点棒，写入 `results`。

四川/国标牌谱格式为 JSON，含 `scores`。本次真实样本中没有变体牌谱。

## 工具

独立项目，不改 `Tenhou.Server.csproj`：

```powershell
dotnet build Tenhou.Server/tools/JsonToSqlite/JsonToSqlite.csproj -c Release -o .local-tests/d02-build
dotnet .local-tests/d02-build/Tenhou.Server.JsonToSqlite.dll preview --source <只读副本> --work .local-tests/d02-preview
dotnet .local-tests/d02-build/Tenhou.Server.JsonToSqlite.dll import --source <只读副本> --work .local-tests/d02-import --output .local-tests/d02-out
dotnet .local-tests/d02-build/Tenhou.Server.JsonToSqlite.dll rollback-drill --source <只读副本> --work .local-tests/d02-rollback
```

约束：

- `--source` 必须是副本。工具再复制到 `--work/source-copy`，只读该副本。
- `--output` 必须是新目录。若目录里已有非本工具清单的数据库，拒绝覆盖。
- 禁止把输出指到 `Tenhou.Server/data` 或 `build/Tenhou.Server/data`。
- 退出码：`0` 可切换，`2` 已预演或已导入但阻止切换，`1` 失败。

## 预演输出

预演打印并写入 `preview.json`：

- 账号、会话、房间、在桌、归档桌、牌谱、日志行数
- 键冲突、丢失引用
- 旧凭据处置：盐和哈希均为 64 位十六进制则等价迁入 PBKDF2-SHA256/210000；否则要求重新发证
- 不支持的活动桌
- 每张桌的分类：`ranked` / `legacy_room` / `practice` / `contest` / `variant`

分类规则：

- `originLobby=L0000` → `ranked`
- 竞赛大厅或其它非空大厅 → `contest`
- 四川/国标 → `variant`
- 好友房座位，或 `ranked=true` 且无大厅号 → `legacy_room`
- 无大厅、未标 ranked、真人数少于座位数 → `practice`
- 其余无大厅满员桌 → `legacy_room`

旧好友房即使 `ranked=true` 也保持 `legacy_room`，不改写成段位局。

## 导入和对账

稳定来源键：

- 注册玩家：规范化登录名
- 游客：会话 `token` 作为 guest identity
- 会话：`sessions.source_token`
- 桌子：旧 `TableRecord.Id`
- 恢复：`resumeTokenHash`

对账项：玩家数、登录名、公开名、战绩、`played`、凭据哈希、牌谱 SHA-256、恢复座位、桌分类、命令条数。

已结束桌从 `game-*.json` 与牌谱导入。仍留在 `state.json` 的未结束桌导入为未结算桌，并绑定恢复座位。`CommitSettlement` 会把已结束桌的 `stage` 写成 `complete`；旧归档里常见的 `stage=play` 且 `settled=true` 按已结算处理。

## 阻止切换的条件

出现下列任一情况时 `switchAllowed=false`，保留原目录：

1. `state.json` 损坏或版本不是 1
2. 登录名、会话 token、恢复哈希冲突
3. 座位、房间、账号引用丢失
4. 注册凭据不能等价迁移，需重新发证
5. 残留好友房
6. 未完成的好友房、练习/旧公共桌、竞赛桌、变体桌
7. 未完成段位桌缺少座位或命令，无法恢复
8. 已结算桌缺少牌谱或终局分数
9. 导入后 `played`、战绩、牌谱或座位对账失败

操作步骤：

- 结清或解散残留房间和未完成的非段位桌，或整目录保留旧库等待处理
- 凭据无法等价迁移时，为对应登录名重新发证，再预演
- 切换前停写 JsonStore，备份原目录
- 回滚时恢复该备份和旧版本程序，不把新库覆盖回用户目录

当前三份真实样本均阻止切换：两份 B03 目录残留好友房，构建目录有未完成练习桌。

## 回滚

`rollback-drill` 在副本上导入到新目录，再删除该输出，并核对副本与源哈希。实测三份真实样本和可切换夹具均恢复成功。原目录未被改写。

## 本轮实测摘要

见 [D02.md](D02.md)。真实样本预演和导入退出码为 2，回滚退出码为 0。可切换脱敏夹具预演、导入、重复导入退出码为 0。
