using System.Windows;
using System.Windows.Controls;

namespace ALBARQ.Desktop.Views;

public partial class BackupRestoreView : UserControl
{
    public BackupRestoreView() { InitializeComponent(); }

    private void PassphraseBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is ALBARQ.Desktop.ViewModels.BackupRestoreViewModel vm)
        {
            vm.Passphrase = PassphraseBox.Password;
        }
    }

    private bool _passphraseVisible = false;
    private void TogglePassphrase_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ALBARQ.Desktop.ViewModels.BackupRestoreViewModel vm) return;
        _passphraseVisible = !_passphraseVisible;
        if (_passphraseVisible)
        {
            // Show passphrase in plain TextBox (briefly)
            var visible = new TextBox { Text = vm.Passphrase, Padding = new Thickness(6, 4, 6, 4) };
            var parent = PassphraseBox.Parent as Panel;
            if (parent != null)
            {
                var idx = parent.Children.IndexOf(PassphraseBox);
                parent.Children.Remove(PassphraseBox);
                parent.Children.Insert(idx, visible);
                visible.TextChanged += (s, _) => { vm.Passphrase = visible.Text; };
            }
        }
        else
        {
            // Switch back to PasswordBox
            var hidden = new PasswordBox { Padding = new Thickness(6, 4, 6, 4) };
            hidden.Password = vm.Passphrase;
            var parent = PassphraseBox.Parent as Panel;
            if (parent != null)
            {
                var idx = parent.Children.IndexOf(PassphraseBox);
                parent.Children.Remove(PassphraseBox);
                parent.Children.Insert(idx, hidden);
                hidden.PasswordChanged += (s, _) => { vm.Passphrase = hidden.Password; };
            }
        }
    }
}
