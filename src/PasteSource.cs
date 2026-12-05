using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace Stickies_Window
{
    // Pasting a screenshot (or any copied picture) with where it came from.
    //
    // Works with the normal Windows screenshot shortcuts (Win+Shift+S, PrtScn, Alt+PrtScn, "Copy image"):
    // the clipboard is watched, and when a picture lands on it we remember which window was in front (its title,
    // its program and, for a browser, the address of the page). When that picture is pasted into a note:
    //   - the picture gets the page (or program) as its link, the same link a picture gets from Ctrl+K
    //     (click it to open, double-click to change), and
    //   - the window title and the address are added as text under the picture.
    //
    // This is separate from Alt+Shift+S (Screenshot.cs), which opens a brand new note by itself.
    // Everything this does is written to  %AppData%\Stickies_Window\screenshot-links.log

    static class ShotLog
    {
        static readonly object gate = new object();

        public static string FilePath { get { return Path.Combine(Store.ConfigFolder, "screenshot-links.log"); } }

        public static void Write(string message)
        {
            try
            {
                lock (gate)
                {
                    Directory.CreateDirectory(Store.ConfigFolder);
                    File.AppendAllText(FilePath, DateTime.Now.ToString("HH:mm:ss.fff") + "  " + message + "\r\n");
                }
            }
            catch { }
        }

        // First part of a long string, on one line
        public static string Head(string s, int n)
        {
            if (s == null) return "(null)";
            s = Regex.Replace(s, @"\s+", " ");
            return s.Length > n ? s.Substring(0, n) + "... (" + s.Length + " chars)" : s;
        }
    }

    // Watches the clipboard for pictures and remembers which window they were taken from
    class ScreenshotWatcher
    {
        // ---- Windows API ----
        [DllImport("user32.dll")] static extern bool AddClipboardFormatListener(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
        [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder sb, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder sb, int max);

        delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint thread, uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);

        const int WM_CLIPBOARDUPDATE = 0x031D;
        const uint EVENT_SYSTEM_FOREGROUND = 3, WINEVENT_OUTOFCONTEXT = 0;

        // the screenshot overlay itself: it takes the foreground while you drag the selection
        static readonly string[] SnippingTools = { "snippingtool", "screenclippinghost", "screensketch", "snipandsketch" };
        // the desktop and taskbar: never the thing that was captured
        static readonly string[] ShellClasses = { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd" };
        // programs that are only a frame around other windows: their file is no use as a link
        static readonly string[] NoLinkPrograms = { "applicationframehost", "explorer", "shellexperiencehost", "searchhost", "startmenuexperiencehost" };

        class ClipWindow : NativeWindow
        {
            readonly ScreenshotWatcher owner;
            public ClipWindow(ScreenshotWatcher o) { owner = o; CreateHandle(new CreateParams()); }
            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_CLIPBOARDUPDATE) owner.OnClipboardUpdate();
                base.WndProc(ref m);
            }
            public void Close() { if (Handle != IntPtr.Zero) DestroyHandle(); }
        }

        readonly Action<string> notify;
        readonly Dictionary<uint, SourceInfo> sources = new Dictionary<uint, SourceInfo>();
        readonly Queue<uint> order = new Queue<uint>();
        readonly object gate = new object();
        readonly int ownPid = Process.GetCurrentProcess().Id;
        ClipWindow window;
        IntPtr hook = IntPtr.Zero;
        WinEventProc hookProc;                    // kept so it isn't collected while Windows still calls it
        IntPtr lastOutside = IntPtr.Zero;         // the last window in front that wasn't the overlay, the desktop or one of our notes
        uint lastSeq;
        System.Windows.Forms.Timer settle;

        public ScreenshotWatcher(Action<string> showNotice) { notify = showNotice; }

        public bool Running { get { return window != null; } }

        public void Start()
        {
            if (Running) return;
            try
            {
                window = new ClipWindow(this);
                if (!AddClipboardFormatListener(window.Handle)) ShotLog.Write("could not listen to the clipboard (error " + Marshal.GetLastWin32Error() + ")");
                hookProc = OnForeground;
                hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, hookProc, 0, 0, WINEVENT_OUTOFCONTEXT);
                if (hook == IntPtr.Zero) ShotLog.Write("could not watch which window is in front");
                settle = new System.Windows.Forms.Timer();
                settle.Interval = 150;
                settle.Tick += (s, e) => { settle.Stop(); HandleCapture(GetClipboardSequenceNumber(), false); };
                OnForeground(IntPtr.Zero, 0, GetForegroundWindow(), 0, 0, 0, 0);
                ShotLog.Write("screenshot links: started");
            }
            catch (Exception ex) { ShotLog.Write("start failed: " + ex.Message); Stop(); }
        }

        public void Stop()
        {
            try
            {
                if (hook != IntPtr.Zero) UnhookWinEvent(hook);
                hook = IntPtr.Zero;
                if (window != null) { RemoveClipboardFormatListener(window.Handle); window.Close(); }
                window = null;
                if (settle != null) { settle.Dispose(); settle = null; }
            }
            catch { }
        }

        // ---- which window was in front ----
        string ProcessOf(IntPtr hwnd, out uint pid)
        {
            pid = 0;
            if (hwnd == IntPtr.Zero) return "";
            GetWindowThreadProcessId(hwnd, out pid);
            try { return Process.GetProcessById((int)pid).ProcessName.ToLowerInvariant(); }
            catch { return ""; }
        }

        static string TitleOf(IntPtr hwnd)
        {
            var sb = new StringBuilder(256);
            GetWindowText(hwnd, sb, 256);
            return sb.ToString();
        }

        static bool IsShellWindow(IntPtr hwnd)
        {
            var sb = new StringBuilder(64);
            GetClassName(hwnd, sb, 64);
            return Array.IndexOf(ShellClasses, sb.ToString()) >= 0;
        }

        static bool IsIn(string[] list, string name)
        {
            return Array.IndexOf(list, name) >= 0;
        }

        // Is this a window that could be what a screenshot shows (not the overlay, desktop, taskbar or our own notes)?
        bool IsCapturable(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            uint pid;
            string name = ProcessOf(hwnd, out pid);
            if (pid == ownPid || IsIn(SnippingTools, name) || IsShellWindow(hwnd)) return false;
            return true;
        }

        void OnForeground(IntPtr h, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            if (IsCapturable(hwnd)) lastOutside = hwnd;
        }

        // ---- a picture arrives on the clipboard ----
        void OnClipboardUpdate()
        {
            uint seq = GetClipboardSequenceNumber();
            if (seq == lastSeq) return;
            lastSeq = seq;
            if (settle != null) { settle.Stop(); settle.Start(); }     // give the program that filled the clipboard a moment to finish
        }

        // fromTest: the user asked for a test read; no clipboard picture is needed
        void HandleCapture(uint seq, bool fromTest)
        {
            bool image = fromTest;
            if (!fromTest)
            {
                for (int i = 0; i < 6; i++)
                {
                    try { image = Clipboard.ContainsImage(); break; }
                    catch { Thread.Sleep(40); }
                }
                ShotLog.Write("clipboard changed (#" + seq + "), picture on it: " + image);
                if (!image) return;
            }

            IntPtr fg = GetForegroundWindow();
            uint fpid;
            string fgName = ProcessOf(fg, out fpid);
            if (fpid == ownPid)
            {
                // copied from inside Stickies_Window: whatever was in front before is no longer the source
                ShotLog.Write("-> copied inside Stickies_Window, no source for #" + seq);
                if (fromTest) notify("Test: switch to your browser, not to Stickies_Window.");
                return;
            }

            IntPtr target = IsCapturable(fg) ? fg : lastOutside;
            uint tpid;
            string tName = ProcessOf(target, out tpid);
            ShotLog.Write("in front now: " + fgName + " [" + ShotLog.Head(TitleOf(fg), 50) + "]; " +
                          "using: " + tName + " [" + ShotLog.Head(TitleOf(target), 60) + "]");
            if (target == IntPtr.Zero)
            {
                ShotLog.Write("-> no window to use for #" + seq);
                return;
            }

            // reading the address can take a moment: do it away from the screen thread
            IntPtr hwndForRead = target;
            bool noLinkProgram = IsIn(NoLinkPrograms, tName);
            var worker = new Thread(() =>
            {
                SourceInfo info = SourceDetector.Detect(hwndForRead);
                if (noLinkProgram) info.ExePath = null;
                ShotLog.Write("-> source for #" + seq + ": app=[" + ShotLog.Head(info.App, 40) + "] title=[" + ShotLog.Head(info.Title, 60) +
                              "] address=[" + (info.Url ?? "(none)") + "] program=[" + ShotLog.Head(info.ExePath, 60) + "]");
                if (info.Title.Length > 0 || info.Link != null)
                    lock (gate)
                    {
                        sources[seq] = info;
                        order.Enqueue(seq);
                        while (order.Count > 8) sources.Remove(order.Dequeue());
                    }
                if (fromTest)
                    notify(info.Url != null ? "Test: found " + info.Url
                         : "Test: no web address found (" + info.Describe() + "). See the log.");
            });
            worker.IsBackground = true;
            worker.Start();
        }

        // What was recorded for the picture that is on the clipboard right now (null if nothing)
        public SourceInfo SourceFor(uint clipboardSeq)
        {
            lock (gate)
            {
                SourceInfo s;
                return sources.TryGetValue(clipboardSeq, out s) ? s : null;
            }
        }

        // Tray menu test: after 3 seconds (time to switch to the browser) read the window that is in front
        public void TestRead()
        {
            notify("Switch to your browser now. Reading its address in 3 seconds...");
            var t = new System.Windows.Forms.Timer();
            t.Interval = 3000;
            t.Tick += (s, e) =>
            {
                t.Stop(); t.Dispose();
                ShotLog.Write("---- manual test ----");
                HandleCapture(GetClipboardSequenceNumber(), true);
            };
            t.Start();
        }
    }

    // The note side
    partial class NoteForm
    {
        [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();

        // Ctrl+V and the Paste menu. If the clipboard holds a picture whose source we recorded, paste it, link it
        // to the page (or program) it came from and put the title and address under it. Returns false when there
        // is nothing recorded, so the normal paste runs instead.
        public bool PasteWithSource()
        {
            ScreenshotWatcher watcher = NoteManager.Instance.Shots;
            if (watcher == null || !watcher.Running) return false;
            SourceInfo src = watcher.SourceFor(GetClipboardSequenceNumber());
            if (src == null) return false;

            int from = text.SelectionStart;
            text.Paste();
            int to = text.SelectionStart;
            ShotLog.Write("pasted a picture with a recorded source: the caret moved " + (to - from) + " place(s)");
            try { AttachSource(from, to, src); }
            catch (Exception ex) { ShotLog.Write("attaching the source failed: " + ex.GetType().Name + ": " + ex.Message); }
            return true;
        }

        // The menu's Paste: our paste, else the web-image paste, else the plain one
        public void PasteSmart()
        {
            if (!(PasteWithSource() || PasteWebImage())) text.Paste();
        }

        // The pasted picture(s) between from and to get the link; the title and address go under them as text
        void AttachSource(int from, int to, SourceInfo src)
        {
            string link = src.Link;
            bool pictureFound = false;
            int ss, sl;
            Point view = SaveView(out ss, out sl);
            try
            {
                for (int i = from; i < to; i++)
                {
                    string hash = ImageHashRaw(i);
                    if (hash == null) continue;
                    pictureFound = true;
                    if (!string.IsNullOrEmpty(link) && FindLink(hash) == null) { SetLink(hash, link); SetOrdinalLink(i, link); }
                }
            }
            catch (Exception ex) { ShotLog.Write("linking failed: " + ex.Message); }
            finally { RestoreView(view, ss, sl); }
            ShotLog.Write(pictureFound ? "-> picture linked to " + (link ?? "(nothing)") : "-> no picture found in what was pasted");
            if (!pictureFound || !Store.Config.ScreenshotText) return;

            // title (and program), then the address, on their own lines under the picture
            string line = "\n" + src.Describe();
            if (!string.IsNullOrEmpty(src.App) && src.Title.Length > 0 && src.Title.IndexOf(src.App, StringComparison.OrdinalIgnoreCase) < 0)
                line += "  (" + src.App + ")";
            if (!string.IsNullOrEmpty(src.Url)) line += "\n" + src.Url;
            line += "\n";
            text.Select(to, 0);
            text.SelectedText = line;
        }
    }
}
