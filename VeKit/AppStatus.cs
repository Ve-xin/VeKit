using System.ComponentModel;
using System.Runtime.CompilerServices;
using VeKit.Services;

namespace VeKit
{
    public enum AdbLevel { Ok, Warn, Error, Idle }

    public sealed class AppStatus : IAppStatusStore
    {
        private AdbLevel _adbLevel = AdbLevel.Idle;
        public AdbLevel AdbLevel
        {
            get => _adbLevel;
            private set => Set(ref _adbLevel, value);
        }

        private string _adbServiceText = "ADB 服务：未检测";
        public string AdbServiceText
        {
            get => _adbServiceText;
            set => Set(ref _adbServiceText, value);
        }

        private int _connectedDeviceCount;
        public int ConnectedDeviceCount
        {
            get => _connectedDeviceCount;
            set
            {
                if (Set(ref _connectedDeviceCount, value))
                    OnPropertyChanged(nameof(ConnectedDeviceText));
            }
        }

        public string ConnectedDeviceText => $"已连接设备：{_connectedDeviceCount} 台";

        private string _taskStatusText = "任务状态：就绪";
        public string TaskStatusText
        {
            get => _taskStatusText;
            set => Set(ref _taskStatusText, value);
        }

        public void SetAdbStatus(AdbLevel level, string text)
        {
            AdbLevel = level;
            AdbServiceText = text;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (Equals(field, value)) return false;
            field = value;
            OnPropertyChanged(name);
            return true;
        }

        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
