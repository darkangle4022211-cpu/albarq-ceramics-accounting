using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using ALBARQ.Core.Enums;

namespace ALBARQ.Desktop.Converters;

public class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var b = value is bool bv && bv;
        // Convention: ConverterParameter="invert" flips the result.
        if (parameter is string s && s.Equals("invert", StringComparison.OrdinalIgnoreCase)) b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is Visibility v && v == Visibility.Visible;
}

public class InverseBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is bool b && !b;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is bool b && !b;
}

public class DecimalToCurrencyConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is decimal d) return "Rs. " + d.ToString("N2", CultureInfo.InvariantCulture);
        if (value is double dbl) return "Rs. " + dbl.ToString("N2", CultureInfo.InvariantCulture);
        return "Rs. 0.00";
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => DependencyProperty.UnsetValue;
}

public class DateToShortConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is DateTime dt) return dt.ToString("dd-MMM-yyyy");
        return "";
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => DependencyProperty.UnsetValue;
}

public class KhataStatusToColorConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is int id) value = (KhataStatus)id;
        if (value is KhataStatus s)
        {
            return s switch
            {
                KhataStatus.Paid => new SolidColorBrush(Color.FromRgb(0x05, 0x96, 0x69)),     // emerald
                KhataStatus.Current => new SolidColorBrush(Color.FromRgb(0x1E, 0x3A, 0x8A)),  // blue
                KhataStatus.Overdue => new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26)),  // red
                KhataStatus.Friday => new SolidColorBrush(Color.FromRgb(0xD9, 0x77, 0x06)),   // amber
                _ => Brushes.Gray
            };
        }
        return Brushes.Gray;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => DependencyProperty.UnsetValue;
}

public class KhataStatusToTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is int id) value = (KhataStatus)id;
        if (value is KhataStatus s)
        {
            return s switch
            {
                KhataStatus.Paid => "Paid (Ada)",
                KhataStatus.Current => "Current (Jari)",
                KhataStatus.Overdue => "Overdue (Baqi)",
                KhataStatus.Friday => "Friday (Jummah)",
                _ => ""
            };
        }
        return "";
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => DependencyProperty.UnsetValue;
}

public class NullToBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value != null;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => DependencyProperty.UnsetValue;
}

/// <summary>
/// Phase B6+: binds an enum value (e.g. OcrMode.General) to a RadioButton's IsChecked.
/// ConverterParameter is the enum member NAME as a string (e.g. "General"). Returns
/// true when the bound enum matches that name.
/// </summary>
public class EnumBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value == null || parameter == null) return false;
        return string.Equals(value.ToString(), parameter.ToString(), StringComparison.OrdinalIgnoreCase);
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is bool b && b && parameter != null)
        {
            // Parse the parameter string into the target enum type.
            try { return Enum.Parse(targetType, parameter.ToString(), ignoreCase: true); }
            catch { return DependencyProperty.UnsetValue; }
        }
        return DependencyProperty.UnsetValue;
    }
}

/// <summary>
/// Phase B6+: returns Visible when the bound string is non-empty/null, Collapsed
/// otherwise. Used to reveal the "raw OCR text" pane only when there's text to show.
/// </summary>
public class StringToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var s = value as string;
        return string.IsNullOrWhiteSpace(s) ? Visibility.Collapsed : Visibility.Visible;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => DependencyProperty.UnsetValue;
}

/// <summary>
/// Compares two string values for equality. Used to bind NavButton.Tag == Window.CurrentView
/// (the latter is a property, the former comes from a Self RelativeSource — so a
/// MultiBinding feeds both into this converter). Returns true when both strings match.
/// </summary>
public class TagEqualsCurrentConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values == null || values.Length < 2) return false;
        var current = values[0] as string;
        var tag = values[1] as string;
        if (current == null || tag == null) return false;
        return string.Equals(current, tag, StringComparison.OrdinalIgnoreCase);
    }
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>
/// Phase B18: converts a BusinessUnitId int to a short human label for the
/// Stock list ("Active" / "Unit" columns), e.g. 1 → "Ceramics", 2 → "WaterTanks".
/// Falls back to the numeric value if unknown.
/// </summary>
public class BizUnitConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is int id)
            return id switch
            {
                1 => "Ceramics",
                2 => "WaterTanks",
                _ => $"#{id}"
            };
        return "";
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>
/// Phase B19: converts a grade id (1=A-grade, 2=B-grade) to a short human label.
/// Used in the New Purchase "Items Purchased" grid so the user sees "A" / "B"
/// instead of the raw numeric 1 / 2 in the Grade column.
/// </summary>
public class GradeToLabelConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is int id)
            return id switch
            {
                1 => "A",
                2 => "B",
                _ => $"?{id}"
            };
        return "?";
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Phase AW+ Settings fix: returns Visible when the value is non-null
/// (used to show the "Last saved at HH:mm:ss" pill once a save has succeeded).
/// Returns Collapsed when the value is null.</summary>
public class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value == null ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Phase AW+ Settings fix: swaps the Save button content while the
/// save is in flight. Parameter convention:
///   "Saving|Saved" → "Saving…" while true, "Saved" while false
///   default        → "Saving…" while true, "Save Changes" while false
/// This way the user always sees feedback that the click did something.</summary>
public class SaveButtonContentConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var saving = value is bool b && b;
        var parts = (parameter as string)?.Split('|') ?? new[] { "Saving…", "Save Changes" };
        return saving ? parts[0] : parts[1];
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Phase AW+ OCR redesign: maps an OcrQueueStatus to a row background brush.
/// The "in-flight" states (Queued / Processing) get a light blue tint; Done
/// gets green; Failed gets red; Approved gets purple; Skipped gets grey.</summary>
public class StatusToBgConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return value?.ToString() switch
        {
            "Queued"     => "#F1F5F9",   // slate-100
            "Processing" => "#DBEAFE",   // blue-100
            "Done"       => "#D1FAE5",   // green-100
            "Failed"     => "#FEE2E2",   // red-100
            "Approved"   => "#EDE9FE",   // violet-100
            "Skipped"    => "#F1F5F9",   // slate-100
            _            => "Transparent"
        };
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Phase AW+ OCR redesign: maps an OcrQueueStatus to Visibility.
/// If ConverterParameter is omitted, shows the overlay only when status == Processing.
/// If ConverterParameter is "Fail", shows only when status == Failed. Etc.</summary>
public class StatusToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var current = value?.ToString();
        var target2 = parameter as string;
        if (string.IsNullOrEmpty(target2)) target2 = "Processing";   // default: hide when not Processing
        return string.Equals(current, target2, StringComparison.Ordinal)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Phase BI Plus v15: turns a List&lt;LedgerEntryItem&gt; into a one-line summary
/// like "50 × Flash Set Gold, 1 × 9\" Water Tank, 30 × P-Trap". Shown in the
/// Ledger grid so the user can scan what the customer bought without drilling
/// into every row.</summary>
public class ItemsSummaryConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not System.Collections.Generic.List<ALBARQ.Core.Models.LedgerEntryItem> items || items.Count == 0)
            return "";
        return string.Join(", ", items.Select(i =>
            i.Quantity == Math.Truncate(i.Quantity)
                ? $"{(int)i.Quantity} × {i.ItemName}"
                : $"{i.Quantity:N2} × {i.ItemName}"));
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Phase BI Plus v15: maps a decimal balance to a red/green Brush.
/// Positive balance = red (customer owes us); negative = green (we owe them);
/// zero = grey.</summary>
public class BalanceBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var d = value is decimal dec ? dec : 0m;
        if (d > 0) return System.Windows.Media.Brushes.Firebrick;    // customer owes us
        if (d < 0) return System.Windows.Media.Brushes.SeaGreen;      // we owe them (overpaid)
        return System.Windows.Media.Brushes.Gray;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
