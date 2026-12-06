; 英达屏幕互联 · YDScreenLink 安装包脚本
; 用 Inno Setup 6 编译：ISCC.exe installer\ydscreenlink.iss

#define AppName "英达屏幕互联"
#define AppVer "1.0.0"
#define AppExe "YDScreenLink.exe"

[Setup]
AppId={{9F3C21D4-7A6B-4E58-9C1D-2B4A6E8F0C31}
AppName={#AppName}
AppVersion={#AppVer}
AppVerName={#AppName} {#AppVer}
AppPublisher=英达 · 火星刺猬
AppPublisherURL=https://cnb.cool/huoxingciwei/YDScreenLink
AppSupportURL=https://github.com/huoxingciwei/YDScreenLink
DefaultDirName={autopf}\YDScreenLink
DefaultGroupName={#AppName}
DisableProgramGroupPage=no
OutputDir=..\dist\安装版
OutputBaseFilename=英达屏幕互联-Setup-{#AppVer}
SetupIconFile=..\src\ScreenLink.App\Assets\app.ico
UninstallDisplayIcon={app}\{#AppExe}
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
ShowLanguageDialog=no

[Languages]
Name: "chinese"; MessagesFile: "ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加任务："

[Files]
Source: "..\dist\绿色版\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\release\platform-tools\*"; DestDir: "{app}\platform-tools"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\android\app\build\outputs\apk\release\ScreenLink-0.1.0.apk"; DestDir: "{app}"; DestName: "ScreenLink.apk"; Flags: ignoreversion
Source: "..\release\使用说明.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{group}\卸载 {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "立即运行 {#AppName}"; Flags: nowait postinstall skipifsilent