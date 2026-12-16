using Foundation;
using ObjCRuntime;
using UIKit;

namespace ResXTranslator.Workbench;

/// <summary>
/// The menu bar commands. The app delegate receives them, because it is the last
/// responder and always exists.
/// </summary>
static class WorkbenchMenu
{
    public const string OpenFile = "workbenchOpenFile:";
    public const string OpenFolder = "workbenchOpenFolder:";
    public const string ExportExcel = "workbenchExportExcel:";
    public const string ExportCsv = "workbenchExportCsv:";
    public const string Translate = "workbenchTranslate:";
    public const string Stop = "workbenchStop:";
    public const string ChooseLanguage = "workbenchChooseLanguage:";
    public const string ShowEngine = "workbenchShowEngine:";
    public const string ToggleInspector = "workbenchToggleInspector:";
    public const string ToggleSidebar = "workbenchToggleSidebar:";
    public const string OpenLog = "workbenchOpenLog:";

    const UIKeyModifierFlags Command = UIKeyModifierFlags.Command;

    public static void Build(IUIMenuBuilder builder)
    {
        // The system also builds context menus here. They need no app commands.
        if (builder.System.Handle != UIMenuSystem.MainSystem.Handle)
        {
            return;
        }

        builder.RemoveMenu(UIMenuIdentifier.Format.GetConstant()!);
        builder.InsertChildMenuAtStart(
            CreateGroup(
                CreateKey("Open File…", OpenFile, "o", Command),
                CreateKey("Open Folder…", OpenFolder, "o", Command | UIKeyModifierFlags.Shift)),
            UIMenuIdentifier.File.GetConstant()!);
        builder.InsertChildMenuAtEnd(
            CreateGroup(
                CreateKey("Export as Excel", ExportExcel, "e", Command),
                CreateKey("Export as CSV", ExportCsv, "e", Command | UIKeyModifierFlags.Shift)),
            UIMenuIdentifier.File.GetConstant()!);
        builder.InsertSiblingMenuAfter(
            CreateGroup(CreateKey("Engine…", ShowEngine, ",", Command)),
            UIMenuIdentifier.About.GetConstant()!);
        builder.InsertSiblingMenuBefore(
            UIMenu.Create(
                "Translation",
                [
                    CreateKey("Translate", Translate, "r", Command),
                    CreateKey("Stop", Stop, ".", Command),
                    CreateGroup(CreateKey("Choose Language…", ChooseLanguage, "l", Command))
                ]),
            UIMenuIdentifier.Window.GetConstant()!);
        builder.InsertChildMenuAtStart(
            CreateGroup(
                CreateKey("Show or Hide Sidebar", ToggleSidebar, "s", Command | UIKeyModifierFlags.Control),
                CreateKey("Show or Hide Inspector", ToggleInspector, "i", Command | UIKeyModifierFlags.Alternate)),
            UIMenuIdentifier.View.GetConstant()!);
        builder.RemoveMenu(UIMenuIdentifier.Sidebar.GetConstant()!);
        builder.InsertChildMenuAtEnd(
            CreateGroup(UICommand.Create("Open Diagnostics Log", null, new Selector(OpenLog), null)),
            UIMenuIdentifier.Help.GetConstant()!);
    }

    static UIKeyCommand CreateKey(string title, string action, string key, UIKeyModifierFlags modifiers) =>
        UIKeyCommand.Create(title, null, new Selector(action), key, modifiers, null);

    static UIMenu CreateGroup(params UIMenuElement[] children) =>
        UIMenu.Create(string.Empty, null, UIMenuIdentifier.None, UIMenuOptions.DisplayInline, children);

    /// <returns>Null when the action is not one of these commands.</returns>
    public static bool? CanPerform(Selector action)
    {
        var workbench = WorkbenchController.Current;

        return action.Name switch
        {
            OpenFile or OpenFolder or ChooseLanguage or ShowEngine => workbench?.CanChange == true,
            ExportExcel or ExportCsv => workbench?.CanExport == true,
            Translate => workbench?.CanTranslate == true,
            Stop => workbench?.CanStop == true,
            ToggleInspector or ToggleSidebar or OpenLog => workbench is not null,
            _ => null
        };
    }
}
