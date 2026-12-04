using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;

namespace Oxide.Patcher.Ui;

internal sealed class ZeroBasedLineNumberMargin : LineNumberMargin
{
    public override void Render(DrawingContext drawingContext)
    {
        TextView? textView = TextView;
        Size renderSize = Bounds.Size;
        if (textView is not { VisualLinesValid: true })
        {
            return;
        }

        double emSize = EmSize > 0 ? EmSize : GetValue(TextBlock.FontSizeProperty);
        IBrush? foreground = GetValue(TextBlock.ForegroundProperty);
        foreach (VisualLine line in textView.VisualLines)
        {
            int lineNumber = line.FirstDocumentLine.LineNumber - 1;
            FormattedText text = new(
                lineNumber.ToString(CultureInfo.CurrentCulture),
                CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                Typeface,
                emSize,
                foreground);
            double y = line.GetTextLineVisualYPosition(line.TextLines[0], VisualYPosition.TextTop);
            drawingContext.DrawText(text, new Point(renderSize.Width - text.Width, y - textView.VerticalOffset));
        }
    }
}
