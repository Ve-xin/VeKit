using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace VeKit.Controls
{
    public enum AppDialogType { Info, Success, Warning, Error, Question }

    public partial class AppDialog : Window
    {
        private const string IconInfo =
            "M13,9h-2V7h2v2zM13,17h-2V11h2v6zM12,2C6.48,2 2,6.48 2,12s4.48,10 10,10 10,-4.48 10,-10S17.52,2 12,2z";
        private const string IconSuccess =
            "M12,2C6.48,2 2,6.48 2,12s4.48,10 10,10 10,-4.48 10,-10S17.52,2 12,2zM10,17l-5,-5 1.41,-1.41L10,14.17l7.59,-7.59L19,8l-9,9z";
        private const string IconWarning =
            "M1,21h22L12,2 1,21zM13,18h-2v-2h2v2zM13,14h-2v-4h2v4z";
        private const string IconError =
            "M12,2C6.47,2 2,6.47 2,12s4.47,10 10,10 10,-4.47 10,-10S17.53,2 12,2zM17,15.59L15.59,17 12,13.41 8.41,17 7,15.59 10.59,12 7,8.41 8.41,7 12,10.59 15.59,7 17,8.41 13.41,12 17,15.59z";
        private const string IconQuestion =
            "M11,18h2v-2h-2v2zM12,2C6.48,2 2,6.48 2,12s4.48,10 10,10 10,-4.48 10,-10S17.52,2 12,2zM12,20c-4.41,0 -8,-3.59 -8,-8s3.59,-8 8,-8 8,3.59 8,8 -3.59,8 -8,8zM12,6c-2.21,0 -4,1.79 -4,4h2c0,-1.1 0.9,-2 2,-2s2,0.9 2,2c0,2 -3,1.75 -3,5h2c0,-2.25 3,-2.5 3,-5 0,-2.21 -1.79,-4 -4,-4z";

        private static readonly Geometry IconInfoGeometry = FreezeGeometry(IconInfo);
        private static readonly Geometry IconSuccessGeometry = FreezeGeometry(IconSuccess);
        private static readonly Geometry IconWarningGeometry = FreezeGeometry(IconWarning);
        private static readonly Geometry IconErrorGeometry = FreezeGeometry(IconError);
        private static readonly Geometry IconQuestionGeometry = FreezeGeometry(IconQuestion);

        public AppDialog()
        {
            InitializeComponent();
            Loaded += OnLoaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                });
        }

        private void Configure(string title, string message, AppDialogType type, bool showCancel,
                               string okText = "确定", string cancelText = "取消")
        {
            TitleText.Text = title;
            MessageText.Text = message;
            BtnOk.Content = okText;
            BtnCancel.Content = cancelText;
            BtnCancel.Visibility = showCancel ? Visibility.Visible : Visibility.Collapsed;

            var (bubbleKey, fillKey, iconKey, fallbackGeometry) = type switch
            {
                AppDialogType.Success => ("VeKit.SuccessSoft", "VeKit.Success", "VeKit.Icon.Success", IconSuccessGeometry),
                AppDialogType.Warning => ("VeKit.WarningSoft", "VeKit.Warning", "VeKit.Icon.Warning", IconWarningGeometry),
                AppDialogType.Error => ("VeKit.DangerSoft", "VeKit.Danger", "VeKit.Icon.Error", IconErrorGeometry),
                AppDialogType.Question => ("VeKit.PrimarySoft", "VeKit.Primary", "VeKit.Icon.Question", IconQuestionGeometry),
                _ => ("VeKit.PrimarySoft", "VeKit.Primary", "VeKit.Icon.Info", IconInfoGeometry),
            };

            IconBubble.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, bubbleKey);
            IconPath.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, fillKey);
            IconPath.Data = TryFindResource(iconKey) as Geometry ?? fallbackGeometry;
        }

        private static Geometry FreezeGeometry(string pathData)
        {
            var geometry = Geometry.Parse(pathData);
            if (geometry.CanFreeze)
                geometry.Freeze();
            return geometry;
        }

        private void BtnOk_Click(object sender, RoutedEventArgs e) => SafeClose(true);
        private void BtnCancel_Click(object sender, RoutedEventArgs e) => SafeClose(false);

        private void SafeClose(bool result)
        {
            try { DialogResult = result; }
            catch (InvalidOperationException) { Close(); }
        }

        private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                DragMove();
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Escape && BtnCancel.Visibility != Visibility.Visible)
            {
                SafeClose(false);
                e.Handled = true;
            }
            base.OnPreviewKeyDown(e);
        }

        public static void ShowInfo(string message, string title = "提示", string okText = "确定")
            => Show(message, title, AppDialogType.Info, false, okText);

        public static void ShowSuccess(string message, string title = "成功", string okText = "确定")
            => Show(message, title, AppDialogType.Success, false, okText);

        public static void ShowWarning(string message, string title = "警告", string okText = "知道了")
            => Show(message, title, AppDialogType.Warning, false, okText);

        public static void ShowError(string message, string title = "错误", string okText = "知道了")
            => Show(message, title, AppDialogType.Error, false, okText);

        public static bool Confirm(string message, string title = "确认",
                                   string okText = "确定", string cancelText = "取消")
        {
            var dlg = new AppDialog();
            dlg.Configure(title, message, AppDialogType.Question, true, okText, cancelText);
            ApplyOwner(dlg);
            return dlg.ShowDialog() == true;
        }

        private static void Show(string message, string title, AppDialogType type, bool showCancel, string okText)
        {
            var dlg = new AppDialog();
            dlg.Configure(title, message, type, showCancel, okText);
            ApplyOwner(dlg);
            dlg.ShowDialog();
        }

        private static void ApplyOwner(Window dlg)
        {
            var owner = Application.Current?.MainWindow;
            if (owner is not null && !ReferenceEquals(owner, dlg) && owner.IsVisible)
            {
                dlg.Owner = owner;
            }
            else
            {
                dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
        }
    }
}