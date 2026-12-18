using System;
using System.Collections.Generic;
using UI.Structures;

namespace UI.Controls
{
    public class Line
    {
        public Orientation Orientation;
        public int MaxLength;
        public List<Box> Children = new List<Box>();
        public Size MinSize;
        public Size UserMaxSize;
        public Expand Expand;
        public Size ProbedUsedSize;
        public Size FinalSize;
        public Point FinalPosition;

        // Local to this line until the containing box has settled its scrollbars.
        internal Length[] MainLengths;
        internal int[] DesiredCross;

        public Line(Orientation orientation, int maxLength)
        {
            Orientation = orientation;
            MaxLength = maxLength;
            MinSize = Size.New(orientation);
            UserMaxSize = Size.New(orientation);
            Expand = Expand.New(orientation);
        }

        public bool CanAdd(Box box)
        {
            return CanAdd(box.Min.GetMain(Orientation));
        }

        public bool CanAdd(int mainLength)
        {
            return (long)MinSize.Main + mainLength <= MaxLength;
        }

        public void Add(Box box)
        {
            Children.Add(box);
            MinSize.Main = Compute.Add(MinSize.Main, box.Min.GetMain(Orientation));
            MinSize.Cross = Math.Max(MinSize.Cross, box.Min.GetCross(Orientation));
            Expand.Main |= box.Expand.GetMain(Orientation);
            UserMaxSize.Main = Compute.Add(UserMaxSize.Main, box.UserMaxSize.GetMain(Orientation));

            // Only children that stretch can grow the line. An unbounded child
            // remains unbounded even alongside a sibling with a finite cap.
            if (box.Expand.GetCross(Orientation))
            {
                Expand.Cross = true;
                UserMaxSize.Cross = Math.Max(UserMaxSize.Cross, box.UserMaxSize.GetCross(Orientation));
            }
            UserMaxSize.Cross = Math.Max(UserMaxSize.Cross, MinSize.Cross);
        }

        public Size LayoutSize
        {
            get
            {
                Size size = Size.New(Orientation);
                foreach (Box child in Children)
                {
                    size.Main = Compute.Add(size.Main, child.LayoutSize.GetMain(Orientation));
                    size.Cross = Math.Max(size.Cross, child.LayoutSize.GetCross(Orientation));
                }
                return size;
            }
        }
    }
}
