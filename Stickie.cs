// Stickie: sticky notes that stay on the desktop across restarts until you close them.
// Build: build.cmd (uses the C# compiler that ships with Windows, no SDK needed).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("Stickie")]
[assembly: System.Reflection.AssemblyProduct("Stickie")]
[assembly: System.Reflection.AssemblyVersion("0.2.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("0.2.0.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("0.2.0")]

namespace Stickie
{
    static class Program
    {
        const string MutexName = "Local\\Stickie.Single";
        const string ShowEventName = "Local\\Stickie.Show";
        const string ExitEventName = "Local\\Stickie.Exit";

        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--exit")
            {
                ExitRunning();
                return;
            }

            bool first;
            using (var mutex = new Mutex(true, MutexName, out first))
            {
                if (!first)
                {
                    // Already running: bring the notes to the front instead of opening them twice.
                    EventWaitHandle running;
                    if (EventWaitHandle.TryOpenExisting(ShowEventName, out running)) { running.Set(); running.Dispose(); }
                    return;
                }

                Native.SetProcessDPIAware();
                using (var g = Graphics.FromHwnd(IntPtr.Zero)) Ui.Factor = g.DpiX / 96f;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                var notes = new Notes();
                var ui = SynchronizationContext.Current;
                var show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
                var quit = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
                var listener = new Thread(() =>
                {
                    while (true)
                    {
                        var signal = WaitHandle.WaitAny(new WaitHandle[] { show, quit });
                        try
                        {
                            if (signal == 0) ui.Post(state => notes.BringAllToFront(), null);
                            else ui.Post(state => notes.Quit(), null);
                        }
                        catch (Exception) { return; }
                    }
                });
                listener.IsBackground = true;
                listener.Start();

                Startup.Enable();
                Startup.EnsureStartMenuShortcut();
                Application.Run(notes);
                GC.KeepAlive(mutex);
            }
        }

        /// <summary>Stickie.exe --exit: quits the running Stickie with every note kept, and waits until it has.</summary>
        static void ExitRunning()
        {
            EventWaitHandle quit;
            if (!EventWaitHandle.TryOpenExisting(ExitEventName, out quit)) return;
            using (quit) quit.Set();
            using (var mutex = new Mutex(false, MutexName))
            {
                try { if (mutex.WaitOne(10000)) mutex.ReleaseMutex(); }
                catch (AbandonedMutexException) { mutex.ReleaseMutex(); }
            }
        }
    }

    /// <summary>The open notes. The app runs while at least one is open.</summary>
    sealed class Notes : ApplicationContext
    {
        readonly List<NoteForm> open = new List<NoteForm>();

        public Notes()
        {
            var ids = Store.OpenIds();
            if (ids.Count == 0) ids.Add(Store.NewId());
            foreach (var id in ids) Add(new NoteForm(this, id, null));
        }

        void Add(NoteForm note)
        {
            open.Add(note);
            note.FormClosed += (s, e) =>
            {
                open.Remove(note);
                if (open.Count == 0) ExitThread();
            };
            note.Show();
        }

        public void NewNote(NoteForm from)
        {
            var note = new NoteForm(this, Store.NewId(), from);
            Add(note);
            note.BringNoteToFront();
        }

        /// <summary>Brings back the most recently closed note (Ctrl+Shift+T).</summary>
        public void ReopenLatest()
        {
            var id = Store.LatestClosed();
            if (id == null) System.Media.SystemSounds.Beep.Play();
            else Reopen(id);
        }

        /// <summary>Brings back a closed note, where it was and as it was.</summary>
        public void Reopen(string id)
        {
            if (open.Any(note => note.Id == id) || !Store.Reopen(id)) return;
            var reopened = new NoteForm(this, id, null);
            Add(reopened);
            reopened.BringNoteToFront();
            Startup.Enable();
        }

        public void BringAllToFront()
        {
            foreach (var note in open.ToArray()) note.BringNoteToFront();
        }

        /// <summary>True while quitting with --exit: the notes close but stay open for the next start.</summary>
        public bool Quitting { get; private set; }

        public void Quit()
        {
            Quitting = true;
            foreach (var note in open.ToArray()) note.Close();
        }

        /// <summary>You closed a note: it leaves the startup set. Closing the last one also stops Stickie starting at sign-in.</summary>
        public void ClosedByUser(NoteForm note, bool empty)
        {
            Store.Retire(note.Id, empty);
            if (open.Count == 1 && open[0] == note) Startup.Disable();
        }
    }

    sealed class NoteForm : Form
    {
        public readonly string Id;
        readonly Notes notes;
        readonly NoteBox box;
        readonly EdgePanel header, body;
        readonly EdgeFlow toolbar;
        readonly ToolButton add, history, palette, pin, close, bold, italic, underline, strike, bullets;
        readonly ToolTip tips = new ToolTip();
        readonly System.Windows.Forms.Timer saveTimer = new System.Windows.Forms.Timer();
        Theme theme = Theme.All[0];
        bool loading;

        public NoteForm(Notes notes, string id, NoteForm from)
        {
            this.notes = notes;
            Id = id;
            Text = "Stickie";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Padding = new Padding(Ui.S(3));
            MinimumSize = new Size(Ui.S(180), Ui.S(140));
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

            // Body: the note itself.
            body = new EdgePanel { Dock = DockStyle.Fill, Padding = new Padding(Ui.S(12), Ui.S(8), Ui.S(4), 0) };
            box = new NoteBox
            {
                Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
                Font = new Font("Segoe UI", 11f), ScrollBars = RichTextBoxScrollBars.Vertical, DetectUrls = true,
            };
            box.Shortcut = HandleShortcut;
            box.TextChanged += (s, e) => ScheduleSave();
            box.SelectionChanged += (s, e) => RefreshToolbar();
            box.LinkClicked += (s, e) => { try { Process.Start(e.LinkText); } catch (Exception) { } };
            box.ContextMenuStrip = BuildMenu();
            body.Controls.Add(box);

            // Header: new note on the left; drag to move; colour, pin on top and close on the right.
            header = new EdgePanel { Dock = DockStyle.Top, Height = Ui.S(30) };
            header.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) DragWindow(); };
            add = HeaderButton(0xE710, DockStyle.Left, "New note (Ctrl+N)");
            add.Click += (s, e) => notes.NewNote(this);
            history = HeaderButton(0xE81C, DockStyle.Right, "Closed notes (Ctrl+Shift+T reopens the last one)");
            history.Click += (s, e) => new HistoryPopup(theme, Store.Closed(), notes.Reopen).ShowUnder(this, header);
            palette = HeaderButton(0xE790, DockStyle.Right, "Colour");
            palette.Click += (s, e) => new ColorPopup(theme, chosen => { ApplyTheme(chosen); ScheduleSave(); }).ShowUnder(this, header);
            pin = HeaderButton(0xE718, DockStyle.Right, null);
            pin.Click += (s, e) => SetPinned(!TopMost);
            close = HeaderButton(0xE711, DockStyle.Right, "Close the note. It won't come back after a restart.");
            close.Click += (s, e) => Close();
            header.Controls.Add(add);
            header.Controls.Add(history);
            header.Controls.Add(palette);
            header.Controls.Add(pin);
            header.Controls.Add(close);

            // Toolbar: formatting, like Windows Sticky Notes.
            toolbar = new EdgeFlow
            {
                Dock = DockStyle.Bottom, Height = Ui.S(36), WrapContents = false,
                Padding = new Padding(Ui.S(6), Ui.S(4), 0, Ui.S(4)),
            };
            bold = Format(toolbar, "B", FontStyle.Bold, "Bold (Ctrl+B)", Fx.Bold);
            italic = Format(toolbar, "I", FontStyle.Italic, "Italic (Ctrl+I)", Fx.Italic);
            underline = Format(toolbar, "U", FontStyle.Underline, "Underline (Ctrl+U)", Fx.Underline);
            strike = Format(toolbar, "S", FontStyle.Strikeout, "Strikethrough (Ctrl+T)", Fx.Strike);
            bullets = new ToolButton("•", new Font("Segoe UI", 14f));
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

            ApplyTheme(from != null ? from.theme : theme);
            if (!LoadNote()) PlaceNew(from);
        }

        ToolButton HeaderButton(int glyph, DockStyle dock, string tip)
        {
            var button = new ToolButton(Ui.Glyph(glyph), Ui.Icons(9f)) { Dock = dock, Width = Ui.S(34) };
            if (tip != null) tips.SetToolTip(button, tip);
            return button;
        }

        ToolButton Format(Control toolbar, string text, FontStyle style, string tip, uint effect)
        {
            var button = new ToolButton(text, new Font("Segoe UI", 10.5f, style));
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
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("New note", null, (s, e) => notes.NewNote(this)) { ShortcutKeyDisplayString = "Ctrl+N" });
            var reopen = new ToolStripMenuItem("Reopen last closed note", null, (s, e) => notes.ReopenLatest())
            {
                ShortcutKeyDisplayString = "Ctrl+Shift+T",
            };
            menu.Items.Add(reopen);
            menu.Opening += (s, e) => reopen.Enabled = Store.HasClosed();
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
                case Keys.Control | Keys.N: notes.NewNote(this); return true;
                case Keys.Control | Keys.Shift | Keys.T: notes.ReopenLatest(); return true;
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
            pin.Text = Ui.Glyph(on ? 0xE840 : 0xE718);
            pin.Active = on;
            tips.SetToolTip(pin, on ? "Unpin (stop staying on top)" : "Keep on top of other windows");
            ScheduleSave();
        }


        void ApplyTheme(Theme next)
        {
            theme = next;
            BackColor = header.BackColor = next.Frame;
            body.BackColor = toolbar.BackColor = box.BackColor = next.Paper;
            box.ForeColor = next.Ink;
            foreach (var button in new[] { add, history, palette, pin, close }) button.SetColors(next.Frame, next.Hover, next.Active, next.Ink);
            foreach (var button in new[] { bold, italic, underline, strike, bullets }) button.SetColors(next.Paper, next.Hover, next.Active, next.Ink);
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

        /// <summary>Loads the saved note. False when there is none yet.</summary>
        bool LoadNote()
        {
            var rtf = Store.RtfPath(Id);
            var saved = Store.ReadWindow(Id);
            if (!File.Exists(rtf) && saved == null) return false;
            loading = true;
            try
            {
                if (File.Exists(rtf))
                {
                    try { box.Rtf = File.ReadAllText(rtf); }
                    catch (ArgumentException)
                    {
                        // Unreadable note: keep a copy rather than overwrite it with an empty one.
                        File.Copy(rtf, rtf + ".bad", true);
                    }
                }
                box.ClearUndo();
                Bounds = saved != null && IsOnScreen(saved.Bounds) ? saved.Bounds : DefaultBounds();
                SetPinned(saved != null && saved.Pinned);
                ApplyTheme(Theme.Named(saved != null ? saved.Color : null));
            }
            catch (Exception)
            {
                Bounds = DefaultBounds();
            }
            finally { loading = false; }
            RefreshToolbar();
            return true;
        }

        /// <summary>A new note: next to the one it came from, in the same colour, and saved straight away.</summary>
        void PlaceNew(NoteForm from)
        {
            loading = true;
            var bounds = DefaultBounds();
            if (from != null)
            {
                var step = Ui.S(32);
                var next = new Rectangle(from.Left + step, from.Top + step, bounds.Width, bounds.Height);
                if (IsOnScreen(next)) bounds = next;
            }
            Bounds = bounds;
            SetPinned(false);
            loading = false;
            RefreshToolbar();
            SaveNow();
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
                Store.Write(Store.RtfPath(Id), box.Rtf);
                var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                Store.Write(Store.WindowPath(Id), string.Format(CultureInfo.InvariantCulture,
                    "{0},{1},{2},{3},{4},{5}", b.X, b.Y, b.Width, b.Height, TopMost ? 1 : 0, theme.Name));
            }
            catch (Exception) { }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            SaveNow();
            // Closed by you: this note won't come back. Shutdown, restart and sign-out keep it.
            if (e.CloseReason == CloseReason.UserClosing && !notes.Quitting) notes.ClosedByUser(this, box.TextLength == 0);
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
            Ui.RoundCorners(this, 2); // DWMWCP_ROUND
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

    /// <summary>A small panel that opens under a note's header and closes when you click elsewhere or press Esc.</summary>
    abstract class Popup : Form
    {
        protected readonly Theme Current;
        bool closing;

        protected Popup(Theme current)
        {
            Current = current;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            KeyPreview = true;
            DoubleBuffered = true;
            BackColor = current.Paper;
        }

        /// <summary>Shows the popup centred under the note's header, kept on screen.</summary>
        public void ShowUnder(Form note, Control header)
        {
            var area = Screen.FromControl(note).WorkingArea;
            var x = Math.Max(area.Left, Math.Min(note.Left + (note.Width - Width) / 2, area.Right - Width));
            var y = header.PointToScreen(new Point(0, header.Height)).Y + Ui.S(4);
            if (y + Height > area.Bottom) y = Math.Max(area.Top, header.PointToScreen(Point.Empty).Y - Height - Ui.S(4));
            Location = new Point(x, y);
            Show(note);
            Activate();
        }

        protected void PaintBorder(Graphics g)
        {
            using (var border = new Pen(Color.FromArgb(50, Current.Ink))) g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
        }

        protected void Dismiss()
        {
            if (closing || IsDisposed) return;
            closing = true;
            Close(); // a form shown with Show() disposes itself on Close
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) Dismiss();
            base.OnKeyDown(e);
        }

        // Clicking anywhere else closes the popup.
        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (!closing && IsHandleCreated) BeginInvoke(new Action(Dismiss));
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            closing = true;
            base.OnFormClosed(e);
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
            Ui.RoundCorners(this, 3); // DWMWCP_ROUNDSMALL
        }
    }

    /// <summary>The colour picker: a row of round swatches, the current one checked, the name underneath.</summary>
    sealed class ColorPopup : Popup
    {
        readonly Action<Theme> pick;
        readonly int size = Ui.S(26), gap = Ui.S(10), pad = Ui.S(12), labelHeight = Ui.S(22);
        readonly Font labelFont = new Font("Segoe UI", 9f);
        readonly Font checkFont = Ui.Icons(10f);
        int hover = -1;

        public ColorPopup(Theme current, Action<Theme> pick) : base(current)
        {
            this.pick = pick;
            var count = Theme.All.Length;
            ClientSize = new Size(pad * 2 + count * size + (count - 1) * gap, pad + size + labelHeight + Ui.S(4));
        }

        Rectangle Swatch(int i) { return new Rectangle(pad + i * (size + gap), pad, size, size); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            PaintBorder(g);

            for (var i = 0; i < Theme.All.Length; i++)
            {
                var option = Theme.All[i];
                var circle = Swatch(i);
                if (i == hover || option == Current)
                {
                    var ring = Rectangle.Inflate(circle, Ui.S(3), Ui.S(3));
                    var alpha = option == Current ? 200 : 110;
                    using (var pen = new Pen(Color.FromArgb(alpha, Current.Ink), Math.Max(1.5f, Ui.Factor * 1.5f))) g.DrawEllipse(pen, ring);
                }
                using (var fill = new SolidBrush(option.Frame)) g.FillEllipse(fill, circle);
                using (var edge = new Pen(Color.FromArgb(45, 0, 0, 0))) g.DrawEllipse(edge, circle);
                if (option == Current)
                    TextRenderer.DrawText(g, Ui.Glyph(0xE73E), checkFont, circle, option.Ink,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }

            var name = (hover >= 0 ? Theme.All[hover] : Current).Name;
            var label = new Rectangle(0, pad + size + Ui.S(2), Width, labelHeight);
            TextRenderer.DrawText(g, name, labelFont, label, Color.FromArgb(200, Current.Ink),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        int SwatchAt(Point p)
        {
            for (var i = 0; i < Theme.All.Length; i++)
                if (Rectangle.Inflate(Swatch(i), Ui.S(4), Ui.S(4)).Contains(p)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var at = SwatchAt(e.Location);
            if (at != hover) { hover = at; Cursor = at >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hover = -1;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            var at = SwatchAt(e.Location);
            if (at >= 0) { pick(Theme.All[at]); Dismiss(); }
            base.OnMouseClick(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            labelFont.Dispose();
            checkFont.Dispose();
        }
    }

    /// <summary>Closed notes, newest first: each with its colour, first line, a preview and when it was closed.</summary>
    sealed class HistoryPopup : Popup
    {
        const int MaxRows = 8;
        readonly List<ClosedNote> rows;
        readonly int total;
        readonly Action<string> reopen;
        readonly int pad = Ui.S(8), titleHeight = Ui.S(30), rowHeight = Ui.S(52), footerHeight = Ui.S(26);
        readonly Font headingFont = new Font("Segoe UI Semibold", 9.5f);
        readonly Font titleFont = new Font("Segoe UI Semibold", 9.5f);
        readonly Font textFont = new Font("Segoe UI", 9f);
        readonly Font smallFont = new Font("Segoe UI", 8.5f);
        int hover = -1;

        public HistoryPopup(Theme current, List<ClosedNote> closed, Action<string> reopen) : base(current)
        {
            this.reopen = reopen;
            total = closed.Count;
            rows = closed.Take(MaxRows).ToList();
            var body = rows.Count == 0 ? Ui.S(56) : rows.Count * rowHeight;
            var footer = total > rows.Count ? footerHeight : 0;
            ClientSize = new Size(Ui.S(300), titleHeight + body + footer + pad);
        }

        Rectangle Row(int i) { return new Rectangle(pad, titleHeight + i * rowHeight, Width - pad * 2, rowHeight); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            PaintBorder(g);
            var ink = Current.Ink;
            var left = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;

            TextRenderer.DrawText(g, "Closed notes", headingFont, new Rectangle(pad + Ui.S(8), 0, Width, titleHeight), ink, left);

            if (rows.Count == 0)
            {
                TextRenderer.DrawText(g, "Notes you close show up here.", textFont,
                    new Rectangle(0, titleHeight, Width, Ui.S(48)), Color.FromArgb(160, ink),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }

            for (var i = 0; i < rows.Count; i++)
            {
                var note = rows[i];
                var row = Row(i);
                if (i == hover)
                    using (var fill = new SolidBrush(Current.Hover))
                    using (var path = Ui.RoundedRect(row, Ui.S(6))) g.FillPath(fill, path);

                // A small picture of the note in its own colour.
                var chip = new Rectangle(row.X + Ui.S(8), row.Y + (row.Height - Ui.S(30)) / 2, Ui.S(26), Ui.S(30));
                using (var path = Ui.RoundedRect(chip, Ui.S(4)))
                {
                    using (var paper = new SolidBrush(note.Theme.Paper)) g.FillPath(paper, path);
                    g.SetClip(path);
                    using (var frame = new SolidBrush(note.Theme.Frame)) g.FillRectangle(frame, chip.X, chip.Y, chip.Width, Ui.S(8));
                    g.ResetClip();
                    using (var edge = new Pen(Color.FromArgb(50, 0, 0, 0))) g.DrawPath(edge, path);
                }

                var textLeft = chip.Right + Ui.S(10);
                var when = Ui.Ago(note.ClosedAt);
                var whenWidth = TextRenderer.MeasureText(when, smallFont).Width;
                var top = new Rectangle(textLeft, row.Y + Ui.S(7), row.Right - textLeft - whenWidth - Ui.S(10), Ui.S(20));
                TextRenderer.DrawText(g, note.Title, titleFont, top, ink, left);
                TextRenderer.DrawText(g, when, smallFont, new Rectangle(row.Right - whenWidth - Ui.S(6), top.Y, whenWidth, top.Height),
                    Color.FromArgb(140, ink), TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                var preview = note.Preview.Length > 0 ? note.Preview : "No more text";
                TextRenderer.DrawText(g, preview, textFont,
                    new Rectangle(textLeft, top.Bottom, row.Right - textLeft - Ui.S(6), Ui.S(20)), Color.FromArgb(160, ink), left);
            }

            if (total > rows.Count)
                TextRenderer.DrawText(g, string.Format("{0} older notes not shown", total - rows.Count), smallFont,
                    new Rectangle(0, titleHeight + rows.Count * rowHeight, Width, footerHeight), Color.FromArgb(140, ink),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        int RowAt(Point p)
        {
            for (var i = 0; i < rows.Count; i++) if (Row(i).Contains(p)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var at = RowAt(e.Location);
            if (at != hover) { hover = at; Cursor = at >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hover = -1;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            var at = RowAt(e.Location);
            if (at >= 0) { Dismiss(); reopen(rows[at].Id); }
            base.OnMouseClick(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            headingFont.Dispose();
            titleFont.Dispose();
            textFont.Dispose();
            smallFont.Dispose();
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
        Color normal, hoverColor, activeColor;
        bool active, hover;

        public ToolButton(string text, Font font)
        {
            Text = text;
            Font = font;
            AutoSize = false;
            Size = new Size(Ui.S(32), Ui.S(28));
            Margin = new Padding(0, 0, Ui.S(2), 0);
            TextAlign = ContentAlignment.MiddleCenter;
            UseMnemonic = false;
            Cursor = Cursors.Hand;
        }

        public void SetColors(Color background, Color hover, Color pressed, Color ink)
        {
            normal = background;
            hoverColor = hover;
            activeColor = pressed;
            ForeColor = ink;
            Repaint();
        }

        public bool Active
        {
            get { return active; }
            set { active = value; Repaint(); }
        }

        void Repaint() { BackColor = hover ? hoverColor : active ? activeColor : normal; }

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

    /// <summary>
    /// Each open note is a pair of files in notes\: &lt;id&gt;.rtf (the text) and &lt;id&gt;.txt
    /// (x,y,width,height,pinned,colour). A note you close moves to closed\, so it can still be recovered.
    /// </summary>
    static class Store
    {
        internal static string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Stickie");

        const int KeepClosed = 50;

        static string NotesDir { get { return Path.Combine(Dir, "notes"); } }
        static string ClosedDir { get { return Path.Combine(Dir, "closed"); } }

        public static string RtfPath(string id) { return Path.Combine(NotesDir, id + ".rtf"); }
        public static string WindowPath(string id) { return Path.Combine(NotesDir, id + ".txt"); }

        public static string NewId()
        {
            var id = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
            while (File.Exists(RtfPath(id)) || File.Exists(WindowPath(id))) id += "x";
            return id;
        }

        public static List<string> OpenIds()
        {
            MigrateSingleNote();
            if (!Directory.Exists(NotesDir)) return new List<string>();
            return Directory.GetFiles(NotesDir, "*.rtf").Concat(Directory.GetFiles(NotesDir, "*.txt"))
                .Select(Path.GetFileNameWithoutExtension).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(id => id, StringComparer.Ordinal).ToList();
        }

        /// <summary>Stickie 0.1 kept one note in note.rtf and window.txt.</summary>
        static void MigrateSingleNote()
        {
            var rtf = Path.Combine(Dir, "note.rtf");
            var window = Path.Combine(Dir, "window.txt");
            if (!File.Exists(rtf) && !File.Exists(window)) return;
            try
            {
                Directory.CreateDirectory(NotesDir);
                var id = NewId();
                if (File.Exists(rtf)) File.Move(rtf, RtfPath(id));
                if (File.Exists(window)) File.Move(window, WindowPath(id));
            }
            catch (Exception) { }
        }

        public static void Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temp = path + ".tmp";
            File.WriteAllText(temp, text);
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }

        /// <summary>A closed note leaves notes\. An empty one is deleted; the rest go to closed\, newest 50 kept.</summary>
        public static void Retire(string id, bool empty)
        {
            try
            {
                if (empty)
                {
                    File.Delete(RtfPath(id));
                    File.Delete(WindowPath(id));
                    return;
                }
                Directory.CreateDirectory(ClosedDir);
                foreach (var path in new[] { RtfPath(id), WindowPath(id) })
                {
                    if (!File.Exists(path)) continue;
                    var target = Path.Combine(ClosedDir, Path.GetFileName(path));
                    if (File.Exists(target)) File.Delete(target);
                    File.Move(path, target);
                    File.SetLastWriteTime(target, DateTime.Now); // the closing order, for reopening
                }
                foreach (var path in ClosedNotes().Skip(KeepClosed))
                {
                    File.Delete(path);
                    File.Delete(Path.ChangeExtension(path, ".txt"));
                }
            }
            catch (Exception) { }
        }

        /// <summary>Closed notes' text files, most recently closed first.</summary>
        static IEnumerable<string> ClosedNotes()
        {
            if (!Directory.Exists(ClosedDir)) return new string[0];
            return Directory.GetFiles(ClosedDir, "*.rtf").OrderByDescending(File.GetLastWriteTimeUtc);
        }

        /// <summary>The closed notes for the history list, most recently closed first.</summary>
        public static List<ClosedNote> Closed()
        {
            var list = new List<ClosedNote>();
            using (var reader = new RichTextBox())
            {
                foreach (var path in ClosedNotes())
                {
                    var text = "";
                    try { reader.Rtf = File.ReadAllText(path); text = reader.Text; }
                    catch (Exception) { }
                    var lines = text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).ToList();
                    var saved = ReadWindowFile(Path.ChangeExtension(path, ".txt"));
                    list.Add(new ClosedNote
                    {
                        Id = Path.GetFileNameWithoutExtension(path),
                        Title = lines.Count > 0 ? lines[0] : "Empty note",
                        Preview = string.Join("  ·  ", lines.Skip(1).Take(4)),
                        ClosedAt = File.GetLastWriteTime(path),
                        Theme = Theme.Named(saved != null ? saved.Color : null),
                    });
                }
            }
            return list;
        }

        public static bool HasClosed() { return ClosedNotes().Any(); }

        /// <summary>The id of the most recently closed note, or null when there is none.</summary>
        public static string LatestClosed()
        {
            var latest = ClosedNotes().FirstOrDefault();
            return latest == null ? null : Path.GetFileNameWithoutExtension(latest);
        }

        /// <summary>Moves a closed note back to notes\. False when it is gone.</summary>
        public static bool Reopen(string id)
        {
            try
            {
                var source = Path.Combine(ClosedDir, id + ".rtf");
                if (!File.Exists(source)) return false;
                Directory.CreateDirectory(NotesDir);
                if (!File.Exists(RtfPath(id))) File.Move(source, RtfPath(id));
                var window = Path.ChangeExtension(source, ".txt");
                if (File.Exists(window) && !File.Exists(WindowPath(id))) File.Move(window, WindowPath(id));
                return true;
            }
            catch (Exception) { return false; }
        }

        public static SavedWindow ReadWindow(string id) { return ReadWindowFile(WindowPath(id)); }

        static SavedWindow ReadWindowFile(string path)
        {
            if (!File.Exists(path)) return null;
            var parts = File.ReadAllText(path).Trim().Split(',');
            if (parts.Length < 4) return null;
            var n = new int[5];
            for (var i = 0; i < parts.Length && i < 5; i++)
                if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out n[i])) return null;
            return new SavedWindow
            {
                Bounds = new Rectangle(n[0], n[1], n[2], n[3]),
                Pinned = n[4] == 1,
                Color = parts.Length > 5 ? parts[5] : null,
            };
        }
    }

    sealed class ClosedNote
    {
        public string Id, Title, Preview;
        public DateTime ClosedAt;
        public Theme Theme;
    }

    sealed class SavedWindow
    {
        public Rectangle Bounds;
        public bool Pinned;
        public string Color;
    }

    /// <summary>A note colour: the header and frame, the paper, the text, and the button states.</summary>
    sealed class Theme
    {
        public static readonly Theme[] All =
        {
            new Theme("Yellow", 0xF7E37C, 0xFFF8C6, 0x2B2614, 0xEEDB86, 0xE5CD62),
            new Theme("Green", 0xBFE3AC, 0xE6F5DD, 0x1F2B19, 0xCDE8BE, 0xAFD898),
            new Theme("Pink", 0xF5BCD3, 0xFDE4EF, 0x3A1F2B, 0xF1CADB, 0xEBABC6),
            new Theme("Purple", 0xD6C6F1, 0xEEE6FC, 0x2A2238, 0xDED2F4, 0xC9B6EE),
            new Theme("Blue", 0xB3D6F3, 0xDFEFFC, 0x18293A, 0xC6E0F6, 0xA6CDEF),
            new Theme("Gray", 0xD9D9D9, 0xF2F2F2, 0x262626, 0xE1E1E1, 0xCBCBCB),
            new Theme("Charcoal", 0x3B3B3B, 0x4A4A4A, 0xEDEDED, 0x5A5A5A, 0x676767),
        };

        public readonly string Name;
        public readonly Color Frame, Paper, Ink, Hover, Active;

        Theme(string name, int frame, int paper, int ink, int hover, int active)
        {
            Name = name;
            Frame = Rgb(frame);
            Paper = Rgb(paper);
            Ink = Rgb(ink);
            Hover = Rgb(hover);
            Active = Rgb(active);
        }

        public static Theme Named(string name)
        {
            foreach (var theme in All)
                if (string.Equals(theme.Name, name, StringComparison.OrdinalIgnoreCase)) return theme;
            return All[0];
        }

        static Color Rgb(int value) { return Color.FromArgb((value >> 16) & 0xFF, (value >> 8) & 0xFF, value & 0xFF); }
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
        /// A Start menu shortcut, so Windows Search finds Stickie. It stays after you close your notes,
        /// so you can search for Stickie to start a new one.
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
                    linkType.InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { "Sticky notes" });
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

        /// <summary>A Segoe MDL2 Assets icon by its code point.</summary>
        public static string Glyph(int codePoint) { return ((char)codePoint).ToString(); }

        public static GraphicsPath RoundedRect(Rectangle r, int radius)
        {
            var d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d - 1, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d - 1, r.Bottom - d - 1, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d - 1, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        /// <summary>"Just now", "5 min ago", "14:32" today, "Yesterday", or "28 Nov".</summary>
        public static string Ago(DateTime when)
        {
            var now = DateTime.Now;
            var minutes = (int)(now - when).TotalMinutes;
            if (minutes < 1) return "Just now";
            if (minutes < 60) return minutes + " min ago";
            if (when.Date == now.Date) return when.ToString("HH:mm", CultureInfo.InvariantCulture);
            if (when.Date == now.Date.AddDays(-1)) return "Yesterday";
            return when.ToString(when.Year == now.Year ? "d MMM" : "d MMM yyyy", CultureInfo.InvariantCulture);
        }

        /// <summary>Windows 11 rounded corners; older Windows ignores it.</summary>
        public static void RoundCorners(Form form, int preference)
        {
            try { Native.DwmSetWindowAttribute(form.Handle, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref preference, sizeof(int)); }
            catch (Exception) { }
        }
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
