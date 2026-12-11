# 渲染取证与性能基准

> 行为基准：`Tenhou.Client.Origin/tenhou/tenhou.exe`（Windows `130/0005`，SHA-256 `96164cdb63e043541c27572a22b895072a8f9a0a0ee97d877a3cb340e327ffe6`）。

本文保留 `Tenhou.Client` 从 GDI+ 迁移至 Direct2D 1.1 + DirectWrite 过程中确认的原版静态取证、当前渲染管线现状与 `tenhou_render_bench` 实测基准，供后续渲染改动和性能回归对照。

## 一、原版渲染与 UI 静态取证

- **位图绘制双分支**：`Tenhou.Client.Origin/tenhou/tenhou.exe.c` 的 `FUN_004761a0`（约 78028 行）在 `param_6 == 1.0` 且源与目标尺寸相同时调用 `GdipDrawImagePointRectI`，其余情况使用带颜色矩阵的 `GdipDrawImageRectRectI`。
- **大厅战绩浮点格式**：`tenhou.exe.c:34390–34561` 的 `FUN_00434290`、`FUN_00434650`、`FUN_004346b0` 固定了 `float` 转换、截断、符号、自适应精度和恰为 `1` 时的比率显示。重建端本地切厅 250 ms、悬浮 500 ms、认定 20 ms 步进、1980 ms 可确认与 420 ms 关闭为既有重建参数（其中本地切厅为夹具延迟，规则悬浮与认定的完整原版实窗对照仍待验证）。
- **牌桌动作按钮与 `EXIT`**：`tenhou.exe.txt` 的 `0x004a8b93–0x004a8bc3` 读取底图 `0x1b8`（440）并按按钮类型读入文字资源；`0x0047d25c–0x0047d29f` 查找或创建 `0xbc6`（`EXIT`），`FUN_004a7920` 为 `WC_ITEM_BTN` 绘制路径。画布按钮沿用 440、既有文本映射与 `BuildActionPlacements` 锚点，四川定缺/换三张与本地状态按钮沿用项目既有布局。
- **阴影与采样**：地影缓存复用 `ComposeTileShadows` 的原版四字节比较与低位择取规则（`FUN_004828e0` / `FUN_00482630`），在 CPU 侧按脏矩形增量合成后通过 `CopyFromMemory` 上传。同尺寸绘制保持像素对位，视口缩放使用 D2D 多采样线性或高质量三次插值。

## 二、当前渲染管线现状

- **牌桌（Direct2D 1.1 + D3D11）**：在线牌桌与牌谱回放共用 `TableRenderFrame` 与 `ITableCanvasRenderer`，默认走 [d2d_table_renderer.cpp](../../Tenhou.Client/src/d2d_table_renderer.cpp)（硬件 D3D11 优先、失败回退 WARP；独立子 HWND + DXGI Flip-Model Waitable SwapChain + `Present1`；离屏 `RenderToDc` 走 staging 纹理回读 DIB）。保留 `GdiTableRenderer` 供兼容和像素回归基准使用。
  - 核心热路径优化：DXGI 覆盖区域绕过宿主 `PaintBuffer` DIB 往返；4 个自动按钮悬停改用缓存 `ID2D1LinearGradientBrush`，`hint`/`countdown` 拆分紧致包围盒局部上传；按钮焦点框使用缓存 `ID2D1StrokeStyle`；增量脏矩形阴影上传 + 两级静态牌桌缓存（`static_board` + 空闲 `base` 复用）；全路径 `O(1)` 哈希 LRU；结算页缓存未变暗牌桌底图 DIB。
- **剩余覆盖层与壳层视图（Direct2D 1.1 + DirectWrite）**：新增共享画布 [d2d_canvas.hpp](../../Tenhou.Client/src/d2d_canvas.hpp) / [d2d_canvas.cpp](../../Tenhou.Client/src/d2d_canvas.cpp)（`WM_PAINT` 走 `ID2D1HwndRenderTarget` 强制 `96 DPI` 物理像素对齐，`WM_PRINT` / `Capture(HDC)` / `WM_DRAWITEM` 复用同一绘制函数走 `ID2D1DCRenderTarget`）。以下 6 个视图均已迁入 Direct2D + DirectWrite：
  - 牌桌覆盖层：[settlement_view.cpp](../../Tenhou.Client/src/settlement_view.cpp)、[match_intro_view.cpp](../../Tenhou.Client/src/match_intro_view.cpp)、[action_selection_view.cpp](../../Tenhou.Client/src/action_selection_view.cpp)（均已零 `<gdiplus.h>` 依赖）。
  - 壳层视图：[welcome_view.cpp](../../Tenhou.Client/src/welcome_view.cpp)、[matchmaking_view.cpp](../../Tenhou.Client/src/matchmaking_view.cpp)、[offline_lobby_view.cpp](../../Tenhou.Client/src/offline_lobby_view.cpp)（仅 `SaveProfileImage` 保留 GDI+ PNG 文件编码器）。
- **私有字体光栅化**：继续复用已逐像素校准的 `TextRenderer`（经 `ITextRasterizer` 接口抽象，输出预乘 BGRA 光栅供 Direct2D 上传合成）。

## 三、性能基准实测

基准程序为 [render_bench.cpp](../../Tenhou.Client.Tests/src/render_bench.cpp)（目标 `tenhou_render_bench`），在固定牌谱夹具下测量 `static`（静止牌桌）、`hover_cd`（手牌悬停 + 自动按钮悬停 + 倒计时跳秒）与 `flight`（连续摸打飞牌动画）。

### 1. Phase B 热路径优化前后对照（`1440×1080` 材质，`frames=120, warmup=10, vsync=0`）

#### `1440×1080` 视口

| 后端 | 场景 | 优化前 P50 / P95 / P99 (ms) | 优化后 P50 / P95 / P99 (ms) | 优化前上传量 | 优化后上传量 | 关键改善 |
| --- | --- | --- | --- | --- | --- | --- |
| `GDI+` | `static` | 1.087 / 1.590 / 1.913 | 1.536 / 2.295 / 2.576 | — | — | 基线参考 |
| `GDI+` | `hover_cd` | 11.331 / 13.576 / 14.909 | 10.442 / 12.459 / 13.992 | — | — | 略降 |
| `GDI+` | `flight` | 2.066 / 10.656 / 11.420 | 2.056 / 5.533 / 6.521 | — | — | 增量阴影使 P95 **1.9×** 加速 |
| `D2D-WARP` | `static` | 1.446 / 1.966 / 2.609 | 0.970 / 1.907 / 2.685 | 0 KB | 0 KB | `base_hit=120`，`sdw_reb` 120→0 |
| `D2D-WARP` | `hover_cd` | 8.011 / 15.061 / 15.793 | **1.450 / 2.412 / 2.910** | 972,000 KB | **103 KB** | P50 **5.5×** / P95 **6.2×** / 上传量 **-99.99%** |
| `D2D-WARP` | `flight` | 1.306 / 5.705 / 6.058 | **1.256 / 2.589 / 3.777** | 85,050 KB | **408 KB** | P95 **2.2×** / 上传量 **-99.52%** |
| `D2D-HW` | `static` | 0.835 / 1.489 / 1.716 | **0.636 / 1.378 / 2.592** | 0 KB | 0 KB | `base_hit=120`，`sdw_reb` 120→0 |
| `D2D-HW` | `hover_cd` | 6.993 / 12.615 / 14.619 | **1.076 / 2.267 / 2.774** | 972,000 KB | **103 KB** | P50 **6.5×** / P95 **5.6×** / 上传量 **-99.99%** |
| `D2D-HW` | `flight` | 0.611 / 4.167 / 4.518 | **0.874 / 1.694 / 2.699** | 85,050 KB | **408 KB** | P95 **2.5×** / 上传量 **-99.52%** |

#### `2560×1440` 视口

| 后端 | 场景 | 优化前 P50 / P95 / P99 (ms) | 优化后 P50 / P95 / P99 (ms) | 优化前上传量 | 优化后上传量 | 关键改善 |
| --- | --- | --- | --- | --- | --- | --- |
| `GDI+` | `static` | 1.827 / 2.809 / 4.288 | 2.248 / 2.852 / 3.323 | — | — | 基线参考 |
| `GDI+` | `hover_cd` | 14.442 / 18.968 / 21.372 | 16.113 / 20.493 / 23.395 | — | — | 基线参考 |
| `GDI+` | `flight` | 2.942 / 12.128 / 13.924 | 2.565 / 8.827 / 10.329 | — | — | 增量阴影使 P95 **1.4×** 加速 |
| `D2D-WARP` | `static` | 32.939 / 35.115 / 36.014 | **2.150 / 2.831 / 3.263** | 0 KB | 0 KB | P50 **15.3×** / P95 **12.4×** |
| `D2D-WARP` | `hover_cd` | 33.466 / 36.479 / 38.844 | **2.871 / 3.591 / 3.982** | 972,000 KB | **103 KB** | P50 **11.7×** / P95 **10.2×** |
| `D2D-WARP` | `flight` | 33.032 / 35.604 / 38.955 | **2.667 / 3.595 / 3.773** | 85,050 KB | **408 KB** | P50 **12.4×** / P95 **9.9×** |
| `D2D-HW` | `static` | 1.170 / 3.461 / 4.269 | **1.319 / 2.250 / 2.954** | 0 KB | 0 KB | P95 **1.5×** |
| `D2D-HW` | `hover_cd` | 6.840 / 12.727 / 13.616 | **1.566 / 2.613 / 3.347** | 972,000 KB | **103 KB** | P50 **4.4×** / P95 **4.9×** |
| `D2D-HW` | `flight` | 1.160 / 5.728 / 6.094 | **1.345 / 2.004 / 2.422** | 85,050 KB | **408 KB** | P95 **2.9×** / P99 **2.5×** |

### 2. Phase C 4 档原生材质硬件实测（`frames=40, warmup=10, vsync=0`）

| 后端 | 视口 | 原生材质档位 | 场景 | P50 (ms) | P95 (ms) | P99 (ms) | Mean (ms) | 上传次/量 (KB) | `base_hit` |
| --- | --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `D2D-HW` | `1440×1080` | `1440×1080` | `static` | 0.636 | 0.923 | 1.065 | 0.680 | 0 / 0 | 40 |
| `D2D-HW` | `1440×1080` | `1440×1080` | `hover_cd` | 0.960 | 1.527 | 1.765 | 1.041 | 13 / 33 | 40 |
| `D2D-HW` | `1440×1080` | `1440×1080` | `flight` | 0.868 | 1.491 | 2.205 | 0.966 | 4 / 116 | 36 |
| `D2D-HW` | `2560×1440` | `1920×1440`（自动） | `static` | 1.027 | 1.548 | 1.799 | 1.108 | 0 / 0 | 40 |
| `D2D-HW` | `2560×1440` | `1920×1440`（自动） | `hover_cd` | 1.728 | 2.334 | 2.547 | 1.793 | 13 / 47 | 40 |
| `D2D-HW` | `2560×1440` | `1920×1440`（自动） | `flight` | 1.699 | 2.238 | 2.574 | 1.662 | 4 / 204 | 36 |
| `D2D-HW` | `2560×1440` | `2640×1980` | `static` | 1.144 | 1.629 | 1.925 | 1.192 | 0 / 0 | 40 |
| `D2D-HW` | `2560×1440` | `2640×1980` | `hover_cd` | 1.967 | 2.725 | 3.806 | 2.000 | 13 / 89 | 40 |
| `D2D-HW` | `2560×1440` | `2640×1980` | `flight` | 1.716 | 2.839 | 3.106 | 1.818 | 4 / 387 | 36 |
