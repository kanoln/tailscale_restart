# Run from a local checkout. Only writes the ignored config.json.
$ErrorActionPreference = 'Stop'
$file = Join-Path $PSScriptRoot 'config.json'
$source = if (Test-Path -LiteralPath $file) { $file } else { Join-Path $PSScriptRoot 'config.example.json' }
$config = Get-Content -Raw -Encoding UTF8 -LiteralPath $source | ConvertFrom-Json
$name = Read-Host "设备名称（回车保留 $($config.deviceName)）"
if ($name.Trim()) { $config.deviceName = $name.Trim() }
$services = @(Get-CimInstance -ClassName Win32_Service | Sort-Object DisplayName)
$cli = Get-Command tailscale.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
$servicePath = ($services | Where-Object Name -eq 'Tailscale' | Select-Object -First 1).PathName
$candidates = @()
if ($servicePath -match '^\s*"?(.+?\.exe)"?(?:\s|$)') {
    $folder = Split-Path -Parent ([Environment]::ExpandEnvironmentVariables($Matches[1]))
    if ($folder) { $candidates += Join-Path $folder 'tailscale.exe' }
}
if ($cli) { $candidates += $cli.Source }
$candidates += $config.tailscale.executablePath
$detected = $candidates | Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) } | Select-Object -First 1
if ($detected) { $config.tailscale.executablePath = $detected }
else { Write-Warning '请手动填写 config.json 中的 tailscale.executablePath' }
Write-Host "Tailscale 路径 $($config.tailscale.executablePath)"
while ($true) {
    $action = Read-Host '选择操作 [s] 添加服务 [b] 服务和桌面程序 [p] 添加桌面程序 [d] 添加设备链接 [Enter] 保存'
    if (!$action) { break }
    if ($action -eq 'd') {
        $aliasName = Read-Host '其他设备的显示名称'
        $url = Read-Host '该设备的 https://...ts.net:端口/ 地址'
        $config.devices = @($config.devices | Where-Object { $_.url -ne $url }) + @([pscustomobject]@{name=$aliasName; url=$url})
        continue
    }
    if ($action -in 's','b') {
        $query = Read-Host '输入服务名或路径关键词（如 AweSun、Sunlogin、ToDesk，回车列出全部）'
        $items = @($services | Where-Object {
            "$($_.Name) $($_.DisplayName) $($_.PathName)" -match [regex]::Escape($query)
        } | Select-Object Name, DisplayName, State, ProcessId)
        $mode = 'service'
    } elseif ($action -eq 'p') {
        $items = @(Get-Process | Where-Object {
            $_.SessionId -eq (Get-Process -Id $PID).SessionId -and $_.Path
        } | Sort-Object Path -Unique | Select-Object ProcessName, Path)
        $mode = 'process'
    } else { continue }
    for ($i = 0; $i -lt $items.Count; $i++) {
        $item = $items[$i]
        if ($mode -eq 'service') {
            $binary = ($services | Where-Object Name -eq $item.Name | Select-Object -First 1).PathName
            $binary = $binary -replace '(?i)^"?(.+?\.exe)"?(?:\s.*)?$', '$1'
            if ($binary -notmatch '(?i)\.exe$') { $binary = '' }
            Write-Host "[$i] $($item.Name)  $($item.DisplayName)  $($item.State)  $binary"
        } else { Write-Host "[$i] $($item.Path)" }
    }
    $index = 0
    if (![int]::TryParse((Read-Host '选择编号（回车取消）'), [ref]$index) -or $index -lt 0 -or $index -ge $items.Count) { continue }
    $selected = $items[$index]
    $desktopPath = [string]$selected.Path
    if ($action -eq 'b') {
        $mode = 'both'
        $desktopPath = (Read-Host '请从桌面快捷方式的目标复制客户端 exe 完整路径，不含参数').Trim().Trim('"')
        if ($desktopPath -notmatch '(?i)\.exe$' -or !(Test-Path -LiteralPath $desktopPath -PathType Leaf)) {
            Write-Warning '桌面程序路径无效'
            continue
        }
    }
    $id = Read-Host '程序 ID（例如 sunlogin 或 todesk，同 ID 更新）'
    if ($id -notmatch '^[a-zA-Z0-9_-]{1,48}$') { Write-Warning '无效 ID'; continue }
    $label = Read-Host '网页显示名称'
    if (!$label.Trim()) { continue }
    $target = [pscustomobject]@{
        id = $id
        name = $label
        enabled = $true
        mode = $mode
        serviceName = [string]$selected.Name
        executablePath = $desktopPath
        restartDelaySeconds = 5
    }
    $config.targets = @($config.targets | Where-Object { $_.id -ne $id }) + @($target)
}
$config | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath "$file.tmp" -Encoding UTF8
if (Test-Path -LiteralPath $file) {
    [IO.File]::Replace("$file.tmp", $file, "$file.bak")
} else { [IO.File]::Move("$file.tmp", $file) }
Write-Host "已保存 $file 。请核对路径、名称和启用项后再安装。"
