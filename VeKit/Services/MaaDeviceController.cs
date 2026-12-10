using System;
using MaaFramework.Binding;

namespace VeKit.Services
{
    internal sealed class MaaDeviceController : IDeviceController
    {
        public MaaAdbController NativeController { get; }

        public bool IsConnected => NativeController.IsConnected;

        public MaaDeviceController(MaaAdbController nativeController)
        {
            NativeController = nativeController ?? throw new ArgumentNullException(nameof(nativeController));
        }

        public void Dispose() => NativeController.Dispose();
    }
}
