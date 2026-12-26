using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using ALBARQ.Desktop.ViewModels;

namespace ALBARQ.Desktop.Views;

/// <summary>
/// Phase AW+ OCR redesign — code-behind. The ViewModel is the brain; the
/// code-behind only handles drag-and-drop file routing, which is naturally
/// a UI concern (DataObject + DragEventArgs are System.Windows types that
/// don't belong in the ViewModel).
/// </summary>
public partial class OcrScanView : UserControl
{
    public OcrScanView()
    {
        InitializeComponent();
    }

    /// <summary>Called when files are dragged over the UserControl — show the
    /// drop overlay so the user gets visual feedback that this is a drop target.</summary>
    private void OnDragEnter(object sender, System.Windows.DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)
            ? System.Windows.DragDropEffects.Copy
            : System.Windows.DragDropEffects.None;
        DropOverlay.Visibility = Visibility.Visible;
    }

    private void OnDragLeave(object sender, System.Windows.DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
    }

    /// <summary>Called when files are dropped onto the view — pull the file list
    /// out of the DataObject and hand it to the ViewModel for enqueueing.</summary>
    private void OnFilesDropped(object sender, System.Windows.DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (!e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)) return;
        if (DataContext is not OcrScanViewModel vm) return;

        var paths = e.Data.GetData(System.Windows.DataFormats.FileDrop) as string[];
        if (paths == null || paths.Length == 0) return;

        // If a folder was dropped, walk it (one level deep — the shop owner
        // dumps a folder of phone-cam photos onto the app, we should pick them
        // all up rather than forcing them to flatten).
        var expanded = new List<string>();
        foreach (var p in paths)
        {
            if (Directory.Exists(p))
            {
                try
                {
                    expanded.AddRange(Directory.EnumerateFiles(p, "*.*", SearchOption.TopDirectoryOnly));
                }
                catch (Exception ex)
                {
                    Serilog.Log.Warning(ex, "[OCR-Queue] Failed to enumerate dropped folder {Folder}", p);
                }
            }
            else if (File.Exists(p))
            {
                expanded.Add(p);
            }
        }

        vm.EnqueueImages(expanded);
        e.Handled = true;
    }
}
