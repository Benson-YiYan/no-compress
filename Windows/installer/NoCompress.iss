#define AppName "不压缩包"
#define AppVersion "1.0.0"
#define AppExeName "NoCompress.exe"

[Setup]
AppId={{7E67B629-3B5A-4E9A-A4B2-09C6A2C8619C}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=Benson
VersionInfoVersion=1.0.0.0
VersionInfoProductVersion=1.0.0.0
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
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ShowLanguageDialog=auto
LanguageDetectionMethod=uilanguage
SetupLogging=yes
CloseApplications=yes
RestartApplications=no
DisableWelcomePage=no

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
