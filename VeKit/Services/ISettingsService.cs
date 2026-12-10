using System;
using VeKit.Models;

namespace VeKit.Services
{
    public interface ISettingsService
    {
        event Action<UserSettings>? SettingsChanged;

        UserSettings? Load();
        void Save(UserSettings settings);
        void NotifySettingsChanged(UserSettings settings);
        bool HasAcceptedAgreement();
        void MarkAgreementAccepted();
    }
}
