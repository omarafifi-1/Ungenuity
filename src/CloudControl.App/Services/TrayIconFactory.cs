using System.Drawing;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CloudControl.App.Services;

/// <summary>
/// Programmatically generates a valid 32x32 32-bit BGRA Windows icon for the system tray
/// and window chrome so the icon is never blank or dependent on external asset files.
/// </summary>
public static class TrayIconFactory
{
    private const int Size = 32;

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
        var frame = BitmapFrame.Create(
            stream,
            BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);
        frame.Freeze();
        return frame;
    }

    internal static byte[] BuildIconBytes()
    {
        // ICONDIR (6) + ICONDIRENTRY (16) + BITMAPINFOHEADER (40) + XOR pixels (32*32*4) + AND mask (32*4)
        const int headerSize = 6 + 16;
        const int dibHeaderSize = 40;
        const int xorSize = Size * Size * 4;
        const int andSize = (Size / 8) * Size;
        const int imageDataSize = dibHeaderSize + xorSize + andSize;

        using var ms = new MemoryStream(headerSize + imageDataSize);
        using var writer = new BinaryWriter(ms);

        // ICONDIR
        writer.Write((ushort)0); // Reserved
        writer.Write((ushort)1); // Type: 1 = Icon
        writer.Write((ushort)1); // Count

        // ICONDIRENTRY
        writer.Write((byte)Size); // Width
        writer.Write((byte)Size); // Height
        writer.Write((byte)0);    // ColorCount
        writer.Write((byte)0);    // Reserved
        writer.Write((ushort)1);  // Planes
        writer.Write((ushort)32); // BitCount
        writer.Write(imageDataSize);
        writer.Write(headerSize); // ImageOffset

        // BITMAPINFOHEADER
        writer.Write(dibHeaderSize);
        writer.Write(Size);
        writer.Write(Size * 2); // Height doubled for XOR + AND masks in ICO format
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(0); // BI_RGB
        writer.Write(xorSize + andSize);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);

        // Render bottom-up 32x32 BGRA pixels
        const double center = 15.5;
        for (int row = Size - 1; row >= 0; row--)
        {
            for (int col = 0; col < Size; col++)
            {
                (byte b, byte g, byte r, byte a) = SamplePixel(col, row, center);
                writer.Write(b);
                writer.Write(g);
                writer.Write(r);
                writer.Write(a);
            }
        }

        // AND mask (all 0s since alpha channel handles transparency)
        writer.Write(new byte[andSize]);
        writer.Flush();
        return ms.ToArray();
    }

    private static (byte B, byte G, byte R, byte A) SamplePixel(int x, int y, double center)
    {
        double dx = x - center;
        double dy = y - center;
        double dist = Math.Sqrt((dx * dx) + (dy * dy));

        // Outer circular dark slate badge
        if (dist > 15.0)
        {
            return (0, 0, 0, 0);
        }

        byte bgAlpha = dist > 14.0 ? (byte)180 : (byte)255;

        // Subtle crimson/coral accent ring near edge
        if (dist is >= 12.8 and <= 14.4)
        {
            return (68, 56, 239, bgAlpha); // #EF3844 accent
        }

        // Headset headband arc (upper semicircle)
        double arcDx = x - center;
        double arcDy = y - 15.0;
        double arcDist = Math.Sqrt((arcDx * arcDx) + (arcDy * arcDy));
        bool inHeadband = y <= 16 && arcDist is >= 7.2 and <= 10.2;

        // Left & right earcups
        bool inLeftCup = x is >= 6 and <= 10 && y is >= 14 and <= 22;
        bool inRightCup = x is >= 21 and <= 25 && y is >= 14 and <= 22;

        // Center sound wave bar accent
        bool inAccentBar = (x is >= 14 and <= 17 && y is >= 16 and <= 20) ||
                           (x is >= 12 and <= 13 && y is >= 17 and <= 19) ||
                           (x is >= 18 and <= 19 && y is >= 17 and <= 19);

        if (inHeadband || inLeftCup || inRightCup)
        {
            return (248, 245, 240, 255); // Crisp off-white headset silhouette
        }

        if (inAccentBar)
        {
            return (92, 82, 245, 255); // Accent wave pulse
        }

        // Dark charcoal background inside badge
        return (34, 28, 24, bgAlpha);
    }
}
