param(
    [string]$Compiler = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    [string]$Runtime = '10.0.16',
    [string]$Source
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$stage = Join-Path $root ('.local\build-' + [guid]::NewGuid().ToString('N'))
$payload = Join-Path $stage 'agent'
$output = Join-Path $root 'output'
New-Item -ItemType Directory -Force -Path $stage,$output | Out-Null
if (!(Test-Path -LiteralPath $Compiler)) { throw '请用 -Compiler 指定 Inno Setup 6 编译器 ISCC.exe' }
$compilerPath = (Resolve-Path -LiteralPath $Compiler).Path
$flags = @('-c','Release','-r','win-x64','--self-contained',"-p:RuntimeFrameworkVersion=$Runtime",
    '-p:UseSharedCompilation=false','-p:DebugType=None','-p:SatelliteResourceLanguages=zh-Hans')
if ($Source) { $flags += @('--source',$Source) }
foreach ($script in 'Service.ps1','..\DesktopTasks.ps1') {
    $tokens = $null
    $errors = $null
    [void][Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot $script), [ref]$tokens, [ref]$errors)
    if ($errors) { throw $errors[0] }
}
function Publish-ReconnectProject($Project, $Dest, $Extra = @()) {
    dotnet publish (Join-Path $root $Project) @flags @Extra -o $Dest
    if ($LASTEXITCODE) { throw "$Project 发布失败" }
}
Publish-ReconnectProject 'src' $payload
Publish-ReconnectProject 'installer' (Join-Path $payload 'wizard')
Publish-ReconnectProject 'controller' (Join-Path $stage 'pc') @('-p:PortableController=true')
$forbidden = Get-ChildItem $payload -Recurse -File | Where-Object {
    $_.Name -match '^(config|setup|devices)\.json|\.key$|\.log$|\.pfx$|\.pem$|\.bak$'
}
if ($forbidden) { throw '发布目录存在本机数据，已停止打包。' }
$wizard = Start-Process -FilePath (Join-Path $payload 'wizard\Reconnect.Setup.exe') -ArgumentList '--check' -WindowStyle Hidden -Wait -PassThru
if ($wizard.ExitCode) { throw '配置助手自检失败' }
& $compilerPath '/Qp' "/DPayload=$payload" (Join-Path $PSScriptRoot 'Agent.iss')
if ($LASTEXITCODE) { throw '安装包生成失败' }
Copy-Item -LiteralPath (Join-Path $stage 'pc\Controller.exe') -Destination (Join-Path $output 'Reconnect-Controller.exe') -Force
Write-Host "已生成 Windows x64 安装包和便携控制端，构建目录 $stage"
Get-ChildItem -LiteralPath $output | Select-Object Name,Length
