using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

namespace Screenwriter.Services;

public static class ScreenshotService
{
    public static Bitmap CaptureActiveScreen(System.Drawing.Point? anchorPhysicalPoint = null)
    {
        var point = anchorPhysicalPoint ?? WinForms.Cursor.Position;
        var screen = WinForms.Screen.FromPoint(point);
        Rectangle bounds = screen.Bounds;

        var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.CopyFromScreen(bounds.Location, System.Drawing.Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);
        }

        return bitmap;
    }

    public static void CopyBitmapToClipboard(Bitmap bitmap)
    {
        IntPtr hBitmap = bitmap.GetHbitmap();
        try
        {
            var source = Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            Clipboard.SetImage(source);
        }
        finally
        {
            DeleteObject(hBitmap);
        }
    }

    public static string? SaveBitmapWithDialog(Bitmap bitmap, Window? owner = null)
    {
        string picturesDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            "Screenwriter");

        try
        {
            Directory.CreateDirectory(picturesDir);
        }
        catch
        {
            picturesDir = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        }

        var dialog = new SaveFileDialog
        {
            Title = "Save Annotated Screenshot",
            InitialDirectory = picturesDir,
            FileName = $"Screenwriter_{DateTime.Now:yyyyMMdd_HHmmss}.png",
            DefaultExt = ".png",
            Filter = "PNG Image (*.png)|*.png|JPEG Image (*.jpg)|*.jpg"
        };

        bool? result = owner != null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        if (result != true)
        {
            return null;
        }

        string ext = Path.GetExtension(dialog.FileName).ToLowerInvariant();
        ImageFormat format = ext is ".jpg" or ".jpeg" ? ImageFormat.Jpeg : ImageFormat.Png;
        bitmap.Save(dialog.FileName, format);
        return dialog.FileName;
    }

    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);
}
