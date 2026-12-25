# 变体现状夹具（CURRENT）

这些帧来自本卡隔离构建 `.local-tests/v01-tests` 在 `VariantChecks` seed 0 写出的 `ui-fixtures`，以及同规则的 `VariantPresentation.Project`。只描述现状，不得当作官方黄金样本，也不得当作 V02/V03 的目标普通动作路径。

测试名是夹具字面量。无真实账号或凭据。

## 开桌

```text
S→C  <UN … />
S→C  <VGO rule="sichuan-bloodbattle|guobiao" title="…" table="…" n0 n1 n2 n3 />
C→S  <GOK />
S→C  <VSTATE … 全量快照 … />
```

`VSTATE` 每步重发全桌可见状态。`actions` 是本家授予。`events` 是最近最多 32 条 `seq:kind:actor:tile:source`。他家 `draw` 的 tile 为 `-1`。对手暗杠为 `closed_kan:?`。定缺未齐时他家 `missingS=-1`。

## 反向命令

```text
C→S  <VACT table="…" window="…" kind="discard|exchange|dingque|pon|chi|open_kan|closed_kan|added_kan|ron|tsumo|skip" tiles="…" />
```

`dingque` 的 `tiles` 是花色 `0/1/2`。CURRENT 解码拒绝原版 `<D p>` / `<N>`。

局末 `phase=ended` 时客户端另授 `<NEXTREADY />`。`phase=complete` 进入终局。

## 恢复

```text
S→C  <RESTORE />
S→C  <VSTATE … />
S→C  <RESTORED />
```

恢复中客户端拒绝提交。普通对局仍靠后续 `VSTATE` 推进。

## 本卡复核对上的关键现状

| 观察 | 证据 |
|---|---|
| 四川 seed 0 开局 `phase=exchange`，108 张，本家 13 张，他家手牌隐藏 | `ui-fixtures/sichuan-bloodbattle-exchange.txt` 与本卡 dump |
| 定缺未齐时 seat 1 的 `missing0=-1` | 本卡 dump |
| 血战自摸后退场且 `phase=turn` | `sichuan-bloodbattle-retired.txt` |
| 四川荒牌查叫亮牌 | `sichuan-bloodbattle-ended.txt` |
| 四川 seed 0 终局分数 `-10000,15000,108000,87000` | `sichuan-bloodbattle-complete.txt`；VariantChecks 输出一致 |
| 国标开局花牌 `140/143,142/141,136/139`，随后摸 `109` | `guobiao.txt` 与本卡 dump |
| 国标 seed 0 终局 `50,-8,-34,-8`，荣和 88 | `guobiao-complete.txt` |
| 普通 `D` 不能被 CURRENT 变体解码 | 本卡 dump |

完整 CURRENT 快照仍可由集成人复跑 `VariantChecks.Games()` 再生。V01 不把这些长帧提升为契约黄金样本。
