using System;

namespace VeKit.Services
{
    public interface IDispatcherService
    {
        bool CheckAccess();
        void Invoke(Action action);
        void BeginInvoke(Action action);
    }
}
