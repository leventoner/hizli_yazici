using System;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using YaziciCS.Managers;
using YaziciCS.Services;

namespace YaziciCS.UI
{
    public partial class TextTranslateWindow : Window
    {
        private bool isInitializing = true;
        private string? lastDetectedSourceLang;
        private int translationRequestVersion;
        private DispatcherTimer? copyResetTimer;

        public TextTranslateWindow()
        {
            InitializeComponent();
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            LoadSavedLanguages();
            isInitializing = false;
            TxtSource.Focus();
        }

        protected override void OnClosed(EventArgs e)
        {
            copyResetTimer?.Stop();
            SpeechPlaybackService.Stop();
            base.OnClosed(e);
        }

        public void OpenWithText(string text, string? sourceLang = null, string? targetLang = null, bool autoTranslate = true)
        {
            isInitializing = true;
            if (!string.IsNullOrWhiteSpace(sourceLang))
            {
                SelectComboItem(CmbSourceLang, sourceLang);
                SettingsManager.Current.TranslateSourceLang = sourceLang.ToLowerInvariant();
            }
            if (!string.IsNullOrWhiteSpace(targetLang))
            {
                SelectComboItem(CmbTargetLang, targetLang);
                SettingsManager.Current.TranslateTargetLang = targetLang.ToLowerInvariant();
            }
            isInitializing = false;

            if (!string.IsNullOrWhiteSpace(sourceLang) || !string.IsNullOrWhiteSpace(targetLang))
            {
                SettingsManager.Save();
            }

            if (!string.IsNullOrWhiteSpace(text))
            {
                TxtSource.Text = text.Trim();
                TxtSource.CaretIndex = TxtSource.Text.Length;
                if (autoTranslate)
                {
                    PerformTranslation();
                }
            }
            TxtSource.Focus();
        }

        private async void BtnSpeakResult_Click(object sender, RoutedEventArgs e)
        {
            string text = (TxtResult.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(text) || text.StartsWith("Hata:", StringComparison.OrdinalIgnoreCase))
                return;

            string targetLang = GetSelectedLangCode(CmbTargetLang, "en");
            await SpeechPlaybackService.SpeakAsync(text, targetLang);
        }

        private void LoadSavedLanguages()
        {
            string savedSource = (SettingsManager.Current.TranslateSourceLang ?? "auto").ToLowerInvariant();
            string savedTarget = (SettingsManager.Current.TranslateTargetLang ?? "en").ToLowerInvariant();

            SelectComboItem(CmbSourceLang, savedSource);
            SelectComboItem(CmbTargetLang, savedTarget);
        }

        private static void SelectComboItem(ComboBox combo, string langCode)
        {
            foreach (ComboBoxItem item in combo.Items)
            {
                if (item.Tag is string tag && tag.Equals(langCode, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedItem = item;
                    return;
                }
            }
            if (combo.Items.Count > 0) combo.SelectedIndex = 0;
        }

        private static string GetSelectedLangCode(ComboBox combo, string defaultVal)
        {
            if (combo.SelectedItem is ComboBoxItem item && item.Tag is string tag)
            {
                return tag;
            }
            return defaultVal;
        }

        private void CmbLang_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isInitializing) return;

            string source = GetSelectedLangCode(CmbSourceLang, "auto");
            string target = GetSelectedLangCode(CmbTargetLang, "en");

            SettingsManager.Current.TranslateSourceLang = source;
            SettingsManager.Current.TranslateTargetLang = target;
            SettingsManager.Save();

            if (!source.Equals("auto", StringComparison.OrdinalIgnoreCase))
            {
                HideDetectedLanguageBadge();
            }
        }

        private void BtnSwapLang_Click(object sender, RoutedEventArgs e)
        {
            string source = GetSelectedLangCode(CmbSourceLang, "auto");
            string target = GetSelectedLangCode(CmbTargetLang, "en");

            string newSource = target;
            string newTarget;

            if (source.Equals("auto", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(lastDetectedSourceLang) &&
                    !lastDetectedSourceLang.Equals(target, StringComparison.OrdinalIgnoreCase))
                {
                    newTarget = lastDetectedSourceLang;
                }
                else
                {
                    newTarget = target.Equals("tr", StringComparison.OrdinalIgnoreCase) ? "en" : "tr";
                }
            }
            else
            {
                newTarget = source;
            }

            isInitializing = true;
            SelectComboItem(CmbSourceLang, newSource);
            SelectComboItem(CmbTargetLang, newTarget);
            isInitializing = false;

            SettingsManager.Current.TranslateSourceLang = newSource;
            SettingsManager.Current.TranslateTargetLang = newTarget;
            SettingsManager.Save();

            HideDetectedLanguageBadge();

            // Mevcut bir çeviri sonucu varsa yer değiştirip yeni yönde çevir
            if (!string.IsNullOrWhiteSpace(TxtResult.Text) &&
                !TxtResult.Text.StartsWith("Hata:", StringComparison.OrdinalIgnoreCase))
            {
                TxtSource.Text = TxtResult.Text;
                TxtSource.CaretIndex = TxtSource.Text.Length;
                PerformTranslation();
            }
            else if (!string.IsNullOrWhiteSpace(TxtSource.Text))
            {
                PerformTranslation();
            }
        }

        private void TxtSource_TextChanged(object sender, TextChangedEventArgs e)
        {
            string text = TxtSource.Text ?? "";
            if (TxtSourcePlaceholder != null)
            {
                TxtSourcePlaceholder.Visibility = string.IsNullOrEmpty(text)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            UpdateStats(TxtSourceStats, text);
        }

        private void TxtSource_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                e.Handled = true;
                PerformTranslation();
            }
        }

        private void BtnTranslate_Click(object sender, RoutedEventArgs e)
        {
            PerformTranslation();
        }

        private async void BtnPaste_Click(object sender, RoutedEventArgs e)
        {
            string clip = await TextService.GetClipboardTextAsync();
            if (!string.IsNullOrEmpty(clip))
            {
                TxtSource.Text = clip;
                TxtSource.Focus();
                TxtSource.CaretIndex = TxtSource.Text.Length;
            }
        }

        private async void BtnPasteAndTranslate_Click(object sender, RoutedEventArgs e)
        {
            string clip = await TextService.GetClipboardTextAsync();
            if (!string.IsNullOrWhiteSpace(clip))
            {
                TxtSource.Text = clip;
                TxtSource.Focus();
                TxtSource.CaretIndex = TxtSource.Text.Length;
                PerformTranslation();
            }
        }

        private void BtnClear_Click(object sender, RoutedEventArgs e)
        {
            translationRequestVersion++;
            TxtSource.Text = "";
            SetResultText("");
            HideDetectedLanguageBadge();
            TxtSource.Focus();
        }

        private async void PerformTranslation()
        {
            string text = (TxtSource.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(text))
            {
                SetResultText("");
                HideDetectedLanguageBadge();
                return;
            }

            string sourceLang = GetSelectedLangCode(CmbSourceLang, "auto");
            string targetLang = GetSelectedLangCode(CmbTargetLang, "en");

            if (!sourceLang.Equals("auto", StringComparison.OrdinalIgnoreCase) &&
                sourceLang.Equals(targetLang, StringComparison.OrdinalIgnoreCase))
            {
                SetResultText(text);
                return;
            }

            int currentVersion = ++translationRequestVersion;

            PnlLoading.Visibility = Visibility.Visible;
            TxtResult.Visibility = Visibility.Collapsed;
            TxtResultPlaceholder.Visibility = Visibility.Collapsed;
            BtnTranslate.IsEnabled = false;
            BtnPasteAndTranslate.IsEnabled = false;

            try
            {
                var result = await TextService.TranslateDirectTextAsync(text, sourceLang, targetLang);

                if (currentVersion != translationRequestVersion) return;

                if (result.IsSuccess)
                {
                    SetResultText(result.TranslatedText);

                    if (sourceLang.Equals("auto", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(result.DetectedSourceLanguage))
                    {
                        lastDetectedSourceLang = result.DetectedSourceLanguage;
                        ShowDetectedLanguageBadge(result.DetectedSourceLanguage!);
                    }
                    else
                    {
                        HideDetectedLanguageBadge();
                    }
                }
                else
                {
                    SetResultText(result.ErrorMessage ?? "Hata: Çeviri yapılamadı.");
                }
            }
            catch (Exception ex)
            {
                if (currentVersion != translationRequestVersion) return;
                SetResultText($"Hata: {ex.Message}");
            }
            finally
            {
                if (currentVersion == translationRequestVersion)
                {
                    PnlLoading.Visibility = Visibility.Collapsed;
                    TxtResult.Visibility = Visibility.Visible;
                    BtnTranslate.IsEnabled = true;
                    BtnPasteAndTranslate.IsEnabled = true;
                }
            }
        }

        private void SetResultText(string text)
        {
            TxtResult.Text = text ?? "";
            TxtResultPlaceholder.Visibility = string.IsNullOrEmpty(TxtResult.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
            UpdateStats(TxtResultStats, TxtResult.Text);
        }

        private static void UpdateStats(TextBlock target, string text)
        {
            if (target == null) return;
            if (string.IsNullOrWhiteSpace(text))
            {
                target.Text = "0 karakter • 0 kelime";
                return;
            }

            int charCount = text.Length;
            int wordCount = Regex.Split(text.Trim(), @"\s+").Length;
            target.Text = $"{charCount} karakter • {wordCount} kelime";
        }

        private void ShowDetectedLanguageBadge(string langCode)
        {
            TxtDetectedLang.Text = $"Algılandı: {FormatLangShort(langCode)}";
            DetectedLangBadge.Visibility = Visibility.Visible;
        }

        private void HideDetectedLanguageBadge()
        {
            DetectedLangBadge.Visibility = Visibility.Collapsed;
            TxtDetectedLang.Text = "";
        }

        private static string FormatLangShort(string langCode) => langCode.ToLowerInvariant() switch
        {
            "tr" => "Türkçe (TR)",
            "en" => "İngilizce (EN)",
            "fr" => "Fransızca (FR)",
            "nl" => "Hollandaca (NL)",
            "de" => "Almanca (DE)",
            "es" => "İspanyolca (ES)",
            "it" => "İtalyanca (IT)",
            "ru" => "Rusça (RU)",
            _ => langCode.ToUpperInvariant()
        };

        private async void BtnCopy_Click(object sender, RoutedEventArgs e)
        {
            string textToCopy = TxtResult.Text;
            if (string.IsNullOrWhiteSpace(textToCopy)) return;

            await TextService.SetClipboardTextAsync(textToCopy);
            TxtCopyLabel.Text = "✓ Kopyalandı";

            copyResetTimer?.Stop();
            copyResetTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            copyResetTimer.Tick += (s, args) =>
            {
                TxtCopyLabel.Text = "📋 Kopyala";
                copyResetTimer.Stop();
            };
            copyResetTimer.Start();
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
