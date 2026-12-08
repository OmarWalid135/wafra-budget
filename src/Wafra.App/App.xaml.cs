namespace Wafra.App;

public partial class App : Application
{
	public App()
	{
		InitializeComponent();
	}

	protected override Window CreateWindow(IActivationState? activationState)
	{
		var page = new MainPage();
		var window = new Window(page) { Title = "Wafra" };
		// Back in the foreground: refresh "today" and post due recurring items (on Blazor's dispatcher).
		window.Resumed += (_, _) => page.OnAppResumed();
		return window;
	}
}
