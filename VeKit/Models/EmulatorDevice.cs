using CommunityToolkit.Mvvm.ComponentModel;
using VeKit.Services;

namespace VeKit.Models
{
    public partial class EmulatorDevice : ObservableObject
    {
        public object? DeviceHandle { get; set; }
        public IDeviceController? Controller { get; set; }

        public bool HasDeviceInfo => DeviceHandle is not null;

        [ObservableProperty]
        private string _emulatorName = "";

        [ObservableProperty]
        private string _adbPort = "—";

        [ObservableProperty]
        private string _resolution = "—";

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ActionText))]
        private string _connectionStatus = "未连接";

        [ObservableProperty]
        private DeviceConnectionState _connectionState = DeviceConnectionState.Disconnected;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ActionText))]
        private bool _isConnected;

        [ObservableProperty]
        private bool _isBusy;

        public string ActionText => IsConnected ? "断开" : "连接";
    }
}