# Tenhou.Client.Windows 架构基线、渲染取证与原版细节回归计划

> 行为基准：`Facts/Windows/Origin/tenhou/tenhou.exe`（Windows `130/0005`，SHA-256 `96164cdb63e043541c27572a22b895072a8f9a0a0ee97d877a3cb340e327ffe6`）。

## 一、当前状态与开发重心

- **已完成**：核心层与呈现层解耦（`tenhou_presenter` + 4 个纯 C++ ViewModel + `SettingsSchema`）、原生 x64 与 UTF-8、独立网络 I/O 线程、`miniaudio`（WASAPI）音频、4 档原生 3D 牌面与阴影包、牌桌 Direct2D 1.1 + D3D11 渲染热路径优化、6 个壳层/覆盖层视图迁入 Direct2D + DirectWrite、官方连接分支回归原版协议、第三方自建连接切换至结构化 JSON v2（详见 [PLATFORM-PROTOCOL.md](../Tenhou.Server/PLATFORM-PROTOCOL.md)，其长期收益与维护成本待后续评估）。
- **暂缓**：跨平台 UI 壳层与 FreeType/HarfBuzz 替换（原 Phase D.3）近期不做。
- **当前首要任务**：**回归原版演出细节**。在官方实盘测试与 D2D 迁移后，牌桌与演出细节已明显偏离原版，下一步以离线双端同步回放与自动化像素差分定位并逐项回补。

## 二、原版细节回归计划（双端自动对照）

为避免人工实盘打牌成本并控制视觉分析开销，采用“离线双端同步回放 + 本地事件锚点像素差分”工作流：

1. **驱动源（阶段 2，工具目录：[Facts/Windows/Comparison](../../Facts/Windows/Comparison/README.md)）**：
   - 先复用 [ORIGIN.md](../../Facts/Windows/docs/ORIGIN.md) 归档的已有原版双向原始采集（`Facts/Windows/docs/origin-capture/*.jsonl`），通过本地回放服务器同步喂给原版（Frida 回环重定向 `b.tenhou.net:10080`）与重建端。
   - 后续制作一份**全动作覆盖合成对局**，单场覆盖：吃、碰、暗杠、明杠、加杠、立直、自摸、荣和、流局、非役满、役满。
2. **采集与差分口径（阶段 3）**：
   - 双端固定 **`1440×1080`** 客户区，共用同一套 `1440×1080` 原生牌面与阴影资源。
   - 在协议关键事件锚点（发牌、摸打、鸣牌、立直、和牌/流局结算、终局）同步抓帧，由本地脚本按牌桌 ROI 做像素/结构差分并生成离线 HTML 对比报告（不依赖多模态大模型逐帧扫描）。
   - **已确认的接受项（项目差异）**：旧文字图片迁移至 TrueType 字体光栅化产生的字形细微差距视为可接受，在差分报告中降权或单独标记，不阻塞演出/布局回归。
3. **修复与回归（阶段 4）**：
   - 待阶段 3 产出实测差异清单后，按 `AGENTS.md` 约定回到 `Facts/Windows/Origin/tenhou/tenhou.exe.c` / `.txt` 静态取证，逐项修复并重跑离线回放验证，同时守住下方渲染性能基线。

## 三、不可破坏的行为基准与架构边界

1. **对局节拍与音效顺序**
   - 对手摸牌停顿 `41` tick、舍牌停顿 `15` tick（`ActionPauseTicks`），自家摸牌无人工等待；流局倒牌 14 槽位共 `28` tick 并配音效 `104`；立直自摸/摸切自动打出 `1000ms` 等待；和牌 `2000ms` 结算弹出延迟（`FUN_004aad30`）；`CLOCK` 倒计时 `<= 2s` 每秒触发 `108`；暂停时长平移上述截止时间。
   - `OnlineTableSequencer` 在 `INIT` / 新局切换 / `RESTORED` 时先发 `stop_all_sound` 并重置开局/动画；宿主必须先执行 `stop_all_sound`，再处理 `intro`、`settlement_sync` 与 `play_sounds`。
   - 结算揭示保留 `0x004ad739` 里宝 `1200ms` 停顿、役满 `111 + 109` 音效、终局页 `115`（`SE_GAMEEND`）+ `BGM_GAME9`，非动画纯音效揭示结束后才开启 5 秒自动 OK 倒计时。
   - 手牌投影保留 `UpdateOriginSuitOrder` 缺门花色后移、`FUN_00488650` 手动插牌后摸牌间隙重映射到末尾槽位，以及按 `actions.revision` 取消过期按键或拖拽捕获。
2. **模块与编译边界**
   - `tenhou_presenter`、`settings_schema.hpp`、`text_rasterizer.hpp` 与 4 个 ViewModel 禁止引入 `<windows.h>` / `<gdiplus.h>`。
   - 保留 `ITableCanvasRenderer::RenderToDc` 离屏能力与 `GdiTableRenderer` 以支撑截图、结算取底图与回归对照。
   - MSVC C++17 编译策略始终为 `/W4 /WX /utf-8 /EHsc`，零警告零错误。
   - [ORIGIN.md](../../Facts/Windows/docs/ORIGIN.md) 末尾的 `## 随笔` 章节不得删改。

## 四、已确认的原版静态取证、资产指纹与踩坑记录

1. **渲染与 UI 静态取证**
   - **位图绘制双分支**：`tenhou.exe.c` 的 `FUN_004761a0`（约 78028 行）在 `param_6 == 1.0` 且源/目标尺寸相同时调用 `GdipDrawImagePointRectI`，其余走带颜色矩阵的 `GdipDrawImageRectRectI`。
   - **大厅战绩浮点格式**：`tenhou.exe.c:34390–34561` 的 `FUN_00434290`、`FUN_00434650`、`FUN_004346b0` 固定了 `float` 转换、截断、符号、自适应精度和恰为 `1` 时的比率显示。
   - **牌桌动作按钮与 `EXIT`**：`tenhou.exe.txt` `0x004a8b93–0x004a8bc3` 读取底图 `0x1b8`（440）并按按钮类型读入文字资源；`0x0047d25c–0x0047d29f` 查找或创建 `0xbc6`（`EXIT`），`FUN_004a7920` 为 `WC_ITEM_BTN` 绘制路径。
   - **阴影合成**：地影缓存复用 `ComposeTileShadows` 的原版四字节比较与低位择取规则（`FUN_004828e0` / `FUN_00482630`），在 CPU 侧按脏矩形增量合成后 `CopyFromMemory` 上传。
   - **设置页 `画面`（Dialog `114`）**：`tenhou.exe.c:20358–20372`、`24382–24482`、`61519–61548`、`70140` 确认设置页顺序为 `104(牌), 105(卓), 106(SE), 109(BGM), 110(牌譜), 114(画面), 107(その他)`，持久化键 `[STATUS] SCREENSIZE` / `FULLSCREENSIZE`；`SettingsSoundModes()` 对应 `FUN_00418a30`（`0: 标准`、`1: 效果音替代语音`、`2: 分席语音`）。项目差异：`SCREENSIZE=default` 按客户区 4:3 适配宽度自动切档（`≤1024 / ≤1440 / ≤1920 / >1920`）。
2. **音频**
   - `_bgm0.wav` / `_bgm1.wav` 为 Microsoft ADPCM（`fmtTag = 0x0002`, 44100 Hz, 2ch, 4-bit, `blockAlign = 2048`），由内置 `miniaudio 0.11.21`（WASAPI）解码播放。
   - BGM 淡入/淡出步长维持原版 `00403f90` 的 `5e-6 * 88200 / (sr * ch)`；`ReplayAudio` 维持 4 声道软件混音、替换优先级（空闲 → `id == 104` 同类替换 → 最旧 serial）、136 条延迟队列与 `id == 104` 25 ms 防突发间隔。
3. **4 档原生 3D 牌面、阴影与实用精灵（C-EGG 授权）**
   - `obj0`（25,928 条，头长 `0x19564`）、`obj1`（944 条，头长 `0xf10`）、`sdw0`（1,504 个阴影蒙版，头长 `0x18ac`）：
     - `1024×768`：`_obj0.dat`（20,236,526 B）、`_obj1.dat`（1,724,607 B）、`_sdw0_1024x768.dat`（864,152 B，`96c937f14cf579a4…`）。
     - `1440×1080`：`_obj2.dat`（30,210,614 B）、`_obj3.dat`（2,581,907 B）、静态内嵌 `shadow-hd.dat`（915,664 B）。
     - `1920×1440`：`_obj0_1920x1440.dat`（43,583,771 B，`f86709d7a835751f…`）、`_obj1_1920x1440.dat`（3,624,779 B，`f6ff7e96174b2ce2…`）、`_sdw0_1920x1440.dat`（1,757,510 B，`eb63f151a7d4784d…`）。
     - `2640×1980`：`_obj0_2640x1980.dat`（66,751,696 B，`c329ec6247a2d953…`）、`_obj1_2640x1980.dat`（5,300,074 B，`2e7411cb53331c39…`）、`_sdw0_2640x1980.dat`（2,553,534 B，`24b42681dfe04593…`）。
   - `_res2.dat` 7 张非文字实用精灵中，`401`/`402`（`56×104`）、`466`（`456×56`）、`589`（`976×688`）、`591`（`2912×1320`）、`592`（`2360×1720`）已高清外置至 `Tenhou.Client/assets/images/sprites/`，`440` 继续走 `_res2.dat`。
4. **`COMCTL32.dll` 踩坑记录**
   - 9 份静态内嵌资产（`Dialog104`–`Dialog114`、`TileShadows`）生成在 `.rdata` 只读段。实窗取证（`COMCTL32.dll` `5.82.26100.8328`）：`PropertySheetW`（`PSP_DLGINDIRECT`）会原地修改 `DLGTEMPLATE::style`，直接传只读指针会触发 `0xC0000005`。[settings_view.cpp](../../Tenhou.Client.Windows/src/settings_view.cpp) 必须先拷贝至可写成员 `page_templates_` 再传入。

## 五、渲染管线与性能基线

- **管线现状**：牌桌默认走 [d2d_table_renderer.cpp](../../Tenhou.Client.Windows/src/d2d_table_renderer.cpp)（D3D11 + DXGI Flip-Model Waitable SwapChain，失败回退 WARP；含增量脏矩形阴影、两级静态牌桌缓存、`O(1)` LRU 与紧致包围盒局部上传）；6 个覆盖层/壳层视图共享 [d2d_canvas.cpp](../../Tenhou.Client.Windows/src/d2d_canvas.cpp)（`ID2D1HwndRenderTarget` 96 DPI 物理像素对齐 + `ID2D1DCRenderTarget` 离屏打印），文字走 `ITextRasterizer`。
- **硬件实测基线**（[render_bench.cpp](../../Tenhou.Client.Windows/tests/src/render_bench.cpp)，`D2D-HW`，`frames=40, warmup=10, vsync=0`）：

| 视口 | 原生材质档位 | 场景 | P50 (ms) | P95 (ms) | P99 (ms) | 上传次/量 (KB) | `base_hit` |
| --- | --- | --- | ---: | ---: | ---: | ---: | ---: |
| `1440×1080` | `1440×1080` | `static` | 0.636 | 0.923 | 1.065 | 0 / 0 | 40 |
| `1440×1080` | `1440×1080` | `hover_cd` | 0.960 | 1.527 | 1.765 | 13 / 33 | 40 |
| `1440×1080` | `1440×1080` | `flight` | 0.868 | 1.491 | 2.205 | 4 / 116 | 36 |
| `2560×1440` | `1920×1440`（自动） | `static` | 1.027 | 1.548 | 1.799 | 0 / 0 | 40 |
| `2560×1440` | `1920×1440`（自动） | `hover_cd` | 1.728 | 2.334 | 2.547 | 13 / 47 | 40 |
| `2560×1440` | `1920×1440`（自动） | `flight` | 1.699 | 2.238 | 2.574 | 4 / 204 | 36 |
| `2560×1440` | `2640×1980` | `static` | 1.144 | 1.629 | 1.925 | 0 / 0 | 40 |
| `2560×1440` | `2640×1980` | `hover_cd` | 1.967 | 2.725 | 3.806 | 13 / 89 | 40 |
| `2560×1440` | `2640×1980` | `flight` | 1.716 | 2.839 | 3.106 | 4 / 387 | 36 |
