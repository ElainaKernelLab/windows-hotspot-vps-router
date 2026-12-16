// ============================================================================
// 预览入口（仅开发期 UI 验证用，不参与正式 build.cmd / 发行包）
// 编译：build-preview.cmd（asInvoker manifest，免 UAC，便于截图验证布局）
// 用法：VPS-Hotspot-V3-Preview.exe [main|settings|keys]
// ============================================================================
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace VpsHotspotV3
{
    internal static class PreviewHarness
    {
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
        [DllImport("shcore.dll")] private static extern int GetProcessDpiAwareness(IntPtr hprocess, out int value);
        [DllImport("user32.dll")] private static extern IntPtr GetThreadDpiAwarenessContext();
        [DllImport("user32.dll")] private static extern bool AreDpiAwarenessContextsEqual(IntPtr a, IntPtr b);

        private static int SafeSysDpi()
        {
            try { return (int)GetDpiForSystem(); }
            catch { return -1; }
        }

        private static int Awareness()
        {
            int a = -99;
            GetProcessDpiAwareness(IntPtr.Zero, out a);
            return a;
        }

        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string mode = (args != null && args.Length > 0) ? args[0].Trim().ToLowerInvariant() : "main";
            if (mode == "diag")
            {
                var f = new MainForm();
                f.StartPosition = FormStartPosition.Manual;
                f.Location = (args.Length > 1 && args[1] == "sec") ? new Point(-1600, -950) : new Point(100, 100);
                string pre = "PRE Client=" + f.ClientSize.Width + "x" + f.ClientSize.Height +
                    " SysDpi=" + SafeSysDpi() +
                    " FormHandle=" + f.IsHandleCreated;
                f.Show();
                Application.DoEvents();
                Control child = f.Controls.Count > 0 ? f.Controls[0] : null;
                string screens = "";
                foreach (var sc in Screen.AllScreens)
                {
                    screens += "[" + sc.Bounds.Width + "x" + sc.Bounds.Height + "@" + sc.Bounds.X + "," + sc.Bounds.Y + (sc.Primary ? "P" : "") + "]";
                }
                string diag = pre +
                    " | POST DeviceDpi=" + f.DeviceDpi +
                    " GetDpiForWindow=" + GetDpiForWindow(f.Handle) +
                    " SysDpi=" + SafeSysDpi() +
                    " ProcessAwareness=" + Awareness() +
                    " ThreadCtxIsPMv2=" + AreDpiAwarenessContextsEqual(GetThreadDpiAwarenessContext(), (IntPtr)(-4)) +
                    " Client=" + f.ClientSize.Width + "x" + f.ClientSize.Height +
                    " Bounds=" + f.Bounds.Width + "x" + f.Bounds.Height +
                    " Location=" + f.Location.X + "," + f.Location.Y +
                    " Screen=" + Screen.FromControl(f).Bounds.Width + "x" + Screen.FromControl(f).Bounds.Height +
                    " AllScreens=" + screens +
                    " ChildHandle=" + (child != null && child.IsHandleCreated) +
                    " ChildDpi=" + (child != null && child.IsHandleCreated ? (int)GetDpiForWindow(child.Handle) : -1) +
                    " DpiUtilOfForm=" + DpiUtil.Of(f) +
                    " FontHeight=" + f.Font.Height +
                    " GraphicsDpi=" + f.CreateGraphics().DpiX;
                System.IO.File.WriteAllText(System.IO.Path.Combine(Program.Root, "diag.txt"), diag);
                Application.DoEvents();
                System.IO.File.AppendAllText(System.IO.Path.Combine(Program.Root, "diag.txt"),
                    " | POST2 Client=" + f.ClientSize.Width + "x" + f.ClientSize.Height +
                    " ChildHandle=" + (child != null && child.IsHandleCreated) +
                    " ChildDpi=" + (child != null && child.IsHandleCreated ? (int)GetDpiForWindow(child.Handle) : -1));
                f.Close();
                return 0;
            }
            if (mode == "settings")
            {
                Application.Run(new SettingsForm(0));
            }
            else if (mode == "adv")
            {
                Application.Run(new SettingsForm(1));
            }
            else if (mode == "keys")
            {
                Application.Run(new SettingsForm(2));
            }
            else
            {
                var f = new MainForm();
                if (args.Length > 1 && args[1] == "sec")
                {
                    f.StartPosition = FormStartPosition.Manual;
                    f.Location = new Point(-1600, -950);
                }
                else if (args.Length > 1 && args[1] == "pri")
                {
                    f.StartPosition = FormStartPosition.Manual;
                    f.Location = new Point(100, 100);
                }
                Application.Run(f);
            }
            return 0;
        }
    }
}