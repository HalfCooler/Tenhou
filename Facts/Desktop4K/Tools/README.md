# Desktop 4K 1141 调研

[协议、证据和个室观察步骤](../docs/DESKTOP4K.md)

在本目录运行，依赖 Python 3、Node.js 和 Chrome。已下载的原文件在 ../Origin，默认不提交。下载脚本跟随 latest.js，验证脚本固定 1141 的 SHA-256。这里只运行资源验证，不启动对局。

~~~powershell
python download.py
npm.cmd install --prefix .tools playwright-core@1.66.1 --no-audit --no-fund
node probe.cjs
~~~

## 离线启动 1141

已有 1141 快照可用 python download.py --extras 仅补资源。无参数下载会跟随 latest，若版本变化请保留旧入口及 1141.js。

- node start.cjs --show 在 Chrome 打开中文登录页，关闭窗口退出。仅支持固定 2560×1440 视口及本仓库资源包，不提供登录服务。
- node start.cjs 无头检查游客登录按钮，保存 .tools/start.png。
- node start.cjs --raw 仍映射静态文件，停用资源清单应答，保存 .tools/raw.png。

## 本地 Web C/S

从仓库根目录运行 `dotnet run --project Tenhou.Server`，浏览器打开 <http://127.0.0.1:5085/4/>。1141 游戏连接走同源 `/4/game`，资源清单走 `/ws`。日常运行无需 Node 或 Playwright。见 [服务说明](../../../docs/Tenhou.Server/WEB.md)。

## 测试驱动

需要本目录已安装的 `playwright-core` 和本机 Chrome。先用独立配置启动只监听回环的服务端，不要占用默认玩家数据目录。

旧 `match-test.cjs` 调用形式保留，但好友房路径已拆除。该入口现在非零退出，不会改走 `#create` / 房号 / `#ready`，也不能当作 L0000 验收：

~~~powershell
node match-test.cjs http://127.0.0.1:5085 3 east
~~~

新大厅驱动不接受房号，也不把点击准备当作必需参数。预约使用本地合格登录 ID，通过环境变量 `W01_LOGIN_IDS` 传入逗号分隔列表。缺少原版 L0000 预约入口或合格身份时显式失败，不会回退到好友房：

~~~powershell
$env:W01_LOGIN_IDS = '<id0>,<id1>,<id2>'
node lobby-test.cjs http://127.0.0.1:5085 3 east
~~~

协议透传、三视口资源加载和登录后心跳窗口：

~~~powershell
node w01-check.cjs http://127.0.0.1:5085 <local-login-id>
~~~

驱动与真实 UI 的界限：

- 真实可见操作：原版「游客登录」或已存 ID 的 OK、原版大厅 `#join3`/`#join4`、原版局中按钮 `c6`/`c8`/`c22-*`。
- 测试驱动：拦截 `/4/latest.js` 注入 `probe1141`/`pick1141`，调用内部出牌处理器 `R.c4`，观察 `/4/game` 帧，默认把 `requestAnimationFrame` 时间戳乘 12（`--realtime` 为 1），并用 60ms 定时器代打。
- `--realtime` 只改变速度，不把驱动跑变成真实 UI。页面异常、未结束牌桌和超时都以非零退出。
- 通过 `lobby-test.cjs` 仍是驱动测试，不是纯真实 UI。
