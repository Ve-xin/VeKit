using System;
using System.Windows.Controls;
using VeKit.ViewModels;

namespace VeKit.Pages
{
    public partial class SettingsPage : UserControl
    {
        public SettingsPageViewModel ViewModel { get; }

        public SettingsPage(SettingsPageViewModel viewModel)
        {
            InitializeComponent();
            ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            DataContext = ViewModel;
        }
    }
}
