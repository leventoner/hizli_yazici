using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using YaziciCS.Services;

namespace YaziciCS.Managers
{
    public static class ActionHandler
    {
        public static Action<string, string, string>? ShowNotification { get; set; }
        public static Action<string, string, string>? ShowTranslationResult { get; set; }
        public static Action? OpenVoiceRecordingUI { get; set; }
        public static Action<string?, string?, string?>? OpenDictionaryUI { get; set; }
        public static Action<string?, string?, string?>? OpenTextTranslateUI { get; set; }

        /// <summary>
        /// İşlenecek metni belirler.
        /// - sourceText verildiyse (fare ile seçim) doğrudan o kullanılır, pano okunmaz.
        /// - sourceText yoksa pano okunur (çift Ctrl+C kısayolu gibi durumlar).
        /// </summary>
        private static async Task<string?> ResolveSourceTextAsync(string? sourceText)
        {
            if (!string.IsNullOrWhiteSpace(sourceText))
            {
                return sourceText;
            }

            return await TextService.GetClipboardTextAsync();
        }

        public static async Task HandleFixClipboardAsync(bool triggerCopy = false, string? sourceText = null)
        {
            if (!SettingsManager.Current.EnableCharacterFix) return;

            string text = await ResolveSourceTextAsync(sourceText) ?? "";
            if (string.IsNullOrWhiteSpace(text))
            {
                ShowNotification?.Invoke("Hata", "Lütfen metni seçin ve tekrar deneyin.", "#e74c3c");
                return;
            }

            string corrected = Deasciifier.Deasciify(text);

            if (text.Trim() != corrected.Trim())
            {
                await TextService.SetClipboardTextAsync(corrected);
                ShowNotification?.Invoke("Karakterler Düzeltildi!", corrected, "#2ecc71");
            }
            else if (SettingsManager.Current.NotifyOnNoChange)
            {
                ShowNotification?.Invoke("Düzeltme Gerekmedi", "Metin zaten düzgün görünüyor.", "#3498db");
            }
        }

        public static async Task HandleImproveClipboardAsync(bool triggerCopy = false, string? sourceText = null)
        {
            if (!SettingsManager.Current.EnableAiImprove && !SettingsManager.Current.EnableCharacterFix) return;

            string text = await ResolveSourceTextAsync(sourceText) ?? "";
            if (string.IsNullOrWhiteSpace(text))
            {
                ShowNotification?.Invoke("Hata", "Lütfen metni seçin ve tekrar deneyin.", "#e74c3c");
                return;
            }

            // Ayara göre tam iyileştirme veya yalnızca karakter düzeltme uygula
            string improved = SettingsManager.Current.EnableAiImprove
                ? FreeTextImprover.Improve(text)
                : Deasciifier.Deasciify(text);

            if (text.Trim() != improved.Trim())
            {
                await TextService.SetClipboardTextAsync(improved);

                // Tarayıcıların (Chrome/Edge) gecikmeli WM_COPY yazımına karşı panoyu doğrula
                await Task.Delay(40);
                string current = await TextService.GetClipboardTextAsync();
                if (current.Trim() != improved.Trim())
                {
                    await TextService.SetClipboardTextAsync(improved);
                }

                ShowNotification?.Invoke("Metin İyileştirildi!", improved, "#9b59b6");
            }
            else if (SettingsManager.Current.NotifyOnNoChange)
            {
                ShowNotification?.Invoke("Düzeltme Gerekmedi", "Metin zaten düzgün görünüyor.", "#3498db");
            }
        }

        public static async Task HandleTranslateClipboardAsync(bool triggerCopy = false, string? sourceText = null)
        {
            string text = await ResolveSourceTextAsync(sourceText) ?? "";
            if (string.IsNullOrWhiteSpace(text))
            {
                ShowNotification?.Invoke("Hata", "Lütfen metni seçin ve tekrar deneyin.", "#e74c3c");
                return;
            }

            ShowNotification?.Invoke("İşleniyor...", "Metin çevriliyor (TR ↔ EN)...", "#16a085");

            string translated = await TextService.TranslateTextAsync(text, "en");

            if (!string.IsNullOrEmpty(translated) && !translated.StartsWith("Hata:") && !translated.StartsWith("Hiçbir model"))
            {
                await TextService.SetClipboardTextAsync(translated);
                if (ShowTranslationResult != null)
                {
                    ShowTranslationResult.Invoke(text, translated, "TR ↔ EN");
                }
                else
                {
                    ShowNotification?.Invoke("Çeviri Tamamlandı! (EN)", translated, "#16a085");
                }
            }
            else
            {
                ShowNotification?.Invoke("İşlem Başarısız", translated, "#e74c3c");
            }
        }

        public static async Task HandleTranslateFrenchClipboardAsync(bool triggerCopy = false, string? sourceText = null)
        {
            string text = await ResolveSourceTextAsync(sourceText) ?? "";
            if (string.IsNullOrWhiteSpace(text))
            {
                ShowNotification?.Invoke("Hata", "Lütfen metni seçin ve tekrar deneyin.", "#e74c3c");
                return;
            }

            ShowNotification?.Invoke("İşleniyor...", "Metin çevriliyor (TR ↔ FR)...", "#16a085");

            string translated = await TextService.TranslateFrenchTextAsync(text);

            if (!string.IsNullOrEmpty(translated) && !translated.StartsWith("Hata:") && !translated.StartsWith("Hiçbir model"))
            {
                await TextService.SetClipboardTextAsync(translated);
                if (ShowTranslationResult != null)
                {
                    ShowTranslationResult.Invoke(text, translated, "TR ↔ FR");
                }
                else
                {
                    ShowNotification?.Invoke("Çeviri Tamamlandı! (FR)", translated, "#16a085");
                }
            }
            else
            {
                ShowNotification?.Invoke("İşlem Başarısız", translated, "#e74c3c");
            }
        }

        public static async Task HandleTranslateDutchClipboardAsync(bool triggerCopy = false, string? sourceText = null)
        {
            string text = await ResolveSourceTextAsync(sourceText) ?? "";
            if (string.IsNullOrWhiteSpace(text))
            {
                ShowNotification?.Invoke("Hata", "Lütfen metni seçin ve tekrar deneyin.", "#e74c3c");
                return;
            }

            ShowNotification?.Invoke("İşleniyor...", "Metin çevriliyor (TR ↔ NL / Flamanca)...", "#ea580c");

            string translated = await TextService.TranslateDutchTextAsync(text);

            if (!string.IsNullOrEmpty(translated) && !translated.StartsWith("Hata:") && !translated.StartsWith("Hiçbir model"))
            {
                await TextService.SetClipboardTextAsync(translated);
                if (ShowTranslationResult != null)
                {
                    ShowTranslationResult.Invoke(text, translated, "TR ↔ NL");
                }
                else
                {
                    ShowNotification?.Invoke("Çeviri Tamamlandı! (NL)", translated, "#ea580c");
                }
            }
            else
            {
                ShowNotification?.Invoke("İşlem Başarısız", translated, "#e74c3c");
            }
        }

        public static async Task HandleLookupDictionaryAsync(string? sourceText = null)
        {
            string text = (await ResolveSourceTextAsync(sourceText) ?? "").Trim();
            if (string.IsNullOrWhiteSpace(text))
            {
                OpenDictionaryUI?.Invoke(null, null, null);
                return;
            }

            // Çevreleyen noktalama işaretlerini temizle
            string cleaned = text.Trim(' ', '\t', '\r', '\n', '"', '\'', '«', '»', '“', '”', '‘', '’', '(', ')', '[', ']', '{', '}', '.', ',', ';', ':', '!', '?');
            if (string.IsNullOrWhiteSpace(cleaned)) cleaned = text;

            // Akıllı dil yönü tespiti
            string sourceLang;
            string targetLang;
            if (FreeTranslationService.LooksTurkish(cleaned))
            {
                sourceLang = "tr";
                string savedTarget = (SettingsManager.Current.DictionaryTargetLang ?? "en").ToLowerInvariant();
                targetLang = savedTarget.Equals("tr", StringComparison.OrdinalIgnoreCase) ? "en" : savedTarget;
            }
            else if (FreeTranslationService.LooksFrench(cleaned))
            {
                sourceLang = "fr";
                targetLang = "tr";
            }
            else if (FreeTranslationService.LooksDutch(cleaned))
            {
                sourceLang = "nl";
                targetLang = "tr";
            }
            else
            {
                sourceLang = "en";
                targetLang = "tr";
            }

            OpenDictionaryUI?.Invoke(cleaned, sourceLang, targetLang);
        }

        public static async Task HandleSpeechToTextAsync()
        {
            try 
            {
                if (!SettingsManager.Current.EnableSpeechToText)
                {
                    ShowNotification?.Invoke("Uyarı", "Sesle yazma özelliği kapalı.", "#e74c3c");
                    return;
                }

                // Yüzen ses kayıt menüsünü aç
                if (OpenVoiceRecordingUI != null)
                {
                    OpenVoiceRecordingUI.Invoke();
                    return;
                }

                // Halihazırda kayıt yapılıyorsa tekrar tetiklendiğinde hemen durdur ve çevir
                if (AudioService.IsRecording)
                {
                    ShowNotification?.Invoke("Kayıt Tamamlandı", "Ses işleniyor...", "#3498db");
                    AudioService.StopRecording();
                    return;
                }

                int duration = SettingsManager.Current.SttDuration;
                if (duration <= 0) duration = 10;
                string hotkey = SettingsManager.Current.SttHotkey.ToUpper();
                ShowNotification?.Invoke("Dinleniyor...", $"Konuşun... (Bitirmek için {hotkey}'e tekrar basın veya bekleyin)", "#9b59b6");

                string tempFile = Path.Combine(Path.GetTempPath(), "yazici_rec.wav");
                bool recordSuccess = await AudioService.RecordAudioAsync(tempFile, duration);

                if (!recordSuccess)
                {
                    ShowNotification?.Invoke("Uyarı", "Kayıt dosyası oluşturulamadı veya mikrofon sesi alınamadı.", "#f1c40f");
                    return;
                }

                string sttEngineLabel = (SettingsManager.Current.SttProvider ?? "local").Equals("gemini", StringComparison.OrdinalIgnoreCase)
                    ? "Gemini AI"
                    : "Lokal Whisper";
                ShowNotification?.Invoke("İşleniyor...", $"Ses metne çevriliyor ({sttEngineLabel})...", "#e67e22");

                string transcribed = await AudioService.TranscribeAudioAsync(tempFile);

                if (!AudioService.IsTranscriptionError(transcribed))
                {
                    await TextService.SetClipboardTextAsync(transcribed);
                    ShowNotification?.Invoke("Panoya Kopyalandı!", transcribed, "#2ecc71");
                }
                else
                {
                    ShowNotification?.Invoke("Uyarı", transcribed, "#f1c40f");
                }
            }
            catch (Exception ex)
            {
                ShowNotification?.Invoke("Hata", "Ses işlemi sırasında hata oluştu: " + ex.Message, "#e74c3c");
            }
        }
    }
}
