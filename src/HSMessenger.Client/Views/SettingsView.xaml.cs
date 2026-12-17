using System.Windows;
using HSMessenger.Client.ViewModels;

namespace HSMessenger.Client.Views;

/// <summary>
/// Settings window code-behind.
/// </summary>
public partial class SettingsView : Window
{
    public SettingsView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is SettingsViewModel vm)
            {
                vm.SetWindow(this);
            }
        };
    }
}
