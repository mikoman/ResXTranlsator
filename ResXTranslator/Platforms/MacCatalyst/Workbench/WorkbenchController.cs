using CoreGraphics;
using Foundation;
using UIKit;

namespace ResXTranslator.Workbench;

/// <summary>
/// The main window: files on the left, the light scene and the string table in
/// the center, and the engine on the right. It connects these parts to the
/// workspace.
/// </summary>
sealed class WorkbenchController : UISplitViewController
{
    const double SidebarWidth = 236;
    const double InspectorWidth = 292;
    static readonly TimeSpan ElapsedInterval = TimeSpan.FromSeconds(1);

    readonly TranslationWorkspace _workspace;
    readonly WorkbenchContentController _content;
    readonly WorkbenchSidebarController _sidebar;
    readonly WorkbenchInspectorController _inspector;
    readonly WorkbenchToolbar _toolbar;
    NSTimer? _elapsedTimer;
    WorkspaceResult? _result;
    bool _isInspectorShown;
    bool _isPicking;

    // Each panel is created once. A UIKit event keeps its controller in memory, so
    // a new panel for each use would add up.
    LanguagePaletteController? _palette;
    EnginePanelController? _enginePanel;

    public WorkbenchController(TranslationWorkspace workspace)
        : base(UISplitViewControllerStyle.DoubleColumn)
    {
        _workspace = workspace;
        _content = new WorkbenchContentController
        {
            ChooseFile = OpenFile,
            ChooseFolder = OpenFolder,
            ChooseLanguage = ChooseLanguage,
            CanAcceptDrop = () => !_workspace.IsBusy,
            Drop = item => _ = LoadDropAsync(item),
            ReportDropError = message => ShowError("Couldn't open that", message)
        };
        _sidebar = new WorkbenchSidebarController
        {
            SelectSection = section => _content.Table.ScrollToSection(section),
            Reveal = RevealInFinder
        };
        _inspector = new WorkbenchInspectorController(workspace)
        {
            OpenEngine = ShowEngine
        };
        _toolbar = new WorkbenchToolbar(this);
    }

    /// <summary>The open window, for the commands in the menu bar.</summary>
    public static WorkbenchController? Current { get; private set; }

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        Current = this;
        PrimaryBackgroundStyle = UISplitViewControllerBackgroundStyle.Sidebar;
        PreferredSplitBehavior = UISplitViewControllerSplitBehavior.Tile;
        PreferredDisplayMode = UISplitViewControllerDisplayMode.SecondaryOnly;
        PreferredPrimaryColumnWidth = (nfloat)SidebarWidth;
        MinimumPrimaryColumnWidth = 190;
        MaximumPrimaryColumnWidth = 340;
        SetViewController(Wrap(_sidebar), UISplitViewControllerColumn.Primary);
        SetViewController(Wrap(_content), UISplitViewControllerColumn.Secondary);

        if (OperatingSystem.IsMacCatalystVersionAtLeast(26))
        {
            PreferredInspectorColumnWidth = (nfloat)InspectorWidth;
            MinimumInspectorColumnWidth = 260;
            MaximumInspectorColumnWidth = 380;
            SetViewController(Wrap(_inspector), UISplitViewControllerColumn.Inspector);
            HideColumn(UISplitViewControllerColumn.Inspector);
        }
        else
        {
            _content.AttachInspector(_inspector, InspectorWidth);
        }

        _workspace.Restore();
        _workspace.ProviderChanged += OnProviderChanged;
        _workspace.SettingsChanged += OnSettingsChanged;
        _workspace.SourceChanged += OnSourceChanged;
        _workspace.LanguageChanged += OnLanguageChanged;
        _workspace.ActivityChanged += OnActivityChanged;
        _workspace.ProgressChanged += RenderProgress;
        _workspace.BatchChanged += OnBatchChanged;
        RenderSlabs();
        OnProviderChanged();
        OnSettingsChanged();
    }

    /// <summary>The split view adds a navigation bar to a bare controller.</summary>
    static UINavigationController Wrap(UIViewController controller)
    {
        var navigation = new UINavigationController(controller);
        navigation.SetNavigationBarHidden(true, false);
        return navigation;
    }

    public void AttachToolbar(UIWindowScene scene)
    {
        _toolbar.Attach(scene);
        RenderWindow();
    }

    public async Task StartAsync()
    {
        if (await _workspace.ConnectSavedProviderAsync() is { } error)
        {
            ShowError("The saved key is not available", error);
        }
    }

    // --------------------------------------------------------------- Workspace

    void OnProviderChanged()
    {
        _content.Stage.IsEngineReady = _workspace is { HasConnection: true, IsModelVerified: true, IsModelUnavailable: false };
        _inspector.RenderProvider();
        RenderLimit();
        RenderCapsule();
    }

    void OnSettingsChanged()
    {
        _inspector.RenderSettings();
        RenderLimit();
    }

    void RenderLimit() => _content.Stage.RequestLimit = _workspace.EffectiveConcurrency;

    void OnSourceChanged()
    {
        _content.Table.SetSections(_workspace.Sections, !_workspace.IsBusy);
        _sidebar.SetSections(_workspace.Sections);
        RenderSlabs();

        if (_workspace.IsBusy)
        {
            // A file changed on disk after it was opened. The run uses the new text.
            _content.Table.BeginRun();
            return;
        }

        ClearResult();
        _content.Stage.HasSource = _workspace.HasSource;
        _content.SetEmpty(false, true);
        ShowColumns();
        RenderCapsule();
        RenderWindow();
    }

    void OnLanguageChanged()
    {
        RenderSlabs();

        if (_workspace.IsBusy)
        {
            return;
        }

        ClearResult();
        _content.Table.SetLanguage(_workspace.Language);
        _sidebar.ClearResult();
        _content.Stage.RedrawTarget();
        RenderCapsule();
    }

    void OnActivityChanged()
    {
        var isBusy = _workspace.IsBusy;
        RenderWindow();

        if (!isBusy)
        {
            _elapsedTimer?.Invalidate();
            _elapsedTimer = null;
            _content.Stage.IsRunning = false;
            _content.Stage.ClearStrands();
            return;
        }

        ClearResult();
        _content.Stage.IsRunning = true;
        _content.Stage.Turn();

        if (_workspace.Activity == WorkspaceActivity.Translating)
        {
            _content.Table.BeginRun();
            _sidebar.BeginRun();
            _inspector.ShowActivity();
        }

        _content.Capsule.ShowRun(_workspace.Cancel);
        RenderProgress();
        _elapsedTimer = NSTimer.CreateRepeatingScheduledTimer(ElapsedInterval, _ => RenderProgress());
    }

    void OnBatchChanged(BatchUpdate update)
    {
        _content.Table.Apply(update);
        _content.Stage.SetStrand(
            update.Slot,
            update.Stage != BatchStage.Completed,
            update.Stage == BatchStage.Retrying);

        if (update.Stage == BatchStage.Completed)
        {
            _content.Stage.Turn();
            _sidebar.AddCompleted(update.SectionIndex, update.Inputs.Count);
        }
    }

    void RenderProgress()
    {
        if (!_workspace.IsBusy)
        {
            return;
        }

        var elapsed = TranslationWorkspace.FormatRunDuration(_workspace.Elapsed);

        if (_workspace.Activity == WorkspaceActivity.Exporting)
        {
            _content.Capsule.UpdateRun("Exporting", elapsed, 0, true);
            return;
        }

        _inspector.RenderActivity();

        if (_workspace.Progress is not { } progress)
        {
            _content.Capsule.UpdateRun(_workspace.StatusMessage, elapsed, _content.Capsule.Progress, _workspace.IsCancelling);
            return;
        }

        var active = _workspace.ActiveRequests.Count();
        var detail = _workspace.IsCancelling
            ? $"Stopping · {elapsed}"
            : $"{active:N0} active {(active == 1 ? "request" : "requests")} · {elapsed}";
        _content.Capsule.UpdateRun(
            $"{progress.Completed:N0} of {progress.Total:N0} strings",
            detail,
            progress.Total <= 0 ? 0 : progress.Completed / progress.Total,
            _workspace.IsCancelling);
    }

    // ------------------------------------------------------------------ Render

    void RenderSlabs()
    {
        if (_workspace.SourcePath is { } path)
        {
            var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
            _content.SourceSlab.SetText(name, DescribeSource(), "Source");
        }

        if (_workspace.Language is { } language)
        {
            var detail = _workspace.IsLanguageInDocument && !_workspace.IsBusy && _result is null
                ? "Already in this spreadsheet"
                : string.Equals(language.NativeName, language.DisplayName, StringComparison.Ordinal)
                    ? language.ColumnHeader
                    : $"{language.DisplayName} · {language.ColumnHeader}";
            _content.TargetSlab.SetText(language.NativeName, detail, "Target language");
        }
        else
        {
            _content.TargetSlab.SetText(
                "Choose a language",
                $"{LanguageCatalog.All.Length:N0} languages and regional variants",
                "Target language");
        }

        _content.RefreshSlabs();
    }

    string DescribeSource()
    {
        var files = _workspace.Sections.Count;
        var strings = _workspace.EntryCount;
        var count = $"{strings:N0} {(strings == 1 ? "string" : "strings")}";

        return _workspace.SourceKind switch
        {
            WorkspaceSourceKind.Folder when files == 0 => "No source RESX files",
            WorkspaceSourceKind.Folder => $"{files:N0} RESX {(files == 1 ? "file" : "files")} · {count}",
            WorkspaceSourceKind.Spreadsheet when _workspace.Document?.LanguageHeaders is { Count: > 0 } languages =>
                languages.Count <= 4
                    ? $"{count} · has {string.Join(", ", languages)}"
                    : $"{count} · has {languages.Count} languages",
            _ => count
        };
    }

    void RenderWindow()
    {
        if (View?.Window?.WindowScene is { } scene)
        {
            scene.Title = _workspace.SourcePath is { } path
                ? Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar))
                : "ResXTranslator";

            if (scene.Titlebar is { } titlebar)
            {
                // The source slab shows the name. The window menu still uses the title.
                titlebar.TitleVisibility = _workspace.SourcePath is null
                    ? UITitlebarTitleVisibility.Visible
                    : UITitlebarTitleVisibility.Hidden;
            }
        }

        _toolbar.SetState(!_workspace.IsBusy, _workspace.CanExport);
        UIMenuSystem.MainSystem.SetNeedsRevalidate();
    }

    /// <summary>The capsule always offers the next step that a translation needs.</summary>
    void RenderCapsule()
    {
        if (_workspace.IsBusy || _result is not null)
        {
            return;
        }

        var strings = _workspace.EntryCount;
        var (title, symbol, action) = _workspace.NextStep switch
        {
            WorkspaceStep.ChooseSource => ("Choose Another Folder", "folder", OpenFolder),
            WorkspaceStep.ChooseLanguage => (
                _workspace.Language is null ? "Choose a Language" : "Choose Another Language",
                "globe",
                ChooseLanguage),
            WorkspaceStep.Connect => ("Connect an Engine", "bolt.horizontal", ShowEngine),
            WorkspaceStep.ChooseModel => (
                _workspace.Model is null || _workspace.IsModelUnavailable ? "Choose a Model" : "Test the Model",
                "cpu",
                ShowEngine),
            _ => (
                $"Translate {strings:N0} {(strings == 1 ? "String" : "Strings")}",
                "sparkles",
                (Action)Translate)
        };
        _content.Capsule.ShowAction(title, symbol, action);
    }

    // ------------------------------------------------------------------ Result

    /// <summary>
    /// Removes the message only. The translations and the saved files stay until
    /// the source or the language changes, or the next run starts.
    /// </summary>
    void ClearResult()
    {
        if (_result is null)
        {
            return;
        }

        _result = null;
        _content.Stage.IsFailed = false;

        if (!_workspace.IsBusy)
        {
            _inspector.ShowSetup();
        }
    }

    void DismissResult()
    {
        ClearResult();
        RenderSlabs();
        RenderCapsule();
    }

    void ShowResult(WorkspaceResult result, bool isTranslation)
    {
        _result = result;
        var actions = new List<(string, Action)>();
        var title = result.Title;
        var detail = (result.Detail ?? string.Empty).Replace(Environment.NewLine, " ", StringComparison.Ordinal);

        switch (result.Outcome)
        {
            case WorkspaceOutcome.Succeeded:
                _content.Stage.Flash(1);
                actions.Add(("Show in Finder", () => RevealInFinder(result.Files[0])));

                if (detail.Length == 0)
                {
                    detail = $"Saved as {Path.GetFileName(result.Files[0])}";
                }

                break;
            case WorkspaceOutcome.Cancelled:
                title = "Translation stopped";
                detail = $"Nothing was saved. It ran for {TranslationWorkspace.FormatRunDuration(_workspace.Elapsed)}.";
                actions.Add(("Try Again", Translate));
                break;
            default:
                _content.Stage.IsFailed = true;

                if (isTranslation)
                {
                    actions.Add(("Open Log", OpenLog));
                    actions.Add(("Try Again", Translate));
                }

                break;
        }

        if (isTranslation)
        {
            _sidebar.EndRun(result);

            if (result.Summary is { } summary)
            {
                _inspector.ShowSummary(summary);
            }
            else
            {
                _content.Table.Dissolve();
                _inspector.ShowSetup();
            }
        }
        else
        {
            _sidebar.AddOutputs(result.Files);
        }

        ShowSidebarForOutputs(result);
        _content.Capsule.ShowResult(result.Outcome, title, detail, actions, DismissResult);
    }

    void ShowError(string title, string message)
    {
        if (_content.IsEmpty || _workspace.IsBusy)
        {
            // The capsule is hidden with no source, and a run needs it for Stop.
            var alert = UIAlertController.Create(title, message, UIAlertControllerStyle.Alert);
            alert.AddAction(UIAlertAction.Create("OK", UIAlertActionStyle.Default, null));
            GetPresenter().PresentViewController(alert, true, null);
            return;
        }

        _result = new WorkspaceResult(WorkspaceOutcome.Failed, title, message, []);
        _content.Stage.IsFailed = true;
        _content.Capsule.ShowResult(WorkspaceOutcome.Failed, title, message, [], DismissResult);
    }

    UIViewController GetPresenter()
    {
        UIViewController controller = this;

        while (controller.PresentedViewController is { IsBeingDismissed: false } presented)
        {
            controller = presented;
        }

        return controller;
    }

    // ----------------------------------------------------------------- Columns

    void ShowColumns()
    {
        SetInspector(true);

        if (_workspace.Sections.Count > 1)
        {
            ShowColumn(UISplitViewControllerColumn.Primary);
        }
    }

    /// <summary>One source file needs no list. Its saved file does.</summary>
    void ShowSidebarForOutputs(WorkspaceResult result)
    {
        if (result.Files.Count > 0)
        {
            ShowColumn(UISplitViewControllerColumn.Primary);
        }
    }

    public void ToggleSidebar()
    {
        if (DisplayMode == UISplitViewControllerDisplayMode.SecondaryOnly)
        {
            ShowColumn(UISplitViewControllerColumn.Primary);
        }
        else
        {
            HideColumn(UISplitViewControllerColumn.Primary);
        }
    }

    public void ToggleInspector() => SetInspector(!IsInspectorShown);

    bool IsInspectorShown => OperatingSystem.IsMacCatalystVersionAtLeast(26)
        ? IsShowingColumn(UISplitViewControllerColumn.Inspector)
        : _isInspectorShown;

    void SetInspector(bool isShown)
    {
        _isInspectorShown = isShown;

        if (!OperatingSystem.IsMacCatalystVersionAtLeast(26))
        {
            _content.ShowInspector(isShown);
        }
        else if (isShown)
        {
            ShowColumn(UISplitViewControllerColumn.Inspector);
        }
        else
        {
            HideColumn(UISplitViewControllerColumn.Inspector);
        }
    }

    // ---------------------------------------------------------------- Commands

    /// <summary>False while a panel is open. The menu bar still works then.</summary>
    bool IsInFront => PresentedViewController is null or { IsBeingDismissed: true };

    public bool CanTranslate => IsInFront && _workspace.CanTranslate;

    public bool CanStop => _workspace.CanCancel;

    public bool CanChange => IsInFront && !_workspace.IsBusy;

    public bool CanExport => IsInFront && _workspace.CanExport;

    public void OpenFile() => _ = PickAsync(async () =>
    {
        var file = await FilePicker.Default.PickAsync(new PickOptions
        {
            PickerTitle = "Select a RESX, Excel, or CSV file"
        });

        if (file is not null)
        {
            await _workspace.LoadFileAsync(file.FullPath);
            RippleFromCenter();
        }
    });

    public void OpenFolder() => _ = PickAsync(async () =>
    {
        if (await FolderPickerService.PickAsync() is { } folder)
        {
            await LoadFolderAsync(folder);
            RippleFromCenter();
        }
    });

    async Task PickAsync(Func<Task> load)
    {
        if (_workspace.IsBusy || _isPicking)
        {
            return;
        }

        _isPicking = true;

        try
        {
            await load();
        }
        catch (Exception ex)
        {
            ShowError("Couldn't open that", ex.Message);
        }
        finally
        {
            _isPicking = false;
        }
    }

    async Task LoadFolderAsync(PickedFolder folder)
    {
        await _workspace.LoadFolderAsync(folder);

        if (!_workspace.HasSource)
        {
            ShowError("No source files", "This folder does not contain any source RESX files.");
        }
    }

    async Task LoadDropAsync(DroppedItem item)
    {
        if (_workspace.IsBusy || _isPicking)
        {
            item.Release?.Invoke();
            return;
        }

        await PickAsync(async () =>
        {
            if (item.IsFolder)
            {
                await LoadFolderAsync(new PickedFolder(item.Path, item.Release));
            }
            else
            {
                await _workspace.LoadFileAsync(item.Path);
            }

            _content.Stage.Ripple(item.Point);
        });
    }

    void RippleFromCenter() => _content.Stage.Ripple(_content.Stage.LensCenter);

    public void ChooseLanguage()
    {
        if (!CanChange || PresentedViewController is not null)
        {
            return;
        }

        var palette = _palette ??= new LanguagePaletteController(_workspace.SelectLanguage);
        palette.Prepare(_workspace.Language?.ColumnHeader, _workspace.Document?.LanguageHeaders);

        if (palette.PopoverPresentationController is { } popover)
        {
            UIView source = _content.IsEmpty ? _content.Stage : _content.TargetSlab;
            popover.SourceView = source;
            popover.SourceRect = _content.IsEmpty
                ? new CGRect(_content.Stage.LensCenter, new CGSize(1, 1))
                : source.Bounds;
            popover.PermittedArrowDirections = UIPopoverArrowDirection.Up;
        }

        PresentViewController(palette, true, null);
    }

    public void ShowEngine()
    {
        if (CanChange && PresentedViewController is null)
        {
            _enginePanel ??= new EnginePanelController(_workspace, RenderCapsule);
            PresentViewController(_enginePanel, true, null);
        }
    }

    public void Translate()
    {
        // "Try Again" stays in the capsule, so the state can change before a click.
        if (CanTranslate)
        {
            _ = RunAsync(_workspace.TranslateAsync, true);
        }
        else if (!_workspace.IsBusy)
        {
            DismissResult();
        }
    }

    public void Stop() => _workspace.Cancel();

    public void Export(string extension)
    {
        if (CanExport)
        {
            _ = RunAsync(() => _workspace.ExportAsync(extension), false);
        }
    }

    /// <summary>The workspace reports its own errors. This covers the display of a result.</summary>
    async Task RunAsync(Func<Task<WorkspaceResult>> run, bool isTranslation)
    {
        try
        {
            ShowResult(await run(), isTranslation);
        }
        catch (Exception ex)
        {
            AppDiagnostics.WriteException("Workbench", "Could not show the result", ex);
            ShowError("The result did not display", ex.Message);
        }
    }

    static void RevealInFinder(string path)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } directory)
        {
            UIApplication.SharedApplication.OpenUrl(
                NSUrl.CreateFileUrl(directory, true, null),
                new UIApplicationOpenUrlOptions(),
                null);
        }
    }

    public async void OpenLog()
    {
        AppDiagnostics.EnsureLogExists();

        try
        {
            await Launcher.Default.OpenAsync(new OpenFileRequest(
                "ResXTranslator diagnostics",
                new ReadOnlyFile(AppDiagnostics.LogPath)));
        }
        catch (Exception ex)
        {
            AppDiagnostics.WriteException("Diagnostics", "Could not open log", ex);
            ShowError("The log did not open", $"The log is at {AppDiagnostics.LogPath}");
        }
    }
}
