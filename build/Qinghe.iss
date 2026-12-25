; Build this script with Inno Setup 6.7.4 or later.
#define ProductName "青禾记账电脑版"
#define AppFile "青禾记账电脑版.exe"
#define Version GetVersionNumbersString("..\dist\portable\" + AppFile)
[Setup]
AppId=NoteMoney.Qinghe.Desktop
AppName={#ProductName}
AppVersion=1.0.0
AppPublisher=青禾记账
VersionInfoVersion={#Version}
VersionInfoDescription=青禾记账电脑版安装程序
VersionInfoProductName={#ProductName}
DefaultDirName={localappdata}\Programs\Qinghe.NoteMoney
DefaultGroupName={#ProductName}
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
WizardStyle=modern
WizardSizePercent=115
DisableWelcomePage=no
DisableProgramGroupPage=yes
DisableDirPage=no
AllowNoIcons=yes
DisableReadyPage=no
UsePreviousTasks=yes
AppMutex=Local\Qinghe.NoteMoney.Desktop.v1
CloseApplications=no
RestartApplications=no
SetupIconFile=..\src\Qinghe.Desktop\Assets\Qinghe.ico
UninstallDisplayIcon={app}\{#AppFile}
UninstallDisplayName={#ProductName}
OutputDir=..\dist
OutputBaseFilename=青禾记账电脑版-安装包-x64
Compression=lzma2/fast
SolidCompression=yes
SetupLogging=no

[Languages]
Name: "zhCN"; MessagesFile: "vendor\ChineseSimplified.isl"

[Messages]
WelcomeLabel1=欢迎安装青禾记账电脑版
WelcomeLabel2=配合青禾记账 Android 1.1.0，在同一局域网查看手机账本。%n%n账单和备注仅在授权的前台连接中读取，图片只显示数量。你的账本仍保存在手机上。%n%n安装仅面向当前 Windows 用户。请在下一步选择连接和启动偏好。
SelectTasksLabel2=请按需选择。首次连接需要在应用中确认可信网卡，并用手机扫码配对。
FinishedLabel=安装完成。请在可信网络中打开电脑版，选择网卡并生成二维码。%n%n手机端请进入「我的 → 连接电脑」，确认电脑指纹和申请编号。建议先使用测试账本。

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "快捷方式"; Flags: unchecked
Name: "startup"; Description: "登录 Windows 时自动启动并最小化"; GroupDescription: "启动和连接"; Flags: unchecked
Name: "lan"; Description: "首次确认网卡后，打开应用时在同一网络自动监听"; GroupDescription: "启动和连接"; Flags: unchecked
Name: "firewall"; Description: "添加本程序的专用网络入站规则（需要管理员确认）"; GroupDescription: "防火墙 · 仅本地子网 TCP 48631"; Flags: unchecked

[Files]
Source: "..\dist\portable\{#AppFile}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\portable\手机连接指南.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\portable\第三方许可.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#ProductName}"; Filename: "{app}\{#AppFile}"; WorkingDir: "{app}"
Name: "{group}\手机连接指南"; Filename: "{app}\手机连接指南.txt"
Name: "{autodesktop}\{#ProductName}"; Filename: "{app}\{#AppFile}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppFile}"; Parameters: "{code:Options}"; Flags: waituntilterminated skipifsilent; StatusMsg: "正在应用你选择的启动和连接设置…"
Filename: "{app}\{#AppFile}"; Description: "打开青禾记账电脑版"; Flags: postinstall nowait skipifsilent
Filename: "{app}\手机连接指南.txt"; Description: "阅读手机连接指南"; Flags: shellexec postinstall nowait skipifsilent unchecked

[Code]
function Options(Param: string): string;
begin
  Result := '--prepare-install';
  if WizardIsTaskSelected('lan') then Result := Result + ' --resume-lan';
  if WizardIsTaskSelected('startup') then Result := Result + ' --auto-start';
  if WizardIsTaskSelected('firewall') then Result := Result + ' --add-firewall';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ExitCode: Integer;
begin
  if (CurUninstallStep = usUninstall) and (not UninstallSilent) then
    if FileExists(ExpandConstant('{app}\{#AppFile}')) then
      Exec(ExpandConstant('{app}\{#AppFile}'), '--prepare-uninstall', ExpandConstant('{app}'), SW_SHOWNORMAL, ewWaitUntilTerminated, ExitCode);
end;
