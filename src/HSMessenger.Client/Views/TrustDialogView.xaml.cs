using System.Windows;
using HSMessenger.Client.ViewModels;

namespace HSMessenger.Client.Views;

/// <summary>
/// Trust verification dialog code-behind.
/// </summary>
public partial class TrustDialogView : Window
{
    public TrustDialogView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is TrustDialogViewModel vm)
            {
                vm.SetWindow(this);
            }
        };
    }
}
