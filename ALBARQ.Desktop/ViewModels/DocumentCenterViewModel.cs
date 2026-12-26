using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace ALBARQ.Desktop.ViewModels;

public partial class DocumentCenterViewModel : ObservableObject
{
    private readonly IDocumentImageRepository _repo;
    private readonly IWaterTanksService _businessUnits;

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _selectedCategory = "All Categories";
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _statusMessage = "";

    // Add Image Modal properties
    [ObservableProperty] private string _newTitle = "";
    [ObservableProperty] private string _newCategory = "Purchase Invoice";
    [ObservableProperty] private DateTime _newDate = DateTime.Today;
    [ObservableProperty] private string _newFilePath = "";
    [ObservableProperty] private string _newNotes = "";
    [ObservableProperty] private bool _isAddModalOpen;

    public string[] Categories { get; } = { "All Categories", "Purchase Invoice", "Sale Receipt", "Expense Voucher", "Other" };
    public string[] FormCategories { get; } = { "Purchase Invoice", "Sale Receipt", "Expense Voucher", "Other" };

    public ObservableCollection<DocumentImageItem> Documents { get; } = new();

    public DocumentCenterViewModel(IDocumentImageRepository repo, IWaterTanksService businessUnits)
    {
        _repo = repo;
        _businessUnits = businessUnits;
        _ = LoadDocumentsAsync();
    }

    [RelayCommand]
    public async Task LoadDocumentsAsync()
    {
        IsLoading = true;
        StatusMessage = "Loading documents...";
        try
        {
            var raw = await Task.Run(() => _repo.Search(_businessUnits.CurrentBusinessId, SearchText, SelectedCategory));
            Documents.Clear();
            foreach (var doc in raw)
            {
                // Resolve full path at runtime relative to AppDataPath
                var fullPath = Path.Combine(App.AppDataPath, doc.FilePath);
                Documents.Add(new DocumentImageItem
                {
                    Model = doc,
                    ResolvedFullPath = fullPath,
                    FileExists = File.Exists(fullPath)
                });
            }
            StatusMessage = $"Loaded {Documents.Count} documents.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    public void OpenAddModal()
    {
        NewTitle = "";
        NewCategory = "Purchase Invoice";
        NewDate = DateTime.Today;
        NewFilePath = "";
        NewNotes = "";
        IsAddModalOpen = true;
    }

    [RelayCommand]
    public void CloseAddModal()
    {
        IsAddModalOpen = false;
    }

    [RelayCommand]
    public void BrowseFile()
    {
        var dlg = new OpenFileDialog
        {
            Filter = "Image Files (*.jpg;*.jpeg;*.png;*.pdf)|*.jpg;*.jpeg;*.png;*.pdf|All Files (*.*)|*.*",
            Title = "Select Image or PDF Document"
        };
        if (dlg.ShowDialog() == true)
        {
            NewFilePath = dlg.FileName;
            if (string.IsNullOrWhiteSpace(NewTitle))
            {
                NewTitle = Path.GetFileNameWithoutExtension(dlg.FileName);
            }
        }
    }

    [RelayCommand]
    public async Task SaveDocumentAsync()
    {
        if (string.IsNullOrWhiteSpace(NewTitle))
        {
            MessageBox.Show("Please enter a document title.", "Validation Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(NewFilePath) || !File.Exists(NewFilePath))
        {
            MessageBox.Show("Please select a valid image or PDF file.", "Validation Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        IsLoading = true;
        StatusMessage = "Saving document...";
        try
        {
            // Make sure the StoredDocuments directory exists
            var storeDir = Path.Combine(App.AppDataPath, "StoredDocuments");
            if (!Directory.Exists(storeDir))
            {
                Directory.CreateDirectory(storeDir);
            }

            // Generate unique target filename
            var ext = Path.GetExtension(NewFilePath);
            var uniqueName = $"doc_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString().Substring(0, 8)}{ext}";
            var relativePath = Path.Combine("StoredDocuments", uniqueName);
            var targetFullPath = Path.Combine(App.AppDataPath, relativePath);

            // Copy file to local app data folder
            await Task.Run(() => File.Copy(NewFilePath, targetFullPath, overwrite: true));

            // Write metadata to DB
            var doc = new DocumentImage
            {
                Title = NewTitle.Trim(),
                DocumentDate = NewDate,
                Category = NewCategory,
                FilePath = relativePath,
                Notes = NewNotes.Trim(),
                BusinessUnitId = _businessUnits.CurrentBusinessId
            };

            await Task.Run(() => _repo.Insert(doc));

            CloseAddModal();
            await LoadDocumentsAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Failed to save document: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    public async Task DeleteDocumentAsync(DocumentImageItem item)
    {
        var ans = MessageBox.Show($"Are you sure you want to delete '{item.Model.Title}'?\nThis will permanently delete the stored file copy.", 
            "Confirm Delete", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (ans != MessageBoxResult.Yes) return;

        IsLoading = true;
        try
        {
            // Delete DB metadata
            await Task.Run(() => _repo.Delete(item.Model.Id));

            // Try to delete physical file
            if (File.Exists(item.ResolvedFullPath))
            {
                await Task.Run(() => File.Delete(item.ResolvedFullPath));
            }

            await LoadDocumentsAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Failed to delete document: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    public void OpenFile(DocumentImageItem item)
    {
        if (!File.Exists(item.ResolvedFullPath))
        {
            MessageBox.Show($"Stored file not found: {item.ResolvedFullPath}\n\nIt might have been manually deleted from storage.", 
                "File Missing", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = item.ResolvedFullPath,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not open document: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}

public class DocumentImageItem
{
    public DocumentImage Model { get; set; } = null!;
    public string ResolvedFullPath { get; set; } = "";
    public bool FileExists { get; set; }
}
