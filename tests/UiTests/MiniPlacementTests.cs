using QuickTranslate;
using System;
using System.Windows;
using System.Windows.Controls;

internal static partial class Program
{
    static void CheckMiniPlacement()
    {
        foreach (double scale in new[] { 1.0, 1.25, 1.5, 2.0 })
        {
            var work = new Rect(-1200 * scale, -120 * scale, 1200 * scale, 800 * scale);
            var window = new Size(460 * scale, 234 * scale);
            void Side(double x, double y, double w, double h, Dock facing)
            {
                var source = new Rect(work.Left + x * scale, work.Top + y * scale, w * scale, h * scale);
                var placement = MiniPlacement.Beside(source, work, window, scale, 18)!.Value;
                var bounds = new Rect(placement.Origin, window);
                Check(work.Contains(bounds) && placement.PointerSide == facing, $"mini placement {facing} at {scale}");
                bounds.Inflate(-18 * scale, -18 * scale);
                double distance = facing switch
                {
                    Dock.Left => bounds.Left - source.Right, Dock.Right => source.Left - bounds.Right,
                    Dock.Top => bounds.Top - source.Bottom, _ => source.Top - bounds.Bottom
                };
                bool upright = facing == Dock.Left || facing == Dock.Right;
                Check(!bounds.IntersectsWith(source) && Math.Abs(distance / scale - 10) < .1 &&
                    placement.Offset >= 21 && placement.Offset <= (upright ? bounds.Height : bounds.Width) / scale - 21,
                    "the mini tip must clear the paragraph and both rounded corners");
            }
            Side(40, 130, 400, 260, Dock.Top);
            Side(930, 560, 210, 190, Dock.Bottom);
            Side(40, 130, 400, 560, Dock.Left);
            Side(930, 120, 210, 620, Dock.Right);
            Side(50, 60, 1080, 260, Dock.Top);
            Side(50, 560, 1080, 160, Dock.Bottom);
            Side(20, -10, 200, 150, Dock.Top);

            Rect At(double x, double y, double w, double h) =>
                new(work.Left + x * scale, work.Top + y * scale, w * scale, h * scale);
            void Endpoint(Rect source, Rect line, Dock? expected, bool avoidWholeSelection = true)
            {
                var placement = MiniPlacement.Beside(source, work, window, scale, 18, line)!.Value;
                var bounds = new Rect(placement.Origin, window);
                Check(work.Contains(bounds) && placement.PointerSide != null &&
                    (!expected.HasValue || placement.PointerSide == expected),
                    $"mini should attach on {expected?.ToString() ?? "a valid side"} at {scale}");
                bounds.Inflate(-18 * scale, -18 * scale);
                bool vertical = placement.PointerSide is Dock.Top or Dock.Bottom;
                double along = (vertical ? bounds.Left : bounds.Top) + placement.Offset * scale;
                double gap = placement.PointerSide switch
                {
                    Dock.Top => bounds.Top - line.Bottom,
                    Dock.Bottom => line.Top - bounds.Bottom,
                    Dock.Left => bounds.Left - line.Right,
                    _ => line.Left - bounds.Right
                };
                Check(!bounds.IntersectsWith(line) && (!avoidWholeSelection || !bounds.IntersectsWith(source)) &&
                    along >= (vertical ? line.Left : line.Top) - .1 &&
                    along <= (vertical ? line.Right : line.Bottom) + .1 &&
                    Math.Abs(gap / scale - 10) < .1,
                    $"mini pointer must aim at the selected endpoint with a tight gap at {scale}");
            }
            // A short indented last line can be outside the horizontal reach of a
            // bubble aligned to the entire paragraph's left edge.
            Endpoint(At(100, 100, 850, 150), At(780, 232, 60, 18), Dock.Top);
            // Dragging backwards ends at the upper edge of a long selection.
            Endpoint(At(100, 300, 850, 160), At(780, 300, 60, 18), Dock.Bottom);
            // A tall selection may only fit a bubble on the side; the tip should
            // follow the endpoint, not the centre of the entire selected area.
            Endpoint(At(50, 70, 400, 650), At(340, 702, 110, 18), Dock.Left);
            // There is no slot clear of the whole bounding rectangle, but there
            // is space next to the specific endpoint. A useful tip is still possible.
            Endpoint(At(80, 70, 1000, 660), At(700, 712, 220, 18), null, false);
            Check(MiniPlacement.Beside(work, work, window, scale, 18) is { PointerSide: null } &&
                MiniPlacement.Beside(Rect.Empty, work, window, scale, 18) == null, "no false tip for unavailable space");
        }

        var popup = new Overlay();
        popup.Chip.Visibility = Visibility.Collapsed;
        popup.Append("蒂博，这次你重置得太快了。");
        popup.Finish(new TranslationPlan());
        Click(popup.MiniButton);
        Save(popup,0,0,"mini-unanchored.png");
        Check(popup.MiniTip.Visibility == Visibility.Collapsed, "manual text has no source pointer");
        var excerpt = new Rect(65, 66, 325, 27);
        var aligned = MiniPlacement.Beside(excerpt, new Rect(0,0,1200,800),
            popup.OverlayContent.RenderSize, 1, popup.MiniCard.Margin.Left)!.Value;
        double tipX = aligned.Origin.X + 18 + aligned.Offset;
        Check(aligned.PointerSide == Dock.Top && Math.Abs(aligned.Origin.X + 18 - excerpt.Left) <= 12 &&
            tipX >= excerpt.Left && tipX <= excerpt.Right,
            "the bubble should align with and point to the selected line");
        popup.ShowMiniTip(aligned);
        Save(popup,0,0,"mini-selection.png");
        foreach (Dock side in Enum.GetValues<Dock>())
        {
            var size = popup.MiniCard.RenderSize;
            double offset = (side == Dock.Left || side == Dock.Right ? size.Height : size.Width) / 2;
            popup.ShowMiniTip(new MiniPlacement(default, side, offset));
            Save(popup,0,0,$"mini-tip-{side}.png");
            Point tip = popup.MiniTip.TranslatePoint(new Point(9, 2), popup.MiniCard);
            bool outside = side switch
            {
                Dock.Left => tip.X < -5, Dock.Right => tip.X > size.Width + 5,
                Dock.Top => tip.Y < -5, _ => tip.Y > size.Height + 5
            };
            Check(outside && popup.MiniCard.RenderSize == size && !popup.MiniTip.IsHitTestVisible,
                $"tip on {side} must stay in the shadow margin and leave the layout alone");
        }
        popup.Close();
    }

    static void CheckMiniAnchoring()
    {
        var popup = new Overlay { Opacity = 0, IsHitTestVisible = false };
        var chip = new Overlay { Opacity = 0, IsHitTestVisible = false };
        try
        {
            var area = SystemParameters.WorkArea;
            double scale = Desktop.Scale(new Point(50, 50));
            var source = new Rect((area.Left + area.Width * .1) * scale, (area.Top + area.Height * .24) * scale,
                area.Width * .24 * scale, area.Height * .25 * scale);
            var lastLine = new Rect(source.X, source.Bottom - 18, 36, 18);
            void Accept(Rect paragraph, Rect line)
            {
                var sample = new SelectionSnapshot(0, Environment.ProcessId, "sample", "A sample.", paragraph, line, null, "A sample.");
                chip.Offer(sample, line.BottomRight, popup);
                Check(popup.TryAccept(chip, sample), "anchor sample selection not accepted");
                chip.Reset();
                popup.Append("一段译文。");
                popup.Finish(new TranslationPlan());
                NextResizeFrame(popup);
            }
            void Drag(Vector delta)
            {
                var start = popup.PointToScreen(new Point(30, 30));
                popup.BeginDrag(start);
                popup.MoveDrag(start + delta);
                popup.EndDrag();
                NextResizeFrame(popup);
            }
            void PointsTo(Rect line)
            {
                Point tip = popup.MiniTip.PointToScreen(new Point(9, 2));
                var origin = popup.MiniCard.PointToScreen(default);
                Check(popup.MiniTip.IsVisible && !popup.IsActive && tip.X >= line.Left && tip.X <= line.Right &&
                    Math.Abs(tip.Y - line.Bottom - 3 * scale) <= 3 &&
                    Math.Abs(origin.X - source.Left) <= 12 * scale + 3,
                    $"mini should point up to {line}, got {tip}");
            }
            Accept(source, lastLine);
            Drag(new Vector(114, 42));
            Point full = popup.PointToScreen(default);
            Click(popup.MiniButton);
            NextResizeFrame(popup);
            PointsTo(lastLine);
            Drag(new Vector(1, 1));
            PointsTo(lastLine);
            Click(popup.ExpandButton);
            NextResizeFrame(popup);
            Check(!popup.MiniTip.IsVisible && (popup.PointToScreen(default) - full).Length < 3,
                "expanding must restore the full window position");
            Click(popup.MiniButton);
            NextResizeFrame(popup);
            Drag(new Vector(40, 18));
            Check(!popup.MiniTip.IsVisible && popup.IsMini, "dragging away must remove the pointer");
            Click(popup.ExpandButton);
            Click(popup.MiniButton);
            NextResizeFrame(popup);
            PointsTo(lastLine);
            source.Offset(0, area.Height * .24 * scale);
            Accept(source, source);
            PointsTo(source);
            popup.Reset();
            Check(!popup.MiniTip.IsVisible, "reset left the old pointer visible");
        }
        finally { chip.Close(); popup.Close(); }
    }
}
