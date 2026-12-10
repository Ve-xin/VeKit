using System;

namespace VeKit.Services
{
    public interface IDeviceController : IDisposable
    {
        bool IsConnected { get; }
    }
}
