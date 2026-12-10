using System;
using System.Windows;
using HandyControl.Themes;
using Microsoft.Win32;

namespace VeKit.Services
{
    public enum ThemeMode { System, Light, Dark }

    public sealed class ThemeService : IThemeService
    {
        private const string LightUri = "Themes/Colors.Light.xaml";
        private const string DarkUri = "Themes/Colors.Dark.xaml";

        private readonly object _subscriptionLock = new();
        private ThemeMode _current = ThemeMode.System;
        private bool _subscribed;

        public ThemeMode Current => _current;

        public void Apply(ThemeMode mode)
        {
            _current = mode;

            var isLight = mode switch
            {
                ThemeMode.Light => true,
                ThemeMode.Dark => false,
                _ => IsSystemLightTheme(),
            };

            ApplyThemeResources(isLight);

            if (mode == ThemeMode.System)
                SubscribeSystemTheme();
            else
                UnsubscribeSystemTheme();
        }

        public ThemeMode Parse(string? theme) => theme switch
        {
            "Light" => ThemeMode.Light,
            "Dark" => ThemeMode.Dark,
            _ => ThemeMode.System,
        };

        public string ToConfigString(ThemeMode mode) => mode switch
        {
            ThemeMode.Light => "Light",
            ThemeMode.Dark => "Dark",
            _ => "System",
        };

        public void Dispose() => UnsubscribeSystemTheme();

        private void ApplyThemeResources(bool isLight)
        {
            SwapColorDictionary(isLight ? LightUri : DarkUri);

            ThemeManager.Current.UsingWindowsAppTheme = false;
            ThemeManager.Current.ApplicationTheme =
                isLight ? ApplicationTheme.Light : ApplicationTheme.Dark;
        }

        private static void SwapColorDictionary(string relativeUri)
        {
            var app = Application.Current;
            if (app is null) return;

            var dicts = app.Resources.MergedDictionaries;
            var uri = new Uri(relativeUri, UriKind.Relative);
            var newDict = new ResourceDictionary { Source = uri };

            for (int i = 0; i < dicts.Count; i++)
            {
                var src = dicts[i].Source?.OriginalString ?? "";
                if (src.Contains("Colors.Light.xaml", StringComparison.OrdinalIgnoreCase) ||
                    src.Contains("Colors.Dark.xaml", StringComparison.OrdinalIgnoreCase))
                {
                    dicts[i] = newDict;
                    return;
                }
            }

            dicts.Add(newDict);
        }

        private static bool IsSystemLightTheme()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                var value = key?.GetValue("AppsUseLightTheme");
                return value is int i ? i != 0 : true;
            }
            catch
            {
                return true;
            }
        }

        private void SubscribeSystemTheme()
        {
            lock (_subscriptionLock)
            {
                if (_subscribed) return;
                SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
                _subscribed = true;
            }
        }

        private void UnsubscribeSystemTheme()
        {
            lock (_subscriptionLock)
            {
                if (!_subscribed) return;
                SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
                _subscribed = false;
            }
        }

        private void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category != UserPreferenceCategory.General) return;
            if (_current != ThemeMode.System) return;

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                return;

            dispatcher.BeginInvoke(() =>
            {
                if (_current != ThemeMode.System) return;

                ApplyThemeResources(IsSystemLightTheme());
            });
        }
    }
}
