using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DshShot
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect32
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    internal sealed class WindowTarget
    {
        public IntPtr Handle;
        public Rectangle Bounds;
        public string Title;

        public WindowTarget(IntPtr handle, Rectangle bounds, string title)
        {
            Handle = handle;
            Bounds = bounds;
            Title = title;
        }
    }

    internal static class Native
    {
        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int command);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out Rect32 rect);
        [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint attach, uint attachTo, bool doAttach);
        [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] public static extern IntPtr SetActiveWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern IntPtr SetFocus(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern void SwitchToThisWindow(IntPtr hWnd, bool altTab);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, StringBuilder text, int max);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hWnd, int index);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out Rect32 value, int size);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
    }

    /// <summary>Snapshot of the visible top-level windows at the moment a capture starts.
    /// EnumWindows walks them in z-order, so the first hit under the pointer is the one the
    /// user can actually see.</summary>
    internal static class WindowTargets
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        private const int DWMWA_CLOAKED = 14;

        public static List<WindowTarget> Collect(Rectangle virtualScreen)
        {
            List<WindowTarget> list = new List<WindowTarget>();
            int selfPid = Process.GetCurrentProcess().Id;
            try
            {
                Native.EnumWindows(delegate(IntPtr hwnd, IntPtr unused)
                {
                    try
                    {
                        if (!Native.IsWindowVisible(hwnd) || Native.IsIconic(hwnd)) return true;
                        uint pid;
                        Native.GetWindowThreadProcessId(hwnd, out pid);
                        if ((int)pid == selfPid) return true;

                        int style = Native.GetWindowLong(hwnd, GWL_EXSTYLE);
                        if ((style & WS_EX_TOOLWINDOW) != 0) return true;

                        string className = ClassOf(hwnd);
                        if (className == "Progman" || className == "WorkerW" || className == "Shell_TrayWnd"
                            || className == "Shell_SecondaryTrayWnd" || className == "Windows.UI.Core.CoreWindow")
                        {
                            return true;
                        }
                        if (IsCloaked(hwnd)) return true;

                        string title = TitleOf(hwnd);
                        if (title.Length == 0) return true;

                        Rectangle bounds = FrameOf(hwnd);
                        if (bounds.Width < 40 || bounds.Height < 30) return true;
                        Rectangle visible = Rectangle.Intersect(bounds, virtualScreen);
                        if (visible.Width < 30 || visible.Height < 24) return true;

                        visible.Offset(-virtualScreen.Left, -virtualScreen.Top);
                        list.Add(new WindowTarget(hwnd, visible, title));
                    }
                    catch
                    {
                        /* one odd window must not hide the rest */
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch
            {
            }
            return list;
        }

        private static string TitleOf(IntPtr hwnd)
        {
            try
            {
                StringBuilder text = new StringBuilder(512);
                int length = Native.GetWindowText(hwnd, text, text.Capacity);
                if (length <= 0) return "";
                string title = text.ToString();
                StringBuilder clean = new StringBuilder(title.Length);
                foreach (char c in title)
                {
                    if (c == '\r' || c == '\n' || c == '\t') clean.Append(' ');
                    else if (c >= ' ') clean.Append(c);
                }
                return clean.ToString().Trim();
            }
            catch
            {
                return "";
            }
        }

        private static string ClassOf(IntPtr hwnd)
        {
            try
            {
                StringBuilder text = new StringBuilder(256);
                int length = Native.GetClassName(hwnd, text, text.Capacity);
                return length > 0 ? text.ToString() : "";
            }
            catch
            {
                return "";
            }
        }

        private static bool IsCloaked(IntPtr hwnd)
        {
            try
            {
                int cloaked;
                return Native.DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0 && cloaked != 0;
            }
            catch
            {
                return false;
            }
        }

        private static Rectangle FrameOf(IntPtr hwnd)
        {
            try
            {
                Rect32 frame;
                int size = Marshal.SizeOf(typeof(Rect32));
                if (Native.DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out frame, size) == 0)
                {
                    Rectangle dwm = Rectangle.FromLTRB(frame.Left, frame.Top, frame.Right, frame.Bottom);
                    if (dwm.Width > 0 && dwm.Height > 0) return dwm;
                }
            }
            catch
            {
            }
            try
            {
                Rect32 raw;
                if (Native.GetWindowRect(hwnd, out raw))
                {
                    return Rectangle.FromLTRB(raw.Left, raw.Top, raw.Right, raw.Bottom);
                }
            }
            catch
            {
            }
            return Rectangle.Empty;
        }
    }

    internal sealed class HotkeyWindow : NativeWindow
    {
        public const int WM_HOTKEY = 0x0312;
        public Action<int> Pressed;

        public HotkeyWindow()
        {
            CreateHandle(new CreateParams());
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY)
            {
                Action<int> handler = Pressed;
                if (handler != null) handler(m.WParam.ToInt32());
                return;
            }
            base.WndProc(ref m);
        }
    }

    internal enum Tool
    {
        Select = 0,
        Rect = 1,
        Ellipse = 2,
        Arrow = 3,
        Pen = 4,
        Highlight = 5,
        Text = 6,
        Mosaic = 7,
    }

    internal enum AnnotationKind
    {
        Rect,
        Ellipse,
        Arrow,
        Pen,
        Highlight,
        Text,
        Mosaic,
    }

    internal sealed class Annotation
    {
        public AnnotationKind Kind;
        public Rectangle Rect = Rectangle.Empty;
        public Point Start;
        public Point End;
        public List<Point> Points;
        public string Text = "";
        public Color Color = Color.White;
        public int Width = 3;

        private Bitmap mosaic;
        private Rectangle mosaicRect = Rectangle.Empty;
        private static Font textFont;

        public static Font TextFont
        {
            get
            {
                if (textFont == null)
                {
                    try
                    {
                        textFont = new Font("Microsoft YaHei UI", 12.5f, FontStyle.Regular, GraphicsUnit.Point);
                    }
                    catch
                    {
                        textFont = new Font(FontFamily.GenericSansSerif, 12.5f, FontStyle.Regular, GraphicsUnit.Point);
                    }
                }
                return textFont;
            }
        }

        public void Draw(Graphics g, Bitmap shot)
        {
            switch (Kind)
            {
                case AnnotationKind.Rect:
                    DrawOutline(g, false);
                    break;
                case AnnotationKind.Ellipse:
                    DrawOutline(g, true);
                    break;
                case AnnotationKind.Arrow:
                    DrawArrow(g);
                    break;
                case AnnotationKind.Pen:
                    DrawStroke(g, false);
                    break;
                case AnnotationKind.Highlight:
                    DrawStroke(g, true);
                    break;
                case AnnotationKind.Text:
                    DrawText(g);
                    break;
                case AnnotationKind.Mosaic:
                    DrawMosaic(g, shot);
                    break;
            }
        }

        public void Dispose()
        {
            if (mosaic != null)
            {
                try { mosaic.Dispose(); } catch { }
                mosaic = null;
            }
        }

        private static Pen MakePen(Color color, int width)
        {
            Pen pen = new Pen(color, Math.Max(1, width));
            pen.LineJoin = LineJoin.Round;
            pen.StartCap = LineCap.Round;
            pen.EndCap = LineCap.Round;
            return pen;
        }

        private void DrawOutline(Graphics g, bool ellipse)
        {
            if (Rect.Width < 1 || Rect.Height < 1) return;
            using (Pen pen = MakePen(Color, Width))
            {
                if (ellipse) g.DrawEllipse(pen, Rect);
                else g.DrawRectangle(pen, Rect.X, Rect.Y, Math.Max(1, Rect.Width - 1), Math.Max(1, Rect.Height - 1));
            }
        }

        private void DrawStroke(Graphics g, bool highlight)
        {
            if (Points == null || Points.Count < 2) return;
            Color color = highlight ? Color.FromArgb(110, Color) : Color;
            int width = highlight ? Math.Max(8, Width) : Width;
            using (Pen pen = MakePen(color, width))
            {
                g.DrawLines(pen, Points.ToArray());
            }
        }

        private void DrawArrow(Graphics g)
        {
            float dx = End.X - Start.X;
            float dy = End.Y - Start.Y;
            float length = (float)Math.Sqrt(dx * dx + dy * dy);
            if (length < 2f) return;
            float angle = (float)Math.Atan2(dy, dx);
            float head = Math.Min(Math.Max(9f, Width * 3.2f), length * 0.55f);
            float baseX = End.X - head * (float)Math.Cos(angle);
            float baseY = End.Y - head * (float)Math.Sin(angle);
            using (Pen pen = MakePen(Color, Width))
            {
                g.DrawLine(pen, Start.X, Start.Y, baseX, baseY);
            }
            float px = -(float)Math.Sin(angle);
            float py = (float)Math.Cos(angle);
            PointF left = new PointF(baseX + px * head * 0.38f, baseY + py * head * 0.38f);
            PointF right = new PointF(baseX - px * head * 0.38f, baseY - py * head * 0.38f);
            using (SolidBrush brush = new SolidBrush(Color))
            {
                g.FillPolygon(brush, new PointF[] { new PointF(End.X, End.Y), left, right });
            }
        }

        private void DrawText(Graphics g)
        {
            if (Text == null || Text.Length == 0) return;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using (SolidBrush shadow = new SolidBrush(Color.FromArgb(165, 0, 0, 0)))
            using (SolidBrush brush = new SolidBrush(Color))
            {
                g.DrawString(Text, TextFont, shadow, Start.X + 1.5f, Start.Y + 1.5f);
                g.DrawString(Text, TextFont, brush, Start.X, Start.Y);
            }
        }

        private void DrawMosaic(Graphics g, Bitmap shot)
        {
            if (Rect.Width < 2 || Rect.Height < 2 || shot == null) return;
            Bitmap tile = EnsureMosaic(shot);
            if (tile == null) return;
            InterpolationMode previous = g.InterpolationMode;
            PixelOffsetMode offset = g.PixelOffsetMode;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(tile, Rect);
            g.InterpolationMode = previous;
            g.PixelOffsetMode = offset;
        }

        private Bitmap EnsureMosaic(Bitmap shot)
        {
            if (mosaic != null && mosaicRect == Rect) return mosaic;
            if (mosaic != null)
            {
                try { mosaic.Dispose(); } catch { }
                mosaic = null;
            }
            int block = 12;
            int smallWidth = Math.Max(1, Rect.Width / block);
            int smallHeight = Math.Max(1, Rect.Height / block);
            try
            {
                Bitmap small = new Bitmap(smallWidth, smallHeight, PixelFormat.Format24bppRgb);
                using (Graphics graphics = Graphics.FromImage(small))
                {
                    graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    graphics.DrawImage(shot, new Rectangle(0, 0, smallWidth, smallHeight), Rect, GraphicsUnit.Pixel);
                }
                mosaic = small;
                mosaicRect = Rect;
                return mosaic;
            }
            catch
            {
                return null;
            }
        }
    }

    internal sealed class OverlayForm : Form
    {
        private sealed class UiTheme
        {
            public Color Accent;
            public Color AccentSoft;
            public Color AccentLine;
            public Color Scrim;
            public Color PillBack;
            public Color PillBorder;
            public Color PanelTop;
            public Color PanelBottom;
            public Color PanelBorder;
            public Color PanelHighlight;
            public Color PanelBottomEdge;
            public Color Icon;
            public Color IconMuted;
            public Color TextPrimary;
            public Color TextSecondary;
            public Color TextTertiary;
            public Color Danger;
            public Color Cancel;
            public Color ConfirmStart;
            public Color ConfirmEnd;
            public Color Hover;
            public Color Separator;
            public Color SeparatorStrong;
            public Color KeyFill;
            public Color KeyBorder;
            public Color SelectedFill;
            public Color SelectedBorder;
            public Color SwatchBorder;
            public Color SwatchBorderHover;
            public Color InnerHighlight;
            public Color DimEdge;
            public int ShadowAlpha;
        }

        private UiTheme ui = CreateDarkTheme();
        private string themePreference = "auto";
        private bool darkTheme = true;

        private Color Accent { get { return ui.Accent; } }
        private Color AccentSoft { get { return ui.AccentSoft; } }
        private Color AccentLine { get { return ui.AccentLine; } }
        private Color Dim { get { return ui.Scrim; } }
        private Color LabelBack { get { return ui.PillBack; } }
        private Color SurfaceTop { get { return ui.PanelTop; } }
        private Color SurfaceBottom { get { return ui.PanelBottom; } }
        private Color Hairline { get { return ui.Separator; } }
        private Color ToolbarBorder { get { return ui.PanelBorder; } }
        private Color IconColor { get { return ui.Icon; } }
        private Color IconMuted { get { return ui.IconMuted; } }
        private Color TextMain { get { return ui.TextPrimary; } }
        private Color TextMuted { get { return ui.TextSecondary; } }
        private Color TextFaint { get { return ui.TextTertiary; } }
        private Color Danger { get { return ui.Danger; } }
        private Color ConfirmStart { get { return ui.ConfirmStart; } }
        private Color ConfirmEnd { get { return ui.ConfirmEnd; } }

        private static UiTheme CreateDarkTheme()
        {
            UiTheme value = new UiTheme();
            value.Accent = Color.FromArgb(255, 10, 132, 255);
            value.AccentSoft = Color.FromArgb(38, 10, 132, 255);
            value.AccentLine = Color.FromArgb(118, 10, 132, 255);
            value.Scrim = Color.FromArgb(138, 8, 8, 10);
            value.PillBack = Color.FromArgb(236, 28, 28, 30);
            value.PillBorder = Color.FromArgb(32, 255, 255, 255);
            value.PanelTop = Color.FromArgb(240, 46, 46, 48);
            value.PanelBottom = Color.FromArgb(240, 28, 28, 30);
            value.PanelBorder = Color.FromArgb(34, 255, 255, 255);
            value.PanelHighlight = Color.FromArgb(30, 255, 255, 255);
            value.PanelBottomEdge = Color.FromArgb(0, 0, 0, 0);
            value.Icon = Color.FromArgb(255, 242, 242, 247);
            value.IconMuted = Color.FromArgb(255, 142, 142, 147);
            value.TextPrimary = Color.FromArgb(255, 245, 245, 247);
            value.TextSecondary = Color.FromArgb(255, 161, 161, 166);
            value.TextTertiary = Color.FromArgb(255, 110, 110, 115);
            value.Danger = Color.FromArgb(255, 255, 69, 58);
            value.Cancel = Color.FromArgb(255, 174, 174, 178);
            value.ConfirmStart = Color.FromArgb(255, 64, 156, 255);
            value.ConfirmEnd = Color.FromArgb(255, 10, 132, 255);
            value.Hover = Color.FromArgb(18, 255, 255, 255);
            value.Separator = Color.FromArgb(28, 255, 255, 255);
            value.SeparatorStrong = Color.FromArgb(78, 255, 255, 255);
            value.KeyFill = Color.FromArgb(18, 255, 255, 255);
            value.KeyBorder = Color.FromArgb(38, 255, 255, 255);
            value.SelectedFill = Color.FromArgb(36, 10, 132, 255);
            value.SelectedBorder = Color.FromArgb(112, 10, 132, 255);
            value.SwatchBorder = Color.FromArgb(58, 255, 255, 255);
            value.SwatchBorderHover = Color.FromArgb(150, 255, 255, 255);
            value.InnerHighlight = Color.FromArgb(30, 255, 255, 255);
            value.DimEdge = Color.FromArgb(30, 255, 255, 255);
            value.ShadowAlpha = 26;
            return value;
        }

        private static UiTheme CreateLightTheme()
        {
            UiTheme value = new UiTheme();
            value.Accent = Color.FromArgb(255, 0, 122, 255);
            value.AccentSoft = Color.FromArgb(30, 0, 122, 255);
            value.AccentLine = Color.FromArgb(108, 0, 122, 255);
            value.Scrim = Color.FromArgb(118, 10, 10, 12);
            value.PillBack = Color.FromArgb(244, 255, 255, 255);
            value.PillBorder = Color.FromArgb(20, 0, 0, 0);
            value.PanelTop = Color.FromArgb(250, 252, 252, 255);
            value.PanelBottom = Color.FromArgb(246, 242, 242, 247);
            value.PanelBorder = Color.FromArgb(24, 0, 0, 0);
            value.PanelHighlight = Color.FromArgb(200, 255, 255, 255);
            value.PanelBottomEdge = Color.FromArgb(16, 0, 0, 0);
            value.Icon = Color.FromArgb(255, 29, 29, 31);
            value.IconMuted = Color.FromArgb(255, 142, 142, 147);
            value.TextPrimary = Color.FromArgb(255, 29, 29, 31);
            value.TextSecondary = Color.FromArgb(255, 110, 110, 115);
            value.TextTertiary = Color.FromArgb(255, 142, 142, 147);
            value.Danger = Color.FromArgb(255, 255, 59, 48);
            value.Cancel = Color.FromArgb(255, 110, 110, 115);
            value.ConfirmStart = Color.FromArgb(255, 51, 149, 255);
            value.ConfirmEnd = Color.FromArgb(255, 0, 122, 255);
            value.Hover = Color.FromArgb(12, 0, 0, 0);
            value.Separator = Color.FromArgb(22, 0, 0, 0);
            value.SeparatorStrong = Color.FromArgb(58, 0, 0, 0);
            value.KeyFill = Color.FromArgb(12, 0, 0, 0);
            value.KeyBorder = Color.FromArgb(26, 0, 0, 0);
            value.SelectedFill = Color.FromArgb(26, 0, 122, 255);
            value.SelectedBorder = Color.FromArgb(102, 0, 122, 255);
            value.SwatchBorder = Color.FromArgb(48, 0, 0, 0);
            value.SwatchBorderHover = Color.FromArgb(130, 0, 0, 0);
            value.InnerHighlight = Color.FromArgb(20, 0, 0, 0);
            value.DimEdge = Color.FromArgb(24, 0, 0, 0);
            value.ShadowAlpha = 34;
            return value;
        }

        private static readonly Font LabelFont = MakeFont("Microsoft YaHei UI", 8.5f, FontStyle.Regular);
        private static readonly Font LabelBoldFont = MakeFont("Microsoft YaHei UI", 8.5f, FontStyle.Bold);
        private static readonly Font HintFont = MakeFont("Microsoft YaHei UI", 8.75f, FontStyle.Regular);
        private static readonly Font SmallFont = MakeFont("Microsoft YaHei UI", 7.75f, FontStyle.Regular);
        private static readonly Font KeyFont = MakeFont("Segoe UI", 7.75f, FontStyle.Regular);
        private static readonly Font GlyphFont = MakeFont("Segoe UI Symbol", 12f, FontStyle.Regular);
        private static readonly Font ToolGlyphFont = MakeFont("Segoe UI", 9f, FontStyle.Bold);
        private static readonly Font MonoFont = MakeMonoFont(8f);

        private static readonly Color[] Palette = new Color[]
        {
            Color.FromArgb(255, 255, 69, 58),
            Color.FromArgb(255, 255, 159, 10),
            Color.FromArgb(255, 255, 214, 10),
            Color.FromArgb(255, 48, 209, 88),
            Color.FromArgb(255, 10, 132, 255),
            Color.FromArgb(255, 255, 255, 255),
            Color.FromArgb(255, 28, 28, 30),
        };

        private enum DragMode { None, NewSelection, Move, Resize, Draw }

        private sealed class ToolbarItem
        {
            public string Id = "";
            public Rectangle Rect;
            public bool Separator;
            public int Row;
        }

        private sealed class ItemSpec
        {
            public string Id;
            public int Width;
            public bool Separator;

            public ItemSpec(string id, int width, bool separator)
            {
                Id = id;
                Width = width;
                Separator = separator;
            }
        }

        private Bitmap shot;
        private Rectangle screenBounds;
        private List<WindowTarget> windows = new List<WindowTarget>();
        private List<int> snapX = new List<int>();
        private List<int> snapY = new List<int>();

        private Rectangle selection = Rectangle.Empty;
        private string selectionTitle = "";
        private bool hasSelection;
        private WindowTarget hoverTarget;
        private Point cursor;
        private bool cursorValid;

        private Tool tool = Tool.Select;
        private Color annotColor = Palette[0];
        private int strokeWidth = 4;
        private List<Annotation> annotations = new List<Annotation>();
        private List<Annotation> redoStack = new List<Annotation>();
        private Annotation live;

        private DragMode dragMode = DragMode.None;
        private Point dragStart;
        private Rectangle dragStartRect = Rectangle.Empty;
        private int resizeFlags;

        private TextBox textBox;
        private Point textBoxPoint;

        private Rectangle toolbarRect = Rectangle.Empty;
        private List<ToolbarItem> toolbarItems = new List<ToolbarItem>();
        private string hoverItem = "";

        private bool committing;
        private float uiScale = 1f;
        private const float ChromeScale = 0.85f;
        private Graphics paintGraphics;
        private static Bitmap clipboardCopy;

        public event Action<string, int, int> Captured;
        public event Action Dismissed;

        public OverlayForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            Cursor = Cursors.Cross;
            BackColor = Color.Black;
            DoubleBuffered = true;
            AutoScaleMode = AutoScaleMode.None;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        }

        private static Font MakeFont(string family, float size, FontStyle style)
        {
            try
            {
                return new Font(family, size, style, GraphicsUnit.Point);
            }
            catch
            {
                return new Font(FontFamily.GenericSansSerif, size, style, GraphicsUnit.Point);
            }
        }

        private static Font MakeMonoFont(float size)
        {
            string[] families = new string[] { "Cascadia Mono", "Consolas", "Segoe UI" };
            foreach (string family in families)
            {
                try
                {
                    return new Font(family, size, FontStyle.Regular, GraphicsUnit.Point);
                }
                catch
                {
                }
            }
            return new Font(FontFamily.GenericMonospace, size, FontStyle.Regular, GraphicsUnit.Point);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                using (Graphics graphics = CreateGraphics())
                {
                    uiScale = graphics.DpiX / 96f;
                }
            }
            catch
            {
                uiScale = 1f;
            }
        }

        public void Arm(Bitmap bitmap, Rectangle bounds, List<WindowTarget> targets)
        {
            ResetState();
            ApplyThemePreference();
            shot = bitmap;
            screenBounds = bounds;
            windows = targets == null ? new List<WindowTarget>() : targets;
            BuildSnapEdges();
            Bounds = bounds;
            Opacity = 1.0;
            Show();
            BringToFront();
            bool focused = StealForeground();
            Writer.Line("{\"event\":\"overlay\",\"ok\":" + (focused ? "true" : "false")
                + ",\"hwnd\":" + Handle.ToInt64()
                + ",\"fg\":" + Native.GetForegroundWindow().ToInt64() + "}");
            ScheduleFocusRetry();
            Invalidate();
        }

        /// <summary>Apply a persisted preference. `auto` follows the system app appearance;
        /// the other values are explicit and are what the toolbar toggle persists.</summary>
        public void SetThemePreference(string value)
        {
            if (value == "light" || value == "dark" || value == "auto") themePreference = value;
            ApplyThemePreference();
        }

        private void ApplyThemePreference()
        {
            bool dark;
            if (themePreference == "light") dark = false;
            else if (themePreference == "dark") dark = true;
            else dark = SystemPrefersDark();
            darkTheme = dark;
            ui = dark ? CreateDarkTheme() : CreateLightTheme();
            try
            {
                Invalidate();
            }
            catch
            {
            }
        }

        private static bool SystemPrefersDark()
        {
            try
            {
                object value = Registry.GetValue(
                    "HKEY_CURRENT_USER\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize",
                    "AppsUseLightTheme",
                    null);
                if (value is int) return (int)value == 0;
                if (value is long) return (long)value == 0;
            }
            catch
            {
            }
            return true;
        }

        private void ToggleTheme()
        {
            themePreference = darkTheme ? "light" : "dark";
            ApplyThemePreference();
            Writer.Line("{\"event\":\"theme\",\"theme\":\"" + themePreference + "\"}");
            Invalidate();
        }

        /// <summary>A capture asked for over the line protocol may fire while another app owns
        /// the foreground; one immediate attempt is not always enough, so retry once the overlay
        /// has actually painted.</summary>
        private void ScheduleFocusRetry()
        {
            try
            {
                System.Windows.Forms.Timer retry = new System.Windows.Forms.Timer();
                retry.Interval = 160;
                retry.Tick += delegate
                {
                    retry.Stop();
                    retry.Dispose();
                    if (!Visible || IsDisposed) return;
                    if (Native.GetForegroundWindow() == Handle) return;
                    bool focused = StealForeground();
                    Writer.Line("{\"event\":\"overlay\",\"phase\":\"retry\",\"ok\":" + (focused ? "true" : "false")
                        + ",\"hwnd\":" + Handle.ToInt64()
                        + ",\"fg\":" + Native.GetForegroundWindow().ToInt64() + "}");
                };
                retry.Start();
            }
            catch
            {
            }
        }

        /// <summary>Windows only hands the foreground to the process that received the last
        /// input, so a capture asked for over the line protocol can surface behind the window
        /// that happens to be in front. Borrowing the foreground thread lifts that refusal on
        /// most systems; where policy refuses it too, the first real click on the overlay
        /// activates it, which is also the first action of the mouse-driven workflow.</summary>
        private bool StealForeground()
        {
            try
            {
                Native.ShowWindow(Handle, 5);
                Native.SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0040);
                Native.BringWindowToTop(Handle);
                Native.SetForegroundWindow(Handle);
                if (Native.GetForegroundWindow() == Handle)
                {
                    Focus();
                    return true;
                }

                IntPtr current = Native.GetForegroundWindow();
                uint pid;
                uint otherThread = Native.GetWindowThreadProcessId(current, out pid);
                uint ourThread = Native.GetCurrentThreadId();
                bool attachedUs = false;
                bool attachedThem = false;
                try
                {
                    if (otherThread != 0 && otherThread != ourThread)
                    {
                        attachedUs = Native.AttachThreadInput(ourThread, otherThread, true);
                        attachedThem = Native.AttachThreadInput(otherThread, ourThread, true);
                    }
                    Native.BringWindowToTop(Handle);
                    Native.SetForegroundWindow(Handle);
                    Native.SetActiveWindow(Handle);
                    Native.SetFocus(Handle);
                }
                finally
                {
                    if (attachedThem) Native.AttachThreadInput(otherThread, ourThread, false);
                    if (attachedUs) Native.AttachThreadInput(ourThread, otherThread, false);
                }
                if (Native.GetForegroundWindow() != Handle)
                {
                    Native.SwitchToThisWindow(Handle, true);
                }
                if (Native.GetForegroundWindow() != Handle)
                {
                    Native.BringWindowToTop(Handle);
                    Native.SetForegroundWindow(Handle);
                    Native.SetActiveWindow(Handle);
                }
                Focus();
                return Native.GetForegroundWindow() == Handle;
            }
            catch
            {
                return false;
            }
        }

        public void Cancel()
        {
            if (Visible) Close(true);
        }

        public void Close(bool cancelled)
        {
            Hide();
            ResetState();
            if (cancelled)
            {
                Action handler = Dismissed;
                if (handler != null) handler();
            }
        }

        /// <summary>Raise the DSH window while the overlay still owns the foreground.
        /// Hiding first would hand the foreground back to whoever had it before the capture.</summary>
        public void HandBack()
        {
            if (!Visible) return;
            Opacity = 0.0;
            try
            {
                Application.DoEvents();
            }
            catch
            {
            }
            Agent.ActivateDsh();
            Hide();
            Opacity = 1.0;
            Agent.ConfirmForeground();
        }

        private void ResetState()
        {
            CancelTextBox();
            if (live != null)
            {
                live.Dispose();
                live = null;
            }
            ClearAnnotations();
            if (shot != null)
            {
                try { shot.Dispose(); } catch { }
                shot = null;
            }
            selection = Rectangle.Empty;
            selectionTitle = "";
            hasSelection = false;
            hoverTarget = null;
            hoverItem = "";
            dragMode = DragMode.None;
            resizeFlags = 0;
            tool = Tool.Select;
            cursorValid = false;
            toolbarRect = Rectangle.Empty;
            toolbarItems.Clear();
            committing = false;
        }

        private void BuildSnapEdges()
        {
            snapX.Clear();
            snapY.Clear();
            AddEdge(snapX, 0);
            AddEdge(snapX, screenBounds.Width);
            AddEdge(snapY, 0);
            AddEdge(snapY, screenBounds.Height);
            try
            {
                foreach (Screen screen in Screen.AllScreens)
                {
                    Rectangle bounds = screen.Bounds;
                    bounds.Offset(-screenBounds.Left, -screenBounds.Top);
                    AddEdge(snapX, bounds.Left);
                    AddEdge(snapX, bounds.Right);
                    AddEdge(snapY, bounds.Top);
                    AddEdge(snapY, bounds.Bottom);
                }
            }
            catch
            {
            }
            foreach (WindowTarget target in windows)
            {
                AddEdge(snapX, target.Bounds.Left);
                AddEdge(snapX, target.Bounds.Right);
                AddEdge(snapY, target.Bounds.Top);
                AddEdge(snapY, target.Bounds.Bottom);
            }
            snapX.Sort();
            snapY.Sort();
        }

        private static void AddEdge(List<int> list, int value)
        {
            if (list.Count == 0 || list[list.Count - 1] != value) list.Add(value);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            /* OnPaint fills every pixel. */
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            paintGraphics = e.Graphics;
            if (shot == null)
            {
                e.Graphics.Clear(Color.Black);
                return;
            }
            Graphics g = e.Graphics;
            g.CompositingMode = CompositingMode.SourceOver;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(shot, new Rectangle(0, 0, ClientSize.Width, ClientSize.Height));

            Rectangle active = Rectangle.Empty;
            if (hasSelection) active = selection;
            else if (dragMode == DragMode.NewSelection && selection.Width > 0 && selection.Height > 0) active = selection;
            else if (hoverTarget != null) active = hoverTarget.Bounds;
            DrawDim(g, active);

            if (hasSelection)
            {
                DrawAnnotations(g);
                DrawSelectionChrome(g);
                DrawToolbar(g);
            }
            else if (dragMode == DragMode.NewSelection && selection.Width > 0 && selection.Height > 0)
            {
                DrawRubberBand(g);
            }
            else if (hoverTarget != null)
            {
                DrawWindowHover(g);
            }
            else
            {
                DrawHint(g);
            }

            if (!hasSelection) DrawMagnifier(g);
        }

        private void DrawDim(Graphics g, Rectangle active)
        {
            using (SolidBrush brush = new SolidBrush(Dim))
            {
                if (active.Width <= 0 || active.Height <= 0)
                {
                    g.FillRectangle(brush, ClientRectangle);
                    return;
                }
                Rectangle bounds = ClientRectangle;
                g.FillRectangle(brush, new Rectangle(bounds.Left, bounds.Top, bounds.Width, Math.Max(0, active.Top - bounds.Top)));
                g.FillRectangle(brush, new Rectangle(bounds.Left, active.Bottom, bounds.Width, Math.Max(0, bounds.Bottom - active.Bottom)));
                g.FillRectangle(brush, new Rectangle(bounds.Left, active.Top, Math.Max(0, active.Left - bounds.Left), active.Height));
                g.FillRectangle(brush, new Rectangle(active.Right, active.Top, Math.Max(0, bounds.Right - active.Right), active.Height));
            }
            if (active.Width > 0 && active.Height > 0)
            {
                using (Pen edge = new Pen(ui.DimEdge, 1f))
                {
                    g.DrawRectangle(edge, active.X, active.Y, Math.Max(0, active.Width - 1), Math.Max(0, active.Height - 1));
                }
            }
        }

        private void DrawAnnotations(Graphics g)
        {
            if (!hasSelection) return;
            GraphicsState state = g.Save();
            try
            {
                g.SetClip(selection);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                foreach (Annotation annotation in annotations) annotation.Draw(g, shot);
                if (live != null) live.Draw(g, shot);
            }
            finally
            {
                g.Restore(state);
            }
        }

        private void DrawSelectionChrome(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            DrawSelectionBorder(g, selection, tool == Tool.Select);
            DrawSizeLabel(g, selection, selectionTitle);
        }

        private void DrawSelectionBorder(Graphics g, Rectangle area, bool handles)
        {
            if (area.Width <= 0 || area.Height <= 0) return;
            for (int index = 3; index >= 1; index--)
            {
                using (Pen glow = new Pen(Color.FromArgb(8 + (3 - index) * 4, Accent), 1f))
                {
                    g.DrawRectangle(glow, area.Left - index, area.Top - index, area.Width + index * 2 - 1, area.Height + index * 2 - 1);
                }
            }
            using (Pen border = new Pen(Color.FromArgb(240, Accent), Math.Max(1.2f, Ui(1.3f))))
            {
                g.DrawRectangle(border, area.X, area.Y, Math.Max(0, area.Width - 1), Math.Max(0, area.Height - 1));
            }
            using (Pen inner = new Pen(ui.InnerHighlight, 1f))
            {
                g.DrawRectangle(inner, area.X + 1, area.Y + 1, Math.Max(0, area.Width - 3), Math.Max(0, area.Height - 3));
            }
            if (!handles) return;

            int diameter = Ui(10);
            int half = diameter / 2;
            foreach (Point point in HandlePoints())
            {
                Rectangle halo = new Rectangle(point.X - half - 1, point.Y - half - 1, diameter + 2, diameter + 2);
                using (SolidBrush shadow = new SolidBrush(Color.FromArgb(90, 0, 0, 0)))
                {
                    g.FillEllipse(shadow, halo);
                }
                Rectangle box = new Rectangle(point.X - half, point.Y - half, diameter, diameter);
                using (SolidBrush fill = new SolidBrush(Color.White))
                {
                    g.FillEllipse(fill, box);
                }
                using (Pen ring = new Pen(Accent, Math.Max(1.2f, Ui(1.4f))))
                {
                    g.DrawEllipse(ring, box);
                }
            }
        }

        private void DrawRubberBand(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            DrawSelectionBorder(g, selection, false);
            DrawSizeLabel(g, selection, "");
        }

        private void DrawWindowHover(Graphics g)
        {
            Rectangle bounds = hoverTarget.Bounds;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath outline = RoundedRect(bounds, Ui(10)))
            {
                using (Pen glow = new Pen(Color.FromArgb(30, Accent), Math.Max(4f, Ui(6f))))
                {
                    g.DrawPath(glow, outline);
                }
                using (Pen border = new Pen(Accent, Math.Max(1.4f, Ui(1.4f))))
                {
                    g.DrawPath(border, outline);
                }
            }
            DrawInfoPill(g, "单击选中", Shorten(hoverTarget.Title, 36), bounds.Width + " × " + bounds.Height,
                bounds.Left + Ui(14), bounds.Top + Ui(14), Math.Min(ClientSize.Width - Ui(8), bounds.Right - Ui(14)));
        }

        private void DrawSizeLabel(Graphics g, Rectangle area, string title)
        {
            string size = area.Width + " × " + area.Height;
            int x = area.Left;
            int y = area.Top - Ui(40);
            if (y < Ui(8)) y = area.Top + Ui(12);
            int maxRight = Math.Min(ClientSize.Width - Ui(6), area.Right);
            DrawInfoPill(g, "", title == null ? "" : Shorten(title, 34), size, x, y, maxRight);
        }

        private void DrawHint(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            string main = "拖动框选  ·  单击窗口选中";
            string close = "关闭吸附";
            string cancel = "取消";
            string alt = "Alt";
            string esc = "Esc";
            Size mainSize = MeasureText(main, HintFont);
            Size closeSize = MeasureText(close, SmallFont);
            Size cancelSize = MeasureText(cancel, SmallFont);
            Size altSize = MeasureText(alt, KeyFont);
            Size escSize = MeasureText(esc, KeyFont);
            int gap = Ui(14);
            int keyGap = Ui(6);
            int keyPad = Ui(10);
            int padX = Ui(18);
            int width = padX * 2 + mainSize.Width + gap
                + altSize.Width + keyPad + keyGap + closeSize.Width + gap
                + escSize.Width + keyPad + keyGap + cancelSize.Width;
            bool compact = width > ClientSize.Width - Ui(24);
            string plain = "拖动框选  ·  单击窗口选中  ·  Alt 关闭吸附  ·  Esc 取消";
            if (compact) width = MeasureText(plain, HintFont).Width + padX * 2;

            int height = Ui(44);
            int x = (ClientSize.Width - width) / 2;
            if (x < Ui(10)) x = Ui(10);
            Rectangle box = new Rectangle(x, Ui(24), width, height);
            DrawSoftShadow(g, box, Ui(15), Ui(4), Math.Max(14, ui.ShadowAlpha / 2));
            DrawPill(g, box, Ui(15), LabelBack, ui.PillBorder);
            int centerY = box.Top + box.Height / 2;
            int cursorX = box.Left + padX;
            if (compact)
            {
                DrawText(g, plain, HintFont, cursorX, centerY, TextMain);
                return;
            }
            DrawText(g, main, HintFont, cursorX, centerY, TextMain);
            cursorX += mainSize.Width + gap;
            cursorX = DrawKeycap(g, alt, cursorX, centerY) + keyGap;
            DrawText(g, close, SmallFont, cursorX, centerY, TextMuted);
            cursorX += closeSize.Width + gap;
            cursorX = DrawKeycap(g, esc, cursorX, centerY) + keyGap;
            DrawText(g, cancel, SmallFont, cursorX, centerY, TextMuted);
        }

        private void DrawMagnifier(Graphics g)
        {
            if (!cursorValid || cursor.X < 0 || cursor.Y < 0 || cursor.X >= ClientSize.Width || cursor.Y >= ClientSize.Height) return;
            int panelWidth = Ui(184);
            int panelHeight = Ui(150);
            int padding = Ui(7);
            int zoomHeight = Ui(100);
            int zoom = 6;
            int zoomWidth = panelWidth - padding * 2;
            int sourceWidth = Math.Max(8, zoomWidth / zoom);
            int sourceHeight = Math.Max(6, zoomHeight / zoom);
            int sourceX = Math.Max(0, Math.Min(shot.Width - sourceWidth, cursor.X - sourceWidth / 2));
            int sourceY = Math.Max(0, Math.Min(shot.Height - sourceHeight, cursor.Y - sourceHeight / 2));
            Rectangle source = new Rectangle(sourceX, sourceY, Math.Min(sourceWidth, shot.Width), Math.Min(sourceHeight, shot.Height));

            int x = cursor.X + Ui(28);
            int y = cursor.Y + Ui(28);
            if (x + panelWidth > ClientSize.Width - Ui(6)) x = cursor.X - panelWidth - Ui(28);
            if (y + panelHeight > ClientSize.Height - Ui(6)) y = cursor.Y - panelHeight - Ui(28);
            x = Math.Max(Ui(6), Math.Min(x, ClientSize.Width - panelWidth - Ui(6)));
            y = Math.Max(Ui(6), Math.Min(y, ClientSize.Height - panelHeight - Ui(6)));
            Rectangle panel = new Rectangle(x, y, panelWidth, panelHeight);
            DrawSoftShadow(g, panel, Ui(14), Ui(6), ui.ShadowAlpha);
            DrawGlassPanel(g, panel, Ui(14));

            Rectangle zoomBox = new Rectangle(panel.Left + padding, panel.Top + padding, zoomWidth, zoomHeight);
            using (GraphicsPath clip = RoundedRect(zoomBox, Ui(7)))
            {
                GraphicsState state = g.Save();
                g.SetClip(clip);
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(shot, zoomBox, source, GraphicsUnit.Pixel);
                g.Restore(state);
                using (Pen border = new Pen(ui.PanelBorder, 1f))
                {
                    g.DrawPath(border, clip);
                }
            }

            string badge = "6×";
            Size badgeSize = MeasureText(badge, SmallFont);
            int badgeWidth = badgeSize.Width + Ui(10);
            int badgeHeight = Ui(19);
            Rectangle badgeRect = new Rectangle(zoomBox.Right - badgeWidth - Ui(7), zoomBox.Top + Ui(7), badgeWidth, badgeHeight);
            DrawPill(g, badgeRect, Ui(5), Color.FromArgb(72, Accent), Color.FromArgb(92, Accent));
            DrawText(g, badge, SmallFont, badgeRect.Left + Ui(5), badgeRect.Top + badgeHeight / 2, Accent);

            Color sample = Color.Black;
            try
            {
                sample = shot.GetPixel(Math.Max(0, Math.Min(shot.Width - 1, cursor.X)), Math.Max(0, Math.Min(shot.Height - 1, cursor.Y)));
            }
            catch
            {
            }

            int centerX = zoomBox.Left + zoomBox.Width / 2;
            int centerY = zoomBox.Top + zoomBox.Height / 2;
            int gapPx = Math.Max(4, Ui(4));
            int cell = Math.Max(3, zoom);
            using (Pen shadow = new Pen(Color.FromArgb(110, 0, 0, 0), Math.Max(2.4f, uiScale * 2.4f)))
            using (Pen cross = new Pen(Accent, Math.Max(1.2f, uiScale)))
            {
                g.DrawLine(shadow, zoomBox.Left + Ui(4), centerY, zoomBox.Right - Ui(4), centerY);
                g.DrawLine(shadow, centerX, zoomBox.Top + Ui(4), centerX, zoomBox.Bottom - Ui(4));
                g.DrawLine(cross, zoomBox.Left + Ui(4), centerY, centerX - gapPx, centerY);
                g.DrawLine(cross, centerX + gapPx, centerY, zoomBox.Right - Ui(4), centerY);
                g.DrawLine(cross, centerX, zoomBox.Top + Ui(4), centerX, centerY - gapPx);
                g.DrawLine(cross, centerX, centerY + gapPx, centerX, zoomBox.Bottom - Ui(4));
            }
            using (Pen halo = new Pen(Color.FromArgb(210, 255, 255, 255), 1f))
            {
                g.DrawRectangle(halo, centerX - cell / 2 - 1, centerY - cell / 2 - 1, cell + 2, cell + 2);
            }
            using (Pen marker = new Pen(Accent, Math.Max(1.2f, uiScale)))
            {
                g.DrawRectangle(marker, centerX - cell / 2, centerY - cell / 2, cell, cell);
            }

            int footerY = zoomBox.Bottom + Ui(10);
            using (Pen separator = new Pen(ui.Separator, 1f))
            {
                g.DrawLine(separator, panel.Left + padding, footerY - Ui(5), panel.Right - padding, footerY - Ui(5));
            }
            int screenX = screenBounds.Left + cursor.X;
            int screenY = screenBounds.Top + cursor.Y;
            string coords = string.Format("{0}, {1}", screenX, screenY);
            string hex = string.Format("#{0:X2}{1:X2}{2:X2}", sample.R, sample.G, sample.B);
            string separatorText = "·";
            int dotGap = Ui(8);
            Size coordsSize = MeasureText(coords, MonoFont);
            Size separatorSize = MeasureText(separatorText, MonoFont);
            Size hexSize = MeasureText(hex, MonoFont);
            int textWidth = coordsSize.Width + dotGap + separatorSize.Width + dotGap + hexSize.Width;
            int swatchSize = Ui(16);
            int gap = Ui(8);
            int groupWidth = swatchSize + gap + textWidth;
            int groupX = panel.Left + (panel.Width - groupWidth) / 2;
            int minimumX = panel.Left + padding;
            if (groupX < minimumX) groupX = minimumX;

            Rectangle swatch = new Rectangle(groupX, footerY, swatchSize, swatchSize);
            FillRounded(g, swatch, Ui(4), sample);
            using (GraphicsPath edge = RoundedRect(swatch, Ui(4)))
            using (Pen border = new Pen(ui.SwatchBorder, 1f))
            {
                g.DrawPath(border, edge);
            }

            int textX = swatch.Right + gap;
            int textY = swatch.Top + swatch.Height / 2;
            DrawText(g, coords, MonoFont, textX, textY, TextMuted);
            DrawText(g, separatorText, MonoFont, textX + coordsSize.Width + dotGap, textY, TextFaint);
            DrawText(g, hex, MonoFont, textX + coordsSize.Width + dotGap + separatorSize.Width + dotGap, textY, TextMain);
        }

        private Point[] HandlePoints()
        {
            int midX = selection.Left + selection.Width / 2;
            int midY = selection.Top + selection.Height / 2;
            return new Point[]
            {
                new Point(selection.Left, selection.Top),
                new Point(midX, selection.Top),
                new Point(selection.Right, selection.Top),
                new Point(selection.Right, midY),
                new Point(selection.Right, selection.Bottom),
                new Point(midX, selection.Bottom),
                new Point(selection.Left, selection.Bottom),
                new Point(selection.Left, midY),
            };
        }

        private static string Shorten(string text, int max)
        {
            if (text == null) return "";
            if (text.Length <= max) return text;
            return text.Substring(0, max - 1) + "\u2026";
        }

        private int Ui(int value)
        {
            return (int)Math.Round(value * uiScale * ChromeScale);
        }

        private int Ui(float value)
        {
            return (int)Math.Round(value * uiScale * ChromeScale);
        }

        private static GraphicsPath RoundedRect(Rectangle rect, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int diameter = Math.Max(2, radius * 2);
            if (diameter > rect.Width) diameter = Math.Max(2, rect.Width);
            if (diameter > rect.Height) diameter = Math.Max(2, rect.Height);
            path.AddArc(rect.X, rect.Y, diameter, diameter, 180, 90);
            path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 90);
            path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static readonly StringFormat TextFormat = CreateTextFormat();

        private static StringFormat CreateTextFormat()
        {
            StringFormat format = (StringFormat)StringFormat.GenericTypographic.Clone();
            format.FormatFlags |= StringFormatFlags.NoWrap;
            format.Trimming = StringTrimming.None;
            return format;
        }

        private GraphicsPath BuildTextPath(string text, Font font)
        {
            GraphicsPath path = new GraphicsPath();
            if (string.IsNullOrEmpty(text)) return path;
            float dpi = paintGraphics != null ? paintGraphics.DpiY : 96f * uiScale;
            float emPixels = font.Size * dpi / 72f;
            path.AddString(text, font.FontFamily, (int)font.Style, emPixels, new PointF(0, 0), TextFormat);
            return path;
        }

        private Size MeasureText(string text, Font font)
        {
            if (string.IsNullOrEmpty(text)) return Size.Empty;
            using (GraphicsPath path = BuildTextPath(text, font))
            {
                RectangleF bounds = path.GetBounds();
                return new Size((int)Math.Ceiling(bounds.Width) + 2, (int)Math.Ceiling(bounds.Height) + 1);
            }
        }

        private void DrawText(Graphics g, string text, Font font, int x, int centerY, Color color)
        {
            if (string.IsNullOrEmpty(text)) return;
            using (GraphicsPath path = BuildTextPath(text, font))
            {
                RectangleF bounds = path.GetBounds();
                GraphicsState state = g.Save();
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.Default;
                g.TranslateTransform(x - bounds.Left, centerY - bounds.Top - bounds.Height / 2f);
                using (SolidBrush brush = new SolidBrush(color))
                {
                    g.FillPath(brush, path);
                }
                g.Restore(state);
            }
        }

        private static void DrawSoftShadow(Graphics g, Rectangle rect, int radius, int spread, int alpha)
        {
            for (int index = spread; index >= 1; index--)
            {
                Rectangle layer = Rectangle.Inflate(rect, index * 2, index * 2);
                int layerAlpha = Math.Max(2, alpha / (index + 1));
                using (GraphicsPath path = RoundedRect(layer, radius + index * 2))
                using (SolidBrush brush = new SolidBrush(Color.FromArgb(layerAlpha, 0, 0, 0)))
                {
                    g.FillPath(brush, path);
                }
            }
        }

        private static void FillRounded(Graphics g, Rectangle rect, int radius, Color color)
        {
            using (GraphicsPath path = RoundedRect(rect, radius))
            using (SolidBrush brush = new SolidBrush(color))
            {
                g.FillPath(brush, path);
            }
        }

        private static void DrawPill(Graphics g, Rectangle rect, int radius, Color fill, Color border)
        {
            using (GraphicsPath path = RoundedRect(rect, radius))
            using (SolidBrush brush = new SolidBrush(fill))
            using (Pen pen = new Pen(border, 1f))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }
        }

        private void DrawGlassPanel(Graphics g, Rectangle rect, int radius)
        {
            using (GraphicsPath path = RoundedRect(rect, radius))
            {
                using (LinearGradientBrush brush = new LinearGradientBrush(rect, SurfaceTop, SurfaceBottom, 90f))
                {
                    g.FillPath(brush, path);
                }
                using (Pen border = new Pen(ToolbarBorder, 1f))
                {
                    g.DrawPath(border, path);
                }
            }
            if (ui.PanelHighlight.A > 0)
            {
                using (Pen highlight = new Pen(ui.PanelHighlight, 1f))
                {
                    g.DrawLine(highlight, rect.Left + radius, rect.Top + 1, rect.Right - radius, rect.Top + 1);
                }
            }
            if (ui.PanelBottomEdge.A > 0)
            {
                using (Pen edge = new Pen(ui.PanelBottomEdge, 1f))
                {
                    g.DrawLine(edge, rect.Left + radius, rect.Bottom - 1, rect.Right - radius, rect.Bottom - 1);
                }
            }
        }

        private static void DrawHairline(Graphics g, Rectangle rect, Color color)
        {
            ColorBlend blend = new ColorBlend(3);
            blend.Colors = new Color[] { Color.FromArgb(0, color), color, Color.FromArgb(0, color) };
            blend.Positions = new float[] { 0f, 0.5f, 1f };
            using (LinearGradientBrush brush = new LinearGradientBrush(rect, Color.Black, Color.Black, 90f))
            {
                brush.InterpolationColors = blend;
                using (Pen pen = new Pen(brush, 1f))
                {
                    float x = rect.Left + 0.5f;
                    g.DrawLine(pen, x, rect.Top, x, rect.Bottom);
                }
            }
        }

        private int DrawKeycap(Graphics g, string text, int x, int centerY)
        {
            Size size = MeasureText(text, KeyFont);
            int width = size.Width + Ui(10);
            int height = Ui(22);
            Rectangle box = new Rectangle(x, centerY - height / 2, width, height);
            DrawPill(g, box, Ui(6), ui.KeyFill, ui.KeyBorder);
            DrawText(g, text, KeyFont, box.Left + Ui(5), centerY, TextMain);
            return box.Right;
        }

        private void DrawInfoPill(Graphics g, string eyebrow, string title, string size, int x, int y, int maxRight)
        {
            int padX = Ui(12);
            int gap = Ui(9);
            int height = Ui(31);
            bool hasEyebrow = eyebrow != null && eyebrow.Length > 0;
            bool hasTitle = title != null && title.Length > 0;
            string titleText = hasTitle ? Shorten(title, 34) : "";
            Size eyebrowSize = hasEyebrow ? MeasureText(eyebrow, LabelBoldFont) : Size.Empty;
            Size titleSize = hasTitle ? MeasureText(titleText, LabelFont) : Size.Empty;
            Size sizeSize = MeasureText(size, LabelBoldFont);

            int width = padX * 2 + sizeSize.Width;
            if (hasEyebrow) width += eyebrowSize.Width + Ui(10) + gap;
            else width += Ui(10);
            if (hasTitle) width += titleSize.Width + gap + Ui(3) + Ui(7);

            if (x + width > maxRight) x = maxRight - width;
            if (x + width > ClientSize.Width - Ui(6)) x = ClientSize.Width - width - Ui(6);
            if (x < Ui(6)) x = Ui(6);
            if (y + height > ClientSize.Height - Ui(6)) y = ClientSize.Height - height - Ui(6);
            if (y < Ui(6)) y = Ui(6);

            Rectangle pill = new Rectangle(x, y, width, height);
            DrawSoftShadow(g, pill, Ui(10), Ui(3), Math.Max(12, ui.ShadowAlpha / 2));
            DrawPill(g, pill, Ui(12), LabelBack, ui.PillBorder);

            int textY = pill.Top + pill.Height / 2;
            int cursorX = pill.Left + padX;
            if (hasEyebrow)
            {
                using (SolidBrush dot = new SolidBrush(Accent))
                {
                    g.FillEllipse(dot, cursorX, textY - Ui(2), Ui(4), Ui(4));
                }
                cursorX += Ui(10);
                DrawText(g, eyebrow, LabelBoldFont, cursorX, textY, Accent);
                cursorX += eyebrowSize.Width + gap;
            }
            else
            {
                FillRounded(g, new Rectangle(cursorX, textY - Ui(7), Math.Max(2, Ui(2)), Ui(14)), Ui(1), Accent);
                cursorX += Ui(9);
            }
            if (hasTitle)
            {
                DrawText(g, titleText, LabelFont, cursorX, textY, TextMuted);
                cursorX += titleSize.Width + gap;
                using (SolidBrush dot = new SolidBrush(TextFaint))
                {
                    g.FillEllipse(dot, cursorX, textY - Ui(1), Math.Max(2, Ui(3)), Math.Max(2, Ui(3)));
                }
                cursorX += Ui(3) + Ui(7);
            }
            DrawText(g, size, LabelBoldFont, cursorX, textY, TextMain);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (textBox != null)
            {
                if (e.KeyCode == Keys.Escape)
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    CancelTextBox();
                }
                return;
            }

            if (e.Control && e.KeyCode == Keys.Z)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                Undo();
                return;
            }
            if (e.Control && (e.KeyCode == Keys.Y || (e.Shift && e.KeyCode == Keys.Z)))
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                Redo();
                return;
            }
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                if (hasSelection) BackToSelecting();
                else Close(true);
                return;
            }
            if (e.KeyCode == Keys.Enter)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                if (hasSelection) Confirm();
                else if (hoverTarget != null) SelectWindow(hoverTarget);
                return;
            }

            if (hasSelection && tool == Tool.Select)
            {
                int dx = 0;
                int dy = 0;
                if (e.KeyCode == Keys.Left) dx = -1;
                else if (e.KeyCode == Keys.Right) dx = 1;
                else if (e.KeyCode == Keys.Up) dy = -1;
                else if (e.KeyCode == Keys.Down) dy = 1;
                if (dx != 0 || dy != 0)
                {
                    int step = e.Shift ? Ui(10) : 1;
                    Rectangle moved = selection;
                    moved.Offset(dx * step, dy * step);
                    selection = ClampKeepSize(moved);
                    selectionTitle = "";
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    Invalidate();
                    return;
                }
            }

            if (hasSelection)
            {
                int index = -1;
                if (e.KeyCode >= Keys.D1 && e.KeyCode <= Keys.D8) index = (int)(e.KeyCode - Keys.D1);
                else if (e.KeyCode >= Keys.NumPad1 && e.KeyCode <= Keys.NumPad8) index = (int)(e.KeyCode - Keys.NumPad1);
                if (index >= 0)
                {
                    CommitTextBox();
                    tool = (Tool)index;
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    Invalidate();
                }
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                HandleRightClick();
                return;
            }
            if (e.Button != MouseButtons.Left) return;

            Activate();
            CommitTextBox();

            if (hasSelection)
            {
                LayoutToolbar();
                if (toolbarRect.Contains(e.Location))
                {
                    ToolbarItem item = HitToolbar(e.Location);
                    if (item != null) HandleToolbarItem(item.Id);
                    return;
                }
                if (e.Clicks >= 2 && tool == Tool.Select && selection.Contains(e.Location)) return;

                if (tool == Tool.Select)
                {
                    int handle = HitHandle(e.Location);
                    if (handle != 0)
                    {
                        dragMode = DragMode.Resize;
                        dragStart = e.Location;
                        dragStartRect = selection;
                        resizeFlags = handle;
                        UpdateResize(e.Location);
                        Invalidate();
                        return;
                    }
                    if (selection.Contains(e.Location))
                    {
                        dragMode = DragMode.Move;
                        dragStart = e.Location;
                        dragStartRect = selection;
                        Cursor = Cursors.SizeAll;
                        return;
                    }
                }
                else if (selection.Contains(e.Location))
                {
                    if (tool == Tool.Text)
                    {
                        BeginTextBox(ClampPoint(e.Location));
                        return;
                    }
                    BeginDraw(e.Location);
                    return;
                }
            }

            BeginNewSelection(ClampPoint(e.Location));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            cursor = e.Location;
            cursorValid = true;
            switch (dragMode)
            {
                case DragMode.NewSelection:
                    selection = BuildNewSelection(dragStart, e.Location);
                    Invalidate();
                    return;
                case DragMode.Move:
                    UpdateMove(e.Location);
                    Invalidate();
                    return;
                case DragMode.Resize:
                    UpdateResize(e.Location);
                    Invalidate();
                    return;
                case DragMode.Draw:
                    UpdateDraw(e.Location);
                    Invalidate();
                    return;
            }

            if (!hasSelection)
            {
                WindowTarget found = WindowAt(e.Location);
                if (!object.ReferenceEquals(found, hoverTarget))
                {
                    hoverTarget = found;
                    hoverItem = "";
                }
                Cursor = Cursors.Cross;
                Invalidate();
                return;
            }
            UpdateToolbarHover(e.Location);
            UpdateCursor(e.Location);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;

            if (e.Clicks >= 2 && hasSelection && tool == Tool.Select && selection.Contains(e.Location) && !toolbarRect.Contains(e.Location))
            {
                dragMode = DragMode.None;
                Confirm();
                return;
            }

            switch (dragMode)
            {
                case DragMode.NewSelection:
                    FinishNewSelection(e.Location);
                    return;
                case DragMode.Draw:
                    FinishLiveShape();
                    dragMode = DragMode.None;
                    Invalidate();
                    return;
                case DragMode.Move:
                case DragMode.Resize:
                    dragMode = DragMode.None;
                    UpdateCursor(e.Location);
                    Invalidate();
                    return;
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            cursorValid = false;
            hoverItem = "";
            Invalidate();
        }

        private void HandleRightClick()
        {
            if (textBox != null)
            {
                CancelTextBox();
                return;
            }
            if (hasSelection) BackToSelecting();
            else Close(true);
        }

        private void BeginNewSelection(Point point)
        {
            CommitTextBox();
            if (live != null)
            {
                live.Dispose();
                live = null;
            }
            ClearAnnotations();
            hasSelection = false;
            hoverTarget = null;
            hoverItem = "";
            selectionTitle = "";
            tool = Tool.Select;
            dragStart = point;
            selection = new Rectangle(point, Size.Empty);
            dragMode = DragMode.NewSelection;
            Cursor = Cursors.Cross;
            Invalidate();
        }

        private Rectangle BuildNewSelection(Point from, Point to)
        {
            Rectangle rect = Normalize(from, ClampPoint(to));
            rect = Rectangle.Intersect(rect, ClientRectangle);
            if ((Control.ModifierKeys & Keys.Alt) == 0) rect = SnapNewSelection(rect);
            return Rectangle.Intersect(rect, ClientRectangle);
        }

        private void FinishNewSelection(Point location)
        {
            Rectangle rect = selection;
            dragMode = DragMode.None;
            if (rect.Width < Ui(6) || rect.Height < Ui(6))
            {
                WindowTarget target = WindowAt(location);
                if (target != null)
                {
                    SelectWindow(target);
                    return;
                }
                selection = Rectangle.Empty;
                hasSelection = false;
                selectionTitle = "";
                hoverTarget = WindowAt(location);
                Invalidate();
                return;
            }
            ClearAnnotations();
            selection = ClampRect(rect);
            selectionTitle = "";
            hasSelection = true;
            tool = Tool.Select;
            hoverTarget = null;
            hoverItem = "";
            Invalidate();
        }

        private void SelectWindow(WindowTarget target)
        {
            if (target == null) return;
            CommitTextBox();
            if (live != null)
            {
                live.Dispose();
                live = null;
            }
            ClearAnnotations();
            selection = ClampRect(target.Bounds);
            selectionTitle = target.Title;
            hasSelection = true;
            tool = Tool.Select;
            hoverTarget = null;
            hoverItem = "";
            dragMode = DragMode.None;
            Cursor = Cursors.SizeAll;
            Invalidate();
        }

        private void BackToSelecting()
        {
            CancelTextBox();
            if (live != null)
            {
                live.Dispose();
                live = null;
            }
            ClearAnnotations();
            hasSelection = false;
            selection = Rectangle.Empty;
            selectionTitle = "";
            tool = Tool.Select;
            dragMode = DragMode.None;
            hoverItem = "";
            hoverTarget = WindowAt(cursorValid ? cursor : new Point(ClientSize.Width / 2, ClientSize.Height / 2));
            Invalidate();
        }

        private void UpdateMove(Point location)
        {
            int dx = location.X - dragStart.X;
            int dy = location.Y - dragStart.Y;
            Rectangle moved = dragStartRect;
            moved.Offset(dx, dy);
            if ((Control.ModifierKeys & Keys.Alt) == 0) moved = SnapMovedRect(moved);
            selection = ClampKeepSize(moved);
            selectionTitle = "";
            Cursor = Cursors.SizeAll;
        }

        private void UpdateResize(Point location)
        {
            Point point = ClampPoint(location);
            int left = dragStartRect.Left;
            int top = dragStartRect.Top;
            int right = dragStartRect.Right;
            int bottom = dragStartRect.Bottom;
            if ((resizeFlags & 1) != 0) left = point.X;
            if ((resizeFlags & 2) != 0) right = point.X;
            if ((resizeFlags & 4) != 0) top = point.Y;
            if ((resizeFlags & 8) != 0) bottom = point.Y;

            int minimum = Ui(12);
            if (right - left < minimum)
            {
                if ((resizeFlags & 1) != 0) left = right - minimum;
                else right = left + minimum;
            }
            if (bottom - top < minimum)
            {
                if ((resizeFlags & 4) != 0) top = bottom - minimum;
                else bottom = top + minimum;
            }

            if ((Control.ModifierKeys & Keys.Shift) != 0)
            {
                bool corner = ((resizeFlags & 1) != 0 && (resizeFlags & 4) != 0)
                    || ((resizeFlags & 2) != 0 && (resizeFlags & 4) != 0)
                    || ((resizeFlags & 1) != 0 && (resizeFlags & 8) != 0)
                    || ((resizeFlags & 2) != 0 && (resizeFlags & 8) != 0);
                if (corner && dragStartRect.Width > 0 && dragStartRect.Height > 0)
                {
                    float aspect = (float)dragStartRect.Width / (float)dragStartRect.Height;
                    int width = right - left;
                    int height = bottom - top;
                    if (Math.Abs(width - dragStartRect.Width) >= Math.Abs(height - dragStartRect.Height))
                    {
                        height = Math.Max(minimum, (int)Math.Round(width / aspect));
                    }
                    else
                    {
                        width = Math.Max(minimum, (int)Math.Round(height * aspect));
                    }
                    if ((resizeFlags & 1) != 0) left = right - width;
                    else right = left + width;
                    if ((resizeFlags & 4) != 0) top = bottom - height;
                    else bottom = top + height;
                }
            }

            Rectangle candidate = Rectangle.Intersect(Rectangle.FromLTRB(left, top, right, bottom), ClientRectangle);
            if (candidate.Width < minimum || candidate.Height < minimum) return;

            if ((Control.ModifierKeys & Keys.Alt) == 0)
            {
                int tolerance = Ui(9);
                int snappedLeft = candidate.Left;
                int snappedRight = candidate.Right;
                int snappedTop = candidate.Top;
                int snappedBottom = candidate.Bottom;
                int value;
                if ((resizeFlags & 1) != 0 && FindSnap(snappedLeft, snapX, tolerance, out value)) snappedLeft = value;
                if ((resizeFlags & 2) != 0 && FindSnap(snappedRight, snapX, tolerance, out value)) snappedRight = value;
                if ((resizeFlags & 4) != 0 && FindSnap(snappedTop, snapY, tolerance, out value)) snappedTop = value;
                if ((resizeFlags & 8) != 0 && FindSnap(snappedBottom, snapY, tolerance, out value)) snappedBottom = value;
                Rectangle snapped = Rectangle.Intersect(Rectangle.FromLTRB(snappedLeft, snappedTop, snappedRight, snappedBottom), ClientRectangle);
                if (snapped.Width >= minimum && snapped.Height >= minimum) candidate = snapped;
            }

            selection = candidate;
            selectionTitle = "";
            Cursor = CursorForFlags(resizeFlags);
        }

        private void BeginDraw(Point point)
        {
            if (!hasSelection) return;
            Point start = ClampPoint(point);
            dragStart = start;
            dragMode = DragMode.Draw;
            live = null;

            switch (tool)
            {
                case Tool.Pen:
                case Tool.Highlight:
                    {
                        Annotation annotation = new Annotation();
                        annotation.Kind = tool == Tool.Pen ? AnnotationKind.Pen : AnnotationKind.Highlight;
                        annotation.Color = annotColor;
                        annotation.Width = tool == Tool.Highlight ? Math.Max(Ui(9), strokeWidth * 3) : strokeWidth;
                        annotation.Points = new List<Point>();
                        annotation.Points.Add(start);
                        live = annotation;
                        break;
                    }
                case Tool.Arrow:
                    {
                        Annotation annotation = new Annotation();
                        annotation.Kind = AnnotationKind.Arrow;
                        annotation.Start = start;
                        annotation.End = start;
                        annotation.Color = annotColor;
                        annotation.Width = strokeWidth;
                        live = annotation;
                        break;
                    }
                case Tool.Rect:
                case Tool.Ellipse:
                case Tool.Mosaic:
                    {
                        Annotation annotation = new Annotation();
                        annotation.Kind = tool == Tool.Rect ? AnnotationKind.Rect
                            : tool == Tool.Ellipse ? AnnotationKind.Ellipse
                            : AnnotationKind.Mosaic;
                        annotation.Rect = new Rectangle(start, Size.Empty);
                        annotation.Color = annotColor;
                        annotation.Width = strokeWidth;
                        live = annotation;
                        break;
                    }
            }
            Invalidate();
        }

        private void UpdateDraw(Point point)
        {
            if (live == null) return;
            Point current = ClampPoint(point);
            switch (live.Kind)
            {
                case AnnotationKind.Pen:
                case AnnotationKind.Highlight:
                    {
                        Point last = live.Points[live.Points.Count - 1];
                        int dx = current.X - last.X;
                        int dy = current.Y - last.Y;
                        if (dx * dx + dy * dy >= 2) live.Points.Add(current);
                        break;
                    }
                case AnnotationKind.Arrow:
                    live.End = current;
                    break;
                default:
                    live.Rect = Rectangle.Intersect(Normalize(dragStart, current), selection);
                    break;
            }
        }

        private void FinishLiveShape()
        {
            if (live == null) return;
            Annotation annotation = live;
            live = null;
            bool valid = false;
            switch (annotation.Kind)
            {
                case AnnotationKind.Pen:
                case AnnotationKind.Highlight:
                    valid = annotation.Points != null && annotation.Points.Count >= 2;
                    break;
                case AnnotationKind.Arrow:
                    {
                        int dx = annotation.End.X - annotation.Start.X;
                        int dy = annotation.End.Y - annotation.Start.Y;
                        valid = dx * dx + dy * dy >= Ui(5) * Ui(5);
                        break;
                    }
                case AnnotationKind.Rect:
                case AnnotationKind.Ellipse:
                case AnnotationKind.Mosaic:
                    valid = annotation.Rect.Width >= Ui(3) && annotation.Rect.Height >= Ui(3);
                    break;
                default:
                    valid = true;
                    break;
            }
            if (valid)
            {
                annotations.Add(annotation);
                redoStack.Clear();
            }
            else
            {
                annotation.Dispose();
            }
            Invalidate();
        }

        private void BeginTextBox(Point point)
        {
            CommitTextBox();
            if (!hasSelection) return;
            int width = Ui(240);
            int height = Math.Max(Ui(26), Annotation.TextFont.Height + Ui(10));
            int x = Math.Max(0, Math.Min(point.X, ClientSize.Width - width - 2));
            int y = Math.Max(0, Math.Min(point.Y, ClientSize.Height - height - 2));
            textBoxPoint = new Point(x, y);

            TextBox box = new TextBox();
            box.Multiline = false;
            box.WordWrap = false;
            box.BorderStyle = BorderStyle.FixedSingle;
            box.Font = Annotation.TextFont;
            box.BackColor = darkTheme ? Color.FromArgb(255, 28, 28, 30) : Color.FromArgb(255, 255, 255, 255);
            box.ForeColor = darkTheme ? Color.FromArgb(255, 245, 245, 247) : Color.FromArgb(255, 29, 29, 31);
            box.Width = width;
            box.Height = height;
            box.Location = new Point(x, y);
            box.KeyDown += TextBoxKeyDown;
            box.Leave += TextBoxLeave;
            textBox = box;
            Controls.Add(box);
            box.Focus();
            Invalidate();
        }

        private void TextBoxKeyDown(object sender, KeyEventArgs e)
        {
            if (textBox == null) return;
            if (e.KeyCode == Keys.Enter)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                CommitTextBox();
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                CancelTextBox();
            }
        }

        private void TextBoxLeave(object sender, EventArgs e)
        {
            if (textBox != null) CommitTextBox();
        }

        private void CommitTextBox()
        {
            if (textBox == null) return;
            TextBox box = textBox;
            textBox = null;
            string value = box.Text == null ? "" : box.Text.Trim();
            try { Controls.Remove(box); } catch { }
            try { box.Dispose(); } catch { }
            if (value.Length > 0 && hasSelection)
            {
                Annotation annotation = new Annotation();
                annotation.Kind = AnnotationKind.Text;
                annotation.Text = value;
                annotation.Start = textBoxPoint;
                annotation.Color = annotColor;
                annotation.Width = strokeWidth;
                annotations.Add(annotation);
                redoStack.Clear();
            }
            try { Focus(); } catch { }
            Invalidate();
        }

        private void CancelTextBox()
        {
            if (textBox == null) return;
            TextBox box = textBox;
            textBox = null;
            try { Controls.Remove(box); } catch { }
            try { box.Dispose(); } catch { }
            Invalidate();
        }

        private WindowTarget WindowAt(Point point)
        {
            foreach (WindowTarget target in windows)
            {
                if (target.Bounds.Contains(point)) return target;
            }
            return null;
        }

        private int HitHandle(Point point)
        {
            if (!hasSelection) return 0;
            int tolerance = Ui(7);
            bool inX = point.X >= selection.Left - tolerance && point.X <= selection.Right + tolerance;
            bool inY = point.Y >= selection.Top - tolerance && point.Y <= selection.Bottom + tolerance;
            if (!inX || !inY) return 0;
            bool nearLeft = Math.Abs(point.X - selection.Left) <= tolerance;
            bool nearRight = Math.Abs(point.X - selection.Right) <= tolerance;
            bool nearTop = Math.Abs(point.Y - selection.Top) <= tolerance;
            bool nearBottom = Math.Abs(point.Y - selection.Bottom) <= tolerance;
            if (nearLeft && nearTop) return 1 | 4;
            if (nearRight && nearTop) return 2 | 4;
            if (nearLeft && nearBottom) return 1 | 8;
            if (nearRight && nearBottom) return 2 | 8;
            if (nearLeft) return 1;
            if (nearRight) return 2;
            if (nearTop) return 4;
            if (nearBottom) return 8;
            return 0;
        }

        private static Cursor CursorForFlags(int flags)
        {
            switch (flags)
            {
                case 1:
                case 2:
                    return Cursors.SizeWE;
                case 4:
                case 8:
                    return Cursors.SizeNS;
                case 5:
                case 10:
                    return Cursors.SizeNWSE;
                case 6:
                case 9:
                    return Cursors.SizeNESW;
                default:
                    return Cursors.SizeAll;
            }
        }

        private void UpdateCursor(Point point)
        {
            if (toolbarRect.Contains(point))
            {
                ToolbarItem item = HitToolbar(point);
                Cursor = item == null ? Cursors.Default : Cursors.Hand;
                return;
            }
            if (tool != Tool.Select)
            {
                Cursor = selection.Contains(point) ? Cursors.Cross : Cursors.Default;
                return;
            }
            int handle = HitHandle(point);
            if (handle != 0)
            {
                Cursor = CursorForFlags(handle);
                return;
            }
            Cursor = selection.Contains(point) ? Cursors.SizeAll : Cursors.Cross;
        }

        private void UpdateToolbarHover(Point point)
        {
            LayoutToolbar();
            string next = "";
            if (toolbarRect.Contains(point))
            {
                ToolbarItem item = HitToolbar(point);
                if (item != null) next = item.Id;
            }
            if (next != hoverItem)
            {
                hoverItem = next;
                Invalidate();
            }
        }

        private ToolbarItem HitToolbar(Point point)
        {
            foreach (ToolbarItem item in toolbarItems)
            {
                if (!item.Separator && item.Rect.Contains(point)) return item;
            }
            return null;
        }

        private void LayoutToolbar()
        {
            toolbarItems.Clear();
            if (!hasSelection)
            {
                toolbarRect = Rectangle.Empty;
                return;
            }

            int padding = Ui(12);
            int gap = Ui(4);
            int button = Ui(32);
            int rowHeight = button + Ui(8);
            int screenMax = ClientSize.Width - Ui(14);
            int selectionMax = Math.Max(Ui(320), selection.Width - Ui(4));
            int maxWidth = Math.Min(screenMax, selectionMax);
            List<ItemSpec> specs = BuildItemSpecs();

            int x = padding;
            int y = padding;
            int right = padding;
            int row = 0;
            int bottom = padding + button;

            foreach (ItemSpec spec in specs)
            {
                if (!spec.Separator && x > padding && x + spec.Width > maxWidth - padding)
                {
                    x = padding;
                    y += rowHeight;
                    row += 1;
                }
                if (spec.Separator)
                {
                    int offset = x + spec.Width / 2 - gap / 2;
                    ToolbarItem separator = new ToolbarItem();
                    separator.Separator = true;
                    separator.Row = row;
                    separator.Rect = new Rectangle(offset, y + Ui(8), Math.Max(1, Ui(1)), button - Ui(16));
                    toolbarItems.Add(separator);
                    x += spec.Width;
                    if (separator.Rect.Right > right) right = separator.Rect.Right;
                }
                else
                {
                    ToolbarItem item = new ToolbarItem();
                    item.Id = spec.Id;
                    item.Row = row;
                    item.Rect = new Rectangle(x, y, spec.Width, button);
                    toolbarItems.Add(item);
                    if (item.Rect.Right > right) right = item.Rect.Right;
                    x += spec.Width + gap;
                }
                if (y + button > bottom) bottom = y + button;
            }

            // A divider left dangling at a row boundary after wrapping reads as a stray
            // tick. Keep only dividers that still sit between two items on the same row.
            toolbarItems.RemoveAll(delegate(ToolbarItem separator)
            {
                if (!separator.Separator) return false;
                bool hasPrevious = false;
                bool hasNext = false;
                foreach (ToolbarItem other in toolbarItems)
                {
                    if (other.Separator || other.Row != separator.Row) continue;
                    if (other.Rect.Right <= separator.Rect.Left) hasPrevious = true;
                    if (other.Rect.Left >= separator.Rect.Right) hasNext = true;
                }
                return !(hasPrevious && hasNext);
            });

            int contentRight = padding;
            foreach (ToolbarItem item in toolbarItems)
            {
                if (!item.Separator && item.Rect.Right > contentRight) contentRight = item.Rect.Right;
            }
            int contentWidth = contentRight - padding;
            for (int rowIndex = 0; rowIndex <= row; rowIndex++)
            {
                int rowLeft = int.MaxValue;
                int rowRight = int.MinValue;
                foreach (ToolbarItem item in toolbarItems)
                {
                    if (item.Row != rowIndex) continue;
                    if (item.Rect.Left < rowLeft) rowLeft = item.Rect.Left;
                    if (item.Rect.Right > rowRight) rowRight = item.Rect.Right;
                }
                if (rowLeft == int.MaxValue || rowRight == int.MinValue) continue;
                int rowWidth = rowRight - rowLeft;
                int shift = padding + (contentWidth - rowWidth) / 2 - rowLeft;
                foreach (ToolbarItem item in toolbarItems)
                {
                    if (item.Row == rowIndex) item.Rect = new Rectangle(item.Rect.X + shift, item.Rect.Y, item.Rect.Width, item.Rect.Height);
                }
            }
            int width = Math.Min(maxWidth, contentRight + padding);
            int height = bottom + padding;
            int left = selection.Left + (selection.Width - width) / 2;
            if (left + width > ClientSize.Width - Ui(10)) left = ClientSize.Width - width - Ui(10);
            if (left < Ui(10)) left = Ui(10);
            int top = selection.Bottom + Ui(12);
            if (top + height > ClientSize.Height - Ui(10)) top = selection.Top - height - Ui(12);
            if (top < Ui(10)) top = Math.Max(Ui(10), Math.Min(ClientSize.Height - height - Ui(10), selection.Bottom - height - Ui(20)));
            toolbarRect = new Rectangle(left, top, width, height);

            foreach (ToolbarItem item in toolbarItems)
            {
                item.Rect = new Rectangle(item.Rect.X + left, item.Rect.Y + top, item.Rect.Width, item.Rect.Height);
            }

            // Center each divider between its two neighbours; the sequential layout uses
            // integer gaps and can leave the line 2px off-centre inside its group.
            for (int index = 0; index < toolbarItems.Count; index++)
            {
                ToolbarItem separator = toolbarItems[index];
                if (!separator.Separator) continue;
                ToolbarItem previous = null;
                ToolbarItem next = null;
                for (int before = index - 1; before >= 0; before--)
                {
                    if (!toolbarItems[before].Separator)
                    {
                        previous = toolbarItems[before];
                        break;
                    }
                }
                for (int after = index + 1; after < toolbarItems.Count; after++)
                {
                    if (!toolbarItems[after].Separator)
                    {
                        next = toolbarItems[after];
                        break;
                    }
                }
                if (previous == null || next == null) continue;
                if (previous.Row != separator.Row || next.Row != separator.Row) continue;
                int separatorWidth = Math.Max(1, separator.Rect.Width);
                int totalGap = next.Rect.Left - previous.Rect.Right;
                if (totalGap <= separatorWidth + 2) continue;
                int separatorLeft = previous.Rect.Right + (totalGap - separatorWidth) / 2;
                separator.Rect = new Rectangle(separatorLeft, separator.Rect.Top, separatorWidth, separator.Rect.Height);
            }
        }

        private List<ItemSpec> BuildItemSpecs()
        {
            int button = Ui(32);
            int swatch = Ui(24);
            int widthButton = Ui(28);
            List<ItemSpec> specs = new List<ItemSpec>();
            specs.Add(new ItemSpec("tool:Select", button, false));
            specs.Add(new ItemSpec("tool:Rect", button, false));
            specs.Add(new ItemSpec("tool:Ellipse", button, false));
            specs.Add(new ItemSpec("tool:Arrow", button, false));
            specs.Add(new ItemSpec("tool:Pen", button, false));
            specs.Add(new ItemSpec("tool:Highlight", button, false));
            specs.Add(new ItemSpec("tool:Text", button, false));
            specs.Add(new ItemSpec("tool:Mosaic", button, false));
            specs.Add(new ItemSpec("sep", Ui(16), true));
            for (int index = 0; index < Palette.Length; index++)
            {
                specs.Add(new ItemSpec("color:" + index.ToString(), swatch, false));
            }
            specs.Add(new ItemSpec("sep", Ui(16), true));
            specs.Add(new ItemSpec("width:2", widthButton, false));
            specs.Add(new ItemSpec("width:4", widthButton, false));
            specs.Add(new ItemSpec("width:6", widthButton, false));
            specs.Add(new ItemSpec("sep", Ui(16), true));
            specs.Add(new ItemSpec("undo", button, false));
            specs.Add(new ItemSpec("redo", button, false));
            specs.Add(new ItemSpec("sep", Ui(16), true));
            specs.Add(new ItemSpec("theme", button, false));
            specs.Add(new ItemSpec("confirm", button, false));
            specs.Add(new ItemSpec("cancel", button, false));
            return specs;
        }

        private void DrawToolbar(Graphics g)
        {
            LayoutToolbar();
            if (toolbarRect.Width <= 0 || toolbarRect.Height <= 0) return;

            g.SmoothingMode = SmoothingMode.AntiAlias;
            DrawSoftShadow(g, toolbarRect, Ui(16), Ui(7), ui.ShadowAlpha);
            DrawGlassPanel(g, toolbarRect, Ui(16));

            foreach (ToolbarItem item in toolbarItems)
            {
                if (item.Separator)
                {
                    DrawHairline(g, item.Rect, ui.SeparatorStrong);
                    continue;
                }

                bool active = IsItemActive(item.Id);
                bool enabled = IsItemEnabled(item.Id);
                bool hover = hoverItem == item.Id;
                bool isTool = item.Id.StartsWith("tool:", StringComparison.Ordinal);
                Rectangle rect = item.Rect;

                if (item.Id == "confirm")
                {
                    Rectangle circle = new Rectangle(rect.X, rect.Y, Math.Min(rect.Width, rect.Height), Math.Min(rect.Width, rect.Height));
                    DrawSoftShadow(g, circle, circle.Width / 2, Ui(2), Math.Max(12, ui.ShadowAlpha / 2));
                    using (LinearGradientBrush brush = new LinearGradientBrush(circle, ConfirmStart, ConfirmEnd, 90f))
                    {
                        g.FillEllipse(brush, circle);
                    }
                    if (hover)
                    {
                        using (SolidBrush shine = new SolidBrush(Color.FromArgb(22, 255, 255, 255)))
                        {
                            g.FillEllipse(shine, circle);
                        }
                    }
                    DrawIcon(g, "confirm", rect, Color.White);
                    continue;
                }
                if (item.Id == "cancel")
                {
                    if (hover) FillRounded(g, rect, Ui(10), Color.FromArgb(20, Danger));
                    DrawIcon(g, "cancel", rect, hover ? Danger : ui.Cancel);
                    continue;
                }

                if (active && isTool)
                {
                    using (SolidBrush brush = new SolidBrush(Accent))
                    {
                        g.FillEllipse(brush, rect);
                    }
                }
                else if (active)
                {
                    using (GraphicsPath path = RoundedRect(rect, Ui(9)))
                    using (SolidBrush brush = new SolidBrush(AccentSoft))
                    using (Pen border = new Pen(AccentLine, 1f))
                    {
                        g.FillPath(brush, path);
                        g.DrawPath(border, path);
                    }
                }
                else if (hover)
                {
                    FillRounded(g, rect, Ui(10), ui.Hover);
                }

                if (item.Id.StartsWith("color:", StringComparison.Ordinal))
                {
                    int index;
                    if (int.TryParse(item.Id.Substring(6), out index) && index >= 0 && index < Palette.Length)
                    {
                        DrawColorSwatch(g, rect, index, active, hover);
                    }
                }
                else if (item.Id.StartsWith("width:", StringComparison.Ordinal))
                {
                    int width;
                    if (int.TryParse(item.Id.Substring(6), out width)) DrawWidthSwatch(g, rect, width, active);
                }
                else
                {
                    Color iconColor = enabled ? (active ? (isTool ? Color.White : Accent) : IconColor) : IconMuted;
                    DrawIcon(g, item.Id, rect, iconColor);
                }
            }

            DrawToolbarTooltip(g);
        }

        private void DrawToolbarTooltip(Graphics g)
        {
            if (hoverItem.Length == 0) return;
            string label = ToolLabel(hoverItem);
            if (label.Length == 0) return;
            Rectangle itemRect = Rectangle.Empty;
            foreach (ToolbarItem item in toolbarItems)
            {
                if (item.Id == hoverItem)
                {
                    itemRect = item.Rect;
                    break;
                }
            }
            if (itemRect.Width == 0) return;

            Size size = MeasureText(label, SmallFont);
            int padding = Ui(9);
            int width = size.Width + padding * 2;
            int height = Ui(24);
            int x = itemRect.Left + itemRect.Width / 2 - width / 2;
            int y = toolbarRect.Bottom + Ui(8);
            if (y + height > ClientSize.Height - Ui(6)) y = toolbarRect.Top - height - Ui(8);
            if (x < Ui(6)) x = Ui(6);
            if (x + width > ClientSize.Width - Ui(6)) x = ClientSize.Width - width - Ui(6);
            Rectangle box = new Rectangle(x, y, width, height);
            DrawSoftShadow(g, box, Ui(8), Ui(3), Math.Max(12, ui.ShadowAlpha / 2));
            DrawPill(g, box, Ui(8), LabelBack, ui.PillBorder);
            DrawText(g, label, SmallFont, box.Left + padding, box.Top + box.Height / 2, TextMain);
        }

        private static void DrawGlyph(Graphics g, string glyph, Rectangle rect, Font font, Color color)
        {
            float emPixels = font.Size * g.DpiY / 72f;
            using (GraphicsPath path = new GraphicsPath())
            using (StringFormat format = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                format.FormatFlags |= StringFormatFlags.NoWrap;
                path.AddString(glyph, font.FontFamily, (int)font.Style, emPixels, new PointF(0, 0), format);
                RectangleF bounds = path.GetBounds();
                GraphicsState state = g.Save();
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.Default;
                g.TranslateTransform(
                    rect.X + rect.Width / 2f - bounds.Left - bounds.Width / 2f,
                    rect.Y + rect.Height / 2f - bounds.Top - bounds.Height / 2f);
                using (SolidBrush brush = new SolidBrush(color))
                {
                    g.FillPath(brush, path);
                }
                g.Restore(state);
            }
        }

        private static Pen MakeIconPen(Color color, float width)
        {
            Pen pen = new Pen(color, width);
            pen.StartCap = LineCap.Round;
            pen.EndCap = LineCap.Round;
            pen.LineJoin = LineJoin.Round;
            return pen;
        }

        private static void DrawIcon(Graphics g, string id, Rectangle rect, Color color)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float size = Math.Min(rect.Width, rect.Height) * 0.62f;
            float cx = rect.X + rect.Width / 2f;
            float cy = rect.Y + rect.Height / 2f;
            RectangleF box = new RectangleF(cx - size / 2f, cy - size / 2f, size, size);
            float stroke = Math.Max(1.4f, size * 0.095f);

            switch (id)
            {
                case "tool:Select":
                    {
                        PointF[] points = new PointF[]
                        {
                            new PointF(box.Left + box.Width * 0.22f, box.Top + box.Height * 0.02f),
                            new PointF(box.Left + box.Width * 0.22f, box.Bottom - box.Height * 0.02f),
                            new PointF(box.Left + box.Width * 0.49f, box.Top + box.Height * 0.72f),
                            new PointF(box.Left + box.Width * 0.68f, box.Bottom - box.Height * 0.01f),
                            new PointF(box.Left + box.Width * 0.82f, box.Bottom - box.Height * 0.11f),
                            new PointF(box.Left + box.Width * 0.63f, box.Top + box.Height * 0.59f),
                            new PointF(box.Right - box.Width * 0.02f, box.Top + box.Height * 0.52f),
                        };
                        using (SolidBrush brush = new SolidBrush(color))
                        {
                            g.FillPolygon(brush, points);
                        }
                        return;
                    }
                case "tool:Rect":
                    using (Pen pen = MakeIconPen(color, stroke))
                    {
                        g.DrawRectangle(pen, box.X, box.Y, Math.Max(1f, box.Width - stroke * 0.4f), Math.Max(1f, box.Height - stroke * 0.4f));
                    }
                    return;
                case "tool:Ellipse":
                    using (Pen pen = MakeIconPen(color, stroke))
                    {
                        g.DrawEllipse(pen, box);
                    }
                    return;
                case "tool:Arrow":
                    {
                        using (Pen pen = MakeIconPen(color, stroke))
                        {
                            g.DrawLine(pen, box.Left + size * 0.04f, box.Bottom - size * 0.04f, box.Right - size * 0.12f, box.Top + size * 0.12f);
                        }
                        using (SolidBrush brush = new SolidBrush(color))
                        {
                            float head = size * 0.36f;
                            g.FillPolygon(brush, new PointF[]
                            {
                                new PointF(box.Right, box.Top),
                                new PointF(box.Right - head, box.Top + head * 0.12f),
                                new PointF(box.Right - head * 0.12f, box.Top + head),
                            });
                        }
                        return;
                    }
                case "tool:Pen":
                    {
                        PointF tip = new PointF(box.Left + size * 0.06f, box.Bottom - size * 0.06f);
                        PointF end = new PointF(box.Right - size * 0.10f, box.Top + size * 0.10f);
                        float dx = end.X - tip.X;
                        float dy = end.Y - tip.Y;
                        float length = (float)Math.Sqrt(dx * dx + dy * dy);
                        if (length < 1f) return;
                        float ux = dx / length;
                        float uy = dy / length;
                        float px = -uy;
                        float py = ux;
                        float half = size * 0.10f;
                        float head = size * 0.30f;
                        PointF neck = new PointF(tip.X + ux * head, tip.Y + uy * head);
                        float gap = Math.Max(1f, size * 0.035f);
                        PointF bodyNeck = new PointF(neck.X - ux * gap, neck.Y - uy * gap);
                        PointF tipNeck = new PointF(neck.X + ux * gap, neck.Y + uy * gap);
                        float eraserLength = size * 0.16f;
                        PointF eraserStart = new PointF(end.X - ux * eraserLength, end.Y - uy * eraserLength);
                        PointF bodyEnd = new PointF(eraserStart.X - ux * gap * 1.6f, eraserStart.Y - uy * gap * 1.6f);
                        using (SolidBrush brush = new SolidBrush(color))
                        {
                            g.FillPolygon(brush, new PointF[]
                            {
                                new PointF(bodyNeck.X + px * half, bodyNeck.Y + py * half),
                                new PointF(bodyEnd.X + px * half, bodyEnd.Y + py * half),
                                new PointF(bodyEnd.X - px * half, bodyEnd.Y - py * half),
                                new PointF(bodyNeck.X - px * half, bodyNeck.Y - py * half),
                            });
                            g.FillPolygon(brush, new PointF[]
                            {
                                new PointF(tipNeck.X + px * half, tipNeck.Y + py * half),
                                tip,
                                new PointF(tipNeck.X - px * half, tipNeck.Y - py * half),
                            });
                            g.FillPolygon(brush, new PointF[]
                            {
                                new PointF(eraserStart.X + px * half, eraserStart.Y + py * half),
                                new PointF(end.X + px * half, end.Y + py * half),
                                new PointF(end.X - px * half, end.Y - py * half),
                                new PointF(eraserStart.X - px * half, eraserStart.Y - py * half),
                            });
                        }
                        return;
                    }
                case "tool:Highlight":
                    using (Pen pen = MakeIconPen(Color.FromArgb(205, color), Math.Max(3.2f, size * 0.30f)))
                    {
                        g.DrawLine(pen, box.Left + size * 0.02f, box.Bottom - size * 0.16f, box.Right - size * 0.02f, box.Top + size * 0.16f);
                    }
                    return;
                case "tool:Text":
                    DrawGlyph(g, "T", rect, ToolGlyphFont, color);
                    return;
                case "tool:Mosaic":
                    {
                        float gap = Math.Max(1f, size * 0.10f);
                        float cell = (size - gap) / 2f;
                        for (int row = 0; row < 2; row++)
                        {
                            for (int column = 0; column < 2; column++)
                            {
                                int alpha = ((row + column) % 2 == 0) ? 245 : 110;
                                RectangleF tile = new RectangleF(box.X + column * (cell + gap), box.Y + row * (cell + gap), cell, cell);
                                using (SolidBrush brush = new SolidBrush(Color.FromArgb(alpha, color)))
                                {
                                    g.FillRectangle(brush, tile);
                                }
                            }
                        }
                        return;
                    }
                case "undo":
                    DrawGlyph(g, "\u21B6", rect, GlyphFont, color);
                    return;
                case "redo":
                    DrawGlyph(g, "\u21B7", rect, GlyphFont, color);
                    return;
                case "theme":
                    {
                        using (GraphicsPath circle = new GraphicsPath())
                        {
                            circle.AddEllipse(box);
                            using (Pen pen = MakeIconPen(color, stroke))
                            {
                                g.DrawPath(pen, circle);
                            }
                            GraphicsState state = g.Save();
                            g.SetClip(circle);
                            using (SolidBrush brush = new SolidBrush(color))
                            {
                                g.FillRectangle(brush, box.Left, box.Top, box.Width / 2f, box.Height);
                            }
                            g.Restore(state);
                        }
                        return;
                    }
                case "confirm":
                    {
                        float mark = Math.Min(rect.Width, rect.Height) * 0.36f;
                        float markX = cx - mark / 2f;
                        float markY = cy - mark / 2f;
                        using (Pen check = MakeIconPen(color, Math.Max(1.5f, mark * 0.16f)))
                        {
                            g.DrawLines(check, new PointF[]
                            {
                                new PointF(markX + mark * 0.12f, markY + mark * 0.54f),
                                new PointF(markX + mark * 0.42f, markY + mark * 0.82f),
                                new PointF(markX + mark * 0.90f, markY + mark * 0.18f),
                            });
                        }
                        return;
                    }
                case "cancel":
                    using (Pen cross = MakeIconPen(color, Math.Max(1.5f, size * 0.10f)))
                    {
                        g.DrawLine(cross, box.Left + size * 0.18f, box.Top + size * 0.18f, box.Right - size * 0.18f, box.Bottom - size * 0.18f);
                        g.DrawLine(cross, box.Right - size * 0.18f, box.Top + size * 0.18f, box.Left + size * 0.18f, box.Bottom - size * 0.18f);
                    }
                    return;
            }
        }

        private void DrawColorSwatch(Graphics g, Rectangle rect, int index, bool active, bool hover)
        {
            int diameter = Math.Max(6, Math.Min(rect.Width, rect.Height) - Ui(9));
            Rectangle circle = new Rectangle(rect.X + (rect.Width - diameter) / 2, rect.Y + (rect.Height - diameter) / 2, diameter, diameter);
            using (SolidBrush brush = new SolidBrush(Palette[index]))
            {
                g.FillEllipse(brush, circle);
            }
            if (active)
            {
                using (Pen outer = new Pen(Accent, Math.Max(1.6f, Ui(1.6f))))
                {
                    g.DrawEllipse(outer, circle.X - Ui(2), circle.Y - Ui(2), circle.Width + Ui(4), circle.Height + Ui(4));
                }
                using (Pen inner = new Pen(Color.White, 1f))
                {
                    g.DrawEllipse(inner, circle);
                }
            }
            else
            {
                Color edge = hover ? ui.SwatchBorderHover : ui.SwatchBorder;
                using (Pen pen = new Pen(edge, 1f))
                {
                    g.DrawEllipse(pen, circle);
                }
            }
        }

        private void DrawWidthSwatch(Graphics g, Rectangle rect, int width, bool active)
        {
            float thickness = Math.Max(1.2f, width * uiScale * 0.72f);
            using (Pen pen = new Pen(active ? TextMain : IconColor, thickness))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawLine(pen, rect.Left + rect.Width * 0.30f, rect.Top + rect.Height / 2f, rect.Right - rect.Width * 0.30f, rect.Top + rect.Height / 2f);
            }
        }

        private void HandleToolbarItem(string id)
        {
            if (id == "confirm")
            {
                Confirm();
                return;
            }
            if (id == "cancel")
            {
                Close(true);
                return;
            }
            if (id == "undo")
            {
                Undo();
                return;
            }
            if (id == "redo")
            {
                Redo();
                return;
            }
            if (id == "theme")
            {
                ToggleTheme();
                return;
            }
            if (id.StartsWith("tool:", StringComparison.Ordinal))
            {
                CommitTextBox();
                tool = ParseTool(id.Substring(5));
                hoverItem = id;
                Cursor = tool == Tool.Select ? Cursors.SizeAll : Cursors.Cross;
                Invalidate();
                return;
            }
            if (id.StartsWith("color:", StringComparison.Ordinal))
            {
                int index;
                if (int.TryParse(id.Substring(6), out index) && index >= 0 && index < Palette.Length)
                {
                    annotColor = Palette[index];
                }
                Invalidate();
                return;
            }
            if (id.StartsWith("width:", StringComparison.Ordinal))
            {
                int width;
                if (int.TryParse(id.Substring(6), out width)) strokeWidth = width;
                Invalidate();
            }
        }

        private bool IsItemActive(string id)
        {
            if (id.StartsWith("tool:", StringComparison.Ordinal)) return tool == ParseTool(id.Substring(5));
            if (id.StartsWith("color:", StringComparison.Ordinal))
            {
                int index;
                if (int.TryParse(id.Substring(6), out index) && index >= 0 && index < Palette.Length) return annotColor.ToArgb() == Palette[index].ToArgb();
                return false;
            }
            if (id == "width:2") return strokeWidth == 2;
            if (id == "width:4") return strokeWidth == 4;
            if (id == "width:6") return strokeWidth == 6;
            return false;
        }

        private bool IsItemEnabled(string id)
        {
            if (id == "undo") return annotations.Count > 0;
            if (id == "redo") return redoStack.Count > 0;
            return true;
        }

        private static Tool ParseTool(string name)
        {
            switch (name)
            {
                case "Rect": return Tool.Rect;
                case "Ellipse": return Tool.Ellipse;
                case "Arrow": return Tool.Arrow;
                case "Pen": return Tool.Pen;
                case "Highlight": return Tool.Highlight;
                case "Text": return Tool.Text;
                case "Mosaic": return Tool.Mosaic;
                default: return Tool.Select;
            }
        }

        private static string ToolLabel(string id)
        {
            switch (id)
            {
                case "tool:Select": return "选择 / 移动 / 缩放";
                case "tool:Rect": return "矩形";
                case "tool:Ellipse": return "椭圆";
                case "tool:Arrow": return "箭头";
                case "tool:Pen": return "画笔";
                case "tool:Highlight": return "高亮";
                case "tool:Text": return "文字";
                case "tool:Mosaic": return "马赛克";
                case "undo": return "撤销 Ctrl+Z";
                case "redo": return "重做 Ctrl+Y";
                case "theme": return "切换浅色 / 深色";
                case "confirm": return "完成 Enter";
                case "cancel": return "取消 Esc";
            }
            if (id.StartsWith("color:", StringComparison.Ordinal)) return "颜色";
            if (id == "width:2") return "细线";
            if (id == "width:4") return "中线";
            if (id == "width:6") return "粗线";
            if (id.StartsWith("width:", StringComparison.Ordinal)) return "线条粗细";
            return "";
        }

        private void Undo()
        {
            if (annotations.Count == 0) return;
            int index = annotations.Count - 1;
            Annotation annotation = annotations[index];
            annotations.RemoveAt(index);
            redoStack.Add(annotation);
            Invalidate();
        }

        private void Redo()
        {
            if (redoStack.Count == 0) return;
            int index = redoStack.Count - 1;
            Annotation annotation = redoStack[index];
            redoStack.RemoveAt(index);
            annotations.Add(annotation);
            Invalidate();
        }

        private void ClearAnnotations()
        {
            foreach (Annotation annotation in annotations) annotation.Dispose();
            annotations.Clear();
            foreach (Annotation annotation in redoStack) annotation.Dispose();
            redoStack.Clear();
        }

        private static Rectangle Normalize(Point a, Point b)
        {
            int x = Math.Min(a.X, b.X);
            int y = Math.Min(a.Y, b.Y);
            return new Rectangle(x, y, Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
        }

        private Point ClampPoint(Point point)
        {
            int x = Math.Max(0, Math.Min(Math.Max(0, ClientSize.Width - 1), point.X));
            int y = Math.Max(0, Math.Min(Math.Max(0, ClientSize.Height - 1), point.Y));
            return new Point(x, y);
        }

        private Rectangle ClampRect(Rectangle rect)
        {
            return Rectangle.Intersect(rect, new Rectangle(0, 0, ClientSize.Width, ClientSize.Height));
        }

        private Rectangle ClampKeepSize(Rectangle rect)
        {
            int width = Math.Min(rect.Width, ClientSize.Width);
            int height = Math.Min(rect.Height, ClientSize.Height);
            int x = Math.Max(0, Math.Min(rect.X, ClientSize.Width - width));
            int y = Math.Max(0, Math.Min(rect.Y, ClientSize.Height - height));
            return new Rectangle(x, y, width, height);
        }

        private static bool FindSnap(int value, List<int> edges, int tolerance, out int snapped)
        {
            snapped = value;
            int best = tolerance + 1;
            foreach (int edge in edges)
            {
                int distance = Math.Abs(edge - value);
                if (distance <= tolerance && distance < best)
                {
                    best = distance;
                    snapped = edge;
                }
            }
            return best <= tolerance;
        }

        private Rectangle SnapNewSelection(Rectangle rect)
        {
            if (rect.Width < Ui(4) || rect.Height < Ui(4)) return rect;
            int tolerance = Ui(9);
            int left = rect.Left;
            int right = rect.Right;
            int top = rect.Top;
            int bottom = rect.Bottom;
            int value;
            if (FindSnap(left, snapX, tolerance, out value)) left = value;
            if (FindSnap(right, snapX, tolerance, out value)) right = value;
            if (FindSnap(top, snapY, tolerance, out value)) top = value;
            if (FindSnap(bottom, snapY, tolerance, out value)) bottom = value;
            Rectangle snapped = Rectangle.FromLTRB(left, top, right, bottom);
            if (snapped.Width < Ui(10) || snapped.Height < Ui(10)) return rect;
            return Rectangle.Intersect(snapped, ClientRectangle);
        }

        private Rectangle SnapMovedRect(Rectangle rect)
        {
            int tolerance = Ui(9);
            int offsetX = 0;
            int offsetY = 0;
            int best = tolerance + 1;
            foreach (int edge in snapX)
            {
                int left = Math.Abs(rect.Left - edge);
                int right = Math.Abs(rect.Right - edge);
                if (left <= tolerance && left < best)
                {
                    best = left;
                    offsetX = edge - rect.Left;
                }
                if (right <= tolerance && right < best)
                {
                    best = right;
                    offsetX = edge - rect.Right;
                }
            }
            best = tolerance + 1;
            foreach (int edge in snapY)
            {
                int top = Math.Abs(rect.Top - edge);
                int bottom = Math.Abs(rect.Bottom - edge);
                if (top <= tolerance && top < best)
                {
                    best = top;
                    offsetY = edge - rect.Top;
                }
                if (bottom <= tolerance && bottom < best)
                {
                    best = bottom;
                    offsetY = edge - rect.Bottom;
                }
            }
            Rectangle moved = rect;
            moved.Offset(offsetX, offsetY);
            return moved;
        }

        private Bitmap ComposeSelection()
        {
            int width = selection.Width;
            int height = selection.Height;
            Bitmap output = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            using (Bitmap layer = new Bitmap(shot.Width, shot.Height, PixelFormat.Format32bppArgb))
            {
                using (Graphics graphics = Graphics.FromImage(layer))
                {
                    graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    foreach (Annotation annotation in annotations) annotation.Draw(graphics, shot);
                }
                using (Graphics graphics = Graphics.FromImage(output))
                {
                    graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                    graphics.PixelOffsetMode = PixelOffsetMode.Half;
                    graphics.DrawImage(shot, new Rectangle(0, 0, width, height), selection, GraphicsUnit.Pixel);
                    graphics.InterpolationMode = InterpolationMode.Default;
                    graphics.PixelOffsetMode = PixelOffsetMode.Default;
                    graphics.DrawImage(layer, new Rectangle(0, 0, width, height), selection, GraphicsUnit.Pixel);
                }
            }
            return output;
        }

        private Bitmap ScaleIfNeeded(Bitmap source)
        {
            int edge = Agent.MaxEdge;
            int largest = Math.Max(source.Width, source.Height);
            if (edge <= 0 || largest <= edge) return source;
            double scale = (double)edge / (double)largest;
            int width = Math.Max(1, (int)Math.Round(source.Width * scale));
            int height = Math.Max(1, (int)Math.Round(source.Height * scale));
            Bitmap scaled = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            using (Graphics graphics = Graphics.FromImage(scaled))
            {
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                graphics.DrawImage(source, new Rectangle(0, 0, width, height));
            }
            source.Dispose();
            return scaled;
        }

        private void Confirm()
        {
            if (committing || shot == null || !hasSelection) return;
            committing = true;
            CommitTextBox();
            FinishLiveShape();
            dragMode = DragMode.None;
            Bitmap output = null;
            string path = null;
            int width = 0;
            int height = 0;
            try
            {
                output = ScaleIfNeeded(ComposeSelection());
                string directory = Path.Combine(Path.GetTempPath(), "dsh-shot");
                Directory.CreateDirectory(directory);
                path = Path.Combine(directory, "shot-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".png");
                output.Save(path, ImageFormat.Png);
                width = output.Width;
                height = output.Height;
                CopyToClipboard(output);
            }
            catch (Exception error)
            {
                Writer.Error(error.Message);
                Close(true);
                if (output != null) { try { output.Dispose(); } catch { } }
                return;
            }
            finally
            {
                if (output != null)
                {
                    try { output.Dispose(); } catch { }
                }
            }
            HandBack();
            Close(false);
            Action<string, int, int> handler = Captured;
            if (handler != null) handler(path, width, height);
        }

        private static void CopyToClipboard(Bitmap image)
        {
            Bitmap copy = null;
            try
            {
                copy = new Bitmap(image);
                if (clipboardCopy != null)
                {
                    try { clipboardCopy.Dispose(); } catch { }
                    clipboardCopy = null;
                }
                Clipboard.SetDataObject(copy, true, 6, 60);
                clipboardCopy = copy;
            }
            catch
            {
                if (copy != null)
                {
                    try { copy.Dispose(); } catch { }
                }
            }
        }
    }

    internal static class Writer
    {
        private static readonly object Gate = new object();

        public static void Line(string json)
        {
            lock (Gate)
            {
                try
                {
                    Console.Out.WriteLine(json);
                    Console.Out.Flush();
                }
                catch
                {
                }
            }
        }

        public static void Error(string message)
        {
            Line("{\"event\":\"error\",\"error\":\"" + Escape(message) + "\"}");
        }

        public static string Escape(string text)
        {
            if (text == null) return "";
            StringBuilder builder = new StringBuilder();
            foreach (char c in text)
            {
                switch (c)
                {
                    case '\\': builder.Append("\\\\"); break;
                    case '"': builder.Append("\\\""); break;
                    case '\r': builder.Append("\\r"); break;
                    case '\n': builder.Append("\\n"); break;
                    case '\t': builder.Append("\\t"); break;
                    default:
                        if (c < ' ') builder.Append(' ');
                        else builder.Append(c);
                        break;
                }
            }
            return builder.ToString();
        }
    }

    public static class Agent
    {
        public static int MaxEdge = 1920;

        private static OverlayForm overlay;
        private static HotkeyWindow hotkeyWindow;
        private static bool hotkeyOk;
        private static string hotkeyError = "";
        private static volatile bool capturing;
        private static string currentSpec = "Alt+A";
        private static int dshPid;
        private static IntPtr dshWindow = IntPtr.Zero;

        public static void Start(string spec, int maxEdge, int pid, string theme)
        {
            MaxEdge = maxEdge;
            dshPid = pid;
            Native.SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            hotkeyWindow = new HotkeyWindow();
            hotkeyWindow.Pressed = delegate(int id) { Trigger(); };

            overlay = new OverlayForm();
            overlay.SetThemePreference(theme);
            overlay.Captured += delegate(string path, int width, int height)
            {
                capturing = false;
                Writer.Line("{\"event\":\"shot\",\"path\":\"" + Writer.Escape(path) + "\",\"width\":" + width + ",\"height\":" + height + "}");
            };
            overlay.Dismissed += delegate
            {
                capturing = false;
                Writer.Line("{\"event\":\"cancel\"}");
            };
            IntPtr unused = overlay.Handle;

            ApplyHotkey(spec);
            ReportReady();

            Thread reader = new Thread(ReadCommands);
            reader.IsBackground = true;
            reader.Start();

            Application.Run(new ApplicationContext());
        }

        /// <summary>The DSH main window: the largest visible top-level window owned by the
        /// host process, or by any process carrying the same executable name.</summary>
        private static IntPtr FindDshWindow()
        {
            IntPtr best = IntPtr.Zero;
            long bestArea = 0;
            try
            {
                Native.EnumWindows(delegate(IntPtr hwnd, IntPtr unused)
                {
                    if (!Native.IsWindowVisible(hwnd)) return true;
                    uint pid;
                    Native.GetWindowThreadProcessId(hwnd, out pid);
                    bool candidate = dshPid > 0 && (int)pid == dshPid;
                    if (!candidate)
                    {
                        try
                        {
                            System.Diagnostics.Process owner = System.Diagnostics.Process.GetProcessById((int)pid);
                            candidate = string.Equals(owner.ProcessName, "DeepSeek Harness", StringComparison.OrdinalIgnoreCase);
                        }
                        catch
                        {
                            candidate = false;
                        }
                    }
                    if (!candidate)
                    {
                        try
                        {
                            StringBuilder title = new StringBuilder(256);
                            if (Native.GetWindowText(hwnd, title, 256) > 0)
                            {
                                candidate = title.ToString().IndexOf("DeepSeek Harness", StringComparison.OrdinalIgnoreCase) >= 0
                                    || title.ToString().IndexOf("DSH", StringComparison.OrdinalIgnoreCase) >= 0;
                            }
                        }
                        catch
                        {
                            candidate = false;
                        }
                    }
                    if (!candidate) return true;
                    Rect32 rect;
                    if (!Native.GetWindowRect(hwnd, out rect)) return true;
                    long width = rect.Right - rect.Left;
                    long height = rect.Bottom - rect.Top;
                    if (width < 200 || height < 120) return true;
                    if (width * height <= bestArea) return true;
                    bestArea = width * height;
                    best = hwnd;
                    return true;
                }, IntPtr.Zero);
            }
            catch
            {
            }
            return best;
        }

        /// <summary>Bring the DSH window to the front so the user can type at once.</summary>
        public static void ActivateDsh()
        {
            try
            {
                IntPtr hwnd = dshWindow;
                if (hwnd == IntPtr.Zero || !Native.IsWindow(hwnd)) hwnd = FindDshWindow();
                dshWindow = hwnd;
                if (hwnd == IntPtr.Zero)
                {
                    Writer.Line("{\"event\":\"focus\",\"ok\":false,\"hwnd\":0}");
                    return;
                }
                if (Native.IsIconic(hwnd)) Native.ShowWindow(hwnd, 9);
                bool ok = false;
                for (int attempt = 0; attempt < 4 && !ok; attempt++)
                {
                    Native.BringWindowToTop(hwnd);
                    Native.SetForegroundWindow(hwnd);
                    if (Native.GetForegroundWindow() == hwnd)
                    {
                        ok = true;
                        break;
                    }
                    Native.keybd_event(0x12, 0, 0, UIntPtr.Zero);
                    Native.SetForegroundWindow(hwnd);
                    Native.keybd_event(0x12, 0, 2, UIntPtr.Zero);
                    if (Native.GetForegroundWindow() == hwnd)
                    {
                        ok = true;
                        break;
                    }
                    ok = ForceForeground(hwnd) && Native.GetForegroundWindow() == hwnd;
                    if (!ok) System.Threading.Thread.Sleep(50);
                }
                Writer.Line("{\"event\":\"focus\",\"phase\":\"before\",\"ok\":" + (ok ? "true" : "false") + ",\"hwnd\":" + hwnd.ToInt64() + "}");
            }
            catch (Exception error)
            {
                Writer.Error(error.Message);
            }
        }

        /// <summary>Re-check the foreground once the overlay is gone and force it back if
        /// hiding the overlay returned focus to the window behind it.</summary>
        public static void ConfirmForeground()
        {
            try
            {
                IntPtr hwnd = dshWindow;
                if (hwnd == IntPtr.Zero || !Native.IsWindow(hwnd)) return;
                if (Native.GetForegroundWindow() == hwnd) return;
                bool ok = EnsureForeground(hwnd);
                Writer.Line("{\"event\":\"focus\",\"phase\":\"after\",\"ok\":" + (ok ? "true" : "false") + ",\"hwnd\":" + hwnd.ToInt64() + "}");
            }
            catch (Exception error)
            {
                Writer.Error(error.Message);
            }
        }

        private static bool EnsureForeground(IntPtr hwnd)
        {
            Native.ShowWindow(hwnd, 5);
            Native.BringWindowToTop(hwnd);
            Native.SetForegroundWindow(hwnd);
            if (Native.GetForegroundWindow() == hwnd) return true;
            Native.keybd_event(0x12, 0, 0, UIntPtr.Zero);
            Native.SetForegroundWindow(hwnd);
            Native.keybd_event(0x12, 0, 2, UIntPtr.Zero);
            if (Native.GetForegroundWindow() == hwnd) return true;
            return ForceForeground(hwnd) && Native.GetForegroundWindow() == hwnd;
        }

        private static bool ForceForeground(IntPtr hwnd)
        {
            IntPtr current = Native.GetForegroundWindow();
            uint otherPid;
            uint otherThread = Native.GetWindowThreadProcessId(current, out otherPid);
            uint ourThread = Native.GetCurrentThreadId();
            bool attached = false;
            try
            {
                if (otherThread != 0 && otherThread != ourThread) attached = Native.AttachThreadInput(ourThread, otherThread, true);
                Native.BringWindowToTop(hwnd);
                if (Native.SetForegroundWindow(hwnd)) return true;
                Native.ShowWindow(hwnd, 9);
                return Native.SetForegroundWindow(hwnd);
            }
            finally
            {
                if (attached) Native.AttachThreadInput(ourThread, otherThread, false);
            }
        }

        private static void ReportReady()
        {
            Writer.Line("{\"event\":\"ready\",\"ok\":" + (hotkeyOk ? "true" : "false") + ",\"hotkey\":\"" + Writer.Escape(currentSpec) + "\",\"error\":\"" + Writer.Escape(hotkeyError) + "\"}");
        }

        private static void ReadCommands()
        {
            try
            {
                string line;
                while ((line = Console.In.ReadLine()) != null)
                {
                    string text = line.Trim();
                    if (text.Length == 0) continue;
                    string lower = text.ToLowerInvariant();
                    if (lower == "quit")
                    {
                        TryBeginInvoke(delegate { Application.ExitThread(); });
                        return;
                    }
                    if (lower == "capture")
                    {
                        TryBeginInvoke(delegate { Trigger(); });
                        continue;
                    }
                    if (lower == "cancel")
                    {
                        TryBeginInvoke(delegate { overlay.Cancel(); });
                        continue;
                    }
                    if (lower.StartsWith("hotkey ", StringComparison.Ordinal))
                    {
                        string spec = text.Substring(7).Trim();
                        TryBeginInvoke(delegate { ApplyHotkey(spec); });
                        continue;
                    }
                    if (lower.StartsWith("theme ", StringComparison.Ordinal))
                    {
                        string theme = text.Substring(6).Trim();
                        TryBeginInvoke(delegate { overlay.SetThemePreference(theme); });
                        continue;
                    }
                    Writer.Error("unknown command: " + text);
                }
            }
            catch (Exception error)
            {
                Writer.Error(error.Message);
            }
            TryBeginInvoke(delegate { Application.ExitThread(); });
        }

        private static void TryBeginInvoke(MethodInvoker action)
        {
            try
            {
                if (overlay != null && overlay.IsHandleCreated) overlay.BeginInvoke(action);
            }
            catch
            {
            }
        }

        private static void Trigger()
        {
            if (capturing) return;
            capturing = true;
            try
            {
                Rectangle screen = SystemInformation.VirtualScreen;
                List<WindowTarget> targets = WindowTargets.Collect(screen);
                Bitmap bitmap = new Bitmap(screen.Width, screen.Height, PixelFormat.Format24bppRgb);
                using (Graphics graphics = Graphics.FromImage(bitmap))
                {
                    graphics.CopyFromScreen(screen.Left, screen.Top, 0, 0, screen.Size, CopyPixelOperation.SourceCopy);
                }
                overlay.Arm(bitmap, screen, targets);
            }
            catch (Exception error)
            {
                capturing = false;
                Writer.Error(error.Message);
            }
        }

        private static bool ApplyHotkey(string spec)
        {
            Unregister();
            currentSpec = spec;
            hotkeyError = "";
            uint mods = 0;
            uint key = 0;
            if (!ParseSpec(spec, out mods, out key, out hotkeyError))
            {
                hotkeyOk = false;
                Writer.Line("{\"event\":\"hotkey\",\"ok\":false,\"hotkey\":\"" + Writer.Escape(spec) + "\",\"error\":\"" + Writer.Escape(hotkeyError) + "\"}");
                return false;
            }
            hotkeyOk = Native.RegisterHotKey(hotkeyWindow.Handle, 1, mods | 0x4000, key);
            if (!hotkeyOk)
            {
                int code = Marshal.GetLastWin32Error();
                hotkeyError = code == 1409 ? "\u5feb\u6377\u952e\u5df2\u88ab\u5176\u4ed6\u7a0b\u5e8f\u5360\u7528" : ("RegisterHotKey failed: " + code);
            }
            Writer.Line("{\"event\":\"hotkey\",\"ok\":" + (hotkeyOk ? "true" : "false") + ",\"hotkey\":\"" + Writer.Escape(spec) + "\",\"error\":\"" + Writer.Escape(hotkeyError) + "\"}");
            return hotkeyOk;
        }

        private static void Unregister()
        {
            try
            {
                if (hotkeyWindow != null && hotkeyWindow.Handle != IntPtr.Zero)
                {
                    Native.UnregisterHotKey(hotkeyWindow.Handle, 1);
                }
            }
            catch
            {
            }
        }

        private static bool ParseSpec(string spec, out uint mods, out uint key, out string error)
        {
            mods = 0;
            key = 0;
            error = "";
            if (spec == null || spec.Trim().Length == 0)
            {
                error = "\u5feb\u6377\u952e\u4e3a\u7a7a";
                return false;
            }
            string[] parts = spec.Split('+');
            string last = parts[parts.Length - 1].Trim();
            for (int i = 0; i < parts.Length - 1; i++)
            {
                string token = parts[i].Trim().ToLowerInvariant();
                if (token == "alt") mods = mods | 0x0001;
                else if (token == "ctrl" || token == "control") mods = mods | 0x0002;
                else if (token == "shift") mods = mods | 0x0004;
                else if (token == "win") mods = mods | 0x0008;
                else
                {
                    error = "\u65e0\u6cd5\u8bc6\u522b\u4fee\u9970\u952e: " + token;
                    return false;
                }
            }
            if (mods == 0)
            {
                error = "\u9700\u8981\u81f3\u5c11\u4e00\u4e2a\u4fee\u9970\u952e";
                return false;
            }
            string upper = last.ToUpperInvariant();
            if (upper.Length == 1)
            {
                char c = upper[0];
                if (c >= 'A' && c <= 'Z') key = (uint)c;
                else if (c >= '0' && c <= '9') key = (uint)c;
            }
            else if (upper.Length >= 2 && upper.Length <= 3 && upper[0] == 'F')
            {
                int number;
                if (int.TryParse(upper.Substring(1), out number) && number >= 1 && number <= 24)
                {
                    key = (uint)(0x70 + number - 1);
                }
            }
            if (key == 0)
            {
                error = "\u65e0\u6cd5\u8bc6\u522b\u6309\u952e: " + last;
                return false;
            }
            return true;
        }
    }
}
