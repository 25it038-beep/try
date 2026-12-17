using System.Windows;
using System.Windows.Input;
using HSMessenger.Client.Views;
using HSMessenger.Shared.Identity;
using HSMessenger.Shared.Network;
using HSMessenger.Shared.Protocol;

namespace HSMessenger.Client.ViewModels;

/// <summary>
/// Trust dialog view model.
/// </summary>
public sealed class TrustDialogViewModel : ViewModelBase
{
    private readonly string _fingerprint;
    private readonly IdentityStore _identityStore;
    private readonly NetworkManager _networkManager;
    private Window? _window;

    public string DeviceName { get; }
    public string DeviceType { get; }
    public string Fingerprint { get; }
    public string RequestMessage { get; }

    public ICommand AcceptCommand { get; }
    public ICommand RejectCommand { get; }

    public TrustDialogViewModel(string fingerprint, IdentityStore identityStore, NetworkManager networkManager)
    {
        _fingerprint = fingerprint;
        _identityStore = identityStore;
        _networkManager = networkManager;

        Fingerprint = fingerprint;
        DeviceName = "Unknown Device";
        DeviceType = "Unknown";
        RequestMessage = $"{DeviceName} wants to connect. Verify the fingerprint matches.";

        AcceptCommand = new RelayCommand(Accept);
        RejectCommand = new RelayCommand(Reject);
    }

    public void SetWindow(Window window)
    {
        _window = window;
    }

    private void Accept()
    {
        // Create trust relationship
        var device = new TrustedDevice
        {
            Fingerprint = _fingerprint,
            DisplayName = DeviceName,
            DeviceType = DeviceType,
            TrustedAt = DateTimeOffset.UtcNow
        };

        _identityStore.TrustDevice(device);

        // Send trust response
        _ = _networkManager.SendTrustResponseAsync(_fingerprint, TrustDecision.Accepted);

        _window?.Close();
    }

    private void Reject()
    {
        // Send trust rejection
        _ = _networkManager.SendTrustResponseAsync(_fingerprint, TrustDecision.Rejected);

        _window?.Close();
    }
}