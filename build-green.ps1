$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dotnet = 'C:\Program Files\dotnet\dotnet.exe'

$ffmpegSrc = 'C:\Users\火星刺猬\AppData\Local\Microsoft\WinGet\Packages\Gyan.FFmpeg_Microsoft.Winget.Source_8wekyb3d8bbwe\ffmpeg-9.1-full_build\bin\ffmpeg.exe'
$coreFfmpeg = Join-Path $root 'src\ScreenLink.Core\ffmpeg.exe'
$out = Join-Path $root 'dist\绿色版'

Write-Output '== 1/4 准备内嵌 ffmpeg =='
Copy-Item -LiteralPath $ffmpegSrc -Destination $coreFfmpeg -Force
Write-Output ("   ffmpeg {0:N1} MB" -f ((Get-Item $coreFfmpeg).Length / 1MB))

try {
    Write-Output '== 2/4 单文件自包含发布 =='
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    & $dotnet publish (Join-Path $root 'src\ScreenLink.App\ScreenLink.App.csproj') `
        -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true `
        -p:EnableCompressionInSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:DebugType=none `
        -p:SatelliteResourceLanguages=zh-Hans `
        -o $out --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "publish 失败" }
}
finally {
    Write-Output '== 3/4 清理临时 ffmpeg =='
    if (Test-Path $coreFfmpeg) { Remove-Item $coreFfmpeg -Force }
}

Write-Output '== 4/4 结果 =='
Get-ChildItem $out | Select-Object Name, @{n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } } | Format-Table -AutoSize