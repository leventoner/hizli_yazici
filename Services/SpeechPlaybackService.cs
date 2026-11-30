using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;

namespace YaziciCS.Services
{
    /// <summary>
    /// Hafif, arka plan thread'inde çalışan NAudio tabanlı telaffuz oynatıcı.
    /// WPF MediaPlayer / WMP yerine doğrudan bellekten Mp3FileReader + WaveOutEvent kullanır;
    /// UI thread'ini bloke etmez, diske geçici dosya yazmaz ve minimum CPU/RAM tüketir.
    /// </summary>
    public static class SpeechPlaybackService
    {
        private static readonly HttpClient HttpClient = new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectTimeout = TimeSpan.FromSeconds(5)
        })
        {
            Timeout = TimeSpan.FromSeconds(8)
        };

        private static readonly object PlayLock = new();
        private static readonly ConcurrentDictionary<string, byte[]> AudioCache = new();

        private static CancellationTokenSource? _activeCts;
        private static WaveOutEvent? _activeOutput;
        private static WaveStream? _activeReader;
        private static MemoryStream? _activeStream;

        static SpeechPlaybackService()
        {
            HttpClient.DefaultRequestHeaders.TryAddWithoutValidation(
                "User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36");
        }

        public static async Task<bool> SpeakAsync(string text, string langCode, string? directAudioUrl = null)
        {
            if (string.IsNullOrWhiteSpace(text) && string.IsNullOrWhiteSpace(directAudioUrl))
                return false;

            CancellationToken token;
            lock (PlayLock)
            {
                StopInternal();
                _activeCts = new CancellationTokenSource();
                token = _activeCts.Token;
            }

            try
            {
                string trimmed = (text ?? "").Trim();
                if (trimmed.Length > 180)
                {
                    trimmed = trimmed[..180];
                }

                string lang = string.IsNullOrWhiteSpace(langCode) || langCode.Equals("auto", StringComparison.OrdinalIgnoreCase)
                    ? "en"
                    : langCode.ToLowerInvariant();

                string url = !string.IsNullOrWhiteSpace(directAudioUrl)
                    ? directAudioUrl!
                    : $"https://translate.google.com/translate_tts?ie=UTF-8&client=tw-ob&tl={Uri.EscapeDataString(lang)}&q={Uri.EscapeDataString(trimmed)}";

                if (!AudioCache.TryGetValue(url, out byte[]? audioBytes))
                {
                    using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                    linkedCts.CancelAfter(TimeSpan.FromSeconds(7));

                    audioBytes = await HttpClient.GetByteArrayAsync(url, linkedCts.Token).ConfigureAwait(false);
                    if (audioBytes.Length < 128) return false;

                    if (AudioCache.Count >= 24)
                    {
                        AudioCache.Clear();
                    }
                    AudioCache[url] = audioBytes;
                }

                if (token.IsCancellationRequested) return false;

                await Task.Run(() => PlayMp3Bytes(audioBytes, token), token).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch
            {
                return false;
            }
        }

        private static void PlayMp3Bytes(byte[] mp3Bytes, CancellationToken token)
        {
            if (token.IsCancellationRequested) return;

            MemoryStream? memStream = null;
            WaveStream? reader = null;
            WaveOutEvent? output = null;

            try
            {
                memStream = new MemoryStream(mp3Bytes, writable: false);
                reader = new Mp3FileReader(memStream);
                output = new WaveOutEvent { DesiredLatency = 120 };
                output.Init(reader);

                lock (PlayLock)
                {
                    if (token.IsCancellationRequested)
                    {
                        output.Dispose();
                        reader.Dispose();
                        memStream.Dispose();
                        return;
                    }

                    DisposePlaybackOnly();
                    _activeStream = memStream;
                    _activeReader = reader;
                    _activeOutput = output;
                }

                var capturedOutput = output;
                output.PlaybackStopped += (s, e) =>
                {
                    lock (PlayLock)
                    {
                        if (ReferenceEquals(_activeOutput, capturedOutput))
                        {
                            DisposePlaybackOnly();
                        }
                    }
                };

                output.Play();
            }
            catch
            {
                try { output?.Dispose(); } catch { }
                try { reader?.Dispose(); } catch { }
                try { memStream?.Dispose(); } catch { }
            }
        }

        public static void Stop()
        {
            lock (PlayLock)
            {
                StopInternal();
            }
        }

        private static void StopInternal()
        {
            try { _activeCts?.Cancel(); } catch { }
            try { _activeCts?.Dispose(); } catch { }
            _activeCts = null;

            DisposePlaybackOnly();
        }

        private static void DisposePlaybackOnly()
        {
            try { _activeOutput?.Stop(); } catch { }
            try { _activeOutput?.Dispose(); } catch { }
            _activeOutput = null;

            try { _activeReader?.Dispose(); } catch { }
            _activeReader = null;

            try { _activeStream?.Dispose(); } catch { }
            _activeStream = null;
        }
    }
}
