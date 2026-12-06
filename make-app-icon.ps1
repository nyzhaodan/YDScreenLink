Add-Type -AssemblyName System.Drawing

$png = "C:\Users\火星刺猬\Documents\电脑投屏到机顶盒\ScreenLink\android\app\src\main\res\drawable\ic_launcher.png"
$out = "C:\Users\火星刺猬\Documents\电脑投屏到机顶盒\ScreenLink\src\ScreenLink.App\Assets\app.ico"

# 用 256 的 PNG 直接塞进 ICO（Vista 以后系统都认 PNG 压缩的条目）
$img = [System.Drawing.Image]::FromFile($png)
$bmp = New-Object System.Drawing.Bitmap(256, 256)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.InterpolationMode = 'HighQualityBicubic'
$g.DrawImage($img, 0, 0, 256, 256)
$g.Dispose()
$ms = New-Object System.IO.MemoryStream
$bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose(); $img.Dispose()
$pngBytes = $ms.ToArray(); $ms.Dispose()

$fs = [System.IO.File]::Create($out)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([UInt16]0)          # reserved
$bw.Write([UInt16]1)          # type = icon
$bw.Write([UInt16]1)          # count
$bw.Write([Byte]0)            # width 256
$bw.Write([Byte]0)            # height 256
$bw.Write([Byte]0)            # palette
$bw.Write([Byte]0)            # reserved
$bw.Write([UInt16]1)          # planes
$bw.Write([UInt16]32)         # bitcount
$bw.Write([UInt32]$pngBytes.Length)
$bw.Write([UInt32]22)         # offset
$bw.Write($pngBytes)
$bw.Flush(); $bw.Dispose(); $fs.Dispose()
Write-Output "ICO 已生成: $out ($((Get-Item $out).Length) 字节)"