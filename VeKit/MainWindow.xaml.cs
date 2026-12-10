using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using VeKit.Services;
using VeKit.ViewModels;

using Window = HandyControl.Controls.Window;

namespace VeKit
{
    public partial class MainWindow : Window
    {
        private readonly IPageProvider _pageProvider;
        private readonly ILogger<MainWindow> _logger;
        private bool _closeDeferredQueued;
        private bool _trayInitialized;
        private WindowState _restoreWindowState = WindowState.Normal;

        public MainWindowViewModel ViewModel { get; }

        public MainWindow(
            IPageProvider pageProvider,
            MainWindowViewModel viewModel,
            ILogger<MainWindow> logger)
        {
            _pageProvider = pageProvider ?? throw new ArgumentNullException(nameof(pageProvider));
            ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));

            InitializeComponent();

            DataContext = ViewModel;
            ViewModel.InitializeStartupSettings();
            ViewModel.PropertyChanged += OnViewModelPropertyChanged;
            NavigateToCurrentSelection();

            Loaded += OnWindowLoaded;
            StateChanged += MainWindow_StateChanged;
            Closing += MainWindow_Closing;
            Closed += MainWindow_Closed;
        }

        private void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            var startupNotice = Application.Current is App app
                ? app.ConsumeStartupNotice()
                : null;
            ViewModel.HandleWindowLoaded(startupNotice);
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainWindowViewModel.SelectedNavItem))
                NavigateToCurrentSelection();
        }

        private void NavigateToCurrentSelection()
        {
            if (MainContentHost is null || ViewModel.SelectedNavItem is not NavItem item)
                return;

            var view = _pageProvider.GetPage(item.Tag);
            if (!ReferenceEquals(MainContentHost.Content, view))
                MainContentHost.Content = view;
        }

        private void MainWindow_Closing(object? sender, CancelEventArgs e)
        {
            if (ViewModel.IsShuttingDown) return;

            e.Cancel = true;
            if (_closeDeferredQueued) return;

            _closeDeferredQueued = true;
            _ = Dispatcher.InvokeAsync(async () =>
            {
                _closeDeferredQueued = false;
                await ViewModel.RequestShutdownAsync();
            }, DispatcherPriority.Normal);
        }

        private void MainWindow_StateChanged(object? sender, EventArgs e)
        {
            if (WindowState == WindowState.Minimized)
            {
                if (ViewModel.MinimizeToTray && !ViewModel.IsShuttingDown)
                    HideToTray();
                return;
            }

            _restoreWindowState = WindowState;
        }

        private void HideToTray()
        {
            if (!_trayInitialized)
            {
                TrayIcon.Init();
                _trayInitialized = true;
            }

            ShowInTaskbar = false;
            TrayIcon.Visibility = Visibility.Visible;
            Hide();
            _logger.LogDebug("主窗口已最小化至系统托盘");
        }

        public void RestoreAndActivate() => RestoreFromTray();

        private void RestoreFromTray()
        {
            TrayIcon.Visibility = Visibility.Collapsed;
            ShowInTaskbar = true;

            if (!IsVisible)
                Show();

            if (WindowState == WindowState.Minimized)
            {
                WindowState = _restoreWindowState == WindowState.Minimized
                    ? WindowState.Normal
                    : _restoreWindowState;
            }

            Activate();
            Focus();
        }

        private void TrayIcon_RestoreRequested(object sender, RoutedEventArgs e)
            => RestoreFromTray();

        private void TrayMenuShow_Click(object sender, RoutedEventArgs e)
            => RestoreFromTray();

        private void TrayMenuExit_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel.IsRunningTasks)
                RestoreFromTray();

            Close();
        }

        private void MainWindow_Closed(object? sender, EventArgs e)
        {
            ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            ViewModel.Cleanup();
            Loaded -= OnWindowLoaded;
            StateChanged -= MainWindow_StateChanged;
            Closing -= MainWindow_Closing;
            Closed -= MainWindow_Closed;
            TrayIcon.Visibility = Visibility.Collapsed;
            TrayIcon.Dispose();
        }
    }
}
