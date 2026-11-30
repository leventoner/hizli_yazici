using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Forms;
using YaziciCS.Managers;
using YaziciCS.UI;
using Application = System.Windows.Application;

namespace YaziciCS
{
    public partial class App : Application
    {
        private const string SingleInstanceMutexName = "Local\\HizliYazici_SingleInstance_Mutex";
        private const string ExitPreviousEventName = "Local\\HizliYazici_ExitPrevious_Event";

        private Mutex? singleInstanceMutex;
        private EventWaitHandle? exitPreviousEvent;
        private CancellationTokenSource? exitListenerCts;
        private NotifyIcon? notifyIcon;
        private FloatingMenu? floatingMenu;
        private SettingsWindow? settingsWindow;
        private TranslationResultWindow? translationResultWindow;
        private DictionaryWindow? dictionaryWindow;
        private TextTranslateWindow? textTranslateWindow;
        private VoiceRecordingWindow? voiceRecordingWindow;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            if (!AcquireSingleInstanceLock())
            {
                Shutdown();
                return;
            }

            StartExitSignalListener();

            CrashLogger.Initialize();
            SettingsManager.Load();

            // Setup Voice Recording, Dictionary & Text Translate UI handlers
            ActionHandler.OpenVoiceRecordingUI = () => OpenVoiceRecording();
            ActionHandler.OpenDictionaryUI = (word, src, trg) => OpenDictionary(word, src, trg);
            ActionHandler.OpenTextTranslateUI = (text, src, trg) => OpenTextTranslate(text, src, trg);

            // Setup Notification handler
            ActionHandler.ShowNotification = (title, msg, color) =>
            {
                Dispatcher.Invoke(() =>
                {
                    var notif = new NotificationWindow(title, msg, color);
                    notif.Show();
                });
            };

            // Setup Translation Result Window handler (centered, dynamic sizing, selectable & copyable).
            // Only ONE result window is allowed at a time. Reuse the existing window if open,
            // otherwise create a new one. When closed, clear the reference so a new one can be created.
            ActionHandler.ShowTranslationResult = (originalText, translatedText, langPair) =>
            {
                Dispatcher.Invoke(() =>
                {
                    if (translationResultWindow == null || !translationResultWindow.IsLoaded)
                    {
                        translationResultWindow = new TranslationResultWindow(originalText, translatedText, langPair);
                        translationResultWindow.Closed += (s, e) => translationResultWindow = null;
                        translationResultWindow.Show();
                    }
                    else
                    {
                        translationResultWindow.UpdateContent(originalText, translatedText, langPair);
                        translationResultWindow.Activate();
                    }
                });
            };

            // Floating Menu
            floatingMenu = new FloatingMenu();

            // Selection manager
            SelectionManager.Initialize(floatingMenu);

            // Global Hotkeys
            GlobalHotkeyManager.Initialize();

            // System Tray
            SetupSystemTray();

            // Kullanıcıya uygulamanın arka planda hazır olduğunu bildiren kısa bildirim
            ActionHandler.ShowNotification?.Invoke(
                SettingsManager.Current.ProgramName,
                "Arka planda hazır (Sistem tepsisinde aktif).",
                SettingsManager.Current.ColorTheme);
        }

        private bool AcquireSingleInstanceLock()
        {
            singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out bool createdNew);
            if (createdNew)
            {
                return true;
            }

            // Eski bir örnek zaten arka planda çalışıyorsa (örn. önceki dotnet run),
            // sessizce kapanmak yerine eski örneğe düzgün çıkış sinyali gönder ve devral.
            try
            {
                if (EventWaitHandle.TryOpenExisting(ExitPreviousEventName, out var existingEvent))
                {
                    using (existingEvent)
                    {
                        existingEvent.Set();
                    }
                }
            }
            catch { }

            try
            {
                if (singleInstanceMutex.WaitOne(TimeSpan.FromSeconds(2.5)))
                {
                    return true;
                }
            }
            catch (AbandonedMutexException)
            {
                return true;
            }
            catch { }

            singleInstanceMutex.Dispose();
            singleInstanceMutex = null;
            return false;
        }

        private void StartExitSignalListener()
        {
            try
            {
                exitListenerCts = new CancellationTokenSource();
                exitPreviousEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitPreviousEventName);
                var token = exitListenerCts.Token;
                var waitHandles = new WaitHandle[] { exitPreviousEvent, token.WaitHandle };

                var listenerThread = new Thread(() =>
                {
                    try
                    {
                        int idx = WaitHandle.WaitAny(waitHandles);
                        if (idx == 0 && !token.IsCancellationRequested)
                        {
                            Dispatcher.BeginInvoke(() => ExitApplication());
                        }
                    }
                    catch { }
                })
                {
                    IsBackground = true,
                    Name = "SingleInstanceExitListener"
                };
                listenerThread.Start();
            }
            catch { }
        }

        private void SetupSystemTray()
        {
            notifyIcon = new NotifyIcon();
            notifyIcon.Icon = GetAppIcon();
            notifyIcon.Text = TruncateTrayText(SettingsManager.Current.ProgramName);
            notifyIcon.Visible = true;

            var contextMenu = new ContextMenuStrip();
            contextMenu.Items.Add("🌐 Metin Çeviri", null, (s, e) => OpenTextTranslate());
            contextMenu.Items.Add("📖 Sözlük & Anlam Arama", null, (s, e) => OpenDictionary());
            contextMenu.Items.Add("🎙️ Sesle Yaz (Ctrl+Shift+Y)", null, (s, e) => OpenVoiceRecording());
            contextMenu.Items.Add(new ToolStripSeparator());
            contextMenu.Items.Add("⚙️ Ayarlar", null, (s, e) => OpenSettings());
            contextMenu.Items.Add(new ToolStripSeparator());
            contextMenu.Items.Add("❌ Çıkış", null, (s, e) => ExitApplication());

            notifyIcon.ContextMenuStrip = contextMenu;
            notifyIcon.DoubleClick += (s, e) => ShowTrayContextMenu();
        }

        private void ShowTrayContextMenu()
        {
            if (notifyIcon == null) return;
            try
            {
                var showMethod = typeof(NotifyIcon).GetMethod(
                    "ShowContextMenu",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                if (showMethod != null)
                {
                    showMethod.Invoke(notifyIcon, null);
                    return;
                }
            }
            catch { }

            notifyIcon.ContextMenuStrip?.Show(System.Windows.Forms.Cursor.Position);
        }

        private Icon GetAppIcon()
        {
            try
            {
                // 1. Output directory (BaseDirectory)
                string iconPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "icon.ico");
                if (File.Exists(iconPath))
                {
                    return new Icon(iconPath);
                }

                // 2. Current working directory
                string cwdPath = Path.Combine(Directory.GetCurrentDirectory(), "icon.ico");
                if (File.Exists(cwdPath))
                {
                    return new Icon(cwdPath);
                }

                // 3. Project root during development (relative to bin/Debug/...)
                string devPath = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "icon.ico"));
                if (File.Exists(devPath))
                {
                    return new Icon(devPath);
                }

                // 4. Extract embedded application icon from the running process
                if (!string.IsNullOrEmpty(Environment.ProcessPath) && File.Exists(Environment.ProcessPath))
                {
                    var extracted = Icon.ExtractAssociatedIcon(Environment.ProcessPath);
                    if (extracted != null)
                    {
                        return extracted;
                    }
                }
            }
            catch (Exception ex)
            {
                CrashLogger.Log(ex, "Tray icon loading exception");
            }

            return SystemIcons.Application;
        }

        private static string TruncateTrayText(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "Yazıcı";
            return text.Length <= 63 ? text : text.Substring(0, 63);
        }

        private void OpenSettings()
        {
            if (settingsWindow == null || !settingsWindow.IsLoaded)
            {
                settingsWindow = new SettingsWindow();
                settingsWindow.Closed += (s, e) =>
                {
                    settingsWindow = null;
                    if (notifyIcon != null)
                    {
                        notifyIcon.Text = TruncateTrayText(SettingsManager.Current.ProgramName);
                    }
                    floatingMenu?.UpdateTheme();
                };
                settingsWindow.Show();
            }
            else
            {
                if (settingsWindow.WindowState == WindowState.Minimized)
                    settingsWindow.WindowState = WindowState.Normal;
                settingsWindow.Activate();
            }
        }

        public void OpenDictionary(string? initialWord = null, string? sourceLang = null, string? targetLang = null)
        {
            Dispatcher.Invoke(() =>
            {
                if (dictionaryWindow == null || !dictionaryWindow.IsLoaded)
                {
                    dictionaryWindow = new DictionaryWindow();
                    dictionaryWindow.Closed += (s, e) => dictionaryWindow = null;

                    if (!string.IsNullOrWhiteSpace(initialWord))
                    {
                        var win = dictionaryWindow;
                        RoutedEventHandler? onLoaded = null;
                        onLoaded = (s, e) =>
                        {
                            win.Loaded -= onLoaded;
                            win.SearchWord(initialWord, sourceLang, targetLang);
                        };
                        win.Loaded += onLoaded;
                    }

                    dictionaryWindow.Show();
                    dictionaryWindow.Activate();
                }
                else
                {
                    if (dictionaryWindow.WindowState == WindowState.Minimized)
                        dictionaryWindow.WindowState = WindowState.Normal;
                    dictionaryWindow.Activate();

                    if (!string.IsNullOrWhiteSpace(initialWord))
                    {
                        dictionaryWindow.SearchWord(initialWord, sourceLang, targetLang);
                    }
                }
            });
        }

        public void OpenTextTranslate(string? initialText = null, string? sourceLang = null, string? targetLang = null)
        {
            Dispatcher.Invoke(() =>
            {
                if (textTranslateWindow == null || !textTranslateWindow.IsLoaded)
                {
                    textTranslateWindow = new TextTranslateWindow();
                    textTranslateWindow.Closed += (s, e) => textTranslateWindow = null;

                    if (!string.IsNullOrWhiteSpace(initialText))
                    {
                        var win = textTranslateWindow;
                        RoutedEventHandler? onLoaded = null;
                        onLoaded = (s, e) =>
                        {
                            win.Loaded -= onLoaded;
                            win.OpenWithText(initialText, sourceLang, targetLang, autoTranslate: true);
                        };
                        win.Loaded += onLoaded;
                    }

                    textTranslateWindow.Show();
                    textTranslateWindow.Activate();
                }
                else
                {
                    if (textTranslateWindow.WindowState == WindowState.Minimized)
                        textTranslateWindow.WindowState = WindowState.Normal;
                    textTranslateWindow.Activate();

                    if (!string.IsNullOrWhiteSpace(initialText))
                    {
                        textTranslateWindow.OpenWithText(initialText, sourceLang, targetLang, autoTranslate: true);
                    }
                }
            });
        }

        public void OpenVoiceRecording()
        {
            Dispatcher.Invoke(() =>
            {
                if (voiceRecordingWindow == null || !voiceRecordingWindow.IsLoaded)
                {
                    voiceRecordingWindow = new VoiceRecordingWindow();
                    voiceRecordingWindow.Closed += (s, e) => voiceRecordingWindow = null;
                    voiceRecordingWindow.Show();
                }
                else
                {
                    if (voiceRecordingWindow.WindowState == WindowState.Minimized)
                        voiceRecordingWindow.WindowState = WindowState.Normal;
                    voiceRecordingWindow.Activate();
                }

                voiceRecordingWindow.CenterOnScreen();
                voiceRecordingWindow.BringToFront();
            });
        }

        private void ExitApplication()
        {
            SelectionManager.Shutdown();
            GlobalHotkeyManager.Shutdown();
            notifyIcon?.Dispose();
            Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { exitListenerCts?.Cancel(); } catch { }
            try { exitListenerCts?.Dispose(); } catch { }
            exitListenerCts = null;

            try { exitPreviousEvent?.Dispose(); } catch { }
            exitPreviousEvent = null;

            SelectionManager.Shutdown();
            GlobalHotkeyManager.Shutdown();
            notifyIcon?.Dispose();
            if (singleInstanceMutex != null)
            {
                try { singleInstanceMutex.ReleaseMutex(); } catch { }
                singleInstanceMutex.Dispose();
                singleInstanceMutex = null;
            }
            base.OnExit(e);
        }
    }
}
