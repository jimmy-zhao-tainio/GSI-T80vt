using System;
using System.Collections.Generic;
using UI.Structures;

namespace UI.Controls
{
    public partial class Box
    {
        // A leaf control may measure its own content (e.g. wrapped text). The
        // returned extent excludes scrollbars and can exceed the offered size.
        // Measurement may run more than once and must not change layout state.
        protected virtual Size MeasureContent(int width, int height)
        {
            return null;
        }

        // Measurements belong to one layout pass. Resizing, editing a box or
        // repacking children never requires invalidating a persistent cache.
        private sealed class Measurements
        {
            private readonly Dictionary<(Box, int, int), Size> cache =
                new Dictionary<(Box, int, int), Size>();

            public Size Measure(Box box, Size offer)
            {
                int width = Bound(offer.Width, box.Min.Width, box.UserMaxSize.Width);
                int height = Bound(offer.Height, box.Min.Height, box.UserMaxSize.Height);
                int vertical = Reserved(box.VerticalScrollbar);
                int horizontal = Reserved(box.HorizontalScrollbar);
                int innerWidth = Math.Max(0, width - vertical);
                int innerHeight = Math.Max(0, height - horizontal);

                if (box.Children.Count == 0)
                {
                    Size content = box.MeasureContent(innerWidth, innerHeight);
                    return content == null ? box.Min : Request(box, content, vertical, horizontal);
                }

                var key = (box, width, height);
                if (cache.TryGetValue(key, out Size cached))
                    return cached;

                var viewport = Size.New(innerWidth, innerHeight, box.Orientation);
                var lines = box.MeasureLines(this, viewport, out Size desired);
                // If even the packed line minima overflow, shrinking this box
                // to its content must leave room for the necessary scrollbar.
                int packedCross = 0;
                foreach (Line line in lines)
                    packedCross = Compute.Add(packedCross, line.MinSize.Cross);
                var required = Size.New(box.Orientation);
                required.Main = box.ChildrenMin.Main;
                required.Cross = packedCross;
                if (box.VerticalScrollbar.Mode == ScrollbarMode.Auto && required.Height > innerHeight)
                    vertical = Math.Max(0, ScrollbarSettings.Thickness);
                if (box.HorizontalScrollbar.Mode == ScrollbarMode.Auto && required.Width > innerWidth)
                    horizontal = Math.Max(0, ScrollbarSettings.Thickness);
                return cache[key] = Request(box, desired, vertical, horizontal);
            }

            // A wrapped child can often surrender some of its preferred length
            // without needing another row. Probe only when siblings compete.
            public int FittingLength(Box child, Orientation axis, int cross, int preferred)
            {
                int low = child.Min.GetMain(axis);
                if (preferred <= low)
                    return low;

                Size offer = Size.New(axis);
                offer.Cross = cross;
                bool Fits(int length)
                {
                    offer.Main = length;
                    Size request = Measure(child, offer);
                    return request.GetMain(axis) <= length && request.GetCross(axis) <= cross;
                }

                if (Fits(low) || !Fits(preferred))
                    return low;

                // Keep a known fitting upper bound. Each probe strictly reduces
                // the integer interval, even for irregularly sized tiles.
                int high = preferred;
                while (high - low > 1)
                {
                    int middle = low + (high - low) / 2;
                    if (Fits(middle))
                        high = middle;
                    else
                        low = middle;
                }
                return high;
            }

            private static Size Request(Box box, Size content, int vertical, int horizontal)
            {
                return Size.New(
                    Bound(Compute.Add(content.Width, vertical), box.Min.Width, box.UserMaxSize.Width),
                    Bound(Compute.Add(content.Height, horizontal), box.Min.Height, box.UserMaxSize.Height),
                    box.Orientation);
            }
        }

        private List<Line> MeasureLines(Measurements measurements, Size viewport, out Size desired)
        {
            int main = Math.Max(ChildrenMin.Main, viewport.Main);
            List<Line> lines = Wrap ? GetLines(main) : GetLine();
            bool fits = MeasurePackedLines(measurements, lines, main, viewport.Cross, out desired);
            if (Wrap && !fits)
            {
                // Only revisit breaks when the initial packing left a child
                // short of room. Avoid probing entire subtrees on ordinary lines.
                lines = GetLines(main, measurements, viewport.Cross);
                MeasurePackedLines(measurements, lines, main, viewport.Cross, out desired);
            }
            return lines;
        }

        private bool MeasurePackedLines(Measurements measurements, List<Line> lines,
                                        int main, int cross, out Size desired)
        {
            bool fits = true;
            desired = Size.New(Orientation);
            foreach (Line line in lines)
            {
                fits &= MeasureLine(measurements, line, main, cross);
                desired.Main = Math.Max(desired.Main, line.ProbedUsedSize.Main);
                desired.Cross = Compute.Add(desired.Cross, line.ProbedUsedSize.Cross);
            }
            return fits;
        }

        private bool MeasureLine(Measurements measurements, Line line, int main, int cross)
        {
            var offer = Size.New(Orientation);
            offer.Cross = Math.Max(cross, line.MinSize.Cross);
            line.ProbedUsedSize = Size.New(Orientation);
            line.MainLengths = new Length[line.Children.Count];
            line.DesiredCross = new int[line.Children.Count];

            // A vertical container asks for heights at the width on offer.
            // A horizontal container does the same with the axes exchanged.
            int flexible = 0;
            int spare = Math.Max(0, main - line.MinSize.Main);
            for (int i = 0; i < line.Children.Count; i++)
            {
                Box child = line.Children[i];
                int minimum = child.Min.GetMain(Orientation);
                offer.Main = Compute.Add(spare, minimum);
                int preferred = measurements.Measure(child, offer).GetMain(Orientation);
                if (preferred > minimum)
                    flexible++;
                line.MainLengths[i] = new Length(minimum, preferred,
                    child.UserMaxSize.GetMain(Orientation), child.Expand.GetMain(Orientation));
                line.ProbedUsedSize.Main = Compute.Add(line.ProbedUsedSize.Main, preferred);
            }

            if (flexible > 1 && line.ProbedUsedSize.Main > main)
                ReserveFittingLengths(measurements, line, main, offer.Cross);
            Compute.Allocate(line.MainLengths, main);

            // At the assigned length a child may need extra rows or columns.
            bool fits = true;
            for (int i = 0; i < line.Children.Count; i++)
            {
                offer.Main = line.MainLengths[i].Allocated;
                Size request = measurements.Measure(line.Children[i], offer);
                int needed = request.GetCross(Orientation);
                fits &= needed <= offer.Cross && request.GetMain(Orientation) <= offer.Main;
                line.DesiredCross[i] = needed;
                line.ProbedUsedSize.Cross = Math.Max(line.ProbedUsedSize.Cross, needed);
            }
            return fits || line.Children.Count == 1;
        }

        private void ReserveFittingLengths(Measurements measurements, Line line, int main, int cross)
        {
            var requests = new Length[line.Children.Count];
            long total = 0;
            for (int i = 0; i < requests.Length; i++)
            {
                Box child = line.Children[i];
                Length length = line.MainLengths[i];
                int fit = measurements.FittingLength(child, Orientation, cross, length.Preferred);
                total += fit;
                if (total > main)
                    return; // Real shortage: retain the original minima and let content scroll.
                requests[i] = new Length(fit, length.Preferred, length.Maximum, child.Expand.GetMain(Orientation));
            }
            line.MainLengths = requests;
        }

        private void ArrangeLine(Measurements measurements, Line line)
        {
            var size = Size.New(Orientation);
            for (int i = 0; i < line.Children.Count; i++)
            {
                Box child = line.Children[i];
                Compute.SetComputed(child, line.MainLengths[i]);
                size.Main = line.MainLengths[i].Allocated;
                size.Cross = child.Expand.GetCross(Orientation)
                    ? line.FinalSize.Cross
                    : Math.Min(line.FinalSize.Cross, line.DesiredCross[i]);

                child.Arrange(measurements, size.Width, size.Height);
            }
        }
    }
}
