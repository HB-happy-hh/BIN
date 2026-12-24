using System;
using System.Windows;
using System.Windows.Controls;

namespace QuickTranslate;

// Origin is the top-left of the transparent HWND in screen pixels. PointerSide is
// the edge of the visible card facing the source, with Offset in logical pixels.
internal readonly record struct MiniPlacement(Point Origin, Dock? PointerSide, double Offset)
{
    internal static MiniPlacement? Beside(Rect selection, Rect work, Size window, double scale,
        double margin, Rect? endpoint = null)
    {
        var source = Rect.Intersect(selection, work);
        if (source.IsEmpty || source.Width <= 0 || source.Height <= 0) return null;

        double width = window.Width, height = window.Height;
        double maxX = Math.Max(work.Left, work.Right - width);
        double maxY = Math.Max(work.Top, work.Bottom - height);
        var line = Rect.Intersect(endpoint ?? source, source);
        if (line.IsEmpty || line.Width <= 0 || line.Height <= 0) line = source;

        // The tip reaches 7 DIPs outside the card. Keep the card 10 DIPs from
        // the text, so only 3 DIPs of visible whitespace separate tip and source.
        double gap = (10 - margin) * scale;
        double Offset(double position, double length)
        {
            double side = Math.Max(0, length / scale - 2 * margin);
            double inset = Math.Min(21, side / 2);
            return Math.Clamp(position / scale - margin, inset, side - inset);
        }

        double targetX = line.Left + Math.Min(line.Width / 2, Math.Max(0, (width / scale - 2 * margin) * .2 - 4) * scale);
        double targetY = line.Top + line.Height / 2;

        // Align with the actual selected line instead of the entire paragraph's
        // left edge. Slide along an edge if necessary to keep the arrow on text.
        // The inset is normally 21 DIPs, but tiny single-line cards have less room.
        double Align(double preferred, double target, double length, double min, double max)
        {
            double inset = Math.Min(21, Math.Max(0, length / scale - 2 * margin) / 2);
            double near = (margin + inset) * scale;
            double far = length - near;
            return Math.Clamp(Math.Clamp(preferred, target - far, target - near), min, max);
        }

        double left = Align(line.Left - (margin + 4) * scale, targetX, width, work.Left, maxX);
        double top = Align(targetY - height / 2, targetY, height, work.Top, maxY);

        MiniPlacement? best = null;
        double nearest = double.PositiveInfinity;
        void Consider(Point origin, Dock side, double offset, Rect avoid)
        {
            var frame = new Rect(origin, window);
            if (!work.Contains(frame)) return;
            var card = frame;
            card.Inflate(-margin * scale, -margin * scale);
            if (card.IntersectsWith(avoid)) return;

            // Rank by the actual tip's distance from the endpoint, not by the
            // distance from the paragraph union or the transparent window.
            double along = offset * scale;
            Point tip = side switch
            {
                Dock.Top => new(card.Left + along, card.Top - 7 * scale),
                Dock.Bottom => new(card.Left + along, card.Bottom + 7 * scale),
                Dock.Left => new(card.Left - 7 * scale, card.Top + along),
                _ => new(card.Right + 7 * scale, card.Top + along)
            };
            double dx = Math.Max(0, Math.Max(line.Left - tip.X, tip.X - line.Right));
            double dy = Math.Max(0, Math.Max(line.Top - tip.Y, tip.Y - line.Bottom));
            double distance = dx * dx + dy * dy;
            // Preserve below/above/side order for equally close candidates.
            if (distance >= nearest - .01) return;
            nearest = distance;
            best = new(origin, side, offset);
        }

        void Around(Rect avoid)
        {
            Consider(new Point(left, Math.Max(work.Top, avoid.Bottom + gap)), Dock.Top, Offset(targetX - left, width), avoid);
            Consider(new Point(left, Math.Min(maxY, avoid.Top - gap - height)), Dock.Bottom, Offset(targetX - left, width), avoid);
            Consider(new Point(Math.Max(work.Left, avoid.Right + gap), top), Dock.Left, Offset(targetY - top, height), avoid);
            Consider(new Point(Math.Min(maxX, avoid.Left - gap - width), top), Dock.Right, Offset(targetY - top, height), avoid);
        }

        // First keep the whole selection unobscured. This also chooses above for
        // a reverse drag, or a side near the ending line for very tall selections.
        Around(source);
        if (best != null) return best;

        // Very large selections can leave no external slot. Stay near the real
        // endpoint without obscuring that line, even if another selected row is covered.
        if (line != source)
        {
            Around(line);
            if (best != null) return best;
        }

        // No reliable adjacent slot: keep the card on screen without a false tip.
        double horizontal = Math.Max(work.Right - source.Right, source.Left - work.Left) / width;
        double vertical = Math.Max(work.Bottom - source.Bottom, source.Top - work.Top) / height;
        if (horizontal > vertical)
            left = work.Right - source.Right >= source.Left - work.Left ? maxX : work.Left;
        else
            top = work.Bottom - source.Bottom >= source.Top - work.Top ? maxY : work.Top;
        return new(new Point(left, top), null, 0);
    }
}
