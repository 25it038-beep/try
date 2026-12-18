using System.Windows;
using System.Windows.Controls;
using HSMessenger.Client.ViewModels;

namespace HSMessenger.Client;

/// <summary>
/// Main window code-behind.
/// </summary>
public partial class MainWindow : Window
{
    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        
        // Initialize network status UI
        Loaded += MainWindow_Loaded;
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.PropertyChanged += (s, args) =>
            {
                if (args.PropertyName == nameof(MainViewModel.NetworkStatus))
                {
                    UpdateNetworkStatusUI(vm.NetworkStatus);
                }
            };
            UpdateNetworkStatusUI(vm.NetworkStatus);
        }
    }

    private void UpdateNetworkStatusUI(HSMessenger.Shared.Protocol.NetworkStatus status)
    {
        Dispatcher.Invoke(() =>
        {
            var indicator = FindName("NetworkStatusIndicator") as System.Windows.Shapes.Ellipse;
            var statusText = FindName("NetworkStatusText") as TextBlock;
            var modeText = FindName("NetworkModeText") as TextBlock;

            if (indicator != null && statusText != null && modeText != null)
            {
                switch (status)
                {
                    case HSMessenger.Shared.Protocol.NetworkStatus.Both:
                        indicator.Fill = System.Windows.Media.Brushes.LimeGreen;
                        statusText.Text = "LOCAL NETWORK + INTERNET / RENDER";
                        statusText.Foreground = System.Windows.Media.Brushes.LimeGreen;
                        modeText.Text = "ENCRYPTED";
                        modeText.Foreground = System.Windows.Media.Brushes.LimeGreen;
                        break;
                    case HSMessenger.Shared.Protocol.NetworkStatus.LocalOnly:
                        indicator.Fill = System.Windows.Media.Brushes.DodgerBlue;
                        statusText.Text = "LOCAL NETWORK";
                        statusText.Foreground = System.Windows.Media.Brushes.DodgerBlue;
                        modeText.Text = "ENCRYPTED";
                        modeText.Foreground = System.Windows.Media.Brushes.DodgerBlue;
                        break;
                    case HSMessenger.Shared.Protocol.NetworkStatus.InternetOnly:
                        indicator.Fill = System.Windows.Media.Brushes.Orange;
                        statusText.Text = "INTERNET / RENDER";
                        statusText.Foreground = System.Windows.Media.Brushes.Orange;
                        modeText.Text = "ENCRYPTED";
                        modeText.Foreground = System.Windows.Media.Brushes.Orange;
                        break;
                    case HSMessenger.Shared.Protocol.NetworkStatus.Offline:
                    default:
                        indicator.Fill = System.Windows.Media.Brushes.Gray;
                        statusText.Text = "OFFLINE";
                        statusText.Foreground = System.Windows.Media.Brushes.Gray;
                        modeText.Text = "";
                        break;
                }
            }
        });
    }
}