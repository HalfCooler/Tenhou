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

从仓库根目录运行 `dotnet run --project Tenhou.Server`，浏览器打开 <http://127.0.0.1:5085/4/>。点击「游客登录」进入本地好友房。日常运行无需 Node 或 Playwright。见 [服务说明](../../../docs/Tenhou.Server/WEB.md)。
