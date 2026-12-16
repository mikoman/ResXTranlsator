using CoreGraphics;
using Foundation;
using UIKit;

namespace ResXTranslator.Workbench;

/// <summary>The source files with their progress, and the files that a run saved.</summary>
sealed class WorkbenchSidebarController : UIViewController, IUICollectionViewDataSource, IUICollectionViewDelegate
{
    const int SourceSectionIndex = 0;
    static readonly NSString CellId = new("file");
    static readonly NSString HeaderId = new("header");

    UICollectionView? _list;
    IReadOnlyList<SourceSection> _sections = [];
    IReadOnlyList<string> _outputs = [];
    int[] _completed = [];
    bool _isRunning;

    public required Action<int> SelectSection { get; init; }

    public required Action<string> Reveal { get; init; }

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        var configuration = new UICollectionLayoutListConfiguration(UICollectionLayoutListAppearance.Sidebar)
        {
            HeaderMode = UICollectionLayoutListHeaderMode.Supplementary,
            ShowsSeparators = false,
            BackgroundColor = UIColor.Clear
        };
        _list = new UICollectionView(View!.Bounds, UICollectionViewCompositionalLayout.GetLayout(configuration))
        {
            AutoresizingMask = UIViewAutoresizing.FlexibleDimensions,
            BackgroundColor = UIColor.Clear,
            DataSource = this,
            Delegate = this
        };
        _list.RegisterClassForCell(typeof(FileCell), CellId);
        _list.RegisterClassForSupplementaryView(
            typeof(UICollectionViewListCell),
            UICollectionElementKindSection.Header,
            HeaderId);
        View.AddSubview(_list);
    }

    public void SetSections(IReadOnlyList<SourceSection> sections)
    {
        _sections = sections;
        _completed = new int[sections.Count];
        _outputs = [];
        _list?.ReloadData();
    }

    public void BeginRun()
    {
        _isRunning = true;
        Array.Clear(_completed);
        SetOutputs([]);
        RefreshVisible();
    }

    public void EndRun(WorkspaceResult result)
    {
        _isRunning = false;

        if (result.Outcome != WorkspaceOutcome.Succeeded)
        {
            Array.Clear(_completed);
        }

        RefreshVisible();
        SetOutputs(result.Files);
    }

    public void ClearResult()
    {
        Array.Clear(_completed);
        SetOutputs([]);
        RefreshVisible();
    }

    public void AddOutputs(IReadOnlyList<string> outputs) =>
        SetOutputs([.. _outputs.Except(outputs, StringComparer.Ordinal), .. outputs]);

    void SetOutputs(IReadOnlyList<string> outputs)
    {
        if (_outputs.Count == 0 && outputs.Count == 0)
        {
            return;
        }

        _outputs = outputs;
        _list?.ReloadData();

        if (outputs.Count == 0 || _list is null)
        {
            return;
        }

        _list.LayoutIfNeeded();
        var delay = 0.1;

        foreach (var path in _list.IndexPathsForVisibleItems.Where(path => path.Section != SourceSectionIndex).OrderBy(path => path.Item))
        {
            if (_list.CellForItem(path) is { } cell)
            {
                Motion.Rise(cell, delay, 8);
                delay += 0.03;
            }
        }
    }

    public void AddCompleted(int section, int count)
    {
        if (section >= _completed.Length)
        {
            return;
        }

        _completed[section] += count;

        if (_list?.CellForItem(NSIndexPath.FromItemSection(section, SourceSectionIndex)) is FileCell cell)
        {
            Configure(cell, section, true);
        }
    }

    void RefreshVisible()
    {
        if (_list is null)
        {
            return;
        }

        foreach (var path in _list.IndexPathsForVisibleItems.Where(path => path.Section == SourceSectionIndex))
        {
            if (_list.CellForItem(path) is FileCell cell)
            {
                Configure(cell, (int)path.Item, false);
            }
        }
    }

    void Configure(FileCell cell, int index, bool isAnimated)
    {
        var section = _sections[index];
        var total = section.Entries.Count;
        var status = section.ReadError is not null
            ? FileStatus.Damaged
            : total > 0 && _completed[index] >= total
                ? FileStatus.Complete
                : _isRunning && total > 0
                    ? FileStatus.Running
                    : FileStatus.Idle;
        cell.SetFile(
            section.Name,
            "doc.text",
            status,
            total,
            total == 0 ? 0 : _completed[index] / (double)total,
            isAnimated);
        cell.SetToolTip(section.ReadError is null
            ? TranslationWorkspace.Abbreviate(section.Path)
            : $"{TranslationWorkspace.Abbreviate(section.Path)}\n{section.ReadError}");
    }

    // --------------------------------------------------------------- List data

    [Export("numberOfSectionsInCollectionView:")]
    public nint NumberOfSections(UICollectionView collectionView) => _outputs.Count > 0 ? 2 : 1;

    public nint GetItemsCount(UICollectionView collectionView, nint section) =>
        section == SourceSectionIndex ? _sections.Count : _outputs.Count;

    public UICollectionViewCell GetCell(UICollectionView collectionView, NSIndexPath indexPath)
    {
        var cell = (FileCell)collectionView.DequeueReusableCell(CellId, indexPath);

        if (indexPath.Section == SourceSectionIndex)
        {
            Configure(cell, (int)indexPath.Item, false);
        }
        else
        {
            var path = _outputs[(int)indexPath.Item];
            cell.SetFile(Path.GetFileName(path), "arrow.down.doc", FileStatus.Output, 0, 0, false);
            cell.SetToolTip($"{TranslationWorkspace.Abbreviate(path)}\nSelect to show the folder in Finder.");
        }

        return cell;
    }

    [Export("collectionView:viewForSupplementaryElementOfKind:atIndexPath:")]
    public UICollectionReusableView GetViewForSupplementaryElement(
        UICollectionView collectionView,
        NSString elementKind,
        NSIndexPath indexPath)
    {
        var header = (UICollectionViewListCell)collectionView.DequeueReusableSupplementaryView(
            UICollectionElementKindSection.Header,
            HeaderId,
            indexPath);
        var content = header.DefaultContentConfiguration;
        content.Text = indexPath.Section == SourceSectionIndex ? "Sources" : "Saved files";
        header.ContentConfiguration = content;
        return header;
    }

    [Export("collectionView:didSelectItemAtIndexPath:")]
    public void ItemSelected(UICollectionView collectionView, NSIndexPath indexPath)
    {
        if (indexPath.Section == SourceSectionIndex)
        {
            SelectSection((int)indexPath.Item);
            return;
        }

        collectionView.DeselectItem(indexPath, true);
        Reveal(_outputs[(int)indexPath.Item]);
    }

    [Export("collectionView:contextMenuConfigurationForItemsAtIndexPaths:point:")]
    public UIContextMenuConfiguration? GetContextMenuConfiguration(
        UICollectionView collectionView,
        NSIndexPath[] indexPaths,
        CGPoint point)
    {
        if (indexPaths.FirstOrDefault() is not { } indexPath)
        {
            return null;
        }

        var path = indexPath.Section == SourceSectionIndex
            ? _sections[(int)indexPath.Item].Path
            : _outputs[(int)indexPath.Item];
        return UIContextMenuConfiguration.Create(null, null, _ => UIMenu.Create(
        [
            UIAction.Create("Show in Finder", UIImage.GetSystemImage("folder"), null, _ => Reveal(path)),
            UIAction.Create("Copy Path", UIImage.GetSystemImage("doc.on.doc"), null, _ =>
                UIPasteboard.General.String = path)
        ]));
    }

    enum FileStatus
    {
        Idle,
        Running,
        Complete,
        Damaged,
        Output
    }

    sealed class FileCell : UICollectionViewListCell
    {
        readonly UIView _accessory = new(new CGRect(0, 0, 44, 18));
        readonly UILabel _count = Prism.CreateCounterLabel(11.5f, UIFontWeight.Regular, UIColor.TertiaryLabel);
        readonly ProgressRing _ring = new(2.4f) { Alpha = 0 };
        readonly UIImageView _symbol = new() { ContentMode = UIViewContentMode.Right };
        readonly UIToolTipInteraction _toolTip = new();
        FileStatus? _status;

        [Export("initWithFrame:")]
        public FileCell(CGRect frame)
            : base(frame)
        {
            _count.TextAlignment = UITextAlignment.Right;
            _count.Frame = _accessory.Bounds;
            _symbol.Frame = _accessory.Bounds;
            _ring.Frame = new CGRect(28, 1, 16, 16);
            _accessory.AddSubviews(_count, _ring, _symbol);
            Accessories = [new UICellAccessoryCustomView(_accessory, UICellAccessoryPlacement.Trailing)
            {
                MaintainsFixedSize = true
            }];
            AddInteraction(_toolTip);
        }

        public void SetToolTip(string text) => _toolTip.DefaultToolTip = text;

        public void SetFile(
            string name,
            string symbol,
            FileStatus status,
            int count,
            double progress,
            bool isAnimated)
        {
            var content = DefaultContentConfiguration;
            content.Text = name;
            content.TextProperties.NumberOfLines = 1;
            content.TextProperties.LineBreakMode = UILineBreakMode.MiddleTruncation;
            content.Image = UIImage.GetSystemImage(status == FileStatus.Damaged ? "exclamationmark.triangle" : symbol);
            content.ImageProperties.TintColor = status switch
            {
                FileStatus.Damaged => Prism.Danger,
                FileStatus.Output => Prism.Success,
                _ => Prism.IndigoText
            };
            ContentConfiguration = content;
            AccessibilityValue = status switch
            {
                FileStatus.Running => $"{progress:P0} complete",
                FileStatus.Complete => "Complete",
                FileStatus.Damaged => "Cannot be read",
                FileStatus.Output => "Saved",
                _ => count == 1 ? "1 string" : $"{count} strings"
            };

            _count.Text = count.ToString("N0");
            _ring.Progress = status == FileStatus.Running ? progress : 0;
            _count.Alpha = status == FileStatus.Idle ? 1 : 0;
            _ring.Alpha = status == FileStatus.Running ? 1 : 0;

            if (status != _status)
            {
                ShowCheck(status == FileStatus.Complete, isAnimated);
                _status = status;
            }
        }

        void ShowCheck(bool isComplete, bool isAnimated)
        {
            _symbol.Image = isComplete
                ? Prism.Symbol("checkmark", 12, UIImageSymbolWeight.Bold)
                : null;
            _symbol.TintColor = Prism.Success;

            if (isComplete && isAnimated)
            {
                Motion.DrawSymbol(_symbol);
            }
        }
    }
}
