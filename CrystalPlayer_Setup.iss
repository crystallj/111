; Crystal Player V0.7.0 Windows x64 安装包脚本
; 使用 Inno Setup 6 编译：ISCC.exe CrystalPlayer_Setup.iss
; 先执行 dotnet publish -c Release -r win-x64 --self-contained true -o publish/app
; 并把 mpv 0.42.0 full build 解压到 publish/app/mpv

#define AppName "Crystal Player"
#define AppVersion "0.7.0"
#define AppPublisher "Crystal Player"

[Setup]
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={autopf}\Crystal Player
DefaultGroupName={#AppName}
UninstallDisplayIcon={app}\CrystalPlayer.exe
OutputDir=.
OutputBaseFilename=CrystalPlayer-V0.7.0-Windows-x64-Setup
Compression=lzma2
SolidCompression=yes
ArchitecturesInstallIn64BitMode=x64
WizardStyle=modern
LicenseFile=README.md

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "其他快捷方式:"

[Files]
Source: "publish\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Crystal Player"; Filename: "{app}\CrystalPlayer.exe"
Name: "{autodesktop}\Crystal Player"; Filename: "{app}\CrystalPlayer.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\CrystalPlayer.exe"; Description: "立即运行 Crystal Player"; Flags: nowait postinstall skipifsilent
