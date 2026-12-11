using System.Drawing;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Ungenuity.App.Services;

/// <summary>
/// Programmatically generates a multi-DPI 32-bit BGRA Windows icon using analytical signed-distance-field
/// anti-aliasing so the Ungenuity emblem remains sharp at every tray, taskbar, and titlebar scale.
/// </summary>
public static class TrayIconFactory
{
    private const int BaseSize = 32;
    private static readonly int[] IconSizes = [32, 16, 24, 48, 64];

    public static Icon CreateTrayIcon()
    {
        byte[] icoBytes = BuildIconBytes();
        using var stream = new MemoryStream(icoBytes, writable: false);
        return new Icon(stream);
    }

    public static ImageSource CreateWindowIcon()
    {
        byte[] icoBytes = BuildIconBytes();
        using var stream = new MemoryStream(icoBytes, writable: false);
        var decoder = new IconBitmapDecoder(
            stream,
            BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);

        BitmapFrame frame = decoder.Frames.FirstOrDefault(f => f.PixelWidth == BaseSize)
            ?? decoder.Frames[0];

        if (!frame.IsFrozen && frame.CanFreeze)
        {
            frame.Freeze();
        }

        return frame;
    }

    internal static byte[] BuildIconBytes()
    {
        const int iconDirSize = 6;
        const int dirEntrySize = 16;
        const int dibHeaderSize = 40;

        int imageOffset = iconDirSize + (dirEntrySize * IconSizes.Length);
        var framePayloads = new List<(int Size, byte[] Data)>(IconSizes.Length);

        foreach (int size in IconSizes)
        {
            byte[] data = BuildDibFrameBytes(size, dibHeaderSize);
            framePayloads.Add((size, data));
        }

        int totalBytes = imageOffset + framePayloads.Sum(f => f.Data.Length);
        using var ms = new MemoryStream(totalBytes);
        using var writer = new BinaryWriter(ms);

        // ICONDIR
        writer.Write((ushort)0); // Reserved
        writer.Write((ushort)1); // Type: 1 = Icon
        writer.Write((ushort)framePayloads.Count);

        // ICONDIRENTRY list
        int currentOffset = imageOffset;
        foreach ((int size, byte[] data) in framePayloads)
        {
            byte dim = size >= 256 ? (byte)0 : (byte)size;
            writer.Write(dim);              // Width
            writer.Write(dim);              // Height
            writer.Write((byte)0);          // ColorCount
            writer.Write((byte)0);          // Reserved
            writer.Write((ushort)1);        // Planes
            writer.Write((ushort)32);       // BitCount
            writer.Write(data.Length);      // BytesInRes
            writer.Write(currentOffset);    // ImageOffset
            currentOffset += data.Length;
        }

        // Frame payloads
        foreach ((_, byte[] data) in framePayloads)
        {
            writer.Write(data);
        }

        writer.Flush();
        return ms.ToArray();
    }

    private static byte[] BuildDibFrameBytes(int size, int dibHeaderSize)
    {
        int xorSize = size * size * 4;
        int andRowBytes = ((size + 31) / 32) * 4;
        int andSize = andRowBytes * size;

        using var ms = new MemoryStream(dibHeaderSize + xorSize + andSize);
        using var writer = new BinaryWriter(ms);

        // BITMAPINFOHEADER
        writer.Write(dibHeaderSize);
        writer.Write(size);
        writer.Write(size * 2); // Height doubled for XOR + AND masks in ICO format
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(0); // BI_RGB
        writer.Write(xorSize + andSize);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);

        double aaRadius = Math.Max(0.45, 16.0 / size * 1.1);

        // Render bottom-up BGRA pixels in normalized 32x32 coordinate space
        for (int row = size - 1; row >= 0; row--)
        {
            double v = ((row + 0.5) / size) * BaseSize;
            for (int col = 0; col < size; col++)
            {
                double u = ((col + 0.5) / size) * BaseSize;
                (byte b, byte g, byte r, byte a) = SamplePixel(u, v, aaRadius);
                writer.Write(b);
                writer.Write(g);
                writer.Write(r);
                writer.Write(a);
            }
        }

        // AND mask (all 0s since 32-bit alpha channel handles transparency)
        writer.Write(new byte[andSize]);
        writer.Flush();
        return ms.ToArray();
    }

    private static (byte B, byte G, byte R, byte A) SamplePixel(double u, double v, double aa)
    {
        // Rounded badge centered at (16, 16), half-extent 14.5, corner radius 7.5
        double badgeSdf = SdRoundedBox(u - 16.0, v - 16.0, 14.5, 14.5, 7.5);
        double badgeAlpha = 1.0 - SmoothStep(-aa, aa, badgeSdf);
        if (badgeAlpha <= 0.001)
        {
            return (0, 0, 0, 0);
        }

        // Base surface #16191F
        double r = 0x16;
        double g = 0x19;
        double b = 0x1F;

        // Subtle 1-unit inner border #282E3A along [-1.0, 0.0] of the badge perimeter
        double borderMask = SmoothStep(-1.0 - aa, -1.0 + aa, badgeSdf) *
                            (1.0 - SmoothStep(-aa, aa, badgeSdf));
        if (borderMask > 0.001)
        {
            r = Lerp(r, 0x28, borderMask);
            g = Lerp(g, 0x2E, borderMask);
            b = Lerp(b, 0x3A, borderMask);
        }

        // Geometric Ungenuity Headphone / 'U' Arc in HyperX Crimson (#E63946 with #F2505D top sheen)
        double emblemSdf = SdHeadphoneEmblem(u, v);
        double emblemAlpha = 1.0 - SmoothStep(-aa, aa, emblemSdf);
        if (emblemAlpha > 0.001)
        {
            double sheenT = Math.Clamp(1.0 - ((v - 7.5) / 17.5), 0.0, 1.0) * 0.55;
            double accentR = Lerp(0xE6, 0xF2, sheenT);
            double accentG = Lerp(0x39, 0x50, sheenT);
            double accentB = Lerp(0x46, 0x5D, sheenT);

            r = Lerp(r, accentR, emblemAlpha);
            g = Lerp(g, accentG, emblemAlpha);
            b = Lerp(b, accentB, emblemAlpha);
        }

        return (
            ClampToByte(b),
            ClampToByte(g),
            ClampToByte(r),
            ClampToByte(badgeAlpha * 255.0));
    }

    private static double SdHeadphoneEmblem(double u, double v)
    {
        // Upper headband arch centered at (16, 15.2) with radius 7.6, stroke half-width 1.45
        double archDist = SdUpperArc(u - 16.0, v - 15.2, radius: 7.6, halfStroke: 1.45);

        // Left and right outer earcup capsules
        double leftCup = SdRoundedBox(u - 8.1, v - 18.0, 1.75, 3.6, 1.45);
        double rightCup = SdRoundedBox(u - 23.9, v - 18.0, 1.75, 3.6, 1.45);

        // Inner 'U' cradle connecting lower earcups for the Ungenuity 'U' signature
        double lowerArc = SdLowerArc(u - 16.0, v - 18.4, radius: 5.0, halfStroke: 1.35);

        // Left & right vertical 'U' stems from y=14.6 to y=18.4 at x=11.0 and x=21.0
        double leftStem = SdSegment(u, v, 11.0, 14.8, 11.0, 18.4) - 1.35;
        double rightStem = SdSegment(u, v, 21.0, 14.8, 21.0, 18.4) - 1.35;

        double dist = Math.Min(archDist, Math.Min(leftCup, rightCup));
        dist = Math.Min(dist, lowerArc);
        dist = Math.Min(dist, Math.Min(leftStem, rightStem));
        return dist;
    }

    private static double SdUpperArc(double px, double py, double radius, double halfStroke)
    {
        if (py <= 0.0)
        {
            return Math.Abs(Math.Sqrt((px * px) + (py * py)) - radius) - halfStroke;
        }

        double leftEnd = Math.Sqrt(((px + radius) * (px + radius)) + (py * py));
        double rightEnd = Math.Sqrt(((px - radius) * (px - radius)) + (py * py));
        return Math.Min(leftEnd, rightEnd) - halfStroke;
    }

    private static double SdLowerArc(double px, double py, double radius, double halfStroke)
    {
        if (py >= 0.0)
        {
            return Math.Abs(Math.Sqrt((px * px) + (py * py)) - radius) - halfStroke;
        }

        double leftEnd = Math.Sqrt(((px + radius) * (px + radius)) + (py * py));
        double rightEnd = Math.Sqrt(((px - radius) * (px - radius)) + (py * py));
        return Math.Min(leftEnd, rightEnd) - halfStroke;
    }

    private static double SdRoundedBox(double px, double py, double halfWidth, double halfHeight, double radius)
    {
        double qx = Math.Abs(px) - halfWidth + radius;
        double qy = Math.Abs(py) - halfHeight + radius;
        double outside = Math.Sqrt((Math.Max(qx, 0.0) * Math.Max(qx, 0.0)) + (Math.Max(qy, 0.0) * Math.Max(qy, 0.0)));
        double inside = Math.Min(Math.Max(qx, qy), 0.0);
        return outside + inside - radius;
    }

    private static double SdSegment(double px, double py, double ax, double ay, double bx, double by)
    {
        double pax = px - ax;
        double pay = py - ay;
        double bax = bx - ax;
        double bay = by - ay;
        double denom = (bax * bax) + (bay * bay);
        double h = denom > 0.0 ? Math.Clamp(((pax * bax) + (pay * bay)) / denom, 0.0, 1.0) : 0.0;
        double dx = pax - (bax * h);
        double dy = pay - (bay * h);
        return Math.Sqrt((dx * dx) + (dy * dy));
    }

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        double t = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);
        return t * t * (3.0 - (2.0 * t));
    }

    private static double Lerp(double a, double b, double t) => a + ((b - a) * t);

    private static byte ClampToByte(double value) => (byte)Math.Clamp((int)Math.Round(value), 0, 255);
}
