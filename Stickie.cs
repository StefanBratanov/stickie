// Stickie: one sticky note that stays on the desktop across restarts until you close it.
// Build: build.cmd (uses the C# compiler that ships with Windows, no SDK needed).
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("Stickie")]
[assembly: System.Reflection.AssemblyProduct("Stickie")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]

namespace Stickie
{
    static class Program
    {
        const string ShowEventName = "Local\\Stickie.Show";

        [STAThread]
        static void Main()
        {
            bool first;
            using (var mutex = new Mutex(true, "Local\\Stickie.Single", out first))
            {
                if (!first)
                {
                    // Already running: bring the note to the front instead of opening a second one.
                    EventWaitHandle running;
                    if (EventWaitHandle.TryOpenExisting(ShowEventName, out running)) { running.Set(); running.Dispose(); }
                    return;
                }

                Native.SetProcessDPIAware();
                using (var g = Graphics.FromHwnd(IntPtr.Zero)) Ui.Factor = g.DpiX / 96f;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                var form = new NoteForm();
                var show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
                var listener = new Thread(() =>
                {
                    while (show.WaitOne())
                    {
                        try { form.BeginInvoke(new Action(form.BringNoteToFront)); } catch (Exception) { return; }
                    }
                });
                listener.IsBackground = true;
                listener.Start();

                Startup.Enable();
                Startup.EnsureStartMenuShortcut();
                Application.Run(form);
                GC.KeepAlive(mutex);
            }
        }
    }

    sealed class NoteForm : Form
    {
        static readonly Color Frame = Color.FromArgb(0xF7, 0xE3, 0x7C);
        static readonly Color Paper = Color.FromArgb(0xFF, 0xF8, 0xC6);
        static readonly Color Ink = Color.FromArgb(0x2B, 0x26, 0x14);

        readonly NoteBox box;
        readonly ToolButton pin, bold, italic, underline, strike, bullets;
        readonly ToolTip tips = new ToolTip();
        readonly System.Windows.Forms.Timer saveTimer = new System.Windows.Forms.Timer();
        bool loading;

        public NoteForm()
        {
            Text = "Stickie";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            BackColor = Frame;
            Padding = new Padding(Ui.S(3));
            MinimumSize = new Size(Ui.S(180), Ui.S(140));
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

            // Body: the note itself.
            var body = new EdgePanel { Dock = DockStyle.Fill, BackColor = Paper, Padding = new Padding(Ui.S(12), Ui.S(8), Ui.S(4), 0) };
            box = new NoteBox
            {
                Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = Paper, ForeColor = Ink,
                Font = new Font("Segoe UI", 11f), ScrollBars = RichTextBoxScrollBars.Vertical, DetectUrls = true,
            };
            box.Shortcut = HandleShortcut;
            box.TextChanged += (s, e) => ScheduleSave();
            box.SelectionChanged += (s, e) => RefreshToolbar();
            box.LinkClicked += (s, e) => { try { Process.Start(e.LinkText); } catch (Exception) { } };
            box.ContextMenuStrip = BuildMenu();
            body.Controls.Add(box);

            // Header: drag to move, pin on top, close.
            var header = new EdgePanel { Dock = DockStyle.Top, Height = Ui.S(30), BackColor = Frame };
            header.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) DragWindow(); };
            pin = new ToolButton("\uE718", Ui.Icons(9f), Frame) { Dock = DockStyle.Right, Width = Ui.S(34) };
            pin.Click += (s, e) => SetPinned(!TopMost);
            var close = new ToolButton("\uE711", Ui.Icons(9f), Frame) { Dock = DockStyle.Right, Width = Ui.S(34) };
            close.Click += (s, e) => Close();
            tips.SetToolTip(close, "Close the note. It won't come back after a restart.");
            header.Controls.Add(pin);
            header.Controls.Add(close);

            // Toolbar: formatting, like Windows Sticky Notes.
            var toolbar = new EdgeFlow
            {
                Dock = DockStyle.Bottom, Height = Ui.S(36), BackColor = Paper, WrapContents = false,
                Padding = new Padding(Ui.S(6), Ui.S(4), 0, Ui.S(4)),
            };
            bold = Format(toolbar, "B", FontStyle.Bold, "Bold (Ctrl+B)", Fx.Bold);
            italic = Format(toolbar, "I", FontStyle.Italic, "Italic (Ctrl+I)", Fx.Italic);
            underline = Format(toolbar, "U", FontStyle.Underline, "Underline (Ctrl+U)", Fx.Underline);
            strike = Format(toolbar, "S", FontStyle.Strikeout, "Strikethrough (Ctrl+T)", Fx.Strike);
            bullets = new ToolButton("•", new Font("Segoe UI", 14f), Paper);
            bullets.Click += (s, e) => ToggleBullets();
            tips.SetToolTip(bullets, "Bullets (Ctrl+Shift+L)");
            toolbar.Controls.Add(bullets);

            // Fill first, then the edges: WinForms docks the last-added control first.
            Controls.Add(body);
            Controls.Add(toolbar);
            Controls.Add(header);

            saveTimer.Interval = 400;
            saveTimer.Tick += (s, e) => SaveNow();
            Move += (s, e) => ScheduleSave();
            Resize += (s, e) => ScheduleSave();

            LoadNote();
        }

        ToolButton Format(Control toolbar, string text, FontStyle style, string tip, uint effect)
        {
            var button = new ToolButton(text, new Font("Segoe UI", 10.5f, style), Paper);
            button.Click += (s, e) => ToggleEffect(effect);
            tips.SetToolTip(button, tip);
            toolbar.Controls.Add(button);
            return button;
        }

        ContextMenuStrip BuildMenu()
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("Cut", null, (s, e) => box.Cut());
            menu.Items.Add("Copy", null, (s, e) => box.Copy());
            menu.Items.Add("Paste", null, (s, e) => box.PastePlain());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Select all", null, (s, e) => box.SelectAll());
            return menu;
        }

        bool HandleShortcut(Keys keys)
        {
            switch (keys)
            {
                case Keys.Control | Keys.B: ToggleEffect(Fx.Bold); return true;
                case Keys.Control | Keys.I: ToggleEffect(Fx.Italic); return true;
                case Keys.Control | Keys.U: ToggleEffect(Fx.Underline); return true;
                case Keys.Control | Keys.T: ToggleEffect(Fx.Strike); return true;
                case Keys.Control | Keys.Shift | Keys.L: ToggleBullets(); return true;
                default: return false;
            }
        }

        void ToggleEffect(uint effect)
        {
            Fx.Set(box, effect, !Fx.IsOn(box, effect));
            RefreshToolbar();
            ScheduleSave();
        }

        void ToggleBullets()
        {
            box.SelectionBullet = !box.SelectionBullet;
            if (box.SelectionBullet) box.BulletIndent = Ui.S(14);
            RefreshToolbar();
            ScheduleSave();
        }

        void RefreshToolbar()
        {
            bold.Active = Fx.IsOn(box, Fx.Bold);
            italic.Active = Fx.IsOn(box, Fx.Italic);
            underline.Active = Fx.IsOn(box, Fx.Underline);
            strike.Active = Fx.IsOn(box, Fx.Strike);
            bullets.Active = box.SelectionBullet;
        }

        void SetPinned(bool on)
        {
            TopMost = on;
            pin.Text = on ? "\uE840" : "\uE718";
            pin.Active = on;
            tips.SetToolTip(pin, on ? "Unpin (stop staying on top)" : "Keep on top of other windows");
            ScheduleSave();
        }

        void DragWindow()
        {
            Native.ReleaseCapture();
            Native.SendMessage(Handle, 0xA1 /* WM_NCLBUTTONDOWN */, (IntPtr)2 /* HTCAPTION */, IntPtr.Zero);
        }

        public void BringNoteToFront()
        {
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Show();
            Activate();
            box.Focus();
        }

        void LoadNote()
        {
            loading = true;
            try
            {
                if (File.Exists(Store.NotePath))
                {
                    try { box.Rtf = File.ReadAllText(Store.NotePath); }
                    catch (ArgumentException)
                    {
                        // Unreadable note: keep a copy rather than overwrite it with an empty one.
                        File.Copy(Store.NotePath, Store.NotePath + ".bad", true);
                    }
                }
                box.ClearUndo();
                var bounds = Store.ReadWindow();
                var pinned = bounds != null && bounds.Item2;
                Bounds = bounds != null && IsOnScreen(bounds.Item1) ? bounds.Item1 : DefaultBounds();
                SetPinned(pinned);
            }
            catch (Exception)
            {
                Bounds = DefaultBounds();
            }
            finally { loading = false; }
            RefreshToolbar();
        }

        static bool IsOnScreen(Rectangle bounds)
        {
            foreach (var screen in Screen.AllScreens)
            {
                var overlap = Rectangle.Intersect(screen.WorkingArea, bounds);
                if (overlap.Width >= Ui.S(60) && overlap.Height >= Ui.S(30)) return true;
            }
            return false;
        }

        static Rectangle DefaultBounds()
        {
            var area = Screen.PrimaryScreen.WorkingArea;
            var size = Ui.S(300);
            return new Rectangle(area.Right - size - Ui.S(24), area.Top + Ui.S(24), size, size);
        }

        void ScheduleSave()
        {
            if (loading || !IsHandleCreated) return;
            saveTimer.Stop();
            saveTimer.Start();
        }

        void SaveNow()
        {
            saveTimer.Stop();
            try
            {
                Store.Write(Store.NotePath, box.Rtf);
                var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                Store.Write(Store.WindowPath, string.Format(CultureInfo.InvariantCulture,
                    "{0},{1},{2},{3},{4}", b.X, b.Y, b.Width, b.Height, TopMost ? 1 : 0));
            }
            catch (Exception) { }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            SaveNow();
            // Closed by you: don't come back at the next sign-in. Shutdown, restart and sign-out keep it.
            if (e.CloseReason == CloseReason.UserClosing) Startup.Disable();
            base.OnFormClosing(e);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int round = 2; // DWMWCP_ROUND: Windows 11 rounded corners
                Native.DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
            }
            catch (Exception) { }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_NCHITTEST)
            {
                base.WndProc(ref m);
                var hit = Edge.HitTest(this, m.LParam);
                if (hit != 0) m.Result = (IntPtr)hit;
                return;
            }
            base.WndProc(ref m);
        }
    }

    /// <summary>Character effects through the rich edit control, so a mixed selection keeps its other formatting.</summary>
    static class Fx
    {
        public const uint Bold = 1, Italic = 2, Underline = 4, Strike = 8;
        const int EM_GETCHARFORMAT = 0x43A, EM_SETCHARFORMAT = 0x444, SCF_SELECTION = 1;

        public static bool IsOn(RichTextBox box, uint effect)
        {
            var cf = new Native.CHARFORMAT();
            cf.cbSize = Marshal.SizeOf(cf);
            Native.SendMessage(box.Handle, EM_GETCHARFORMAT, (IntPtr)SCF_SELECTION, ref cf);
            return (cf.dwMask & effect) != 0 && (cf.dwEffects & effect) != 0;
        }

        public static void Set(RichTextBox box, uint effect, bool on)
        {
            var cf = new Native.CHARFORMAT();
            cf.cbSize = Marshal.SizeOf(cf);
            cf.dwMask = effect;
            cf.dwEffects = on ? effect : 0;
            Native.SendMessage(box.Handle, EM_SETCHARFORMAT, (IntPtr)SCF_SELECTION, ref cf);
        }
    }

    /// <summary>The note's text box: the modern rich edit control, plain-text paste, and the note's shortcuts.</summary>
    sealed class NoteBox : RichTextBox
    {
        static readonly bool HasMsftEdit = Native.LoadLibrary("msftedit.dll") != IntPtr.Zero;
        public Func<Keys, bool> Shortcut;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                if (HasMsftEdit) cp.ClassName = "RICHEDIT50W";
                return cp;
            }
        }

        public void PastePlain()
        {
            if (!Clipboard.ContainsText()) return;
            SelectedText = Clipboard.GetText().Replace("\r\n", "\n");
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.V) || keyData == (Keys.Shift | Keys.Insert)) { PastePlain(); return true; }
            if (Shortcut != null && Shortcut(keyData)) return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void WndProc(ref Message m)
        {
            if (!Edge.PassThrough(this, ref m)) base.WndProc(ref m);
        }
    }

    sealed class ToolButton : Label
    {
        static readonly Color HoverColor = Color.FromArgb(0xEE, 0xDB, 0x86);
        static readonly Color ActiveColor = Color.FromArgb(0xE5, 0xCD, 0x62);
        readonly Color normal;
        bool active, hover;

        public ToolButton(string text, Font font, Color background)
        {
            normal = background;
            Text = text;
            Font = font;
            AutoSize = false;
            Size = new Size(Ui.S(32), Ui.S(28));
            Margin = new Padding(0, 0, Ui.S(2), 0);
            TextAlign = ContentAlignment.MiddleCenter;
            UseMnemonic = false;
            Cursor = Cursors.Hand;
            ForeColor = Color.FromArgb(0x2B, 0x26, 0x14);
            BackColor = normal;
        }

        public bool Active
        {
            get { return active; }
            set { active = value; Repaint(); }
        }

        void Repaint() { BackColor = hover ? HoverColor : active ? ActiveColor : normal; }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Repaint(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Repaint(); base.OnMouseLeave(e); }

        protected override void WndProc(ref Message m)
        {
            if (!Edge.PassThrough(this, ref m)) base.WndProc(ref m);
        }
    }

    sealed class EdgePanel : Panel
    {
        protected override void WndProc(ref Message m)
        {
            if (!Edge.PassThrough(this, ref m)) base.WndProc(ref m);
        }
    }

    sealed class EdgeFlow : FlowLayoutPanel
    {
        protected override void WndProc(ref Message m)
        {
            if (!Edge.PassThrough(this, ref m)) base.WndProc(ref m);
        }
    }

    /// <summary>Resizing from any edge of the borderless note.</summary>
    static class Edge
    {
        const int HTTRANSPARENT = -1;

        public static int HitTest(Form form, IntPtr lParam)
        {
            var p = form.PointToClient(ToPoint(lParam));
            var grip = Ui.S(6);
            bool left = p.X < grip, right = p.X >= form.ClientSize.Width - grip;
            bool top = p.Y < grip, bottom = p.Y >= form.ClientSize.Height - grip;
            if (top && left) return 13;
            if (top && right) return 14;
            if (bottom && left) return 16;
            if (bottom && right) return 17;
            if (left) return 10;
            if (right) return 11;
            if (top) return 12;
            if (bottom) return 15;
            return 0;
        }

        /// <summary>Near the note's edge a child lets the mouse through to the window, which resizes.</summary>
        public static bool PassThrough(Control control, ref Message m)
        {
            if (m.Msg != Native.WM_NCHITTEST) return false;
            var form = control.FindForm();
            if (form == null || HitTest(form, m.LParam) == 0) return false;
            m.Result = (IntPtr)HTTRANSPARENT;
            return true;
        }

        static Point ToPoint(IntPtr lParam)
        {
            var value = lParam.ToInt64();
            return new Point((short)(value & 0xFFFF), (short)((value >> 16) & 0xFFFF));
        }
    }

    static class Store
    {
        internal static string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Stickie");

        public static string NotePath { get { return Path.Combine(Dir, "note.rtf"); } }
        public static string WindowPath { get { return Path.Combine(Dir, "window.txt"); } }

        public static void Write(string path, string text)
        {
            Directory.CreateDirectory(Dir);
            var temp = path + ".tmp";
            File.WriteAllText(temp, text);
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }

        public static Tuple<Rectangle, bool> ReadWindow()
        {
            if (!File.Exists(WindowPath)) return null;
            var parts = File.ReadAllText(WindowPath).Trim().Split(',');
            if (parts.Length < 4) return null;
            var n = new int[5];
            for (var i = 0; i < parts.Length && i < 5; i++)
                if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out n[i])) return null;
            return Tuple.Create(new Rectangle(n[0], n[1], n[2], n[3]), n[4] == 1);
        }
    }

    static class Startup
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static void Enable()
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                    key.SetValue("Stickie", "\"" + Application.ExecutablePath + "\"");
            }
            catch (Exception) { }
        }

        public static void Disable()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey, true))
                    if (key != null) key.DeleteValue("Stickie", false);
            }
            catch (Exception) { }
        }

        /// <summary>
        /// A Start menu shortcut, so Windows Search finds Stickie. It stays after you close the note,
        /// so you can search for Stickie to bring the note back.
        /// </summary>
        public static void EnsureStartMenuShortcut()
        {
            try
            {
                var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Stickie.lnk");
                var exe = Application.ExecutablePath;
                var shellType = Type.GetTypeFromProgID("WScript.Shell");
                var shell = Activator.CreateInstance(shellType);
                try
                {
                    var link = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { path });
                    var linkType = link.GetType();
                    var target = linkType.InvokeMember("TargetPath", BindingFlags.GetProperty, null, link, null) as string;
                    if (File.Exists(path) && string.Equals(target, exe, StringComparison.OrdinalIgnoreCase)) return;
                    linkType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { exe });
                    linkType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { Path.GetDirectoryName(exe) });
                    linkType.InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { "One sticky note" });
                    linkType.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
                    Marshal.FinalReleaseComObject(link);
                }
                finally { Marshal.FinalReleaseComObject(shell); }
            }
            catch (Exception) { }
        }
    }

    static class Ui
    {
        public static float Factor = 1f;

        public static int S(int value) { return (int)Math.Round(value * Factor); }

        public static Font Icons(float points) { return new Font("Segoe MDL2 Assets", points); }
    }

    static class Native
    {
        public const int WM_NCHITTEST = 0x84;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct CHARFORMAT
        {
            public int cbSize;
            public uint dwMask;
            public uint dwEffects;
            public int yHeight;
            public int yOffset;
            public int crTextColor;
            public byte bCharSet;
            public byte bPitchAndFamily;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szFaceName;
        }

        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern bool ReleaseCapture();
        [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref CHARFORMAT lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr LoadLibrary(string name);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    }
}
