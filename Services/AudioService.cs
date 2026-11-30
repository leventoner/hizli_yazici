using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;
using Whisper.net;
using Whisper.net.Ggml;
using YaziciCS.Managers;

namespace YaziciCS.Services
{
    public static class AudioService
    {
        private static readonly System.Net.Http.HttpClient SharedClient = new System.Net.Http.HttpClient();
        private static CancellationTokenSource? _activeRecordingCts;
        private static readonly object _recordLock = new();

        private static WhisperFactory? _cachedWhisperFactory;
        private static string? _cachedWhisperModelPath;
        private static readonly object _whisperLock = new();

        public static event Action<float>? AudioLevelChanged;
        public static bool IsRecording { get; private set; } = false;

        public static void StopRecording()
        {
            lock (_recordLock)
            {
                if (IsRecording && _activeRecordingCts != null && !_activeRecordingCts.IsCancellationRequested)
                {
                    _activeRecordingCts.Cancel();
                }
            }
        }

        [DllImport("winmm.dll", EntryPoint = "mciSendStringA", CharSet = CharSet.Ansi, SetLastError = true, ExactSpelling = true)]
        private static extern int mciSendString(string lpstrCommand, StringBuilder? lpstrReturnString, int uReturnLength, IntPtr hwndCallback);

        public static async Task<bool> RecordAudioAsync(string tempFilePath, int durationSeconds = 600)
        {
            lock (_recordLock)
            {
                _activeRecordingCts?.Dispose();
                _activeRecordingCts = new CancellationTokenSource();
                IsRecording = true;
            }

            var token = _activeRecordingCts.Token;
            bool recordedWithNAudio = false;

            try
            {
                try
                {
                    recordedWithNAudio = await RecordWithNAudioAsync(tempFilePath, durationSeconds, token);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"NAudio recording failed, falling back to MCI: {ex.Message}");
                }

                if (!recordedWithNAudio)
                {
                    await RecordWithMciAsync(tempFilePath, durationSeconds, token);
                }
            }
            finally
            {
                lock (_recordLock)
                {
                    IsRecording = false;
                }
                AudioLevelChanged?.Invoke(0f);
            }

            return File.Exists(tempFilePath) && new FileInfo(tempFilePath).Length > 1000;
        }

        private static async Task<bool> RecordWithNAudioAsync(string tempFilePath, int durationSeconds, CancellationToken token)
        {
            WaveInEvent? waveIn = null;
            WaveFileWriter? writer = null;

            try
            {
                waveIn = new WaveInEvent
                {
                    WaveFormat = new WaveFormat(16000, 16, 1), // 16kHz, 16-bit Mono (Whisper uyumlu)
                    BufferMilliseconds = 50,  // Daha kısa buffer → daha sık veri toplama → daha pürüzsüz kayıt
                    DeviceNumber = 0          // Varsayılan mikrofon
                };

                writer = new WaveFileWriter(tempFilePath, waveIn.WaveFormat);

                waveIn.DataAvailable += (s, e) =>
                {
                    try
                    {
                        writer.Write(e.Buffer, 0, e.BytesRecorded);

                        // Canlı ses seviyesi ve frekans genliğini hesapla (0.0f - 1.0f)
                        float max = 0f;
                        for (int i = 0; i + 1 < e.BytesRecorded; i += 2)
                        {
                            short sample = (short)(e.Buffer[i] | (e.Buffer[i + 1] << 8));
                            float abs = Math.Abs(sample / 32768f);
                            if (abs > max) max = abs;
                        }
                        AudioLevelChanged?.Invoke(max);
                    }
                    catch { }
                };

                waveIn.StartRecording();

                int delayMs = 100;
                int totalSteps = (durationSeconds * 1000) / delayMs;

                for (int i = 0; i < totalSteps; i++)
                {
                    if (token.IsCancellationRequested) break;
                    await Task.Delay(delayMs);
                }

                waveIn.StopRecording();
                await Task.Delay(100);

                writer.Flush();
                writer.Dispose();
                writer = null;

                waveIn.Dispose();
                waveIn = null;

                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"RecordWithNAudioAsync error: {ex.Message}");
                return false;
            }
            finally
            {
                writer?.Dispose();
                waveIn?.Dispose();
            }
        }

        private static async Task RecordWithMciAsync(string tempFilePath, int durationSeconds, CancellationToken token)
        {
            try
            {
                mciSendString("close recsound", null, 0, IntPtr.Zero);
                mciSendString("open new Type waveaudio Alias recsound", null, 0, IntPtr.Zero);
                mciSendString("set recsound bitspersample 16 samplespersec 16000 channels 1 alignment 2", null, 0, IntPtr.Zero);
                mciSendString("record recsound", null, 0, IntPtr.Zero);

                int delayMs = 100;
                int totalSteps = (durationSeconds * 1000) / delayMs;

                for (int i = 0; i < totalSteps; i++)
                {
                    if (token.IsCancellationRequested) break;
                    await Task.Delay(delayMs);
                }

                mciSendString("stop recsound", null, 0, IntPtr.Zero);
                mciSendString($"save recsound \"{tempFilePath}\"", null, 0, IntPtr.Zero);
                mciSendString("close recsound", null, 0, IntPtr.Zero);
            }
            catch (Exception ex)
            {
                Console.WriteLine("RecordWithMciAsync error: " + ex.Message);
            }
        }

        public static void ReleaseLocalModel()
        {
            lock (_whisperLock)
            {
                try { _cachedWhisperFactory?.Dispose(); } catch { }
                _cachedWhisperFactory = null;
                _cachedWhisperModelPath = null;
            }
        }

        public static async Task<string> TranscribeAudioAsync(string filePath, string? languageOverride = null)
        {
            await Task.Delay(150);

            if (!File.Exists(filePath)) return "Hata: Kayıt dosyası bulunamadı.";

            var fileInfo = new FileInfo(filePath);
            if (fileInfo.Length < 1000)
            {
                return "Ses algılanamadı (Kayıt çok kısa veya mikrofon sessiz).";
            }

            string sttLanguage = string.IsNullOrWhiteSpace(languageOverride)
                ? (SettingsManager.Current.SttLanguage ?? "tr")
                : languageOverride.Trim().ToLowerInvariant();

            // Ses ön işleme: yüksek geçiren filtre (dip gürültü temizleme), baş/son sessizlik kırpma ve ses seviyesi normalizasyonu
            bool hasSpeech;
            if (SettingsManager.Current.SttAutoImprove)
            {
                hasSpeech = await Task.Run(() => PreprocessWavInPlace(filePath));
                if (!hasSpeech)
                {
                    return "Ses algılanamadı (Mikrofon çok sessiz veya konuşma tespit edilemedi).";
                }
            }
            else
            {
                float avgLevel = AnalyzeAudioLevel(filePath);
                if (avgLevel < 50)
                {
                    return "Ses algılanamadı (Mikrofon çok sessiz veya kapalı — mikrofon ayarlarını kontrol edin).";
                }
            }

            string provider = SettingsManager.Current.SttProvider ?? "local";

            if (provider.Equals("gemini", StringComparison.OrdinalIgnoreCase))
            {
                // Gemini modunda lokal Whisper modelini RAM'de tutma
                ReleaseLocalModel();

                string geminiResult = await TranscribeWithGeminiAsync(filePath, sttLanguage);
                if (!IsTranscriptionError(geminiResult))
                {
                    return PostProcessTranscription(geminiResult, sttLanguage);
                }

                // Yalnızca kullanıcı açıkça lokal yedeği açtıysa Whisper'a düş (yavaş PC'yi koru)
                if (SettingsManager.Current.SttFallbackToLocal)
                {
                    ActionHandler.ShowNotification?.Invoke("Bilgi", "Gemini yanıt vermedi, lokal Whisper deneniyor...", "#3498db");
                    string localFallback = await TranscribeWithWhisperAsync(filePath, sttLanguage);
                    return IsTranscriptionError(localFallback)
                        ? localFallback
                        : PostProcessTranscription(localFallback, sttLanguage);
                }

                return geminiResult;
            }

            string whisperResult = await TranscribeWithWhisperAsync(filePath, sttLanguage);
            return IsTranscriptionError(whisperResult)
                ? whisperResult
                : PostProcessTranscription(whisperResult, sttLanguage);
        }

        public static bool IsTranscriptionError(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return true;
            return text.StartsWith("Hata", StringComparison.OrdinalIgnoreCase) ||
                   text.StartsWith("API Hatası", StringComparison.OrdinalIgnoreCase) ||
                   text.StartsWith("Bağlantı", StringComparison.OrdinalIgnoreCase) ||
                   text.StartsWith("Ses algılanamadı", StringComparison.OrdinalIgnoreCase) ||
                   text.StartsWith("Ses anlaşılamadı", StringComparison.OrdinalIgnoreCase) ||
                   text.StartsWith("Lokal Ses Tanıma Hatası", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Hafif PCM ses ön işleme (16kHz 16-bit Mono WAV):
        /// 1) 80Hz yüksek geçiren filtre ile dip uğultu/fan gürültüsünü temizler
        /// 2) Baştaki ve sondaki sessizliği güvenli pay bırakarak kırpar (daha hızlı yükleme, daha az halüsinasyon)
        /// 3) Düşük mikrofon sesini otomatik normalize eder
        /// </summary>
        private static bool PreprocessWavInPlace(string filePath)
        {
            try
            {
                WaveFormat format;
                short[] samples;

                using (var reader = new WaveFileReader(filePath))
                {
                    format = reader.WaveFormat;
                    if (format.BitsPerSample != 16 || format.Channels != 1)
                    {
                        return AnalyzeAudioLevel(filePath) >= 50;
                    }

                    int sampleCount = (int)(reader.Length / 2);
                    if (sampleCount < 400) return false;

                    byte[] rawBytes = new byte[sampleCount * 2];
                    int read = reader.Read(rawBytes, 0, rawBytes.Length);
                    sampleCount = read / 2;
                    samples = new short[sampleCount];
                    Buffer.BlockCopy(rawBytes, 0, samples, 0, sampleCount * 2);
                }

                int n = samples.Length;
                float[] work = new float[n];

                // 1) 80Hz 1. derece High-Pass filtre (DC offset + düşük frekanslı uğultu temizleme)
                float dt = 1.0f / format.SampleRate;
                float rc = 1.0f / (2.0f * MathF.PI * 80.0f);
                float alpha = rc / (rc + dt);

                float prevIn = 0f;
                float prevOut = 0f;
                float maxAbs = 0f;
                double totalSumSq = 0;

                for (int i = 0; i < n; i++)
                {
                    float x = samples[i] / 32768f;
                    float y = alpha * (prevOut + x - prevIn);
                    prevIn = x;
                    prevOut = y;
                    work[i] = y;

                    float a = MathF.Abs(y);
                    if (a > maxAbs) maxAbs = a;
                    totalSumSq += (double)y * y;
                }

                float overallRms = MathF.Sqrt((float)(totalSumSq / n));

                // Yalnızca gerçekten tamamen sessiz/kapalı mikrofon kayıtlarını reddet
                if (maxAbs < 0.003f && overallRms < 0.0012f) return false;

                // 2) Baş ve son sessizliği kırp (20ms çerçevelerle, tıklama/tuş sesine dayanıklı yüzdelik eşik)
                int frameSize = Math.Max(1, format.SampleRate / 50); // 20ms = 320 örnek
                int frameCount = (n + frameSize - 1) / frameSize;
                float[] frameRms = new float[frameCount];

                for (int f = 0; f < frameCount; f++)
                {
                    int start = f * frameSize;
                    int end = Math.Min(n, start + frameSize);
                    double sumSq = 0;
                    for (int i = start; i < end; i++)
                    {
                        sumSq += work[i] * work[i];
                    }
                    frameRms[f] = MathF.Sqrt((float)(sumSq / (end - start)));
                }

                // Tekil klavye/fare tıklamasının tüm konuşmayı kırpmasını önlemek için
                // maxAbs yerine 15. ve 90. yüzdelik çerçeve RMS değerlerini kullan
                float[] sortedRms = new float[frameCount];
                Array.Copy(frameRms, sortedRms, frameCount);
                Array.Sort(sortedRms);
                float p15Rms = sortedRms[Math.Min(frameCount - 1, (int)(frameCount * 0.15f))];
                float p90Rms = sortedRms[Math.Min(frameCount - 1, (int)(frameCount * 0.90f))];

                float rmsThreshold = MathF.Max(p15Rms * 2.2f, p90Rms * 0.15f);
                rmsThreshold = Math.Clamp(rmsThreshold, 0.002f, 0.02f);

                int firstActive = -1;
                int lastActive = -1;

                for (int f = 0; f < frameCount; f++)
                {
                    if (frameRms[f] >= rmsThreshold)
                    {
                        if (firstActive < 0) firstActive = f * frameSize;
                        lastActive = Math.Min(n, (f + 1) * frameSize);
                    }
                }

                int trimStart;
                int trimEnd;
                if (firstActive < 0 || lastActive <= firstActive)
                {
                    // Kısık sesli kayıtta aktif çerçeve yakalanamasa bile kaydı çöpe atma, tamamını koru
                    trimStart = 0;
                    trimEnd = n;
                }
                else
                {
                    // Konuşma başı ve sonu kesilmesin diye güvenli tampon (250ms baş, 320ms son)
                    int padStart = format.SampleRate / 4;
                    int padEnd = (int)(format.SampleRate * 0.32f);
                    trimStart = Math.Max(0, firstActive - padStart);
                    trimEnd = Math.Min(n, lastActive + padEnd);
                    if (trimEnd - trimStart < format.SampleRate / 4)
                    {
                        trimStart = 0;
                        trimEnd = n;
                    }
                }

                int trimmedLen = trimEnd - trimStart;
                if (trimmedLen < 400) return false;

                // 3) Kırpılmış bölümde tepe normalizasyonu (hedef tepe: 0.85, max kazanç: 8x)
                float trimmedPeak = 0f;
                for (int i = trimStart; i < trimEnd; i++)
                {
                    float a = MathF.Abs(work[i]);
                    if (a > trimmedPeak) trimmedPeak = a;
                }

                float gain = 1.0f;
                if (trimmedPeak > 0.005f && trimmedPeak < 0.85f)
                {
                    gain = MathF.Min(8.0f, 0.85f / trimmedPeak);
                }

                short[] outSamples = new short[trimmedLen];
                for (int i = 0; i < trimmedLen; i++)
                {
                    float v = work[trimStart + i] * gain;
                    if (v > 0.99f) v = 0.99f;
                    else if (v < -0.99f) v = -0.99f;
                    outSamples[i] = (short)(v * 32767f);
                }

                string tempOut = filePath + ".clean.wav";
                using (var writer = new WaveFileWriter(tempOut, format))
                {
                    byte[] outBytes = new byte[outSamples.Length * 2];
                    Buffer.BlockCopy(outSamples, 0, outBytes, 0, outBytes.Length);
                    writer.Write(outBytes, 0, outBytes.Length);
                }

                File.Move(tempOut, filePath, overwrite: true);
                return true;
            }
            catch
            {
                return AnalyzeAudioLevel(filePath) >= 50;
            }
        }

        /// <summary>
        /// Transkripsiyon sonrası temizlik ve otomatik Türkçe imla/noktalama düzeltmesi.
        /// </summary>
        private static string PostProcessTranscription(string rawText, string sttLanguage)
        {
            if (string.IsNullOrWhiteSpace(rawText)) return rawText;

            string cleaned = rawText.Trim();

            // Olası kod bloğu veya sarmalayıcı tırnakları temizle
            if (cleaned.StartsWith("```") && cleaned.EndsWith("```"))
            {
                cleaned = cleaned.Trim('`').Trim();
            }
            if (cleaned.Length >= 2 &&
                ((cleaned.StartsWith("\"") && cleaned.EndsWith("\"")) ||
                 (cleaned.StartsWith("“") && cleaned.EndsWith("”"))))
            {
                cleaned = cleaned[1..^1].Trim();
            }

            // Çoklu boşlukları tek boşluğa indir
            cleaned = System.Text.RegularExpressions.Regex.Replace(cleaned, @"[ \t]{2,}", " ").Trim();

            // Not: Whisper ve Gemini zaten doğrudan Türkçe UTF-8 karakterler ürettiği için
            // burada Deasciifier/FreeTextImprover çalıştırmıyoruz (aksan/kısaltma bozulmalarını önler).
            return cleaned;
        }

        /// <summary>
        /// WAV dosyasının ortalama ses seviyesini (RMS) analiz eder.
        /// Sessiz kayıtları erken tespit etmek için kullanılır.
        /// </summary>
        private static float AnalyzeAudioLevel(string filePath)
        {
            try
            {
                using var reader = new WaveFileReader(filePath);
                long totalSamples = 0;
                double sumSquares = 0;

                // En fazla ilk 5 saniyelik veriyi analiz et (performans için)
                int bytesPerSample = reader.WaveFormat.BitsPerSample / 8;
                int maxBytes = reader.WaveFormat.SampleRate * 5 * bytesPerSample * reader.WaveFormat.Channels;
                byte[] buffer = new byte[4096];
                int totalBytesRead = 0;

                while (totalBytesRead < maxBytes)
                {
                    int bytesRead = reader.Read(buffer, 0, buffer.Length);
                    if (bytesRead == 0) break;
                    totalBytesRead += bytesRead;

                    for (int i = 0; i + 1 < bytesRead; i += 2)
                    {
                        short sample = (short)(buffer[i] | (buffer[i + 1] << 8));
                        sumSquares += (double)sample * sample;
                        totalSamples++;
                    }
                }

                if (totalSamples == 0) return 0;
                return (float)Math.Sqrt(sumSquares / totalSamples);
            }
            catch
            {
                return float.MaxValue; // Analiz başarısızsa kayda devam et
            }
        }

        // Türkçe için Whisper başlangıç prompt'u — model için dil bağlamı sağlar
        private const string TurkishInitialPrompt =
            "Bu ses kaydı Türkçe konuşma içermektedir. " +
            "Türkçe kelimeler: merhaba, evet, hayır, tamam, lütfen, teşekkür ederim.";

        public static async Task<string> TranscribeWithWhisperAsync(string filePath, string sttLanguage = "tr")
        {
            try
            {
                string modelPath = await EnsureWhisperModelExistsAsync();
                if (string.IsNullOrEmpty(modelPath) || !File.Exists(modelPath))
                {
                    return "Hata: Lokal Whisper ses tanıma modeli yüklenemedi.";
                }

                WhisperFactory factory;
                lock (_whisperLock)
                {
                    if (_cachedWhisperFactory == null || _cachedWhisperModelPath != modelPath)
                    {
                        _cachedWhisperFactory?.Dispose();
                        _cachedWhisperFactory = WhisperFactory.FromPath(modelPath);
                        _cachedWhisperModelPath = modelPath;
                    }
                    factory = _cachedWhisperFactory;
                }

                var builder = factory.CreateBuilder()
                    .WithNoSpeechThreshold(0.5f)
                    .WithTemperature(0.0f);

                if (string.IsNullOrWhiteSpace(sttLanguage) || sttLanguage.Equals("auto", StringComparison.OrdinalIgnoreCase))
                {
                    builder.WithLanguage("auto");
                }
                else
                {
                    builder.WithLanguage(sttLanguage);
                    if (sttLanguage.Equals("tr", StringComparison.OrdinalIgnoreCase))
                    {
                        builder.WithPrompt(TurkishInitialPrompt);
                    }
                }

                using var processor = builder.Build();

                var sb = new StringBuilder();
                using (var fileStream = File.OpenRead(filePath))
                {
                    await foreach (var segment in processor.ProcessAsync(fileStream))
                    {
                        string segText = segment.Text?.Trim() ?? "";

                        // Whisper'ın sık ürettiği sahte/gürültü segmentlerini filtrele
                        if (string.IsNullOrWhiteSpace(segText)) continue;
                        if (IsWhisperHallucination(segText)) continue;

                        sb.Append(segText).Append(' ');
                    }
                }

                string transcribed = sb.ToString().Trim();
                if (string.IsNullOrWhiteSpace(transcribed))
                {
                    return "Ses algılanamadı (Konuşma net anlaşılamadı veya mikrofon sessiz).";
                }

                return transcribed;
            }
            catch (Exception ex)
            {
                return "Lokal Ses Tanıma Hatası: " + ex.Message;
            }
        }

        /// <summary>
        /// Whisper'ın sessizlikte veya gürültülü ortamda ürettiği
        /// yaygın halüsinasyon kalıplarını tespit eder.
        /// </summary>
        private static bool IsWhisperHallucination(string text)
        {
            // Tamamı noktalama/boşluk mı?
            if (text.All(c => char.IsPunctuation(c) || char.IsWhiteSpace(c))) return true;

            // Whisper'ın sessizlikte ürettiği bilinen sahte Türkçe/İngilizce ifadeler
            string[] knownHallucinations =
            {
                "teşekkür ederim.", "teşekkürler.", "altyazı:", "altyazılar",
                "thanks for watching", "thank you for watching", "subtitles by",
                "www.", ".com", "çeviri:", "[müzik]", "[music]", "(müzik)",
                "subscribe", "abone ol"
            };

            string lower = text.ToLowerInvariant().Trim();
            foreach (var h in knownHallucinations)
            {
                if (lower == h || lower == h.TrimEnd('.')) return true;
            }

            return false;
        }

        private static async Task<string> EnsureWhisperModelExistsAsync()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string appDataModels = Path.Combine(appData, "HizliYazici", "models");
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string cwd = Directory.GetCurrentDirectory();

            // Model kalite sırası: small > base > tiny (small = en iyi Türkçe tanıma, ~242MB)
            var modelPriority = new[]
            {
                ("ggml-small.bin", 200_000_000L, GgmlType.Small),
                ("ggml-base.bin",   70_000_000L, GgmlType.Base),
                ("ggml-tiny.bin",   10_000_000L, GgmlType.Tiny),
            };

            // Önce mevcut modelleri ara (kalite sırasına göre)
            foreach (var (fileName, minSize, _) in modelPriority)
            {
                string[] searchPaths =
                {
                    Path.Combine(baseDir, "models", fileName),
                    Path.Combine(cwd, "models", fileName),
                    Path.Combine(appDataModels, fileName),
                };
                foreach (var path in searchPaths)
                {
                    if (File.Exists(path) && new FileInfo(path).Length > minSize)
                        return path;
                }
            }

            // Hiç model yoksa: small'ı indir (en iyi Türkçe kalitesi)
            Directory.CreateDirectory(appDataModels);
            string targetPath = Path.Combine(appDataModels, "ggml-small.bin");

            try
            {
                ActionHandler.ShowNotification?.Invoke(
                    "İndiriliyor",
                    "Türkçe için daha iyi Whisper modeli indiriliyor (~242MB, bir defalık)...",
                    "#9b59b6");
                using var modelStream = await WhisperGgmlDownloader.Default.GetGgmlModelAsync(GgmlType.Small);
                using var fileStream = File.OpenWrite(targetPath);
                await modelStream.CopyToAsync(fileStream);
                return targetPath;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Small model download error: {ex.Message}");

                // Small indirilemezse tiny'i dene (fallback)
                string tinyPath = Path.Combine(appDataModels, "ggml-tiny.bin");
                try
                {
                    ActionHandler.ShowNotification?.Invoke(
                        "İndiriliyor",
                        "Yedek Whisper modeli indiriliyor (~75MB)...",
                        "#e67e22");
                    using var tinyStream = await WhisperGgmlDownloader.Default.GetGgmlModelAsync(GgmlType.Tiny);
                    using var tinyFile = File.OpenWrite(tinyPath);
                    await tinyStream.CopyToAsync(tinyFile);
                    return tinyPath;
                }
                catch (Exception ex2)
                {
                    Console.WriteLine($"Tiny model download error: {ex2.Message}");
                    return "";
                }
            }
        }

        public static async Task<string> TranscribeWithGeminiAsync(string filePath, string sttLanguage = "tr")
        {
            string apiKey = SettingsManager.Current.GeminiApiKey;
            if (string.IsNullOrEmpty(apiKey)) return "Hata: Gemini API anahtarı bulunamadı (.env dosyasını kontrol edin).";

            var prioritized = TextService.GetPrioritizedAudioModels();

            string langPrompt = sttLanguage.ToLowerInvariant() switch
            {
                "tr" =>
                    "Bu ses kaydındaki Türkçe konuşmayı yüksek doğrulukla, eksiksiz ve doğal imla/noktalama kurallarına uygun olarak metne çevir. " +
                    "Türkçe harfleri (ç, ğ, ı, İ, ö, ş, ü), ekleri ve özel isimleri doğru yaz. " +
                    "SADECE konuşulan metni döndür; açıklama, tırnak işareti, zaman damgası veya ek yorum ekleme. " +
                    "Eğer anlamlı bir konuşma yoksa boş metin döndür.",
                "en" =>
                    "Transcribe the spoken English audio accurately with natural punctuation and capitalization. " +
                    "Return ONLY the transcribed text without quotes, labels, or explanations. If there is no speech, return empty text.",
                "fr" =>
                    "Transcris fidèlement l'audio en français avec la ponctuation et les accents appropriés. " +
                    "Retourne UNIQUEMENT le texte transcrit sans guillemets ni explications.",
                "nl" =>
                    "Transcribeer de gesproken Nederlandse audio nauwkeurig met correcte interpunctie en spelling. " +
                    "Geef ALLEEN de getranscribeerde tekst terug zonder aanhalingstekens of uitleg.",
                _ =>
                    "Detect the spoken language automatically and transcribe the audio accurately in its original language with proper spelling and punctuation. " +
                    "Return ONLY the transcribed text without quotes, labels, or explanations. If there is no speech, return empty text."
            };

            try
            {
                byte[] audioData = await File.ReadAllBytesAsync(filePath);
                string base64Audio = Convert.ToBase64String(audioData);
                string lastError = "";

                foreach (var modelResourceName in prioritized)
                {
                    string modelUrl = modelResourceName.StartsWith("models/") ? modelResourceName : $"models/{modelResourceName}";
                    string uri = $"https://generativelanguage.googleapis.com/v1beta/{modelUrl}:generateContent?key={apiKey}";

                    var requestBody = new
                    {
                        contents = new[]
                        {
                            new
                            {
                                parts = new object[]
                                {
                                    new { inlineData = new { mimeType = "audio/wav", data = base64Audio } },
                                    new { text = langPrompt }
                                }
                            }
                        },
                        generationConfig = new
                        {
                            temperature = 0.0,
                            topP = 1.0,
                            topK = 1
                        }
                    };

                    var attemptTimer = System.Diagnostics.Stopwatch.StartNew();
                    try
                    {
                        string jsonBody = System.Text.Json.JsonSerializer.Serialize(requestBody);
                        var content = new System.Net.Http.StringContent(jsonBody, Encoding.UTF8, "application/json");
                        using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15));
                        var response = await SharedClient.PostAsync(uri, content, cts.Token);
                        string respText = await response.Content.ReadAsStringAsync();

                        if (response.IsSuccessStatusCode)
                        {
                            using var doc = System.Text.Json.JsonDocument.Parse(respText);
                            var root = doc.RootElement;
                            if (root.TryGetProperty("candidates", out var candidates) && candidates.GetArrayLength() > 0)
                            {
                                var cand = candidates[0];
                                if (cand.TryGetProperty("content", out var cont) &&
                                    cont.TryGetProperty("parts", out var parts) &&
                                    parts.GetArrayLength() > 0 &&
                                    parts[0].TryGetProperty("text", out var txtEl))
                                {
                                    TextService.LogModelAttempt("speech-transcription", modelResourceName, "success", attemptTimer.ElapsedMilliseconds);
                                    string result = txtEl.GetString()?.Trim() ?? "";
                                    return string.IsNullOrWhiteSpace(result)
                                        ? "Ses algılanamadı (Konuşma tespit edilemedi)."
                                        : result;
                                }
                            }
                            TextService.LogModelAttempt("speech-transcription", modelResourceName, "empty", attemptTimer.ElapsedMilliseconds);
                            lastError = $"{modelResourceName}: boş yanıt";
                        }
                        else
                        {
                            TextService.LogModelAttempt("speech-transcription", modelResourceName, $"http-{(int)response.StatusCode}", attemptTimer.ElapsedMilliseconds);
                            lastError = $"{modelResourceName}: HTTP {(int)response.StatusCode}";
                        }
                    }
                    catch (Exception ex)
                    {
                        TextService.LogModelAttempt("speech-transcription", modelResourceName, "exception", attemptTimer.ElapsedMilliseconds);
                        lastError = $"{modelResourceName}: {ex.Message}";
                    }
                }

                return $"Ses anlaşılamadı (Gemini yanıt vermedi: {lastError}).";
            }
            catch (Exception ex)
            {
                return "Hata: " + ex.Message;
            }
        }
    }
}
