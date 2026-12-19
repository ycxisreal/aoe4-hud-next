using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using Aoe4Hud.Core;
using Region = Aoe4Hud.Core.Region;

namespace Aoe4Hud.App;

internal sealed class ScreenReader : IDisposable
{
    private readonly nint api;
    private static readonly object Gate = new();
    private static string? loadedFolder;

    // 从用户指定目录、便携目录或系统安装位置加载同进程的 Tesseract 5。
    internal ScreenReader(string folder)
    {
        var locations = string.IsNullOrWhiteSpace(folder)
            ? new[] { Path.Combine(AppContext.BaseDirectory, "ocr"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tesseract-OCR") }
                .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')).ToArray()
            : new[] { folder };
        var root = locations.FirstOrDefault(p => Path.IsPathFullyQualified(p) &&
            (File.Exists(Path.Combine(p, "libtesseract-5.dll")) || File.Exists(Path.Combine(p, "tesseract50.dll"))) && File.Exists(Path.Combine(p, "tessdata", "eng.traineddata")))
            ?? throw new FileNotFoundException("请在设置中选择安装了英文数据的 Tesseract 5 x64 目录。");
        lock (Gate)
        {
            if (loadedFolder == null)
            {
                var name = File.Exists(Path.Combine(root, "libtesseract-5.dll")) ? "libtesseract-5.dll" : "tesseract50.dll";
                var dll = LoadLibraryExW(Path.Combine(root, name), 0, 0x00001100);
                if (dll == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法加载 OCR 动态库，请检查 x64 安装和依赖。");
                NativeLibrary.SetDllImportResolver(typeof(ScreenReader).Assembly, (name, _, _) => name == Lib ? dll : 0);
                loadedFolder = root;
            }
            else if (!string.Equals(root, loadedFolder, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("OCR 目录已修改，请重启应用。");
        }
        api = TessBaseAPICreate();
        if (api == 0) throw new InvalidOperationException("无法创建识别器。");
        if (TessBaseAPIInit3(api, Path.Combine(root, "tessdata"), "eng") != 0)
        {
            Dispose();
            throw new InvalidOperationException("无法加载 eng.traineddata。");
        }
        TessBaseAPISetPageSegMode(api, 7);
    }

    internal static string Signature => $"{GetSystemMetrics(0)}×{GetSystemMetrics(1)}";

    // 主屏以物理像素一次抓取，各区域共享相同采样时刻。
    internal static Bitmap Capture()
    {
        var image = new Bitmap(GetSystemMetrics(0), GetSystemMetrics(1), PixelFormat.Format32bppRgb);
        try
        {
            using var graphics = Graphics.FromImage(image);
            graphics.CopyFromScreen(0, 0, 0, 0, image.Size, CopyPixelOperation.SourceCopy);
            return image;
        }
        catch { image.Dispose(); throw; }
    }

    // 比例坐标转像素时向外取整，并裁到屏幕边界。
    internal static Rectangle Pixels(Region area, int width, int height) =>
        Rectangle.FromLTRB((int)(width * area.X), (int)(height * area.Y),
            Math.Min(width, (int)Math.Ceiling(width * (area.X + area.Width))),
            Math.Min(height, (int)Math.Ceiling(height * (area.Y + area.Height))));

    // 同一区域且使用相同字符集时仅执行一次识别。
    internal Dictionary<Guid, Scan> Read(Bitmap image, Profile profile, CancellationToken token)
    {
        var cache = new Dictionary<(Rectangle, string), Scan>();
        var scans = new Dictionary<Guid, Scan>();
        foreach (var v in profile.Variables)
        {
            token.ThrowIfCancellationRequested();
            if (v.Area is not { } area) continue;
            var box = Pixels(area, image.Width, image.Height);
            var alphabet = "0123456789" + (v.Format switch { ReadFormat.Timer => ":", ReadFormat.Integer => "", _ => "/" });
            if (!cache.TryGetValue((box, alphabet), out var scan))
                cache[(box, alphabet)] = scan = Recognize(image, box, alphabet);
            scans.Add(v.Id, scan);
        }
        return scans;
    }

    // 灰度、最大类间方差分割、自动反色及白色留边，限制巨型误框的内存使用。
    private Scan Recognize(Bitmap image, Rectangle box, string alphabet)
    {
        if (box.Width < 2 || box.Height < 2 || box.Width > 4096 || box.Height > 1024) return new("", 0);
        var source = image.LockBits(box, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        var gray = new byte[box.Width * box.Height];
        var histogram = new int[256];
        var row = new byte[box.Width * 4];
        try
        {
            for (int y = 0; y < box.Height; y++)
            {
                Marshal.Copy(source.Scan0 + y * source.Stride, row, 0, row.Length);
                for (int x = 0; x < box.Width; x++)
                {
                    int i = x * 4;
                    byte level = (byte)((row[i] * 29 + row[i+1] * 150 + row[i+2] * 77) >> 8);
                    gray[y * box.Width + x] = level;
                    histogram[level]++;
                }
            }
        }
        finally { image.UnlockBits(source); }
        int threshold = 0, count = 0;
        double sum = gray.Sum(x => (double)x), best = 0, low = 0;
        bool invert = false;
        for (int i = 0; i < 255; i++)
        {
            count += histogram[i];
            low += histogram[i] * i;
            var highCount = gray.Length - count;
            if (count == 0 || highCount == 0) continue;
            double delta = low/count - (sum - low)/highCount;
            double score = delta * delta * count * highCount;
            if (score <= best) continue;
            best = score;
            invert = count > highCount;
            threshold = i;
        }
        if (best == 0) return new("", 0);
        // 虚线框、邻近面板文字易在四周形成假笔画。去掉极细边缘并选择靠近中线的文字行。
        if (invert && gray.Max() > 185) threshold = Math.Max(165, threshold);
        int border = box.Height >= 22 ? 3 : 1;
        for (int y = 0; y < box.Height; y++)
            for (int x = 0; x < box.Width; x++)
            {
                int i = y * box.Width + x;
                gray[i] = x >= border && y >= border && x < box.Width - border && y < box.Height - border
                    && (gray[i] > threshold) == invert ? (byte)0 : (byte)255;
            }
        var lines = new List<(int Start, int End)>();
        for (int y = 0; y < box.Height; y++)
        {
            if (!gray.AsSpan(y * box.Width, box.Width).Contains((byte)0)) continue;
            if (lines.Count == 0 || lines[^1].End < y - 1) lines.Add((y, y));
            else lines[^1] = (lines[^1].Start, y);
        }
        if (lines.Count == 0) return new("", 0);
        var line = lines.MaxBy(l => (l.End - l.Start) - Math.Abs(l.Start + l.End - box.Height) * 0.55);
        int lineHeight = line.End - line.Start + 1;
        if (lineHeight < 5 || Math.Abs(line.Start + line.End - box.Height) > box.Height * 0.48) return new("", 0);
        Array.Fill(gray, (byte)255, 0, line.Start * box.Width);
        Array.Fill(gray, (byte)255, (line.End+1)*box.Width, gray.Length - (line.End+1)*box.Width);
        int scale = Math.Clamp(42 / lineHeight, 1, 4);
        var first = ReadLine(gray, box, scale, alphabet);
        if (first.Confidence >= 60) return first;
        var retry = ReadLine(gray, box, scale == 3 ? 2 : 3, alphabet);
        return retry.Confidence > first.Confidence ? retry : first;
    }

    // 首次读数置信度不足时使用另一种像素倍率重试。
    private Scan ReadLine(byte[] gray, Rectangle box, int scale, string alphabet)
    {
        int width = box.Width * scale + 20, height = box.Height * scale + 20;
        var data = new byte[width * height];
        Array.Fill(data, (byte)255);
        for (int y = 0; y < height - 20; y++)
            for (int x = 0; x < width - 20; x++)
                if (gray[y / scale * box.Width + x / scale] == 0)
                    data[(y + 10) * width + x + 10] = 0;
        TessBaseAPISetVariable(api, "tessedit_char_whitelist", alphabet);
        TessBaseAPISetImage(api, data, width, height, 1, width);
        TessBaseAPISetSourceResolution(api, 300);
        var text = TessBaseAPIGetUTF8Text(api);
        if (text == 0) return new("", 0);
        try { return new((Marshal.PtrToStringUTF8(text) ?? "").Trim().Replace(" ", ""), TessBaseAPIMeanTextConf(api)); }
        finally { TessDeleteText(text); }
    }

    // 释放当前会话持有的原生识别器。
    public void Dispose() => TessBaseAPIDelete(api);

    // Windows 物理屏幕与 Tesseract C 接口，DLL 仅从已选目录解析。
    private const string Lib = "hud-tesseract";
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern nint LoadLibraryExW(string path, nint file, int flags);
    [DllImport(Lib)] private static extern nint TessBaseAPICreate();
    [DllImport(Lib)] private static extern void TessBaseAPIDelete(nint api);
    [DllImport(Lib)] private static extern int TessBaseAPIInit3(nint api, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, string language);
    [DllImport(Lib)] private static extern void TessBaseAPISetPageSegMode(nint api, int mode);
    [DllImport(Lib)] private static extern int TessBaseAPISetVariable(nint api, string key, string value);
    [DllImport(Lib)] private static extern void TessBaseAPISetImage(nint api, byte[] data, int width, int height, int bpp, int stride);
    [DllImport(Lib)] private static extern void TessBaseAPISetSourceResolution(nint api, int dpi);
    [DllImport(Lib)] private static extern nint TessBaseAPIGetUTF8Text(nint api);
    [DllImport(Lib)] private static extern int TessBaseAPIMeanTextConf(nint api);
    [DllImport(Lib)] private static extern void TessDeleteText(nint text);
}
