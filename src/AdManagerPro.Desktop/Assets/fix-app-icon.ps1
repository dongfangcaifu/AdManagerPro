#Requires -Version 5.1
param(
    [string]$ImagePath = ""
)

$ErrorActionPreference = "Stop"

$repoRoot = "D:\Program Files (x86)\AdManagerPro-deepseek\AdManagerPro"
$desktopDir = Join-Path $repoRoot "src/AdManagerPro.Desktop"
$assetsDir = Join-Path $desktopDir "Assets"
$icoPath = Join-Path $assetsDir "adm.ico"

if (-not (Test-Path $desktopDir)) {
    Write-Host "❌ 找不到 Desktop 项目目录: $desktopDir" -ForegroundColor Red
    exit 1
}

# 1. 定位源图片
if ([string]::IsNullOrWhiteSpace($ImagePath)) {
    $candidates = @(
        (Join-Path $assetsDir "adm.png"),
        (Join-Path $assetsDir "adm.jpg"),
        (Join-Path $assetsDir "ADM.png"),
        (Join-Path $desktopDir "adm.png"),
        (Join-Path $repoRoot "adm.png"),
        (Join-Path $repoRoot "ADM.png")
    )
    foreach ($c in $candidates) {
        if (Test-Path $c) { $ImagePath = $c; break }
    }
}

if ([string]::IsNullOrWhiteSpace($ImagePath) -or -not (Test-Path $ImagePath)) {
    Write-Host "❌ 找不到图标源图片。" -ForegroundColor Red
    Write-Host "请把图片保存为以下任一位置后重试：" -ForegroundColor Yellow
    Write-Host "  $assetsDir\adm.png" -ForegroundColor Yellow
    Write-Host "或运行时指定 -ImagePath `"图片路径`"" -ForegroundColor Yellow
    exit 1
}

New-Item -ItemType Directory -Path $assetsDir -Force | Out-Null
$backupRoot = Join-Path $repoRoot ("backup_" + (Get-Date -Format "yyyyMMdd_HHmmss"))
New-Item -ItemType Directory -Path $backupRoot -Force | Out-Null
Write-Host "备份: $backupRoot" -ForegroundColor Cyan
Write-Host "源图片: $ImagePath" -ForegroundColor Cyan

# 2. 生成多尺寸 ICO（自动去掉外部白底、裁剪内容区域）
$csharp = @'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

public static class AdmIconBuilder
{
    public static void Build(string inputPath, string outputIcoPath)
    {
        var dir = Path.GetDirectoryName(outputIcoPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        using (var src = new Bitmap(inputPath))
        {
            using (var argb = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(argb))
                {
                    g.DrawImage(src, 0, 0, src.Width, src.Height);
                }

                MakeOuterWhiteTransparent(argb, 242);

                var bounds = FindContentBounds(argb);
                if (bounds.Width <= 0 || bounds.Height <= 0)
                    bounds = new Rectangle(0, 0, argb.Width, argb.Height);

                int side = Math.Max(bounds.Width, bounds.Height);
                int pad = Math.Max(2, side / 64);
                int canvasSide = side + pad * 2;

                using (var square = new Bitmap(canvasSide, canvasSide, PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(square))
                    {
                        g.Clear(Color.Transparent);
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.CompositingQuality = CompositingQuality.HighQuality;
                        g.SmoothingMode = SmoothingMode.HighQuality;

                        int dx = (canvasSide - bounds.Width) / 2 - bounds.X;
                        int dy = (canvasSide - bounds.Height) / 2 - bounds.Y;
                        g.DrawImage(argb, dx, dy, argb.Width, argb.Height);
                    }

                    WriteIco(square, outputIcoPath);
                }
            }
        }
    }

    private static void MakeOuterWhiteTransparent(Bitmap bmp, int threshold)
    {
        int w = bmp.Width, h = bmp.Height;
        var visited = new bool[w * h];
        var queue = new Queue<int>();

        for (int x = 0; x < w; x++)
        {
            TryEnqueue(bmp, visited, queue, w, x, 0, threshold);
            TryEnqueue(bmp, visited, queue, w, x, h - 1, threshold);
        }
        for (int y = 0; y < h; y++)
        {
            TryEnqueue(bmp, visited, queue, w, 0, y, threshold);
            TryEnqueue(bmp, visited, queue, w, w - 1, y, threshold);
        }

        while (queue.Count > 0)
        {
            int idx = queue.Dequeue();
            int x = idx % w;
            int y = idx / w;

            var c = bmp.GetPixel(x, y);
            bmp.SetPixel(x, y, Color.FromArgb(0, c.R, c.G, c.B));

            if (x > 0) TryEnqueue(bmp, visited, queue, w, x - 1, y, threshold);
            if (x < w - 1) TryEnqueue(bmp, visited, queue, w, x + 1, y, threshold);
            if (y > 0) TryEnqueue(bmp, visited, queue, w, x, y - 1, threshold);
            if (y < h - 1) TryEnqueue(bmp, visited, queue, w, x, y + 1, threshold);
        }
    }

    // 使用普通静态方法，兼容 Windows PowerShell 5.1 所调用的旧版 C# 编译器。
    private static void TryEnqueue(Bitmap bmp, bool[] visited, Queue<int> queue,
        int width, int x, int y, int threshold)
    {
        int idx = y * width + x;
        if (visited[idx]) return;

        Color c = bmp.GetPixel(x, y);
        if (c.A == 0 || (c.R >= threshold && c.G >= threshold && c.B >= threshold))
        {
            visited[idx] = true;
            queue.Enqueue(idx);
        }
    }

    private static Rectangle FindContentBounds(Bitmap bmp)
    {
        int w = bmp.Width, h = bmp.Height;
        int minX = w, minY = h, maxX = -1, maxY = -1;

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                var c = bmp.GetPixel(x, y);
                if (c.A > 20)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }

        if (maxX < minX || maxY < minY) return new Rectangle(0, 0, w, h);
        return new Rectangle(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    private static void WriteIco(Bitmap source, string outputPath)
    {
        int[] sizes = new[] { 16, 32, 48, 64, 128, 256 };
        var images = new List<byte[]>();
        var actualSizes = new List<int>();

        foreach (int size in sizes)
        {
            using (var resized = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(resized))
                {
                    g.Clear(Color.Transparent);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.CompositingQuality = CompositingQuality.HighQuality;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.DrawImage(source, 0, 0, size, size);
                }

                using (var ms = new MemoryStream())
                {
                    resized.Save(ms, ImageFormat.Png);
                    images.Add(ms.ToArray());
                    actualSizes.Add(size);
                }
            }
        }

        using (var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write))
        using (var bw = new BinaryWriter(fs))
        {
            bw.Write((short)0);            // reserved
            bw.Write((short)1);            // type: icon
            bw.Write((short)images.Count); // count

            int offset = 6 + 16 * images.Count;
            for (int i = 0; i < images.Count; i++)
            {
                int size = actualSizes[i];
                byte dim = size >= 256 ? (byte)0 : (byte)size;
                bw.Write(dim);             // width
                bw.Write(dim);             // height
                bw.Write((byte)0);         // color count
                bw.Write((byte)0);         // reserved
                bw.Write((short)1);        // planes
                bw.Write((short)32);       // bit count
                bw.Write(images[i].Length);// bytes in res
                bw.Write(offset);          // image offset
                offset += images[i].Length;
            }

            foreach (var img in images)
            {
                bw.Write(img);
            }
        }
    }
}
'@

Add-Type -TypeDefinition $csharp -ReferencedAssemblies "System.Drawing"

[AdmIconBuilder]::Build($ImagePath, $icoPath)
Write-Host "✅ 已生成多尺寸图标: $icoPath" -ForegroundColor Green

# 3. 修改 Desktop csproj：ApplicationIcon + Resource
$csprojPath = Join-Path $desktopDir "AdManagerPro.Desktop.csproj"
if (-not (Test-Path $csprojPath)) {
    Write-Host "❌ 找不到 $csprojPath" -ForegroundColor Red
    exit 1
}
Copy-Item $csprojPath (Join-Path $backupRoot "AdManagerPro.Desktop.csproj")

$csproj = [System.IO.File]::ReadAllText($csprojPath)
if ($csproj -match '<ApplicationIcon>') {
    $csproj = [regex]::Replace($csproj, '<ApplicationIcon>.*?</ApplicationIcon>', '<ApplicationIcon>Assets\adm.ico</ApplicationIcon>')
} else {
    $csproj = [regex]::Replace($csproj, '(<PropertyGroup>)', "`$1`r`n    <ApplicationIcon>Assets\adm.ico</ApplicationIcon>", 1)
}

if ($csproj -notmatch 'Assets\\adm\.ico' -or $csproj -notmatch '<Resource\s+Include="Assets\\adm\.ico"') {
    if ($csproj -notmatch '<Resource\s+Include="Assets\\adm\.ico"') {
        $resourceLine = '    <Resource Include="Assets\adm.ico" />'
        if ($csproj -match '</Project>') {
            $csproj = $csproj.Replace('</Project>', "  <ItemGroup>`r`n$resourceLine`r`n  </ItemGroup>`r`n</Project>")
        }
    }
}

$utf8 = New-Object System.Text.UTF8Encoding($true)
[System.IO.File]::WriteAllText($csprojPath, $csproj, $utf8)
Write-Host "✅ 已更新 AdManagerPro.Desktop.csproj (ApplicationIcon + Resource)" -ForegroundColor Green

# 4. 修改 MainWindow.xaml：Icon="Assets/adm.ico"
$xamlPath = Join-Path $desktopDir "MainWindow.xaml"
if (Test-Path $xamlPath) {
    Copy-Item $xamlPath (Join-Path $backupRoot "MainWindow.xaml")
    $xaml = [System.IO.File]::ReadAllText($xamlPath)

    if ($xaml -match '<Window\b[^>]*\bIcon=') {
        $xaml = [regex]::Replace($xaml, '(<Window\b[^>]*\bIcon=")[^"]*(")', '$1Assets/adm.ico$2', 1)
    } elseif ($xaml -match '<Window\b') {
        $xaml = [regex]::Replace($xaml, '(<Window\b)', '$1 Icon="Assets/adm.ico"', 1)
    } else {
        Write-Host "⚠️ MainWindow.xaml 未匹配到 Window 节点，请手动添加 Icon=`"Assets/adm.ico`"" -ForegroundColor Yellow
    }

    [System.IO.File]::WriteAllText($xamlPath, $xaml, $utf8)
    Write-Host "✅ 已更新 MainWindow.xaml 的窗口图标" -ForegroundColor Green
} else {
    Write-Host "⚠️ 找不到 MainWindow.xaml" -ForegroundColor Yellow
}

# 5. 清理 obj/bin 并编译验证
foreach ($dir in @("obj", "bin")) {
    $p = Join-Path $desktopDir $dir
    if (Test-Path $p) { Remove-Item $p -Recurse -Force }
}

Write-Host "`n=== 编译验证 ===" -ForegroundColor Cyan
Push-Location $repoRoot
try {
    dotnet build AdManagerPro.sln -c Debug
    if ($LASTEXITCODE -ne 0) {
        Write-Host "`n❌ 编译失败，请贴出错误" -ForegroundColor Red
        Write-Host "备份: $backupRoot" -ForegroundColor Yellow
        exit 1
    }
    Write-Host "`n✅ 编译成功" -ForegroundColor Green
} finally { Pop-Location }

Write-Host "`n🎉 图标配置完成" -ForegroundColor Green
Write-Host "备份: $backupRoot" -ForegroundColor Cyan
Write-Host "注意：资源管理器中的 EXE 图标可能受 Windows 图标缓存影响，重启资源管理器或重新复制 EXE 后可见。" -ForegroundColor Yellow