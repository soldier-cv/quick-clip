#define MyAppName "QuickClip"
#ifndef MyAppVersion
  #define MyAppVersion GetEnv("QUICKCLIP_VERSION")
#endif
#if MyAppVersion == ""
  #define MyAppVersion "1.0.0"
#endif

; 运行时主版本：同一个应用版本会各编一个安装包（net8 / net10）。
; 由 CI 通过环境变量传入，默认 net8（存量用户）。
#ifndef MyAppRuntimeMajor
  #define MyAppRuntimeMajor GetEnv("QUICKCLIP_RUNTIME_MAJOR")
#endif
#if MyAppRuntimeMajor == ""
  #define MyAppRuntimeMajor "8"
#endif
#if MyAppRuntimeMajor != "8"
  #if MyAppRuntimeMajor != "10"
    #error QUICKCLIP_RUNTIME_MAJOR must be 8 or 10
  #endif
#endif

; 待打包的程序目录（CI 传绝对路径），默认用本地 publish/fdd。
#ifndef MyPublishDir
  #define MyPublishDir GetEnv("QUICKCLIP_PUBLISH_DIR")
#endif
#if MyPublishDir == ""
  #define MyPublishDir "..\publish\fdd"
#endif

#define MyAppRuntimeDownloadUrl "https://aka.ms/dotnet/" + MyAppRuntimeMajor + ".0/windowsdesktop-runtime-win-x64.exe"
#define MyAppPublisher "soldier-cv"
#define MyAppURL "https://github.com/soldier-cv/quick-clip"
#define MyAppExeName "QuickClip.exe"

[Setup]
AppId={{A3F8C2E1-7B94-4D56-9E21-8C4B0A1D5F27}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
DefaultDirName={autopf}\QuickClip
DefaultGroupName=QuickClip
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
OutputDir=..\publish\setup
; 产物名：运行时包不带 Setup 字样，只有 legacy alias（QuickClip-Setup-win-x64.exe）含 Setup。
; ≤1.4.13 的旧客户端按「第一个名字含 Setup 的 exe」选包，而 Release 资产顺序不可依赖，
; 所以用命名本身保证它只会命中 alias（= net8 包）。
OutputBaseFilename=QuickClip-net{#MyAppRuntimeMajor}-win-x64
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
WizardStyle=modern
SetupIconFile=..\src\QuickClip\Assets\quickclip.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
VersionInfoVersion={#MyAppVersion}.0
; 客户端按这个内嵌标记核对「包里的运行时」与「当前运行的运行时」是否一致，
; 防止有人把 net10 安装包改名成 net8 名字后被复用（见 UpdateService.PackageMatchesRuntime）。
VersionInfoOriginalFileName=QuickClip-net{#MyAppRuntimeMajor}-win-x64.exe
UsePreviousAppDir=yes
CloseApplications=yes
RestartApplications=no
MinVersion=10.0.17763

[Languages]
Name: "chinesesimp"; MessagesFile: "languages\ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#MyPublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "QuickClip.installed"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
; 同用户 UAC：把已有 Run 键改到本次 {app}。跨用户提权写不到原用户 hive，由安装后进程再迁。
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "QuickClip"; ValueData: """{app}\{#MyAppExeName}"" --autostart"; Flags: uninsdeletevalue; Check: HasAutoStartValue

[Run]
Filename: "{app}\{#MyAppExeName}"; Parameters: "{code:GetLaunchParameters}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall

[UninstallRun]
; 卸载前按接管前快照还原系统剪贴板状态（Windows 剪贴板历史 + Explorer Win+V），
; 否则卸载后用户的 Win+V 会一直被禁用。runhidden 避免闪出黑框。
Filename: "{app}\{#MyAppExeName}"; Parameters: "--restore-clipboard"; Flags: runhidden waituntilterminated; RunOnceId: "RestoreSystemClipboard"

[Code]
// 升级 vs 全新安装：仅升级重启才传 --after-upgrade，避免首次安装不弹欢迎窗口。
// AppId 即卸载注册表键名（去掉 Inno 的字面量转义双大括号）。
var
  WasInstalledBefore: Boolean;

function GetLaunchParameters(Param: String): String;
begin
  if WasInstalledBefore then
    Result := '--after-upgrade'
  else
    Result := '';
end;

function DotNetDesktopRuntimeInstalled: Boolean;
var
  FindRec: TFindRec;
  RuntimeDir: String;
begin
  { 只认本安装包对应的主版本：net8 包装在 8.*，net10 包装在 10.*，不跨主版本安装 }
  RuntimeDir := ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\{#MyAppRuntimeMajor}.*');
  Result := FindFirst(RuntimeDir, FindRec);
  if Result then
    FindClose(FindRec);
end;

function HasAutoStartValue: Boolean;
begin
  Result := RegValueExists(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'QuickClip');
end;

function IsWindows11OrLater: Boolean;
var
  WinVer: TWindowsVersion;
begin
  GetWindowsVersionEx(WinVer);
  Result := (WinVer.Major > 10) or ((WinVer.Major = 10) and (WinVer.Build >= 22000));
end;

procedure TaskKillQuickClip;
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM QuickClip.exe /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

function InitializeSetup: Boolean;
var
  ErrCode: Integer;
begin
  WasInstalledBefore :=
    RegKeyExists(HKLM, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{A3F8C2E1-7B94-4D56-9E21-8C4B0A1D5F27}_is1') or
    RegKeyExists(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{A3F8C2E1-7B94-4D56-9E21-8C4B0A1D5F27}_is1') or
    FileExists(ExpandConstant('{app}\{#MyAppExeName}'));
  Result := True;
  if not DotNetDesktopRuntimeInstalled then
  begin
    { 静默安装（/SILENT）缺运行时时直接失败退出，这是既定行为：
      客户端只会在运行时已就绪的机器上做静默升级，缺运行时请让用户手动安装。 }
    if WizardSilent then
    begin
      Result := False;
      Exit;
    end;
    if MsgBox('QuickClip 需要 64 位 .NET {#MyAppRuntimeMajor} 桌面运行时。是否打开官方下载页？', mbConfirmation, MB_YESNO) = IDYES then
      ShellExec('open', '{#MyAppRuntimeDownloadUrl}', '', '', SW_SHOWNORMAL, ewNoWait, ErrCode);
    Result := False;
    Exit;
  end;

  { net10 包：.NET 10 官方不支持 Windows 10 家庭版/专业版。
    不硬拦（用户可能已自行装好 .NET 10 且能正常运行），只在交互安装时明确提醒一次；
    静默安装不弹窗，避免自动更新被这个提示卡住。 }
  if ('{#MyAppRuntimeMajor}' = '10') and (not WizardSilent) and (not IsWindows11OrLater) then
  begin
    if MsgBox('检测到 Windows 10。.NET 10 官方不支持 Windows 10，QuickClip 的 net10 版本建议只在 Windows 11 上使用。仍要继续安装吗？', mbConfirmation, MB_YESNO) = IDNO then
    begin
      Result := False;
      Exit;
    end;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  NeedsRestart := False;
  Result := '';
  { 1.0.0 关窗口只隐藏，不杀则无法覆盖 exe }
  TaskKillQuickClip;
end;
