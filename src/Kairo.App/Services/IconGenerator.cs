using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kairo.App.Services;

public static class IconGenerator
{
    public static Icon CreateTrayIcon()
    {
        using var bmp = RenderLogoBitmap(32);
        IntPtr hIcon = bmp.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(hIcon).Clone();
        }
        finally
        {
            NativeMethods.DestroyIcon(hIcon);
        }
    }

    public static ImageSource CreateWindowIcon()
    {
        using var bmp = RenderLogoBitmap(64);
        using var ms = new MemoryStream();
        bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        ms.Position = 0;
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.StreamSource = ms;
        bi.EndInit();
        bi.Freeze();
        return bi;
    }

    private static Bitmap RenderLogoBitmap(int size)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(System.Drawing.Color.Transparent);

        float pad = size * 0.06f;
        float radius = size * 0.24f;
        using var bgPath = CreateRoundedRect(pad, pad, size - pad * 2, size - pad * 2, radius);
        using var bgBrush = new SolidBrush(System.Drawing.Color.FromArgb(255, 22, 24, 30));
        g.FillPath(bgBrush, bgPath);

        using var borderPen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(255, 48, 53, 66), Math.Max(1f, size * 0.035f));
        g.DrawPath(borderPen, bgPath);

        // Minimal open ring + accent dot representing calm focus & time loop.
        float inset = size * 0.26f;
        float ringSize = size - inset * 2;
        using var ringPen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(255, 124, 155, 255), Math.Max(2f, size * 0.11f))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };
        g.DrawArc(ringPen, inset, inset, ringSize, ringSize, -60, 275);

        float dotSize = size * 0.15f;
        using var dotBrush = new SolidBrush(System.Drawing.Color.FromArgb(255, 242, 243, 245));
        g.FillEllipse(dotBrush, (size - dotSize) / 2f, (size - dotSize) / 2f, dotSize, dotSize);

        return bmp;
    }

    private static GraphicsPath CreateRoundedRect(float x, float y, float w, float h, float r)
    {
        float d = r * 2;
        var path = new GraphicsPath();
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + w - d, y, d, d, 270, 90);
        path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        path.AddArc(x, y + h - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
