using System.Collections.ObjectModel;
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

    private void LoadSettings()
    {
        DisplayName = _identityStore.LocalIdentity.DisplayName;
        RenderServerUrl = ""; // Load from config
        AutoConnectRender = true;
        PreferLocalNetwork = true;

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
        // Save other settings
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