# 变体原版复用往返向量

这些向量只覆盖已核实的原版立直标签、字段和 `0..135` 实体。它们证明：若四川/国标普通动作复用这些命令，编码后再解码能回到同一规则动作。它们不是官方四川/国标样本。

本卡用当前 `Tenhou.Server.Protocol.Wire.Decode` 实测。`D` 必须只有 `p`。`N` 必须只有原版字段。花牌与越界 type 必须拒绝。

## 正向往返

| ID | 规则动作 | 编码 | 解码结果 | 再编码 |
|---|---|---|---|---|
| R-D0 | discard `[0]` | `<D p="0" />` | discard `[0]` | `<D p="0" />` |
| R-D33 | discard `[33]` | `<D p="33" />` | discard `[33]` | `<D p="33" />` |
| R-D107 | discard `[107]` | `<D p="107" />` | discard `[107]` | `<D p="107" />` |
| R-D135 | discard `[135]` | `<D p="135" />` | discard `[135]` | `<D p="135" />` |
| R-PON | pon `[4,5]` | `<N type="1" hai0="4" hai1="5" />` | pon `[4,5]` | 同左字段 |
| R-CHI | chi `[8,12]` | `<N type="3" hai0="8" hai1="12" />` | chi `[8,12]` | 同左字段 |
| R-KAN | open_kan `[0,1,2]` | `<N type="2" />` | 从当前授予还原 open_kan `[0,1,2]` | `<N type="2" />` |
| R-ANKAN | closed_kan `[0,1,2,3]` | `<N type="4" hai="2" />` | 从当前授予还原 closed_kan | 同左 |
| R-ADD | added_kan `[3]` | `<N type="5" hai="3" />` | 从当前授予还原 added_kan `[3]` | 同左 |
| R-RON | ron `[]` | `<N type="6" />` | ron | `<N type="6" />` |
| R-TSUMO | tsumo `[]` | `<N type="7" />` | tsumo | `<N type="7" />` |
| R-SKIP | skip `[]` | `<N />` | skip | `<N />` |
| R-GOK | 入桌确认 | `<GOK />` | 无牌动作 | `<GOK />` |
| R-NEXT | 局间确认 | `<NEXTREADY />` | 无牌动作 | `<NEXTREADY />` |

摸打投影往返：

| ID | 规则事件 | 本家投影 | 下家投影 |
|---|---|---|---|
| R-T | 本家摸到 109 | `<T109/>` | `<U/>` |
| R-D | 本家打出 33 | `<D33/>` | `<E33/>` |
| R-U | 下家摸牌 | `<U/>` | `<T{本家实体}/>` |

他家摸牌投影不得带实体。

## 负向往返

| ID | 输入 | 期望 |
|---|---|---|
| X-D136 | `<D p="136" />` | 拒绝。136 不是原版实体 |
| X-D143 | `<D p="143" />` | 拒绝 |
| X-PONF | `<N type="1" hai0="136" hai1="137" />` | 拒绝 |
| X-N8 | `<N type="8" />` | 拒绝 |
| X-N11 | `<N type="11" />` | 拒绝 |
| X-NUKI | 无拔北授予时 `<N type="10" />` | 拒绝。且不得改用作补花 |
| X-SICHUAN-CHI | 四川局 `<N type="3" hai0="8" hai1="12" />` | 规则拒绝。原版命令本身可解码，四川桌不得授予 |
| X-FLOWER-T | `<T136/>` | 拒绝。补花不走原版摸牌后缀 |

## 与 CURRENT 命令的差别

CURRENT 变体解码只接受 `VACT`：

```text
<VACT kind="discard" tiles="33" table="t" />
```

同一实体 33 的原版命令 `<D p="33" />` 被 CURRENT `VariantPresentation.Decode` 拒绝。这是现状，不是目标契约。目标契约的普通舍牌走 `R-D33`。
