# 国标契约向量

规则 `guobiao`。默认 `flowers=1`，`wall_total=144`。名字是测试夹具字面量。CURRENT 帧来自本卡隔离测试 `VariantChecks` seed 0。

普通实体 `0..135`。花牌只接受 `136..143`。分数为完整点，允许非百倍数。

花牌编号：

| 实体 | 花 |
|---|---|
| 136 | 梅 |
| 137 | 兰 |
| 138 | 竹 |
| 139 | 菊 |
| 140 | 春 |
| 141 | 夏 |
| 142 | 秋 |
| 143 | 冬 |

拒绝 `135`、`144` 以及任何未列编号。官方花牌编号 UNKNOWN。

## G-GO / G-UN

```text
S→C  <GO rule="guobiao" table="fixture" />
C→S  <GOK />
S→C  <UN n0="测试玩家" n1="好友甲" n2="好友乙" n3="好友丙" />
```

CURRENT 使用 `<VGO rule="guobiao" …/>`。

## G-INIT / G-FLOWER

CURRENT seed 0 开局，seat 0：

```text
wall_total=144
scores=0,0,0,0
hand0=32,39,62,65,91,92,95,104,107,109,121,122,126,134
deal0=104,32,122,95,126,121,107,91,65,39,92,134,62
drawn0=109
flowers0=140
flowers1=143,142
flowers2=141,136
flowers3=139
events=
1:flower:0:140:-1
2:flower:2:141:-1
3:flower:1:143:-1
4:flower:2:136:-1
5:flower:1:142:-1
6:flower:3:139:-1
7:draw:0:109:-1
8:start:0:-1:-1
```

seat 1 看见同一组补花，但 `draw:0` 的实体为 `-1`。

契约：

```text
S→C  <INIT hai="32,39,62,65,91,92,95,104,107,121,122,126,134" oya="0" scores="0,0,0,0" wall_total="144" hand_number="1" total_hands="1" />
S→C  <FLOWER who="0" hai="140" />
S→C  <T109 />
```

他家补花同样发 `<FLOWER who="{相对}" hai="{136..143}"/>`。补花无反向命令。禁止 `<T140/>`、`<N type="10"/>`、`<DORA hai="140"/>`。

`hai` 与 `deal` 不得含 `136..143`。

## G-DRAW / G-DISCARD

```text
S→C  <T109 />
C→S  <D p="32" />
S→C  <D32 />
```

他家摸牌不给实体。普通动作不依赖全量 `VSTATE`。

## G-N

国标复用吃：

```text
C→S  <N type="3" hai0="8" hai1="12" />
C→S  <N type="1" hai0="4" hai1="5" />
C→S  <N type="2" />
C→S  <N type="4" hai="2" />
C→S  <N type="5" hai="3" />
C→S  <N type="6" />
C→S  <N type="7" />
C→S  <N />
```

CURRENT claims 帧在 seat 0 舍 `39` 后进入 `phase=claims`。契约在该舍牌增量帧后授予可响应席，不重发全桌快照。

## G-WIN

CURRENT seed 0 终局，seat 0 荣和实体 88：

```text
phase=complete
scores=50,-8,-34,-8
receipt0_who=0
receipt0_from=2
receipt0_tile=88
receipt0_fan=26
receipt0_patterns=七对;缺一门;花牌
receipt0_pattern_values=24,1,1
receipt0_points=50
receipt0_delta=50,-8,-34,-8
receipt0_hand=62,63,88,91,92,95,104,107,121,122,128,130,132,134
flowers0=140
winning0=88
```

`50` 与 `-8` 不能写成原版百点 `sc`。契约和牌投影用完整点，不复用 `AGARI yaku/ten`。

请求：

```text
C→S  <N type="6" />
```

国标一盘只有一位和牌者，`continue=0`。

## G-DRAWGAME

荒牌不转移点数。VariantChecks seed 1–3 终局分数保持 `0,0,0,0`。CURRENT 不亮荒牌手牌。不扩写亮听。

## G-RECOVERY

CURRENT 与四川相同：`RESTORE` → 当前 `VSTATE` → `RESTORED`。契约恢复快照必须包含各席公开花牌 `136..143`，隐藏他家手牌与他家摸牌。恢复完成前拒绝动作。原版 `REINIT` 无花牌字段，不能单独复用。

## G-END

终局单列。seed 0 在一盘练习选项下，和牌即 `complete`。默认 16 盘时，非最后一盘和牌后走 `<NEXTREADY />` 再开下一盘。

## G-ACTIONS

普通出牌授予应允许直接提交 `<D p>` / `<N>`。八番起和由服务端决定，客户端不自行授予 `<N type="6|7"/>`。
