using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Virgil.App.Controls;

internal static class ScrollWheelForwarding
{
    private static int _registered;

    public static void Register()
    {
        if (Interlocked.Exchange(ref _registered, 1) != 0)
            return;

        MouseWheelEventHandler handler = ForwardAtBoundary;
        EventManager.RegisterClassHandler(typeof(ListBox), UIElement.PreviewMouseWheelEvent, handler);
        EventManager.RegisterClassHandler(typeof(DataGrid), UIElement.PreviewMouseWheelEvent, handler);
        EventManager.RegisterClassHandler(typeof(TextBox), UIElement.PreviewMouseWheelEvent, handler);
    }

    private static void ForwardAtBoundary(object sender, MouseWheelEventArgs e)
    {
        var control = (Control)sender;
        if (e.Delta == 0 || !ReferenceEquals(FindInnermostControl(e.OriginalSource as DependencyObject), control))
            return;

        var scroll = FindTemplateScrollViewer(control, control);
        if (scroll is not null && CanScroll(scroll, e.Delta))
            return;

        var parent = VisualTreeHelper.GetParent(control) as UIElement;
        if (parent is null)
            return;

        // WPF intercepte la molette même dans un ScrollViewer interne désactivé.
        // Dans une liste imbriquée, sortir aussi des conteneurs internes qui sont en butée.
        for (var ancestor = parent; ancestor is not null; ancestor = VisualTreeHelper.GetParent(ancestor) as UIElement)
        {
            if (ancestor is not ScrollViewer outer)
                continue;
            if (outer.TemplatedParent is not (ListBox or DataGrid or TextBox) || CanScroll(outer, e.Delta))
                break;
            if (VisualTreeHelper.GetParent(outer) is UIElement above)
                parent = above;
        }

        e.Handled = true;
        parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
            Source = sender
        });
    }

    private static DependencyObject? FindInnermostControl(DependencyObject? source)
    {
        for (var element = source; element is not null; element = element switch
        {
            Visual or Visual3D => VisualTreeHelper.GetParent(element),
            FrameworkContentElement content => content.Parent,
            ContentElement content => ContentOperations.GetParent(content),
            _ => null
        })
        {
            if (element is ListBox or DataGrid or TextBox)
                return element;
        }

        return null;
    }

    private static ScrollViewer? FindTemplateScrollViewer(DependencyObject node, Control owner)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(node); index++)
        {
            var child = VisualTreeHelper.GetChild(node, index);
            if (child is not FrameworkElement element || !ReferenceEquals(element.TemplatedParent, owner))
                continue;
            if (child is ScrollViewer scroll)
                return scroll;

            var descendant = FindTemplateScrollViewer(child, owner);
            if (descendant is not null)
                return descendant;
        }

        return null;
    }

    private static bool CanScroll(ScrollViewer scroll, int delta) =>
        scroll.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled &&
        scroll.ScrollableHeight > 0 &&
        (delta < 0 ? scroll.VerticalOffset < scroll.ScrollableHeight : scroll.VerticalOffset > 0);
}
