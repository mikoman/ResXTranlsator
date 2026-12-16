using CoreGraphics;
using Foundation;
using UIKit;

namespace ResXTranslator.Workbench;

/// <summary>
/// The engine and the settings before a run, the active requests during a run,
/// and the totals after it.
/// </summary>
sealed class WorkbenchInspectorController(TranslationWorkspace workspace) : UIViewController, IUITextViewDelegate
{
    const double SideInset = 18;
    readonly UIScrollView _scroll = new() { AlwaysBounceVertical = true };
    readonly UIStackView _setup = CreateStack();
    readonly UIStackView _activity = CreateStack();
    readonly UIStackView _summary = CreateStack();
    readonly EngineCard _engine = new();
    readonly StrandSlider _limit = new();
    readonly UILabel _limitLabel = CreateNote();
    readonly UILabel _limitNote = CreateNote();
    readonly UITextView _domain = new()
    {
        Font = UIFont.SystemFontOfSize(12.5f),
        BackgroundColor = Prism.Well,
        TextContainerInset = new UIEdgeInsets(9, 7, 9, 7)
    };
    readonly WellField _brief = new("Describe your product", Prism.Well, 12.5f, 9);
    readonly UILabel _domainNote = CreateNote();
    readonly Dictionary<int, RequestRow> _requestRows = [];
    readonly UIStackView _requests = CreateStack(0);
    readonly UILabel _requestNote = CreateNote();
    UIStackView? _editButtons;
    UIButton? _draft;
    CancellationTokenSource? _draftCancellation;
    string? _shownInstructions;

    public required Action OpenEngine { get; init; }

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        View!.AddSubview(_scroll);

        if (OperatingSystem.IsMacCatalystVersionAtLeast(26))
        {
            _scroll.TopEdgeEffect.Style = UIScrollEdgeEffectStyle.SoftStyle;
        }

        _scroll.AddSubviews(_setup, _activity, _summary);
        BuildSetup();
        BuildActivity();
        _activity.Alpha = 0;
        _summary.Alpha = 0;
        RenderProvider();
        RenderSettings();
    }

    static UIStackView CreateStack(nfloat spacing = default) => new()
    {
        Axis = UILayoutConstraintAxis.Vertical,
        Spacing = spacing
    };

    static UILabel CreateNote() => new()
    {
        Font = UIFont.SystemFontOfSize(11.5f)!,
        TextColor = UIColor.SecondaryLabel,
        Lines = 0
    };

    static UILabel CreateHeading(string text)
    {
        var label = Prism.CreateLabel(12, UIFontWeight.Semibold, UIColor.Label, text);
        label.AccessibilityTraits = UIAccessibilityTrait.Header;
        return label;
    }

    void BuildSetup()
    {
        _engine.AddTarget((_, _) => OpenEngine(), UIControlEvent.PrimaryActionTriggered);
        _engine.HeightAnchor.ConstraintEqualTo(70).Active = true;

        _limit.AddTarget((_, _) => workspace.SaveConcurrency(_limit.Value), UIControlEvent.ValueChanged);

        Prism.SetCornerRadius(_domain, 11);
        _domain.WeakDelegate = this;
        _domain.AccessibilityLabel = "Domain and tone";
        _domain.HeightAnchor.ConstraintEqualTo(148).Active = true;

        var save = Prism.CreateQuietButton("Save", SaveDomain);
        var revert = Prism.CreateQuietButton("Revert", RevertDomain);
        _editButtons = new UIStackView([save, revert])
        {
            Axis = UILayoutConstraintAxis.Horizontal,
            Spacing = 8,
            Distribution = UIStackViewDistribution.FillEqually,
            Hidden = true,
            Alpha = 0
        };

        _draft = Prism.CreateQuietButton("Draft", () => _ = DraftAsync(), "sparkles");
        _brief.Input.AccessibilityLabel = _brief.Input.Placeholder;
        _brief.Input.EditingChanged += (_, _) => RenderDraft();
        _brief.Input.ShouldReturn = field =>
        {
            _ = DraftAsync();
            return true;
        };
        _brief.HeightAnchor.ConstraintEqualTo(30).Active = true;
        _draft.SetContentCompressionResistancePriority(1000, UILayoutConstraintAxis.Horizontal);
        _draft.SetContentHuggingPriority(1000, UILayoutConstraintAxis.Horizontal);
        var draftRow = new UIStackView([_brief, _draft])
        {
            Axis = UILayoutConstraintAxis.Horizontal,
            Spacing = 7
        };

        var restore = UIButton.GetButton(
            UIButtonConfiguration.PlainButtonConfiguration,
            UIAction.Create(_ => RestoreDefault()));
        restore.PreferredBehavioralStyle = UIBehavioralStyle.Pad;
        var restoreConfiguration = restore.Configuration!;
        restoreConfiguration.Title = "Restore Default";
        restoreConfiguration.BaseForegroundColor = Prism.IndigoText;
        restoreConfiguration.ContentInsets = new NSDirectionalEdgeInsets(2, 0, 2, 0);
        restore.Configuration = restoreConfiguration;
        Prism.SetButtonFont(restore, 11.5f, UIFontWeight.Regular);
        restore.HorizontalAlignment = UIControlContentHorizontalAlignment.Leading;

        var limitHeading = CreateHeading("Parallel requests");
        var domainHeading = CreateHeading("Domain and tone");
        UIView[] views =
        [
            CreateHeading("Engine"), _engine, limitHeading, _limit, _limitLabel, _limitNote,
            domainHeading, _domain, _editButtons, draftRow, _domainNote, restore
        ];

        foreach (var view in views)
        {
            _setup.AddArrangedSubview(view);
            _setup.SetCustomSpacing(8, view);
        }

        _setup.SetCustomSpacing(24, _engine);
        _setup.SetCustomSpacing(3, _limitLabel);
        _setup.SetCustomSpacing(24, _limitNote);
    }

    void BuildActivity()
    {
        _activity.Spacing = 8;
        _activity.AddArrangedSubview(CreateHeading("Activity"));
        _activity.AddArrangedSubview(_requests);
        _activity.AddArrangedSubview(_requestNote);
    }

    public override void ViewDidLayoutSubviews()
    {
        base.ViewDidLayoutSubviews();
        _scroll.Frame = View!.Bounds;
        LayoutStacks();
    }

    void LayoutStacks()
    {
        var safe = _scroll.AdjustedContentInset;
        var width = Math.Max(0, _scroll.Bounds.Width - safe.Left - safe.Right - SideInset * 2);

        if (width < 1)
        {
            return;
        }

        var height = 0d;

        foreach (var stack in new[] { _setup, _activity, _summary })
        {
            var size = stack.SystemLayoutSizeFittingSize(
                new CGSize(width, 0),
                (float)UILayoutPriority.Required,
                (float)UILayoutPriority.FittingSizeLevel);
            stack.Frame = new CGRect(SideInset, 12, width, size.Height);

            if (stack.Alpha > 0)
            {
                height = Math.Max(height, size.Height + 40);
            }
        }

        _scroll.ContentSize = new CGSize(_scroll.Bounds.Width - safe.Left - safe.Right, height);
    }

    void Show(UIStackView stack)
    {
        if (stack.Alpha > 0)
        {
            LayoutStacks();
            return;
        }

        foreach (var other in new[] { _setup, _activity, _summary })
        {
            if (other != stack)
            {
                Motion.Fade(() => other.Alpha = 0);
            }
        }

        stack.Alpha = 1;
        LayoutStacks();
        var delay = 0.04;

        foreach (var view in stack.ArrangedSubviews.Where(view => !view.Hidden))
        {
            Motion.Rise(view, delay, 10);
            delay += 0.025;
        }
    }

    // ------------------------------------------------------------------- Setup

    public void ShowSetup() => Show(_setup);

    public void RenderProvider()
    {
        if (!IsViewLoaded)
        {
            return;
        }

        _engine.SetState(workspace);
        RenderLimitNote();
        RenderDraft();
        RenderDraftNote();
        LayoutStacks();
    }

    public void RenderSettings()
    {
        if (!IsViewLoaded)
        {
            return;
        }

        _limit.Value = workspace.Concurrency;

        // Text that is not saved stays. Only the saved text follows the settings.
        if (_shownInstructions is null || (_domain.Text ?? string.Empty).Trim() == _shownInstructions)
        {
            _domain.Text = workspace.DomainInstructions;
        }

        _shownInstructions = workspace.DomainInstructions;

        RenderLimitNote();
        RenderEditButtons();
        LayoutStacks();
    }

    void RenderLimitNote()
    {
        var effective = workspace.EffectiveConcurrency;
        _limitLabel.Text = workspace.Concurrency == 1
            ? "1 request at a time"
            : $"Up to {workspace.Concurrency} requests at the same time";
        _limitNote.Text = (effective < workspace.Concurrency, workspace.Provider) switch
        {
            (true, _) => $"This model uses {effective}. Free and unpriced OpenRouter models have a fixed limit.",
            (_, { IsLocal: true }) => "Match the limit of your local server. More requests use more memory.",
            (_, { Id: LlmProviderId.OpenRouter }) => "Free and unpriced models always use 2. More requests can cost more.",
            _ => "More requests can cost more or reach the provider's rate limit."
        };
    }

    bool IsDomainEdited => !string.Equals(
        (_domain.Text ?? string.Empty).Trim(),
        workspace.DomainInstructions,
        StringComparison.Ordinal);

    [Export("textViewDidChange:")]
    public void Changed(UITextView textView) => RenderEditButtons();

    void RenderEditButtons()
    {
        if (_editButtons is null || _editButtons.Hidden == !IsDomainEdited)
        {
            return;
        }

        var isEdited = IsDomainEdited;
        Motion.Spring(() =>
        {
            _editButtons.Hidden = !isEdited;
            _editButtons.Alpha = isEdited ? 1 : 0;
            LayoutStacks();
            _setup.LayoutIfNeeded();
        }, duration: 0.34, damping: 0.9);
    }

    void SaveDomain()
    {
        var text = _domain.Text?.Trim();

        if (string.IsNullOrWhiteSpace(text))
        {
            ShowDomainNote("Write instructions first, or restore the default.", true);
            return;
        }

        workspace.SaveDomainInstructions(text);
        _domain.ResignFirstResponder();
        RenderEditButtons();
        RenderDraftNote();

        // The saved text answers with one pass of light.
        Motion.Reveal(_domain, duration: 0.5);
    }

    void RevertDomain()
    {
        _domain.Text = workspace.DomainInstructions;
        Motion.Reveal(_domain, fromRight: true, duration: 0.5);
        _domain.ResignFirstResponder();
        RenderEditButtons();
        RenderDraftNote();
    }

    void RestoreDefault()
    {
        if (_draftCancellation is not null)
        {
            return;
        }

        _domain.Text = LlmSettings.DefaultDomainInstructions;
        Motion.Reveal(_domain, duration: 0.5);
        RenderEditButtons();
        RenderDraftNote();
    }

    void RenderDraft()
    {
        if (_draft is not null)
        {
            _draft.Enabled = _draftCancellation is null && workspace.CanDraftInstructions &&
                !string.IsNullOrWhiteSpace(_brief.Input.Text);
        }
    }

    void RenderDraftNote() => ShowDomainNote(
        workspace is { CanDraftInstructions: true, Model: { } model }
            ? workspace.Provider.IsLocal
                ? $"A draft sends your description to {model.Name}."
                : $"A draft sends your description to {model.Name}. {workspace.Provider.Name} can charge for it."
            : "Connect an engine and choose a model to draft with AI.",
        false);

    void ShowDomainNote(string text, bool isError)
    {
        _domainNote.Text = text;
        _domainNote.TextColor = isError ? Prism.Danger : UIColor.SecondaryLabel;
        LayoutStacks();
    }

    async Task DraftAsync()
    {
        var brief = _brief.Input.Text?.Trim();

        if (_draftCancellation is not null || string.IsNullOrWhiteSpace(brief) ||
            workspace is not { CanDraftInstructions: true, Model: { } model })
        {
            return;
        }

        _draftCancellation = new CancellationTokenSource();
        _domain.Editable = false;
        SetDraftBusy(true);
        ShowDomainNote($"{model.Name} writes a draft…", false);

        try
        {
            var text = await workspace.Client.GenerateDomainInstructionsAsync(
                workspace.Profile,
                model,
                brief,
                _draftCancellation.Token);
            _domain.Text = text;
            Motion.Reveal(_domain, duration: 0.8);
            ShowDomainNote("Review the draft. Then select Save.", false);
        }
        catch (Exception ex)
        {
            ShowDomainNote(ex.Message, true);
        }
        finally
        {
            _draftCancellation.Dispose();
            _draftCancellation = null;
            _domain.Editable = true;
            SetDraftBusy(false);
            RenderEditButtons();
        }
    }

    void SetDraftBusy(bool isBusy)
    {
        if (_draft?.Configuration is { } configuration)
        {
            configuration.ShowsActivityIndicator = isBusy;
            _draft.Configuration = configuration;
        }

        RenderDraft();
    }

    // ---------------------------------------------------------------- Activity

    public void ShowActivity()
    {
        foreach (var row in _requestRows.Values)
        {
            row.RemoveFromSuperview();
        }

        _requestRows.Clear();
        _requestNote.Text = workspace.StatusMessage;
        Show(_activity);
    }

    public void RenderActivity()
    {
        if (workspace.Progress is not { } progress)
        {
            _requestNote.Text = workspace.StatusMessage;
            return;
        }

        var requests = workspace.ActiveRequests
            .GroupBy(request => request.Slot)
            .ToDictionary(group => group.Key, group => group.Last());
        var isChanged = false;

        foreach (var (slot, request) in requests.OrderBy(pair => pair.Key))
        {
            if (!_requestRows.TryGetValue(slot, out var row))
            {
                row = new RequestRow();
                _requestRows[slot] = row;
                var position = _requestRows.Keys.Count(key => key < slot);
                _requests.InsertArrangedSubview(row, (nuint)position);
                Motion.Rise(row, 0, 8);
                isChanged = true;
            }

            row.Render(slot, request);
        }

        // A worker keeps its row between two batches. The row leaves when no
        // batch is left for it.
        if (progress.CompletedBatches + requests.Count >= progress.TotalBatches)
        {
            foreach (var slot in _requestRows.Keys.Except(requests.Keys).ToArray())
            {
                _requestRows.Remove(slot, out var row);
                Motion.Fade(() => row!.Alpha = 0, () => row!.RemoveFromSuperview());
                isChanged = true;
            }
        }

        _requestNote.Text = $"{progress.CompletedBatches:N0} of {progress.TotalBatches:N0} batches complete";

        if (isChanged)
        {
            LayoutStacks();
        }
    }

    // ----------------------------------------------------------------- Summary

    public void ShowSummary(RunSummary summary)
    {
        foreach (var view in _summary.ArrangedSubviews)
        {
            view.RemoveFromSuperview();
        }

        var heading = CreateHeading("Run summary");
        _summary.AddArrangedSubview(heading);
        _summary.SetCustomSpacing(8, heading);
        AddFact("Strings", summary.Strings.ToString("N0"));
        AddFact("Saved files", summary.Files.ToString("N0"));
        AddFact("Time", TranslationWorkspace.FormatRunDuration(summary.Elapsed));
        AddFact("Parallel requests", summary.ParallelRequestLimit.ToString("N0"));
        AddFact("Input tokens", summary.Usage.PromptTokens.ToString("N0"));
        AddFact("Output tokens", summary.Usage.CompletionTokens.ToString("N0"));

        if (summary.Usage.ReasoningTokens > 0)
        {
            AddFact("Reasoning tokens", summary.Usage.ReasoningTokens.ToString("N0"));
        }

        AddFact("Total tokens", summary.Usage.TotalTokens.ToString("N0"));
        _summary.SetCustomSpacing(10, _summary.ArrangedSubviews[^1]);
        var model = CreateNote();
        model.Text = $"Translated by {summary.ModelName}";
        _summary.AddArrangedSubview(model);
        Show(_summary);
    }

    void AddFact(string name, string value)
    {
        var row = new FactRow(name, value);
        _summary.AddArrangedSubview(row);
        _summary.SetCustomSpacing(1, row);
    }

    // ------------------------------------------------------------------- Views

    sealed class EngineCard : HoverControl
    {
        readonly UIView _lamp = new();
        readonly UILabel _name = Prism.CreateLabel(13, UIFontWeight.Semibold, UIColor.Label);
        readonly UILabel _state = Prism.CreateLabel(12, UIFontWeight.Regular, UIColor.SecondaryLabel);
        readonly UILabel _model = Prism.CreateLabel(12, UIFontWeight.Regular, UIColor.SecondaryLabel);

        public EngineCard()
            : base(14, 0.72f, Prism.Well)
        {
            _lamp.Layer.CornerRadius = 4.5f;
            _state.TextAlignment = UITextAlignment.Right;
            _model.LineBreakMode = UILineBreakMode.MiddleTruncation;
            AddSubviews(_lamp, _name, _state, _model);
            AccessibilityHint = "Opens the engine settings";
        }

        public void SetState(TranslationWorkspace workspace)
        {
            var (color, state) = EngineState.Describe(workspace.ConnectionState);
            _name.Text = workspace.Provider.Name;
            _state.Text = state;
            _model.Text = workspace switch
            {
                { HasConnection: false } => "Select to connect",
                { Model: null } => "No model selected",
                { IsModelUnavailable: true } => "Model unavailable",
                { IsModelVerified: false } => $"{workspace.Model.Name} needs a test",
                _ => workspace.Model.Name
            };
            AccessibilityLabel = $"Engine, {_name.Text}";
            AccessibilityValue = $"{state}, {_model.Text}";
            EngineState.ApplyLamp(_lamp, color, workspace.ConnectionState);
        }

        public override void LayoutSubviews()
        {
            base.LayoutSubviews();
            var right = Bounds.Width - 12;
            var state = Math.Min(130, Math.Ceiling(_state.SizeThatFits(CGSize.Empty).Width));
            _lamp.Frame = new CGRect(13, 17, 9, 9);
            _state.Frame = new CGRect(right - state, 12, state, 19);
            _name.Frame = new CGRect(31, 12, Math.Max(0, right - state - 37), 19);
            _model.Frame = new CGRect(13, 39, Math.Max(0, right - 13), 18);
        }
    }

    sealed class RequestRow : UIView
    {
        readonly UIView _mark = new();
        readonly UILabel _file = Prism.CreateLabel(12.5f, UIFontWeight.Medium, UIColor.Label);
        readonly UILabel _time = Prism.CreateCounterLabel(11.5f, UIFontWeight.Regular, UIColor.SecondaryLabel);
        readonly UILabel _phase = Prism.CreateCounterLabel(11.5f, UIFontWeight.Regular, UIColor.SecondaryLabel);
        readonly UIView _line = new() { BackgroundColor = UIColor.Separator };

        public RequestRow()
        {
            _mark.Layer.CornerRadius = 4;
            _file.LineBreakMode = UILineBreakMode.MiddleTruncation;
            _time.TextAlignment = UITextAlignment.Right;
            AddSubviews(_mark, _file, _time, _phase, _line);
            HeightAnchor.ConstraintEqualTo(50).Active = true;
            IsAccessibilityElement = true;
        }

        public void Render(int slot, ActiveRequest request)
        {
            var elapsed = DateTimeOffset.UtcNow - request.StartedAt;
            var isRetry = request.Stage == LlmTranslationStage.Retrying;
            var color = isRetry ? Prism.Amber : Prism.Strand(slot);

            if (_mark.BackgroundColor != color)
            {
                Motion.Fade(() => _mark.BackgroundColor = color, duration: 0.3);
            }

            _file.Text = request.FileName;
            _time.Text = $"{(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}";
            _phase.Text = $"Batch {request.BatchNumber:N0} of {request.BatchCount:N0} · " + request.Stage switch
            {
                LlmTranslationStage.Sending => "sending",
                LlmTranslationStage.ReceivingResponse => $"{request.ResponseCharacters:N0} characters",
                LlmTranslationStage.ValidatingResponse => "checking",
                LlmTranslationStage.Retrying => $"retry {request.AttemptNumber} of {request.MaximumAttempts}",
                _ => "waiting"
            };
            AccessibilityLabel = $"{_file.Text}, {_phase.Text}";
        }

        public override void LayoutSubviews()
        {
            base.LayoutSubviews();
            _mark.Frame = new CGRect(0, 12, 10, 10);
            _time.Frame = new CGRect(Bounds.Width - 44, 8, 44, 18);
            _file.Frame = new CGRect(20, 8, Math.Max(0, Bounds.Width - 68), 18);
            _phase.Frame = new CGRect(20, 26, Math.Max(0, Bounds.Width - 20), 16);
            _line.Frame = new CGRect(0, Bounds.Height - 0.5, Bounds.Width, 0.5);
        }
    }

    sealed class FactRow : UIView
    {
        readonly UILabel _name = Prism.CreateLabel(12.5f, UIFontWeight.Regular, UIColor.SecondaryLabel);
        readonly UILabel _value = Prism.CreateCounterLabel(12.5f, UIFontWeight.Medium, UIColor.Label);
        readonly UIView _line = new() { BackgroundColor = UIColor.Separator };

        public FactRow(string name, string value)
        {
            _name.Text = name;
            _value.Text = value;
            _value.TextAlignment = UITextAlignment.Right;
            AddSubviews(_name, _value, _line);
            HeightAnchor.ConstraintEqualTo(31).Active = true;
            IsAccessibilityElement = true;
            AccessibilityLabel = name;
            AccessibilityValue = value;
        }

        public override void LayoutSubviews()
        {
            base.LayoutSubviews();
            _name.Frame = new CGRect(0, 0, Bounds.Width * 0.6, Bounds.Height);
            _value.Frame = new CGRect(Bounds.Width * 0.5, 0, Bounds.Width * 0.5, Bounds.Height);
            _line.Frame = new CGRect(0, Bounds.Height - 0.5, Bounds.Width, 0.5);
        }
    }
}
