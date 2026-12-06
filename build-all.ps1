$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dotnet = 'C:\Program Files\dotnet\dotnet.exe'
$iscc = 'C:\Users\火星刺猬\AppData\Local\Programs\Inno Setup 6\ISCC.exe'
$gradle = "$env:TEMP\screenlink-build\gradle-8.9\bin\gradle.bat"
$jdk = 'C:\Program Files\Microsoft\jdk-17.0.21.103-hotspot'

function Step($n, $msg) { Write-Output "`n== $n  $msg ==" }

Step '1/5' '编译安卓 APK'
$env:JAVA_HOME = $jdk
Push-Location (Join-Path $root 'android')
try {
    & $gradle assembleRelease --console=plain -q 2>&1 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'APK 编译失败' }
}
finally { Pop-Location }
$apk = Join-Path $root 'android\app\build\outputs\apk\release\ScreenLink-0.1.0.apk'
Copy-Item $apk (Join-Path $root 'release\ScreenLink.apk') -Force
Write-Output ("   {0:N0} KB" -f ((Get-Item $apk).Length / 1KB))

Step '2/5' '编译桌面端'
& $dotnet build (Join-Path $root 'src\ScreenLink.App\ScreenLink.App.csproj') -c Release --nologo -v q | Out-Null
if ($LASTEXITCODE -ne 0) { throw '桌面端编译失败' }
Write-Output '   OK'

Step '3/5' '打包绿色单文件版'
& pwsh -NoProfile -File (Join-Path $root 'build-green.ps1') | Out-Null
$green = Join-Path $root 'dist\绿色版\YDScreenLink.exe'
if (-not (Test-Path $green)) { throw '绿色版生成失败' }
Write-Output ("   {0:N1} MB" -f ((Get-Item $green).Length / 1MB))

Step '4/5' '打包安装版'
& $iscc (Join-Path $root 'installer\ydscreenlink.iss') 2>&1 | Out-Null
$setup = Get-ChildItem (Join-Path $root 'dist\安装版\*.exe') | Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $setup) { throw '安装包生成失败' }
Write-Output ("   {0}  {1:N1} MB" -f $setup.Name, ($setup.Length / 1MB))

Step '5/5' '整理发布目录'
$pkg = Join-Path $root 'dist\发布'
if (Test-Path $pkg) { Remove-Item $pkg -Recurse -Force }
New-Item -ItemType Directory -Path $pkg -Force | Out-Null

Copy-Item $setup.FullName (Join-Path $pkg '英达屏幕互联-Setup-1.0.0.exe') -Force
Copy-Item $green (Join-Path $pkg 'YDScreenLink.exe') -Force
Copy-Item $apk (Join-Path $pkg 'ScreenLink-0.1.0.apk') -Force
Copy-Item (Join-Path $root 'release\使用说明.txt') (Join-Path $pkg '使用说明.txt') -Force

Get-ChildItem $pkg | Select-Object Name, @{n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } } | Format-Table -AutoSize
Write-Output "发布目录: $pkg"