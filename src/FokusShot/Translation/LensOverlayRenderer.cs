using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FokusShot.Translation;

public static class LensOverlayRenderer
{
    private static readonly Typeface DefaultTypeface = new(
        new System.Windows.Media.FontFamily("Segoe UI"),
        FontStyles.Normal,
        FontWeights.Normal,
        FontStretches.Normal);

    private static readonly Typeface CondensedTypeface = new(
        new System.Windows.Media.FontFamily("Arial Narrow, Segoe UI"),
        FontStyles.Normal,
        FontWeights.Normal,
        FontStretches.Condensed);

    private sealed class PreparedBlock
    {
        public required int BlockIndex { get; init; }
        public required TextBlockRegion Block { get; init; }
        public required Rect AllowedBounds { get; init; }
        public required bool IsConstrained { get; init; }
        public required bool HasBottomLimit { get; init; }
        public required SolidColorBrush FillBrush { get; init; }
        public required SolidColorBrush TextBrush { get; init; }
        public required System.Windows.Media.Pen? BorderPen { get; init; }
        public required bool IsUniform { get; init; }
        public double FontSize { get; set; }
        public Rect DrawRect { get; set; }
        public required FormattedText Formatted { get; set; }
        public required Typeface UsedTypeface { get; set; }
    }

    public static BitmapSource Render(
        BitmapSource sourceImage,
        byte[] bgraPixels,
        int width,
        int height,
        IReadOnlyList<TextBlockRegion> blocks)
    {
        if (width <= 0 || height <= 0 || blocks.Count == 0)
            return sourceImage;

        var prepared = PrepareAllBlockLayouts(blocks, DefaultTypeface, bgraPixels, width, height);
        var canvasBounds = new Rect(0, 0, width, height);

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(sourceImage, canvasBounds);

            // Layer 1: Erase all original glyphs & draw block background fills FIRST.
            // Because every background fill happens before any DrawText call, a lower row's opaque background
            // can NEVER paint over an upper row's descenders, while clamping to AllowedBounds preserves table gridlines.
            foreach (var item in prepared)
            {
                Rect clampBounds = item.IsConstrained ? item.AllowedBounds : canvasBounds;
                Rect eraseOriginal = InflateAndClamp(item.Block.BoundsPx, 1.5, 1.5, clampBounds);
                Rect fillRect = InflateAndClamp(Rect.Union(item.DrawRect, eraseOriginal), 0.0, 0.0, canvasBounds);
                if (item.IsConstrained)
                    fillRect = InflateAndClamp(fillRect, 0.0, 0.0, item.AllowedBounds);

                item.Block.RenderedBoundsPx = fillRect;
                double radius = item.IsConstrained ? 1.0 : (item.IsUniform ? 2.5 : 4.5);
                dc.DrawRoundedRectangle(item.FillBrush, item.BorderPen, fillRect, radius, radius);
            }

            // Layer 2: Draw all translated text on top of the clean background layer without per-box PushClip
            // guillotining descenders ("р, у, д, ц, щ").
            dc.PushClip(new RectangleGeometry(canvasBounds));
            foreach (var item in prepared)
            {
                double padX = item.IsConstrained ? 1.5 : 3.0;
                double padY = item.IsConstrained ? 0.5 : 2.0;
                double renderedH = GetRenderedTextHeight(item.Formatted, item.UsedTypeface, item.FontSize);
                bool topAlign = !item.IsConstrained && item.Block.Lines.Count >= 2;
                double textY = topAlign
                    ? item.DrawRect.Y + padY
                    : item.DrawRect.Y + Math.Max(0.0, (item.DrawRect.Height - renderedH) / 2.0);
                dc.DrawText(item.Formatted, new System.Windows.Point(item.DrawRect.X + padX, textY));
            }
            dc.Pop();
        }

        // Render translated text at 2x DPI for typical screenshots so fine table text stays razor-sharp when zoomed.
        double renderScale = width <= 2000 && height <= 1600 ? 2.0 : 1.0;
        int rtbW = Math.Max(1, (int)Math.Round(width * renderScale));
        int rtbH = Math.Max(1, (int)Math.Round(height * renderScale));
        double rtbDpi = 96.0 * renderScale;

        var rtb = new RenderTargetBitmap(rtbW, rtbH, rtbDpi, rtbDpi, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }

    internal static IReadOnlyList<(int BlockIndex, double FontSize, Rect DrawRect)> ComputeHarmonizedBlockLayouts(
        IReadOnlyList<TextBlockRegion> blocks,
        Typeface typeface,
        int width,
        int height,
        byte[]? bgraPixels = null)
    {
        var prepared = PrepareAllBlockLayouts(blocks, typeface, bgraPixels, width, height);
        return prepared.Select(p => (p.BlockIndex, p.FontSize, p.DrawRect)).ToList();
    }

    private static List<PreparedBlock> PrepareAllBlockLayouts(
        IReadOnlyList<TextBlockRegion> blocks,
        Typeface typeface,
        byte[]? bgraPixels,
        int width,
        int height)
    {
        var prepared = new List<PreparedBlock>(blocks.Count);
        var placedRects = new List<Rect>(blocks.Count);
        bool hasPixels = bgraPixels is not null &&
                         width > 0 &&
                         height > 0 &&
                         bgraPixels.Length >= width * height * 4;

        // Pass 1: Initial layout per block with neighbor & gridline constraints.
        for (int i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            block.RenderedBoundsPx = Rect.Empty;
            if (block.SkipOverlay || string.IsNullOrWhiteSpace(block.TranslatedText))
                continue;

            var (allowedBounds, isConstrained, hasBottomLimit) = ComputeAllowedBounds(
                blocks,
                i,
                bgraPixels,
                width,
                height,
                placedRects);

            var (avgBg, stdDev) = hasPixels
                ? SampleBlockBackground(bgraPixels!, width, height, block.BoundsPx)
                : (System.Windows.Media.Color.FromRgb(255, 255, 255), 0.0);

            double lum = 0.299 * avgBg.R + 0.587 * avgBg.G + 0.114 * avgBg.B;
            bool isLightBg = lum > 142.0;

            bool isUniform = stdDev < 34.0;
            // Use fully opaque fill for uniform backgrounds (paper, dark IDE, UI panels) so original glyphs never ghost through.
            System.Windows.Media.Color fillColor = isUniform
                ? System.Windows.Media.Color.FromArgb(255, avgBg.R, avgBg.G, avgBg.B)
                : (isLightBg
                    ? System.Windows.Media.Color.FromArgb(244, 248, 248, 250)
                    : System.Windows.Media.Color.FromArgb(244, 20, 20, 26));

            System.Windows.Media.Color textColor = isLightBg
                ? System.Windows.Media.Color.FromRgb(18, 18, 22)
                : System.Windows.Media.Color.FromRgb(248, 248, 250);

            var fillBrush = new SolidColorBrush(fillColor);
            fillBrush.Freeze();
            var textBrush = new SolidColorBrush(textColor);
            textBrush.Freeze();

            System.Windows.Media.Pen? borderPen = null;
            if (!isUniform && !isConstrained)
            {
                var borderColor = isLightBg
                    ? System.Windows.Media.Color.FromArgb(65, 0, 0, 0)
                    : System.Windows.Media.Color.FromArgb(65, 255, 255, 255);
                var bBrush = new SolidColorBrush(borderColor);
                bBrush.Freeze();
                borderPen = new System.Windows.Media.Pen(bBrush, 1.0);
                borderPen.Freeze();
            }

            var (fontSize, drawRect, ft, usedTypeface) = ComputeBlockLayoutCore(
                block,
                typeface,
                textBrush,
                width,
                height,
                allowedBounds,
                isConstrained,
                hasBottomLimit);

            prepared.Add(new PreparedBlock
            {
                BlockIndex = i,
                Block = block,
                AllowedBounds = allowedBounds,
                IsConstrained = isConstrained,
                HasBottomLimit = hasBottomLimit,
                FillBrush = fillBrush,
                TextBrush = textBrush,
                BorderPen = borderPen,
                IsUniform = isUniform,
                FontSize = fontSize,
                DrawRect = drawRect,
                Formatted = ft,
                UsedTypeface = usedTypeface
            });

            placedRects.Add(drawRect);
        }

        // Pass 1.5: Harmonize peer font sizes across cells/blocks of similar original line height
        // using the lower quartile (28th percentile) so short values ("Россия", "Топвей_003Т") match headers
        // even in Таблица mode where short 1-line values outnumber long headers.
        HarmonizePeerFontSizes(prepared, typeface, width, height);

        return prepared;
    }

    private static void HarmonizePeerFontSizes(List<PreparedBlock> prepared, Typeface typeface, int imageWidth, int imageHeight)
    {
        if (prepared.Count < 4)
            return;

        var originalFonts = prepared.Select(p => p.FontSize).ToArray();
        var peerBuffer = new List<double>(prepared.Count);

        for (int k = 0; k < prepared.Count; k++)
        {
            var item = prepared[k];
            double myH = Math.Max(6.0, item.Block.AverageLineHeightPx);
            peerBuffer.Clear();
            int constrainedPeers = 0;

            for (int m = 0; m < prepared.Count; m++)
            {
                double otherH = Math.Max(6.0, prepared[m].Block.AverageLineHeightPx);
                double ratio = Math.Max(myH, otherH) / Math.Min(myH, otherH);
                if (ratio <= 1.35)
                {
                    peerBuffer.Add(originalFonts[m]);
                    if (prepared[m].IsConstrained)
                        constrainedPeers++;
                }
            }

            if (peerBuffer.Count < 4 || constrainedPeers < 2)
                continue;

            peerBuffer.Sort();
            int pIdx = (int)Math.Floor((peerBuffer.Count - 1) * 0.28);
            double refPeerFont = peerBuffer[pIdx];
            double cap = Math.Max(8.5, Math.Round(refPeerFont * 1.12 * 2.0) / 2.0);

            if (item.FontSize > cap + 0.001)
            {
                var (newFs, newRect, newFt, newTf) = ComputeBlockLayoutCore(
                    item.Block,
                    typeface,
                    item.TextBrush,
                    imageWidth,
                    imageHeight,
                    item.AllowedBounds,
                    item.IsConstrained,
                    item.HasBottomLimit,
                    maxFontCap: cap);
                item.FontSize = newFs;
                item.DrawRect = newRect;
                item.Formatted = newFt;
                item.UsedTypeface = newTf;
            }
        }
    }

    public static (double FontSize, Rect DrawRect) ComputeBlockLayout(
        TextBlockRegion block,
        Typeface typeface,
        System.Windows.Media.Brush textBrush,
        int imageWidth,
        int imageHeight)
    {
        var (fontSize, drawRect, _, _) = ComputeBlockLayoutCore(
            block,
            typeface,
            textBrush,
            imageWidth,
            imageHeight,
            new Rect(0, 0, imageWidth, imageHeight),
            isConstrained: false,
            hasBottomLimit: false);
        return (fontSize, drawRect);
    }

    public static (double FontSize, Rect DrawRect) ComputeBlockLayout(
        IReadOnlyList<TextBlockRegion> allBlocks,
        int blockIndex,
        Typeface typeface,
        System.Windows.Media.Brush textBrush,
        int imageWidth,
        int imageHeight,
        byte[]? bgraPixels = null)
    {
        var (allowedBounds, isConstrained, hasBottomLimit) = ComputeAllowedBounds(
            allBlocks,
            blockIndex,
            bgraPixels,
            imageWidth,
            imageHeight,
            placedRects: null);

        var (fontSize, drawRect, _, _) = ComputeBlockLayoutCore(
            allBlocks[blockIndex],
            typeface,
            textBrush,
            imageWidth,
            imageHeight,
            allowedBounds,
            isConstrained,
            hasBottomLimit);
        return (fontSize, drawRect);
    }

    internal static (Rect AllowedBounds, bool IsConstrained, bool HasBottomLimit) ComputeAllowedBounds(
        IReadOnlyList<TextBlockRegion> allBlocks,
        int blockIndex,
        byte[]? bgraPixels,
        int imageWidth,
        int imageHeight,
        IReadOnlyList<Rect>? placedRects = null)
    {
        var block = allBlocks[blockIndex].BoundsPx;
        double minLeft = 0.0;
        double maxRight = imageWidth;
        double minTop = 0.0;
        double maxBottom = imageHeight;

        bool hasHorizontalNeighbor = false;
        bool hasBottomNeighbor = false;
        bool hasTightVerticalNeighbor = false;
        bool hasTableBorder = false;

        // 1. Clamp horizontally against neighboring blocks on the SAME visual row (require real vertical overlap,
        //    so blocks from adjacent table rows above/below cannot steal horizontal cell width).
        for (int j = 0; j < allBlocks.Count; j++)
        {
            if (j == blockIndex)
                continue;

            var other = allBlocks[j].BoundsPx;
            if (other.Width <= 0 || other.Height <= 0)
                continue;

            double overlapY = Math.Min(block.Bottom, other.Bottom) - Math.Max(block.Top, other.Top);
            double minH = Math.Max(1.0, Math.Min(block.Height, other.Height));
            if (overlapY > minH * 0.25)
            {
                if (other.Left >= block.Left + block.Width * 0.45)
                {
                    double limitRight = Math.Max(block.Right, other.Left - 1.5);
                    if (limitRight < maxRight)
                    {
                        maxRight = limitRight;
                        hasHorizontalNeighbor = true;
                    }
                }
                else if (other.Right <= block.Left + block.Width * 0.45)
                {
                    double limitLeft = Math.Min(block.Left, other.Right + 1.5);
                    if (limitLeft > minLeft)
                        minLeft = limitLeft;
                    hasHorizontalNeighbor = true;
                }
            }
        }

        // Also avoid overlapping already-placed translated rects on the left
        if (placedRects is not null)
        {
            foreach (var placed in placedRects)
            {
                double overlapY = Math.Min(block.Bottom, placed.Bottom) - Math.Max(block.Top, placed.Top);
                double minH = Math.Max(1.0, Math.Min(block.Height, placed.Height));
                if (overlapY > minH * 0.25 && placed.Right <= block.Left + block.Width * 0.50)
                {
                    double limitLeft = Math.Min(block.Left, placed.Right + 1.0);
                    if (limitLeft > minLeft)
                        minLeft = limitLeft;
                }
            }
        }

        // 2. Clamp against visible local vertical table gridlines (zero-gap continuous run prevents false triggers on text)
        bool hasPixels = bgraPixels is not null &&
                         imageWidth > 0 &&
                         imageHeight > 0 &&
                         bgraPixels.Length >= imageWidth * imageHeight * 4;

        if (hasPixels)
        {
            double? rightLine = FindNearestVerticalGridline(
                bgraPixels!, imageWidth, imageHeight,
                startX: (int)Math.Ceiling(block.Right),
                endX: (int)Math.Floor(maxRight),
                yTop: (int)Math.Floor(block.Top),
                yBottom: (int)Math.Ceiling(block.Bottom),
                direction: +1);
            if (rightLine is { } rx)
            {
                maxRight = Math.Min(maxRight, Math.Max(block.Right, rx - 1.5));
                hasTableBorder = true;
            }

            double? leftLine = FindNearestVerticalGridline(
                bgraPixels!, imageWidth, imageHeight,
                startX: (int)Math.Floor(block.Left),
                endX: Math.Max((int)Math.Ceiling(minLeft), (int)Math.Floor(block.Left) - 28),
                yTop: (int)Math.Floor(block.Top),
                yBottom: (int)Math.Ceiling(block.Bottom),
                direction: -1);
            if (leftLine is { } lx)
            {
                minLeft = Math.Max(minLeft, Math.Min(block.Left, lx + 1.5));
                hasTableBorder = true;
            }
        }

        // 3. Clamp bottom/top against neighboring blocks within the horizontal column [minLeft, maxRight].
        //    Only treat vertical neighbors as table/cell constraints when stacked tightly without a blank line;
        //    single-column prose paragraphs separated by blank lines remain unconstrained prose while still bounded by maxBottom.
        double colLeft = Math.Max(minLeft, block.Left - 1.0);
        double colRight = Math.Min(maxRight, block.Right + 1.0);
        for (int j = 0; j < allBlocks.Count; j++)
        {
            if (j == blockIndex)
                continue;

            var other = allBlocks[j].BoundsPx;
            if (other.Width <= 0 || other.Height <= 0)
                continue;

            double overlapX = Math.Min(colRight, other.Right) - Math.Max(colLeft, other.Left);
            double minW = Math.Max(1.0, Math.Min(colRight - colLeft, other.Width));
            if (overlapX <= Math.Min(4.0, minW * 0.20))
                continue;

            double myLineH = Math.Max(6.0, allBlocks[blockIndex].AverageLineHeightPx);
            double otherLineH = Math.Max(6.0, allBlocks[j].AverageLineHeightPx);
            double tightGapLimit = Math.Max(7.0, Math.Min(myLineH, otherLineH) * 0.80);
            if (other.Top >= block.Top + block.Height * 0.45)
            {
                double verticalGap = other.Top - block.Bottom;
                double limitBottom = Math.Max(block.Bottom, other.Top - 1.0);
                if (limitBottom < maxBottom)
                {
                    maxBottom = limitBottom;
                    hasBottomNeighbor = true;
                }
                if (verticalGap <= tightGapLimit)
                    hasTightVerticalNeighbor = true;
            }
            else if (other.Bottom <= block.Top + block.Height * 0.45)
            {
                double verticalGap = block.Top - other.Bottom;
                double limitTop = Math.Min(block.Top, other.Bottom + 1.0);
                if (limitTop > minTop)
                    minTop = limitTop;
                if (verticalGap <= tightGapLimit)
                    hasTightVerticalNeighbor = true;
            }
        }

        if (placedRects is not null)
        {
            foreach (var placed in placedRects)
            {
                double overlapX = Math.Min(colRight, placed.Right) - Math.Max(colLeft, placed.Left);
                if (overlapX > 2.0 && placed.Bottom <= block.Top + block.Height * 0.50)
                {
                    double limitTop = Math.Min(block.Top, placed.Bottom + 0.5);
                    if (limitTop > minTop)
                        minTop = limitTop;
                }
            }
        }

        // 4. Clamp against local horizontal table gridlines
        if (hasPixels)
        {
            int lineCheckRight = Math.Clamp((int)Math.Ceiling(Math.Min(maxRight, Math.Max(block.Right, block.Left + 48))), 0, imageWidth - 1);
            int lineCheckLeft = Math.Clamp((int)Math.Floor(Math.Max(minLeft, block.Left)), 0, imageWidth - 1);

            double? bottomLine = FindNearestHorizontalGridline(
                bgraPixels!, imageWidth, imageHeight,
                startY: (int)Math.Ceiling(block.Bottom),
                endY: (int)Math.Floor(maxBottom),
                xLeft: lineCheckLeft,
                xRight: lineCheckRight,
                direction: +1);
            if (bottomLine is { } by)
            {
                maxBottom = Math.Min(maxBottom, Math.Max(block.Bottom, by - 1.5));
                hasTableBorder = true;
                hasBottomNeighbor = true;
            }

            double? topLine = FindNearestHorizontalGridline(
                bgraPixels!, imageWidth, imageHeight,
                startY: (int)Math.Floor(block.Top),
                endY: Math.Max((int)Math.Ceiling(minTop), (int)Math.Floor(block.Top) - 16),
                xLeft: lineCheckLeft,
                xRight: lineCheckRight,
                direction: -1);
            if (topLine is { } ty)
            {
                minTop = Math.Max(minTop, Math.Min(block.Top, ty + 1.5));
                hasTableBorder = true;
            }
        }

        minLeft = Math.Clamp(minLeft, 0, Math.Max(0, imageWidth - 1));
        minTop = Math.Clamp(minTop, 0, Math.Max(0, imageHeight - 1));
        maxRight = Math.Clamp(maxRight, minLeft + 1, imageWidth);
        maxBottom = Math.Clamp(maxBottom, minTop + 1, imageHeight);

        bool isConstrained = hasTableBorder || hasHorizontalNeighbor || hasTightVerticalNeighbor;
        return (new Rect(minLeft, minTop, maxRight - minLeft, maxBottom - minTop), isConstrained, hasBottomNeighbor);
    }

    private static (double FontSize, Rect DrawRect, FormattedText Formatted, Typeface UsedTypeface) ComputeBlockLayoutCore(
        TextBlockRegion block,
        Typeface typeface,
        System.Windows.Media.Brush textBrush,
        int imageWidth,
        int imageHeight,
        Rect allowedBounds,
        bool isConstrained,
        bool hasBottomLimit,
        double? maxFontCap = null)
    {
        if (isConstrained)
        {
            return ComputeConstrainedLayout(block, typeface, textBrush, allowedBounds, imageHeight, hasBottomLimit, maxFontCap);
        }

        const double padX = 3.0;
        const double padY = 2.0;
        const double proseLineHeightFactor = 1.15;

        double rawIdeal = block.AverageLineHeightPx * 1.12;
        if (block.Lines.Count >= 2)
        {
            double lineStep = (block.Lines[^1].BoundsPx.Top - block.Lines[0].BoundsPx.Top) / (block.Lines.Count - 1);
            if (lineStep > 0)
            {
                double pitchFont = Math.Min(lineStep * 0.70, block.AverageLineHeightPx * 1.50);
                rawIdeal = Math.Max(rawIdeal, pitchFont);
            }
        }

        double idealFont = Math.Clamp(rawIdeal, 11.0, 56.0);
        if (maxFontCap is { } cap)
            idealFont = Math.Min(idealFont, cap);

        double minComfortFont = Math.Min(idealFont, Math.Max(11.0, idealFont * 0.86));

        double boundLeft = Math.Max(0.0, allowedBounds.Left);
        double boundTop = Math.Max(0.0, allowedBounds.Top);
        double boundRight = Math.Min(imageWidth, Math.Max(boundLeft + 1.0, allowedBounds.Right));
        double boundBottom = Math.Min(imageHeight, Math.Max(boundTop + 1.0, allowedBounds.Bottom));

        double baseX = Math.Clamp(block.BoundsPx.X - 2.0, boundLeft, Math.Max(boundLeft, boundRight - 12.0));
        double baseY = Math.Clamp(block.BoundsPx.Y - 2.0, boundTop, Math.Max(boundTop, boundBottom - 12.0));
        double maxAllowedW = Math.Max(14.0, boundRight - baseX);
        double maxPossibleH = Math.Max(16.0, boundBottom - baseY);

        double baseW = Math.Min(maxAllowedW, Math.Max(22.0, block.BoundsPx.Width + 4.0));
        double singleLineNaturalH = idealFont * typeface.FontFamily.LineSpacing + padY * 2 + 1.0;
        double baseAllowance = Math.Max(6.0, idealFont * 0.50);
        double verticalAllowance = block.Lines.Count >= 2
            ? Math.Max(baseAllowance, idealFont * 1.35)
            : baseAllowance;
        double stage1MaxH = hasBottomLimit && block.Lines.Count >= 2
            ? Math.Min(maxPossibleH, Math.Max(block.BoundsPx.Height + baseAllowance, maxPossibleH - Math.Max(4.0, idealFont * 0.35)))
            : maxPossibleH;
        double baseH = Math.Min(stage1MaxH, Math.Max(Math.Max(18.0, singleLineNaturalH), block.BoundsPx.Height + verticalAllowance));

        // Stage 1: fit inside original width with font close to original
        double stepFont = idealFont;
        while (true)
        {
            double fs = Math.Max(minComfortFont, stepFont);
            double availW = Math.Max(12.0, baseW - padX * 2);
            var candidate = CreateFormattedText(block.TranslatedText, typeface, fs, textBrush, availW, proseLineHeightFactor);
            if (FitsWithoutOverflow(candidate, typeface, fs, availW, baseH - padY * 2))
            {
                double boxH = Math.Min(maxPossibleH, Math.Max(block.BoundsPx.Height + 4.0, GetRenderedTextHeight(candidate, typeface, fs) + padY * 2));
                return (fs, new Rect(baseX, baseY, baseW, boxH), candidate, typeface);
            }

            if (fs <= minComfortFont + 0.001)
                break;
            stepFont -= 0.5;
        }

        // Stage 2: expand width within allowed horizontal bounds before shrinking font below comfort threshold
        var wordProbe = CreateFormattedText(block.TranslatedText, typeface, minComfortFont, textBrush, 10000.0, proseLineHeightFactor);
        double longestWordW = wordProbe.MinWidth + padX * 2 + 2.0;
        double maxSpanW = Math.Max(14.0, boundRight - boundLeft);
        double targetExpandedW = Math.Min(maxSpanW, Math.Max(Math.Max(baseW * 1.35, baseW + idealFont * 3.0), longestWordW));
        double expandedX = baseX + targetExpandedW > boundRight
            ? Math.Max(boundLeft, boundRight - targetExpandedW)
            : baseX;
        double expandedW = Math.Min(boundRight - expandedX, Math.Max(baseW, targetExpandedW));

        stepFont = idealFont;
        while (true)
        {
            double fs = Math.Max(minComfortFont, stepFont);
            double availW = Math.Max(12.0, expandedW - padX * 2);
            var candidate = CreateFormattedText(block.TranslatedText, typeface, fs, textBrush, availW, proseLineHeightFactor);
            if (FitsWithoutOverflow(candidate, typeface, fs, availW, baseH - padY * 2))
            {
                double boxH = Math.Min(maxPossibleH, Math.Max(block.BoundsPx.Height + 4.0, GetRenderedTextHeight(candidate, typeface, fs) + padY * 2));
                return (fs, new Rect(expandedX, baseY, expandedW, boxH), candidate, typeface);
            }

            if (fs <= minComfortFont + 0.001)
                break;
            stepFont -= 0.5;
        }

        // Stage 3: allow vertical expansion up to allowedBounds.Bottom at comfort font, shrinking only if hitting neighbor/edge
        double expandedAvailW = Math.Max(12.0, expandedW - padX * 2);
        var comfortFt = CreateFormattedText(block.TranslatedText, typeface, minComfortFont, textBrush, expandedAvailW, proseLineHeightFactor);
        double comfortRenderedH = GetRenderedTextHeight(comfortFt, typeface, minComfortFont);
        double expandedH = Math.Min(maxPossibleH, Math.Max(block.BoundsPx.Height + 4.0, comfortRenderedH + padY * 2));
        if (FitsWithoutOverflow(comfortFt, typeface, minComfortFont, expandedAvailW, expandedH - padY * 2))
            return (minComfortFont, new Rect(expandedX, baseY, expandedW, expandedH), comfortFt, typeface);

        double finalFont = minComfortFont;
        FormattedText finalFt = comfortFt;
        for (double fs = minComfortFont - 0.5; fs >= 7.5; fs -= 0.5)
        {
            finalFont = fs;
            finalFt = CreateFormattedText(block.TranslatedText, typeface, fs, textBrush, expandedAvailW, proseLineHeightFactor);
            if (FitsWithoutOverflow(finalFt, typeface, fs, expandedAvailW, maxPossibleH - padY * 2))
                break;
        }

        double finalH = Math.Min(maxPossibleH, Math.Max(block.BoundsPx.Height + 4.0, GetRenderedTextHeight(finalFt, typeface, finalFont) + padY * 2));
        return (finalFont, new Rect(expandedX, baseY, expandedW, finalH), finalFt, typeface);
    }

    private static (double FontSize, Rect DrawRect, FormattedText Formatted, Typeface UsedTypeface) ComputeConstrainedLayout(
        TextBlockRegion block,
        Typeface typeface,
        System.Windows.Media.Brush textBrush,
        Rect allowedBounds,
        int imageHeight,
        bool hasBottomLimit,
        double? maxFontCap = null)
    {
        const double padX = 1.5;
        const double padY = 0.5;
        const double lineHeightFactor = 1.12;

        // AverageLineHeightPx reflects tight ink height, so 0.88x matches original visual text size cleanly.
        double idealFont = Math.Clamp(block.AverageLineHeightPx * 0.88, 8.0, 44.0);
        if (maxFontCap is { } cap)
            idealFont = Math.Min(idealFont, cap);

        double minPreferredFont = Math.Min(idealFont, Math.Max(8.0, idealFont * 0.80));
        const double minRegularFont = 7.5;
        const double minCondensedFont = 4.5;

        double baseX = Math.Clamp(block.BoundsPx.X - 1.0, allowedBounds.Left, Math.Max(allowedBounds.Left, allowedBounds.Right - 8.0));
        double baseY = Math.Clamp(block.BoundsPx.Y - 1.0, allowedBounds.Top, Math.Max(allowedBounds.Top, allowedBounds.Bottom - 8.0));

        double maxCellW = Math.Max(12.0, allowedBounds.Right - baseX);
        double maxCellH = Math.Max(10.0, allowedBounds.Bottom - baseY);

        double baseW = Math.Min(maxCellW, Math.Max(14.0, block.BoundsPx.Width + 2.0));
        double singleLineNaturalH = minPreferredFont * typeface.FontFamily.LineSpacing + padY * 2;
        double baseH = Math.Min(maxCellH, Math.Max(Math.Max(11.0, singleLineNaturalH), block.BoundsPx.Height + 2.0));

        // Stage 1: fit inside original bounds at ideal..minPreferred font
        for (double fs = idealFont; fs >= minPreferredFont - 0.001; fs -= 0.5)
        {
            double clampedFs = Math.Max(minPreferredFont, fs);
            double availW = Math.Max(8.0, baseW - padX * 2);
            var candidate = CreateFormattedText(block.TranslatedText, typeface, clampedFs, textBrush, availW, lineHeightFactor);
            double reqH = Math.Min(maxCellH, Math.Max(baseH, GetRenderedTextHeight(candidate, typeface, clampedFs) + padY * 2));
            if (FitsWithoutOverflow(candidate, typeface, clampedFs, availW, reqH - padY * 2) &&
                reqH <= Math.Min(maxCellH, Math.Max(baseH, clampedFs * typeface.FontFamily.LineSpacing + padY * 2 + 0.5)))
            {
                return (clampedFs, new Rect(baseX, baseY, baseW, reqH), candidate, typeface);
            }
        }

        // Stage 2: expand into empty space within the SAME cell (up to neighbor / table gridline)
        double cellAvailW = Math.Max(8.0, maxCellW - padX * 2);
        for (double fs = idealFont; fs >= minPreferredFont - 0.001; fs -= 0.5)
        {
            double clampedFs = Math.Max(minPreferredFont, fs);
            var candidate = CreateFormattedText(block.TranslatedText, typeface, clampedFs, textBrush, cellAvailW, lineHeightFactor);
            double singleH = Math.Min(maxCellH, Math.Max(baseH, clampedFs * typeface.FontFamily.LineSpacing + padY * 2));
            if (FitsWithoutOverflow(candidate, typeface, clampedFs, cellAvailW, singleH - padY * 2))
            {
                double tightW = Math.Clamp(Math.Max(baseW, candidate.WidthIncludingTrailingWhitespace + padX * 2 + 2.0), baseW, maxCellW);
                double tightH = Math.Clamp(Math.Max(baseH, GetRenderedTextHeight(candidate, typeface, clampedFs) + padY * 2), baseH, maxCellH);
                return (clampedFs, new Rect(baseX, baseY, tightW, tightH), candidate, typeface);
            }
        }

        // Stage 3: use full cell height with regular typeface down to minRegularFont (7.5px)
        for (double fs = idealFont; fs >= minRegularFont - 0.001; fs -= 0.5)
        {
            double clampedFs = Math.Max(minRegularFont, fs);
            var candidate = CreateFormattedText(block.TranslatedText, typeface, clampedFs, textBrush, cellAvailW, lineHeightFactor);
            if (FitsWithoutOverflow(candidate, typeface, clampedFs, cellAvailW, maxCellH - padY * 2))
            {
                double usedW = Math.Clamp(Math.Max(baseW, candidate.WidthIncludingTrailingWhitespace + padX * 2 + 2.0), baseW, maxCellW);
                double usedH = Math.Clamp(Math.Max(baseH, GetRenderedTextHeight(candidate, typeface, clampedFs) + padY * 2), baseH, maxCellH);
                return (clampedFs, new Rect(baseX, baseY, usedW, usedH), candidate, typeface);
            }
        }

        // Stage 4: tight cells (e.g. narrow 2-character CJK columns like "件数 50" -> "Количество позиций 50"):
        // switch to condensed font (Arial Narrow) and shrink down to 4.5px so ALL text + numbers fit without clipping.
        double bestFont = minCondensedFont;
        FormattedText? bestFt = null;
        double startCondensed = Math.Min(idealFont, 9.5);
        for (double fs = startCondensed; fs >= minCondensedFont - 0.001; fs -= 0.5)
        {
            double clampedFs = Math.Max(minCondensedFont, fs);
            var candidate = CreateFormattedText(block.TranslatedText, CondensedTypeface, clampedFs, textBrush, cellAvailW, lineHeightFactor: 1.05);
            bestFont = clampedFs;
            bestFt = candidate;
            if (FitsWithoutOverflow(candidate, CondensedTypeface, clampedFs, cellAvailW, maxCellH - padY * 2))
            {
                double usedW = Math.Clamp(Math.Max(baseW, candidate.WidthIncludingTrailingWhitespace + padX * 2 + 2.0), baseW, maxCellW);
                double usedH = Math.Clamp(Math.Max(baseH, GetRenderedTextHeight(candidate, CondensedTypeface, clampedFs) + padY * 2), baseH, maxCellH);
                return (clampedFs, new Rect(baseX, baseY, usedW, usedH), candidate, CondensedTypeface);
            }
        }

        // Fallback: stay strictly within cell width; never spill over a neighboring block below.
        bestFt ??= CreateFormattedText(block.TranslatedText, CondensedTypeface, minCondensedFont, textBrush, cellAvailW, lineHeightFactor: 1.05);
        double bestRenderedH = GetRenderedTextHeight(bestFt, CondensedTypeface, bestFont);
        double fallbackW = Math.Clamp(Math.Max(baseW, bestFt.WidthIncludingTrailingWhitespace + padX * 2 + 2.0), baseW, maxCellW);
        double remainingImageH = Math.Max(1.0, imageHeight - baseY);
        double maxAllowedH = hasBottomLimit
            ? maxCellH
            : Math.Min(remainingImageH, Math.Max(maxCellH, bestRenderedH + padY * 2));
        double minFallbackH = Math.Min(baseH, maxAllowedH);
        double fallbackH = Math.Clamp(Math.Max(minFallbackH, bestRenderedH + padY * 2), minFallbackH, maxAllowedH);
        return (bestFont, new Rect(baseX, baseY, fallbackW, fallbackH), bestFt, CondensedTypeface);
    }

    private static double? FindNearestVerticalGridline(
        byte[] bgraPixels,
        int width,
        int height,
        int startX,
        int endX,
        int yTop,
        int yBottom,
        int direction)
    {
        int rawSpanY = Math.Max(0, yBottom - yTop + 1);
        int ext = rawSpanY < 20 ? 3 : 0;
        int y0 = Math.Clamp(yTop - ext, 0, height - 1);
        int y1 = Math.Clamp(yBottom + ext, 0, height - 1);
        int spanY = y1 - y0 + 1;
        if (spanY < 14)
            return null;

        int xFrom = Math.Clamp(startX, 0, width - 1);
        int xTo = Math.Clamp(endX, 0, width - 1);
        if ((direction > 0 && xFrom >= xTo) || (direction < 0 && xFrom <= xTo))
            return null;

        double bgLum = EstimateMedianLuminance(bgraPixels, width, Math.Min(xFrom, xTo), Math.Max(xFrom, xTo), y0, y1);
        int maxScan = Math.Min(Math.Abs(xTo - xFrom), 320);

        for (int offset = 1; offset <= maxScan; offset++)
        {
            int x = xFrom + offset * direction;
            if (x < 0 || x >= width)
                break;

            int linePixels = 0;
            int maxRun = 0;
            int curRun = 0;
            for (int y = y0; y <= y1; y++)
            {
                double lum = GetPixelLuminance(bgraPixels, width, x, y);
                if (Math.Abs(lum - bgLum) >= 28.0)
                {
                    linePixels++;
                    curRun++;
                    if (curRun > maxRun)
                        maxRun = curRun;
                }
                else
                {
                    curRun = 0;
                }
            }

            if ((double)linePixels / spanY >= 0.80 && (double)maxRun / spanY >= 0.72)
                return x;
        }

        return null;
    }

    private static double? FindNearestHorizontalGridline(
        byte[] bgraPixels,
        int width,
        int height,
        int startY,
        int endY,
        int xLeft,
        int xRight,
        int direction)
    {
        int x0 = Math.Clamp(xLeft, 0, width - 1);
        int x1 = Math.Clamp(xRight, 0, width - 1);
        int spanX = x1 - x0 + 1;
        if (spanX < 14)
            return null;

        int yFrom = Math.Clamp(startY, 0, height - 1);
        int yTo = Math.Clamp(endY, 0, height - 1);
        if ((direction > 0 && yFrom >= yTo) || (direction < 0 && yFrom <= yTo))
            return null;

        double bgLum = EstimateMedianLuminance(bgraPixels, width, x0, x1, Math.Min(yFrom, yTo), Math.Max(yFrom, yTo));
        int maxScan = Math.Min(Math.Abs(yTo - yFrom), 160);
        int stepX = spanX > 140 ? 2 : 1;

        for (int offset = 1; offset <= maxScan; offset++)
        {
            int y = yFrom + offset * direction;
            if (y < 0 || y >= height)
                break;

            int samples = 0;
            int linePixels = 0;
            int maxRun = 0;
            int curRun = 0;
            for (int x = x0; x <= x1; x += stepX)
            {
                samples++;
                double lum = GetPixelLuminance(bgraPixels, width, x, y);
                if (Math.Abs(lum - bgLum) >= 28.0)
                {
                    linePixels++;
                    curRun++;
                    if (curRun > maxRun)
                        maxRun = curRun;
                }
                else
                {
                    curRun = 0;
                }
            }

            if (samples >= 10 &&
                (double)linePixels / samples >= 0.80 &&
                (double)maxRun / samples >= 0.72)
            {
                return y;
            }
        }

        return null;
    }

    private static double EstimateMedianLuminance(byte[] bgraPixels, int width, int x0, int x1, int y0, int y1)
    {
        var list = new List<double>(36);
        int sx = Math.Max(1, (x1 - x0) / 8);
        int sy = Math.Max(1, (y1 - y0) / 4);
        for (int y = y0; y <= y1; y += sy)
        {
            for (int x = x0; x <= x1; x += sx)
            {
                list.Add(GetPixelLuminance(bgraPixels, width, x, y));
            }
        }

        if (list.Count == 0)
            return 255.0;

        list.Sort();
        return list[list.Count / 2];
    }

    private static double GetPixelLuminance(byte[] bgraPixels, int width, int x, int y)
    {
        int idx = (y * width + x) * 4;
        return 0.114 * bgraPixels[idx] + 0.587 * bgraPixels[idx + 1] + 0.299 * bgraPixels[idx + 2];
    }

    private static bool FitsWithoutOverflow(
        FormattedText ft,
        Typeface typeface,
        double fontSize,
        double maxTextWidth,
        double maxTextHeight) =>
        ft.MinWidth <= maxTextWidth + 0.5 &&
        ft.WidthIncludingTrailingWhitespace <= maxTextWidth + 0.5 &&
        GetRenderedTextHeight(ft, typeface, fontSize) <= maxTextHeight + 0.5;

    private static double GetRenderedTextHeight(FormattedText ft, Typeface typeface, double fontSize)
    {
        // WPF places line 1's baseline at natural FontFamily.Baseline (~1.08 * fontSize for Segoe UI) regardless of
        // a tighter ft.LineHeight, so the last line's descenders reach (ft.Height - ft.LineHeight + fontSize * LineSpacing).
        double naturalLastLineSpan = (ft.LineHeight > 0 ? ft.Height - ft.LineHeight : 0.0) +
                                     fontSize * typeface.FontFamily.LineSpacing;
        double overhangSpan = ft.Height + Math.Max(0.0, ft.OverhangAfter);
        return Math.Max(naturalLastLineSpan, overhangSpan);
    }

    private static Rect InflateAndClamp(Rect rect, double inflateX, double inflateY, Rect clampBounds)
    {
        double left = Math.Max(clampBounds.Left, rect.Left - inflateX);
        double top = Math.Max(clampBounds.Top, rect.Top - inflateY);
        double right = Math.Min(clampBounds.Right, rect.Right + inflateX);
        double bottom = Math.Min(clampBounds.Bottom, rect.Bottom + inflateY);
        return new Rect(
            left,
            top,
            Math.Max(1.0, right - left),
            Math.Max(1.0, bottom - top));
    }

    private static FormattedText CreateFormattedText(
        string text,
        Typeface typeface,
        double fontSize,
        System.Windows.Media.Brush brush,
        double maxTextWidth,
        double lineHeightFactor)
    {
        return new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            System.Windows.FlowDirection.LeftToRight,
            typeface,
            fontSize,
            brush,
            1.0)
        {
            MaxTextWidth = maxTextWidth,
            LineHeight = fontSize * lineHeightFactor,
            Trimming = TextTrimming.None
        };
    }

    internal static (System.Windows.Media.Color AvgColor, double LumStdDev) SampleBlockBackground(
        byte[] bgraPixels,
        int width,
        int height,
        Rect bounds)
    {
        // Sample interior pixels (inset slightly so outer black table borders never invert a white cell to black).
        int insetX = bounds.Width >= 10 ? 2 : 0;
        int insetY = bounds.Height >= 10 ? 2 : 0;
        int x0 = Math.Clamp((int)Math.Floor(bounds.Left) + insetX, 0, width - 1);
        int y0 = Math.Clamp((int)Math.Floor(bounds.Top) + insetY, 0, height - 1);
        int x1 = Math.Clamp((int)Math.Ceiling(bounds.Right) - insetX, x0, width - 1);
        int y1 = Math.Clamp((int)Math.Ceiling(bounds.Bottom) - insetY, y0, height - 1);

        const int bucketCount = 16;
        var bucketCounts = new int[bucketCount];
        var bucketR = new long[bucketCount];
        var bucketG = new long[bucketCount];
        var bucketB = new long[bucketCount];
        var bucketLum = new double[bucketCount];
        var allLums = new List<double>(144);

        int stepX = Math.Max(1, (x1 - x0) / 16);
        int stepY = Math.Max(1, (y1 - y0) / 10);

        for (int y = y0; y <= y1; y += stepY)
        {
            for (int x = x0; x <= x1; x += stepX)
            {
                int idx = (y * width + x) * 4;
                byte b = bgraPixels[idx];
                byte g = bgraPixels[idx + 1];
                byte r = bgraPixels[idx + 2];
                double lum = 0.299 * r + 0.587 * g + 0.114 * b;
                int bucket = Math.Clamp((int)(lum / 16.0), 0, bucketCount - 1);

                bucketCounts[bucket]++;
                bucketR[bucket] += r;
                bucketG[bucket] += g;
                bucketB[bucket] += b;
                bucketLum[bucket] += lum;
                allLums.Add(lum);
            }
        }

        if (allLums.Count == 0)
            return (System.Windows.Media.Color.FromRgb(28, 28, 34), 0.0);

        // Background dominates ~75-85% of a text block's interior area; pick the mode luminance bucket (plus immediate neighbors).
        int bestBucket = 0;
        int bestCombined = -1;
        for (int b = 0; b < bucketCount; b++)
        {
            int combined = bucketCounts[b]
                + (b > 0 ? bucketCounts[b - 1] / 2 : 0)
                + (b + 1 < bucketCount ? bucketCounts[b + 1] / 2 : 0);
            if (combined > bestCombined)
            {
                bestCombined = combined;
                bestBucket = b;
            }
        }

        long sumR = 0, sumG = 0, sumB = 0;
        double sumLum = 0;
        int count = 0;
        for (int b = Math.Max(0, bestBucket - 1); b <= Math.Min(bucketCount - 1, bestBucket + 1); b++)
        {
            sumR += bucketR[b];
            sumG += bucketG[b];
            sumB += bucketB[b];
            sumLum += bucketLum[b];
            count += bucketCounts[b];
        }

        if (count == 0)
            return (System.Windows.Media.Color.FromRgb(28, 28, 34), 0.0);

        byte avgR = (byte)Math.Clamp(sumR / count, 0, 255);
        byte avgG = (byte)Math.Clamp(sumG / count, 0, 255);
        byte avgB = (byte)Math.Clamp(sumB / count, 0, 255);
        double modeLum = sumLum / count;

        // Compute background uniformity only among pixels near the dominant background (excluding text strokes).
        double variance = 0;
        int nearCount = 0;
        foreach (double lum in allLums)
        {
            double diff = lum - modeLum;
            if (Math.Abs(diff) <= 45.0)
            {
                variance += diff * diff;
                nearCount++;
            }
        }

        double bgCoverage = (double)nearCount / allLums.Count;
        double stdDev = bgCoverage >= 0.35 && nearCount > 0
            ? Math.Sqrt(variance / nearCount)
            : 50.0;

        return (System.Windows.Media.Color.FromRgb(avgR, avgG, avgB), stdDev);
    }
}
