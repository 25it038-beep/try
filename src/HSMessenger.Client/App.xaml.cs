using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Configuration;
using HSMessenger.Client.ViewModels;
using HSMessenger.Client.Views;
using HSMessenger.Shared.Identity;
using HSMessenger.Shared.Network;
using HSMessenger.Shared.Storage;

namespace HSMessenger.Client;

/// <summary>
/// Application entry point with dependency injection.
/// </summary>
public partial class App : Application
{
    private IHost? _host;

    protected override async void OnStartup(StartupEventArgs e)
    {
        _host = CreateHostBuilder().Build();
        await _host.StartAsync();

        var mainWindow = _host.Services.GetRequiredService<MainWindow>();
        mainWindow.Show();

        base.OnStartup(e);
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (_host != null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }
        base.OnExit(e);
    }

    private static IHostBuilder CreateHostBuilder()
    {
        return Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration((context, config) =>
            {
                config.SetBasePath(AppContext.BaseDirectory)
                      .AddJsonFile("appsettings.json", optional: false, reloadOnChange: true);
            })
            .ConfigureServices((context, services) =>
            {
                // Core services
                services.AddSingleton<IdentityStore>();
                services.AddSingleton<MessageStore>();
                services.AddSingleton<SessionManager>();
                services.AddSingleton<NetworkManager>(sp =>
                {
                    var identityStore = sp.GetRequiredService<IdentityStore>();
                    var renderUrl = context.Configuration["RenderServerUrl"];
                    return new NetworkManager(identityStore, string.IsNullOrEmpty(renderUrl) ? null : renderUrl);
                });

                // ViewModels
                services.AddSingleton<MainViewModel>();
                services.AddTransient<ConversationViewModel>();
                services.AddTransient<SettingsViewModel>();
                services.AddTransient<TrustDialogViewModel>();

                // Views
                services.AddSingleton<MainWindow>();
                services.AddTransient<ConversationView>();
                services.AddTransient<SettingsView>();
                services.AddTransient<TrustDialogView>();
            });
    }
}