using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Markt.App;

/// <summary>
/// Desktop acrylic that stays "glass" even while its window is not the active one. The standard backdrop turns flat grey as soon as
/// a window loses focus, which is always the case for the popups (they must never take focus from PotPlayer).
/// </summary>
internal sealed class AlwaysActiveAcrylic : SystemBackdrop
{
    private DesktopAcrylicController? _controller;
    private SystemBackdropConfiguration? _configuration;
    private FrameworkElement? _root;

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(connectedTarget, xamlRoot);

        _configuration = new SystemBackdropConfiguration { IsInputActive = true };          // "active" no matter what
        if (xamlRoot.Content is FrameworkElement root)
        {
            _root = root;
            _configuration.Theme = (SystemBackdropTheme)root.ActualTheme;
            root.ActualThemeChanged += RootThemeChanged;       // the person can change the theme while a popup exists
        }

        _controller = new DesktopAcrylicController();
        _controller.AddSystemBackdropTarget(connectedTarget);
        _controller.SetSystemBackdropConfiguration(_configuration);
    }

    private void RootThemeChanged(FrameworkElement sender, object args)
    {
        if (_configuration is not null) _configuration.Theme = (SystemBackdropTheme)sender.ActualTheme;
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        base.OnTargetDisconnected(disconnectedTarget);
        if (_root is not null) _root.ActualThemeChanged -= RootThemeChanged;
        _root = null;
        _controller?.RemoveSystemBackdropTarget(disconnectedTarget);
        _controller?.Dispose();
        _controller = null;
        _configuration = null;
    }
}
