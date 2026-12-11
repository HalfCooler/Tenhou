# Tenhou.Client

Windows C++17 客户端，以原版 `Tenhou.Client.Origin/tenhou/tenhou.exe`（Windows `130/0005`，SHA-256 `96164cdb63e043541c27572a22b895072a8f9a0a0ee97d877a3cb340e327ffe6`）为行为与时序基准，支持官方/自建大厅、三/四人立直、四川血战到底、国标麻将与本地牌谱回放。

## 构建与启动

```powershell
.\Build-Tenhou -Target Tenhou.Client
.\build\Tenhou.Client\tenhou_rebuild.exe
```

也可通过 [Tenhou.slnx](../../Tenhou.slnx)（`x64` 配置）构建与调试。

| 参数 | 说明 |
| --- | --- |
| `--config-dir <目录>` | 指定配置与日志目录（`config.ini` / `session.ini` / `rebuild.log`），并隔离单实例互斥锁以支持多开 |
| `--resources <目录>` | 指定资源根目录（默认读取可执行文件旁 `resources/`） |
| `--replay <文件>` | 启动即打开指定 XML / `.mjlog` / `.gz` 牌谱（窗口也支持拖入） |
| `--offline-lobby` | 使用本地固定夹具进入原版布局大厅检视页 |
| `--legacy-service` | 手动登录旧版自建服务，使用 v1 协议 |
| `--service-lobby` | 与 `--legacy-service` 一起使用时，启用旧版会场与大会模式 |

新版第三方入口默认进入统一大厅，可从菜单进入人机练习和好友房。正常启动按配置目录保存的 `platform-resume.dat` 自动向上一次的第三方服务再开，离线检视和指定牌谱启动仍直达指定页面。 [自建服务协议](../Tenhou.Server/PLATFORM-PROTOCOL.md)

## 模块结构

原生 CMake 工程位于 `Tenhou.Client/CMakeLists.txt`，按单向依赖划分：

- `tenhou_resources`：4 档原生材质与阴影包、`_res2.dat`、花牌/实用精灵覆盖、构建期静态内嵌资产、纯 C++ `ini_store` 与 SHA-256。
- `tenhou_replay`：立直牌谱解析、回放状态机与结算数据（无 UI 依赖）。
- `tenhou_network`：独立 I/O 线程网络栈（`getaddrinfo` + `WSAPoll`）、官方/自建大厅会话、在线牌局、变体快照及纯 C++ 大厅模型与计时。
- `tenhou_presenter`：牌面几何目录、手牌理牌/拖拽/命中投影、结算与牌桌演出编排、声明式 `SettingsSchema` 及 4 个纯 C++ ViewModel（脱离 `HWND`/`HDC`/GDI+）。
- `tenhou_text`：平台无关 `ITextRasterizer` 接口与 [TrueType 文字目录](../../Tenhou.Client/assets/text/README.md) 驱动的私有字体排版、特效栅格化与最终尺寸合成（`FinalScene`）。
- `tenhou_table`：牌桌场景几何、发牌/飞牌动画、增量牌面阴影、Direct2D 1.1 + DirectWrite 共享画布（`D2DCanvas`）、`D2DTableRenderer` / `GdiTableRenderer` 后端与 `miniaudio`（WASAPI）音频调度。
- `tenhou_rebuild`：Win32 主窗口壳层，以及已接入 Direct2D 1.1 + DirectWrite 的欢迎页、大厅、匹配、开局、候选弹窗、牌桌与结算视图。

## 相关文档

- [天凤 Windows 官方连接协议](OFFICIAL-PROTOCOL.md)
- [现代化路线与架构备忘](MODERNIZATION-PLAN.md)
- [渲染取证与性能基准](RENDERING-MIGRATION.md)
- [原版对局采集清单](ORIGIN.md)
- [原版会话采集工具](ORIGIN-SESSION-CAPTURE.md)
- [TrueType 文字目录](../../Tenhou.Client/assets/text/README.md)
- [客户端专项检查](../Tenhou.Client.Tests/README.md)
- [第三方许可](THIRD-PARTY-NOTICES.md)
