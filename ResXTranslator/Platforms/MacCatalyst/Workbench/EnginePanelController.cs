using CoreGraphics;
using Foundation;
using ObjCRuntime;
using UIKit;

namespace ResXTranslator.Workbench;

/// <summary>
/// The provider, its connection, and the model in one panel. Each change applies
/// at once, so the panel needs no Save button.
/// </summary>
sealed class EnginePanelController : UIViewController, IUITableViewDataSource, IUITableViewDelegate
{
    const double ListWidth = 216;
    const double Inset = 26;
    const int ManualSection = 0;
    static readonly NSString CellId = new("model");

    readonly TranslationWorkspace _workspace;
    readonly Action _closed;
    readonly List<ProviderRow> _providers = [];
    readonly UIScrollView _providerList = new() { AlwaysBounceVertical = false };
    readonly UIView _divider = new() { BackgroundColor = UIColor.Separator };
    readonly UIView _detail = new();
    readonly UILabel _title = Prism.CreateLabel(22, UIFontWeight.Semibold, UIColor.Label);
    readonly UILabel _about = Prism.CreateLabel(12.5f, UIFontWeight.Regular, UIColor.SecondaryLabel);
    readonly UIView _lamp = new();
    readonly UILabel _state = Prism.CreateLabel(13, UIFontWeight.Medium, UIColor.Label);
    readonly UILabel _endpointLabel = CreateFieldLabel("Endpoint");
    readonly WellField _endpoint = CreateField("http://localhost:1234/v1/");
    readonly UILabel _keyLabel = CreateFieldLabel("API key");
    readonly WellField _key = CreateField(string.Empty);
    readonly UILabel _error = Prism.CreateLabel(12, UIFontWeight.Regular, Prism.Danger);
    readonly WellField _search = new(
        "Search, or enter an exact model ID",
        UIColor.TertiarySystemFill,
        13,
        10,
        "magnifyingglass");
    readonly UITableView _models = new(CGRect.Empty, UITableViewStyle.Plain);
    readonly UILabel _notice = Prism.CreateLabel(12, UIFontWeight.Regular, UIColor.SecondaryLabel);
    readonly UIActivityIndicatorView _activity = new(UIActivityIndicatorViewStyle.Medium);
    UIButton? _connect;
    UIButton? _reveal;
    UIButton? _edit;
    UIButton? _remove;
    UIButton? _refresh;
    UIButton? _done;
    IReadOnlyList<LlmModel> _filtered = [];
    CancellationTokenSource _cancellation = new();
    string? _manualId;
    string? _testingId;
    bool _isEditing;
    bool _isConnecting;
    CancellationTokenSource? _modelLoad;

    public EnginePanelController(TranslationWorkspace workspace, Action closed)
    {
        _workspace = workspace;
        _closed = closed;
        PreferredContentSize = new CGSize(760, 540);
        ModalPresentationStyle = UIModalPresentationStyle.FormSheet;
    }

    static UILabel CreateFieldLabel(string text) =>
        Prism.CreateLabel(12, UIFontWeight.Medium, UIColor.SecondaryLabel, text);

    static WellField CreateField(string placeholder)
    {
        var field = new WellField(placeholder, UIColor.TertiarySystemFill, 13, 10);
        field.Input.AutocorrectionType = UITextAutocorrectionType.No;
        field.Input.AutocapitalizationType = UITextAutocapitalizationType.None;
        return field;
    }

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        BuildProviderList();
        BuildDetail();
    }

    public override void ViewWillAppear(bool animated)
    {
        base.ViewWillAppear(animated);
        ResetRequests();
        _search.Input.Text = string.Empty;
        SetNotice(null, false);
        _workspace.ProviderChanged -= Render;
        _workspace.ProviderChanged += Render;
        _isEditing = !_workspace.HasConnection;
        LoadEditor();
        Render();
    }

    public override void ViewDidAppear(bool animated)
    {
        base.ViewDidAppear(animated);

        if (_workspace.HasConnection)
        {
            _ = RefreshModelsAsync();
        }
        else if (!_key.Hidden)
        {
            _key.Input.BecomeFirstResponder();
        }
    }

    public override void ViewDidDisappear(bool animated)
    {
        base.ViewDidDisappear(animated);
        _workspace.ProviderChanged -= Render;
        _cancellation.Cancel();
        _key.Input.Text = string.Empty;
        _closed();
    }

    // ------------------------------------------------------------------- Build

    void BuildProviderList()
    {
        View!.AddSubviews(_providerList, _divider, _detail);
        (string Title, Func<LlmProviderDescriptor, bool> Includes)[] groups =
        [
            ("Cloud", provider => !provider.IsLocal && provider.Id != LlmProviderId.Custom),
            ("On this Mac", provider => provider.IsLocal),
            ("Other", provider => !provider.IsLocal && provider.Id == LlmProviderId.Custom)
        ];
        var top = 20d;

        foreach (var (title, includes) in groups)
        {
            var providers = _workspace.Providers.Where(provider => provider.IsAvailable && includes(provider)).ToArray();

            if (providers.Length == 0)
            {
                continue;
            }

            var heading = Prism.CreateLabel(11, UIFontWeight.Semibold, UIColor.SecondaryLabel, title);
            heading.Frame = new CGRect(22, top, ListWidth - 32, 18);
            heading.AccessibilityTraits = UIAccessibilityTrait.Header;
            _providerList.AddSubview(heading);
            top += 22;

            foreach (var provider in providers)
            {
                var row = new ProviderRow(provider) { Frame = new CGRect(10, top, ListWidth - 20, 32) };
                row.AddTarget((_, _) => _ = SelectProviderAsync(provider.Id), UIControlEvent.PrimaryActionTriggered);
                _providers.Add(row);
                _providerList.AddSubview(row);
                top += 33;
            }

            top += 13;
        }

        _providerList.ContentSize = new CGSize(ListWidth, top);
    }

    void BuildDetail()
    {
        _connect = Prism.CreateButton("Connect", true, () => _ = ConnectAsync());
        _reveal = Prism.CreateQuietButton("Show", ToggleKey);
        _edit = Prism.CreateQuietButton("Edit…", ToggleEditing);
        _remove = Prism.CreateQuietButton("Remove Key…", ConfirmRemove);
        _refresh = Prism.CreateQuietButton(string.Empty, () => _ = RefreshModelsAsync(), "arrow.clockwise");
        _refresh.AccessibilityLabel = "Refresh models";
        _refresh.AddInteraction(new UIToolTipInteraction("Refresh models"));
        _done = Prism.CreateQuietButton("Done", Close);

        _about.Lines = 2;
        _error.Lines = 3;
        _notice.Lines = 3;
        _lamp.Layer.CornerRadius = 4.5f;
        _title.AccessibilityTraits = UIAccessibilityTrait.Header;
        _endpoint.Input.AccessibilityLabel = "Endpoint";
        _key.Input.AccessibilityLabel = "API key";
        _key.Input.SecureTextEntry = true;
        _endpoint.Input.EditingChanged += (_, _) => ClearError();
        _key.Input.EditingChanged += (_, _) => ClearError();
        _endpoint.Input.ShouldReturn = _ => StartConnect();
        _key.Input.ShouldReturn = _ => StartConnect();
        _search.Input.AutocorrectionType = UITextAutocorrectionType.No;
        _search.Input.AutocapitalizationType = UITextAutocapitalizationType.None;
        _search.Input.ClearButtonMode = UITextFieldViewMode.WhileEditing;
        _search.Input.AccessibilityLabel = "Search models";
        _search.Input.EditingChanged += (_, _) => FilterModels();

        _models.BackgroundColor = UIColor.Clear;
        _models.SeparatorStyle = UITableViewCellSeparatorStyle.None;
        _models.RowHeight = 50;
        _models.SectionHeaderTopPadding = 0;
        _models.RegisterClassForCellReuse(typeof(ModelCell), CellId);
        _models.DataSource = this;
        _models.Delegate = this;

        _detail.AddSubviews(
            _title, _about, _lamp, _state, _edit, _remove,
            _endpointLabel, _endpoint, _keyLabel, _key, _reveal, _error, _connect,
            _search, _refresh, _models, _notice, _activity, _done);
    }

    public override void ViewDidLayoutSubviews()
    {
        base.ViewDidLayoutSubviews();
        var bounds = View!.Bounds;
        _providerList.Frame = new CGRect(0, 0, ListWidth, bounds.Height);
        _divider.Frame = new CGRect(ListWidth, 0, 0.5, bounds.Height);
        _detail.Frame = new CGRect(ListWidth, 0, bounds.Width - ListWidth, bounds.Height);
        LayoutDetail();
    }

    void LayoutDetail()
    {
        if (_connect is null || _detail.Bounds.Width < 1)
        {
            return;
        }

        var width = _detail.Bounds.Width - Inset * 2;
        var right = _detail.Bounds.Width - Inset;
        _title.Frame = new CGRect(Inset, 22, width, 28);
        var about = _about.SizeThatFits(new CGSize(width, 60));
        _about.Frame = new CGRect(Inset, 52, width, about.Height);
        var top = 52 + about.Height + 18;

        _lamp.Frame = new CGRect(Inset + 2, top + 12, 9, 9);
        _state.Frame = new CGRect(Inset + 22, top + 7, 180, 20);
        var remove = GetWidth(_remove!);
        var edit = GetWidth(_edit!);
        _remove!.Frame = new CGRect(right - remove, top + 2, remove, 30);
        _edit!.Frame = new CGRect(right - remove - edit - 8, top + 2, edit, 30);
        top += 46;

        if (_isEditing)
        {
            if (!_endpoint.Hidden)
            {
                _endpointLabel.Frame = new CGRect(Inset, top, width, 18);
                _endpoint.Frame = new CGRect(Inset, top + 22, width, 34);
                top += 70;
            }

            if (!_key.Hidden)
            {
                var reveal = GetWidth(_reveal!);
                _keyLabel.Frame = new CGRect(Inset, top, width, 18);
                _key.Frame = new CGRect(Inset, top + 22, width - reveal - 8, 34);
                _reveal!.Frame = new CGRect(right - reveal, top + 24, reveal, 30);
                top += 70;
            }

            var connect = Math.Max(116, GetWidth(_connect) + 8);
            _connect.Frame = new CGRect(Inset, top + 4, connect, 36);
            var error = _error.SizeThatFits(new CGSize(width, 80));
            _error.Frame = new CGRect(Inset, top + 52, width, error.Height);
        }
        else
        {
            _search.Frame = new CGRect(Inset, top, width - 42, 32);
            _refresh!.Frame = new CGRect(right - 34, top, 34, 32);
            var bottom = _detail.Bounds.Height - 70;
            var notice = string.IsNullOrEmpty(_notice.Text) ? 0 : _notice.SizeThatFits(new CGSize(width, 60)).Height + 10;
            _models.Frame = new CGRect(Inset - 10, top + 42, width + 20, Math.Max(0, bottom - top - 42 - notice));
            _notice.Frame = new CGRect(Inset, bottom - notice + 8, width, Math.Max(0, notice - 8));
            _activity.Center = new CGPoint(_detail.Bounds.Width / 2, top + 130);
        }

        _done!.Frame = new CGRect(right - 92, _detail.Bounds.Height - 54, 92, 34);
    }

    static double GetWidth(UIButton button) =>
        Math.Ceiling(button.SizeThatFits(new CGSize(400, 34)).Width);

    // ------------------------------------------------------------------ Render

    void Render()
    {
        var provider = _workspace.Provider;
        _title.Text = provider.Name;
        _about.Text = provider switch
        {
            { Id: LlmProviderId.Unsloth } =>
                "Start Unsloth Studio and load a model. Then create a key in its Settings, under API.",
            { IsLocal: true } =>
                "Uses a server on this Mac or on your private network. Start that server first.",
            { RequiresApiKey: false } =>
                "Uses any endpoint with the OpenAI chat format. The key is optional.",
            _ => $"{provider.Name} checks your key. Then the key stays in the secure storage of this Mac."
        };

        foreach (var row in _providers)
        {
            row.SetState(row.Provider.Id == provider.Id, _workspace.ConnectionState);
        }

        var (color, state) = EngineState.Describe(_workspace.ConnectionState);
        _state.Text = state;
        EngineState.ApplyLamp(_lamp, color, _workspace.ConnectionState);

        var hasKeyField = provider.RequiresApiKey || provider.Id == LlmProviderId.Custom;
        var hasEndpointField = provider.IsLocal || provider.Id == LlmProviderId.Custom;
        var hasSavedConnection = provider.RequiresApiKey
            ? !string.IsNullOrWhiteSpace(_workspace.ApiKey)
            : _workspace.ConnectionState != LlmConnectionState.NotConnected;

        SetVisible(_isEditing && hasEndpointField, _endpointLabel, _endpoint);
        SetVisible(_isEditing && hasKeyField, _keyLabel, _key, _reveal!);
        SetVisible(_isEditing, _connect!, _error);
        SetVisible(!_isEditing, _search, _refresh!, _models, _notice);
        SetVisible(_workspace.HasConnection, _edit!);
        SetTitle(_edit!, _isEditing ? "Cancel" : "Edit…");
        _remove!.Hidden = !hasSavedConnection;
        SetTitle(_remove, provider.IsLocal ? "Reset…" : "Remove Key…");
        _key.Input.Placeholder = !string.IsNullOrWhiteSpace(_workspace.ApiKey)
            ? "Keep the saved key, or paste a new one"
            : provider.RequiresApiKey ? $"Paste your {provider.Name} key" : "Optional";

        FilterModels();
    }

    static void SetVisible(bool isVisible, params UIView[] views)
    {
        foreach (var view in views)
        {
            view.Hidden = !isVisible;
        }
    }

    static void SetTitle(UIButton button, string title)
    {
        if (button.Configuration is { } configuration && configuration.Title != title)
        {
            configuration.Title = title;
            button.Configuration = configuration;
        }
    }

    static void SetBusy(UIButton button, bool isBusy)
    {
        if (button.Configuration is { } configuration)
        {
            configuration.ShowsActivityIndicator = isBusy;
            button.Configuration = configuration;
        }

        button.Enabled = !isBusy;
    }

    void LoadEditor()
    {
        _endpoint.Input.Text = _workspace.Endpoint.AbsoluteUri;
        _key.Input.Text = string.Empty;
        _key.Input.SecureTextEntry = true;
        SetTitle(_reveal!, "Show");
        _error.Text = null;
    }

    void SetEditing(bool isEditing)
    {
        if (_isEditing == isEditing)
        {
            return;
        }

        _isEditing = isEditing;
        LoadEditor();
        Render();
        UIView[] arriving = isEditing
            ? [_endpointLabel, _endpoint, _keyLabel, _key, _reveal!, _connect!]
            : [_search, _refresh!, _models];
        var delay = 0d;

        foreach (var view in arriving.Where(view => !view.Hidden))
        {
            Motion.Rise(view, delay, 10);
            delay += 0.025;
        }
    }

    // ---------------------------------------------------------------- Provider

    async Task SelectProviderAsync(LlmProviderId providerId)
    {
        if (_isConnecting || _testingId is not null || providerId == _workspace.Provider.Id)
        {
            return;
        }

        ResetRequests();
        _search.Input.Text = string.Empty;
        SetNotice(null, false);
        _isEditing = false;
        var connection = _workspace.SelectProviderAsync(providerId);
        LoadEditor();
        Motion.Reveal(_title, duration: 0.45);

        if (await connection is { } error)
        {
            SetEditing(true);
            ShowError(error);
            return;
        }

        if (_workspace.Provider.Id == providerId)
        {
            SetEditing(!_workspace.HasConnection);
            Render();

            if (_workspace.Models.Count == 0)
            {
                await RefreshModelsAsync();
            }
        }
    }

    void ResetRequests()
    {
        _cancellation.Cancel();
        _cancellation.Dispose();
        _cancellation = new CancellationTokenSource();
    }

    void ToggleEditing() => SetEditing(!_isEditing);

    void ToggleKey()
    {
        _key.Input.SecureTextEntry = !_key.Input.SecureTextEntry;
        SetTitle(_reveal!, _key.Input.SecureTextEntry ? "Show" : "Hide");
        LayoutDetail();
    }

    bool StartConnect()
    {
        _ = ConnectAsync();
        return false;
    }

    async Task ConnectAsync()
    {
        if (_isConnecting)
        {
            return;
        }

        _isConnecting = true;
        ClearError();
        SetBusy(_connect!, true);

        try
        {
            await _workspace.ConnectAsync(_endpoint.Input.Text ?? string.Empty, _key.Input.Text);

            // Requests to the previous server do not count for this one.
            ResetRequests();
            SetEditing(false);
            await RefreshModelsAsync();
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            _isConnecting = false;
            SetBusy(_connect!, false);
        }
    }

    void ClearError()
    {
        if (!string.IsNullOrEmpty(_error.Text))
        {
            _error.Text = null;
        }
    }

    void ShowError(string message)
    {
        _error.Text = message;
        LayoutDetail();
        Motion.Rise(_error, 0, -8);
        UIAccessibility.PostNotification(UIAccessibilityPostNotification.Announcement, new NSString(message));
    }

    void ConfirmRemove()
    {
        var provider = _workspace.Provider;
        var message = provider.IsLocal
            ? provider.RequiresApiKey
                ? $"This returns {provider.Name} to its default endpoint and removes its saved key. Your model stays selected."
                : $"This returns {provider.Name} to its default endpoint. Your model stays selected."
            : $"This removes the {provider.Name} key from this Mac. Your model stays selected.";
        var alert = UIAlertController.Create(
            provider.IsLocal ? "Reset this connection?" : "Remove this API key?",
            message,
            UIAlertControllerStyle.Alert);
        alert.AddAction(UIAlertAction.Create("Cancel", UIAlertActionStyle.Cancel, null));
        alert.AddAction(UIAlertAction.Create(
            provider.IsLocal ? "Reset" : "Remove Key",
            UIAlertActionStyle.Destructive,
            action => _ = RemoveAsync()));
        PresentViewController(alert, true, null);
    }

    async Task RemoveAsync()
    {
        try
        {
            ResetRequests();
            await _workspace.RemoveConnectionAsync();
            SetEditing(true);
            LoadEditor();
        }
        catch (Exception ex)
        {
            SetEditing(true);
            ShowError(ex.Message);
        }
    }

    // ------------------------------------------------------------------ Models

    async Task RefreshModelsAsync()
    {
        if (_modelLoad == _cancellation || !_workspace.HasConnection)
        {
            return;
        }

        var cancellation = _cancellation;
        var token = cancellation.Token;
        _modelLoad = cancellation;
        _refresh!.Enabled = false;

        if (_workspace.Models.Count == 0)
        {
            _activity.StartAnimating();
        }

        SetNotice(null, false);

        try
        {
            await _workspace.RefreshModelsAsync(token);

            if (_workspace.Model is { } model && _workspace.Models.All(candidate => candidate.Id != model.Id))
            {
                SetNotice("Your saved model is not in this list. Enter its ID above to test it again.", false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            SetNotice(_workspace.Models.Count > 0
                ? "The list could not be refreshed. It shows the last models. You can still enter a model ID."
                : $"The model list is not available: {ex.Message} You can still enter a model ID.", true);
        }
        finally
        {
            if (_modelLoad == cancellation)
            {
                _modelLoad = null;
                _refresh.Enabled = true;
                _activity.StopAnimating();
            }
        }
    }

    void FilterModels()
    {
        var query = _search.Input.Text?.Trim() ?? string.Empty;
        _filtered = query.Length == 0
            ? _workspace.Models
            : _workspace.Models.Where(model =>
                model.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                model.Id.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                model.Provider.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();

        // The list is not always complete, so any typed ID can be tested.
        _manualId = query.Length > 0 && _workspace.Models.All(model => model.Id != query) ? query : null;
        _models.ReloadData();
        LayoutDetail();
    }

    void SetNotice(string? message, bool isError)
    {
        _notice.Text = message;
        _notice.TextColor = isError ? Prism.Danger : UIColor.SecondaryLabel;
        LayoutDetail();
    }

    async Task SelectModelAsync(LlmModel model)
    {
        if (_testingId is not null)
        {
            return;
        }

        var token = _cancellation.Token;
        _testingId = model.Id;
        SetNotice(_workspace.Provider.IsLocal
            ? $"Testing {model.Name} with a small request…"
            : $"Testing {model.Name} with a small request. {_workspace.Provider.Name} can charge for it…", false);
        _models.ReloadData();

        try
        {
            await _workspace.TestAndSelectModelAsync(model, token);
            token.ThrowIfCancellationRequested();
            SetNotice($"{model.Name} is ready.", false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            SetNotice($"{model.Name} did not pass the format test, so it cannot translate: {ex.Message}", true);
        }
        finally
        {
            _testingId = null;
            _models.ReloadData();
        }
    }

    [Export("numberOfSectionsInTableView:")]
    public nint NumberOfSections(UITableView tableView) => 2;

    public nint RowsInSection(UITableView tableView, nint section) =>
        section == ManualSection ? _manualId is null ? 0 : 1 : _filtered.Count;

    public UITableViewCell GetCell(UITableView tableView, NSIndexPath indexPath)
    {
        var cell = (ModelCell)tableView.DequeueReusableCell(CellId, indexPath);

        if (indexPath.Section == ManualSection)
        {
            cell.SetModel($"Use “{_manualId}”", "Tests this exact model ID", false, _testingId == _manualId);
            return cell;
        }

        var model = _filtered[indexPath.Row];
        var limit = LlmSettings.GetParallelRequestLimit(_workspace.Provider, model, _workspace.Concurrency);
        var facts = new List<string>();

        if (!_workspace.Provider.IsLocal)
        {
            facts.Add(model.PriceDescription);
        }

        facts.Add(limit == 1 ? "1 request at a time" : $"{limit} parallel requests");

        if (model.RequiresReasoning)
        {
            facts.Add("always reasons");
        }

        if (model.Name != model.Id)
        {
            facts.Add(model.Id);
        }

        cell.SetModel(
            model.Name,
            string.Join(" · ", facts),
            model.Id == _workspace.Model?.Id && _workspace.IsModelVerified,
            model.Id == _testingId);
        return cell;
    }

    [Export("tableView:didSelectRowAtIndexPath:")]
    public void RowSelected(UITableView tableView, NSIndexPath indexPath)
    {
        tableView.DeselectRow(indexPath, true);
        var model = indexPath.Section == ManualSection
            ? new LlmModel(_manualId!, _manualId!, null, null) { Provider = _workspace.Provider.Name }
            : _filtered[indexPath.Row];
        _ = SelectModelAsync(model);
    }

    // ------------------------------------------------------------------- Close

    public override UIKeyCommand[] KeyCommands =>
    [
        UIKeyCommand.Create(UIKeyCommand.Escape, 0, new Selector(nameof(Close)))
    ];

    [Export(nameof(Close))]
    void Close() => DismissViewController(true, null);

    sealed class ProviderRow : HoverControl
    {
        readonly UIView _selection = new() { BackgroundColor = UIColor.SecondarySystemFill, Alpha = 0 };
        readonly UILabel _name = Prism.CreateLabel(13, UIFontWeight.Regular, UIColor.Label);
        readonly UIView _lamp = new() { Alpha = 0 };

        public ProviderRow(LlmProviderDescriptor provider)
            : base(9)
        {
            Provider = provider;
            _name.Text = provider.Name;
            _name.AdjustsFontSizeToFitWidth = true;
            _name.MinimumScaleFactor = 0.85f;
            _lamp.Layer.CornerRadius = 4;
            _selection.UserInteractionEnabled = false;
            Prism.SetCornerRadius(_selection, 9);
            AddSubviews(_selection, _name, _lamp);
            AccessibilityLabel = provider.Name;
        }

        public LlmProviderDescriptor Provider { get; }

        public void SetState(bool isSelected, LlmConnectionState state)
        {
            AccessibilityTraits = isSelected
                ? UIAccessibilityTrait.Button | UIAccessibilityTrait.Selected
                : UIAccessibilityTrait.Button;
            Motion.Fade(() =>
            {
                _selection.Alpha = isSelected ? 1 : 0;
                _lamp.Alpha = isSelected ? 1 : 0;
            });
            _name.Font = UIFont.SystemFontOfSize(13, isSelected ? UIFontWeight.Semibold : UIFontWeight.Regular)!;
            SetNeedsLayout();

            if (isSelected)
            {
                EngineState.ApplyLamp(_lamp, EngineState.Describe(state).Color, state);
            }
        }

        public override void LayoutSubviews()
        {
            base.LayoutSubviews();
            _selection.Frame = Bounds;
            _name.Frame = new CGRect(12, 0, Math.Max(0, Bounds.Width - 12 - (_lamp.Alpha > 0 ? 26 : 8)), Bounds.Height);
            _lamp.Frame = new CGRect(Bounds.Width - 20, Bounds.Height / 2 - 4, 8, 8);
        }
    }

    sealed class ModelCell : UITableViewCell
    {
        readonly UILabel _name = Prism.CreateLabel(13, UIFontWeight.Medium, UIColor.Label);
        readonly UILabel _facts = Prism.CreateLabel(11.5f, UIFontWeight.Regular, UIColor.SecondaryLabel);
        readonly UIImageView _check = new(Prism.Symbol("checkmark.circle.fill", 15)!)
        {
            TintColor = Prism.Success,
            ContentMode = UIViewContentMode.Center,
            Hidden = true
        };
        readonly UIActivityIndicatorView _activity = new(UIActivityIndicatorViewStyle.Medium);
        bool _isHovered;

        [Export("initWithStyle:reuseIdentifier:")]
        public ModelCell(UITableViewCellStyle style, NSString reuseIdentifier)
            : base(style, reuseIdentifier)
        {
            _name.LineBreakMode = UILineBreakMode.MiddleTruncation;
            _facts.LineBreakMode = UILineBreakMode.TailTruncation;
            ConfigurationUpdateHandler = (cell, state) =>
            {
                var background = UIBackgroundConfiguration.ClearConfiguration;
                background.CornerRadius = 10;
                background.BackgroundColor = state.Highlighted || state.Selected
                    ? UIColor.SecondarySystemFill
                    : _isHovered ? UIColor.QuaternarySystemFill : UIColor.Clear;
                cell.BackgroundConfiguration = background;
            };
            AddGestureRecognizer(new UIHoverGestureRecognizer(gesture =>
            {
                _isHovered = gesture.State is UIGestureRecognizerState.Began or UIGestureRecognizerState.Changed;
                SetNeedsUpdateConfiguration();
            }));
            ContentView.AddSubviews(_name, _facts, _check, _activity);
            IsAccessibilityElement = true;
            AccessibilityTraits = UIAccessibilityTrait.Button;
        }

        public void SetModel(string name, string facts, bool isSelected, bool isTesting)
        {
            _name.Text = name;
            _facts.Text = facts;

            if (_check.Hidden && isSelected && !isTesting)
            {
                Motion.DrawSymbol(_check);
            }

            _check.Hidden = !isSelected || isTesting;

            if (isTesting)
            {
                _activity.StartAnimating();
            }
            else
            {
                _activity.StopAnimating();
            }

            AccessibilityLabel = $"{name}, {facts}";
            AccessibilityValue = isTesting ? "Testing" : isSelected ? "Selected" : null;
        }

        public override void LayoutSubviews()
        {
            base.LayoutSubviews();
            var width = ContentView.Bounds.Width;
            _name.Frame = new CGRect(12, 7, Math.Max(0, width - 56), 18);
            _facts.Frame = new CGRect(12, 26, Math.Max(0, width - 56), 16);
            _check.Frame = new CGRect(width - 36, 0, 24, Bounds.Height);
            _activity.Center = new CGPoint(width - 24, Bounds.Height / 2);
        }
    }
}
