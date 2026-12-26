using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using ALBARQ.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ALBARQ.Desktop.ViewModels;

public partial class TrashViewModel : ObservableObject
{
    [ObservableProperty] private ObservableCollection<TrashFile> _files = new();
    [ObservableProperty] private TrashFile? _selectedFile;
    [ObservableProperty] private string _statusMessage = "";
    [ObservableProperty] private string _fileContents = "";

    [RelayCommand]
    public void Refresh()
    {
        Files = new ObservableCollection<TrashFile>(TrashService.List().OrderByDescending(f => f.DeletedAt));
        StatusMessage = $"{Files.Count} file(s) in trash.";
    }

    [RelayCommand]
    public void ViewSelected()
    {
        if (SelectedFile == null) { StatusMessage = "Select a file to view."; return; }
        try
        {
            FileContents = File.ReadAllText(SelectedFile.FilePath);
        }
        catch (Exception ex)
        {
            FileContents = $"Could not read: {ex.Message}";
        }
    }

    [RelayCommand]
    public void OpenTrashFolder()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = TrashService.TrashFolder,
                UseShellExecute = true
            });
            StatusMessage = $"Opened {TrashService.TrashFolder}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Open failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public void PurgeOld()
    {
        var confirm = System.Windows.MessageBox.Show(
            "Permanently delete all files in the trash folder older than 30 days? (Files cannot be recovered after this.)",
            "Confirm purge",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning);
        if (confirm != System.Windows.MessageBoxResult.Yes) return;

        try
        {
            var cutoff = DateTime.Now.AddDays(-30);
            int purged = 0;
            foreach (var f in Files.Where(x => x.DeletedAt < cutoff).ToList())
            {
                File.Delete(f.FilePath);
                Files.Remove(f);
                purged++;
            }
            StatusMessage = $"Purged {purged} file(s) older than 30 days.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Purge failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public void RestoreSelected()
    {
        if (SelectedFile == null) { StatusMessage = "Select a trash entry first."; return; }
        try
        {
            var ok = TrashService.Restore(SelectedFile.FilePath, out var msg);
            StatusMessage = ok ? $"✅ {msg}" : $"⚠ {msg}";
            if (ok) Refresh();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Restore failed: {ex.Message}";
        }
    }

    /// <summary>
    /// Permanently delete the selected trash entry. NO recovery possible. The caller
    /// is the user via a confirmation dialog. The underlying record (Customer,
    /// Supplier, etc.) is GONE if it was a soft-delete that already happened at
    /// delete-time — but those records are still in the DB as inactive rows, so
    /// re-deleting the trash file only loses the JSON backup, not the record.
    /// </summary>
    [RelayCommand]
    public void DeleteForever()
    {
        if (SelectedFile == null) { StatusMessage = "Select a trash entry first."; return; }
        var confirm = System.Windows.MessageBox.Show(
            $"Permanently delete this trash entry?\n\n{SelectedFile.FileName}\n\n" +
            "The JSON backup will be GONE. The underlying database record (if any) " +
            "may remain as an inactive/voided row but cannot be restored via this app.",
            "Confirm permanent delete",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning);
        if (confirm != System.Windows.MessageBoxResult.Yes) return;

        try
        {
            var ok = TrashService.DeleteForever(SelectedFile.FilePath, out var msg);
            StatusMessage = ok ? $"🗑 {msg}" : $"⚠ {msg}";
            if (ok) Refresh();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Permanent delete failed: {ex.Message}";
        }
    }

    /// <summary>
    /// Empty the entire trash folder. Confirmation dialog required.
    /// </summary>
    [RelayCommand]
    public void EmptyTrash()
    {
        if (Files.Count == 0) { StatusMessage = "Trash is already empty."; return; }
        var confirm = System.Windows.MessageBox.Show(
            $"Permanently delete ALL {Files.Count} file(s) in the trash folder?\n\n" +
            "This cannot be undone. The records may still exist as inactive rows in " +
            "the database but their JSON backups will be lost.",
            "Confirm empty trash",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning);
        if (confirm != System.Windows.MessageBoxResult.Yes) return;

        try
        {
            var count = TrashService.EmptyTrash(out var msg);
            StatusMessage = $"🗑 {msg}";
            Refresh();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Empty trash failed: {ex.Message}";
        }
    }
}
