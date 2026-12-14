#Requires -RunAsAdministrator
param([ValidateSet('Automatic','Manual','Prepare','Resume','Remove')] [string]$Operation)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$base = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'Reconnect'
$exe = Join-Path $base 'Reconnect.exe'
$cfg = Join-Path $base 'config.json'
$key = Join-Path $base 'access.key'
$flag = Join-Path $base 'resume.flag'
$sc = Join-Path $env:SystemRoot 'System32\sc.exe'
if ($Operation -in 'Automatic','Manual') { . (Join-Path $base 'DesktopTasks.ps1') }

function Get-ReconnectTasks {
    Get-ScheduledTask -TaskPath '\' | Where-Object {
        $_.TaskName -like 'Reconnect-*' -and $_.Actions.Count -eq 1 -and
        $_.Actions[0].Execute -eq $exe -and
        $_.Actions[0].Arguments -match '^--desktop(-stop)? ([a-zA-Z0-9_-]+)$' -and
        $_.TaskName -eq ("Reconnect-" + $Matches[2] + $(if ($Matches[1]) {'.stop'}))
    }
}
function Stop-ReconnectAgent {
    $item = Get-Service -Name Reconnect -ErrorAction SilentlyContinue
    if ($item -and $item.Status -ne 'Stopped') {
        Stop-Service -Name Reconnect -ErrorAction Stop
        $item.WaitForStatus('Stopped',[TimeSpan]::FromSeconds(30))
    }
}
function Start-ReconnectAgent {
    Start-Service -Name Reconnect
    (Get-Service -Name Reconnect).WaitForStatus('Running',[TimeSpan]::FromSeconds(30))
}
function Invoke-ReconnectDeployment {
    $existing = Get-CimInstance Win32_Service -Filter "Name='Reconnect'"
    if ($existing -and $existing.PathName.Trim('"') -ne $exe) { throw '发现其他同名服务，请先核对安装位置。' }
    if ($Operation -eq 'Prepare') {
        if ($existing -and $existing.State -eq 'Running') {
            [IO.File]::WriteAllText($flag,'restart')
            Stop-ReconnectAgent
        }
        return
    }
    if ($Operation -eq 'Resume') {
        if ((Test-Path -LiteralPath $flag) -and $existing) {
            Start-ReconnectAgent
            [IO.File]::Delete($flag)
        }
        return
    }
    if ($Operation -eq 'Remove') {
        Stop-ReconnectAgent
        Get-ReconnectTasks | Unregister-ScheduledTask -Confirm:$false
        if ($existing) {
            & $sc delete Reconnect | Out-Null
            if ($LASTEXITCODE) { throw '无法删除 Reconnect 服务' }
        }
        return
    }
    $plan = Get-Content -Raw -LiteralPath "$cfg.pending" -Encoding UTF8 | ConvertFrom-Json
    $listeners = Get-NetTCPConnection -LocalPort $plan.port -State Listen -ErrorAction SilentlyContinue
    foreach ($listener in $listeners) {
        if ($listener.LocalAddress -in '127.0.0.1','0.0.0.0','::' -and
            (!$existing -or $listener.OwningProcess -ne $existing.ProcessId)) {
            throw "本机端口 $($plan.port) 已占用。请先按 Ctrl+C 关闭旧的前台管理窗口，再保存。"
        }
    }
    $oldTasks = @(Get-ReconnectTasks)
    $oldXml = @{}
    foreach ($task in $oldTasks) {
        $oldXml[$task.TaskName] = Export-ScheduledTask -TaskName $task.TaskName -TaskPath '\'
    }
    $desktop = @($plan.targets | Where-Object { $_.enabled -and $_.mode -in 'process','both' })
    foreach ($target in $desktop) {
        $prefix = "Reconnect-$($target.id)"
        foreach ($name in $prefix, "$prefix.stop") {
            if (!$oldXml.ContainsKey($name) -and (Get-ScheduledTask -TaskName $name -TaskPath '\' -ErrorAction SilentlyContinue)) {
                throw "任务 $name 已由其他程序占用。"
            }
        }
    }
    $user = $plan.desktopUser
    if (!$user) { $user = [Security.Principal.WindowsIdentity]::GetCurrent().Name }
    if (!(Test-Path -LiteralPath $key)) {
        $bytes = New-Object byte[] 32
        $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
        try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
        New-Item -Path $key -ItemType File | Out-Null
        & "$env:SystemRoot\System32\icacls.exe" $key /inheritance:r /grant:r '*S-1-5-18:F' '*S-1-5-32-544:F' | Out-Null
        if ($LASTEXITCODE) { [IO.File]::Delete($key); throw '密钥文件权限设置失败' }
        [IO.File]::WriteAllText($key,[Convert]::ToBase64String($bytes))
    }
    if ([IO.File]::ReadAllText($key).Trim().Length -lt 32) { throw '已有访问密钥无效，请手动检查 access.key。' }
    $previous = Test-Path -LiteralPath $cfg
    $changed = $false
    $created = $false
    Stop-ReconnectAgent
    try {
        if ($previous) { [IO.File]::Replace("$cfg.pending",$cfg,"$cfg.bak") }
        else { [IO.File]::Move("$cfg.pending",$cfg) }
        $changed = $true
        foreach ($task in $oldTasks) { Unregister-ScheduledTask -InputObject $task -Confirm:$false }
        foreach ($target in $desktop) {
            Register-ReconnectDesktopTasks -Target $target -Exe $exe -User $user -Prefix 'Reconnect-'
        }
        if (!$existing) {
            New-Service -Name Reconnect -BinaryPathName ('"' + $exe + '"') -StartupType $Operation -DisplayName 'Reconnect 组网守护' | Out-Null
            $created = $true
        } else { Set-Service -Name Reconnect -StartupType $Operation }
        & $sc failure Reconnect reset= 86400 actions= restart/30000/restart/60000/restart/120000 | Out-Null
        if ($LASTEXITCODE) { throw '设置故障恢复失败' }
        Start-ReconnectAgent
        $ready = $false
        for ($i=0; $i -lt 15; $i++) {
            $svc = Get-CimInstance Win32_Service -Filter "Name='Reconnect'"
            if ($svc.State -ne 'Running') { break }
            $tcp = Get-NetTCPConnection -LocalAddress 127.0.0.1 -LocalPort $plan.port -State Listen -ErrorAction SilentlyContinue
            if ($tcp -and $tcp.OwningProcess -eq $svc.ProcessId) { $ready = $true; break }
            Start-Sleep -Milliseconds 500
        }
        if (!$ready) { throw "服务没有成功监听 $($plan.port)，请关闭占用端口的前台版后重试。" }
    } catch {
        $reason = $_.Exception.Message
        Stop-ReconnectAgent
        if ($changed) {
            if ($previous) { [IO.File]::Copy("$cfg.bak",$cfg,$true) } else { [IO.File]::Delete($cfg) }
            Get-ReconnectTasks | Unregister-ScheduledTask -Confirm:$false
            foreach ($name in $oldXml.Keys) {
                Register-ScheduledTask -TaskName $name -Xml $oldXml[$name] -Force | Out-Null
            }
        }
        if ($created) { & $sc delete Reconnect | Out-Null }
        if ($existing) {
            $type = @{Auto='Automatic';Manual='Manual';Disabled='Disabled'}[$existing.StartMode]
            Set-Service -Name Reconnect -StartupType $type
            if ($existing.State -eq 'Running') { Start-ReconnectAgent }
        }
        throw $reason
    }
}
try { Invoke-ReconnectDeployment }
catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }
