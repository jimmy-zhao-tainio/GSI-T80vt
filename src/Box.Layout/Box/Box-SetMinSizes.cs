using System;
using UI.Structures;

namespace UI.Controls
{
    public partial class Box
    {
        // Independent lower bounds for packing. A wrapping box may require
        // more than this on one axis once its other dimension is known.
        public void SetMinSizes()
        {
            ChildrenMin = Size.New(Orientation);
            foreach (Box child in Children)
            {
                child.SetMinSizes();
                int main = child.Min.GetMain(Orientation);
                ChildrenMin.Main = Wrap ? Math.Max(ChildrenMin.Main, main)
                                        : Compute.Add(ChildrenMin.Main, main);
                ChildrenMin.Cross = Math.Max(ChildrenMin.Cross, child.Min.GetCross(Orientation));
            }

            Min = Size.New(Orientation);
            Min.Width = Bound(Compute.Add(ChildrenMin.Width, Reserved(VerticalScrollbar)),
                              UserMinSize.Width, UserMaxSize.Width);
            Min.Height = Bound(Compute.Add(ChildrenMin.Height, Reserved(HorizontalScrollbar)),
                               UserMinSize.Height, UserMaxSize.Height);
        }

        private static int Bound(int value, int minimum, int maximum)
        {
            return Math.Max(0, Math.Min(Math.Max(value, minimum), maximum));
        }

        private static int Reserved(Scrollbar bar)
        {
            return bar.Mode == ScrollbarMode.Visible ? Math.Max(0, ScrollbarSettings.Thickness) : 0;
        }
    }
}
