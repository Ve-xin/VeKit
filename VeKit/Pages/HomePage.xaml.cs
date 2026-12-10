using System;
using System.Threading.Tasks;
using System.Windows.Controls;
using VeKit.ViewModels;

namespace VeKit.Pages
{
    public partial class HomePage : UserControl
    {
        public HomePageViewModel ViewModel { get; }

        public HomePage(HomePageViewModel viewModel)
        {
            InitializeComponent();
            ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            DataContext = ViewModel;
        }

        public bool IsRunningTasks => ViewModel.IsRunningTasks;

        public Task CleanupAsync(TimeSpan? shutdownTimeout = null) => ViewModel.CleanupAsync(shutdownTimeout);
    }
}
