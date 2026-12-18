using System;
using System.Collections.Generic;
using UI.Structures;

namespace UI.Controls
{
    public partial class Box
    {
        public List<Line> GetLines(int maxLength)
        {
            return GetLines(maxLength, null, 0);
        }

        private List<Line> GetLines(int maxLength, Measurements measurements, int cross)
        {
            var lines = new List<Line>();
            Line line = null;
            int used = 0;
            Size offer = Size.New(Orientation);
            offer.Main = maxLength;
            offer.Cross = cross;

            foreach (Box child in Children)
            {
                int length = child.Min.GetMain(Orientation);
                if (measurements != null && Children.Count > 1)
                {
                    int preferred = measurements.Measure(child, offer).GetMain(Orientation);
                    length = measurements.FittingLength(child, Orientation, cross,
                                                         Math.Min(preferred, maxLength));
                }

                if (line == null || (long)used + length > maxLength)
                {
                    line = new Line(Orientation, maxLength);
                    lines.Add(line);
                    used = 0;
                }
                line.Add(child);
                used = Compute.Add(used, length);
            }
            return lines;
        }

        public List<Line> GetLine()
        {
            var line = new Line(Orientation, int.MaxValue);
            foreach (Box child in Children)
                line.Add(child);
            return new List<Line> { line };
        }
    }
}
