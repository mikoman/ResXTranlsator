using CoreGraphics;
using Foundation;
using UIKit;
using UniformTypeIdentifiers;

namespace ResXTranslator.Workbench;

/// <summary>
/// The center of the window. Without a source the light scene fills it. With a
/// source the scene moves to the top and the string table rises below it.
/// </summary>
sealed class WorkbenchContentController : UIViewController, IUIDropInteractionDelegate
{
    const double SlabTop = 56;
    const double SlabInset = 12;
    const double LensClearance = 64;
    const double DockHeight = 170;

    readonly UILabel _heroTitle = Prism.CreateLabel(34, UIFontWeight.Bold, UIColor.Label, "Drop your strings here");
    readonly UILabel _heroDetail = Prism.CreateLabel(
        14,
        UIFontWeight.Regular,
        UIColor.SecondaryLabel,
        "RESX, Excel, or CSV. A folder includes all its subfolders.");
    readonly UIView _hero = new();
    readonly UIView _rim = new() { UserInteractionEnabled = false, Alpha = 0 };
    UIButton? _chooseFile;
    UIButton? _chooseFolder;
    bool _hasLayout;
    UIView? _inspector;
    double _inspectorWidth;
    bool _isInspectorShown;

    public LightStageView Stage { get; } = new();

    public StringTableView Table { get; } = new();

    public RunCapsuleView Capsule { get; } = new();

    public SlabButton SourceSlab { get; } = new(false);

    public SlabButton TargetSlab { get; } = new(true);

    public required Action ChooseFile { get; init; }

    public required Action ChooseFolder { get; init; }

    public required Action ChooseLanguage { get; init; }

    public required Func<bool> CanAcceptDrop { get; init; }

    public required Action<DroppedItem> Drop { get; init; }

    public required Action<string> ReportDropError { get; init; }

    public bool IsEmpty { get; private set; } = true;

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        View!.BackgroundColor = Prism.Canvas;

        _chooseFile = Prism.CreateButton("Choose File…", true, ChooseFile);
        _chooseFolder = Prism.CreateButton("Choose Folder…", false, ChooseFolder);
        Prism.SetButtonFont(_chooseFile, 14, UIFontWeight.Semibold);
        Prism.SetButtonFont(_chooseFolder, 14, UIFontWeight.Medium);
        _heroTitle.TextAlignment = UITextAlignment.Center;
        _heroDetail.TextAlignment = UITextAlignment.Center;
        _heroTitle.AccessibilityTraits = UIAccessibilityTrait.Header;
        _hero.AddSubviews(_heroTitle, _heroDetail, _chooseFile, _chooseFolder);

        SourceSlab.AccessibilityHint = "Opens another file or folder";
        TargetSlab.AccessibilityHint = "Opens the language list";
        SourceSlab.AddTarget((_, _) => ChooseFile(), UIControlEvent.PrimaryActionTriggered);
        TargetSlab.AddTarget((_, _) => ChooseLanguage(), UIControlEvent.PrimaryActionTriggered);

        _rim.Layer.BorderWidth = 3;
        _rim.Layer.BorderColor = Prism.Amber.CGColor;
        _rim.Layer.CornerRadius = 14;

        View.AddSubviews(Stage, _hero, SourceSlab, TargetSlab, Table, Capsule, _rim);
        View.AddInteraction(new UIDropInteraction(this));
        SetEmpty(true, false);
    }

    /// <summary>Moves between the full light scene and the workbench.</summary>
    public void SetEmpty(bool isEmpty, bool isAnimated)
    {
        IsEmpty = isEmpty;
        Stage.IsHero = isEmpty;
        _hero.UserInteractionEnabled = isEmpty;
        _hero.AccessibilityElementsHidden = !isEmpty;
        Table.AccessibilityElementsHidden = isEmpty;

        void Apply()
        {
            _hero.Alpha = isEmpty ? 1 : 0;
            SourceSlab.Alpha = isEmpty ? 0 : 1;
            TargetSlab.Alpha = isEmpty ? 0 : 1;
            Capsule.Alpha = isEmpty ? 0 : 1;
            Table.Alpha = isEmpty ? 0 : 1;
            LayoutContent();
        }

        if (isAnimated)
        {
            Motion.Spring(Apply, duration: 0.62, damping: 0.9);
        }
        else
        {
            Apply();
        }
    }

    public override void ViewDidLayoutSubviews()
    {
        base.ViewDidLayoutSubviews();

        // Only the side columns resize this view with an animation. The scene
        // follows them with its own spring.
        LayoutContent();
        _hasLayout = View!.Bounds.Width > 1;
    }

    void LayoutContent()
    {
        if (View is not { } view || view.Bounds.Width < 1)
        {
            return;
        }

        var bounds = view.Bounds;
        var safe = view.SafeAreaInsets;
        var left = safe.Left;
        var inspector = _isInspectorShown ? _inspectorWidth : 0;
        var width = Math.Max(0, bounds.Width - safe.Left - safe.Right - inspector);
        _inspector?.Frame = new CGRect(left + width, 0, _inspectorWidth, bounds.Height);
        var center = left + width / 2;

        Stage.Frame = bounds;
        Stage.SetLensCenter(center, _hasLayout);
        _rim.Frame = new CGRect(left + 5, 5, width - 10, bounds.Height - 10);

        var band = LightStageView.BandHeight;
        Table.Frame = new CGRect(left, band + (IsEmpty ? 130 : 0), width, Math.Max(0, bounds.Height - band));
        Capsule.Frame = new CGRect(left, bounds.Height - DockHeight + (IsEmpty ? 90 : 0), width, DockHeight);

        var slabWidth = Math.Max(0, width / 2 - SlabInset - LensClearance * 0.4);
        var source = SourceSlab.SizeThatFits(new CGSize(slabWidth, 66));
        var target = TargetSlab.SizeThatFits(new CGSize(slabWidth, 66));
        SetFrame(SourceSlab, new CGRect(left + SlabInset, SlabTop, source.Width, source.Height));
        SetFrame(TargetSlab, new CGRect(left + width - SlabInset - target.Width, SlabTop, target.Width, target.Height));

        var top = IsEmpty ? Stage.LensCenter.Y + 104 : band - 40;
        _hero.Frame = new CGRect(left, top, width, 190);
        _heroTitle.Frame = new CGRect(0, 0, width, 42);
        _heroDetail.Frame = new CGRect(0, 48, width, 20);

        if (_chooseFile is not null && _chooseFolder is not null)
        {
            var file = Math.Ceiling(_chooseFile.SizeThatFits(new CGSize(300, 40)).Width) + 12;
            var folder = Math.Ceiling(_chooseFolder.SizeThatFits(new CGSize(300, 40)).Width) + 12;
            var start = (width - file - folder - 12) / 2;
            _chooseFile.Frame = new CGRect(start, 94, file, 40);
            _chooseFolder.Frame = new CGRect(start + file + 12, 94, folder, 40);
        }
    }

    // --------------------------------------------------------------- Inspector

    /// <summary>
    /// Holds the inspector on macOS versions whose split view has no inspector
    /// column.
    /// </summary>
    public void AttachInspector(UIViewController inspector, double width)
    {
        var background = new UIVisualEffectView(Prism.CreateGlass());
        AddChildViewController(inspector);
        inspector.View!.AutoresizingMask = UIViewAutoresizing.FlexibleDimensions;
        background.ContentView.AddSubview(inspector.View);
        View!.AddSubview(background);
        inspector.DidMoveToParentViewController(this);
        _inspector = background;
        _inspectorWidth = width;
    }

    public void ShowInspector(bool isShown)
    {
        _isInspectorShown = isShown;
        Motion.Spring(LayoutContent);
    }

    /// <summary>Sets a place without a change to the press transform.</summary>
    static void SetFrame(UIView view, CGRect frame)
    {
        view.Bounds = new CGRect(CGPoint.Empty, frame.Size);
        view.Center = new CGPoint(frame.GetMidX(), frame.GetMidY());
    }

    public void RefreshSlabs() => Motion.Spring(LayoutContent, duration: 0.3, damping: 1);

    // -------------------------------------------------------------------- Drop

    void SetDropTarget(bool isTarget)
    {
        Stage.IsDropTarget = isTarget;
        Motion.Fade(() => _rim.Alpha = isTarget ? 1 : 0);
    }

    [Export("dropInteraction:canHandleSession:")]
    public bool CanHandleSession(UIDropInteraction interaction, IUIDropSession session) =>
        CanAcceptDrop() && session.HasConformingItems([UTTypes.Item.Identifier, UTTypes.Folder.Identifier]);

    [Export("dropInteraction:sessionDidEnter:")]
    public void SessionDidEnter(UIDropInteraction interaction, IUIDropSession session) => SetDropTarget(true);

    [Export("dropInteraction:sessionDidExit:")]
    public void SessionDidExit(UIDropInteraction interaction, IUIDropSession session) => SetDropTarget(false);

    [Export("dropInteraction:sessionDidEnd:")]
    public void SessionDidEnd(UIDropInteraction interaction, IUIDropSession session) => SetDropTarget(false);

    [Export("dropInteraction:sessionDidUpdate:")]
    public UIDropProposal SessionDidUpdate(UIDropInteraction interaction, IUIDropSession session) =>
        new(CanAcceptDrop() ? UIDropOperation.Copy : UIDropOperation.Forbidden);

    [Export("dropInteraction:performDrop:")]
    public void PerformDrop(UIDropInteraction interaction, IUIDropSession session)
    {
        SetDropTarget(false);
        var point = session.LocationInView(View!);
        var provider = session.Items
            .Select(item => item.ItemProvider)
            .FirstOrDefault(item => item.HasItemConformingTo(UTTypes.Folder.Identifier) ||
                TranslationWorkspace.IsSupportedFile(item.SuggestedName ?? string.Empty));

        if (provider is null)
        {
            var name = session.Items.FirstOrDefault()?.ItemProvider.SuggestedName ?? "This item";
            ReportDropError(TranslationWorkspace.DescribeUnsupportedFile(name));
            return;
        }

        var isFolder = provider.HasItemConformingTo(UTTypes.Folder.Identifier);
        var suggestedName = provider.SuggestedName ?? string.Empty;

        // The original path keeps the output beside the source. Finder gives it
        // when the system can open the item in place.
        provider.LoadInPlaceFileRepresentation(
            isFolder ? UTTypes.Folder.Identifier : UTTypes.Item.Identifier,
            (url, isInPlace, error) =>
            {
                try
                {
                    if (error is not null || url?.Path is not { } sourcePath)
                    {
                        throw new InvalidOperationException(
                            error?.LocalizedDescription ?? "The system did not supply the item.");
                    }

                    if (isFolder && !isInPlace)
                    {
                        // The output of a folder goes beside its sources. A
                        // temporary copy would lose it.
                        throw new InvalidOperationException(
                            "The system did not open this folder in place. Use Choose Folder instead.");
                    }

                    var path = isInPlace ? sourcePath : CopyToCache(sourcePath, suggestedName);
                    Action? release = isFolder && url.StartAccessingSecurityScopedResource()
                        ? url.StopAccessingSecurityScopedResource
                        : null;
                    BeginInvokeOnMainThread(() => Drop(new DroppedItem(path, isFolder, point, release)));
                }
                catch (Exception ex)
                {
                    BeginInvokeOnMainThread(() =>
                        ReportDropError($"Could not open the dropped item: {ex.Message}"));
                }
            });
    }

    /// <summary>The system deletes its copy after the drop, so the app keeps its own.</summary>
    static string CopyToCache(string sourcePath, string suggestedName)
    {
        var path = Path.Combine(FileSystem.CacheDirectory, suggestedName);
        File.Copy(sourcePath, path, true);
        return path;
    }
}

/// <param name="Point">The drop point in the content view.</param>
/// <param name="Release">Ends the access that the system gave to a folder.</param>
sealed record DroppedItem(string Path, bool IsFolder, CGPoint Point, Action? Release);
