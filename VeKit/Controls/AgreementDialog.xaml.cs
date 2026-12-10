using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace VeKit.Controls
{
    public partial class AgreementDialog : Window
    {
        public const string RequiredConfirmText =
            "我已完整阅读理解本协议，并自愿接受本协议的全部约束";

        public bool Accepted { get; private set; }

        public AgreementDialog()
        {
            InitializeComponent();

            AgreementMetaText.Text =
                $"版本 v{AgreementContent.CurrentVersion} · 更新日期 {AgreementContent.UpdatedDate} · 开发者 {AgreementContent.DeveloperName}";
            RequiredTextBlock.Text = RequiredConfirmText;
            RenderRichText(AgreementText, AgreementContent.Text);
            UpdateHint(string.Empty);

            Loaded += (_, _) =>
            {
                BeginAnimation(OpacityProperty,
                    new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200))
                    {
                        EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                    });
                InputBox.Focus();
            };
        }

        private static void RenderRichText(TextBlock target, string source)
        {
            target.Inlines.Clear();

            var normalized = source.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd();
            var lines = normalized.Split('\n');

            bool lastWasEmpty = true;

            foreach (var raw in lines)
            {
                var line = raw.TrimEnd();

                if (string.IsNullOrWhiteSpace(line))
                {
                    if (!lastWasEmpty)
                        target.Inlines.Add(new LineBreak());
                    lastWasEmpty = true;
                    continue;
                }

                lastWasEmpty = false;

                if (line.StartsWith("## ", StringComparison.Ordinal))
                {
                    if (target.Inlines.Count > 0)
                        target.Inlines.Add(new LineBreak());

                    var heading = new Bold(new Run(line[3..].Trim())) { FontSize = 14 };
                    heading.SetResourceReference(TextElement.ForegroundProperty, "VeKit.TextPrimary");
                    target.Inlines.Add(heading);
                    target.Inlines.Add(new LineBreak());
                    continue;
                }

                ParseInline(target, line);
                target.Inlines.Add(new LineBreak());
            }
        }

        private static void ParseInline(TextBlock target, string line)
        {
            int i = 0;
            while (i < line.Length)
            {
                int nextBold = line.IndexOf("**", i, StringComparison.Ordinal);
                int nextUnder = line.IndexOf("__", i, StringComparison.Ordinal);

                int next = -1;
                bool isBold = true;

                if (nextBold >= 0 && (nextUnder < 0 || nextBold < nextUnder))
                {
                    next = nextBold;
                    isBold = true;
                }
                else if (nextUnder >= 0)
                {
                    next = nextUnder;
                    isBold = false;
                }

                if (next < 0)
                {
                    if (i < line.Length)
                        target.Inlines.Add(new Run(line[i..]));
                    return;
                }

                if (next > i)
                    target.Inlines.Add(new Run(line[i..next]));

                var marker = isBold ? "**" : "__";
                var end = line.IndexOf(marker, next + marker.Length, StringComparison.Ordinal);

                if (end < 0)
                {
                    target.Inlines.Add(new Run(line[next..]));
                    return;
                }

                var inner = line[(next + marker.Length)..end];

                if (isBold)
                {
                    var bold = new Bold(new Run(inner));
                    bold.SetResourceReference(TextElement.ForegroundProperty, "VeKit.TextPrimary");
                    target.Inlines.Add(bold);
                }
                else
                {
                    target.Inlines.Add(new Underline(new Run(inner)));
                }

                i = end + marker.Length;
            }
        }

        private void InputBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateHint(InputBox.Text);
        }

        private void UpdateHint(string input)
        {
            var trimmed = input.Trim();

            if (string.IsNullOrEmpty(trimmed))
            {
                HintIcon.Text = "ⓘ";
                HintIcon.SetResourceReference(TextBlock.ForegroundProperty, "VeKit.TextHint");
                HintText.Text = "请输入上方文字以启用「同意并继续」";
                HintText.SetResourceReference(TextBlock.ForegroundProperty, "VeKit.TextHint");
                BtnAgree.IsEnabled = false;
                return;
            }

            if (string.Equals(trimmed, RequiredConfirmText, StringComparison.Ordinal))
            {
                HintIcon.Text = "✓";
                HintIcon.SetResourceReference(TextBlock.ForegroundProperty, "VeKit.Success");
                HintText.Text = "输入正确，可以继续";
                HintText.SetResourceReference(TextBlock.ForegroundProperty, "VeKit.Success");
                BtnAgree.IsEnabled = true;
                return;
            }

            HintIcon.Text = "✗";
            HintIcon.SetResourceReference(TextBlock.ForegroundProperty, "VeKit.Danger");
            HintText.Text = "内容不匹配，请逐字输入（区分标点）";
            HintText.SetResourceReference(TextBlock.ForegroundProperty, "VeKit.Danger");
            BtnAgree.IsEnabled = false;
        }

        private void BtnAgree_Click(object sender, RoutedEventArgs e)
        {
            if (!string.Equals(InputBox.Text.Trim(), RequiredConfirmText, StringComparison.Ordinal))
                return;

            Accepted = true;
            DialogResult = true;
        }

        private void BtnDecline_Click(object sender, RoutedEventArgs e)
        {
            var confirm = AppDialog.Confirm(
                "拒绝本协议将退出 VeKit，确定要退出吗？",
                "退出确认",
                okText: "退出",
                cancelText: "返回");

            if (!confirm) return;

            Accepted = false;
            DialogResult = false;
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                DragMove();
        }
    }
}