# 重连 · Tailscale Restart

每台被控电脑独立守护 Tailscale。Android 和 Windows 控制端各自保存设备列表，通过 Tailscale Serve 分别访问各台电脑。关闭控制端不会中断被控端的守护。无需指定常开的管理主机，Tailscale 负责连接和必要的中继。

## 开始使用

### 使用安装包部署

Windows x64 安装包和便携控制端自带 .NET 运行环境。目标电脑无需安装 SDK。Tailscale、向日葵、ToDesk 需另行安装和登录。

1. 在被控电脑上登录与手机相同的 Tailscale 账号。如果正在运行旧前台版，先在窗口按 Ctrl+C 释放本机端口 17890。
2. 双击 `output\Reconnect-Agent-Setup.exe`，允许管理员权限。程序安装到 `%ProgramFiles%\Reconnect`，随后自动打开中文配置向导。若中途退出，使用开始菜单「重连 → 配置管理」继续。首次需要点击「保存并启动服务」才会注册并启动守护服务。
3. 检查设备名称、桌面登录用户和 Tailscale 状态。建议在托盘 Preferences 中核实 Run unattended。向导也可按勾选开启无人值守，取消勾选不会关闭此前已开启的模式。
4. 核对自动匹配的应用与路径。多个有效服务同名或属于同一产品时，请编辑后勾选。可自行添加其他管理对象，也可全部取消，仅守护组网。桌面客户端只在指定用户登录后运行。
5. 首次安装默认开启自启动、自动恢复、同账号免密钥管理和 Serve。请确认该账号的所有设备均可信。端口默认 9445，已有同一入口会复用，冲突时需换端口。如果 Tailscale 尚未登录或网络不可用，可先安装本地服务。联网并完成首次 HTTPS 授权后，重新打开配置管理保存。
6. 手机连接 Tailscale，打开 Android 控制端，选择「添加设备 → 扫码添加」。完成页二维码只包含管理地址。也可从开始菜单再次查看二维码、打开管理页面或查看日志。Windows 控制端直接双击 `output\Reconnect-Controller.exe`，浏览器会打开设备列表，按 Ctrl+C 停止。
7. 离开现场前建议重启电脑，暂时停留在 Windows 登录界面，用手机移动网络验证访问和服务状态。

升级时直接运行新版安装程序。保留设备名、密钥、配置和日志。配置助手保存时更新桌面任务并重启重连服务，旧配置备份在 `config.json.bak`。安装助手另用 `setup.json` 记录桌面用户、管理端口和自己建立的转发。卸载时会检查并移除本程序管理的服务、任务及独占转发，可选择保留配置、密钥和日志。请手动核对曾自行修改过的转发规则。第三方软件及其无人值守设置会保留。

### 从源码构建 Windows 安装包

开发机需要 .NET 10 SDK 和 Inno Setup 6。使用 PowerShell 在项目根目录运行以下命令。若编译器位置不同，可通过 `-Compiler` 指定 ISCC.exe。可用 `-Runtime` 指定要打包的 .NET 10 补丁版本。Android 测试包单独构建。

```powershell
dotnet run --project tests -p:CheckInstaller=true
.\installer\Build.ps1
```

Windows 输出在 `output`。构建临时目录在 `.local`。发布前请自行完成代码签名，不要提交本机配置、密钥或生成的安装包。

### 直接运行源码

| 使用位置 | 入口 | 使用方法 |
|---|---|---|
| 被控 Windows 电脑 | `Start-Agent.cmd` 或原来的 `Start.cmd` | 运行前台守护与管理接口。需要 .NET 10 SDK、管理员权限及已有 Serve 转发，首次部署见下文 |
| 管理用 Windows 电脑 | `Start-Controller.cmd` | 安装 .NET 10 SDK，连接 Tailscale，双击启动。本机浏览器会打开 [设备列表](http://127.0.0.1:17891/)。不需要管理员权限或被控端配置 |
| Android 手机 | 重连控制端 APK | 连接同一 Tailscale 账号，打开应用，点「添加设备」，选择扫码或输入被控端的完整 HTTPS 地址 |

旧版被控端需要升级。前台版先按 Ctrl+C，再双击 `Start-Agent.cmd`。安装为服务的设备重新运行 `Install.ps1`。**不要把控制端的 17891 端口转发到 Serve**。被控端默认仍然监听 17890。

### 发现与管理设备

1. 每台被控电脑都有自己的管理地址，不同电脑可以使用相同的端口。在电脑浏览器打开启动窗口中绿色的 HTTPS 地址，点击应用列表下方的「手机扫码添加」。二维码在本机生成，只包含这台电脑的地址。在手机 APK 里点「添加设备」→「扫码添加」，允许使用相机，扫码后核对地址并点「添加」。也可以直接粘贴完整地址。Windows 控制端的 `127.0.0.1:17891` 只用于本机设备列表。每台手机首次至少要添加一台能访问的设备。
2. Windows 控制端从本机 `tailscale status --json` 获取候选地址。手机可从已知在线的被控端取得同一账号可见的在线候选设备。候选设备使用设置里的 HTTPS 端口，默认 9445。仅在收到有效的重连状态响应后自动加入。其他端口或需要密钥的设备可手动添加。每台设备的状态、日志和管理请求都直接发给该设备。
3. 每张卡片分别显示管理接口可达性、被控端组网探测结果和应用状态。「详情」可查看巡检时间、恢复次数、修改名称或从本机移除。移除后不再自动加入，可手动添加恢复。修改名称写回对应被控端。移除只影响本控制端。
4. 控制端默认每 10 秒刷新状态，单次超时 5 秒，连续失败 3 次标为暂不可达，之后每 15 秒重试。默认每 60 秒重新发现。可在「设置」中修改。页面隐藏或手机应用退到后台时停止发起新一轮轮询。控制端检测到自身断网或未连接组网时暂停操作并显示缓存。Android 的 VPN 标记只代表检测到 VPN，是否连通以各台设备的实际请求为准。
5. 管理接口失联可能由电脑关机、网络断开、Tailscale 或被控程序异常引起。状态只代表当前能验证的情况。外网探测仅在组网未验证时执行。恢复次数表示本次运行中已执行的恢复动作，实际通信结果见后续巡检。

### 按需查看日志

点击单台设备的「查看日志」才请求该设备的 `GET /api/logs`。首屏、自动发现、状态刷新、设备详情和恢复连接均不下载日志。选择日期或类型后再次点击「查看日志」才提交筛选。离线时可查看最近一次成功查询的本机缓存。更换筛选结果会覆盖本机该设备的缓存，点击「清除缓存」不影响被控端文件。请使用可信手机和浏览器配置文件。

日志以被控机当地时间按天记录，分为网络、组网、应用、系统和操作。普通巡检状态不变时不重复写入。默认保留 30 天，支持按 `YYYY-MM-DD` 及类型筛选。无日期时查最近 30 天内保留的记录，每次最多返回 200 条，按时间倒序。单文件最多读取尾部 256 KiB，每次合计最多读取 1 MiB。若要找更早的事件，可选具体日期。前台版日志在 `.local/foreground/logs`，安装版在 `%ProgramFiles%\Reconnect\logs`。仅保留在被控端的记录可在复网后主动查看，突然断电期间无法写日志。

### 编译 Android 测试包

使用 Android Studio 打开 `android` 目录，使用 Gradle 9.5.0、Android SDK 37 和 Build Tools 36.0.0。在已配置 Gradle 和 Android SDK 的终端中也可从仓库根目录执行以下命令。

```powershell
gradle -p android assembleDebug
```

测试包在 `android/build/outputs/apk/debug/`。APK 与 Windows 版共用 `controller/wwwroot` 及 `src/wwwroot/shared`，可离线打开列表。扫码使用相机权限，也可手动添加。请勿提交签名密钥、APK、实际配置或设备地址。运行 `node --test tests/controller.test.mjs` 和 `dotnet run --project tests` 可检查日志请求时机、保留期和设备筛选。

## 双击启动前台管理

适合临时用手机管理这台电脑。需要 Windows、.NET 10 SDK、已登录的 Tailscale 和管理员权限。请在可信、只有本人和管理员可修改的项目目录中运行。

1. 首次使用先运行 `Configure.ps1`。按 `s` 选择 Windows 服务，按 `p` 选择桌面程序，按 `b` 同时配置两者。向日葵可搜索 `AweSun` 或 `Sunlogin`，留意旧版本残留的服务。已有正确的 `config.json` 可跳过。
2. 关闭占用同一端口的监控测试或演示进程。双击项目根目录的 **Start.cmd**，允许 Windows 管理员提示。窗口会显示服务状态、已有的 Serve 地址、守护状态变化及手动操作结果。首次编译需要下载依赖。
3. 手机和电脑都用与被控机相同的 Tailscale 账号，打开窗口显示的 HTTPS 地址。没有入口时，按下文「用手机监控当前电脑」第 3 步配置一次 Serve。已有转发可直接复用，脚本不会更改转发规则。
4. 重新加载手机网页，确认顶部显示「前台管理」。点「启动」或「重启」并确认后才会操作对应目标。守护程序会按配置自动恢复 Tailscale。按 **Ctrl+C** 停止前台管理与守护并清理临时桌面任务，Serve 转发仍保留。脚本不安装后台服务，也不设置开机自启。

启动脚本每次读取 `tailscale serve status --json`，显示已转发到本地管理端口的 HTTPS 地址。窗口中的地址只在启动时读取一次。新电脑仍需先配置 Serve。守护程序每轮从 `tailscale status --json` 获取探测节点和地址，网页切换设备的 `devices` 列表则由用户配置。

前台模式无需填写密钥。管理接口只接受经本机以 LocalSystem 身份运行的 `tailscaled` 转发、且登录名与被控机一致的请求。电脑也请使用同一 HTTPS 地址，直接访问 `127.0.0.1` 无法管理。请妥善保护已登录该账号的设备。[Serve 身份信息](https://tailscale.com/docs/features/tailscale-serve#identity-headers)

## 本机演示

在安装了 .NET 10 SDK 的 Windows 电脑上，从仓库根目录运行以下命令。

```powershell
dotnet run --project src -- --demo
```

浏览器打开 [本机演示](http://127.0.0.1:17890/)。演示使用示例配置和模拟状态，所有操作只更新内存。结束时按 Ctrl+C。正式部署前请关闭演示，释放本机端口。

## 用手机监控当前电脑

电脑和手机使用同一个 Tailscale 用户账号登录，在手机上打开 Tailscale 连接。测试时需要电脑保持开机并运行监控进程，电脑端已安装 .NET 10 SDK、Tailscale。

1. 在仓库根目录运行 `./Configure.ps1`，按提示填本机名称，按 `s` 搜索并选择向日葵或 ToDesk 服务，回车保存。已有正确的 `config.json` 可以跳过这一步。
2. 在同一目录运行 `dotnet run --project src -- --monitor`，保持终端打开。这个模式读取本机真实状态，允许修改名称，关闭自动恢复和手动重启。管理页在前台按巡检间隔刷新。先在电脑上打开 [本机页面](http://127.0.0.1:17890/)。
3. 在另一个 PowerShell 窗口执行 `tailscale serve status`，选择未占用的 HTTPS 端口。下面的命令将组网内的 9445 转发到本机 17890。若已更改配置中的 `port`，请同步修改目标端口。首次使用按提示启用 HTTPS。[Tailscale Serve 说明](https://tailscale.com/docs/features/tailscale-serve)

```powershell
tailscale serve --bg --https=9445 http://127.0.0.1:17890
```

4. 手机浏览器打开上一步返回的完整 `https://…ts.net:9445/` 地址。可随时用 `tailscale serve status` 找回地址。手机上的 `127.0.0.1` 指向手机自己。
5. 监控模式直接进入页面，旧版的 `monitor.key` 可以忽略。可以关掉手机 Wi-Fi，保留 Tailscale 连接，用移动网络验证远程访问。
6. 测试结束先执行 `tailscale serve --https=9445 off` 关闭此入口，再在监控终端按 Ctrl+C。Serve 的 `--bg` 配置会保留，启动免登录的本地演示前务必先关闭指向该端口的转发。

监控模式允许本机用户直接访问 `127.0.0.1` 或 `localhost` 并改名。远程访问使用本机 Serve 域名，后台将 Serve 转发的登录名与被控机当前 Tailscale 用户比对。同一 Tailnet 内的其他用户、带标签的设备、身份缺失或无法核实的请求会被拒绝。请保持后端仅监听回环地址，使用 Tailscale Serve 提供远程入口。[Serve 身份信息](https://tailscale.com/docs/features/tailscale-serve#identity-headers)

如果网页打不开，先检查电脑本机页面，再核对返回的地址、手机 Tailscale 连接和组网访问规则。网页能打开但显示「暂未探通其他设备」时，检查的是电脑主动发出的 TSMP 探测，手机访问网页属于相反方向的 HTTPS 连接。

## 在被控机上部署

1. 安装 .NET 10 SDK 和 Tailscale，登录后在 Tailscale 的 Preferences 中勾选 Run unattended。在管理后台检查该设备的密钥到期时间。[Windows 无人值守说明](https://tailscale.com/docs/how-to/run-unattended)
2. 在仓库目录打开管理员 PowerShell，运行 `./Configure.ps1`。输入自定义设备名，用 `s` 按名称搜索服务，`p` 选择当前用户正在运行的桌面程序，或用 `b` 同时登记服务及桌面路径。可重复添加多个对象，按回车保存。首次配置从 `config.example.json` 生成本地 `config.json`。示例中的两个目标默认禁用。选中同 ID 可更新配置。
3. 检查 `config.json`，特别是 Tailscale 的实际安装路径、服务名或程序完整路径。只登记可信的应用。选择服务模式时填写 Windows 服务的 Name。服务模式支持开机无人登录。桌面模式需要选定用户已经登录，重启会关闭该用户会话下所有匹配路径的进程，可能丢失未保存内容。
4. 运行 `./Install.ps1`。脚本编译项目，将配置和程序复制到 `%ProgramFiles%\Reconnect`，安装并启动 Reconnect 服务。桌面程序默认以安装者身份运行，可用 `./Install.ps1 -DesktopUser '计算机名\用户名'` 指定登录用户。脚本为各桌面目标创建按需运行的交互式计划任务。
5. 用 `tailscale serve status` 检查可用的 HTTPS 端口，再在被控机上执行下方命令。示例使用 9445，请避开已有服务。首次使用可能需要在 Tailnet 中启用 HTTPS。限定有权访问该端口的 Tailscale 用户或设备。[Serve 文档](https://tailscale.com/docs/features/tailscale-serve)

```powershell
tailscale serve --bg --https=9445 http://127.0.0.1:17890
```

6. 在手机或电脑上打开命令返回的 HTTPS 地址。登录密钥由安装脚本在被控机生成，管理员可在本机查看 `%ProgramFiles%\Reconnect\access.key`。浏览器在当前标签页的会话存储中保留密钥，点「退出」清除。每台电脑单独生成密钥。请勿把密钥放进链接、仓库或截图。
7. 在仍可现场操作时测试一次重启电脑后无人登录的访问。再用网页验证已登记的目标。页面显示的是本机服务或进程状态，远控客户端的云端上线情况需在主控端确认。

## 自定义名称和多设备

在网页点「当前设备」旁的「修改名称」，输入新名称并保存。前台管理和监控测试写回项目根目录的 `config.json`，正式服务写回安装目录的 `config.json`，演示模式只保留到进程退出。此操作仅修改当前设备的显示名。Windows 主机名、Tailscale 地址和其他电脑上的菜单别名独立管理。

用配置助手的 `d` 选项添加其他设备的名称和 Serve 地址，或手动编辑以下字段。设备菜单直接导航至选中电脑的管理页，各站点独立验证身份。可将每台电脑的入口加入书签，起始设备关机时可直接打开其他设备。

```json
{
  "deviceName": "办公电脑 01",
  "devices": [
    { "name": "工作站", "url": "https://workstation.example.ts.net:9445/" }
  ]
}
```

更新项目目录中的本机配置后重新运行安装脚本。升级默认沿用已安装实例的显示名称，执行 `./Install.ps1 -UseConfigDeviceName` 可使用项目配置中的名称。网页只允许操作已启用的目标 ID，实际服务名、路径和操作模式由被控机决定。修改或移除桌面目标后，可在任务计划程序中清理对应的旧任务 `Reconnect-<id>`。

## config.json 参数

安装前调整仓库根目录的 `config.json`。测试模式从这里读取，正式服务从 `%ProgramFiles%\Reconnect\config.json` 读取。网页修改本机名称后立即生效。其余设置在进程启动时读取，改动后请重新运行监控或重新部署。时间单位在字段名中标明。

### 设备与日志

| 字段 | 示例或默认值 | 用途 |
|---|---|---|
| `deviceName` | 办公电脑 01 | 本机在管理页上的显示名，必填。网页输入会去掉首尾空白，限 1 到 64 个 UTF-16 代码单元 |
| `port` | 17890 | 本地 HTTP 监听端口，1024 到 65535，绑定 127.0.0.1。手机访问 Serve 提供的独立 HTTPS 端口 |
| `autoRecovery` | `true` | 是否自动恢复 Tailscale。关闭后继续检测状态，仍可手动管理已登记应用 |
| `desktopUser` | 当前用户 | 图形向导写入的桌面任务登录用户。使用配置管理修改并重新生成任务 |
| `allowServeManagement` | `false` | 仅适用于安装版服务。默认保留原有密钥验证，控制端可在手动添加后输入密钥，仅在当前会话使用。设为 `true` 并重新安装后，同账号、通过本机 Tailscale 进程转发的请求也可直接管理。此时请保护好该账号的所有设备。前台版默认已支持同账号访问 |
| `devices` | `[]` | 设备切换菜单中的其他电脑，可留空。守护探测节点由 Tailscale 自动发现 |
| `devices[].name` | 工作站 | 其他设备在本机菜单中的别名，手动维护 |
| `devices[].url` | `https://workstation.example.ts.net:9445/` | 对方的 Tailscale Serve 根地址，使用 HTTPS，不带账号、查询参数或密钥 |
| `logging.retentionDays` | 30 | 日志保留天数，1 到 3650。每天首次写日志时清理旧日志 |

### tailscale

下表各字段位于 `tailscale` 对象内。

| 字段 | 示例或默认值 | 用途 |
|---|---|---|
| `executablePath` | `C:\Program Files\Tailscale\tailscale.exe` | Tailscale 命令行程序的绝对路径。配置助手依次查找服务安装目录、PATH、配置中的原路径。运行时直接使用已保存的路径。JSON 的反斜杠需写成 `\\` |
| `checkIntervalSeconds` | 30 | 正常巡检结束后的等待秒数，5 到 3600。监控测试网页也按此间隔刷新 |
| `failureThreshold` | 3 | 触发普通异常复测的连续本机异常轮数，1 到 30。仅对端不可达时清零 |
| `probeTimeoutSeconds` | 5 | 外网探测与单次 TSMP 的超时秒数，1 到 60。CLI 进程额外预留 1 秒，整轮对端探测额外预留 2 秒 |
| `networkRecoveryDelaySeconds` | 120 | 复网后等待外网稳定的秒数，0 到 3600。期间再次断网会重新计时，组网已通则直接通过 |
| `restartCooldownSeconds` | 300 | 两次自动恢复动作之间的最小间隔秒数，30 到 86400 |
| `managementIdleGraceSeconds` | 120 | 网页管理操作后暂缓自动恢复的秒数，0 到 3600。普通查看状态不会延长保护 |
| `internetChecks` | 见示例配置 | 非空 HTTPS 地址数组。仅当组网探测未成功时，由被控机并行发起 GET，跳过系统代理，禁止自动跳转。任一地址返回 2xx 即判外网可用。应选择当地直连稳定且无需登录的地址 |
| `scheduledCheck.enabled` | `true` | 启用定时检查。日常巡检及复网恢复仍独立运行 |
| `scheduledCheck.intervalHours` | 1 | 定时周期，允许 1、2、3、4、6、8、12、24 小时，从当地午夜对齐 |
| `scheduledCheck.minute` | 0 | 计划执行的分钟，0 到 59。例如周期 3 小时、分钟 15 对应 00:15、03:15 等 |
| `scheduledCheck.retryCount` | 3 | 首次探测失败后额外重试的次数，0 到 10。默认共 4 次，任一次通信成功就结束 |
| `scheduledCheck.retryIntervalSeconds` | 10 | 复测开始时间的目标间隔，1 到 120 秒。上次探测耗时超过间隔时立即继续。普通异常、复网和定时检查共用复测参数 |
| `scheduledCheck.restartIfUnverified` | `true` | 定时或复网检查时，允许外网可用但组网始终无法验证时兜底重启。所有对端离线也可能触发 |

### targets 数组

每个对象代表一项可由网页手动管理的程序。可按需增加多个对象。

同时填好 `serviceName` 和 `executablePath` 后，切换时只改该目标的 `mode`。前台管理按 Ctrl+C 后重新双击 `Start.cmd`，安装版重新运行 `Install.ps1` 更新配置和任务。请从目标电脑的客户端快捷方式核实桌面程序路径，当前只支持无需启动参数的客户端。

组合模式 `both` 在网页分别显示服务和桌面进程状态。确认操作后先尝试关闭该用户会话中路径匹配的客户端，再启动或重启服务。服务运行后等待 2 秒，若客户端已自行启动就复用，否则在交互式用户会话中启动。服务与桌面端可以共用同一个 exe，匹配桌面进程时会排除系统服务所在的会话 0。进程存在不保证显示托盘图标或已连接远控平台。

前台版使用当前会话的临时计划任务，建议使用当前登录用户确认 UAC。安装版使用指定用户的交互式任务，用户未登录时仍可恢复服务。安装版的组合模式还会在指定用户登录时检查服务，如果服务已运行且客户端缺失则尝试补启动客户端。修改或移除目标后，旧任务名为 `Reconnect-<id>` 和 `Reconnect-<id>.stop`。

| 字段 | 示例或默认值 | 用途 |
|---|---|---|
| `id` | `sunlogin` | 固定且唯一的程序 ID，1 到 48 位英文字母、数字、下划线或连字符，忽略大小写去重 |
| `name` | 向日葵 | 网页上的程序名称，必填 |
| `enabled` | `false` | 启用后才会在当前设备上展示及允许管理 |
| `mode` | `service` | `service` 仅管理系统服务，`process` 仅管理桌面程序，`both` 同时管理两者 |
| `serviceName` | 空字符串 | `service` 和 `both` 必填，填写目标机上的服务 Name。禁止选择 Tailscale 和 Reconnect 自身 |
| `executablePath` | 空字符串 | `process` 和 `both` 必填，填目标 .exe 的绝对路径。每次动态匹配进程，避免保存易变化的 PID |
| `restartDelaySeconds` | 5 | 目标停止后到重新启动前的等待秒数，0 到 30。已经停止的服务直接启动 |

## 守护规则

- 默认每 30 秒巡检。通过 `tailscale status --json` 发现可见节点，优先探测在线节点。用 `tailscale ping --tsmp` 验证隧道，任一节点成功即跳过本轮恢复。探测有并发和时间上限，大型网络中单轮可能只覆盖部分节点。[TSMP 探测说明](https://tailscale.com/docs/reference/ping-types)
- 组网探测失败时检查 `internetChecks` 中的 HTTPS 地址，任一成功即认为外网可用。可换成当地稳定可达的地址。外网不可用时等待，复网稳定 120 秒后再检查。
- 平时只有对端失联时继续观察。本机服务停止、持续无响应或断开达到 3 轮时，复测后尝试启动服务、重启服务或恢复连接。明确需要登录或设备授权时记录状态，等待人工处理。
- 每个整点首次检测失败后，默认再试 3 次，目标间隔 10 秒。外网正常且始终无法验证组网时，允许兜底重启一次。所有对端关机也可能触发该规则。将 `restartIfUnverified` 改为 `false` 可关闭整点和复网后的未知状态兜底。
- `scheduledCheck.intervalHours` 按本地午夜对齐，可设为 1、2、3、4、6、8、12、24，`minute` 控制触发分钟。调整 `retryCount` 和 `retryIntervalSeconds` 可修改复测策略。普通巡检和复网恢复独立于定时开关。
- 网页执行操作期间及完成后 120 秒内暂缓组网重启。恢复动作之间至少间隔 300 秒。日志保存在安装目录的 `logs` 下，默认保留 30 天。

## 停用

管理员可以用 `Stop-Service Reconnect` 停止守护和管理页，执行 `Set-Service Reconnect -StartupType Disabled` 取消自启。使用 `tailscale serve --https=9445 off` 关闭本工具占用的端口，端口号按实际部署修改。

仓库只包含配置示例。实际配置、密钥、备份、运行日志和编译输出均应留在本机。
