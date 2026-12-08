; 梦之音乐 DreamMusic - Inno Setup 安装脚本
; 由 GitHub Actions Windows runner 调用 ISCC 编译生成 Setup.exe
; 注意：ISCC 相对路径以本 iss 文件所在目录（installer\）为基准

#define MyAppName "梦之音乐"
#define MyAppNameEn "DreamMusic"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "guanyanxiao"
#define MyAppExeName "DreamMusic.exe"
; 图标位于源码目录，相对本 iss（installer\）向上一级
#define AppIcon "..\src\DreamMusic.Desktop\app_icon.ico"
; publish/win 位于仓库根，相对本 iss 向上一级
#define PublishDir "..\publish\win"

[Setup]
; 基本信息
AppId={{8F6C2A11-9E3B-4D2A-9F1A-DreamMusic001}}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
; 安装目录（默认 Program Files，按用户可选）
DefaultDirName={autopf}\{#MyAppNameEn}
DefaultGroupName={#MyAppName}
; 安装向导图标（相对本 iss 目录）
SetupIconFile={#AppIcon}
UninstallDisplayIcon={app}\{#MyAppExeName}
; 输出（相对本 iss 目录）
OutputDir=output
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
; 权限：安装到 Program Files 需要管理员
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog

[Languages]
; [Languages] 首个条目即默认语言，无需 Flags
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加图标:"; Flags: checkedonce

[Files]
; 应用图标
Source: "{#AppIcon}"; DestDir: "{app}"; Flags: ignoreversion
; publish/win 为自包含发布目录，全部打包
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs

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