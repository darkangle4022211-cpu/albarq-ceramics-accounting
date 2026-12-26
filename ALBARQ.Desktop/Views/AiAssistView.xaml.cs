using System;
using System.Collections.Specialized;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ALBARQ.Core.Interfaces;
using ALBARQ.Desktop.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace ALBARQ.Desktop.Views;

/// <summary>
/// AI Assist view. ItemsControls + DataTemplates (no DataType, no shared Border).
/// Three collections: messages, pending actions, both bound to their ItemsControls.
/// </summary>
public partial class AiAssistView : UserControl
{
    private readonly AiAssistViewModel _vm;

    public AiAssistView()
    {
        InitializeComponent();
        _vm = ALBARQ.Desktop.App.Services.GetRequiredService<AiAssistViewModel>();
        DataContext = _vm;

        // Bind collections to ItemsControls
        ChatList.ItemsSource = _vm.Messages;
        ActionList.ItemsSource = _vm.PendingActions;

        // Phase AU: show the current AI mode banner at view creation so
        // the user can SEE which mode is active (not just infer it from
        // reply speed). Updates whenever the mode changes.
        UpdateModeBanner(_vm.ModelName);
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AiAssistViewModel.StatusMessage)) StatusLabel.Text = _vm.StatusMessage ?? "";
            else if (e.PropertyName == nameof(AiAssistViewModel.ModelName))
            {
                ModelLabel.Text = $"model: {_vm.ModelName}";
                UpdateModeBanner(_vm.ModelName);
            }
        };

        // Auto-scroll on new message
        _vm.Messages.CollectionChanged += (_, e) =>
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (ChatList.Items.Count > 0 && ChatList.ItemContainerGenerator.ContainerFromIndex(ChatList.Items.Count - 1) is FrameworkElement fe)
                    fe.BringIntoView();
            }));
        };
    }

    /// <summary>
    /// Phase AU: color-coded banner so the user can SEE the AI mode at a glance.
    /// Green = local Qwen (no internet, fully private).
    /// Amber = cloud Groq (needs internet + API key).
    /// Red = cloud Groq WITHOUT key (every call fails).
    /// Gray = keyword search fallback (no LLM).
    /// Phase AV: added an explicit branch for "Qwen not loaded" so the banner
    /// shows gray (keyword search) instead of staying on the XAML default
    /// green when the race condition fires.
    /// Phase AV+: stop inferring Qwen state from ModelName (which is updated
    /// after each reply). Read LocalFallback.IsReady DIRECTLY so the banner
    /// color reflects the ACTUAL state, not "which path served the LAST reply".
    /// This fixes the confusion where Qwen was loaded and answering (returning
    /// "I got stuck in a loop" because the 0.5B model loops on vague inputs)
    /// but the banner still said "Qwen not loaded" because the LAST reply
    /// happened to come from keyword search.
    /// </summary>
    private void UpdateModeBanner(string modelName)
    {
        if (modelName == null) return;
        string lower = modelName.ToLowerInvariant();
        // Phase AV+: ask the agent directly whether Qwen is wired AND ready.
        // This is the source of truth — ModelName is just the LAST reply's path.
        var agent = ALBARQ.Desktop.App.Services?.GetService(typeof(ALBARQ.Core.Interfaces.IAgentService))
            as ALBARQ.Services.AgentService;
        bool qwenReady = agent?.LocalFallback != null && agent.LocalFallback.IsReady;

        if (lower.Contains("llama") || lower.Contains("groq"))
        {
            var hasKey = !string.IsNullOrWhiteSpace(
                ALBARQ.Desktop.App.Services?.GetService(typeof(ALBARQ.Core.Interfaces.ISettingsRepository))
                    ?.ToString());
            ModeBanner.Background = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(0xB4, 0x53, 0x09));  // amber-700
            ModeBannerText.Text = hasKey
                ? "● AI Mode: CLOUD (Groq) — needs internet, ~2-5 sec/reply"
                : "● AI Mode: CLOUD (Groq, NO API KEY) — every call will fail. Add a key or switch to local.";
        }
        else if (qwenReady)
        {
            // Qwen IS loaded and ready. Color the banner GREEN regardless of
            // which path served the last reply — Qwen is available, so the
            // user can use it for the next question.
            ModeBanner.Background = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(0x06, 0x5F, 0x46));  // green-800
            if (lower.Contains("local qwen") || (lower.Contains("qwen2.5") && lower.Contains("local")))
            {
                ModeBannerText.Text = "● AI Mode: LOCAL (Qwen 2.5) — fully offline, ~30-90 sec/reply";
            }
            else if (lower.Contains("local keyword") || lower.Contains("not loaded"))
            {
                // Qwen is loaded, but the LAST reply used keyword search (likely
                // because Qwen returned a useless answer and we fell through).
                // Don't say "Qwen not loaded" — that's misleading. Just say
                // keyword search was used for this reply, Qwen is still ready.
                ModeBannerText.Text = "● AI Mode: LOCAL (Qwen 2.5 ready) — last reply used keyword search. Try a more specific query to use Qwen.";
            }
            else
            {
                ModeBannerText.Text = $"● AI Mode: LOCAL (Qwen 2.5 ready) — {modelName}";
            }
        }
        else
        {
            // Qwen is NOT loaded (no weights or BPE failed to construct).
            // This is the only case where the banner should be gray AND say
            // "Qwen not loaded". Open Local Model Manager to fix.
            ModeBanner.Background = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(0x4B, 0x55, 0x63));  // gray-600
            ModeBannerText.Text = "● AI Mode: Local keyword search (Qwen not loaded) — only matches DB queries. Open Local Model Manager.";
        }
    }

    private void QuickAsk_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string prompt)
        {
            InputBox.Text = prompt;
            _ = SendAsync();
        }
    }

    private void Send_Click(object sender, RoutedEventArgs e) => _ = SendAsync();

    private void InputBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { _ = SendAsync(); e.Handled = true; }
    }

    /// <summary>Phase F: language toggle (UR / EN). Updates the VM property
    /// which is passed to <see cref="IAgentService.AskAsync"/> on the next send.
    /// Phase G fix: guard against <c>_vm == null</c> — WPF fires SelectionChanged
    /// during XAML init (when SelectedIndex="0" is applied), BEFORE the
    /// constructor sets _vm. Without this guard, the whole view crashes
    /// and the user sees "Failed to load view 'ai'" + a navigate-crash log.</summary>
    private void LangCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_vm == null) return;   // XAML init in progress; defer to first user click
        if (sender is ComboBox cb && cb.SelectedItem is ComboBoxItem item && item.Tag is string lang)
        {
            _vm.AiLanguage = lang;
        }
    }

    private async Task SendAsync()
    {
        var text = InputBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(text)) return;
        InputBox.Text = "";
        await _vm.SendMessageAsync(text);
    }

    private async void ConfirmAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is AgentAction a)
        {
            b.IsEnabled = false;
            await _vm.ConfirmActionAsync(a);
        }
    }

    private void CancelAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is AgentAction a)
        {
            _vm.CancelAction(a);
        }
    }

    /// <summary>Phase AC: open the Local Model Manager so the user can
    /// download the on-device Qwen2.5-0.5B weights with one click.</summary>
    private void OpenLocalModelManager_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var owner = Window.GetWindow(this);
            var win = new LocalModelWindow { Owner = owner };
            win.ShowDialog();
        }
        catch (Exception ex)
        {
            var owner = Window.GetWindow(this);
            MessageBox.Show(owner, "Could not open Local Model Manager: " + ex.Message,
                "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
