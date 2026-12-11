using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CrdlGui.Services;
using CrdlGui.ViewModels;
using Microsoft.Win32;

namespace CrdlGui;

/// <summary>
/// Window shell. All behaviour lives in the view model; this file only bridges
/// the things XAML cannot express (dialog pickers, the password box, which does
/// not support binding for security reasons, and console scroll preservation).
/// </summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private bool _logFollowTail = true;
    private double _logVerticalOffset;
    private bool _restoringLogScroll;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = new MainViewModel();
        DataContext = _viewModel;

        // PasswordBox deliberately exposes no bindable Password property, so the
        // saved cookie has to be pushed in imperatively once the window loads.
        Loaded += (_, _) =>
        {
            if (!string.IsNullOrEmpty(_viewModel.CookieInput))
                CookieBox.Password = _viewModel.CookieInput;
        };

        Closing += (_, _) => _viewModel.Shutdown();
    }

    private void OnLogScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_restoringLogScroll) return;
        // Track user-initiated scrolls only (extent unchanged).
        if (Math.Abs(e.ExtentHeightChange) < 0.5 && Math.Abs(e.ViewportHeightChange) < 0.5)
        {
            _logVerticalOffset = e.VerticalOffset;
            _logFollowTail = e.ExtentHeight <= e.ViewportHeight + 1
                || e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - 16;
        }
    }

    private void OnLogTextChanged(object sender, TextChangedEventArgs e)
    {
        _restoringLogScroll = true;
        try
        {
            if (_logFollowTail)
                LogBox.ScrollToEnd();
            else
                LogBox.ScrollToVerticalOffset(_logVerticalOffset);
        }
        finally
        {
            _restoringLogScroll = false;
        }
    }

    private void OnCookieChanged(object sender, RoutedEventArgs e)
    {
        _viewModel.CookieInput = CookieBox.Password;
    }

    private void OnBrowseWvd(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsBusy) return;
        var dialog = new OpenFileDialog
        {
            Title = Loc.Instance["Dialog.BrowseWvdTitle"],
            Filter = Loc.Instance["Dialog.BrowseWvdFilter"]
        };
        if (dialog.ShowDialog(this) == true)
            _viewModel.WvdPath = dialog.FileName;
    }

    private void OnBrowseOutput(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsBusy) return;
        var dialog = new OpenFolderDialog { Title = Loc.Instance["Dialog.BrowseOutputTitle"] };
        if (dialog.ShowDialog(this) == true)
            _viewModel.OutputDirectory = dialog.FolderName;
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (_viewModel.SearchCommand.CanExecute(null))
            _viewModel.SearchCommand.Execute(null);
    }
}
