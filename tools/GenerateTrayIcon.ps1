# Создаёт отдельный многоразмерный ICO для системного трея RadioTray.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies @('mscorlib.dll', 'System.dll', 'System.Core.dll', 'System.Drawing.dll') -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

public static class RadioTrayIconRenderer
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private static GraphicsPath Rounded(RectangleF r, float radius)
    {
        float d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right-d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right-d, r.Bottom-d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom-d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static byte[] CreateIconFile(int size)
    {
        using (var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb))
        using (var g = Graphics.FromImage(bitmap))
        using (var orange = new SolidBrush(Color.FromArgb(255, 255, 122, 0)))
        using (var dark = new SolidBrush(Color.FromArgb(255, 27, 31, 39)))
        using (var white = new SolidBrush(Color.White))
        using (var outline = new Pen(Color.FromArgb(255, 27, 31, 39), 2.2f))
        using (var antenna = new Pen(Color.FromArgb(255, 255, 122, 0), 2.8f))
        using (var wave = new Pen(Color.FromArgb(255, 27, 31, 39), 2.2f))
        using (var slot = new Pen(Color.FromArgb(255, 255, 122, 0), 1.5f))
        using (var memory = new MemoryStream())
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            g.ScaleTransform(size / 32.0f, size / 32.0f);
            antenna.StartCap = antenna.EndCap = LineCap.Round;
            wave.StartCap = wave.EndCap = LineCap.Round;
            slot.StartCap = slot.EndCap = LineCap.Round;

            var body = new RectangleF(2.5f, 11.5f, 25.5f, 17f);
            using (var path = Rounded(body, 3.2f)) { g.FillPath(orange, path); g.DrawPath(outline, path); }

            g.DrawLine(antenna, 18f, 12f, 27.5f, 3.2f);
            g.DrawArc(wave, 19.2f, 0.8f, 10.5f, 10.5f, 205f, 105f);
            g.DrawArc(wave, 22.2f, 3.7f, 5.5f, 5.5f, 205f, 105f);

            g.FillEllipse(dark, 5.2f, 15.2f, 10.5f, 10.5f);
            g.DrawLine(slot, 8f, 18.2f, 13f, 18.2f);
            g.DrawLine(slot, 8f, 21.1f, 13f, 21.1f);
            g.DrawLine(slot, 8f, 24f, 13f, 24f);

            g.FillEllipse(dark, 19.2f, 18.2f, 6.2f, 6.2f);
            g.FillEllipse(white, 21.1f, 20.1f, 2.4f, 2.4f);

            using (var foot1 = Rounded(new RectangleF(6f, 27.1f, 4.2f, 2.8f), 1.1f))
            using (var foot2 = Rounded(new RectangleF(21f, 27.1f, 4.2f, 2.8f), 1.1f))
            { g.FillPath(dark, foot1); g.FillPath(dark, foot2); }

            // Сохраняем кадр через штатный GDI+ Icon.Save: получаем DIB ICO,
            // который гарантированно читается System.Drawing.Icon в .NET Framework 4.8.
            IntPtr hIcon = bitmap.GetHicon();
            try
            {
                using (var icon = Icon.FromHandle(hIcon))
                using (var iconStream = new MemoryStream())
                {
                    icon.Save(iconStream);
                    return iconStream.ToArray();
                }
            }
            finally
            {
                DestroyIcon(hIcon);
            }
        }
    }
}
'@

$outputPath = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\assets\RadioTray.Tray.ico'))
New-Item -ItemType Directory -Force -Path (Split-Path $outputPath) | Out-Null
$sizes = @(16, 24, 32, 48)
$singleIcons = @()
foreach ($size in $sizes) {
    $singleIcons += ,([RadioTrayIconRenderer]::CreateIconFile($size))
}

# Собираем стандартный многоразмерный ICO из кадров, созданных GDI+.
$images = @()
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $single = $singleIcons[$i]
    $frameLength = [BitConverter]::ToUInt32($single, 14)
    $frameOffset = [BitConverter]::ToUInt32($single, 18)
    $frame = New-Object byte[] $frameLength
    [Array]::Copy($single, $frameOffset, $frame, 0, $frameLength)
    $images += ,$frame
}

$headerSize = 6
$entrySize = 16
$offset = $headerSize + ($entrySize * $sizes.Count)
$stream = New-Object System.IO.MemoryStream
$writer = New-Object System.IO.BinaryWriter($stream)
$writer.Write([UInt16]0)
$writer.Write([UInt16]1)
$writer.Write([UInt16]$sizes.Count)

for ($i = 0; $i -lt $sizes.Count; $i++) {
    $writer.Write([byte]$sizes[$i])
    $writer.Write([byte]$sizes[$i])
    $writer.Write([byte]0)
    $writer.Write([byte]0)
    $writer.Write([UInt16]1)
    $writer.Write([UInt16]32)
    $writer.Write([UInt32]$images[$i].Length)
    $writer.Write([UInt32]$offset)
    $offset += $images[$i].Length
}
foreach ($image in $images) { $writer.Write([byte[]]$image) }
$writer.Flush()
[System.IO.File]::WriteAllBytes($outputPath, $stream.ToArray())
$writer.Dispose()
$stream.Dispose()
Write-Host "Создан значок трея 16/24/32/48 px: $outputPath"
