using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using MiniBrowserPreview.Models;
using MiniBrowserPreview.Services;

namespace MiniBrowserPreview.Views;

public partial class TabPickerWindow : Window
{
    private readonly BrowserLauncher _launcher;
    private readonly DispatcherTimer _refreshTimer;
    private List<BrowserTab> _allTabs = new();

    public TabPickerWindow(BrowserLauncher launcher)
    {
        _launcher = launcher;
        InitializeComponent();

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _refreshTimer.Tick += (_, _) => _ = RefreshAsync();

        Loaded += (_, _) =>
        {
            SearchBox.Focus();
            _ = RefreshAsync();
            _refreshTimer.Start();
        };
        Closed += (_, _) => _refreshTimer.Stop();
    }

    public event Action<BrowserTab>? TabSelected;

    private async System.Threading.Tasks.Task RefreshAsync()
    {
        _allTabs = await _launcher.GetTargetsAsync();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var selectedId = (TabList.SelectedItem as BrowserTab)?.Id;
        var query = SearchBox.Text.Trim();

        var filtered = string.IsNullOrEmpty(query)
            ? _allTabs
            : _allTabs.Where(tab =>
                    tab.DisplayTitle.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    tab.Url.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList();

        TabList.ItemsSource = filtered;
        EmptyText.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (selectedId is not null)
        {
            TabList.SelectedItem = filtered.FirstOrDefault(item => item.Id == selectedId);
        }
    }

    private void ChooseSelected()
    {
        if (TabList.SelectedItem is BrowserTab tab)
        {
            TabSelected?.Invoke(tab);
            Close();
        }
    }

    private void SearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        ApplyFilter();
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        _ = RefreshAsync();
    }

    private void TabList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        ChooseSelected();
    }

    private void TabList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ChooseSelected();
            e.Handled = true;
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }
}
