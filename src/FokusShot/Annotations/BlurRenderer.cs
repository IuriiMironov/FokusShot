using System.Windows;
using System.Windows.Media;
using FokusShot.Core;

namespace FokusShot.Annotations;

public static class BlurRenderer
{
    public static byte[] ApplyPixelate(byte[] bgraPixels, int width, int height, int blockSize)
    {
        if (width <= 0 || height <= 0 || bgraPixels.Length < width * height * 4)
            return Array.Empty<byte>();

        int step = Math.Clamp(blockSize, 2, 64);
        var result = new byte[width * height * 4];
        int stride = width * 4;

        for (int by = 0; by < height; by += step)
        {
            int yEnd = Math.Min(height, by + step);
            for (int bx = 0; bx < width; bx += step)
            {
                int xEnd = Math.Min(width, bx + step);
                long sumB = 0, sumG = 0, sumR = 0;
                int count = 0;

                for (int y = by; y < yEnd; y++)
                {
                    int rowOffset = y * stride;
                    for (int x = bx; x < xEnd; x++)
                    {
                        int idx = rowOffset + x * 4;
                        sumB += bgraPixels[idx];
                        sumG += bgraPixels[idx + 1];
                        sumR += bgraPixels[idx + 2];
                        count++;
                    }
                }

                byte avgB = (byte)(sumB / count);
                byte avgG = (byte)(sumG / count);
                byte avgR = (byte)(sumR / count);

                for (int y = by; y < yEnd; y++)
                {
                    int rowOffset = y * stride;
                    for (int x = bx; x < xEnd; x++)
                    {
                        int idx = rowOffset + x * 4;
                        result[idx] = avgB;
                        result[idx + 1] = avgG;
                        result[idx + 2] = avgR;
                        result[idx + 3] = 255;
                    }
                }
            }
        }

        return result;
    }

    public static byte[] ApplySoftBlur(byte[] bgraPixels, int width, int height, int radius)
    {
        if (width <= 0 || height <= 0 || bgraPixels.Length < width * height * 4)
            return Array.Empty<byte>();

        int r = Math.Clamp(radius, 2, 32);
        var src = new byte[width * height * 4];
        Buffer.BlockCopy(bgraPixels, 0, src, 0, src.Length);
        var temp = new byte[src.Length];

        // 3 passes of separable box blur approximate Gaussian blur smoothly.
        for (int pass = 0; pass < 3; pass++)
        {
            BoxBlurHorizontal(src, temp, width, height, r);
            BoxBlurVertical(temp, src, width, height, r);
        }

        for (int i = 3; i < src.Length; i += 4)
        {
            src[i] = 255;
        }

        return src;
    }

    private static void BoxBlurHorizontal(byte[] src, byte[] dst, int width, int height, int radius)
    {
        int stride = width * 4;
        int window = radius * 2 + 1;

        for (int y = 0; y < height; y++)
        {
            int row = y * stride;
            int sumB = 0, sumG = 0, sumR = 0;

            for (int k = -radius; k <= radius; k++)
            {
                int sx = Math.Clamp(k, 0, width - 1);
                int idx = row + sx * 4;
                sumB += src[idx];
                sumG += src[idx + 1];
                sumR += src[idx + 2];
            }

            for (int x = 0; x < width; x++)
            {
                int outIdx = row + x * 4;
                dst[outIdx] = (byte)(sumB / window);
                dst[outIdx + 1] = (byte)(sumG / window);
                dst[outIdx + 2] = (byte)(sumR / window);
                dst[outIdx + 3] = 255;

                int addX = Math.Clamp(x + radius + 1, 0, width - 1);
                int remX = Math.Clamp(x - radius, 0, width - 1);
                int addIdx = row + addX * 4;
                int remIdx = row + remX * 4;

                sumB += src[addIdx] - src[remIdx];
                sumG += src[addIdx + 1] - src[remIdx + 1];
                sumR += src[addIdx + 2] - src[remIdx + 2];
            }
        }
    }

    private static void BoxBlurVertical(byte[] src, byte[] dst, int width, int height, int radius)
    {
        int stride = width * 4;
        int window = radius * 2 + 1;

        for (int x = 0; x < width; x++)
        {
            int colOffset = x * 4;
            int sumB = 0, sumG = 0, sumR = 0;

            for (int k = -radius; k <= radius; k++)
            {
                int sy = Math.Clamp(k, 0, height - 1);
                int idx = sy * stride + colOffset;
                sumB += src[idx];
                sumG += src[idx + 1];
                sumR += src[idx + 2];
            }

            for (int y = 0; y < height; y++)
            {
                int outIdx = y * stride + colOffset;
                dst[outIdx] = (byte)(sumB / window);
                dst[outIdx + 1] = (byte)(sumG / window);
                dst[outIdx + 2] = (byte)(sumR / window);
                dst[outIdx + 3] = 255;

                int addY = Math.Clamp(y + radius + 1, 0, height - 1);
                int remY = Math.Clamp(y - radius, 0, height - 1);
                int addIdx = addY * stride + colOffset;
                int remIdx = remY * stride + colOffset;

                sumB += src[addIdx] - src[remIdx];
                sumG += src[addIdx + 1] - src[remIdx + 1];
                sumR += src[addIdx + 2] - src[remIdx + 2];
            }
        }
    }

    public static byte[] RenderBlurRegion(byte[] bgraPixels, int width, int height, BlurStyle style, int strength) =>
        style == BlurStyle.SoftBlur
            ? ApplySoftBlur(bgraPixels, width, height, Math.Max(3, strength / 2 + 2))
            : ApplyPixelate(bgraPixels, width, height, strength);
}
