using System.Diagnostics;

namespace ResXTranslator;

/// <summary>
/// Holds the source, the provider connection, the model, the target language, and
/// the current run. Both desktop interfaces read this state and send it actions.
/// </summary>
/// <remarks>
/// Call every member from the UI thread. Events are raised on the same thread.
/// </remarks>
sealed class TranslationWorkspace(LlmClient llmClient, LlmProviderRegistry providerRegistry)
{
    const int BatchSize = 40;
    const int MaxBatchCharacters = 10_000;

    readonly LlmClient _llmClient = llmClient;
    readonly LlmProviderRegistry _providerRegistry = providerRegistry;
    readonly Dictionary<string, ActiveRequest> _activeRequests = [];
    readonly Stopwatch _stopwatch = new();
    PickedFolder? _pickedFolder;
    TranslationSpreadsheetDocument? _document;
    CancellationTokenSource? _cancellation;
    string? _apiKey;
    LlmTokenUsage _usage;
    int _load;
    bool _catalogLoaded;
    bool _restored;

    /// <summary>The provider, its connection, its catalog, or the model changed.</summary>
    public event Action? ProviderChanged;

    /// <summary>The domain instructions or the request limit changed.</summary>
    public event Action? SettingsChanged;

    public event Action? SourceChanged;

    public event Action? LanguageChanged;

    /// <summary>A translation or an export started or ended.</summary>
    public event Action? ActivityChanged;

    /// <summary>The counters, the active requests, or the status text changed.</summary>
    public event Action? ProgressChanged;

    public event Action<BatchUpdate>? BatchChanged;

    // ---------------------------------------------------------------- Provider

    public LlmClient Client => _llmClient;

    public IReadOnlyList<LlmProviderDescriptor> Providers => _providerRegistry.Providers;

    public LlmProviderDescriptor Provider { get; private set; } =
        providerRegistry.Get(LlmProviderId.OpenRouter).Descriptor;

    public Uri Endpoint { get; private set; } =
        new(providerRegistry.Get(LlmProviderId.OpenRouter).Descriptor.DefaultEndpoint);

    public string? ApiKey => _apiKey;

    public LlmConnectionState ConnectionState { get; private set; } = LlmConnectionState.NotConnected;

    public IReadOnlyList<LlmModel> Models { get; private set; } = [];

    public LlmModel? Model { get; private set; }

    public bool IsModelUnavailable { get; private set; }

    public bool HasConnection =>
        (!Provider.RequiresApiKey || !string.IsNullOrWhiteSpace(_apiKey)) &&
        ConnectionState is LlmConnectionState.Connected or LlmConnectionState.Unverified;

    public bool IsModelVerified => Model is not null &&
        LlmSettings.IsModelCompatibilityVerified(Provider.Id, Endpoint, Model.Id);

    public LlmConnectionProfile Profile => new(Provider.Id, Endpoint, _apiKey, Concurrency);

    /// <summary>Reads the saved provider, model, and settings. Starts no request.</summary>
    public void Restore()
    {
        if (_restored)
        {
            return;
        }

        _restored = true;
        Provider = _providerRegistry.Get(LlmSettings.ActiveProvider).Descriptor;

        if (!Provider.IsAvailable)
        {
            Provider = _providerRegistry.Get(LlmProviderId.OpenRouter).Descriptor;
            LlmSettings.ActiveProvider = Provider.Id;
        }

        RestoreProviderSettings();
    }

    void RestoreProviderSettings()
    {
        Endpoint = LoadEndpoint(Provider);
        var savedId = LlmSettings.LoadModelId(Provider.Id);
        Model = string.IsNullOrWhiteSpace(savedId)
            ? null
            : new LlmModel(savedId, savedId, null, null) { Provider = Provider.Name };
        DomainInstructions = LlmSettings.LoadDomainInstructions();
        Concurrency = LlmSettings.LoadConcurrency(Provider);
        IsModelUnavailable = false;
        _catalogLoaded = false;
    }

    static Uri LoadEndpoint(LlmProviderDescriptor provider)
    {
        var saved = LlmSettings.LoadEndpoint(provider);
        return LlmProviderRegistry.TryCreateEndpoint(provider, saved, out var endpoint, out _)
            ? endpoint!
            : new Uri(provider.DefaultEndpoint);
    }

    /// <summary>Checks the saved connection and loads the model catalog.</summary>
    /// <returns>An error message when secure storage cannot be read.</returns>
    public async Task<string?> ConnectSavedProviderAsync()
    {
        var provider = Provider;

        try
        {
            var apiKey = await LlmCredentialStore.GetAsync(provider.Id);
            if (provider != Provider)
            {
                return null;
            }

            _apiKey = apiKey;
        }
        catch (Exception ex)
        {
            SetConnectionState(LlmConnectionState.NeedsAttention);
            return $"The saved {provider.Name} credential could not be read from secure storage: {ex.Message}";
        }

        if (provider.RequiresApiKey && string.IsNullOrWhiteSpace(_apiKey))
        {
            SetConnectionState(LlmConnectionState.NotConnected);
            return null;
        }

        SetConnectionState(LlmConnectionState.Checking);

        try
        {
            await _llmClient.ValidateConnectionAsync(Profile);
        }
        catch (LlmApiException ex) when (ex.StatusCode is
            System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
        {
            SetConnectionState(LlmConnectionState.NeedsAttention, provider);
            return null;
        }
        catch (Exception)
        {
            // A network or service failure does not prove a stored credential is
            // invalid. Keep it usable so the translation request can try later.
            SetConnectionState(LlmConnectionState.Unverified, provider);
            return null;
        }

        if (provider != Provider)
        {
            return null;
        }

        // The refresh reports the new state when the catalog is ready. A run before
        // that would use a model without its price and reasoning data.
        ConnectionState = LlmConnectionState.Connected;

        try
        {
            await RefreshModelsAsync();
        }
        catch (Exception)
        {
            // Catalog availability is independent of credential validity. Keep
            // the connected state and let the model list offer refresh/retry.
        }

        return null;
    }

    void SetConnectionState(LlmConnectionState state, LlmProviderDescriptor? expectedProvider = null)
    {
        // A slow check must not change the state of a provider chosen later.
        if (expectedProvider is not null && expectedProvider != Provider)
        {
            return;
        }

        ConnectionState = state;
        ProviderChanged?.Invoke();
    }

    public async Task<string?> SelectProviderAsync(LlmProviderId providerId)
    {
        if (providerId == Provider.Id)
        {
            return null;
        }

        Provider = _providerRegistry.Get(providerId).Descriptor;
        LlmSettings.ActiveProvider = providerId;
        _apiKey = null;
        Models = [];
        ConnectionState = LlmConnectionState.NotConnected;
        RestoreProviderSettings();
        SettingsChanged?.Invoke();
        ProviderChanged?.Invoke();
        return await ConnectSavedProviderAsync();
    }

    /// <summary>
    /// Checks a connection with the provider, then saves it. Nothing is saved when
    /// the check fails.
    /// </summary>
    public async Task ConnectAsync(string endpointText, string? enteredKey)
    {
        var provider = Provider;

        if (!LlmProviderRegistry.TryCreateEndpoint(provider, endpointText, out var endpoint, out var endpointError))
        {
            throw new InvalidOperationException(endpointError);
        }

        var newKey = enteredKey?.Trim();
        var apiKey = string.IsNullOrWhiteSpace(newKey) ? _apiKey : newKey;
        if (provider.RequiresApiKey && string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException($"Paste a {provider.Name} API key to continue.");
        }

        await _llmClient.ValidateConnectionAsync(
            new LlmConnectionProfile(provider.Id, endpoint!, apiKey, Concurrency));

        if (!string.IsNullOrWhiteSpace(newKey))
        {
            await LlmCredentialStore.SetAsync(provider.Id, newKey);
        }

        LlmSettings.SaveEndpoint(provider.Id, endpoint!.AbsoluteUri);

        if (provider == Provider)
        {
            ApplyConnection(endpoint, apiKey);
        }
    }

    /// <summary>The caller then refreshes the models, and that reports the new state.</summary>
    public void ApplyConnection(Uri endpoint, string? apiKey)
    {
        Endpoint = endpoint;
        _apiKey = apiKey;
        ConnectionState = LlmConnectionState.Connected;
    }

    /// <summary>Removes the saved key. A local provider also returns to its default endpoint.</summary>
    public async Task RemoveConnectionAsync()
    {
        await LlmCredentialStore.RemoveAsync(Provider.Id);

        if (Provider.IsLocal)
        {
            LlmSettings.SaveEndpoint(Provider.Id, Provider.DefaultEndpoint);
        }

        ClearConnection();
    }

    public void ClearConnection()
    {
        _apiKey = null;
        Endpoint = LoadEndpoint(Provider);
        Models = [];
        _catalogLoaded = false;
        IsModelUnavailable = false;
        SetConnectionState(LlmConnectionState.NotConnected);
    }

    public async Task RefreshModelsAsync(CancellationToken cancellationToken = default)
    {
        if (Provider.RequiresApiKey && string.IsNullOrWhiteSpace(_apiKey))
        {
            return;
        }

        var profile = Profile;

        try
        {
            var models = await _llmClient.GetModelsAsync(profile, cancellationToken);
            if (!IsCurrent(profile))
            {
                return;
            }

            Models = models;
            _catalogLoaded = true;
            ResolveSelectedModel();
        }
        catch when (IsCurrent(profile))
        {
            _catalogLoaded = false;
            IsModelUnavailable = false;
            throw;
        }
        finally
        {
            ProviderChanged?.Invoke();
        }
    }

    /// <summary>False when the provider or its endpoint changed during a request.</summary>
    bool IsCurrent(LlmConnectionProfile profile) =>
        profile.ProviderId == Provider.Id && profile.Endpoint == Endpoint;

    void ResolveSelectedModel()
    {
        var savedId = LlmSettings.LoadModelId(Provider.Id);

        if (string.IsNullOrWhiteSpace(savedId))
        {
            Model = null;
            IsModelUnavailable = false;
            return;
        }

        Model = Models.FirstOrDefault(model => model.Id == savedId)
            ?? new LlmModel(savedId, savedId, null, null) { Provider = Provider.Name };
        IsModelUnavailable = _catalogLoaded &&
            !Models.Any(model => model.Id == savedId) &&
            !LlmSettings.IsModelCompatibilityVerified(Provider.Id, Endpoint, savedId);
    }

    /// <summary>
    /// Selects a model. An untested model first answers a small strict-schema
    /// request, because a translation depends on that format.
    /// </summary>
    public async Task TestAndSelectModelAsync(LlmModel model, CancellationToken cancellationToken)
    {
        var profile = Profile;

        if (!LlmSettings.IsModelCompatibilityVerified(profile.ProviderId, profile.Endpoint, model.Id))
        {
            await _llmClient.TestModelAsync(profile, model, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
        }

        // A test proves the model for one server only.
        if (IsCurrent(profile))
        {
            SelectTestedModel(model);
        }
    }

    public void SelectTestedModel(LlmModel model)
    {
        Model = model;
        IsModelUnavailable = false;
        LlmSettings.SaveModelId(Provider.Id, model.Id);
        LlmSettings.SaveModelCompatibility(Provider.Id, Endpoint, model.Id);
        ProviderChanged?.Invoke();
    }

    // ---------------------------------------------------------------- Settings

    public string DomainInstructions { get; private set; } = LlmSettings.DefaultDomainInstructions;

    public int Concurrency { get; private set; } = LlmSettings.MinimumConcurrency;

    /// <summary>The limit a run uses. Some models have a lower limit than the setting.</summary>
    public int EffectiveConcurrency => Model is null
        ? Concurrency
        : LlmSettings.GetParallelRequestLimit(Provider, Model, Concurrency);

    /// <summary>True when the selected model can write draft instructions.</summary>
    public bool CanDraftInstructions => HasConnection && !IsModelUnavailable && IsModelVerified;

    public void SaveDomainInstructions(string value)
    {
        LlmSettings.SaveDomainInstructions(value);
        DomainInstructions = LlmSettings.LoadDomainInstructions();
        SettingsChanged?.Invoke();
    }

    public void SaveConcurrency(int value)
    {
        LlmSettings.SaveConcurrency(Provider, value);
        Concurrency = LlmSettings.LoadConcurrency(Provider);
        SettingsChanged?.Invoke();
    }

    // ------------------------------------------------------------------ Source

    public WorkspaceSourceKind SourceKind { get; private set; }

    /// <summary>The selected file or folder.</summary>
    public string? SourcePath { get; private set; }

    /// <summary>One section for each source file, with its translatable strings.</summary>
    public IReadOnlyList<SourceSection> Sections { get; private set; } = [];

    public int EntryCount => Sections.Sum(section => section.Entries.Count);

    public TranslationSpreadsheetDocument? Document => _document;

    /// <summary>True while files are read. A run waits, so it cannot mix two sources.</summary>
    public bool IsLoadingSource { get; private set; }

    public static bool IsSupportedFile(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".resx" or ".csv" or ".xlsx";

    public static string DescribeUnsupportedFile(string path) =>
        $"'{Path.GetFileName(path)}' is not a supported .resx, .csv, or .xlsx file.";

    public async Task LoadFileAsync(string fullPath)
    {
        if (!IsSupportedFile(fullPath))
        {
            throw new InvalidOperationException(DescribeUnsupportedFile(fullPath));
        }

        if (!TryBeginLoad(out var load))
        {
            return;
        }

        TranslationSpreadsheetDocument? nextDocument = null;
        SourceSection section;

        try
        {
            if (IsResX(fullPath))
            {
                section = await Task.Run(() => ReadResXSection(fullPath));
            }
            else
            {
                (nextDocument, section) = await Task.Run(() =>
                {
                    var document = TranslationSpreadsheetDocument.Load(fullPath);
                    return (document, ReadSpreadsheetSection(fullPath, document));
                });
            }
        }
        finally
        {
            EndLoad(load);
        }

        if (load != _load)
        {
            nextDocument?.Dispose();
            return;
        }

        ReplaceSource(
            nextDocument is null ? WorkspaceSourceKind.ResXFile : WorkspaceSourceKind.Spreadsheet,
            fullPath,
            [section],
            nextDocument,
            null);
    }

    /// <summary>Takes ownership of the folder, also when the folder cannot be read.</summary>
    public async Task LoadFolderAsync(PickedFolder folder)
    {
        if (!TryBeginLoad(out var load))
        {
            folder.Dispose();
            return;
        }

        SourceSection[] sections;

        try
        {
            sections = await Task.Run(() => Directory
                .EnumerateFiles(folder.Path, "*.resx", SearchOption.AllDirectories)
                .Where(path => !IsLocalizedResXOutput(path))
                .Order(StringComparer.OrdinalIgnoreCase)
                .Select(ReadResXSection)
                .ToArray());
        }
        catch (Exception)
        {
            folder.Dispose();
            throw;
        }
        finally
        {
            EndLoad(load);
        }

        if (load != _load)
        {
            folder.Dispose();
            return;
        }

        ReplaceSource(WorkspaceSourceKind.Folder, folder.Path, sections, null, folder);
    }

    /// <summary>The last choice wins. A slower load that started earlier is dropped.</summary>
    bool TryBeginLoad(out int load)
    {
        load = _load;

        if (IsBusy)
        {
            return false;
        }

        load = ++_load;
        IsLoadingSource = true;
        ActivityChanged?.Invoke();
        return true;
    }

    void EndLoad(int load)
    {
        if (load == _load)
        {
            IsLoadingSource = false;
            ActivityChanged?.Invoke();
        }
    }

    void ReplaceSource(
        WorkspaceSourceKind kind,
        string path,
        IReadOnlyList<SourceSection> sections,
        TranslationSpreadsheetDocument? document,
        PickedFolder? folder)
    {
        _document?.Dispose();
        _document = document;
        _pickedFolder?.Dispose();
        _pickedFolder = folder;
        SourceKind = kind;
        SourcePath = path;
        Sections = sections;
        SourceChanged?.Invoke();
    }

    /// <summary>
    /// Reads the strings for display. A damaged file keeps its place in the list,
    /// and the translation reports the same error when it reads the file again.
    /// </summary>
    static SourceSection ReadResXSection(string path)
    {
        try
        {
            return CreateResXSection(path, new ResXParser().ReadResXFile(path));
        }
        catch (Exception ex)
        {
            return new SourceSection(path, [], ex.Message);
        }
    }

    static SourceSection CreateResXSection(string path, Dictionary<string, string> values) =>
        new(path, values.Select((pair, index) => new SourceEntry(index, pair.Key, pair.Value)).ToArray());

    /// <summary>
    /// A cell that cannot be read does not close the document. Export still works,
    /// and the translation reports the same error when it reads the cell again.
    /// </summary>
    static SourceSection ReadSpreadsheetSection(string path, TranslationSpreadsheetDocument document)
    {
        try
        {
            return new SourceSection(path, document.GetSourceRows()
                .Select(row => new SourceEntry(row.RowNumber, document.GetRowLabel(row.RowNumber), row.Text))
                .ToArray());
        }
        catch (Exception ex)
        {
            return new SourceSection(path, [], ex.Message);
        }
    }

    // ---------------------------------------------------------------- Language

    public TargetLanguageOption? Language { get; private set; }

    public bool IsLanguageInDocument =>
        Language is not null && _document?.HasLanguage(Language.ColumnHeader) == true;

    public void SelectLanguage(TargetLanguageOption language)
    {
        Language = language;
        LanguageChanged?.Invoke();
    }

    // --------------------------------------------------------------- Readiness

    public bool HasSource => SourceKind switch
    {
        WorkspaceSourceKind.None => false,
        WorkspaceSourceKind.Folder => Sections.Count > 0,
        _ => true
    };

    /// <summary>True when the source is one file. A folder has no export.</summary>
    public bool CanExport => !IsBusy && !IsLoadingSource &&
        SourceKind is WorkspaceSourceKind.ResXFile or WorkspaceSourceKind.Spreadsheet;

    /// <summary>The first thing a translation still needs, in the order a person works.</summary>
    public WorkspaceStep NextStep
    {
        get
        {
            if (!HasSource)
            {
                return WorkspaceStep.ChooseSource;
            }

            if (Language is null || IsLanguageInDocument)
            {
                return WorkspaceStep.ChooseLanguage;
            }

            if (!HasConnection)
            {
                return WorkspaceStep.Connect;
            }

            return Model is null || IsModelUnavailable || !IsModelVerified
                ? WorkspaceStep.ChooseModel
                : WorkspaceStep.Translate;
        }
    }

    public bool CanTranslate => !IsBusy && !IsLoadingSource && NextStep == WorkspaceStep.Translate;

    // --------------------------------------------------------------------- Run

    public WorkspaceActivity Activity { get; private set; }

    public bool IsBusy => Activity != WorkspaceActivity.Idle;

    public bool IsCancelling => _cancellation is { IsCancellationRequested: true };

    public bool CanCancel => _cancellation is { IsCancellationRequested: false };

    public TimeSpan Elapsed => _stopwatch.Elapsed;

    /// <summary>The counters while requests are active. Null before and after that phase.</summary>
    public RunProgress? Progress { get; private set; }

    public IEnumerable<ActiveRequest> ActiveRequests => _activeRequests.Values;

    /// <summary>The status text for the phases that send no request.</summary>
    public string StatusMessage { get; private set; } = "Preparing source";

    public string StatusDetail { get; private set; } = "Inspecting the selected input";

    void SetActivity(WorkspaceActivity activity)
    {
        Activity = activity;
        _activeRequests.Clear();
        Progress = null;

        if (activity == WorkspaceActivity.Idle)
        {
            _stopwatch.Stop();
        }
        else
        {
            _stopwatch.Restart();
            StatusMessage = "Preparing source";
            StatusDetail = "Inspecting the selected input";
        }

        ActivityChanged?.Invoke();
    }

    void SetStatus(string message, string detail)
    {
        StatusMessage = message;
        StatusDetail = detail;
        ProgressChanged?.Invoke();
    }

    public void Cancel()
    {
        if (_cancellation is not { IsCancellationRequested: false } cancellation)
        {
            return;
        }

        AppDiagnostics.Write("Translation", "Cancellation requested by user");
        cancellation.Cancel();
        SetStatus(StatusMessage, $"Cancelling the active {Provider.Name} request…");
    }

    public async Task<WorkspaceResult> TranslateAsync()
    {
        _cancellation?.Dispose();
        _cancellation = new CancellationTokenSource();
        var cancellationToken = _cancellation.Token;
        var runId = Guid.NewGuid().ToString("N")[..8];
        SetActivity(WorkspaceActivity.Translating);
        AppDiagnostics.Write("Translation", $"Run {runId} started");

        try
        {
            if (!HasConnection)
            {
                throw new InvalidOperationException($"Connect {Provider.Name} first.");
            }

            var profile = Profile;
            var model = Model ?? throw new InvalidOperationException($"Choose a {Provider.Name} model first.");

            if (IsModelUnavailable)
            {
                throw new InvalidOperationException($"The selected {Provider.Name} model is unavailable. Choose another model.");
            }

            if (!IsModelVerified)
            {
                throw new InvalidOperationException("Test the selected model for strict JSON Schema compatibility before translating.");
            }

            var runSettings = new LlmTranslationExecutionSettings(
                DomainInstructions,
                LlmSettings.GetParallelRequestLimit(Provider, model, Concurrency));
            _usage = default;

            var result = (SourceKind, SourcePath) switch
            {
                (WorkspaceSourceKind.Folder, _) =>
                    await TranslateResXFolderAsync(profile, model, runSettings, cancellationToken),
                (WorkspaceSourceKind.ResXFile, { } path) =>
                    await TranslateResXAsync(profile, model, runSettings, path, cancellationToken),
                (WorkspaceSourceKind.Spreadsheet, { } path) =>
                    await TranslateSpreadsheetAsync(profile, model, runSettings, path, cancellationToken),
                _ => throw new InvalidOperationException("Please select a file or folder first.")
            };

            AppDiagnostics.Write(
                "Translation",
                $"Run {runId} completed | elapsed={FormatRunDuration(_stopwatch.Elapsed)}");
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            AppDiagnostics.Write(
                "Translation",
                $"Run {runId} cancelled by user | elapsed={FormatRunDuration(_stopwatch.Elapsed)}");
            return new WorkspaceResult(
                WorkspaceOutcome.Cancelled,
                "Translation cancelled",
                "The current batch was discarded. Files completed earlier in a folder run remain saved." +
                Environment.NewLine + $"Stopped after {FormatRunDuration(_stopwatch.Elapsed)}.",
                []);
        }
        catch (LlmApiException ex) when (ex.StatusCode is
            System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
        {
            LogRunFailure(runId, ex);
            SetConnectionState(LlmConnectionState.NeedsAttention);
            return CreateRunError(ex.Message);
        }
        catch (LlmApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            LogRunFailure(runId, ex);

            try
            {
                await RefreshModelsAsync(CancellationToken.None);
            }
            catch (Exception catalogException)
            {
                AppDiagnostics.WriteException(
                    Provider.Name,
                    "Could not refresh the model catalog after a model or endpoint 404",
                    catalogException);
            }

            return CreateRunError(IsModelUnavailable
                ? $"The selected {Provider.Name} model is no longer available. Choose another model."
                : ex.Message);
        }
        catch (Exception ex)
        {
            LogRunFailure(runId, ex);
            return CreateRunError(ex.Message);
        }
        finally
        {
            _cancellation.Dispose();
            _cancellation = null;
            SetActivity(WorkspaceActivity.Idle);
        }
    }

    void LogRunFailure(string runId, Exception exception) =>
        AppDiagnostics.WriteException(
            "Translation",
            $"Run {runId} failed after {FormatRunDuration(_stopwatch.Elapsed)}",
            exception);

    WorkspaceResult CreateRunError(string message) =>
        new(
            WorkspaceOutcome.Failed,
            "Couldn't complete that",
            message + Environment.NewLine + $"Stopped after {FormatRunDuration(_stopwatch.Elapsed)}.",
            []);

    RunSummary CreateSummary(LlmModel model, int strings, int files, int parallelRequestLimit) =>
        new(model.Name, strings, files, _stopwatch.Elapsed, _usage, parallelRequestLimit);

    async Task<WorkspaceResult> TranslateResXAsync(
        LlmConnectionProfile profile,
        LlmModel model,
        LlmTranslationExecutionSettings runSettings,
        string path,
        CancellationToken cancellationToken)
    {
        var values = new ResXParser().ReadResXFile(path);
        RefreshSections([CreateResXSection(path, values)]);

        if (values.Count == 0)
        {
            throw new InvalidOperationException("The selected RESX file does not contain any string entries.");
        }

        var writtenFiles = await TranslateResXWorkItemsAsync(
            profile,
            model,
            runSettings,
            [new ResXWorkItem(path, 0, values)],
            GetSelectedLanguage(),
            new RunProgress(values.Count),
            cancellationToken);

        return new WorkspaceResult(
            WorkspaceOutcome.Succeeded,
            "Translated into 1 language",
            $"Completed in {FormatRunDuration(_stopwatch.Elapsed)}.",
            writtenFiles,
            CreateSummary(model, values.Count, writtenFiles.Count, runSettings.ParallelRequestLimit));
    }

    async Task<WorkspaceResult> TranslateResXFolderAsync(
        LlmConnectionProfile profile,
        LlmModel model,
        LlmTranslationExecutionSettings runSettings,
        CancellationToken cancellationToken)
    {
        if (Sections.Count == 0)
        {
            throw new InvalidOperationException("The selected folder does not contain any source RESX files.");
        }

        SetStatus("Reading RESX files", "Discovering string entries before translation");
        var paths = Sections.Select(section => section.Path).ToArray();
        var workItems = await Task.Run(() => paths
            .Select((path, index) => new ResXWorkItem(path, index, new ResXParser().ReadResXFile(path)))
            .ToArray(), cancellationToken);
        RefreshSections(workItems.Select(item => CreateResXSection(item.Path, item.Values)).ToArray());
        var translatableItems = workItems.Where(item => item.Values.Count > 0).ToArray();

        if (translatableItems.Length == 0)
        {
            throw new InvalidOperationException("The selected folder's RESX files do not contain any string entries.");
        }

        var totalEntries = translatableItems.Sum(item => item.Values.Count);
        var writtenFiles = await TranslateResXWorkItemsAsync(
            profile,
            model,
            runSettings,
            translatableItems,
            GetSelectedLanguage(),
            new RunProgress(totalEntries),
            cancellationToken);

        var skipped = workItems.Length - translatableItems.Length;
        return new WorkspaceResult(
            WorkspaceOutcome.Succeeded,
            $"Translated {translatableItems.Length:N0} RESX {(translatableItems.Length == 1 ? "file" : "files")}",
            skipped == 0
                ? $"Created {writtenFiles.Count:N0} localized {(writtenFiles.Count == 1 ? "file" : "files")} beside the sources." +
                    Environment.NewLine + $"Completed in {FormatRunDuration(_stopwatch.Elapsed)}."
                : $"Created {writtenFiles.Count:N0} localized files; skipped {skipped:N0} empty RESX files." +
                    Environment.NewLine + $"Completed in {FormatRunDuration(_stopwatch.Elapsed)}.",
            writtenFiles,
            CreateSummary(model, totalEntries, writtenFiles.Count, runSettings.ParallelRequestLimit));
    }

    /// <summary>Shows the strings a run reads when a file changed after it was opened.</summary>
    void RefreshSections(IReadOnlyList<SourceSection> sections)
    {
        var isSame = sections.Count == Sections.Count &&
            sections.Zip(Sections).All(pair =>
                pair.Second.ReadError is null &&
                pair.First.Entries.SequenceEqual(pair.Second.Entries));

        if (!isSame)
        {
            Sections = sections;
            SourceChanged?.Invoke();
        }
    }

    async Task<IReadOnlyList<string>> TranslateResXWorkItemsAsync(
        LlmConnectionProfile profile,
        LlmModel model,
        LlmTranslationExecutionSettings runSettings,
        IReadOnlyList<ResXWorkItem> items,
        TargetLanguageOption targetLanguage,
        RunProgress progress,
        CancellationToken cancellationToken)
    {
        var plans = items
            .Select((item, index) => CreateResXTranslationPlan(item, index + 1, items.Count))
            .ToArray();
        var workQueue = new List<TranslationBatchWork>();
        var largestBatchCount = plans.Max(plan => plan.Batches.Count);

        // Round-robin by batch number gives every file an early slot while still
        // allowing one large RESX to occupy spare workers when the folder is small.
        for (var batchIndex = 0; batchIndex < largestBatchCount; batchIndex++)
        {
            foreach (var plan in plans.Where(plan => batchIndex < plan.Batches.Count))
            {
                var resultIndex = batchIndex;
                workQueue.Add(new TranslationBatchWork(
                    plan.DisplayName,
                    plan.Item.SectionIndex,
                    plan.FileIndex,
                    plan.FileCount,
                    batchIndex + 1,
                    plan.Batches.Count,
                    plan.Batches[batchIndex],
                    result => plan.Results[resultIndex] = result));
            }
        }

        await TranslateBatchQueueAsync(
            profile,
            model,
            runSettings,
            targetLanguage,
            workQueue,
            progress,
            cancellationToken);
        EndParallelProgress();

        var writtenFiles = new List<string>(plans.Length);

        foreach (var plan in plans)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var translatedValues = new Dictionary<string, string>(plan.Keys.Length);

            foreach (var result in plan.Results)
            {
                foreach (var translation in result!.Translations)
                {
                    translatedValues[plan.Keys[translation.Key]] = translation.Value;
                }
            }

            SetStatus(
                $"Saving {targetLanguage.ColumnHeader} RESX",
                $"Writing {plan.DisplayName} after every batch validated");
            var outputPath = Path.Combine(
                plan.OutputDirectory,
                $"{Path.GetFileNameWithoutExtension(plan.Item.Path)}.{targetLanguage.ColumnHeader}.resx");
            new ResXParser().WriteResXFile(outputPath, translatedValues);
            AppDiagnostics.Write(
                "Translation",
                $"Saved localized RESX | file={Path.GetFileName(outputPath)} | entries={translatedValues.Count}");
            writtenFiles.Add(outputPath);
        }

        return writtenFiles;
    }

    async Task<WorkspaceResult> TranslateSpreadsheetAsync(
        LlmConnectionProfile profile,
        LlmModel model,
        LlmTranslationExecutionSettings runSettings,
        string path,
        CancellationToken cancellationToken)
    {
        var document = _document
            ?? throw new InvalidOperationException("Please select the spreadsheet again.");

        var selectedLanguage = GetSelectedLanguage();

        if (document.HasLanguage(selectedLanguage.ColumnHeader))
        {
            throw new InvalidOperationException(
                $"The document already contains a '{selectedLanguage.ColumnHeader}' translation column.");
        }

        var sourceRows = document.GetSourceRows();

        if (sourceRows.Count == 0)
        {
            throw new InvalidOperationException("The document has no non-empty values in 'Default' or 'en-US'.");
        }

        var translatedValues = new Dictionary<int, string>(sourceRows.Count);
        var inputs = sourceRows
            .Select(row => new LlmTranslationInput(row.RowNumber, row.Text))
            .ToArray();
        var batches = CreateTranslationBatches(inputs, input => input.Text);
        var results = new LlmTranslationBatch?[batches.Count];
        var workQueue = new List<TranslationBatchWork>(batches.Count);

        for (var batchIndex = 0; batchIndex < batches.Count; batchIndex++)
        {
            var resultIndex = batchIndex;
            workQueue.Add(new TranslationBatchWork(
                Path.GetFileName(path),
                0,
                1,
                1,
                batchIndex + 1,
                batches.Count,
                batches[batchIndex],
                result => results[resultIndex] = result));
        }

        await TranslateBatchQueueAsync(
            profile,
            model,
            runSettings,
            selectedLanguage,
            workQueue,
            new RunProgress(sourceRows.Count),
            cancellationToken);
        EndParallelProgress();

        foreach (var result in results)
        {
            foreach (var translation in result!.Translations)
            {
                translatedValues[translation.Key] = translation.Value;
            }
        }

        document.AddLanguage(selectedLanguage.ColumnHeader, translatedValues);

        var extension = Path.GetExtension(path).ToLowerInvariant();
        var outputPath = GetTabularOutputPath(path, extension, translated: true);

        SetStatus("Saving translated spreadsheet", $"Writing {Path.GetFileName(outputPath)}");
        await Task.Run(() => SaveDocument(document, outputPath, extension));
        AppDiagnostics.Write(
            "Translation",
            $"Saved translated spreadsheet | file={Path.GetFileName(outputPath)} | rows={sourceRows.Count}");

        LanguageChanged?.Invoke();
        return new WorkspaceResult(
            WorkspaceOutcome.Succeeded,
            $"Added {selectedLanguage.ColumnHeader}",
            $"Completed in {FormatRunDuration(_stopwatch.Elapsed)}.",
            [outputPath],
            CreateSummary(model, sourceRows.Count, 1, runSettings.ParallelRequestLimit));
    }

    TargetLanguageOption GetSelectedLanguage() => Language
        ?? throw new InvalidOperationException("Choose a target language first.");

    static ResXTranslationPlan CreateResXTranslationPlan(ResXWorkItem item, int fileIndex, int fileCount)
    {
        var keys = item.Values.Keys.ToArray();
        var inputs = item.Values.Values
            .Select((text, id) => new LlmTranslationInput(id, text))
            .ToArray();
        var batches = CreateTranslationBatches(inputs, input => input.Text);
        var outputDirectory = fileCount == 1
            ? GetOutputDirectory(item.Path)
            : Path.GetDirectoryName(item.Path)
                ?? throw new InvalidOperationException($"Could not locate the folder for {Path.GetFileName(item.Path)}.");

        return new ResXTranslationPlan(
            item,
            keys,
            batches,
            outputDirectory,
            fileIndex,
            fileCount);
    }

    async Task TranslateBatchQueueAsync(
        LlmConnectionProfile profile,
        LlmModel model,
        LlmTranslationExecutionSettings runSettings,
        TargetLanguageOption targetLanguage,
        IReadOnlyList<TranslationBatchWork> workQueue,
        RunProgress progress,
        CancellationToken cancellationToken)
    {
        if (workQueue.Count == 0)
        {
            return;
        }

        var concurrency = runSettings.ParallelRequestLimit;
        var workerCount = Math.Min(concurrency, workQueue.Count);
        var nextWorkIndex = -1;
        progress.ParallelRequestLimit = concurrency;
        progress.TotalBatches = workQueue.Count;
        Progress = progress;
        ProgressChanged?.Invoke();
        AppDiagnostics.Write(
            "Translation",
            $"Queued {workQueue.Count} batches | model={model.Id} | pricing={GetPricingClass(model)} | maxConcurrency={concurrency}");

        using var failFastCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Exception? firstFailure = null;

        async Task RunWorkerAsync(int slot)
        {
            try
            {
                while (true)
                {
                    failFastCancellation.Token.ThrowIfCancellationRequested();
                    var workIndex = Interlocked.Increment(ref nextWorkIndex);

                    if (workIndex >= workQueue.Count)
                    {
                        return;
                    }

                    var work = workQueue[workIndex];
                    var batchCharacters = work.Inputs.Sum(input => input.Text.Length);
                    AppDiagnostics.Write(
                        "Translation",
                        $"Starting queue item {workIndex + 1}/{workQueue.Count} | file={work.DisplayName} | fileIndex={work.FileIndex}/{work.FileCount} | language={targetLanguage.ColumnHeader} | batch={work.BatchNumber}/{work.BatchCount} | entries={work.Inputs.Length} | sourceChars={batchCharacters}");
                    BatchChanged?.Invoke(new BatchUpdate(work.SectionIndex, slot, work.Inputs, BatchStage.Started, null));

                    var result = await _llmClient.TranslateAsync(
                        profile,
                        model,
                        targetLanguage.ModelTarget,
                        runSettings.DomainInstructions,
                        work.Inputs,
                        CreateRequestProgress(work, slot),
                        failFastCancellation.Token);

                    work.StoreResult(result);
                    _usage += result.Usage;
                    progress.Completed += work.Inputs.Length;
                    progress.CompletedBatches++;
                    BatchChanged?.Invoke(new BatchUpdate(
                        work.SectionIndex,
                        slot,
                        work.Inputs,
                        BatchStage.Completed,
                        result.Translations));
                    ProgressChanged?.Invoke();
                }
            }
            catch (Exception ex)
            {
                if (ex is not OperationCanceledException)
                {
                    Interlocked.CompareExchange(ref firstFailure, ex, null);
                }

                // One malformed, rejected, or timed-out batch invalidates the
                // current output. Stop queued and in-flight siblings immediately;
                // completed responses remain in memory and are never written.
                await failFastCancellation.CancelAsync();
                throw;
            }
        }

        var workers = Enumerable.Range(0, workerCount)
            .Select(RunWorkerAsync)
            .ToArray();

        try
        {
            await Task.WhenAll(workers);
            AppDiagnostics.Write(
                "Translation",
                $"Parallel queue completed | batches={progress.CompletedBatches}/{progress.TotalBatches} | entries={progress.Completed:N0}/{progress.Total:N0}");
        }
        catch
        {
            AppDiagnostics.Write(
                "Translation",
                $"Parallel queue stopped | batches={progress.CompletedBatches}/{progress.TotalBatches} | entries={progress.Completed:N0}/{progress.Total:N0}");

            if (firstFailure is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(firstFailure).Throw();
            }

            throw;
        }
    }

    void EndParallelProgress()
    {
        _activeRequests.Clear();
        Progress = null;
    }

    IProgress<LlmTranslationProgress> CreateRequestProgress(TranslationBatchWork work, int slot) =>
        new Progress<LlmTranslationProgress>(request =>
        {
            // Reports arrive through the dispatcher, so one can land after the
            // queue ended. It must not add a request to the next phase.
            if (Progress is null)
            {
                return;
            }

            if (request.Stage is LlmTranslationStage.Completed or LlmTranslationStage.Failed)
            {
                _activeRequests.Remove(request.RequestId);
            }
            else
            {
                var startedAt = _activeRequests.TryGetValue(request.RequestId, out var existing)
                    ? existing.StartedAt
                    : DateTimeOffset.UtcNow - request.Elapsed;
                _activeRequests[request.RequestId] = new ActiveRequest(
                    request.RequestId,
                    slot,
                    work.DisplayName,
                    work.DisplayContext,
                    work.BatchNumber,
                    work.BatchCount,
                    request.AttemptNumber,
                    request.MaximumAttempts,
                    request.Stage,
                    request.ResponseCharacters,
                    startedAt);

                BatchStage? batchStage = request.Stage switch
                {
                    LlmTranslationStage.Sending when request.AttemptNumber > 1 => BatchStage.Started,
                    LlmTranslationStage.ReceivingResponse => BatchStage.Receiving,
                    LlmTranslationStage.Retrying => BatchStage.Retrying,
                    _ => null
                };

                if (batchStage is { } stage && request.Stage != existing?.Stage)
                {
                    BatchChanged?.Invoke(new BatchUpdate(work.SectionIndex, slot, work.Inputs, stage, null));
                }
            }

            ProgressChanged?.Invoke();
        });

    static string GetPricingClass(LlmModel model) => model switch
    {
        { IsDefinitelyPaid: true } => "paid",
        { IsDefinitelyFree: true } => "free",
        _ => "unknown-conservative"
    };

    // ------------------------------------------------------------------ Export

    /// <param name="extension">".xlsx" or ".csv".</param>
    public async Task<WorkspaceResult> ExportAsync(string extension)
    {
        SetActivity(WorkspaceActivity.Exporting);

        try
        {
            var path = SourceKind == WorkspaceSourceKind.Folder || SourcePath is null
                ? throw new InvalidOperationException("Please select a file first.")
                : SourcePath;
            var isCsv = extension == ".csv";

            if (IsResX(path))
            {
                var values = new ResXParser().ReadResXFile(path);
                var exportPath = Path.Combine(
                    GetOutputDirectory(path),
                    $"{Path.GetFileNameWithoutExtension(path)}{extension}");

                await Task.Run(() =>
                {
                    if (isCsv)
                    {
                        new ExcelGenerator().WriteResXToCsv(exportPath, values);
                    }
                    else
                    {
                        new ExcelGenerator().WriteResXToExcel(exportPath, values);
                    }
                });
                return new WorkspaceResult(
                    WorkspaceOutcome.Succeeded,
                    $"Exported {values.Count:N0} entries",
                    null,
                    [exportPath]);
            }

            var document = _document
                ?? throw new InvalidOperationException("Please select the spreadsheet again.");
            var outputPath = GetTabularOutputPath(path, extension, document.IsModified);

            await Task.Run(() => SaveDocument(document, outputPath, extension));
            return new WorkspaceResult(
                WorkspaceOutcome.Succeeded,
                $"Exported {document.EntryCount:N0} rows",
                null,
                [outputPath]);
        }
        catch (Exception ex)
        {
            return new WorkspaceResult(WorkspaceOutcome.Failed, "Couldn't complete that", ex.Message, []);
        }
        finally
        {
            SetActivity(WorkspaceActivity.Idle);
        }
    }

    // ----------------------------------------------------------------- Helpers

    public static string FormatRunDuration(TimeSpan elapsed) => elapsed.TotalHours >= 1
        ? $"{(int)elapsed.TotalHours:N0}:{elapsed.Minutes:00}:{elapsed.Seconds:00}"
        : $"{(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}";

    /// <summary>Shortens a home-relative path the way a Mac app would show it.</summary>
    public static string Abbreviate(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        return !string.IsNullOrEmpty(home) && path.StartsWith(home, StringComparison.Ordinal)
            ? string.Concat("~", path.AsSpan(home.Length))
            : path;
    }

    /// <summary>
    /// A folder as a Mac app names it in passing: the containing folder, not a
    /// full path that truncates to noise.
    /// </summary>
    public static string DescribeFolder(string directory)
    {
        var abbreviated = Abbreviate(directory);

        if (abbreviated.StartsWith('~'))
        {
            return abbreviated;
        }

        var name = Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar));

        return string.IsNullOrEmpty(name) ? abbreviated : $"…/{name}";
    }

    static bool IsResX(string path) =>
        string.Equals(Path.GetExtension(path), ".resx", StringComparison.OrdinalIgnoreCase);

    static bool IsLocalizedResXOutput(string path)
    {
        var fileName = Path.GetFileName(path);
        return LanguageCatalog.All.Any(language => fileName.EndsWith(
            $".{language.ColumnHeader}.resx",
            StringComparison.OrdinalIgnoreCase));
    }

    static IReadOnlyList<T[]> CreateTranslationBatches<T>(
        IReadOnlyList<T> items,
        Func<T, string> getText)
    {
        var batches = new List<T[]>();
        var current = new List<T>(BatchSize);
        var currentCharacters = 0;

        foreach (var item in items)
        {
            var characterCount = getText(item).Length;

            if (current.Count > 0 &&
                (current.Count >= BatchSize || currentCharacters + characterCount > MaxBatchCharacters))
            {
                batches.Add(current.ToArray());
                current.Clear();
                currentCharacters = 0;
            }

            current.Add(item);
            currentCharacters += characterCount;
        }

        if (current.Count > 0)
        {
            batches.Add(current.ToArray());
        }

        return batches;
    }

    static void SaveDocument(TranslationSpreadsheetDocument document, string path, string extension)
    {
        if (string.Equals(extension, ".csv", StringComparison.OrdinalIgnoreCase))
        {
            document.SaveAsCsv(path);
        }
        else
        {
            document.SaveAsExcel(path);
        }
    }

    static string GetTabularOutputPath(string sourcePath, string extension, bool translated)
    {
        var suffix = translated ? ".translated" : ".exported";

        return Path.Combine(
            GetOutputDirectory(sourcePath),
            Path.GetFileNameWithoutExtension(sourcePath) + suffix + extension);
    }

    public static string GetOutputDirectory(string sourcePath)
    {
        var sourceDirectory = Path.GetDirectoryName(Path.GetFullPath(sourcePath));

        if (!string.IsNullOrEmpty(sourceDirectory) && IsWritable(sourceDirectory))
        {
            return sourceDirectory;
        }

        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

        if (string.IsNullOrEmpty(documents) || !IsWritable(documents))
        {
            documents = FileSystem.Current.AppDataDirectory;
        }

        var fallback = Path.Combine(documents, "ResXTranslator");
        Directory.CreateDirectory(fallback);
        return fallback;
    }

    static bool IsWritable(string directory)
    {
        try
        {
            if (!Directory.Exists(directory))
            {
                return false;
            }

            var probePath = Path.Combine(directory, $".resxtranslator-{Guid.NewGuid():N}.tmp");
            using (File.Create(probePath))
            {
            }

            File.Delete(probePath);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    sealed record ResXWorkItem(string Path, int SectionIndex, Dictionary<string, string> Values);

    sealed class ResXTranslationPlan(
        ResXWorkItem item,
        string[] keys,
        IReadOnlyList<LlmTranslationInput[]> batches,
        string outputDirectory,
        int fileIndex,
        int fileCount)
    {
        public ResXWorkItem Item { get; } = item;

        public string[] Keys { get; } = keys;

        public IReadOnlyList<LlmTranslationInput[]> Batches { get; } = batches;

        public LlmTranslationBatch?[] Results { get; } = new LlmTranslationBatch?[batches.Count];

        public string OutputDirectory { get; } = outputDirectory;

        public string DisplayName { get; } = Path.GetFileName(item.Path);

        public int FileIndex { get; } = fileIndex;

        public int FileCount { get; } = fileCount;
    }

    sealed class TranslationBatchWork(
        string displayName,
        int sectionIndex,
        int fileIndex,
        int fileCount,
        int batchNumber,
        int batchCount,
        LlmTranslationInput[] inputs,
        Action<LlmTranslationBatch> storeResult)
    {
        public string DisplayName { get; } = displayName;

        public string DisplayContext { get; } = fileCount == 1
            ? CompactName(displayName)
            : $"{CompactName(displayName)} {fileIndex:N0}/{fileCount:N0}";

        public int SectionIndex { get; } = sectionIndex;

        public int FileIndex { get; } = fileIndex;

        public int FileCount { get; } = fileCount;

        public int BatchNumber { get; } = batchNumber;

        public int BatchCount { get; } = batchCount;

        public LlmTranslationInput[] Inputs { get; } = inputs;

        public Action<LlmTranslationBatch> StoreResult { get; } = storeResult;

        static string CompactName(string value) => value.Length <= 28
            ? value
            : $"{value[..14]}…{value[^11..]}";
    }
}

enum WorkspaceSourceKind
{
    None,
    ResXFile,
    Spreadsheet,
    Folder
}

enum WorkspaceStep
{
    ChooseSource,
    ChooseLanguage,
    Connect,
    ChooseModel,
    Translate
}

enum WorkspaceActivity
{
    Idle,
    Translating,
    Exporting
}

enum WorkspaceOutcome
{
    Succeeded,
    Cancelled,
    Failed
}

enum BatchStage
{
    Started,
    Receiving,
    Retrying,
    Completed
}

/// <summary>A string in a source file. The ID matches the ID in the model request.</summary>
sealed record SourceEntry(int Id, string Key, string Text);

sealed record SourceSection(string Path, IReadOnlyList<SourceEntry> Entries, string? ReadError = null)
{
    public string Name => System.IO.Path.GetFileName(Path);
}

/// <param name="Slot">The worker that sends the batch, from 0 to the request limit.</param>
sealed record BatchUpdate(
    int SectionIndex,
    int Slot,
    IReadOnlyList<LlmTranslationInput> Inputs,
    BatchStage Stage,
    IReadOnlyDictionary<int, string>? Translations);

sealed record ActiveRequest(
    string RequestId,
    int Slot,
    string FileName,
    string DisplayContext,
    int BatchNumber,
    int BatchCount,
    int AttemptNumber,
    int MaximumAttempts,
    LlmTranslationStage Stage,
    int ResponseCharacters,
    DateTimeOffset StartedAt);

sealed class RunProgress(double total)
{
    public double Completed { get; set; }

    public double Total { get; } = total;

    public int CompletedBatches { get; set; }

    public int TotalBatches { get; set; }

    public int ParallelRequestLimit { get; set; }
}

sealed record RunSummary(
    string ModelName,
    int Strings,
    int Files,
    TimeSpan Elapsed,
    LlmTokenUsage Usage,
    int ParallelRequestLimit);

sealed record WorkspaceResult(
    WorkspaceOutcome Outcome,
    string Title,
    string? Detail,
    IReadOnlyList<string> Files,
    RunSummary? Summary = null);
