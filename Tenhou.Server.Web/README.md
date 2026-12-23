# Tenhou.Server.Web

从仓库根目录执行 `dotnet run --project Tenhou.Server.Web`，再打开 <http://127.0.0.1:5084/4/>。使用 .NET 11 SDK。端口可用 `-- --urls http://127.0.0.1:5085` 修改。

运行时从相邻项目读取 Tenhou.Client.Desktop4K/snapshot 的 1141 入口和静态文件、Tenhou.Client/assets 的 packs 与 shadows。请保留目录结构。下载脚本默认跟随 latest，不能保证获取 1141。服务只支持资源下载，未接入账号和对局。

## 验证

在服务运行时，从仓库根目录执行 `node Tenhou.Client.Desktop4K/web-test.cjs`。可追加服务根地址（不带末尾斜杠）。需要 Chrome 和 Desktop4K README 中的 playwright-core。浏览器直接连接服务，检查两档资源往返切换以及中文登录按钮，截图保存在 Desktop4K 的 .tools 下。

[调用点与本地差异](../docs/Tenhou.Client/DESKTOP4K.md)
