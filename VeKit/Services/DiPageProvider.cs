using System;
using System.Windows.Controls;
using VeKit.Pages;

namespace VeKit.Services
{
    public sealed class DiPageProvider : IPageProvider
    {
        private readonly Func<HomePage> _homePageFactory;
        private readonly Func<FishingPage> _fishingPageFactory;
        private readonly Func<SettingsPage> _settingsPageFactory;
        private readonly Func<HelpPage> _helpPageFactory;

        private HomePage? _homePage;
        private FishingPage? _fishingPage;
        private SettingsPage? _settingsPage;
        private HelpPage? _helpPage;

        public DiPageProvider(
            Func<HomePage> homePageFactory,
            Func<FishingPage> fishingPageFactory,
            Func<SettingsPage> settingsPageFactory,
            Func<HelpPage> helpPageFactory)
        {
            _homePageFactory = homePageFactory ?? throw new ArgumentNullException(nameof(homePageFactory));
            _fishingPageFactory = fishingPageFactory ?? throw new ArgumentNullException(nameof(fishingPageFactory));
            _settingsPageFactory = settingsPageFactory ?? throw new ArgumentNullException(nameof(settingsPageFactory));
            _helpPageFactory = helpPageFactory ?? throw new ArgumentNullException(nameof(helpPageFactory));
        }

        public UserControl GetPage(string pageKey) => pageKey switch
        {
            "Home" => _homePage ??= _homePageFactory(),
            "Fishing" => _fishingPage ??= _fishingPageFactory(),
            "Settings" => _settingsPage ??= _settingsPageFactory(),
            "Help" => _helpPage ??= _helpPageFactory(),
            _ => throw new ArgumentOutOfRangeException(nameof(pageKey), pageKey, "未知的导航页面标识。"),
        };
    }
}
