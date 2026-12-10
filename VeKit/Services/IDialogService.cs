namespace VeKit.Services
{
    public interface IDialogService
    {
        void ShowInfo(string message, string title = "提示", string okText = "确定");
        void ShowSuccess(string message, string title = "成功", string okText = "确定");
        void ShowWarning(string message, string title = "警告", string okText = "知道了");
        void ShowError(string message, string title = "错误", string okText = "知道了");
        bool Confirm(string message, string title = "确认", string okText = "确定", string cancelText = "取消");
        bool ShowAgreementDialog();
    }
}
