using System;
using System.Windows.Controls;
using VeKit.ViewModels;

namespace VeKit.Pages
{
    public partial class HelpPage : UserControl
    {
        public HelpPageViewModel ViewModel { get; }

        public HelpPage(HelpPageViewModel viewModel)
        {
            InitializeComponent();
            ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            DataContext = ViewModel;
        }
    }
}
