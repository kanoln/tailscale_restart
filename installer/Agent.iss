#ifndef Payload
  #error Specify /DPayload=... using Build.ps1
#endif
[Setup]
AppId=kanoln.Reconnect.Agent
AppName=重连 · 被控端
AppVersion=1.0.0
VersionInfoVersion=1.0.0.0
AppPublisher=kanoln
DefaultDirName={autopf}\Reconnect
UsePreviousAppDir=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableFinishedPage=yes
DisableReadyPage=no
DisableWelcomePage=yes
UninstallDisplayIcon={app}\wizard\Reconnect.Setup.exe
OutputDir=..\output
OutputBaseFilename=Reconnect-Agent-Setup
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
SetupLogging=no
CloseApplications=no
RestartApplications=no
AppMutex=Global\Reconnect.Setup.Wizard
SetupMutex=Global\Reconnect.Agent.Installer
MinVersion=10.0

[Files]
Source: "Service.ps1"; Flags: dontcopy
Source: "Service.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\DesktopTasks.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Payload}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs; Excludes: "*.pdb,*.key,*.log,config.json,setup.json,web.config"

[Icons]
Name: "{commonprograms}\重连\配置管理"; Filename: "{app}\wizard\Reconnect.Setup.exe"
Name: "{commonprograms}\重连\打开管理页面"; Filename: "{app}\wizard\Reconnect.Setup.exe"; Parameters: "--open"
Name: "{commonprograms}\重连\查看连接二维码"; Filename: "{app}\wizard\Reconnect.Setup.exe"; Parameters: "--qr"
Name: "{commonprograms}\重连\打开日志目录"; Filename: "{app}\logs"
Name: "{commonprograms}\重连\卸载重连"; Filename: "{uninstallexe}"

[Dirs]
Name: "{app}\logs"

[Run]
Filename: "{app}\wizard\Reconnect.Setup.exe"; Flags: nowait runascurrentuser skipifsilent; Description: "配置被控端"

[UninstallDelete]
Type: files; Name: "{app}\config.json"; Check: PurgeData
Type: files; Name: "{app}\config.json.bak"; Check: PurgeData
Type: files; Name: "{app}\access.key"; Check: PurgeData
Type: files; Name: "{app}\setup.json"; Check: PurgeData
Type: files; Name: "{app}\logs\*.log"; Check: PurgeData
Type: files; Name: "{app}\config.json.pending"
Type: files; Name: "{app}\resume.flag"

[Messages]
SetupWindowTitle=安装 %1
SetupAppTitle=安装
UninstallAppTitle=卸载
UninstallAppFullTitle=卸载 %1
WizardReady=安装重连被控端
ReadyLabel1=请提前安装 Tailscale 和需要管理的远控软件。
ReadyLabel2a=点击「安装」复制程序文件，随后会打开配置向导。升级将保留已有配置。
ReadyLabel2b=点击「安装」复制程序文件，随后会打开配置向导。升级将保留已有配置。
ReadyMemoDir=安装位置
WizardPreparing=正在准备
WizardInstalling=正在安装
InstallingLabel=正在安装 [name]，请稍候。
StatusCreateDirs=正在创建目录…
StatusExtractFiles=正在复制文件…
StatusCreateIcons=正在创建开始菜单快捷方式…
StatusSavingUninstall=正在保存卸载信息…
StatusRunProgram=正在启动配置向导…
StatusRollback=正在撤销安装…
StatusUninstalling=正在卸载 %1…
UninstallStatusLabel=正在移除 %1，请稍候。
UninstalledAll=已卸载 %1。
UninstalledMost=已卸载 %1。部分文件仍保留在安装目录。
ConfirmUninstall=确定卸载 %1 吗？这将停止本机守护服务。
ButtonInstall=安装
ButtonBack=上一步
ButtonNext=下一步
ButtonOK=确定
ButtonCancel=取消
ButtonYes=是
ButtonNo=否
ButtonFinish=完成
ExitSetupTitle=退出安装
ExitSetupMessage=确定取消安装吗？
SetupAppRunningError=请先关闭 %1 的配置窗口，再继续安装。
UninstallAppRunningError=请先关闭 %1 的配置窗口，再继续卸载。

[Code]
var
  Prepared, Cleanup: Boolean;

function Maintenance(Mode: String): Boolean;
var
  Code: Integer;
begin
  Result := Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + ExpandConstant('{tmp}\Service.ps1') + '" ' + Mode,
    ExpandConstant('{tmp}'), SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if CompareText(ExpandConstant('{app}'), ExpandConstant('{autopf}\Reconnect')) <> 0 then begin
    Result := '请使用默认安装目录。';
    exit;
  end;
  ExtractTemporaryFile('Service.ps1');
  if not Maintenance('Prepare') then
    Result := '无法检查或停止原有服务。请检查同名服务路径及管理员权限。'
  else
    Prepared := True;
end;

procedure ResumeAgent;
begin
  if Prepared then begin
    Prepared := False;
    if not Maintenance('Resume') then
      MsgBox('原服务未恢复，请在开始菜单中打开重连配置管理，核对后保存。', mbError, MB_OK);
  end;
end;

procedure CurStepChanged(Step: TSetupStep);
begin
  if Step = ssPostInstall then ResumeAgent;
end;

procedure DeinitializeSetup;
begin
  ResumeAgent;
end;

function PurgeData: Boolean;
begin
  Result := Cleanup;
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Code: Integer;
begin
  if Step = usUninstall then begin
    if not Exec(ExpandConstant('{app}\wizard\Reconnect.Setup.exe'), '--remove', ExpandConstant('{app}'),
      SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
      RaiseException('无法清理重连服务，请先检查安装目录和服务状态。');
    Cleanup := SuppressibleMsgBox('同时删除本机配置、访问密钥和日志吗？选择「否」可以保留这些数据。',
      mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES;
  end;
end;
