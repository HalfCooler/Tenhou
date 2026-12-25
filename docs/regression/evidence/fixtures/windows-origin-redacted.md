# Windows 官方抓包脱敏序列

来源：`Facts/Windows/docs/origin-capture/*.jsonl`。只保留方向、标签、非身份字段。账号、显示名、gpid、log、聊天正文已替换。这些是 ORIGIN 序列，不是当前服务器样本。

本批 8 份抓包均未出现 `auth` 或 `AUTH`，未出现 `ERR`，未出现无 `t` 的 `<JOIN />`，未出现 `NoName`。

## 普通段位登录到开局

样本：`一般 食断赤 东风战（恭喜我获得一位喵）.jsonl` seq 3–15。

```text
C→S  <Z />
C→S  <HELO name="IDXXXXXXXX-XXXXXXXX" sx="M" tid="w0" />
S→C  <HELO uname="<name>" PF4="<stats>" PF3="<stats>" expire="<present>" expiredays="188" ratingscale="<stats>" opt="3" />
C→S  <PXR V="9" />
S→C  <LN n="…" j="…" g="…" />
S→C  <RANKING v2="…" />
C→S  <JOIN t="0,1" />
S→C  <GO type="1" lobby="0" gpid="<gpid>" />
C→S  <GOK />
S→C  <UN n0="<name>" n1="<name>" n2="<name>" n3="<name>" dan="…" rate="…" />
S→C  <TAIKYOKU oya="3" log="<log>" />
C→S  <NEXTREADY />
S→C  <INIT seed="0,0,0,0,5,87" ten="250,250,250,250" oya="3" hai="…" />
```

同文件可见出站 `<D p="…" />`、`<N />`、`<REACH hai="55" />`，入站 `<REACH who="0" step="1" />` 与 `<REACH who="0" ten="…" step="2" />`。

## 多桌型预约

样本：`一般 三食断赤速 东风战.jsonl` seq 13–15。

```text
C→S  <JOIN t="0,89" />
C→S  <JOIN t="0,81" />
S→C  <GO type="81" lobby="0" gpid="<gpid>" />
```

该文件首帧记录为 HELO，心跳 Z 出现在 seq 10。不断言可以省略连接后的首个 Z。

登录后资料请求可见 `<PXR V="137" />`、`<PXR V="9" />`，心跳 `<PXR v="9" />`。

## 终局返厅

样本：`一般 三食断赤速 东风战.jsonl` seq 464–471。

```text
S→C  <PROF lobby="0" type="81" add="…" />
S→C  <AGARI … />
C→S  <Z />
C→S  <HELO name="IDXXXXXXXX-XXXXXXXX" sx="M" tid="w0" />
S→C  <HELO uname="<name>" PF4="<stats>" … />
C→S  <PXR V="17" />
S→C  <LN … />
S→C  <RANKING v2="…" />
```

抓包在终局后出现新的 HELO。套接字是否关闭以 ORIGIN.md / 客户端注释为准，本夹具只固定应用层顺序。

## 失效 gpid 回大厅，再进个室

样本：`个室 三食断赤 东风战（完整断线重连再开）.jsonl` seq 3–21。

```text
C→S  <Z />
C→S  <HELO name="IDXXXXXXXX-XXXXXXXX" gpid="<stale>" sx="M" tid="w0" />
S→C  <HELO uname="<name>" PF4="<stats>" … />
C→S  <CHAT text="%2Flobby%204409" />
S→C  <LN … />
S→C  <CHAT lobby="4409" />
C→S  <PXR V="-1" />
C→S  <JOIN t="4409,17" />
S→C  <GO type="17" lobby="4409" gpid="<live>" />
C→S  <GOK />
S→C  <UN … />
S→C  <TAIKYOKU oya="3" log="<log>" />
C→S  <NEXTREADY />
S→C  <INIT … />
```

失效 gpid 的官方应答是普通 HELO，不是 ERR。

## 有效 gpid 直入恢复

同文件 seq 36–47。

```text
C→S  <Z />
C→S  <HELO name="IDXXXXXXXX-XXXXXXXX" gpid="<live>" sx="M" tid="w0" />
S→C  <GO type="17" lobby="4409" gpid="<live>" />
C→S  <GOK />
S→C  <UN … />
S→C  <SAIKAI ba="0,0" oya="3" sc="350,0,350,0,0,0,350,0" />
S→C  <REINIT seed="…" ten="…" oya="3" hai="…" m3="…" kawa0="…" kawa1="…" kawa3="…" />
S→C  <W />
C→S  <D p="131" />
S→C  <D131 />
S→C  <BYE who="3" />
```

此路径无普通 HELO、无 LN、无 PXR。客户端在 SAIKAI 后不发 NEXTREADY。

## 局内 REINIT

样本：`上级 三食断赤 东南战.jsonl` seq 30；`上级 食断赤 东南战.jsonl` seq 397。观察窗首帧为 REINIT。seq 397 之后可继续 `<D p="18" />`。

`上级 食断赤 东南战.jsonl` seq 550–554：进程再拉起后的观察窗为 GO→GOK→UN→SAIKAI→REINIT。该窗未记录出站 HELO。

## REJOIN 续票

样本：`个室 三食断赤 东风战（用于测试断线重连）.jsonl` seq 3–6。

```text
C→S  <JOIN t="4409,17" />
S→C  <REJOIN t="<ticket>" />
C→S  <JOIN t="<ticket>" />
S→C  <GO type="17" lobby="4409" gpid="<gpid>" />
```

`t` 在该脱敏档中只保留“存在”，不保留原文。

## 试打无 gpid 与中途返厅

样本：`试打 雀庄战 若东祝 0（没终局）.jsonl`。

```text
C→S  <JOIN t="0,1024" />
S→C  <GO type="1024" lobby="0" />
…
C→S  <BYE />
C→S  <HELO name="IDXXXXXXXX-XXXXXXXX" sx="M" tid="w0" />
S→C  <HELO uname="<name>" … />
C→S  <PXR V="17" />
S→C  <LN … />
```

试打 GO 无 `gpid`。`试打 雀庄战 三若东祝 5.jsonl` 出站可见 `<N type="10" />`（拔北，无 hai）。
