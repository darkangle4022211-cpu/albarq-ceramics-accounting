using System.Windows;
using ALBARQ.Core.Interfaces;
using ALBARQ.Services.Seed;
using Microsoft.Extensions.DependencyInjection;

namespace ALBARQ.Desktop.Views;

public partial class FirstLaunchWindow : Window
{
    public FirstLaunchWindow()
    {
        InitializeComponent();
    }

    private void LoadSample_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var seeder = App.Services.GetRequiredService<SampleDataSeeder>();
            var result = seeder.Seed();
            SampleStatus.Text = result.Message;
            if (!result.Skipped) LoadSampleBtn.IsEnabled = false;
        }
        catch (System.Exception ex)
        {
            SampleStatus.Text = $"Sample load failed: {ex.Message}";
            SampleStatus.Foreground = System.Windows.Media.Brushes.Red;
        }
    }

    private void GetStarted_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var settings = App.Services.GetRequiredService<ISettingsRepository>();
            settings.Set("first_launch_completed", "1");
        }
        catch { /* settings persistence is best-effort */ }
        // First Launch is now shown non-modal (owned by the main window), so
        // DialogResult would throw. Just close the window.
        Close();
    }
}
