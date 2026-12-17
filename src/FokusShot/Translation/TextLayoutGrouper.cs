using System.Text;
using System.Text.RegularExpressions;
using System.Windows;

namespace FokusShot.Translation;

public static partial class TextLayoutGrouper
{
    private sealed class WorkingBlock
    {
        public List<OcrLineBox> Lines { get; } = new();
        public Rect Bounds { get; set; }
        public double SumHeights { get; set; }
        public double SumVerticalGaps { get; set; }
        public int VerticalGapCount { get; set; }
        public bool LastLineInMultiColumnBand { get; set; }
        public double AverageHeight => Lines.Count == 0 ? 14 : SumHeights / Lines.Count;
        public double AverageVerticalGap => VerticalGapCount == 0 ? 0.0 : SumVerticalGaps / VerticalGapCount;

        public void AddLine(OcrLineBox line, bool inMultiColumnBand = false)
        {
            if (Lines.Count == 0)
            {
                Bounds = line.BoundsPx;
            }
            else
            {
                double gap = line.BoundsPx.Top - Lines[^1].BoundsPx.Bottom;
                if (gap >= 0)
                {
                    SumVerticalGaps += gap;
                    VerticalGapCount++;
                }
                Bounds = Rect.Union(Bounds, line.BoundsPx);
            }
            Lines.Add(line);
            SumHeights += Math.Max(6.0, line.BoundsPx.Height);
            LastLineInMultiColumnBand = inMultiColumnBand;
        }

        public void ReplaceLastLine(OcrLineBox merged, bool inMultiColumnBand = false)
        {
            var prev = Lines[^1];
            Lines[^1] = merged;
            SumHeights += Math.Max(6.0, merged.BoundsPx.Height) - Math.Max(6.0, prev.BoundsPx.Height);
            Bounds = Rect.Union(Bounds, merged.BoundsPx);
            LastLineInMultiColumnBand |= inMultiColumnBand;
        }
    }

    public static List<TextBlockRegion> GroupLines(IReadOnlyList<OcrLineBox> lines) =>
        GroupLines(lines, bgraPixels: null, imageWidth: 0, imageHeight: 0, tableMode: false);

    public static List<TextBlockRegion> GroupLines(
        IReadOnlyList<OcrLineBox> lines,
        byte[]? bgraPixels,
        int imageWidth,
        int imageHeight,
        bool tableMode = false)
    {
        var rawValid = lines
            .Where(l => !string.IsNullOrWhiteSpace(l.Text) && l.BoundsPx.Width > 0 && l.BoundsPx.Height > 0)
            .ToList();

        if (rawValid.Count == 0)
            return new List<TextBlockRegion>();

        bool hasPixels = bgraPixels is not null &&
                         imageWidth > 0 &&
                         imageHeight > 0 &&
                         bgraPixels.Length >= imageWidth * imageHeight * 4;

        // Pass 1: Pre-merge fragments on the same visual row strictly left-to-right.
        // This prevents a 0.5px vertical jitter between two fragments of the same line
        // from reversing their order and spawning an overlapping orphan block inside a paragraph.
        var valid = PreMergeSameRowLines(rawValid, hasPixels ? bgraPixels : null, imageWidth, imageHeight, tableMode);

        if (tableMode)
        {
            return valid
                .OrderBy(l => l.BoundsPx.Top)
                .ThenBy(l => l.BoundsPx.Left)
                .Select(l => new TextBlockRegion
                {
                    SourceText = l.Text.Trim(),
                    BoundsPx = l.BoundsPx,
                    AverageLineHeightPx = Math.Max(6.0, l.BoundsPx.Height),
                    Lines = new List<OcrLineBox> { l }
                })
                .ToList();
        }

        bool[] isInMultiColumnBand = ComputeMultiColumnBandFlags(valid, bgraPixels, imageWidth, imageHeight, hasPixels);
        var blocks = new List<WorkingBlock>();

        for (int lineIdx = 0; lineIdx < valid.Count; lineIdx++)
        {
            var line = valid[lineIdx];
            bool lineInMultiCol = isInMultiColumnBand[lineIdx];
            WorkingBlock? bestBlock = null;
            bool mergeOnSameRow = false;
            bool insertOnLeft = false;
            double bestScore = double.MaxValue;

            foreach (var block in blocks)
            {
                var last = block.Lines[^1];
                double avgH = block.AverageHeight;
                double lineH = Math.Max(6.0, line.BoundsPx.Height);

                double ratio = Math.Max(avgH, lineH) / Math.Max(1.0, Math.Min(avgH, lineH));
                if (ratio > 1.65)
                    continue;

                // Check if on the same visual row (to the right OR to the left of the last line)
                double overlapY = Math.Min(last.BoundsPx.Bottom, line.BoundsPx.Bottom) - Math.Max(last.BoundsPx.Top, line.BoundsPx.Top);
                double minH = Math.Min(last.BoundsPx.Height, lineH);
                if (overlapY > minH * 0.55)
                {
                    bool isRight = line.BoundsPx.Left >= last.BoundsPx.Left;
                    Rect leftBox = isRight ? last.BoundsPx : line.BoundsPx;
                    Rect rightBox = isRight ? line.BoundsPx : last.BoundsPx;
                    double gapX = rightBox.Left - leftBox.Right;
                    double sameRowMaxGap = (block.LastLineInMultiColumnBand || lineInMultiCol) ? avgH * 1.25 : avgH * 1.5;
                    if (gapX >= -0.3 * avgH && gapX <= sameRowMaxGap)
                    {
                        if (hasPixels && HasVerticalSeparator(bgraPixels!, imageWidth, imageHeight, leftBox, rightBox))
                            continue;

                        double score = Math.Max(0, gapX);
                        if (score < bestScore)
                        {
                            bestScore = score;
                            bestBlock = block;
                            mergeOnSameRow = true;
                            insertOnLeft = !isRight;
                        }
                    }
                    continue;
                }

                // Never merge text labels vertically across pure numeric/symbol lines (e.g. "件数" + "50").
                if (!HasLetters(last.Text) || !HasLetters(line.Text))
                    continue;

                bool pairIsMultiCol = block.LastLineInMultiColumnBand || lineInMultiCol;
                bool isWideProseColumn = pairIsMultiCol &&
                                         last.BoundsPx.Width >= avgH * 14.0 &&
                                         line.BoundsPx.Width >= avgH * 14.0 &&
                                         Math.Abs(line.BoundsPx.Left - block.Bounds.Left) <= avgH * 1.5;

                // Check vertical stacking in the same paragraph/column.
                // Single-column prose uses 1.60x minH so 96 DPI ALL-CAPS paragraphs (whose tightened ink boxes lack descenders
                // and have gapY ~ 1.38x inkHeight) stay together, while rhythm checks below split true blank-line breaks.
                double gapY = line.BoundsPx.Top - last.BoundsPx.Bottom;
                double minAvgLineH = Math.Min(avgH, lineH);
                double maxGapY = !pairIsMultiCol
                    ? 1.60 * minAvgLineH
                    : (isWideProseColumn ? 1.25 * minAvgLineH : 0.48 * minAvgLineH);
                if (gapY < -0.35 * avgH || gapY > maxGapY)
                    continue;

                if (!pairIsMultiCol || isWideProseColumn)
                {
                    // 1. Established paragraph rhythm: if this block already has 2+ lines, split when gapY jumps by a blank line
                    //    or when the previous line clearly ended a short sentence/paragraph before an indented or slightly looser line.
                    if (block.Lines.Count >= 2 && block.VerticalGapCount >= 1)
                    {
                        double intraGap = block.AverageVerticalGap;
                        if (gapY > Math.Max(intraGap * 1.60, intraGap + 4.5))
                            continue;

                        if (last.BoundsPx.Width < block.Bounds.Width * 0.72 &&
                            EndsWithSentenceTerminal(last.Text) &&
                            (line.BoundsPx.Left > block.Bounds.Left + avgH * 0.8 || gapY > intraGap * 1.25))
                        {
                            continue;
                        }
                    }

                    // 2. Single-line heading / Copyright line above a wider or tighter paragraph below.
                    if (block.Lines.Count == 1)
                    {
                        if (last.BoundsPx.Width < line.BoundsPx.Width * 0.65 &&
                            gapY > 0.55 * minAvgLineH)
                        {
                            continue;
                        }

                        double? nextGapBelow = FindNextColumnGapBelow(valid, lineIdx);
                        if (nextGapBelow is { } nextGap &&
                            gapY > Math.Max(nextGap * 1.55, nextGap + 4.5))
                        {
                            continue;
                        }
                    }
                }
                else if (block.Lines.Count == 1 &&
                         last.BoundsPx.Width < line.BoundsPx.Width * 0.65 &&
                         gapY > 0.55 * minAvgLineH)
                {
                    continue;
                }

                double overlapX = Math.Min(block.Bounds.Right, line.BoundsPx.Right) - Math.Max(block.Bounds.Left, line.BoundsPx.Left);
                bool leftAligned = Math.Abs(line.BoundsPx.Left - block.Bounds.Left) <= Math.Max(avgH * 2.5, 40.0);
                double horizontalGapRight = line.BoundsPx.Left - block.Bounds.Right;
                double horizontalGapLeft = block.Bounds.Left - line.BoundsPx.Right;

                if (horizontalGapRight > avgH * 1.8 || horizontalGapLeft > avgH * 1.8)
                    continue;

                if (overlapX <= 0 && !leftAligned)
                    continue;

                if (hasPixels && HasHorizontalSeparator(bgraPixels!, imageWidth, imageHeight, last.BoundsPx, line.BoundsPx))
                    continue;

                double distScore = Math.Abs(gapY) + Math.Abs(line.BoundsPx.Left - block.Bounds.Left) * 0.15;
                if (distScore < bestScore)
                {
                    bestScore = distScore;
                    bestBlock = block;
                    mergeOnSameRow = false;
                    insertOnLeft = false;
                }
            }

            if (bestBlock is null)
            {
                var nb = new WorkingBlock();
                nb.AddLine(line, lineInMultiCol);
                blocks.Add(nb);
            }
            else if (mergeOnSameRow)
            {
                var last = bestBlock.Lines[^1];
                string mergedText = insertOnLeft
                    ? JoinInlineTexts(line.Text.Trim(), last.Text.Trim())
                    : JoinInlineTexts(last.Text.Trim(), line.Text.Trim());
                var mergedRect = Rect.Union(last.BoundsPx, line.BoundsPx);
                bestBlock.ReplaceLastLine(new OcrLineBox(mergedText, mergedRect), lineInMultiCol);
            }
            else
            {
                bestBlock.AddLine(line, lineInMultiCol);
            }
        }

        return blocks
            .OrderBy(b => b.Bounds.Top)
            .ThenBy(b => b.Bounds.Left)
            .Select(b => new TextBlockRegion
            {
                SourceText = JoinLinesForTranslation(b.Lines),
                BoundsPx = b.Bounds,
                AverageLineHeightPx = b.AverageHeight,
                Lines = b.Lines
            })
            .ToList();
    }

    private static double? FindNextColumnGapBelow(IReadOnlyList<OcrLineBox> lines, int currentIndex)
    {
        var current = lines[currentIndex];
        double curH = Math.Max(6.0, current.BoundsPx.Height);

        for (int k = currentIndex + 1; k < lines.Count; k++)
        {
            var candidate = lines[k];
            if (candidate.BoundsPx.Top <= current.BoundsPx.Bottom - 0.35 * curH)
                continue;

            double overlapX = Math.Min(current.BoundsPx.Right, candidate.BoundsPx.Right) -
                              Math.Max(current.BoundsPx.Left, candidate.BoundsPx.Left);
            bool leftAligned = Math.Abs(candidate.BoundsPx.Left - current.BoundsPx.Left) <= Math.Max(curH * 2.5, 40.0);
            if (overlapX <= 0 && !leftAligned)
                continue;

            double gap = candidate.BoundsPx.Top - current.BoundsPx.Bottom;
            double candH = Math.Max(6.0, candidate.BoundsPx.Height);
            if (gap >= 0 && gap <= 1.60 * Math.Min(curH, candH))
                return gap;

            break;
        }

        return null;
    }

    private static bool[] ComputeMultiColumnBandFlags(
        IReadOnlyList<OcrLineBox> valid,
        byte[]? bgraPixels,
        int imageWidth,
        int imageHeight,
        bool hasPixels)
    {
        var flags = new bool[valid.Count];
        if (valid.Count < 2)
            return flags;

        var rows = new List<List<int>>();
        foreach (int idx in Enumerable.Range(0, valid.Count))
        {
            var line = valid[idx];
            List<int>? matchedRow = null;
            foreach (var row in rows)
            {
                var anchor = valid[row[0]];
                double overlapY = Math.Min(anchor.BoundsPx.Bottom, line.BoundsPx.Bottom) - Math.Max(anchor.BoundsPx.Top, line.BoundsPx.Top);
                double minH = Math.Max(1.0, Math.Min(anchor.BoundsPx.Height, line.BoundsPx.Height));
                if (overlapY > minH * 0.50)
                {
                    matchedRow = row;
                    break;
                }
            }

            if (matchedRow is null)
                rows.Add(new List<int> { idx });
            else
                matchedRow.Add(idx);
        }

        foreach (var row in rows)
        {
            if (row.Count > 1)
                row.Sort((a, b) => valid[a].BoundsPx.Left.CompareTo(valid[b].BoundsPx.Left));
        }

        var rowBounds = new Rect[rows.Count];
        var rowAvgH = new double[rows.Count];
        for (int r = 0; r < rows.Count; r++)
        {
            Rect union = valid[rows[r][0]].BoundsPx;
            double sumH = 0;
            foreach (int idx in rows[r])
            {
                union = Rect.Union(union, valid[idx].BoundsPx);
                sumH += Math.Max(6.0, valid[idx].BoundsPx.Height);
            }
            rowBounds[r] = union;
            rowAvgH[r] = sumH / rows[r].Count;
        }

        var rowIsMultiCol = new bool[rows.Count];
        for (int r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            if (row.Count < 2)
                continue;

            bool hasSep = false;
            if (hasPixels)
            {
                for (int k = 0; k < row.Count - 1; k++)
                {
                    if (HasVerticalSeparator(bgraPixels!, imageWidth, imageHeight, valid[row[k]].BoundsPx, valid[row[k + 1]].BoundsPx))
                    {
                        hasSep = true;
                        break;
                    }
                }
            }

            if (hasSep)
            {
                rowIsMultiCol[r] = true;
                continue;
            }

            bool hasAlignedOrAdjacentPeer = false;
            for (int r2 = 0; r2 < rows.Count && !hasAlignedOrAdjacentPeer; r2++)
            {
                if (r2 == r || rows[r2].Count < 2)
                    continue;

                double verticalGap = rowBounds[r2].Top >= rowBounds[r].Top
                    ? rowBounds[r2].Top - rowBounds[r].Bottom
                    : rowBounds[r].Top - rowBounds[r2].Bottom;
                double maxAdj = Math.Max(36.0, Math.Max(rowAvgH[r], rowAvgH[r2]) * 3.0);
                if (verticalGap <= maxAdj)
                {
                    hasAlignedOrAdjacentPeer = true;
                    break;
                }

                for (int k = 1; k < row.Count && !hasAlignedOrAdjacentPeer; k++)
                {
                    var b = valid[row[k]].BoundsPx;
                    for (int m = 1; m < rows[r2].Count; m++)
                    {
                        var other = valid[rows[r2][m]].BoundsPx;
                        double avgH = (b.Height + other.Height) * 0.5;
                        if (Math.Abs(b.Left - other.Left) <= Math.Max(8.0, avgH * 0.75))
                        {
                            hasAlignedOrAdjacentPeer = true;
                            break;
                        }
                    }
                }
            }

            rowIsMultiCol[r] = hasAlignedOrAdjacentPeer;
        }

        for (int r = 0; r < rows.Count; r++)
        {
            if (!rowIsMultiCol[r])
                continue;

            foreach (int idx in rows[r])
                flags[idx] = true;
        }

        return flags;
    }

    private static List<OcrLineBox> PreMergeSameRowLines(
        List<OcrLineBox> rawLines,
        byte[]? bgraPixels,
        int imageWidth,
        int imageHeight,
        bool tableMode)
    {
        var byCenterY = rawLines
            .OrderBy(l => (l.BoundsPx.Top + l.BoundsPx.Bottom) * 0.5)
            .ThenBy(l => l.BoundsPx.Left)
            .ToList();

        var visualRows = new List<List<OcrLineBox>>();
        foreach (var line in byCenterY)
        {
            List<OcrLineBox>? matchingRow = null;
            foreach (var row in visualRows)
            {
                OcrLineBox anchor = row[0];
                for (int k = 1; k < row.Count; k++)
                {
                    if (row[k].BoundsPx.Height > anchor.BoundsPx.Height)
                        anchor = row[k];
                }

                double overlapY = Math.Min(anchor.BoundsPx.Bottom, line.BoundsPx.Bottom) - Math.Max(anchor.BoundsPx.Top, line.BoundsPx.Top);
                double minH = Math.Max(1.0, Math.Min(anchor.BoundsPx.Height, line.BoundsPx.Height));
                double hRatio = Math.Max(anchor.BoundsPx.Height, line.BoundsPx.Height) / minH;
                bool verticallyNested =
                    (line.BoundsPx.Top >= anchor.BoundsPx.Top - 2.0 && line.BoundsPx.Bottom <= anchor.BoundsPx.Bottom + 2.0) ||
                    (anchor.BoundsPx.Top >= line.BoundsPx.Top - 2.0 && anchor.BoundsPx.Bottom <= line.BoundsPx.Bottom + 2.0);
                if ((overlapY > minH * 0.55 && hRatio <= 1.65) ||
                    (verticallyNested && overlapY >= minH * 0.65 && hRatio <= 2.25))
                {
                    matchingRow = row;
                    break;
                }
            }

            if (matchingRow is null)
                visualRows.Add(new List<OcrLineBox> { line });
            else
                matchingRow.Add(line);
        }

        foreach (var row in visualRows)
        {
            row.Sort((a, b) => a.BoundsPx.Left.CompareTo(b.BoundsPx.Left));
        }

        bool hasPixels = bgraPixels is not null && imageWidth > 0 && imageHeight > 0;
        var merged = new List<OcrLineBox>(rawLines.Count);

        for (int rowIdx = 0; rowIdx < visualRows.Count; rowIdx++)
        {
            var row = visualRows[rowIdx];
            var current = row[0];
            for (int i = 1; i < row.Count; i++)
            {
                var next = row[i];
                double refH = Math.Max(6.0, Math.Max(current.BoundsPx.Height, next.BoundsPx.Height));
                double gapX = next.BoundsPx.Left - current.BoundsPx.Right;

                double maxInlineGap;
                if (tableMode)
                {
                    maxInlineGap = refH * 0.85;
                }
                else if (IsColumnAlignedStart(next, current, visualRows, rowIdx, refH))
                {
                    maxInlineGap = EndsWithCommaOrSemicolon(current.Text) && StartsWithLowercaseLetter(next.Text)
                        ? refH * 2.2
                        : refH * 1.25;
                }
                else if (!HasLetters(current.Text) || !HasLetters(next.Text))
                {
                    maxInlineGap = refH * 1.4;
                }
                else if (LooksLikeInlineProseContinuation(current, next, refH))
                {
                    maxInlineGap = refH * 2.5;
                }
                else
                {
                    maxInlineGap = refH * 1.5;
                }

                bool canMerge = gapX >= -0.3 * refH &&
                                gapX <= maxInlineGap &&
                                !(hasPixels && HasVerticalSeparator(bgraPixels!, imageWidth, imageHeight, current.BoundsPx, next.BoundsPx));

                if (canMerge)
                {
                    current = new OcrLineBox(
                        JoinInlineTexts(current.Text.Trim(), next.Text.Trim()),
                        Rect.Union(current.BoundsPx, next.BoundsPx));
                }
                else
                {
                    merged.Add(current);
                    current = next;
                }
            }

            merged.Add(current);
        }

        return merged
            .OrderBy(l => l.BoundsPx.Top)
            .ThenBy(l => l.BoundsPx.Left)
            .ToList();
    }

    private static bool IsColumnAlignedStart(
        OcrLineBox next,
        OcrLineBox current,
        List<List<OcrLineBox>> visualRows,
        int currentRowIdx,
        double refH)
    {
        double nextCenterY = (next.BoundsPx.Top + next.BoundsPx.Bottom) * 0.5;
        double maxVertDist = Math.Max(140.0, refH * 10.0);
        double leftTol = Math.Max(6.0, refH * 0.55);
        double minDistinctColOffset = Math.Max(12.0, refH * 1.5);

        for (int r = 0; r < visualRows.Count; r++)
        {
            if (r == currentRowIdx)
                continue;

            foreach (var b in visualRows[r])
            {
                double bCenterY = (b.BoundsPx.Top + b.BoundsPx.Bottom) * 0.5;
                if (Math.Abs(bCenterY - nextCenterY) > maxVertDist)
                    continue;

                if (Math.Abs(b.BoundsPx.Left - next.BoundsPx.Left) <= leftTol &&
                    Math.Abs(b.BoundsPx.Left - current.BoundsPx.Left) > minDistinctColOffset)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool LooksLikeInlineProseContinuation(OcrLineBox current, OcrLineBox next, double refH)
    {
        if (EndsWithSentenceTerminal(current.Text))
            return false;

        if (EndsWithCommaOrConnector(current.Text))
            return true;

        if (StartsWithLowercaseLetter(next.Text))
            return true;

        if (IsAllCapsContinuation(current.Text, next.Text))
            return true;

        if (IsCjkOrHangulContinuation(current.Text, next.Text) && current.BoundsPx.Width >= refH * 4.0)
            return true;

        return current.BoundsPx.Width >= refH * 8.0;
    }

    private static bool EndsWithSentenceTerminal(string text)
    {
        string trimmed = text.TrimEnd();
        if (trimmed.Length == 0)
            return false;

        return trimmed[^1] is '.' or '!' or '?' or '。' or '！' or '？';
    }

    private static bool EndsWithCommaOrSemicolon(string text)
    {
        string trimmed = text.TrimEnd();
        if (trimmed.Length == 0)
            return false;

        return trimmed[^1] is ',' or ';' or '，' or '；';
    }

    private static bool EndsWithCommaOrConnector(string text)
    {
        string trimmed = text.TrimEnd();
        if (trimmed.Length == 0)
            return false;

        return trimmed[^1] is ',' or ';' or ':' or '-' or '—' or '/' or '，' or '、' or '：' or '；';
    }

    private static bool StartsWithLowercaseLetter(string text)
    {
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (Rune.IsLetter(rune))
                return Rune.IsLower(rune);
        }
        return false;
    }

    private static bool IsAllCapsContinuation(string left, string right)
    {
        static bool IsUpperWordRun(string s)
        {
            int upper = 0;
            foreach (Rune rune in s.EnumerateRunes())
            {
                if (!Rune.IsLetter(rune))
                    continue;
                if (Rune.IsLower(rune))
                    return false;
                if (Rune.IsUpper(rune))
                    upper++;
            }
            return upper >= 2;
        }

        return IsUpperWordRun(left) && IsUpperWordRun(right);
    }

    private static bool IsCjkOrHangulContinuation(string left, string right)
    {
        string tl = left.TrimEnd();
        string tr = right.TrimStart();
        if (tl.Length == 0 || tr.Length == 0)
            return false;

        return (IsCjkOrCjkPunct(tl[^1]) || IsHangulChar(tl[^1])) &&
               (IsCjkChar(tr[0]) || IsHangulChar(tr[0]));
    }

    internal static bool HasHorizontalSeparator(
        byte[] bgraPixels,
        int width,
        int height,
        Rect upper,
        Rect lower)
    {
        // Local check on the narrow boundary strip between upper and lower boxes:
        // handles slight scan tilt over a single cell width while zero-gap continuous run prevents text false positives.
        const int pad = 3;
        int yStart = Math.Clamp((int)Math.Floor(Math.Min(upper.Bottom, lower.Top)) - pad, 0, height - 1);
        int yEnd = Math.Clamp((int)Math.Ceiling(Math.Max(upper.Bottom, lower.Top)) + pad, 0, height - 1);
        if (yEnd < yStart)
            return false;

        int xStart = Math.Clamp((int)Math.Floor(Math.Min(upper.Left, lower.Left)), 0, width - 1);
        int xEnd = Math.Clamp((int)Math.Ceiling(Math.Max(upper.Right, lower.Right)), 0, width - 1);
        int span = xEnd - xStart + 1;
        if (span < 18)
            return false;

        double bgLum = EstimateRegionBackgroundLuminance(bgraPixels, width, xStart, xEnd, yStart, yEnd);
        int step = span > 180 ? 2 : 1;

        for (int y = yStart; y <= yEnd; y++)
        {
            int samples = 0;
            int linePixels = 0;
            int maxRun = 0;
            int curRun = 0;

            for (int x = xStart; x <= xEnd; x += step)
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

            if (samples >= 12 &&
                (double)linePixels / samples >= 0.78 &&
                (double)maxRun / samples >= 0.72)
            {
                return true;
            }
        }

        return false;
    }

    internal static bool HasVerticalSeparator(
        byte[] bgraPixels,
        int width,
        int height,
        Rect leftRect,
        Rect rightRect)
    {
        // Only scan the actual gap between left and right boxes (±1px), and extend vertically ±6px above and below
        // the text line so capital letter stems (which stop within glyph height) never trigger false splits.
        int xStart = Math.Clamp((int)Math.Floor(Math.Min(leftRect.Right, rightRect.Left)) - 1, 0, width - 1);
        int xEnd = Math.Clamp((int)Math.Ceiling(Math.Max(leftRect.Right, rightRect.Left)) + 1, 0, width - 1);
        if (xEnd < xStart)
            return false;

        int yStart = Math.Clamp((int)Math.Floor(Math.Min(leftRect.Top, rightRect.Top)) - 6, 0, height - 1);
        int yEnd = Math.Clamp((int)Math.Ceiling(Math.Max(leftRect.Bottom, rightRect.Bottom)) + 6, 0, height - 1);
        int span = yEnd - yStart + 1;
        if (span < 22)
            return false;

        double bgLum = EstimateRegionBackgroundLuminance(bgraPixels, width, xStart, xEnd, yStart, yEnd);

        for (int x = xStart; x <= xEnd; x++)
        {
            int samples = 0;
            int linePixels = 0;
            int maxRun = 0;
            int curRun = 0;

            for (int y = yStart; y <= yEnd; y++)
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

            if (samples >= 12 &&
                (double)linePixels / samples >= 0.78 &&
                (double)maxRun / samples >= 0.72)
            {
                return true;
            }
        }

        return false;
    }

    private static double EstimateRegionBackgroundLuminance(
        byte[] bgraPixels,
        int width,
        int xStart,
        int xEnd,
        int yStart,
        int yEnd)
    {
        var samples = new List<double>(48);
        int sx = Math.Max(1, (xEnd - xStart) / 12);
        int sy = Math.Max(1, (yEnd - yStart) / 4);
        for (int y = yStart; y <= yEnd; y += sy)
        {
            for (int x = xStart; x <= xEnd; x += sx)
            {
                samples.Add(GetPixelLuminance(bgraPixels, width, x, y));
            }
        }

        if (samples.Count == 0)
            return 255.0;

        samples.Sort();
        return samples[samples.Count / 2];
    }

    private static double GetPixelLuminance(byte[] bgraPixels, int width, int x, int y)
    {
        int idx = (y * width + x) * 4;
        return 0.114 * bgraPixels[idx] + 0.587 * bgraPixels[idx + 1] + 0.299 * bgraPixels[idx + 2];
    }

    private static bool HasLetters(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        foreach (Rune rune in text.EnumerateRunes())
        {
            if (Rune.IsLetter(rune))
                return true;
        }
        return false;
    }

    private static string JoinInlineTexts(string left, string right)
    {
        if (string.IsNullOrEmpty(left)) return right;
        if (string.IsNullOrEmpty(right)) return left;
        return (IsCjkOrCjkPunct(left[^1]) && IsCjkOrCjkPunct(right[0])) ? left + right : $"{left} {right}";
    }

    private static string JoinLinesForTranslation(IReadOnlyList<OcrLineBox> lines)
    {
        if (lines.Count == 0) return string.Empty;
        if (lines.Count == 1) return lines[0].Text.Trim();

        var sb = new StringBuilder();
        for (int i = 0; i < lines.Count; i++)
        {
            string part = lines[i].Text.Trim();
            if (i == 0)
            {
                sb.Append(part);
                continue;
            }

            if (LooksLikeListItem(part))
            {
                sb.Append('\n').Append(part);
            }
            else if (sb.Length >= 2 && part.Length > 0 && sb[^1] == '-' && char.IsLetter(sb[^2]) && char.IsLetter(part[0]))
            {
                sb.Length -= 1;
                sb.Append(part);
            }
            else if (sb.Length > 0 && part.Length > 0 && IsCjkOrCjkPunct(sb[^1]) && IsCjkOrCjkPunct(part[0]))
            {
                sb.Append(part);
            }
            else
            {
                sb.Append(' ').Append(part);
            }
        }

        return sb.ToString();
    }

    private static bool IsCjkChar(char ch) =>
        ch is (>= '\u4E00' and <= '\u9FFF')
            or (>= '\u3400' and <= '\u4DBF')
            or (>= '\u3040' and <= '\u309F')
            or (>= '\u30A0' and <= '\u30FF');

    private static bool IsCjkOrCjkPunct(char ch) =>
        IsCjkChar(ch)
        || ch is (>= '\u3000' and <= '\u303F')
              or (>= '\uFF01' and <= '\uFF60');

    private static bool IsHangulChar(char ch) =>
        ch is (>= '\uAC00' and <= '\uD7AF')
            or (>= '\u1100' and <= '\u11FF')
            or (>= '\u3130' and <= '\u318F');

    private static bool LooksLikeListItem(string text)
    {
        if (text.StartsWith("•", StringComparison.Ordinal) ||
            text.StartsWith("- ", StringComparison.Ordinal) ||
            text.StartsWith("— ", StringComparison.Ordinal) ||
            text.StartsWith("* ", StringComparison.Ordinal))
        {
            return true;
        }

        return NumberedListRegex().IsMatch(text);
    }

    [GeneratedRegex(@"^\d{1,3}[\.\)]\s+\S")]
    private static partial Regex NumberedListRegex();
}
