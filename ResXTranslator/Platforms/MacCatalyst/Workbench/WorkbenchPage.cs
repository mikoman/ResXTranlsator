using CoreGraphics;
using ResXTranslator.Controls;
using UIKit;

namespace ResXTranslator.Workbench;

/// <summary>
/// Puts the native Mac interface into the MAUI window. MAUI owns the window and
/// the app lifetime. UIKit owns everything inside.
/// </summary>
sealed class WorkbenchPage : ContentPage
{
    readonly TranslationWorkspace _workspace;
    WorkbenchController? _workbench;

    public WorkbenchPage(TranslationWorkspace workspace)
    {
        _workspace = workspace;
        Loaded += OnLoaded;
    }

    async void OnLoaded(object? sender, EventArgs e)
    {
        if (_workbench is not null ||
            Window?.Handler?.PlatformView is not UIWindow { RootViewController: { View: { } rootView } root } window)
        {
            return;
        }

        WindowGeometry.ApplyOnce(Window);
        _workbench = new WorkbenchController(_workspace);
        root.AddChildViewController(_workbench);
        _workbench.View!.Frame = new CGRect(CGPoint.Empty, rootView.Bounds.Size);
        _workbench.View.AutoresizingMask = UIViewAutoresizing.FlexibleDimensions;
        rootView.AddSubview(_workbench.View);
        _workbench.DidMoveToParentViewController(root);

        if (window.WindowScene is { } scene)
        {
            _workbench.AttachToolbar(scene);
        }

        await _workbench.StartAsync();
    }
}
