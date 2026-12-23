# Desktop 4K 1141 协议及兼容性

原始文件位于 Tenhou.Client.Desktop4K/snapshot。入口与 1141.js 完整指纹及接入点见 [WEB-ORIGIN](WEB-ORIGIN.md)。本次 1141.js SHA-256 为 a2997e3553a101ec4b6648f62cf2a56b5d5dcb8a6fa7656d341c886176daebe1。inflate_min.js 为 550b17ae3db8a3dcd31e6af365e9abb7ddbcc28f798f9b0cc92c27ca237afc5b。另存 eventinfo.js、大厅背景 0–2 和 bglogow_0921x0651.png。快照只供分析，未离线化完整页面。

## 静态调用点

行号按 1141.js 原文。下表表示代码分支，线上帧序和字段类型待个室实测。

| 行 | Desktop 4K | 与好友平台的衔接 |
|---|---|---|
| 91–93、105–108 | 游戏和资源各自连接 b-wk.mjv.jp。游戏 HELO 含 name、sx，可带 gpid。入站 JSON，出站按 tag 序列化或发原文，BYE 为 XML | 区分 GET/FILE 资源流与游戏流。现有 TCP NUL 分帧和 CAPS/SESSION 不能直接使用 |
| 312–313、216、246 | HELO 普通分支匹配 ?L 加四位非零开头数字，发 LOBBY，id 为捕获字符串。JOIN.t 拼接大厅号、逗号及桌型，另有无 t 分支。REJOIN 回发 JOIN | 需映射到本地房间和规则，不能直接把桌型号当队列号 |
| 313–314、90 | GO 参战分支发 GOK，另见 NEXTREADY。未检出 STARTREADY 字面量 | 对照 [好友协议](../Tenhou.Server/PROTOCOL.md) 的准备屏障，需确认开局及局间顺序 |
| 157、293–301 | 打牌发 D.p，动作含 REACH、N.type、hai0、hai1，也有仅 tag 的 N | 核对实际索引、数值类型及取消动作 |
| 304–305 | SAIKAI 和 TAIKYOKU 共用处理器，REINIT 和 INIT 共用处理器 | 需要从本地恢复快照重建客户端所需状态 |

## 自动化范围

[probe.cjs](../../Tenhou.Client.Desktop4K/probe.cjs) 用无头 Chrome 拦截所有 HTTP 请求，由本地文件提供数据。内存中截去启动函数，暴露原有 rc、sc、P，未改磁盘原件。按第 105–106 行顺序读入解压后的 res2、obj1、sdw0、obj0，执行 kc、Ej，再逐个用原版 Inflate 解压并检查 RGBA、索引或阴影行对齐长度。

1920×1440 和 2640×1980 各通过 26872 个对象和 1504 个独立阴影的解压长度检查。阴影字典 1640 个键包含重复引用。第 122–123 行 rc.createImageData 返回 7 个 ImageData，声音候选表中本地缺 ID 127、112。未确认具体声音用途、合成像素、字体、实窗效果、音频播放或全流程离线可用性。

## 个室实窗观察计划

1. Chrome 打开空白页，F12 → Network → Preserve log → WS，再进入 https://tenhou.net/4/?L1234 （替换为自己的个室号）。建议用 NoName。记录实际加载的数字版 JS 文件名。
2. 在 Messages 中选首条为 HELO 的连接。GET 开头的是资源连接。仅记录方向、相对时间、消息标签及必要玩法字段。省略账号、昵称、聊天、令牌、gpid 和牌谱链接。无需导出 HAR。
3. 优先四人食断赤东风，记录进入个室、预约到首巡、一次鸣牌或跳过、立直、局末到下局及终局。另一次可在同伴同意下观察刷新再开。刷新前先记下关键顺序。
4. 本地观察笔记可存 Tenhou.Client.Desktop4K/captures/，默认忽略。尚无实战样本，不能用静态处理器顺序代替帧序。

## 1141 离线启动复测

沿用文首脚本，index.html SHA-256 为 ca35d33d62fc46efb4301cd9fc2a4f290c68e869f02eaf538b040f792cb9ea9c。入口强制 HTTP 跳 HTTPS，使用协议相对 CDN、/ads/eventinfo.js 与 /4/latest.js。start.cjs 在 Chrome 拦截请求，保留入口 URL，把 latest 映射至 1141.js。初始快照缺 string20220614_{en,ja,zh}.json，出现三次 ProgressEvent。download.py --extras 补齐语言、两张默认背景及两个字体，字体未证实为首屏必需。

1141.js 第 105–108 行及无头 Chrome 实测，2560×1440 下向 wss://b-wk.mjv.jp 发送 NoName GET，依次请求 0/_res0_01440x01080.ini、2/_obj1_01920x01440.ini、3/_sdw0_01920x01440.ini、9/_obj0_01920x01440.ini。1280×720 时后三项为 00960x00720。--raw 不应答时仅见启动标志和进度条。

本地模拟 FILE 的 content 为三行清单的 Base64，走单包分支。用解 gzip 的 _res2.dat 代替 res0，其余用 1920x1440 对应包。未证明与线上字节一致。活动图被拦截，自动点击 OK 后可见中文登录三按钮。未连接线上服务，未验证真实清单、游戏登录、对局或桌面原版实窗一致性。

## Tenhou.Server.Web 第一版

依据上文 1141.js 的 2640 限幅处、mc 调用及第 105–108 行。窗口改变后原版等待 250 ms，取可用矩形内的 4∶3 画布，受宽限制时宽向下取 20 的倍数，受高限制时高向下取 15 的倍数，范围 800×600 至 2640×1980。res0 请求固定。原版桌面目录 Tenhou.Client.Origin/tenhou/_res2.dat 的 SHA-256 为 e1994e05dae85587446d53b4da1284706600e2cce292b1ca4109e4b056b7df7f，运行包对应文件为 7e26cb0011ea37c7fc937b6cd1f2066c11bef7de14ec43448c5c57e1da94d068，沿用已验证的运行包。桌面包不能证明 Web 资源版本相同。

服务在内存适配入口和脚本，同源 HTTP、/ws、无活动广告。保留原始显示矩形与字号。启动时枚举 packs/_obj{0,1}_宽x高.dat 和 shadows/_sdw0_宽x高.dat 三件齐全的非空档位，客户端取不小于目标宽的最小档，超出时取最大档。新增资源后重启服务并刷新。当前仅有 1920×1440 与 2640×1980。该回退为本地策略，不代表官方有相同策略。FILE 返回本地三行单包清单，公共资源通过 Content-Encoding gzip 解码。未验证官方分片、游戏连接、对局绘制或原版实窗一致性。

web-test.cjs 使用无拦截 Chrome 依次切换 1280×720、3840×2160、2560×1440，检查每轮四份 FILE、四次 DAT 下载和登录入口。实测资源宽度依次为 1920、2640、1920，首轮原始目标为 960。未收录的 00960x00720 obj0 直接请求返回 404。
