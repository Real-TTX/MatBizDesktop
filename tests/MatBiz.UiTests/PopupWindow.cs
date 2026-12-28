using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using Avalonia.Platform;

namespace MatBiz.UiTests;

/// <summary>The window an open list is on a real system. It borrows the headless system behind the window it belongs to and draws nothing.</summary>
public class PopupWindow : DispatchProxy
{
    private object _behind = null!;

    internal static IDisposable Over(Window window, Control content)
    {
        var behind = Create<IPopupImpl, PopupWindow>();
        ((PopupWindow)(object)behind)._behind = window.PlatformImpl!;
        var popup = new PopupRoot(window, behind) { Content = content, IsVisible = true };
        ((ISetLogicalParent)popup).SetParent(window); // keys go through the window it belongs to
        popup.ApplyTemplate();
        popup.Presenter?.UpdateChild();
        return new Closing(popup);
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        if (targetMethod.ReturnType != typeof(void) && targetMethod.DeclaringType!.IsInstanceOfType(_behind) && targetMethod.Name.StartsWith("get_", StringComparison.Ordinal))
        {
            return targetMethod.Invoke(_behind, args);
        }

        return targetMethod.ReturnType.IsValueType && targetMethod.ReturnType != typeof(void) ? Activator.CreateInstance(targetMethod.ReturnType) : null;
    }

    private sealed class Closing(PopupRoot popup) : IDisposable
    {
        public void Dispose() => popup.Content = null;
    }
}
