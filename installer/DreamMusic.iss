; 梦之音乐 DreamMusic - Inno Setup 安装脚本
; 由 GitHub Actions Windows runner 调用 ISCC 编译生成 Setup.exe

#define MyAppName "梦之音乐"
#define MyAppNameEn "DreamMusic"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "guanyanxiao"
#define MyAppExeName "DreamMusic.exe"
#define MyAppIcon "app_icon.ico"

[Setup]
; 基本信息
AppId={{8F6C2A11-9E3B-4D2A-9F1A-DreamMusic001}}
AppName={#MyAppName}
AppVersionName={#MyAppName} {#MyAppVersion}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
; 安装目录（默认 Program Files，按用户可选）
DefaultDirName={autopf}\{#MyAppNameEn}
DefaultGroupName={#MyAppName}
; 图标（由 CI 复制到 installer 目录，编译时工作目录为仓库根）
SetupIconFile=installer\app_icon.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
; 输出
OutputDir=installer\output
OutputBaseFilename=DreamMusic-Setup-{#MyAppVersion}
; 压缩
Compression=lzma2/ultra64
SolidCompression=yes
; 架构：仅 64 位 Windows
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
; 页面
DisableProgramGroupPage=yes
DisableReadyPage=no
; 卸载
UninstallDisplayNames={#MyAppName}
; 权限：安装到 Program Files 需要管理员
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog
; 语言
DefaultLanguage=chinesesimplified

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加图标:"; Flags: checkedonce

[Files]
; 应用图标
Source: "installer\app_icon.ico"; DestDir: "{app}"; Flags: ignoreversion
; publish/win 为自包含发布目录（相对仓库根），全部打包
Source: "publish\win\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs

[Icons]
; 开始菜单快捷方式
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\app_icon.ico"
Name: "{group}\卸载 {#MyAppName}"; Filename: "{uninstallexe}"
; 桌面快捷方式（可选任务）
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\app_icon.ico"; Tasks: desktopicon

[Run]
; 安装完成后可选立即启动
Filename: "{app}\{#MyAppExeName}"; Description: "启动{#MyAppName}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; 卸载时清空安装目录（程序文件）
Type: filesandordirs; Name: "{app}"