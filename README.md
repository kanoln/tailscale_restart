# 重连 · Tailscale Restart

在每台 Windows 被控机上运行一个开机自启的守护服务。外网恢复后，服务检查 Tailscale 是否重新连通。手机或电脑加入同一个 Tailnet 后，用浏览器选择设备，手动启动或重启已登记的向日葵、ToDesk 或其他应用。

## 本机演示

在安装了 .NET 10 SDK 的 Windows 电脑上，从仓库根目录运行以下命令。

```powershell
dotnet run --project src -- --demo
```

浏览器打开 [本机演示](http://127.0.0.1:17890/)。演示使用示例配置和模拟状态，所有操作只更新内存。结束时按 Ctrl+C。正式部署前请关闭演示，释放本机端口。

## 在被控机上部署

1. 安装 .NET 10 SDK 和 Tailscale，登录后在 Tailscale 的 Preferences 中勾选 Run unattended。在管理后台检查该设备的密钥到期时间。[Windows 无人值守说明](https://tailscale.com/docs/how-to/run-unattended)
2. 在仓库目录打开管理员 PowerShell，运行 `./Configure.ps1`。输入自定义设备名，用 `s` 按名称搜索服务，或用 `p` 选择当前用户正在运行的桌面程序。可重复添加多个对象，按回车保存。首次配置从 `config.example.json` 生成本地 `config.json`。示例中的两个目标默认禁用。选中同 ID 可更新配置。
3. 检查 `config.json`，特别是 Tailscale 的实际安装路径、服务名或程序完整路径。只登记可信的应用。选择服务模式时填写 Windows 服务的 Name。服务模式支持开机无人登录。桌面模式需要选定用户已经登录，重启会关闭该用户会话下所有匹配路径的进程，可能丢失未保存内容。
4. 运行 `./Install.ps1`。脚本编译项目，将配置和程序复制到 `%ProgramFiles%\Reconnect`，安装并启动 Reconnect 服务。桌面程序默认以安装者身份运行，可用 `./Install.ps1 -DesktopUser '计算机名\用户名'` 指定登录用户。脚本为各桌面目标创建按需运行的交互式计划任务。
5. 用 `tailscale serve status` 检查可用的 HTTPS 端口，再在被控机上执行下方命令。示例使用 9445，请避开已有服务。首次使用可能需要在 Tailnet 中启用 HTTPS。限定有权访问该端口的 Tailscale 用户或设备。[Serve 文档](https://tailscale.com/docs/features/tailscale-serve)

```powershell
tailscale serve --bg --https=9445 http://127.0.0.1:17890
```

6. 在手机或电脑上打开命令返回的 HTTPS 地址。登录密钥由安装脚本在被控机生成，管理员可在本机查看 `%ProgramFiles%\Reconnect\access.key`。浏览器在当前标签页的会话存储中保留密钥，点「退出」清除。每台电脑单独生成密钥。请勿把密钥放进链接、仓库或截图。
7. 在仍可现场操作时测试一次重启电脑后无人登录的访问。再用网页验证已登记的目标。页面显示的是本机服务或进程状态，远控客户端的云端上线情况需在主控端确认。

## 自定义名称和多设备

`deviceName` 是本机显示名，修改它无需改 Windows 主机名。用配置助手的 `d` 选项添加其他设备的名称和 Serve 地址，或手动编辑以下字段。设备菜单直接导航至选中电脑的管理页，各站点独立验证身份。可将每台电脑的入口加入书签，起始设备关机时可直接打开其他设备。

```json
{
  "deviceName": "办公电脑 01",
  "devices": [
    { "name": "工作站", "url": "https://workstation.example.ts.net:9445/" }
  ]
}
```

更新项目目录中的本机配置后重新运行安装脚本。网页只能提交已启用的目标 ID，实际服务名、路径和操作模式由被控机决定。修改或移除桌面目标后，可在任务计划程序中清理对应的旧任务 `Reconnect-<id>`。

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
