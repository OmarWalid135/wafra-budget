using Microsoft.Extensions.DependencyInjection;
using Wafra.UI.Services;

namespace Wafra.App;

public partial class MainPage : ContentPage
{
	public MainPage()
	{
		InitializeComponent();
	}

	/// <summary>
	/// Runs AppState.ResumeAsync inside the BlazorWebView's renderer dispatcher, so components re-render
	/// safely. (The web build gets the same call from the document's visibilitychange event.)
	/// </summary>
	public async void OnAppResumed()
	{
		try
		{
			await blazorWebView.TryDispatchAsync(sp => _ = sp.GetRequiredService<AppState>().ResumeAsync());
		}
		catch
		{
			// Never crash on resume; AppState reports its own errors via toasts.
		}
	}
}
