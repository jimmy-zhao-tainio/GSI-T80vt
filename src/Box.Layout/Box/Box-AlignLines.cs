using System;
using UI.Structures;

namespace UI.Controls
{
    public partial class Box
    {
        public void AlignLines()
        {
            if (Lines == null)
                return;
            AlignLinesCross();
            foreach (Box child in Children)
                child.AlignLines();
        }

        public void AlignLinesCross()
        {
            int used = 0;
            foreach (Line line in Lines)
                used = Compute.Add(used, line.FinalSize.Cross);

            var positions = new Positions(LineAlignCross, Lines.Count, used, ScrollAreaSize.Cross);
            foreach (Line line in Lines)
            {
                line.FinalPosition = Point.New(Orientation);
                line.FinalPosition.Cross = positions.Next(line.FinalSize.Cross);
            }
        }

        // Items on a line and lines in a container use the same gap rules.
        private struct Positions
        {
            private int position;
            private Spacing gaps;
            private readonly bool around;

            public Positions(LineAlignCross align, int count, int used, int available)
            {
                int free = Math.Max(0, available - used);
                position = 0;
                gaps = default;
                around = false;

                switch (align)
                {
                    case LineAlignCross.Center:
                        position = free / 2;
                        break;
                    case LineAlignCross.End:
                        position = free;
                        break;
                    case LineAlignCross.SpaceEvenly:
                        gaps = Spacing.New(count + 1, used, available);
                        position = gaps.Next();
                        break;
                    case LineAlignCross.SpaceBetween:
                        gaps = Spacing.New(Math.Max(0, count - 1), used, available);
                        break;
                    case LineAlignCross.SpaceAround:
                        around = true;
                        gaps = Spacing.New(count, used, available);
                        break;
                }
            }

            public int Next(int length)
            {
                int gap = gaps.Next();
                int start = around ? Compute.Add(position, gap / 2) : position;
                position = Compute.Add(Compute.Add(position, length), gap);
                return start;
            }
        }
    }
}
