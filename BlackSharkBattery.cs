using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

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

static class NativeHid
{
    public const int DIGCF_PRESENT = 0x00000002;
    public const int DIGCF_DEVICEINTERFACE = 0x00000010;
    public const uint GENERIC_READ = 0x80000000;
    public const uint FILE_SHARE_READ = 0x00000001;
    public const uint FILE_SHARE_WRITE = 0x00000002;
    public const uint OPEN_EXISTING = 3;

    [StructLayout(LayoutKind.Sequential)]
    public struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    public struct SP_DEVICE_INTERFACE_DETAIL_DATA
    {
        public int cbSize;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 1024)]
        public string DevicePath;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HIDD_ATTRIBUTES
    {
        public int Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [DllImport("hid.dll", SetLastError = true)]
    public static extern void HidD_GetHidGuid(out Guid hidGuid);

    [DllImport("hid.dll", SetLastError = true)]
    public static extern bool HidD_GetAttributes(SafeFileHandle hidDeviceObject, ref HIDD_ATTRIBUTES attributes);

    [DllImport("hid.dll", SetLastError = true)]
    public static extern bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    public static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    public static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);

    [DllImport("setupapi.dll", SetLastError = true)]
    public static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, int flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    public static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, int memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Auto)]
    public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, ref SP_DEVICE_INTERFACE_DETAIL_DATA deviceInterfaceDetailData, int deviceInterfaceDetailDataSize, out int requiredSize, IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    public static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    public static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    public static string FindDevicePath(ushort vid, ushort pid, ushort usagePage, ushort usage, out int inputReportLen)
    {
        inputReportLen = 64;
        Guid hidGuid;
        HidD_GetHidGuid(out hidGuid);

        IntPtr devInfo = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (devInfo == IntPtr.Zero || devInfo == new IntPtr(-1)) return null;

        try
        {
            var ifaceData = new SP_DEVICE_INTERFACE_DATA();
            ifaceData.cbSize = Marshal.SizeOf(ifaceData);

            for (int i = 0; SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref hidGuid, i, ref ifaceData); i++)
            {
                var detail = new SP_DEVICE_INTERFACE_DETAIL_DATA();
                detail.cbSize = IntPtr.Size == 8 ? 8 : 4 + Marshal.SystemDefaultCharSize;
                int reqSize;
                if (!SetupDiGetDeviceInterfaceDetail(devInfo, ref ifaceData, ref detail, Marshal.SizeOf(detail), out reqSize, IntPtr.Zero))
                    continue;

                using (var handle = CreateFile(detail.DevicePath, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero))
                {
                    if (handle.IsInvalid) continue;
                    var attr = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf(typeof(HIDD_ATTRIBUTES)) };
                    if (!HidD_GetAttributes(handle, ref attr)) continue;
                    if (attr.VendorID != vid || attr.ProductID != pid) continue;

                    IntPtr preparsed;
                    if (!HidD_GetPreparsedData(handle, out preparsed)) continue;
                    try
                    {
                        HIDP_CAPS caps;
                        if (HidP_GetCaps(preparsed, out caps) == 0x00110000) // HIDP_STATUS_SUCCESS
                        {
                            if (caps.UsagePage == usagePage && caps.Usage == usage)
                            {
                                inputReportLen = caps.InputReportByteLength > 0 ? caps.InputReportByteLength : 64;
                                return detail.DevicePath;
                            }
                        }
                    }
                    finally
                    {
                        HidD_FreePreparsedData(preparsed);
                    }
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfo);
        }
        return null;
    }
}

class BlackSharkBatteryApp : ApplicationContext
{
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool DestroyIcon(IntPtr hIcon);

    private const ushort RAZER_VID = 0x1532;
    private const ushort BLACKSHARK_PS_PID = 0x1014;
    private const ushort VENDOR_USAGE_PAGE = 0xFF00;
    private const ushort VENDOR_USAGE = 0x0001;

    private NotifyIcon notifyIcon;
    private ToolStripMenuItem statusItem;
    private ToolStripMenuItem modeItem;
    private ToolStripMenuItem autoStartItem;
    private IntPtr currentIconHandle = IntPtr.Zero;
    private SynchronizationContext uiContext;

    private readonly string selfPath = Application.ExecutablePath;
    private readonly string exePath;
    private readonly string cachePath;
    private readonly string logPath;
    private readonly string startupLnk;
    private readonly object logLock = new object();

    private int currentLevel = -1;
    private bool isCharging = false;
    private string lastVoltage = "";
    private string lastUpdateTime = "";
    private string lastSource = "";
    private bool hasFreshReading = false;
    private System.Windows.Forms.Timer initTimer;

    private volatile bool running = true;
    private SafeFileHandle activeHidHandle = null;
    private Thread hidThread;

    // Manual query cooldown
    private bool isQuerying = false;
    private DateTime lastQueryUtc = DateTime.MinValue;
    private const int CooldownSeconds = 10;

    public BlackSharkBatteryApp()
    {
        uiContext = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        string baseDir = Path.GetDirectoryName(selfPath);
        exePath = Path.Combine(baseDir, "headsetcontrol.exe");
        cachePath = Path.Combine(baseDir, "last_battery.txt");
        logPath = Path.Combine(baseDir, "battery.log");
        startupLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "BlackSharkBatteryTray.lnk");

        Log("App started (v2.2.0)");
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        notifyIcon = new NotifyIcon();
        var menu = new ContextMenuStrip();

        statusItem = new ToolStripMenuItem("正在监听耳机推送...") { Enabled = false };
        modeItem = new ToolStripMenuItem("模式: 纯被动 HID 监听 (零断音)") { Enabled = false };
        var refreshItem = new ToolStripMenuItem("手动读取一次 (需静音)", null, (s, e) => ManualQueryOnce());
        var restartDongleItem = new ToolStripMenuItem("重启 2.4G 接收器 (恢复声音)", null, (s, e) => RestartDongle());
        var openLogItem = new ToolStripMenuItem("查看日志 (battery.log)", null, (s, e) => OpenLogFile());
        autoStartItem = new ToolStripMenuItem("开机自动启动")
        {
            CheckOnClick = true,
            Checked = File.Exists(startupLnk)
        };
        autoStartItem.Click += ToggleAutoStart;

        var exitItem = new ToolStripMenuItem("退出", null, (s, e) => ExitApp());

        menu.Items.Add(statusItem);
        menu.Items.Add(modeItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(refreshItem);
        menu.Items.Add(restartDongleItem);
        menu.Items.Add(openLogItem);
        menu.Items.Add(autoStartItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);

        notifyIcon.ContextMenuStrip = menu;
        notifyIcon.MouseClick += (s, e) =>
        {
            if (e.Button == MouseButtons.Left) ManualQueryOnce();
        };

        SetIcon("--", Color.FromArgb(255, 110, 110, 110), Color.White);
        notifyIcon.Text = "BlackShark V2 Pro: 等待电量推送...";
        LoadCachedBattery();
        notifyIcon.Visible = true;

        // Start passive HID listener thread (never switches dongle mode, zero audio interruption)
        hidThread = new Thread(HidListenerLoop) { IsBackground = true };
        hidThread.Start();

        // One-time initial read: if audio is playing at startup, wait until the first silent gap,
        // read ONCE, then stop this timer permanently.
        initTimer = new System.Windows.Forms.Timer { Interval = 5000 };
        initTimer.Tick += (s, e) =>
        {
            if (hasFreshReading)
            {
                initTimer.Stop();
                return;
            }
            if (!IsAudioPlaying())
            {
                ManualQueryOnce();
            }
        };
        initTimer.Start();

        ManualQueryOnce();
    }

    private void LoadCachedBattery()
    {
        try
        {
            if (!File.Exists(cachePath)) return;
            string[] parts = File.ReadAllText(cachePath).Trim().Split('|');
            int lvl;
            if (parts.Length >= 2 && int.TryParse(parts[0], out lvl) && lvl >= 0 && lvl <= 100)
            {
                currentLevel = lvl;
                lastUpdateTime = parts[1];
                lastSource = "上次记录";
                RefreshTrayUI(false);
            }
        }
        catch { }
    }

    private void SaveCachedBattery()
    {
        try
        {
            if (currentLevel >= 0)
                File.WriteAllText(cachePath, currentLevel + "|" + lastUpdateTime);
        }
        catch { }
    }

    private void Log(string msg)
    {
        try
        {
            lock (logLock)
            {
                if (File.Exists(logPath) && new FileInfo(logPath).Length > 1024 * 1024)
                {
                    File.WriteAllText(logPath, "");
                }
                File.AppendAllText(logPath, string.Format("[{0}] {1}{2}", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), msg, Environment.NewLine));
            }
        }
        catch { }
    }

    private void OpenLogFile()
    {
        try
        {
            if (!File.Exists(logPath)) File.WriteAllText(logPath, "");
            Process.Start("notepad.exe", logPath);
        }
        catch { }
    }

    private async void RestartDongle()
    {
        Log("User requested 2.4G dongle restart");
        try
        {
            // Release HID handle first so PnP restart is clean
            try { if (activeHidHandle != null && !activeHidHandle.IsClosed) activeHidHandle.Close(); } catch { }

            await Task.Run(() =>
            {
                // Find the connected USB\VID_1532&PID_1014 composite device instance ID and restart it
                string cmd = "$d = Get-PnpDevice -Status OK | Where-Object { $_.InstanceId -match '^USB\\\\VID_1532&PID_1014\\\\' } | Select-Object -First 1; if ($d) { pnputil /restart-device $d.InstanceId }";
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -Command \"" + cmd + "\"",
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (var p = Process.Start(psi))
                {
                    if (p != null) p.WaitForExit(10000);
                }
            });
            Log("2.4G dongle restart command completed");
        }
        catch (Exception ex)
        {
            Log("2.4G dongle restart cancelled/failed: " + ex.Message);
        }
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        Log("System PowerModeChanged: " + e.Mode);
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        Log("System SessionSwitch: " + e.Reason);
    }

    private void HidListenerLoop()
    {
        bool wasConnected = false;
        while (running)
        {
            int reportLen;
            string path = NativeHid.FindDevicePath(RAZER_VID, BLACKSHARK_PS_PID, VENDOR_USAGE_PAGE, VENDOR_USAGE, out reportLen);
            if (path == null)
            {
                if (wasConnected)
                {
                    Log("HID dongle disconnected (device not found)");
                    wasConnected = false;
                }
                uiContext.Post(_ => OnDongleDisconnected(), null);
                Thread.Sleep(3000);
                continue;
            }

            try
            {
                using (var handle = NativeHid.CreateFile(path, NativeHid.GENERIC_READ, NativeHid.FILE_SHARE_READ | NativeHid.FILE_SHARE_WRITE, IntPtr.Zero, NativeHid.OPEN_EXISTING, 0, IntPtr.Zero))
                {
                    if (handle.IsInvalid)
                    {
                        Log("HID CreateFile failed (err=" + Marshal.GetLastWin32Error() + ")");
                        Thread.Sleep(3000);
                        continue;
                    }
                    activeHidHandle = handle;
                    if (!wasConnected)
                    {
                        Log("HID dongle opened (reportLen=" + reportLen + ")");
                        wasConnected = true;
                    }

                    using (var fs = new FileStream(handle, FileAccess.Read, reportLen, false))
                    {
                        byte[] buf = new byte[reportLen];
                        while (running)
                        {
                            int n = fs.Read(buf, 0, buf.Length);
                            if (n <= 0)
                            {
                                Log("HID read returned " + n + " (stream ended)");
                                break;
                            }
                            ParseHidReport(buf, n);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (running) Log("HID listener exception: " + ex.Message);
            }
            finally
            {
                activeHidHandle = null;
            }

            if (running) Thread.Sleep(2000);
        }
    }

    // Matches Razer BlackShark V2 Pro PS customer frames:
    // 02 0e 50 49 08 .. .. .. .. .. 04 00 <id> <dir> 01 <value>
    // id 0x21 = battery percent (0..100)
    // id 0x2a = charge state (0=no charger, 1=charging, 2=full)
    private void ParseHidReport(byte[] report, int len)
    {
        if (len < 16) return;
        if (report[0] != 0x02) return;
        int validLen = Math.Min(len, 2 + report[1]);
        if (validLen < 16) return;
        if (report[2] != 0x50 || report[3] != 0x49) return; // "PI"
        if (report[4] != 0x08) return; // FRAME_CUSTOM
        if (report[10] != 0x04 || report[11] != 0x00) return;
        if (report[13] != 0x01 && report[13] != 0x02) return; // REPLY or NOTIFY
        if (report[14] != 0x01) return;

        byte id = report[12];
        byte val = report[15];

        if (id == 0x21 && val <= 100)
        {
            Log(string.Format("HID Push: Battery={0}% (dir={1})", val, report[13]));
            uiContext.Post(_ =>
            {
                currentLevel = val;
                hasFreshReading = true;
                if (initTimer != null) initTimer.Stop();
                lastUpdateTime = DateTime.Now.ToString("HH:mm");
                lastSource = "HID 实时推送";
                RefreshTrayUI(true);
            }, null);
        }
        else if (id == 0x2a && val <= 2)
        {
            string csName = val == 1 ? "Charging" : (val == 2 ? "Full" : "Discharging");
            Log(string.Format("HID Push: ChargeState={0} ({1}, dir={2})", val, csName, report[13]));
            uiContext.Post(_ =>
            {
                isCharging = (val == 1);
                lastUpdateTime = DateTime.Now.ToString("HH:mm");
                lastSource = "HID 实时推送";
                RefreshTrayUI(false);
            }, null);
        }
    }

    private void OnDongleDisconnected()
    {
        if (currentLevel != -1)
        {
            currentLevel = -1;
            isCharging = false;
            lastVoltage = "";
            SetIcon("--", Color.FromArgb(255, 110, 110, 110), Color.White);
            notifyIcon.Text = "BlackShark V2 Pro: 接收器未连接";
            statusItem.Text = "状态: 2.4G 接收器未连接";
        }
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

    private async void ManualQueryOnce()
    {
        if (!File.Exists(exePath)) return;
        if (isQuerying) return;
        if ((DateTime.UtcNow - lastQueryUtc).TotalSeconds < CooldownSeconds) return;
        if (IsAudioPlaying()) return;

        isQuerying = true;
        lastQueryUtc = DateTime.UtcNow;

        int level = -1;
        string status = "";
        string voltage = "";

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

        if (level >= 0)
        {
            Log(string.Format("HeadsetControl Query: Level={0}%, Status={1}, Voltage={2}", level, status, voltage));
            currentLevel = level;
            hasFreshReading = true;
            if (initTimer != null) initTimer.Stop();
            isCharging = (status == "BATTERY_CHARGING");
            lastVoltage = voltage;
            lastUpdateTime = DateTime.Now.ToString("HH:mm");
            lastSource = "初始读取";
            RefreshTrayUI(true);
        }
        else
        {
            Log(string.Format("HeadsetControl Query: Unavailable (Status={0})", string.IsNullOrEmpty(status) ? "NONE" : status));
        }
    }

    private void RefreshTrayUI(bool saveCache)
    {
        if (currentLevel < 0) return;
        if (saveCache) SaveCachedBattery();

        Color bgColor;
        string stateText;
        if (isCharging)
        {
            bgColor = Color.FromArgb(255, 0, 120, 215);
            stateText = "充电中";
        }
        else if (currentLevel <= 20)
        {
            bgColor = Color.FromArgb(255, 220, 53, 69);
            stateText = "低电量";
        }
        else if (currentLevel <= 45)
        {
            bgColor = Color.FromArgb(255, 230, 145, 0);
            stateText = "正常";
        }
        else
        {
            bgColor = Color.FromArgb(255, 34, 177, 76);
            stateText = "正常";
        }

        string voltStr = string.IsNullOrEmpty(lastVoltage) ? "" : " (" + lastVoltage + ")";
        notifyIcon.Text = string.Format("BlackShark V2 Pro: {0}% {1}\n{2} {3}", currentLevel, stateText, lastSource, lastUpdateTime);
        statusItem.Text = string.Format("电量: {0}% ({1}){2} [{3}]", currentLevel, stateText, voltStr, lastUpdateTime);
        SetIcon(currentLevel.ToString(), bgColor, Color.White);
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
        Log("App exiting");
        running = false;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        if (initTimer != null) initTimer.Stop();
        try { if (activeHidHandle != null && !activeHidHandle.IsClosed) activeHidHandle.Close(); } catch { }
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
