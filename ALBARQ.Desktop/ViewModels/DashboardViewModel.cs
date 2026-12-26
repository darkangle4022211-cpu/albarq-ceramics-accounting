using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using ALBARQ.Core.Interfaces;
using ALBARQ.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;

namespace ALBARQ.Desktop.ViewModels;

public partial class DashboardViewModel : ObservableObject
{
    private readonly IDashboardRepository _dashboard;
    private readonly ICustomerRepository _customers;

    [ObservableProperty] private DashboardSummary _summary = new();
    [ObservableProperty] private ObservableCollection<SalesTrendPoint> _salesTrend = new();
    [ObservableProperty] private ObservableCollection<TopCustomerBalance> _topCustomers = new();
    [ObservableProperty] private ObservableCollection<ExpenseBreakdown> _expenseBreakdown = new();

    // LiveCharts2 series — bound directly to CartesianChart / PieChart in XAML
    [ObservableProperty] private ISeries[] _salesSeries = Array.Empty<ISeries>();
    [ObservableProperty] private ISeries[] _customersSeries = Array.Empty<ISeries>();
    [ObservableProperty] private ISeries[] _expenseSeries = Array.Empty<ISeries>();
    [ObservableProperty] private string[] _salesXAxisLabels = Array.Empty<string>();
    [ObservableProperty] private string[] _customersXAxisLabels = Array.Empty<string>();
    [ObservableProperty] private string _chartStatus = "";

    public DashboardViewModel(IDashboardRepository dashboard, ICustomerRepository customers)
    {
        _dashboard = dashboard;
        _customers = customers;
        _ = LoadAsync();
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            await Task.Run(() =>
            {
                var s = _dashboard.GetTodaySummary();
                var trend = _dashboard.Get30DaySalesTrend();
                var top = _dashboard.GetTopCustomers(5);
                var exp = _dashboard.GetExpenseBreakdown(DateTime.UtcNow.AddDays(-30), DateTime.UtcNow);

                System.Windows.Application.Current?.Dispatcher?.Invoke(() =>
                {
                    Summary = s;
                    SalesTrend = new ObservableCollection<SalesTrendPoint>(trend);
                    TopCustomers = new ObservableCollection<TopCustomerBalance>(top);
                    ExpenseBreakdown = new ObservableCollection<ExpenseBreakdown>(exp);

                    BuildSalesChart();
                    BuildTopCustomersChart();
                    BuildExpenseChart();
                    ChartStatus = $"Charts built: {SalesTrend.Count} days, {TopCustomers.Count} customers, {ExpenseBreakdown.Count} categories.";
                });
            });
        }
        catch (Exception ex)
        {
            ChartStatus = $"Chart build failed: {ex.Message}";
        }
    }

    private void BuildSalesChart()
    {
        // Roll up trend points by date — sales amount per day (combining business units)
        var byDay = SalesTrend
            .GroupBy(p => p.Date.Date)
            .Select(g => new { Day = g.Key, Total = g.Sum(x => x.Amount) })
            .OrderBy(x => x.Day)
            .ToList();

        var values = byDay.Select(x => (double)x.Total).ToArray();
        SalesXAxisLabels = byDay.Select(x => x.Day.ToString("dd-MMM")).ToArray();

        SalesSeries = new ISeries[]
        {
            new LineSeries<double>
            {
                Name = "Daily Sales (Rs.)",
                Values = values,
                Fill = new SolidColorPaint(SKColor.Parse("#3B82F6").WithAlpha(50)),
                Stroke = new SolidColorPaint(SKColor.Parse("#3B82F6"), 2),
                GeometryStroke = new SolidColorPaint(SKColor.Parse("#3B82F6"), 2),
                GeometrySize = 6,
                LineSmoothness = 0.3
            }
        };
    }

    private void BuildTopCustomersChart()
    {
        // Top customers as horizontal-style columns
        var top = TopCustomers.Take(8).ToList();
        var values = top.Select(c => (double)c.Balance).ToArray();
        CustomersXAxisLabels = top.Select(c => Truncate(c.CustomerName, 12)).ToArray();

        CustomersSeries = new ISeries[]
        {
            new ColumnSeries<double>
            {
                Name = "Outstanding Balance (Rs.)",
                Values = values,
                Fill = new SolidColorPaint(SKColor.Parse("#EF4444")),
                MaxBarWidth = 32
            }
        };
    }

    private void BuildExpenseChart()
    {
        if (ExpenseBreakdown.Count == 0)
        {
            ExpenseSeries = new ISeries[]
            {
                new PieSeries<double> { Values = new double[] { 1 }, Name = "No expenses in last 30 days" }
            };
            return;
        }

        var palette = new[]
        {
            "#EF4444", "#F59E0B", "#10B981", "#3B82F6",
            "#8B5CF6", "#EC4899", "#14B8A6", "#F97316"
        };

        var slices = ExpenseBreakdown.Select((e, i) => new PieSeries<double>
        {
            Name = e.CategoryName,
            Values = new double[] { (double)e.TotalAmount },
            Fill = new SolidColorPaint(SKColor.Parse(palette[i % palette.Length]))
        }).Cast<ISeries>().ToArray();

        ExpenseSeries = slices;
    }

    private static string Truncate(string s, int max) =>
        string.IsNullOrEmpty(s) ? "" : (s.Length <= max ? s : s.Substring(0, max - 1) + "…");
}
