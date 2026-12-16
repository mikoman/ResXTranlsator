using CoreGraphics;
using Foundation;
using UIKit;

namespace ResXTranslator.Workbench;

enum RowStage
{
    Empty,
    Queued,
    Active,
    Retrying,
    Done
}

/// <summary>
/// Every string of the source beside its translation. A translation appears in
/// its row when its batch arrives.
/// </summary>
sealed class StringTableView : UIView, IUITableViewDataSource, IUITableViewDelegate
{
    const double HeaderHeight = 32;
    const double RowHeight = 46;
    const double BottomInset = 108;
    const int CascadeRows = 16;
    static readonly NSString CellId = new("string");
    static readonly NSString SectionId = new("file");

    /// <summary>The list returns to automatic scrolling this long after the last manual scroll.</summary>
    static readonly TimeSpan FollowDelay = TimeSpan.FromSeconds(6);

    readonly UITableView _table = new(CGRect.Empty, UITableViewStyle.Plain);
    readonly ColumnHeader _header = new();
    readonly UIView _hover = new()
    {
        BackgroundColor = UIColor.QuaternarySystemFill,
        Alpha = 0,
        UserInteractionEnabled = false
    };
    readonly UILabel _emptyLabel = Prism.CreateLabel(13, UIFontWeight.Regular, UIColor.SecondaryLabel);
    IReadOnlyList<SourceSection> _sections = [];
    RowState[][] _rows = [];
    Dictionary<int, int>[] _rowIndexes = [];
    DateTimeOffset _lastManualScroll = DateTimeOffset.MinValue;
    bool _isRightToLeft;
    (int Section, int Row) _next;

    public StringTableView()
    {
        BackgroundColor = Prism.Canvas;
        _table.BackgroundColor = UIColor.Clear;
        _table.RowHeight = (nfloat)RowHeight;
        _table.SeparatorInset = UIEdgeInsets.Zero;
        _table.ContentInset = new UIEdgeInsets(0, 0, (nfloat)BottomInset, 0);
        _table.ContentInsetAdjustmentBehavior = UIScrollViewContentInsetAdjustmentBehavior.Never;
        _table.SectionHeaderTopPadding = 0;
        _table.RegisterClassForCellReuse(typeof(StringCell), CellId);
        _table.RegisterClassForHeaderFooterViewReuse(typeof(FileHeader), SectionId);
        _table.DataSource = this;
        _table.Delegate = this;
        _table.AddGestureRecognizer(new UIHoverGestureRecognizer(OnHover));
        _hover.Layer.ZPosition = -1;
        _hover.UserInteractionEnabled = false;
        _table.AddSubview(_hover);
        _emptyLabel.TextAlignment = UITextAlignment.Center;
        _emptyLabel.Lines = 0;
        _emptyLabel.Hidden = true;
        AddSubviews(_table, _header, _emptyLabel);
        _header.SetTarget("Translation");
    }

    bool ShowsFiles => _sections.Count > 1;

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();
        _header.Frame = new CGRect(0, 0, Bounds.Width, HeaderHeight);
        _table.Frame = new CGRect(0, HeaderHeight, Bounds.Width, Math.Max(0, Bounds.Height - HeaderHeight));
        _emptyLabel.Frame = new CGRect(40, HeaderHeight + 60, Math.Max(0, Bounds.Width - 80), 60);
    }

    // ------------------------------------------------------------------ Source

    public void SetSections(IReadOnlyList<SourceSection> sections, bool isAnimated)
    {
        _sections = sections;
        _rows = sections.Select(section => new RowState[section.Entries.Count]).ToArray();
        _rowIndexes = sections
            .Select(section => section.Entries
                .Select((entry, index) => (entry.Id, index))
                .ToDictionary(pair => pair.Id, pair => pair.index))
            .ToArray();
        _next = default;
        _hover.Alpha = 0;
        _table.ReloadData();

        var hasRows = sections.Any(section => section.Entries.Count > 0);
        _emptyLabel.Hidden = hasRows;
        _emptyLabel.Text = sections.FirstOrDefault(section => section.ReadError is not null) is { } damaged
            ? $"{damaged.Name} could not be read.\n{damaged.ReadError}"
            : "This source has no text to translate.";

        if (hasRows)
        {
            // The old offset stays until the new rows have their sizes.
            _table.LayoutIfNeeded();
            _table.SetContentOffset(CGPoint.Empty, false);
        }

        if (isAnimated)
        {
            Cascade();
        }
    }

    void Cascade()
    {
        _table.LayoutIfNeeded();
        var delay = 0.12;

        foreach (var cell in _table.VisibleCells.OrderBy(cell => (double)cell.Frame.Y).Take(CascadeRows))
        {
            Motion.Rise(cell.ContentView, delay);
            delay += 0.022;
        }
    }

    public void ScrollToSection(int section)
    {
        if (section >= _sections.Count || _sections[section].Entries.Count == 0)
        {
            return;
        }

        _lastManualScroll = DateTimeOffset.UtcNow;
        _table.ScrollToRow(
            NSIndexPath.FromRowSection(0, section),
            UITableViewScrollPosition.Top,
            !Motion.IsReduced);
    }

    public void SetLanguage(TargetLanguageOption? language)
    {
        _isRightToLeft = language is not null && IsRightToLeft(language.ColumnHeader);
        _header.SetTarget(language?.DisplayName ?? "Translation", _isRightToLeft);
        Clear();
    }

    static bool IsRightToLeft(string cultureName)
    {
        try
        {
            return System.Globalization.CultureInfo.GetCultureInfo(cultureName).TextInfo.IsRightToLeft;
        }
        catch (System.Globalization.CultureNotFoundException)
        {
            return false;
        }
    }

    // --------------------------------------------------------------------- Run

    public void BeginRun()
    {
        SetAll(RowStage.Queued);
        _lastManualScroll = DateTimeOffset.MinValue;
        _next = default;
        RefreshVisible(false);
        Follow();
    }

    public void Clear()
    {
        SetAll(RowStage.Empty);
        RefreshVisible(false);
    }

    /// <summary>Removes partial translations, because nothing was saved.</summary>
    public void Dissolve()
    {
        SetAll(RowStage.Empty);

        foreach (var cell in _table.VisibleCells.OfType<StringCell>())
        {
            cell.Dissolve();
        }
    }

    void SetAll(RowStage stage)
    {
        foreach (var rows in _rows)
        {
            Array.Fill(rows, new RowState(stage, null));
        }
    }

    public void Apply(BatchUpdate update)
    {
        if (update.SectionIndex >= _rows.Length)
        {
            return;
        }

        var stage = update.Stage switch
        {
            BatchStage.Retrying => RowStage.Retrying,
            BatchStage.Completed => RowStage.Done,
            _ => RowStage.Active
        };
        var order = 0;

        foreach (var input in update.Inputs)
        {
            if (!_rowIndexes[update.SectionIndex].TryGetValue(input.Id, out var row) ||
                (_rows[update.SectionIndex][row].Stage == stage && stage != RowStage.Done))
            {
                continue;
            }

            string? text = null;
            update.Translations?.TryGetValue(input.Id, out text);
            _rows[update.SectionIndex][row] = new RowState(stage, text);

            if (_table.CellAt(NSIndexPath.FromRowSection(row, update.SectionIndex)) is StringCell cell)
            {
                cell.SetState(_rows[update.SectionIndex][row], _isRightToLeft, Phase(row), true, order * 0.035);
                order++;
            }
        }

        Follow();
    }

    /// <summary>Keeps the first unfinished string in view, unless the person scrolls.</summary>
    void Follow()
    {
        if (DateTimeOffset.UtcNow - _lastManualScroll < FollowDelay || _table.Tracking || _table.Dragging)
        {
            return;
        }

        var (section, row) = _next;

        while (section < _rows.Length && (row >= _rows[section].Length || _rows[section][row].Stage == RowStage.Done))
        {
            (section, row) = row + 1 < _rows[section].Length ? (section, row + 1) : (section + 1, 0);
        }

        _next = (section, row);

        if (section >= _rows.Length)
        {
            return;
        }

        var path = NSIndexPath.FromRowSection(row, section);
        var frame = _table.RectForRowAtIndexPath(path);
        var top = _table.ContentOffset.Y;
        var visible = _table.Bounds.Height - BottomInset;

        // A small move on every batch would distract. The list moves in steps.
        if (frame.Y < top || frame.Bottom > top + visible * 0.8)
        {
            _table.ScrollToRow(path, UITableViewScrollPosition.Top, !Motion.IsReduced);
        }
    }

    void RefreshVisible(bool isAnimated)
    {
        foreach (var cell in _table.VisibleCells.OfType<StringCell>())
        {
            if (_table.IndexPathForCell(cell) is { } path)
            {
                cell.SetState(_rows[path.Section][path.Row], _isRightToLeft, Phase(path.Row), isAnimated, 0);
            }
        }
    }

    static double Phase(nint row) => row % 24 * 0.055;

    // ------------------------------------------------------------------- Hover

    void OnHover(UIHoverGestureRecognizer gesture)
    {
        var isInside = gesture.State is UIGestureRecognizerState.Began or UIGestureRecognizerState.Changed;

        if (!isInside || _table.IndexPathForRowAtPoint(gesture.LocationInView(_table)) is not { } path)
        {
            Motion.Fade(() => _hover.Alpha = 0);
            return;
        }

        var frame = _table.RectForRowAtIndexPath(path);

        if (_hover.Alpha == 0)
        {
            _hover.Frame = frame;
            Motion.Fade(() => _hover.Alpha = 1);
        }
        else if (_hover.Frame != frame)
        {
            Motion.Spring(() => _hover.Frame = frame, duration: 0.22, damping: 1);
        }
    }

    // -------------------------------------------------------------- Table data

    [Export("numberOfSectionsInTableView:")]
    public nint NumberOfSections(UITableView tableView) => _sections.Count;

    public nint RowsInSection(UITableView tableView, nint section) => _sections[(int)section].Entries.Count;

    public UITableViewCell GetCell(UITableView tableView, NSIndexPath indexPath)
    {
        var cell = (StringCell)tableView.DequeueReusableCell(CellId, indexPath);
        cell.SetEntry(_sections[indexPath.Section].Entries[indexPath.Row]);
        cell.SetState(_rows[indexPath.Section][indexPath.Row], _isRightToLeft, Phase(indexPath.Row), false, 0);
        return cell;
    }

    [Export("tableView:heightForHeaderInSection:")]
    public nfloat GetHeightForHeader(UITableView tableView, nint section) =>
        ShowsFiles && _sections[(int)section].Entries.Count > 0 ? 30 : 0;

    [Export("tableView:viewForHeaderInSection:")]
    public UIView GetViewForHeader(UITableView tableView, nint section)
    {
        if (!ShowsFiles || _sections[(int)section].Entries.Count == 0)
        {
            return new UIView();
        }

        var header = (FileHeader)tableView.DequeueReusableHeaderFooterView(SectionId)!;
        header.SetName(_sections[(int)section].Name);
        return header;
    }

    [Export("scrollViewWillBeginDragging:")]
    public void DraggingStarted(UIScrollView scrollView) => _lastManualScroll = DateTimeOffset.UtcNow;

    [Export("scrollViewDidScroll:")]
    public void Scrolled(UIScrollView scrollView)
    {
        if (scrollView.Dragging || scrollView.Decelerating)
        {
            _lastManualScroll = DateTimeOffset.UtcNow;
        }

        _hover.Alpha = 0;
    }

    [Export("tableView:contextMenuConfigurationForRowAtIndexPath:point:")]
    public UIContextMenuConfiguration GetContextMenuConfiguration(
        UITableView tableView,
        NSIndexPath indexPath,
        CGPoint point)
    {
        var entry = _sections[indexPath.Section].Entries[indexPath.Row];
        var translation = _rows[indexPath.Section][indexPath.Row].Text;
        return UIContextMenuConfiguration.Create(null, null, _ =>
        {
            var items = new List<UIMenuElement>
            {
                CreateCopyAction("Copy Source", entry.Text),
                CreateCopyAction("Copy Key", entry.Key)
            };

            if (translation is not null)
            {
                items.Insert(0, CreateCopyAction("Copy Translation", translation));
            }

            return UIMenu.Create(items.ToArray());
        });
    }

    static UIAction CreateCopyAction(string title, string text) =>
        UIAction.Create(title, UIImage.GetSystemImage("doc.on.doc"), null, _ => UIPasteboard.General.String = text);

    public readonly record struct RowState(RowStage Stage, string? Text);

    /// <summary>One set of column positions for the header and for every row.</summary>
    static (CGRect Key, CGRect Source, CGRect Target) GetColumns(CGSize size)
    {
        const double inset = 24;
        const double gap = 18;
        var width = Math.Max(0, size.Width - inset * 2 - gap * 2);
        var key = Math.Min(width * 0.28, 260);
        var text = (width - key) / 2;
        return (
            new CGRect(inset, 0, key, size.Height),
            new CGRect(inset + key + gap, 0, text, size.Height),
            new CGRect(inset + key + gap + text + gap, 0, text, size.Height));
    }

    // -------------------------------------------------------------------- Rows

    sealed class ColumnHeader : UIView
    {
        readonly UILabel _key = Prism.CreateLabel(11.5f, UIFontWeight.Medium, UIColor.SecondaryLabel, "Key");
        readonly UILabel _source = Prism.CreateLabel(11.5f, UIFontWeight.Medium, UIColor.SecondaryLabel, "Source");
        readonly UILabel _target = Prism.CreateLabel(11.5f, UIFontWeight.Medium, UIColor.SecondaryLabel);
        readonly UIView _line = new() { BackgroundColor = UIColor.Separator };

        public ColumnHeader()
        {
            BackgroundColor = Prism.Canvas;
            AddSubviews(_key, _source, _target, _line);
        }

        public void SetTarget(string name, bool isRightToLeft = false)
        {
            _target.Text = name;
            _target.TextAlignment = isRightToLeft ? UITextAlignment.Right : UITextAlignment.Left;
        }

        public override void LayoutSubviews()
        {
            base.LayoutSubviews();
            (_key.Frame, _source.Frame, _target.Frame) = GetColumns(Bounds.Size);
            _line.Frame = new CGRect(0, Bounds.Height - 0.5, Bounds.Width, 0.5);
        }
    }

    sealed class FileHeader : UITableViewHeaderFooterView
    {
        readonly UIImageView _icon = new(Prism.Symbol("doc.text", 11)) { TintColor = Prism.IndigoText };
        readonly UILabel _name = Prism.CreateLabel(12, UIFontWeight.Semibold, UIColor.Label);

        [Export("initWithReuseIdentifier:")]
        public FileHeader(NSString reuseIdentifier)
            : base(reuseIdentifier)
        {
            var background = UIBackgroundConfiguration.ClearConfiguration;
            background.BackgroundColor = Prism.Canvas;
            BackgroundConfiguration = background;
            _icon.ContentMode = UIViewContentMode.Center;
            ContentView.AddSubviews(_icon, _name);
            AccessibilityTraits = UIAccessibilityTrait.Header;
        }

        public void SetName(string name) => _name.Text = name;

        public override void LayoutSubviews()
        {
            base.LayoutSubviews();
            _icon.Frame = new CGRect(22, 0, 16, Bounds.Height);
            _name.Frame = new CGRect(43, 0, Math.Max(0, Bounds.Width - 67), Bounds.Height);
        }
    }

    sealed class StringCell : UITableViewCell
    {
        readonly UILabel _key = new()
        {
            Font = UIFont.GetMonospacedSystemFont(11.5f, UIFontWeight.Medium)!,
            TextColor = UIColor.SecondaryLabel,
            LineBreakMode = UILineBreakMode.MiddleTruncation
        };
        readonly UILabel _source = Prism.CreateLabel(13, UIFontWeight.Regular, UIColor.Label);
        readonly UILabel _target = Prism.CreateLabel(13, UIFontWeight.Regular, UIColor.Label);
        readonly ShimmerBar _shimmer = new() { Hidden = true };
        readonly UIToolTipInteraction _keyTip = new();
        readonly UIToolTipInteraction _sourceTip = new();
        readonly UIToolTipInteraction _targetTip = new();
        RowStage _stage;
        double _phase;

        [Export("initWithStyle:reuseIdentifier:")]
        public StringCell(UITableViewCellStyle style, NSString reuseIdentifier)
            : base(style, reuseIdentifier)
        {
            BackgroundConfiguration = UIBackgroundConfiguration.ClearConfiguration;
            SelectionStyle = UITableViewCellSelectionStyle.None;
            _source.Lines = 2;
            _target.Lines = 2;
            AddToolTip(_key, _keyTip);
            AddToolTip(_source, _sourceTip);
            AddToolTip(_target, _targetTip);
            ContentView.AddSubviews(_key, _source, _target, _shimmer);
            IsAccessibilityElement = true;
        }

        static void AddToolTip(UILabel label, UIToolTipInteraction interaction)
        {
            label.UserInteractionEnabled = true;
            label.AddInteraction(interaction);
        }

        public void SetEntry(SourceEntry entry)
        {
            _key.Text = entry.Key;
            _source.Text = entry.Text;
            _keyTip.DefaultToolTip = entry.Key;
            _sourceTip.DefaultToolTip = entry.Text;
            AccessibilityLabel = $"{entry.Key}, {entry.Text}";
        }

        public void SetState(RowState state, bool isRightToLeft, double phase, bool isAnimated, double delay)
        {
            _stage = state.Stage;
            _phase = phase;
            _target.Layer.Mask = null;
            _target.TextAlignment = isRightToLeft ? UITextAlignment.Right : UITextAlignment.Left;
            _target.Text = state.Text;
            _target.TextColor = UIColor.Label;

            // The waiting light starts at the same edge as the text.
            SetNeedsLayout();
            _targetTip.DefaultToolTip = state.Text;
            AccessibilityValue = state.Stage switch
            {
                RowStage.Queued => "Waiting",
                RowStage.Active => "Translating",
                RowStage.Retrying => "Trying again",
                RowStage.Done => state.Text,
                _ => null
            };

            var isPending = state.Stage is RowStage.Queued or RowStage.Active or RowStage.Retrying;

            if (isPending)
            {
                _shimmer.Hidden = false;
                _shimmer.Alpha = 1;
                _shimmer.SetState(
                    state.Stage switch
                    {
                        RowStage.Active => ShimmerState.Active,
                        RowStage.Retrying => ShimmerState.Retrying,
                        _ => ShimmerState.Queued
                    },
                    phase);
                return;
            }

            if (!isAnimated || state.Stage != RowStage.Done)
            {
                _shimmer.Hidden = true;
                return;
            }

            LayoutIfNeeded();
            Motion.Fade(() => _shimmer.Alpha = 0, () => _shimmer.Hidden = _stage is RowStage.Done or RowStage.Empty);
            Motion.Reveal(_target, isRightToLeft, delay);
            Motion.SettleColor(_target, Prism.FreshText, UIColor.Label);
        }

        public void Dissolve()
        {
            _stage = RowStage.Empty;
            AccessibilityValue = null;
            Motion.Fade(() => _shimmer.Alpha = 0, () => _shimmer.Hidden = _stage == RowStage.Empty);
            Motion.Dissolve(_target, () =>
            {
                if (_stage == RowStage.Empty)
                {
                    _target.Text = null;
                }
            });
        }

        public override void MovedToWindow()
        {
            base.MovedToWindow();

            if (Window is not null && !_shimmer.Hidden)
            {
                _shimmer.Resume(_phase);
            }
        }

        public override void LayoutSubviews()
        {
            base.LayoutSubviews();
            var (key, source, target) = GetColumns(ContentView.Bounds.Size);
            _key.Frame = key;
            _source.Frame = source;

            // A dissolve moves this label with a transform, so set its place without one.
            _target.Bounds = new CGRect(CGPoint.Empty, target.Size);
            _target.Center = new CGPoint(target.GetMidX(), target.GetMidY());
            var length = Math.Clamp(18 + (_source.Text?.Length ?? 0) * 2, 20, 88) / 100d;
            _shimmer.Frame = new CGRect(
                _target.TextAlignment == UITextAlignment.Right ? target.Right - target.Width * length : target.X,
                target.GetMidY() - 4,
                target.Width * length,
                8);
        }
    }
}
