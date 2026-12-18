using UI.Controls;

namespace UI.Layout
{
    public partial class LayoutManager
    {
        public static void Process(Box top, int width, int height, bool onlyScrolling = false)
        {
            if (!onlyScrolling)
                top.Layout(width, height);

            top.SetScrollingHandles();
        }
    }
}
