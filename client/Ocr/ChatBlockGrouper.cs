using System.Text;
using DeadlyTrickTranslator.Capture;

namespace DeadlyTrickTranslator.Ocr;

internal enum ChatBlockKind
{
    Nickname,
    Message
}

internal sealed record OcrDetectedLine(string Text, NormalizedRect Bounds);

internal sealed record ChatTextBlock(string Text, NormalizedRect Bounds, ChatBlockKind Kind);

internal static class ChatBlockGrouper
{
    private const double MinLineHeight = 0.012;
    private const double MaxLineHeight = 0.045;
    private const double MaxIntraBubbleGap = 0.0075;
    private const double MaxIntraBubbleDeltaTop = 0.0285;
    private const double MaxIntraBubbleDeltaLeft = 0.008;
    private const double MinNicknameToMessageDeltaTop = 0.024;
    private const double MaxNicknameToMessageDeltaTop = 0.0348;
    private const double MinNicknameToMessageGap = 0.006;
    private const double MaxNicknameWidth = 0.14;

    public static ChatTextBlock[] Group(IReadOnlyList<OcrDetectedLine> rawLines, NormalizedRect viewportRoi, int maxCharacters,
        bool detectNicknames = true)
    {
        if (rawLines.Count == 0)
            return [];

        double minColumnX = viewportRoi.X >= 0.05 ? viewportRoi.X + 0.002 : viewportRoi.X + 0.060;
        double maxColumnX = viewportRoi.X >= 0.05 ? viewportRoi.X + 0.045 : viewportRoi.X + 0.115;

        var candidates = new List<OcrDetectedLine>(rawLines.Count);
        foreach (var line in rawLines)
        {
            var text = line.Text.Trim();
            if (text.Length == 0)
                continue;

            var viewportBounds = new NormalizedRect(
                viewportRoi.X + line.Bounds.X * viewportRoi.Width,
                viewportRoi.Y + line.Bounds.Y * viewportRoi.Height,
                line.Bounds.Width * viewportRoi.Width,
                line.Bounds.Height * viewportRoi.Height);

            if (viewportBounds.Height is < MinLineHeight or > MaxLineHeight)
                continue;
            if (viewportBounds.X < minColumnX || viewportBounds.X > maxColumnX)
                continue;

            candidates.Add(new OcrDetectedLine(text, viewportBounds));
        }

        if (candidates.Count == 0)
            return [];

        candidates.Sort((a, b) =>
        {
            int y = a.Bounds.Y.CompareTo(b.Bounds.Y);
            return y != 0 ? y : a.Bounds.X.CompareTo(b.Bounds.X);
        });

        var merged = new List<MergedBlock>(candidates.Count);
        foreach (var line in candidates)
        {
            if (merged.Count > 0 && CanMergeIntoBubble(merged[^1], line, maxCharacters))
            {
                merged[^1] = merged[^1].Merge(line);
            }
            else
            {
                merged.Add(MergedBlock.Create(line));
            }
        }

        var blocks = new ChatTextBlock[merged.Count];
        bool previousWasNickname = false;
        for (int i = 0; i < merged.Count; i++)
        {
            var current = merged[i];
            bool isNickname = detectNicknames
                && !previousWasNickname
                && current.LineCount == 1
                && i + 1 < merged.Count
                && IsNicknameBeforeMessage(current, merged[i + 1]);

            blocks[i] = new ChatTextBlock(current.Text, current.Bounds,
                isNickname ? ChatBlockKind.Nickname : ChatBlockKind.Message);
            previousWasNickname = isNickname;
        }

        return blocks;
    }

    private static bool CanMergeIntoBubble(MergedBlock current, OcrDetectedLine next, int maxCharacters)
    {
        double currentBottom = current.Bounds.Y + current.Bounds.Height;
        double gap = next.Bounds.Y - currentBottom;
        double deltaTop = next.Bounds.Y - current.LastLineTop;
        double deltaLeft = Math.Abs(next.Bounds.X - current.FirstLineLeft);

        if (gap > MaxIntraBubbleGap || deltaTop > MaxIntraBubbleDeltaTop || deltaLeft > MaxIntraBubbleDeltaLeft)
            return false;

        string combined = JoinWrappedLine(current.Text, next.Text);
        return combined.EnumerateRunes().Count() <= maxCharacters;
    }

    private static bool IsNicknameBeforeMessage(MergedBlock candidate, MergedBlock next)
    {
        double deltaTop = next.Bounds.Y - candidate.Bounds.Y;
        double gap = next.Bounds.Y - (candidate.Bounds.Y + candidate.Bounds.Height);
        double deltaLeft = next.FirstLineLeft - candidate.FirstLineLeft;

        if (deltaTop is < MinNicknameToMessageDeltaTop or > MaxNicknameToMessageDeltaTop)
            return false;
        if (gap < MinNicknameToMessageGap || candidate.Bounds.Width > MaxNicknameWidth)
            return false;

        return deltaLeft >= 0.0005
            || (deltaLeft >= -0.0005 && candidate.FirstLineHeight < next.FirstLineHeight - 0.0008);
    }

    internal static string JoinWrappedLine(string first, string second)
    {
        if (first.Length == 0)
            return second;
        if (second.Length == 0)
            return first;

        char lastChar = first[^1];
        char nextChar = second[0];
        bool needsSpace = (IsSpaceDelimitedWordChar(lastChar) || lastChar is ',' or ';' or ':' or '.' or '?' or '!')
            && IsSpaceDelimitedWordChar(nextChar);
        return needsSpace ? $"{first} {second}" : string.Concat(first, second);
    }

    private static bool IsSpaceDelimitedWordChar(char c) =>
        char.IsAsciiLetterOrDigit(c)
        || c is (>= '\uAC00' and <= '\uD7A3')
            or (>= '\u3131' and <= '\u318E')
            or (>= '\u1100' and <= '\u11FF');

    private sealed record MergedBlock(
        string Text,
        NormalizedRect Bounds,
        double FirstLineLeft,
        double FirstLineHeight,
        double LastLineTop,
        int LineCount)
    {
        public static MergedBlock Create(OcrDetectedLine line) =>
            new(line.Text, line.Bounds, line.Bounds.X, line.Bounds.Height, line.Bounds.Y, 1);

        public MergedBlock Merge(OcrDetectedLine next)
        {
            double left = Math.Min(Bounds.X, next.Bounds.X);
            double top = Math.Min(Bounds.Y, next.Bounds.Y);
            double right = Math.Max(Bounds.X + Bounds.Width, next.Bounds.X + next.Bounds.Width);
            double bottom = Math.Max(Bounds.Y + Bounds.Height, next.Bounds.Y + next.Bounds.Height);
            return new MergedBlock(
                JoinWrappedLine(Text, next.Text),
                new NormalizedRect(left, top, right - left, bottom - top),
                FirstLineLeft,
                FirstLineHeight,
                next.Bounds.Y,
                LineCount + 1);
        }
    }
}
