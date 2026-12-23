using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace C3DAPLinkTray
{
    [StructLayout(LayoutKind.Sequential)]
    public struct ProxyConfig
    {
        public byte enable_vendor_command;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void OnProxyDisconnectCallback([MarshalAs(UnmanagedType.LPStr)] string msg);

    internal static class ElaphureNative
    {
        private const string DllName = "elaphureLinkProxy.dll";

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int el_proxy_init();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern int el_proxy_start_with_address(string address);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void el_proxy_stop();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void el_proxy_set_on_disconnect_callback(OnProxyDisconnectCallback cb);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void el_proxy_change_config(ref ProxyConfig config);
    }

    public class TrayApp : ApplicationContext
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private readonly Control _uiInvoker;
        private readonly NotifyIcon _trayIcon;
        private readonly ToolStripMenuItem _statusItem;
        private readonly ToolStripMenuItem _autoStartItem;
        private readonly Icon _iconConnected;
        private readonly Icon _iconDisconnected;
        private readonly IntPtr _hIconConnected;
        private readonly IntPtr _hIconDisconnected;
        private readonly string _configPath;
        private const string AutoStartRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AutoStartValueName = "C3DAPLinkTray";

        // 必须保持委托引用，防止被 GC 回收导致原生回调崩溃
        private readonly OnProxyDisconnectCallback _disconnectCallback;

        private string _deviceIp = "192.168.50.242";
        private volatile bool _isConnected = false;
        private volatile bool _running = true;
        private volatile bool _forceReconnect = false;
        private bool _lastUiConnected = false;
        private string _lastUiStatus = "";
        private readonly object _proxyLock = new object();

        public TrayApp()
        {
            // 强制在主 UI 线程创建真实 Win32 句柄，彻底杜绝后台线程非法操作 NotifyIcon 导致 explorer.exe 崩溃
            _uiInvoker = new Control();
            var unusedHandle = _uiInvoker.Handle;

            _configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.txt");
            LoadConfig();

            _hIconConnected = CreateEsp32HIcon(Color.FromArgb(34, 197, 94));      // 绿色：已连接
            _hIconDisconnected = CreateEsp32HIcon(Color.FromArgb(239, 68, 68));   // 红色：断线/重连中
            _iconConnected = Icon.FromHandle(_hIconConnected);
            _iconDisconnected = Icon.FromHandle(_hIconDisconnected);

            _statusItem = new ToolStripMenuItem("状态: 正在初始化...") { Enabled = false };

            var baudMenu1 = BuildBaudMenu("串口 1 波特率 (8080)", 1);
            var baudMenu2 = BuildBaudMenu("串口 2 波特率 (8081)", 2);

            _autoStartItem = new ToolStripMenuItem("开机自启")
            {
                CheckOnClick = true,
                Checked = IsAutoStartEnabled()
            };
            _autoStartItem.Click += (s, e) => ToggleAutoStart(_autoStartItem.Checked);

            var menu = new ContextMenuStrip();
            menu.Items.Add(_statusItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(baudMenu1);
            menu.Items.Add(baudMenu2);
            menu.Items.Add("一键复位目标板 (nRESET)", null, (s, e) => ResetTarget());
            menu.Items.Add("配置硬件管脚...", null, (s, e) => PromptPinConfig());
            menu.Items.Add("打开网页控制台", null, (s, e) => OpenWebConsole());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("搜索局域网设备...", null, (s, e) => PromptDiscoverDevices());
            menu.Items.Add("修改设备 IP...", null, (s, e) => PromptChangeIp());
            menu.Items.Add("立即重连", null, (s, e) => TriggerReconnect());
            menu.Items.Add(_autoStartItem);
            menu.Items.Add("打开 Keil 驱动目录", null, (s, e) => OpenDriverFolder());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出", null, (s, e) => ExitApp());

            _trayIcon = new NotifyIcon
            {
                Icon = _iconDisconnected,
                Text = "ESP32-C3 Wireless DAPLink (连接中...)",
                ContextMenuStrip = menu,
                Visible = true
            };
            _trayIcon.DoubleClick += (s, e) => OpenWebConsole();

            // 初始化 elaphureLinkProxy 核心库
            _disconnectCallback = OnProxyDisconnected;
            try
            {
                ElaphureNative.el_proxy_init();
                ElaphureNative.el_proxy_set_on_disconnect_callback(_disconnectCallback);
                var cfg = new ProxyConfig { enable_vendor_command = 1 };
                ElaphureNative.el_proxy_change_config(ref cfg);
            }
            catch (Exception ex)
            {
                MessageBox.Show("初始化 elaphureLinkProxy.dll 失败:\n" + ex.Message,
                    "C3 Wireless DAPLink", MessageBoxButtons.OK, MessageBoxIcon.Error);
                ExitApp();
                return;
            }

            // 启动后台自动重连守护线程
            var guardThread = new Thread(ReconnectLoop) { IsBackground = true };
            guardThread.Start();

            ShowBalloon("ESP32-C3 Wireless DAPLink", "已在右下角托盘静默运行，正在自动连接 " + _deviceIp);
        }

        private void LoadConfig()
        {
            try
            {
                if (File.Exists(_configPath))
                {
                    string ip = File.ReadAllText(_configPath).Trim();
                    if (!string.IsNullOrWhiteSpace(ip))
                    {
                        _deviceIp = ip;
                    }
                }
            }
            catch { }
        }

        private void SaveConfig()
        {
            try
            {
                File.WriteAllText(_configPath, _deviceIp);
            }
            catch { }
        }

        private void OnProxyDisconnected(string msg)
        {
            _isConnected = false;
            UpdateUiState(false, "已断开，2 秒后自动重连...");
        }

        private void ReconnectLoop()
        {
            while (_running)
            {
                if (_forceReconnect)
                {
                    _forceReconnect = false;
                    lock (_proxyLock)
                    {
                        try { ElaphureNative.el_proxy_stop(); } catch { }
                        _isConnected = false;
                    }
                }

                if (!_isConnected)
                {
                    UpdateUiState(false, "正在连接 " + _deviceIp + " ...");
                    int ret = -1;
                    lock (_proxyLock)
                    {
                        try
                        {
                            var cfg = new ProxyConfig { enable_vendor_command = 1 };
                            ElaphureNative.el_proxy_change_config(ref cfg);
                            ret = ElaphureNative.el_proxy_start_with_address(_deviceIp);
                        }
                        catch
                        {
                            ret = -1;
                        }
                    }

                    if (ret == 0)
                    {
                        _isConnected = true;
                        UpdateUiState(true, "已连接: " + _deviceIp);
                    }
                    else
                    {
                        _isConnected = false;
                        UpdateUiState(false, "等待设备上线 (" + _deviceIp + ")...");
                    }
                }

                for (int i = 0; i < 20 && _running && !_forceReconnect; i++)
                {
                    Thread.Sleep(100);
                }
            }
        }

        private void UpdateUiState(bool connected, string statusText)
        {
            if (!_running) return;
            try
            {
                if (_uiInvoker.InvokeRequired)
                {
                    _uiInvoker.BeginInvoke(new Action(() => UpdateUiState(connected, statusText)));
                    return;
                }
                // 状态未变化时直接跳过，避免反复向 explorer.exe 发送 Shell_NotifyIcon IPC 消息
                if (connected == _lastUiConnected && statusText == _lastUiStatus)
                {
                    return;
                }
                if (connected != _lastUiConnected)
                {
                    _trayIcon.Icon = connected ? _iconConnected : _iconDisconnected;
                    _lastUiConnected = connected;
                }
                _lastUiStatus = statusText;
                string tip = "C3 DAPLink - " + statusText;
                _trayIcon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
                _statusItem.Text = statusText;
            }
            catch { }
        }

        private void TriggerReconnect()
        {
            _forceReconnect = true;
        }

        private ToolStripMenuItem BuildBaudMenu(string title, int ch)
        {
            var menu = new ToolStripMenuItem(title);
            int[] commonBauds = {
                9600, 19200, 38400, 57600,
                115200, 230400, 460800, 500000,
                921600, 1000000, 1500000, 2000000
            };
            foreach (int b in commonBauds)
            {
                int baudVal = b;
                string label = baudVal >= 1000000
                    ? string.Format("{0} bps ({1:0.#}M)", baudVal, baudVal / 1000000.0)
                    : string.Format("{0} bps", baudVal);
                menu.DropDownItems.Add(label, null, (s, e) => SetBaudrate(ch, baudVal));
            }
            menu.DropDownItems.Add(new ToolStripSeparator());
            menu.DropDownItems.Add("自定义波特率...", null, (s, e) => PromptCustomBaudrate(ch));
            return menu;
        }

        private void PromptCustomBaudrate(int ch)
        {
            using (var form = new Form())
            {
                form.Text = string.Format("串口 {0} 自定义波特率", ch);
                form.Width = 300;
                form.Height = 145;
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.StartPosition = FormStartPosition.CenterScreen;
                form.MaximizeBox = false;
                form.MinimizeBox = false;

                var label = new Label { Left = 16, Top = 15, Width = 250, Text = "请输入波特率 (9600 ~ 2000000):" };
                var box = new TextBox { Left = 16, Top = 38, Width = 250, Text = "115200" };
                var okBtn = new Button { Text = "应用", Left = 176, Top = 70, Width = 90, DialogResult = DialogResult.OK };
                form.Controls.Add(label);
                form.Controls.Add(box);
                form.Controls.Add(okBtn);
                form.AcceptButton = okBtn;

                if (form.ShowDialog() == DialogResult.OK)
                {
                    int baud;
                    if (int.TryParse(box.Text.Trim(), out baud) && baud >= 9600 && baud <= 2000000)
                    {
                        SetBaudrate(ch, baud);
                    }
                    else
                    {
                        ShowBalloon("输入无效", "请输入 9600 ~ 2000000 之间的整数");
                    }
                }
            }
        }

        private void SetBaudrate(int ch, int baud)
        {
            Task.Run(() =>
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(string.Format("http://{0}/api/baud?ch={1}&value={2}", _deviceIp, ch, baud));
                    req.Method = "POST";
                    req.Timeout = 2000;
                    using (var resp = req.GetResponse()) { }
                    ShowBalloon("串口 " + ch + " 波特率已切换", "当前硬件波特率: " + baud + " bps (已掉电保存)");
                }
                catch (Exception ex)
                {
                    ShowBalloon("切换失败", "无法连接设备网页接口: " + ex.Message);
                }
            });
        }

        private void ResetTarget()
        {
            Task.Run(() =>
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(string.Format("http://{0}/api/reset", _deviceIp));
                    req.Method = "POST";
                    req.Timeout = 2000;
                    using (var resp = req.GetResponse()) { }
                    ShowBalloon("目标板复位", "已发送 nRESET 硬件复位脉冲 (50ms)");
                }
                catch (Exception ex)
                {
                    ShowBalloon("复位失败", "无法连接设备: " + ex.Message);
                }
            });
        }

        private void OpenWebConsole()
        {
            try
            {
                Process.Start("http://" + _deviceIp);
            }
            catch { }
        }

        private void OpenDriverFolder()
        {
            try
            {
                string driverDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "driver");
                if (Directory.Exists(driverDir))
                {
                    Process.Start("explorer.exe", driverDir);
                }
                else
                {
                    ShowBalloon("未找到驱动目录", "目录不存在: " + driverDir);
                }
            }
            catch { }
        }

        private bool IsAutoStartEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(AutoStartRegPath, false))
                {
                    if (key == null) return false;
                    var val = key.GetValue(AutoStartValueName) as string;
                    return !string.IsNullOrWhiteSpace(val);
                }
            }
            catch
            {
                return false;
            }
        }

        private void ToggleAutoStart(bool enable)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(AutoStartRegPath, true))
                {
                    if (key == null) return;
                    if (enable)
                    {
                        string exePath = Application.ExecutablePath;
                        key.SetValue(AutoStartValueName, "\"" + exePath + "\"");
                        ShowBalloon("开机自启已开启", "下次开机将自动在托盘静默运行");
                    }
                    else
                    {
                        key.DeleteValue(AutoStartValueName, false);
                        ShowBalloon("开机自启已关闭", "已取消开机自动启动");
                    }
                }
            }
            catch (Exception ex)
            {
                _autoStartItem.Checked = IsAutoStartEnabled();
                ShowBalloon("设置开机自启失败", ex.Message);
            }
        }

        private static int ParseJsonInt(string json, string key, int fallback)
        {
            var m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*(-?\\d+)");
            int v;
            return (m.Success && int.TryParse(m.Groups[1].Value, out v)) ? v : fallback;
        }

        private bool FetchPinsFromDevice(out int[] vals, out string errMsg)
        {
            vals = new int[7];
            errMsg = null;
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(string.Format("http://{0}/api/pins", _deviceIp));
                req.Method = "GET";
                req.Timeout = 2000;
                using (var resp = req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream()))
                {
                    string json = sr.ReadToEnd();
                    int u1tx = ParseJsonInt(json, "u1tx", -1);
                    int u1rx = ParseJsonInt(json, "u1rx", -1);
                    int nrst = ParseJsonInt(json, "nrst", -1);
                    int clk  = ParseJsonInt(json, "clk",  -1);
                    int dio  = ParseJsonInt(json, "dio",  -1);
                    int u2tx = ParseJsonInt(json, "u2tx", -1);
                    int u2rx = ParseJsonInt(json, "u2rx", -1);
                    if (u1tx < 0 || u1rx < 0 || nrst < 0 || clk < 0 || dio < 0 || u2tx < 0 || u2rx < 0)
                    {
                        errMsg = "设备返回的管脚数据不完整，请确认 C3 已烧录最新固件。";
                        return false;
                    }
                    vals = new[] { u1tx, u1rx, nrst, clk, dio, u2tx, u2rx };
                    return true;
                }
            }
            catch (Exception ex)
            {
                errMsg = "无法从设备 (" + _deviceIp + ") 读取管脚配置，请确认设备已在线（绿点）且已烧录最新固件。\n\n详情: " + ex.Message;
                return false;
            }
        }

        private void PromptPinConfig()
        {
            int[] initVals;
            string errMsg;
            if (!FetchPinsFromDevice(out initVals, out errMsg))
            {
                MessageBox.Show(errMsg, "读取管脚失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            int[] allowedPins = { 0, 1, 2, 3, 4, 5, 6, 7, 10, 20, 21 };
            string[] labels = {
                "串口 1 TX (端口 8080):",
                "串口 1 RX (端口 8080):",
                "SWD nRESET (复位):",
                "SWD SWCLK (时钟):",
                "SWD SWDIO (数据):",
                "串口 2 TX (端口 8081):",
                "串口 2 RX (端口 8081):"
            };
            var combos = new ComboBox[7];

            using (var form = new Form())
            {
                form.Text = "ESP32-C3 硬件管脚配置";
                form.Width = 345;
                form.Height = 365;
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.StartPosition = FormStartPosition.CenterScreen;
                form.MaximizeBox = false;
                form.MinimizeBox = false;

                var header = new Label
                {
                    Left = 18,
                    Top = 12,
                    Width = 300,
                    ForeColor = Color.FromArgb(2, 132, 199),
                    Text = "当前设备: " + _deviceIp + "（已从 C3 实时读取）"
                };
                form.Controls.Add(header);

                for (int i = 0; i < 7; i++)
                {
                    int y = 40 + i * 34;
                    var lbl = new Label { Left = 18, Top = y + 4, Width = 165, Text = labels[i] };
                    var cb = new ComboBox
                    {
                        Left = 188,
                        Top = y,
                        Width = 115,
                        DropDownStyle = ComboBoxStyle.DropDownList
                    };
                    foreach (int p in allowedPins)
                    {
                        cb.Items.Add("GPIO " + p);
                    }
                    int idx = Array.IndexOf(allowedPins, initVals[i]);
                    cb.SelectedIndex = idx >= 0 ? idx : 0;
                    combos[i] = cb;
                    form.Controls.Add(lbl);
                    form.Controls.Add(cb);
                }

                var reloadBtn = new Button { Text = "重新读取", Left = 18, Top = 286, Width = 90 };
                reloadBtn.Click += (s, e) =>
                {
                    int[] fresh;
                    string err;
                    if (FetchPinsFromDevice(out fresh, out err))
                    {
                        for (int i = 0; i < 7; i++)
                        {
                            int idx = Array.IndexOf(allowedPins, fresh[i]);
                            combos[i].SelectedIndex = idx >= 0 ? idx : 0;
                        }
                    }
                    else
                    {
                        MessageBox.Show(err, "重新读取失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                };

                var saveBtn = new Button { Text = "保存并重启 C3", Left = 183, Top = 286, Width = 120 };
                saveBtn.Click += (s, e) =>
                {
                    int[] picked = new int[7];
                    var used = new HashSet<int>();
                    for (int i = 0; i < 7; i++)
                    {
                        picked[i] = allowedPins[combos[i].SelectedIndex];
                        if (!used.Add(picked[i]))
                        {
                            MessageBox.Show("管脚冲突！GPIO " + picked[i] + " 被重复分配给了多个功能，请修改。",
                                "管脚冲突", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            return;
                        }
                    }

                    try
                    {
                        string url = string.Format(
                            "http://{0}/api/pins?u1tx={1}&u1rx={2}&nrst={3}&clk={4}&dio={5}&u2tx={6}&u2rx={7}",
                            _deviceIp, picked[0], picked[1], picked[2], picked[3], picked[4], picked[5], picked[6]);
                        var req = (HttpWebRequest)WebRequest.Create(url);
                        req.Method = "POST";
                        req.Timeout = 2500;
                        using (var resp = req.GetResponse())
                        using (var sr = new StreamReader(resp.GetResponseStream()))
                        {
                            string body = sr.ReadToEnd();
                            if (body.Contains("\"ok\":true"))
                            {
                                ShowBalloon("管脚已保存", "C3 正在重启并按新管脚重新初始化，稍后自动重连...");
                                form.DialogResult = DialogResult.OK;
                                form.Close();
                            }
                            else
                            {
                                MessageBox.Show("设备拒绝了该管脚配置，请检查是否有非法/冲突引脚。",
                                    "保存失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show("发送管脚配置失败:\n" + ex.Message,
                            "网络错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                };

                form.Controls.Add(reloadBtn);
                form.Controls.Add(saveBtn);
                form.AcceptButton = saveBtn;
                form.ShowDialog();
            }
        }

        private List<string[]> DiscoverDevicesInLan()
        {
            var found = new Dictionary<string, string[]>();
            var targets = new List<Tuple<IPAddress, IPAddress>>(); // (localIP, subnetBroadcast)

            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up ||
                        ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                        continue;

                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask == null)
                            continue;
                        byte[] ipBytes = ua.Address.GetAddressBytes();
                        byte[] maskBytes = ua.IPv4Mask.GetAddressBytes();
                        byte[] bcastBytes = new byte[4];
                        for (int i = 0; i < 4; i++)
                            bcastBytes[i] = (byte)(ipBytes[i] | ~maskBytes[i]);
                        targets.Add(Tuple.Create(ua.Address, new IPAddress(bcastBytes)));
                    }
                }
            }
            catch { }

            if (targets.Count == 0)
            {
                targets.Add(Tuple.Create(IPAddress.Any, IPAddress.Broadcast));
            }

            byte[] probe = Encoding.ASCII.GetBytes("C3DAP_DISCOVER");
            var tasks = new List<Task>();
            var foundLock = new object();

            foreach (var item in targets)
            {
                var localIp = item.Item1;
                var bcastIp = item.Item2;
                tasks.Add(Task.Run(() =>
                {
                    try
                    {
                        using (var udp = new UdpClient(new IPEndPoint(localIp, 0)))
                        {
                            udp.EnableBroadcast = true;
                            udp.Client.ReceiveTimeout = 250;
                            var epSubnet = new IPEndPoint(bcastIp, 3241);
                            var epGlobal = new IPEndPoint(IPAddress.Broadcast, 3241);

                            udp.Send(probe, probe.Length, epSubnet);
                            udp.Send(probe, probe.Length, epGlobal);
                            Thread.Sleep(80);
                            udp.Send(probe, probe.Length, epSubnet);

                            var sw = Stopwatch.StartNew();
                            while (sw.ElapsedMilliseconds < 1000)
                            {
                                try
                                {
                                    var remote = new IPEndPoint(IPAddress.Any, 0);
                                    byte[] data = udp.Receive(ref remote);
                                    string text = Encoding.UTF8.GetString(data);
                                    if (text.StartsWith("C3DAP_HERE|"))
                                    {
                                        string[] parts = text.Split('|');
                                        if (parts.Length >= 4)
                                        {
                                            lock (foundLock)
                                            {
                                                found[parts[1]] = new[] { parts[1], parts[2], parts[3] };
                                            }
                                        }
                                    }
                                }
                                catch (SocketException) { }
                            }
                        }
                    }
                    catch { }
                }));
            }

            try { Task.WaitAll(tasks.ToArray(), 1500); } catch { }
            return new List<string[]>(found.Values);
        }

        private void PromptDiscoverDevices()
        {
            using (var form = new Form())
            {
                form.Text = "搜索局域网 ESP32-C3 设备";
                form.Width = 420;
                form.Height = 290;
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.StartPosition = FormStartPosition.CenterScreen;
                form.MaximizeBox = false;
                form.MinimizeBox = false;

                var info = new Label { Left = 16, Top = 12, Width = 375, Text = "正在搜索局域网内在线的 ESP32-C3 DAPLink..." };
                var listBox = new ListBox { Left = 16, Top = 38, Width = 372, Height = 160 };
                var scanBtn = new Button { Text = "重新搜索", Left = 16, Top = 208, Width = 95 };
                var connBtn = new Button { Text = "连接选中设备", Left = 268, Top = 208, Width = 120, Enabled = false };
                var ips = new List<string>();

                Action doScan = () =>
                {
                    scanBtn.Enabled = false;
                    connBtn.Enabled = false;
                    listBox.Items.Clear();
                    ips.Clear();
                    info.Text = "正在广播搜索局域网设备 (约 1 秒)...";
                    Task.Run(() =>
                    {
                        var devices = DiscoverDevicesInLan();
                        form.BeginInvoke(new Action(() =>
                        {
                            if (devices.Count == 0)
                            {
                                info.Text = "未发现设备（请确认 C3 已烧录最新固件且与电脑在同一局域网）";
                            }
                            else
                            {
                                info.Text = "发现 " + devices.Count + " 台设备，双击或选中后点连接：";
                                foreach (var d in devices)
                                {
                                    ips.Add(d[0]);
                                    string mark = (d[0] == _deviceIp) ? " [当前]" : "";
                                    listBox.Items.Add(string.Format("{0}  |  ID: {1}  |  Wi-Fi: {2}{3}", d[0], d[1], d[2], mark));
                                }
                                listBox.SelectedIndex = 0;
                                connBtn.Enabled = true;
                            }
                            scanBtn.Enabled = true;
                        }));
                    });
                };

                Action applySelected = () =>
                {
                    int idx = listBox.SelectedIndex;
                    if (idx >= 0 && idx < ips.Count)
                    {
                        _deviceIp = ips[idx];
                        SaveConfig();
                        TriggerReconnect();
                        ShowBalloon("已切换设备", "正在连接新设备: " + _deviceIp);
                        form.DialogResult = DialogResult.OK;
                        form.Close();
                    }
                };

                scanBtn.Click += (s, e) => doScan();
                connBtn.Click += (s, e) => applySelected();
                listBox.DoubleClick += (s, e) => applySelected();
                form.Shown += (s, e) => doScan();

                form.Controls.Add(info);
                form.Controls.Add(listBox);
                form.Controls.Add(scanBtn);
                form.Controls.Add(connBtn);
                form.ShowDialog();
            }
        }

        private void PromptChangeIp()
        {
            using (var form = new Form())
            {
                form.Text = "修改 ESP32-C3 设备 IP";
                form.Width = 320;
                form.Height = 145;
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.StartPosition = FormStartPosition.CenterScreen;
                form.MaximizeBox = false;
                form.MinimizeBox = false;

                var label = new Label { Left = 16, Top = 15, Width = 270, Text = "请输入 ESP32-C3 的局域网 IP 地址:" };
                var box = new TextBox { Left = 16, Top = 38, Width = 270, Text = _deviceIp };
                var okBtn = new Button { Text = "保存并重连", Left = 186, Top = 70, Width = 100, DialogResult = DialogResult.OK };
                form.Controls.Add(label);
                form.Controls.Add(box);
                form.Controls.Add(okBtn);
                form.AcceptButton = okBtn;

                if (form.ShowDialog() == DialogResult.OK)
                {
                    string newIp = box.Text.Trim();
                    if (!string.IsNullOrWhiteSpace(newIp))
                    {
                        _deviceIp = newIp;
                        SaveConfig();
                        TriggerReconnect();
                    }
                }
            }
        }

        private void ShowBalloon(string title, string text)
        {
            if (!_running) return;
            try
            {
                if (_uiInvoker.InvokeRequired)
                {
                    _uiInvoker.BeginInvoke(new Action(() => ShowBalloon(title, text)));
                    return;
                }
                _trayIcon.BalloonTipTitle = title;
                _trayIcon.BalloonTipText = text;
                _trayIcon.ShowBalloonTip(2000);
            }
            catch { }
        }

        private void ExitApp()
        {
            _running = false;
            lock (_proxyLock)
            {
                try { ElaphureNative.el_proxy_stop(); } catch { }
            }
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            if (_iconConnected != null) _iconConnected.Dispose();
            if (_iconDisconnected != null) _iconDisconnected.Dispose();
            if (_hIconConnected != IntPtr.Zero) DestroyIcon(_hIconConnected);
            if (_hIconDisconnected != IntPtr.Zero) DestroyIcon(_hIconDisconnected);
            if (_uiInvoker != null) _uiInvoker.Dispose();
            Application.Exit();
        }

        private static IntPtr CreateEsp32HIcon(Color statusColor)
        {
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                // 1. 两侧金色排针引脚（ESP32 开发板/芯片特征）
                using (var pinBrush = new SolidBrush(Color.FromArgb(234, 179, 8)))
                {
                    for (int i = 0; i < 5; i++)
                    {
                        int y = 5 + i * 5;
                        g.FillRectangle(pinBrush, 1, y, 4, 2);   // 左侧引脚
                        g.FillRectangle(pinBrush, 27, y, 4, 2);  // 右侧引脚
                    }
                }

                // 2. 深色 PCB / 芯片主体
                using (var pcbBrush = new SolidBrush(Color.FromArgb(15, 23, 42)))
                using (var pcbBorder = new Pen(Color.FromArgb(71, 85, 105), 1.5f))
                {
                    g.FillRectangle(pcbBrush, 5, 2, 22, 28);
                    g.DrawRectangle(pcbBorder, 5, 2, 22, 28);
                }

                // 3. 顶部银色 Type-C / 金属屏蔽壳质感
                using (var metalBrush = new SolidBrush(Color.FromArgb(148, 163, 184)))
                {
                    g.FillRectangle(metalBrush, 10, 1, 12, 4);
                }

                // 4. 芯片中央银灰金属盖框
                using (var chipBrush = new SolidBrush(Color.FromArgb(30, 41, 59)))
                using (var chipPen = new Pen(Color.FromArgb(148, 163, 184), 1.2f))
                {
                    g.FillRectangle(chipBrush, 8, 8, 16, 16);
                    g.DrawRectangle(chipPen, 8, 8, 16, 16);
                }

                // 5. 中央状态指示（绿=已连 / 红=重连中）+ 无线电波弧
                using (var statusBrush = new SolidBrush(statusColor))
                using (var wavePen = new Pen(statusColor, 2.0f))
                {
                    g.DrawArc(wavePen, 10, 10, 12, 12, 215, 110);
                    g.FillEllipse(statusBrush, 13, 16, 6, 6);
                }

                // 6. 底部白色陶瓷天线小条（SuperMini 灵魂特征！）
                using (var antBrush = new SolidBrush(Color.FromArgb(226, 232, 240)))
                {
                    g.FillRectangle(antBrush, 11, 26, 10, 2);
                }

                return bmp.GetHicon();
            }
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            bool createdNew;
            using (var mutex = new Mutex(true, "C3DAPLinkTray_SingleInstance_Mutex", out createdNew))
            {
                if (!createdNew)
                {
                    return; // 防止重复双开
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayApp());
            }
        }
    }
}
