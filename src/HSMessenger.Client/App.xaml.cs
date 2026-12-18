using System.IO;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Configuration;
using HSMessenger.Client.ViewModels;
using HSMessenger.Client.Views;
using HSMessenger.Shared.Identity;
using HSMessenger.Shared.Network;
using HSMessenger.Shared.Session;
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
        if (e.Args.Contains("--version", StringComparer.OrdinalIgnoreCase))
        {
            var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "1.0.0";
            Console.WriteLine(ver);
            Shutdown(0);
            return;
        }

        _host = CreateHostBuilder().Build();
        await _host.StartAsync();

        if (e.Args.Contains("--smoke-test", StringComparer.OrdinalIgnoreCase))
        {
            _ = _host.Services.GetRequiredService<IdentityStore>();
            _ = _host.Services.GetRequiredService<MessageStore>();
            _ = _host.Services.GetRequiredService<SessionManager>();
            await _host.StopAsync();
            _host.Dispose();
            _host = null;
            Shutdown(0);
            return;
        }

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
                var userConfigPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "HSMessenger",
                    "config.json");

                config.SetBasePath(AppContext.BaseDirectory)
                      .AddJsonFile("appsettings.json", optional: true, reloadOnChange: true)
                      .AddJsonFile(userConfigPath, optional: true, reloadOnChange: true);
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
                    var autoConnect = context.Configuration.GetValue("AutoConnectRender", true);
                    var renderUrl = context.Configuration["RenderServerUrl"];
                    if (string.IsNullOrWhiteSpace(renderUrl))
                    {
                        renderUrl = "https://try-ea2y.onrender.com";
                    }
                    return new NetworkManager(identityStore, autoConnect ? renderUrl : null);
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