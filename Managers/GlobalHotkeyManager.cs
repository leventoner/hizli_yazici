using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using YaziciCS.Services;

namespace YaziciCS.Managers
{
    public static class GlobalHotkeyManager
    {
        private const int VK_SHIFT = 0x10;
        private const int VK_CONTROL = 0x11;
        private const int VK_MENU = 0x12; // Alt (AltGr dahil)
        private const int VK_ESCAPE = 0x1B;
        private const int VK_SPACE = 0x20;
        private const int VK_A = 0x41;
        private const int VK_C = 0x43;
        private const int VK_Y = 0x59;
        private const int VK_LWIN = 0x5B;
        private const int VK_RWIN = 0x5C;

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        private static GlobalKeyboardHook? keyboardHook;
        private static bool isAKeyDown;
        private static bool isCKeyDown;
        private static bool isYKeyDown;
        private static bool isSpaceKeyDown;
        private static long lastCtrlCTick;

        public static void Initialize()
        {
            keyboardHook?.Dispose();
            keyboardHook = new GlobalKeyboardHook();
            keyboardHook.KeyAction += OnKeyAction;
        }

        private static bool IsKeyDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

        private static void OnKeyAction(int vkCode, bool isDown)
        {
            // Otomatik tuş tekrarını (key auto-repeat) engellemek için tuş bırakma durumlarını takip et
            if (!isDown)
            {
                if (vkCode == VK_A) isAKeyDown = false;
                else if (vkCode == VK_C) isCKeyDown = false;
                else if (vkCode == VK_Y) isYKeyDown = false;
                else if (vkCode == VK_SPACE) isSpaceKeyDown = false;
                return;
            }

            // Escape: Yüzen menü açıksa kapat
            if (vkCode == VK_ESCAPE)
            {
                SelectionManager.HideMenuIfVisible();
                return;
            }

            // Alt (özellikle Türkçe klavyede AltGr = LControl+RAlt) veya Win basılıyken
            // kısayolları asla tetikleme.
            bool isCtrlDown = IsKeyDown(VK_CONTROL);
            bool isShiftDown = IsKeyDown(VK_SHIFT);
            bool isAltDown = IsKeyDown(VK_MENU);
            bool isWinDown = IsKeyDown(VK_LWIN) || IsKeyDown(VK_RWIN);

            if (!isCtrlDown || isAltDown || isWinDown)
            {
                return;
            }

            // Ctrl + A (Tümünü Seç) -> yalnızca salt-okunur UIA kontrolü (pano dokunulmaz)
            if (vkCode == VK_A && !isShiftDown)
            {
                if (isAKeyDown) return;
                isAKeyDown = true;
                SelectionManager.TriggerSelectionCheckFromKeyboard();
            }
            // Çift Ctrl + C -> panodaki kopyalanmış metni iyileştir / düzelt
            else if (vkCode == VK_C && !isShiftDown)
            {
                if (isCKeyDown) return;
                isCKeyDown = true;

                long now = Environment.TickCount64;
                double cooldownMs = Math.Clamp(SettingsManager.Current.Cooldown, 0.15, 2.0) * 1000.0;
                long diffMs = lastCtrlCTick > 0 ? (now - lastCtrlCTick) : long.MaxValue;

                if (diffMs > 50 && diffMs <= cooldownMs)
                {
                    // 3. hızlı basımda tekrar tetiklenmemesi için zamanlayıcıyı sıfırla
                    lastCtrlCTick = 0;

                    bool enableImprove = SettingsManager.Current.EnableAiImprove;
                    bool enableFix = SettingsManager.Current.EnableCharacterFix;
                    if (!enableImprove && !enableFix)
                    {
                        return;
                    }

                    SelectionManager.NotifyActionExecuted();

                    Task.Run(async () =>
                    {
                        // Aktif uygulamanın 2. Ctrl+C işlemini panoya yazmasını bekle.
                        // Eski selectedText yerine doğrudan kullanıcının az önce kopyaladığı pano metni okunur.
                        await Task.Delay(140);

                        if (!TextService.HasClipboardText())
                        {
                            return;
                        }

                        if (enableImprove)
                        {
                            await ActionHandler.HandleImproveClipboardAsync(sourceText: null);
                        }
                        else if (enableFix)
                        {
                            await ActionHandler.HandleFixClipboardAsync(sourceText: null);
                        }
                    });
                }
                else
                {
                    lastCtrlCTick = now;
                }
            }
            // Ctrl + Shift + Y (Sesle Yaz)
            else if (vkCode == VK_Y && isShiftDown)
            {
                if (isYKeyDown) return;
                isYKeyDown = true;
                Task.Run(async () => await ActionHandler.HandleSpeechToTextAsync());
            }
            // Ctrl + Shift + Space (Yüzen menüyü isteğe bağlı aç — UIA desteklemeyen uygulamalar için)
            else if (vkCode == VK_SPACE && isShiftDown)
            {
                if (isSpaceKeyDown) return;
                isSpaceKeyDown = true;
                SelectionManager.ShowMenuOnDemand();
            }
        }

        public static void Shutdown()
        {
            var hook = Interlocked.Exchange(ref keyboardHook, null);
            hook?.Dispose();
        }
    }
}
