using System.Windows;
using YaziciCS.Managers;

namespace YaziciCS.UI
{
    public partial class SettingsWindow : Window
    {
        public AppSettings Current { get; set; }

        public SettingsWindow()
        {
            Current = new AppSettings
            {
                ProgramName = SettingsManager.Current.ProgramName,
                Hotkey = SettingsManager.Current.Hotkey,
                SttHotkey = SettingsManager.Current.SttHotkey,
                SttDuration = SettingsManager.Current.SttDuration,
                Cooldown = SettingsManager.Current.Cooldown,
                NotifyOnNoChange = SettingsManager.Current.NotifyOnNoChange,
                EnableCharacterFix = SettingsManager.Current.EnableCharacterFix,
                EnableAiImprove = SettingsManager.Current.EnableAiImprove,
                EnableSpeechToText = SettingsManager.Current.EnableSpeechToText,
                ColorTheme = SettingsManager.Current.ColorTheme,
                FloatingMenuDuration = SettingsManager.Current.FloatingMenuDuration,
                TranslationProvider = SettingsManager.Current.TranslationProvider,
                TranslationEmail = SettingsManager.Current.TranslationEmail,
                SttProvider = SettingsManager.Current.SttProvider,
                SttLanguage = SettingsManager.Current.SttLanguage,
                SttAutoImprove = SettingsManager.Current.SttAutoImprove,
                SttFallbackToLocal = SettingsManager.Current.SttFallbackToLocal,
                DictionarySourceLang = SettingsManager.Current.DictionarySourceLang,
                DictionaryTargetLang = SettingsManager.Current.DictionaryTargetLang,
                TranslateSourceLang = SettingsManager.Current.TranslateSourceLang,
                TranslateTargetLang = SettingsManager.Current.TranslateTargetLang,
                GeminiApiKey = SettingsManager.Current.GeminiApiKey
            };

            DataContext = this;
            InitializeComponent();
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            Current.FloatingMenuDuration = System.Math.Clamp(Current.FloatingMenuDuration, 1, 60);
            Current.Cooldown = System.Math.Clamp(Current.Cooldown, 0.15, 2.0);
            Current.SttDuration = System.Math.Clamp(Current.SttDuration, 3, 600);
            SettingsManager.Current = Current;
            SettingsManager.Save();
            if (string.Equals(Current.SttProvider, "gemini", System.StringComparison.OrdinalIgnoreCase))
            {
                YaziciCS.Services.AudioService.ReleaseLocalModel();
            }
            Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void ColorSwatch_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Button btn && btn.Tag is string hex)
            {
                Current.ColorTheme = hex;
                TxtColorTheme.Text = hex;
            }
        }

        private void Header_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.LeftButton == System.Windows.Input.MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
            }
        }

        private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                Close();
            }
        }
    }
}
