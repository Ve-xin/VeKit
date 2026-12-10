using System.Windows;
using VeKit.Controls;

namespace VeKit.Services
{
    public sealed class WpfDialogService : IDialogService
    {
        public void ShowInfo(string message, string title = "提示", string okText = "确定")
            => AppDialog.ShowInfo(message, title, okText);

        public void ShowSuccess(string message, string title = "成功", string okText = "确定")
            => AppDialog.ShowSuccess(message, title, okText);

        public void ShowWarning(string message, string title = "警告", string okText = "知道了")
            => AppDialog.ShowWarning(message, title, okText);

        public void ShowError(string message, string title = "错误", string okText = "知道了")
            => AppDialog.ShowError(message, title, okText);

        public bool Confirm(string message, string title = "确认", string okText = "确定", string cancelText = "取消")
            => AppDialog.Confirm(message, title, okText, cancelText);

        public bool ShowAgreementDialog()
        {
            var dlg = new AgreementDialog();
            var owner = Application.Current?.MainWindow;
            if (owner is not null && !ReferenceEquals(owner, dlg) && owner.IsVisible)
            {
                dlg.Owner = owner;
            }
            else
            {
                dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            return dlg.ShowDialog() == true && dlg.Accepted;
        }
    }
}
