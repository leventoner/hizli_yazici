using System;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using YaziciCS.Managers;
using YaziciCS.Services;

namespace YaziciCS.UI
{
    public partial class TranslationResultWindow : Window
    {
        private string originalText;
        private string translatedText;
        private string langPair;
        private DispatcherTimer? copyResetTimer;

        public TranslationResultWindow(string originalText, string translatedText, string langPair)
        {
            InitializeComponent();
            this.originalText = originalText ?? "";
            this.translatedText = translatedText ?? "";
            this.langPair = langPair ?? "Çeviri";
        }

        protected override void OnClosed(EventArgs e)
        {
            copyResetTimer?.Stop();
            SpeechPlaybackService.Stop();
            base.OnClosed(e);
        }

        public void UpdateContent(string originalText, string translatedText, string langPair)
        {
            this.originalText = originalText ?? "";
            this.translatedText = translatedText ?? "";
            this.langPair = langPair ?? "Çeviri";

            TxtResult.Text = this.translatedText;
            TxtLang.Text = this.langPair;

            bool isSingleWord = !string.IsNullOrWhiteSpace(this.originalText) &&
                                !this.originalText.Trim().Contains(' ');
            TxtTitle.Text = isSingleWord ? "📖 Sözlük Önizleme" : "Çeviri Sonucu";

            // Kaynak metin önizleme şeridi
            if (!string.IsNullOrWhiteSpace(this.originalText))
            {
                TxtOriginalPreview.Text = this.originalText.Trim().Replace("\r\n", " ").Replace("\n", " ");
                OriginalPreviewBorder.Visibility = Visibility.Visible;
            }
            else
            {
                OriginalPreviewBorder.Visibility = Visibility.Collapsed;
            }

            // Dil rozeti rengi
            if (this.langPair.Contains("NL") || this.langPair.Contains("Flamanca") || this.langPair.Contains("Hollandaca"))
            {
                LangBadge.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EA580C"));
            }
            else if (this.langPair.Contains("FR") || this.langPair.Contains("Fransızca"))
            {
                LangBadge.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DC2626"));
            }
            else
            {
                LangBadge.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#2563EB"));
            }

            int charCount = this.translatedText.Length;
            int wordCount = string.IsNullOrWhiteSpace(this.translatedText)
                ? 0
                : Regex.Split(this.translatedText.Trim(), @"\s+").Length;

            TxtStats.Text = $"{charCount} karakter • {wordCount} kelime • Panoya kopyalandı";
            TxtResult.Focus();
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            UpdateContent(originalText, translatedText, langPair);
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
            }
        }

        private async void BtnSpeak_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(translatedText)) return;
            string foreignLang = GetForeignLangCode();
            string speakLang = FreeTranslationService.LooksTurkish(translatedText) ? "tr" : foreignLang;
            await SpeechPlaybackService.SpeakAsync(translatedText, speakLang);
        }

        private void BtnOpenDict_Click(object sender, RoutedEventArgs e)
        {
            string query = originalText.Trim();
            if (string.IsNullOrWhiteSpace(query)) return;

            string foreignLang = GetForeignLangCode();
            string targetLang = FreeTranslationService.DetectTargetLanguage(query, foreignLang);
            string sourceLang = targetLang.Equals("tr", StringComparison.OrdinalIgnoreCase) ? foreignLang : "tr";

            ActionHandler.OpenDictionaryUI?.Invoke(query, sourceLang, targetLang);
        }

        private void BtnOpenTranslator_Click(object sender, RoutedEventArgs e)
        {
            string foreignLang = GetForeignLangCode();
            string targetLang = FreeTranslationService.DetectTargetLanguage(originalText, foreignLang);
            ActionHandler.OpenTextTranslateUI?.Invoke(originalText, "auto", targetLang);
        }

        private string GetForeignLangCode()
        {
            if (langPair.Contains("NL", StringComparison.OrdinalIgnoreCase)) return "nl";
            if (langPair.Contains("FR", StringComparison.OrdinalIgnoreCase)) return "fr";
            return "en";
        }

        private async void BtnCopy_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string textToCopy = TxtResult.Text;
                if (string.IsNullOrEmpty(textToCopy)) return;

                await TextService.SetClipboardTextAsync(textToCopy);
                TxtCopyLabel.Text = "Kopyalandı! ✓";

                copyResetTimer?.Stop();
                copyResetTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                copyResetTimer.Tick += (s, args) =>
                {
                    copyResetTimer.Stop();
                    TxtCopyLabel.Text = "Kopyala";
                };
                copyResetTimer.Start();
            }
            catch (Exception ex)
            {
                MessageBox.Show("Panoya kopyalanamadı: " + ex.Message);
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Close();
            }
        }
    }
}
