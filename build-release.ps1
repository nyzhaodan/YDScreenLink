# ScreenLink 发布打包
# 用法：右键"使用 PowerShell 运行"，或在终端执行 .\build-release.ps1

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$out  = Join-Path $root "release"
$app  = Join-Path $root "src\ScreenLink.App\bin\Release\net8.0-windows"

Write-Host "== 1/5 编译桌面端 =="
Push-Location $root
& dotnet build -c Release -v q --nologo | Out-Null
Pop-Location

Write-Host "== 2/5 清理输出目录 =="
# 目录可能正被资源管理器打开，删不掉就只清空内容
if (Test-Path $out) {
    try { Remove-Item $out -Recurse -Force -ErrorAction Stop }
    catch {
        Get-ChildItem -LiteralPath $out -Force -ErrorAction SilentlyContinue |
            ForEach-Object { Remove-Item -LiteralPath $_.FullName -Recurse -Force -ErrorAction SilentlyContinue }
    }
}
if (-not (Test-Path $out)) { New-Item -ItemType Directory -Path $out | Out-Null }

Write-Host "== 3/5 复制程序 =="
Copy-Item "$app\*" $out -Recurse -Force
Get-ChildItem $out -Filter "*.pdb" | Remove-Item -Force -ErrorAction SilentlyContinue
Get-ChildItem $out -Filter "ScreenLink.log" | Remove-Item -Force -ErrorAction SilentlyContinue

Write-Host "== 4/5 复制 ffmpeg / adb / APK =="

# ffmpeg
$ffmpeg = $null
$candidates = @()
$candidates += (Join-Path $app "ffmpeg.exe")
$wf = "$env:LOCALAPPDATA\Microsoft\WinGet\Packages"
if (Test-Path $wf) {
    $candidates += (Get-ChildItem $wf -Recurse -Filter "ffmpeg.exe" -ErrorAction SilentlyContinue |
                    Select-Object -First 1 -ExpandProperty FullName)
}
$onPath = Get-Command ffmpeg -ErrorAction SilentlyContinue
if ($onPath) { $candidates += $onPath.Source }

foreach ($c in $candidates) {
    if ($c -and (Test-Path $c)) { $ffmpeg = $c; break }
}
if ($ffmpeg) {
    Copy-Item $ffmpeg (Join-Path $out "ffmpeg.exe") -Force
    Write-Host "   ffmpeg ← $ffmpeg"
} else {
    Write-Host "   [警告] 没找到 ffmpeg.exe，请手动放进 release 目录" -ForegroundColor Yellow
}

# adb
$adb = $null
$adbCandidates = @(
    (Join-Path $env:LOCALAPPDATA "Android\Sdk\platform-tools"),
    "C:\Users\$env:USERNAME\.trae-cn\tools\android-apk\sdk\platform-tools"
)
$adbCmd = Get-Command adb -ErrorAction SilentlyContinue
if ($adbCmd) { $adbCandidates = @((Split-Path $adbCmd.Source -Parent)) + $adbCandidates }

foreach ($d in $adbCandidates) {
    if ($d -and (Test-Path (Join-Path $d "adb.exe"))) { $adb = $d; break }
}
if ($adb) {
    $ptOut = Join-Path $out "platform-tools"
    New-Item -ItemType Directory -Path $ptOut -Force | Out-Null
    Copy-Item "$adb\adb.exe" $ptOut -Force
    foreach ($extra in @("AdbWinApi.dll","AdbWinUsbApi.dll")) {
        $f = Join-Path $adb $extra
        if (Test-Path $f) { Copy-Item $f $ptOut -Force }
    }
    Write-Host "   adb ← $adb"
} else {
    Write-Host "   [警告] 没找到 adb，可把 platform-tools 手动放进 release 目录" -ForegroundColor Yellow
}

# APK
$apkSrc = Join-Path $root "android\app\build\outputs\apk\release\ScreenLink-0.1.0.apk"
if (Test-Path $apkSrc) {
    Copy-Item $apkSrc (Join-Path $out "ScreenLink.apk") -Force
    Write-Host "   APK ← $apkSrc"
} else {
    Write-Host "   [警告] 没找到 APK，请先构建安卓端" -ForegroundColor Yellow
}

Write-Host "== 5/5 写说明 =="
$readme = @'
英达屏幕互联  YDScreenLink
============================

【电脑上】
双击 YDScreenLink.exe

界面只有一个设备列表，选中一台，点「投屏到选中的设备」就完事。
投屏开始后主窗口不用管，可以缩到一边。

【只点一边就能连】
电脑上点了投屏，盒子那边会自动开始接收，不用再按遥控器。
反过来在盒子上按 OK，电脑这边也会自动开始推，不用再点。

【接收别人投给我的画面】
别人往你这台电脑投的时候，会自动弹出一个独立的画面窗口。
平时这个窗口不存在，主界面也很小；只有真的要接收了才弹出来。
画面窗口按 ESC 关掉，F11 全屏。

【安卓设备 / 电视盒子怎么装】
  1. 用 USB 线连上电脑，打开「开发者选项 - USB 调试」
  2. 电脑上展开「高级设置」，点「ADB 一键装到安卓设备」
  3. 装好后拔线，打开英达屏幕互联这个 App
  盒子也可以用数据线或者网络 adb 装：
  adb install -r ScreenLink.apk

【分辨率与画质】
免费版最高 720P，够用、也省带宽。
赞赏之后找作者换激活码，解锁 1080P / 2K / 4K。
点右下角「关于 / 赞赏」就能看到赞赏码、微信二维码和激活入口。

【作者】
火星刺猬

【项目主页】
CNB      https://cnb.cool/huoxingciwei/YDScreenLink
GitHub   https://github.com/huoxingciwei/YDScreenLink
下载页在主站点的 Releases 里。

【端口】
控制/发现  47800 / 47802
媒体传输  47801

Windows 防火墙第一次会弹窗，一定要选「允许访问」，
否则别人发现不到你，也投不进来。

【高级设置】
分辨率、帧率、码率、编码格式、手动填 IP、ADB 装机、修复防火墙，
都收在「高级设置」里，平时不用打开。

默认 720P / 30fps / 20Mbps / H.265。
'@
$readme | Out-File (Join-Path $out "使用说明.txt") -Encoding UTF8

$size = (Get-ChildItem $out -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ""
Write-Host ("完成：{0}  （{1:N0} 个文件，{2:N1} MB）" -f $out, (Get-ChildItem $out -Recurse -File).Count, ($size/1MB)) -ForegroundColor Green