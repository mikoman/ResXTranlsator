using ResXTranslator.Controls;

namespace ResXTranslator;

/// <summary>
/// The Windows interface. The Mac interface is in Platforms/MacCatalyst/Workbench.
/// </summary>
public partial class MainPage : ContentPage
{
    readonly TranslationWorkspace _workspace;
    bool _initialized;
    IDispatcherTimer? _progressTimer;
    string _progressMessage = "Preparing source";
    string _progressDetail = "Inspecting the selected input";

    internal MainPage(TranslationWorkspace workspace)
    {
        _workspace = workspace;
        _workspace.Restore();
        InitializeComponent();
        RenderLanguageState();
        RenderSourceRow();
        RenderProviderState();
        RenderTranslationSettings();
        UpdateActionState();

        _workspace.ProviderChanged += OnProviderChanged;
        _workspace.SettingsChanged += RenderTranslationSettings;
        _workspace.SourceChanged += OnSourceChanged;
        _workspace.LanguageChanged += OnLanguageChanged;
        _workspace.ActivityChanged += RenderActivity;
        _workspace.ProgressChanged += RenderParallelProgress;
        Loaded += OnLoaded;
    }

    public Dictionary<string, string> ReadResXFile(string path) => new ResXParser().ReadResXFile(path);

    public void WriteResXFile(string path, Dictionary<string, string> values) =>
        new ResXParser().WriteResXFile(path, values);

    // ------------------------------------------------------------ LLM provider

    async void OnLoaded(object? sender, EventArgs e)
    {
        WindowGeometry.ApplyOnce(Window);

        if (_initialized)
        {
            return;
        }

        _initialized = true;
        await InitializeProviderAsync();
    }

    async Task InitializeProviderAsync()
    {
        if (await _workspace.ConnectSavedProviderAsync() is { } error)
        {
            ShowError(error);
        }
    }

    void OnProviderChanged()
    {
        RenderProviderState();
        UpdateActionState();
    }

    async void OnChooseProviderClicked(object? sender, EventArgs e)
    {
        if (_workspace.IsBusy)
        {
            return;
        }

        var page = new LlmProviderPage(_workspace.Providers, _workspace.Provider.Id);
        await Navigation.PushModalAsync(page);

        if (await page.Completion is not { } providerId)
        {
            return;
        }

        if (await _workspace.SelectProviderAsync(providerId) is { } error)
        {
            ShowError(error);
        }
    }

    async void OnManageAccountClicked(object? sender, EventArgs e)
    {
        if (_workspace.IsBusy)
        {
            return;
        }

        var page = new LlmConnectionPage(
            _workspace.Client,
            _workspace.Provider,
            _workspace.Endpoint,
            _workspace.ApiKey,
            _workspace.Concurrency,
            _workspace.ConnectionState);
        await Navigation.PushModalAsync(page);
        var result = await page.Completion;

        switch (result.Outcome)
        {
            case LlmConnectionOutcome.Connected:
                _workspace.ApplyConnection(result.Endpoint ?? _workspace.Endpoint, result.ApiKey);

                try
                {
                    await _workspace.RefreshModelsAsync();
                }
                catch (Exception ex)
                {
                    ShowError($"Connected, but the model catalog could not be loaded: {ex.Message}");
                }

                break;
            case LlmConnectionOutcome.Removed:
                _workspace.ClearConnection();
                break;
        }
    }

    async void OnChooseModelClicked(object? sender, EventArgs e)
    {
        if (_workspace.IsBusy || !_workspace.HasConnection)
        {
            return;
        }

        var page = new LlmModelPage(
            _workspace.Client,
            _workspace.Provider,
            _workspace.Profile,
            _workspace.Models,
            _workspace.Model?.Id);
        await Navigation.PushModalAsync(page);

        if (await page.Completion is { } model)
        {
            _workspace.SelectTestedModel(model);
        }
    }

    async void OnEditSettingsClicked(object? sender, EventArgs e)
    {
        if (_workspace.IsBusy)
        {
            return;
        }

        var generatorModel = _workspace.CanDraftInstructions ? _workspace.Model : null;
        var page = new TranslationSettingsPage(
            _workspace.Client,
            _workspace.Provider,
            _workspace.DomainInstructions,
            _workspace.Concurrency,
            generatorModel is null ? null : _workspace.Profile,
            generatorModel);
        await Navigation.PushModalAsync(page);

        if (await page.Completion is { } result)
        {
            _workspace.SaveDomainInstructions(result.DomainInstructions);
            _workspace.SaveConcurrency(result.Concurrency);
        }
    }

    void RenderTranslationSettings()
    {
        var domain = string.Equals(
            _workspace.DomainInstructions,
            LlmSettings.DefaultDomainInstructions,
            StringComparison.Ordinal)
                ? "Default domain"
                : "Custom domain";
        SettingsSummaryLabel.Text = $"{domain} · {_workspace.Concurrency:N0} max";
        SemanticProperties.SetDescription(
            SettingsSummaryLabel,
            $"{domain}. Maximum {_workspace.Concurrency:N0} concurrent {_workspace.Provider.Name} requests.");
    }

    void RenderProviderState()
    {
        var (symbol, lightColor, darkColor, status) = _workspace.ConnectionState switch
        {
            LlmConnectionState.Checking =>
                ("arrow.triangle.2.circlepath", "SecondaryLabelLight", "SecondaryLabelDark", "Checking…"),
            LlmConnectionState.Connected =>
                ("checkmark.circle.fill", "SuccessLight", "SuccessDark", "Connected"),
            LlmConnectionState.Unverified =>
                ("wifi.exclamationmark", "WarningLight", "WarningDark", "Couldn't verify"),
            LlmConnectionState.NeedsAttention =>
                ("exclamationmark.triangle.fill", "DangerLight", "DangerDark", "Needs attention"),
            _ => ("key.fill", "SecondaryLabelLight", "SecondaryLabelDark", "Not connected")
        };

        AccountIcon.Symbol = symbol;
        AccountIcon.SetAppTheme(
            SymbolImage.TintProperty,
            Resource<Color>(lightColor),
            Resource<Color>(darkColor));
        AccountStatusLabel.Text = status;
        ProviderNameLabel.Text = _workspace.Provider.Name;

        if (!_workspace.HasConnection)
        {
            ModelNameLabel.Text = "Connect first";
            ModelIdLabel.IsVisible = false;
        }
        else if (_workspace.Model is not { } model)
        {
            ModelNameLabel.Text = "No model selected";
            ModelIdLabel.IsVisible = false;
        }
        else
        {
            ModelNameLabel.Text = _workspace.IsModelUnavailable
                ? "Model unavailable"
                : _workspace.IsModelVerified
                    ? model.Name
                    : "Model test required";
            ModelIdLabel.Text = _workspace.IsModelVerified
                ? model.Id
                : $"{model.Id} · strict schema not verified";
            ModelIdLabel.IsVisible = true;
        }
    }

    // -------------------------------------------------------------- Languages

    void OnLanguageChanged()
    {
        RenderLanguageState();
        UpdateActionState();
    }

    void RenderLanguageState()
    {
        if (_workspace.Language is not { } language)
        {
            LanguageNameLabel.Text = "No language selected";
            LanguageCodeLabel.IsVisible = false;
            return;
        }

        LanguageNameLabel.Text = _workspace.IsLanguageInDocument
            ? "Already in spreadsheet"
            : language.DisplayName;
        LanguageCodeLabel.Text = language.ColumnHeader;
        LanguageCodeLabel.IsVisible = true;
    }

    async void OnChooseLanguageClicked(object? sender, EventArgs e)
    {
        if (_workspace.IsBusy)
        {
            return;
        }

        var page = new LanguageSelectionPage(
            _workspace.Language?.ColumnHeader,
            _workspace.Document?.LanguageHeaders);
        await Navigation.PushModalAsync(page);

        if (await page.Completion is { } language)
        {
            _workspace.SelectLanguage(language);
        }
    }

    // ------------------------------------------------------------- Source file

    async void OnFilePickerButtonClicked(object? sender, EventArgs e)
    {
        if (_workspace.IsBusy)
        {
            return;
        }

        try
        {
            var result = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "Select a RESX, Excel, or CSV file"
            });

            if (result is null)
            {
                return;
            }

            await LoadSourceFileAsync(result.FullPath);
        }
        catch (Exception ex)
        {
            ShowError($"Could not open the selected file: {ex.Message}");
        }
    }

    async void OnFolderPickerButtonClicked(object? sender, EventArgs e)
    {
        if (_workspace.IsBusy)
        {
            return;
        }

        try
        {
            if (await FolderPickerService.PickAsync() is not { } pickedFolder)
            {
                return;
            }

            await _workspace.LoadFolderAsync(pickedFolder);

            if (!_workspace.HasSource)
            {
                ShowError("This folder does not contain any source RESX files.");
            }
        }
        catch (Exception ex)
        {
            ShowError($"Could not open the selected folder: {ex.Message}");
        }
    }

    /// <summary>
    /// Single entry point for both the file picker and a file drop, so the two
    /// paths cannot drift apart.
    /// </summary>
    async Task LoadSourceFileAsync(string fullPath)
    {
        if (!TranslationWorkspace.IsSupportedFile(fullPath))
        {
            ShowError(TranslationWorkspace.DescribeUnsupportedFile(fullPath));
            return;
        }

        await _workspace.LoadFileAsync(fullPath);
    }

    void OnSourceChanged()
    {
        RenderSourceRow();
        RenderLanguageState();
        UpdateActionState();

        if (!_workspace.IsBusy)
        {
            ClearStatus();
        }
    }

    void RenderSourceRow()
    {
        if (_workspace.SourcePath is not { } path)
        {
            SourceIcon.Symbol = "doc.badge.plus";
            SourceTitleLabel.Text = "No file selected";
            SourceSubtitleLabel.Text = "RESX, Excel or CSV — or drag one here";
            SourceSubtitleLabel.IsVisible = true;
            SourceSeparator.IsVisible = false;
            SourceDetailLabel.IsVisible = false;
            PickFileButton.Text = "Choose File…";
            PickFolderButton.Text = "Choose Folder…";
            return;
        }

        if (_workspace.SourceKind == WorkspaceSourceKind.Folder)
        {
            var fileCount = _workspace.Sections.Count;
            SourceIcon.Symbol = "folder.fill";
            SourceTitleLabel.Text = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
            SourceSubtitleLabel.IsVisible = false;
            SourceSeparator.IsVisible = true;
            SourceDetailLabel.Text = fileCount == 0
                ? "No source RESX files found"
                : $"{fileCount:N0} RESX {(fileCount == 1 ? "file" : "files")}  ·  scans subfolders  ·  saves beside each source";
            SourceDetailLabel.IsVisible = true;
            PickFileButton.Text = "Choose File…";
            PickFolderButton.Text = "Change Folder…";
            return;
        }

        SourceIcon.Symbol = "doc.text.fill";
        SourceTitleLabel.Text = Path.GetFileName(path);
        SourceSubtitleLabel.IsVisible = false;

        var facts = new List<string>();

        if (_workspace.Document is { } document)
        {
            facts.Add($"{document.EntryCount} {(document.EntryCount == 1 ? "row" : "rows")}");

            if (document.LanguageHeaders.Count > 0)
            {
                facts.Add($"already has {string.Join(", ", document.LanguageHeaders)}");
            }
        }
        else if (_workspace.Sections is [{ ReadError: null } section])
        {
            var count = section.Entries.Count;
            facts.Add($"{count} {(count == 1 ? "entry" : "entries")}");
        }

        facts.Add($"saves to {TranslationWorkspace.DescribeFolder(TranslationWorkspace.GetOutputDirectory(path))}");

        SourceDetailLabel.Text = string.Join("  ·  ", facts);
        SourceSeparator.IsVisible = true;
        SourceDetailLabel.IsVisible = true;
        PickFileButton.Text = "Change File…";
        PickFolderButton.Text = "Choose Folder…";
    }

    // --------------------------------------------------------------- File drop

    void OnSourceDragOver(object? sender, DragEventArgs e)
    {
        if (_workspace.IsBusy)
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }

        e.AcceptedOperation = DataPackageOperation.Copy;
        SourceCard.Stroke = (Color)(Application.Current?.RequestedTheme == AppTheme.Dark
            ? Application.Current.Resources["AccentTextDark"]
            : Application.Current?.Resources["AccentTextLight"] ?? Colors.Transparent);
        SourceCard.StrokeThickness = 2;
    }

    void OnSourceDragLeave(object? sender, DragEventArgs e) => ResetDropHighlight();

    void ResetDropHighlight()
    {
        SourceCard.StrokeThickness = 1;
        SourceCard.Stroke = (Color)(Application.Current?.RequestedTheme == AppTheme.Dark
            ? Application.Current.Resources["SeparatorDark"]
            : Application.Current?.Resources["SeparatorLight"] ?? Colors.Transparent);
    }

    /// <summary>
    /// A Finder drag arrives with an empty DataPackage — the payload is on the
    /// native drop session, which MAUI surfaces through PlatformArgs.
    /// </summary>
    void OnSourceDrop(object? sender, DropEventArgs e)
    {
        ResetDropHighlight();

        if (_workspace.IsBusy)
        {
            return;
        }

#if MACCATALYST
        var session = e.PlatformArgs?.DropSession;

        if (session is null)
        {
            return;
        }

        e.Handled = true;

        foreach (var item in session.Items)
        {
            var provider = item.ItemProvider;
            var suggestedName = provider.SuggestedName ?? string.Empty;
            var extension = Path.GetExtension(suggestedName).ToLowerInvariant();

            if (extension is not (".resx" or ".csv" or ".xlsx"))
            {
                continue;
            }

            // The URL is valid only inside the completion block, so copy there.
            provider.LoadFileRepresentation(
                UniformTypeIdentifiers.UTTypes.Item.Identifier,
                (url, error) =>
                {
                    if (error is not null || url?.Path is not { } sourcePath)
                    {
                        return;
                    }

                    string workingPath;

                    try
                    {
                        if (File.Exists(sourcePath))
                        {
                            workingPath = Path.Combine(FileSystem.CacheDirectory, suggestedName);
                            File.Copy(sourcePath, workingPath, overwrite: true);
                        }
                        else
                        {
                            return;
                        }
                    }
                    catch (Exception)
                    {
                        return;
                    }

                    // Completions arrive off the main thread.
                    Dispatcher.Dispatch(async () =>
                    {
                        try
                        {
                            await LoadSourceFileAsync(workingPath);
                        }
                        catch (Exception ex)
                        {
                            ShowError($"Could not open the dropped file: {ex.Message}");
                        }
                    });
                });

            return;
        }
#endif
    }

    // --------------------------------------------------------------- Translate

    async void OnTranslateButtonClicked(object? sender, EventArgs e) =>
        await RunAsync(_workspace.TranslateAsync);

    /// <summary>The workspace reports its own errors. This covers the display of a result.</summary>
    async Task RunAsync(Func<Task<WorkspaceResult>> run)
    {
        try
        {
            ShowResult(await run());
        }
        catch (Exception ex)
        {
            AppDiagnostics.WriteException("Translation", "Could not show the result", ex);
            ShowError(ex.Message);
        }
    }

    void OnCancelTranslationClicked(object? sender, EventArgs e)
    {
        CancelTranslationButton.IsEnabled = false;
        _workspace.Cancel();
    }

    async void OnRevealLogClicked(object? sender, EventArgs e)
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

            if (_workspace.IsBusy)
            {
                SetProgressState(
                    _progressMessage,
                    $"The diagnostics log could not be opened. It is stored at {AppDiagnostics.LogPath}");
            }
            else
            {
                ShowError($"The diagnostics log could not be opened. It is stored at {AppDiagnostics.LogPath}");
            }
        }
    }

    static string BuildUsageSummary(RunSummary summary)
    {
        var usage = summary.Usage;
        var reasoning = usage.ReasoningTokens > 0
            ? $"  ·  {usage.ReasoningTokens:N0} reasoning excluded"
            : string.Empty;
        return $"{summary.ModelName}  ·  {usage.PromptTokens:N0} input  ·  " +
            $"{usage.CompletionTokens:N0} output{reasoning}  ·  {usage.TotalTokens:N0} total tokens  ·  " +
            $"{summary.ParallelRequestLimit:N0} parallel";
    }

    // ------------------------------------------------------------------ Export

    async void OnSaveToExcelButtonClicked(object? sender, EventArgs e) =>
        await RunAsync(() => _workspace.ExportAsync(".xlsx"));

    async void OnSaveToCsvButtonClicked(object? sender, EventArgs e) =>
        await RunAsync(() => _workspace.ExportAsync(".csv"));

    // ------------------------------------------------------------------- State

    void RenderActivity()
    {
        var busy = _workspace.IsBusy;
        PickFileButton.IsEnabled = !busy;
        PickFolderButton.IsEnabled = !busy;
        ProgressGroup.IsVisible = busy;
        CancelTranslationButton.IsVisible = _workspace.CanCancel;
        CancelTranslationButton.IsEnabled = _workspace.CanCancel;

        if (busy)
        {
            ResultGroup.IsVisible = false;
            StatusBlock.IsVisible = true;
            SetProgress(0);
            SetProgressState(_workspace.StatusMessage, _workspace.StatusDetail);
            StartProgressFeedback();
            Dispatcher.Dispatch(async () => await MainScrollView.ScrollToAsync(
                ProgressGroup,
                ScrollToPosition.MakeVisible,
                true));
        }
        else
        {
            StopProgressFeedback();
        }

        UpdateActionState();
    }

    /// <summary>
    /// Actions are enabled by what the app actually has, not merely by whether a
    /// job is running: Translate needs a file, usable account and available model.
    /// </summary>
    void UpdateActionState()
    {
        var busy = _workspace.IsBusy;
        ManageAccountButton.IsEnabled = !busy;
        ChooseProviderButton.IsEnabled = !busy;
        ChooseModelButton.IsEnabled = !busy && _workspace.HasConnection;
        ChooseLanguageButton.IsEnabled = !busy;
        EditSettingsButton.IsEnabled = !busy;
        TranslateButton.IsEnabled = _workspace.CanTranslate;
        ExportButton.IsEnabled = _workspace.CanExport;
        ExportCsvButton.IsEnabled = _workspace.CanExport;
    }

    void SetProgress(double fraction)
    {
        var clamped = Math.Clamp(fraction, 0d, 1d);
        ProgressTrack.ColumnDefinitions[0].Width = new GridLength(clamped, GridUnitType.Star);
        ProgressTrack.ColumnDefinitions[1].Width = new GridLength(1 - clamped, GridUnitType.Star);
    }

    void SetProgressState(string message, string detail)
    {
        _progressMessage = message;
        _progressDetail = detail;
        RenderProgressMessage();
    }

    void RenderProgressMessage()
    {
        ProgressLabel.Text = _progressMessage;
        ElapsedTimeLabel.Text = $"Elapsed {TranslationWorkspace.FormatRunDuration(_workspace.Elapsed)}";
        SemanticProperties.SetDescription(
            ElapsedTimeLabel,
            $"Total operation elapsed time {TranslationWorkspace.FormatRunDuration(_workspace.Elapsed)}");
        ProgressDetailLabel.Text = _progressDetail;
        SemanticProperties.SetDescription(
            ProgressDetailLabel,
            $"{_progressMessage}. {ProgressDetailLabel.Text}");
    }

    void RenderParallelProgress()
    {
        if (_workspace.Progress is not { } progress)
        {
            SetProgressState(_workspace.StatusMessage, _workspace.StatusDetail);
            return;
        }

        if (_workspace.IsCancelling)
        {
            SetProgressState(_progressMessage, _workspace.StatusDetail);
            return;
        }

        SetProgress(progress.Total <= 0 ? 0 : progress.Completed / progress.Total);
        var orderedRequests = _workspace.ActiveRequests
            .OrderBy(request => request.RequestId, StringComparer.Ordinal)
            .ToArray();
        var message = orderedRequests.Length switch
        {
            0 when progress.CompletedBatches >= progress.TotalBatches => "All batches validated",
            0 => $"Starting up to {progress.ParallelRequestLimit:N0} parallel requests",
            1 => $"1 {_workspace.Provider.Name} request active",
            _ => $"{orderedRequests.Length:N0} {_workspace.Provider.Name} requests active"
        };

        var batchPercent = progress.TotalBatches <= 0
            ? 0
            : Math.Clamp(
                (int)Math.Round(
                    progress.CompletedBatches * 100d / progress.TotalBatches,
                    MidpointRounding.AwayFromZero),
                0,
                100);
        var summary = $"{progress.Completed:N0} of {progress.Total:N0} entries complete · " +
            $"{progress.CompletedBatches:N0} of {progress.TotalBatches:N0} batches ({batchPercent:N0}%) · " +
            $"{progress.ParallelRequestLimit:N0} max parallel";
        var requestLines = orderedRequests
            .Take(4)
            .Select(request =>
                $"{request.RequestId} · {request.DisplayContext} · batch {request.BatchNumber:N0}/{request.BatchCount:N0} · " +
                (request.AttemptNumber > 1
                    ? $"retry {request.AttemptNumber:N0}/{request.MaximumAttempts:N0} · "
                    : string.Empty) +
                $"{GetRequestPhase(request)} · {FormatElapsed(DateTimeOffset.UtcNow - request.StartedAt)}")
            .ToList();

        if (orderedRequests.Length > requestLines.Count)
        {
            requestLines.Add($"+ {orderedRequests.Length - requestLines.Count:N0} more active requests");
        }

        SetProgressState(message, requestLines.Count == 0
            ? summary
            : summary + Environment.NewLine + string.Join(Environment.NewLine, requestLines));
    }

    static string GetRequestPhase(ActiveRequest request) => request.Stage switch
    {
        LlmTranslationStage.Sending => "sending",
        LlmTranslationStage.WaitingForResponse => "awaiting provider",
        LlmTranslationStage.ProviderConnected => "awaiting first data",
        LlmTranslationStage.ReceivingResponse => $"receiving {request.ResponseCharacters:N0} chars",
        LlmTranslationStage.ValidatingResponse => $"validating {request.ResponseCharacters:N0} chars",
        LlmTranslationStage.Retrying => "selecting a different provider",
        _ => "working"
    };

    static string FormatElapsed(TimeSpan elapsed) => elapsed.TotalHours >= 1
        ? elapsed.ToString("h\\:mm\\:ss")
        : elapsed.ToString("m\\:ss");

    void StartProgressFeedback()
    {
        _progressTimer ??= Dispatcher.CreateTimer();
        _progressTimer.Interval = TimeSpan.FromSeconds(1);
        _progressTimer.Tick -= OnProgressTimerTick;
        _progressTimer.Tick += OnProgressTimerTick;
        _progressTimer.Start();

        ProgressPulse.TranslationX = -76;

        if (IsReduceMotionEnabled())
        {
            ProgressPulse.TranslationX = 0;
            ProgressPulse.Opacity = 0.25;
            return;
        }

        ProgressPulse.Opacity = 0.5;
        new Animation(
                value => ProgressPulse.TranslationX = -76 +
                    ((Math.Max(ProgressAnimationTrack.Width, 648) + 76) * value),
                0,
                1)
            .Commit(
                ProgressPulse,
                "ProgressPulse",
                16,
                1_150,
                Easing.SinInOut,
                repeat: () => _workspace.IsBusy);
    }

    void StopProgressFeedback()
    {
        _progressTimer?.Stop();
        ProgressPulse.AbortAnimation("ProgressPulse");
        ProgressPulse.TranslationX = -76;
    }

    void OnProgressTimerTick(object? sender, EventArgs e)
    {
        if (_workspace.IsBusy)
        {
            RenderParallelProgress();
        }
    }

    void ClearStatus()
    {
        StatusBlock.IsVisible = false;
        ProgressGroup.IsVisible = false;
        ResultGroup.IsVisible = false;
    }

    void ShowUsage(string summary)
    {
        UsageLabel.Text = summary;
        UsageLabel.IsVisible = true;
        UsageSeparator.IsVisible = true;
    }

    void ShowError(string message) =>
        ShowResult("exclamationmark.triangle.fill", "DangerLight", "DangerDark", "Couldn't complete that", message, []);

    void ShowResult(WorkspaceResult result)
    {
        if (result.Summary is { } summary)
        {
            ShowUsage(BuildUsageSummary(summary));
        }

        var (symbol, lightColor, darkColor) = result.Outcome switch
        {
            WorkspaceOutcome.Succeeded => ("checkmark.circle.fill", "SuccessLight", "SuccessDark"),
            WorkspaceOutcome.Cancelled => ("stop.circle.fill", "WarningLight", "WarningDark"),
            _ => ("exclamationmark.triangle.fill", "DangerLight", "DangerDark")
        };
        ShowResult(symbol, lightColor, darkColor, result.Title, result.Detail, result.Files);
    }

    void ShowResult(
        string symbol,
        string lightColorKey,
        string darkColorKey,
        string title,
        string? detail,
        IReadOnlyList<string> files)
    {
        ProgressGroup.IsVisible = false;
        StatusBlock.IsVisible = true;
        ResultGroup.IsVisible = true;

        ResultIcon.Symbol = symbol;
        ResultIcon.SetAppTheme(
            SymbolImage.TintProperty,
            Resource<Color>(lightColorKey),
            Resource<Color>(darkColorKey));

        ResultTitleLabel.Text = title;
        ResultDetailLabel.Text = detail ?? string.Empty;
        ResultDetailLabel.IsVisible = detail is not null;

        ResultFileList.Clear();
        ResultFileList.IsVisible = files.Count > 0;

        foreach (var file in files)
        {
            ResultFileList.Add(BuildFileLink(file));
        }

        Dispatcher.Dispatch(async () => await MainScrollView.ScrollToAsync(
            ResultGroup,
            ScrollToPosition.MakeVisible,
            true));
    }

    /// <summary>A written file, tappable to reveal in Finder.</summary>
    View BuildFileLink(string path)
    {
        var button = new ActionButton
        {
            Text = TranslationWorkspace.Abbreviate(path),
            FontSize = 11,
            LineBreakMode = LineBreakMode.MiddleTruncation,
            Prominence = ButtonProminence.Plain,
            HorizontalOptions = LayoutOptions.Start
        };

        button.SetAppTheme(
            ActionButton.AccentProperty,
            Resource<Color>("AccentTextLight"),
            Resource<Color>("AccentTextDark"));
        SemanticProperties.SetDescription(button, $"Reveal {Path.GetFileName(path)} in the file manager");
        button.Clicked += (_, _) => RevealInFileManager(path);

        return button;
    }

    static void RevealInFileManager(string path)
    {
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(path));

            if (string.IsNullOrEmpty(directory))
            {
                return;
            }

            _ = Launcher.Default.TryOpenAsync(new Uri($"file://{directory}"));
        }
        catch (Exception)
        {
            // Revealing the output is a convenience; failing to is not an error
            // worth replacing the success state the user just earned.
        }
    }

    static T Resource<T>(string key) =>
        Application.Current?.Resources[key] is T value ? value : default!;

    // ----------------------------------------------------------------- Helpers

    static bool IsReduceMotionEnabled()
    {
#if MACCATALYST
        return UIKit.UIAccessibility.IsReduceMotionEnabled;
#elif WINDOWS
        return !new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
#else
        return false;
#endif
    }
}
