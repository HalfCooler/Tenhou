# Web 入口与独立部署初查

行号均按下载原文。以下为 SHA-256 前 16 位，主脚本另列全值。

| 入口 | 指纹 | 调用点 |
| --- | --- | --- |
| https://tenhou.net/0/ | 5d562103fdc00591 | 59、81–83、98–99 行。对战入口 /3/ 和 /4/，牌谱另有 /5/ |
| https://tenhou.net/3/ | 11f155c253944126 | 75、77 行加载活动信息和 /3/latest.js |
| https://tenhou.net/4/ | ca35d33d62fc46ef | 10、33、43 行加载 CDN inflate_min.js、活动信息和 /4/latest.js |
| https://tenhou.net/5/ | f7f029a1c6a9c882 | 7、16–17 行牌谱回放，加载 rating.js 和 1129.js（后者 f2624a7014ecdff1，未找到 WebSocket 字面量） |

## 普通 Web

/3/latest.js 共 228250 字节，SHA-256 为 666770c24a9793da8fcc3b9c69f1e32801e1f0b375ff85063f8cc5d586070be8，与 [Android P0](ANDROID-ORIGIN.md) 远程脚本样本相同。20、78、91 行见 Canvas 2D。22–23、424 行普通浏览器选 wss://b-ww.mjv.jp，Cordova 选 wss://b-wc.mjv.jp。脚本还引用 CDN 字体、声音、图片和语言文件。相同脚本不保证相同环境和资源权限。

## Desktop4K

/4/latest.js 共 188301 字节，SHA-256 为 a2997e3553a101ec4b6648f62cf2a56b5d5dcb8a6fa7656d341c886176daebe1。73、130 行见 Canvas 2D。92–93 行游戏连接 wss://b-wk.mjv.jp。107–108 行另有同地址的资源连接，以 GET 消息请求按尺寸命名的 ini 清单，解析 FILE 回包后从 CDN /4/res/ 读取 dat 二进制。109–110 行见 DataView 和结构尺寸校验。仅镜像 HTML 和主脚本不能消除该依赖。

## 验证边界

已下载入口和上述主脚本，计算指纹并检查调用点。未登录、未启动实窗、未验证第三方 Origin、CDN 跨域响应、离线资源完整性或再分发授权。自研 Web 客户端连接现有 TCP 服务需浏览器可用的入口，建议在自有域名下为 Tenhou.Server 增设 WSS，确认首条平台消息及会话流程后再扩大范围。

## 火车局域网部署复核

带对应入口 Referer 请求 latest.js，本次最终地址为 [3/1912.js](https://tenhou.net/3/1912.js) 和 [4/1141.js](https://tenhou.net/4/1141.js)，字节数与 SHA-256 均同上。无 Referer 的首次请求得到空内容，原因未确认。

- 1912.js 第 126、424–426 行构造 HELO，连接打开时发送 JSON，接收端解析 JSON。发送路径还允许原始字符串，包括 Z、PXR 和 BYE 的 XML 文本。1141.js 第 91–93 行同样构造 HELO，按 tag 是否存在选择 JSON 序列化或原样发送。
- Tenhou.Server/src/Protocol/TcpHost.cs:147 监听 TCP，Application/Platform.cs:231 返回 TENHOU-PLATFORM v1。对照[好友平台协议](../Tenhou.Server/PROTOCOL.md)第 3–13、41–47 行，需适配分帧、登录会话、房间、准备屏障和恢复。共同的 HELO 名称无法证明直接兼容。默认 server.json 仅监听 127.0.0.1:10080。
- 优先验证普通 Web。先在无外网、清空缓存的设备上检查本地资源和启动，再验证访客建房、四人入座、完整东风战结算、锁屏重连和再开一桌。4K 还需逐尺寸验证清单和资源包。以上为验收计划，未实测。本次仅检查公开脚本与本仓库源码，未修改运行包。

## Desktop4K 与本地高清包

对照上述 1141.js 第 105–112、122–123 行与 Tenhou.Client/assets。第 106–107 行请求固定 1440×1080 的 res0 和按尺寸选取的 obj1、sdw0、obj0。第 106 行将分块 obj0 拼接后解析，可在本地加载层直接提供完整缓冲区做验证。

Python 小端扫描 1920×1440、2640×1980 两套文件，每套 obj0、obj1、sdw0 的结构大小分别为 103780、3856、6316，符合第 110 行。分别从 12、24、12 字节处扫描至结构末尾，非零索引各 25928、944、1504 个。按 20、20、12 字节记录头及头末 uint32 数据长度检查，两套均无越界。第 122–123 行 rc.kc 跳过首四字节，本地 _res2.dat 经 gzip 解压后以 res2 开头，从偏移 4 按 uint32 ID、两个 int16 尺寸、uint32 长度与载荷遍历，得到 36 个不同 ID，恰好结束于 1501650 字节。

未执行网页绘制或声音播放，未核对所需 ID 覆盖、像素解码、缩放和触控。以上仅支持优先试验 /4 固定尺寸本地加载，不能推出 /3 可直接加载相同文件。
