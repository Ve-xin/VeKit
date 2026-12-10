using System.ComponentModel;

namespace VeKit.Services
{
    public interface IAppStatusStore : INotifyPropertyChanged
    {
        AdbLevel AdbLevel { get; }
        string AdbServiceText { get; set; }
        int ConnectedDeviceCount { get; set; }
        string ConnectedDeviceText { get; }
        string TaskStatusText { get; set; }

        void SetAdbStatus(AdbLevel level, string text);
    }
}
