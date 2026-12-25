# 四川契约向量

规则 `sichuan-bloodbattle`。名字是测试夹具字面量。CURRENT 帧来自本卡隔离测试 `VariantChecks` seed 0 与规则投影，只作现状对照。契约目标帧是 V02/V03 的共同输入，待协议所有者确认。

实体范围 `0..107`。分数为完整点。契约座位为相对座位；下列 CURRENT 帧仍是绝对座位。

## S-GO / S-UN

契约：

```text
S→C  <GO rule="sichuan-bloodbattle" table="fixture" />
C→S  <GOK />
S→C  <UN n0="测试玩家" n1="好友甲" n2="好友乙" n3="好友丙" />
```

CURRENT：

```text
S→C  <UN … />
S→C  <VGO rule="sichuan-bloodbattle" title="四川麻将 · 血战到底" table="fixture" n0="测试玩家" n1="好友甲" n2="好友乙" n3="好友丙" />
C→S  <GOK />
```

原版不能只靠 `GO type` 表达四川规则，故 `rule` 为扩展。`GOK`/`UN` 复用原版。

## S-INIT / 换三张

CURRENT 开局，seat 0，第 1 局顺时针换三张：

```text
phase=exchange
hand0=10,11,25,26,54,71,72,74,78,82,91,95,105
deal0=78,25,105,72,95,91,82,71,54,10,74,26,11
scores=50000,50000,50000,50000
wall_total=108
hidden1=hidden2=hidden3=13
无 hand1/hand2/hand3
actions 含 exchange:10,11,25
```

契约 INIT：

```text
S→C  <INIT hai="10,11,25,26,54,71,72,74,78,82,91,95,105" oya="0" scores="50000,50000,50000,50000" wall_total="108" hand_number="1" total_hands="8" />
```

契约换牌命令：

```text
C→S  <EXCHANGE hai0="10" hai1="11" hai2="25" />
```

CURRENT 反向命令：

```text
C→S  <VACT table="fixture" window="1" kind="exchange" tiles="10,11,25" />
```

原版无换三张，不能复用 `N`。

## S-DINGQUE

CURRENT 换牌完成后，seat 1 看见：

```text
phase=missing
missing0=-1
missing1=-1
actions=dingque:0;dingque:1;dingque:2
```

契约：

```text
C→S  <DINGQUE suit="1" />
```

拒绝：

```text
C→S  <DINGQUE suit="3" />
```

四家提交前，他家缺门不得公开。公开后才能进入摸打。

## S-DRAW / S-DISCARD

定缺完成后进入摸打。普通动作复用原版标签。

契约示例：

```text
S→C  <T86 t="…" />          # 仅当本家摸到 86；他家见无实体摸牌标签
C→S  <D p="26" />
S→C  <D26 />
```

CURRENT 在舍牌后仍发送整帧 `VSTATE`，`events` 含 `10:draw:0:86:-1;11:discard:0:26:-1`。普通出牌不得继续依赖这帧。

拒绝：`<D p="108" />`，四川无字牌。

## S-N

```text
C→S  <N type="1" hai0="4" hai1="5" />
C→S  <N type="2" />
C→S  <N type="4" hai="2" />
C→S  <N type="5" hai="3" />
C→S  <N />
S→C  <N who="…" m="…" />
```

拒绝四川吃：`<N type="3" … />`。

## S-WIN / 血战继续

CURRENT 第 4 局不换牌。seat 0 自摸实体 53，1 翻底和，三家各付 1000，本手退场，牌局继续：

```text
scores=53000,49000,49000,49000
retired0=1
winning0=53
hand0=0,4,8,12,16,20,24,28,32,40,44,48,52
phase=turn
turn=1
actions=""          # 退场本家
receipt0_who=0
receipt0_from=0
receipt0_tile=53
receipt0_fan=1
receipt0_patterns=底和
receipt0_points=1000
receipt0_delta=3000,-1000,-1000,-1000
events 含 7:tsumo:0:53:0;8:draw:1:-1:-1
```

契约请求：

```text
C→S  <N type="7" />
```

契约投影不得使用会结束本局的原版 `AGARI`。扩展和牌帧必须能表达 `continue=1` 与退场。

## S-DRAWGAME / 查叫

CURRENT 荒牌收据：

```text
phase=ended
result=牌墙摸完，未和玩家已查花猪、查大叫；未听及花猪退税。
receipt*_who=-1
receipt*_revealN=未和者手牌
```

原版 `RYUUKYOKU` 不能表达花猪、查大叫和退税，故流局结算单列扩展。非终局反向命令仍是 `<NEXTREADY />`。

## S-RECOVERY

CURRENT：

```text
S→C  <RESTORE />
S→C  <VSTATE … 当前可见快照 … />
S→C  <RESTORED />
```

契约：恢复快照单列，必须隐藏他家手牌、他家摸牌、未公开定缺、他家暗杠实体。恢复完成前拒绝 `<D p>` / `<N>` / `<EXCHANGE>` / `<DINGQUE>`。恢复不是普通动作通道。

原版 `SAIKAI`/`REINIT` 不能单独承担四川恢复。

## S-END

CURRENT seed 0 八局终局：

```text
phase=complete
hand_number=8
total_hands=8
scores=-10000,15000,108000,87000
```

终局单列。普通摸打帧不得夹带终局 `owari`。

## S-ACTIONS

普通舍牌授予必须能在增量摸牌后提交 `<D p>`，不必重收全桌状态。换牌与定缺授予走扩展，不走原版 `t` 位。退场席授予为空。
