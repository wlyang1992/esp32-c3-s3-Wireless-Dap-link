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

    internal static class I18n
    {
        public static string CurrentLang = "en";

        private static readonly Dictionary<string, Dictionary<string, string>> Dict =
            new Dictionary<string, Dictionary<string, string>>
        {
            { "en", new Dictionary<string, string>
            {
                { "init", "Status: Initializing..." },
                { "connecting", "Connecting to {0}..." },
                { "connected", "Connected: {0}" },
                { "waiting", "Waiting for device ({0})..." },
                { "disconnected", "Disconnected, reconnecting in 2s..." },
                { "uart1_baud", "UART 1 Baudrate (8080)" },
                { "uart2_baud", "UART 2 Baudrate (8081)" },
                { "custom_baud", "Custom Baudrate..." },
                { "reset_target", "Reset Target (nRESET)" },
                { "pyocd_flash", "Flash Firmware (pyOCD)..." },
                { "mode_menu", "Work Mode" },
                { "mode_keil", "Keil Mode (elaphureLink)" },
                { "mode_pyocd", "pyOCD Mode (Flash / GDB :3333)" },
                { "keil_dir", "Set Keil Root Directory..." },
                { "gdb_running", "pyOCD Mode :3333 ({0})" },
                { "pin_config", "Configure GPIO Pins..." },
                { "web_console", "Open Web Console" },
                { "discover", "Search LAN Devices..." },
                { "switch_dev", "Switch ESP32-C3 Device" },
                { "change_ip", "Set Device IP..." },
                { "reconnect", "Reconnect Now" },
                { "autostart", "Start with Windows" },
                { "vendor_fast", "FlashOS Fast Mode (0x88)" },
                { "driver_dir", "Install / Update Keil Driver..." },
                { "language", "Language" },
                { "exit", "Exit" },
                { "started_title", "ESP32-C3 Wireless DAPLink" },
                { "started_msg", "Running in system tray. Connecting to {0}" },
                { "baud_ok_title", "UART {0} Baudrate Updated" },
                { "baud_ok_msg", "Hardware baudrate: {0} bps (saved to NVS)" },
                { "baud_fail_title", "Baudrate Update Failed" },
                { "reset_ok_title", "Target Reset" },
                { "reset_ok_msg", "Sent nRESET pulse (50ms)" },
                { "reset_fail_title", "Reset Failed" },
                { "net_err", "Cannot reach device: {0}" },
                { "autostart_on_title", "Auto-Start Enabled" },
                { "autostart_on_msg", "Will launch silently in tray on Windows startup" },
                { "autostart_off_title", "Auto-Start Disabled" },
                { "autostart_off_msg", "Removed from Windows startup" },
                { "autostart_err", "Failed to change auto-start" },
                { "driver_missing", "Driver folder not found: {0}" },
                { "custom_baud_title", "UART {0} Custom Baudrate" },
                { "custom_baud_prompt", "Enter baudrate (9600 ~ 2500000):" },
                { "apply", "Apply" },
                { "invalid_input", "Invalid Input" },
                { "invalid_baud_msg", "Please enter an integer between 9600 and 2500000" },
                { "discover_title", "Search LAN ESP32-C3 Devices" },
                { "discover_scanning", "Broadcasting UDP discovery (approx. 1s)..." },
                { "discover_none", "No devices found (ensure C3 is online on the same LAN)" },
                { "discover_found", "Found {0} device(s). Double-click or select to connect:" },
                { "rescan", "Rescan" },
                { "connect_sel", "Connect Selected" },
                { "switched_title", "Device Switched" },
                { "switched_msg", "Connecting to {0}" },
                { "ip_title", "Set ESP32-C3 Device IP" },
                { "ip_prompt", "Enter ESP32-C3 LAN IP address:" },
                { "save_reconnect", "Save & Reconnect" },
                { "pin_title", "ESP32-C3 GPIO Pin Configuration" },
                { "pin_header", "Device: {0} (live from C3)" },
                { "pin_read_fail", "Cannot read pins from {0}. Ensure device is online.\n\nDetails: {1}" },
                { "pin_incomplete", "Incomplete pin data returned. Please update C3 firmware." },
                { "pin_reload", "Reload" },
                { "pin_save", "Save & Reboot C3" },
                { "pin_conflict_title", "Pin Conflict" },
                { "pin_conflict_msg", "GPIO {0} is assigned to multiple functions!" },
                { "pin_saved_title", "Pins Saved" },
                { "pin_saved_msg", "C3 is rebooting with new pins and will reconnect..." },
                { "pin_reject", "Device rejected pin configuration." },
                { "pin_u1tx", "UART 1 TX (Port 8080):" },
                { "pin_u1rx", "UART 1 RX (Port 8080):" },
                { "pin_nrst", "SWD nRESET:" },
                { "pin_clk", "SWD SWCLK:" },
                { "pin_dio", "SWD SWDIO:" },
                { "pin_u2tx", "UART 2 TX (Port 8081):" },
                { "pin_u2rx", "UART 2 RX (Port 8081):" }
            } },
            { "zh", new Dictionary<string, string>
            {
                { "init", "状态: 正在初始化..." },
                { "connecting", "正在连接 {0}..." },
                { "connected", "已连接: {0}" },
                { "waiting", "等待设备上线 ({0})..." },
                { "disconnected", "已断开，2 秒后自动重连..." },
                { "uart1_baud", "串口 1 波特率 (8080)" },
                { "uart2_baud", "串口 2 波特率 (8081)" },
                { "custom_baud", "自定义波特率..." },
                { "reset_target", "一键复位目标板 (nRESET)" },
                { "pyocd_flash", "烧录固件 (pyOCD)..." },
                { "mode_menu", "模式选择" },
                { "mode_keil", "Keil 烧录 (elaphureLink)" },
                { "mode_pyocd", "pyOCD 烧录 / GDB (:3333)" },
                { "keil_dir", "配置 Keil 根目录 (继承芯片包)..." },
                { "gdb_running", "pyOCD 模式 :3333 ({0})" },
                { "pin_config", "配置硬件管脚..." },
                { "web_console", "打开网页控制台" },
                { "discover", "搜索局域网设备..." },
                { "switch_dev", "切换 ESP32-C3 设备" },
                { "change_ip", "修改设备 IP..." },
                { "reconnect", "立即重连" },
                { "autostart", "开机自启" },
                { "vendor_fast", "FlashOS 高速烧录加速 (0x88)" },
                { "driver_dir", "一键安装 / 更新 Keil 驱动..." },
                { "language", "语言 (Language)" },
                { "exit", "退出" },
                { "started_title", "ESP32-C3 Wireless DAPLink" },
                { "started_msg", "已在右下角托盘静默运行，正在自动连接 {0}" },
                { "baud_ok_title", "串口 {0} 波特率已切换" },
                { "baud_ok_msg", "当前硬件波特率: {0} bps (已掉电保存)" },
                { "baud_fail_title", "切换失败" },
                { "reset_ok_title", "目标板复位" },
                { "reset_ok_msg", "已发送 nRESET 硬件复位脉冲 (50ms)" },
                { "reset_fail_title", "复位失败" },
                { "net_err", "无法连接设备: {0}" },
                { "autostart_on_title", "开机自启已开启" },
                { "autostart_on_msg", "下次开机将自动在托盘静默运行" },
                { "autostart_off_title", "开机自启已关闭" },
                { "autostart_off_msg", "已取消开机自动启动" },
                { "autostart_err", "设置开机自启失败" },
                { "driver_missing", "驱动目录不存在: {0}" },
                { "custom_baud_title", "串口 {0} 自定义波特率" },
                { "custom_baud_prompt", "请输入波特率 (9600 ~ 2500000):" },
                { "apply", "应用" },
                { "invalid_input", "输入无效" },
                { "invalid_baud_msg", "请输入 9600 ~ 2500000 之间的整数" },
                { "discover_title", "搜索局域网 ESP32-C3 设备" },
                { "discover_scanning", "正在广播搜索局域网设备 (约 1 秒)..." },
                { "discover_none", "未发现设备（请确认 C3 已在线且与电脑在同一局域网）" },
                { "discover_found", "发现 {0} 台设备，双击或选中后点连接：" },
                { "rescan", "重新搜索" },
                { "connect_sel", "连接选中设备" },
                { "switched_title", "已切换设备" },
                { "switched_msg", "正在连接新设备: {0}" },
                { "ip_title", "修改 ESP32-C3 设备 IP" },
                { "ip_prompt", "请输入 ESP32-C3 的局域网 IP 地址:" },
                { "save_reconnect", "保存并重连" },
                { "pin_title", "ESP32-C3 硬件管脚配置" },
                { "pin_header", "当前设备: {0}（已从 C3 实时读取）" },
                { "pin_read_fail", "无法从设备 ({0}) 读取管脚，请确认设备已在线。\n\n详情: {1}" },
                { "pin_incomplete", "设备返回的管脚数据不完整，请更新 C3 固件。" },
                { "pin_reload", "重新读取" },
                { "pin_save", "保存并重启 C3" },
                { "pin_conflict_title", "管脚冲突" },
                { "pin_conflict_msg", "GPIO {0} 被重复分配给了多个功能，请修改！" },
                { "pin_saved_title", "管脚已保存" },
                { "pin_saved_msg", "C3 正在重启并按新管脚重新初始化..." },
                { "pin_reject", "设备拒绝了该管脚配置。" },
                { "pin_u1tx", "串口 1 TX (端口 8080):" },
                { "pin_u1rx", "串口 1 RX (端口 8080):" },
                { "pin_nrst", "SWD nRESET (复位):" },
                { "pin_clk", "SWD SWCLK (时钟):" },
                { "pin_dio", "SWD SWDIO (数据):" },
                { "pin_u2tx", "串口 2 TX (端口 8081):" },
                { "pin_u2rx", "串口 2 RX (端口 8081):" }
            } },
            { "ru", new Dictionary<string, string>
            {
                { "init", "Статус: Инициализация..." },
                { "connecting", "Подключение к {0}..." },
                { "connected", "Подключено: {0}" },
                { "waiting", "Ожидание устройства ({0})..." },
                { "disconnected", "Отключено, повтор через 2с..." },
                { "uart1_baud", "UART 1 Скорость (8080)" },
                { "uart2_baud", "UART 2 Скорость (8081)" },
                { "custom_baud", "Своя скорость..." },
                { "reset_target", "Сброс цели (nRESET)" },
                { "pyocd_flash", "Прошить (pyOCD)..." },
                { "mode_menu", "Режим работы" },
                { "mode_keil", "Режим Keil (elaphureLink)" },
                { "mode_pyocd", "Режим pyOCD (Flash / GDB :3333)" },
                { "keil_dir", "Папка Keil (пакеты MCU)..." },
                { "gdb_running", "pyOCD :3333 ({0})" },
                { "pin_config", "Настройка пинов GPIO..." },
                { "web_console", "Открыть веб-консоль" },
                { "discover", "Поиск устройств в сети..." },
                { "switch_dev", "Выбор устройства ESP32-C3" },
                { "change_ip", "Изменить IP устройства..." },
                { "reconnect", "Переподключить" },
                { "autostart", "Автозапуск с Windows" },
                { "vendor_fast", "Ускорение FlashOS (0x88)" },
                { "driver_dir", "Установить драйвер Keil..." },
                { "language", "Язык (Language)" },
                { "exit", "Выход" },
                { "started_title", "ESP32-C3 Wireless DAPLink" },
                { "started_msg", "Работает в трее. Подключение к {0}" },
                { "baud_ok_title", "UART {0} Скорость изменена" },
                { "baud_ok_msg", "Текущая скорость: {0} bps (сохранено)" },
                { "baud_fail_title", "Ошибка смены скорости" },
                { "reset_ok_title", "Сброс цели" },
                { "reset_ok_msg", "Отправлен импульс nRESET (50мс)" },
                { "reset_fail_title", "Ошибка сброса" },
                { "net_err", "Устройство недоступно: {0}" },
                { "autostart_on_title", "Автозапуск включён" },
                { "autostart_on_msg", "Программа будет запускаться с Windows" },
                { "autostart_off_title", "Автозапуск отключён" },
                { "autostart_off_msg", "Удалено из автозагрузки Windows" },
                { "autostart_err", "Ошибка настройки автозапуска" },
                { "driver_missing", "Папка драйвера не найдена: {0}" },
                { "custom_baud_title", "UART {0} Своя скорость" },
                { "custom_baud_prompt", "Введите скорость (9600 ~ 2500000):" },
                { "apply", "Применить" },
                { "invalid_input", "Неверный ввод" },
                { "invalid_baud_msg", "Введите число от 9600 до 2500000" },
                { "discover_title", "Поиск ESP32-C3 в локальной сети" },
                { "discover_scanning", "Поиск устройств по UDP (около 1с)..." },
                { "discover_none", "Устройства не найдены (проверьте сеть)" },
                { "discover_found", "Найдено устройств: {0}. Выберите для подключения:" },
                { "rescan", "Обновить" },
                { "connect_sel", "Подключить" },
                { "switched_title", "Устройство изменено" },
                { "switched_msg", "Подключение к {0}" },
                { "ip_title", "IP-адрес ESP32-C3" },
                { "ip_prompt", "Введите локальный IP ESP32-C3:" },
                { "save_reconnect", "Сохранить" },
                { "pin_title", "Настройка пинов GPIO ESP32-C3" },
                { "pin_header", "Устройство: {0} (считано с C3)" },
                { "pin_read_fail", "Не удалось считать пины с {0}.\n\nОшибка: {1}" },
                { "pin_incomplete", "Неполные данные пинов. Обновите прошивку C3." },
                { "pin_reload", "Считать" },
                { "pin_save", "Сохранить и перезагрузить" },
                { "pin_conflict_title", "Конфликт пинов" },
                { "pin_conflict_msg", "GPIO {0} назначен на несколько функций!" },
                { "pin_saved_title", "Пины сохранены" },
                { "pin_saved_msg", "C3 перезагружается с новыми пинами..." },
                { "pin_reject", "Устройство отклонило конфигурацию пинов." },
                { "pin_u1tx", "UART 1 TX (Порт 8080):" },
                { "pin_u1rx", "UART 1 RX (Порт 8080):" },
                { "pin_nrst", "SWD nRESET:" },
                { "pin_clk", "SWD SWCLK:" },
                { "pin_dio", "SWD SWDIO:" },
                { "pin_u2tx", "UART 2 TX (Порт 8081):" },
                { "pin_u2rx", "UART 2 RX (Порт 8081):" }
            } },
            { "ja", new Dictionary<string, string>
            {
                { "init", "状態: 初期化中..." },
                { "connecting", "{0} に接続中..." },
                { "connected", "接続済み: {0}" },
                { "waiting", "デバイス待機中 ({0})..." },
                { "disconnected", "切断されました。2秒後に再接続..." },
                { "uart1_baud", "UART 1 ボーレート (8080)" },
                { "uart2_baud", "UART 2 ボーレート (8081)" },
                { "custom_baud", "カスタムボーレート..." },
                { "reset_target", "ターゲットリセット (nRESET)" },
                { "pyocd_flash", "ファームウェア書込 (pyOCD)..." },
                { "mode_menu", "動作モード" },
                { "mode_keil", "Keil モード (elaphureLink)" },
                { "mode_pyocd", "pyOCD モード (書込 / GDB :3333)" },
                { "keil_dir", "Keil ルート設定 (Pack継承)..." },
                { "gdb_running", "pyOCD :3333 ({0})" },
                { "pin_config", "GPIO ピン設定..." },
                { "web_console", "Web コンソールを開く" },
                { "discover", "LAN デバイスを検索..." },
                { "switch_dev", "ESP32-C3 デバイス切替" },
                { "change_ip", "デバイス IP を変更..." },
                { "reconnect", "今すぐ再接続" },
                { "autostart", "Windows 起動時に自動実行" },
                { "vendor_fast", "FlashOS 高速モード (0x88)" },
                { "driver_dir", "Keil ドライバをインストール..." },
                { "language", "言語 (Language)" },
                { "exit", "終了" },
                { "started_title", "ESP32-C3 Wireless DAPLink" },
                { "started_msg", "トレイで実行中。{0} に接続しています" },
                { "baud_ok_title", "UART {0} ボーレート変更完了" },
                { "baud_ok_msg", "現在: {0} bps (NVS保存済み)" },
                { "baud_fail_title", "変更失敗" },
                { "reset_ok_title", "ターゲットリセット" },
                { "reset_ok_msg", "nRESET パルス送信完了 (50ms)" },
                { "reset_fail_title", "リセット失敗" },
                { "net_err", "デバイスに接続できません: {0}" },
                { "autostart_on_title", "自動起動を有効化" },
                { "autostart_on_msg", "次回起動時からトレイで自動実行されます" },
                { "autostart_off_title", "自動起動を無効化" },
                { "autostart_off_msg", "スタートアップから削除しました" },
                { "autostart_err", "自動起動の設定に失敗しました" },
                { "driver_missing", "ドライバフォルダが見つかりません: {0}" },
                { "custom_baud_title", "UART {0} カスタムボーレート" },
                { "custom_baud_prompt", "ボーレートを入力 (9600 ~ 2500000):" },
                { "apply", "適用" },
                { "invalid_input", "入力エラー" },
                { "invalid_baud_msg", "9600 ～ 2500000 の整数を入力してください" },
                { "discover_title", "LAN 内 ESP32-C3 デバイス検索" },
                { "discover_scanning", "UDP ブロードキャスト検索中 (約1秒)..." },
                { "discover_none", "デバイスが見つかりません (同一LANか確認してください)" },
                { "discover_found", "{0} 台発見。選択して接続してください:" },
                { "rescan", "再検索" },
                { "connect_sel", "接続" },
                { "switched_title", "デバイス切替" },
                { "switched_msg", "{0} に接続中" },
                { "ip_title", "ESP32-C3 IP アドレス設定" },
                { "ip_prompt", "ESP32-C3 の LAN IP を入力:" },
                { "save_reconnect", "保存して再接続" },
                { "pin_title", "ESP32-C3 GPIO ピン設定" },
                { "pin_header", "対象: {0} (C3から取得済み)" },
                { "pin_read_fail", "{0} からピン設定を読み込めません。\n\n詳細: {1}" },
                { "pin_incomplete", "ピンデータが不完全です。ファームウェアを更新してください。" },
                { "pin_reload", "再読込" },
                { "pin_save", "保存して再起動" },
                { "pin_conflict_title", "ピン競合" },
                { "pin_conflict_msg", "GPIO {0} が重複して割り当てられています！" },
                { "pin_saved_title", "ピン設定を保存" },
                { "pin_saved_msg", "C3 は新しいピン設定で再起動しています..." },
                { "pin_reject", "デバイスがピン設定を拒否しました。" },
                { "pin_u1tx", "UART 1 TX (Port 8080):" },
                { "pin_u1rx", "UART 1 RX (Port 8080):" },
                { "pin_nrst", "SWD nRESET:" },
                { "pin_clk", "SWD SWCLK:" },
                { "pin_dio", "SWD SWDIO:" },
                { "pin_u2tx", "UART 2 TX (Port 8081):" },
                { "pin_u2rx", "UART 2 RX (Port 8081):" }
            } },
            { "de", new Dictionary<string, string>
            {
                { "init", "Status: Initialisierung..." },
                { "connecting", "Verbinde mit {0}..." },
                { "connected", "Verbunden: {0}" },
                { "waiting", "Warte auf Gerät ({0})..." },
                { "disconnected", "Getrennt, Neuverbindung in 2s..." },
                { "uart1_baud", "UART 1 Baudrate (8080)" },
                { "uart2_baud", "UART 2 Baudrate (8081)" },
                { "custom_baud", "Benutzerdefinierte Baudrate..." },
                { "reset_target", "Ziel zurücksetzen (nRESET)" },
                { "pyocd_flash", "Firmware flashen (pyOCD)..." },
                { "mode_menu", "Arbeitsmodus" },
                { "mode_keil", "Keil-Modus (elaphureLink)" },
                { "mode_pyocd", "pyOCD-Modus (Flash / GDB :3333)" },
                { "keil_dir", "Keil-Verzeichnis festlegen..." },
                { "gdb_running", "pyOCD :3333 ({0})" },
                { "pin_config", "GPIO-Pins konfigurieren..." },
                { "web_console", "Web-Konsole öffnen" },
                { "discover", "LAN-Geräte suchen..." },
                { "switch_dev", "ESP32-C3 Gerät wechseln" },
                { "change_ip", "Geräte-IP ändern..." },
                { "reconnect", "Jetzt neu verbinden" },
                { "autostart", "Mit Windows starten" },
                { "vendor_fast", "FlashOS Schnellmodus (0x88)" },
                { "driver_dir", "Keil-Treiber installieren..." },
                { "language", "Sprache (Language)" },
                { "exit", "Beenden" },
                { "started_title", "ESP32-C3 Wireless DAPLink" },
                { "started_msg", "Läuft im Infobereich. Verbinde mit {0}" },
                { "baud_ok_title", "UART {0} Baudrate aktualisiert" },
                { "baud_ok_msg", "Aktuell: {0} bps (im NVS gespeichert)" },
                { "baud_fail_title", "Änderung fehlgeschlagen" },
                { "reset_ok_title", "Ziel-Reset" },
                { "reset_ok_msg", "nRESET-Impuls gesendet (50ms)" },
                { "reset_fail_title", "Reset fehlgeschlagen" },
                { "net_err", "Gerät nicht erreichbar: {0}" },
                { "autostart_on_title", "Autostart aktiviert" },
                { "autostart_on_msg", "Startet künftig automatisch mit Windows" },
                { "autostart_off_title", "Autostart deaktiviert" },
                { "autostart_off_msg", "Aus Windows-Autostart entfernt" },
                { "autostart_err", "Autostart-Einstellung fehlgeschlagen" },
                { "driver_missing", "Treiberordner nicht gefunden: {0}" },
                { "custom_baud_title", "UART {0} Eigene Baudrate" },
                { "custom_baud_prompt", "Baudrate eingeben (9600 ~ 2500000):" },
                { "apply", "Übernehmen" },
                { "invalid_input", "Ungültige Eingabe" },
                { "invalid_baud_msg", "Bitte Zahl zwischen 9600 und 2500000 eingeben" },
                { "discover_title", "ESP32-C3 Geräte im LAN suchen" },
                { "discover_scanning", "UDP-Suche läuft (ca. 1s)..." },
                { "discover_none", "Keine Geräte gefunden (gleiches LAN prüfen)" },
                { "discover_found", "{0} Gerät(e) gefunden. Zum Verbinden wählen:" },
                { "rescan", "Neu suchen" },
                { "connect_sel", "Verbinden" },
                { "switched_title", "Gerät gewechselt" },
                { "switched_msg", "Verbinde mit {0}" },
                { "ip_title", "ESP32-C3 Geräte-IP festlegen" },
                { "ip_prompt", "LAN-IP-Adresse des ESP32-C3 eingeben:" },
                { "save_reconnect", "Speichern" },
                { "pin_title", "ESP32-C3 GPIO-Pin-Konfiguration" },
                { "pin_header", "Gerät: {0} (live vom C3 gelesen)" },
                { "pin_read_fail", "Pins von {0} nicht lesbar.\n\nDetails: {1}" },
                { "pin_incomplete", "Unvollständige Pin-Daten. Firmware aktualisieren." },
                { "pin_reload", "Neu laden" },
                { "pin_save", "Speichern & Neustart" },
                { "pin_conflict_title", "Pin-Konflikt" },
                { "pin_conflict_msg", "GPIO {0} ist mehrfach zugewiesen!" },
                { "pin_saved_title", "Pins gespeichert" },
                { "pin_saved_msg", "C3 startet mit neuen Pins neu..." },
                { "pin_reject", "Gerät hat Pin-Konfiguration abgelehnt." },
                { "pin_u1tx", "UART 1 TX (Port 8080):" },
                { "pin_u1rx", "UART 1 RX (Port 8080):" },
                { "pin_nrst", "SWD nRESET:" },
                { "pin_clk", "SWD SWCLK:" },
                { "pin_dio", "SWD SWDIO:" },
                { "pin_u2tx", "UART 2 TX (Port 8081):" },
                { "pin_u2rx", "UART 2 RX (Port 8081):" }
            } },
            { "es", new Dictionary<string, string>
            {
                { "init", "Estado: Inicializando..." },
                { "connecting", "Conectando a {0}..." },
                { "connected", "Conectado: {0}" },
                { "waiting", "Esperando dispositivo ({0})..." },
                { "disconnected", "Desconectado, reintentando en 2s..." },
                { "uart1_baud", "UART 1 Baudios (8080)" },
                { "uart2_baud", "UART 2 Baudios (8081)" },
                { "custom_baud", "Baudios personalizados..." },
                { "reset_target", "Reiniciar objetivo (nRESET)" },
                { "pyocd_flash", "Flashear firmware (pyOCD)..." },
                { "mode_menu", "Modo de trabajo" },
                { "mode_keil", "Modo Keil (elaphureLink)" },
                { "mode_pyocd", "Modo pyOCD (Flash / GDB :3333)" },
                { "keil_dir", "Carpeta raíz de Keil..." },
                { "gdb_running", "pyOCD :3333 ({0})" },
                { "pin_config", "Configurar pines GPIO..." },
                { "web_console", "Abrir consola web" },
                { "discover", "Buscar dispositivos LAN..." },
                { "switch_dev", "Cambiar dispositivo ESP32-C3" },
                { "change_ip", "Cambiar IP del dispositivo..." },
                { "reconnect", "Reconectar ahora" },
                { "autostart", "Iniciar con Windows" },
                { "vendor_fast", "Modo rápido FlashOS (0x88)" },
                { "driver_dir", "Instalar controlador Keil..." },
                { "language", "Idioma (Language)" },
                { "exit", "Salir" },
                { "started_title", "ESP32-C3 Wireless DAPLink" },
                { "started_msg", "En bandeja del sistema. Conectando a {0}" },
                { "baud_ok_title", "UART {0} Baudios actualizados" },
                { "baud_ok_msg", "Velocidad actual: {0} bps (guardado)" },
                { "baud_fail_title", "Error al cambiar baudios" },
                { "reset_ok_title", "Reinicio de objetivo" },
                { "reset_ok_msg", "Pulso nRESET enviado (50ms)" },
                { "reset_fail_title", "Error de reinicio" },
                { "net_err", "No se puede conectar al dispositivo: {0}" },
                { "autostart_on_title", "Inicio automático activado" },
                { "autostart_on_msg", "Se ejecutará al iniciar Windows" },
                { "autostart_off_title", "Inicio automático desactivado" },
                { "autostart_off_msg", "Eliminado del inicio de Windows" },
                { "autostart_err", "Error al configurar inicio automático" },
                { "driver_missing", "Carpeta no encontrada: {0}" },
                { "custom_baud_title", "UART {0} Baudios personalizados" },
                { "custom_baud_prompt", "Ingrese baudios (9600 ~ 2500000):" },
                { "apply", "Aplicar" },
                { "invalid_input", "Entrada inválida" },
                { "invalid_baud_msg", "Ingrese un número entre 9600 y 2500000" },
                { "discover_title", "Buscar dispositivos ESP32-C3 en LAN" },
                { "discover_scanning", "Buscando dispositivos por UDP (~1s)..." },
                { "discover_none", "No se encontraron dispositivos en la LAN" },
                { "discover_found", "{0} dispositivo(s) encontrado(s). Seleccione:" },
                { "rescan", "Buscar" },
                { "connect_sel", "Conectar" },
                { "switched_title", "Dispositivo cambiado" },
                { "switched_msg", "Conectando a {0}" },
                { "ip_title", "IP del dispositivo ESP32-C3" },
                { "ip_prompt", "Ingrese la IP LAN del ESP32-C3:" },
                { "save_reconnect", "Guardar" },
                { "pin_title", "Configuración de pines GPIO ESP32-C3" },
                { "pin_header", "Dispositivo: {0} (leído del C3)" },
                { "pin_read_fail", "No se pudieron leer los pines de {0}.\n\nDetalle: {1}" },
                { "pin_incomplete", "Datos incompletos. Actualice el firmware." },
                { "pin_reload", "Recargar" },
                { "pin_save", "Guardar y reiniciar" },
                { "pin_conflict_title", "Conflicto de pines" },
                { "pin_conflict_msg", "¡GPIO {0} está asignado a varias funciones!" },
                { "pin_saved_title", "Pines guardados" },
                { "pin_saved_msg", "El C3 se está reiniciando con los nuevos pines..." },
                { "pin_reject", "El dispositivo rechazó la configuración." },
                { "pin_u1tx", "UART 1 TX (Puerto 8080):" },
                { "pin_u1rx", "UART 1 RX (Puerto 8080):" },
                { "pin_nrst", "SWD nRESET:" },
                { "pin_clk", "SWD SWCLK:" },
                { "pin_dio", "SWD SWDIO:" },
                { "pin_u2tx", "UART 2 TX (Puerto 8081):" },
                { "pin_u2rx", "UART 2 RX (Puerto 8081):" }
            } }
        };

        public static string T(string key, params object[] args)
        {
            Dictionary<string, string> table;
            if (!Dict.TryGetValue(CurrentLang, out table))
                table = Dict["en"];
            string val;
            if (!table.TryGetValue(key, out val))
                val = Dict["en"].TryGetValue(key, out val) ? val : key;
            return (args != null && args.Length > 0) ? string.Format(val, args) : val;
        }
    }

    internal class DeviceProfile
    {
        public string Name;
        public string Ip;
        public string Mac;
        public string DisplayLabel
        {
            get
            {
                return string.IsNullOrWhiteSpace(Name)
                    ? Ip
                    : string.Format("{0} ({1})", Name, Ip);
            }
        }
    }

    internal class UsbDeviceInfo
    {
        public string Serial;
        public string ComPort;
        public string DisplayLabel
        {
            get
            {
                string sn = string.IsNullOrEmpty(Serial) ? "ESP32-S3" : Serial;
                return string.IsNullOrEmpty(ComPort)
                    ? string.Format("ESP32-S3 USB ({0})", sn)
                    : string.Format("ESP32-S3 USB ({0} | {1})", sn, ComPort);
            }
        }
    }

    public class TrayApp : ApplicationContext
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVINFO_DATA
        {
            public uint cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(IntPtr ClassGuid, string Enumerator, IntPtr hwndParent, uint Flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInfo(IntPtr DeviceInfoSet, uint MemberIndex, ref SP_DEVINFO_DATA DeviceInfoData);

        [DllImport("setupapi.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool SetupDiGetDeviceRegistryProperty(IntPtr DeviceInfoSet, ref SP_DEVINFO_DATA DeviceInfoData, uint Property, out uint PropertyRegDataType, byte[] PropertyBuffer, uint PropertyBufferSize, out uint RequiredSize);

        [DllImport("setupapi.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInstanceId(IntPtr DeviceInfoSet, ref SP_DEVINFO_DATA DeviceInfoData, StringBuilder DeviceInstanceId, int DeviceInstanceIdSize, out int RequiredSize);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

        private const uint DIGCF_PRESENT = 0x02;
        private const uint DIGCF_ALLCLASSES = 0x04;
        private const uint SPDRP_HARDWAREID = 0x01;
        private const uint SPDRP_FRIENDLYNAME = 0x0C;

        private static List<UsbDeviceInfo> DetectUsbS3Devices()
        {
            var result = new List<UsbDeviceInfo>();
            var serials = new List<string>();
            var comPorts = new List<string>();
            IntPtr hDevInfo = IntPtr.Zero;
            try
            {
                hDevInfo = SetupDiGetClassDevs(IntPtr.Zero, "USB", IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
                if (hDevInfo == IntPtr.Zero || hDevInfo == new IntPtr(-1)) return result;

                byte[] buf = new byte[1024];
                var idSb = new StringBuilder(512);
                var devData = new SP_DEVINFO_DATA();
                devData.cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA));

                for (uint i = 0; SetupDiEnumDeviceInfo(hDevInfo, i, ref devData); i++)
                {
                    uint regType, reqSize;
                    if (!SetupDiGetDeviceRegistryProperty(hDevInfo, ref devData, SPDRP_HARDWAREID, out regType, buf, (uint)buf.Length, out reqSize))
                        continue;
                    string hwId = Encoding.Unicode.GetString(buf, 0, (int)Math.Min(reqSize, (uint)buf.Length)).ToUpperInvariant();
                    if (!hwId.Contains("VID_0D28&PID_0204"))
                        continue;

                    idSb.Clear();
                    int idReq;
                    string instId = "";
                    if (SetupDiGetDeviceInstanceId(hDevInfo, ref devData, idSb, idSb.Capacity, out idReq))
                        instId = idSb.ToString().ToUpperInvariant();

                    if (!instId.Contains("&MI_"))
                    {
                        // Parent USB composite node: USB\VID_0D28&PID_0204\S3DAPxxxxxx
                        int slash = instId.LastIndexOf('\\');
                        string sn = (slash >= 0 && slash + 1 < instId.Length) ? instId.Substring(slash + 1) : "S3DAP";
                        if (!serials.Contains(sn)) serials.Add(sn);
                    }
                    else if (SetupDiGetDeviceRegistryProperty(hDevInfo, ref devData, SPDRP_FRIENDLYNAME, out regType, buf, (uint)buf.Length, out reqSize))
                    {
                        string fname = Encoding.Unicode.GetString(buf, 0, (int)Math.Min(reqSize, (uint)buf.Length)).TrimEnd('\0');
                        var m = Regex.Match(fname, @"\((COM\d+)\)", RegexOptions.IgnoreCase);
                        if (m.Success)
                        {
                            string cp = m.Groups[1].Value.ToUpperInvariant();
                            if (!comPorts.Contains(cp)) comPorts.Add(cp);
                        }
                    }
                }

                int count = Math.Max(serials.Count, comPorts.Count);
                for (int k = 0; k < count; k++)
                {
                    result.Add(new UsbDeviceInfo
                    {
                        Serial = (k < serials.Count) ? serials[k] : "",
                        ComPort = (k < comPorts.Count) ? comPorts[k] : ""
                    });
                }
            }
            catch { }
            finally
            {
                if (hDevInfo != IntPtr.Zero && hDevInfo != new IntPtr(-1))
                    SetupDiDestroyDeviceInfoList(hDevInfo);
            }
            return result;
        }

        private readonly Control _uiInvoker;
        private readonly NotifyIcon _trayIcon;
        private readonly Icon _iconConnected;
        private readonly Icon _iconDisconnected;
        private readonly IntPtr _hIconConnected;
        private readonly IntPtr _hIconDisconnected;
        private readonly string _configPath;
        private const string AutoStartRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AutoStartValueName = "C3DAPLinkTray";

        private ToolStripMenuItem _statusItem;
        private ToolStripMenuItem _baudMenu1;
        private ToolStripMenuItem _baudMenu2;
        private ToolStripMenuItem _customBaud1Item;
        private ToolStripMenuItem _customBaud2Item;
        private ToolStripMenuItem _resetItem;
        private ToolStripMenuItem _modeMenu;
        private ToolStripMenuItem _modeKeilItem;
        private ToolStripMenuItem _modePyocdItem;
        private ToolStripMenuItem _pyocdFlashItem;
        private ToolStripMenuItem _keilDirItem;
        private ToolStripMenuItem _pinItem;
        private ToolStripMenuItem _webItem;
        private ToolStripMenuItem _discoverItem;
        private ToolStripMenuItem _deviceMenu;
        private ToolStripMenuItem _ipItem;
        private ToolStripMenuItem _reconnectItem;
        private ToolStripMenuItem _autoStartItem;
        private ToolStripMenuItem _vendorFastItem;
        private ToolStripMenuItem _driverItem;
        private ToolStripMenuItem _langMenu;
        private ToolStripMenuItem _exitItem;
        private readonly Dictionary<string, ToolStripMenuItem> _langItems = new Dictionary<string, ToolStripMenuItem>();

        private readonly OnProxyDisconnectCallback _disconnectCallback;

        private string _deviceIp = "192.168.50.242";
        private string _deviceChip = "esp32c3";
        private int _deviceUartCount = 2;
        private volatile bool _usbDapPresent = false;
        private string _usbComPort = "";
        private List<UsbDeviceInfo> _usbDevices = new List<UsbDeviceInfo>();
        private string _activeTransport = "wifi";
        private string _activeUsbSerial = "";
        private readonly List<DeviceProfile> _devices = new List<DeviceProfile>();
        private volatile bool _vendorFastMode = true;
        private volatile bool _proxyPaused = false;
        private volatile bool _gdbModeActive = false;
        private volatile bool _gdbServerEnabled = false;
        private volatile bool _pyocdBusy = false;
        private volatile bool _deviceOnline = false;
        private string _workMode = "keil";
        private string _keilRootDir = "";
        private Process _gdbProc = null;
        private string _pyocdTarget = "stm32h743xx";
        private string _pyocdFile = "";
        private string _pyocdPack = "";
        private string _pyocdBaseAddr = "0x08000000";
        private string _pyocdReadAddr = "0x08000000";
        private string _pyocdReadSize = "0x20000 (128 KB)";
        private string _pyocdReadFile = "";
        private int _pyocdFreq = 10000000;
        private volatile bool _isConnected = false;
        private volatile bool _running = true;
        private volatile bool _forceReconnect = false;
        private bool _lastUiConnected = false;
        private string _lastStatusKey = "init";
        private string _lastStatusArg = "";
        private readonly object _proxyLock = new object();

        private MainWindow _mainWin;
        private volatile bool _isExiting = false;

        internal bool IsExiting { get { return _isExiting; } }
        internal string DeviceIp { get { return _deviceIp; } }
        internal string DeviceChip { get { return _deviceChip; } }
        internal bool IsS3 { get { return string.Equals(_deviceChip, "esp32s3", StringComparison.OrdinalIgnoreCase); } }
        internal int DeviceUartCount { get { return _deviceUartCount; } }
        internal bool UsbDapPresent { get { return _usbDapPresent; } }
        internal string UsbComPort { get { return _usbComPort; } }
        internal List<UsbDeviceInfo> UsbDevices { get { return _usbDevices; } }
        internal bool WifiOnline { get { return _deviceOnline || _isConnected; } }
        internal string ActiveTransport { get { return _activeTransport; } }
        internal string ActiveUsbSerial { get { return _activeUsbSerial; } }
        internal void SetActiveTransport(string transport, string usbSerial)
        {
            _activeTransport = (transport == "usb") ? "usb" : "wifi";
            if (!string.IsNullOrEmpty(usbSerial)) _activeUsbSerial = usbSerial;
            if (_mainWin != null) _mainWin.RefreshActiveConnections();
        }
        internal string WorkMode { get { return _workMode; } }
        internal bool GdbServerEnabled { get { return _gdbServerEnabled; } }
        internal string KeilRootDir { get { return _keilRootDir; } }
        internal bool VendorFastMode { get { return _vendorFastMode; } }
        internal string PyocdTarget { get { return _pyocdTarget; } }
        internal string PyocdFile { get { return _pyocdFile; } }
        internal string PyocdPack { get { return _pyocdPack; } }
        internal string PyocdBaseAddr { get { return _pyocdBaseAddr; } }
        internal string PyocdReadAddr { get { return _pyocdReadAddr; } }
        internal string PyocdReadSize { get { return _pyocdReadSize; } }
        internal string PyocdReadFile { get { return _pyocdReadFile; } }
        internal int PyocdFreq { get { return _pyocdFreq; } }
        internal List<DeviceProfile> Devices { get { return _devices; } }
        internal List<string[]> DiscoverLanDevices() { return DiscoverDevicesInLan(); }

        internal void AddOrUpdateDevice(string name, string ip, string mac)
        {
            if (string.IsNullOrWhiteSpace(ip)) return;
            string cleanIp = ip.Trim();
            string cleanName = string.IsNullOrWhiteSpace(name) ? ("C3-" + cleanIp.Substring(cleanIp.LastIndexOf('.') + 1)) : name.Trim();
            string cleanMac = mac ?? "";

            var existing = _devices.Find(d => string.Equals(d.Ip, cleanIp, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                existing.Name = cleanName;
                if (!string.IsNullOrEmpty(cleanMac)) existing.Mac = cleanMac;
            }
            else
            {
                _devices.Add(new DeviceProfile { Name = cleanName, Ip = cleanIp, Mac = cleanMac });
            }
            SaveConfig();
            RebuildDeviceMenu();
            if (_mainWin != null) _mainWin.RefreshDeviceList();
        }

        internal void RemoveDevice(string ip)
        {
            if (string.IsNullOrWhiteSpace(ip) || _devices.Count <= 1) return;
            _devices.RemoveAll(d => string.Equals(d.Ip, ip.Trim(), StringComparison.OrdinalIgnoreCase));
            if (string.Equals(_deviceIp, ip.Trim(), StringComparison.OrdinalIgnoreCase) && _devices.Count > 0)
            {
                SetDeviceIp(_devices[0].Ip);
            }
            SaveConfig();
            RebuildDeviceMenu();
            if (_mainWin != null) _mainWin.RefreshDeviceList();
        }

        private void RebuildDeviceMenu()
        {
            if (_deviceMenu == null) return;
            Action rebuild = () =>
            {
                _deviceMenu.DropDownItems.Clear();
                foreach (var dev in _devices)
                {
                    string ipCopy = dev.Ip;
                    var item = new ToolStripMenuItem(dev.DisplayLabel, null, (s, e) => SetDeviceIp(ipCopy));
                    item.Checked = string.Equals(dev.Ip, _deviceIp, StringComparison.OrdinalIgnoreCase);
                    _deviceMenu.DropDownItems.Add(item);
                }
            };
            if (_uiInvoker != null && _uiInvoker.InvokeRequired)
                _uiInvoker.BeginInvoke(rebuild);
            else
                rebuild();
        }

        internal void ShowDashboard(int pageIdx)
        {
            if (_mainWin == null)
            {
                _mainWin = new MainWindow(this);
            }
            _mainWin.SyncFromAppState();
            _mainWin.ShowPage(pageIdx);
            if (!_mainWin.IsVisible) _mainWin.Show();
            if (_mainWin.WindowState == System.Windows.WindowState.Minimized)
                _mainWin.WindowState = System.Windows.WindowState.Normal;
            _mainWin.Activate();
        }

        internal bool ProbeDeviceOnline(string ip, out string info)
        {
            info = "";
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(string.Format("http://{0}/api/status", ip));
                req.Method = "GET";
                req.Timeout = 1500;
                req.ReadWriteTimeout = 1500;
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    string json = sr.ReadToEnd();
                    int swd = ParseJsonInt(json, "swd_hz", 0);
                    int b1 = ParseJsonInt(json, "baud1", 0);
                    if (b1 == 0) b1 = ParseJsonInt(json, "baud", 0);
                    string chip = ParseJsonStr(json, "chip", "esp32c3");
                    int ucnt = ParseJsonInt(json, "uart_count", string.Equals(chip, "esp32s3", StringComparison.OrdinalIgnoreCase) ? 3 : 2);
                    UpdateChipInfo(chip, ucnt);
                    string chipTag = IsS3 ? "ESP32-S3" : "ESP32-C3";
                    info = string.Format("{0} | SWD {1:0.#} MHz | UART1 {2}", chipTag, swd / 1000000.0, b1);
                    return true;
                }
            }
            catch (Exception ex)
            {
                info = ex.Message;
                return false;
            }
        }

        internal void SetDeviceIp(string newIp)
        {
            if (string.IsNullOrWhiteSpace(newIp)) return;
            _deviceIp = newIp.Trim();
            if (!_devices.Exists(d => string.Equals(d.Ip, _deviceIp, StringComparison.OrdinalIgnoreCase)))
            {
                string suffix = _deviceIp.Contains(".") ? _deviceIp.Substring(_deviceIp.LastIndexOf('.') + 1) : _deviceIp;
                _devices.Add(new DeviceProfile { Name = "C3-" + suffix, Ip = _deviceIp, Mac = "" });
            }
            SaveConfig();
            RebuildDeviceMenu();
            if (_mainWin != null) _mainWin.RefreshDeviceList();
            if (_workMode == "pyocd")
                SwitchWorkMode("pyocd", false);
            else
                TriggerReconnect();
        }

        internal void SetKeilRootDir(string dir)
        {
            _keilRootDir = dir ?? "";
            SaveConfig();
        }

        internal void SetVendorFastMode(bool enable)
        {
            _vendorFastMode = enable;
            _vendorFastItem.Checked = enable;
            SaveConfig();
            if (_workMode != "pyocd") TriggerReconnect();
        }

        internal void UpdatePyocdConfig(string file, string pack, string target, string baseAddr, string readAddr, string readSize, string readFile, int freq)
        {
            _pyocdFile = file ?? "";
            _pyocdPack = pack ?? "";
            if (!string.IsNullOrWhiteSpace(target)) _pyocdTarget = target;
            if (!string.IsNullOrWhiteSpace(baseAddr)) _pyocdBaseAddr = baseAddr;
            if (!string.IsNullOrWhiteSpace(readAddr)) _pyocdReadAddr = readAddr;
            if (!string.IsNullOrWhiteSpace(readSize)) _pyocdReadSize = readSize;
            if (!string.IsNullOrWhiteSpace(readFile)) _pyocdReadFile = readFile;
            if (freq >= 100000 && freq <= 20000000) _pyocdFreq = freq;
            SaveConfig();
        }

        internal bool SavePinsToDevice(int[] chosen, out string err)
        {
            return SavePinsToWifiDevice(_deviceIp, chosen, out err);
        }

        internal bool SavePinsToWifiDevice(string ip, int[] chosen, out string err)
        {
            err = null;
            try
            {
                string url = string.Format(
                    "http://{0}/api/pins?u1tx={1}&u1rx={2}&nrst={3}&clk={4}&dio={5}&u2tx={6}&u2rx={7}",
                    ip, chosen[0], chosen[1], chosen[2], chosen[3], chosen[4], chosen[5], chosen[6]);
                if (chosen.Length >= 9)
                {
                    url += string.Format("&u3tx={0}&u3rx={1}", chosen[7], chosen[8]);
                }
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "POST";
                req.ContentLength = 0;
                req.Timeout = 3000;
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    string body = sr.ReadToEnd();
                    if (resp.StatusCode == HttpStatusCode.OK && body.IndexOf("ok", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (string.Equals(ip, _deviceIp, StringComparison.OrdinalIgnoreCase)) TriggerReconnect();
                        return true;
                    }
                    err = string.IsNullOrEmpty(body) ? ("HTTP " + (int)resp.StatusCode) : body;
                    return false;
                }
            }
            catch (Exception ex)
            {
                err = ex.Message;
                return false;
            }
        }

        internal bool FetchPinsFromUsb(string uid, out int[] vals, out string chip, out string errMsg)
        {
            vals = new int[9];
            chip = "esp32s3";
            errMsg = null;
            try
            {
                string args = string.IsNullOrWhiteSpace(uid) ? "pins-get" : ("pins-get --uid " + uid);
                var lines = RunPyocdHelper(args);
                string json = string.Join("", lines);
                if (string.IsNullOrWhiteSpace(json) || !json.Contains("\"ok\":true"))
                {
                    string e = ParseJsonStr(json, "err", "");
                    errMsg = string.IsNullOrEmpty(e) ? "USB 0x8A failed (please update ESP32-S3 firmware)" : e;
                    return false;
                }
                vals = new[] {
                    ParseJsonInt(json, "u1tx", 13), ParseJsonInt(json, "u1rx", 12),
                    ParseJsonInt(json, "nrst", 11), ParseJsonInt(json, "clk", 10), ParseJsonInt(json, "dio", 9),
                    ParseJsonInt(json, "u2tx", 43), ParseJsonInt(json, "u2rx", 44),
                    ParseJsonInt(json, "u3tx", 1),  ParseJsonInt(json, "u3rx", 2)
                };
                return true;
            }
            catch (Exception ex)
            {
                errMsg = ex.Message;
                return false;
            }
        }

        internal bool SavePinsToUsb(string uid, int[] chosen, out string errMsg)
        {
            errMsg = null;
            try
            {
                string pinStr = string.Join(",", chosen);
                string args = string.IsNullOrWhiteSpace(uid)
                    ? ("pins-set --pins " + pinStr)
                    : ("pins-set --uid " + uid + " --pins " + pinStr);
                var lines = RunPyocdHelper(args);
                string json = string.Join("", lines);
                if (json.Contains("\"ok\":true")) return true;
                string e = ParseJsonStr(json, "err", "");
                errMsg = string.IsNullOrEmpty(e) ? "USB 0x8B failed (please update ESP32-S3 firmware)" : e;
                return false;
            }
            catch (Exception ex)
            {
                errMsg = ex.Message;
                return false;
            }
        }

        internal bool GetWifiFromUsb(string uid, out string ssid, out bool connected)
        {
            ssid = "";
            connected = false;
            try
            {
                string args = string.IsNullOrWhiteSpace(uid) ? "wifi-get" : ("wifi-get --uid " + uid);
                string json = string.Join("", RunPyocdHelper(args));
                if (!json.Contains("\"ok\":true")) return false;
                ssid = ParseJsonStr(json, "ssid", "");
                connected = json.Contains("\"connected\":true");
                return true;
            }
            catch { return false; }
        }

        internal List<string[]> ScanWifiOverUsb(string uid, out string errMsg)
        {
            var list = new List<string[]>();
            errMsg = null;
            try
            {
                string args = string.IsNullOrWhiteSpace(uid) ? "wifi-scan" : ("wifi-scan --uid " + uid);
                var lines = RunPyocdHelper(args);
                foreach (string line in lines)
                {
                    if (line.StartsWith("ERR:"))
                    {
                        errMsg = line.Substring(4).Trim();
                        return list;
                    }
                    if (line.StartsWith("AP|"))
                    {
                        string[] parts = line.Split('|');
                        if (parts.Length >= 4)
                            list.Add(new[] { parts[1], parts[2], parts[3] });
                    }
                }
            }
            catch (Exception ex)
            {
                errMsg = ex.Message;
            }
            return list;
        }

        internal bool SetWifiOverUsb(string uid, string ssid, string password, out string errMsg)
        {
            errMsg = null;
            try
            {
                string escSsid = (ssid ?? "").Replace("\"", "\\\"");
                string escPass = (password ?? "").Replace("\"", "\\\"");
                string uidArg = string.IsNullOrWhiteSpace(uid) ? "" : ("--uid " + uid + " ");
                string args = string.Format("wifi-set {0}--ssid \"{1}\" --password \"{2}\"", uidArg, escSsid, escPass);
                string json = string.Join("", RunPyocdHelper(args));
                if (json.Contains("\"ok\":true")) return true;
                string e = ParseJsonStr(json, "err", "");
                errMsg = string.IsNullOrEmpty(e) ? "USB Wi-Fi config failed (please flash latest S3 firmware)" : e;
                return false;
            }
            catch (Exception ex)
            {
                errMsg = ex.Message;
                return false;
            }
        }

        internal void InstallKeilDriverTo(string keilDir)
        {
            string driverDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "driver");
            string helperExe = Path.Combine(driverDir, "DriverInstallHelper.exe");
            if (!File.Exists(helperExe))
            {
                MessageBox.Show(I18n.T("driver_missing", driverDir), "Keil Driver", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!File.Exists(Path.Combine(keilDir, "TOOLS.INI")))
            {
                MessageBox.Show("TOOLS.INI not found in:\n" + keilDir, "Keil Driver", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (Process.GetProcessesByName("UV4").Length > 0)
            {
                MessageBox.Show("Please close Keil uVision (UV4.exe) first, then try again.", "Keil Driver", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = helperExe,
                    Arguments = "\"" + keilDir + "\"",
                    WorkingDirectory = driverDir,
                    UseShellExecute = true,
                    Verb = "runas"
                };
                var proc = Process.Start(psi);
                if (proc != null)
                {
                    proc.WaitForExit();
                    if (proc.ExitCode == 0)
                    {
                        _keilRootDir = keilDir;
                        SaveConfig();
                        MessageBox.Show("Keil driver installed/updated successfully!\n\n" + keilDir, "Keil Driver", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    else
                    {
                        MessageBox.Show("Installer exited with code " + proc.ExitCode, "Keil Driver", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Keil Driver", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        internal void RunPyocdTask(string pyArgs, string doneBanner, bool needsTargetBus, Action<string> onLog, Action onDone)
        {
            bool wasGdb = _gdbModeActive;
            _pyocdBusy = true;
            Task.Run(() =>
            {
                if (needsTargetBus)
                {
                    StopGdbProcess();
                    PauseKeilProxy();
                }
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "python",
                        Arguments = pyArgs,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        StandardOutputEncoding = Encoding.UTF8,
                        StandardErrorEncoding = Encoding.UTF8,
                        CreateNoWindow = true,
                        WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
                    };
                    onLog("> python " + pyArgs);
                    using (var proc = new Process { StartInfo = psi })
                    {
                        proc.OutputDataReceived += (ps, pe) => { if (pe.Data != null) onLog(pe.Data); };
                        proc.ErrorDataReceived += (ps, pe) => { if (pe.Data != null) onLog(pe.Data); };
                        proc.Start();
                        proc.BeginOutputReadLine();
                        proc.BeginErrorReadLine();
                        proc.WaitForExit();
                        onLog(proc.ExitCode == 0
                            ? ("\r\n=== " + doneBanner + " SUCCESS ===")
                            : ("\r\n=== " + doneBanner + " FAILED (exit " + proc.ExitCode + ") ==="));
                    }
                }
                catch (Exception ex)
                {
                    onLog("[ERROR] " + ex.Message);
                }
                finally
                {
                    _pyocdBusy = false;
                    if (needsTargetBus)
                    {
                        if (_workMode == "pyocd")
                        {
                            if (_gdbServerEnabled)
                                _uiInvoker.BeginInvoke(new Action(() => SwitchWorkMode("pyocd", false)));
                        }
                        else
                        {
                            ResumeKeilProxy();
                        }
                    }
                    if (onDone != null) onDone();
                }
            });
        }

        public TrayApp()
        {
            _uiInvoker = new Control();
            var unusedHandle = _uiInvoker.Handle;

            _configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.txt");
            StopGdbProcess();
            LoadConfig();
            if (string.IsNullOrWhiteSpace(_keilRootDir))
            {
                _keilRootDir = DetectKeilDirectory();
            }

            _hIconConnected = CreateEsp32HIcon(Color.FromArgb(34, 197, 94));
            _hIconDisconnected = CreateEsp32HIcon(Color.FromArgb(239, 68, 68));
            _iconConnected = Icon.FromHandle(_hIconConnected);
            _iconDisconnected = Icon.FromHandle(_hIconDisconnected);

            var menu = BuildContextMenu();

            _trayIcon = new NotifyIcon
            {
                Icon = _iconDisconnected,
                Text = "ESP32-C3 Wireless DAPLink",
                ContextMenuStrip = menu,
                Visible = true
            };
            _trayIcon.DoubleClick += (s, e) => ShowDashboard(0);

            ApplyLanguageText();

            _disconnectCallback = OnProxyDisconnected;
            try
            {
                ElaphureNative.el_proxy_init();
                ElaphureNative.el_proxy_set_on_disconnect_callback(_disconnectCallback);
                var cfg = new ProxyConfig { enable_vendor_command = (byte)(_vendorFastMode ? 1 : 0) };
                ElaphureNative.el_proxy_change_config(ref cfg);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Failed to initialize elaphureLinkProxy.dll:\n" + ex.Message,
                    "C3 Wireless DAPLink", MessageBoxButtons.OK, MessageBoxIcon.Error);
                ExitApp();
                return;
            }

            _proxyPaused = (_workMode == "pyocd");
            var guardThread = new Thread(ReconnectLoop) { IsBackground = true };
            guardThread.Start();

            var hbThread = new Thread(HeartbeatLoop) { IsBackground = true };
            hbThread.Start();

            if (_workMode == "pyocd")
            {
                SwitchWorkMode("pyocd", false);
            }
            else
            {
                ShowBalloon(I18n.T("started_title"), I18n.T("started_msg", _deviceIp));
            }
        }

        private ContextMenuStrip BuildContextMenu()
        {
            _statusItem = new ToolStripMenuItem { Enabled = true };
            _baudMenu1 = BuildBaudMenu(1, out _customBaud1Item);
            _baudMenu2 = BuildBaudMenu(2, out _customBaud2Item);
            _resetItem = new ToolStripMenuItem("", null, (s, e) => ResetTarget());
            _modeMenu = new ToolStripMenuItem();
            _modeKeilItem = new ToolStripMenuItem("", null, (s, e) => SwitchWorkMode("keil", true));
            _modePyocdItem = new ToolStripMenuItem("", null, (s, e) => SwitchWorkMode("pyocd", true));
            _modeMenu.DropDownItems.Add(_modeKeilItem);
            _modeMenu.DropDownItems.Add(_modePyocdItem);

            _pyocdFlashItem = new ToolStripMenuItem("", null, (s, e) => ShowDashboard(1));
            _pyocdFlashItem.Visible = (_workMode == "pyocd");
            _keilDirItem = new ToolStripMenuItem("", null, (s, e) => ShowDashboard(3));
            _pinItem = new ToolStripMenuItem("", null, (s, e) => ShowDashboard(2));
            _webItem = new ToolStripMenuItem("", null, (s, e) => OpenWebConsole());
            _deviceMenu = new ToolStripMenuItem();
            _discoverItem = new ToolStripMenuItem("", null, (s, e) => ShowDashboard(0));
            _ipItem = new ToolStripMenuItem("", null, (s, e) => PromptChangeIp());
            _reconnectItem = new ToolStripMenuItem("", null, (s, e) => TriggerReconnect());

            _autoStartItem = new ToolStripMenuItem
            {
                CheckOnClick = true,
                Checked = IsAutoStartEnabled()
            };
            _autoStartItem.Click += (s, e) => ToggleAutoStart(_autoStartItem.Checked);

            _vendorFastItem = new ToolStripMenuItem
            {
                CheckOnClick = true,
                Checked = _vendorFastMode
            };
            _vendorFastItem.Click += (s, e) =>
            {
                _vendorFastMode = _vendorFastItem.Checked;
                SaveConfig();
                TriggerReconnect();
            };

            _driverItem = new ToolStripMenuItem("", null, (s, e) => ShowDashboard(3));

            _langMenu = new ToolStripMenuItem();
            var langs = new[]
            {
                Tuple.Create("en", "English"),
                Tuple.Create("zh", "简体中文"),
                Tuple.Create("ru", "Русский"),
                Tuple.Create("ja", "日本語"),
                Tuple.Create("de", "Deutsch"),
                Tuple.Create("es", "Español")
            };
            foreach (var l in langs)
            {
                string code = l.Item1;
                var item = new ToolStripMenuItem(l.Item2, null, (s, e) => SwitchLanguage(code));
                _langItems[code] = item;
                _langMenu.DropDownItems.Add(item);
            }

            _exitItem = new ToolStripMenuItem("", null, (s, e) => ExitApp());

            var menu = new ContextMenuStrip();
            menu.Items.Add(_statusItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_baudMenu1);
            menu.Items.Add(_baudMenu2);
            menu.Items.Add(_resetItem);
            menu.Items.Add(_modeMenu);
            menu.Items.Add(_pyocdFlashItem);
            menu.Items.Add(_pinItem);
            menu.Items.Add(_webItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_discoverItem);
            menu.Items.Add(_ipItem);
            menu.Items.Add(_reconnectItem);
            menu.Items.Add(_autoStartItem);
            menu.Items.Add(_vendorFastItem);
            menu.Items.Add(_keilDirItem);
            menu.Items.Add(_driverItem);
            menu.Items.Add(_langMenu);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_exitItem);
            menu.Opening += (s, e) => PopulateStatusDeviceMenu();
            return menu;
        }

        private void RefreshTrayIconForState()
        {
            try
            {
                if (_uiInvoker != null && _uiInvoker.InvokeRequired)
                {
                    _uiInvoker.BeginInvoke(new Action(RefreshTrayIconForState));
                    return;
                }
                bool anyOnline = _lastUiConnected || _usbDapPresent;
                if (_trayIcon != null)
                {
                    _trayIcon.Icon = anyOnline ? _iconConnected : _iconDisconnected;
                    string tip = _usbDapPresent && !_lastUiConnected
                        ? string.Format("DAPLink - USB S3 ({0})", string.IsNullOrEmpty(_usbComPort) ? "CMSIS-DAP" : _usbComPort)
                        : ("DAPLink - " + _statusItem.Text);
                    _trayIcon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
                }
            }
            catch { }
        }

        private void PopulateStatusDeviceMenu()
        {
            if (_statusItem == null) return;
            _statusItem.DropDownItems.Clear();

            var usbList = _usbDevices;
            if (usbList.Count > 0)
            {
                foreach (var u in usbList)
                {
                    string snCopy = u.Serial;
                    var item = new ToolStripMenuItem("[USB] " + u.DisplayLabel, null, (s, e) =>
                    {
                        SetActiveTransport("usb", snCopy);
                    });
                    item.Checked = (_activeTransport == "usb" && (string.IsNullOrEmpty(_activeUsbSerial) || _activeUsbSerial == u.Serial));
                    _statusItem.DropDownItems.Add(item);
                }
            }

            if (usbList.Count > 0 && _devices.Count > 0)
            {
                _statusItem.DropDownItems.Add(new ToolStripSeparator());
            }

            foreach (var dev in _devices)
            {
                string ipCopy = dev.Ip;
                bool isCurWifi = string.Equals(dev.Ip, _deviceIp, StringComparison.OrdinalIgnoreCase);
                string tag = (isCurWifi && WifiOnline) ? " [Online]" : "";
                var item = new ToolStripMenuItem("[Wi-Fi] " + dev.DisplayLabel + tag, null, (s, e) =>
                {
                    SetActiveTransport("wifi", "");
                    SetDeviceIp(ipCopy);
                });
                item.Checked = (_activeTransport == "wifi" && isCurWifi);
                _statusItem.DropDownItems.Add(item);
            }

            if (_activeTransport == "usb" && usbList.Count > 0)
            {
                var cur = usbList.Find(u => u.Serial == _activeUsbSerial) ?? usbList[0];
                _statusItem.Text = string.Format("当前: USB {0} ({1}台在线)",
                    string.IsNullOrEmpty(cur.ComPort) ? cur.Serial : cur.ComPort,
                    usbList.Count + (WifiOnline ? 1 : 0));
            }
            else if (WifiOnline)
            {
                _statusItem.Text = string.Format("当前: Wi-Fi {0} ({1}台在线)",
                    _deviceIp, usbList.Count + 1);
            }
            else if (usbList.Count > 0)
            {
                _statusItem.Text = string.Format("当前: USB {0} (Wi-Fi 离线)",
                    string.IsNullOrEmpty(usbList[0].ComPort) ? usbList[0].Serial : usbList[0].ComPort);
            }
        }

        internal void SwitchLanguage(string langCode)
        {
            I18n.CurrentLang = langCode;
            SaveConfig();
            ApplyLanguageText();
            if (_mainWin != null) _mainWin.ApplyLanguage();
        }

        private void ApplyLanguageText()
        {
            _baudMenu1.Text = I18n.T("uart1_baud");
            _baudMenu2.Text = I18n.T("uart2_baud");
            _customBaud1Item.Text = I18n.T("custom_baud");
            _customBaud2Item.Text = I18n.T("custom_baud");
            _resetItem.Text = I18n.T("reset_target");
            _modeMenu.Text = I18n.T("mode_menu");
            _modeKeilItem.Text = I18n.T("mode_keil");
            _modePyocdItem.Text = I18n.T("mode_pyocd");
            _modeKeilItem.Checked = (_workMode != "pyocd");
            _modePyocdItem.Checked = (_workMode == "pyocd");
            _pyocdFlashItem.Text = I18n.T("pyocd_flash");
            _pyocdFlashItem.Visible = (_workMode == "pyocd");
            _keilDirItem.Text = I18n.T("keil_dir");
            _pinItem.Text = I18n.T("pin_config");
            _webItem.Text = I18n.T("web_console");
            _deviceMenu.Text = I18n.T("switch_dev");
            RebuildDeviceMenu();
            _discoverItem.Text = I18n.T("discover");
            _ipItem.Text = I18n.T("change_ip");
            _reconnectItem.Text = I18n.T("reconnect");
            _autoStartItem.Text = I18n.T("autostart");
            _vendorFastItem.Text = I18n.T("vendor_fast");
            _driverItem.Text = I18n.T("driver_dir");
            _langMenu.Text = I18n.T("language");
            _exitItem.Text = I18n.T("exit");

            foreach (var kv in _langItems)
            {
                kv.Value.Checked = (kv.Key == I18n.CurrentLang);
            }

            string stText = string.IsNullOrEmpty(_lastStatusArg)
                ? I18n.T(_lastStatusKey)
                : I18n.T(_lastStatusKey, _lastStatusArg);
            _statusItem.Text = stText;
            string tip = "C3 DAPLink - " + stText;
            _trayIcon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        }

        private void LoadConfig()
        {
            try
            {
                if (!File.Exists(_configPath)) return;
                string[] lines = File.ReadAllLines(_configPath);
                foreach (string raw in lines)
                {
                    string line = raw.Trim();
                    if (string.IsNullOrEmpty(line)) continue;
                    if (line.StartsWith("ip="))
                        _deviceIp = line.Substring(3).Trim();
                    else if (line.StartsWith("lang="))
                        I18n.CurrentLang = line.Substring(5).Trim();
                    else if (line.StartsWith("vendor="))
                        _vendorFastMode = (line.Substring(7).Trim() != "0");
                    else if (line.StartsWith("mode="))
                        _workMode = line.Substring(5).Trim();
                    else if (line.StartsWith("keil_dir="))
                        _keilRootDir = line.Substring(9).Trim();
                    else if (line.StartsWith("pyocd_target="))
                        _pyocdTarget = line.Substring(13).Trim();
                    else if (line.StartsWith("pyocd_file="))
                        _pyocdFile = line.Substring(11).Trim();
                    else if (line.StartsWith("pyocd_pack="))
                        _pyocdPack = line.Substring(11).Trim();
                    else if (line.StartsWith("pyocd_base="))
                        _pyocdBaseAddr = line.Substring(11).Trim();
                    else if (line.StartsWith("read_addr="))
                        _pyocdReadAddr = line.Substring(10).Trim();
                    else if (line.StartsWith("read_size="))
                        _pyocdReadSize = line.Substring(10).Trim();
                    else if (line.StartsWith("read_file="))
                        _pyocdReadFile = line.Substring(10).Trim();
                    else if (line.StartsWith("pyocd_freq="))
                    {
                        int f;
                        if (int.TryParse(line.Substring(11).Trim(), out f) && f >= 100000 && f <= 20000000)
                            _pyocdFreq = f;
                    }
                    else if (line.StartsWith("device="))
                    {
                        string[] parts = line.Substring(7).Split('|');
                        if (parts.Length >= 2 && !string.IsNullOrWhiteSpace(parts[1]))
                        {
                            string dIp = parts[1].Trim();
                            if (!_devices.Exists(d => string.Equals(d.Ip, dIp, StringComparison.OrdinalIgnoreCase)))
                            {
                                _devices.Add(new DeviceProfile
                                {
                                    Name = parts[0].Trim(),
                                    Ip = dIp,
                                    Mac = parts.Length >= 3 ? parts[2].Trim() : ""
                                });
                            }
                        }
                    }
                    else if (!line.Contains("="))
                        _deviceIp = line; // backward compatible with legacy single-line IP config
                }
            }
            catch { }
            if (!_devices.Exists(d => string.Equals(d.Ip, _deviceIp, StringComparison.OrdinalIgnoreCase)))
            {
                string suffix = _deviceIp.Contains(".") ? _deviceIp.Substring(_deviceIp.LastIndexOf('.') + 1) : _deviceIp;
                _devices.Insert(0, new DeviceProfile { Name = "C3-" + suffix, Ip = _deviceIp, Mac = "" });
            }
        }

        private void SaveConfig()
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendFormat(
                    "ip={0}\nlang={1}\nvendor={2}\nmode={3}\nkeil_dir={4}\npyocd_target={5}\npyocd_file={6}\npyocd_pack={7}\npyocd_base={8}\nread_addr={9}\nread_size={10}\nread_file={11}\npyocd_freq={12}\n",
                    _deviceIp, I18n.CurrentLang, _vendorFastMode ? 1 : 0, _workMode, _keilRootDir, _pyocdTarget, _pyocdFile, _pyocdPack, _pyocdBaseAddr, _pyocdReadAddr, _pyocdReadSize, _pyocdReadFile, _pyocdFreq);
                foreach (var dev in _devices)
                {
                    sb.AppendFormat("device={0}|{1}|{2}\n",
                        (dev.Name ?? "").Replace("|", "-"),
                        dev.Ip ?? "",
                        (dev.Mac ?? "").Replace("|", "-"));
                }
                File.WriteAllText(_configPath, sb.ToString());
            }
            catch { }
        }

        private void OnProxyDisconnected(string msg)
        {
            _isConnected = false;
            if (!_proxyPaused)
            {
                UpdateUiState(false, "disconnected", "");
            }
        }

        private void PauseKeilProxy()
        {
            _proxyPaused = true;
            bool stopped = false;
            if (Monitor.TryEnter(_proxyLock, 500))
            {
                try
                {
                    if (_isConnected)
                    {
                        try { ElaphureNative.el_proxy_stop(); } catch { }
                        _isConnected = false;
                        stopped = true;
                    }
                }
                finally
                {
                    Monitor.Exit(_proxyLock);
                }
            }
            if (stopped) Thread.Sleep(150);
        }

        private void ResumeKeilProxy()
        {
            _proxyPaused = false;
            _forceReconnect = true;
        }

        private void UpdateChipInfo(string chip, int uartCount)
        {
            if (string.IsNullOrWhiteSpace(chip)) chip = "esp32c3";
            if (uartCount < 2) uartCount = 2;
            bool changed = !string.Equals(_deviceChip, chip, StringComparison.OrdinalIgnoreCase) || _deviceUartCount != uartCount;
            _deviceChip = chip.ToLowerInvariant();
            _deviceUartCount = uartCount;
            if (changed && _mainWin != null)
            {
                _mainWin.UpdateChipCapabilities(_deviceChip, _deviceUartCount);
            }
        }

        private bool UdpHeartbeatPing(string ip)
        {
            if (string.IsNullOrWhiteSpace(ip)) return false;
            try
            {
                IPAddress addr;
                if (!IPAddress.TryParse(ip.Trim(), out addr)) return false;
                using (var udp = new UdpClient())
                {
                    udp.Client.ReceiveTimeout = 900;
                    byte[] req = Encoding.ASCII.GetBytes("C3DAP_DISCOVER");
                    var ep = new IPEndPoint(addr, 3241);
                    udp.Send(req, req.Length, ep);
                    var remote = new IPEndPoint(IPAddress.Any, 0);
                    byte[] resp = udp.Receive(ref remote);
                    string text = Encoding.ASCII.GetString(resp);
                    if (text.StartsWith("C3DAP_HERE|"))
                    {
                        string[] parts = text.Split('|');
                        if (parts.Length >= 5)
                        {
                            int uc = 2;
                            if (parts.Length >= 6) int.TryParse(parts[5], out uc);
                            UpdateChipInfo(parts[4], uc > 0 ? uc : (parts[4].Equals("esp32s3", StringComparison.OrdinalIgnoreCase) ? 3 : 2));
                        }
                        else
                        {
                            UpdateChipInfo("esp32c3", 2);
                        }
                        return true;
                    }
                    return false;
                }
            }
            catch
            {
                return false;
            }
        }

        private void HeartbeatLoop()
        {
            int missCount = 0;
            bool initialized = false;
            string trackedIp = "";
            string lastUsbSig = "";

            while (_running)
            {
                var usbList = DetectUsbS3Devices();
                var sigSb = new StringBuilder();
                foreach (var u in usbList) sigSb.Append(u.Serial).Append('|').Append(u.ComPort).Append(';');
                string usbSig = sigSb.ToString();
                if (usbSig != lastUsbSig)
                {
                    lastUsbSig = usbSig;
                    _usbDevices = usbList;
                    _usbDapPresent = (usbList.Count > 0);
                    _usbComPort = (usbList.Count > 0) ? usbList[0].ComPort : "";
                    if (_usbDapPresent)
                    {
                        if (string.IsNullOrEmpty(_activeUsbSerial) || !usbList.Exists(u => u.Serial == _activeUsbSerial))
                            _activeUsbSerial = usbList[0].Serial;
                        // If Wi-Fi is currently offline, auto-switch active transport to USB so user can flash immediately
                        if (!WifiOnline) _activeTransport = "usb";
                    }
                    else
                    {
                        _activeUsbSerial = "";
                        if (_activeTransport == "usb") _activeTransport = "wifi";
                    }
                    if (_mainWin != null)
                    {
                        _mainWin.UpdateUsbState(_usbDapPresent, _usbComPort);
                        _mainWin.RefreshActiveConnections();
                    }
                    RefreshTrayIconForState();
                }

                for (int i = 0; i < 30 && _running; i++)
                {
                    Thread.Sleep(100);
                }
                if (!_running) break;
                if (_pyocdBusy) continue;

                string curIp = _deviceIp;
                if (!string.Equals(curIp, trackedIp, StringComparison.OrdinalIgnoreCase))
                {
                    trackedIp = curIp;
                    missCount = 0;
                    initialized = false;
                }

                bool alive = UdpHeartbeatPing(curIp);
                if (alive)
                {
                    missCount = 0;
                    if (!_deviceOnline || !initialized)
                    {
                        bool wasOffline = initialized && !_deviceOnline;
                        _deviceOnline = true;
                        initialized = true;
                        if (_workMode == "pyocd")
                        {
                            if (wasOffline || _gdbProc == null || _gdbProc.HasExited)
                            {
                                _uiInvoker.BeginInvoke(new Action(() => SwitchWorkMode("pyocd", false)));
                            }
                            else
                            {
                                string tgt = string.IsNullOrWhiteSpace(_pyocdTarget) ? "stm32h743xx" : _pyocdTarget;
                                UpdateUiState(true, "gdb_running", tgt);
                            }
                        }
                        else if (wasOffline)
                        {
                            TriggerReconnect();
                        }
                    }
                }
                else
                {
                    missCount++;
                    if (missCount >= 2 && (_deviceOnline || !initialized))
                    {
                        _deviceOnline = false;
                        initialized = true;
                        if (_workMode == "pyocd")
                        {
                            StopGdbProcess();
                            UpdateUiState(false, "waiting", curIp);
                        }
                        else
                        {
                            if (_isConnected)
                            {
                                TriggerReconnect();
                            }
                            UpdateUiState(false, "waiting", curIp);
                        }
                    }
                }
            }
        }

        private void ReconnectLoop()
        {
            while (_running)
            {
                if (_proxyPaused)
                {
                    if (_isConnected)
                    {
                        lock (_proxyLock)
                        {
                            try { ElaphureNative.el_proxy_stop(); } catch { }
                            _isConnected = false;
                        }
                    }
                    Thread.Sleep(200);
                    continue;
                }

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
                    UpdateUiState(false, "connecting", _deviceIp);
                    int ret = -1;
                    lock (_proxyLock)
                    {
                        try
                        {
                            var cfg = new ProxyConfig { enable_vendor_command = (byte)(_vendorFastMode ? 1 : 0) };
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
                        UpdateUiState(true, "connected", _deviceIp);
                    }
                    else
                    {
                        _isConnected = false;
                        UpdateUiState(false, "waiting", _deviceIp);
                    }
                }

                for (int i = 0; i < 20 && _running && !_forceReconnect; i++)
                {
                    Thread.Sleep(100);
                }
            }
        }

        private void UpdateUiState(bool connected, string statusKey, string statusArg)
        {
            if (!_running) return;
            try
            {
                if (_uiInvoker.InvokeRequired)
                {
                    _uiInvoker.BeginInvoke(new Action(() => UpdateUiState(connected, statusKey, statusArg)));
                    return;
                }
                if (connected == _lastUiConnected && statusKey == _lastStatusKey && statusArg == _lastStatusArg)
                {
                    return;
                }
                if (connected != _lastUiConnected)
                {
                    _trayIcon.Icon = connected ? _iconConnected : _iconDisconnected;
                    _lastUiConnected = connected;
                }
                _lastStatusKey = statusKey;
                _lastStatusArg = statusArg;
                string stText = string.IsNullOrEmpty(statusArg) ? I18n.T(statusKey) : I18n.T(statusKey, statusArg);
                string tip = "C3 DAPLink - " + stText;
                _trayIcon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
                _statusItem.Text = stText;
                if (_mainWin != null) _mainWin.UpdateHeaderStatus(connected, stText, _deviceIp);
            }
            catch { }
        }

        private void TriggerReconnect()
        {
            _forceReconnect = true;
        }

        private ToolStripMenuItem BuildBaudMenu(int ch, out ToolStripMenuItem customItem)
        {
            var menu = new ToolStripMenuItem();
            int[] commonBauds = {
                9600, 19200, 38400, 57600,
                115200, 230400, 460800, 500000,
                921600, 1000000, 1500000, 2000000, 2500000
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
            customItem = new ToolStripMenuItem("", null, (s, e) => PromptCustomBaudrate(ch));
            menu.DropDownItems.Add(customItem);
            return menu;
        }

        private void PromptCustomBaudrate(int ch)
        {
            using (var form = new Form())
            {
                form.Text = I18n.T("custom_baud_title", ch);
                form.Width = 310;
                form.Height = 145;
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.StartPosition = FormStartPosition.CenterScreen;
                form.MaximizeBox = false;
                form.MinimizeBox = false;

                var label = new Label { Left = 16, Top = 15, Width = 265, Text = I18n.T("custom_baud_prompt") };
                var box = new TextBox { Left = 16, Top = 38, Width = 265, Text = "115200" };
                var okBtn = new Button { Text = I18n.T("apply"), Left = 191, Top = 70, Width = 90, DialogResult = DialogResult.OK };
                form.Controls.Add(label);
                form.Controls.Add(box);
                form.Controls.Add(okBtn);
                form.AcceptButton = okBtn;

                if (form.ShowDialog() == DialogResult.OK)
                {
                    int baud;
                    if (int.TryParse(box.Text.Trim(), out baud) && baud >= 9600 && baud <= 2500000)
                        SetBaudrate(ch, baud);
                    else
                        ShowBalloon(I18n.T("invalid_input"), I18n.T("invalid_baud_msg"));
                }
            }
        }

        internal void SetBaudrate(int ch, int baud)
        {
            Task.Run(() =>
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(string.Format("http://{0}/api/baud?ch={1}&value={2}", _deviceIp, ch, baud));
                    req.Method = "POST";
                    req.Timeout = 2000;
                    using (var resp = req.GetResponse()) { }
                    ShowBalloon(I18n.T("baud_ok_title", ch), I18n.T("baud_ok_msg", baud));
                }
                catch (Exception ex)
                {
                    ShowBalloon(I18n.T("baud_fail_title"), I18n.T("net_err", ex.Message));
                }
            });
        }

        internal void ResetTarget()
        {
            if (_activeTransport == "usb" && _usbDapPresent)
            {
                string uid = _activeUsbSerial;
                Task.Run(() =>
                {
                    try
                    {
                        string args = string.IsNullOrWhiteSpace(uid) ? "reset" : ("reset --uid " + uid);
                        string res = string.Join("", RunPyocdHelper(args));
                        if (res.Contains("\"ok\":true"))
                            ShowBalloon(I18n.T("reset_ok_title"), I18n.T("reset_ok_msg") + " (USB)");
                        else
                            ShowBalloon(I18n.T("reset_fail_title"), "USB nRESET failed");
                    }
                    catch (Exception ex)
                    {
                        ShowBalloon(I18n.T("reset_fail_title"), ex.Message);
                    }
                });
                return;
            }
            Task.Run(() =>
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(string.Format("http://{0}/api/reset", _deviceIp));
                    req.Method = "POST";
                    req.Timeout = 2000;
                    using (var resp = req.GetResponse()) { }
                    ShowBalloon(I18n.T("reset_ok_title"), I18n.T("reset_ok_msg"));
                }
                catch (Exception ex)
                {
                    ShowBalloon(I18n.T("reset_fail_title"), I18n.T("net_err", ex.Message));
                }
            });
        }

        internal void OpenWebConsole()
        {
            try { Process.Start("http://" + _deviceIp); } catch { }
        }

        private static string DetectKeilDirectory()
        {
            try
            {
                string[] regPaths = {
                    @"SOFTWARE\WOW6432Node\Keil\Products\MDK",
                    @"SOFTWARE\Keil\Products\MDK"
                };
                foreach (string rp in regPaths)
                {
                    using (var k = Registry.LocalMachine.OpenSubKey(rp))
                    {
                        if (k != null)
                        {
                            string p = k.GetValue("Path") as string;
                            if (!string.IsNullOrWhiteSpace(p))
                            {
                                string root = Path.GetFullPath(Path.Combine(p.TrimEnd('\\'), ".."));
                                if (File.Exists(Path.Combine(root, "TOOLS.INI"))) return root;
                            }
                        }
                    }
                }
            }
            catch { }

            string[] common = {
                @"C:\Keil_v5", @"D:\Keil_v5", @"E:\Keil_v5", @"F:\Keil_v5", @"G:\Keil_v5",
                @"C:\Program Files\KEIL5", @"C:\Program Files (x86)\Keil_v5"
            };
            foreach (string c in common)
            {
                if (File.Exists(Path.Combine(c, "TOOLS.INI"))) return c;
            }
            return "";
        }

        private void PromptInstallKeilDriver()
        {
            string driverDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "driver");
            string helperExe = Path.Combine(driverDir, "DriverInstallHelper.exe");
            if (!File.Exists(helperExe))
            {
                MessageBox.Show(I18n.T("driver_missing", driverDir), "Keil Driver", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            using (var form = new Form())
            {
                form.Text = I18n.T("driver_dir").TrimEnd('.');
                form.Width = 460;
                form.Height = 180;
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.StartPosition = FormStartPosition.CenterScreen;
                form.MaximizeBox = false;
                form.MinimizeBox = false;

                var lbl = new Label
                {
                    Left = 16, Top = 14, Width = 415,
                    Text = "Keil MDK root directory (containing TOOLS.INI):"
                };
                var box = new TextBox
                {
                    Left = 16, Top = 38, Width = 330,
                    Text = DetectKeilDirectory()
                };
                var browseBtn = new Button { Text = "...", Left = 352, Top = 36, Width = 78, Height = 24 };
                browseBtn.Click += (s, e) =>
                {
                    using (var fbd = new FolderBrowserDialog())
                    {
                        fbd.Description = "Select Keil MDK root directory (containing TOOLS.INI)";
                        if (Directory.Exists(box.Text)) fbd.SelectedPath = box.Text;
                        if (fbd.ShowDialog() == DialogResult.OK) box.Text = fbd.SelectedPath;
                    }
                };

                var openDirBtn = new Button { Text = "driver/", Left = 16, Top = 88, Width = 90, Height = 28 };
                openDirBtn.Click += (s, e) => OpenDriverFolder();

                var installBtn = new Button { Text = I18n.T("apply"), Left = 320, Top = 88, Width = 110, Height = 28 };
                installBtn.Click += (s, e) =>
                {
                    string keilDir = box.Text.Trim().Trim('"');
                    if (!File.Exists(Path.Combine(keilDir, "TOOLS.INI")))
                    {
                        MessageBox.Show("TOOLS.INI not found in:\n" + keilDir, form.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    if (Process.GetProcessesByName("UV4").Length > 0)
                    {
                        MessageBox.Show("Please close Keil uVision (UV4.exe) first, then click Apply again.", form.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    try
                    {
                        var psi = new ProcessStartInfo
                        {
                            FileName = helperExe,
                            Arguments = "\"" + keilDir + "\"",
                            WorkingDirectory = driverDir,
                            UseShellExecute = true,
                            Verb = "runas"
                        };
                        var proc = Process.Start(psi);
                        if (proc != null)
                        {
                            proc.WaitForExit();
                            if (proc.ExitCode == 0)
                            {
                                MessageBox.Show("Keil driver installed/updated successfully!\n\n" + keilDir, form.Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                                form.DialogResult = DialogResult.OK;
                                form.Close();
                            }
                            else
                            {
                                MessageBox.Show("Installer exited with code " + proc.ExitCode, form.Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(ex.Message, form.Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                };

                form.Controls.Add(lbl);
                form.Controls.Add(box);
                form.Controls.Add(browseBtn);
                form.Controls.Add(openDirBtn);
                form.Controls.Add(installBtn);
                form.AcceptButton = installBtn;
                form.ShowDialog();
            }
        }

        private void OpenDriverFolder()
        {
            try
            {
                string driverDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "driver");
                if (Directory.Exists(driverDir))
                    Process.Start("explorer.exe", driverDir);
                else
                    ShowBalloon("Driver", I18n.T("driver_missing", driverDir));
            }
            catch { }
        }

        internal bool IsAutoStartEnabled()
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
            catch { return false; }
        }

        internal void ToggleAutoStart(bool enable)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(AutoStartRegPath, true))
                {
                    if (key == null) return;
                    if (enable)
                    {
                        key.SetValue(AutoStartValueName, "\"" + Application.ExecutablePath + "\"");
                        ShowBalloon(I18n.T("autostart_on_title"), I18n.T("autostart_on_msg"));
                    }
                    else
                    {
                        key.DeleteValue(AutoStartValueName, false);
                        ShowBalloon(I18n.T("autostart_off_title"), I18n.T("autostart_off_msg"));
                    }
                }
            }
            catch (Exception ex)
            {
                _autoStartItem.Checked = IsAutoStartEnabled();
                ShowBalloon(I18n.T("autostart_err"), ex.Message);
            }
        }

        private static int ParseJsonInt(string json, string key, int fallback)
        {
            var m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*(-?\\d+)");
            int v;
            return (m.Success && int.TryParse(m.Groups[1].Value, out v)) ? v : fallback;
        }

        private static string ParseJsonStr(string json, string key, string fallback)
        {
            var m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*\"([^\"]*)\"");
            return m.Success ? m.Groups[1].Value : fallback;
        }

        internal bool FetchPinsFromDevice(out int[] vals, out string errMsg)
        {
            string chip;
            return FetchPinsFromDevice(out vals, out chip, out errMsg);
        }

        internal bool FetchPinsFromDevice(out int[] vals, out string chip, out string errMsg)
        {
            return FetchPinsFromWifiDevice(_deviceIp, out vals, out chip, out errMsg);
        }

        internal bool FetchPinsFromWifiDevice(string ip, out int[] vals, out string chip, out string errMsg)
        {
            vals = new int[7];
            chip = "esp32c3";
            errMsg = null;
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(string.Format("http://{0}/api/pins", ip));
                req.Method = "GET";
                req.Timeout = 2000;
                using (var resp = req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream()))
                {
                    string json = sr.ReadToEnd();
                    chip = ParseJsonStr(json, "chip", "esp32c3");
                    int u1tx = ParseJsonInt(json, "u1tx", -1);
                    int u1rx = ParseJsonInt(json, "u1rx", -1);
                    int nrst = ParseJsonInt(json, "nrst", -1);
                    int clk  = ParseJsonInt(json, "clk",  -1);
                    int dio  = ParseJsonInt(json, "dio",  -1);
                    int u2tx = ParseJsonInt(json, "u2tx", -1);
                    int u2rx = ParseJsonInt(json, "u2rx", -1);
                    if (u1tx < 0 || u1rx < 0 || nrst < 0 || clk < 0 || dio < 0 || u2tx < 0 || u2rx < 0)
                    {
                        errMsg = I18n.T("pin_incomplete");
                        return false;
                    }
                    if (string.Equals(chip, "esp32s3", StringComparison.OrdinalIgnoreCase))
                    {
                        int u3tx = ParseJsonInt(json, "u3tx", 1);
                        int u3rx = ParseJsonInt(json, "u3rx", 2);
                        vals = new[] { u1tx, u1rx, nrst, clk, dio, u2tx, u2rx, u3tx, u3rx };
                        if (string.Equals(ip, _deviceIp, StringComparison.OrdinalIgnoreCase)) UpdateChipInfo("esp32s3", 3);
                    }
                    else
                    {
                        vals = new[] { u1tx, u1rx, nrst, clk, dio, u2tx, u2rx };
                        if (string.Equals(ip, _deviceIp, StringComparison.OrdinalIgnoreCase)) UpdateChipInfo("esp32c3", 2);
                    }
                    return true;
                }
            }
            catch (Exception ex)
            {
                errMsg = I18n.T("pin_read_fail", ip, ex.Message);
                return false;
            }
        }

        private void PromptPinConfig()
        {
            int[] initVals;
            string errMsg;
            if (!FetchPinsFromDevice(out initVals, out errMsg))
            {
                MessageBox.Show(errMsg, I18n.T("pin_title"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            int[] allowedPins = { 0, 1, 2, 3, 4, 5, 6, 7, 10, 20, 21 };
            string[] labels = {
                I18n.T("pin_u1tx"), I18n.T("pin_u1rx"),
                I18n.T("pin_nrst"), I18n.T("pin_clk"), I18n.T("pin_dio"),
                I18n.T("pin_u2tx"), I18n.T("pin_u2rx")
            };
            var combos = new ComboBox[7];

            using (var form = new Form())
            {
                form.Text = I18n.T("pin_title");
                form.Width = 360;
                form.Height = 365;
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.StartPosition = FormStartPosition.CenterScreen;
                form.MaximizeBox = false;
                form.MinimizeBox = false;

                var header = new Label
                {
                    Left = 18, Top = 12, Width = 315,
                    ForeColor = Color.FromArgb(2, 132, 199),
                    Text = I18n.T("pin_header", _deviceIp)
                };
                form.Controls.Add(header);

                for (int i = 0; i < 7; i++)
                {
                    int y = 40 + i * 34;
                    var lbl = new Label { Left = 18, Top = y + 4, Width = 175, Text = labels[i] };
                    var cb = new ComboBox
                    {
                        Left = 198, Top = y, Width = 120,
                        DropDownStyle = ComboBoxStyle.DropDownList
                    };
                    foreach (int p in allowedPins) cb.Items.Add("GPIO " + p);
                    int idx = Array.IndexOf(allowedPins, initVals[i]);
                    cb.SelectedIndex = idx >= 0 ? idx : 0;
                    combos[i] = cb;
                    form.Controls.Add(lbl);
                    form.Controls.Add(cb);
                }

                var reloadBtn = new Button { Text = I18n.T("pin_reload"), Left = 18, Top = 286, Width = 95 };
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
                        MessageBox.Show(err, I18n.T("pin_title"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                };

                var saveBtn = new Button { Text = I18n.T("pin_save"), Left = 178, Top = 286, Width = 140 };
                saveBtn.Click += (s, e) =>
                {
                    int[] picked = new int[7];
                    var used = new HashSet<int>();
                    for (int i = 0; i < 7; i++)
                    {
                        picked[i] = allowedPins[combos[i].SelectedIndex];
                        if (!used.Add(picked[i]))
                        {
                            MessageBox.Show(I18n.T("pin_conflict_msg", picked[i]),
                                I18n.T("pin_conflict_title"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
                            if (sr.ReadToEnd().Contains("\"ok\":true"))
                            {
                                ShowBalloon(I18n.T("pin_saved_title"), I18n.T("pin_saved_msg"));
                                form.DialogResult = DialogResult.OK;
                                form.Close();
                            }
                            else
                            {
                                MessageBox.Show(I18n.T("pin_reject"), I18n.T("pin_title"),
                                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(I18n.T("net_err", ex.Message), I18n.T("pin_title"),
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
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
            var targets = new List<Tuple<IPAddress, IPAddress>>();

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
                targets.Add(Tuple.Create(IPAddress.Any, IPAddress.Broadcast));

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
                                            string chip = (parts.Length >= 5 && !string.IsNullOrWhiteSpace(parts[4])) ? parts[4].Trim() : "esp32c3";
                                            lock (foundLock)
                                            {
                                                found[parts[1]] = new[] { parts[1], parts[2], parts[3], chip };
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
                form.Text = I18n.T("discover_title");
                form.Width = 430;
                form.Height = 290;
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.StartPosition = FormStartPosition.CenterScreen;
                form.MaximizeBox = false;
                form.MinimizeBox = false;

                var info = new Label { Left = 16, Top = 12, Width = 385, Text = I18n.T("discover_scanning") };
                var listBox = new ListBox { Left = 16, Top = 38, Width = 382, Height = 160 };
                var scanBtn = new Button { Text = I18n.T("rescan"), Left = 16, Top = 208, Width = 100 };
                var connBtn = new Button { Text = I18n.T("connect_sel"), Left = 268, Top = 208, Width = 130, Enabled = false };
                var ips = new List<string>();

                Action doScan = () =>
                {
                    scanBtn.Enabled = false;
                    connBtn.Enabled = false;
                    listBox.Items.Clear();
                    ips.Clear();
                    info.Text = I18n.T("discover_scanning");
                    Task.Run(() =>
                    {
                        var devices = DiscoverDevicesInLan();
                        form.BeginInvoke(new Action(() =>
                        {
                            if (devices.Count == 0)
                            {
                                info.Text = I18n.T("discover_none");
                            }
                            else
                            {
                                info.Text = I18n.T("discover_found", devices.Count);
                                foreach (var d in devices)
                                {
                                    ips.Add(d[0]);
                                    string mark = (d[0] == _deviceIp) ? " [*]" : "";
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
                        ShowBalloon(I18n.T("switched_title"), I18n.T("switched_msg", _deviceIp));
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
                form.Text = I18n.T("ip_title");
                form.Width = 330;
                form.Height = 145;
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.StartPosition = FormStartPosition.CenterScreen;
                form.MaximizeBox = false;
                form.MinimizeBox = false;

                var label = new Label { Left = 16, Top = 15, Width = 280, Text = I18n.T("ip_prompt") };
                var box = new TextBox { Left = 16, Top = 38, Width = 280, Text = _deviceIp };
                var okBtn = new Button { Text = I18n.T("save_reconnect"), Left = 176, Top = 70, Width = 120, DialogResult = DialogResult.OK };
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

        private void StopGdbProcess()
        {
            bool killedAny = false;
            try
            {
                if (_gdbProc != null)
                {
                    if (!_gdbProc.HasExited)
                    {
                        _gdbProc.Kill();
                        _gdbProc.WaitForExit(500);
                        killedAny = true;
                    }
                    _gdbProc.Dispose();
                    _gdbProc = null;
                }
            }
            catch { }

            string pidFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "pyocd_gdb.pid");
            try
            {
                if (File.Exists(pidFile))
                {
                    int pid;
                    if (int.TryParse(File.ReadAllText(pidFile).Trim(), out pid) && pid > 0)
                    {
                        try
                        {
                            using (var p = Process.GetProcessById(pid))
                            {
                                if (p != null && !p.HasExited &&
                                    p.ProcessName.IndexOf("python", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    p.Kill();
                                    p.WaitForExit(500);
                                    killedAny = true;
                                }
                            }
                        }
                        catch { }
                    }
                    File.Delete(pidFile);
                }
            }
            catch { }

            if (killedAny)
            {
                Thread.Sleep(250);
            }
        }

        internal void SetGdbServerEnabled(bool enable)
        {
            _gdbServerEnabled = enable;
            if (_workMode == "pyocd")
            {
                SwitchWorkMode("pyocd", false);
            }
            else if (enable)
            {
                SwitchWorkMode("pyocd", false);
            }
            else
            {
                Task.Run(() => StopGdbProcess());
            }
        }

        internal void SwitchWorkMode(string mode, bool showTip)
        {
            string pyScript = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "c3_pyocd.py");
            if (mode == "pyocd")
            {
                if (!File.Exists(pyScript))
                {
                    MessageBox.Show("c3_pyocd.py not found in:\n" + AppDomain.CurrentDomain.BaseDirectory,
                        "pyOCD", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                _workMode = "pyocd";
                _gdbModeActive = _gdbServerEnabled;
                _proxyPaused = true;
                _modeKeilItem.Checked = false;
                _modePyocdItem.Checked = true;
                _pyocdFlashItem.Visible = true;
                SaveConfig();

                string targetName = string.IsNullOrWhiteSpace(_pyocdTarget) ? "stm32h743xx" : _pyocdTarget;
                string ipCopy = _deviceIp;
                string packCopy = _pyocdPack;
                string elfCopy = _pyocdFile;
                bool startGdb = _gdbServerEnabled;
                UpdateUiState(true, startGdb ? "gdb_running" : "connected", startGdb ? targetName : "pyOCD Idle");

                Task.Run(() =>
                {
                    PauseKeilProxy();
                    StopGdbProcess();
                    if (!_running || _workMode != "pyocd") return;
                    if (!startGdb)
                    {
                        if (showTip)
                            ShowBalloon("pyOCD Mode", "Flash ready (GDB Server OFF - zero idle polling)");
                        return;
                    }
                    try
                    {
                        string args = string.Format("-u \"{0}\" gdb --ip {1} -t {2} -f {3} --port 3333",
                            pyScript, ipCopy, targetName, _pyocdFreq);
                        if (!string.IsNullOrWhiteSpace(packCopy) && (File.Exists(packCopy) || Directory.Exists(packCopy)))
                        {
                            args += string.Format(" --pack \"{0}\"", packCopy);
                        }
                        if (!string.IsNullOrWhiteSpace(elfCopy) && File.Exists(elfCopy) &&
                            (elfCopy.EndsWith(".elf", StringComparison.OrdinalIgnoreCase) || elfCopy.EndsWith(".axf", StringComparison.OrdinalIgnoreCase)))
                        {
                            args += string.Format(" --elf \"{0}\"", elfCopy);
                        }
                        var psi = new ProcessStartInfo
                        {
                            FileName = "python",
                            Arguments = args,
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
                        };
                        _gdbProc = Process.Start(psi);
                        try
                        {
                            if (_gdbProc != null)
                                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "pyocd_gdb.pid"), _gdbProc.Id.ToString());
                        }
                        catch { }
                        if (showTip)
                            ShowBalloon("pyOCD Mode", "Flash ready & GDB Server :3333 (" + targetName + ")");
                    }
                    catch (Exception ex)
                    {
                        _gdbModeActive = false;
                        ShowBalloon("pyOCD Error", ex.Message);
                    }
                });
            }
            else
            {
                _workMode = "keil";
                _gdbModeActive = false;
                _modeKeilItem.Checked = true;
                _modePyocdItem.Checked = false;
                _pyocdFlashItem.Visible = false;
                SaveConfig();

                Task.Run(() =>
                {
                    StopGdbProcess();
                    ResumeKeilProxy();
                    if (showTip)
                        ShowBalloon("Keil Mode", "Switched to Keil (elaphureLink) mode");
                });
            }
        }

        internal List<string> RunPyocdHelper(string subArgs)
        {
            var lines = new List<string>();
            string pyScript = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "c3_pyocd.py");
            if (!File.Exists(pyScript)) return lines;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "python",
                    Arguments = string.Format("\"{0}\" {1}", pyScript, subArgs),
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
                };
                using (var proc = Process.Start(psi))
                {
                    string output = proc.StandardOutput.ReadToEnd();
                    proc.WaitForExit(10000);
                    if (!string.IsNullOrEmpty(output))
                    {
                        foreach (string raw in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            string s = raw.Trim();
                            if (!string.IsNullOrEmpty(s)) lines.Add(s);
                        }
                    }
                }
            }
            catch { }
            return lines;
        }

        private void PromptSetKeilRoot()
        {
            using (var form = new Form())
            {
                form.Text = I18n.T("keil_dir").TrimEnd('.');
                form.Width = 460;
                form.Height = 165;
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.StartPosition = FormStartPosition.CenterScreen;
                form.MaximizeBox = false;
                form.MinimizeBox = false;

                var lbl = new Label { Left = 16, Top = 14, Width = 420, Text = "Keil MDK root directory (containing TOOLS.INI):" };
                var box = new TextBox { Left = 16, Top = 38, Width = 335, Text = _keilRootDir };
                var browseBtn = new Button { Text = "...", Left = 357, Top = 36, Width = 75, Height = 24 };
                browseBtn.Click += (s, e) =>
                {
                    using (var fbd = new FolderBrowserDialog())
                    {
                        fbd.Description = "Select Keil MDK root directory (containing TOOLS.INI)";
                        if (Directory.Exists(box.Text)) fbd.SelectedPath = box.Text;
                        if (fbd.ShowDialog() == DialogResult.OK) box.Text = fbd.SelectedPath;
                    }
                };

                var okBtn = new Button { Text = I18n.T("apply"), Left = 322, Top = 80, Width = 110, Height = 28 };
                okBtn.Click += (s, e) =>
                {
                    string dir = box.Text.Trim().Trim('"');
                    if (!string.IsNullOrEmpty(dir) && !File.Exists(Path.Combine(dir, "TOOLS.INI")))
                    {
                        MessageBox.Show("TOOLS.INI not found in:\n" + dir, form.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    _keilRootDir = dir;
                    SaveConfig();
                    int count = string.IsNullOrEmpty(dir) ? 0 : RunPyocdHelper(string.Format("scan-keil \"{0}\"", dir)).Count;
                    MessageBox.Show(string.Format("Saved Keil root directory!\nInherited {0} installed Keil DFP pack(s).", count),
                        form.Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    form.DialogResult = DialogResult.OK;
                    form.Close();
                };

                form.Controls.Add(lbl);
                form.Controls.Add(box);
                form.Controls.Add(browseBtn);
                form.Controls.Add(okBtn);
                form.AcceptButton = okBtn;
                form.ShowDialog();
            }
        }

        internal static bool TryParseHexOrDec(string raw, out uint val)
        {
            val = 0;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string s = raw.Trim();
            int sp = s.IndexOf(' ');
            if (sp > 0) s = s.Substring(0, sp).Trim();
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return uint.TryParse(s.Substring(2), System.Globalization.NumberStyles.HexNumber, null, out val);
            return uint.TryParse(s, out val);
        }

        private void PromptPyocdFlash()
        {
            string pyScript = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "c3_pyocd.py");
            if (!File.Exists(pyScript))
            {
                MessageBox.Show("c3_pyocd.py not found in:\n" + AppDomain.CurrentDomain.BaseDirectory,
                    "pyOCD", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string[] builtinTargets = {
                "stm32h743xx", "stm32h750xx", "stm32f407vg", "stm32f103rc",
                "stm32g431cb", "stm32f429zi", "cortex_m"
            };

            using (var form = new Form())
            {
                form.Text = I18n.T("pyocd_flash").TrimEnd('.') + " / Read Flash";
                form.Width = 610;
                form.Height = 520;
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.StartPosition = FormStartPosition.CenterScreen;
                form.MaximizeBox = false;
                form.MinimizeBox = false;

                // --- Shared top: Pack + Target MCU ---
                var lblPack = new Label { Left = 16, Top = 15, Width = 115, Text = "Keil / CMSIS Pack:" };
                var cmbPack = new ComboBox { Left = 135, Top = 12, Width = 375, DropDownStyle = ComboBoxStyle.DropDown };
                var btnPack = new Button { Left = 516, Top = 11, Width = 66, Height = 23, Text = "..." };

                var lblTarget = new Label { Left = 16, Top = 46, Width = 115, Text = "Target MCU:" };
                var cmbTarget = new ComboBox { Left = 135, Top = 43, Width = 270, DropDownStyle = ComboBoxStyle.DropDown };
                var lblPackInfo = new Label { Left = 412, Top = 46, Width = 170, ForeColor = Color.Gray, Text = "" };

                // --- 2-Tab Control: Tab 1 = Flash, Tab 2 = Read Flash & Clone ---
                var tabs = new TabControl { Left = 16, Top = 76, Width = 566, Height = 152 };
                var tabFlash = new TabPage("Flash Firmware (.hex/.elf/.bin)");
                var tabRead = new TabPage("Read Flash / Backup & Clone");
                tabs.TabPages.Add(tabFlash);
                tabs.TabPages.Add(tabRead);

                // Tab 1 controls (Flash)
                var lblFile = new Label { Left = 12, Top = 16, Width = 110, Text = "Firmware File:" };
                var txtFile = new TextBox { Left = 125, Top = 13, Width = 345, Text = _pyocdFile };
                var btnFile = new Button { Left = 476, Top = 12, Width = 66, Height = 23, Text = "..." };

                var lblBase = new Label { Left = 12, Top = 48, Width = 110, Text = "Base Addr (.bin):" };
                var txtBase = new TextBox
                {
                    Left = 125, Top = 45, Width = 140,
                    Text = string.IsNullOrWhiteSpace(_pyocdBaseAddr) ? "0x08000000" : _pyocdBaseAddr
                };
                var lblBaseHint = new Label { Left = 272, Top = 48, Width = 270, ForeColor = Color.Gray, Text = "" };
                var btnFlash = new Button { Left = 412, Top = 82, Width = 130, Height = 30, Text = "Flash Firmware" };

                tabFlash.Controls.Add(lblFile);
                tabFlash.Controls.Add(txtFile);
                tabFlash.Controls.Add(btnFile);
                tabFlash.Controls.Add(lblBase);
                tabFlash.Controls.Add(txtBase);
                tabFlash.Controls.Add(lblBaseHint);
                tabFlash.Controls.Add(btnFlash);

                // Tab 2 controls (Read Flash + Convert + Clone Flash)
                var lblReadAddr = new Label { Left = 12, Top = 16, Width = 80, Text = "Start Addr:" };
                var txtReadAddr = new TextBox
                {
                    Left = 96, Top = 13, Width = 125,
                    Text = string.IsNullOrWhiteSpace(_pyocdReadAddr) ? "0x08000000" : _pyocdReadAddr
                };
                var lblReadSize = new Label { Left = 236, Top = 16, Width = 50, Text = "Size:" };
                var cmbReadSize = new ComboBox { Left = 288, Top = 13, Width = 180, DropDownStyle = ComboBoxStyle.DropDown };
                cmbReadSize.Items.AddRange(new object[] {
                    "0x10000 (64 KB)", "0x20000 (128 KB)", "0x40000 (256 KB)",
                    "0x80000 (512 KB)", "0x100000 (1 MB)", "0x200000 (2 MB)"
                });
                cmbReadSize.Text = string.IsNullOrWhiteSpace(_pyocdReadSize) ? "0x20000 (128 KB)" : _pyocdReadSize;

                var lblReadFile = new Label { Left = 12, Top = 48, Width = 80, Text = "Export File:" };
                string defaultDump = string.IsNullOrWhiteSpace(_pyocdReadFile)
                    ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "flash_dump.hex")
                    : _pyocdReadFile;
                var txtReadFile = new TextBox { Left = 96, Top = 45, Width = 374, Text = defaultDump };
                var btnReadBrowse = new Button { Left = 476, Top = 44, Width = 66, Height = 23, Text = "..." };

                var btnReadStart = new Button { Left = 12, Top = 82, Width = 150, Height = 30, Text = "Read Flash" };
                var btnConvert = new Button { Left = 172, Top = 82, Width = 165, Height = 30, Text = "Export .bin / .hex" };
                var btnFlashDump = new Button { Left = 347, Top = 82, Width = 195, Height = 30, Text = "Flash Dump to Target" };

                tabRead.Controls.Add(lblReadAddr);
                tabRead.Controls.Add(txtReadAddr);
                tabRead.Controls.Add(lblReadSize);
                tabRead.Controls.Add(cmbReadSize);
                tabRead.Controls.Add(lblReadFile);
                tabRead.Controls.Add(txtReadFile);
                tabRead.Controls.Add(btnReadBrowse);
                tabRead.Controls.Add(btnReadStart);
                tabRead.Controls.Add(btnConvert);
                tabRead.Controls.Add(btnFlashDump);

                // --- Shared bottom: Log + ProgressBar + Keil Root ---
                var logBox = new TextBox
                {
                    Left = 16, Top = 236, Width = 566, Height = 168,
                    Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                    Font = new Font("Consolas", 9f),
                    BackColor = Color.FromArgb(15, 23, 42),
                    ForeColor = Color.FromArgb(226, 232, 240)
                };

                var progressBar = new ProgressBar
                {
                    Left = 16, Top = 412, Width = 512, Height = 20,
                    Minimum = 0, Maximum = 100, Value = 0
                };
                var lblPct = new Label
                {
                    Left = 534, Top = 414, Width = 48, Height = 18,
                    TextAlign = ContentAlignment.MiddleRight,
                    Text = "0%"
                };

                var btnKeilDir = new Button { Left = 16, Top = 442, Width = 230, Height = 30, Text = I18n.T("keil_dir").TrimEnd('.') };

                var packLabels = new List<string>();
                var packPaths = new List<string>();
                bool suppressEvents = true;

                Func<string> getSelectedPackPath = () =>
                {
                    int idx = cmbPack.SelectedIndex;
                    if (idx >= 0 && idx < packPaths.Count && cmbPack.Text == packLabels[idx])
                        return packPaths[idx];
                    string txt = cmbPack.Text.Trim().Trim('"');
                    if (txt.StartsWith("(")) return "";
                    return txt;
                };

                Action updateBaseAddrState = () =>
                {
                    bool isBin = txtFile.Text.Trim().Trim('"').EndsWith(".bin", StringComparison.OrdinalIgnoreCase);
                    txtBase.Enabled = isBin;
                    lblBaseHint.Text = isBin
                        ? "Required for .bin (e.g. 0x08020000)"
                        : "Auto from .hex / .elf (for .bin only)";
                };

                Action saveCurrentSelection = () =>
                {
                    if (suppressEvents) return;
                    _pyocdFile = txtFile.Text.Trim().Trim('"');
                    _pyocdPack = getSelectedPackPath();
                    if (!string.IsNullOrWhiteSpace(cmbTarget.Text))
                        _pyocdTarget = cmbTarget.Text.Trim();
                    if (!string.IsNullOrWhiteSpace(txtBase.Text))
                        _pyocdBaseAddr = txtBase.Text.Trim();
                    if (!string.IsNullOrWhiteSpace(txtReadAddr.Text))
                        _pyocdReadAddr = txtReadAddr.Text.Trim();
                    if (!string.IsNullOrWhiteSpace(cmbReadSize.Text))
                        _pyocdReadSize = cmbReadSize.Text.Trim();
                    if (!string.IsNullOrWhiteSpace(txtReadFile.Text))
                        _pyocdReadFile = txtReadFile.Text.Trim().Trim('"');
                    SaveConfig();
                };

                Action<bool> setBusy = (busy) =>
                {
                    if (form.IsDisposed || !form.IsHandleCreated) return;
                    try
                    {
                        form.BeginInvoke(new Action(() =>
                        {
                            btnFlash.Enabled = !busy;
                            btnReadStart.Enabled = !busy;
                            btnConvert.Enabled = !busy;
                            btnFlashDump.Enabled = !busy;
                        }));
                    }
                    catch { }
                };

                Action<int> setProgress = (pct) =>
                {
                    if (form.IsDisposed || !form.IsHandleCreated) return;
                    try
                    {
                        form.BeginInvoke(new Action(() =>
                        {
                            if (!progressBar.IsDisposed)
                            {
                                int v = Math.Max(0, Math.Min(100, pct));
                                progressBar.Value = v;
                                lblPct.Text = v + "%";
                            }
                        }));
                    }
                    catch { }
                };

                Action<string> appendLog = (line) =>
                {
                    if (line.StartsWith("PROGRESS:"))
                    {
                        int pct;
                        if (int.TryParse(line.Substring(9).Trim(), out pct))
                            setProgress(pct);
                        return;
                    }
                    if (form.IsDisposed || !form.IsHandleCreated) return;
                    try
                    {
                        form.BeginInvoke(new Action(() =>
                        {
                            if (!logBox.IsDisposed) logBox.AppendText(line + "\r\n");
                        }));
                    }
                    catch { }
                };

                Action<string, string, bool> runPyocdCommand = (pyArgs, doneBanner, needsTargetBus) =>
                {
                    setBusy(true);
                    setProgress(0);
                    logBox.Clear();

                    bool wasGdb = _gdbModeActive;
                    Task.Run(() =>
                    {
                        if (needsTargetBus)
                        {
                            if (wasGdb) StopGdbProcess();
                            PauseKeilProxy();
                        }
                        try
                        {
                            var psi = new ProcessStartInfo
                            {
                                FileName = "python",
                                Arguments = pyArgs,
                                UseShellExecute = false,
                                RedirectStandardOutput = true,
                                RedirectStandardError = true,
                                StandardOutputEncoding = Encoding.UTF8,
                                StandardErrorEncoding = Encoding.UTF8,
                                CreateNoWindow = true,
                                WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
                            };
                            appendLog("> python " + pyArgs);
                            using (var proc = new Process { StartInfo = psi })
                            {
                                proc.OutputDataReceived += (ps, pe) => { if (pe.Data != null) appendLog(pe.Data); };
                                proc.ErrorDataReceived += (ps, pe) => { if (pe.Data != null) appendLog(pe.Data); };
                                proc.Start();
                                proc.BeginOutputReadLine();
                                proc.BeginErrorReadLine();
                                proc.WaitForExit();
                                appendLog(proc.ExitCode == 0
                                    ? ("\r\n=== " + doneBanner + " SUCCESS ===")
                                    : ("\r\n=== " + doneBanner + " FAILED (exit " + proc.ExitCode + ") ==="));
                            }
                        }
                        catch (Exception ex)
                        {
                            appendLog("[ERROR] " + ex.Message);
                        }
                        finally
                        {
                            if (needsTargetBus)
                            {
                                if (wasGdb)
                                    _uiInvoker.BeginInvoke(new Action(() => SwitchWorkMode("pyocd", false)));
                                else
                                    ResumeKeilProxy();
                            }
                            setBusy(false);
                        }
                    });
                };

                Action<string, bool> loadTargetsForPack = (packPath, keepSavedTarget) =>
                {
                    if (string.IsNullOrWhiteSpace(packPath))
                    {
                        cmbTarget.Items.Clear();
                        cmbTarget.Items.AddRange(builtinTargets);
                        lblPackInfo.Text = "Built-in targets";
                        if (keepSavedTarget && !string.IsNullOrWhiteSpace(_pyocdTarget))
                            cmbTarget.Text = _pyocdTarget;
                        else if (cmbTarget.Items.Count > 0)
                            cmbTarget.SelectedIndex = 0;
                        return;
                    }

                    lblPackInfo.Text = "Loading MCUs...";
                    cmbTarget.Enabled = false;
                    Task.Run(() =>
                    {
                        var devs = RunPyocdHelper(string.Format("list-pack \"{0}\"", packPath));
                        try
                        {
                            if (!form.IsDisposed && form.IsHandleCreated)
                            {
                                form.BeginInvoke(new Action(() =>
                                {
                                    bool prevSuppress = suppressEvents;
                                    suppressEvents = true;
                                    cmbTarget.Items.Clear();
                                    if (devs.Count > 0)
                                    {
                                        foreach (string d in devs) cmbTarget.Items.Add(d);
                                        lblPackInfo.Text = devs.Count + " MCU(s)";
                                        if (keepSavedTarget && devs.Contains(_pyocdTarget))
                                            cmbTarget.Text = _pyocdTarget;
                                        else
                                            cmbTarget.SelectedIndex = 0;
                                    }
                                    else
                                    {
                                        cmbTarget.Items.AddRange(builtinTargets);
                                        lblPackInfo.Text = "No devices found";
                                    }
                                    cmbTarget.Enabled = true;
                                    suppressEvents = prevSuppress;
                                    saveCurrentSelection();
                                }));
                            }
                        }
                        catch { }
                    });
                };

                Action populatePacks = () =>
                {
                    suppressEvents = true;
                    packLabels.Clear();
                    packPaths.Clear();
                    cmbPack.Items.Clear();

                    packLabels.Add("(Built-in pyOCD Targets)");
                    packPaths.Add("");
                    cmbPack.Items.Add(packLabels[0]);

                    if (!string.IsNullOrWhiteSpace(_keilRootDir) && Directory.Exists(_keilRootDir))
                    {
                        var keilPacks = RunPyocdHelper(string.Format("scan-keil \"{0}\"", _keilRootDir));
                        foreach (string line in keilPacks)
                        {
                            string[] parts = line.Split(new[] { '|' }, 2);
                            if (parts.Length == 2)
                            {
                                packLabels.Add("[Keil] " + parts[0]);
                                packPaths.Add(parts[1]);
                                cmbPack.Items.Add("[Keil] " + parts[0]);
                            }
                        }
                    }

                    int selIdx = 0;
                    if (!string.IsNullOrWhiteSpace(_pyocdPack))
                    {
                        int found = packPaths.FindIndex(p => string.Equals(p, _pyocdPack, StringComparison.OrdinalIgnoreCase));
                        if (found >= 0)
                        {
                            selIdx = found;
                        }
                        else
                        {
                            string lbl = Path.GetFileName(_pyocdPack);
                            packLabels.Add(lbl);
                            packPaths.Add(_pyocdPack);
                            cmbPack.Items.Add(lbl);
                            selIdx = packPaths.Count - 1;
                        }
                    }
                    cmbPack.SelectedIndex = selIdx;
                    suppressEvents = false;
                    loadTargetsForPack(packPaths[selIdx], true);
                };

                btnFile.Click += (s, e) =>
                {
                    using (var ofd = new System.Windows.Forms.OpenFileDialog())
                    {
                        ofd.Filter = "Firmware (*.hex;*.elf;*.axf;*.bin)|*.hex;*.elf;*.axf;*.bin|All Files (*.*)|*.*";
                        if (File.Exists(txtFile.Text)) ofd.InitialDirectory = Path.GetDirectoryName(txtFile.Text);
                        if (ofd.ShowDialog() == DialogResult.OK)
                        {
                            txtFile.Text = ofd.FileName;
                            updateBaseAddrState();
                            saveCurrentSelection();
                        }
                    }
                };

                btnPack.Click += (s, e) =>
                {
                    using (var ofd = new System.Windows.Forms.OpenFileDialog())
                    {
                        ofd.Filter = "CMSIS Pack (*.pack)|*.pack|All Files (*.*)|*.*";
                        if (ofd.ShowDialog() == DialogResult.OK)
                        {
                            string chosen = ofd.FileName;
                            int idx = packPaths.FindIndex(p => string.Equals(p, chosen, StringComparison.OrdinalIgnoreCase));
                            suppressEvents = true;
                            if (idx < 0)
                            {
                                string lbl = Path.GetFileName(chosen);
                                packLabels.Add(lbl);
                                packPaths.Add(chosen);
                                cmbPack.Items.Add(lbl);
                                idx = packPaths.Count - 1;
                            }
                            cmbPack.SelectedIndex = idx;
                            suppressEvents = false;
                            saveCurrentSelection();
                            loadTargetsForPack(chosen, false);
                        }
                    }
                };

                btnReadBrowse.Click += (s, e) =>
                {
                    using (var sfd = new System.Windows.Forms.SaveFileDialog())
                    {
                        sfd.Filter = "Intel HEX (*.hex)|*.hex|Raw Binary (*.bin)|*.bin";
                        sfd.FileName = Path.GetFileName(txtReadFile.Text);
                        if (sfd.ShowDialog() == DialogResult.OK)
                        {
                            txtReadFile.Text = sfd.FileName;
                            saveCurrentSelection();
                        }
                    }
                };

                cmbPack.SelectedIndexChanged += (s, e) =>
                {
                    if (suppressEvents) return;
                    string pk = getSelectedPackPath();
                    saveCurrentSelection();
                    loadTargetsForPack(pk, false);
                };

                cmbTarget.SelectedIndexChanged += (s, e) => saveCurrentSelection();
                cmbTarget.TextChanged += (s, e) => saveCurrentSelection();
                txtFile.TextChanged += (s, e) => { updateBaseAddrState(); saveCurrentSelection(); };
                txtBase.TextChanged += (s, e) => saveCurrentSelection();
                txtReadAddr.TextChanged += (s, e) => saveCurrentSelection();
                cmbReadSize.TextChanged += (s, e) => saveCurrentSelection();
                txtReadFile.TextChanged += (s, e) => saveCurrentSelection();
                form.FormClosing += (s, e) => saveCurrentSelection();

                btnKeilDir.Click += (s, e) =>
                {
                    PromptSetKeilRoot();
                    populatePacks();
                };

                // Helper to append --pack if selected
                Func<string> getPackArg = () =>
                {
                    string pk = _pyocdPack;
                    if (!string.IsNullOrWhiteSpace(pk) && (File.Exists(pk) || Directory.Exists(pk)))
                        return string.Format(" --pack \"{0}\"", pk);
                    return "";
                };

                // Tab 1: Flash Firmware
                btnFlash.Click += (s, e) =>
                {
                    saveCurrentSelection();
                    string fw = _pyocdFile;
                    string tgt = string.IsNullOrWhiteSpace(_pyocdTarget) ? "cortex_m" : _pyocdTarget;
                    if (!File.Exists(fw))
                    {
                        MessageBox.Show("Firmware file not found:\n" + fw, form.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    bool isBin = fw.EndsWith(".bin", StringComparison.OrdinalIgnoreCase);
                    string baseAddrArg = "";
                    if (isBin)
                    {
                        uint parsedAddr;
                        if (!TryParseHexOrDec(txtBase.Text, out parsedAddr))
                        {
                            MessageBox.Show("Invalid .bin start address: " + txtBase.Text + "\nExample: 0x08020000", form.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            return;
                        }
                        baseAddrArg = string.Format(" --base-address 0x{0:X8}", parsedAddr);
                    }
                    string pyArgs = string.Format("-u \"{0}\" flash \"{1}\" --ip {2} -t {3}{4}{5}",
                        pyScript, fw, _deviceIp, tgt, baseAddrArg, getPackArg());
                    runPyocdCommand(pyArgs, "FLASH", true);
                };

                // Tab 2: Read Flash -> .hex or .bin
                btnReadStart.Click += (s, e) =>
                {
                    saveCurrentSelection();
                    string tgt = string.IsNullOrWhiteSpace(_pyocdTarget) ? "cortex_m" : _pyocdTarget;
                    string outFile = txtReadFile.Text.Trim().Trim('"');
                    if (string.IsNullOrWhiteSpace(outFile))
                    {
                        MessageBox.Show("Please specify an output .hex or .bin file.", form.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    uint startAddr, readSize;
                    if (!TryParseHexOrDec(txtReadAddr.Text, out startAddr))
                    {
                        MessageBox.Show("Invalid Start Addr: " + txtReadAddr.Text, form.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    if (!TryParseHexOrDec(cmbReadSize.Text, out readSize) || readSize == 0)
                    {
                        MessageBox.Show("Invalid Size: " + cmbReadSize.Text, form.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    string pyArgs = string.Format("-u \"{0}\" read \"{1}\" --ip {2} -t {3} --addr 0x{4:X8} --size 0x{5:X}{6}",
                        pyScript, outFile, _deviceIp, tgt, startAddr, readSize, getPackArg());
                    runPyocdCommand(pyArgs, "READ FLASH", true);
                };

                // Tab 2: Convert dumped file (.bin <-> .hex)
                btnConvert.Click += (s, e) =>
                {
                    saveCurrentSelection();
                    string inFile = txtReadFile.Text.Trim().Trim('"');
                    if (!File.Exists(inFile))
                    {
                        MessageBox.Show("Please read Flash first (file not found):\n" + inFile, form.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    bool inIsHex = inFile.EndsWith(".hex", StringComparison.OrdinalIgnoreCase);
                    using (var sfd = new System.Windows.Forms.SaveFileDialog())
                    {
                        sfd.Filter = inIsHex ? "Raw Binary (*.bin)|*.bin|Intel HEX (*.hex)|*.hex"
                                             : "Intel HEX (*.hex)|*.hex|Raw Binary (*.bin)|*.bin";
                        sfd.FileName = Path.ChangeExtension(Path.GetFileName(inFile), inIsHex ? ".bin" : ".hex");
                        sfd.InitialDirectory = Path.GetDirectoryName(inFile);
                        if (sfd.ShowDialog() != DialogResult.OK) return;

                        uint baseAddr = 0x08000000;
                        TryParseHexOrDec(txtReadAddr.Text, out baseAddr);
                        string pyArgs = string.Format("-u \"{0}\" convert \"{1}\" \"{2}\" --base-address 0x{3:X8}",
                            pyScript, inFile, sfd.FileName, baseAddr);
                        runPyocdCommand(pyArgs, "EXPORT", false);
                    }
                };

                // Tab 2: Flash the dumped file onto another board directly!
                btnFlashDump.Click += (s, e) =>
                {
                    saveCurrentSelection();
                    string dumpFile = txtReadFile.Text.Trim().Trim('"');
                    string tgt = string.IsNullOrWhiteSpace(_pyocdTarget) ? "cortex_m" : _pyocdTarget;
                    if (!File.Exists(dumpFile))
                    {
                        MessageBox.Show("Dump file not found (please Read Flash first):\n" + dumpFile, form.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    bool isBin = dumpFile.EndsWith(".bin", StringComparison.OrdinalIgnoreCase);
                    string baseAddrArg = "";
                    if (isBin)
                    {
                        uint startAddr;
                        if (!TryParseHexOrDec(txtReadAddr.Text, out startAddr))
                        {
                            MessageBox.Show("Invalid Start Addr: " + txtReadAddr.Text, form.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            return;
                        }
                        baseAddrArg = string.Format(" --base-address 0x{0:X8}", startAddr);
                    }
                    string pyArgs = string.Format("-u \"{0}\" flash \"{1}\" --ip {2} -t {3}{4}{5}",
                        pyScript, dumpFile, _deviceIp, tgt, baseAddrArg, getPackArg());
                    runPyocdCommand(pyArgs, "CLONE FLASH", true);
                };

                form.Shown += (s, e) => { updateBaseAddrState(); populatePacks(); };

                form.Controls.Add(lblPack);
                form.Controls.Add(cmbPack);
                form.Controls.Add(btnPack);
                form.Controls.Add(lblTarget);
                form.Controls.Add(cmbTarget);
                form.Controls.Add(lblPackInfo);
                form.Controls.Add(tabs);
                form.Controls.Add(logBox);
                form.Controls.Add(progressBar);
                form.Controls.Add(lblPct);
                form.Controls.Add(btnKeilDir);
                form.ShowDialog();
            }
        }

        private void ExitApp()
        {
            _isExiting = true;
            _running = false;
            StopGdbProcess();
            lock (_proxyLock)
            {
                try { ElaphureNative.el_proxy_stop(); } catch { }
            }
            if (_mainWin != null)
            {
                try { _mainWin.Close(); } catch { }
            }
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            if (_iconConnected != null) _iconConnected.Dispose();
            if (_iconDisconnected != null) _iconDisconnected.Dispose();
            if (_hIconConnected != IntPtr.Zero) DestroyIcon(_hIconConnected);
            if (_hIconDisconnected != IntPtr.Zero) DestroyIcon(_hIconDisconnected);
            if (_uiInvoker != null) _uiInvoker.Dispose();
            if (System.Windows.Application.Current != null)
                System.Windows.Application.Current.Shutdown();
            else
                Application.Exit();
        }

        private static IntPtr CreateEsp32HIcon(Color statusColor)
        {
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using (var pinBrush = new SolidBrush(Color.FromArgb(234, 179, 8)))
                {
                    for (int i = 0; i < 5; i++)
                    {
                        int y = 5 + i * 5;
                        g.FillRectangle(pinBrush, 1, y, 4, 2);
                        g.FillRectangle(pinBrush, 27, y, 4, 2);
                    }
                }

                using (var pcbBrush = new SolidBrush(Color.FromArgb(15, 23, 42)))
                using (var pcbBorder = new Pen(Color.FromArgb(71, 85, 105), 1.5f))
                {
                    g.FillRectangle(pcbBrush, 5, 2, 22, 28);
                    g.DrawRectangle(pcbBorder, 5, 2, 22, 28);
                }

                using (var metalBrush = new SolidBrush(Color.FromArgb(148, 163, 184)))
                    g.FillRectangle(metalBrush, 10, 1, 12, 4);

                using (var chipBrush = new SolidBrush(Color.FromArgb(30, 41, 59)))
                using (var chipPen = new Pen(Color.FromArgb(148, 163, 184), 1.2f))
                {
                    g.FillRectangle(chipBrush, 8, 8, 16, 16);
                    g.DrawRectangle(chipPen, 8, 8, 16, 16);
                }

                using (var statusBrush = new SolidBrush(statusColor))
                using (var wavePen = new Pen(statusColor, 2.0f))
                {
                    g.DrawArc(wavePen, 10, 10, 12, 12, 215, 110);
                    g.FillEllipse(statusBrush, 13, 16, 6, 6);
                }

                using (var antBrush = new SolidBrush(Color.FromArgb(226, 232, 240)))
                    g.FillRectangle(antBrush, 11, 26, 10, 2);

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
                if (!createdNew) return;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                var wpfApp = new System.Windows.Application();
                wpfApp.ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
                var tray = new TrayApp();
                tray.ShowDashboard(0);
                wpfApp.Run();
            }
        }
    }
}
