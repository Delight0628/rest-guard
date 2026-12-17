# Rest Guard · 休息守护

> 到了点，把电脑从你手里「夺」回来。身体才是革命的本钱。

![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011-0078D6?logo=windows&logoColor=white)
![.NET](https://img.shields.io/badge/.NET%20Framework-4.x-512BD4?logo=dotnet&logoColor=white)
![License](https://img.shields.io/badge/License-MIT-green.svg)
![Release](https://img.shields.io/badge/Release-v1.1.1-f59e0b)

**Rest Guard** 是一个面向「控制不住熬夜」人群的 Windows 强制休息工具：每天到点弹出一个全屏置顶、拦截键鼠输入的休息遮罩，写满健康提醒与警示文案；它不会锁屏、不会关显示器，只是安静地挡住你，直到你真正离开电脑足够久为止。

---

## 界面预览

| 全屏强制休息遮罩 | 托盘设置界面 |
| --- | --- |
| ![overlay](docs/overlay.png) | ![settings](docs/settings.png) |

---

## 它和普通提醒软件有什么不同？

| 能力 | 常见弹窗提醒 / 番茄钟 | Rest Guard |
| --- | --- | --- |
| 提醒形式 | 小气泡 / 小窗，随手点掉 | 全屏置顶遮罩，键鼠输入被拦截 |
| 能不能无视 | 点「关闭」就没了 | 必须走例外流程才能解除 |
| 如何判断「真的去休息了」 | 不判断 | 20 分钟无操作进入休息模式，连续静置 3 小时才算睡着 |
| 中途反悔 | — | 一碰键鼠遮罩立刻回来并重新计时 |
| 被任务管理器结束 | 防护归零 | 计划任务每分钟重试，1 分钟内自动恢复并保留状态 |
| 自我约束强度 | 靠自觉 | 深呼吸 5 秒冷却 + 手动输入确认句才能紧急解锁 |
| 工作现场 | — | 不锁屏、不熄屏，早上打开屏幕直接接着干活 |
| 数据隐私 | 经常要账号 / 联网 | 纯本地运行，无联网、无遥测 |

---

## 功能特性

- **每日定时触发**：计划任务每天 23:45（可改）启动全屏遮罩；不依赖托盘进程存活。
- **全屏置顶遮罩**：深空渐变 + 大时钟 + 轮换标语 + 健康提醒卡片 + 三个行动步骤，自适应分辨率缩放。
- **键鼠输入拦截**：吞掉键盘按键、拦截 Alt+F4 / 最小化 / 关闭，每秒把焦点拉回遮罩；Alt+Tab 切走会被立刻拉回。
- **休息模式**：连续 20 分钟无键鼠输入 → 遮罩自动退场；再次输入立刻回来并重新计时；连续静置满 3 小时 → 记录 `REST_CONFIRMED`，今晚守护自动结束。
- **不锁屏、不动显示器**：不会调用系统锁屏、不会关闭任何显示器（含外接屏与笔记本内屏），你第二天打开屏幕就能接着用。
- **每日一次临时休息**：10 分钟内隐藏遮罩处理急事（托盘倒计时提醒），到点自动回来。
- **紧急解锁**：5 秒深呼吸倒计时 + 必须完整手动输入 `我知道熬夜伤心脏，但我现在必须继续`，输错重来。
- **托盘常驻应用**：右键查看下次提醒时间、打开设置、立即强制休息、打开日志目录、退出托盘。
- **托盘定时启停**：可设置每天自动启动托盘与自动退出托盘的时间（`HH:mm`，留空即不启用），并在设置界面里配置。
- **可视化设置界面**：改时间、改阈值、配置托盘定时启停、安装/更新/移除计划任务、开关开机自启，全部点选完成。
- **防逃逸**：触发后计划任务每分钟重试、持续 7 小时；守护进程被结束后 1 分钟内自动恢复（`RESUMED`），电池供电照常生效。
- **按日归档日志**：`YYYY-MM-DD/rest-guard.log`，逐事件带毫秒时间戳，方便复盘自己昨晚几点才睡。
- **零依赖单文件**：只有一个 `RestGuard.cs`，用 Windows 自带的 .NET Framework 4.x `csc.exe` 编译，不需要 Visual Studio / SDK / 管理员权限。

---

## 快速开始

### 环境要求

- Windows 10 / 11（笔记本、台式机均可）
- 系统自带 .NET Framework 4.x（Win10/11 默认内置）
- **不需要管理员权限**（计划任务与开机自启都只作用于当前用户）

### 一键安装

```powershell
git clone https://github.com/Delight0628/rest-guard.git
cd rest-guard
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

`install.ps1` 会依次完成：

1. 用系统 `csc.exe` 编译 `RestGuard.cs` → `bin\RestGuard.exe`（嵌入 `assets\app.ico`）
2. 注册每日计划任务 `RestGuard-DailyRest`（时间取自 `config.json` 的 `triggerTime`，默认 23:45）
3. 写入当前用户 `HKCU\...\Run` 开机自启动（登录后托盘常驻）
4. 启动托盘应用，右下角出现弯月爱心图标

> 如果在设置窗口里填写了「托盘定时启动」时间，还会额外注册每日计划任务 `RestGuard-TrayStart` 用于定时拉起托盘；留空时该任务会被自动移除。

### 修改提醒时间

- 方式一：托盘右键 → **打开设置…** → 改时间（或任意参数）→ **保存并应用**（会自动更新计划任务）
- 方式二：直接编辑 `config.json`，再运行一次 `install.ps1`

命令行临时指定时间：

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -At 23:15
```

### 卸载

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Uninstall
```

会移除计划任务、开机自启动并退出托盘。运行日志与配置不会被自动删除。

### 命令行参数

`RestGuard.exe` 同时支持以下模式（一般由托盘 / 安装脚本自动调用）：

| 参数 | 作用 |
| --- | --- |
| （无参数） | 启动托盘常驻应用 |
| `--settings` | 打开设置窗口（已在运行时会让现有托盘弹出设置窗口） |
| `--guard` | 启动一次守护会话（计划任务使用；若当天已结束则静默退出） |
| `--guard --force` | 强制开启一次新会话（托盘「立即强制休息」、设置页测试按钮使用） |
| `--install` | 注册/更新计划任务并打开开机自启动 |
| `--uninstall` | 移除计划任务、关闭开机自启动并退出托盘 |

`install.ps1` 参数：`-At HH:mm`、`-Uninstall`、`-SkipBuild`（跳过编译）。

---

## 配置说明

配置文件：`<安装目录>\config.json`；同时可在设置窗口中修改（推荐）。

| 字段 | 默认值 | 说明 | 范围 |
| --- | --- | --- | --- |
| `triggerTime` | `"23:45"` | 每日提醒时间，24 小时制 `HH:mm` | `00:00` – `23:59` |
| `idleRequiredMinutes` | `20` | 连续多少分钟无键鼠输入，判定进入休息模式（遮罩退场） | 1 – 240 |
| `restCompleteMinutes` | `180` | 休息模式下连续静置满多少分钟，判定「真的睡着了」并结束当晚守护 | 5 – 720 |
| `breakMinutes` | `10` | 每日一次临时休息通道的时长 | 1 – 120 |
| `maxHoldMinutes` | `240` | 遮罩持续超过该时长后界面加重警示（不会因此自动退出） | 10 – 720 |
| `trayStartTime` | `""` | 每天自动启动托盘的时间；空字符串 = 不启用。保存配置时会同步注册/移除计划任务 `RestGuard-TrayStart` | `HH:mm` 或留空 |
| `trayExitTime` | `""` | 每天自动退出托盘的时间；空字符串 = 不启用。由托盘进程内部跨点判断，到点自动退出 | `HH:mm` 或留空 |

> 遮罩上的标语、健康提醒卡片文案在 `RestGuard.cs` 的 `Slogans` 与 `DrawHealthCard` 中，可按自己的情况修改后重新运行 `install.ps1`。

### 托盘定时启停说明

- **定时启动**：填写 `trayStartTime` 后，程序会注册每日计划任务 `RestGuard-TrayStart`，到点以当前用户身份启动 `RestGuard.exe` 托盘（与登录自启动互不冲突，托盘已运行时不会重复启动）。
- **定时退出**：填写 `trayExitTime` 后，托盘进程每分钟检查一次时间，跨过设定时间点即自动退出（电脑休眠/锁屏期间错过了时间点，唤醒后也会立即退出）；手动启动或开机自启的托盘同样受该时间约束。
- **不影响守护**：强制休息遮罩由计划任务 `RestGuard-DailyRest` 启动的独立进程运行，托盘退出不会影响已安排的强制休息任务。
- 两个时间必须使用 24 小时制 `HH:mm`，且不能填写成相同时间；任意一项留空表示不启用该项；在设置窗口保存后立即生效并同步任务。

---

## 工作原理

```text
23:45:00  计划任务启动 RestGuard.exe --guard
   │
   │  显示全屏置顶遮罩 · 拦截键鼠 · 每秒抢回焦点（不锁屏、不熄屏）
   │
   ├─ 连续 20 分钟无任何键鼠输入
   │     → 遮罩自动隐藏，进入「休息模式」
   │         ├─ 又碰了键盘 / 鼠标 → 遮罩立刻回来，重新计时 20 分钟
   │         └─ 连续静置满 180 分钟 → 写入 REST_CONFIRMED，今晚守护结束退出
   │
   ├─ 点击「临时休息 10 分钟（每日一次）」
   │     → 隐藏遮罩 10 分钟，托盘倒计时，到点自动恢复遮罩
   │
   ├─ 点击「紧急解锁…」
   │     → 5 秒深呼吸倒计时 + 手动输入确认句 → 记录 UNLOCK_GRANTED 后退出
   │
   └─ 进程被任务管理器结束 / 崩溃
         → 计划任务每分钟重试（持续 7 小时），1 分钟内自动拉起并恢复遮罩
            （session.json 保留当日状态：临时休息次数、已持续时长等）
```

计划任务触发后每 1 分钟会再尝试启动一次 `--guard`（共 7 小时）。守护进程存活时，新实例会被单实例互斥锁立即拦下并静默退出，因此重置成本几乎为零；进程一旦被结束，下一次重试就能在 1 分钟内把它拉回来。

**托盘定时启停**：`trayStartTime` 非空时额外注册每日任务 `RestGuard-TrayStart`（无重复、无参数，直接启动托盘）；`trayExitTime` 由托盘进程自身跨点判断（`lastTick < 退出时间点 <= now` 即退出，天然覆盖休眠唤醒与跨午夜）。守护进程与托盘是两个独立进程，互不影响。

### 日志与状态文件

- `YYYY-MM-DD\rest-guard.log`：按日期归档的运行日志（日期为本次会话归属日期：以 `triggerTime` 为分界，凌晨早于提醒时间仍归属前一天的会话，避免跨夜重复触发或阻塞当晚提醒）。记录事件包括：
  `START`、`OVERLAY_SHOWN`、`REST_MODE_STARTED`、`REST_INTERRUPTED`、`REST_CONFIRMED`、`BREAK_STARTED`、`BREAK_DENIED`、`BREAK_ENDED`、`UNLOCK_PANEL_OPENED`、`UNLOCK_PANEL_CLOSED`、`UNLOCK_GRANTED`、`UNLOCK_FAILED`、`RESUMED`、`EXIT` 等。
- `session.json`：当日会话状态（是否已临时休息、是否已解锁、是否已完成休息、是否被自动拉起过）。
- `rest-guard-error.log`：仅出现异常时生成，正常不存在。

示例日志：

```text
2026-12-16 23:45:00.412 [START] pid=12345 trigger=23:45 forced=False idleRequired=20m restComplete=180m break=10m maxHold=240m
2026-12-16 23:45:00.518 [OVERLAY_SHOWN] screen=1920x1080 idleRequired=20m restComplete=180m break=10m maxHold=240m
2026-12-17 00:12:40.104 [REST_MODE_STARTED] idle_sec=1205 restComplete_min=180 overlay_hidden
2026-12-17 03:12:40.870 [REST_CONFIRMED] rested_min=180 连续静置达标，今晚的守护自动结束
2026-12-17 03:12:41.101 [EXIT] reason=restConfirmed
```

---

## 安全模型与使用边界

**隐私与本地性**

- 纯本地运行：不联网、不采集、不上传任何数据；无第三方依赖、无遥测。
- 只写入这些位置：安装目录下的 `config.json`、`session.json`、日期日志；当前用户的计划任务 `RestGuard-DailyRest`；当前用户注册表 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 的 `RestGuardTray` 值；注册计划任务时的临时 XML（创建后立即删除）。
- 不需要管理员权限，不会改动系统设置，不会触碰其他用户。

**为什么不锁屏、不熄屏**

- 锁屏会把工作现场藏到密码之后，熄屏会连带关掉外接显示器；这两种行为都会打扰「早上打开屏幕直接接着用」的体验。
- 本工具只负责「挡住你去睡觉」，显示器由你自己关；休息判定通过「长时间无键鼠输入」完成。

**用户态边界（如实声明）**

- `Ctrl+Alt+Del` 是系统级组合键，任何用户态程序都无法拦截。
- 从任务管理器结束 `RestGuard.exe` 后，计划任务会在 1 分钟内把它重新拉起并恢复遮罩；注销再登录同理（登录后会很快恢复）。
- 直接删除 exe、卸载计划任务、修改系统时间属于「主动毁约」，本工具不做对抗——它是一份帮你按暂停键的**自我约束契约**，不是防黑客软件。

**两扇逃生门**

- 每日一次的 **10 分钟临时休息**：给真正的急事、上厕所、喝水留出余地。
- **紧急解锁**：需要先深呼吸 5 秒等待倒计时，再逐字输入「我知道熬夜伤心脏，但我现在必须继续」；门槛不高但足够让冲动冷静一下。每一次申请、成功与失败都会写进日志。

---

## 常见问题（排错）

**Q1：右下角托盘没有图标？**
手动运行 `bin\RestGuard.exe`；若仍无图标，查看安装目录下是否出现 `rest-guard-error.log`。

**Q2：到点没有弹出遮罩？**
1. 托盘右键或设置窗口查看「每日计划任务」状态是否为已注册；
2. 命令行执行 `schtasks /Query /TN RestGuard-DailyRest /V /FO LIST` 查看状态与上次运行结果；
3. 如果移动过安装目录，请重新运行 `install.ps1`（计划任务记录的是绝对路径）。

**Q3：电脑在 23:45 处于休眠 / 关机，醒来后为什么不补弹？**
计划任务默认**不补触发**（`StartWhenAvailable=false`），避免早上开机被「补课」弹窗挡住；只在到点时醒着才会触发。想要更严格可在设置里把提醒时间调到更晚、或关闭设备休眠。

**Q4：点击「临时休息」后遮罩消失了，会有提醒吗？**
有。休息期间任务栏右下角会出现托盘图标，鼠标悬停可见剩余时间；倒计时结束后遮罩会自动回来。

**Q5：怎么验证设置生效了？**
打开设置窗口，改动任意数值并点击「保存并应用」，托盘会弹出「设置已保存并应用」气泡，`config.json` 与计划任务会同步更新；托盘菜单的「下次提醒」也会随之变化。

**Q5.1：设置了托盘定时启动 / 退出，怎么确认生效？**
设置窗口「系统集成」卡片底部会显示摘要，例如「托盘定时启停：每天 08:30 自动启动 · 每天 23:30 自动退出 · 启动任务已注册」；命令行 `schtasks /Query /TN RestGuard-TrayStart` 可查启动任务；托盘退出由进程内部计时，到点后右下角图标消失即生效。把两个时间框清空再保存即可关闭该功能并移除启动任务。

**Q6：遮罩上的文字可以改成自己的吗？**
可以。编辑 `RestGuard.cs` 中的 `Slogans` 数组与 `DrawHealthCard` 里的两行文案，重新运行 `install.ps1` 即可。

**Q7：安全软件 / 杀毒软件提示风险？**
本工具是不加壳的源码自编译单文件，且会写计划任务与开机启动项，可能触发启发式提示。可先审阅 `RestGuard.cs` 与 `install.ps1`，确认后放行或自行编译。

**Q8：支持多显示器吗？**
当前版本遮罩覆盖主显示器（`Screen.PrimaryScreen`）；其他显示器不做遮挡。

---

## 项目结构

```text
rest-guard/
├─ RestGuard.cs          # 单文件源码：守护遮罩 + 托盘应用 + 设置窗口 + 计划任务管理
├─ config.json           # 可调参数（默认值）
├─ install.ps1           # 一键编译 / 安装 / 卸载脚本
├─ assets/
│  └─ app.ico            # 应用图标（编译时通过 /win32icon 嵌入 exe）
├─ docs/
│  ├─ overlay.png        # 全屏遮罩界面截图
│  └─ settings.png       # 设置窗口截图
├─ CHANGELOG.md          # 更新日志
├─ LICENSE               # MIT
├─ README.md
└─ （运行后生成，已被 .gitignore 忽略）
   ├─ bin/RestGuard.exe
   ├─ session.json
   └─ YYYY-MM-DD/rest-guard.log
```

---

## 开发与手动构建

只依赖 Windows 自带的 .NET Framework 4.x 编译器，无需安装 Visual Studio 或 .NET SDK：

```powershell
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
New-Item -ItemType Directory -Force bin | Out-Null
& $csc /nologo /target:winexe /optimize+ /out:bin\RestGuard.exe /win32icon:assets\app.ico `
  /r:System.Windows.Forms.dll /r:System.Drawing.dll RestGuard.cs
```

手动运行调试：

```powershell
.\bin\RestGuard.exe --settings      # 托盘 + 设置窗口
.\bin\RestGuard.exe --guard --force # 立即体验一次强制休息（最多等 20 分钟才会进入休息模式）
```

> 调试遮罩时，可先点击「临时休息」或通过紧急解锁退出；`session.json` 与日期日志都在安装目录下，方便核对行为。

---

## 更新日志

见 [CHANGELOG.md](CHANGELOG.md)。

## 许可协议

[MIT](LICENSE) © 2026 Rest Guard contributors
