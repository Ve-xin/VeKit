using CommunityToolkit.Mvvm.ComponentModel;

namespace VeKit.Models
{
    public sealed class TaskExecution : ObservableObject
    {
        private TaskRunStatus _status = TaskRunStatus.Idle;
        private double _progress;
        private string _progressText = "0%";
        private string _elapsedText = "—";

        public Guid ExecutionId { get; }
        public Guid BatchExecutionId { get; }

        public TaskExecution() : this(Guid.Empty, Guid.Empty)
        {
        }

        public TaskExecution(Guid executionId, Guid batchExecutionId)
        {
            ExecutionId = executionId;
            BatchExecutionId = batchExecutionId;
        }

        public TaskRunStatus Status
        {
            get => _status;
            private set
            {
                if (SetProperty(ref _status, value))
                    OnPropertyChanged(nameof(StatusText));
            }
        }

        public string StatusText => Status switch
        {
            TaskRunStatus.Running => AppConstants.TaskRunning,
            TaskRunStatus.Completed => AppConstants.TaskDone,
            TaskRunStatus.Failed => AppConstants.TaskFailed,
            TaskRunStatus.Canceled => AppConstants.TaskCanceled,
            _ => AppConstants.TaskIdle,
        };

        public double Progress
        {
            get => _progress;
            private set => SetProperty(ref _progress, value);
        }

        public string ProgressText
        {
            get => _progressText;
            private set => SetProperty(ref _progressText, value);
        }

        public string ElapsedText
        {
            get => _elapsedText;
            private set => SetProperty(ref _elapsedText, value);
        }

        public bool TrySetStatus(TaskRunStatus status)
        {
            if (IsTerminal)
                return false;

            Status = status;
            return true;
        }

        public bool TrySetProgress(int progress)
        {
            var clamped = Math.Clamp(progress, 0, 100);
            if (Status != TaskRunStatus.Running || clamped <= Progress)
                return false;

            Progress = clamped;
            ProgressText = $"{Progress:0}%";
            return true;
        }

        public void SetProgressText(string text)
        {
            if (!IsTerminal)
                ProgressText = text;
        }

        public void SetElapsedText(string text)
        {
            if (!IsTerminal)
                ElapsedText = text;
        }

        private bool IsTerminal => Status is TaskRunStatus.Completed or TaskRunStatus.Failed or TaskRunStatus.Canceled;
    }
}
