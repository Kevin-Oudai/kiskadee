using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Kiskadee;

internal static class AppLogo
{
    public static Icon CreateIcon(int size = 32)
    {
        using var bitmap = CreateBitmap(size);
        var handle = bitmap.GetHicon();
        try
        {
            using var icon = Icon.FromHandle(handle);
            return (Icon)icon.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    public static Bitmap CreateBitmap(int size)
    {
        var bitmap = new Bitmap(size, size);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.Clear(Color.Transparent);

        using var background = new LinearGradientBrush(
            new Rectangle(0, 0, size, size),
            Color.FromArgb(16, 128, 123),
            Color.FromArgb(24, 65, 116),
            35f);
        graphics.FillEllipse(background, 1, 1, size - 2, size - 2);

        using var tailBrush = new SolidBrush(Color.FromArgb(116, 72, 38));
        graphics.FillPolygon(tailBrush, Points(size,
            (0.30f, 0.55f),
            (0.10f, 0.62f),
            (0.29f, 0.74f),
            (0.43f, 0.65f)));

        using var chestBrush = new SolidBrush(Color.FromArgb(255, 207, 76));
        graphics.FillEllipse(chestBrush, size * 0.28f, size * 0.42f, size * 0.50f, size * 0.42f);

        using var backBrush = new SolidBrush(Color.FromArgb(92, 61, 38));
        graphics.FillClosedCurve(backBrush, Points(size,
            (0.28f, 0.50f),
            (0.43f, 0.33f),
            (0.68f, 0.39f),
            (0.76f, 0.61f),
            (0.55f, 0.67f),
            (0.36f, 0.62f)), FillMode.Winding, 0.25f);

        using var wingBrush = new SolidBrush(Color.FromArgb(132, 86, 48));
        graphics.FillClosedCurve(wingBrush, Points(size,
            (0.37f, 0.54f),
            (0.51f, 0.45f),
            (0.70f, 0.52f),
            (0.61f, 0.72f),
            (0.42f, 0.70f)), FillMode.Winding, 0.20f);

        using var headBrush = new SolidBrush(Color.White);
        graphics.FillEllipse(headBrush, size * 0.50f, size * 0.18f, size * 0.34f, size * 0.34f);

        using var maskBrush = new SolidBrush(Color.FromArgb(22, 25, 28));
        graphics.FillClosedCurve(maskBrush, Points(size,
            (0.52f, 0.31f),
            (0.62f, 0.19f),
            (0.82f, 0.24f),
            (0.88f, 0.34f),
            (0.75f, 0.40f),
            (0.55f, 0.37f)), FillMode.Winding, 0.18f);

        using var throatBrush = new SolidBrush(Color.White);
        graphics.FillEllipse(throatBrush, size * 0.56f, size * 0.35f, size * 0.17f, size * 0.18f);

        using var eyebrowPen = new Pen(Color.White, Math.Max(2, size / 12))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };
        graphics.DrawLine(eyebrowPen, size * 0.57f, size * 0.25f, size * 0.78f, size * 0.25f);

        using var beakBrush = new SolidBrush(Color.FromArgb(34, 31, 28));
        graphics.FillPolygon(beakBrush, Points(size,
            (0.82f, 0.33f),
            (0.96f, 0.37f),
            (0.82f, 0.41f)));

        using var eyeBrush = new SolidBrush(Color.White);
        graphics.FillEllipse(eyeBrush, size * 0.71f, size * 0.31f, Math.Max(2, size * 0.055f), Math.Max(2, size * 0.055f));

        return bitmap;
    }

    private static PointF[] Points(int size, params (float X, float Y)[] points)
    {
        return points.Select(point => new PointF(size * point.X, size * point.Y)).ToArray();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr handle);
}
