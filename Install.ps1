#Requires -RunAsAdministrator
param(
    [string]$DesktopUser = [Security.Principal.WindowsIdentity]::GetCurrent().Name,
    [switch]$UseConfigDeviceName
)
$ErrorActionPreference = 'Stop'
$destination = Join-Path $env:ProgramFiles 'Reconnect'
$publish = Join-Path $PSScriptRoot '.local\publish'
$exe = Join-Path $destination 'Reconnect.exe'
$source = Join-Path $PSScriptRoot 'config.json'
$settings = Get-Content -Raw -LiteralPath $source -Encoding UTF8 | ConvertFrom-Json
if (!(Test-Path -LiteralPath $settings.tailscale.executablePath -PathType Leaf)) { throw '请先在 config.json 指定正确的 Tailscale 路径' }
Get-Service -Name Tailscale -ErrorAction Stop | Out-Null
foreach ($target in $settings.targets) {
    if (!$target.enabled) { continue }
    if ($target.mode -eq 'service') {
        $service = Get-Service -Name ([WildcardPattern]::Escape($target.serviceName)) -ErrorAction Stop
        if ($service.Name -ne $target.serviceName) { throw '请填写准确的服务名' }
    } elseif (!(Test-Path -LiteralPath $target.executablePath -PathType Leaf)) { throw '桌面程序路径不存在' }
}
dotnet publish (Join-Path $PSScriptRoot 'src') -c Release -o $publish
if ($LASTEXITCODE) { throw '发布失败' }
$installedConfig = Join-Path $destination 'config.json'
$publishedConfig = Join-Path $publish 'config.json'
if (!$UseConfigDeviceName -and (Test-Path -LiteralPath $installedConfig)) {
    $settings.deviceName = (Get-Content -Raw -Encoding UTF8 -LiteralPath $installedConfig | ConvertFrom-Json).deviceName
    $settings | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath $publishedConfig -Encoding UTF8
} else {
    Copy-Item -LiteralPath $source -Destination $publishedConfig
}
& (Join-Path $publish 'Reconnect.exe') --check
if ($LASTEXITCODE) { throw '配置验证失败' }
$existing = Get-CimInstance Win32_Service -Filter "Name='Reconnect'"
if ($existing -and $existing.PathName.Trim('"') -ne $exe) { throw '系统中已存在同名服务' }
if ($existing) { Stop-Service -Name Reconnect -ErrorAction Stop }
New-Item -Path $destination -ItemType Directory -Force | Out-Null
Copy-Item -Path "$publish\*" -Destination $destination -Recurse -Force
$keyFile = Join-Path $destination 'access.key'
if (!(Test-Path -LiteralPath $keyFile)) {
    $bytes = New-Object byte[] 32
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    New-Item -Path $keyFile -ItemType File | Out-Null
    & icacls.exe $keyFile /inheritance:r /grant:r '*S-1-5-18:F' '*S-1-5-32-544:F' | Out-Null
    if ($LASTEXITCODE) { throw '访问密钥权限设置失败' }
    [IO.File]::WriteAllText($keyFile, [Convert]::ToBase64String($bytes))
}
foreach ($target in $settings.targets) {
    if (!$target.enabled -or $target.mode -ne 'process') { continue }
    $action = New-ScheduledTaskAction -Execute $exe -Argument "--desktop $($target.id)"
    $principal = New-ScheduledTaskPrincipal -UserId $DesktopUser -LogonType Interactive -RunLevel Limited
    Register-ScheduledTask -TaskName "Reconnect-$($target.id)" -Principal $principal -Action $action -Force | Out-Null
}
if (!$existing) {
    New-Service -Name Reconnect -BinaryPathName ('"' + $exe + '"') -StartupType Automatic -DisplayName 'Reconnect 组网守护' | Out-Null
}
& sc.exe failure Reconnect reset= 86400 actions= restart/30000/restart/60000/restart/120000
if ($LASTEXITCODE) { throw '设置服务故障恢复失败' }
Start-Service -Name Reconnect
Write-Host "安装完成。访问密钥存放在 $keyFile ，请使用管理员权限在本机查看。"
Write-Host "完成 Tailscale 无人值守和 Serve 配置后，即可管理 $($settings.deviceName)。"
