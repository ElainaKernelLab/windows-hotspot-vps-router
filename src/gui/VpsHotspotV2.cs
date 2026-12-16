// ============================================================================
// VPS-Hotspot V2 图形界面（公开版）
// ============================================================================
// 编译：build.cmd（.NET Framework 4.8 csc + app.manifest + app.ico）
// 架构：本 EXE 只做界面与动作编排，实际工作全部交给
//       engine\vps-hotspot-engine.ps1（-Deploy/-Start/-Stop/-Status/-Check/-Uninstall）。
// 安全：私钥只在设置窗口与本机 config.json / 运行时 mihomo.yaml 之间流转，
//       任何日志、状态文件、界面日志都不打印密钥。
// ============================================================================
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace VpsHotspotV2
{
    internal static class Program
    {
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
            string tempOut = Path.Combine(Path.GetTempPath(), "vps-hotspot-v2-gui-" + Guid.NewGuid().ToString("N") + ".out");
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
                foreach (string f in Directory.GetFiles(dir, "vps-hotspot-v2-gui-*.out"))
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
    // 主窗口
    // ============================================================================
    public class MainForm : Form
    {
        private readonly Label lblSession;
        private readonly Label lblCore;
        private readonly Label lblHotspot;
        private readonly Label lblEgress;
        private readonly Label lblDirect;
        private readonly Label lblExpected;
        private readonly Label lblIcs;
        private readonly Label lblCoreFile;
        private readonly Label lblConfig;
        private readonly Label lblChecked;
        private readonly TextBox txtLog;
        private readonly Label lblWorking;
        private readonly CheckBox chkAuto;
        private readonly Button btnStart;
        private readonly Button btnStop;
        private readonly Button btnDeploy;
        private readonly Button btnSettings;
        private readonly Button btnRefresh;
        private readonly Timer timer;
        private bool busy;

        public MainForm()
        {
            Text = "VPS 热点开关 V2";
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            MinimumSize = new Size(720, 620);
            ClientSize = new Size(800, 720);
            StartPosition = FormStartPosition.CenterScreen;

            var rootPanel = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 5,
                Padding = new Padding(10)
            };
            rootPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            rootPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // 标题
            rootPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // 操作
            rootPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // 状态
            rootPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100F)); // 日志
            rootPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // 底部
            Controls.Add(rootPanel);

            // ---- 标题 ----
            var titlePanel = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1 };
            titlePanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            titlePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            var lblTitle = new Label
            {
                Text = "VPS 热点开关 V2",
                Font = new Font("Microsoft YaHei UI", 13F, FontStyle.Bold, GraphicsUnit.Point),
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 0, 12, 0)
            };
            var lblSubtitle = new Label
            {
                Text = "会话期间所有流量（含电脑）走 VPS 出口；隧道断 = 断网（fail-close），绝不回退本地宽带",
                ForeColor = Color.Gray,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(0, 8, 0, 0)
            };
            titlePanel.Controls.Add(lblTitle, 0, 0);
            titlePanel.Controls.Add(lblSubtitle, 1, 0);
            rootPanel.Controls.Add(titlePanel, 0, 0);

            // ---- 操作区 ----
            var actionGroup = new GroupBox { Text = "操作", Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 8, 0, 8) };
            var actionFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                WrapContents = true,
                FlowDirection = FlowDirection.LeftToRight,
                Padding = new Padding(6)
            };

            btnDeploy = MakeButton("一键部署", new Size(110, 42));
            btnDeploy.Click += OnDeployClick;
            actionFlow.Controls.Add(btnDeploy);

            btnSettings = MakeButton("设置", new Size(90, 42));
            btnSettings.Click += OnSettingsClick;
            actionFlow.Controls.Add(btnSettings);

            btnStart = MakeButton("开启热点", new Size(130, 42));
            btnStart.Click += OnStartClick;
            actionFlow.Controls.Add(btnStart);

            btnStop = MakeButton("关闭热点", new Size(130, 42));
            btnStop.Click += OnStopClick;
            actionFlow.Controls.Add(btnStop);

            btnRefresh = MakeButton("刷新状态", new Size(110, 42));
            btnRefresh.Click += OnRefreshClick;
            actionFlow.Controls.Add(btnRefresh);

            chkAuto = new CheckBox
            {
                Text = "自动刷新",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(10, 14, 0, 0)
            };
            actionFlow.Controls.Add(chkAuto);

            lblWorking = new Label
            {
                Text = "",
                ForeColor = Color.FromArgb(230, 140, 20),
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(10, 12, 0, 0),
                Visible = false
            };
            actionFlow.Controls.Add(lblWorking);

            actionGroup.Controls.Add(actionFlow);
            rootPanel.Controls.Add(actionGroup, 0, 1);

            // ---- 状态区 ----
            var statusGroup = new GroupBox { Text = "状态", Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 0, 0, 8) };
            var statusTable = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ColumnCount = 2,
                Padding = new Padding(8)
            };
            statusTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            statusTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

            lblSession = AddStatusRow(statusTable, "会话状态", 0);
            lblCore = AddStatusRow(statusTable, "核心进程", 1);
            lblHotspot = AddStatusRow(statusTable, "移动热点", 2);
            lblEgress = AddStatusRow(statusTable, "手机出口（实测）", 3);
            lblDirect = AddStatusRow(statusTable, "电脑直连出口", 4);
            lblExpected = AddStatusRow(statusTable, "期望出口", 5);
            lblIcs = AddStatusRow(statusTable, "ICS 共享计数", 6);
            lblCoreFile = AddStatusRow(statusTable, "核心程序", 7);
            lblConfig = AddStatusRow(statusTable, "配置", 8);
            lblChecked = AddStatusRow(statusTable, "最近检查", 9);

            statusGroup.Controls.Add(statusTable);
            rootPanel.Controls.Add(statusGroup, 0, 2);

            // ---- 日志区 ----
            var logGroup = new GroupBox { Text = "日志", Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8) };
            txtLog = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(250, 250, 250),
                Font = new Font("Consolas", 9F, FontStyle.Regular, GraphicsUnit.Point)
            };
            logGroup.Controls.Add(txtLog);
            rootPanel.Controls.Add(logGroup, 0, 3);

            // ---- 底部 ----
            var bottomPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                WrapContents = true,
                FlowDirection = FlowDirection.LeftToRight
            };
            var linkOpenDir = new LinkLabel { Text = "打开程序目录", AutoSize = true, Margin = new Padding(0, 6, 12, 0) };
            linkOpenDir.Click += delegate { OpenDir(Program.Root); };
            var linkOpenLogs = new LinkLabel { Text = "打开日志目录", AutoSize = true, Margin = new Padding(0, 6, 12, 0) };
            linkOpenLogs.Click += delegate { OpenDir(Program.LogDir); };
            var linkUninstall = new LinkLabel { Text = "卸载与清理", AutoSize = true, Margin = new Padding(0, 6, 12, 0), LinkColor = Color.Firebrick };
            linkUninstall.Click += OnUninstallClick;
            var lblVersion = new Label
            {
                Text = "v2.0.0 · 会话模式 · 数据保存在本目录",
                ForeColor = Color.Gray,
                AutoSize = true,
                Margin = new Padding(24, 6, 0, 0)
            };
            bottomPanel.Controls.Add(linkOpenDir);
            bottomPanel.Controls.Add(linkOpenLogs);
            bottomPanel.Controls.Add(linkUninstall);
            bottomPanel.Controls.Add(lblVersion);
            rootPanel.Controls.Add(bottomPanel, 0, 4);

            // ---- 定时器（只读刷新，绝不自动开启/关闭） ----
            timer = new Timer { Interval = 1500 };
            timer.Tick += delegate { RefreshStatus(); };
            timer.Start();

            RefreshStatus();
        }

        private static Button MakeButton(string text, Size size)
        {
            return new Button
            {
                Text = text,
                Size = size,
                Margin = new Padding(4),
                UseVisualStyleBackColor = true
            };
        }

        private Label AddStatusRow(TableLayoutPanel table, string name, int row)
        {
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var lblName = new Label
            {
                Text = name,
                AutoSize = true,
                ForeColor = Color.Gray,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 4, 16, 4)
            };
            var lblValue = new Label
            {
                Text = "—",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 4, 0, 4)
            };
            table.Controls.Add(lblName, 0, row);
            table.Controls.Add(lblValue, 1, row);
            return lblValue;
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

        // ---------- 按钮事件 ----------
        private void OnDeployClick(object sender, EventArgs e)
        {
            if (busy) { return; }
            RunAction("-Deploy", "正在部署…（首次会下载核心程序，约 1~4 分钟，请稍候）");
        }

        private void OnSettingsClick(object sender, EventArgs e)
        {
            if (busy) { return; }
            using (var form = new SettingsForm())
            {
                form.ShowDialog(this);
            }
            RefreshStatus();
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
            if (value)
            {
                lblWorking.Text = busyText;
                lblWorking.Visible = true;
                lblSession.Text = busyText;
                lblSession.ForeColor = Color.FromArgb(230, 140, 20);
            }
            else
            {
                lblWorking.Visible = false;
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
                    lblSession.Text = coreAlive ? "运行中" : "运行中（核心已退出，fail-close：手机应已断网）";
                    lblSession.ForeColor = coreAlive ? Color.Green : Color.Firebrick;
                }
                else if (status == "Stopped")
                {
                    lblSession.Text = "Stopped";
                    lblSession.ForeColor = Color.Black;
                }
                else if (status == "CleanupFailed")
                {
                    lblSession.Text = "清理失败（详见日志）";
                    lblSession.ForeColor = Color.Firebrick;
                }
                else if (statePresent)
                {
                    lblSession.Text = "状态文件存在（上次可能异常中断，可点「关闭热点」清理）";
                    lblSession.ForeColor = Color.Firebrick;
                }
                else
                {
                    lblSession.Text = "Stopped";
                    lblSession.ForeColor = Color.Black;
                }

                // 核心进程
                if (coreRunning)
                {
                    lblCore.Text = "运行中 (PID " + corePid + ")";
                    lblCore.ForeColor = Color.Green;
                }
                else
                {
                    lblCore.Text = "未运行";
                    lblCore.ForeColor = Color.Black;
                }

                // 移动热点
                lblHotspot.Text = hotspotActive ? "已开启" : "未开启";
                lblHotspot.ForeColor = hotspotActive ? Color.Green : Color.Black;

                // 手机出口
                lblEgress.Text = string.IsNullOrEmpty(observedEgress) ? "—" : observedEgress;
                if (!string.IsNullOrEmpty(observedEgress) && !string.IsNullOrEmpty(expectedEgress) &&
                    !string.Equals(observedEgress.Trim(), expectedEgress.Trim(), StringComparison.Ordinal))
                {
                    lblEgress.ForeColor = Color.Firebrick;
                }
                else if (!string.IsNullOrEmpty(observedEgress))
                {
                    lblEgress.ForeColor = Color.Green;
                }
                else
                {
                    lblEgress.ForeColor = Color.Black;
                }

                // 电脑直连出口
                lblDirect.Text = string.IsNullOrEmpty(directEgress) ? "—" : directEgress;

                // 期望出口
                lblExpected.Text = string.IsNullOrEmpty(expectedEgress) ? "未配置（请在设置中填写）" : expectedEgress;

                // ICS
                long ics = Program.GetInt(result, "IcsEnabledCount", -1);
                lblIcs.Text = ics < 0 ? "—" : (ics.ToString() + (ics == 0 ? "（会话中应为 0）" : ""));
                lblIcs.ForeColor = (ics > 0) ? Color.Firebrick : Color.Black;

                // 核心程序文件
                lblCoreFile.Text = coreExists ? "已就绪" : "缺失（请先一键部署）";
                lblCoreFile.ForeColor = coreExists ? Color.Black : Color.Firebrick;

                // 配置
                bool configFileExists = File.Exists(Program.ConfigPath);
                lblConfig.Text = configValid ? "有效" : (configFileExists ? "无效或未填完整（点「设置」）" : "未创建（点「设置」填写）");
                lblConfig.ForeColor = configValid ? Color.Green : Color.Firebrick;

                // 最近检查
                string checkedAt = Program.GetStr(result, "CheckedAt") ?? Program.GetStr(result, "FinishedAt");
                lblChecked.Text = string.IsNullOrEmpty(checkedAt) ? "—" : checkedAt;
            }
            catch (Exception ex)
            {
                lblChecked.Text = "刷新异常：" + ex.Message;
            }
        }
    }

    // ============================================================================
    // 设置窗口（用户输入窗口）
    // ============================================================================
    public class SettingsForm : Form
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

        private const string WireGuardExe = @"C:\Program Files\WireGuard\wireguard.exe";

        public SettingsForm()
        {
            Text = "设置（参数只保存在本机 config.json）";
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            MinimumSize = new Size(560, 520);
            ClientSize = new Size(620, 680);
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;

            var tabs = new TabControl { Dock = DockStyle.Top, Height = 560 };
            tabs.TabPages.Add(BuildBasicTab());
            tabs.TabPages.Add(BuildAdvancedTab());
            tabs.TabPages.Add(BuildKeysTab());

            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6) };
            var btnCancel = new Button { Text = "取消", Size = new Size(100, 38), Margin = new Padding(4) };
            btnCancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            var btnSave = new Button { Text = "保存", Size = new Size(100, 38), Margin = new Padding(4) };
            btnSave.Click += OnSaveClick;
            bottom.Controls.Add(btnCancel);
            bottom.Controls.Add(btnSave);

            Controls.Add(tabs);
            Controls.Add(bottom);

            LoadValues();
        }

        // ---------- 基础页 ----------
        private TabPage BuildBasicTab()
        {
            var page = new TabPage("基础");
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
                ForeColor = Color.Gray,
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
            var page = new TabPage("高级");
            var table = NewTable();
            table.RowCount = 13;

            txtDns = AddField(table, 0, "隧道 DNS（逗号分隔）", "经隧道解析，默认 1.1.1.1, 8.8.8.8", false);
            txtMtu = AddField(table, 1, "MTU", "默认 1420", false);
            txtKeepalive = AddField(table, 2, "保活间隔（秒）", "默认 25", false);
            txtInterfaceName = AddField(table, 3, "强制出口网卡（可选）", "留空 = 自动；握手失败时可填物理网卡名（如 WLAN）", false);
            txtGateway = AddField(table, 4, "热点网关", "默认 192.168.137.1", false);
            txtCidr = AddField(table, 5, "热点网段（CIDR）", "fail-close 防火墙封禁范围，默认 192.168.137.0/24", false);
            txtTunAlias = AddField(table, 6, "TUN 网卡名", "默认 VPS-Hotspot-V2-TUN", false);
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
                Margin = new Padding(0, 6, 0, 0)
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
            var page = new TabPage("密钥工具");
            var table = NewTable();
            table.RowCount = 6;

            var lblExplain = new Label
            {
                Text = "用 WireGuard 工具在本机生成密钥对（如果电脑装了 WireGuard）。\r\n" +
                       "没装也没关系：可以在 VPS 上用 wg genkey / wg pubkey 生成，见 wiki。",
                ForeColor = Color.Gray,
                AutoSize = true,
                Dock = DockStyle.Fill
            };
            table.Controls.Add(lblExplain, 0, 0);
            table.SetColumnSpan(lblExplain, 2);

            var btnGen = new Button { Text = "生成本机密钥对", Size = new Size(160, 40), Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 0, 6) };
            btnGen.Click += OnGenKeyClick;
            table.Controls.Add(btnGen, 0, 1);

            txtClientPubKey = AddField(table, 2, "客户端公钥（由此私钥导出）", "填到 VPS 上 wg0.conf 的 [Peer] 段", false);
            txtClientPubKey.ReadOnly = true;

            txtPeerSnippet = AddFieldMultiline(table, 3, "VPS 端 Peer 片段（复制到 VPS）");

            var btnSnippet = new Button { Text = "生成 Peer 片段", Size = new Size(160, 40), Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 0, 6) };
            btnSnippet.Click += OnSnippetClick;
            table.Controls.Add(btnSnippet, 0, 4);

            var btnCopy = new Button { Text = "复制 Peer 片段", Size = new Size(160, 40), Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 0, 6) };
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
        private static TableLayoutPanel NewTable()
        {
            var table = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                AutoScroll = true,
                Padding = new Padding(10)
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
            var lbl = new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 8, 12, 4) };
            var txt = new TextBox
            {
                Dock = DockStyle.Fill,
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = new Padding(0, 6, 0, 4)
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
            txt.Height = 72;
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
                Margin = new Padding(0, 2, 0, 4)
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
