param([switch]$Elevated)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    if ($Elevated) { throw '需要管理员权限来管理 Windows 服务。' }
    Write-Host '请在 UAC 提示中允许启动前台管理。'
    $arguments = '-NoProfile -ExecutionPolicy Bypass -File "{0}" -Elevated' -f $PSCommandPath
    Start-Process -FilePath "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -ArgumentList $arguments -Verb RunAs -WindowStyle Normal
    exit 0
}

$temporaryTasks = @()
try {
    $Host.UI.RawUI.WindowTitle = '重连 · 前台管理'
    if (!(Test-Path -LiteralPath '.\config.json' -PathType Leaf)) { & .\Configure.ps1 }
    $settings = Get-Content -Raw -LiteralPath '.\config.json' -Encoding UTF8 | ConvertFrom-Json
    $cli = $settings.tailscale.executablePath
    if (!(Test-Path -LiteralPath $cli -PathType Leaf) -or [IO.Path]::GetFileName($cli) -ne 'tailscale.exe') {
        throw '请先运行 Configure.ps1，核对 Tailscale 安装路径。'
    }
    $port = [int]$settings.port
    $listener = Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue |
        Where-Object { $_.LocalAddress -in '127.0.0.1','0.0.0.0','::' } | Select-Object -First 1
    if ($listener) {
        throw "端口 $port 正由 PID $($listener.OwningProcess) 使用。请先关闭监控测试、其他管理窗口或已安装的 Reconnect 服务。"
    }
    $targets = @($settings.targets | Where-Object enabled)
    if (!$targets.Count) { throw '请先运行 Configure.ps1，按 s 添加要管理的服务。' }
    foreach ($target in $targets) {
        if ($target.mode -in 'process','both') {
            if (!(Test-Path -LiteralPath $target.executablePath -PathType Leaf)) { throw "请核对 $($target.name) 的桌面路径 executablePath" }
            Write-Host "$($target.name) · 桌面程序 · $($target.executablePath)"
        }
        if ($target.mode -eq 'process') { continue }
        $service = Get-Service -Name ([WildcardPattern]::Escape($target.serviceName))
        if ($service.Name -ne $target.serviceName) { throw "请核对服务名 $($target.serviceName)" }
        Write-Host "$($target.name) · $($service.Name) · $($service.Status)"
    }

    Write-Host '正在准备前台管理程序…'
    $output = Join-Path $PSScriptRoot '.local\foreground'
    $env:DOTNET_CLI_HOME = Join-Path $PSScriptRoot '.local'
    $env:NUGET_PACKAGES = Join-Path $env:DOTNET_CLI_HOME 'packages'
    $project = Get-Item -LiteralPath '.\src\Reconnect.csproj'
    $assets = Get-Item -LiteralPath '.\src\obj\project.assets.json' -ErrorAction SilentlyContinue
    # Prefer the previous restore when starting during an outage.
    $cached = $assets -and $assets.LastWriteTimeUtc -ge $project.LastWriteTimeUtc
    if ($cached) { dotnet publish $project.FullName -c Release -o $output --nologo --no-restore }
    if (!$cached -or $LASTEXITCODE) { dotnet publish $project.FullName -c Release -o $output --nologo }
    if ($LASTEXITCODE) { throw '编译失败，请检查 .NET 10 SDK 和 NuGet 依赖。' }

    $exe = Join-Path $output 'Reconnect.exe'
    & $exe --check-foreground
    if ($LASTEXITCODE) { throw '配置验证失败' }
    . .\DesktopTasks.ps1
    $env:RECONNECT_TASK_PREFIX = "Reconnect-Front-$([Guid]::NewGuid().ToString('N'))-"
    foreach ($target in $targets) {
        if ($target.mode -eq 'service') { continue }
        $taskName = "$env:RECONNECT_TASK_PREFIX$($target.id)"
        $temporaryTasks += $taskName
        if ($target.mode -eq 'both') { $temporaryTasks += "$taskName.stop" }
        Register-ReconnectDesktopTasks -Target $target -Exe $exe -User $principal.Identity.Name -Prefix $env:RECONNECT_TASK_PREFIX -Foreground
    }

    $backend = "http://127.0.0.1:$port"
    $serve = $null
    try { $serve = & $cli serve status --json | ConvertFrom-Json }
    catch { Write-Warning '暂时无法读取 Tailscale Serve 状态，继续启动守护。' }
    $urls = foreach ($entry in $serve.Web.PSObject.Properties) {
        if ($entry.Value.Handlers.'/'.Proxy -eq $backend) { "https://$($entry.Name)/" }
    }
    if ($urls) {
        foreach ($url in $urls) { Write-Host "手机和电脑管理地址  $url" -ForegroundColor Green }
        Write-Host '在电脑浏览器打开上方绿色地址，点击应用列表下方的「手机扫码添加」即可显示二维码。'
    } else {
        Write-Warning "未找到指向 $backend 的 Serve 入口。请在另一个管理员窗口检查 tailscale serve status，选用空闲端口配置转发。"
    }
    Write-Host '请保持此窗口打开。用同一 Tailscale 账号访问 HTTPS 管理地址，按 Ctrl+C 停止。'
    & $exe --foreground
    if ($LASTEXITCODE) { throw "前台管理已退出，返回码 $LASTEXITCODE" }
} catch {
    Write-Host $_.Exception.Message -ForegroundColor Red
    if ($Elevated) { [void](Read-Host '按回车关闭窗口') }
    exit 1
} finally {
    foreach ($name in $temporaryTasks) {
        Unregister-ScheduledTask -TaskName $name -Confirm:$false -ErrorAction SilentlyContinue
    }
}
