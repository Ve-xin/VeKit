using System;

namespace VeKit.Services
{
    public interface IThemeService : IDisposable
    {
        ThemeMode Current { get; }

        void Apply(ThemeMode mode);
        ThemeMode Parse(string? theme);
        string ToConfigString(ThemeMode mode);
    }
}
