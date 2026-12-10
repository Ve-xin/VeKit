namespace VeKit.Models
{
    public sealed class UserSettings
    {
        public string Theme { get; set; } = "System";

        public bool MinimizeToTray { get; set; }

        public bool ShowDebugLogs { get; set; }

        public bool AgreementAccepted { get; set; }

        public string? AcceptedAgreementVersion { get; set; }

        public static UserSettings CreateDefault() => new();
    }
}
