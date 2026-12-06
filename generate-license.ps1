# 作者发码工具
# 用法：
#   .\generate-license.ps1 0AC2-171A
#   .\generate-license.ps1 0AC2-171A -Save
# 说明：机器码是用户界面上显示的那 9 位（形如 0AC2-171A）。

param(
    [Parameter(Mandatory = $true, Position = 0)]
    [string]$MachineId,

    # 顺手存一份发码记录，方便日后核对
    [switch]$Save
)

$Salt = "YDScreenLink-2026-YINGDA"

# 和 C# 里的 Normalize 一致：只留字母数字，转大写
$normalized = ($MachineId.ToUpperInvariant() -replace '[^A-Z0-9]', '')

$raw  = $normalized + "|" + $Salt
$hash = [System.Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($raw))
$hex  = [Convert]::ToHexString($hash).Substring(0, 16)
$key  = "{0}-{1}-{2}-{3}" -f $hex.Substring(0,4), $hex.Substring(4,4), $hex.Substring(8,4), $hex.Substring(12,4)

Write-Host ""
Write-Host "  机器码：$MachineId" -ForegroundColor DarkGray
Write-Host "  激活码：$key" -ForegroundColor Green
Write-Host ""

if ($Save) {
    $dir  = Join-Path $PSScriptRoot "发码记录"
    New-Item -ItemType Directory -Force $dir | Out-Null
    $file = Join-Path $dir "licenses.csv"
    if (-not (Test-Path $file)) {
        "时间,机器码,激活码" | Set-Content -Path $file -Encoding UTF8
    }
    "$(Get-Date -Format 'yyyy-MM-dd HH:mm'),$MachineId,$key" | Add-Content -Path $file -Encoding UTF8
    Write-Host "  已记录到 $file" -ForegroundColor DarkGray
    Write-Host ""
}

# 复制到剪贴板，直接发给用户
try {
    Set-Clipboard -Value $key
    Write-Host "  激活码已复制到剪贴板" -ForegroundColor DarkGray
    Write-Host ""
} catch { }