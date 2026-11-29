using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using YaziciCS.UI;

namespace YaziciCS.Managers
{
    public static class SelectionManager
    {
        public const uint APP_INPUT_SIGNATURE = 0x00485A59; // 'HZY'

        private const int MaxUiaAncestorDepth = 12;
        private const int MaxSelectionChars = 50_000;

        private static GlobalMouseHook? mouseHook;
        private static FloatingMenu? menu;

        [DllImport("user32.dll")]
        private static extern uint GetDoubleClickTime();

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        private const int VK_SHIFT = 0x10;

        private const int SM_CXDOUBLECLK = 36;
        private const int SM_CYDOUBLECLK = 37;
        private const int SM_CXDRAG = 68;
        private const int SM_CYDRAG = 69;

        private static readonly uint CurrentProcessId = (uint)Environment.ProcessId;

        private static int downX, downY;
        private static int lastUpX, lastUpY;
        private static long lastUpTime;
        private static int clickCount;
        private static int currentRequestId;

        // Seçili metin yalnızca salt-okunur UI Automation ile okunur; pano ASLA değiştirilmez.
        private static volatile string? selectedText;

        /// <summary>
        /// Fare veya klavye ile seçilen metni döndürür. Pano hiçbir zaman değiştirilmez.
        /// </summary>
        public static string? GetSelectedText() => selectedText;

        public static void Initialize(FloatingMenu floatingMenu)
        {
            menu = floatingMenu;
            mouseHook?.Dispose();
            mouseHook = new GlobalMouseHook();
            mouseHook.LeftButtonDown += OnLeftButtonDown;
            mouseHook.LeftButtonUp += OnLeftButtonUp;
        }

        private static void OnLeftButtonDown(int x, int y)
        {
            downX = x;
            downY = y;

            if (IsInsideMenu(x, y))
            {
                return;
            }

            // Menü dışına tıklandı: bekleyen seçim kontrollerini iptal et ve menü açıksa kapat.
            Interlocked.Increment(ref currentRequestId);
            selectedText = null;

            if (menu != null && menu.IsMenuVisible)
            {
                Application.Current?.Dispatcher?.BeginInvoke(() =>
                {
                    menu?.HideMenu();
                });
            }
        }

        private static void OnLeftButtonUp(int x, int y)
        {
            if (IsInsideMenu(x, y))
            {
                return;
            }

            long now = Environment.TickCount64;

            int dragDistX = Math.Abs(x - downX);
            int dragDistY = Math.Abs(y - downY);
            int minDragDistX = Math.Max(GetSystemMetrics(SM_CXDRAG), 10);
            int minDragDistY = Math.Max(GetSystemMetrics(SM_CYDRAG), 10);
            bool isDrag = (dragDistX > minDragDistX || dragDistY > minDragDistY);

            uint doubleClickTime = GetDoubleClickTime();
            if (doubleClickTime == 0) doubleClickTime = 500;
            int doubleClickDistX = GetSystemMetrics(SM_CXDOUBLECLK);
            if (doubleClickDistX <= 0) doubleClickDistX = 4;
            int doubleClickDistY = GetSystemMetrics(SM_CYDOUBLECLK);
            if (doubleClickDistY <= 0) doubleClickDistY = 4;

            long timeSinceLastUp = now - lastUpTime;
            bool isNearLastClick = Math.Abs(x - lastUpX) <= doubleClickDistX && Math.Abs(y - lastUpY) <= doubleClickDistY;

            bool isMultiClick = false;
            if (lastUpTime > 0 && timeSinceLastUp >= 0 && timeSinceLastUp <= doubleClickTime && isNearLastClick)
            {
                clickCount++;
                if (clickCount >= 2)
                {
                    isMultiClick = true;
                }
            }
            else
            {
                clickCount = 1;
            }

            lastUpX = x;
            lastUpY = y;
            lastUpTime = now;

            bool isShift = (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;

            if (isDrag || isMultiClick || isShift)
            {
                int topY = Math.Min(downY, y);
                int bottomY = Math.Max(downY, y);
                int centerX = isDrag ? ((downX + x) / 2) : x;
                int startX = downX;
                int startY = downY;

                TriggerSelectionCheck(centerX, topY, bottomY, hasMousePoints: true, startX, startY, x, y);
            }
            else
            {
                selectedText = null;
                if (menu != null && menu.IsMenuVisible)
                {
                    Application.Current?.Dispatcher?.BeginInvoke(() =>
                    {
                        menu?.HideMenu();
                    });
                }
            }
        }

        private static bool IsInsideMenu(int physX, int physY)
        {
            return menu != null && menu.IsPointInside(physX, physY);
        }

        private static void TriggerSelectionCheck(
            int centerX, int topY, int bottomY,
            bool hasMousePoints, int startX, int startY, int endX, int endY)
        {
            int reqId = Interlocked.Increment(ref currentRequestId);
            Task.Run(async () =>
            {
                // Hedef uygulamanın seçimi tamamlamasını (ve olası 3. tıklamayı) kısa süre bekle.
                await Task.Delay(130);
                if (reqId != currentRequestId) return;

                await CheckSelectionAsync(centerX, topY, bottomY, reqId, hasMousePoints, startX, startY, endX, endY);
            });
        }

        /// <summary>
        /// Ctrl+A kullanıldığında yüzen menüyü yalnızca salt-okunur UI Automation ile kontrol eder.
        /// Pano kesinlikle değiştirilmez ve sahte Ctrl+C gönderilmez.
        /// </summary>
        public static void TriggerSelectionCheckFromKeyboard()
        {
            int reqId = Interlocked.Increment(ref currentRequestId);
            Task.Run(async () =>
            {
                await Task.Delay(140);
                if (reqId != currentRequestId) return;

                int cx = 0, ty = 0, by = 0;

                if (GetCursorPos(out POINT pt))
                {
                    cx = pt.X;
                    ty = pt.Y - 10;
                    by = pt.Y + 10;
                }

                IntPtr fg = GetForegroundWindow();
                if (fg != IntPtr.Zero && GetWindowRect(fg, out RECT winRect))
                {
                    if (cx <= 0 && ty <= 0)
                    {
                        cx = (winRect.Left + winRect.Right) / 2;
                        ty = winRect.Top + 60;
                        by = winRect.Top + 100;
                    }
                }

                await CheckSelectionAsync(cx, ty, by, reqId, hasMousePoints: false, 0, 0, 0, 0);
            });
        }

        public static void HideMenuIfVisible()
        {
            Interlocked.Increment(ref currentRequestId);
            selectedText = null;

            if (menu != null && menu.IsMenuVisible)
            {
                Application.Current?.Dispatcher?.BeginInvoke(() =>
                {
                    menu?.HideMenu();
                });
            }
        }

        private static async Task CheckSelectionAsync(
            int centerX, int topY, int bottomY, int reqId,
            bool hasMousePoints, int startX, int startY, int endX, int endY)
        {
            try
            {
                // Kendi pencerelerimiz (Ayarlar, Sözlük, Çeviri Sonucu vb.) aktifken yüzen menü açma.
                if (IsOwnWindowActive())
                {
                    return;
                }

                IntPtr fgHwnd = GetForegroundWindow();

                // 1. Önce Windows 10/11 yerel COM UIA3 (CUIAutomation8) ile seçili metni oku.
                //    (Chrome, Edge, Firefox, Windows 11 Notepad, Word, Win32 Edit/RichEdit destekler)
                //    ÖNEMLİ: Asla sahte Ctrl+C gönderilmez ve pano asla okunmaz/yazılmaz.
                string? uiText = Uia3SelectionReader.TryGetSelectedText(
                    fgHwnd, hasMousePoints, startX, startY, endX, endY,
                    out double? uiaCenterX, out double? uiaTopY, out double? uiaBottomY);

                // 2. UIA3 sonuç vermezse klasik .NET UIA2 yedeğini dene (hâlâ %100 salt-okunur).
                if (string.IsNullOrWhiteSpace(uiText))
                {
                    string? uia2Text = GetSelectedTextViaUIAutomation(
                        hasMousePoints, startX, startY, endX, endY,
                        out double? uia2Cx, out double? uia2Ty, out double? uia2By);

                    if (!string.IsNullOrWhiteSpace(uia2Text))
                    {
                        uiText = uia2Text;
                        uiaCenterX = uia2Cx;
                        uiaTopY = uia2Ty;
                        uiaBottomY = uia2By;
                    }
                    else if (uiText == null)
                    {
                        uiText = uia2Text;
                    }
                }

                // 3. Chromium/Firefox ilk sorguda erişilebilirlik ağacını geç uyandırabilir.
                //    Yalnızca tarayıcı pencerelerinde ve henüz TextPattern bulunamadıysa,
                //    salt-okunur WM_GETOBJECT ile uyandırıp tek bir kısa tekrar dene.
                if (uiText == null && IsLazyUiaBrowserActive(fgHwnd))
                {
                    Uia3SelectionReader.WakeBrowserAccessibility(fgHwnd);
                    await Task.Delay(140);
                    if (reqId != currentRequestId) return;

                    uiText = Uia3SelectionReader.TryGetSelectedText(
                        fgHwnd, hasMousePoints, startX, startY, endX, endY,
                        out uiaCenterX, out uiaTopY, out uiaBottomY);
                }

                if (reqId != currentRequestId) return;

                if (string.IsNullOrWhiteSpace(uiText))
                {
                    selectedText = null;
                    if (menu != null && menu.IsMenuVisible)
                    {
                        Application.Current?.Dispatcher?.BeginInvoke(() =>
                        {
                            menu?.HideMenu();
                        });
                    }
                    return;
                }

                string trimmedUi = uiText.Trim();
                // En az 2 harfli kelimeleri ("ev", "su", "at", "to", "go") kabul et
                if (trimmedUi.Length < 2 || CountLetters(trimmedUi) < 2)
                {
                    selectedText = null;
                    if (menu != null && menu.IsMenuVisible)
                    {
                        Application.Current?.Dispatcher?.BeginInvoke(() =>
                        {
                            menu?.HideMenu();
                        });
                    }
                    return;
                }

                selectedText = trimmedUi;

                double finalCenterX = uiaCenterX ?? centerX;
                double finalTopY = uiaTopY ?? topY;
                double finalBottomY = uiaBottomY ?? bottomY;

                Application.Current?.Dispatcher?.BeginInvoke(() =>
                {
                    if (reqId == currentRequestId)
                    {
                        menu?.ShowAt(finalCenterX, finalTopY, finalBottomY);
                    }
                });
            }
            catch (Exception ex)
            {
                CrashLogger.Log(ex, "SelectionManager.CheckSelectionAsync");
            }
        }

        /// <summary>
        /// Kullanıcı Ctrl+Shift+Space ile açıkça istediğinde, önce UIA3/UIA2 ile seçili metni,
        /// yoksa panodaki metni kullanarak yüzen menüyü imleç konumunda açar.
        /// (VS Code Monaco, PDF okuyucu vb. UIA desteklemeyen uygulamalar için %100 güvenli yol.)
        /// </summary>
        public static void ShowMenuOnDemand()
        {
            int reqId = Interlocked.Increment(ref currentRequestId);
            Task.Run(async () =>
            {
                try
                {
                    int cx = 0, ty = 0, by = 0;
                    if (GetCursorPos(out POINT pt))
                    {
                        cx = pt.X;
                        ty = pt.Y - 10;
                        by = pt.Y + 10;
                    }

                    IntPtr fgHwnd = GetForegroundWindow();
                    string? text = Uia3SelectionReader.TryGetSelectedText(
                        fgHwnd, hasMousePoints: false, 0, 0, 0, 0,
                        out double? uiaCx, out double? uiaTy, out double? uiaBy);

                    if (string.IsNullOrWhiteSpace(text))
                    {
                        text = GetSelectedTextViaUIAutomation(
                            hasMousePoints: false, 0, 0, 0, 0,
                            out uiaCx, out uiaTy, out uiaBy);
                    }

                    if (string.IsNullOrWhiteSpace(text) && Services.TextService.HasClipboardText())
                    {
                        text = await Services.TextService.GetClipboardTextAsync();
                        uiaCx = null;
                        uiaTy = null;
                        uiaBy = null;
                    }

                    if (reqId != currentRequestId) return;

                    if (string.IsNullOrWhiteSpace(text))
                    {
                        ActionHandler.ShowNotification?.Invoke(
                            "Metin Bulunamadı",
                            "Önce metni seçin veya Ctrl+C ile kopyalayıp tekrar deneyin.",
                            "#3498db");
                        return;
                    }

                    selectedText = text.Trim();

                    double finalCx = uiaCx ?? cx;
                    double finalTy = uiaTy ?? ty;
                    double finalBy = uiaBy ?? by;

                    Application.Current?.Dispatcher?.BeginInvoke(() =>
                    {
                        if (reqId == currentRequestId)
                        {
                            menu?.ShowAt(finalCx, finalTy, finalBy);
                        }
                    });
                }
                catch (Exception ex)
                {
                    CrashLogger.Log(ex, "SelectionManager.ShowMenuOnDemand");
                }
            });
        }

        private static string? GetSelectedTextViaUIAutomation(
            bool hasMousePoints, int startX, int startY, int endX, int endY,
            out double? centerX, out double? topY, out double? bottomY)
        {
            centerX = null;
            topY = null;
            bottomY = null;

            bool sawTextPattern = false;

            // 1. Önce odaklı öğeyi ve üst ebeveynlerini (Chrome/Edge Document, Word vb.) kontrol et
            try
            {
                var focused = AutomationElement.FocusedElement;
                if (focused != null)
                {
                    if (TryExtractSelectionFromElementOrAncestors(
                            focused, out string? text, out centerX, out topY, out bottomY, out bool foundPattern))
                    {
                        return text;
                    }
                    if (foundPattern) sawTextPattern = true;

                    // Ctrl+A gibi klavye seçimlerinde odaklı öğe kapsayıcı (Pane/Window) ise
                    // doğrudan alt çocuklarda Document/Edit ara (derin ağaç taraması yapmadan).
                    if (!hasMousePoints)
                    {
                        var docOrEdit = focused.FindFirst(
                            TreeScope.Children,
                            new OrCondition(
                                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document),
                                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)));

                        if (docOrEdit != null &&
                            TryReadSelectionFromTextPattern(docOrEdit, out text, out centerX, out topY, out bottomY, out foundPattern))
                        {
                            return text;
                        }
                        if (foundPattern) sawTextPattern = true;
                    }
                }
            }
            catch
            {
                // Odaklı öğe UIA'ya yanıt vermiyorsa FromPoint ile devam et
            }

            // 2. Fare noktalarından (orta nokta, bitiş noktası, başlangıç noktası) öğeyi bul ve üst ebeveynlere çık
            if (hasMousePoints)
            {
                int midX = (startX + endX) / 2;
                int midY = (startY + endY) / 2;

                (int px, int py)[] probePoints = (startX == endX && startY == endY)
                    ? new[] { (endX, endY) }
                    : new[] { (midX, midY), (endX, endY), (startX, startY) };

                foreach (var (px, py) in probePoints)
                {
                    try
                    {
                        var el = AutomationElement.FromPoint(new Point(px, py));
                        if (el != null)
                        {
                            if (TryExtractSelectionFromElementOrAncestors(
                                    el, out string? text, out centerX, out topY, out bottomY, out bool foundPattern))
                            {
                                return text;
                            }
                            if (foundPattern) sawTextPattern = true;
                        }
                    }
                    catch
                    {
                        // Noktadaki öğe yanıt vermiyorsa sıradaki noktayı dene
                    }
                }
            }

            // TextPattern destekleyen bir öğe bulduk ama seçili metin boşsa "" dön (null yerine).
            return sawTextPattern ? "" : null;
        }

        private static bool TryExtractSelectionFromElementOrAncestors(
            AutomationElement startElement,
            out string? text,
            out double? centerX,
            out double? topY,
            out double? bottomY,
            out bool foundAnyTextPattern)
        {
            text = null;
            centerX = null;
            topY = null;
            bottomY = null;
            foundAnyTextPattern = false;

            AutomationElement? current = startElement;
            var walker = TreeWalker.ControlViewWalker;

            for (int depth = 0; depth < MaxUiaAncestorDepth && current != null; depth++)
            {
                if (TryReadSelectionFromTextPattern(
                        current, out string? candidate, out double? cx, out double? ty, out double? by, out bool hasPattern))
                {
                    text = candidate;
                    centerX = cx;
                    topY = ty;
                    bottomY = by;
                    foundAnyTextPattern = true;
                    return true;
                }

                if (hasPattern)
                {
                    foundAnyTextPattern = true;
                }

                try
                {
                    if (current == AutomationElement.RootElement ||
                        current.Current.ControlType == ControlType.Window)
                    {
                        break;
                    }

                    current = walker.GetParent(current);
                }
                catch
                {
                    break;
                }
            }

            return false;
        }

        private static bool TryReadSelectionFromTextPattern(
            AutomationElement element,
            out string? text,
            out double? centerX,
            out double? topY,
            out double? bottomY,
            out bool hasTextPattern)
        {
            text = null;
            centerX = null;
            topY = null;
            bottomY = null;
            hasTextPattern = false;

            try
            {
                if (!element.TryGetCurrentPattern(TextPattern.Pattern, out object patternObj) ||
                    patternObj is not TextPattern textPattern)
                {
                    return false;
                }

                hasTextPattern = true;

                var selections = textPattern.GetSelection();
                if (selections == null || selections.Length == 0)
                {
                    return false;
                }

                var sb = new StringBuilder();
                double minLeft = double.MaxValue;
                double maxRight = double.MinValue;
                double minTop = double.MaxValue;
                double maxBottom = double.MinValue;
                bool hasRect = false;

                foreach (var sel in selections)
                {
                    int remaining = MaxSelectionChars - sb.Length;
                    if (remaining <= 0) break;

                    string chunk = sel.GetText(remaining);
                    if (!string.IsNullOrEmpty(chunk))
                    {
                        sb.Append(chunk);
                    }

                    var rects = sel.GetBoundingRectangles();
                    if (rects != null && rects.Length > 0)
                    {
                        foreach (var r in rects)
                        {
                            if (r.Width > 0 && r.Height > 0 && !double.IsInfinity(r.Left) && !double.IsNaN(r.Left))
                            {
                                if (r.Left < minLeft) minLeft = r.Left;
                                if (r.Right > maxRight) maxRight = r.Right;
                                if (r.Top < minTop) minTop = r.Top;
                                if (r.Bottom > maxBottom) maxBottom = r.Bottom;
                                hasRect = true;
                            }
                        }
                    }
                }

                string result = sb.ToString();
                if (string.IsNullOrWhiteSpace(result))
                {
                    return false;
                }

                if (hasRect)
                {
                    centerX = (minLeft + maxRight) / 2.0;
                    topY = minTop;
                    bottomY = maxBottom;
                }

                text = result;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsOwnWindowActive()
        {
            try
            {
                IntPtr hwnd = GetForegroundWindow();
                if (hwnd == IntPtr.Zero) return false;
                GetWindowThreadProcessId(hwnd, out uint pid);
                return pid == CurrentProcessId;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsLazyUiaBrowserActive(IntPtr hwnd)
        {
            try
            {
                if (hwnd == IntPtr.Zero) return false;

                var sb = new StringBuilder(256);
                GetClassName(hwnd, sb, sb.Capacity);
                string className = sb.ToString();

                return className.StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal) ||
                       className == "MozillaWindowClass";
            }
            catch
            {
                return false;
            }
        }

        public static void NotifyActionExecuted()
        {
            selectedText = null;
        }

        public static void OnMenuDismissed()
        {
            selectedText = null;
        }

        private static int CountLetters(string text)
        {
            int count = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsLetter(text[i])) count++;
            }
            return count;
        }

        public static void Shutdown()
        {
            var hook = Interlocked.Exchange(ref mouseHook, null);
            hook?.Dispose();
        }
    }
}
