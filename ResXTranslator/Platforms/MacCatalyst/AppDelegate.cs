using Foundation;
using ObjCRuntime;
using ResXTranslator.Workbench;
using UIKit;

namespace ResXTranslator;

[Register("AppDelegate")]
public class AppDelegate : MauiUIApplicationDelegate
{
	protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

	public override void BuildMenu(IUIMenuBuilder builder)
	{
		base.BuildMenu(builder);
		WorkbenchMenu.Build(builder);
	}

	public override bool CanPerform(Selector action, NSObject? withSender) =>
		WorkbenchMenu.CanPerform(action) ?? base.CanPerform(action, withSender);

	[Export(WorkbenchMenu.OpenFile)]
	void OpenFile(NSObject? sender) => WorkbenchController.Current?.OpenFile();

	[Export(WorkbenchMenu.OpenFolder)]
	void OpenFolder(NSObject? sender) => WorkbenchController.Current?.OpenFolder();

	[Export(WorkbenchMenu.ExportExcel)]
	void ExportExcel(NSObject? sender) => WorkbenchController.Current?.Export(".xlsx");

	[Export(WorkbenchMenu.ExportCsv)]
	void ExportCsv(NSObject? sender) => WorkbenchController.Current?.Export(".csv");

	[Export(WorkbenchMenu.Translate)]
	void Translate(NSObject? sender) => WorkbenchController.Current?.Translate();

	[Export(WorkbenchMenu.Stop)]
	void Stop(NSObject? sender) => WorkbenchController.Current?.Stop();

	[Export(WorkbenchMenu.ChooseLanguage)]
	void ChooseLanguage(NSObject? sender) => WorkbenchController.Current?.ChooseLanguage();

	[Export(WorkbenchMenu.ShowEngine)]
	void ShowEngine(NSObject? sender) => WorkbenchController.Current?.ShowEngine();

	[Export(WorkbenchMenu.ToggleInspector)]
	void ToggleWorkbenchInspector(NSObject? sender) => WorkbenchController.Current?.ToggleInspector();

	[Export(WorkbenchMenu.ToggleSidebar)]
	void ToggleWorkbenchSidebar(NSObject? sender) => WorkbenchController.Current?.ToggleSidebar();

	[Export(WorkbenchMenu.OpenLog)]
	void OpenLog(NSObject? sender) => WorkbenchController.Current?.OpenLog();
}

