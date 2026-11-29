using System;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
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

        /// <summary>
        /// Refreshes the window content with a new translation result.
        /// Used when reusing an existing single result window instead of opening a new one.
        /// </summary>
        public void UpdateContent(string originalText, string translatedText, string langPair)
        {
            this.originalText = originalText ?? "";
            this.translatedText = translatedText ?? "";
            this.langPair = langPair ?? "Çeviri";

            TxtResult.Text = this.translatedText;
            TxtLang.Text = this.langPair;

            // Single word -> dictionary mode (automatic, no button needed)
            if (!string.IsNullOrWhiteSpace(this.originalText) && !this.originalText.Trim().Contains(" "))
            {
                TxtTitle.Text = "📖 Sözlük & Anlam Analizi";
            }
            else
            {
                TxtTitle.Text = "Çeviri Sonucu";
            }

            // Set badge color based on language
            if (this.langPair.Contains("NL") || this.langPair.Contains("Flamanca") || this.langPair.Contains("Hollandaca"))
            {
                LangBadge.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EA580C")); // Dutch Orange
            }
            else if (this.langPair.Contains("FR") || this.langPair.Contains("Fransızca"))
            {
                LangBadge.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DC2626")); // French Red
            }
            else
            {
                LangBadge.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#2563EB")); // English Blue
            }

            int charCount = this.translatedText.Length;
            int wordCount = string.IsNullOrWhiteSpace(this.translatedText)
                ? 0
                : Regex.Split(this.translatedText.Trim(), @"\s+").Length;

            TxtStats.Text = $"{charCount} karakter • {wordCount} kelime";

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
                try
                {
                    DragMove();
                }
                catch { }
            }
        }

        private async void BtnCopy_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string textToCopy = TxtResult.Text;
                if (string.IsNullOrEmpty(textToCopy)) return;

                await TextService.SetClipboardTextAsync(textToCopy);
                TxtCopyLabel.Text = "Kopyalandı! ✔";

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
