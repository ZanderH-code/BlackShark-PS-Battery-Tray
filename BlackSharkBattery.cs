using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

// CoreAudio COM interfaces for checking whether audio is currently playing
[Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"), ComImport]
class MMDeviceEnumeratorCom {}

[Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceEnumerator {
    int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);
    int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
}

[Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDevice {
    int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
}

[Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioMeterInformation {
    int GetPeakValue(out float pfPeak);
}

class BlackSharkBatteryApp : ApplicationContext
{
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool DestroyIcon(IntPtr hIcon);

    private NotifyIcon notifyIcon;
    private ToolStripMenuItem statusItem;
    private ToolStripMenuItem autoStartItem;
    private Timer timer;
    private IntPtr currentIconHandle = IntPtr.Zero;

    private readonly string selfPath = Application.ExecutablePath;
    private readonly string exePath;
    private readonly string startupLnk;

    private int lastLevel = -1;
    private string lastStatus = "";
    private string lastVoltage = "";
    private string lastSuccessTime = "";

    // Concurrency & cooldown protection to prevent locking up the 1532:1014 dongle
    private bool isQuerying = false;
    private DateTime lastQueryUtc = DateTime.MinValue;
    private const int CooldownSeconds = 10;

    public BlackSharkBatteryApp()
    {
        exePath = Path.Combine(Path.GetDirectoryName(selfPath), "headsetcontrol.exe");
        startupLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "BlackSharkBatteryTray.lnk");

        notifyIcon = new NotifyIcon();
        var menu = new ContextMenuStrip();

        statusItem = new ToolStripMenuItem("正在读取电量...") { Enabled = false };
        var refreshItem = new ToolStripMenuItem("立即刷新", null, (s, e) => UpdateTray(true));
        autoStartItem = new ToolStripMenuItem("开机自动启动")
        {
            CheckOnClick = true,
            Checked = File.Exists(startupLnk)
        };
        autoStartItem.Click += ToggleAutoStart;

        var exitItem = new ToolStripMenuItem("退出", null, (s, e) => ExitApp());

        menu.Items.Add(statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(refreshItem);
        menu.Items.Add(autoStartItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);

        notifyIcon.ContextMenuStrip = menu;
        notifyIcon.MouseClick += (s, e) =>
        {
            if (e.Button == MouseButtons.Left) UpdateTray(true);
        };

        SetIcon("--", Color.FromArgb(255, 110, 110, 110), Color.White);
        notifyIcon.Text = "BlackShark V2 Pro: 正在读取...";
        notifyIcon.Visible = true;

        UpdateTray(false);

        timer = new Timer { Interval = 120000 }; // 2 minutes
        timer.Tick += (s, e) => UpdateTray(false);
        timer.Start();
    }

    private bool IsAudioPlaying()
    {
        try
        {
            var enumerator = (IMMDeviceEnumerator)(new MMDeviceEnumeratorCom());
            IMMDevice dev;
            if (enumerator.GetDefaultAudioEndpoint(0, 0, out dev) != 0 || dev == null) return false;
            Guid iid = typeof(IAudioMeterInformation).GUID;
            object meterObj;
            if (dev.Activate(ref iid, 23, IntPtr.Zero, out meterObj) != 0 || meterObj == null) return false;
            var meter = (IAudioMeterInformation)meterObj;
            float peak = 0f;
            meter.GetPeakValue(out peak);
            return peak > 0.0005f;
        }
        catch
        {
            return false;
        }
    }

    private async void UpdateTray(bool isManual)
    {
        if (!File.Exists(exePath))
        {
            SetIcon("!", Color.FromArgb(255, 220, 53, 69), Color.White);
            notifyIcon.Text = "未找到 headsetcontrol.exe\n请将其放在同目录下";
            statusItem.Text = "错误: 同目录缺少 headsetcontrol.exe";
            return;
        }

        if (isQuerying) return;

        var elapsed = (DateTime.UtcNow - lastQueryUtc).TotalSeconds;
        if (elapsed < CooldownSeconds) return;

        if (IsAudioPlaying())
        {
            if (lastLevel >= 0)
            {
                string voltStr = string.IsNullOrEmpty(lastVoltage) ? "" : " (" + lastVoltage + ")";
                notifyIcon.Text = string.Format("BlackShark V2 Pro: {0}% (播放中跳过)\n上次读取 {1}", lastLevel, lastSuccessTime);
                statusItem.Text = string.Format("电量: {0}% (播放中已跳过，上次 {1}){2}", lastLevel, lastSuccessTime, voltStr);
            }
            else
            {
                notifyIcon.Text = "BlackShark V2 Pro: 音频播放中\n暂停声音后自动读取";
                statusItem.Text = "状态: 音频播放中，暂不查询以防断音";
            }
            return;
        }

        isQuerying = true;
        lastQueryUtc = DateTime.UtcNow;

        int level = -1;
        string status = "";
        string voltage = "";
        bool deviceFound = false;

        await Task.Run(() =>
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = "-b",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using (var proc = Process.Start(psi))
                {
                    string output = proc.StandardOutput.ReadToEnd();
                    proc.WaitForExit(5000);

                    deviceFound = Regex.IsMatch(output, @"Found\s+[1-9]\d*\s+supported device");

                    var mStatus = Regex.Match(output, @"Status:\s*(\S+)");
                    if (mStatus.Success) status = mStatus.Groups[1].Value;

                    var mLevel = Regex.Match(output, @"Level:\s*(\d+)%");
                    if (mLevel.Success) level = int.Parse(mLevel.Groups[1].Value);

                    var mVolt = Regex.Match(output, @"Voltage:\s*(\d+\s*mV)");
                    if (mVolt.Success) voltage = mVolt.Groups[1].Value;
                }
            }
            catch { }
        });

        isQuerying = false;

        string now = DateTime.Now.ToString("HH:mm");
        string iconText;
        Color bgColor;

        if (level >= 0)
        {
            lastLevel = level;
            lastStatus = status;
            lastVoltage = voltage;
            lastSuccessTime = now;

            iconText = level.ToString();
            string stateText = GetStateText(level, status, out bgColor);
            string voltStr = string.IsNullOrEmpty(voltage) ? "" : " (" + voltage + ")";
            notifyIcon.Text = string.Format("BlackShark V2 Pro: {0}% {1}\n更新于 {2}", level, stateText, now);
            statusItem.Text = string.Format("电量: {0}% ({1}){2}", level, stateText, voltStr);
        }
        else if (deviceFound && lastLevel >= 0)
        {
            iconText = lastLevel.ToString();
            GetStateText(lastLevel, lastStatus, out bgColor);
            string voltStr = string.IsNullOrEmpty(lastVoltage) ? "" : " (" + lastVoltage + ")";
            notifyIcon.Text = string.Format("BlackShark V2 Pro: {0}% (缓存)\n上次读取 {1}", lastLevel, lastSuccessTime);
            statusItem.Text = string.Format("电量: {0}% (忙/休眠，上次 {1}){2}", lastLevel, lastSuccessTime, voltStr);
        }
        else
        {
            if (!deviceFound)
            {
                lastLevel = -1;
            }
            iconText = "--";
            bgColor = Color.FromArgb(255, 110, 110, 110);
            notifyIcon.Text = string.Format("BlackShark V2 Pro: 未连接/休眠\n检查于 {0}", now);
            statusItem.Text = string.Format("状态: 未连接或休眠 ({0})", now);
        }

        SetIcon(iconText, bgColor, Color.White);
    }

    private string GetStateText(int level, string status, out Color bgColor)
    {
        if (status == "BATTERY_CHARGING")
        {
            bgColor = Color.FromArgb(255, 0, 120, 215);
            return "充电中";
        }
        if (level <= 20)
        {
            bgColor = Color.FromArgb(255, 220, 53, 69);
            return "低电量";
        }
        if (level <= 45)
        {
            bgColor = Color.FromArgb(255, 230, 145, 0);
            return "正常";
        }
        bgColor = Color.FromArgb(255, 34, 177, 76);
        return "正常";
    }

    private void SetIcon(string text, Color bg, Color fg)
    {
        int size = 32;
        using (var bmp = new Bitmap(size, size))
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);

            using (var brush = new SolidBrush(bg))
                g.FillEllipse(brush, 1, 1, size - 2, size - 2);

            float fontSize = text.Length >= 3 ? 10.5f : 13.5f;
            using (var font = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var textBrush = new SolidBrush(fg))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.DrawString(text, font, textBrush, new RectangleF(0, 1, size, size), sf);
            }

            IntPtr hIcon = bmp.GetHicon();
            Icon newIcon = Icon.FromHandle(hIcon);
            IntPtr oldHandle = currentIconHandle;
            notifyIcon.Icon = newIcon;
            currentIconHandle = hIcon;
            if (oldHandle != IntPtr.Zero) DestroyIcon(oldHandle);
        }
    }

    private void ToggleAutoStart(object sender, EventArgs e)
    {
        try
        {
            if (autoStartItem.Checked)
            {
                Type t = Type.GetTypeFromProgID("WScript.Shell");
                dynamic wsh = Activator.CreateInstance(t);
                var sc = wsh.CreateShortcut(startupLnk);
                sc.TargetPath = selfPath;
                sc.WorkingDirectory = Path.GetDirectoryName(selfPath);
                sc.Save();
            }
            else if (File.Exists(startupLnk))
            {
                File.Delete(startupLnk);
            }
        }
        catch { }
    }

    private void ExitApp()
    {
        timer.Stop();
        notifyIcon.Visible = false;
        notifyIcon.Dispose();
        if (currentIconHandle != IntPtr.Zero) DestroyIcon(currentIconHandle);
        ExitThread();
    }

    [STAThread]
    static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new BlackSharkBatteryApp());
    }
}
