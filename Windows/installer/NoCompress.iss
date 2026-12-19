#define AppName "不压缩包"
#define AppVersion "1.2.0"
#define AppExeName "NoCompress.exe"

[Setup]
AppId={{7E67B629-3B5A-4E9A-A4B2-09C6A2C8619C}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=Benson
VersionInfoVersion=1.2.0.0
VersionInfoProductVersion=1.2.0.0
VersionInfoProductTextVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\NoCompress
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableReadyPage=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir=..\dist
OutputBaseFilename=NoCompress-Setup-{#AppVersion}
SetupIconFile=..\assets\NoCompress.ico
UninstallDisplayIcon={app}\{#AppExeName}
Compression=lzma2/ultra64
LZMANumFastBytes=273
SolidCompression=yes
WizardStyle=modern
ShowLanguageDialog=auto
LanguageDetectionMethod=uilanguage
SetupLogging=yes
CloseApplications=yes
RestartApplications=no
DisableWelcomePage=no

[Messages]
chinesesimp.WelcomeLabel2=安装“不压缩包”及文件右键菜单。Windows 11 新版菜单组件使用自签名证书，安装时将请求管理员授权，将该证书加入本机“受信任人”存储（不是根证书）。不启用开发者模式。
english.WelcomeLabel2=Installs NoCompress and Explorer menus. On Windows 11, the modern menu package uses a self-signed certificate. Administrator approval is required to trust this certificate in Local Machine Trusted People (not Root). Developer Mode is not enabled.

[Languages]
Name: "chinesesimp"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "..\artifacts\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Registry]
; Any file: two inflation verbs.
Root: HKCU; Subkey: "Software\Classes\*\shell\NoCompressInflateTo"; ValueType: string; ValueName: "MUIVerb"; ValueData: "膨胀到……"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\*\shell\NoCompressInflateTo"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#AppExeName}"",0"
Root: HKCU; Subkey: "Software\Classes\*\shell\NoCompressInflateTo"; ValueType: string; ValueName: "Position"; ValueData: "Top"
Root: HKCU; Subkey: "Software\Classes\*\shell\NoCompressInflateTo\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"" --action inflate-to ""%1"""

Root: HKCU; Subkey: "Software\Classes\*\shell\NoCompressInflateHere"; ValueType: string; ValueName: "MUIVerb"; ValueData: "膨胀到当前文件夹"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\*\shell\NoCompressInflateHere"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#AppExeName}"",0"
Root: HKCU; Subkey: "Software\Classes\*\shell\NoCompressInflateHere"; ValueType: string; ValueName: "Position"; ValueData: "Top"
Root: HKCU; Subkey: "Software\Classes\*\shell\NoCompressInflateHere\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"" --action inflate-here ""%1"""

; Any folder: the same two inflation verbs.
Root: HKCU; Subkey: "Software\Classes\Directory\shell\NoCompressInflateTo"; ValueType: string; ValueName: "MUIVerb"; ValueData: "膨胀到……"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Directory\shell\NoCompressInflateTo"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#AppExeName}"",0"
Root: HKCU; Subkey: "Software\Classes\Directory\shell\NoCompressInflateTo"; ValueType: string; ValueName: "Position"; ValueData: "Top"
Root: HKCU; Subkey: "Software\Classes\Directory\shell\NoCompressInflateTo\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"" --action inflate-to ""%1"""

Root: HKCU; Subkey: "Software\Classes\Directory\shell\NoCompressInflateHere"; ValueType: string; ValueName: "MUIVerb"; ValueData: "膨胀到当前文件夹"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Directory\shell\NoCompressInflateHere"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#AppExeName}"",0"
Root: HKCU; Subkey: "Software\Classes\Directory\shell\NoCompressInflateHere"; ValueType: string; ValueName: "Position"; ValueData: "Top"
Root: HKCU; Subkey: "Software\Classes\Directory\shell\NoCompressInflateHere\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"" --action inflate-here ""%1"""

; ZIP files additionally get the two extraction verbs.
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.zip\shell\NoCompressExtractTo"; ValueType: string; ValueName: "MUIVerb"; ValueData: "解膨到……"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.zip\shell\NoCompressExtractTo"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#AppExeName}"",0"
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.zip\shell\NoCompressExtractTo"; ValueType: string; ValueName: "Position"; ValueData: "Top"
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.zip\shell\NoCompressExtractTo\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"" --action extract-to ""%1"""

Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.zip\shell\NoCompressExtractHere"; ValueType: string; ValueName: "MUIVerb"; ValueData: "解膨到当前文件夹"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.zip\shell\NoCompressExtractHere"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#AppExeName}"",0"
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.zip\shell\NoCompressExtractHere"; ValueType: string; ValueName: "Position"; ValueData: "Top"
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.zip\shell\NoCompressExtractHere\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"" --action extract-here ""%1"""

[Code]
procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
begin
  if CurStep = ssPostInstall then
  begin
    if not Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
      '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + ExpandConstant('{app}\Register-Shell.ps1') + '"',
      '', SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
    begin
      Log('Modern shell registration failed; see %LOCALAPPDATA%\NoCompress-shell-install.log');
      if not WizardSilent then
        MsgBox('Windows 11 新版菜单注册失败。旧版菜单仍可使用。详细原因见用户目录下 AppData\Local\NoCompress-shell-install.log。', mbError, MB_OK);
      RaiseException('Windows 11 shell registration failed.');
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    if not Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
      '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + ExpandConstant('{app}\Register-Shell.ps1') + '" -Uninstall',
      '', SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
      RaiseException('Failed to unregister the Windows 11 shell extension.');
  end;
end;
