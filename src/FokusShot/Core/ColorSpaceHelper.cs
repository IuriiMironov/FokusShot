using System.Globalization;

namespace FokusShot.Core;

public static class ColorSpaceHelper
{
    public static (double H, double S, double V) RgbToHsv(System.Windows.Media.Color color)
    {
        double r = color.R / 255.0;
        double g = color.G / 255.0;
        double b = color.B / 255.0;

        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;

        double h = 0.0;
        if (delta > 1e-6)
        {
            if (Math.Abs(max - r) < 1e-9)
                h = 60.0 * (((g - b) / delta) % 6.0);
            else if (Math.Abs(max - g) < 1e-9)
                h = 60.0 * ((b - r) / delta + 2.0);
            else
                h = 60.0 * ((r - g) / delta + 4.0);
        }

        if (h < 0)
            h += 360.0;
        if (h >= 360.0)
            h -= 360.0;

        double s = max <= 1e-6 ? 0.0 : delta / max;
        double v = max;
        return (h, s, v);
    }

    public static System.Windows.Media.Color HsvToRgb(double h, double s, double v, byte alpha = 255)
    {
        double hue = h % 360.0;
        if (hue < 0)
            hue += 360.0;

        double sat = Math.Clamp(s, 0.0, 1.0);
        double val = Math.Clamp(v, 0.0, 1.0);

        double c = val * sat;
        double x = c * (1.0 - Math.Abs((hue / 60.0) % 2.0 - 1.0));
        double m = val - c;

        double rPrime, gPrime, bPrime;
        if (hue < 60.0)
            (rPrime, gPrime, bPrime) = (c, x, 0.0);
        else if (hue < 120.0)
            (rPrime, gPrime, bPrime) = (x, c, 0.0);
        else if (hue < 180.0)
            (rPrime, gPrime, bPrime) = (0.0, c, x);
        else if (hue < 240.0)
            (rPrime, gPrime, bPrime) = (0.0, x, c);
        else if (hue < 300.0)
            (rPrime, gPrime, bPrime) = (x, 0.0, c);
        else
            (rPrime, gPrime, bPrime) = (c, 0.0, x);

        byte r = (byte)Math.Clamp((int)Math.Round((rPrime + m) * 255.0), 0, 255);
        byte g = (byte)Math.Clamp((int)Math.Round((gPrime + m) * 255.0), 0, 255);
        byte b = (byte)Math.Clamp((int)Math.Round((bPrime + m) * 255.0), 0, 255);

        return System.Windows.Media.Color.FromArgb(alpha, r, g, b);
    }

    public static string FormatRgbHex(System.Windows.Media.Color c) =>
        $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static string FormatArgbHex(System.Windows.Media.Color c) =>
        $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    public static string FormatDisplayHex(System.Windows.Media.Color c) =>
        c.A == 255 ? FormatRgbHex(c) : FormatArgbHex(c);

    public static int AlphaToPercent(byte alpha) =>
        (int)Math.Round(alpha * 100.0 / 255.0);

    public static byte PercentToAlpha(int percent) =>
        (byte)Math.Clamp((int)Math.Round(Math.Clamp(percent, 0, 100) * 255.0 / 100.0), 0, 255);

    public static bool TryParseHex(string? input, out System.Windows.Media.Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(input))
            return false;

        string hex = input.Trim();
        if (hex.StartsWith('#'))
            hex = hex[1..];

        if (hex.Length == 3)
        {
            if (!TryParseNibble(hex[0], out byte rN) ||
                !TryParseNibble(hex[1], out byte gN) ||
                !TryParseNibble(hex[2], out byte bN))
                return false;

            color = System.Windows.Media.Color.FromArgb(255, (byte)(rN * 17), (byte)(gN * 17), (byte)(bN * 17));
            return true;
        }

        if (hex.Length == 6)
        {
            if (!byte.TryParse(hex.AsSpan(0, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte r) ||
                !byte.TryParse(hex.AsSpan(2, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte g) ||
                !byte.TryParse(hex.AsSpan(4, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte b))
                return false;

            color = System.Windows.Media.Color.FromArgb(255, r, g, b);
            return true;
        }

        if (hex.Length == 8)
        {
            if (!byte.TryParse(hex.AsSpan(0, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte a) ||
                !byte.TryParse(hex.AsSpan(2, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte r) ||
                !byte.TryParse(hex.AsSpan(4, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte g) ||
                !byte.TryParse(hex.AsSpan(6, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte b))
                return false;

            color = System.Windows.Media.Color.FromArgb(a, r, g, b);
            return true;
        }

        return false;
    }

    private static bool TryParseNibble(char ch, out byte value)
    {
        value = 0;
        if (ch is >= '0' and <= '9')
        {
            value = (byte)(ch - '0');
            return true;
        }
        if (ch is >= 'a' and <= 'f')
        {
            value = (byte)(10 + ch - 'a');
            return true;
        }
        if (ch is >= 'A' and <= 'F')
        {
            value = (byte)(10 + ch - 'A');
            return true;
        }
        return false;
    }
}
