using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace HSMessenger.Client.Views;

/// <summary>
/// Conversation view code-behind.
/// </summary>
public partial class ConversationView : UserControl
{
    public ConversationView()
    {
        InitializeComponent();
    }

    private void TextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            if (DataContext is ViewModels.ConversationViewModel vm)
            {
                vm.SendMessageCommand.Execute(null);
            }
        }
    }
}