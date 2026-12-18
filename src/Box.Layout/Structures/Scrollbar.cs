using System;

namespace UI.Structures
{
    public enum ScrollbarMode
    {
        Hidden,
        Auto,
        Visible
    }

    public abstract class Scrollbar
    {
        public Orientation Orientation;
        public ScrollbarMode Mode = ScrollbarMode.Auto;
        public Point Position;
        public Size Size;
        public Size HandleSize;
        public Point HandlePosition;
        public bool Visible;

        private int trackStart;
        private int contentRange;
        private int handleRange;
        private int dragStart;
        private int dragStartOffset;

        public int ContentOffset; // Amount of pixels scrolled.

        public Scrollbar(ScrollbarMode mode, Orientation orientation)
        {
            Orientation = orientation;
            Size = Size.New(orientation);
            HandleSize = Size.New(orientation);
            Position = Point.New(orientation);
            HandlePosition = Point.New(orientation);
            Mode = mode;
            ContentOffset = 0;
        }

        public void Update(int scrollAreaLength, int contentLength)
        {
            int viewLength = Math.Max(0, scrollAreaLength);
            int thickness = Math.Max(0, Size.Cross);
            int padding = Clamp(ScrollbarSettings.LengthPadding, viewLength / 2);
            int sidePadding = Clamp(ScrollbarSettings.SidePadding, thickness / 2);
            int trackLength = viewLength - 2 * padding;
            trackStart = Position.Main + padding;

            contentRange = contentLength > viewLength ? contentLength - viewLength : 0;
            ContentOffset = Clamp(ContentOffset, contentRange);

            int length = contentRange == 0
                ? trackLength
                : (int)((long)trackLength * viewLength / contentLength);
            HandleSize.Main = Math.Min(trackLength, Math.Max(ScrollbarSettings.MinHandleLength, length));
            HandleSize.Cross = thickness - 2 * sidePadding;
            handleRange = trackLength - HandleSize.Main;

            HandlePosition.Main = trackStart + Scale(ContentOffset, contentRange, handleRange);
            HandlePosition.Cross = Position.Cross + sidePadding;
        }

        public void SetContentOffsetByHandleCenter(int handleCenter)
        {
            MoveHandle((long)handleCenter - trackStart - HandleSize.Main / 2);
        }

        public void SetContentOffsetByHandlePosition(int handlePosition)
        {
            MoveHandle((long)handlePosition - trackStart);
        }

        private void MoveHandle(long offset)
        {
            if (handleRange > 0)
                ContentOffset = Scale(Clamp(offset, handleRange), handleRange, contentRange);
        }

        private static int Clamp(long value, int maximum)
        {
            return (int)Math.Max(0, Math.Min(value, maximum));
        }

        private static int Scale(int value, int sourceRange, int targetRange)
        {
            // Round to the nearest pixel without overflowing for large documents.
            return sourceRange == 0 ? 0 : (int)(((long)value * targetRange + sourceRange / 2) / sourceRange);
        }

        public bool AtPoint(Structures.Point point)
        {
            if (Visible == false)
                return false;
            if (point.X >= Position.X && point.X < Position.X + Size.Width &&
                point.Y >= Position.Y && point.Y < Position.Y + Size.Height)
                return true;
            return false;
        }

        public bool HandleAtPoint(Structures.Point point)
        {
            if (Visible == false)
                return false;
            if (point.X >= HandlePosition.X && point.X < HandlePosition.X + HandleSize.Width &&
                point.Y >= HandlePosition.Y && point.Y < HandlePosition.Y + HandleSize.Height)
                return true;
            return false;
        }

        public void DragScrollBegin(int absoluteMain)
        {
            dragStart = absoluteMain;
            dragStartOffset = ContentOffset;
        }

        public void DragScroll(int absoluteMain)
        {
            long delta = (long)absoluteMain - dragStart;
            int originalOffset = Clamp(dragStartOffset, contentRange);
            // Many content offsets can map to one handle pixel. Preserve the exact starting offset.
            if (delta == 0)
                ContentOffset = originalOffset;
            else
                MoveHandle(Scale(originalOffset, contentRange, handleRange) + delta);
        }
    }

    public class HScrollbar: Scrollbar
    {
        public HScrollbar() : this(ScrollbarMode.Hidden) { }

        public HScrollbar(ScrollbarMode mode) : base (mode, Orientation.Horizontal)
        {
        }
    }

    public class VScrollbar: Scrollbar
    {
        public VScrollbar() : this(ScrollbarMode.Hidden) { }

        public VScrollbar(ScrollbarMode mode) : base (mode, Orientation.Vertical)
        {
        }
    }
}
