using System;
using UI.Structures;

namespace UI.Controls
{
    public partial class Box
    {
        public void AlignLinesContent()
        {
            AlignLinesContentMain();
            AlignLinesContentCross();
        }

        public void AlignLinesContentMain()
        {
            if (Lines == null)
                return;
            foreach (Line line in Lines)
                AlignLineContentMain(line);
            foreach (Box child in Children)
                child.AlignLinesContentMain();
        }

        public void AlignLinesContentCross()
        {
            if (Lines == null)
                return;
            foreach (Line line in Lines)
                AlignLineContentCross(line);
            foreach (Box child in Children)
                child.AlignLinesContentCross();
        }

        public void AlignLineContentMain(Line line)
        {
            int used = 0;
            foreach (Box child in line.Children)
                used = Compute.Add(used, child.Computed.MainLength);

            var positions = new Positions(ItemAlignment(AlignMain), line.Children.Count, used, line.FinalSize.Main);
            foreach (Box child in line.Children)
                child.LayoutPosition.SetMain(Orientation, positions.Next(child.Computed.MainLength));
        }

        private static LineAlignCross ItemAlignment(AlignMain align)
        {
            switch (align)
            {
                case AlignMain.Center: return LineAlignCross.Center;
                case AlignMain.End: return LineAlignCross.End;
                case AlignMain.SpaceEvenly: return LineAlignCross.SpaceEvenly;
                case AlignMain.SpaceBetween: return LineAlignCross.SpaceBetween;
                case AlignMain.SpaceAround: return LineAlignCross.SpaceAround;
                default: return LineAlignCross.Start;
            }
        }

        public void AlignLineContentCross(Line line)
        {
            foreach (Box child in line.Children)
            {
                int free = Math.Max(0, line.FinalSize.Cross - child.LayoutSize.GetCross(Orientation));
                bool inherit = child.SelfAlignCross == SelfAlignCross.Inherit;
                int offset = 0;
                if (inherit ? AlignCross == AlignCross.Center : child.SelfAlignCross == SelfAlignCross.Center)
                    offset = free / 2;
                else if (inherit ? AlignCross == AlignCross.End : child.SelfAlignCross == SelfAlignCross.End)
                    offset = free;

                child.LayoutPosition.SetCross(Orientation, Compute.Add(line.FinalPosition.Cross, offset));
            }
        }
    }
}
