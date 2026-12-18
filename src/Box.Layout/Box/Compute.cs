using System;
using System.Collections.Generic;
using UI.Structures;

namespace UI.Controls
{
    // One dimension of either a child in a line or a line in a box.
    internal struct Length
    {
        public readonly int Minimum;
        public readonly int Preferred;
        public readonly int Maximum;
        public int Allocated;

        public Length(int minimum, int preferred, int maximum, bool expand)
        {
            Minimum = minimum;
            Preferred = Math.Max(minimum, Math.Min(preferred, maximum));
            Maximum = expand ? Math.Max(minimum, maximum) : Preferred;
            Allocated = minimum;
        }
    }

    public class Compute
    {
        internal static int Add(int a, int b)
        {
            return (int)Math.Min(int.MaxValue, (long)a + b);
        }

        // Meet measured requests first. Under pressure distribute the pixels above
        // the minima towards those requests. Only genuine surplus goes to expanders.
        internal static void Allocate(Length[] lengths, int available)
        {
            long preferred = 0;
            foreach (var length in lengths)
                preferred += length.Preferred;

            bool surplus = available >= preferred;
            long remaining = available;
            int active = 0;
            for (int i = 0; i < lengths.Length; i++)
            {
                ref Length length = ref lengths[i];
                length.Allocated = surplus ? length.Preferred : length.Minimum;
                remaining -= length.Allocated;
                if (length.Allocated < (surplus ? length.Maximum : length.Preferred))
                    active++;
            }

            // Fill small capacities first. Split the remainder in packing order.
            while (remaining > 0 && active > 0)
            {
                int share = Math.Max(1, (int)(remaining / active));
                for (int i = 0; i < lengths.Length && remaining > 0; i++)
                {
                    ref Length length = ref lengths[i];
                    int limit = surplus ? length.Maximum : length.Preferred;
                    if (length.Allocated == limit)
                        continue;

                    int amount = Math.Min(limit - length.Allocated, share);
                    length.Allocated += amount;
                    remaining -= amount;
                    if (length.Allocated == limit)
                        active--;
                }
            }
        }

        public static void SetMainLengths(Orientation orientation, List<Box> items, int availableLength)
        {
            var lengths = new Length[items.Count];
            for (int i = 0; i < items.Count; i++)
            {
                Box child = items[i];
                int min = child.Min.GetMain(orientation);
                lengths[i] = new Length(min, min, child.UserMaxSize.GetMain(orientation),
                                        child.Expand.GetMain(orientation));
            }

            Allocate(lengths, availableLength);
            for (int i = 0; i < items.Count; i++)
                SetComputed(items[i], lengths[i]);
        }

        internal static void SetComputed(Box child, Length length)
        {
            child.Computed.MainLength = length.Allocated;
            child.Computed.CanExpand = length.Allocated < length.Maximum;
        }

        public static void SetLinesSize(List<Line> lines, Size layoutSize)
        {
            var lengths = new Length[lines.Count];
            for (int i = 0; i < lines.Count; i++)
            {
                Line line = lines[i];
                lengths[i] = new Length(line.MinSize.Cross, line.ProbedUsedSize.Cross,
                    Math.Max(line.ProbedUsedSize.Cross, line.UserMaxSize.Cross), line.Expand.Cross);
            }

            Allocate(lengths, layoutSize.Cross);
            for (int i = 0; i < lines.Count; i++)
            {
                Line line = lines[i];
                line.FinalSize = Size.New(line.Orientation);
                line.FinalSize.Main = layoutSize.Main;
                line.FinalSize.Cross = lengths[i].Allocated;
            }
        }
    }
}
