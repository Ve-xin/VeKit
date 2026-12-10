using System;
using System.Windows;
using System.Windows.Threading;

namespace VeKit.Services
{
    public sealed class WpfDispatcherService : IDispatcherService
    {
        public bool CheckAccess()
        {
            var dispatcher = Application.Current?.Dispatcher;
            return dispatcher is null || dispatcher.CheckAccess();
        }

        public void Invoke(Action action)
        {
            if (action is null) throw new ArgumentNullException(nameof(action));

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.CheckAccess())
            {
                action();
                return;
            }

            if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                return;

            dispatcher.Invoke(action);
        }

        public void BeginInvoke(Action action)
        {
            if (action is null) throw new ArgumentNullException(nameof(action));

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.CheckAccess())
            {
                action();
                return;
            }

            if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                return;

            dispatcher.BeginInvoke(DispatcherPriority.Normal, action);
        }
    }
}
