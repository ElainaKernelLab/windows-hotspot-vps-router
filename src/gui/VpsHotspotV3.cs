// ============================================================================
// VPS-Hotspot V3 图形界面（公开版 · 现代风格 UI）
// ============================================================================
// 编译：build.cmd（.NET Framework 4.8 csc + app.manifest + app.ico）
// 架构：本 EXE 只做界面与动作编排，实际工作全部交给
//       engine\vps-hotspot-engine.ps1（-Deploy/-Start/-Stop/-Status/-Check/-Uninstall）。
//       引擎与 V2 逐字节一致（V3 仅为 UI 迭代，功能保持不变）。
// 视觉：白底 + 初音色 #39C5BB 主题；侧栏状态卡 + 主区操作卡 + 底栏链接，
//       圆角卡片 / 扁平按钮全部自绘；高 DPI 按系统 DPI 手动缩放（System DPI Aware）。
// 安全：私钥只在设置窗口与本机 config.json / 运行时 mihomo.yaml 之间流转，
//       任何日志、状态文件、界面日志都不打印密钥。
// 语法：限制 C# 5（.NET Framework 4.8 自带 csc，无需 Visual Studio）。
// ============================================================================
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace VpsHotspotV3
{
    internal static class Program
    {
        public const string VersionText = "v3.0.0";
        public const string GitHubUrl = "https://github.com/ElainaKernelLab";

        public static readonly string Root = ResolveRoot();
        public static readonly string EnginePath = Path.Combine(Root, "engine", "vps-hotspot-engine.ps1");
        public static readonly string ConfigPath = Path.Combine(Root, "config.json");
        public static readonly string ResultPath = Path.Combine(Root, "state", "result.json");
        public static readonly string CheckPath = Path.Combine(Root, "state", "check-result.json");
        public static readonly string DeployPath = Path.Combine(Root, "state", "deploy-result.json");
        public static readonly string SessionPath = Path.Combine(Root, "state", "session.json");
        public static readonly string CorePath = Path.Combine(Root, "core", "mihomo.exe");
        public static readonly string ErrorLogPath = Path.Combine(Root, "logs", "engine-error.log");
        public static readonly string LogDir = Path.Combine(Root, "logs");

        private static string ResolveRoot()
        {
            return AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
        }

        // ---------- JSON 读取（并发安全） ----------
        public static Dictionary<string, object> LoadJson(string path)
        {
            if (!File.Exists(path))
            {
                return null;
            }
            string text = null;
            for (int i = 0; i < 3; i++)
            {
                try
                {
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var sr = new StreamReader(fs, Encoding.UTF8))
                    {
                        text = sr.ReadToEnd();
                    }
                    break;
                }
                catch (IOException)
                {
                    System.Threading.Thread.Sleep(300);
                }
            }
            if (text == null)
            {
                return null;
            }
            try
            {
                var serializer = new JavaScriptSerializer();
                return serializer.Deserialize<Dictionary<string, object>>(text);
            }
            catch
            {
                return null;
            }
        }

        public static string GetStr(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null)
            {
                return null;
            }
            return Convert.ToString(d[key]);
        }

        public static Dictionary<string, object> GetDict(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null)
            {
                return null;
            }
            return d[key] as Dictionary<string, object>;
        }

        public static long GetInt(Dictionary<string, object> d, string key, long fallback)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null)
            {
                return fallback;
            }
            try
            {
                return Convert.ToInt64(d[key]);
            }
            catch
            {
                return fallback;
            }
        }

        public static bool GetBool(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null)
            {
                return false;
            }
            try
            {
                return Convert.ToBoolean(d[key]);
            }
            catch
            {
                return false;
            }
        }

        public static bool ProcessAliveAndMatches(long pid, string exePath)
        {
            if (pid <= 0 || string.IsNullOrEmpty(exePath))
            {
                return false;
            }
            try
            {
                Process p = Process.GetProcessById((int)pid);
                string actual = p.MainModule.FileName;
                return string.Equals(actual, exePath, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        // ---------- 执行 PowerShell 引擎（防管道死锁版本） ----------
        public static int RunPowerShellAction(string action, out string output)
        {
            CleanStaleTempOutputs();
            string tempOut = Path.Combine(Path.GetTempPath(), "vps-hotspot-v3-gui-" + Guid.NewGuid().ToString("N") + ".out");
            string args = string.Format(
                "/c powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"{0}\" -AppRoot \"{1}\" {2} > \"{3}\" 2>&1",
                EnginePath, Root, action, tempOut);
            var psi = new ProcessStartInfo
            {
                FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            int exitCode;
            using (var p = new Process())
            {
                p.StartInfo = psi;
                p.Start();
                if (!p.WaitForExit(600000))
                {
                    try
                    {
                        var kpsi = new ProcessStartInfo("taskkill.exe", string.Format("/PID {0} /T /F", p.Id))
                        {
                            UseShellExecute = false,
                            CreateNoWindow = true
                        };
                        using (var k = Process.Start(kpsi)) { k.WaitForExit(10000); }
                    }
                    catch { }
                    output = "ERROR: 操作超时（10 分钟），已终止引擎进程。";
                    TryDeleteFile(tempOut);
                    return 1;
                }
                exitCode = p.ExitCode;
            }
            output = ReadOutputFile(tempOut);
            TryDeleteFile(tempOut);
            return exitCode;
        }

        private static void CleanStaleTempOutputs()
        {
            try
            {
                string dir = Path.GetTempPath();
                DateTime cutoff = DateTime.Now.AddHours(-24);
                foreach (string f in Directory.GetFiles(dir, "vps-hotspot-v3-gui-*.out"))
                {
                    if (File.GetLastWriteTime(f) < cutoff)
                    {
                        TryDeleteFile(f);
                    }
                }
            }
            catch { }
        }

        private static void TryDeleteFile(string path)
        {
            try { if (File.Exists(path)) { File.Delete(path); } } catch { }
        }

        private static string ReadOutputFile(string path)
        {
            if (!File.Exists(path))
            {
                return "";
            }
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length == 0)
            {
                return "";
            }
            string text;
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                text = Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
            }
            else if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            }
            else
            {
                text = Encoding.GetEncoding(936).GetString(bytes);
            }
            return text.Trim();
        }

        // ---------- 入口 ----------
        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            if (args != null && args.Length > 0)
            {
                string first = args[0].Trim().ToLowerInvariant();
                if (first == "--status" || first == "-status" || first == "--check" || first == "-check" ||
                    first == "--deploy" || first == "-deploy" || first == "--start" || first == "-start" ||
                    first == "--stop" || first == "-stop" || first == "--uninstall" || first == "-uninstall")
                {
                    return RunCli(first);
                }
            }

            Application.Run(new MainForm());
            return 0;
        }

        private static int RunCli(string mode)
        {
            string action = "";
            if (mode == "--status" || mode == "-status") { action = "-Status"; }
            else if (mode == "--check" || mode == "-check") { action = "-Check"; }
            else if (mode == "--deploy" || mode == "-deploy") { action = "-Deploy"; }
            else if (mode == "--start" || mode == "-start") { action = "-Start"; }
            else if (mode == "--stop" || mode == "-stop") { action = "-Stop"; }
            else if (mode == "--uninstall" || mode == "-uninstall") { action = "-Uninstall"; }

            string output;
            int code = RunPowerShellAction(action, out output);
            try
            {
                Directory.CreateDirectory(Path.Combine(Root, "state"));
                File.WriteAllText(Path.Combine(Root, "state", "cli-output.txt"), output, new UTF8Encoding(false));
            }
            catch { }
            Console.WriteLine(output);
            return code;
        }
    }

    // ============================================================================
    // 主题：白底 + 初音色 #39C5BB
    // ============================================================================
    internal static class Theme
    {
        public static readonly Color Accent = Color.FromArgb(57, 197, 187);      // #39C5BB
        public static readonly Color AccentDeep = Color.FromArgb(15, 118, 110);   // 可读性深化（按钮/链接文字）
        public static readonly Color AccentHover = Color.FromArgb(18, 137, 127);
        public static readonly Color AccentSoft = Color.FromArgb(230, 247, 245);  // 主题浅底
        public static readonly Color AccentSoftHover = Color.FromArgb(214, 240, 237);
        public static readonly Color Ink = Color.FromArgb(31, 41, 55);
        public static readonly Color InkSoft = Color.FromArgb(107, 114, 128);
        public static readonly Color InkFaint = Color.FromArgb(156, 163, 175);
        public static readonly Color Line = Color.FromArgb(227, 232, 232);
        public static readonly Color PageBg = Color.FromArgb(247, 249, 249);
        public static readonly Color HoverBg = Color.FromArgb(242, 246, 246);
        public static readonly Color Ok = Color.FromArgb(22, 163, 74);
        public static readonly Color Warn = Color.FromArgb(180, 83, 9);
        public static readonly Color Bad = Color.FromArgb(180, 35, 24);
        public static readonly Color BadSoft = Color.FromArgb(253, 240, 239);
        public static readonly Color DisabledBg = Color.FromArgb(243, 244, 246);
        public static readonly Color LogBg = Color.FromArgb(251, 252, 252);

        public static Font Ui(float size, FontStyle style)
        {
            return new Font("Microsoft YaHei UI", size, style, GraphicsUnit.Point);
        }

        public static Font GlyphFont(float size)
        {
            return new Font("Segoe MDL2 Assets", size, FontStyle.Regular, GraphicsUnit.Point);
        }

        public static Font Mono(float size)
        {
            return new Font("Consolas", size, FontStyle.Regular, GraphicsUnit.Point);
        }

        public static GraphicsPath Round(Rectangle r, int radius)
        {
            var path = new GraphicsPath();
            int d = radius * 2;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    // ============================================================================
    // DPI 取值：系统 DPI 单一基准（进程为 System DPI Aware，见 app.manifest）
    // 实测教训：PMv2 + WinForms 4.8 下 GDI 字体渲染跟随线程/系统 DPI，
    // 而 GetDpiForWindow 按窗口所在屏返回（混合 DPI 多屏时两者不一致 → 文字裁切）。
    // 系统 DPI 与渲染 DPI 恒等，故布局统一用它；Control.DeviceDpi 缓存亦不可信。
    // ============================================================================
    internal static class DpiUtil
    {
        [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(IntPtr hdc, int nIndex);

        public static int Of(Control c)
        {
            try
            {
                uint s = GetDpiForSystem();
                if (s >= 96) { return (int)s; }
            }
            catch { }
            IntPtr dc = GetDC(IntPtr.Zero);
            if (dc != IntPtr.Zero)
            {
                int d = GetDeviceCaps(dc, 88); // LOGPIXELSX
                ReleaseDC(IntPtr.Zero, dc);
                if (d >= 96) { return d; }
            }
            return 96;
        }
    }

    // ============================================================================
    // 窗体基类：逻辑尺寸 × 真实 DPI；OnLoad/OnResize/OnDpiChanged 统一重排
    // ============================================================================
    public class DpiForm : Form
    {
        private Size logicalClient = new Size(1080, 820);
        private Size logicalMinimum = new Size(980, 760);
        private bool dpiBusy;
        private bool started;

        protected DpiForm()
        {
            AutoScaleMode = AutoScaleMode.None;
        }

        protected int Dpi
        {
            get { return DpiUtil.Of(this); }
        }

        protected int S(int v)
        {
            return (int)Math.Round(v * (Dpi / 96f));
        }

        protected void SetLogicalSizes(Size client, Size minimum)
        {
            logicalClient = client;
            logicalMinimum = minimum;
            ApplyLogicalSizes();
        }

        private void ApplyLogicalSizes()
        {
            dpiBusy = true;
            float s = Dpi / 96f;
            MinimumSize = new Size((int)Math.Round(logicalMinimum.Width * s), (int)Math.Round(logicalMinimum.Height * s));
            ClientSize = new Size((int)Math.Round(logicalClient.Width * s), (int)Math.Round(logicalClient.Height * s));
            dpiBusy = false;
        }

        protected virtual void Relayout() { }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            started = true;
            ApplyLogicalSizes();
            Relayout();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ApplyLogicalSizes();
            Relayout();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (dpiBusy || !started) { return; }
            float s = Dpi / 96f;
            logicalClient = new Size((int)Math.Round(ClientSize.Width / s), (int)Math.Round(ClientSize.Height / s));
            Relayout();
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            dpiBusy = true;
            base.OnDpiChanged(e);
            ApplyLogicalSizes();
            dpiBusy = false;
            if (started) { Relayout(); }
        }
    }

    // ============================================================================
    // 自绘控件
    // ============================================================================
    public class FlatButton : Button
    {
        public enum ButtonKind { Primary, Outline, Soft, Danger }

        private ButtonKind kind = ButtonKind.Outline;
        private bool hover;
        private bool pressed;
        private readonly Font glyphFont = Theme.GlyphFont(10F);

        public string Glyph = "";

        public ButtonKind Kind
        {
            get { return kind; }
            set { kind = value; Invalidate(); }
        }

        public FlatButton()
        {
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            FlatAppearance.MouseDownBackColor = Color.Transparent;
            FlatAppearance.MouseOverBackColor = Color.Transparent;
            BackColor = Color.White;
            ForeColor = Theme.Ink;
            Font = Theme.Ui(9F, FontStyle.Regular);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { pressed = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            Color fill, border, textColor;
            if (!Enabled)
            {
                fill = Theme.DisabledBg; border = Theme.Line; textColor = Theme.InkFaint;
            }
            else if (kind == ButtonKind.Primary)
            {
                fill = pressed ? Theme.AccentDeep : (hover ? Theme.AccentHover : Theme.AccentDeep);
                border = fill; textColor = Color.White;
            }
            else if (kind == ButtonKind.Soft)
            {
                fill = hover ? Theme.AccentSoftHover : Theme.AccentSoft;
                border = fill; textColor = Theme.AccentDeep;
            }
            else if (kind == ButtonKind.Danger)
            {
                fill = hover ? Theme.BadSoft : Color.White;
                border = Theme.Bad; textColor = Theme.Bad;
            }
            else
            {
                fill = hover ? Theme.AccentSoft : Color.White;
                border = hover ? Theme.Accent : Theme.Line; textColor = Theme.Ink;
            }

            Color parentBg = Parent != null ? Parent.BackColor : Color.White;
            using (var b = new SolidBrush(parentBg)) { g.FillRectangle(b, ClientRectangle); }

            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            int radius = Math.Max(4, Height / 5);
            using (GraphicsPath path = Theme.Round(r, radius))
            {
                using (var b = new SolidBrush(fill)) { g.FillPath(b, path); }
                if (border.ToArgb() != fill.ToArgb())
                {
                    using (var pen = new Pen(border, 1)) { g.DrawPath(pen, path); }
                }
            }

            Size textSize = TextRenderer.MeasureText(g, Text, Font);
            Size glyphSize = Size.Empty;
            if (!string.IsNullOrEmpty(Glyph))
            {
                glyphSize = TextRenderer.MeasureText(g, Glyph, glyphFont);
            }
            int gap = string.IsNullOrEmpty(Glyph) ? 0 : (int)Math.Round(6 * (DpiUtil.Of(this) / 96f));
            int total = glyphSize.Width + gap + textSize.Width;
            int x = Math.Max((int)Math.Round(4 * (DpiUtil.Of(this) / 96f)), (Width - total) / 2);
            var flags = TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;
            if (!string.IsNullOrEmpty(Glyph))
            {
                TextRenderer.DrawText(g, Glyph, glyphFont, new Rectangle(x, 0, glyphSize.Width + 2, Height), textColor, flags);
                x += glyphSize.Width + gap;
            }
            TextRenderer.DrawText(g, Text, Font, new Rectangle(x, 0, Width - x - 4, Height), textColor, flags);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { glyphFont.Dispose(); }
            base.Dispose(disposing);
        }
    }

    public class CardPanel : Panel
    {
        public CardPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            // 子 Label 继承 ambient 背景：必须白色（圆角外侧在 OnPaint 里用父容器背景补）
            BackColor = Color.White;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color parentBg = Parent != null ? Parent.BackColor : Theme.PageBg;
            using (var b = new SolidBrush(parentBg)) { g.FillRectangle(b, ClientRectangle); }
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            int radius = Math.Max(6, (int)(10 * (DpiUtil.Of(this) / 96f)));
            using (GraphicsPath path = Theme.Round(r, radius))
            {
                using (var b = new SolidBrush(Color.White)) { g.FillPath(b, path); }
                using (var pen = new Pen(Theme.Line, 1)) { g.DrawPath(pen, path); }
            }
        }
    }

    public class GlyphBox : Control
    {
        private readonly string glyph;
        private readonly Font glyphFont = Theme.GlyphFont(15F);
        public bool DangerTone;

        public GlyphBox(string glyph)
        {
            this.glyph = glyph;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            Color parentBg = Parent != null ? Parent.BackColor : Color.White;
            using (var b = new SolidBrush(parentBg)) { g.FillRectangle(b, ClientRectangle); }
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            int radius = Math.Max(6, (int)(10 * (DpiUtil.Of(this) / 96f)));
            Color soft = DangerTone ? Theme.BadSoft : Theme.AccentSoft;
            Color deep = DangerTone ? Theme.Bad : Theme.AccentDeep;
            using (GraphicsPath path = Theme.Round(r, radius))
            using (var b = new SolidBrush(soft)) { g.FillPath(b, path); }
            var flags = TextFormatFlags.NoPrefix | TextFormatFlags.HorizontalCenter |
                        TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;
            TextRenderer.DrawText(g, glyph, glyphFont, ClientRectangle, deep, flags);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { glyphFont.Dispose(); }
            base.Dispose(disposing);
        }
    }

    public class ActionCard : CardPanel
    {
        private readonly GlyphBox glyphBox;
        private readonly Label lblTitle;
        private readonly Label lblDesc;
        private readonly List<FlatButton> actions = new List<FlatButton>();

        public bool Compact;
        public bool RightActions;

        public ActionCard(string glyph, string title, string desc)
        {
            glyphBox = new GlyphBox(glyph);
            lblTitle = new Label
            {
                AutoSize = false,
                Font = Theme.Ui(11F, FontStyle.Bold),
                ForeColor = Theme.Ink,
                Text = title
            };
            lblDesc = new Label
            {
                AutoSize = false,
                Font = Theme.Ui(9F, FontStyle.Regular),
                ForeColor = Theme.InkSoft,
                Text = desc
            };
            Controls.Add(glyphBox);
            Controls.Add(lblTitle);
            Controls.Add(lblDesc);
        }

        public void SetDangerTone()
        {
            glyphBox.DangerTone = true;
            glyphBox.Invalidate();
        }

        public void AddAction(FlatButton button)
        {
            actions.Add(button);
            Controls.Add(button);
        }

        private int S(int v)
        {
            return (int)Math.Round(v * (DpiUtil.Of(this) / 96f));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            int pad = S(16);
            int icon = S(40);
            glyphBox.Bounds = new Rectangle(pad, pad, icon, icon);
            int tx = pad + icon + S(12);
            lblTitle.Bounds = new Rectangle(tx, pad - S(2), Width - tx - pad, S(22));
            int descH = Compact ? S(20) : S(40);
            int descRight = RightActions ? S(150) : 0;
            lblDesc.Bounds = new Rectangle(tx, pad + S(22), Width - tx - pad - descRight, descH);

            int bh = S(34);
            int by = Compact ? (Height - bh) / 2 : Height - pad - bh;
            var widths = new List<int>();
            int total = 0;
            foreach (FlatButton b in actions)
            {
                int w = S(28) + TextRenderer.MeasureText(b.Text, b.Font).Width;
                widths.Add(w);
                total += w + S(10);
            }
            if (actions.Count > 0) { total -= S(10); }
            int x = RightActions ? Width - pad - total : pad;
            for (int i = 0; i < actions.Count; i++)
            {
                actions[i].Bounds = new Rectangle(x, by, widths[i], bh);
                x += widths[i] + S(10);
            }
        }
    }

    public class InfoRow : Control
    {
        private readonly Font labelFont = Theme.Ui(9F, FontStyle.Regular);
        private readonly Font valueFont = Theme.Ui(9F, FontStyle.Regular);
        private readonly Font monoFont = Theme.Mono(9F);

        public string LabelText = "";
        public string ValueText = "—";
        public Color ValueColor = Theme.Ink;
        public bool Mono;

        public InfoRow()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            Color parentBg = Parent != null ? Parent.BackColor : Color.White;
            using (var b = new SolidBrush(parentBg)) { g.FillRectangle(b, ClientRectangle); }
            var leftFlags = TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter |
                            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            int split = Width * 2 / 5;
            TextRenderer.DrawText(g, LabelText, labelFont, new Rectangle(0, 0, split, Height), Theme.InkSoft, leftFlags);
            Font vf = Mono ? monoFont : valueFont;
            var rightFlags = TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter |
                             TextFormatFlags.SingleLine | TextFormatFlags.Right | TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(g, ValueText, vf, new Rectangle(split, 0, Width - split, Height), ValueColor, rightFlags);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { labelFont.Dispose(); valueFont.Dispose(); monoFont.Dispose(); }
            base.Dispose(disposing);
        }
    }

    public class InfoCard : CardPanel
    {
        private readonly Label lblTitle;
        private readonly List<InfoRow> rows = new List<InfoRow>();

        public InfoCard(string title)
        {
            lblTitle = new Label
            {
                AutoSize = false,
                Font = Theme.Ui(10F, FontStyle.Bold),
                ForeColor = Theme.Ink,
                Text = title
            };
            Controls.Add(lblTitle);
        }

        public InfoRow AddRow(string label, bool mono)
        {
            var row = new InfoRow { LabelText = label, Mono = mono };
            rows.Add(row);
            Controls.Add(row);
            return row;
        }

        public int PreferredHeight()
        {
            float s = DpiUtil.Of(this) / 96f;
            return (int)Math.Round((40 + rows.Count * 26 + 12) * s);
        }

        private int S(int v)
        {
            return (int)Math.Round(v * (DpiUtil.Of(this) / 96f));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            int pad = S(16);
            lblTitle.Bounds = new Rectangle(pad, S(12), Width - pad * 2, S(20));
            int y = S(40);
            foreach (InfoRow row in rows)
            {
                row.Bounds = new Rectangle(pad, y, Width - pad * 2, S(26));
                y += S(26);
            }
        }
    }

    public class NavItem : Control
    {
        private readonly string glyph;
        private readonly string text;
        private readonly Font glyphFont = Theme.GlyphFont(11F);
        private readonly Font textFont = Theme.Ui(9.5F, FontStyle.Regular);
        private readonly Font textFontActive = Theme.Ui(9.5F, FontStyle.Bold);
        private bool hover;

        public bool Active;

        public NavItem(string glyph, string text)
        {
            this.glyph = glyph;
            this.text = text;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        private int S(int v)
        {
            return (int)Math.Round(v * (DpiUtil.Of(this) / 96f));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            Color parentBg = Parent != null ? Parent.BackColor : Color.White;
            using (var b = new SolidBrush(parentBg)) { g.FillRectangle(b, ClientRectangle); }
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            int radius = Math.Max(6, S(8));
            if (Active)
            {
                using (GraphicsPath path = Theme.Round(r, radius))
                using (var b = new SolidBrush(Theme.AccentSoft)) { g.FillPath(b, path); }
                using (var b = new SolidBrush(Theme.Accent))
                {
                    g.FillRectangle(b, 0, S(8), S(3), Height - S(16));
                }
            }
            else if (hover)
            {
                using (GraphicsPath path = Theme.Round(r, radius))
                using (var b = new SolidBrush(Theme.HoverBg)) { g.FillPath(b, path); }
            }
            Color fg = Active ? Theme.AccentDeep : Theme.Ink;
            Color glyphColor = Active ? Theme.AccentDeep : Theme.InkSoft;
            var flags = TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;
            TextRenderer.DrawText(g, glyph, glyphFont, new Rectangle(S(14), 0, S(24), Height), glyphColor, flags);
            TextRenderer.DrawText(g, text, Active ? textFontActive : textFont,
                new Rectangle(S(44), 0, Width - S(52), Height), fg, flags);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                glyphFont.Dispose(); textFont.Dispose(); textFontActive.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    public class StatusLine : Control
    {
        private readonly Font textFont = Theme.Ui(9F, FontStyle.Regular);
        public Color DotColor = Theme.InkFaint;
        public string StatusText = "—";

        public StatusLine()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            Color parentBg = Parent != null ? Parent.BackColor : Color.White;
            using (var b = new SolidBrush(parentBg)) { g.FillRectangle(b, ClientRectangle); }
            float s = DpiUtil.Of(this) / 96f;
            int d = (int)Math.Round(8 * s);
            int y = (Height - d) / 2;
            using (var b = new SolidBrush(DotColor)) { g.FillEllipse(b, 0, y, d, d); }
            var flags = TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(g, StatusText, textFont,
                new Rectangle(d + (int)Math.Round(8 * s), 0, Width - d - (int)Math.Round(8 * s), Height),
                Theme.InkSoft, flags);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { textFont.Dispose(); }
            base.Dispose(disposing);
        }
    }

    public class SidePanel : Panel
    {
        public SidePanel()
        {
            BackColor = Color.White;
            AutoScroll = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(Theme.Line, 1))
            {
                e.Graphics.DrawLine(pen, Width - 1, 0, Width - 1, Height);
            }
        }
    }

    public class BottomPanel : Panel
    {
        public BottomPanel()
        {
            BackColor = Color.White;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(Theme.Line, 1))
            {
                e.Graphics.DrawLine(pen, 0, 0, Width, 0);
            }
        }
    }

    // ============================================================================
    // 主窗口（现代风格：侧栏 + 操作卡 + 日志 + 底栏链接）
    // ============================================================================
    public class MainForm : DpiForm
    {
        private readonly SidePanel sidebar;
        private readonly Panel main;
        private readonly BottomPanel bottom;

        private readonly PictureBox picIcon;
        private readonly Label lblAppName;
        private readonly Label lblVerPill;
        private readonly StatusLine statusLine;
        private readonly NavItem navPanel;
        private readonly NavItem navSettings;
        private readonly NavItem navKeys;
        private readonly InfoCard cardSessionInfo;
        private readonly InfoCard cardEnvInfo;
        private readonly InfoRow rowSession;
        private readonly InfoRow rowCore;
        private readonly InfoRow rowHotspot;
        private readonly InfoRow rowIcs;
        private readonly InfoRow rowEgress;
        private readonly InfoRow rowDirect;
        private readonly InfoRow rowExpected;
        private readonly InfoRow rowCoreFile;
        private readonly InfoRow rowConfig;
        private readonly InfoRow rowCoreVersion;
        private readonly InfoRow rowChecked;

        private readonly Label lblPageTitle;
        private readonly Label lblWorking;
        private readonly Label lblSecActions;
        private readonly Label lblSecMaint;
        private readonly Label lblSecLog;
        private readonly CheckBox chkAuto;
        private readonly FlatButton btnRefresh;
        private readonly ActionCard cardDeploy;
        private readonly ActionCard cardSession;
        private readonly ActionCard cardSettings;
        private readonly ActionCard cardCheck;
        private readonly ActionCard cardUninstall;
        private readonly CardPanel cardLog;
        private readonly TextBox txtLog;
        private readonly FlatButton btnDeploy;
        private readonly FlatButton btnStart;
        private readonly FlatButton btnStop;
        private readonly FlatButton btnSettings;
        private readonly FlatButton btnCheck;
        private readonly FlatButton btnUninstall;

        private readonly Label glyphGithub;
        private readonly LinkLabel linkGithub;
        private readonly LinkLabel linkOpenDir;
        private readonly LinkLabel linkOpenLogs;
        private readonly Label lblVersion;

        private readonly Timer timer;
        private bool busy;

        public MainForm()
        {
            Text = "VPS 热点开关 V3";
            Font = Theme.Ui(9F, FontStyle.Regular);
            BackColor = Theme.PageBg;
            SetLogicalSizes(new Size(1080, 820), new Size(980, 760));
            StartPosition = FormStartPosition.CenterScreen;

            sidebar = new SidePanel();
            main = new Panel { BackColor = Theme.PageBg, AutoScroll = true };
            bottom = new BottomPanel();
            Controls.Add(main);
            Controls.Add(sidebar);
            Controls.Add(bottom);

            // ---- 侧栏：标识 ----
            picIcon = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.White };
            try
            {
                Icon ic = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (ic != null) { picIcon.Image = ic.ToBitmap(); }
            }
            catch { }
            lblAppName = new Label
            {
                AutoSize = false,
                Text = "VPS 热点开关",
                Font = Theme.Ui(14F, FontStyle.Bold),
                ForeColor = Theme.Ink
            };
            lblVerPill = new Label
            {
                AutoSize = false,
                Text = "V3",
                TextAlign = ContentAlignment.MiddleCenter,
                Font = Theme.Ui(9F, FontStyle.Bold),
                ForeColor = Theme.AccentDeep,
                BackColor = Theme.AccentSoft
            };
            statusLine = new StatusLine { StatusText = "正在读取状态…" };
            sidebar.Controls.Add(picIcon);
            sidebar.Controls.Add(lblAppName);
            sidebar.Controls.Add(lblVerPill);
            sidebar.Controls.Add(statusLine);

            // ---- 侧栏：导航 ----
            navPanel = new NavItem("\uE80F", "控制面板") { Active = true };
            navSettings = new NavItem("\uE713", "设置");
            navKeys = new NavItem("\uE72E", "密钥工具");
            navPanel.Click += delegate { main.AutoScrollPosition = new Point(0, 0); };
            navSettings.Click += delegate { OpenSettings(0); };
            navKeys.Click += delegate { OpenSettings(2); };
            sidebar.Controls.Add(navPanel);
            sidebar.Controls.Add(navSettings);
            sidebar.Controls.Add(navKeys);

            // ---- 侧栏：状态卡 ----
            cardSessionInfo = new InfoCard("会话状态");
            rowSession = cardSessionInfo.AddRow("会话", false);
            rowCore = cardSessionInfo.AddRow("核心进程", false);
            rowHotspot = cardSessionInfo.AddRow("移动热点", false);
            rowIcs = cardSessionInfo.AddRow("ICS 共享", false);
            rowEgress = cardSessionInfo.AddRow("手机出口", true);
            rowDirect = cardSessionInfo.AddRow("电脑直连", true);
            rowExpected = cardSessionInfo.AddRow("期望出口", true);
            cardEnvInfo = new InfoCard("运行环境");
            rowCoreFile = cardEnvInfo.AddRow("核心程序", false);
            rowConfig = cardEnvInfo.AddRow("配置", false);
            rowCoreVersion = cardEnvInfo.AddRow("核心版本", true);
            rowChecked = cardEnvInfo.AddRow("最近检查", false);
            sidebar.Controls.Add(cardSessionInfo);
            sidebar.Controls.Add(cardEnvInfo);

            // ---- 主区：标题与工具 ----
            lblPageTitle = new Label
            {
                AutoSize = false,
                Text = "控制面板",
                Font = Theme.Ui(16F, FontStyle.Bold),
                ForeColor = Theme.Ink
            };
            lblWorking = new Label
            {
                AutoSize = false,
                Text = "会话期间电脑流量也走 VPS；隧道断 = 断网（fail-close），绝不回退本地宽带",
                Font = Theme.Ui(9F, FontStyle.Regular),
                ForeColor = Theme.InkFaint
            };
            chkAuto = new CheckBox
            {
                Text = "自动刷新",
                AutoSize = true,
                Checked = true,
                ForeColor = Theme.InkSoft,
                BackColor = Theme.PageBg
            };
            chkAuto.CheckedChanged += delegate { timer.Enabled = chkAuto.Checked; };
            btnRefresh = new FlatButton { Text = "刷新", Glyph = "\uE72C", Kind = FlatButton.ButtonKind.Outline };
            btnRefresh.Click += OnRefreshClick;
            main.Controls.Add(lblPageTitle);
            main.Controls.Add(lblWorking);
            main.Controls.Add(chkAuto);
            main.Controls.Add(btnRefresh);

            // ---- 主区：操作卡 ----
            lblSecActions = SectionLabel("部署与会话");
            lblSecMaint = SectionLabel("维护");
            lblSecLog = SectionLabel("运行日志");
            main.Controls.Add(lblSecActions);
            main.Controls.Add(lblSecMaint);
            main.Controls.Add(lblSecLog);

            cardDeploy = new ActionCard("\uE896", "一键部署",
                "下载 mihomo 核心并校验运行环境；网络慢时支持断点续传，可重复点击继续。");
            btnDeploy = new FlatButton { Text = "部署", Kind = FlatButton.ButtonKind.Primary };
            btnDeploy.Click += OnDeployClick;
            cardDeploy.AddAction(btnDeploy);

            cardSession = new ActionCard("\uE7E8", "热点会话",
                "开启后手机与电脑流量均经 VPS 出口；隧道断开即断网（fail-close）。");
            btnStart = new FlatButton { Text = "开启", Kind = FlatButton.ButtonKind.Primary };
            btnStart.Click += OnStartClick;
            btnStop = new FlatButton { Text = "关闭", Kind = FlatButton.ButtonKind.Danger };
            btnStop.Click += OnStopClick;
            cardSession.AddAction(btnStart);
            cardSession.AddAction(btnStop);

            cardSettings = new ActionCard("\uE713", "设置",
                "热点名称与密码、服务器与密钥、期望出口；高级参数与镜像列表。");
            btnSettings = new FlatButton { Text = "打开设置", Kind = FlatButton.ButtonKind.Outline };
            btnSettings.Click += delegate { OpenSettings(0); };
            cardSettings.AddAction(btnSettings);

            cardCheck = new ActionCard("\uE946", "排障检查",
                "无需管理员权限的分项自检（管理员/配置/核心/WiFi/端口/会话）。");
            btnCheck = new FlatButton { Text = "运行检查", Kind = FlatButton.ButtonKind.Outline };
            btnCheck.Click += OnCheckClick;
            cardCheck.AddAction(btnCheck);

            cardUninstall = new ActionCard("\uE74D", "卸载与清理",
                "停止会话并移除防火墙规则、端点路由等系统改动；可选删除配置与核心。")
            { Compact = true, RightActions = true };
            cardUninstall.SetDangerTone();
            btnUninstall = new FlatButton { Text = "卸载…", Kind = FlatButton.ButtonKind.Danger };
            btnUninstall.Click += OnUninstallClick;
            cardUninstall.AddAction(btnUninstall);

            main.Controls.Add(cardDeploy);
            main.Controls.Add(cardSession);
            main.Controls.Add(cardSettings);
            main.Controls.Add(cardCheck);
            main.Controls.Add(cardUninstall);

            // ---- 主区：日志卡 ----
            cardLog = new CardPanel();
            txtLog = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.None,
                BackColor = Theme.LogBg,
                ForeColor = Theme.Ink,
                Font = Theme.Mono(9F)
            };
            cardLog.Controls.Add(txtLog);
            main.Controls.Add(cardLog);

            // ---- 底栏：链接 ----
            glyphGithub = new Label
            {
                AutoSize = false,
                Text = "\uE71B",
                Font = Theme.GlyphFont(10F),
                ForeColor = Theme.AccentDeep,
                TextAlign = ContentAlignment.MiddleCenter,
                BackColor = Color.White
            };
            linkGithub = MakeLink("GitHub · ElainaKernelLab");
            linkGithub.Click += delegate { OpenUrl(Program.GitHubUrl); };
            linkOpenDir = MakeLink("打开程序目录");
            linkOpenDir.Click += delegate { OpenDir(Program.Root); };
            linkOpenLogs = MakeLink("打开日志目录");
            linkOpenLogs.Click += delegate { OpenDir(Program.LogDir); };
            lblVersion = new Label
            {
                AutoSize = false,
                Text = Program.VersionText + " · 数据保存在本目录",
                Font = Theme.Ui(9F, FontStyle.Regular),
                ForeColor = Theme.InkFaint,
                TextAlign = ContentAlignment.MiddleRight,
                BackColor = Color.White
            };
            bottom.Controls.Add(glyphGithub);
            bottom.Controls.Add(linkGithub);
            bottom.Controls.Add(linkOpenDir);
            bottom.Controls.Add(linkOpenLogs);
            bottom.Controls.Add(lblVersion);

            // ---- 定时器（只读刷新，绝不自动开启/关闭） ----
            timer = new Timer { Interval = 1500 };
            timer.Tick += delegate { RefreshStatus(); };
            timer.Start();

            RefreshStatus();
        }

        private static Label SectionLabel(string text)
        {
            return new Label
            {
                AutoSize = false,
                Text = text,
                Font = Theme.Ui(9.5F, FontStyle.Bold),
                ForeColor = Theme.InkSoft
            };
        }

        private static LinkLabel MakeLink(string text)
        {
            return new LinkLabel
            {
                AutoSize = false,
                Text = text,
                Font = Theme.Ui(9F, FontStyle.Regular),
                LinkColor = Theme.AccentDeep,
                ActiveLinkColor = Theme.Accent,
                VisitedLinkColor = Theme.AccentDeep,
                LinkBehavior = LinkBehavior.HoverUnderline,
                BackColor = Color.White
            };
        }

        protected override void Relayout()
        {
            LayoutUi();
        }

        // ---------- 布局（逻辑坐标 × DPI 缩放） ----------
        private void LayoutUi()
        {
            int cw = ClientSize.Width;
            int ch = ClientSize.Height;
            int bh = S(44);
            int sw = S(300);

            bottom.Bounds = new Rectangle(0, ch - bh, cw, bh);
            sidebar.Bounds = new Rectangle(0, 0, sw, ch - bh);
            main.Bounds = new Rectangle(sw, 0, cw - sw, ch - bh);

            // 侧栏
            picIcon.Bounds = new Rectangle(S(20), S(20), S(40), S(40));
            lblAppName.Bounds = new Rectangle(S(72), S(18), sw - S(72) - S(64), S(26));
            lblVerPill.Bounds = new Rectangle(sw - S(20) - S(34), S(22), S(34), S(20));
            statusLine.Bounds = new Rectangle(S(20), S(70), sw - S(40), S(22));
            int ny = S(104);
            navPanel.Bounds = new Rectangle(S(12), ny, sw - S(24), S(40)); ny += S(44);
            navSettings.Bounds = new Rectangle(S(12), ny, sw - S(24), S(40)); ny += S(44);
            navKeys.Bounds = new Rectangle(S(12), ny, sw - S(24), S(40)); ny += S(44);
            cardSessionInfo.Bounds = new Rectangle(S(16), ny + S(8), sw - S(32), cardSessionInfo.PreferredHeight());
            int ey = cardSessionInfo.Bottom + S(16);
            cardEnvInfo.Bounds = new Rectangle(S(16), ey, sw - S(32), cardEnvInfo.PreferredHeight());
            sidebar.AutoScrollMinSize = new Size(0, cardEnvInfo.Bottom + S(20));

            // 主区
            int mw = main.Width;
            int pad = S(24);
            lblPageTitle.Bounds = new Rectangle(pad, S(18), S(220), S(30));
            btnRefresh.Bounds = new Rectangle(mw - pad - S(88), S(18), S(88), S(34));
            chkAuto.Location = new Point(mw - pad - S(88) - S(110), S(25));
            lblWorking.Bounds = new Rectangle(pad, S(56), mw - pad * 2, S(22));
            lblSecActions.Bounds = new Rectangle(pad, S(90), mw - pad * 2, S(20));
            int cardW = (mw - pad * 2 - S(16)) / 2;
            int cardH = S(132);
            int row1Y = S(114);
            int row2Y = row1Y + cardH + S(16);
            cardDeploy.Bounds = new Rectangle(pad, row1Y, cardW, cardH);
            cardSession.Bounds = new Rectangle(pad + cardW + S(16), row1Y, cardW, cardH);
            cardSettings.Bounds = new Rectangle(pad, row2Y, cardW, cardH);
            cardCheck.Bounds = new Rectangle(pad + cardW + S(16), row2Y, cardW, cardH);
            int maintY = row2Y + cardH + S(20);
            lblSecMaint.Bounds = new Rectangle(pad, maintY, mw - pad * 2, S(20));
            cardUninstall.Bounds = new Rectangle(pad, maintY + S(24), mw - pad * 2, S(80));
            int logSecY = maintY + S(24) + S(80) + S(20);
            lblSecLog.Bounds = new Rectangle(pad, logSecY, mw - pad * 2, S(20));
            int logY = logSecY + S(24);
            int logH = Math.Max(S(140), main.Height - logY - S(16));
            cardLog.Bounds = new Rectangle(pad, logY, mw - pad * 2, logH);
            cardLog.Padding = new Padding(S(12));
            main.AutoScrollMinSize = new Size(0, cardLog.Bottom + S(16));

            // 底栏
            int x = S(20);
            int ty = (bh - S(18)) / 2;
            glyphGithub.Bounds = new Rectangle(x, ty, S(16), S(18)); x += S(22);
            linkGithub.Bounds = new Rectangle(x, ty, S(180), S(18)); x += S(180) + S(20);
            linkOpenDir.Bounds = new Rectangle(x, ty, S(100), S(18)); x += S(100) + S(20);
            linkOpenLogs.Bounds = new Rectangle(x, ty, S(100), S(18));
            lblVersion.Bounds = new Rectangle(cw - S(250), ty, S(230), S(18));
        }

        private static void OpenDir(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) { Directory.CreateDirectory(dir); }
                Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch { }
        }

        private static void OpenUrl(string url)
        {
            try
            {
                var psi = new ProcessStartInfo { FileName = url, UseShellExecute = true };
                Process.Start(psi);
            }
            catch { }
        }

        private void OpenSettings(int tabIndex)
        {
            if (busy) { return; }
            using (var form = new SettingsForm(tabIndex))
            {
                form.ShowDialog(this);
            }
            RefreshStatus();
        }

        // ---------- 按钮事件 ----------
        private void OnDeployClick(object sender, EventArgs e)
        {
            if (busy) { return; }
            RunAction("-Deploy", "正在部署…（首次会下载核心程序，约 1~4 分钟，请稍候）");
        }

        private void OnStartClick(object sender, EventArgs e)
        {
            if (busy) { return; }
            var result = MessageBox.Show(
                "开启后，本机电脑的流量也会临时走 VPS 出口（会话模式）。\r\n\r\n" +
                "会话期间：\r\n  · 隧道断开 = 手机断网（fail-close，不会回退本地宽带）\r\n  · 手机上的部分国产 App 推送可能失效（出口在境外）\r\n\r\n确认开启吗？",
                "开启热点", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
            if (result != DialogResult.OK) { return; }
            RunAction("-Start", "正在开启…（约 10~30 秒，请稍候）");
        }

        private void OnStopClick(object sender, EventArgs e)
        {
            if (busy) { return; }
            RunAction("-Stop", "正在关闭…");
        }

        private void OnRefreshClick(object sender, EventArgs e)
        {
            if (busy) { return; }
            RunAction("-Status", "正在刷新状态…");
        }

        private void OnCheckClick(object sender, EventArgs e)
        {
            if (busy) { return; }
            RunAction("-Check", "正在运行排障检查…");
        }

        private void OnUninstallClick(object sender, EventArgs e)
        {
            if (busy) { return; }
            var first = MessageBox.Show(
                "卸载将：\r\n  · 关闭热点与核心进程\r\n  · 移除防火墙规则、端点路由等全部会话痕迹\r\n  · 删除运行时配置\r\n\r\n继续吗？",
                "卸载与清理", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (first != DialogResult.Yes) { return; }

            bool removeConfig = MessageBox.Show(
                "是否同时删除配置文件 config.json（其中包含 WireGuard 私钥）？\r\n\r\n选「是」= 私钥随配置一起删除；选「否」= 保留配置。",
                "删除配置文件？", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;

            bool removeCore = MessageBox.Show(
                "是否同时删除核心程序 mihomo.exe（约 61 MB）？\r\n\r\n选「是」= 彻底清理；选「否」= 保留，下次部署可跳过下载。",
                "删除核心程序？", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;

            string action = "-Uninstall";
            if (removeConfig) { action += " -RemoveConfig"; }
            if (removeCore) { action += " -RemoveCore"; }
            RunAction(action, "正在卸载…");
        }

        // ---------- 动作执行（防死锁 + 忙碌态） ----------
        private async void RunAction(string action, string busyText)
        {
            SetBusy(true, busyText);
            AppendLog(">>> 执行：" + action);
            try
            {
                string output = null;
                int exitCode = await Task.Run(delegate { return Program.RunPowerShellAction(action, out output); });
                AppendLog(output);
                if (exitCode != 0)
                {
                    string errorExtra = "";
                    try
                    {
                        if (File.Exists(Program.ErrorLogPath))
                        {
                            errorExtra = File.ReadAllText(Program.ErrorLogPath, Encoding.UTF8).Trim();
                        }
                    }
                    catch { }
                    if (!string.IsNullOrEmpty(errorExtra))
                    {
                        AppendLog("---- 错误详情 ----");
                        AppendLog(errorExtra);
                    }
                    MessageBox.Show("操作未成功完成，详见日志。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            finally
            {
                SetBusy(false, null);
                RefreshStatus();
            }
        }

        private void SetBusy(bool value, string busyText)
        {
            busy = value;
            btnStart.Enabled = !value;
            btnStop.Enabled = !value;
            btnDeploy.Enabled = !value;
            btnRefresh.Enabled = !value;
            btnCheck.Enabled = !value;
            btnUninstall.Enabled = !value;
            if (value)
            {
                lblWorking.Text = busyText;
                lblWorking.ForeColor = Theme.Warn;
                statusLine.StatusText = busyText;
                statusLine.DotColor = Theme.Warn;
                statusLine.Invalidate();
            }
            else
            {
                lblWorking.Text = "会话期间电脑流量也走 VPS；隧道断 = 断网（fail-close），绝不回退本地宽带";
                lblWorking.ForeColor = Theme.InkFaint;
            }
        }

        private void AppendLog(string text)
        {
            if (string.IsNullOrEmpty(text)) { return; }
            string stamp = DateTime.Now.ToString("MM-dd HH:mm:ss");
            txtLog.AppendText("[" + stamp + "] " + text + Environment.NewLine);
        }

        // ---------- 状态刷新（只读） ----------
        private void RefreshStatus()
        {
            if (busy) { return; }
            try
            {
                var result = Program.LoadJson(Program.ResultPath);
                string status = Program.GetStr(result, "Status") ?? "Stopped";

                long corePid = Program.GetInt(result, "CorePid", 0);
                if (corePid == 0)
                {
                    var session = Program.LoadJson(Program.SessionPath);
                    corePid = Program.GetInt(session, "CorePid", 0);
                }
                bool coreAlive = Program.ProcessAliveAndMatches(corePid, Program.CorePath);
                if (!coreAlive && Program.GetInt(result, "CorePid", 0) > 0)
                {
                    coreAlive = Program.ProcessAliveAndMatches(Program.GetInt(result, "CorePid", 0), Program.CorePath);
                }
                bool coreRunning = Program.GetBool(result, "CoreRunning") && coreAlive;

                string observedEgress = Program.GetStr(result, "ObservedProxyEgress");
                string expectedEgress = Program.GetStr(result, "ExpectedEgress");
                string directEgress = Program.GetStr(result, "DirectPCEgress");
                if (directEgress == null) { directEgress = Program.GetStr(result, "DirectEgress"); }

                bool statePresent = Program.GetBool(result, "StatePresent");
                bool hotspotActive = Program.GetBool(result, "HotspotActive");
                bool configValid = Program.GetBool(result, "ConfigValid");
                bool coreExists = Program.GetBool(result, "CoreExists");
                if (!coreExists) { coreExists = File.Exists(Program.CorePath); }

                // 会话状态
                if (status == "Running")
                {
                    rowSession.ValueText = coreAlive ? "运行中" : "核心已退出（fail-close）";
                    rowSession.ValueColor = coreAlive ? Theme.Ok : Theme.Bad;
                    statusLine.StatusText = coreAlive ? "会话运行中" : "核心已退出 · 手机应已断网";
                    statusLine.DotColor = coreAlive ? Theme.Ok : Theme.Bad;
                }
                else if (status == "CleanupFailed")
                {
                    rowSession.ValueText = "清理失败";
                    rowSession.ValueColor = Theme.Bad;
                    statusLine.StatusText = "清理失败（详见日志）";
                    statusLine.DotColor = Theme.Bad;
                }
                else if (statePresent)
                {
                    rowSession.ValueText = "存在残留会话";
                    rowSession.ValueColor = Theme.Bad;
                    statusLine.StatusText = "存在残留会话（可点「关闭」清理）";
                    statusLine.DotColor = Theme.Bad;
                }
                else
                {
                    rowSession.ValueText = "未开启";
                    rowSession.ValueColor = Theme.Ink;
                    statusLine.StatusText = "会话未开启";
                    statusLine.DotColor = Theme.InkFaint;
                }
                rowSession.Invalidate();
                statusLine.Invalidate();

                // 核心进程
                rowCore.ValueText = coreRunning ? ("运行中 (PID " + corePid + ")") : "未运行";
                rowCore.ValueColor = coreRunning ? Theme.Ok : Theme.Ink;
                rowCore.Invalidate();

                // 移动热点
                rowHotspot.ValueText = hotspotActive ? "已开启" : "未开启";
                rowHotspot.ValueColor = hotspotActive ? Theme.Ok : Theme.Ink;
                rowHotspot.Invalidate();

                // ICS
                long ics = Program.GetInt(result, "IcsEnabledCount", -1);
                rowIcs.ValueText = ics < 0 ? "—" : (ics.ToString() + (ics == 0 ? "（正常）" : ""));
                rowIcs.ValueColor = ics > 0 ? Theme.Bad : Theme.Ink;
                rowIcs.Invalidate();

                // 手机出口
                rowEgress.ValueText = string.IsNullOrEmpty(observedEgress) ? "—" : observedEgress;
                if (!string.IsNullOrEmpty(observedEgress) && !string.IsNullOrEmpty(expectedEgress) &&
                    !string.Equals(observedEgress.Trim(), expectedEgress.Trim(), StringComparison.Ordinal))
                {
                    rowEgress.ValueColor = Theme.Bad;
                }
                else if (!string.IsNullOrEmpty(observedEgress))
                {
                    rowEgress.ValueColor = Theme.Ok;
                }
                else
                {
                    rowEgress.ValueColor = Theme.Ink;
                }
                rowEgress.Invalidate();

                // 电脑直连出口
                rowDirect.ValueText = string.IsNullOrEmpty(directEgress) ? "—" : directEgress;
                rowDirect.Invalidate();

                // 期望出口
                rowExpected.ValueText = string.IsNullOrEmpty(expectedEgress) ? "未配置" : expectedEgress;
                rowExpected.ValueColor = string.IsNullOrEmpty(expectedEgress) ? Theme.Warn : Theme.Ink;
                rowExpected.Invalidate();

                // 核心程序文件
                rowCoreFile.ValueText = coreExists ? "已就绪" : "缺失（请部署）";
                rowCoreFile.ValueColor = coreExists ? Theme.Ink : Theme.Bad;
                rowCoreFile.Invalidate();

                // 配置
                bool configFileExists = File.Exists(Program.ConfigPath);
                rowConfig.ValueText = configValid ? "有效" : (configFileExists ? "无效或未填完整" : "未创建");
                rowConfig.ValueColor = configValid ? Theme.Ok : Theme.Bad;
                rowConfig.Invalidate();

                // 核心版本（读配置，缺省用引擎默认）
                var cfg = Program.LoadJson(Program.ConfigPath);
                var advanced = Program.GetDict(cfg, "advanced");
                rowCoreVersion.ValueText = Program.GetStr(advanced, "coreVersion") ?? "1.19.35";
                rowCoreVersion.Invalidate();

                // 最近检查
                string checkedAt = Program.GetStr(result, "CheckedAt") ?? Program.GetStr(result, "FinishedAt");
                rowChecked.ValueText = string.IsNullOrEmpty(checkedAt) ? "—" : checkedAt;
                rowChecked.Invalidate();
            }
            catch (Exception ex)
            {
                rowChecked.ValueText = "刷新异常";
                rowChecked.ValueColor = Theme.Bad;
                rowChecked.Invalidate();
                AppendLog("刷新异常：" + ex.Message);
            }
        }
    }

    // ============================================================================
    // 设置窗口（用户输入窗口 · 现代风格）
    // ============================================================================
    public class SettingsForm : DpiForm
    {
        // 注意：这些字段在 BuildBasicTab/BuildAdvancedTab/BuildKeysTab 方法中赋值，
        // 不能声明为 readonly（readonly 只能在构造函数体内赋值）。
        private TextBox txtSsid;
        private TextBox txtPassword;
        private CheckBox chkShowPassword;
        private TextBox txtServer;
        private TextBox txtPort;
        private TextBox txtServerPubKey;
        private TextBox txtClientPrivKey;
        private CheckBox chkShowPrivKey;
        private TextBox txtClientAddress;
        private TextBox txtExpectedIpv4;
        private TextBox txtProbeUrl;
        private TextBox txtDns;
        private TextBox txtMtu;
        private TextBox txtKeepalive;
        private TextBox txtInterfaceName;
        private TextBox txtGateway;
        private TextBox txtCidr;
        private TextBox txtTunAlias;
        private TextBox txtTunAddress;
        private TextBox txtMixedPort;
        private TextBox txtDnsPort;
        private TextBox txtCoreVersion;
        private TextBox txtMirrors;
        private CheckBox chkIpv6Hardening;
        private TextBox txtClientPubKey;
        private TextBox txtPeerSnippet;
        private readonly ToolTip toolTip = new ToolTip();

        private Panel settingsHeader;
        private Panel settingsBottom;
        private TabControl settingsTabs;
        private Label settingsTitle;
        private Label settingsSub;
        private FlatButton settingsCancel;
        private FlatButton settingsSave;

        private const string WireGuardExe = @"C:\Program Files\WireGuard\wireguard.exe";

        public SettingsForm() : this(0)
        {
        }

        public SettingsForm(int initialTab)
        {
            Text = "设置 · 参数只保存在本机 config.json";
            Font = Theme.Ui(9F, FontStyle.Regular);
            BackColor = Color.White;
            SetLogicalSizes(new Size(660, 720), new Size(600, 560));
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;

            settingsHeader = new Panel { Dock = DockStyle.Top, Height = 64, BackColor = Color.White };
            settingsHeader.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var pen = new Pen(Theme.Line, 1))
                {
                    e.Graphics.DrawLine(pen, 0, settingsHeader.Height - 1, settingsHeader.Width, settingsHeader.Height - 1);
                }
            };
            settingsTitle = new Label
            {
                Text = "设置",
                Font = Theme.Ui(14F, FontStyle.Bold),
                ForeColor = Theme.Ink,
                AutoSize = true,
                Location = new Point(20, 12)
            };
            settingsSub = new Label
            {
                Text = "所有参数只写入本机 config.json；私钥绝不外传、不进日志",
                Font = Theme.Ui(9F, FontStyle.Regular),
                ForeColor = Theme.InkSoft,
                AutoSize = true,
                Location = new Point(20, 38)
            };
            settingsHeader.Controls.Add(settingsTitle);
            settingsHeader.Controls.Add(settingsSub);

            settingsTabs = new TabControl
            {
                Dock = DockStyle.Fill,
                BackColor = Color.White,
                DrawMode = TabDrawMode.OwnerDrawFixed,
                SizeMode = TabSizeMode.Fixed,
                ItemSize = new Size(120, 36),
                Padding = new Point(0, 0)
            };
            settingsTabs.DrawItem += OnTabDrawItem;
            settingsTabs.TabPages.Add(BuildBasicTab());
            settingsTabs.TabPages.Add(BuildAdvancedTab());
            settingsTabs.TabPages.Add(BuildKeysTab());
            if (initialTab >= 0 && initialTab < settingsTabs.TabPages.Count)
            {
                settingsTabs.SelectedIndex = initialTab;
            }

            settingsBottom = new Panel { Dock = DockStyle.Bottom, Height = 64, BackColor = Color.White };
            settingsBottom.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var pen = new Pen(Theme.Line, 1))
                {
                    e.Graphics.DrawLine(pen, 0, 0, settingsBottom.Width, 0);
                }
            };
            settingsCancel = new FlatButton { Text = "取消", Kind = FlatButton.ButtonKind.Outline, Size = new Size(100, 38) };
            settingsCancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            settingsSave = new FlatButton { Text = "保存", Kind = FlatButton.ButtonKind.Primary, Size = new Size(100, 38) };
            settingsSave.Click += OnSaveClick;
            settingsCancel.Anchor = AnchorStyles.Right | AnchorStyles.Top;
            settingsSave.Anchor = AnchorStyles.Right | AnchorStyles.Top;
            settingsBottom.Controls.Add(settingsCancel);
            settingsBottom.Controls.Add(settingsSave);

            Controls.Add(settingsTabs);
            Controls.Add(settingsBottom);
            Controls.Add(settingsHeader);

            ScaleFixedLayout();
            LoadValues();
        }

        // 固定像素常量统一按真实 DPI 缩放（表格行/TextBox 高度随字体自动适配，无需处理）
        private void ScaleFixedLayout()
        {
            settingsHeader.Height = S(64);
            settingsTitle.Location = new Point(S(20), S(12));
            settingsSub.Location = new Point(S(20), S(38));
            settingsBottom.Height = S(64);
            settingsTabs.ItemSize = new Size(S(120), S(36));
            if (settingsTabs.IsHandleCreated && settingsTabs.TabCount > 0)
            {
                // 主题会把标签条剩余空白与页区内边距画成系统灰；用窗口 Region 只保留
                // “标签矩形条 ∪ 页区”，其余露出窗体白底（截图脚本需先铺白底）。
                Rectangle first = settingsTabs.GetTabRect(0);
                Rectangle last = settingsTabs.GetTabRect(settingsTabs.TabCount - 1);
                using (var path = new System.Drawing.Drawing2D.GraphicsPath())
                {
                    path.AddRectangle(new Rectangle(first.X, 0, last.Right - first.X, first.Bottom));
                    path.AddRectangle(settingsTabs.DisplayRectangle);
                    Region old = settingsTabs.Region;
                    settingsTabs.Region = new Region(path);
                    if (old != null) { old.Dispose(); }
                }
            }
            settingsCancel.Size = new Size(S(100), S(38));
            settingsSave.Size = new Size(S(100), S(38));
            settingsCancel.Location = new Point(settingsBottom.Width - S(120) - S(100) - S(12), S(13));
            settingsSave.Location = new Point(settingsBottom.Width - S(100) - S(20), S(13));
        }

        protected override void Relayout()
        {
            ScaleFixedLayout();
        }

        private void OnTabDrawItem(object sender, DrawItemEventArgs e)
        {
            Graphics g = e.Graphics;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            TabControl tc = (TabControl)sender;
            TabPage page = tc.TabPages[e.Index];
            bool selected = e.Index == tc.SelectedIndex;
            using (var b = new SolidBrush(Color.White)) { g.FillRectangle(b, e.Bounds); }
            Color fg = selected ? Theme.AccentDeep : Theme.InkSoft;
            Font f = selected ? Theme.Ui(9.5F, FontStyle.Bold) : Theme.Ui(9.5F, FontStyle.Regular);
            var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;
            TextRenderer.DrawText(g, page.Text, f, e.Bounds, fg, flags);
            if (selected)
            {
                int u = (int)Math.Round(3 * (DpiUtil.Of(tc) / 96f));
                int m = (int)Math.Round(12 * (DpiUtil.Of(tc) / 96f));
                using (var b = new SolidBrush(Theme.Accent))
                {
                    g.FillRectangle(b, e.Bounds.X + m, e.Bounds.Bottom - u, e.Bounds.Width - m * 2, u);
                }
            }
            f.Dispose();
        }

        // ---------- 基础页 ----------
        private TabPage BuildBasicTab()
        {
            var page = new TabPage("基础") { BackColor = Color.White };
            var table = NewTable();
            table.RowCount = 12;

            txtSsid = AddField(table, 0, "热点名称（SSID）", "手机连的 Wi-Fi 名字，如 MyHotspot", false);
            txtPassword = AddField(table, 1, "热点密码", "至少 8 位", true);
            chkShowPassword = AddShowCheck(table, 2, "显示热点密码", OnToggleShowPassword);
            txtServer = AddField(table, 3, "VPS 服务器地址", "WireGuard 入口，填 IPv4 或域名", false);
            txtPort = AddField(table, 4, "WireGuard 端口", "通常 51820", false);
            txtServerPubKey = AddField(table, 5, "服务器公钥", "VPS 上 wg0.conf 里 Server 的公钥", false);
            txtClientPrivKey = AddField(table, 6, "客户端私钥", "只保存在本机，绝不外传", true);
            chkShowPrivKey = AddShowCheck(table, 7, "显示客户端私钥", OnToggleShowPrivKey);
            txtClientAddress = AddField(table, 8, "客户端隧道地址", "如 10.66.66.2/32（对应 VPS 上 Peer 的 AllowedIPs）", false);
            txtExpectedIpv4 = AddField(table, 9, "期望出口 IP", "开启后手机应显示的 IPv4；不一致即 fail-close 停止", false);
            txtProbeUrl = AddField(table, 10, "出口探测地址", "返回纯文本 IP 的网址", false);

            var lblTip = new Label
            {
                Text = "提示：VPS 端配置（WireGuard 服务端）见 wiki 文档，本程序只负责本机。",
                ForeColor = Theme.InkSoft,
                Dock = DockStyle.Fill,
                AutoSize = true
            };
            table.Controls.Add(lblTip, 0, 11);
            table.SetColumnSpan(lblTip, 2);
            page.Controls.Add(table);
            return page;
        }

        // ---------- 高级页 ----------
        private TabPage BuildAdvancedTab()
        {
            var page = new TabPage("高级") { BackColor = Color.White };
            var table = NewTable();
            table.RowCount = 13;

            txtDns = AddField(table, 0, "隧道 DNS（逗号分隔）", "经隧道解析，默认 1.1.1.1, 8.8.8.8", false);
            txtMtu = AddField(table, 1, "MTU", "默认 1420", false);
            txtKeepalive = AddField(table, 2, "保活间隔（秒）", "默认 25", false);
            txtInterfaceName = AddField(table, 3, "强制出口网卡（可选）", "留空 = 自动；握手失败时可填物理网卡名（如 WLAN）", false);
            txtGateway = AddField(table, 4, "热点网关", "默认 192.168.137.1", false);
            txtCidr = AddField(table, 5, "热点网段（CIDR）", "fail-close 防火墙封禁范围，默认 192.168.137.0/24", false);
            txtTunAlias = AddField(table, 6, "TUN 网卡名", "默认 VPS-Hotspot-V2-TUN（与 V2 共用会话标识）", false);
            txtTunAddress = AddField(table, 7, "TUN 地址", "默认 198.18.0.1/30", false);
            txtMixedPort = AddField(table, 8, "核心混合端口", "默认 17898（仅本机预检用）", false);
            txtDnsPort = AddField(table, 9, "核心 DNS 端口", "默认 15354（仅本机监听）", false);
            txtCoreVersion = AddField(table, 10, "核心版本", "mihomo 版本号，如 1.19.35", false);
            txtMirrors = AddFieldMultiline(table, 11, "下载镜像（每行一个，{version} 为版本占位符）");

            var row12 = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
            chkIpv6Hardening = new CheckBox
            {
                Text = "IPv6 加固（会话期间禁用热点网卡 IPv6，防止本地 IPv6 绕行泄漏）",
                AutoSize = true,
                Checked = true,
                Anchor = AnchorStyles.Left,
                ForeColor = Theme.Ink,
                Margin = new Padding(0, S(6), 0, 0)
            };
            row12.Controls.Add(chkIpv6Hardening);
            table.Controls.Add(row12, 0, 12);
            table.SetColumnSpan(row12, 2);

            page.Controls.Add(table);
            return page;
        }

        // ---------- 密钥页 ----------
        private TabPage BuildKeysTab()
        {
            var page = new TabPage("密钥工具") { BackColor = Color.White };
            var table = NewTable();
            table.RowCount = 6;

            var lblExplain = new Label
            {
                Text = "用 WireGuard 工具在本机生成密钥对（如果电脑装了 WireGuard）。\r\n" +
                       "没装也没关系：可以在 VPS 上用 wg genkey / wg pubkey 生成，见 wiki。",
                ForeColor = Theme.InkSoft,
                AutoSize = true,
                Dock = DockStyle.Fill
            };
            table.Controls.Add(lblExplain, 0, 0);
            table.SetColumnSpan(lblExplain, 2);

            var btnGen = new FlatButton { Text = "生成本机密钥对", Kind = FlatButton.ButtonKind.Soft, Size = new Size(S(160), S(40)), Anchor = AnchorStyles.Left | AnchorStyles.Top, Margin = new Padding(0, S(6), 0, S(6)) };
            btnGen.Click += OnGenKeyClick;
            table.Controls.Add(btnGen, 0, 1);

            txtClientPubKey = AddField(table, 2, "客户端公钥（由此私钥导出）", "填到 VPS 上 wg0.conf 的 [Peer] 段", false);
            txtClientPubKey.ReadOnly = true;

            txtPeerSnippet = AddFieldMultiline(table, 3, "VPS 端 Peer 片段（复制到 VPS）");

            var btnSnippet = new FlatButton { Text = "生成 Peer 片段", Kind = FlatButton.ButtonKind.Outline, Size = new Size(S(160), S(40)), Anchor = AnchorStyles.Left | AnchorStyles.Top, Margin = new Padding(0, S(6), 0, S(6)) };
            btnSnippet.Click += OnSnippetClick;
            table.Controls.Add(btnSnippet, 0, 4);

            var btnCopy = new FlatButton { Text = "复制 Peer 片段", Kind = FlatButton.ButtonKind.Outline, Size = new Size(S(160), S(40)), Anchor = AnchorStyles.Left | AnchorStyles.Top, Margin = new Padding(0, S(6), 0, S(6)) };
            btnCopy.Click += delegate
            {
                if (string.IsNullOrEmpty(txtPeerSnippet.Text))
                {
                    OnSnippetClick(btnCopy, EventArgs.Empty);
                }
                if (!string.IsNullOrEmpty(txtPeerSnippet.Text))
                {
                    Clipboard.SetText(txtPeerSnippet.Text);
                    MessageBox.Show("已复制到剪贴板。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            };
            table.Controls.Add(btnCopy, 0, 5);

            page.Controls.Add(table);
            return page;
        }

        // ---------- 布局辅助 ----------
        private TableLayoutPanel NewTable()
        {
            var table = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                AutoScroll = true,
                BackColor = Color.White,
                Padding = new Padding(S(16))
            };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            for (int i = 0; i < 20; i++)
            {
                table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            }
            return table;
        }

        private TextBox AddField(TableLayoutPanel table, int row, string label, string placeholder, bool isSecret)
        {
            var lbl = new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = Theme.Ink, Margin = new Padding(0, S(8), S(12), S(4)) };
            var txt = new TextBox
            {
                Dock = DockStyle.Fill,
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.White,
                ForeColor = Theme.Ink,
                Margin = new Padding(0, S(6), 0, S(4))
            };
            if (isSecret)
            {
                txt.UseSystemPasswordChar = true;
            }
            if (!string.IsNullOrEmpty(placeholder))
            {
                // WinForms 无原生占位符：用悬停提示（ToolTip）说明字段含义
                toolTip.SetToolTip(txt, placeholder);
            }
            table.Controls.Add(lbl, 0, row);
            table.Controls.Add(txt, 1, row);
            return txt;
        }

        private TextBox AddFieldMultiline(TableLayoutPanel table, int row, string label)
        {
            var txt = AddField(table, row, label, "", false);
            txt.Multiline = true;
            txt.Height = S(72);
            txt.ScrollBars = ScrollBars.Vertical;
            txt.WordWrap = false;
            return txt;
        }

        private CheckBox AddShowCheck(TableLayoutPanel table, int row, string text, EventHandler handler)
        {
            // 密码字段下方的独立一行放小复选框，切换明文/掩码显示
            var chk = new CheckBox
            {
                Text = text,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                ForeColor = Theme.InkSoft,
                Margin = new Padding(0, S(2), 0, S(4))
            };
            chk.CheckedChanged += handler;
            table.Controls.Add(chk, 1, row);
            return chk;
        }

        private void OnToggleShowPassword(object sender, EventArgs e)
        {
            txtPassword.UseSystemPasswordChar = !chkShowPassword.Checked;
        }

        private void OnToggleShowPrivKey(object sender, EventArgs e)
        {
            txtClientPrivKey.UseSystemPasswordChar = !chkShowPrivKey.Checked;
        }

        // ---------- 读取与保存 ----------
        private void LoadValues()
        {
            var cfg = Program.LoadJson(Program.ConfigPath);
            var hotspot = Program.GetDict(cfg, "hotspot");
            var wg = Program.GetDict(cfg, "wireguard");
            var egress = Program.GetDict(cfg, "egress");
            var advanced = Program.GetDict(cfg, "advanced");
            var tun = Program.GetDict(advanced, "tun");
            var ports = Program.GetDict(advanced, "ports");

            txtSsid.Text = Program.GetStr(hotspot, "ssid") ?? "";
            txtPassword.Text = Program.GetStr(hotspot, "password") ?? "";
            txtServer.Text = Program.GetStr(wg, "server") ?? "";
            txtPort.Text = Program.GetInt(wg, "port", 51820).ToString();
            txtServerPubKey.Text = Program.GetStr(wg, "serverPublicKey") ?? "";
            txtClientPrivKey.Text = Program.GetStr(wg, "clientPrivateKey") ?? "";
            txtClientAddress.Text = Program.GetStr(wg, "clientAddress") ?? "10.66.66.2/32";
            txtExpectedIpv4.Text = Program.GetStr(egress, "expectedIpv4") ?? "";
            txtProbeUrl.Text = Program.GetStr(egress, "probeUrl") ?? "https://api.ipify.org";

            if (wg != null && wg.ContainsKey("dns") && wg["dns"] is ArrayList)
            {
                var list = new List<string>();
                foreach (object item in (ArrayList)wg["dns"])
                {
                    if (item != null) { list.Add(item.ToString()); }
                }
                txtDns.Text = string.Join(", ", list.ToArray());
            }
            else
            {
                txtDns.Text = "1.1.1.1, 8.8.8.8";
            }

            txtMtu.Text = Program.GetInt(wg, "mtu", 1420).ToString();
            txtKeepalive.Text = Program.GetInt(wg, "keepalive", 25).ToString();
            txtInterfaceName.Text = Program.GetStr(wg, "interfaceName") ?? "";
            txtGateway.Text = Program.GetStr(advanced, "hotspotGateway") ?? "192.168.137.1";
            txtCidr.Text = Program.GetStr(advanced, "hotspotCidr") ?? "192.168.137.0/24";
            txtTunAlias.Text = Program.GetStr(tun, "alias") ?? "VPS-Hotspot-V2-TUN";
            txtTunAddress.Text = Program.GetStr(tun, "address") ?? "198.18.0.1/30";
            txtMixedPort.Text = Program.GetInt(ports, "mixed", 17898).ToString();
            txtDnsPort.Text = Program.GetInt(ports, "dns", 15354).ToString();
            txtCoreVersion.Text = Program.GetStr(advanced, "coreVersion") ?? "1.19.35";

            if (advanced != null && advanced.ContainsKey("coreMirrors") && advanced["coreMirrors"] is ArrayList)
            {
                var list = new List<string>();
                foreach (object item in (ArrayList)advanced["coreMirrors"])
                {
                    if (item != null) { list.Add(item.ToString()); }
                }
                txtMirrors.Text = string.Join(Environment.NewLine, list.ToArray());
            }
            else
            {
                txtMirrors.Text = "https://github.com/MetaCubeX/mihomo/releases/download/v{version}/mihomo-windows-amd64-v{version}.zip" + Environment.NewLine +
                    "https://gh-proxy.com/https://github.com/MetaCubeX/mihomo/releases/download/v{version}/mihomo-windows-amd64-v{version}.zip";
            }

            chkIpv6Hardening.Checked = Program.GetBool(advanced, "ipv6Hardening") || (!(advanced != null && advanced.ContainsKey("ipv6Hardening")));
        }

        private static void SetDict(Dictionary<string, object> root, string[] path, object value)
        {
            Dictionary<string, object> current = root;
            for (int i = 0; i < path.Length - 1; i++)
            {
                if (!current.ContainsKey(path[i]) || !(current[path[i]] is Dictionary<string, object>))
                {
                    current[path[i]] = new Dictionary<string, object>();
                }
                current = (Dictionary<string, object>)current[path[i]];
            }
            current[path[path.Length - 1]] = value;
        }

        private static ArrayList ParseList(string text)
        {
            var list = new ArrayList();
            foreach (string raw in text.Split(new char[] { ',', '\r', '\n' }))
            {
                string item = raw.Trim();
                if (!string.IsNullOrEmpty(item))
                {
                    list.Add(item);
                }
            }
            return list;
        }

        private void OnSaveClick(object sender, EventArgs e)
        {
            // ---- 校验 ----
            if (string.IsNullOrWhiteSpace(txtSsid.Text))
            {
                ShowError("热点名称（SSID）不能为空。"); return;
            }
            if (string.IsNullOrEmpty(txtPassword.Text) || txtPassword.Text.Length < 8)
            {
                ShowError("热点密码至少 8 位。"); return;
            }
            if (string.IsNullOrWhiteSpace(txtServer.Text))
            {
                ShowError("VPS 服务器地址不能为空。"); return;
            }
            int port, mixedPort, dnsPort;
            if (!int.TryParse(txtPort.Text, out port) || port < 1 || port > 65535)
            {
                ShowError("WireGuard 端口必须是 1~65535 的数字。"); return;
            }
            if (!int.TryParse(txtMixedPort.Text, out mixedPort) || mixedPort < 1 || mixedPort > 65535)
            {
                ShowError("核心混合端口必须是 1~65535 的数字。"); return;
            }
            if (!int.TryParse(txtDnsPort.Text, out dnsPort) || dnsPort < 1 || dnsPort > 65535)
            {
                ShowError("核心 DNS 端口必须是 1~65535 的数字。"); return;
            }
            if (!IsWireGuardKey(txtServerPubKey.Text))
            {
                ShowError("服务器公钥格式不正确（应为 32 字节的 base64，共 44 字符）。"); return;
            }
            if (!IsWireGuardKey(txtClientPrivKey.Text))
            {
                ShowError("客户端私钥格式不正确（应为 32 字节的 base64，共 44 字符）。"); return;
            }
            string clientIp = txtClientAddress.Text.Trim();
            if (clientIp.Contains("/"))
            {
                clientIp = clientIp.Split('/')[0];
            }
            System.Net.IPAddress ipCheck;
            if (!System.Net.IPAddress.TryParse(clientIp, out ipCheck) ||
                ipCheck.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            {
                ShowError("客户端隧道地址不是合法的 IPv4。"); return;
            }
            if (!System.Net.IPAddress.TryParse(txtExpectedIpv4.Text.Trim(), out ipCheck) ||
                ipCheck.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            {
                ShowError("期望出口 IP 不是合法的 IPv4。"); return;
            }

            // ---- 组装并写入 config.json ----
            var cfg = new Dictionary<string, object>();
            SetDict(cfg, new string[] { "hotspot", "ssid" }, txtSsid.Text.Trim());
            SetDict(cfg, new string[] { "hotspot", "password" }, txtPassword.Text);

            SetDict(cfg, new string[] { "wireguard", "server" }, txtServer.Text.Trim());
            SetDict(cfg, new string[] { "wireguard", "port" }, port);
            SetDict(cfg, new string[] { "wireguard", "serverPublicKey" }, txtServerPubKey.Text.Trim());
            SetDict(cfg, new string[] { "wireguard", "clientPrivateKey" }, txtClientPrivKey.Text.Trim());
            SetDict(cfg, new string[] { "wireguard", "clientAddress" }, txtClientAddress.Text.Trim());
            SetDict(cfg, new string[] { "wireguard", "dns" }, ParseList(txtDns.Text));
            SetDict(cfg, new string[] { "wireguard", "mtu" }, ParseInt(txtMtu.Text, 1420));
            SetDict(cfg, new string[] { "wireguard", "keepalive" }, ParseInt(txtKeepalive.Text, 25));
            SetDict(cfg, new string[] { "wireguard", "interfaceName" }, txtInterfaceName.Text.Trim());

            SetDict(cfg, new string[] { "egress", "expectedIpv4" }, txtExpectedIpv4.Text.Trim());
            SetDict(cfg, new string[] { "egress", "probeUrl" }, txtProbeUrl.Text.Trim());

            SetDict(cfg, new string[] { "advanced", "hotspotGateway" }, txtGateway.Text.Trim());
            SetDict(cfg, new string[] { "advanced", "hotspotCidr" }, txtCidr.Text.Trim());
            SetDict(cfg, new string[] { "advanced", "tun", "alias" }, txtTunAlias.Text.Trim());
            SetDict(cfg, new string[] { "advanced", "tun", "address" }, txtTunAddress.Text.Trim());
            SetDict(cfg, new string[] { "advanced", "ports", "mixed" }, mixedPort);
            SetDict(cfg, new string[] { "advanced", "ports", "dns" }, dnsPort);
            SetDict(cfg, new string[] { "advanced", "coreVersion" }, txtCoreVersion.Text.Trim());
            SetDict(cfg, new string[] { "advanced", "coreMirrors" }, ParseMirrorLines(txtMirrors.Text));
            SetDict(cfg, new string[] { "advanced", "ipv6Hardening" }, chkIpv6Hardening.Checked);

            var serializer = new JavaScriptSerializer();
            string json = serializer.Serialize(cfg);
            try
            {
                File.WriteAllText(Program.ConfigPath, json, new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                ShowError("写入配置文件失败：" + ex.Message);
                return;
            }

            DialogResult = DialogResult.OK;
            Close();
        }

        private static int ParseInt(string text, int fallback)
        {
            int value;
            return int.TryParse(text.Trim(), out value) ? value : fallback;
        }

        private static ArrayList ParseMirrorLines(string text)
        {
            var list = new ArrayList();
            foreach (string raw in text.Split(new char[] { '\r', '\n' }))
            {
                string item = raw.Trim();
                if (!string.IsNullOrEmpty(item))
                {
                    list.Add(item);
                }
            }
            return list;
        }

        private static bool IsWireGuardKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                return false;
            }
            try
            {
                byte[] bytes = Convert.FromBase64String(key.Trim());
                return bytes.Length == 32;
            }
            catch
            {
                return false;
            }
        }

        private void ShowError(string message)
        {
            MessageBox.Show(message, "设置", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        // ---------- 密钥生成 ----------
        private void OnGenKeyClick(object sender, EventArgs e)
        {
            if (!File.Exists(WireGuardExe))
            {
                MessageBox.Show(
                    "未检测到 WireGuard 工具（" + WireGuardExe + "）。\r\n\r\n" +
                    "可以二选一：\r\n" +
                    "1. 安装 WireGuard for Windows 后重试；\r\n" +
                    "2. 在 VPS 上用 wg genkey | tee private 生成私钥、wg pubkey < private 生成公钥，再手动粘贴（见 wiki）。",
                    "生成密钥", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try
            {
                string privateKey = RunCapture(WireGuardExe, "genkey", null).Trim();
                if (string.IsNullOrEmpty(privateKey) || !IsWireGuardKey(privateKey))
                {
                    MessageBox.Show("wireguard.exe genkey 返回异常，请手动生成。", "生成密钥", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                string publicKey = RunCapture(WireGuardExe, "pubkey", privateKey).Trim();
                if (!IsWireGuardKey(publicKey))
                {
                    MessageBox.Show("wireguard.exe pubkey 返回异常，请手动生成。", "生成密钥", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                txtClientPrivKey.Text = privateKey;
                txtClientPubKey.Text = publicKey;
                OnSnippetClick(sender, e);
                MessageBox.Show("密钥对已生成。\r\n\r\n私钥已填入「基础」页，请保存；\r\n公钥与 Peer 片段在「密钥工具」页，复制到 VPS。",
                    "生成密钥", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("生成失败：" + ex.Message, "生成密钥", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void OnSnippetClick(object sender, EventArgs e)
        {
            string pubKey = txtClientPubKey.Text.Trim();
            string clientIp = txtClientAddress.Text.Trim();
            if (clientIp.Contains("/"))
            {
                clientIp = clientIp.Split('/')[0];
            }
            if (string.IsNullOrEmpty(pubKey) || string.IsNullOrEmpty(clientIp))
            {
                txtPeerSnippet.Text = "（请先生成密钥对，并填写「基础」页的客户端隧道地址）";
                return;
            }
            txtPeerSnippet.Text = "[Peer]" + Environment.NewLine +
                "PublicKey = " + pubKey + Environment.NewLine +
                "AllowedIPs = " + clientIp + "/32" + Environment.NewLine;
        }

        private static string RunCapture(string exe, string args, string stdinText)
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = stdinText != null
            };
            using (var p = new Process())
            {
                p.StartInfo = psi;
                p.Start();
                if (stdinText != null)
                {
                    p.StandardInput.Write(stdinText);
                    p.StandardInput.Close();
                }
                string stdout = p.StandardOutput.ReadToEnd();
                string stderr = p.StandardError.ReadToEnd();
                if (!p.WaitForExit(15000))
                {
                    try { p.Kill(); } catch { }
                    throw new TimeoutException("wireguard.exe 执行超时。");
                }
                if (p.ExitCode != 0)
                {
                    throw new Exception("wireguard.exe 退出码 " + p.ExitCode + "：" + stderr.Trim());
                }
                return stdout;
            }
        }
    }
}