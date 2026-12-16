namespace ResXTranslator;

public partial class App : Application
{
	readonly Page _mainPage;

	public App(IServiceProvider services)
	{
		InitializeComponent();
		// Resolve pages only after application resources are loaded. Constructing
		// MainPage before this point makes StaticResource lookups fail at startup.
#if MACCATALYST
		_mainPage = services.GetRequiredService<Workbench.WorkbenchPage>();
#else
		_mainPage = services.GetRequiredService<AppShell>();
#endif
	}

	// .NET 10 removed Application.MainPage. Windows are created here instead.
	protected override Window CreateWindow(IActivationState? activationState) =>
		// The page applies the size and position once the native window exists.
		new Window(_mainPage)
		{
			Title = "ResXTranslator"
		};
}
