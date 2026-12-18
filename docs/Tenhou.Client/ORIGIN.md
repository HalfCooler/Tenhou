# 原版对局样本库与会话采集

已归档的原版双向原始会话保存在 `docs/Tenhou.Client.Origin/origin-capture/`（自动化协议回归由 `client_official_captures` 执行），同时作为后续双端离线同步回放对照的黄金样本源（见 [ARCHITECTURE.md](ARCHITECTURE.md#二原版细节回归计划双端自动对照)）。

## 已归档桌型样本

- [ ] 一般 食断无 东风战
- [x] 一般 食断赤 东风战
- [ ] 一般 食断赤速 东风战
- [ ] 一般 食断赤光 东风战
- [ ] 一般 三食断赤 东风战
- [x] 一般 三食断赤速 东风战
- [ ] 一般 食断无 东南战
- [ ] 一般 食断赤 东南战
- [ ] 一般 食断赤速 东南战
- [ ] 一般 食断赤光 东南战
- [ ] 一般 三食断赤 东南战
- [ ] 一般 三食断赤速 东南战
- [ ] 上级 食断无 东风战
- [ ] 上级 食断赤 东风战
- [ ] 上级 食断赤速 东风战
- [ ] 上级 食断赤光 东风战
- [ ] 上级 三食断赤 东风战
- [ ] 上级 三食断赤速 东风战
- [ ] 上级 食断无 东南战
- [x] 上级 食断赤 东南战
- [ ] 上级 食断赤速 东南战
- [ ] 上级 食断赤光 东南战
- [x] 上级 三食断赤 东南战
- [ ] 上级 三食断赤速 东南战
- [x] 试打 雀庄战 若东祝 0
- [ ] 试打 雀庄战 若东祝 2
- [x] 试打 雀庄战 三若东祝 5
- [ ] 试打 东天红 3 局 サンマβ

*(另含个室三食断赤东风战完整断线重连再开样本，覆盖失效 `gpid` 回落大厅与有效 `gpid` 直连 `GO → SAIKAI → REINIT`。)*

## 会话采集工具

需 Windows Python 3.11+ 与 `frida`。用原版启动器停在登录页后启动脚本并输入 `start`，或使用 `--spawn` 挂起拉起原版 `launcher.exe`（SHA-256 `5214d0cd37f7a61c5d82962f2f2314b0215e95a47a4ed979d82c8f41c8b0a44c`）以在首条指令前注入钩子，覆盖冷重启/再开首帧（原版 `tenhou.exe` 会检查 `WC_TENHOU_WIN_APP_LAUNCHER`，必须由启动器拉起）。

```powershell
uv venv; .venv\Scripts\activate; uv pip install frida
python -X utf8 -B .\scripts\Capture-OriginSession.py capture --raw
python -X utf8 -B .\scripts\Capture-OriginSession.py capture --raw --spawn

# 审阅与解码
python -X utf8 -B .\scripts\Capture-OriginSession.py review .\build\origin-capture\contest-cut.jsonl
python -X utf8 -B .\scripts\Capture-OriginSession.py decode ".\docs\Tenhou.Client.Origin\origin-capture\一般 三食断赤速 东风战.jsonl" --redact
```

- **交互命令**：`start` / `pause` 启停记录；`show [start end]` 查看序号；`mark [@seq] <备注>` 打标；`export <start> <end> <out>` 裁剪导出；`attach [PID]` / `detach` / `spawn [path]` 管理目标进程；`quit` 退出。
- **原始格式**：`--raw` 默认写入 `build/origin-capture/session-raw-*.jsonl`（头部 `format` 为 `tenhou-origin-session-raw/1`），每个 `frame` 的 `data_b64` 保留完整原始字节（含末尾 `00`）；分享前需手工脱敏。省略 `--raw` 使用脱敏模式。

## 观察点和证据范围

- 原版为 Windows `130/0005`（`tenhou.exe` SHA-256 `96164cdb63e043541c27572a22b895072a8f9a0a0ee97d877a3cb340e327ffe6`），附加或拉起时自动校验指纹。
- 出站观察游戏套接字 `send`（`0x415ADF–0x415AE8` 扫描 NUL 并以含 NUL 长度发送）；入站观察完成 NUL 分帧后从 `0x415F48` 发出的 `SendMessageA(0x8209)`（`0x415F12` 判零、`0x415F51` 推进缓冲）。[出站调用点](../../Tenhou.Client.Origin/tenhou/tenhou.exe.txt#L36925) · [入站分帧与分派](../../Tenhou.Client.Origin/tenhou/tenhou.exe.txt#L37371)
- 再开机制：原版收到含 `gpid` 的 `GO` 后写入 `config.ini` 的 `[STATUS] GPID`，下次启动读到后立即清除并跳过欢迎页发 `<HELO ... gpid="..." .../>`（`tenhou.exe.c:62849–63042`、`63570–63585`）。
- 校验：`python -B -m unittest discover -s scripts/tests -v`（6 项通过），并已用同一指纹原版实窗接入本机回环按字节对照。

## 随笔

黑夜袭来。桐山阳葵躺在床上，望眼欲穿。她始终无法理解那张牌为什么会被赤木和子捉铳。她明明想了很久，捕捉到了和子无穷的行牌细节——哪里摸切、哪里手切，为什么立直，做什么牌型......但那绝张南风，仍旧不偏不倚地被和子单骑一发直击。

高校雀神战，每位牌手都无比紧张。那是最高牌技的对决，也是顶尖牌手的心理博弈。南四局——最后一局——庄家阳葵正处于绝对优势，高出二位万余点的领先分数。她的手牌几乎完美，唯一的缺陷就是那张牌——赤木和子手中的那张牌。

或许是偶然成牌的立直罢了。阳葵安慰自己。“切掉南风，和子明明能听平和倍满。她凭什么知道我会打南风？”这一发跳满，直接让阳葵的积分落后，遗憾摘银。那张南风单骑，成为了她心中挥之不去的痛。

一个合格的雀士，怎么能被一张牌打败呢？她回想起前辈们的教诲。饱含热情的雀士，即使在牌运不济，甚至被质疑实力的时候，也要保持自信。“下一次，我要让所有人知道，桐山阳葵才是真正的雀神。”
