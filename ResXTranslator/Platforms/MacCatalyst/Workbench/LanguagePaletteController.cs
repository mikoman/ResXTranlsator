using CoreGraphics;
using Foundation;
using ObjCRuntime;
using UIKit;

namespace ResXTranslator.Workbench;

/// <summary>
/// A list of every language, opened from the name of the target. Type to filter,
/// use the arrow keys to move, and press Return to choose.
/// </summary>
sealed class LanguagePaletteController : UIViewController, IUITableViewDataSource, IUITableViewDelegate
{
    const double SearchHeight = 52;
    const double RowHeight = 46;
    static readonly NSString CellId = new("language");

    HashSet<string> _unavailable = [];
    string? _selected;
    readonly Action<TargetLanguageOption> _choose;
    readonly WellField _search = new(
        "Language, region, or code",
        UIColor.TertiarySystemFill,
        14,
        10,
        "magnifyingglass");
    readonly UITableView _table = new(CGRect.Empty, UITableViewStyle.Plain);
    readonly UILabel _empty = Prism.CreateLabel(
        13,
        UIFontWeight.Regular,
        UIColor.SecondaryLabel,
        "No language matches this search.");

    // The highlight follows the pointer, so it must let the click reach the row.
    readonly UIView _highlight = new() { BackgroundColor = Prism.Indigo, UserInteractionEnabled = false };
    IReadOnlyList<TargetLanguageOption> _languages = LanguageCatalog.All;
    int _index;

    public LanguagePaletteController(Action<TargetLanguageOption> choose)
    {
        _choose = choose;
        PreferredContentSize = new CGSize(360, 440);
        ModalPresentationStyle = UIModalPresentationStyle.Popover;
    }

    /// <summary>Sets the state for the next use. Call it before each presentation.</summary>
    public void Prepare(string? selected, IEnumerable<string>? unavailable)
    {
        _selected = selected;
        _unavailable = unavailable?.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];

        if (IsViewLoaded)
        {
            _search.Input.Text = string.Empty;
            Filter();
        }
    }

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        _search.Input.AutocorrectionType = UITextAutocorrectionType.No;
        _search.Input.ReturnKeyType = UIReturnKeyType.Done;
        _search.Input.ClearButtonMode = UITextFieldViewMode.WhileEditing;
        _search.Input.AccessibilityLabel = "Search languages";
        _search.Input.EditingChanged += (_, _) => Filter();
        _search.Input.ShouldReturn = _ =>
        {
            Choose(_index);
            return false;
        };
        _table.BackgroundColor = UIColor.Clear;
        _table.RowHeight = (nfloat)RowHeight;
        _table.SeparatorStyle = UITableViewCellSeparatorStyle.None;
        _table.RegisterClassForCellReuse(typeof(LanguageCell), CellId);
        _table.DataSource = this;
        _table.Delegate = this;
        _table.AddGestureRecognizer(new UIHoverGestureRecognizer(OnHover));
        Prism.SetCornerRadius(_highlight, 10);
        _highlight.Layer.ZPosition = -1;
        _table.AddSubview(_highlight);
        _empty.TextAlignment = UITextAlignment.Center;
        _empty.Hidden = true;
        View!.AddSubviews(_table, _search, _empty);
        Filter();
    }

    public override void ViewDidLayoutSubviews()
    {
        base.ViewDidLayoutSubviews();
        var area = View!.Bounds;
        var safe = View.SafeAreaInsets;
        var top = safe.Top + 12;
        _search.Frame = new CGRect(safe.Left + 12, top, area.Width - safe.Left - safe.Right - 24, 34);
        _table.Frame = new CGRect(
            safe.Left,
            top + SearchHeight - 8,
            area.Width - safe.Left - safe.Right,
            Math.Max(0, area.Height - safe.Bottom - top - SearchHeight + 8));
        _empty.Frame = new CGRect(0, top + 120, area.Width, 24);
        MoveHighlight(false, false);
    }

    public override void ViewDidAppear(bool animated)
    {
        base.ViewDidAppear(animated);
        _search.Input.BecomeFirstResponder();
        ShowSelection();
    }

    void ShowSelection()
    {
        var selected = -1;

        for (var index = 0; index < _languages.Count && selected < 0; index++)
        {
            if (string.Equals(_languages[index].ColumnHeader, _selected, StringComparison.OrdinalIgnoreCase))
            {
                selected = index;
            }
        }

        if (selected >= 0)
        {
            _index = selected;
            _table.ScrollToRow(NSIndexPath.FromRowSection(selected, 0), UITableViewScrollPosition.Middle, false);
            MoveHighlight(false, false);
            RefreshVisible();
        }
    }

    void Filter()
    {
        var query = TargetLanguageOption.NormalizeSearchText(_search.Input.Text?.Trim() ?? string.Empty);
        _languages = query.Length == 0
            ? LanguageCatalog.All
            : LanguageCatalog.All
                .Where(language => language.SearchText.Contains(query, StringComparison.Ordinal))
                .OrderBy(language => Rank(language, query))
                .ToArray();
        _index = 0;
        _empty.Hidden = _languages.Count > 0;
        _table.ReloadData();
        _table.LayoutIfNeeded();

        if (_languages.Count > 0)
        {
            _table.ScrollToRow(NSIndexPath.FromRowSection(0, 0), UITableViewScrollPosition.Top, false);
        }

        MoveHighlight(false, false);
    }

    /// <summary>An exact code comes first, then names that start with the query.</summary>
    static int Rank(TargetLanguageOption language, string query)
    {
        if (TargetLanguageOption.NormalizeSearchText(language.ColumnHeader) == query)
        {
            return 0;
        }

        return TargetLanguageOption.NormalizeSearchText(language.DisplayName).StartsWith(query, StringComparison.Ordinal) ||
            TargetLanguageOption.NormalizeSearchText(language.NativeName).StartsWith(query, StringComparison.Ordinal)
                ? 1
                : 2;
    }

    // ---------------------------------------------------------------- Keyboard

    public override UIKeyCommand[] KeyCommands =>
    [
        CreateKey(UIKeyCommand.UpArrow, nameof(MoveUp)),
        CreateKey(UIKeyCommand.DownArrow, nameof(MoveDown)),
        CreateKey(UIKeyCommand.Escape, nameof(Close))
    ];

    static UIKeyCommand CreateKey(NSString input, string method)
    {
        var command = UIKeyCommand.Create(input, 0, new Selector(method));

        // The search field otherwise uses the arrow keys for its own cursor.
        command.WantsPriorityOverSystemBehavior = true;
        return command;
    }

    [Export(nameof(MoveUp))]
    void MoveUp() => Move(-1);

    [Export(nameof(MoveDown))]
    void MoveDown() => Move(1);

    [Export(nameof(Close))]
    void Close() => DismissViewController(true, null);

    void Move(int step)
    {
        if (_languages.Count == 0)
        {
            return;
        }

        _index = Math.Clamp(_index + step, 0, _languages.Count - 1);
        _table.ScrollToRow(NSIndexPath.FromRowSection(_index, 0), UITableViewScrollPosition.None, false);
        MoveHighlight(true, true);
        RefreshVisible();
    }

    void MoveHighlight(bool isAnimated, bool isAnnounced)
    {
        _highlight.Hidden = _languages.Count == 0;

        if (_languages.Count == 0)
        {
            return;
        }

        var frame = _table.RectForRowAtIndexPath(NSIndexPath.FromRowSection(_index, 0)).Inset(7, 1);

        if (isAnimated)
        {
            Motion.Spring(() => _highlight.Frame = frame, duration: 0.2, damping: 1);
        }
        else
        {
            _highlight.Frame = frame;
        }

        if (isAnnounced)
        {
            UIAccessibility.PostNotification(
                UIAccessibilityPostNotification.Announcement,
                new NSString(_languages[_index].DisplayName));
        }
    }

    void RefreshVisible()
    {
        foreach (var cell in _table.VisibleCells.OfType<LanguageCell>())
        {
            if (_table.IndexPathForCell(cell) is { } path)
            {
                cell.SetHighlighted(path.Row == _index);
            }
        }
    }

    void OnHover(UIHoverGestureRecognizer gesture)
    {
        if (_table.IndexPathForRowAtPoint(gesture.LocationInView(_table)) is { } path && path.Row != _index &&
            gesture.State is UIGestureRecognizerState.Began or UIGestureRecognizerState.Changed)
        {
            _index = path!.Row;
            MoveHighlight(true, false);
            RefreshVisible();
        }
    }

    void Choose(int index)
    {
        if (index >= _languages.Count || _unavailable.Contains(_languages[index].ColumnHeader))
        {
            return;
        }

        var language = _languages[index];
        DismissViewController(true, () => _choose(language));
    }

    // -------------------------------------------------------------- Table data

    public nint RowsInSection(UITableView tableView, nint section) => _languages.Count;

    public UITableViewCell GetCell(UITableView tableView, NSIndexPath indexPath)
    {
        var cell = (LanguageCell)tableView.DequeueReusableCell(CellId, indexPath);
        var language = _languages[indexPath.Row];
        cell.SetLanguage(
            language,
            !_unavailable.Contains(language.ColumnHeader),
            string.Equals(language.ColumnHeader, _selected, StringComparison.OrdinalIgnoreCase));
        cell.SetHighlighted(indexPath.Row == _index);
        return cell;
    }

    [Export("tableView:didSelectRowAtIndexPath:")]
    public void RowSelected(UITableView tableView, NSIndexPath indexPath) => Choose(indexPath.Row);

    sealed class LanguageCell : UITableViewCell
    {
        readonly UILabel _native = Prism.CreateLabel(14, UIFontWeight.Semibold, UIColor.Label);
        readonly UILabel _name = Prism.CreateLabel(11.5f, UIFontWeight.Regular, UIColor.SecondaryLabel);
        readonly UILabel _code = new()
        {
            Font = UIFont.GetMonospacedSystemFont(11.5f, UIFontWeight.Medium)!,
            TextAlignment = UITextAlignment.Right
        };

        [Export("initWithStyle:reuseIdentifier:")]
        public LanguageCell(UITableViewCellStyle style, NSString reuseIdentifier)
            : base(style, reuseIdentifier)
        {
            BackgroundConfiguration = UIBackgroundConfiguration.ClearConfiguration;
            SelectionStyle = UITableViewCellSelectionStyle.None;
            ContentView.AddSubviews(_native, _name, _code);
            IsAccessibilityElement = true;
            AccessibilityTraits = UIAccessibilityTrait.Button;
        }

        public void SetLanguage(TargetLanguageOption language, bool isAvailable, bool isSelected)
        {
            _native.Text = language.NativeName;
            _name.Text = language.DisplayName;
            _code.Text = isAvailable
                ? isSelected ? $"✓ {language.ColumnHeader}" : language.ColumnHeader
                : "Already added";
            ContentView.Alpha = isAvailable ? 1 : 0.45f;
            AccessibilityLabel = $"{language.DisplayName}, {language.ColumnHeader}";
            AccessibilityValue = isAvailable ? isSelected ? "Selected" : null : "Already in the spreadsheet";
        }

        public void SetHighlighted(bool isHighlighted)
        {
            _native.TextColor = isHighlighted ? UIColor.White : UIColor.Label;
            _name.TextColor = isHighlighted ? UIColor.White.ColorWithAlpha(0.85f) : UIColor.SecondaryLabel;
            _code.TextColor = isHighlighted ? UIColor.White.ColorWithAlpha(0.85f) : UIColor.SecondaryLabel;
        }

        public override void LayoutSubviews()
        {
            base.LayoutSubviews();
            var width = ContentView.Bounds.Width;
            var code = Math.Min(150, Math.Ceiling(_code.SizeThatFits(CGSize.Empty).Width));
            _code.Frame = new CGRect(width - 18 - code, 0, code, Bounds.Height);
            _native.Frame = new CGRect(18, 5, Math.Max(0, width - 44 - code), 20);
            _name.Frame = new CGRect(18, 25, Math.Max(0, width - 44 - code), 16);
        }
    }
}
