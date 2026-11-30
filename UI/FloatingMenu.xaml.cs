using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using YaziciCS.Managers;

namespace YaziciCS.UI
{
    public partial class FloatingMenu : Window, INotifyPropertyChanged
    {
        private readonly DispatcherTimer hideTimer;
        private readonly object boundsLock = new();
        private bool cachedVisible;
        private int cachedLeftPx;
        private int cachedTopPx;
        private int cachedRightPx;
        private int cachedBottomPx;
        private bool isHiding;

        private SolidColorBrush themeColor = new SolidColorBrush(Colors.RoyalBlue);
        public SolidColorBrush ThemeColor
        {
            get => themeColor;
            set
            {
                themeColor = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ThemeColor)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>
        /// Arka plan fare kancası thread'inden kilitlenmeden/Dispatcher.Invoke olmadan okunabilen görünürlük durumu.
        /// </summary>
        public bool IsMenuVisible
        {
            get
            {
                lock (boundsLock) return cachedVisible;
            }
        }

        /// <summary>
        /// Verilen fiziksel ekran piksel koordinatının menü sınırları içinde olup olmadığını
        /// Dispatcher.Invoke gerektirmeden (deadlock riski olmadan) döndürür.
        /// </summary>
        public bool IsPointInside(int physX, int physY)
        {
            lock (boundsLock)
            {
                if (!cachedVisible) return false;
                return physX >= cachedLeftPx && physX <= cachedRightPx &&
                       physY >= cachedTopPx && physY <= cachedBottomPx;
            }
        }

        public FloatingMenu()
        {
            InitializeComponent();
            DataContext = this;

            hideTimer = new DispatcherTimer();
            hideTimer.Tick += (s, e) => HideMenu();
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            UpdateTheme();
        }

        private void Window_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
        {
            // Fare menü üzerindeyken otomatik kapanma sayacını duraklat
            hideTimer.Stop();
        }

        private void Window_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (IsVisible && !isHiding)
            {
                int durationSec = Math.Max(2, SettingsManager.Current.FloatingMenuDuration);
                hideTimer.Interval = TimeSpan.FromSeconds(durationSec);
                hideTimer.Start();
            }
        }

        public void UpdateTheme()
        {
            try
            {
                var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(SettingsManager.Current.ColorTheme);
                ThemeColor = new SolidColorBrush(color);
            }
            catch
            {
                ThemeColor = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x3d, 0x5a, 0xfe));
            }
        }

        public void ShowAt(double physX, double physY) => ShowAt(physX, physY, physY);

        /// <summary>
        /// Yüzen menüyü ekran ölçeklemesine (DPI Scaling) ve seçimin tüm dikey alanına göre konumlandırır.
        /// physCenterX: İmlecin / seçimin yatay fiziksel piksel merkezi
        /// physTopY: Seçimin fiziksel piksel TEPE noktası (çok satırlı seçimlerde en üst satır)
        /// physBottomY: Seçimin fiziksel piksel ALT noktası (çok satırlı seçimlerde en alt satır)
        /// </summary>
        public void ShowAt(double physCenterX, double physTopY, double physBottomY)
        {
            isHiding = false;
            UpdateTheme();

            // Windows ekran ölçekleme faktörünü (100%, 125%, 150%, 200%) al
            var dpi = VisualTreeHelper.GetDpi(this);
            double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

            // Fiziksel piksel koordinatlarını WPF DIP (Device Independent Pixels) birimine dönüştür
            double dipCenterX = physCenterX / scaleX;
            double dipTopY = physTopY / scaleY;
            double dipBottomY = physBottomY / scaleY;

            // Çalışma alanı: seçimin bulunduğu EKRANIN çalışma alanı (fiziksel -> DIP)
            Rect workArea = GetWorkAreaForPoint(physCenterX, physTopY, scaleX, scaleY);

            double menuWidth = ActualWidth > 0 ? ActualWidth : (Width > 0 ? Width : 180);
            double menuHeight = ActualHeight > 0 ? ActualHeight : (Height > 0 ? Height : 48);

            // Yatay ortalama ve çalışma alanı sınırları
            double targetLeft = dipCenterX - (menuWidth / 2);
            if (targetLeft < workArea.Left + 15) targetLeft = workArea.Left + 15;
            if (targetLeft + menuWidth > workArea.Right - 15) targetLeft = workArea.Right - menuWidth - 15;
            Left = targetLeft;

            // Dikey konumlandırma:
            // 1. Tercihen seçimin TEPE noktasından 35 DIP yukarıda aç.
            // 2. Ekranın en üstünde yer yoksa seçimin EN ALT noktasından 35 DIP aşağıda aç.
            const double safeOffset = 35;
            double targetTop = dipTopY - menuHeight - safeOffset;

            if (targetTop < workArea.Top + 10)
            {
                targetTop = dipBottomY + safeOffset;
                if (targetTop + menuHeight > workArea.Bottom - 10)
                {
                    targetTop = Math.Max(workArea.Top + 10, workArea.Bottom - menuHeight - 15);
                }
            }
            Top = targetTop;

            int durationSec = Math.Max(1, SettingsManager.Current.FloatingMenuDuration);
            hideTimer.Stop();
            hideTimer.Interval = TimeSpan.FromSeconds(durationSec);
            hideTimer.Start();

            BeginAnimation(OpacityProperty, null);

            if (!IsVisible)
            {
                Show();
            }

            Opacity = 1;

            if (menuContent != null)
            {
                menuContent.BeginAnimation(UIElement.OpacityProperty, null);
                menuContent.Opacity = 0;
                var contentAnim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150))
                {
                    FillBehavior = FillBehavior.HoldEnd
                };
                menuContent.BeginAnimation(UIElement.OpacityProperty, contentAnim);
            }

            Topmost = true;
            UpdateCachedPhysicalBounds(scaleX, scaleY, menuWidth, menuHeight);
        }

        private void UpdateCachedPhysicalBounds(double scaleX, double scaleY, double fallbackWidth, double fallbackHeight)
        {
            try
            {
                double w = ActualWidth > 0 ? ActualWidth : fallbackWidth;
                double h = ActualHeight > 0 ? ActualHeight : fallbackHeight;

                Point topLeftPx;
                Point bottomRightPx;

                if (PresentationSource.FromVisual(this) != null)
                {
                    topLeftPx = PointToScreen(new Point(0, 0));
                    bottomRightPx = PointToScreen(new Point(w, h));
                }
                else
                {
                    topLeftPx = new Point(Left * scaleX, Top * scaleY);
                    bottomRightPx = new Point((Left + w) * scaleX, (Top + h) * scaleY);
                }

                lock (boundsLock)
                {
                    cachedVisible = true;
                    cachedLeftPx = (int)Math.Floor(topLeftPx.X);
                    cachedTopPx = (int)Math.Floor(topLeftPx.Y);
                    cachedRightPx = (int)Math.Ceiling(bottomRightPx.X);
                    cachedBottomPx = (int)Math.Ceiling(bottomRightPx.Y);
                }
            }
            catch
            {
                lock (boundsLock)
                {
                    cachedVisible = true;
                    cachedLeftPx = (int)Math.Floor(Left * scaleX);
                    cachedTopPx = (int)Math.Floor(Top * scaleY);
                    cachedRightPx = (int)Math.Ceiling((Left + fallbackWidth) * scaleX);
                    cachedBottomPx = (int)Math.Ceiling((Top + fallbackHeight) * scaleY);
                }
            }
        }

        /// <summary>
        /// Verilen fiziksel noktanın bulunduğu ekranın çalışma alanını (DIP) döndürür.
        /// Hiçbir ekranla eşleşmezse ana ekranın çalışma alanına düşer.
        /// </summary>
        private static Rect GetWorkAreaForPoint(double physX, double physY, double scaleX, double scaleY)
        {
            try
            {
                var screens = Screen.AllScreens;
                if (screens.Length > 0)
                {
                    // DPI-aware WPF uygulamasında Screen.WorkingArea fiziksel piksel cinsindedir.
                    foreach (var screen in screens)
                    {
                        var bounds = screen.Bounds;
                        if (physX >= bounds.Left && physX < bounds.Right &&
                            physY >= bounds.Top && physY < bounds.Bottom)
                        {
                            var wa = screen.WorkingArea;
                            return new Rect(
                                wa.Left / scaleX,
                                wa.Top / scaleY,
                                wa.Width / scaleX,
                                wa.Height / scaleY);
                        }
                    }
                }
            }
            catch { }

            return SystemParameters.WorkArea;
        }

        public void HideMenu(bool actionExecuted = false)
        {
            hideTimer.Stop();

            lock (boundsLock)
            {
                cachedVisible = false;
            }

            if (!actionExecuted)
            {
                SelectionManager.OnMenuDismissed();
            }

            if (!IsVisible)
            {
                isHiding = false;
                return;
            }

            isHiding = true;

            if (menuContent != null)
            {
                menuContent.BeginAnimation(UIElement.OpacityProperty, null);
                var anim = new DoubleAnimation(menuContent.Opacity, 0, TimeSpan.FromMilliseconds(100))
                {
                    FillBehavior = FillBehavior.HoldEnd
                };
                anim.Completed += (s, e) =>
                {
                    // Bu arada ShowAt() çağrıldıysa yeni açılan menüyü sakın gizleme!
                    if (!isHiding) return;
                    isHiding = false;
                    menuContent.BeginAnimation(UIElement.OpacityProperty, null);
                    menuContent.Opacity = 1;
                    Hide();
                };
                menuContent.BeginAnimation(UIElement.OpacityProperty, anim);
            }
            else
            {
                isHiding = false;
                Hide();
            }
        }

        private async void BtnImprove_Click(object sender, RoutedEventArgs e)
        {
            string? source = SelectionManager.GetSelectedText();
            SelectionManager.NotifyActionExecuted();
            HideMenu(actionExecuted: true);
            await ActionHandler.HandleImproveClipboardAsync(triggerCopy: false, sourceText: source);
        }

        private async void BtnTranslate_Click(object sender, RoutedEventArgs e)
        {
            string? source = SelectionManager.GetSelectedText();
            SelectionManager.NotifyActionExecuted();
            HideMenu(actionExecuted: true);
            await ActionHandler.HandleTranslateClipboardAsync(triggerCopy: false, sourceText: source);
        }

        private async void BtnTranslateFr_Click(object sender, RoutedEventArgs e)
        {
            string? source = SelectionManager.GetSelectedText();
            SelectionManager.NotifyActionExecuted();
            HideMenu(actionExecuted: true);
            await ActionHandler.HandleTranslateFrenchClipboardAsync(triggerCopy: false, sourceText: source);
        }

        private async void BtnTranslateNl_Click(object sender, RoutedEventArgs e)
        {
            string? source = SelectionManager.GetSelectedText();
            SelectionManager.NotifyActionExecuted();
            HideMenu(actionExecuted: true);
            await ActionHandler.HandleTranslateDutchClipboardAsync(triggerCopy: false, sourceText: source);
        }

        private async void BtnDictionary_Click(object sender, RoutedEventArgs e)
        {
            string? source = SelectionManager.GetSelectedText();
            SelectionManager.NotifyActionExecuted();
            HideMenu(actionExecuted: true);
            await ActionHandler.HandleLookupDictionaryAsync(sourceText: source);
        }
    }
}
