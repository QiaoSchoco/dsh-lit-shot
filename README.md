# dsh-lit-shot

在 DSH 打字框里加一个截图键 —— 单击窗口吸附整窗，或拖一个框，标一下，图就进输入框。覆盖层走 Apple 风格的材质与排版，带浅色 / 深色主题。

![截图键](screenshots/composer.png)

| 深色主题 | 浅色主题 |
| --- | --- |
| ![深色主题](screenshots/overlay.png) | ![浅色主题](screenshots/overlay-light.png) |

| 深色提示条 | 浅色提示条 |
| --- | --- |
| ![深色提示条](screenshots/hint.png) | ![浅色提示条](screenshots/hint-light.png) |

窗口吸附与放大镜：[深色](screenshots/hover.png) · [浅色](screenshots/hover-light.png)

- **单击窗口**：悬停先高亮整个窗口，单击直接选中整窗；拖动框选时自动吸附窗口 / 显示器边缘（按住 `Alt` 临时关闭吸附）。
- **拖动框**：松手后选区可以整体拖动，八个手柄缩放（`Shift` 保持比例）；方向键 1 像素微调，`Shift`+方向键 10 像素。
- **标注**：矩形、椭圆、箭头、画笔、高亮、文字、马赛克；7 种颜色、3 种线宽、撤销 / 重做。
- **浅色 / 深色主题**：默认跟随 Windows 外观；工具栏右侧半圆按钮一键切换并自动记住。工具栏、信息条、提示、放大镜和窗口高亮同步换肤。
- **放大镜**：像素级坐标 + 颜色读数，方便对齐和取色。
- **全局热键 `Alt+A`**：在任何窗口里直接开始截图；截完自动回到 DSH，图片进草稿。
- **右键点剪刀**：查看 / 修改全局热键（热键和主题都存到 `~/.dsh/dsh-lit-shot/settings.json`）。
- 图片走 DSH 自己的草稿附件通道（缩略图、数量 / 大小校验、随消息上传都由它负责）；同时放进系统剪贴板，可以直接粘贴到别处；输入框没准备好时退到剪贴板并提示。
- 多显示器、125% / 150% 高 DPI 下按物理像素取景，输出超过 1920 长边时等比缩小。

## 安装

要求：**Windows 10/11**、DSH `>=0.3.0-rc.4 <0.4.0-0`（已在 `0.3.0-rc.4` 上完成适配与加载验证）、系统自带的 Windows PowerShell 5.1（不需要 pwsh）。

```powershell
dsh plugin add github:QiaoSchoco/dsh-lit-shot
```

也可以在 DSH 插件页里用「从路径安装」指向本仓库目录。装好后**重启 DSH**（宿主半是常驻进程，只在启动时加载）。

## 用法

| 操作 | 结果 |
| --- | --- |
| 左键点剪刀 / `Alt+A`（默认） | 冻结当前屏幕，打开截图覆盖层 |
| 悬停窗口 | 高亮整个窗口，显示标题和尺寸 |
| 单击窗口 | 选中整窗，进入标注阶段 |
| 拖动 | 框选任意区域；靠近窗口 / 显示器边缘时自动吸附 |
| 拖动选区内部 | 移动选框 |
| 拖动八个手柄 | 缩放选框；按住 `Shift` 保持比例 |
| 方向键 / `Shift`+方向键 | 移动选框 1 px / 10 px |
| 数字键 `1`–`8` | 选择 / 矩形 / 椭圆 / 箭头 / 画笔 / 高亮 / 文字 / 马赛克 |
| 文字工具：在选区内单击 | 输入文字，`Enter` 提交这一段文字 |
| `Ctrl+Z` / `Ctrl+Y` | 撤销 / 重做标注 |
| 工具栏右侧半圆按钮 | 浅色 / 深色主题切换（自动保存） |
| `Enter` / 工具栏蓝色圆钮 | 完成并插入草稿（同时复制到剪贴板） |
| `Esc` | 标注阶段：返回框选；框选阶段：取消 |
| 右键 | 标注阶段：返回框选；框选阶段：取消 |
| 拖动时按住 `Alt` | 临时关闭窗口 / 显示器边缘吸附 |

> 少数系统策略会禁止后台进程抢前台。覆盖层出现后如果 `Enter` / `Esc` 没反应，用鼠标在覆盖层上点一下（第一次点击本来就要框选或选中窗口）就能让键盘快捷键生效；所有功能都有对应的鼠标操作。

## 实现

- **宿主半** `index.js`：拉起一个常驻 `powershell.exe`（`scripts/agent.ps1`）。脚本用 `RegisterHotKey` 抢全局热键，把命令从 stdin 发给常驻进程，把 PNG 路径写回 stdout（一行一个 JSON）。宿主把这些事件包成 6 条 `ctx.webServer` 路由：`capture` / `pending` / `shot` / `claim` / `settings` / `cancel`。
- **覆盖层** `scripts/overlay.cs`（C# 5，`Add-Type` 内存编译）：枚举可见顶层窗口（DWM 扩展边框、跳过 cloaked / 工具窗口），冻结桌面，处理窗口悬停与点击、选区拖动 / 八向缩放、边缘吸附、标注、Apple 风格工具栏、放大镜、明暗主题、撤销重做、剪贴板，最后合成并缩放 PNG 写入临时目录。窗口吸附和标注都在这一层完成，所以不需要网络或浏览器参与取景。工具栏里的主题按钮会通过 stdout 的 `theme` 事件让宿主把偏好写进 `settings.json`；`auto` 会读取 Windows 的应用外观。
- **浏览器半** `client.js`：在 `conversation.input.left` 槽注册剪刀按钮，点它 `POST capture` 等结果；热键截的图通过 `/pending` 轮询取回。拿到 PNG 后 `conversation.createDrafts(sessionId, [file])` → `inputActions.addAttachments(ids)`，失败则回滚并把图放进剪贴板。

## 已知限制

- **仅 Windows**：截屏、全局热键、覆盖层都建立在 Win32 与 Windows PowerShell 上。
- 覆盖层是**屏幕截取**：如果目标窗口被别的窗口挡住，吸附出来的也是屏幕上看到的内容，不会重建被遮挡的区域。
- 少数系统前台锁较严时，覆盖层不会自动取得键盘焦点；先点一下覆盖层即可（见上文）。
- 主题默认跟随 Windows 的**应用**外观（`auto`）；在工具栏里切换后会变成显式的 `light` / `dark` 并持久化，想恢复跟随系统可在 `settings.json` 里把 `theme` 改回 `auto`。
- 宿主半改动必须**重启 DSH** 才生效；浏览器半随页面刷新热载。
- `conversation.createDrafts` / `inputActions.addAttachments` 是 DSH 尚未写进文档的草稿附件接口，升级后可能变动 —— 插件里做了失败回滚和剪贴板兜底，但这条线不是公开契约。
- `Alt+A` 可能和别的软件撞车；撞了会在右键面板显示「未注册」，换一个组合键即可。
- 第一次框选约有 1 秒冷启动（编译 overlay.cs + 加载 PowerShell 脚本），之后常驻进程基本在 0.3 秒内出画面。
- 文字标注目前是单行；马赛克是矩形块，不是笔刷。

## English

A screenshot button for the DSH composer on Windows with an Apple-style overlay. Click a window to snap it whole or drag a region, annotate it (rectangle, ellipse, arrow, pen, highlight, text, mosaic), move or resize the selection, then press `Enter` or the blue round button. The picture is handed to the shipped draft-attachment channel and also copied to the clipboard. Light and dark themes follow the system by default and switch from the half-circle button at the right of the toolbar; an explicit choice is persisted. A resident PowerShell agent owns the global hotkey (`Alt+A` by default, editable from the right-click panel), window/monitor edge snapping, the pixel magnifier and the full-screen overlay. Requires DSH `>=0.3.0-rc.4 <0.4.0-0` on Windows 10/11 (adapted and load-verified on `0.3.0-rc.4`).

```powershell
dsh plugin add github:QiaoSchoco/dsh-lit-shot
```

On systems with a strict foreground lock the overlay may not take keyboard focus by itself; click it once (the first click is part of the normal selection gesture) and the shortcuts work.

## 许可证

MIT
