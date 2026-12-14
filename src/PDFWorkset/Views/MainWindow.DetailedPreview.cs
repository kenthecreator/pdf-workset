using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PDFWorkset.Models;
using SkiaSharp;

namespace PDFWorkset.Views;

public partial class MainWindow
{
    // The rail owns the 110 dpi thumbnail. Only the attached page owns a larger bitmap.
    private static void EnableDetailedPreview(Image image, Window window, PdfPagePreviewItem item,
        string? password, long modified, HashSet<Task> renders)
    {
        image.Name = "DetailedPdfPage";
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
        Bitmap? detail = null;
        CancellationTokenSource? pending = null;
        var rendered = Math.Max(item.ThumbnailPixelWidth, item.ThumbnailPixelHeight);
        var requested = 0;
        var attached = false;

        async void Update(object? sender, EventArgs args)
        {
            var work = RenderAsync();
            if (work.IsCompletedSuccessfully) return;
            renders.Add(work);
            try { await work; }
            finally { renders.Remove(work); }
        }

        async Task RenderAsync()
        {
            if (!attached || image.Bounds.Width <= 0 || image.Bounds.Height <= 0) return;
            var longest = Math.Max(image.Bounds.Width, image.Bounds.Height) * window.RenderScaling;
            var target = (int)Math.Clamp(Math.Ceiling(longest * 1.5 / 256) * 256, 2304, 5120);
            if (target == requested) return;
            pending?.Cancel();
            requested = target;
            if (target <= rendered) return;

            using var delay = new CancellationTokenSource();
            pending = delay;
            try
            {
                await Task.Delay(100, delay.Token);
                var bitmap = await Task.Run(() => {
                    using var file = File.OpenRead(item.PdfPath);
                    if (File.GetLastWriteTimeUtc(item.PdfPath).Ticks != modified)
                        throw new IOException("元のPDFが変更されています。");
                    bool wide = item.PageWidthPoints >= item.PageHeightPoints;
                    using var pixels = PDFtoImage.Conversion.ToImage(file, item.PageNumber - 1,
                        password: password, options: new PDFtoImage.RenderOptions(
                            Width: wide ? target : null, Height: wide ? null : target, WithAspectRatio: true,
                            WithAnnotations: true, BackgroundColor: SKColors.White, UseTiling: true));
                    delay.Token.ThrowIfCancellationRequested();
                    using var bgra = pixels.Copy(SKColorType.Bgra8888);
                    var result = new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Opaque, bgra.GetPixels(),
                        new PixelSize(bgra.Width, bgra.Height), new Vector(96, 96), bgra.RowBytes);
                    GC.KeepAlive(bgra);
                    return result;
                }, delay.Token);
                if (delay.IsCancellationRequested) { bitmap.Dispose(); return; }
                var old = detail;
                image.Source = detail = bitmap;
                rendered = target;
                old?.Dispose();
            }
            catch (OperationCanceledException) when (delay.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (!delay.IsCancellationRequested) requested = 0;
                Program.TraceGuiVerification(ex.ToString());
            }
            finally { if (pending == delay) pending = null; }
        }
        image.SizeChanged += Update;
        image.AttachedToVisualTree += (_, _) => {
            attached = true;
            image.Source ??= item.Thumbnail;
            window.ScalingChanged += Update;
            Update(null, EventArgs.Empty);
        };
        image.DetachedFromVisualTree += (_, _) => {
            attached = false;
            window.ScalingChanged -= Update;
            pending?.Cancel();
            requested = 0;
            image.Source = null;
            detail?.Dispose();
            detail = null;
            rendered = Math.Max(item.ThumbnailPixelWidth, item.ThumbnailPixelHeight);
        };
    }
}
