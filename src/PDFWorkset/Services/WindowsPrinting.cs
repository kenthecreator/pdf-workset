using System.Runtime.InteropServices;
using Avalonia.Controls;
using PdfSharp.Pdf.IO;
using PDFtoImage;
using SkiaSharp;

namespace PDFWorkset.Services;

internal static class WindowsPrinting
{
    public static void CheckPermissions(string path, string? password)
    {
        using var pdf = PdfReader.Open(path, password ?? "", PdfDocumentOpenMode.Import);
        if (pdf.SecuritySettings.IsEncrypted || !pdf.SecuritySettings.PermitPrint)
            throw new InvalidOperationException("暗号化または印刷制限のあるPDFには対応していません。");
    }

    public static SKBitmap Render(Stream file, int index, int limit)
    {
        var size = Conversion.GetPageSize(file, index, leaveOpen: true);
        file.Position = 0;
        return Conversion.ToImage(file, index, options: new RenderOptions(
            Width: size.Width >= size.Height ? limit : null, Height: size.Width < size.Height ? limit : null,
            WithAspectRatio: true, WithAnnotations: true, BackgroundColor: SKColors.White, UseTiling: true));
    }

    // The driver handles copies, collation, colour and duplex.
    private const uint PageNumbers = 2, NoSelection = 4, ReturnDC = 0x100, DriverCopies = 0x40000;
    public static async Task<bool> PrintAsync(Window owner, string path, string title, int count, Action<int, int> progress)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var dialog = new PrintDialog {
            Size = Marshal.SizeOf<PrintDialog>(), Owner = owner.TryGetPlatformHandle()!.Handle,
            Flags = ReturnDC | NoSelection | DriverCopies, Min = 1, From = 1,
            To = checked((ushort)count), Max = checked((ushort)count), Copies = 1
        };
        try
        {
            if (!PrintDlgW(ref dialog))
            {
                if (CommDlgExtendedError() != 0) throw new IOException("印刷設定を開けません。プリンターを確認してください。");
                return false;
            }
            var range = (dialog.Flags & PageNumbers) != 0;
            int first = range ? dialog.From : 1, last = range ? dialog.To : count;
            progress(0, last - first + 1);
            await Task.Run(() => Spool(dialog.DC, path, title, first, last, progress));
            return true;
        }
        finally
        {
            if (dialog.DC != 0) DeleteDC(dialog.DC);
            if (dialog.Mode != 0) GlobalFree(dialog.Mode);
            if (dialog.Names != 0) GlobalFree(dialog.Names);
        }
    }

    private static void Spool(nint dc, string path, string title, int first, int last, Action<int, int> progress)
    {
        static void Check(int result)
        {
            if (result <= 0) throw new IOException("印刷を完了できませんでした。プリンターの状態を確認してください。");
        }
        var info = new DocInfo { Size = Marshal.SizeOf<DocInfo>(), Title = title };
        Check(StartDocW(dc, ref info));
        try
        {
            int width = GetDeviceCaps(dc, 8), height = GetDeviceCaps(dc, 10);
            int dpiX = GetDeviceCaps(dc, 88), dpiY = GetDeviceCaps(dc, 90);
            for (int i = first - 1; i < last; i++)
            {
                using var file = File.OpenRead(path);
                using var image = Render(file, i, Math.Min(4096, Math.Max(width, height)));
                using var pixels = image.Copy(SKColorType.Bgra8888);
                var header = new BitmapHeader { Size = 40, Width = pixels.Width, Height = -pixels.Height, Planes = 1, Bits = 32 };
                double scale = Math.Min((double)width / dpiX / pixels.Width, (double)height / dpiY / pixels.Height);
                int w = (int)(pixels.Width * scale * dpiX), h = (int)(pixels.Height * scale * dpiY);
                Check(StartPage(dc));
                Check(StretchDIBits(dc, (width-w)/2, (height-h)/2, w, h, 0, 0, pixels.Width, pixels.Height,
                    pixels.GetPixels(), ref header, 0, 0x00CC0020));
                GC.KeepAlive(pixels);
                Check(EndPage(dc));
                int completed = i - first + 2;
                Avalonia.Threading.Dispatcher.UIThread.Post(() => progress(completed, last - first + 1));
            }
            Check(EndDoc(dc));
        }
        catch { AbortDoc(dc); throw; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PrintDialog
    {
        public int Size;
        public nint Owner, Mode, Names, DC;
        public uint Flags;
        public ushort From, To, Min, Max, Copies;
        public nint Instance, Data, PrintHook, SetupHook, PrintTemplateName, SetupTemplateName, PrintTemplate, SetupTemplate;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DocInfo
    {
        public int Size;
        public string Title;
        public nint Output, Type;
        public int Flags;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public int Size, Width, Height;
        public ushort Planes, Bits;
        public int Compression, Bytes, X, Y, Colors, Important;
    }
    [DllImport("comdlg32")] private static extern bool PrintDlgW(ref PrintDialog dialog);
    [DllImport("comdlg32")] private static extern int CommDlgExtendedError();
    [DllImport("kernel32")] private static extern nint GlobalFree(nint handle);
    [DllImport("gdi32")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32")] private static extern int GetDeviceCaps(nint dc, int index);
    [DllImport("gdi32")] private static extern int StartDocW(nint dc, ref DocInfo info);
    [DllImport("gdi32")] private static extern int StartPage(nint dc);
    [DllImport("gdi32")] private static extern int EndPage(nint dc);
    [DllImport("gdi32")] private static extern int EndDoc(nint dc);
    [DllImport("gdi32")] private static extern int AbortDoc(nint dc);
    [DllImport("gdi32")] private static extern int StretchDIBits(nint dc, int x, int y, int w, int h,
        int sx, int sy, int sw, int sh, nint data, ref BitmapHeader header, int usage, int operation);
}
