using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Input;
using HSMessenger.Client.Views;
using HSMessenger.Shared.Identity;
using HSMessenger.Shared.Network;

namespace HSMessenger.Client.ViewModels;

/// <summary>
/// Settings view model.
/// </summary>
public sealed class SettingsViewModel : ViewModelBase
{
    private readonly IdentityStore _identityStore;
    private readonly NetworkManager _networkManager;
    private readonly Window _window;

    public string DisplayName { get; set; } = "";
    public string Fingerprint => _identityStore.LocalIdentity.PermanentFingerprint;
    public string RenderServerUrl { get; set; } = "";
    public bool AutoConnectRender { get; set; } = true;
    public bool PreferLocalNetwork { get; set; } = true;

    public ObservableCollection<TrustedDeviceItem> TrustedDevices { get; } = new();

    public ICommand CopyFingerprintCommand { get; }
    public ICommand RemoveTrustCommand { get; }
    public ICommand ExportIdentityCommand { get; }
    public ICommand ResetDataCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand CancelCommand { get; }

    public SettingsViewModel(IdentityStore identityStore, NetworkManager networkManager)
    {
        _identityStore = identityStore;
        _networkManager = networkManager;

        CopyFingerprintCommand = new RelayCommand(CopyFingerprint);
        RemoveTrustCommand = new RelayCommand<string>(RemoveTrust);
        ExportIdentityCommand = new RelayCommand(ExportIdentity);
        ResetDataCommand = new RelayCommand(ResetData);
        SaveCommand = new RelayCommand(Save);
        CancelCommand = new RelayCommand(Cancel);

        LoadSettings();
    }

    public void SetWindow(Window window)
    {
        _window = window;
    }

    private static string GetConfigPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "HSMessenger",
        "config.json");

    private void LoadSettings()
    {
        DisplayName = _identityStore.LocalIdentity.DisplayName;
        RenderServerUrl = "https://try-ea2y.onrender.com";
        AutoConnectRender = true;
        PreferLocalNetwork = true;

        try
        {
            var configPath = GetConfigPath();
            if (File.Exists(configPath))
            {
                var node = JsonNode.Parse(File.ReadAllText(configPath))?.AsObject();
                if (node != null)
                {
                    if (node["renderServerUrl"]?.GetValue<string>() is string url && !string.IsNullOrWhiteSpace(url))
                        RenderServerUrl = url;
                    if (node["autoConnectRender"]?.GetValue<bool>() is bool autoConnect)
                        AutoConnectRender = autoConnect;
                    if (node["preferLocalNetwork"]?.GetValue<bool>() is bool preferLocal)
                        PreferLocalNetwork = preferLocal;
                }
            }
        }
        catch
        {
            // Keep defaults if config.json cannot be parsed
        }

        foreach (var device in _identityStore.TrustedDevices.Values)
        {
            TrustedDevices.Add(new TrustedDeviceItem
            {
                Fingerprint = device.Fingerprint,
                DisplayName = device.DisplayName,
                DeviceType = device.DeviceType,
                TrustedAt = device.TrustedAt
            });
        }
    }

    private void CopyFingerprint()
    {
        System.Windows.Clipboard.SetText(Fingerprint);
    }

    private void RemoveTrust(string? fingerprint)
    {
        if (string.IsNullOrEmpty(fingerprint))
            return;

        var item = TrustedDevices.FirstOrDefault(d => d.Fingerprint == fingerprint);
        if (item != null)
        {
            TrustedDevices.Remove(item);
            _identityStore.UntrustDevice(fingerprint);
        }
    }

    private void ExportIdentity()
    {
        // TODO: Implement identity export with encryption
    }

    private void ResetData()
    {
        var result = System.Windows.MessageBox.Show(
            "This will delete all messages, trusted devices, and your identity. This cannot be undone.",
            "Confirm Reset",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning);

        if (result == System.Windows.MessageBoxResult.Yes)
        {
            // TODO: Implement full reset
        }
    }

    private void Save()
    {
        _identityStore.UpdateDisplayName(DisplayName);

        try
        {
            var configPath = GetConfigPath();
            var configDir = Path.GetDirectoryName(configPath)!;
            Directory.CreateDirectory(configDir);

            JsonObject root;
            if (File.Exists(configPath))
            {
                root = JsonNode.Parse(File.ReadAllText(configPath))?.AsObject() ?? new JsonObject();
            }
            else
            {
                root = new JsonObject
                {
                    ["localPort"] = 0,
                    ["discoveryPort"] = 54321,
                    ["firstRun"] = false
                };
            }

            root["renderServerUrl"] = string.IsNullOrWhiteSpace(RenderServerUrl)
                ? "https://try-ea2y.onrender.com"
                : RenderServerUrl.Trim();
            root["autoConnectRender"] = AutoConnectRender;
            root["preferLocalNetwork"] = PreferLocalNetwork;

            File.WriteAllText(configPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Ignore config write failure
        }

        _window?.Close();
    }

    private void Cancel()
    {
        _window?.Close();
    }
}

/// <summary>
/// Trusted device item for settings.
/// </summary>
public sealed class TrustedDeviceItem : ViewModelBase
{
    public string Fingerprint { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string DeviceType { get; set; } = "";
    public DateTimeOffset TrustedAt { get; set; }
}