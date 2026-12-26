using System.Windows;
using System.Windows.Controls;
namespace ALBARQ.Desktop.Views;

/// <summary>
/// Interaction logic for SettingsView.xaml
/// </summary>
public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
    }

    /// <summary>Phase AC: open the Local Model Manager dialog from the AI
    /// Configuration card so the user can download the on-device Qwen
    /// model with one click.</summary>
    private void OpenLocalModelManager_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var win = new LocalModelWindow { Owner = Window.GetWindow(this) };
            win.ShowDialog();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not open Local Model Manager: " + ex.Message,
                "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
