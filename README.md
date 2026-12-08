# 梦之音乐 (DreamMusic) · Win11 + Android 版

一套 C# 代码（Avalonia 11 + .NET 8）同时编译出 **Windows 11 程序** 和 **Android APK**。

## 目录

| 项目 | 作用 |
|---|---|
| `src/DreamMusic.Core` | 共用逻辑：歌词解析(含逐字)、纯文本歌词估时、可选音频分析接口、生命周期、标签/封面读取、设置保存、弹簧动效 |
| `src/DreamMusic.UI` | 共用界面：主界面 `MainView`、动态歌词 `LyricPanel`、悬浮歌词窗(仅电脑) |
| `src/DreamMusic.Desktop` | Windows 11 入口 + NAudio 播放器 |
| `src/DreamMusic.Android` | Android 入口 + MediaPlayer 播放器，输出 APK |

## 一步一步来

### 第 1 步：装工具（电脑）
1. 安装 **.NET 8 SDK**：https://dotnet.microsoft.com/download/dotnet/8.0
2. （打安卓包才需要）安装 **JDK 17**，然后在终端执行：
   ```
   dotnet workload install android
   dotnet build src/DreamMusic.Android -t:InstallAndroidDependencies -f net8.0-android -p:AndroidSdkDirectory="C:\android-sdk" -p:AcceptAndroidSDKLicenses=True
   ```
   （也可以直接装 Visual Studio 2022 并勾选“.NET 多平台应用 UI 开发”，它会把 JDK 和 Android SDK 一起装好。）

### 第 2 步：先在电脑上跑起来
```
dotnet run --project src/DreamMusic.Desktop
```
点“打开音频”选一首歌，应该能播放，并显示封面、歌名、歌词。
也可以一次多选多首歌建立播放列表，用上一首 / 下一首切换。歌曲信息显示在封面上方。右上角引号按钮只负责隐藏 / 显示时间轴和播放控件；“词”按钮隐藏歌词时，播放控件会移到右侧中间，底部“词 / Aa / 桌面歌词”操作栏保持原位。“隐藏按钮 / 显示按钮”则显隐整组控制按钮，全部隐藏时底部操作栏也会隐藏；歌词区在控制区隐藏后可显示更多行。点击歌词行可跳到该行并开始播放，逐字歌词可点击对应字/词跳转。Windows 桌面歌词保持紧凑的2至3行。“Aa”按钮设置歌词字体、字号、颜色、动画强度，以及播放器按钮预设、尺寸、图标颜色和时间轴颜色/粗细。默认“轻玻璃圆角”预设使用悬停与键盘焦点反馈、较大的主播放按钮和一致的48px按钮高度；也可切换圆形或方角图标风格。歌词颜色支持专辑封面取色或手动调整。
背景、扩展和歌曲/歌词选择入口收纳在左下角齿轮菜单；桌面端操作按钮默认弱化为文字，鼠标悬停时显示按钮底色。
主窗口外观可选择云母 Mica、Acrylic 毛玻璃、全透明、自定义壁纸或专辑封面主题色。壁纸与专辑色模式为不透明背景；切换后立即生效并保存。Mica 在 Windows 10 上自动回退到 Acrylic/Blur；系统不支持透明材质时会显示实际状态。主窗口通过统一的外观应用入口处理材质；启动、打开、激活及从最小化恢复时会记录 `WindowState` / `ActualTransparencyLevel`，恢复后延迟 50ms 清除旧背板并强制重刷透明材质。主窗口外观切换不会更改桌面歌词的背景或样式。桌面歌词使用独立的无边框全透明窗口，只显示当前歌词；鼠标悬停歌词时会浮出透明的设置和锁定图标，移开后隐藏。解锁时歌词可拖动并通过右键打开设置；锁定后歌词固定、主歌词窗鼠标穿透，旁边只保留可点击的锁形图标用于解锁，也可按 Ctrl+Alt+L 切换锁定。锁定状态仅在当前运行期间有效，播放和歌词设置仍由主程序操作。
“界面模块与播放器内嵌频谱”设置可分别保存封面、曲目信息、时间轴、播放按钮、内嵌频谱、内嵌歌词和功能入口的显隐状态；也可启用全透明主题下自动隐藏装饰控件。频谱仅绘制在主窗口视觉树中，支持 WASAPI 系统输出或当前播放器音频、界面内四边贴靠、偏移、条数、尺寸和颜色来源，不创建桌面悬浮频谱窗。若主界面控件被隐藏，可右键打开设置或按 Ctrl+Alt+R 恢复默认布局。关闭主窗口会隐藏到系统托盘，桌面歌词可继续显示；托盘菜单可重新打开主窗口、解锁桌面歌词或退出程序。
扩展中可在 Windows 开启实时频谱，进度条上的频谱只作视觉叠加，不会改变播放器的实际进度。若同时开启纯文本歌词估时，程序会按需扫描本地音频能量，并将估算的歌词行边界微调到附近较安静的位置；这是启发式估时，不是语音识别或精确歌词强制对齐。
实验扩展还提供 10 段均衡器（常见听感预设与手动调节）及按需音频扫描。扫描显示采样率、声道、文件平均码率估算、峰值/RMS 与接近满幅的样本数；它会完整解码当前曲目，可再次点击取消。预设是可自行调整的起点，不代表适用于所有耳机的校准曲线。AutoEq 的测量曲线按具体耳机型号生成，使用时应选择对应耳机；详见 [AutoEq](https://github.com/jaakkopasanen/AutoEq)。

### 第 3 步：打包 Windows 版
```
dotnet publish src/DreamMusic.Desktop -c Release -r win-x64 --self-contained true -o publish/win
```
`publish/win/DreamMusic.exe` 双击即可运行，整个 `publish/win` 文件夹可以压缩后发给别人。

### 第 4 步：打包安卓 APK
```
dotnet publish src/DreamMusic.Android -c Release -f net8.0-android
```
APK 在 `src/DreamMusic.Android/bin/Release/net8.0-android/android-arm64/publish/` 下，选文件名带 `Signed` 的那个。

### 第 5 步：装到手机
把 APK 传到手机，点开安装。OriginOS 会提示“未知来源”，在弹窗里允许这一次安装；如果出现安全检测提示，选“继续安装”。

### 第 6 步（可选）：让 GitHub 自动打包
把整个文件夹推到你的 GitHub 仓库，进入 Actions → build → Run workflow，几分钟后在页面底部下载 Windows 包和 APK。

## 歌词优先级
内嵌歌词（ID3 USLT 等）→ 同名 `.lrc`（电脑端）→ 联网歌词（实验）→ 同名 `.txt` + 小型 AI（实验）→ 占位提示。
也可以随时点“选歌词文件”手动指定 `.lrc` / `.txt`（支持 UTF-8 与 GBK）。
支持增强型 LRC 的逐字标签 `<mm:ss.xx>`；没有逐字标签时，中日韩按字、英文按词自动均分时间。

## 已知限制
- 歌词弹跳仍使用模拟脉冲；Windows 频谱仅在实验开关启用时显示，安卓暂不支持。
- Windows 均衡器使用软件滤波；Android 使用设备系统 Equalizer，支持频段数和增益范围由设备决定。当前曲目的完整音频扫描只在 Windows 可用；估算码率会受容器元数据影响。
- 纯文本歌词时间轴为估算值；能量分析只能辅助调整行边界，不能识别歌词内容或保证逐字准确。
- 全透明与 Windows 系统 Mica/Acrylic 材质只在 Windows 上有；手机端没有。材质效果受 Windows 版本与系统支持情况影响。
- 安卓切到后台或弹出文件选择器会暂停播放（遵守“不常驻后台”红线）。
- 电脑端播放 ogg 需要额外解码器（Windows 默认不支持）。
- 不会在后台或启动时扫描曲库；可从齿轮菜单手动选择文件夹，扫描其中及子文件夹的 MP3、FLAC、WAV、M4A、AAC（Windows 暂不扫描 OGG）。扫描结果加入当前播放列表。
