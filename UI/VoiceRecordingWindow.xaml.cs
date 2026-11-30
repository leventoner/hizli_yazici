using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using YaziciCS.Managers;
using YaziciCS.Services;

namespace YaziciCS.UI
{
    public partial class VoiceRecordingWindow : Window
    {
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_SHOWWINDOW = 0x0040;

        private DispatcherTimer _timer;
        private int _elapsedSeconds = 0;
        private Task<bool>? _recordingTask;
        private string _tempFilePath = "";
        private readonly Brush _idleBarBrush = new SolidColorBrush(Color.FromRgb(0x1E, 0x24, 0x33));
        private readonly Brush _activeBarBrush;
        private readonly Random _rand = new Random();
        private Storyboard? _recPulseStoryboard;

        // 20 frekans çubuğu için Gaussian çan eğrisi çarpanları (merkez daha yüksek)
        private static readonly float[] BarWeights = new float[]
        {
            0.25f, 0.35f, 0.50f, 0.65f, 0.80f, 0.92f, 1.0f, 1.15f, 1.25f, 1.30f,
            1.30f, 1.25f, 1.15f, 1.0f, 0.92f, 0.80f, 0.65f, 0.50f, 0.35f, 0.25f
        };

        public VoiceRecordingWindow()
        {
            InitializeComponent();

            // Neon Mor/İndigo/Gül degrade fırçası
            var gradient = new LinearGradientBrush
            {
                StartPoint = new Point(0, 1),
                EndPoint = new Point(0, 0)
            };
            gradient.GradientStops.Add(new GradientStop(Color.FromRgb(0x43, 0x38, 0xCA), 0.0));
            gradient.GradientStops.Add(new GradientStop(Color.FromRgb(0x7C, 0x3A, 0xED), 0.4));
            gradient.GradientStops.Add(new GradientStop(Color.FromRgb(0xC0, 0x84, 0xFC), 0.75));
            gradient.GradientStops.Add(new GradientStop(Color.FromRgb(0xF4, 0x3F, 0x5E), 1.0));
            _activeBarBrush = gradient;

            _timer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            _timer.Tick += Timer_Tick;
        }

        private string _selectedLanguage = "tr";

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            _recPulseStoryboard = TryFindResource("RecPulseStoryboard") as Storyboard;

            _selectedLanguage = (SettingsManager.Current.SttLanguage ?? "tr").ToLowerInvariant();
            UpdateProviderAndLanguageUI();

            CenterOnScreen();
            BringToFront();

            AudioService.AudioLevelChanged += OnAudioLevelChanged;
        }

        private void UpdateProviderAndLanguageUI()
        {
            bool isGemini = (SettingsManager.Current.SttProvider ?? "local")
                .Equals("gemini", StringComparison.OrdinalIgnoreCase);

            TxtProviderBadge.Text = isGemini ? "Gemini AI" : "Lokal Whisper";
            ProviderBadge.Background = new SolidColorBrush(
                (Color)ColorConverter.ConvertFromString(isGemini ? "#1E1B4B" : "#1E293B"));
            ProviderBadge.BorderBrush = new SolidColorBrush(
                (Color)ColorConverter.ConvertFromString(isGemini ? "#6366F1" : "#475569"));
            TxtProviderBadge.Foreground = new SolidColorBrush(
                (Color)ColorConverter.ConvertFromString(isGemini ? "#A5B4FC" : "#94A3B8"));

            var langButtons = new[] { BtnLangTr, BtnLangAuto, BtnLangEn, BtnLangFr, BtnLangNl };
            foreach (var btn in langButtons)
            {
                bool active = btn.Tag is string tag && tag.Equals(_selectedLanguage, StringComparison.OrdinalIgnoreCase);
                btn.Background = new SolidColorBrush(
                    (Color)ColorConverter.ConvertFromString(active ? "#2563EB" : "#1E293B"));
                btn.Foreground = new SolidColorBrush(
                    (Color)ColorConverter.ConvertFromString(active ? "#FFFFFF" : "#94A3B8"));
                btn.FontWeight = active ? FontWeights.Bold : FontWeights.SemiBold;
            }
        }

        private void BtnLang_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string lang)
            {
                _selectedLanguage = lang;
                SettingsManager.Current.SttLanguage = lang;
                SettingsManager.Save();
                UpdateProviderAndLanguageUI();
            }
        }

        public void CenterOnScreen()
        {
            var workArea = SystemParameters.WorkArea;
            Left = workArea.Left + (workArea.Width - Width) / 2;
            Top = workArea.Top + (workArea.Height - Height) / 2;
        }

        public void BringToFront()
        {
            try
            {
                var helper = new WindowInteropHelper(this);
                if (helper.Handle != IntPtr.Zero)
                {
                    SetWindowPos(helper.Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
                    SetForegroundWindow(helper.Handle);
                }
            }
            catch { }

            Activate();
            Focus();
        }

        private void Window_Closed(object sender, EventArgs e)
        {
            AudioService.AudioLevelChanged -= OnAudioLevelChanged;
            _timer.Stop();
            _recPulseStoryboard?.Stop();

            if (AudioService.IsRecording)
            {
                AudioService.StopRecording();
            }
        }

        private void Window_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                try
                {
                    DragMove();
                }
                catch { }
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            if (AudioService.IsRecording)
            {
                AudioService.StopRecording();
            }
            Close();
        }

        private void Timer_Tick(object? sender, EventArgs e)
        {
            _elapsedSeconds++;
            int mins = _elapsedSeconds / 60;
            int secs = _elapsedSeconds % 60;
            TxtTimer.Text = $"{mins:D2}:{secs:D2}";
        }

        private void OnAudioLevelChanged(float level)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnAudioLevelChanged(level)));
                return;
            }

            if (!AudioService.IsRecording || WaveformPanel == null)
            {
                ResetWaveformBars();
                return;
            }

            int count = Math.Min(WaveformPanel.Children.Count, BarWeights.Length);
            for (int i = 0; i < count; i++)
            {
                if (WaveformPanel.Children[i] is Border bar)
                {
                    float weight = BarWeights[i];
                    float jitter = 0.85f + (float)_rand.NextDouble() * 0.3f;
                    float targetHeight = 6f + (level * 36f * weight * jitter);
                    if (targetHeight > 40f) targetHeight = 40f;
                    if (targetHeight < 6f) targetHeight = 6f;

                    bar.Height = targetHeight;
                    bar.Background = (level > 0.03f) ? _activeBarBrush : _idleBarBrush;
                }
            }
        }

        private void ResetWaveformBars()
        {
            if (WaveformPanel == null) return;
            for (int i = 0; i < WaveformPanel.Children.Count; i++)
            {
                if (WaveformPanel.Children[i] is Border bar)
                {
                    bar.Height = 6;
                    bar.Background = _idleBarBrush;
                }
            }
        }

        public void StartRecording()
        {
            if (AudioService.IsRecording) return;

            _elapsedSeconds = 0;
            TxtTimer.Text = "00:00";
            _timer.Start();

            BtnStart.Visibility = Visibility.Collapsed;
            BtnStop.Visibility = Visibility.Visible;
            BtnStop.IsEnabled = true;

            TxtStatus.Text = "Kaydediliyor... Konuşun";
            StatusDot.Fill = new SolidColorBrush(Color.FromRgb(0xF4, 0x3F, 0x5E)); // Neon Rose Kırmızı
            try { _recPulseStoryboard?.Begin(); } catch { }

            ResultBorder.Visibility = Visibility.Collapsed;
            Height = 335;
            UpdateProviderAndLanguageUI();

            _tempFilePath = Path.Combine(Path.GetTempPath(), $"yazici_voice_{Guid.NewGuid():N}.wav");
            _recordingTask = AudioService.RecordAudioAsync(_tempFilePath, 600);
        }

        private void BtnStart_Click(object sender, RoutedEventArgs e)
        {
            StartRecording();
        }

        private async void BtnStop_Click(object sender, RoutedEventArgs e)
        {
            if (!AudioService.IsRecording && _recordingTask == null) return;

            _timer.Stop();
            _recPulseStoryboard?.Stop();
            BtnStop.IsEnabled = false;

            bool isGemini = (SettingsManager.Current.SttProvider ?? "local")
                .Equals("gemini", StringComparison.OrdinalIgnoreCase);
            bool autoImprove = SettingsManager.Current.SttAutoImprove;
            string engineName = isGemini ? "Gemini AI" : "Lokal Whisper";
            TxtStatus.Text = autoImprove
                ? $"Ses temizleniyor ve metne çevriliyor... ({engineName})"
                : $"Metne çevriliyor... ({engineName})";
            StatusDot.Fill = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)); // Camgöbeği Mavi
            ResetWaveformBars();

            // Kaydı durdur
            AudioService.StopRecording();

            bool recorded = false;
            try
            {
                if (_recordingTask != null)
                {
                    recorded = await _recordingTask;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Recording task await error: {ex.Message}");
            }

            _recordingTask = null;

            if (!recorded || !File.Exists(_tempFilePath))
            {
                TxtStatus.Text = "Ses algılanamadı (Kayıt çok kısa).";
                StatusDot.Fill = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
                ResetControls();
                return;
            }

            // Metne çevir (seçili dil + ön işleme + otomatik düzeltme)
            string transcribed = await AudioService.TranscribeAudioAsync(_tempFilePath, _selectedLanguage);

            // Geçici dosyayı temizle
            try
            {
                if (File.Exists(_tempFilePath)) File.Delete(_tempFilePath);
            }
            catch { }

            if (!AudioService.IsTranscriptionError(transcribed))
            {
                // Panoya otomatik kopyala
                await TextService.SetClipboardTextAsync(transcribed);

                TxtResult.Text = transcribed;
                ResultBorder.Visibility = Visibility.Visible;
                Height = 395;

                TxtStatus.Text = "Tamamlandı (Panoya Kopyalandı)";
                StatusDot.Fill = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81)); // Zümrüt Yeşil
                ActionHandler.ShowNotification?.Invoke("Panoya Kopyalandı!", transcribed, "#2ecc71");
            }
            else
            {
                TxtStatus.Text = string.IsNullOrWhiteSpace(transcribed) ? "Ses anlaşılamadı." : transcribed;
                StatusDot.Fill = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
            }

            ResetControls();
        }

        private void ResetControls()
        {
            BtnStart.Visibility = Visibility.Visible;
            BtnStop.Visibility = Visibility.Collapsed;
            BtnStop.IsEnabled = true;
            ResetWaveformBars();
        }

        private async void BtnCopy_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(TxtResult.Text))
            {
                await TextService.SetClipboardTextAsync(TxtResult.Text);
                ActionHandler.ShowNotification?.Invoke("Panoya Kopyalandı!", TxtResult.Text, "#2ecc71");
            }
        }

        private void BtnTranslateVoice_Click(object sender, RoutedEventArgs e)
        {
            string text = (TxtResult.Text ?? "").Trim();
            if (!string.IsNullOrWhiteSpace(text))
            {
                ActionHandler.OpenTextTranslateUI?.Invoke(text, "auto", null);
            }
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                BtnClose_Click(this, new RoutedEventArgs());
                return;
            }

            if (e.Key == Key.Space && !TxtResult.IsKeyboardFocused)
            {
                e.Handled = true;
                if (AudioService.IsRecording)
                {
                    BtnStop_Click(this, new RoutedEventArgs());
                }
                else if (BtnStart.Visibility == Visibility.Visible)
                {
                    StartRecording();
                }
            }
        }
    }
}
