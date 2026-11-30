using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace YaziciCS.UI
{
    public partial class NotificationWindow : Window
    {
        private static readonly List<NotificationWindow> ActiveNotifications = new();

        private readonly string title;
        private readonly string message;
        private readonly string colorHex;
        private DispatcherTimer? dismissTimer;
        private bool isClosing;

        public NotificationWindow(string title, string message, string colorHex)
        {
            InitializeComponent();
            this.title = title ?? "";
            this.message = message ?? "";
            this.colorHex = string.IsNullOrWhiteSpace(colorHex) ? "#3B82F6" : colorHex;
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            TxtTitle.Text = title;
            TxtMessage.Text = message;
            IconText.Text = ChooseIcon(title, colorHex);

            try
            {
                var color = (Color)ColorConverter.ConvertFromString(colorHex);
                MainBorder.BorderBrush = new SolidColorBrush(color) { Opacity = 0.55 };
                AccentStrip.Background = new SolidColorBrush(color);
                IconBadge.Background = new SolidColorBrush(color) { Opacity = 0.20 };
            }
            catch { }

            ActiveNotifications.Add(this);
            RepositionAllNotifications();

            Opacity = 0;
            var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170));
            BeginAnimation(OpacityProperty, fadeIn);

            dismissTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.2) };
            dismissTimer.Tick += (s, args) => FadeOutAndClose();
            dismissTimer.Start();
        }

        private static string ChooseIcon(string t, string hex)
        {
            string lower = t.ToLowerInvariant();
            if (lower.Contains("hata") || lower.Contains("başarısız")) return "❌";
            if (lower.Contains("uyarı")) return "⚠️";
            if (lower.Contains("kopyalandı") || lower.Contains("tamamlandı") || lower.Contains("düzeltildi")) return "✅";
            if (lower.Contains("işleniyor") || lower.Contains("dinleniyor")) return "⏳";
            if (lower.Contains("iyileştirildi")) return "🪄";
            if (hex.Equals("#e74c3c", StringComparison.OrdinalIgnoreCase)) return "❌";
            return "✨";
        }

        private static void RepositionAllNotifications()
        {
            var workArea = SystemParameters.WorkArea;
            double bottomY = workArea.Bottom - 14;

            for (int i = ActiveNotifications.Count - 1; i >= 0; i--)
            {
                var win = ActiveNotifications[i];
                double h = win.Height > 0 ? win.Height : 92;
                double w = win.Width > 0 ? win.Width : 348;

                win.Left = workArea.Right - w - 14;
                win.Top = Math.Max(workArea.Top + 14, bottomY - h);
                bottomY = win.Top - 6;
            }
        }

        private void FadeOutAndClose()
        {
            if (isClosing) return;
            isClosing = true;
            dismissTimer?.Stop();

            var anim = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(180));
            anim.Completed += (a, b) =>
            {
                ActiveNotifications.Remove(this);
                RepositionAllNotifications();
                Close();
            };
            BeginAnimation(OpacityProperty, anim);
        }

        private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            FadeOutAndClose();
        }

        private void Window_MouseEnter(object sender, MouseEventArgs e)
        {
            dismissTimer?.Stop();
        }

        private void Window_MouseLeave(object sender, MouseEventArgs e)
        {
            if (!isClosing && dismissTimer != null)
            {
                dismissTimer.Interval = TimeSpan.FromSeconds(1.8);
                dismissTimer.Start();
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            dismissTimer?.Stop();
            ActiveNotifications.Remove(this);
            RepositionAllNotifications();
            base.OnClosed(e);
        }
    }
}
