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
; 安装目录（默认 Program Files，向导中用户可自定义）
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
; 页面：显示目录选择页；开始菜单由 [Tasks] 勾选控制，关掉传统文件夹选择页
DisableDirPage=no
DisableProgramGroupPage=yes
DisableReadyPage=no
; 权限：安装到 Program Files 需要管理员
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog

[Languages]
; [Languages] 首个条目即默认语言，无需 Flags
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
; 桌面快捷方式（默认勾选）
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加图标:"; Flags: checkedonce
; 开始菜单快捷方式（默认勾选）；取消勾选则只保留“卸载”入口
Name: "startmenuicon"; Description: "创建开始菜单快捷方式"; GroupDescription: "附加图标:"; Flags: checkedonce

[Files]
; 应用图标
Source: "{#AppIcon}"; DestDir: "{app}"; Flags: ignoreversion
; publish/win 为自包含发布目录，全部打包
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs

[Icons]
; 开始菜单主程序快捷方式（受 startmenuicon 任务控制）
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\app_icon.ico"; Tasks: startmenuicon
; 开始菜单“卸载”入口始终生成，不受任务勾选影响
Name: "{group}\卸载 {#MyAppName}"; Filename: "{uninstallexe}"
; 桌面快捷方式（受 desktopicon 任务控制）
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\app_icon.ico"; Tasks: desktopicon

[Run]
; 安装完成后可选立即启动
Filename: "{app}\{#MyAppExeName}"; Description: "启动{#MyAppName}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; 1) 安装目录（程序文件），始终删除
Type: filesandordirs; Name: "{app}"
; 2) 临时音频缓存：%TEMP%\dreammusic_audio（程序自己产生的播放缓存，可安全删除）
Type: filesandordirs; Name: "{tmp}\dreammusic_audio"
; 用户数据目录 %LOCALAPPDATA%\DreamMusic（设置、自定义背景、收款码）由 [Code] 弹窗询问后决定是否删除。
; 注意：用户本地音乐文件由用户自行管理、程序从不复制或删除，卸载时一律保留，不做清理。

[Code]
var
  DeleteUserData: Boolean;

function InitializeUninstall: Boolean;
var
  Form: TSetupForm;
  Chk: TNewCheckBox;
  Lbl: TNewStaticText;
  BtnOk, BtnCancel: TNewButton;
begin
  Result := True;
  DeleteUserData := True;   // 默认删除；静默卸载或无数据目录时按此处理

  // 只在存在用户数据目录时才弹出勾选窗口；静默卸载不进此分支（InitializeUninstall 静默时不弹窗）
  if DirExists(ExpandConstant('{userlocalappdata}\{#MyAppNameEn}')) then
  begin
    Form := CreateCustomForm;
    Form.ClientWidth := ScaleX(420);
    Form.ClientHeight := ScaleY(170);
    Form.Caption := '卸载 梦之音乐';
    Form.Position := poScreenCenter;

    Lbl := TNewStaticText.Create(Form);
    Lbl.Parent := Form;
    Lbl.Left := ScaleX(16);
    Lbl.Top := ScaleY(16);
    Lbl.Width := ScaleX(388);
    Lbl.Height := ScaleY(56);
    Lbl.Caption :=
      '卸载即将开始。请选择是否一并删除梦之音乐的个人数据' + #13#10 +
      '（设置、自定义背景、收款码等）。' + #13#10 +
      '注意：您自己的本地音乐文件不会被删除。';

    Chk := TNewCheckBox.Create(Form);
    Chk.Parent := Form;
    Chk.Left := ScaleX(16);
    Chk.Top := ScaleY(84);
    Chk.Width := ScaleX(388);
    Chk.Caption := '删除个人数据（默认勾选；取消勾选则保留，下次重装仍在）';
    Chk.Checked := True;   // 默认勾选 = 删除个人数据

    BtnOk := TNewButton.Create(Form);
    BtnOk.Parent := Form;
    BtnOk.Width := ScaleX(90);
    BtnOk.Height := ScaleY(26);
    BtnOk.Left := Form.ClientWidth - ScaleX(90*2 + 24);
    BtnOk.Top := Form.ClientHeight - ScaleY(26 + 16);
    BtnOk.Caption := '确定';
    BtnOk.ModalResult := mrOk;

    BtnCancel := TNewButton.Create(Form);
    BtnCancel.Parent := Form;
    BtnCancel.Width := ScaleX(90);
    BtnCancel.Height := ScaleY(26);
    BtnCancel.Left := Form.ClientWidth - ScaleX(90 + 16);
    BtnCancel.Top := Form.ClientHeight - ScaleY(26 + 16);
    BtnCancel.Caption := '取消';
    BtnCancel.ModalResult := mrCancel;

    Form.ActiveControl := BtnOk;
    if Form.ShowModal = mrOk then
      DeleteUserData := Chk.Checked
    else
      Result := False;   // 用户点取消，中止卸载
  end
  else
    DeleteUserData := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: string;
begin
  if (CurUninstallStep = usUninstall) and DeleteUserData then
  begin
    DataDir := ExpandConstant('{userlocalappdata}\{#MyAppNameEn}');
    if DirExists(DataDir) then
      DelTree(DataDir, True, True, True);
  end;
end;
