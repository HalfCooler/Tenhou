# 网页与 WebSocket

在仓库根目录执行 `dotnet run --project Tenhou.Server`，打开 <http://127.0.0.1:5085/4/>。使用 .NET 11 SDK。发布命令为 `.\Build-Tenhou.ps1 -Target Server -Publish`。

## 服务配置

在 `server.json` 中设置 `tcpEnabled`、`httpEnabled`、`webSocketEnabled`。TCP 使用原有的 `listen` 和 `port`。网页和 `/ws` 共用 `webUrl`，缺省时关闭两者，兼容旧的 TCP 配置。仅启用 WebSocket 时仍需 HTTP 升级握手。至少保留一项服务。

使用 `--config` 选择配置，使用同一配置和 `--stop` 停止整个进程。默认只监听本机。浏览器当前支持中文登录页和资源清单，尚未接入账号与对局。

## 运行资源

构建时将 `Facts/Desktop4K/Origin/` 的 1141 入口及静态文件和 `Tenhou.Client.Windows/assets/` 的资源包复制到输出目录 `wwwroot/`。运行时只读取输出目录。快照不进 Git，启用网页前需备齐[原版文件](../../Facts/Desktop4K/Tools/README.md)。更新资源后重新构建。没有快照时可将 `webUrl` 设为 null 单独使用 TCP。

## 验证

服务运行时从仓库根目录执行 `node Facts/Desktop4K/Tools/web-test.cjs`，可追加服务根地址。需要 Chrome 和工具目录的 playwright-core。检查三种视口下的资源清单、下载、中文登录按钮与外部请求，截图保存到工具目录的 `.tools/`。

[调用点与本地差异](../../Facts/Desktop4K/docs/DESKTOP4K.md)
