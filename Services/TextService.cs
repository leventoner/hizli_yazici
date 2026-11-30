using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Globalization;
using System.Threading.Tasks;
using System.Collections.Generic;
using YaziciCS.Managers;

namespace YaziciCS.Services
{
    public static class TextService
    {
        private static readonly HttpClient HttpClient = new HttpClient();

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern bool OpenClipboard(IntPtr hWndNewOwner);

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern bool CloseClipboard();

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetClipboardData(uint uFormat);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool IsClipboardFormatAvailable(uint format);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool EmptyClipboard();

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalLock(IntPtr hMem);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalUnlock(IntPtr hMem);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalFree(IntPtr hMem);

        private const uint CF_UNICODETEXT = 13;
        private const uint GMEM_MOVEABLE = 0x0002;
        private static readonly int[] ClipboardBackoffMs = { 2, 5, 10, 15, 25, 35, 50, 50, 50, 50 };

        public static bool HasClipboardText()
        {
            return IsClipboardFormatAvailable(CF_UNICODETEXT);
        }

        public static async Task<string> GetClipboardTextAsync()
        {
            if (!IsClipboardFormatAvailable(CF_UNICODETEXT))
            {
                return "";
            }

            for (int i = 0; i < ClipboardBackoffMs.Length; i++)
            {
                if (OpenClipboard(IntPtr.Zero))
                {
                    try
                    {
                        if (!IsClipboardFormatAvailable(CF_UNICODETEXT))
                        {
                            return "";
                        }

                        IntPtr hGlobal = GetClipboardData(CF_UNICODETEXT);
                        if (hGlobal == IntPtr.Zero)
                        {
                            return "";
                        }

                        IntPtr lpstr = GlobalLock(hGlobal);
                        if (lpstr == IntPtr.Zero)
                        {
                            return "";
                        }

                        try
                        {
                            return System.Runtime.InteropServices.Marshal.PtrToStringUni(lpstr) ?? "";
                        }
                        finally
                        {
                            GlobalUnlock(hGlobal);
                        }
                    }
                    finally { CloseClipboard(); }
                }
                await Task.Delay(ClipboardBackoffMs[i]);
            }
            return "";
        }

        public static async Task ClearClipboardAsync()
        {
            for (int i = 0; i < ClipboardBackoffMs.Length; i++)
            {
                if (OpenClipboard(IntPtr.Zero))
                {
                    try
                    {
                        EmptyClipboard();
                        return;
                    }
                    finally { CloseClipboard(); }
                }
                await Task.Delay(ClipboardBackoffMs[i]);
            }
        }

        public static async Task SetClipboardTextAsync(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                await ClearClipboardAsync();
                return;
            }

            for (int i = 0; i < ClipboardBackoffMs.Length; i++)
            {
                if (OpenClipboard(IntPtr.Zero))
                {
                    try
                    {
                        EmptyClipboard();

                        // Win32 SetClipboardData bellek bloğunun GMEM_MOVEABLE olmasını şart koşar.
                        int byteCount = (text.Length + 1) * sizeof(char);
                        IntPtr hGlobal = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)byteCount);
                        if (hGlobal == IntPtr.Zero)
                        {
                            return;
                        }

                        IntPtr targetPtr = GlobalLock(hGlobal);
                        if (targetPtr == IntPtr.Zero)
                        {
                            GlobalFree(hGlobal);
                            return;
                        }

                        try
                        {
                            char[] chars = text.ToCharArray();
                            System.Runtime.InteropServices.Marshal.Copy(chars, 0, targetPtr, chars.Length);
                            System.Runtime.InteropServices.Marshal.WriteInt16(targetPtr, chars.Length * sizeof(char), 0);
                        }
                        finally
                        {
                            GlobalUnlock(hGlobal);
                        }

                        IntPtr result = SetClipboardData(CF_UNICODETEXT, hGlobal);
                        if (result == IntPtr.Zero)
                        {
                            // SetClipboardData başarısız olduysa bellek sahipliği hâlâ bizde; sızıntıyı önle.
                            GlobalFree(hGlobal);
                        }
                        return;
                    }
                    finally { CloseClipboard(); }
                }
                await Task.Delay(ClipboardBackoffMs[i]);
            }
        }

        private static readonly object ModelUsageLogLock = new();

        internal static void LogModelAttempt(string operation, string modelName, string outcome, long elapsedMilliseconds)
        {
            try
            {
                string logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "model_usage.txt");
                lock (ModelUsageLogLock)
                {
                    if (!File.Exists(logPath))
                        File.WriteAllText(logPath, "timestamp\toperation\tmodel\toutcome\telapsed_ms" + Environment.NewLine);

                    string timestamp = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz");
                    string entry = $"{timestamp}\t{operation}\t{modelName}\t{outcome}\t{elapsedMilliseconds}{Environment.NewLine}";
                    File.AppendAllText(logPath, entry);
                }
            }
            catch { }
        }

        // Güncel, hızlı ve aktif Gemini model öncelik listesi (metin işlemleri için)
        internal static List<string> GetPrioritizedModels()
        {
            return new List<string>
            {
                "gemini-flash-lite-latest",
                "gemini-3.5-flash-lite",
                "gemini-3.1-flash-lite",
                "gemini-3.8-flash",
                "gemini-3.6-flash"
            };
        }

        // Ses tanıma (STT) için hızlı ve ses destekli Gemini model öncelik listesi
        internal static List<string> GetPrioritizedAudioModels()
        {
            return new List<string>
            {
                "gemini-flash-lite-latest",
                "gemini-3.5-flash-lite",
                "gemini-3.1-flash-lite",
                "gemini-3.5-transcribe",
                "gemini-3.8-flash"
            };
        }

        internal static TimeSpan GetModelRetryDelay(int retryCount)
        {
            return TimeSpan.FromSeconds(Math.Min(10, Math.Pow(2, Math.Min(retryCount, 3))));
        }

        private static async Task<string> CallGeminiAsync(string prompt, string originalText)
        {
            if (string.IsNullOrWhiteSpace(prompt)) return originalText;

            string apiKey = SettingsManager.Current.GeminiApiKey;
            if (string.IsNullOrEmpty(apiKey))
            {
                // API anahtarı yoksa kullanıcıyı yarı yolda bırakma: doğrudan yerel ücretsiz motoru çalıştır
                try
                {
                    string freeRes = FreeTextImprover.Improve(originalText);
                    if (originalText.Trim() != freeRes.Trim())
                    {
                        return freeRes;
                    }
                }
                catch { }

                return "Bilgi: GEMINI_API_KEY bulunamadı. Gelişmiş yapay zeka iyileştirmesi için .env dosyasına anahtarınızı ekleyebilirsiniz.";
            }

            var prioritized = GetPrioritizedModels();
            string lastError = "";

            foreach (var modelResourceName in prioritized)
            {
                var attemptTimer = System.Diagnostics.Stopwatch.StartNew();
                string modelUrl = modelResourceName.StartsWith("models/") ? modelResourceName : $"models/{modelResourceName}";
                string uri = $"https://generativelanguage.googleapis.com/v1beta/{modelUrl}:generateContent?key={apiKey}";
                var requestBody = new { contents = new[] { new { parts = new[] { new { text = prompt } } } } };

                try
                {
                    using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(8));
                    var response = await HttpClient.PostAsync(uri, new StringContent(JsonSerializer.Serialize(requestBody), Encoding.UTF8, "application/json"), cts.Token);
                    string responseString = await response.Content.ReadAsStringAsync();

                    if (response.IsSuccessStatusCode)
                    {
                        using JsonDocument doc = JsonDocument.Parse(responseString);
                        var textObj = doc.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts")[0].GetProperty("text");
                        LogModelAttempt("text-improvement", modelResourceName, "success", attemptTimer.ElapsedMilliseconds);
                        string res = textObj.GetString()?.Trim() ?? originalText;
                        if (res.StartsWith("\"\"\"") && res.EndsWith("\"\"\"")) res = res[3..^3].Trim();
                        return res;
                    }
                    else
                    {
                        lastError = $"{modelResourceName}: {response.StatusCode} - {responseString}";
                        LogModelAttempt("text-improvement", modelResourceName, $"http-{(int)response.StatusCode}", attemptTimer.ElapsedMilliseconds);
                    }
                }
                catch (Exception ex)
                {
                    lastError = $"{modelResourceName}: {ex.Message}";
                    LogModelAttempt("text-improvement", modelResourceName, "exception", attemptTimer.ElapsedMilliseconds);
                }
            }

            // Otomatik Yedek: Tüm modeller hata verirse veya 503 olursa ücretsiz kural motoru devreye girsin
            try
            {
                string freeFallback = FreeTextImprover.Improve(originalText);
                if (originalText.Trim() != freeFallback.Trim())
                {
                    return freeFallback;
                }
            }
            catch { }

            return $"Hiçbir model yanıt vermedi.\n\nSon Hata:\n{lastError}";
        }

        public static Task<string> ImproveTextAsync(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return Task.FromResult(text);
            return Task.FromResult(FreeTextImprover.Improve(text));
        }

        public static async Task<string> TranslateTextAsync(string text, string targetLanguage = "en")
        {
            if (string.IsNullOrWhiteSpace(text)) return text;

            bool isFrench = targetLanguage.Equals("fr", StringComparison.OrdinalIgnoreCase);
            bool isDutch = targetLanguage.Equals("nl", StringComparison.OrdinalIgnoreCase);

            string provider = SettingsManager.Current.TranslationProvider ?? "free";
            if (provider.Equals("free", StringComparison.OrdinalIgnoreCase))
            {
                return await FreeTranslationService.TranslateAsync(text, isDutch ? "nl" : (isFrench ? "fr" : "en"));
            }

            string targetLangName = isDutch ? "Dutch (Flemish / Nederlands)" : (isFrench ? "French" : "English");
            string prompt = $"You are a translator. Analyze the language of the text between triple quotes below.\n" +
                $"- If the text is in Turkish, translate it into natural, fluent {targetLangName}.\n" +
                $"- If the text is in {targetLangName} (or any other language), translate it into natural, fluent Turkish.\n" +
                "Rules: Preserve the original meaning, tone and line breaks. Do not add explanations, notes or quotes. Return ONLY the translated text.\n" +
                $"Text:\n\"\"\"\n{text}\n\"\"\"";

            return await CallGeminiAsync(prompt, text);
        }

        public static Task<string> TranslateFrenchTextAsync(string text) => TranslateTextAsync(text, "fr");
        public static Task<string> TranslateDutchTextAsync(string text) => TranslateTextAsync(text, "nl");

        /// <summary>
        /// Metin Çeviri penceresi için seçili kaynak ve hedef diller arasında çeviri yapar.
        /// Ayarlarda Gemini seçili ve API anahtarı varsa Gemini kullanır, hata durumunda ücretsiz servise düşer.
        /// </summary>
        public static async Task<FreeTranslationService.DirectTranslationResult> TranslateDirectTextAsync(
            string text, string sourceLang, string targetLang)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return new FreeTranslationService.DirectTranslationResult { IsSuccess = true, TranslatedText = "" };
            }

            string normalizedSource = string.IsNullOrWhiteSpace(sourceLang) ? "auto" : sourceLang.ToLowerInvariant();
            string normalizedTarget = string.IsNullOrWhiteSpace(targetLang) ? "en" : targetLang.ToLowerInvariant();

            string provider = SettingsManager.Current.TranslationProvider ?? "free";
            if (provider.Equals("gemini", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(SettingsManager.Current.GeminiApiKey))
            {
                string sourceName = GetLanguageDisplayName(normalizedSource);
                string targetName = GetLanguageDisplayName(normalizedTarget);
                string sourceClause = normalizedSource.Equals("auto", StringComparison.OrdinalIgnoreCase)
                    ? "Detect the source language automatically and translate the text"
                    : $"Translate the text from {sourceName}";

                string prompt =
                    $"You are a professional translator. {sourceClause} into natural, fluent {targetName}.\n" +
                    "Rules: Preserve the original meaning, tone, paragraphs, and line breaks. " +
                    "Do not add explanations, notes, or surrounding quotes. Return ONLY the translated text.\n" +
                    $"Text:\n\"\"\"\n{text}\n\"\"\"";

                string geminiResult = await CallGeminiAsync(prompt, text);
                if (!string.IsNullOrWhiteSpace(geminiResult) &&
                    !geminiResult.StartsWith("Hiçbir model", StringComparison.OrdinalIgnoreCase) &&
                    !geminiResult.StartsWith("Bilgi:", StringComparison.OrdinalIgnoreCase))
                {
                    return new FreeTranslationService.DirectTranslationResult
                    {
                        IsSuccess = true,
                        TranslatedText = geminiResult,
                        DetectedSourceLanguage = normalizedSource.Equals("auto", StringComparison.OrdinalIgnoreCase) ? null : normalizedSource
                    };
                }
            }

            return await FreeTranslationService.TranslateDirectDetailedAsync(text, normalizedSource, normalizedTarget);
        }

        private static string GetLanguageDisplayName(string langCode) => langCode.ToLowerInvariant() switch
        {
            "tr" => "Turkish",
            "en" => "English",
            "fr" => "French",
            "nl" => "Dutch (Flemish / Nederlands)",
            "de" => "German",
            "es" => "Spanish",
            "it" => "Italian",
            "ru" => "Russian",
            "ar" => "Arabic",
            "pt" => "Portuguese",
            _ => langCode
        };
    }
}
