# Tenhou.Client 现代化路线与架构备忘

> 行为基准：`Tenhou.Client.Origin/tenhou/tenhou.exe`（Windows `130/0005`，SHA-256 `96164cdb63e043541c27572a22b895072a8f9a0a0ee97d877a3cb340e327ffe6`）。  
> 约束原则：所有现代化改造严守**“零影响已有演出逻辑、时序与手感体验”**的红线（仅授权的 4 档原生分辨率自动切档与全视图 Direct2D 迁移作为明确项目差异）。

## 一、阶段状态总览

| 阶段 | 核心内容 | 状态 |
| --- | --- | --- |
| **解耦与 D2D 牌桌** | 抽离纯 C++ `tenhou_presenter`、统一 `TableRenderFrame` + `ITableCanvasRenderer`、画布动作按钮与 `D2DTableRenderer` | **已完成** |
| **Phase A（基础设施）** | 原生 x64、核心层 UTF-8 / `<cstdint>` / `ini_store` / `monotonic_clock`、Unicode `W` 主窗口与滚动日志、`SharedAssetStore`、`miniaudio`（WASAPI）音频与独立网络 I/O 线程（`getaddrinfo` + `WSAPoll`） | **已完成** |
| **Phase B（渲染热路径）** | `tenhou_render_bench`、绕过宿主 DIB 往返、交互层局部上传、增量阴影合成与两级静态底图缓存、全路径 `O(1)` LRU 与结算底图缓存（详见 [RENDERING-MIGRATION.md](RENDERING-MIGRATION.md)） | **已完成** |
| **Phase C（4 档原生材质）** | 接入 4 档原生 3D 透视牌面与阴影包（`1024/1440/1920/2640`）、恢复原版设置页 `画面`（Dialog `114`）与 `[STATUS] SCREENSIZE`、6 张非文字实用精灵高清替换与逻辑尺寸解耦 | **已完成** |
| **Phase D.1–D.2（跨平台前置）** | 拆分大文件（`replay_sequencer`/`online_sequencer`、`network_protocol_*`）、声明式 `SettingsSchema`/`SettingsStore`、4 个纯 C++ ViewModel、移除 `bcrypt.dll`（纯 C++ SHA-256）与 Win32 `RCDATA`（静态字节数组）、提取 `ITextRasterizer` | **已完成** |
| **全视图 D2D 迁移** | 结算/开局/候选弹窗/欢迎/匹配/大厅 6 个视图迁入 Direct2D 1.1 + DirectWrite（详见 [RENDERING-MIGRATION.md](RENDERING-MIGRATION.md)） | **已完成** |
| **Phase D.3（跨平台壳层）** | 跨平台 UI/图形框架选型、用 FreeType + HarfBuzz 实现 `ITextRasterizer` 并替换 Win32 视图与 `D2DTableRenderer` | **待选型** |

## 二、不可破坏的行为基准与架构边界

后续推进 Phase D.3 或修改呈现层时，以下已核验的原版语义与工程边界必须保持不变：

1. **对局节拍与音效顺序**
   - 对手摸牌停顿 `41` tick、舍牌停顿 `15` tick（`ActionPauseTicks`），自家摸牌无人工等待；流局倒牌 14 槽位共 `28` tick 并配音效 `104`；立直自摸/摸切自动打出 `1000ms` 等待；和牌 `2000ms` 结算弹出延迟（`FUN_004aad30`）；`CLOCK` 倒计时 `<= 2s` 每秒触发 `108`；暂停时长平移上述截止时间。
   - `OnlineTableSequencer` 在 `INIT` / 新局切换 / `RESTORED` 时先发 `stop_all_sound` 并重置开局/动画；宿主必须先执行 `stop_all_sound`（不得误清刚生成的新局开局或延迟音效），再处理 `intro`、`settlement_sync` 与 `play_sounds`。
   - 结算揭示保留 `0x004ad739` 里宝 `1200ms` 停顿、役满 `111 + 109` 音效、终局页 `115`（`SE_GAMEEND`）+ `BGM_GAME9`，非动画纯音效揭示结束后才开启 5 秒自动 OK 倒计时。
   - 手牌投影保留 `UpdateOriginSuitOrder` 缺门花色后移、`FUN_00488650` 手动插牌后摸牌间隙重映射到末尾槽位，以及按 `actions.revision` 取消过期按键或拖拽捕获。
2. **模块与编译边界**
   - `tenhou_presenter`、`settings_schema.hpp`、`text_rasterizer.hpp` 与 4 个 ViewModel 禁止引入 `<windows.h>` / `<gdiplus.h>`。
   - 保留 `ITableCanvasRenderer::RenderToDc` 离屏能力以支撑截图、结算取底图与回归测试。
   - MSVC C++17 编译策略始终为 `/W4 /WX /utf-8 /EHsc`，零警告零错误。
   - [ORIGIN.md](ORIGIN.md) 末尾的 `## 随笔` 章节不得删改。

## 三、需长期保留的取证、资产指纹与踩坑记录

1. **音频（Phase A）**
   - 内置 `_bgm0.wav` / `_bgm1.wav` 为 **Microsoft ADPCM**（`fmtTag = 0x0002`, 44100 Hz, 2ch, 4-bit, `blockAlign = 2048`），已由内置 `miniaudio 0.11.21`（WASAPI）解码播放，无 `winmm` / `msacm32` 依赖。
   - BGM 淡入/淡出步长维持原版 `00403f90` 的 `5e-6 * 88200 / (sr * ch)`；`ReplayAudio` 维持 4 声道软件混音、声道替换优先级（空闲 → `id == 104` 同类替换 → 最旧 serial）、136 条延迟队列与 `id == 104` 25 ms 防突发间隔。
2. **4 档原生 3D 牌面与阴影包（Phase C，C-EGG 授权）**
   - `tenhou.net/4/` 与 Windows 原版同构：`obj0`（25,928 条，头长 `0x19564`）、`obj1`（944 条，头长 `0xf10`）、`sdw0`（1,504 个阴影蒙版，头长 `0x18ac`）。
   - `1024×768`：`_obj0.dat`（20,236,526 B）、`_obj1.dat`（1,724,607 B）、`_sdw0_1024x768.dat`（864,152 B，`96c937f14cf579a4…`）。
   - `1440×1080`：`_obj2.dat`（30,210,614 B）、`_obj3.dat`（2,581,907 B）、静态内嵌 `shadow-hd.dat`（915,664 B）。
   - `1920×1440`：`_obj0_1920x1440.dat`（43,583,771 B，`f86709d7a835751f…`）、`_obj1_1920x1440.dat`（3,624,779 B，`f6ff7e96174b2ce2…`）、`_sdw0_1920x1440.dat`（1,757,510 B，`eb63f151a7d4784d…`）。
   - `2640×1980`：`_obj0_2640x1980.dat`（66,751,696 B，`c329ec6247a2d953…`）、`_obj1_2640x1980.dat`（5,300,074 B，`2e7411cb53331c39…`）、`_sdw0_2640x1980.dat`（2,553,534 B，`24b42681dfe04593…`）。
3. **设置页 `画面`（Dialog `114`）与 6 张非文字实用精灵（Phase C）**
   - 原版取证（`tenhou.exe.c:20358–20372`、`24382–24482`、`61519–61548`、`70140`）：设置页顺序为 `104(牌), 105(卓), 106(SE), 109(BGM), 110(牌譜), 114(画面), 107(その他)`；持久化键为 `[STATUS] SCREENSIZE` 与 `[STATUS] FULLSCREENSIZE`；`SettingsSoundModes()` 对应原版 `FUN_00418a30`（`0: 标准`、`1: 以效果音替代语音`、`2: 分别指定各席语音`）。
   - 项目差异：`SCREENSIZE=default` 按客户区 4:3 适配宽度自动切档（`≤1024 / ≤1440 / ≤1920 / >1920`），修改 `0x426` 热切换材质与窗口尺寸。
   - `_res2.dat` 7 张保留非文字精灵中，`401`/`402`（`56×104`）、`466`（`456×56`）、`589`（`976×688`）、`591`（`2912×1320`）、`592`（`2360×1720`）已高清外置至 `Tenhou.Client/assets/images/sprites/`，`440` 继续走 `_res2.dat` 原版位图缩放；`DisplayArtwork::LogicalSize` 解除像素尺寸硬编码假设。
4. **`COMCTL32.dll` 实窗踩坑记录（Phase D.2）**
   - 9 份 `EMBEDDED` 资产（`Dialog104`–`Dialog114`、`TileShadows`）通过 [EmbedAssets.cmake](../../Tenhou.Client/cmake/EmbedAssets.cmake) 生成为 `.rdata` 只读 `constexpr` 数组。
   - 实窗取证（`COMCTL32.dll` `5.82.26100.8328`）：`PropertySheetW`（`PSP_DLGINDIRECT`）会在原地修改 `DLGTEMPLATE::style`，直接传只读数组会触发 `0xC0000005`。[settings_view.cpp](../../Tenhou.Client/src/settings_view.cpp) 在 `SettingsView::Open()` 中将 7 份模板拷贝至实例成员可写缓冲 `page_templates_` 后再传入 `pResource`，切勿回退为直传只读指针。

## 四、剩余待办与待验证项

- **Phase D.3（跨平台 UI 壳层替换）**：确认跨平台框架选型（如 `SDL3 + SDL_GPU + RmlUi` / `Qt6` / `Slint`）与文字后端（FreeType + HarfBuzz 实现 `ITextRasterizer`），基于已就绪的 `SettingsSchema`、4 个 ViewModel、`miniaudio` 与独立网络线程替换 Win32 视图与 `D2DTableRenderer` 壳层。
- **实窗人工细检**：在 2K/4K 实机上打开设置页 `画面` 切档，核对 `1024 / 1440 / 1920 / 2640` 下的牌局、立直飞牌、鸣牌偏移、结算界面与全屏切换；与原版同局面实窗对照高 DPI 缩放、动画透明边缘、在线拖牌、焦点切换及大厅规则悬浮/认定证书动画；以及未来对背景板/底板高分材质的重新规划。
