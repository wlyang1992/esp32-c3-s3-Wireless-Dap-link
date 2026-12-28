using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Ports;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WinForms = System.Windows.Forms;

namespace C3DAPLinkTray
{
    internal class SerialSessionControl : Grid
    {
        private readonly TrayApp _app;
        private readonly Action<SerialSessionControl, string> _onTitleChanged;
        private readonly Action<SerialSessionControl> _onPopoutRequested;

        private ComboBox _cmbEndpoint;
        private ComboBox _cmbBaud;
        private Button _btnConn;
        private Button _btnPopout;
        private CheckBox _chkLinuxMode;
        private CheckBox _chkHex;
        private CheckBox _chkGbk;
        private CheckBox _chkTimestamp;
        private CheckBox _chkAutoScroll;
        private TextBox _txtTerm;
        private TextBox _txtSend;
        private ComboBox _cmbLineEnd;
        private TextBlock _lblStats;

        private TcpClient _tcp;
        private NetworkStream _tcpStream;
        private string _activeTcpHost = "";
        private int _activeTcpPort = 0;
        private SerialPort _com;
        private volatile bool _connected = false;
        private Thread _rxThread;
        private long _rxBytes = 0;
        private long _txBytes = 0;
        private readonly List<string> _cmdHistory = new List<string>();
        private int _histIdx = -1;
        private readonly StringBuilder _ansiBuf = new StringBuilder();
        private bool _inEsc = false;
        private bool _inCsi = false;
        private bool _inOsc = false;

        public string SessionTitle { get; private set; }
        public bool IsPoppedOut { get; set; }
        public bool IsConnected { get { return _connected; } }

        private static SolidColorBrush Hex(string hex)
        {
            return (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
        }

        public SerialSessionControl(TrayApp app, ResourceDictionary theme,
            Action<SerialSessionControl, string> onTitleChanged,
            Action<SerialSessionControl> onPopoutRequested)
        {
            _app = app;
            _onTitleChanged = onTitleChanged;
            _onPopoutRequested = onPopoutRequested;
            SessionTitle = "Serial";
            if (theme != null) Resources.MergedDictionaries.Add(theme);

            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            BuildUi();
            RefreshEndpoints();
        }

        private void BuildUi()
        {
            bool isZh = (I18n.CurrentLang == "zh");

            // Row 0: Connection Bar
            var connBar = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var rightBtns = new StackPanel { Orientation = Orientation.Horizontal };
            _btnConn = new Button
            {
                Content = isZh ? "连接" : "Connect",
                Style = (Style)Resources["SuccessBtn"],
                Padding = new Thickness(12, 5, 12, 5),
                Margin = new Thickness(6, 0, 0, 0)
            };
            _btnConn.Click += (s, e) => { if (_connected) Disconnect(); else Connect(); };

            var btnRef = new Button
            {
                Content = "🔄",
                Style = (Style)Resources["SecondaryBtn"],
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(6, 0, 0, 0),
                ToolTip = isZh ? "刷新可用设备串口与 COM 口" : "Refresh TCP & COM ports"
            };
            btnRef.Click += (s, e) => RefreshEndpoints();

            _btnPopout = new Button
            {
                Content = isZh ? "❐ 独立窗口" : "❐ Pop Out",
                Style = (Style)Resources["SecondaryBtn"],
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(6, 0, 0, 0),
                ToolTip = isZh ? "将此串口弹出为独立窗口（可自由拖拽缩放与最大化）" : "Pop out to standalone resizable window"
            };
            _btnPopout.Click += (s, e) => { if (_onPopoutRequested != null) _onPopoutRequested(this); };

            rightBtns.Children.Add(_btnConn);
            rightBtns.Children.Add(btnRef);
            rightBtns.Children.Add(_btnPopout);
            DockPanel.SetDock(rightBtns, Dock.Right);
            connBar.Children.Add(rightBtns);

            var leftInputs = new Grid();
            leftInputs.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            leftInputs.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(108) });

            _cmbEndpoint = new ComboBox { IsEditable = true, Margin = new Thickness(0, 0, 6, 0) };
            _cmbBaud = new ComboBox { IsEditable = true };
            int[] bauds = { 9600, 19200, 38400, 57600, 115200, 230400, 460800, 921600, 1000000, 1500000, 2000000, 2500000 };
            foreach (int b in bauds) _cmbBaud.Items.Add(b.ToString());
            _cmbBaud.Text = "115200";
            _cmbBaud.SelectionChanged += (s, e) =>
            {
                if (_connected && _cmbBaud.SelectedItem != null)
                {
                    int nb;
                    if (int.TryParse(_cmbBaud.SelectedItem.ToString(), out nb) && nb >= 1200)
                        ApplyLiveBaudrate(nb);
                }
            };
            _cmbBaud.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter && _connected)
                {
                    int nb;
                    if (int.TryParse((_cmbBaud.Text ?? "").Trim(), out nb) && nb >= 1200)
                        ApplyLiveBaudrate(nb);
                }
            };
            Grid.SetColumn(_cmbBaud, 1);
            leftInputs.Children.Add(_cmbEndpoint);
            leftInputs.Children.Add(_cmbBaud);
            connBar.Children.Add(leftInputs);
            Children.Add(connBar);

            // Row 1: Mode & Tools Bar
            var toolDock = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            _lblStats = new TextBlock
            {
                Text = "RX: 0 B | TX: 0 B",
                Foreground = Hex("#64748B"),
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(_lblStats, Dock.Right);
            toolDock.Children.Add(_lblStats);

            var tools = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _chkLinuxMode = new CheckBox
            {
                Content = isZh ? "🐧 Linux 交互终端 (直敲键盘/Tab/方向键/Ctrl+C)" : "🐧 Linux Interactive Shell",
                Foreground = Hex("#38BDF8"),
                FontSize = 11.5,
                IsChecked = true,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0),
                ToolTip = isZh ? "开启后点击下方终端区即可像 Xshell 一样直接操作 Linux 命令行（自动过滤 ANSI 颜色码）" : "Type directly into terminal for Linux shell (Tab, Arrows, Ctrl+C, ANSI filter)"
            };
            _chkHex = new CheckBox { Content = "HEX", Foreground = Hex("#CBD5E1"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            _chkGbk = new CheckBox { Content = "GBK", Foreground = Hex("#CBD5E1"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), ToolTip = isZh ? "勾选按 GBK 解码（Keil/STM32 中文日志），不勾选按 UTF-8" : "Decode text as GBK instead of UTF-8" };
            _chkTimestamp = new CheckBox { Content = isZh ? "时间戳" : "Time", Foreground = Hex("#CBD5E1"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            _chkAutoScroll = new CheckBox { Content = isZh ? "滚屏" : "Scroll", Foreground = Hex("#CBD5E1"), FontSize = 11.5, IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };

            var btnCtrlC = new Button { Content = "Ctrl+C", Style = (Style)Resources["DangerBtn"], Padding = new Thickness(8, 3, 8, 3), FontSize = 11, Margin = new Thickness(0, 0, 6, 0), ToolTip = "Send 0x03 (SIGINT)" };
            btnCtrlC.Click += (s, e) => SendRawBytes(new byte[] { 0x03 });

            var btnClear = new Button { Content = isZh ? "清空" : "Clear", Style = (Style)Resources["SecondaryBtn"], Padding = new Thickness(8, 3, 8, 3), FontSize = 11, Margin = new Thickness(0, 0, 6, 0) };
            btnClear.Click += (s, e) => { _txtTerm.Clear(); _rxBytes = 0; _txBytes = 0; UpdateStats(); };

            var btnSave = new Button { Content = isZh ? "保存日志" : "Save Log", Style = (Style)Resources["SecondaryBtn"], Padding = new Thickness(8, 3, 8, 3), FontSize = 11 };
            btnSave.Click += (s, e) => SaveLogToFile();

            tools.Children.Add(_chkLinuxMode);
            tools.Children.Add(_chkHex);
            tools.Children.Add(_chkGbk);
            tools.Children.Add(_chkTimestamp);
            tools.Children.Add(_chkAutoScroll);
            tools.Children.Add(btnCtrlC);
            tools.Children.Add(btnClear);
            tools.Children.Add(btnSave);
            toolDock.Children.Add(tools);
            Grid.SetRow(toolDock, 1);
            Children.Add(toolDock);

            // Row 2: Interactive Terminal Box
            _txtTerm = new TextBox
            {
                Background = Hex("#05080F"),
                Foreground = Hex("#E2E8F0"),
                CaretBrush = Hex("#38BDF8"),
                BorderBrush = Hex("#26334D"),
                BorderThickness = new Thickness(1),
                FontFamily = new FontFamily("Consolas, Cascadia Mono, Courier New"),
                FontSize = 12.5,
                IsReadOnly = true,
                IsReadOnlyCaretVisible = true,
                AcceptsReturn = true,
                AcceptsTab = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                TextWrapping = TextWrapping.NoWrap,
                Padding = new Thickness(8)
            };
            _txtTerm.PreviewKeyDown += OnTermPreviewKeyDown;
            _txtTerm.PreviewTextInput += OnTermPreviewTextInput;
            Grid.SetRow(_txtTerm, 2);
            Children.Add(_txtTerm);

            // Row 3: Command Send Bar
            var sendGrid = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            sendGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            sendGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
            sendGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _txtSend = new TextBox { Style = (Style)Resources["DarkTextBox"], Margin = new Thickness(0, 0, 6, 0), FontFamily = new FontFamily("Consolas") };
            _txtSend.PreviewKeyDown += OnSendBoxKeyDown;

            _cmbLineEnd = new ComboBox { Margin = new Thickness(0, 0, 6, 0) };
            _cmbLineEnd.Items.Add("\\n");
            _cmbLineEnd.Items.Add("\\r\\n");
            _cmbLineEnd.Items.Add("\\r");
            _cmbLineEnd.Items.Add("None");
            _cmbLineEnd.SelectedIndex = 0;
            Grid.SetColumn(_cmbLineEnd, 1);

            var btnSend = new Button { Content = isZh ? "发送" : "Send", Style = (Style)Resources["PrimaryBtn"], Padding = new Thickness(14, 5, 14, 5) };
            btnSend.Click += (s, e) => SendCommandFromBox();
            Grid.SetColumn(btnSend, 2);

            sendGrid.Children.Add(_txtSend);
            sendGrid.Children.Add(_cmbLineEnd);
            sendGrid.Children.Add(btnSend);
            Grid.SetRow(sendGrid, 3);
            Children.Add(sendGrid);
        }

        public void SetPopoutButtonVisible(bool visible)
        {
            if (_btnPopout != null) _btnPopout.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        public void RefreshEndpoints()
        {
            string cur = _cmbEndpoint.Text;
            _cmbEndpoint.Items.Clear();

            // 1. USB S3 COM ports
            var addedComs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var u in _app.UsbDevices)
            {
                if (!string.IsNullOrEmpty(u.ComPort))
                {
                    addedComs.Add(u.ComPort);
                    _cmbEndpoint.Items.Add(string.Format("{0}  [USB S3 {1}]", u.ComPort, u.Serial));
                }
            }
            try
            {
                foreach (string port in SerialPort.GetPortNames())
                {
                    if (addedComs.Add(port))
                        _cmbEndpoint.Items.Add(port + "  [COM]");
                }
            }
            catch { }

            // 2. All saved Wi-Fi devices (UART1 :8080, UART2 :8081, UART3 :8082)
            foreach (var d in _app.Devices)
            {
                string name = string.IsNullOrWhiteSpace(d.Name) ? d.Ip : d.Name;
                _cmbEndpoint.Items.Add(string.Format("{0}:8080  [{1} UART1]", d.Ip, name));
                _cmbEndpoint.Items.Add(string.Format("{0}:8081  [{1} UART2]", d.Ip, name));
                if (name.StartsWith("S3", StringComparison.OrdinalIgnoreCase) || (_app.IsS3 && d.Ip == _app.DeviceIp))
                    _cmbEndpoint.Items.Add(string.Format("{0}:8082  [{1} UART3]", d.Ip, name));
            }

            if (!string.IsNullOrWhiteSpace(cur))
                _cmbEndpoint.Text = cur;
            else if (_cmbEndpoint.Items.Count > 0)
                _cmbEndpoint.SelectedIndex = 0;
        }

        private string ParseTargetToken()
        {
            string raw = (_cmbEndpoint.Text ?? "").Trim();
            int sp = raw.IndexOf(' ');
            return (sp > 0) ? raw.Substring(0, sp).Trim() : raw;
        }

        public void Connect()
        {
            if (_connected) Disconnect();
            string target = ParseTargetToken();
            if (string.IsNullOrWhiteSpace(target)) return;

            int baud = 115200;
            int.TryParse((_cmbBaud.Text ?? "115200").Trim(), out baud);
            if (baud < 1200) baud = 115200;

            bool isCom = target.StartsWith("COM", StringComparison.OrdinalIgnoreCase) && !target.Contains(":");
            try
            {
                if (isCom)
                {
                    _com = new SerialPort(target.ToUpperInvariant(), baud, Parity.None, 8, StopBits.One);
                    _com.ReadTimeout = 200;
                    _com.WriteTimeout = 1000;
                    _com.DtrEnable = true;
                    _com.RtsEnable = true;
                    _com.Open();
                    _connected = true;
                    SessionTitle = target.ToUpperInvariant();
                }
                else
                {
                    string host = target;
                    int port = 8080;
                    int colon = target.LastIndexOf(':');
                    if (colon > 0)
                    {
                        host = target.Substring(0, colon);
                        int.TryParse(target.Substring(colon + 1), out port);
                    }
                    // Sync remote ESP32-C3/S3 hardware UART baudrate before opening TCP stream
                    bool synced = SyncRemoteWifiBaudrate(host, port, baud);
                    int ch = PortToUartChannel(port);
                    if (ch > 0 && !synced)
                        AppendSystemLine(string.Format("[WARN] Failed to sync remote UART{0} to {1} bps", ch, baud));

                    _tcp = new TcpClient();
                    var ar = _tcp.BeginConnect(host, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(2500))
                    {
                        _tcp.Close();
                        _tcp = null;
                        throw new Exception("TCP connect timeout (" + host + ":" + port + ")");
                    }
                    _tcp.EndConnect(ar);
                    _tcp.NoDelay = true;
                    _tcpStream = _tcp.GetStream();
                    _tcpStream.ReadTimeout = 200;
                    _activeTcpHost = host;
                    _activeTcpPort = port;
                    _connected = true;
                    SessionTitle = host + ":" + port;
                }

                _rxBytes = 0;
                _txBytes = 0;
                _inEsc = _inCsi = _inOsc = false;
                UpdateConnButtonUi();
                if (_onTitleChanged != null) _onTitleChanged(this, SessionTitle);
                AppendSystemLine(string.Format("[Connected -> {0} ({1} bps)]", SessionTitle, baud));

                _rxThread = new Thread(RxLoop) { IsBackground = true };
                _rxThread.Start();
            }
            catch (Exception ex)
            {
                Disconnect();
                AppendSystemLine("[ERROR] " + ex.Message);
            }
        }

        public void Disconnect()
        {
            _connected = false;
            try { if (_tcpStream != null) _tcpStream.Close(); } catch { }
            try { if (_tcp != null) _tcp.Close(); } catch { }
            try { if (_com != null && _com.IsOpen) _com.Close(); } catch { }
            try { if (_com != null) _com.Dispose(); } catch { }
            _tcpStream = null;
            _tcp = null;
            _com = null;
            _activeTcpHost = "";
            _activeTcpPort = 0;
            Dispatcher.BeginInvoke(new Action(UpdateConnButtonUi));
        }

        private static int PortToUartChannel(int port)
        {
            if (port == 8080) return 1;
            if (port == 8081) return 2;
            if (port == 8082) return 3;
            return 0;
        }

        private bool SyncRemoteWifiBaudrate(string host, int port, int baud)
        {
            int ch = PortToUartChannel(port);
            if (ch <= 0 || string.IsNullOrWhiteSpace(host)) return false;
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(string.Format("http://{0}/api/baud?ch={1}&value={2}", host, ch, baud));
                req.Method = "POST";
                req.ContentLength = 0;
                req.Timeout = 1500;
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    return resp.StatusCode == HttpStatusCode.OK;
                }
            }
            catch { return false; }
        }

        private void ApplyLiveBaudrate(int baud)
        {
            try
            {
                if (_com != null && _com.IsOpen)
                {
                    _com.BaudRate = baud;
                    AppendSystemLine(string.Format("[Baudrate -> {0} bps]", baud));
                }
                else if (_tcp != null && !string.IsNullOrEmpty(_activeTcpHost))
                {
                    string h = _activeTcpHost;
                    int p = _activeTcpPort;
                    Task.Run(() =>
                    {
                        bool ok = SyncRemoteWifiBaudrate(h, p, baud);
                        AppendSystemLine(ok
                            ? string.Format("[Remote UART{0} Baudrate -> {1} bps]", PortToUartChannel(p), baud)
                            : string.Format("[WARN] Failed to sync remote baudrate ({0} bps)", baud));
                    });
                }
            }
            catch (Exception ex)
            {
                AppendSystemLine("[Baudrate Error] " + ex.Message);
            }
        }

        private void UpdateConnButtonUi()
        {
            bool isZh = (I18n.CurrentLang == "zh");
            _btnConn.Content = _connected ? (isZh ? "断开" : "Disconnect") : (isZh ? "连接" : "Connect");
            _btnConn.Style = (Style)Resources[_connected ? "DangerBtn" : "SuccessBtn"];
            _cmbEndpoint.IsEnabled = !_connected;
            _cmbBaud.IsEnabled = true;
            UpdateStats();
        }

        private void UpdateStats()
        {
            if (_lblStats != null)
                _lblStats.Text = string.Format("RX: {0} B | TX: {1} B", _rxBytes, _txBytes);
        }

        private void RxLoop()
        {
            byte[] buf = new byte[4096];
            while (_connected)
            {
                try
                {
                    int n = 0;
                    if (_com != null && _com.IsOpen)
                    {
                        try { n = _com.Read(buf, 0, buf.Length); }
                        catch (TimeoutException) { continue; }
                    }
                    else if (_tcpStream != null)
                    {
                        try
                        {
                            n = _tcpStream.Read(buf, 0, buf.Length);
                            if (n == 0)
                            {
                                AppendSystemLine("[Remote closed connection]");
                                Disconnect();
                                break;
                            }
                        }
                        catch (IOException) { continue; }
                    }
                    else break;

                    if (n > 0)
                    {
                        _rxBytes += n;
                        byte[] copy = new byte[n];
                        Buffer.BlockCopy(buf, 0, copy, 0, n);
                        Dispatcher.BeginInvoke(new Action(() => RenderIncoming(copy)));
                    }
                }
                catch (Exception ex)
                {
                    if (_connected)
                    {
                        AppendSystemLine("[Disconnected: " + ex.Message + "]");
                        Disconnect();
                    }
                    break;
                }
            }
        }

        private void RenderIncoming(byte[] data)
        {
            if (_chkHex.IsChecked == true)
            {
                var sb = new StringBuilder(data.Length * 3);
                if (_chkTimestamp.IsChecked == true)
                    sb.AppendFormat("[{0:HH:mm:ss.fff}] ", DateTime.Now);
                for (int i = 0; i < data.Length; i++)
                    sb.AppendFormat("{0:X2} ", data[i]);
                if (_chkTimestamp.IsChecked == true) sb.AppendLine();
                AppendToTerminal(sb.ToString());
            }
            else
            {
                Encoding enc = (_chkGbk != null && _chkGbk.IsChecked == true) ? Encoding.GetEncoding("GBK") : Encoding.UTF8;
                string raw = enc.GetString(data);
                string clean = (_chkLinuxMode.IsChecked == true) ? FilterAnsiAndControl(raw) : raw.Replace("\0", "");
                if (_chkTimestamp.IsChecked == true && clean.Contains("\n"))
                {
                    string ts = string.Format("\n[{0:HH:mm:ss.fff}] ", DateTime.Now);
                    clean = clean.Replace("\n", ts);
                }
                if (clean.Length > 0) AppendToTerminal(clean);
            }
            UpdateStats();
        }

        private string FilterAnsiAndControl(string s)
        {
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (_inOsc)
                {
                    if (c == '\x07' || c == '\\') _inOsc = false;
                    continue;
                }
                if (_inCsi)
                {
                    if ((c >= '@' && c <= '~')) _inCsi = false;
                    continue;
                }
                if (_inEsc)
                {
                    _inEsc = false;
                    if (c == '[') { _inCsi = true; continue; }
                    if (c == ']') { _inOsc = true; continue; }
                    continue;
                }
                if (c == '\x1b') { _inEsc = true; continue; }
                if (c == '\0' || c == '\x07') continue;
                if (c == '\b')
                {
                    // Visual backspace handling for interactive Linux shell (in-place edit so scroll never jumps to top)
                    if (sb.Length > 0) sb.Length--;
                    else
                    {
                        int len = _txtTerm.Text.Length;
                        if (len > 0 && _txtTerm.Text[len - 1] != '\n')
                        {
                            _txtTerm.IsReadOnly = false;
                            _txtTerm.Select(len - 1, 1);
                            _txtTerm.SelectedText = "";
                            _txtTerm.IsReadOnly = true;
                            _txtTerm.CaretIndex = _txtTerm.Text.Length;
                            if (_chkAutoScroll.IsChecked == true) _txtTerm.ScrollToEnd();
                        }
                    }
                    continue;
                }
                if (c == '\r')
                {
                    // BusyBox ash at 80-column boundary emits " \r" (xenl wrap trick);
                    // strip the synthetic wrap space so long commands don't show a phantom space.
                    bool nextIsLf = (i + 1 < s.Length && s[i + 1] == '\n');
                    if (!nextIsLf)
                    {
                        if (sb.Length > 0 && sb[sb.Length - 1] == ' ')
                        {
                            sb.Length--;
                        }
                        else if (sb.Length == 0 && _txtTerm.Text.Length > 0 && _txtTerm.Text[_txtTerm.Text.Length - 1] == ' ')
                        {
                            int len = _txtTerm.Text.Length;
                            _txtTerm.IsReadOnly = false;
                            _txtTerm.Select(len - 1, 1);
                            _txtTerm.SelectedText = "";
                            _txtTerm.IsReadOnly = true;
                            _txtTerm.CaretIndex = _txtTerm.Text.Length;
                        }
                    }
                    continue;
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        private void AppendToTerminal(string text)
        {
            if (_txtTerm.Text.Length > 200000)
            {
                _txtTerm.Text = _txtTerm.Text.Substring(_txtTerm.Text.Length - 120000);
            }
            _txtTerm.AppendText(text);
            if (_chkAutoScroll.IsChecked == true)
            {
                _txtTerm.CaretIndex = _txtTerm.Text.Length;
                _txtTerm.ScrollToEnd();
            }
        }

        private void AppendSystemLine(string msg)
        {
            Dispatcher.BeginInvoke(new Action(() => AppendToTerminal("\n" + msg + "\n")));
        }

        public void SendRawBytes(byte[] data)
        {
            if (!_connected || data == null || data.Length == 0) return;
            try
            {
                if (_com != null && _com.IsOpen) _com.Write(data, 0, data.Length);
                else if (_tcpStream != null) _tcpStream.Write(data, 0, data.Length);
                _txBytes += data.Length;
                Dispatcher.BeginInvoke(new Action(UpdateStats));
            }
            catch (Exception ex)
            {
                AppendSystemLine("[TX Error: " + ex.Message + "]");
                Disconnect();
            }
        }

        private void OnTermPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!_connected || _chkLinuxMode.IsChecked != true) return;

            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            if (ctrl)
            {
                if (e.Key == Key.C)
                {
                    // If user selected text to copy, allow normal Ctrl+C copy; otherwise send SIGINT 0x03 to Linux!
                    if (_txtTerm.SelectionLength > 0) return;
                    SendRawBytes(new byte[] { 0x03 });
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.V)
                {
                    try
                    {
                        string clip = Clipboard.GetText();
                        if (!string.IsNullOrEmpty(clip))
                            SendRawBytes(Encoding.UTF8.GetBytes(clip.Replace("\r\n", "\r")));
                    }
                    catch { }
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.D) { SendRawBytes(new byte[] { 0x04 }); e.Handled = true; return; }
                if (e.Key == Key.Z) { SendRawBytes(new byte[] { 0x1A }); e.Handled = true; return; }
                if (e.Key == Key.L) { SendRawBytes(new byte[] { 0x0C }); e.Handled = true; return; }
                return;
            }

            switch (e.Key)
            {
                case Key.Space:  SendRawBytes(new byte[] { 0x20 }); e.Handled = true; break;
                case Key.Enter:  SendRawBytes(new byte[] { 0x0D }); e.Handled = true; break;
                case Key.Back:   SendRawBytes(new byte[] { 0x08 }); e.Handled = true; break;
                case Key.Tab:    SendRawBytes(new byte[] { 0x09 }); e.Handled = true; break;
                case Key.Escape: SendRawBytes(new byte[] { 0x1B }); e.Handled = true; break;
                case Key.Up:     SendRawBytes(new byte[] { 0x1B, 0x5B, 0x41 }); e.Handled = true; break;
                case Key.Down:   SendRawBytes(new byte[] { 0x1B, 0x5B, 0x42 }); e.Handled = true; break;
                case Key.Right:  SendRawBytes(new byte[] { 0x1B, 0x5B, 0x43 }); e.Handled = true; break;
                case Key.Left:   SendRawBytes(new byte[] { 0x1B, 0x5B, 0x44 }); e.Handled = true; break;
                case Key.Home:   SendRawBytes(new byte[] { 0x1B, 0x5B, 0x48 }); e.Handled = true; break;
                case Key.End:    SendRawBytes(new byte[] { 0x1B, 0x5B, 0x46 }); e.Handled = true; break;
                case Key.Delete: SendRawBytes(new byte[] { 0x1B, 0x5B, 0x33, 0x7E }); e.Handled = true; break;
            }
        }

        private void OnTermPreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            if (!_connected || _chkLinuxMode.IsChecked != true) return;
            if (!string.IsNullOrEmpty(e.Text))
            {
                SendRawBytes(Encoding.UTF8.GetBytes(e.Text));
                e.Handled = true;
            }
        }

        private void OnSendBoxKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                SendCommandFromBox();
                e.Handled = true;
            }
            else if (e.Key == Key.Up && _cmdHistory.Count > 0)
            {
                if (_histIdx < 0) _histIdx = _cmdHistory.Count - 1;
                else if (_histIdx > 0) _histIdx--;
                _txtSend.Text = _cmdHistory[_histIdx];
                _txtSend.CaretIndex = _txtSend.Text.Length;
                e.Handled = true;
            }
            else if (e.Key == Key.Down && _cmdHistory.Count > 0)
            {
                if (_histIdx >= 0 && _histIdx < _cmdHistory.Count - 1)
                {
                    _histIdx++;
                    _txtSend.Text = _cmdHistory[_histIdx];
                    _txtSend.CaretIndex = _txtSend.Text.Length;
                }
                else
                {
                    _histIdx = -1;
                    _txtSend.Clear();
                }
                e.Handled = true;
            }
        }

        private void SendCommandFromBox()
        {
            string txt = _txtSend.Text;
            if (!string.IsNullOrEmpty(txt))
            {
                if (_cmdHistory.Count == 0 || _cmdHistory[_cmdHistory.Count - 1] != txt)
                    _cmdHistory.Add(txt);
                _histIdx = -1;
            }
            string le = "";
            if (_cmbLineEnd.SelectedIndex == 0) le = "\n";
            else if (_cmbLineEnd.SelectedIndex == 1) le = "\r\n";
            else if (_cmbLineEnd.SelectedIndex == 2) le = "\r";

            SendRawBytes(Encoding.UTF8.GetBytes(txt + le));
            _txtSend.Clear();
        }

        private void SaveLogToFile()
        {
            using (var sfd = new WinForms.SaveFileDialog())
            {
                sfd.Filter = "Text Log (*.txt)|*.txt|All Files (*.*)|*.*";
                sfd.FileName = string.Format("serial_{0}_{1:yyyyMMdd_HHmmss}.txt",
                    Regex.Replace(SessionTitle ?? "log", @"[^A-Za-z0-9_-]", "_"), DateTime.Now);
                if (sfd.ShowDialog() == WinForms.DialogResult.OK)
                {
                    File.WriteAllText(sfd.FileName, _txtTerm.Text, Encoding.UTF8);
                }
            }
        }
    }

    internal class SerialPopoutWindow : Window
    {
        private readonly SerialSessionControl _session;
        private readonly Action<SerialSessionControl> _onDockBack;

        public SerialPopoutWindow(SerialSessionControl session, Action<SerialSessionControl> onDockBack)
        {
            _session = session;
            _onDockBack = onDockBack;
            Title = "Serial Monitor - " + session.SessionTitle;
            Width = 820;
            Height = 560;
            MinWidth = 480;
            MinHeight = 320;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.CanResize;
            Background = (SolidColorBrush)new BrushConverter().ConvertFromString("#0B1120");
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI");
            try
            {
                string icoPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "esp32.ico");
                if (File.Exists(icoPath))
                    Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri(icoPath, UriKind.Absolute));
            }
            catch { }

            _session.IsPoppedOut = true;
            _session.SetPopoutButtonVisible(false);

            var host = new Border { Padding = new Thickness(10), Child = _session };
            Content = host;

            Closing += (s, e) =>
            {
                host.Child = null;
                _session.IsPoppedOut = false;
                _session.SetPopoutButtonVisible(true);
                if (_onDockBack != null) _onDockBack(_session);
            };
        }
    }
}
