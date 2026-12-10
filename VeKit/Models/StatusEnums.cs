namespace VeKit.Models
{
    public enum DeviceConnectionState
    {
        Disconnected,
        Connecting,
        Connected,
        Timeout,
        Failed,
    }

    public enum TaskRunStatus
    {
        Idle,
        Running,
        Completed,
        PartialCompleted,
        Failed,
        Canceled,
    }

    public enum LogLevel
    {
        Info,
        Success,
        Warning,
        Error,
    }
}
