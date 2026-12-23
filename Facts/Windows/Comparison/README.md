# Facts/Windows/Comparison

`Facts/Windows/Origin` 与 `Tenhou.Client.Windows` 的离线双端同步回放与视觉差异对照工具集。

## 目录结构

- `capture_loader.py`：解析 `tenhou-origin-session-raw/1` 原始采集（`Facts/Windows/docs/origin-capture/*.jsonl`），拆分为带协议屏障（`HELO` / `PXR` / `GOK` / `NEXTREADY`）的同步回放步骤。
- `replay_server.py`：本机 TCP 同步回放服务器（Barrier Sync），等待双端都就绪后再同一时刻广播相同 `S → C` 原始字节流。
- `origin_redirect_hook.js`：Frida 钩子脚本，在进程内将原版 `Facts/Windows/Origin` 对 `b.tenhou.net:10080` 的 DNS/TCP 连接重定向至本机回放端口（不修改原版可执行文件）。
- `launcher.py`：统一编排入口，一键拉起本机回放服务器、原版（经 Frida 重定向）与重建端（隔离配置、`1440×1080`、`--official-endpoint`）。
- `tests/test_replay_server.py`：离线单元测试，校验全部归档样本解析与双端屏障同步广播。

## 使用方法

在仓库根目录执行（需已构建 `build/Tenhou.Client.Windows/tenhou_rebuild.exe` 且 `.venv` 已安装 `frida`）：

```powershell
# 1. 运行双端同步回放（默认样本：一般 三食断赤速 东风战，1440x1080）
.venv\Scripts\python.exe -X utf8 -B .\Facts\Windows\Comparison\launcher.py

# 2. 指定样本并开启 2 倍速 / 单步回车推进
.venv\Scripts\python.exe -X utf8 -B .\Facts\Windows\Comparison\launcher.py ".\Facts\Windows\docs\origin-capture\上级 食断赤 东南战.jsonl" --speed 2.0
.venv\Scripts\python.exe -X utf8 -B .\Facts\Windows\Comparison\launcher.py --step

# 3. 单端调试（仅拉起重建端或仅运行回放服务器）
.venv\Scripts\python.exe -X utf8 -B .\Facts\Windows\Comparison\launcher.py --rebuild-only
.venv\Scripts\python.exe -X utf8 -B .\Facts\Windows\Comparison\launcher.py --server-only --port 10080

# 4. 运行自动化单元测试
.venv\Scripts\python.exe -B -m unittest discover -s .\Facts\Windows\Comparison\tests -v
```

> 双端启动后，重建端会自动发起官方登录；在原版欢迎页点击登录（ロビー）后，服务端在 `HELO` 屏障对齐双端并自动推入对局，无需手动点预约或出牌。

## 后续扩展计划

- **阶段 2 补充**：制作一份覆盖全常规动作的合成对局（吃、碰、暗杠、明杠、加杠、立直、自摸、荣和、流局、非役满、役满）。
- **阶段 3**：在 `SynchronizedReplayServer.on_step_sent` 回调中接入 `1440×1080` 关键锚点双端抓帧、ROI 像素差分与离线 HTML 对比报告（TrueType 字体渲染细微差异视为可接受）。
