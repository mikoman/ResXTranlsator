// The analyzer marks the AppKit toolbar types as macOS only. Mac Catalyst has
// them since 13.0, and the app requires 15.0.
#pragma warning disable CA1416

using AppKit;
using UIKit;

namespace ResXTranslator.Workbench;

/// <summary>The glass toolbar of the window. Every command is also in the menu bar.</summary>
sealed class WorkbenchToolbar : NSToolbarDelegate
{
    const string OpenId = "open";
    const string ExportId = "export";
    const string InspectorId = "inspector";
    const string ToggleSidebarId = "NSToolbarToggleSidebarItem";
    const string SidebarSeparatorId = "NSToolbarPrimarySidebarTrackingSeparatorItem";
    const string FlexibleSpaceId = "NSToolbarFlexibleSpaceItem";
    readonly NSToolbarItem _open = new NSMenuToolbarItem(OpenId);
    readonly NSToolbarItem _export = new NSMenuToolbarItem(ExportId);
    readonly NSToolbarItem _inspector = new(InspectorId);

    public WorkbenchToolbar(WorkbenchController workbench)
    {
        Configure(_open, "Open", "plus", "Open a file or a folder");
        ((NSMenuToolbarItem)_open).ShowsIndicator = false;
        ((NSMenuToolbarItem)_open).ItemMenu = UIMenu.Create(
        [
            UIAction.Create("Open File…", UIImage.GetSystemImage("doc"), null, _ => workbench.OpenFile()),
            UIAction.Create("Open Folder…", UIImage.GetSystemImage("folder"), null, _ => workbench.OpenFolder())
        ]);

        Configure(_export, "Export", "square.and.arrow.up", "Export the open file without a translation");
        ((NSMenuToolbarItem)_export).ItemMenu = UIMenu.Create(
        [
            UIAction.Create("Export as Excel", UIImage.GetSystemImage("tablecells"), null, _ => workbench.Export(".xlsx")),
            UIAction.Create("Export as CSV", UIImage.GetSystemImage("doc.plaintext"), null, _ => workbench.Export(".csv"))
        ]);

        Configure(_inspector, "Inspector", "sidebar.trailing", "Show or hide the inspector");
        _inspector.Activated += (_, _) => workbench.ToggleInspector();
    }

    static void Configure(NSToolbarItem item, string label, string symbol, string toolTip)
    {
        item.Label = label;
        item.ToolTip = toolTip;
        item.UIImage = UIImage.GetSystemImage(symbol);
        item.Bordered = true;
        item.Autovalidates = false;
    }

    public void Attach(UIWindowScene scene)
    {
        if (scene.Titlebar is not { } titlebar)
        {
            return;
        }

        titlebar.Toolbar = new NSToolbar("workbench")
        {
            Delegate = this,
            DisplayMode = NSToolbarDisplayMode.Icon,
            AllowsUserCustomization = false
        };
        titlebar.ToolbarStyle = UITitlebarToolbarStyle.Unified;
        titlebar.SeparatorStyle = UITitlebarSeparatorStyle.None;
    }

    public void SetState(bool canOpen, bool canExport)
    {
        _open.Enabled = canOpen;
        _export.Enabled = canExport;
    }

    static readonly string[] ItemIdentifiers =
        [ToggleSidebarId, SidebarSeparatorId, OpenId, FlexibleSpaceId, ExportId, InspectorId];

    public override string[] AllowedItemIdentifiers(NSToolbar toolbar) => ItemIdentifiers;

    public override string[] DefaultItemIdentifiers(NSToolbar toolbar) => ItemIdentifiers;

    public override NSToolbarItem? WillInsertItem(NSToolbar toolbar, string itemIdentifier, bool willBeInserted) =>
        itemIdentifier switch
        {
            OpenId => _open,
            ExportId => _export,
            InspectorId => _inspector,
            _ => null
        };
}
