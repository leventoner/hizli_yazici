using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace YaziciCS.Managers
{
    /// <summary>
    /// Windows 10/11 yerel COM UI Automation 3 (CUIAutomation8) okuyucusu.
    /// Eski .NET UIA2 (System.Windows.Automation) sarmalayıcısının metin okuyamadığı
    /// Chrome, Edge, Firefox, Windows 11 Notepad ve Word gibi uygulamalardan
    /// panoya hiç dokunmadan ve sahte Ctrl+C göndermeden seçili metni salt-okunur olarak okur.
    /// </summary>
    internal static class Uia3SelectionReader
    {
        private const int UIA_TextPatternId = 10014;
        private const int UIA_TextPattern2Id = 10024;
        private const int UIA_WindowControlTypeId = 50032;
        private const int UIA_DocumentControlTypeId = 50030;
        private const int UIA_EditControlTypeId = 50004;

        private const int MaxAncestorDepth = 14;
        private const int MaxSelectionChars = 50_000;

        private const uint WM_GETOBJECT = 0x003D;
        private const uint SMTO_ABORTIFHUNG = 0x0002;
        private static readonly IntPtr OBJID_CLIENT = new IntPtr(-4);

        private const uint EM_GETSEL = 0x00B0;
        private const uint WM_GETTEXTLENGTH = 0x000E;
        private const uint WM_GETTEXT = 0x000D;

        private static readonly Guid CLSID_CUIAutomation8 = new("e22ad333-b25f-460c-83d0-0581107395c9");
        private static readonly Guid CLSID_CUIAutomation = new("ff48dba4-60ef-4201-aa87-54103eef594e");

        private static readonly object InitLock = new();
        private static IUIAutomation? cachedAutomation;
        private static IUIAutomationTreeWalker? cachedControlWalker;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(
            IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam,
            uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, ref int wParam, ref int lParam);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, StringBuilder lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string? lpszClass, string? lpszWindow);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GUITHREADINFO
        {
            public int cbSize;
            public uint flags;
            public IntPtr hwndActive;
            public IntPtr hwndFocus;
            public IntPtr hwndCapture;
            public IntPtr hwndMenuOwner;
            public IntPtr hwndMoveSize;
            public IntPtr hwndCaret;
            public RECT rcCaret;
        }

        // COM Arayüzleri (Windows 11 SDK UIAutomationClient.h vtable sıralamasına birebir uyumlu)

        [ComImport]
        [Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomation
        {
            [PreserveSig] int CompareElements(IUIAutomationElement el1, IUIAutomationElement el2, out int areSame);
            [PreserveSig] int CompareRuntimeIds(IntPtr runtimeId1, IntPtr runtimeId2, out int areSame);
            [PreserveSig] int GetRootElement(out IUIAutomationElement? root);
            [PreserveSig] int ElementFromHandle(IntPtr hwnd, out IUIAutomationElement? element);
            [PreserveSig] int ElementFromPoint(POINT pt, out IUIAutomationElement? element);
            [PreserveSig] int GetFocusedElement(out IUIAutomationElement? element);
            [PreserveSig] int GetRootElementBuildCache(IntPtr cacheRequest, out IUIAutomationElement? root);
            [PreserveSig] int ElementFromHandleBuildCache(IntPtr hwnd, IntPtr cacheRequest, out IUIAutomationElement? element);
            [PreserveSig] int ElementFromPointBuildCache(POINT pt, IntPtr cacheRequest, out IUIAutomationElement? element);
            [PreserveSig] int GetFocusedElementBuildCache(IntPtr cacheRequest, out IUIAutomationElement? element);
            [PreserveSig] int CreateTreeWalker(IntPtr pCondition, out IUIAutomationTreeWalker? walker);
            [PreserveSig] int get_ControlViewWalker(out IUIAutomationTreeWalker? walker);
            [PreserveSig] int get_ContentViewWalker(out IUIAutomationTreeWalker? walker);
            [PreserveSig] int get_RawViewWalker(out IUIAutomationTreeWalker? walker);
        }

        [ComImport]
        [Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomationElement
        {
            [PreserveSig] int SetFocus();
            [PreserveSig] int GetRuntimeId(out IntPtr runtimeId);
            [PreserveSig] int FindFirst(int scope, IntPtr condition, out IUIAutomationElement? found);
            [PreserveSig] int FindAll(int scope, IntPtr condition, out IntPtr found);
            [PreserveSig] int FindFirstBuildCache(int scope, IntPtr condition, IntPtr cacheRequest, out IUIAutomationElement? found);
            [PreserveSig] int FindAllBuildCache(int scope, IntPtr condition, IntPtr cacheRequest, out IntPtr found);
            [PreserveSig] int BuildUpdatedCache(IntPtr cacheRequest, out IUIAutomationElement? updatedElement);
            [PreserveSig] int GetCurrentPropertyValue(int propertyId, out object? retVal);
            [PreserveSig] int GetCurrentPropertyValueEx(int propertyId, int ignoreDefaultValue, out object? retVal);
            [PreserveSig] int GetCachedPropertyValue(int propertyId, out object? retVal);
            [PreserveSig] int GetCachedPropertyValueEx(int propertyId, int ignoreDefaultValue, out object? retVal);
            [PreserveSig] int GetCurrentPatternAs(int patternId, ref Guid riid, out IntPtr patternObject);
            [PreserveSig] int GetCachedPatternAs(int patternId, ref Guid riid, out IntPtr patternObject);
            [PreserveSig] int GetCurrentPattern(int patternId, [MarshalAs(UnmanagedType.IUnknown)] out object? patternObject);
            [PreserveSig] int GetCachedPattern(int patternId, [MarshalAs(UnmanagedType.IUnknown)] out object? patternObject);
            [PreserveSig] int GetCachedParent(out IUIAutomationElement? parent);
            [PreserveSig] int GetCachedChildren(out IntPtr children);
            [PreserveSig] int get_CurrentProcessId(out int retVal);
            [PreserveSig] int get_CurrentControlType(out int retVal);
        }

        [ComImport]
        [Guid("4042c624-389c-4afc-a630-9df854a541fc")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomationTreeWalker
        {
            [PreserveSig] int GetParentElement(IUIAutomationElement element, out IUIAutomationElement? parent);
            [PreserveSig] int GetFirstChildElement(IUIAutomationElement element, out IUIAutomationElement? first);
            [PreserveSig] int GetLastChildElement(IUIAutomationElement element, out IUIAutomationElement? last);
            [PreserveSig] int GetNextSiblingElement(IUIAutomationElement element, out IUIAutomationElement? next);
        }

        [ComImport]
        [Guid("32eba289-3583-42c9-9c59-3b6d9a1e9b6a")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomationTextPattern
        {
            [PreserveSig] int RangeFromPoint(POINT pt, out IUIAutomationTextRange? range);
            [PreserveSig] int RangeFromChild(IUIAutomationElement child, out IUIAutomationTextRange? range);
            [PreserveSig] int GetSelection(out IUIAutomationTextRangeArray? ranges);
        }

        [ComImport]
        [Guid("ce4ae76a-e717-4c98-81ea-47371d028eb6")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomationTextRangeArray
        {
            [PreserveSig] int get_Length(out int length);
            [PreserveSig] int GetElement(int index, out IUIAutomationTextRange? element);
        }

        [ComImport]
        [Guid("a543cc6a-f4ae-494b-8239-c814481187a8")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomationTextRange
        {
            [PreserveSig] int Clone(out IUIAutomationTextRange? clonedRange);
            [PreserveSig] int Compare(IUIAutomationTextRange range, out int areSame);
            [PreserveSig] int CompareEndpoints(int srcEndPoint, IUIAutomationTextRange range, int targetEndPoint, out int compValue);
            [PreserveSig] int ExpandToEnclosingUnit(int textUnit);
            [PreserveSig] int FindAttribute(int attr, object val, int backward, out IUIAutomationTextRange? found);
            [PreserveSig] int FindText([MarshalAs(UnmanagedType.BStr)] string text, int backward, int ignoreCase, out IUIAutomationTextRange? found);
            [PreserveSig] int GetAttributeValue(int attr, out object? retVal);
            [PreserveSig] int GetBoundingRectangles([MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_R8)] out double[]? boundingRects);
            [PreserveSig] int GetEnclosingElement(out IUIAutomationElement? enclosingElement);
            [PreserveSig] int GetText(int maxLength, [MarshalAs(UnmanagedType.BStr)] out string? text);
        }

        private static bool EnsureInitialized(out IUIAutomation? uia, out IUIAutomationTreeWalker? walker)
        {
            lock (InitLock)
            {
                if (cachedAutomation != null && cachedControlWalker != null)
                {
                    uia = cachedAutomation;
                    walker = cachedControlWalker;
                    return true;
                }

                try
                {
                    Type? t = Type.GetTypeFromCLSID(CLSID_CUIAutomation8) ?? Type.GetTypeFromCLSID(CLSID_CUIAutomation);
                    if (t != null)
                    {
                        var instance = Activator.CreateInstance(t) as IUIAutomation;
                        if (instance != null && instance.get_ControlViewWalker(out var cw) == 0 && cw != null)
                        {
                            cachedAutomation = instance;
                            cachedControlWalker = cw;
                            uia = cachedAutomation;
                            walker = cachedControlWalker;
                            return true;
                        }
                    }
                }
                catch
                {
                }

                uia = null;
                walker = null;
                return false;
            }
        }

        /// <summary>
        /// Chromium/Firefox gibi tarayıcı pencerelerinin UIA erişilebilirlik ağacını
        /// salt-okunur WM_GETOBJECT ile uyandırır (hiçbir tuş veya pano kullanmaz).
        /// </summary>
        public static void WakeBrowserAccessibility(IntPtr foregroundHwnd)
        {
            if (foregroundHwnd == IntPtr.Zero) return;
            try
            {
                SendMessageTimeout(foregroundHwnd, WM_GETOBJECT, IntPtr.Zero, OBJID_CLIENT, SMTO_ABORTIFHUNG, 80, out _);

                IntPtr renderChild = FindWindowEx(foregroundHwnd, IntPtr.Zero, "Chrome_RenderWidgetHostHWND", null);
                if (renderChild != IntPtr.Zero)
                {
                    SendMessageTimeout(renderChild, WM_GETOBJECT, IntPtr.Zero, OBJID_CLIENT, SMTO_ABORTIFHUNG, 80, out _);
                }
            }
            catch { }
        }

        /// <summary>
        /// UIA3 üzerinden seçili metni ve ekran koordinatlarını okur.
        /// Dönen değer:
        /// - null: TextPattern destekleyen bir öğe bulunamadı.
        /// - "": TextPattern bulundu ancak seçili metin boş.
        /// - non-empty string: Seçili metin başarıyla okundu.
        /// </summary>
        public static string? TryGetSelectedText(
            IntPtr foregroundHwnd,
            bool hasMousePoints,
            int startX, int startY, int endX, int endY,
            out double? centerX, out double? topY, out double? bottomY)
        {
            centerX = null;
            topY = null;
            bottomY = null;

            bool sawTextPattern = false;

            if (EnsureInitialized(out var uia, out var walker) && uia != null && walker != null)
            {
                // 1. Odaklı öğe ve üst ebeveynleri
                try
                {
                    if (uia.GetFocusedElement(out var focused) == 0 && focused != null)
                    {
                        if (TryExtractFromAncestors(focused, walker, out var txt, out centerX, out topY, out bottomY, out bool hasTp))
                        {
                            return txt;
                        }
                        if (hasTp) sawTextPattern = true;
                    }
                }
                catch { }

                // 2. Fare noktalarındaki öğeler ve üst ebeveynleri
                if (hasMousePoints)
                {
                    int midX = (startX + endX) / 2;
                    int midY = (startY + endY) / 2;

                    (int px, int py)[] points = (startX == endX && startY == endY)
                        ? new[] { (endX, endY) }
                        : new[] { (midX, midY), (endX, endY), (startX, startY) };

                    foreach (var (px, py) in points)
                    {
                        try
                        {
                            if (uia.ElementFromPoint(new POINT { X = px, Y = py }, out var el) == 0 && el != null)
                            {
                                if (TryExtractFromAncestors(el, walker, out var txt, out centerX, out topY, out bottomY, out bool hasTp))
                                {
                                    return txt;
                                }
                                if (hasTp) sawTextPattern = true;
                            }
                        }
                        catch { }
                    }
                }

                // 3. Aktif pencereden sığ BFS (derinlik <= 4): Document/Edit (Chrome RootWebArea, Notepad RichEdit, Word vb.)
                if (foregroundHwnd != IntPtr.Zero)
                {
                    try
                    {
                        if (uia.ElementFromHandle(foregroundHwnd, out var winEl) == 0 && winEl != null)
                        {
                            if (TryShallowSearchForSelection(winEl, walker, maxDepth: 4, maxNodes: 40,
                                    out var txt, out centerX, out topY, out bottomY, out bool hasTp))
                            {
                                return txt;
                            }
                            if (hasTp) sawTextPattern = true;
                        }
                    }
                    catch { }
                }
            }

            // 4. Klasik Win32 Edit/RichEdit salt-okunur EM_GETSEL + WM_GETTEXT yedeği
            string? win32Sel = TryReadWin32EditSelection(foregroundHwnd);
            if (!string.IsNullOrWhiteSpace(win32Sel))
            {
                return win32Sel;
            }

            return sawTextPattern ? "" : null;
        }

        private static bool TryExtractFromAncestors(
            IUIAutomationElement startEl,
            IUIAutomationTreeWalker walker,
            out string? text,
            out double? centerX,
            out double? topY,
            out double? bottomY,
            out bool foundAnyPattern)
        {
            text = null;
            centerX = null;
            topY = null;
            bottomY = null;
            foundAnyPattern = false;

            IUIAutomationElement? current = startEl;
            for (int depth = 0; depth < MaxAncestorDepth && current != null; depth++)
            {
                if (TryReadSelectionFromElement(current, out var candidate, out var cx, out var ty, out var by, out bool hasTp))
                {
                    text = candidate;
                    centerX = cx;
                    topY = ty;
                    bottomY = by;
                    foundAnyPattern = true;
                    return true;
                }

                if (hasTp) foundAnyPattern = true;

                try
                {
                    if (current.get_CurrentControlType(out int ct) == 0 && ct == UIA_WindowControlTypeId)
                    {
                        break;
                    }

                    if (walker.GetParentElement(current, out var parent) != 0 || parent == null)
                    {
                        break;
                    }
                    current = parent;
                }
                catch
                {
                    break;
                }
            }

            return false;
        }

        private static bool TryShallowSearchForSelection(
            IUIAutomationElement rootEl,
            IUIAutomationTreeWalker walker,
            int maxDepth,
            int maxNodes,
            out string? text,
            out double? centerX,
            out double? topY,
            out double? bottomY,
            out bool foundAnyPattern)
        {
            text = null;
            centerX = null;
            topY = null;
            bottomY = null;
            foundAnyPattern = false;

            var queue = new Queue<(IUIAutomationElement el, int depth)>();
            queue.Enqueue((rootEl, 0));
            int visited = 0;

            while (queue.Count > 0 && visited < maxNodes)
            {
                var (el, depth) = queue.Dequeue();
                visited++;

                bool isCandidate = false;
                try
                {
                    if (el.get_CurrentControlType(out int ct) == 0 &&
                        (ct == UIA_DocumentControlTypeId || ct == UIA_EditControlTypeId))
                    {
                        isCandidate = true;
                    }
                }
                catch { }

                if (isCandidate || depth == 0)
                {
                    if (TryReadSelectionFromElement(el, out var candidate, out var cx, out var ty, out var by, out bool hasTp))
                    {
                        text = candidate;
                        centerX = cx;
                        topY = ty;
                        bottomY = by;
                        foundAnyPattern = true;
                        return true;
                    }
                    if (hasTp) foundAnyPattern = true;
                }

                if (depth >= maxDepth) continue;

                try
                {
                    if (walker.GetFirstChildElement(el, out var child) == 0 && child != null)
                    {
                        int siblingGuard = 0;
                        while (child != null && siblingGuard < 16 && visited + queue.Count < maxNodes)
                        {
                            queue.Enqueue((child, depth + 1));
                            siblingGuard++;
                            if (walker.GetNextSiblingElement(child, out var next) != 0) break;
                            child = next;
                        }
                    }
                }
                catch { }
            }

            return false;
        }

        private static bool TryReadSelectionFromElement(
            IUIAutomationElement element,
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
                object? patternObj = null;
                if (element.GetCurrentPattern(UIA_TextPatternId, out patternObj) != 0 || patternObj == null)
                {
                    element.GetCurrentPattern(UIA_TextPattern2Id, out patternObj);
                }

                if (patternObj is not IUIAutomationTextPattern textPattern)
                {
                    return false;
                }

                hasTextPattern = true;

                if (textPattern.GetSelection(out var ranges) != 0 || ranges == null)
                {
                    return false;
                }

                if (ranges.get_Length(out int count) != 0 || count <= 0)
                {
                    return false;
                }

                var sb = new StringBuilder();
                double minLeft = double.MaxValue;
                double maxRight = double.MinValue;
                double minTop = double.MaxValue;
                double maxBottom = double.MinValue;
                bool hasRect = false;

                for (int i = 0; i < count; i++)
                {
                    int remaining = MaxSelectionChars - sb.Length;
                    if (remaining <= 0) break;

                    if (ranges.GetElement(i, out var range) != 0 || range == null) continue;

                    if (range.GetText(remaining, out string? chunk) == 0 && !string.IsNullOrEmpty(chunk))
                    {
                        sb.Append(chunk);
                    }

                    if (range.GetBoundingRectangles(out double[]? rects) == 0 && rects != null && rects.Length >= 4)
                    {
                        for (int r = 0; r + 3 < rects.Length; r += 4)
                        {
                            double left = rects[r];
                            double top = rects[r + 1];
                            double width = rects[r + 2];
                            double height = rects[r + 3];

                            if (width > 0 && height > 0 && !double.IsNaN(left) && !double.IsInfinity(left))
                            {
                                if (left < minLeft) minLeft = left;
                                if (left + width > maxRight) maxRight = left + width;
                                if (top < minTop) minTop = top;
                                if (top + height > maxBottom) maxBottom = top + height;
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

        private static string? TryReadWin32EditSelection(IntPtr foregroundHwnd)
        {
            if (foregroundHwnd == IntPtr.Zero) return null;
            try
            {
                uint threadId = GetWindowThreadProcessId(foregroundHwnd, out _);
                if (threadId == 0) return null;

                var gti = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
                if (GetGUIThreadInfo(threadId, ref gti) == IntPtr.Zero || gti.hwndFocus == IntPtr.Zero)
                {
                    return null;
                }

                int start = 0, end = 0;
                SendMessage(gti.hwndFocus, EM_GETSEL, ref start, ref end);
                if (end <= start || start < 0) return null;

                int totalLen = (int)SendMessage(gti.hwndFocus, WM_GETTEXTLENGTH, IntPtr.Zero, IntPtr.Zero);
                if (totalLen <= 0 || totalLen > 200_000 || end > totalLen) return null;

                var sb = new StringBuilder(totalLen + 1);
                SendMessage(gti.hwndFocus, WM_GETTEXT, (IntPtr)(totalLen + 1), sb);
                if (sb.Length >= end)
                {
                    return sb.ToString(start, Math.Min(end - start, MaxSelectionChars));
                }
            }
            catch { }

            return null;
        }
    }
}
