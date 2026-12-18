using System;
using UI.Structures;

namespace UI.Controls
{
    public partial class Box
    {
        public void Layout(int width, int height)
        {
            SetMinSizes();
            LayoutPosition.X = LayoutPosition.Y = 0;
            Arrange(new Measurements(), width, height);
        }

        private void Arrange(Measurements measurements, int width, int height)
        {
            LayoutSize.Width = Bound(width, 0, UserMaxSize.Width);
            LayoutSize.Height = Bound(height, 0, UserMaxSize.Height);
            HorizontalScrollbar.Visible = HorizontalScrollbar.Mode == ScrollbarMode.Visible;
            VerticalScrollbar.Visible = VerticalScrollbar.Mode == ScrollbarMode.Visible;

            // Start fresh at every resize. A newly needed scrollbar reduces the
            // other extent and can change wrapping. At most two bars can be added.
            bool changed;
            do
            {
                int vertical = Thickness(VerticalScrollbar, LayoutSize.Width);
                int horizontal = Thickness(HorizontalScrollbar, LayoutSize.Height);
                ScrollAreaSize.Width = LayoutSize.Width - vertical;
                ScrollAreaSize.Height = LayoutSize.Height - horizontal;
                PlanContent(measurements, vertical, horizontal);

                changed = ShowIfOverflowing(HorizontalScrollbar);
                changed |= ShowIfOverflowing(VerticalScrollbar);
            } while (changed);

            SetScrollbarGeometry(VerticalScrollbar);
            SetScrollbarGeometry(HorizontalScrollbar);

            // Commit child rectangles only once, after the viewport is final.
            if (Lines == null)
                return;

            AlignLinesCross();
            foreach (Line line in Lines)
            {
                ArrangeLine(measurements, line);
                AlignLineContentMain(line);
                AlignLineContentCross(line);
            }
        }

        private void PlanContent(Measurements measurements, int vertical, int horizontal)
        {
            ContentSize.Width = Math.Max(0, UserMinSize.Width - vertical);
            ContentSize.Height = Math.Max(0, UserMinSize.Height - horizontal);

            if (Children.Count == 0)
            {
                Lines = null;
                Size content = MeasureContent(ScrollAreaSize.Width, ScrollAreaSize.Height);
                if (content != null)
                {
                    ContentSize.Width = Math.Max(ContentSize.Width, content.Width);
                    ContentSize.Height = Math.Max(ContentSize.Height, content.Height);
                }
                return;
            }

            Lines = MeasureLines(measurements, ScrollAreaSize, out _);
            Compute.SetLinesSize(Lines, ScrollAreaSize);
            int cross = 0;
            foreach (Line line in Lines)
            {
                int main = 0;
                foreach (Length length in line.MainLengths)
                    main = Compute.Add(main, length.Allocated);
                ContentSize.Main = Math.Max(ContentSize.Main, main);
                cross = Compute.Add(cross, line.FinalSize.Cross);
            }
            ContentSize.Cross = Math.Max(ContentSize.Cross, cross);
        }

        private static int Thickness(Scrollbar bar, int available)
        {
            return bar.Visible ? Math.Min(Math.Max(0, ScrollbarSettings.Thickness), available) : 0;
        }

        private bool ShowIfOverflowing(Scrollbar bar)
        {
            if (bar.Visible || bar.Mode != ScrollbarMode.Auto ||
                ContentSize.GetMain(bar.Orientation) <= ScrollAreaSize.GetMain(bar.Orientation))
                return false;

            bar.Visible = true;
            return true;
        }

        private void SetScrollbarGeometry(Scrollbar bar)
        {
            bar.Position.Main = 0;
            bar.Position.Cross = bar.Visible ? ScrollAreaSize.GetCross(bar.Orientation) : 0;
            bar.Size.Main = bar.Visible ? ScrollAreaSize.GetMain(bar.Orientation) : 0;
            bar.Size.Cross = Thickness(bar, LayoutSize.GetCross(bar.Orientation));
        }

        public void SetScrollingHandles()
        {
            foreach (Box child in Children)
                child.SetScrollingHandles();
            SetHandleGeometry(VerticalScrollbar);
            SetHandleGeometry(HorizontalScrollbar);
        }

        private void SetHandleGeometry(Scrollbar bar)
        {
            if (!bar.Visible)
            {
                bar.ContentOffset = 0;
                bar.HandlePosition.X = bar.HandlePosition.Y = 0;
                bar.HandleSize.Reset();
                return;
            }

            bar.Update(ScrollAreaSize.GetMain(bar.Orientation), ContentSize.GetMain(bar.Orientation));
        }
    }
}
