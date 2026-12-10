using CommunityToolkit.Mvvm.ComponentModel;

namespace VeKit.Models
{
    public partial class TaskItem : ObservableObject
    {
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";

        public string PipelineEntry { get; set; } = "";

        [ObservableProperty]
        private bool _isSelected;

        [ObservableProperty]
        private TaskExecution _latestExecution = new();
    }
}