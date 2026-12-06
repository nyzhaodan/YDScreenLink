# 英达屏幕互联 · YDScreenLink

跨平台双向投屏。Windows / Android 互投，自动发现，一键连接，H.265 硬编硬解。

作者：火星刺猬 · 协议自研 · MIT 许可

| 平台 | 地址 |
|---|---|
| CNB | https://cnb.cool/huoxingciwei/YDScreenLink |
| GitHub | https://github.com/nyzhaodan/YDScreenLink |

## 下载

去 Releases 页面下，四个文件按需选：

| 文件 | 给谁用 | 大小 |
|---|---|---|
| `英达屏幕互联-Setup-1.1.0.exe` | Windows 安装版，免管理员权限，带桌面/开始菜单图标和卸载程序 | 149 MB |
| `YDScreenLink.exe` | Windows 绿色单文件版，拷到哪都能跑，不用装 | 150 MB |
| `ScreenLink-1.1.0.apk` | 安卓端，手机 / 平板 / 电视盒子通吃 | 291 KB |
| `使用说明.txt` | 图文说明，装之前先看 | 4 KB |

GitHub 那一侧因为平台限制，有两个文件用了英文名，内容完全一样：

- `英达屏幕互联-Setup-1.1.0.exe` → `YDScreenLink-Setup-1.1.0.exe`
- `ScreenLink-1.1.0.apk` → `ScreenLink.apk`
- `使用说明.txt` → `UserGuide-CN.txt`

绿色版第一次启动会慢几秒：它要把内嵌的 ffmpeg 释放到 `%LOCALAPPDATA%\YDScreenLink\`。

当前版本 **v1.1.0**，改动见 [CHANGELOG.md](CHANGELOG.md)。

### v1.1.0 新增：软件里直接能看到下载页

- **Windows 端**：「关于」窗口顶部显示当前版本号，下面多了一张「下载与源码」卡片，CNB / GitHub 的主页和下载页四个按钮，点一下浏览器直接打开。主界面标题栏也带上了版本号。
- **安卓端**：主界面多了一个「下载地址 / 扫码安装」按钮（电视盒子上叫「下载地址与二维码」）。点开是下载窗口：一个现场生成的二维码，手机扫一下浏览器自动打开下载页；下面两条下载地址可以直接点开，也能一键复制。因为怕占界面地方，所以收在按钮里，不点不显示。

## 现在能做什么

| 能力 | 状态 |
|---|---|
| Windows → Windows 投屏（1080p H.265） | 可用 |
| Windows → Android 投屏（盒子/手机/平板） | 可用，已在 HK1 RBOX X4、华为 ELS-AN00 实测 |
| 画面等比自适应，横屏投竖屏不变形 | 可用 |
| 双击画面 / 按 OK 键转 90° 铺满 | 可用 |
| 局域网设备自动发现 | 可用 |
| 只点一边就能连（对面自动进入接收） | 可用 |
| ADB 自动扫描 + 一键装 App 到安卓设备 | 可用 |
| 接收画面独立弹窗 | 可用 |
| 丢包自动恢复，解码器卡死自愈 | 可用 |
| 免费 720P / 赞赏后 1080P、2K、4K | 可用 |
| 分辨率 / 帧率 / 码率 / 编码格式可调，投屏中热生效 | 可用 |
| Android → Windows 反投 | 未做（下一步） |
| Linux 端 | 未做 |
| 音频传输 | 未做 |
| 双向控制（鼠标键盘） | 未做 |

## 实测数据

华为 ELS-AN00（1200×2640 竖屏，WiFi）接收 720P / 30fps：

```
收包 586594   解码 1160 帧   29 fps   丢包 0   FEC 恢复 13
```

电视盒子 HK1 RBOX X4（Amlogic S905X4，Android 11）：

```
收包 21492   解码 210 帧   29 fps   丢包 0   FEC 恢复 2
```

1080p / 30fps / H.265 硬解，零丢包，与之前 Sunshine + Moonlight 方案的流畅度持平。

## 目录结构

```
ScreenLink/
├── src/
│   ├── ScreenLink.Core/          协议、传输、编解码、发现、ADB 部署
│   │   ├── Protocol/             包头、FEC、分包、重组
│   │   ├── Transport/            UDP 收发、码率控制
│   │   ├── Media/                ffmpeg 抓屏编码、解码、ffmpeg 定位
│   │   ├── Discovery/            局域网设备发现
│   │   ├── Deploy/               ADB 扫描与一键部署
│   │   ├── Capability/           能力协商
│   │   └── Signaling/            控制通道
│   └── ScreenLink.App/           WPF 主界面
├── android/                      安卓接收端（Java + MediaCodec）
├── installer/                    Inno Setup 安装包脚本 + 中文语言文件
├── tools/ScreenLink.Demo/        命令行测试工具
├── tests/ScreenLink.Tests/       协议单元测试
├── build-all.ps1                 一条命令出三形态（APK + 绿色版 + 安装包）
├── build-green.ps1               绿色单文件打包
├── make-app-icon.ps1             Windows 图标生成
├── make-android-assets.ps1       安卓多密度图标 + 电视 banner 生成
├── generate-license.ps1          机器码 → 激活码
├── CHANGELOG.md                  更新日志
└── LICENSE                       MIT
```

构建产物不进仓库，都在 `dist/` 下，走 Releases 附件分发。

### 怎么用

#### 电脑端

双击 `YDScreenLink.exe`。界面自动列出局域网里的设备，双击一台就直接投屏；投屏中主按钮会变成红色的「停止投屏」。

#### 安卓端

**第一次装**：电脑端一打开就会扫局域网里已开 ADB 的设备，展开「高级设置」→ 在 ADB 下拉框里选一台（后面标着 `[未装]` / `[已装]`）→ 点「ADB 一键装到设备」，装完自动启动。

设备要先打开调试，两种方式任选：

- USB 连电脑 + 打开「开发者选项 → USB 调试」
- 设备上开「无线调试」，或先 USB 执行一次 `adb tcpip 5555`

**之后**：打开 App，界面会列出电脑，点一下就开始接收。

#### 手机竖屏看电脑横屏

画面会自动等比缩小、居中，四周留黑边，**不会拉伸变形**。

想让画面转 90° 占满屏幕（手机横过来看更舒服）：双击画面，或按一下遥控器的 OK / 确认键，再点一次转回去。手机本身横过来投屏时，自动按横屏铺满，不用管。

#### 手动连接

自动发现走不通时（跨网段、防火墙），左下角手动填 IP + 端口 `47801`。

## 端口

| 用途 | 端口 |
|---|---|
| 控制通道 | 47800 |
| 媒体流 | 47801 |
| 设备发现（UDP 广播） | 47802 |

Windows 防火墙首次运行会弹窗，选「允许访问」。

## 自己构建

需要：.NET 8 SDK、JDK 17、Android SDK（platform 35 + build-tools 35）、Gradle 8.9。

```powershell
# 桌面端
dotnet build -c Release

# 安卓端
cd android
$env:JAVA_HOME = "C:\Program Files\Microsoft\jdk-17.0.21.103-hotspot"
& "<gradle路径>\bin\gradle.bat" assembleRelease

# 打包发布
.\build-release.ps1
```

**注意**：Android 工程放在含中文的路径下也能编译（`gradle.properties` 里已开 `android.overridePathCheck=true`）。

## 技术说明

### 协议

24 字节定长包头，小端序：

```
Magic(1) Type(1) Flags(1) Stream(1) Sequence(u32) PtsUs(u64) FrameId(u16) PayloadLength(u16) FecGroup(u32)
```

- 单包负载上限 1200 字节，避免 IP 分片
- 每 8 个数据包生成 1 个 XOR 冗余包（负载里带长度表，能精确还原）
- 关键帧标志 `FirstOfFrame` 解决乱序到达时的半帧误判
- 关键帧前置 VPS/SPS/PPS，解码器不需要额外握手

### 流控

接收端解码器有独立写线程，收包线程只入队不阻塞。

- 关键帧间隔 1 秒，丢包后最多 1 秒就能从关键帧接上；
- 检测到帧号跳变（丢了整帧）时主动跳过后续 P 帧、等下一个关键帧，避免长时间花屏；
- 解码器看门狗：2.5 秒吐不出帧就整体重建解码管线，修复「花屏之后画面冻死」。

### 为什么不用 Sunshine / Moonlight

这两个都是 GPL-3.0，一旦 fork 就必须整体开源。而且 Moonlight 只能做客户端连 Sunshine 主机，安卓当不了被控端，做不了双向对等。

本项目协议自研（MIT），抓屏编解码全部调用平台原生 API（Windows 用 ffmpeg + QSV/NVENC，Android 用 MediaCodec）。

### 用到的开源组件

| 组件 | 许可 |
|---|---|
| ffmpeg | LGPL / GPL（视构建） |
| Android platform-tools | Apache-2.0 |
| .NET 运行时 | MIT |

## 已知限制

- **投屏源是整块桌面**，单机自测会「套娃」（接收窗口自己套自己），画面复杂度指数增长，会越来越卡。这是物理限制，不是 bug。测速请用两台设备。
- 部分电视盒子的视频层是硬件叠加，`adb screencap` 抓不到画面（会全黑），但不影响实际显示。
- 只传视频，没传音频。
- 分辨率变化不会动态协商，要重新连接。
- 高 DPI 屏幕上抓的是物理分辨率再缩放，不是原生 DPI 屏幕。

## 发布流程

仓库只放源码和脚本，二进制全部走 Releases 附件（单个 150 MB，仓库里塞不下，GitHub 单文件也限 100 MB）。

```powershell
# 1. 出三形态，产物在 dist\发布\
.\build-all.ps1

# 2. 提交源码
git add -A
git commit -m "更新说明"

# 3. 推送
git push origin main

# 4. 到 Releases 页面新建一个版本，把 dist\发布\ 里四个文件传上去
```

`dist/`、`release/*.exe`、内嵌用的 `ffmpeg.exe` 都在 `.gitignore` 里，不会误提交。

## 许可证

MIT，见 [LICENSE](LICENSE)。协议、抓屏、编码全部自研或调用平台原生 API，没有 fork 任何 GPL 投屏项目。




## 三种发行形态

一条命令全出：`.\build-all.ps1`，产物在 `dist\发布\`

| 产物 | 说明 |
| --- | --- |
| `英达屏幕互联-Setup-1.1.0.exe` | 安装版，149 MB。免管理员，装到当前用户目录，带桌面/开始菜单图标和卸载程序。 |
| `YDScreenLink.exe` | 绿色版单文件，150 MB。ffmpeg 内嵌在 exe 里，首次运行释放到 `%LOCALAPPDATA%\YDScreenLink\ffmpeg.exe`。拷到哪都能跑。 |
| `ScreenLink-1.1.0.apk` | 安卓端，一个包通吃手机/平板/电视盒子。 |

文件名里的版本号来自 `build-all.ps1` 顶部的 `$ver`，`installer\ydscreenlink.iss` 的 `AppVer`、`android\app\build.gradle` 的 `versionName` 要跟着改。

### 安卓端多设备适配

- `AndroidManifest.xml` 同时注册 `LAUNCHER` 和 `LEANBACK_LAUNCHER` 两个 intent-filter。
  Android TV 桌面（盒子）只认后者，缺了的话装完在盒子的应用列表里根本看不到。
- `screenOrientation="fullSensor"`，横竖屏都跟随设备；
  `configChanges` 里加了 `screenLayout|smallestScreenSize`，转屏不重建 Activity，投屏不中断。
- 界面按屏宽自适应：电视/平板最大 880dp 居中，手机窄屏收紧内边距、字号按比例缩、按钮精简为箭头、超长设备名省略号显示。
- 画面用 SurfaceView 的**尺寸本身**做等比，不用 View 缩放。
  SurfaceView 一旦被 `setScaleX/Y` 缩放就会丢掉硬件直通层，掉帧到 6fps、丢包暴涨——这是踩过的坑。
- 图标和电视 banner 由 `make-android-assets.ps1` 生成（banner 320×180，放 `drawable-xhdpi`）。

### 依赖工具

- Inno Setup 6（安装包）：`winget install JRSoftware.InnoSetup`
  本机在 `%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe`。
  中文语言文件 `installer\ChineseSimplified.isl` 是自带的，不依赖官方下载。
