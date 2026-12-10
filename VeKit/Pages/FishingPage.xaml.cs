using System;
using System.Windows.Controls;
using VeKit.ViewModels;

namespace VeKit.Pages
{
    public partial class FishingPage : UserControl
    {
        public FishingPageViewModel ViewModel { get; }

        public FishingPage(FishingPageViewModel viewModel)
        {
            InitializeComponent();
            ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            DataContext = ViewModel;
        }
    }
}
