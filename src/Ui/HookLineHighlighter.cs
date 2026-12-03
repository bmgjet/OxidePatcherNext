using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace Oxide.Patcher.Ui;

internal sealed record HookHighlight(IReadOnlyList<int> Lines)
{
    public int FirstLine => Lines.Count > 0 ? Lines[0] : 0;

    public void ScrollIntoView(TextEditor editor)
    {
        if (FirstLine > 0 && FirstLine <= editor.Document.LineCount)
        {
            editor.ScrollToLine(FirstLine);
        }
    }
}

internal sealed class HookLineHighlighter : DocumentColorizingTransformer
{
    private static readonly IBrush HighlightBackground = new SolidColorBrush(Color.Parse("#F6D45F"));
    private static readonly IBrush HighlightForeground = Brushes.Black;
    private static readonly Regex IlOffsetPattern = new(@"\bIL_[0-9A-Fa-f]+\b", RegexOptions.Compiled);

    private readonly HashSet<int> _lineNumbers;

    private HookLineHighlighter(IEnumerable<int> lineNumbers)
    {
        _lineNumbers = new HashSet<int>(lineNumbers);
    }

    public static HookHighlight? AttachDiff(TextEditor editor, string? before, string? after, bool normalizeIl = false)
    {
        IReadOnlyList<int> lines = FindAddedLines(before, after, normalizeIl);
        return AttachLines(editor, lines);
    }

    public static HookHighlight? AttachRange(TextEditor editor, int startLine, int lineCount)
    {
        if (lineCount <= 0)
        {
            return null;
        }

        return AttachLines(editor, Enumerable.Range(startLine, lineCount));
    }

    private static HookHighlight? AttachLines(TextEditor editor, IEnumerable<int> lines)
    {
        int lineCount = editor.Document.LineCount;
        int[] validLines = lines
            .Where(line => line > 0 && line <= lineCount)
            .Distinct()
            .OrderBy(line => line)
            .ToArray();

        foreach (HookLineHighlighter existing in editor.TextArea.TextView.LineTransformers.OfType<HookLineHighlighter>().ToArray())
        {
            editor.TextArea.TextView.LineTransformers.Remove(existing);
        }

        if (validLines.Length == 0)
        {
            return null;
        }

        editor.TextArea.TextView.LineTransformers.Add(new HookLineHighlighter(validLines));
        editor.TextArea.TextView.Redraw();
        return new HookHighlight(validLines);
    }

    public static IReadOnlyList<int> FindAddedLines(string? before, string? after, bool normalizeIl = false)
    {
        string[] beforeLines = SplitLines(before);
        string[] afterLines = SplitLines(after);

        if (afterLines.Length == 0)
        {
            return Array.Empty<int>();
        }

        if (beforeLines.Length == 0)
        {
            return Enumerable.Range(1, afterLines.Length).ToArray();
        }

        string[] beforeKeys = normalizeIl
            ? beforeLines.Select(NormalizeIlLine).ToArray()
            : beforeLines;
        string[] afterKeys = normalizeIl
            ? afterLines.Select(NormalizeIlLine).ToArray()
            : afterLines;

        long cellCount = (long)(beforeKeys.Length + 1) * (afterKeys.Length + 1);
        if (cellCount > 4_000_000)
        {
            return FindChangedRange(beforeKeys, afterKeys);
        }

        int beforeCount = beforeKeys.Length;
        int afterCount = afterKeys.Length;
        int[,] lcs = new int[beforeCount + 1, afterCount + 1];
        for (int beforeIndex = beforeCount - 1; beforeIndex >= 0; beforeIndex--)
        {
            for (int afterIndex = afterCount - 1; afterIndex >= 0; afterIndex--)
            {
                lcs[beforeIndex, afterIndex] = beforeKeys[beforeIndex] == afterKeys[afterIndex]
                    ? lcs[beforeIndex + 1, afterIndex + 1] + 1
                    : Math.Max(lcs[beforeIndex + 1, afterIndex], lcs[beforeIndex, afterIndex + 1]);
            }
        }

        List<int> addedLines = new();
        int beforeCursor = 0;
        int afterCursor = 0;
        while (beforeCursor < beforeCount && afterCursor < afterCount)
        {
            if (beforeKeys[beforeCursor] == afterKeys[afterCursor])
            {
                beforeCursor++;
                afterCursor++;
            }
            else if (lcs[beforeCursor + 1, afterCursor] >= lcs[beforeCursor, afterCursor + 1])
            {
                beforeCursor++;
            }
            else
            {
                addedLines.Add(afterCursor + 1);
                afterCursor++;
            }
        }

        while (afterCursor < afterCount)
        {
            addedLines.Add(afterCursor + 1);
            afterCursor++;
        }

        return addedLines;
    }

    private static IReadOnlyList<int> FindChangedRange(string[] before, string[] after)
    {
        int prefix = 0;
        while (prefix < before.Length && prefix < after.Length && before[prefix] == after[prefix])
        {
            prefix++;
        }

        int suffix = 0;
        while (suffix < before.Length - prefix &&
               suffix < after.Length - prefix &&
               before[before.Length - 1 - suffix] == after[after.Length - 1 - suffix])
        {
            suffix++;
        }

        int end = after.Length - suffix;
        if (end <= prefix)
        {
            return Array.Empty<int>();
        }

        return Enumerable.Range(prefix + 1, end - prefix).ToArray();
    }

    private static string[] SplitLines(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return Array.Empty<string>();
        }

        string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        if (lines.Length > 0 && lines[^1].Length == 0)
        {
            return lines[..^1];
        }

        return lines;
    }

    private static string NormalizeIlLine(string line) => IlOffsetPattern.Replace(line, "IL_*");

    protected override void ColorizeLine(DocumentLine line)
    {
        if (!_lineNumbers.Contains(line.LineNumber))
        {
            return;
        }

        ChangeLinePart(line.Offset, line.EndOffset, element =>
        {
            element.BackgroundBrush = HighlightBackground;
            element.TextRunProperties.SetBackgroundBrush(HighlightBackground);
            element.TextRunProperties.SetForegroundBrush(HighlightForeground);
        });
    }
}
