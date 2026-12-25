# Web 基线与测试驱动

基线 `c42024e3f0f526759b7544008f0ee22f0c7bac2b`，前置 B01 证据已读。本页记录当前 Desktop 4K Web 测试驱动、旧好友房三麻复现，以及新大厅驱动在缺入口时的失败行为。这不是新大厅验收，也不是纯真实 UI。

未连接官方服务器。未改 `lan.js`、`1141.js` 或生产服务端。`Facts/Desktop4K/Origin/1141.js` SHA-256 仍为 `a2997e3553a101ec4b6648f62cf2a56b5d5dcb8a6fa7656d341c886176daebe1`。

## 路径分类

| 路径 | 入口 | 分类 |
|---|---|---|
| `match-test.cjs` | 游客登录 + 好友房 `#create` / 房号 `#join` / `#ready` | 旧基线，好友房路径，驱动测试 |
| `lobby-test.cjs` | 游客登录后要求原版 L0000 JOIN | 新驱动；当前缺真实入口，显式失败 |
| 人工打开 `/4/` 点可见控件且不加速 | 本卡未跑 | 真实 UI，留给后续发布矩阵 |

`--realtime` 只把动画倍率改回 1，仍然使用注入和内部处理器，不算真实 UI。

## 驱动拆分

| 阶段 | 文件 | 职责 |
|---|---|---|
| 参数 | `Facts/Desktop4K/Tools/driver-args.cjs` | 解析旧/新 CLI。新驱动拒绝房号和多余位置参数 |
| 启动浏览器 | `driver-browser.cjs` | Playwright `channel: 'chrome'`，关闭后台节流 |
| 隔离玩家上下文 | `driver-player.cjs` | 每名玩家独立 `browser.newContext()`，监听页面异常、对话框、外连、失败响应和 `/4/game` |
| 登录预约 | `driver-login.cjs` | 旧路径好友房入座；新路径只走原版大厅，缺入口抛错 |
| 局中动作 | `driver-player.cjs` 钩子 + `driver-play.cjs` | 注入探测、代打、等待终局/BYE/超时 |
| 结果核对 | `driver-check.cjs` | 旧路径保留终局点数、返房号；未结束牌桌失败 |
| 资源释放 | `driver-release.cjs` | 关闭各玩家上下文和浏览器 |

旧调用形式保持：

```powershell
node .\Facts\Desktop4K\Tools\match-test.cjs http://127.0.0.1:5085 3 east
node .\Facts\Desktop4K\Tools\match-test.cjs http://127.0.0.1:5085 3 south --calls
node .\Facts\Desktop4K\Tools\match-test.cjs http://127.0.0.1:5085 4 east
node .\Facts\Desktop4K\Tools\match-test.cjs http://127.0.0.1:5085 4 south --realtime
```

新驱动：

```powershell
node .\Facts\Desktop4K\Tools\lobby-test.cjs [base] [size] [length] [--calls] [--realtime]
```

新驱动不接受房号，也不把点击准备当作必需参数。

## 现有依赖清单

### 浏览器

- Node + `Facts/Desktop4K/Tools/.tools/node_modules/playwright-core`
- Chrome `channel: 'chrome'`
- 启动参数：`--disable-background-timer-throttling`、`--disable-renderer-backgrounding`、`--disable-backgrounding-occluded-windows`
- 视口：座位 1 为 844×390，其余 960×720
- 默认超时 15000 ms

### 真实可见操作（仍由驱动代点）

- 原版文案「游客登录」
- 旧基线好友房：`#name`、`#count`、`#length`、`#create`、`#code`、`#join`、`#ready`、终局后 `#number`
- 原版局中按钮：`c6` 入场/下一局、`c8` 结算确认、`c22-*` 鸣牌/立直/跳过/拔北

这些点击由 60 ms 定时器或脚本发出，不是人工实窗。

### DOM 注入与内部处理器

- `page.route('**/4/latest.js')` 在响应里把 `Nb.REINIT=Nb.INIT;` 扩成同时暴露 `window.probe1141` 和 `window.pick1141`
- `probe1141` 读取 1141 内部手牌槽 `V[116][0]` 的牌值和 flags
- `pick1141(i)` 调用内部出牌处理器 `R.c4(i)`，不是鼠标点选手牌
- `addInitScript` 挂钩 `DesktopLan.prototype.receive`，把实例存到 `window.lan`，供代打循环判断 `g.match`
- 生产页本身不加载这些测试钩子；磁盘上的 `1141.js` 未改

### 加速

- 默认把 `requestAnimationFrame` 回调时间戳乘 12
- `--realtime` 时乘数为 1
- 代打循环间隔 60 ms，与是否 realtime 无关

### 旧基线断言

- 游客登录并填写 `#name`
- 第一人创建好友房，其他人填房号加入，全员准备
- GO 的三麻/半庄标志
- 三麻去掉二至八万，对手摸牌不泄露
- 刷新座位 1 后出现 REINIT
- 各座位结算旋转一致，三麻点数合计 105000，四麻 100000
- 终局窗口含「终局/終局」和测试昵称
- 点 `c8` 后回到原房号
- 出站 BYE 次数等于人数
- 页面异常、对话框、外连、失败 HTTP、ERR/QUEUEREJECT/REJECT 记入错误并导致非零退出
- 45 秒无出站活动，或循环用尽仍未全员 BYE，视为超时失败

## 本机复现

B02 仍占用共享构建说明，但复现时 `build/Tenhou.Server/Tenhou.Server.dll` 存在且可读取，时间戳 `2026-12-24 11:37:59`。未运行 `Build-Tenhou.ps1`，未改 `build/`。

隔离配置：`.local-tests/b03/server.json`，`listen=127.0.0.1`，TCP `10081`，Web `http://127.0.0.1:5086`，`dataDirectory=data` 指向该配置旁的空目录。未使用仓库默认 `Tenhou.Server/server.json` 或 `build/Tenhou.Server/data`。配置与数据库不提交。

启动：

```powershell
dotnet .\build\Tenhou.Server\Tenhou.Server.dll --config .\.local-tests\b03\server.json
```

服务端报告 `Tenhou platform ready 127.0.0.1:10081`，`Now listening on: http://127.0.0.1:5086`。测试后只停止该命令行对应的进程。

### 旧三麻好友房

```powershell
node .\Facts\Desktop4K\Tools\match-test.cjs http://127.0.0.1:5086 3 east
```

- 退出码 0
- 输出 `PASS Desktop 4K 1141 3 east`
- 3 局，REINIT 1 次，出站 D 125、N 27、REACH 3、BYE 3、RESUME 1
- 路径：好友房 + 驱动测试 + 默认 12 倍帧时
- 截图：`Facts/Desktop4K/Tools/.tools/desktop-3-east-seat{0,1,2}.png`、`desktop-3-east-result.png`（`.tools/` 默认忽略，不提交）

### 新驱动缺入口

```powershell
node .\Facts\Desktop4K\Tools\lobby-test.cjs http://127.0.0.1:5086 3 east
```

- 退出码 1
- 错误：`real L0000 reservation entry missing: Desktop Web currently exposes the friend-room bridge instead of origin L0000 JOIN | player 0: friend-room overlay #lan-room/#create/#ready; platform handshake SESSION/CAPS; SWITCHPANEL practice`
- 没有改走 `#create` / 房号 / `#ready`

房号参数拒绝：

```powershell
node .\Facts\Desktop4K\Tools\lobby-test.cjs http://127.0.0.1:5086 3 east 1234
```

- 退出码 1
- `origin-lobby does not accept a room number or extra positional arguments; got 1234`

服务端未监听时旧入口也会非零退出：`match-test.cjs http://127.0.0.1:5099 3 east` 得到 `ERR_CONNECTION_REFUSED`，退出码 1。

## 未验证

- 旧基线其余三格：三麻半庄 `--calls`、四麻东风、四麻半庄 `--realtime`
- 新驱动在 W01 拆除好友房并接通 L0000 之后的整局
- 无注入、无加速的纯真实 UI 全流程
- 原版注册 ID 登录、官方大厅人数和预约确认
- 混合 Windows 对局
- 页面异常注入的单独负例；当前实现把 `pageerror` 记入错误并在核对阶段失败
