using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Shell;
using WinForms = System.Windows.Forms;

namespace C3DAPLinkTray
{
    internal class MainWindow : Window
    {
        private readonly TrayApp _app;

        // Header / Status
        private Border _statusBadge;
        private Ellipse _statusDot;
        private TextBlock _lblHeaderStatus;
        private TextBlock _lblHeaderIp;
        private Border _usbBadge;
        private TextBlock _lblUsbStatus;
        private TextBlock _lblConnFeedback;

        // Sidebar buttons
        private Button _navDashboard;
        private Button _navFlash;
        private Button _navSerial;
        private Button _navOffline;
        private Button _navPins;
        private Button _navSettings;
        private Button _navGuide;

        // Pages
        private Grid _pageDashboard;
        private Grid _pageFlash;
        private Grid _pageSerial;
        private Grid _pageOffline;
        private Grid _pagePins;
        private Grid _pageSettings;
        private Grid _pageGuide;

        // Serial Monitor controls
        private Grid _serialLayoutHost;
        private TabControl _serialTabs;
        private TabControl _serialTabs2;
        private int _serialLayoutMode = 0; // 0=Single, 1=Left|Right, 2=Top/Bottom
        private Button _btnLaySingle;
        private Button _btnLayLR;
        private Button _btnLayTB;
        private readonly List<SerialSessionControl> _allSerialSessions = new List<SerialSessionControl>();
        private readonly List<SerialPopoutWindow> _popoutWindows = new List<SerialPopoutWindow>();
        private Button _btnMaxRestore;
        private Border _outerBorder;

        // Offline Flash controls
        private ComboBox _cmbOffDevice;
        private List<Tuple<bool, string, string>> _offDeviceTargets = new List<Tuple<bool, string, string>>();
        private bool _suppressOffDevEvents = false;
        private TextBlock _lblOffStatus;
        private TextBlock _lblOffTarget;
        private TextBlock _lblOffFw;
        private TextBlock _lblOffSize;
        private TextBox _txtOffLog;
        private ProgressBar _pbOffProg;
        private TextBlock _lblOffPct;
        private Button _btnOffUpload;
        private Button _btnOffTrigger;
        private Button _btnOffClear;
        private Button _btnOffRefresh;
        private CheckBox _chkOffLockRdp;

        // Dashboard controls
        private TextBlock _lblActiveSummary;
        private StackPanel _activeConnList;
        private TextBlock _lblUsbComHint;
        private ComboBox _cmbDevices;
        private List<Tuple<bool, string, string>> _dashDeviceTargets = new List<Tuple<bool, string, string>>();
        private TextBox _txtDashName;
        private TextBox _txtDashIp;
        private StackPanel _wifiEditRow;
        private Button _btnWebConsole;
        private bool _suppressDevEvents = false;
        private Button _btnModeKeil;
        private Button _btnModePyocd;
        private Button _btnToggleGdb;
        private ComboBox _cmbBaud1;
        private ComboBox _cmbBaud2;
        private ComboBox _cmbBaud3;
        private StackPanel _u3Row;
        private TextBlock _lblUartTitle;
        private ListBox _lstLanDevices;
        private TextBlock _lblScanStatus;
        private List<string[]> _scannedDevices = new List<string[]>();

        // Flash & Read controls
        private ComboBox _cmbPack;
        private ComboBox _cmbTarget;
        private ComboBox _cmbSwdFreq;
        private ComboBox _cmbTransport;
        private TextBlock _lblPackInfo;
        private Button _btnTabFlash;
        private Button _btnTabRead;
        private Border _panelFlash;
        private Border _panelRead;
        private TextBox _txtFwFile;
        private TextBox _txtBaseAddr;
        private TextBlock _lblBaseHint;
        private TextBox _txtReadAddr;
        private ComboBox _cmbReadSize;
        private TextBox _txtReadFile;
        private TextBox _txtLog;
        private ProgressBar _pbErase;
        private TextBlock _lblErasePct;
        private ProgressBar _pbProg;
        private TextBlock _lblProgPct;
        private Button _btnDoFlash;
        private Button _btnDoRead;
        private Button _btnDoConvert;
        private Button _btnDoClone;
        private Button _btnChipErase;
        private Button _btnLockRdp;
        private Button _btnUnlockRdp;
        private readonly int[] _swdFreqVals = { 20000000, 16000000, 10000000, 8000000, 4000000, 2000000, 1000000 };
        private List<string> _packLabels = new List<string>();
        private List<string> _packPaths = new List<string>();
        private bool _suppressFlashEvents = true;

        // Pins controls
        private ComboBox _cmbPinDevice;
        private List<Tuple<bool, string, string>> _pinDeviceTargets = new List<Tuple<bool, string, string>>(); // (isUsb, idOrIp, label)
        private bool _suppressPinDevEvents = false;
        private ComboBox[] _pinCombos = new ComboBox[9];
        private StackPanel[] _pinRows = new StackPanel[9];
        private TextBlock _lblPinStatus;
        private readonly int[] _safeGpiosC3 = { 0, 1, 2, 3, 4, 5, 6, 7, 10, 20, 21 };
        private readonly int[] _safeGpiosS3 = { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 21, 38, 39, 40, 41, 42, 43, 44, 45, 46, 47 };
        private bool _pinsAreS3 = false;

        // Settings controls
        private ComboBox _cmbLang;
        private TextBox _txtKeilRoot;
        private CheckBox _chkAutoStart;
        private CheckBox _chkVendorFast;
        private TextBlock _lblDriverStatus;
        private bool _suppressSettingEvents = true;

        private readonly List<Action> _langUpdaters = new List<Action>();

        private static readonly Dictionary<string, Dictionary<string, string>> UiDict =
            new Dictionary<string, Dictionary<string, string>>
        {
            { "en", new Dictionary<string, string> {
                { "nav_dash", "⚡  Dashboard" }, { "nav_flash", "🚀  Flash & Read" }, { "nav_ser", "💻  Serial Monitor" }, { "nav_off", "📦  Offline Flash" }, { "nav_pins", "🔌  GPIO Pins" }, { "nav_set", "⚙  Settings" }, { "nav_guide", "📖  User Guide" },
                { "sec_off_st", "Onboard Offline Storage (ESP32-C3 / S3, 2.75 MB Partition)" },
                { "sec_off_up", "Pack FlashOS Algorithm + Firmware & Upload (USB or Wi-Fi)" },
                { "btn_off_ref", "Refresh" }, { "btn_off_run", "Trigger Offline Flash" }, { "btn_off_clr", "Clear" },
                { "btn_off_up", "Pack & Upload to Flash" },
                { "off_hint", "Uses the Pack / Target MCU / Firmware / SWD Clock selected in 'Flash & Read'. Once uploaded, unplug PC and short-press BOOT button on ESP32-C3 to flash targets standalone (long-press 3s = Wi-Fi AP)." },
                { "sec_dev", "Device & Work Mode" }, { "lbl_ip", "ESP32-C3 IP:" }, { "btn_conn", "Connect" }, { "btn_reset", "nRESET Target" }, { "btn_web", "Web Console" },
                { "lbl_mode", "Work Mode:" }, { "mode_keil", "Keil Mode (elaphureLink)" }, { "mode_pyocd", "pyOCD Mode (Flash / GDB :3333)" },
                { "sec_uart", "Dual High-Speed Wireless UART (Up to 2.5 Mbps)" }, { "btn_apply", "Apply" },
                { "sec_lan", "LAN ESP32-C3 Devices" }, { "btn_scan", "Scan LAN (UDP 3241)" }, { "lan_hint", "Click Scan to discover ESP32-C3 devices on your network." },
                { "lbl_pack", "Keil / CMSIS Pack:" }, { "btn_browse", "Browse..." }, { "lbl_mcu", "Target MCU:" },
                { "tab_flash", "Flash Firmware (.hex/.elf/.bin)" }, { "tab_read", "Read Flash / Backup & Clone" },
                { "lbl_fw", "Firmware File:" }, { "lbl_base", "Base Addr (.bin):" }, { "btn_flash", "Start Flash" },
                { "lbl_raddr", "Start Addr:" }, { "lbl_rsize", "Size:" }, { "lbl_rfile", "Export File:" }, { "btn_saveas", "Save As..." },
                { "btn_read", "Read Flash" }, { "btn_conv", "Export .bin / .hex" }, { "btn_clone", "Flash Dump to Target" },
                { "btn_unlock", "Unlock RDP" },
                { "btn_lock", "Lock RDP" },
                { "lock_confirm", "Enable Read-Out Protection (RDP Level 1) on target MCU?\n\nSWD Flash read/write will be blocked until unlocked (Mass Erase).\nSafe & reversible (never sets permanent Level 2).\n\nContinue?" },
                { "chk_off_rdp", "Auto-enable Read-Out Protection (RDP Level 1) after offline flash" },
                { "btn_erase", "Chip Erase" },
                { "erase_confirm", "Execute FULL CHIP ERASE on the target MCU?\n\nWARNING: All Flash banks including Bootloader at 0x08000000 will be erased!\n\nContinue?" },
                { "unlock_confirm", "Unlock STM32H7 Read-Out Protection (RDP Level 1 -> Level 0)?\n\nWARNING: This triggers a hardware FULL CHIP MASS ERASE!\nAll Flash contents including the Bootloader at 0x08000000 will be wiped.\n\nContinue?" },
                { "sec_pins", "ESP32-C3 / S3 GPIO Remapping (USB & Wi-Fi Multi-Device, NVS Persistent)" }, { "pin_hint", "Select a USB or Wi-Fi device and click Reload." },
                { "btn_reload", "Reload Pins" }, { "btn_savepins", "Save & Reboot" },
                { "sec_gen", "General & Performance" }, { "lbl_lang", "UI Language:" },
                { "chk_auto", "Start silently in system tray with Windows" }, { "chk_vendor", "Enable FlashOS Fast Mode (0x88 Vendor Acceleration for Keil)" },
                { "sec_keil", "Keil MDK Integration (Inherit Packs & Patched Driver)" }, { "lbl_kdir", "Keil Root Dir:" },
                { "btn_savek", "Save & Rescan Packs" }, { "btn_instdrv", "Install / Update Patched Keil Driver" },
                { "drv_hint", "Includes zero-dependency patched elaphureLink.dll (no Autodetect/HW Reset popups)." }
            } },
            { "zh", new Dictionary<string, string> {
                { "nav_dash", "⚡  仪表盘" }, { "nav_flash", "🚀  烧录与读取" }, { "nav_ser", "💻  串口监控" }, { "nav_off", "📦  离线烧录" }, { "nav_pins", "🔌  硬件管脚" }, { "nav_set", "⚙  设置与驱动" }, { "nav_guide", "📖  使用说明" },
                { "sec_off_st", "内置脱机存储状态（ESP32-C3 / S3 2.75 MB 专用分区）" },
                { "sec_off_up", "打包下载算法 + 固件并上传（支持 USB / Wi-Fi，免接目标板）" },
                { "btn_off_ref", "刷新状态" }, { "btn_off_run", "立即触发脱机烧录" }, { "btn_off_clr", "清空缓存" },
                { "btn_off_up", "打包并上传到设备 Flash" },
                { "off_hint", "自动使用「烧录与读取」页选定的芯片包、目标 MCU、固件和 SWD 频率。上传完成后即可拔掉电脑，C3 通电接目标板 SWD，短按 C3 板载 BOOT 键即可脱机一键烧录（长按 3 秒仍为配网）。" },
                { "sec_dev", "设备连接与工作模式" }, { "lbl_ip", "ESP32-C3 IP:" }, { "btn_conn", "连接" }, { "btn_reset", "硬件复位 (nRESET)" }, { "btn_web", "网页控制台" },
                { "lbl_mode", "工作模式:" }, { "mode_keil", "Keil 烧录模式 (elaphureLink)" }, { "mode_pyocd", "pyOCD 烧录 / GDB 调试 (:3333)" },
                { "sec_uart", "双路高速无线串口（最高 2.5 Mbps）" }, { "btn_apply", "应用" },
                { "sec_lan", "局域网 ESP32-C3 设备" }, { "btn_scan", "扫描局域网 (UDP 3241)" }, { "lan_hint", "点击扫描发现同一局域网内的 ESP32-C3 设备（双击连接）。" },
                { "lbl_pack", "Keil / CMSIS 芯片包:" }, { "btn_browse", "浏览..." }, { "lbl_mcu", "目标芯片 (MCU):" },
                { "tab_flash", "烧录固件 (.hex/.elf/.bin)" }, { "tab_read", "读取 Flash / 备份与克隆" },
                { "lbl_fw", "固件文件:" }, { "lbl_base", "起始地址 (.bin):" }, { "btn_flash", "开始烧录" },
                { "lbl_raddr", "起始地址:" }, { "lbl_rsize", "长度:" }, { "lbl_rfile", "导出文件:" }, { "btn_saveas", "另存为..." },
                { "btn_read", "读取 Flash" }, { "btn_conv", "转存 .bin / .hex" }, { "btn_clone", "烧录此备份到目标板" },
                { "btn_unlock", "解除读保护" },
                { "btn_lock", "开启读保护" },
                { "lock_confirm", "确定要为目标芯片开启读保护（RDP Level 1）吗？\n\n开启后将禁止 SWD 读写 Flash（日后可随时通过「解除读保护」全片擦除解锁，绝不会写入不可逆的 Level 2）。\n\n是否继续？" },
                { "chk_off_rdp", "离线烧录完成后自动开启读保护 (RDP Level 1)" },
                { "btn_erase", "全片擦除" },
                { "erase_confirm", "确定要执行全片擦除（Chip Erase）吗？\n\n警告：芯片所有 Flash Bank（包含 0x08000000 处的 Bootloader）都将被彻底清空！\n\n是否继续？" },
                { "unlock_confirm", "确定要解除 STM32H7 读保护（RDP Level 1 → Level 0）吗？\n\n警告：芯片硬件将执行全片擦除（Mass Erase）！\n0x08000000 处的 Bootloader 及内部 Flash 所有数据都将被清空。\n\n请确认已备好 Bootloader 固件后再继续。" },
                { "sec_pins", "ESP32-C3 / S3 硬件管脚动态重映射（支持 USB / Wi-Fi 多设备，NVS 掉电保存）" }, { "pin_hint", "选择要配置的 USB 或 Wi-Fi 设备后读取当前生效管脚。" },
                { "btn_reload", "读取管脚" }, { "btn_savepins", "保存并重启" },
                { "sec_gen", "常规与性能设置" }, { "lbl_lang", "界面语言:" },
                { "chk_auto", "随 Windows 开机自动在托盘静默运行" }, { "chk_vendor", "开启 FlashOS 无线高速烧录加速 (Keil 0x88 协议)" },
                { "sec_keil", "Keil MDK 集成（自动继承芯片包 & 一键安装修复驱动）" }, { "lbl_kdir", "Keil 根目录:" },
                { "btn_savek", "保存并扫描芯片包" }, { "btn_instdrv", "一键安装 / 更新修复版 Keil 驱动" },
                { "drv_hint", "内置零依赖静态编译修复版 elaphureLink.dll（彻底移除 Autodetect / 复位弹窗）。" }
            } },
            { "ru", new Dictionary<string, string> {
                { "nav_dash", "⚡  Панель" }, { "nav_flash", "🚀  Прошивка и чтение" }, { "nav_ser", "💻  Монитор UART" }, { "nav_off", "📦  Автоном. прошив." }, { "nav_pins", "🔌  Пины GPIO" }, { "nav_set", "⚙  Настройки" }, { "nav_guide", "📖  Справка" },
                { "sec_off_st", "Встроенное хранилище ESP32-C3 (2.75 МБ)" },
                { "sec_off_up", "Упаковать FlashOS + прошивку и загрузить в C3" },
                { "btn_off_ref", "Обновить" }, { "btn_off_run", "Запустить прошивку" }, { "btn_off_clr", "Очистить" },
                { "btn_off_up", "Упаковать и загрузить в C3" },
                { "off_hint", "Использует настройки из вкладки «Прошивка». После загрузки отключите ПК и коротко нажмите BOOT на C3 для автономной прошивки." },
                { "sec_dev", "Устройство и режим работы" }, { "lbl_ip", "IP ESP32-C3:" }, { "btn_conn", "Подключить" }, { "btn_reset", "Сброс nRESET" }, { "btn_web", "Веб-консоль" },
                { "lbl_mode", "Режим:" }, { "mode_keil", "Режим Keil (elaphureLink)" }, { "mode_pyocd", "Режим pyOCD (Flash / GDB :3333)" },
                { "sec_uart", "Два скоростных UART по Wi-Fi (до 2.5 Mbps)" }, { "btn_apply", "Применить" },
                { "sec_lan", "Устройства ESP32-C3 в сети" }, { "btn_scan", "Поиск (UDP 3241)" }, { "lan_hint", "Нажмите Поиск для обнаружения устройств в локальной сети." },
                { "lbl_pack", "Пакет Keil / CMSIS:" }, { "btn_browse", "Обзор..." }, { "lbl_mcu", "Целевой MCU:" },
                { "tab_flash", "Прошить (.hex/.elf/.bin)" }, { "tab_read", "Чтение Flash / Клон" },
                { "lbl_fw", "Файл прошивки:" }, { "lbl_base", "Адрес (.bin):" }, { "btn_flash", "Прошить" },
                { "lbl_raddr", "Адрес:" }, { "lbl_rsize", "Размер:" }, { "lbl_rfile", "Файл:" }, { "btn_saveas", "Сохранить..." },
                { "btn_read", "Считать Flash" }, { "btn_conv", "Конверт .bin/.hex" }, { "btn_clone", "Прошить дамп на плату" },
                { "btn_unlock", "Снять RDP" },
                { "btn_lock", "Вкл. RDP" },
                { "lock_confirm", "Включить защиту чтения RDP Level 1? (Обратимо через снятие RDP)" },
                { "chk_off_rdp", "Автовключение RDP Level 1 после автономной прошивки" },
                { "btn_erase", "Стереть чип" },
                { "erase_confirm", "Выполнить полное стирание Flash (Chip Erase)?\n\nВНИМАНИЕ: Все банки Flash, включая Bootloader, будут стёрты!\n\nПродолжить?" },
                { "unlock_confirm", "Снять защиту чтения STM32H7 (RDP Level 1 -> 0)?\n\nВНИМАНИЕ: Это вызовет полное стирание Flash (Mass Erase), включая Bootloader!\n\nПродолжить?" },
                { "sec_pins", "Настройка пинов GPIO ESP32-C3 (NVS)" }, { "pin_hint", "Нажмите Считать для загрузки пинов с ESP32-C3." },
                { "btn_reload", "Считать с C3" }, { "btn_savepins", "Сохранить и перезагрузить" },
                { "sec_gen", "Общие настройки" }, { "lbl_lang", "Язык интерфейса:" },
                { "chk_auto", "Запускать с Windows в трее" }, { "chk_vendor", "Ускорение FlashOS (0x88 для Keil)" },
                { "sec_keil", "Интеграция Keil MDK (пакеты и драйвер)" }, { "lbl_kdir", "Папка Keil:" },
                { "btn_savek", "Сохранить и сканировать" }, { "btn_instdrv", "Установить драйвер Keil" },
                { "drv_hint", "Включён исправленный elaphureLink.dll без всплывающих окон Todo." }
            } },
            { "ja", new Dictionary<string, string> {
                { "nav_dash", "⚡  ダッシュボード" }, { "nav_flash", "🚀  書込・読出" }, { "nav_ser", "💻  シリアルモニタ" }, { "nav_off", "📦  オフライン書込" }, { "nav_pins", "🔌  GPIO ピン" }, { "nav_set", "⚙  設定" }, { "nav_guide", "📖  使い方ガイド" },
                { "sec_off_st", "ESP32-C3 内蔵オフライン保存領域 (2.75 MB)" },
                { "sec_off_up", "FlashOS アルゴリズム + FW をパックして C3 へ転送" },
                { "btn_off_ref", "更新" }, { "btn_off_run", "オフライン書込実行" }, { "btn_off_clr", "消去" },
                { "btn_off_up", "パックして C3 へ転送" },
                { "off_hint", "「書込・読出」タブで選択中の Pack・MCU・FW・SWD 周波数を使用します。転送後は PC 不要で C3 の BOOT ボタン短押しで書込できます。" },
                { "sec_dev", "デバイス接続・動作モード" }, { "lbl_ip", "ESP32-C3 IP:" }, { "btn_conn", "接続" }, { "btn_reset", "ターゲットリセット" }, { "btn_web", "Web コンソール" },
                { "lbl_mode", "動作モード:" }, { "mode_keil", "Keil モード (elaphureLink)" }, { "mode_pyocd", "pyOCD モード (書込 / GDB :3333)" },
                { "sec_uart", "デュアル高速ワイヤレス UART (最大 2.5 Mbps)" }, { "btn_apply", "適用" },
                { "sec_lan", "LAN 内 ESP32-C3 デバイス" }, { "btn_scan", "LAN スキャン (UDP 3241)" }, { "lan_hint", "スキャンをクリックして同一 LAN 内のデバイスを検索します。" },
                { "lbl_pack", "Keil / CMSIS Pack:" }, { "btn_browse", "参照..." }, { "lbl_mcu", "ターゲット MCU:" },
                { "tab_flash", "ファームウェア書込 (.hex/.elf/.bin)" }, { "tab_read", "Flash 読出 / バックアップ・複製" },
                { "lbl_fw", "ファイル:" }, { "lbl_base", "開始アドレス (.bin):" }, { "btn_flash", "書込開始" },
                { "lbl_raddr", "開始アドレス:" }, { "lbl_rsize", "サイズ:" }, { "lbl_rfile", "保存先:" }, { "btn_saveas", "保存先..." },
                { "btn_read", "Flash 読出" }, { "btn_conv", ".bin / .hex 変換" }, { "btn_clone", "別ボードへ複製書込" },
                { "btn_unlock", "RDP 解除" },
                { "btn_lock", "RDP 有効化" },
                { "lock_confirm", "読出保護 (RDP Level 1) を有効にしますか？（解除可能）" },
                { "chk_off_rdp", "オフライン書込完了後に自動で RDP Level 1 を有効化" },
                { "btn_erase", "全消去" },
                { "erase_confirm", "チップ全体の消去 (Chip Erase) を実行しますか？\n\n警告：Bootloader を含む全 Flash 領域が消去されます。\n\n続行しますか？" },
                { "unlock_confirm", "STM32H7 の読出保護 (RDP Level 1 -> 0) を解除しますか？\n\n警告：チップ全体が消去 (Mass Erase) され、Bootloader も消去されます。\n\n続行しますか？" },
                { "sec_pins", "ESP32-C3 GPIO ピン再割当 (NVS 保存)" }, { "pin_hint", "再読込を押して現在のピン設定を取得します。" },
                { "btn_reload", "C3 から読込" }, { "btn_savepins", "保存して C3 再起動" },
                { "sec_gen", "一般・パフォーマンス設定" }, { "lbl_lang", "表示言語:" },
                { "chk_auto", "Windows 起動時にトレイで自動実行" }, { "chk_vendor", "FlashOS 高速モード (Keil 0x88)" },
                { "sec_keil", "Keil MDK 連携 (Pack 継承・ドライバ導入)" }, { "lbl_kdir", "Keil ルート:" },
                { "btn_savek", "保存して Pack 再読込" }, { "btn_instdrv", "修正版 Keil ドライバを導入" },
                { "drv_hint", "ポップアップ修正済み elaphureLink.dll を同梱しています。" }
            } },
            { "de", new Dictionary<string, string> {
                { "nav_dash", "⚡  Dashboard" }, { "nav_flash", "🚀  Flash & Lesen" }, { "nav_ser", "💻  Seriell-Monitor" }, { "nav_off", "📦  Offline-Flash" }, { "nav_pins", "🔌  GPIO-Pins" }, { "nav_set", "⚙  Einstellungen" }, { "nav_guide", "📖  Anleitung" },
                { "sec_off_st", "ESP32-C3 Offline-Speicher (2,75 MB Partition)" },
                { "sec_off_up", "FlashOS-Algorithmus + Firmware packen & hochladen" },
                { "btn_off_ref", "Aktualisieren" }, { "btn_off_run", "Offline-Flash starten" }, { "btn_off_clr", "Leeren" },
                { "btn_off_up", "Packen & auf C3 laden" },
                { "off_hint", "Nutzt Pack/MCU/Firmware/SWD aus 'Flash & Lesen'. Danach PC abziehen und BOOT-Taste am C3 kurz drücken zum Offline-Flashen." },
                { "sec_dev", "Gerät & Arbeitsmodus" }, { "lbl_ip", "ESP32-C3 IP:" }, { "btn_conn", "Verbinden" }, { "btn_reset", "Ziel zurücksetzen" }, { "btn_web", "Webkonsole" },
                { "lbl_mode", "Modus:" }, { "mode_keil", "Keil-Modus (elaphureLink)" }, { "mode_pyocd", "pyOCD-Modus (Flash / GDB :3333)" },
                { "sec_uart", "Dual High-Speed Wireless UART (bis 2,5 Mbps)" }, { "btn_apply", "Anwenden" },
                { "sec_lan", "LAN ESP32-C3 Geräte" }, { "btn_scan", "LAN scannen (UDP 3241)" }, { "lan_hint", "Scannen klicken, um ESP32-C3 Geräte im LAN zu finden." },
                { "lbl_pack", "Keil / CMSIS Pack:" }, { "btn_browse", "Durchsuchen..." }, { "lbl_mcu", "Ziel-MCU:" },
                { "tab_flash", "Firmware flashen (.hex/.elf/.bin)" }, { "tab_read", "Flash lesen / Klonen" },
                { "lbl_fw", "Firmware-Datei:" }, { "lbl_base", "Basisadresse (.bin):" }, { "btn_flash", "Flashen" },
                { "lbl_raddr", "Startadresse:" }, { "lbl_rsize", "Größe:" }, { "lbl_rfile", "Exportdatei:" }, { "btn_saveas", "Speichern..." },
                { "btn_read", "Flash lesen" }, { "btn_conv", ".bin / .hex Export" }, { "btn_clone", "Dump auf Ziel flashen" },
                { "btn_unlock", "RDP entsperren" },
                { "btn_lock", "RDP sperren" },
                { "lock_confirm", "Leseschutz (RDP Level 1) aktivieren? (Reversibel)" },
                { "chk_off_rdp", "RDP Level 1 nach Offline-Flash automatisch aktivieren" },
                { "btn_erase", "Chip löschen" },
                { "erase_confirm", "Vollständiges Chip Erase ausführen?\n\nWARNUNG: Alle Flash-Bänke inklusive Bootloader werden gelöscht!\n\nFortfahren?" },
                { "unlock_confirm", "STM32H7 Leseschutz (RDP Level 1 -> 0) aufheben?\n\nWARNUNG: Dies löst ein vollständiges Mass Erase inklusive Bootloader aus!\n\nFortfahren?" },
                { "sec_pins", "ESP32-C3 GPIO-Belegung (NVS)" }, { "pin_hint", "Neu laden klicken, um aktive Pins vom C3 zu lesen." },
                { "btn_reload", "Von C3 laden" }, { "btn_savepins", "Speichern & Neustart" },
                { "sec_gen", "Allgemein & Leistung" }, { "lbl_lang", "Sprache:" },
                { "chk_auto", "Mit Windows im Infobereich starten" }, { "chk_vendor", "FlashOS Schnellmodus (0x88 für Keil)" },
                { "sec_keil", "Keil MDK Integration (Packs & Treiber)" }, { "lbl_kdir", "Keil-Ordner:" },
                { "btn_savek", "Speichern & Scannen" }, { "btn_instdrv", "Keil-Treiber installieren" },
                { "drv_hint", "Enthält gepatchte elaphureLink.dll ohne Todo-Popups." }
            } },
            { "es", new Dictionary<string, string> {
                { "nav_dash", "⚡  Panel" }, { "nav_flash", "🚀  Flashear y Leer" }, { "nav_ser", "💻  Monitor Serie" }, { "nav_off", "📦  Flash Offline" }, { "nav_pins", "🔌  Pines GPIO" }, { "nav_set", "⚙  Ajustes" }, { "nav_guide", "📖  Guía de uso" },
                { "sec_off_st", "Almacenamiento Offline ESP32-C3 (2.75 MB)" },
                { "sec_off_up", "Empaquetar FlashOS + Firmware y subir al C3" },
                { "btn_off_ref", "Actualizar" }, { "btn_off_run", "Iniciar Flash Offline" }, { "btn_off_clr", "Limpiar" },
                { "btn_off_up", "Empaquetar y subir a C3" },
                { "off_hint", "Usa el Pack/MCU/Firmware/SWD de 'Flashear'. Tras subir, desconecte el PC y pulse brevemente BOOT en el C3 para grabar sin PC." },
                { "sec_dev", "Dispositivo y Modo" }, { "lbl_ip", "IP ESP32-C3:" }, { "btn_conn", "Conectar" }, { "btn_reset", "Reiniciar nRESET" }, { "btn_web", "Consola Web" },
                { "lbl_mode", "Modo:" }, { "mode_keil", "Modo Keil (elaphureLink)" }, { "mode_pyocd", "Modo pyOCD (Flash / GDB :3333)" },
                { "sec_uart", "UART inalámbrico dual (hasta 2.5 Mbps)" }, { "btn_apply", "Aplicar" },
                { "sec_lan", "Dispositivos ESP32-C3 en LAN" }, { "btn_scan", "Buscar LAN (UDP 3241)" }, { "lan_hint", "Pulse Buscar para encontrar dispositivos ESP32-C3 en su red." },
                { "lbl_pack", "Keil / CMSIS Pack:" }, { "btn_browse", "Examinar..." }, { "lbl_mcu", "MCU Objetivo:" },
                { "tab_flash", "Flashear Firmware (.hex/.elf/.bin)" }, { "tab_read", "Leer Flash / Clonar" },
                { "lbl_fw", "Archivo:" }, { "lbl_base", "Dir. Base (.bin):" }, { "btn_flash", "Flashear" },
                { "lbl_raddr", "Dir. Inicio:" }, { "lbl_rsize", "Tamaño:" }, { "lbl_rfile", "Archivo:" }, { "btn_saveas", "Guardar..." },
                { "btn_read", "Leer Flash" }, { "btn_conv", "Exportar .bin/.hex" }, { "btn_clone", "Flashear copia al destino" },
                { "btn_unlock", "Desbloq. RDP" },
                { "btn_lock", "Bloq. RDP" },
                { "lock_confirm", "¿Activar protección de lectura RDP Nivel 1? (Reversible)" },
                { "chk_off_rdp", "Activar RDP Nivel 1 automáticamente tras Flash Offline" },
                { "btn_erase", "Borrar chip" },
                { "erase_confirm", "¿Ejecutar borrado completo (Chip Erase)?\n\nADVERTENCIA: Se borrarán todos los bancos Flash incluido el Bootloader.\n\n¿Continuar?" },
                { "unlock_confirm", "¿Desbloquear protección RDP de STM32H7 (Nivel 1 -> 0)?\n\nADVERTENCIA: Esto borrará toda la memoria Flash (Mass Erase), incluido el Bootloader.\n\n¿Continuar?" },
                { "sec_pins", "Remapeo GPIO ESP32-C3 (NVS)" }, { "pin_hint", "Pulse Recargar para leer los pines actuales del C3." },
                { "btn_reload", "Leer del C3" }, { "btn_savepins", "Guardar y reiniciar" },
                { "sec_gen", "General y Rendimiento" }, { "lbl_lang", "Idioma:" },
                { "chk_auto", "Iniciar con Windows en la bandeja" }, { "chk_vendor", "Modo rápido FlashOS (0x88 para Keil)" },
                { "sec_keil", "Integración Keil MDK (Packs y Driver)" }, { "lbl_kdir", "Carpeta Keil:" },
                { "btn_savek", "Guardar y escanear" }, { "btn_instdrv", "Instalar controlador Keil" },
                { "drv_hint", "Incluye elaphureLink.dll parcheado sin ventanas Todo." }
            } }
        };

        private static string UT(string key)
        {
            Dictionary<string, string> tbl;
            if (!UiDict.TryGetValue(I18n.CurrentLang, out tbl)) tbl = UiDict["en"];
            string v;
            if (tbl.TryGetValue(key, out v)) return v;
            return UiDict["en"].TryGetValue(key, out v) ? v : key;
        }

        private TextBlock BindT(TextBlock tb, string key)
        {
            tb.Text = UT(key);
            _langUpdaters.Add(() => tb.Text = UT(key));
            return tb;
        }

        private Button BindB(Button btn, string key)
        {
            btn.Content = UT(key);
            _langUpdaters.Add(() => btn.Content = UT(key));
            return btn;
        }

        private CheckBox BindC(CheckBox chk, string key)
        {
            chk.Content = UT(key);
            _langUpdaters.Add(() => chk.Content = UT(key));
            return chk;
        }

        public void ApplyLanguage()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                foreach (var act in _langUpdaters) act();
                _suppressSettingEvents = true;
                string[] codes = { "en", "zh", "ru", "ja", "de", "es" };
                int li = Array.IndexOf(codes, I18n.CurrentLang);
                if (li >= 0) _cmbLang.SelectedIndex = li;
                _suppressSettingEvents = false;
            }));
        }

        private const string DarkThemeXaml = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                    xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
    <SolidColorBrush x:Key='BgDeep' Color='#0B1120'/>
    <SolidColorBrush x:Key='BgSidebar' Color='#0F172A'/>
    <SolidColorBrush x:Key='BgCard' Color='#162033'/>
    <SolidColorBrush x:Key='BgInput' Color='#0F172A'/>
    <SolidColorBrush x:Key='BorderSubtle' Color='#26334D'/>
    <SolidColorBrush x:Key='Accent' Color='#3B82F6'/>
    <SolidColorBrush x:Key='AccentHover' Color='#2563EB'/>
    <SolidColorBrush x:Key='TextPrimary' Color='#F8FAFC'/>
    <SolidColorBrush x:Key='TextMuted' Color='#94A3B8'/>

    <Style x:Key='CardStyle' TargetType='Border'>
        <Setter Property='Background' Value='{StaticResource BgCard}'/>
        <Setter Property='BorderBrush' Value='{StaticResource BorderSubtle}'/>
        <Setter Property='BorderThickness' Value='1'/>
        <Setter Property='CornerRadius' Value='10'/>
        <Setter Property='Padding' Value='14'/>
    </Style>

    <Style x:Key='PrimaryBtn' TargetType='Button'>
        <Setter Property='Background' Value='#3B82F6'/>
        <Setter Property='Foreground' Value='#FFFFFF'/>
        <Setter Property='BorderThickness' Value='0'/>
        <Setter Property='Padding' Value='14,7'/>
        <Setter Property='FontSize' Value='12.5'/>
        <Setter Property='FontWeight' Value='SemiBold'/>
        <Setter Property='Cursor' Value='Hand'/>
        <Setter Property='Template'>
            <Setter.Value>
                <ControlTemplate TargetType='Button'>
                    <Border x:Name='bd' Background='{TemplateBinding Background}' CornerRadius='6' Padding='{TemplateBinding Padding}'>
                        <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property='IsMouseOver' Value='True'>
                            <Setter TargetName='bd' Property='Background' Value='#2563EB'/>
                        </Trigger>
                        <Trigger Property='IsEnabled' Value='False'>
                            <Setter TargetName='bd' Property='Opacity' Value='0.45'/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key='SecondaryBtn' TargetType='Button'>
        <Setter Property='Background' Value='#1E293B'/>
        <Setter Property='Foreground' Value='#E2E8F0'/>
        <Setter Property='BorderBrush' Value='#334155'/>
        <Setter Property='BorderThickness' Value='1'/>
        <Setter Property='Padding' Value='12,6'/>
        <Setter Property='FontSize' Value='12'/>
        <Setter Property='Cursor' Value='Hand'/>
        <Setter Property='Template'>
            <Setter.Value>
                <ControlTemplate TargetType='Button'>
                    <Border x:Name='bd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='6' Padding='{TemplateBinding Padding}'>
                        <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property='IsMouseOver' Value='True'>
                            <Setter TargetName='bd' Property='Background' Value='#334155'/>
                        </Trigger>
                        <Trigger Property='IsEnabled' Value='False'>
                            <Setter TargetName='bd' Property='Opacity' Value='0.45'/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key='DangerBtn' TargetType='Button' BasedOn='{StaticResource PrimaryBtn}'>
        <Setter Property='Background' Value='#DC2626'/>
        <Setter Property='Template'>
            <Setter.Value>
                <ControlTemplate TargetType='Button'>
                    <Border x:Name='bd' Background='{TemplateBinding Background}' CornerRadius='6' Padding='{TemplateBinding Padding}'>
                        <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property='IsMouseOver' Value='True'>
                            <Setter TargetName='bd' Property='Background' Value='#B91C1C'/>
                        </Trigger>
                        <Trigger Property='IsEnabled' Value='False'>
                            <Setter TargetName='bd' Property='Opacity' Value='0.45'/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key='SuccessBtn' TargetType='Button' BasedOn='{StaticResource PrimaryBtn}'>
        <Setter Property='Background' Value='#059669'/>
        <Setter Property='Template'>
            <Setter.Value>
                <ControlTemplate TargetType='Button'>
                    <Border x:Name='bd' Background='{TemplateBinding Background}' CornerRadius='6' Padding='{TemplateBinding Padding}'>
                        <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property='IsMouseOver' Value='True'>
                            <Setter TargetName='bd' Property='Background' Value='#047857'/>
                        </Trigger>
                        <Trigger Property='IsEnabled' Value='False'>
                            <Setter TargetName='bd' Property='Opacity' Value='0.45'/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key='NavBtn' TargetType='Button'>
        <Setter Property='Background' Value='Transparent'/>
        <Setter Property='Foreground' Value='#94A3B8'/>
        <Setter Property='BorderThickness' Value='0'/>
        <Setter Property='Padding' Value='14,10'/>
        <Setter Property='FontSize' Value='13'/>
        <Setter Property='HorizontalContentAlignment' Value='Left'/>
        <Setter Property='Cursor' Value='Hand'/>
        <Setter Property='Template'>
            <Setter.Value>
                <ControlTemplate TargetType='Button'>
                    <Border x:Name='bd' Background='{TemplateBinding Background}' CornerRadius='8' Padding='{TemplateBinding Padding}' Margin='8,2'>
                        <ContentPresenter HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalAlignment='Center'/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property='IsMouseOver' Value='True'>
                            <Setter TargetName='bd' Property='Background' Value='#1E293B'/>
                            <Setter Property='Foreground' Value='#F8FAFC'/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key='DarkTextBox' TargetType='TextBox'>
        <Setter Property='Background' Value='#0F172A'/>
        <Setter Property='Foreground' Value='#F8FAFC'/>
        <Setter Property='CaretBrush' Value='#3B82F6'/>
        <Setter Property='BorderBrush' Value='#334155'/>
        <Setter Property='BorderThickness' Value='1'/>
        <Setter Property='Padding' Value='8,5'/>
        <Setter Property='FontSize' Value='12.5'/>
        <Setter Property='VerticalContentAlignment' Value='Center'/>
        <Setter Property='Template'>
            <Setter.Value>
                <ControlTemplate TargetType='TextBox'>
                    <Border x:Name='bd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='6'>
                        <ScrollViewer x:Name='PART_ContentHost' Margin='2,0'/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property='IsFocused' Value='True'>
                            <Setter TargetName='bd' Property='BorderBrush' Value='#3B82F6'/>
                        </Trigger>
                        <Trigger Property='IsEnabled' Value='False'>
                            <Setter TargetName='bd' Property='Opacity' Value='0.45'/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key='ModernProgress' TargetType='ProgressBar'>
        <Setter Property='Height' Value='10'/>
        <Setter Property='Background' Value='#0F172A'/>
        <Setter Property='Foreground' Value='#3B82F6'/>
        <Setter Property='Template'>
            <Setter.Value>
                <ControlTemplate TargetType='ProgressBar'>
                    <Grid>
                        <Border x:Name='PART_Track' Background='{TemplateBinding Background}' CornerRadius='5' BorderBrush='#26334D' BorderThickness='1'/>
                        <Border x:Name='PART_Indicator' HorizontalAlignment='Left' CornerRadius='5'>
                            <Border.Background>
                                <LinearGradientBrush StartPoint='0,0' EndPoint='1,0'>
                                    <GradientStop Color='#3B82F6' Offset='0'/>
                                    <GradientStop Color='#10B981' Offset='1'/>
                                </LinearGradientBrush>
                            </Border.Background>
                        </Border>
                    </Grid>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <Style x:Key='EraseProgress' TargetType='ProgressBar'>
        <Setter Property='Height' Value='10'/>
        <Setter Property='Background' Value='#0F172A'/>
        <Setter Property='Template'>
            <Setter.Value>
                <ControlTemplate TargetType='ProgressBar'>
                    <Grid>
                        <Border x:Name='PART_Track' Background='{TemplateBinding Background}' CornerRadius='5' BorderBrush='#26334D' BorderThickness='1'/>
                        <Border x:Name='PART_Indicator' HorizontalAlignment='Left' CornerRadius='5'>
                            <Border.Background>
                                <LinearGradientBrush StartPoint='0,0' EndPoint='1,0'>
                                    <GradientStop Color='#F59E0B' Offset='0'/>
                                    <GradientStop Color='#F97316' Offset='1'/>
                                </LinearGradientBrush>
                            </Border.Background>
                        </Border>
                    </Grid>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>
</ResourceDictionary>
";

        public MainWindow(TrayApp app)
        {
            _app = app;

            Title = "ESP32-C3 Wireless DAPLink";
            Width = 880;
            Height = 640;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            WindowStyle = WindowStyle.SingleBorderWindow;
            AllowsTransparency = false;
            Background = Hex("#0B1120");
            ResizeMode = ResizeMode.CanResize;
            MinWidth = 860;
            MinHeight = 560;
            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                CaptionHeight = 0,
                ResizeBorderThickness = new Thickness(6),
                GlassFrameThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0)
            });
            StateChanged += (s, e) =>
            {
                bool isMax = (WindowState == WindowState.Maximized);
                if (_btnMaxRestore != null)
                    _btnMaxRestore.Content = isMax ? "❐" : "□";
                if (_outerBorder != null)
                {
                    _outerBorder.Margin = isMax ? new Thickness(7) : new Thickness(0);
                    _outerBorder.BorderThickness = isMax ? new Thickness(0) : new Thickness(1);
                }
            };
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI");
            try
            {
                string icoPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "esp32.ico");
                if (File.Exists(icoPath))
                    Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri(icoPath, UriKind.Absolute));
            }
            catch { }

            var dict = (ResourceDictionary)XamlReader.Parse(DarkThemeXaml);
            Resources.MergedDictionaries.Add(dict);

            BuildLayout();
            Closing += (s, e) =>
            {
                if (!_app.IsExiting)
                {
                    e.Cancel = true;
                    Hide();
                }
                else
                {
                    foreach (var w in _popoutWindows.ToArray())
                    {
                        try { w.Close(); } catch { }
                    }
                    foreach (var ss in _allSerialSessions)
                    {
                        try { ss.Disconnect(); } catch { }
                    }
                }
            };
            Loaded += (s, e) =>
            {
                SyncFromAppState();
                PopulatePacksAsync();
                Task.Run(() =>
                {
                    string info;
                    bool ok = _app.ProbeDeviceOnline(_app.DeviceIp, out info);
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (ok)
                        {
                            string modeTag = (_app.WorkMode == "pyocd") ? "Online (pyOCD :3333)" : "Connected (Keil)";
                            UpdateHeaderStatus(true, modeTag, _app.DeviceIp);
                            _lblConnFeedback.Foreground = Hex("#34D399");
                            _lblConnFeedback.Text = "✓ Online: " + _app.DeviceIp + "  |  " + info;
                        }
                        else
                        {
                            UpdateHeaderStatus(false, "Offline", _app.DeviceIp);
                            _lblConnFeedback.Foreground = Hex("#F87171");
                            _lblConnFeedback.Text = "✕ Offline: " + _app.DeviceIp;
                        }
                    }));
                });
            };
        }

        private static SolidColorBrush Hex(string hex)
        {
            return (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
        }

        private void BuildLayout()
        {
            var outer = new Border
            {
                Background = Hex("#0B1120"),
                BorderBrush = Hex("#26334D"),
                BorderThickness = new Thickness(1)
            };
            _outerBorder = outer;

            var rootGrid = new Grid();
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(46) });
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // --- Custom Title Bar ---
            var titleBar = new Border
            {
                Background = Hex("#0F172A"),
                BorderBrush = Hex("#1E293B"),
                BorderThickness = new Thickness(0, 0, 0, 1)
            };
            titleBar.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ClickCount == 2)
                {
                    WindowState = (WindowState == WindowState.Maximized) ? WindowState.Normal : WindowState.Maximized;
                }
                else if (e.LeftButton == MouseButtonState.Pressed)
                {
                    if (WindowState == WindowState.Maximized)
                    {
                        WindowState = WindowState.Normal;
                    }
                    DragMove();
                }
            };

            var titleGrid = new Grid();
            titleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            titleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            var lblTitle = new TextBlock { Text = "ESP32-C3 / S3 Wireless DAPLink", Foreground = Hex("#F8FAFC"), FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };

            _statusBadge = new Border
            {
                Background = Hex("#7F1D1D"),
                BorderBrush = Hex("#EF4444"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(10, 3, 10, 3),
                Margin = new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            var badgeStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _statusDot = new Ellipse { Width = 8, Height = 8, Fill = Hex("#FCA5A5"), Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
            _lblHeaderStatus = new TextBlock { Text = "Connecting...", Foreground = Hex("#FCA5A5"), FontSize = 11.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            _lblHeaderIp = new TextBlock { Text = "", Foreground = Hex("#E2E8F0"), FontSize = 11.5, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            badgeStack.Children.Add(_statusDot);
            badgeStack.Children.Add(_lblHeaderStatus);
            badgeStack.Children.Add(_lblHeaderIp);
            _statusBadge.Child = badgeStack;

            _usbBadge = new Border
            {
                Background = Hex("#1E1B4B"),
                BorderBrush = Hex("#818CF8"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(10, 3, 10, 3),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                ToolTip = "Click to switch to USB S3 transport and open Flash & Read",
                Visibility = Visibility.Collapsed
            };
            _usbBadge.MouseLeftButtonUp += (s, e) =>
            {
                if (_app.UsbDevices.Count > 0)
                    _app.SetActiveTransport("usb", _app.UsbDevices[0].Serial);
                else
                    _app.SetActiveTransport("usb", "");
                ShowPage(1);
            };
            _lblUsbStatus = new TextBlock { Text = "🔌 USB S3", Foreground = Hex("#C7D2FE"), FontSize = 11.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            _usbBadge.Child = _lblUsbStatus;

            titleLeft.Children.Add(lblTitle);
            titleLeft.Children.Add(_statusBadge);
            titleLeft.Children.Add(_usbBadge);
            titleGrid.Children.Add(titleLeft);

            var titleBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            var btnMin = MakeChromeBtn("—", "#94A3B8", "#1E293B", () => WindowState = WindowState.Minimized);
            _btnMaxRestore = MakeChromeBtn("□", "#94A3B8", "#1E293B", () =>
            {
                WindowState = (WindowState == WindowState.Maximized) ? WindowState.Normal : WindowState.Maximized;
            });
            var btnClose = MakeChromeBtn("✕", "#94A3B8", "#DC2626", () => Hide());
            titleBtns.Children.Add(btnMin);
            titleBtns.Children.Add(_btnMaxRestore);
            titleBtns.Children.Add(btnClose);
            Grid.SetColumn(titleBtns, 1);
            titleGrid.Children.Add(titleBtns);
            titleBar.Child = titleGrid;
            rootGrid.Children.Add(titleBar);

            // --- Body: Left Sidebar + Right Content ---
            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(185) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(body, 1);

            var sidebar = new Border
            {
                Background = Hex("#0F172A"),
                CornerRadius = new CornerRadius(0, 0, 0, 12),
                BorderBrush = Hex("#1E293B"),
                BorderThickness = new Thickness(0, 0, 1, 0),
                Padding = new Thickness(0, 12, 0, 12)
            };
            var sideStack = new StackPanel();
            _navDashboard = BindB(MakeNavBtn("", () => ShowPage(0)), "nav_dash");
            _navFlash = BindB(MakeNavBtn("", () => ShowPage(1)), "nav_flash");
            _navSerial = BindB(MakeNavBtn("", () => { ShowPage(6); RefreshAllSerialEndpoints(); }), "nav_ser");
            _navOffline = BindB(MakeNavBtn("", () => { ShowPage(4); RefreshOfflineDeviceList(true); RefreshOfflineInfoAsync(); }), "nav_off");
            _navPins = BindB(MakeNavBtn("", () => { ShowPage(2); RefreshPinDeviceList(true); LoadPinsFromDeviceAsync(); }), "nav_pins");
            _navSettings = BindB(MakeNavBtn("", () => ShowPage(3)), "nav_set");
            _navGuide = BindB(MakeNavBtn("", () => ShowPage(5)), "nav_guide");
            sideStack.Children.Add(_navDashboard);
            sideStack.Children.Add(_navFlash);
            sideStack.Children.Add(_navSerial);
            sideStack.Children.Add(_navOffline);
            sideStack.Children.Add(_navPins);
            sideStack.Children.Add(_navSettings);
            sideStack.Children.Add(_navGuide);
            sidebar.Child = sideStack;
            body.Children.Add(sidebar);

            var contentHost = new Grid { Margin = new Thickness(16) };
            Grid.SetColumn(contentHost, 1);

            _pageDashboard = BuildDashboardPage();
            _pageFlash = BuildFlashPage();
            _pageSerial = BuildSerialPage();
            _pageOffline = BuildOfflinePage();
            _pagePins = BuildPinsPage();
            _pageSettings = BuildSettingsPage();
            _pageGuide = BuildGuidePage();

            contentHost.Children.Add(_pageDashboard);
            contentHost.Children.Add(_pageFlash);
            contentHost.Children.Add(_pageSerial);
            contentHost.Children.Add(_pageOffline);
            contentHost.Children.Add(_pagePins);
            contentHost.Children.Add(_pageSettings);
            contentHost.Children.Add(_pageGuide);
            body.Children.Add(contentHost);

            rootGrid.Children.Add(body);
            outer.Child = rootGrid;
            Content = outer;

            ShowPage(0);
        }

        private Button MakeChromeBtn(string text, string fg, string hoverBg, Action onClick)
        {
            var btn = new Button
            {
                Content = text,
                Width = 34,
                Height = 28,
                Background = Brushes.Transparent,
                Foreground = Hex(fg),
                BorderThickness = new Thickness(0),
                FontSize = 12,
                Cursor = Cursors.Hand,
                Margin = new Thickness(2, 0, 0, 0)
            };
            btn.Click += (s, e) => onClick();
            btn.MouseEnter += (s, e) => { btn.Background = Hex(hoverBg); btn.Foreground = Brushes.White; };
            btn.MouseLeave += (s, e) => { btn.Background = Brushes.Transparent; btn.Foreground = Hex(fg); };
            return btn;
        }

        private Button MakeNavBtn(string text, Action onClick)
        {
            var btn = new Button { Content = text, Style = (Style)Resources["NavBtn"] };
            btn.Click += (s, e) => onClick();
            return btn;
        }

        public void ShowPage(int idx)
        {
            _pageDashboard.Visibility = (idx == 0) ? Visibility.Visible : Visibility.Collapsed;
            _pageFlash.Visibility = (idx == 1) ? Visibility.Visible : Visibility.Collapsed;
            _pagePins.Visibility = (idx == 2) ? Visibility.Visible : Visibility.Collapsed;
            _pageSettings.Visibility = (idx == 3) ? Visibility.Visible : Visibility.Collapsed;
            _pageOffline.Visibility = (idx == 4) ? Visibility.Visible : Visibility.Collapsed;
            _pageGuide.Visibility = (idx == 5) ? Visibility.Visible : Visibility.Collapsed;
            _pageSerial.Visibility = (idx == 6) ? Visibility.Visible : Visibility.Collapsed;

            Button[] navs = { _navDashboard, _navFlash, _navPins, _navSettings, _navOffline, _navGuide, _navSerial };
            for (int i = 0; i < navs.Length; i++)
            {
                navs[i].Background = (i == idx) ? Hex("#1D4ED8") : Brushes.Transparent;
                navs[i].Foreground = (i == idx) ? Hex("#FFFFFF") : Hex("#94A3B8");
            }
        }

        // ==================== PAGE 0: DASHBOARD ====================
        private Grid BuildDashboardPage()
        {
            var g = new Grid();
            var stack = new StackPanel();

            // Unified Card 1: Active Devices (USB + Wi-Fi) + Controls + Work Mode
            var cardConn = new Border { Style = (Style)Resources["CardStyle"], Margin = new Thickness(0, 0, 0, 12) };
            var connStack = new StackPanel();

            var hdrDock = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            _lblActiveSummary = new TextBlock
            {
                Text = "已连接 0 台  |  🔌 USB: 0   📶 Wi-Fi: 0",
                Foreground = Hex("#94A3B8"),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(_lblActiveSummary, Dock.Right);
            hdrDock.Children.Add(_lblActiveSummary);
            hdrDock.Children.Add(BindT(MakeSectionTitle(""), "sec_dev"));
            connStack.Children.Add(hdrDock);

            // Live connected devices cards (USB + Wi-Fi)
            _activeConnList = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            connStack.Children.Add(_activeConnList);

            // Unified Device Selector + Delete + nRESET (works for BOTH USB & Wi-Fi!) + Web Console
            var devRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            devRow.Children.Add(new TextBlock { Text = "Device:", Foreground = Hex("#94A3B8"), VerticalAlignment = VerticalAlignment.Center, Width = 68 });
            _cmbDevices = new ComboBox { Width = 250 };
            _cmbDevices.SelectionChanged += (s, e) =>
            {
                if (_suppressDevEvents) return;
                int idx = _cmbDevices.SelectedIndex;
                if (idx >= 0 && idx < _dashDeviceTargets.Count)
                {
                    var t = _dashDeviceTargets[idx];
                    if (t.Item1)
                    {
                        _app.SetActiveTransport("usb", t.Item2);
                        UpdateWifiEditRowVisibility();
                    }
                    else
                    {
                        _app.SetActiveTransport("wifi", "");
                        var d = _app.Devices.Find(x => string.Equals(x.Ip, t.Item2, StringComparison.OrdinalIgnoreCase));
                        if (d != null)
                        {
                            _txtDashName.Text = d.Name;
                            _txtDashIp.Text = d.Ip;
                            ConnectAndProbeDevice(d.Name, d.Ip);
                        }
                        UpdateWifiEditRowVisibility();
                    }
                }
            };
            var btnDelDev = new Button { Content = "✕", Style = (Style)Resources["SecondaryBtn"], Margin = new Thickness(6, 0, 0, 0), ToolTip = "Delete selected saved Wi-Fi device" };
            btnDelDev.Click += (s, e) => { if (_app.ActiveTransport == "wifi") _app.RemoveDevice(_txtDashIp.Text.Trim()); };
            var btnReset = BindB(new Button { Style = (Style)Resources["DangerBtn"], Margin = new Thickness(8, 0, 0, 0) }, "btn_reset");
            btnReset.Click += (s, e) => _app.ResetTarget();
            _btnWebConsole = BindB(new Button { Style = (Style)Resources["SecondaryBtn"], Margin = new Thickness(8, 0, 0, 0) }, "btn_web");
            _btnWebConsole.Click += (s, e) =>
            {
                if (_app.ActiveTransport == "usb" && _app.UsbDevices.Count > 0)
                    ShowUsbWifiConfigDialog(_app.ActiveUsbSerial);
                else
                    _app.OpenWebConsole();
            };
            devRow.Children.Add(_cmbDevices);
            devRow.Children.Add(btnDelDev);
            devRow.Children.Add(btnReset);
            devRow.Children.Add(_btnWebConsole);
            connStack.Children.Add(devRow);

            // Row 2: Wi-Fi Alias + IP + Connect (shown when Wi-Fi selected or adding a Wi-Fi IP)
            _wifiEditRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            _wifiEditRow.Children.Add(new TextBlock { Text = "Wi-Fi IP:", Foreground = Hex("#94A3B8"), VerticalAlignment = VerticalAlignment.Center, Width = 68 });
            _txtDashName = new TextBox { Style = (Style)Resources["DarkTextBox"], Width = 135, ToolTip = "Friendly name (e.g. H743-Board)" };
            _txtDashIp = new TextBox { Style = (Style)Resources["DarkTextBox"], Width = 145, Margin = new Thickness(6, 0, 0, 0) };
            var btnSaveIp = BindB(new Button { Style = (Style)Resources["PrimaryBtn"], Margin = new Thickness(8, 0, 0, 0) }, "btn_conn");
            btnSaveIp.Click += (s, e) =>
            {
                string ip = _txtDashIp.Text.Trim();
                if (!string.IsNullOrWhiteSpace(ip))
                {
                    string alias = _txtDashName.Text.Trim();
                    _app.AddOrUpdateDevice(alias, ip, "");
                    _app.SetActiveTransport("wifi", "");
                    ConnectAndProbeDevice(alias, ip);
                }
            };
            _wifiEditRow.Children.Add(_txtDashName);
            _wifiEditRow.Children.Add(_txtDashIp);
            _wifiEditRow.Children.Add(btnSaveIp);
            connStack.Children.Add(_wifiEditRow);

            _lblConnFeedback = new TextBlock
            {
                Text = "",
                Foreground = Hex("#94A3B8"),
                FontSize = 11.5,
                Margin = new Thickness(68, 0, 0, 8)
            };
            connStack.Children.Add(_lblConnFeedback);

            var modeRow = new StackPanel { Orientation = Orientation.Horizontal };
            modeRow.Children.Add(BindT(new TextBlock { Foreground = Hex("#94A3B8"), VerticalAlignment = VerticalAlignment.Center, Width = 68 }, "lbl_mode"));
            _btnModeKeil = BindB(new Button { Style = (Style)Resources["SecondaryBtn"], Width = 185 }, "mode_keil");
            _btnModeKeil.Click += (s, e) => { _app.SwitchWorkMode("keil", true); UpdateModeButtons(); };
            _btnModePyocd = BindB(new Button { Style = (Style)Resources["SecondaryBtn"], Width = 205, Margin = new Thickness(8, 0, 0, 0) }, "mode_pyocd");
            _btnModePyocd.Click += (s, e) => { _app.SwitchWorkMode("pyocd", true); UpdateModeButtons(); };
            _btnToggleGdb = new Button { Content = "GDB :3333 [OFF]", Style = (Style)Resources["SecondaryBtn"], Width = 132, Margin = new Thickness(8, 0, 0, 0), ToolTip = "Manually start/stop background pyOCD GDB server (:3333) for VS Code debugging" };
            _btnToggleGdb.Click += (s, e) => { _app.SetGdbServerEnabled(!_app.GdbServerEnabled); UpdateModeButtons(); };
            modeRow.Children.Add(_btnModeKeil);
            modeRow.Children.Add(_btnModePyocd);
            modeRow.Children.Add(_btnToggleGdb);
            connStack.Children.Add(modeRow);
            cardConn.Child = connStack;
            stack.Children.Add(cardConn);

            // Card 2: Multi-Channel UART Baudrate (2-CH on C3, 3-CH on S3)
            var cardUart = new Border { Style = (Style)Resources["CardStyle"], Margin = new Thickness(0, 0, 0, 12) };
            var uartStack = new StackPanel();
            _lblUartTitle = BindT(MakeSectionTitle(""), "sec_uart");
            uartStack.Children.Add(_lblUartTitle);
            int[] bauds = { 9600, 19200, 38400, 57600, 115200, 230400, 460800, 500000, 921600, 1000000, 1500000, 2000000, 2500000 };

            var u1Row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 6) };
            u1Row.Children.Add(new TextBlock { Text = "UART 1 (TCP :8080)", Foreground = Hex("#E2E8F0"), VerticalAlignment = VerticalAlignment.Center, Width = 155 });
            _cmbBaud1 = new ComboBox { Width = 135, IsEditable = true };
            foreach (int b in bauds) _cmbBaud1.Items.Add(b.ToString());
            _cmbBaud1.Text = "921600";
            var btnB1 = BindB(new Button { Style = (Style)Resources["PrimaryBtn"], Margin = new Thickness(10, 0, 0, 0) }, "btn_apply");
            btnB1.Click += (s, e) => { int v; if (int.TryParse(_cmbBaud1.Text.Trim(), out v)) _app.SetBaudrate(1, v); };
            u1Row.Children.Add(_cmbBaud1);
            u1Row.Children.Add(btnB1);
            uartStack.Children.Add(u1Row);

            var u2Row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            u2Row.Children.Add(new TextBlock { Text = "UART 2 (TCP :8081)", Foreground = Hex("#E2E8F0"), VerticalAlignment = VerticalAlignment.Center, Width = 155 });
            _cmbBaud2 = new ComboBox { Width = 135, IsEditable = true };
            foreach (int b in bauds) _cmbBaud2.Items.Add(b.ToString());
            _cmbBaud2.Text = "921600";
            var btnB2 = BindB(new Button { Style = (Style)Resources["PrimaryBtn"], Margin = new Thickness(10, 0, 0, 0) }, "btn_apply");
            btnB2.Click += (s, e) => { int v; if (int.TryParse(_cmbBaud2.Text.Trim(), out v)) _app.SetBaudrate(2, v); };
            u2Row.Children.Add(_cmbBaud2);
            u2Row.Children.Add(btnB2);
            uartStack.Children.Add(u2Row);

            _u3Row = new StackPanel { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
            _u3Row.Children.Add(new TextBlock { Text = "UART 3 (TCP :8082)", Foreground = Hex("#38BDF8"), VerticalAlignment = VerticalAlignment.Center, Width = 155 });
            _cmbBaud3 = new ComboBox { Width = 135, IsEditable = true };
            foreach (int b in bauds) _cmbBaud3.Items.Add(b.ToString());
            _cmbBaud3.Text = "921600";
            var btnB3 = BindB(new Button { Style = (Style)Resources["PrimaryBtn"], Margin = new Thickness(10, 0, 0, 0) }, "btn_apply");
            btnB3.Click += (s, e) => { int v; if (int.TryParse(_cmbBaud3.Text.Trim(), out v)) _app.SetBaudrate(3, v); };
            _u3Row.Children.Add(_cmbBaud3);
            _u3Row.Children.Add(btnB3);
            uartStack.Children.Add(_u3Row);

            _lblUsbComHint = new TextBlock
            {
                Text = "",
                Foreground = Hex("#A5B4FC"),
                FontSize = 11.5,
                Margin = new Thickness(0, 8, 0, 0),
                Visibility = Visibility.Collapsed
            };
            uartStack.Children.Add(_lblUsbComHint);

            cardUart.Child = uartStack;
            stack.Children.Add(cardUart);

            // Card 3: LAN Device Discovery
            var cardLan = new Border { Style = (Style)Resources["CardStyle"] };
            var lanStack = new StackPanel();
            var lanHdr = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var btnScan = BindB(new Button { Style = (Style)Resources["SecondaryBtn"] }, "btn_scan");
            DockPanel.SetDock(btnScan, Dock.Right);
            lanHdr.Children.Add(btnScan);
            lanHdr.Children.Add(BindT(MakeSectionTitle(""), "sec_lan"));
            lanStack.Children.Add(lanHdr);

            _lblScanStatus = BindT(new TextBlock { Foreground = Hex("#94A3B8"), FontSize = 11.5, Margin = new Thickness(0, 0, 0, 6) }, "lan_hint");
            lanStack.Children.Add(_lblScanStatus);

            _lstLanDevices = new ListBox
            {
                Height = 76,
                Background = Hex("#0F172A"),
                Foreground = Hex("#E2E8F0"),
                BorderBrush = Hex("#334155"),
                BorderThickness = new Thickness(1),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12
            };
            _lstLanDevices.MouseDoubleClick += (s, e) =>
            {
                int idx = _lstLanDevices.SelectedIndex;
                if (idx >= 0 && idx < _scannedDevices.Count)
                {
                    var d = _scannedDevices[idx];
                    bool isS3 = (d.Length >= 4 && string.Equals(d[3], "esp32s3", StringComparison.OrdinalIgnoreCase));
                    string alias = (isS3 ? "S3-" : "C3-") + d[1];
                    _app.AddOrUpdateDevice(alias, d[0], d[1]);
                    _lblScanStatus.Text = string.Format("Connecting to {0} ({1})...", alias, d[0]);
                    ConnectAndProbeDevice(alias, d[0]);
                }
            };
            btnScan.Click += (s, e) =>
            {
                btnScan.IsEnabled = false;
                _lblScanStatus.Text = "Broadcasting UDP discovery (1s)...";
                _lstLanDevices.Items.Clear();
                _scannedDevices.Clear();
                Task.Run(() =>
                {
                    var found = _app.DiscoverLanDevices();
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (found.Count == 0)
                            _lblScanStatus.Text = "No devices found on LAN.";
                        else
                        {
                            _lblScanStatus.Text = string.Format("Found {0} device(s). Double-click to add & switch:", found.Count);
                            foreach (var d in found)
                            {
                                _scannedDevices.Add(d);
                                string chipTag = (d.Length >= 4 && string.Equals(d[3], "esp32s3", StringComparison.OrdinalIgnoreCase)) ? "ESP32-S3" : "ESP32-C3";
                                _lstLanDevices.Items.Add(string.Format("[{0}] {1,-15} | ID: {2} | Wi-Fi: {3}", chipTag, d[0], d[1], d[2]));
                            }
                        }
                        btnScan.IsEnabled = true;
                    }));
                });
            };
            lanStack.Children.Add(_lstLanDevices);
            cardLan.Child = lanStack;
            stack.Children.Add(cardLan);

            var svDash = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack };
            g.Children.Add(svDash);
            return g;
        }

        // ==================== PAGE 1: FLASH & READ ====================
        private Grid BuildFlashPage()
        {
            var g = new Grid();
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Top card: Pack + Target
            var cardMcu = new Border { Style = (Style)Resources["CardStyle"], Margin = new Thickness(0, 0, 0, 10) };
            var mcuStack = new StackPanel();
            var r1 = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            r1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            r1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            r1.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            r1.Children.Add(BindT(new TextBlock { Foreground = Hex("#94A3B8"), VerticalAlignment = VerticalAlignment.Center }, "lbl_pack"));
            _cmbPack = new ComboBox { IsEditable = true, Margin = new Thickness(0, 0, 8, 0) };
            Grid.SetColumn(_cmbPack, 1);
            var btnBrowsePack = BindB(new Button { Style = (Style)Resources["SecondaryBtn"] }, "btn_browse");
            Grid.SetColumn(btnBrowsePack, 2);
            r1.Children.Add(_cmbPack);
            r1.Children.Add(btnBrowsePack);
            mcuStack.Children.Add(r1);

            var r2 = new Grid();
            r2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            r2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(175) });
            r2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            r2.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            r2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
            r2.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            r2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
            r2.Children.Add(BindT(new TextBlock { Foreground = Hex("#94A3B8"), VerticalAlignment = VerticalAlignment.Center }, "lbl_mcu"));
            _cmbTarget = new ComboBox { IsEditable = true };
            Grid.SetColumn(_cmbTarget, 1);
            _lblPackInfo = new TextBlock { Foreground = Hex("#60A5FA"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 6, 0), FontSize = 11.5 };
            Grid.SetColumn(_lblPackInfo, 2);
            var lblLink = new TextBlock { Text = "Link:", Foreground = Hex("#94A3B8"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
            Grid.SetColumn(lblLink, 3);
            _cmbTransport = new ComboBox { Margin = new Thickness(0, 0, 8, 0) };
            _cmbTransport.Items.Add("Wi-Fi");
            _cmbTransport.Items.Add("USB S3");
            _cmbTransport.SelectedIndex = 0;
            _cmbTransport.SelectionChanged += (s, e) =>
            {
                if (_suppressFlashEvents) return;
                _app.SetActiveTransport(_cmbTransport.SelectedIndex == 1 ? "usb" : "wifi", _app.ActiveUsbSerial);
            };
            Grid.SetColumn(_cmbTransport, 4);
            var lblSwdClk = new TextBlock { Text = "SWD:", Foreground = Hex("#94A3B8"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
            Grid.SetColumn(lblSwdClk, 5);
            _cmbSwdFreq = new ComboBox();
            foreach (int f in _swdFreqVals) _cmbSwdFreq.Items.Add((f / 1000000) + " MHz");
            _cmbSwdFreq.SelectedIndex = 2; // 10 MHz default
            _cmbSwdFreq.SelectionChanged += (s, e) => SaveFlashUiState();
            Grid.SetColumn(_cmbSwdFreq, 6);
            r2.Children.Add(_cmbTarget);
            r2.Children.Add(_lblPackInfo);
            r2.Children.Add(lblLink);
            r2.Children.Add(_cmbTransport);
            r2.Children.Add(lblSwdClk);
            r2.Children.Add(_cmbSwdFreq);
            mcuStack.Children.Add(r2);
            cardMcu.Child = mcuStack;
            g.Children.Add(cardMcu);

            // Middle: Segmented Flash / Read & Clone + Chip Erase + Unlock RDP
            var midStack = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            Grid.SetRow(midStack, 1);
            var tabGrid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            tabGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tabGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var tabBar = new StackPanel { Orientation = Orientation.Horizontal };
            _btnTabFlash = BindB(new Button { Style = (Style)Resources["PrimaryBtn"] }, "tab_flash");
            _btnTabRead = BindB(new Button { Style = (Style)Resources["SecondaryBtn"], Margin = new Thickness(8, 0, 0, 0) }, "tab_read");
            _btnTabFlash.Click += (s, e) => SwitchFlashTab(false);
            _btnTabRead.Click += (s, e) => SwitchFlashTab(true);
            tabBar.Children.Add(_btnTabFlash);
            tabBar.Children.Add(_btnTabRead);
            var rightActions = new StackPanel { Orientation = Orientation.Horizontal };
            _btnChipErase = BindB(new Button { Style = (Style)Resources["DangerBtn"], Padding = new Thickness(10, 6, 10, 6) }, "btn_erase");
            _btnChipErase.Click += (s, e) => ExecuteChipErase();
            _btnLockRdp = BindB(new Button { Style = (Style)Resources["SecondaryBtn"], Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(10, 6, 10, 6) }, "btn_lock");
            _btnLockRdp.Click += (s, e) => ExecuteLockRdp();
            _btnUnlockRdp = BindB(new Button { Style = (Style)Resources["DangerBtn"], Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(10, 6, 10, 6) }, "btn_unlock");
            _btnUnlockRdp.Click += (s, e) => ExecuteUnlockRdp();
            rightActions.Children.Add(_btnChipErase);
            rightActions.Children.Add(_btnLockRdp);
            rightActions.Children.Add(_btnUnlockRdp);
            Grid.SetColumn(rightActions, 1);
            tabGrid.Children.Add(tabBar);
            tabGrid.Children.Add(rightActions);
            midStack.Children.Add(tabGrid);

            // Panel A: Flash
            _panelFlash = new Border { Style = (Style)Resources["CardStyle"] };
            var fStack = new StackPanel();
            var fRow1 = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            fRow1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            fRow1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            fRow1.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            fRow1.Children.Add(BindT(new TextBlock { Foreground = Hex("#94A3B8"), VerticalAlignment = VerticalAlignment.Center }, "lbl_fw"));
            _txtFwFile = new TextBox { Style = (Style)Resources["DarkTextBox"], Margin = new Thickness(0, 0, 8, 0) };
            Grid.SetColumn(_txtFwFile, 1);
            var btnBrowseFw = BindB(new Button { Style = (Style)Resources["SecondaryBtn"] }, "btn_browse");
            Grid.SetColumn(btnBrowseFw, 2);
            fRow1.Children.Add(_txtFwFile);
            fRow1.Children.Add(btnBrowseFw);
            fStack.Children.Add(fRow1);

            var fRow2 = new Grid();
            fRow2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            fRow2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) });
            fRow2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            fRow2.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            fRow2.Children.Add(BindT(new TextBlock { Foreground = Hex("#94A3B8"), VerticalAlignment = VerticalAlignment.Center }, "lbl_base"));
            _txtBaseAddr = new TextBox { Style = (Style)Resources["DarkTextBox"] };
            Grid.SetColumn(_txtBaseAddr, 1);
            _lblBaseHint = new TextBlock { Foreground = Hex("#94A3B8"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), FontSize = 11.5 };
            Grid.SetColumn(_lblBaseHint, 2);
            _btnDoFlash = BindB(new Button { Style = (Style)Resources["SuccessBtn"], Width = 120 }, "btn_flash");
            Grid.SetColumn(_btnDoFlash, 3);
            fRow2.Children.Add(_txtBaseAddr);
            fRow2.Children.Add(_lblBaseHint);
            fRow2.Children.Add(_btnDoFlash);
            fStack.Children.Add(fRow2);
            _panelFlash.Child = fStack;
            midStack.Children.Add(_panelFlash);

            // Panel B: Read Flash & Clone
            _panelRead = new Border { Style = (Style)Resources["CardStyle"], Visibility = Visibility.Collapsed };
            var rdStack = new StackPanel();
            var rdRow1 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            rdRow1.Children.Add(BindT(new TextBlock { Foreground = Hex("#94A3B8"), VerticalAlignment = VerticalAlignment.Center, Width = 80 }, "lbl_raddr"));
            _txtReadAddr = new TextBox { Style = (Style)Resources["DarkTextBox"], Width = 130 };
            rdRow1.Children.Add(_txtReadAddr);
            rdRow1.Children.Add(BindT(new TextBlock { Foreground = Hex("#94A3B8"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 8, 0) }, "lbl_rsize"));
            _cmbReadSize = new ComboBox { Width = 185, IsEditable = true };
            string[] sizes = { "0x10000 (64 KB)", "0x20000 (128 KB)", "0x40000 (256 KB)", "0x80000 (512 KB)", "0x100000 (1 MB)", "0x200000 (2 MB)" };
            foreach (string sz in sizes) _cmbReadSize.Items.Add(sz);
            rdRow1.Children.Add(_cmbReadSize);
            rdStack.Children.Add(rdRow1);

            var rdRow2 = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            rdRow2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
            rdRow2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rdRow2.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rdRow2.Children.Add(BindT(new TextBlock { Foreground = Hex("#94A3B8"), VerticalAlignment = VerticalAlignment.Center }, "lbl_rfile"));
            _txtReadFile = new TextBox { Style = (Style)Resources["DarkTextBox"], Margin = new Thickness(0, 0, 8, 0) };
            Grid.SetColumn(_txtReadFile, 1);
            var btnBrowseRead = BindB(new Button { Style = (Style)Resources["SecondaryBtn"] }, "btn_saveas");
            Grid.SetColumn(btnBrowseRead, 2);
            rdRow2.Children.Add(_txtReadFile);
            rdRow2.Children.Add(btnBrowseRead);
            rdStack.Children.Add(rdRow2);

            var rdBtns = new StackPanel { Orientation = Orientation.Horizontal };
            _btnDoRead = BindB(new Button { Style = (Style)Resources["PrimaryBtn"], Width = 130 }, "btn_read");
            _btnDoConvert = BindB(new Button { Style = (Style)Resources["SecondaryBtn"], Width = 150, Margin = new Thickness(10, 0, 0, 0) }, "btn_conv");
            _btnDoClone = BindB(new Button { Style = (Style)Resources["SuccessBtn"], Width = 175, Margin = new Thickness(10, 0, 0, 0) }, "btn_clone");
            rdBtns.Children.Add(_btnDoRead);
            rdBtns.Children.Add(_btnDoConvert);
            rdBtns.Children.Add(_btnDoClone);
            rdStack.Children.Add(rdBtns);
            _panelRead.Child = rdStack;
            midStack.Children.Add(_panelRead);

            g.Children.Add(midStack);

            // Log Box
            _txtLog = new TextBox
            {
                Background = Hex("#070B14"),
                Foreground = Hex("#CBD5E1"),
                BorderBrush = Hex("#26334D"),
                BorderThickness = new Thickness(1),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11.5,
                IsReadOnly = true,
                AcceptsReturn = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                TextWrapping = TextWrapping.Wrap,
                Padding = new Thickness(8)
            };
            Grid.SetRow(_txtLog, 2);
            g.Children.Add(_txtLog);

            // Dual Progress Bars: Erase + Program/Read
            var progGrid = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            progGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            progGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            progGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            progGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            progGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            progGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            progGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });

            var lblErase = new TextBlock { Text = "Erase:", Foreground = Hex("#F59E0B"), FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            _pbErase = new ProgressBar { Style = (Style)Resources["EraseProgress"], Minimum = 0, Maximum = 100, Value = 0 };
            _lblErasePct = new TextBlock { Text = "0%", Foreground = Hex("#F59E0B"), FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(_pbErase, 1);
            Grid.SetColumn(_lblErasePct, 2);

            var lblProg = new TextBlock { Text = "Program:", Foreground = Hex("#60A5FA"), FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            _pbProg = new ProgressBar { Style = (Style)Resources["ModernProgress"], Minimum = 0, Maximum = 100, Value = 0 };
            _lblProgPct = new TextBlock { Text = "0%", Foreground = Hex("#60A5FA"), FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(lblProg, 4);
            Grid.SetColumn(_pbProg, 5);
            Grid.SetColumn(_lblProgPct, 6);

            progGrid.Children.Add(lblErase);
            progGrid.Children.Add(_pbErase);
            progGrid.Children.Add(_lblErasePct);
            progGrid.Children.Add(lblProg);
            progGrid.Children.Add(_pbProg);
            progGrid.Children.Add(_lblProgPct);
            Grid.SetRow(progGrid, 3);
            g.Children.Add(progGrid);

            // Wire up Flash & Read events
            btnBrowseFw.Click += (s, e) =>
            {
                using (var ofd = new WinForms.OpenFileDialog())
                {
                    ofd.Filter = "Firmware (*.hex;*.elf;*.axf;*.bin)|*.hex;*.elf;*.axf;*.bin|All Files (*.*)|*.*";
                    if (File.Exists(_txtFwFile.Text)) ofd.InitialDirectory = System.IO.Path.GetDirectoryName(_txtFwFile.Text);
                    if (ofd.ShowDialog() == WinForms.DialogResult.OK)
                    {
                        _txtFwFile.Text = ofd.FileName;
                        UpdateBaseAddrUi();
                        SaveFlashUiState();
                    }
                }
            };
            btnBrowsePack.Click += (s, e) =>
            {
                using (var ofd = new WinForms.OpenFileDialog())
                {
                    ofd.Filter = "CMSIS Pack (*.pack)|*.pack|All Files (*.*)|*.*";
                    if (ofd.ShowDialog() == WinForms.DialogResult.OK)
                    {
                        SelectCustomPack(ofd.FileName);
                    }
                }
            };
            btnBrowseRead.Click += (s, e) =>
            {
                using (var sfd = new WinForms.SaveFileDialog())
                {
                    sfd.Filter = "Intel HEX (*.hex)|*.hex|Raw Binary (*.bin)|*.bin";
                    sfd.FileName = System.IO.Path.GetFileName(_txtReadFile.Text);
                    if (sfd.ShowDialog() == WinForms.DialogResult.OK)
                    {
                        _txtReadFile.Text = sfd.FileName;
                        SaveFlashUiState();
                    }
                }
            };
            _cmbPack.SelectionChanged += (s, e) =>
            {
                if (_suppressFlashEvents) return;
                string pk = GetSelectedPackPath();
                SaveFlashUiState();
                LoadTargetsForPackAsync(pk, false);
            };
            _cmbTarget.SelectionChanged += (s, e) => SaveFlashUiState();
            _cmbTarget.LostFocus += (s, e) => SaveFlashUiState();
            _txtFwFile.TextChanged += (s, e) => { UpdateBaseAddrUi(); SaveFlashUiState(); };
            _txtBaseAddr.TextChanged += (s, e) => SaveFlashUiState();
            _txtReadAddr.TextChanged += (s, e) => SaveFlashUiState();
            _cmbReadSize.LostFocus += (s, e) => SaveFlashUiState();
            _txtReadFile.TextChanged += (s, e) => SaveFlashUiState();

            _btnDoFlash.Click += (s, e) => ExecuteFlash(_txtFwFile.Text.Trim().Trim('"'), _txtBaseAddr.Text.Trim(), "FLASH");
            _btnDoRead.Click += (s, e) => ExecuteReadFlash();
            _btnDoConvert.Click += (s, e) => ExecuteConvert();
            _btnDoClone.Click += (s, e) => ExecuteFlash(_txtReadFile.Text.Trim().Trim('"'), _txtReadAddr.Text.Trim(), "CLONE FLASH");

            return g;
        }

        // ==================== PAGE 4: OFFLINE FLASH ====================
        private Grid BuildOfflinePage()
        {
            var g = new Grid();
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Card 1: Onboard Storage Status
            var cardSt = new Border { Style = (Style)Resources["CardStyle"], Margin = new Thickness(0, 0, 0, 10) };
            var stStack = new StackPanel();
            var offHdr = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            _cmbOffDevice = new ComboBox { Width = 285 };
            _cmbOffDevice.SelectionChanged += (s, e) =>
            {
                if (_suppressOffDevEvents) return;
                RefreshOfflineInfoAsync();
            };
            DockPanel.SetDock(_cmbOffDevice, Dock.Right);
            offHdr.Children.Add(_cmbOffDevice);
            offHdr.Children.Add(BindT(MakeSectionTitle(""), "sec_off_st"));
            stStack.Children.Add(offHdr);

            var infoGrid = new Grid { Margin = new Thickness(0, 10, 0, 10) };
            infoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            infoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            infoGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            infoGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _lblOffTarget = new TextBlock { Text = "MCU: -", Foreground = Hex("#E2E8F0"), FontSize = 12.5, Margin = new Thickness(0, 0, 8, 6) };
            _lblOffFw = new TextBlock { Text = "Firmware: -", Foreground = Hex("#60A5FA"), FontSize = 12.5, Margin = new Thickness(0, 0, 0, 6) };
            _lblOffSize = new TextBlock { Text = "Size: -", Foreground = Hex("#94A3B8"), FontSize = 12 };
            _lblOffStatus = new TextBlock { Text = "Status: -", Foreground = Hex("#34D399"), FontSize = 12, FontWeight = FontWeights.SemiBold };
            Grid.SetColumn(_lblOffFw, 1);
            Grid.SetRow(_lblOffSize, 1);
            Grid.SetRow(_lblOffStatus, 1);
            Grid.SetColumn(_lblOffStatus, 1);
            infoGrid.Children.Add(_lblOffTarget);
            infoGrid.Children.Add(_lblOffFw);
            infoGrid.Children.Add(_lblOffSize);
            infoGrid.Children.Add(_lblOffStatus);
            stStack.Children.Add(infoGrid);

            var stBtns = new StackPanel { Orientation = Orientation.Horizontal };
            _btnOffRefresh = BindB(new Button { Style = (Style)Resources["SecondaryBtn"] }, "btn_off_ref");
            _btnOffTrigger = BindB(new Button { Style = (Style)Resources["PrimaryBtn"], Margin = new Thickness(8, 0, 0, 0) }, "btn_off_run");
            _btnOffClear = BindB(new Button { Style = (Style)Resources["DangerBtn"], Margin = new Thickness(8, 0, 0, 0) }, "btn_off_clr");
            _btnOffRefresh.Click += (s, e) => RefreshOfflineInfoAsync();
            _btnOffTrigger.Click += (s, e) => TriggerOfflineFlashAsync();
            _btnOffClear.Click += (s, e) => ClearOfflineStorageAsync();
            stBtns.Children.Add(_btnOffRefresh);
            stBtns.Children.Add(_btnOffTrigger);
            stBtns.Children.Add(_btnOffClear);
            stStack.Children.Add(stBtns);
            cardSt.Child = stStack;
            g.Children.Add(cardSt);

            // Card 2: Pack & Upload to C3
            var cardUp = new Border { Style = (Style)Resources["CardStyle"], Margin = new Thickness(0, 0, 0, 10) };
            Grid.SetRow(cardUp, 1);
            var upStack = new StackPanel();
            upStack.Children.Add(BindT(MakeSectionTitle(""), "sec_off_up"));
            var lblHint = BindT(new TextBlock { Foreground = Hex("#94A3B8"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 8) }, "off_hint");
            upStack.Children.Add(lblHint);

            _chkOffLockRdp = BindC(new CheckBox { Foreground = Hex("#FBBF24"), FontSize = 12, IsChecked = true, Margin = new Thickness(0, 0, 0, 10) }, "chk_off_rdp");
            upStack.Children.Add(_chkOffLockRdp);

            _btnOffUpload = BindB(new Button { Style = (Style)Resources["SuccessBtn"], HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(18, 8, 18, 8) }, "btn_off_up");
            _btnOffUpload.Click += (s, e) => ExecuteOfflineUpload();
            upStack.Children.Add(_btnOffUpload);
            cardUp.Child = upStack;
            g.Children.Add(cardUp);

            // Log Box
            _txtOffLog = new TextBox
            {
                Background = Hex("#070B14"),
                Foreground = Hex("#CBD5E1"),
                BorderBrush = Hex("#26334D"),
                BorderThickness = new Thickness(1),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11.5,
                IsReadOnly = true,
                AcceptsReturn = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                TextWrapping = TextWrapping.Wrap,
                Padding = new Thickness(8)
            };
            Grid.SetRow(_txtOffLog, 2);
            g.Children.Add(_txtOffLog);

            // Progress Bar
            var pg = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            pg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
            _pbOffProg = new ProgressBar { Style = (Style)Resources["ModernProgress"], Minimum = 0, Maximum = 100, Value = 0 };
            _lblOffPct = new TextBlock { Text = "0%", Foreground = Hex("#60A5FA"), FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(_lblOffPct, 1);
            pg.Children.Add(_pbOffProg);
            pg.Children.Add(_lblOffPct);
            Grid.SetRow(pg, 3);
            g.Children.Add(pg);

            return g;
        }

        private static string ParseJsonStr(string json, string key)
        {
            var m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*\"([^\"]*)\"");
            return m.Success ? m.Groups[1].Value : "";
        }

        private static long ParseJsonLong(string json, string key)
        {
            var m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*(-?\\d+)");
            long v;
            return (m.Success && long.TryParse(m.Groups[1].Value, out v)) ? v : 0;
        }

        private void AppendOfflineLog(string line)
        {
            if (line.StartsWith("PROG_PROGRESS:") || line.StartsWith("PROGRESS:"))
            {
                int idx = line.IndexOf(':');
                int pct;
                if (idx >= 0 && int.TryParse(line.Substring(idx + 1).Trim(), out pct))
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        int v = Math.Max(0, Math.Min(100, pct));
                        _pbOffProg.Value = v;
                        _lblOffPct.Text = v + "%";
                    }));
                }
                return;
            }
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _txtOffLog.AppendText(line + "\r\n");
                _txtOffLog.ScrollToEnd();
            }));
        }

        private void RefreshOfflineDeviceList(bool preferActive)
        {
            if (_cmbOffDevice == null) return;
            _suppressOffDevEvents = true;
            string prevKey = null;
            int prevIdx = _cmbOffDevice.SelectedIndex;
            if (!preferActive && prevIdx >= 0 && prevIdx < _offDeviceTargets.Count)
                prevKey = (_offDeviceTargets[prevIdx].Item1 ? "usb:" : "wifi:") + _offDeviceTargets[prevIdx].Item2;

            _offDeviceTargets.Clear();
            _cmbOffDevice.Items.Clear();
            foreach (var u in _app.UsbDevices)
            {
                string lbl = string.Format("[🔌 USB] {0}", u.DisplayLabel);
                _offDeviceTargets.Add(Tuple.Create(true, u.Serial ?? "", lbl));
                _cmbOffDevice.Items.Add(lbl);
            }
            foreach (var d in _app.Devices)
            {
                string lbl = string.Format("[📶 Wi-Fi] {0}", d.DisplayLabel);
                _offDeviceTargets.Add(Tuple.Create(false, d.Ip ?? "", lbl));
                _cmbOffDevice.Items.Add(lbl);
            }

            int selIdx = 0;
            if (preferActive)
            {
                if (_app.ActiveTransport == "usb" && _app.UsbDevices.Count > 0)
                {
                    int idx = _offDeviceTargets.FindIndex(t => t.Item1 && (string.IsNullOrEmpty(_app.ActiveUsbSerial) || t.Item2 == _app.ActiveUsbSerial));
                    if (idx >= 0) selIdx = idx;
                }
                else
                {
                    int idx = _offDeviceTargets.FindIndex(t => !t.Item1 && string.Equals(t.Item2, _app.DeviceIp, StringComparison.OrdinalIgnoreCase));
                    if (idx >= 0) selIdx = idx;
                }
            }
            else if (prevKey != null)
            {
                int idx = _offDeviceTargets.FindIndex(t => ((t.Item1 ? "usb:" : "wifi:") + t.Item2) == prevKey);
                if (idx >= 0) selIdx = idx;
            }
            if (_cmbOffDevice.Items.Count > 0) _cmbOffDevice.SelectedIndex = selIdx;
            _suppressOffDevEvents = false;
        }

        private Tuple<bool, string, string> GetSelectedOfflineTarget()
        {
            if (_offDeviceTargets.Count == 0) RefreshOfflineDeviceList(true);
            int idx = (_cmbOffDevice != null) ? _cmbOffDevice.SelectedIndex : -1;
            if (idx >= 0 && idx < _offDeviceTargets.Count) return _offDeviceTargets[idx];
            return Tuple.Create(false, _app.DeviceIp, _app.DeviceIp);
        }

        private string FetchOfflineInfoJson(bool isUsb, string idOrIp)
        {
            if (isUsb)
            {
                string args = string.IsNullOrWhiteSpace(idOrIp) ? "offline-info" : ("offline-info --uid " + idOrIp);
                var lines = _app.RunPyocdHelper(args);
                string j = string.Join("", lines);
                if (string.IsNullOrWhiteSpace(j) || j.Contains("\"ok\":false"))
                    throw new Exception(string.IsNullOrWhiteSpace(j) ? "USB 0x8C failed (update S3 FW)" : ParseJsonStr(j, "err"));
                return j;
            }
            var req = (HttpWebRequest)WebRequest.Create(string.Format("http://{0}/api/offline/info", idOrIp));
            req.Method = "GET";
            req.Timeout = 2000;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return sr.ReadToEnd();
        }

        private void RefreshOfflineInfoAsync()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(RefreshOfflineInfoAsync));
                return;
            }
            var tgt = GetSelectedOfflineTarget();
            bool isUsb = tgt.Item1;
            string idOrIp = tgt.Item2;
            Task.Run(() =>
            {
                try
                {
                    string json = FetchOfflineInfoJson(isUsb, idOrIp);
                    bool hasPkg = json.Contains("\"has_pkg\":true");
                    string target = ParseJsonStr(json, "target");
                    string fw = ParseJsonStr(json, "fw_name");
                    string st = ParseJsonStr(json, "status");
                    long totalSz = ParseJsonLong(json, "total_size");
                    long partSz = ParseJsonLong(json, "part_size");
                    long swdHz = ParseJsonLong(json, "swd_hz");
                    long prog = ParseJsonLong(json, "progress");

                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (hasPkg)
                        {
                            _lblOffTarget.Text = string.Format("MCU: {0}  (SWD {1:0.#} MHz)", target, swdHz / 1000000.0);
                            _lblOffFw.Text = "Firmware: " + fw;
                            _lblOffSize.Text = string.Format("Used: {0:F1} KB / {1:F2} MB", totalSz / 1024.0, partSz / 1048576.0);
                        }
                        else
                        {
                            _lblOffTarget.Text = "MCU: (Empty)";
                            _lblOffFw.Text = "Firmware: None";
                            _lblOffSize.Text = string.Format("Partition: {0:F2} MB free", partSz / 1048576.0);
                        }
                        _lblOffStatus.Text = "Status: " + st;
                        if (prog > 0 && prog <= 100)
                        {
                            _pbOffProg.Value = prog;
                            _lblOffPct.Text = prog + "%";
                        }
                    }));
                }
                catch (Exception ex)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _lblOffStatus.Text = "Offline / Old FW (" + ex.Message + ")";
                    }));
                }
            });
        }

        private void ExecuteOfflineUpload()
        {
            SaveFlashUiState();
            string fw = _txtFwFile.Text.Trim().Trim('"');
            if (!File.Exists(fw))
            {
                MessageBox.Show("Please select a valid firmware file in 'Flash & Read' first:\n" + fw, "Offline Upload", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            string tgt = string.IsNullOrWhiteSpace(_cmbTarget.Text) ? "stm32h743xx" : _cmbTarget.Text.Trim();
            string baseArg = "";
            if (fw.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
            {
                uint addr;
                if (!TrayApp.TryParseHexOrDec(_txtBaseAddr.Text.Trim(), out addr))
                {
                    MessageBox.Show("Invalid .bin Base Addr in 'Flash & Read': " + _txtBaseAddr.Text, "Offline Upload", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                baseArg = string.Format(" --base-address 0x{0:X8}", addr);
            }
            var dev = GetSelectedOfflineTarget();
            string linkArg = dev.Item1
                ? (string.IsNullOrWhiteSpace(dev.Item2) ? "--usb" : ("--usb --uid " + dev.Item2))
                : ("--ip " + dev.Item2);
            string lockArg = (_chkOffLockRdp != null && _chkOffLockRdp.IsChecked == true) ? " --lock-rdp" : "";
            string script = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "c3_pyocd.py");
            string pyArgs = string.Format("-u \"{0}\" upload-offline \"{1}\" {2} -t {3} -f {4}{5}{6}{7}",
                script, fw, linkArg, tgt, GetSelectedSwdFreq(), baseArg, lockArg, GetPackArg());

            _btnOffUpload.IsEnabled = false;
            _btnOffTrigger.IsEnabled = false;
            _btnOffClear.IsEnabled = false;
            _pbOffProg.Value = 0;
            _lblOffPct.Text = "0%";
            _txtOffLog.Clear();
            _app.RunPyocdTask(pyArgs, "OFFLINE UPLOAD", false, AppendOfflineLog, () =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _btnOffUpload.IsEnabled = true;
                    _btnOffTrigger.IsEnabled = true;
                    _btnOffClear.IsEnabled = true;
                    RefreshOfflineInfoAsync();
                }));
            });
        }

        private void TriggerOfflineFlashAsync()
        {
            var dev = GetSelectedOfflineTarget();
            bool isUsb = dev.Item1;
            string idOrIp = dev.Item2;
            _txtOffLog.Clear();
            AppendOfflineLog("[C3-Offline] Triggering standalone offline flash on " + dev.Item3 + "...");
            _btnOffTrigger.IsEnabled = false;
            _btnOffUpload.IsEnabled = false;
            Task.Run(() =>
            {
                try
                {
                    if (isUsb)
                    {
                        string args = string.IsNullOrWhiteSpace(idOrIp) ? "offline-flash" : ("offline-flash --uid " + idOrIp);
                        string res = string.Join("", _app.RunPyocdHelper(args));
                        if (!res.Contains("\"ok\":true"))
                        {
                            AppendOfflineLog("[ERROR] Failed to start offline flash via USB (empty storage, busy, or old FW).");
                            return;
                        }
                    }
                    else
                    {
                        var req = (HttpWebRequest)WebRequest.Create(string.Format("http://{0}/api/offline/flash", idOrIp));
                        req.Method = "POST";
                        req.ContentLength = 0;
                        req.Timeout = 3000;
                        using (var resp = (HttpWebResponse)req.GetResponse())
                        using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                        {
                            string res = sr.ReadToEnd();
                            if (!res.Contains("\"ok\":true"))
                            {
                                AppendOfflineLog("[ERROR] Failed to start offline flash (empty storage or busy).");
                                return;
                            }
                        }
                    }
                    // Poll progress until finished
                    for (int i = 0; i < 180; i++)
                    {
                        System.Threading.Thread.Sleep(500);
                        string j = FetchOfflineInfoJson(isUsb, idOrIp);
                        bool busy = j.Contains("\"busy\":true");
                        long prog = ParseJsonLong(j, "progress");
                        long lastOk = ParseJsonLong(j, "last_ok");
                        string st = ParseJsonStr(j, "status");
                        AppendOfflineLog("PROG_PROGRESS:" + prog);
                        Dispatcher.BeginInvoke(new Action(() => _lblOffStatus.Text = "Status: " + st));
                        if (!busy)
                        {
                            AppendOfflineLog((lastOk == 1 ? "=== OFFLINE FLASH SUCCESS: " : "=== OFFLINE FLASH FAILED: ") + st + " ===");
                            break;
                        }
                    }
                }
                catch (Exception ex)
                {
                    AppendOfflineLog("[ERROR] " + ex.Message);
                }
                finally
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _btnOffTrigger.IsEnabled = true;
                        _btnOffUpload.IsEnabled = true;
                        RefreshOfflineInfoAsync();
                    }));
                }
            });
        }

        private void ClearOfflineStorageAsync()
        {
            var dev = GetSelectedOfflineTarget();
            bool isUsb = dev.Item1;
            string idOrIp = dev.Item2;
            Task.Run(() =>
            {
                try
                {
                    if (isUsb)
                    {
                        string args = string.IsNullOrWhiteSpace(idOrIp) ? "offline-erase" : ("offline-erase --uid " + idOrIp);
                        string res = string.Join("", _app.RunPyocdHelper(args));
                        if (!res.Contains("\"ok\":true")) throw new Exception("USB 0x90 rejected");
                    }
                    else
                    {
                        var req = (HttpWebRequest)WebRequest.Create(string.Format("http://{0}/api/offline/erase", idOrIp));
                        req.Method = "POST";
                        req.ContentLength = 0;
                        req.Timeout = 3000;
                        using (var resp = req.GetResponse()) { }
                    }
                    AppendOfflineLog("[C3-Offline] Cleared onboard offline storage (" + dev.Item3 + ").");
                    RefreshOfflineInfoAsync();
                }
                catch (Exception ex)
                {
                    AppendOfflineLog("[ERROR] Clear failed: " + ex.Message);
                }
            });
        }

        // ==================== PAGE 2: GPIO PINS ====================
        private Grid BuildPinsPage()
        {
            var g = new Grid();
            var card = new Border { Style = (Style)Resources["CardStyle"], VerticalAlignment = VerticalAlignment.Top };
            var stack = new StackPanel();
            stack.Children.Add(BindT(MakeSectionTitle(""), "sec_pins"));

            // Multi-device selector (USB S3 + Wi-Fi C3/S3)
            var devSelRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 8) };
            devSelRow.Children.Add(new TextBlock
            {
                Text = (I18n.CurrentLang == "zh") ? "目标设备 (USB / Wi-Fi):" : "Target Device:",
                Foreground = Hex("#94A3B8"),
                Width = 185,
                VerticalAlignment = VerticalAlignment.Center
            });
            _cmbPinDevice = new ComboBox { Width = 310 };
            _cmbPinDevice.SelectionChanged += (s, e) =>
            {
                if (_suppressPinDevEvents) return;
                LoadPinsFromDeviceAsync();
            };
            devSelRow.Children.Add(_cmbPinDevice);
            stack.Children.Add(devSelRow);

            _lblPinStatus = BindT(new TextBlock { Foreground = Hex("#94A3B8"), FontSize = 12, Margin = new Thickness(0, 2, 0, 10) }, "pin_hint");
            stack.Children.Add(_lblPinStatus);

            string[] labels = {
                "UART 1 TX (Port 8080):", "UART 1 RX (Port 8080):",
                "SWD nRESET:", "SWD SWCLK:", "SWD SWDIO:",
                "UART 2 TX (Port 8081):", "UART 2 RX (Port 8081):",
                "UART 3 TX (Port 8082):", "UART 3 RX (Port 8082):"
            };
            for (int i = 0; i < 9; i++)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
                row.Children.Add(new TextBlock
                {
                    Text = labels[i],
                    Foreground = (i >= 7) ? Hex("#38BDF8") : Hex("#E2E8F0"),
                    Width = 185,
                    VerticalAlignment = VerticalAlignment.Center
                });
                var cb = new ComboBox { Width = 140 };
                foreach (int gpio in _safeGpiosC3) cb.Items.Add("GPIO " + gpio);
                cb.SelectedIndex = 0;
                _pinCombos[i] = cb;
                _pinRows[i] = row;
                if (i >= 7) row.Visibility = Visibility.Collapsed;
                row.Children.Add(cb);
                stack.Children.Add(row);
            }

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            var btnReload = BindB(new Button { Style = (Style)Resources["SecondaryBtn"] }, "btn_reload");
            btnReload.Click += (s, e) => LoadPinsFromDeviceAsync();
            var btnSavePins = BindB(new Button { Style = (Style)Resources["PrimaryBtn"], Margin = new Thickness(10, 0, 0, 0) }, "btn_savepins");
            btnSavePins.Click += (s, e) => SavePinsToDevice();
            btnRow.Children.Add(btnReload);
            btnRow.Children.Add(btnSavePins);
            stack.Children.Add(btnRow);

            card.Child = stack;
            var svPins = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = card };
            g.Children.Add(svPins);
            return g;
        }

        // ==================== PAGE 3: SETTINGS ====================
        private Grid BuildSettingsPage()
        {
            var g = new Grid();
            var stack = new StackPanel();

            var cardGen = new Border { Style = (Style)Resources["CardStyle"], Margin = new Thickness(0, 0, 0, 12) };
            var genStack = new StackPanel();
            genStack.Children.Add(BindT(MakeSectionTitle(""), "sec_gen"));

            var langRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 10) };
            langRow.Children.Add(BindT(new TextBlock { Foreground = Hex("#E2E8F0"), Width = 140, VerticalAlignment = VerticalAlignment.Center }, "lbl_lang"));
            _cmbLang = new ComboBox { Width = 180 };
            string[] langNames = { "English (en)", "简体中文 (zh)", "Русский (ru)", "日本語 (ja)", "Deutsch (de)", "Español (es)" };
            foreach (string ln in langNames) _cmbLang.Items.Add(ln);
            _cmbLang.SelectionChanged += (s, e) =>
            {
                if (_suppressSettingEvents) return;
                string[] codes = { "en", "zh", "ru", "ja", "de", "es" };
                if (_cmbLang.SelectedIndex >= 0 && _cmbLang.SelectedIndex < codes.Length)
                    _app.SwitchLanguage(codes[_cmbLang.SelectedIndex]);
            };
            langRow.Children.Add(_cmbLang);
            genStack.Children.Add(langRow);

            _chkAutoStart = BindC(new CheckBox { Foreground = Hex("#E2E8F0"), Margin = new Thickness(0, 4, 0, 8) }, "chk_auto");
            _chkAutoStart.Checked += (s, e) => { if (!_suppressSettingEvents) _app.ToggleAutoStart(true); };
            _chkAutoStart.Unchecked += (s, e) => { if (!_suppressSettingEvents) _app.ToggleAutoStart(false); };
            genStack.Children.Add(_chkAutoStart);

            _chkVendorFast = BindC(new CheckBox { Foreground = Hex("#E2E8F0"), Margin = new Thickness(0, 0, 0, 4) }, "chk_vendor");
            _chkVendorFast.Checked += (s, e) => { if (!_suppressSettingEvents) _app.SetVendorFastMode(true); };
            _chkVendorFast.Unchecked += (s, e) => { if (!_suppressSettingEvents) _app.SetVendorFastMode(false); };
            genStack.Children.Add(_chkVendorFast);

            cardGen.Child = genStack;
            stack.Children.Add(cardGen);

            var cardKeil = new Border { Style = (Style)Resources["CardStyle"] };
            var keilStack = new StackPanel();
            keilStack.Children.Add(BindT(MakeSectionTitle(""), "sec_keil"));

            var kRow = new Grid { Margin = new Thickness(0, 10, 0, 10) };
            kRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            kRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            kRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            kRow.Children.Add(BindT(new TextBlock { Foreground = Hex("#94A3B8"), VerticalAlignment = VerticalAlignment.Center }, "lbl_kdir"));
            _txtKeilRoot = new TextBox { Style = (Style)Resources["DarkTextBox"], Margin = new Thickness(0, 0, 8, 0) };
            Grid.SetColumn(_txtKeilRoot, 1);
            var btnBrowseKeil = BindB(new Button { Style = (Style)Resources["SecondaryBtn"] }, "btn_browse");
            Grid.SetColumn(btnBrowseKeil, 2);
            kRow.Children.Add(_txtKeilRoot);
            kRow.Children.Add(btnBrowseKeil);
            keilStack.Children.Add(kRow);

            var kBtns = new StackPanel { Orientation = Orientation.Horizontal };
            var btnSaveKeil = BindB(new Button { Style = (Style)Resources["PrimaryBtn"] }, "btn_savek");
            var btnInstallDrv = BindB(new Button { Style = (Style)Resources["SuccessBtn"], Margin = new Thickness(10, 0, 0, 0) }, "btn_instdrv");
            kBtns.Children.Add(btnSaveKeil);
            kBtns.Children.Add(btnInstallDrv);
            keilStack.Children.Add(kBtns);

            _lblDriverStatus = BindT(new TextBlock { Foreground = Hex("#94A3B8"), FontSize = 11.5, Margin = new Thickness(0, 10, 0, 0) }, "drv_hint");
            keilStack.Children.Add(_lblDriverStatus);

            btnBrowseKeil.Click += (s, e) =>
            {
                using (var fbd = new WinForms.FolderBrowserDialog())
                {
                    fbd.Description = "Select Keil MDK root directory (containing TOOLS.INI)";
                    if (Directory.Exists(_txtKeilRoot.Text)) fbd.SelectedPath = _txtKeilRoot.Text;
                    if (fbd.ShowDialog() == WinForms.DialogResult.OK) _txtKeilRoot.Text = fbd.SelectedPath;
                }
            };
            btnSaveKeil.Click += (s, e) =>
            {
                string dir = _txtKeilRoot.Text.Trim().Trim('"');
                if (!string.IsNullOrEmpty(dir) && !File.Exists(System.IO.Path.Combine(dir, "TOOLS.INI")))
                {
                    MessageBox.Show("TOOLS.INI not found in:\n" + dir, "Keil Root", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                _app.SetKeilRootDir(dir);
                PopulatePacksAsync();
                _lblDriverStatus.Text = "Saved Keil Root & refreshed inherited DFP packs!";
            };
            btnInstallDrv.Click += (s, e) =>
            {
                string dir = _txtKeilRoot.Text.Trim().Trim('"');
                _app.InstallKeilDriverTo(dir);
            };

            cardKeil.Child = keilStack;
            stack.Children.Add(cardKeil);

            var svDash = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack };
            g.Children.Add(svDash);
            return g;
        }

        // ==================== PAGE 5: USER GUIDE ====================
        private Grid BuildGuidePage()
        {
            var g = new Grid();
            var stack = new StackPanel();
            bool isZh = (I18n.CurrentLang == "zh");

            // Card 1: Connection & Wi-Fi Setup
            var c1 = new Border { Style = (Style)Resources["CardStyle"], Margin = new Thickness(0, 0, 0, 10) };
            var s1 = new StackPanel();
            s1.Children.Add(MakeSectionTitle(isZh ? "1. 设备连接与配网方式（USB 直连 / Wi-Fi 无线）" : "1. Connection & Wi-Fi Setup (USB / Wi-Fi)"));
            s1.Children.Add(MakeGuideText(isZh
                ? "• 【ESP32-S3 USB 直连（推荐，免驱动）】插上电脑 USB 后，PC 端顶栏自动亮起「🔌 USB S3 (COMx)」，同时枚举：\n" +
                  "   - 原生 CMSIS-DAP v2（Win10/11 免驱，Keil / pyOCD / 本软件直接高速烧录、复位、改管脚、传离线包）\n" +
                  "   - 虚拟串口 COMx（直通 UART1，波特率随串口助手自动同步）\n" +
                  "• 【ESP32-S3 USB 一键配网】在仪表盘点「📶 USB配网」，自动触发 S3 扫描周边 2.4GHz Wi-Fi，点选输入密码即可连网。\n" +
                  "• 【ESP32-C3 / S3 热点配网】首次通电或长按板载 BOOT 键 3 秒，连上热点 C3-DAPLink-Setup，浏览器打开 192.168.4.1/wifi 配网。\n" +
                  "• 【局域网多设备发现】连上同一 2.4GHz 路由器后，在仪表盘点「扫描局域网 (UDP 3241)」双击即可添加并切换多台设备。"
                : "• [ESP32-S3 Native USB] Plug in USB -> auto-detected as 'USB S3 (COMx)' with driverless CMSIS-DAP v2 + Virtual COM (UART1).\n" +
                  "• [USB Wi-Fi Setup] Click 'Wi-Fi Setup' on Dashboard to scan nearby 2.4GHz networks directly on S3 and join.\n" +
                  "• [AP Captive Setup] Hold BOOT 3s -> join 'C3-DAPLink-Setup' -> open http://192.168.4.1/wifi.\n" +
                  "• [LAN Multi-Device] Click 'Scan LAN (UDP 3241)' on Dashboard to discover & switch between C3 / S3 devices."));
            c1.Child = s1;
            stack.Children.Add(c1);

            // Card 2: Flashing & Debugging
            var c2 = new Border { Style = (Style)Resources["CardStyle"], Margin = new Thickness(0, 0, 0, 10) };
            var s2 = new StackPanel();
            s2.Children.Add(MakeSectionTitle(isZh ? "2. 烧录、读回、解锁与离线脱机烧录" : "2. Flashing, Reading, RDP & Standalone Offline Flash"));
            s2.Children.Add(MakeGuideText(isZh
                ? "• 【本软件直接烧录】进入「🚀 烧录与读取」→ 选择芯片包/MCU → Link 选 Wi-Fi 或 USB S3 → 选 .hex/.elf/.axf/.bin 点击「开始烧录」。\n" +
                  "   支持：全片擦除、开启/解除读保护 (RDP Level 1 ↔ 0，支持 STM32H7/F4/F7/F1/F0/F3/G4/L4/G0)、读出 Flash 备份与一键克隆。\n" +
                  "• 【Keil MDK 烧录调试】\n" +
                  "   - USB 模式（S3）：Keil Debug 直接选「CMSIS-DAP Debugger」→ 选中 ESP32-S3 CMSIS-DAP 即可。\n" +
                  "   - Wi-Fi 模式（C3/S3）：先在「⚙ 设置与驱动」一键安装修复版驱动，仪表盘切「Keil 烧录模式」，Keil 选 elaphureLink。\n" +
                  "• 【离线脱机烧录（免电脑量产）】\n" +
                  "   1) 在「烧录与读取」选好芯片和固件（支持 Bootloader+App 完整 .bin）；\n" +
                  "   2) 进入「📦 离线烧录」，选 USB 或 Wi-Fi 设备，勾选是否烧后自动开启 RDP1，点「打包并上传到设备 Flash」；\n" +
                  "   3) 上传完成后即可拔掉电脑！接上目标板 SWD，短按 C3/S3 板载 BOOT 键即可一键脱机烧录（自动先解 RDP 再烧录再加锁）。"
                : "• [Direct Flash] Open 'Flash & Read' -> select Pack/MCU & Link (Wi-Fi or USB S3) -> Flash .hex/.elf/.bin, Read/Clone, Chip Erase, Lock/Unlock RDP.\n" +
                  "• [Keil MDK] Use 'CMSIS-DAP Debugger' over USB S3, or install patched elaphureLink driver in Settings for Wi-Fi mode.\n" +
                  "• [Offline Flash] Select MCU & firmware in 'Flash & Read' -> open 'Offline Flash' -> Upload via USB or Wi-Fi -> unplug PC and short-press BOOT button to flash targets standalone (auto RDP unlock/relock)."));
            c2.Child = s2;
            stack.Children.Add(c2);

            // Card 3: LED / RGB Status Table
            var c3 = new Border { Style = (Style)Resources["CardStyle"], Margin = new Thickness(0, 0, 0, 10) };
            var s3 = new StackPanel();
            s3.Children.Add(MakeSectionTitle(isZh ? "3. 状态指示灯说明（S3 板载 RGB 灯 / C3 板载蓝灯）" : "3. Status LED Guide (S3 RGB LED / C3 Blue LED)"));
            s3.Children.Add(MakeLedLegendRow("#3B82F6", isZh ? "ESP32-S3 蓝色常亮  /  C3 蓝灯常亮" : "S3 Solid Blue / C3 Solid Blue", isZh ? "Wi-Fi 已连上路由器，待机就绪" : "Wi-Fi connected & ready"));
            s3.Children.Add(MakeLedLegendRow("#F59E0B", isZh ? "ESP32-S3 橙黄慢闪 (300ms)  /  C3 慢闪" : "S3 Amber Slow Blink / C3 Slow Blink", isZh ? "正在连接 Wi-Fi 或处于热点配网模式" : "Connecting Wi-Fi or AP setup mode"));
            s3.Children.Add(MakeLedLegendRow("#A855F7", isZh ? "ESP32-S3 紫色快闪 (60ms)  /  C3 爆闪" : "S3 Purple Fast Blink / C3 Fast Blink", isZh ? "正在进行无线烧录 / 串口高速收发 / 上传固件" : "Active SWD / UART / Upload traffic"));
            s3.Children.Add(MakeLedLegendRow("#22D3EE", isZh ? "ESP32-S3 青色快闪 (250ms)  /  C3 250ms 闪" : "S3 Cyan Blink (250ms) / C3 250ms Blink", isZh ? "脱机离线烧录进行中（按下 BOOT 先慢闪 1 秒启动）" : "Standalone offline flashing in progress"));
            s3.Children.Add(MakeLedLegendRow("#22C55E", isZh ? "ESP32-S3 绿色常亮  /  C3 常亮" : "S3 Solid Green / C3 Solid ON", isZh ? "脱机离线烧录成功（保持直到下次按键）" : "Offline flash SUCCESS (held until next trigger)"));
            s3.Children.Add(MakeLedLegendRow("#475569", isZh ? "ESP32-S3 长灭  /  C3 长灭" : "S3 OFF / C3 OFF", isZh ? "脱机离线烧录失败（请检查 SWD 接线或目标板供电）" : "Offline flash FAILED (check SWD wiring / power)"));
            c3.Child = s3;
            stack.Children.Add(c3);

            // Card 4: Default Pinout Table (C3 vs S3)
            var c4 = new Border { Style = (Style)Resources["CardStyle"] };
            var s4 = new StackPanel();
            s4.Children.Add(MakeSectionTitle(isZh ? "4. 默认硬件管脚速查（均可在「🔌 硬件管脚」随时重映射）" : "4. Default GPIO Pinout (Remappable in 'GPIO Pins')"));
            s4.Children.Add(MakeGuideText(isZh
                ? "【ESP32-S3 SuperMini (747 V0.0.3)】供电侧与 C3 物理线序完全一致：\n" +
                  "  • SWD 烧录口：nRESET = GPIO11  |  SWCLK = GPIO10  |  SWDIO = GPIO9\n" +
                  "  • 3 路高速串口（均最高 2.5 Mbps）：\n" +
                  "     UART1 (:8080 & USB COM) = IO13(TX) / IO12(RX)\n" +
                  "     UART2 (:8081)           = IO43(TX) / IO44(RX)\n" +
                  "     UART3 (:8082)           = IO1(TX)  / IO2(RX)\n" +
                  "  • 板载外设：RGB 状态灯 = GPIO48  |  BOOT 键 = GPIO0（IO8 留空）\n\n" +
                  "【ESP32-C3 SuperMini】\n" +
                  "  • SWD 烧录口：nRESET = GPIO2   |  SWCLK = GPIO1   |  SWDIO = GPIO0\n" +
                  "  • 2 路高速串口（最高 2.5 Mbps）：\n" +
                  "     UART1 (:8080) = IO4(TX) / IO3(RX)   |   UART2 (:8081) = IO20(TX) / IO21(RX)\n" +
                  "  • 板载外设：蓝色状态灯 = GPIO8  |  BOOT 键 = GPIO9"
                : "[ESP32-S3 SuperMini]\n" +
                  "  SWD: nRESET=IO11, SWCLK=IO10, SWDIO=IO9\n" +
                  "  UART1 (:8080 & USB COM)=IO13/IO12 | UART2 (:8081)=IO43/IO44 | UART3 (:8082)=IO1/IO2\n" +
                  "  RGB LED=IO48 | BOOT=IO0\n\n" +
                  "[ESP32-C3 SuperMini]\n" +
                  "  SWD: nRESET=IO2, SWCLK=IO1, SWDIO=IO0\n" +
                  "  UART1 (:8080)=IO4/IO3 | UART2 (:8081)=IO20/IO21 | LED=IO8 | BOOT=IO9"));
            c4.Child = s4;
            stack.Children.Add(c4);

            var svGuide = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack };
            g.Children.Add(svGuide);
            return g;
        }

        private static TextBlock MakeGuideText(string text)
        {
            return new TextBlock
            {
                Text = text,
                Foreground = Hex("#CBD5E1"),
                FontSize = 12,
                LineHeight = 20,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0)
            };
        }

        private static StackPanel MakeLedLegendRow(string colorHex, string ledState, string meaning)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 0) };
            row.Children.Add(new Ellipse
            {
                Width = 10,
                Height = 10,
                Fill = Hex(colorHex),
                Stroke = Hex("#94A3B8"),
                StrokeThickness = 0.6,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 9, 0)
            });
            row.Children.Add(new TextBlock
            {
                Text = ledState,
                Foreground = Hex("#F8FAFC"),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Width = 240,
                VerticalAlignment = VerticalAlignment.Center
            });
            row.Children.Add(new TextBlock
            {
                Text = meaning,
                Foreground = Hex("#94A3B8"),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            });
            return row;
        }

        // ==================== PAGE 6: SERIAL MONITOR (MULTI-DEVICE + SPLIT + POPOUT + LINUX SHELL) ====================
        private TabControl CreateDarkSerialTabControl()
        {
            var tc = new TabControl
            {
                Background = Hex("#0B1120"),
                BorderBrush = Hex("#26334D"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6)
            };
            var tabStyle = new Style(typeof(TabItem));
            tabStyle.Setters.Add(new Setter(Control.ForegroundProperty, Hex("#CBD5E1")));
            tabStyle.Setters.Add(new Setter(Control.BackgroundProperty, Hex("#111A2E")));
            tabStyle.Setters.Add(new Setter(Control.BorderBrushProperty, Hex("#26334D")));
            tabStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 4, 6, 4)));
            var tpl = new ControlTemplate(typeof(TabItem));
            var bdFactory = new FrameworkElementFactory(typeof(Border), "Bd");
            bdFactory.SetValue(Border.BackgroundProperty, Hex("#111A2E"));
            bdFactory.SetValue(Border.BorderBrushProperty, Hex("#26334D"));
            bdFactory.SetValue(Border.BorderThicknessProperty, new Thickness(1, 1, 1, 0));
            bdFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(6, 6, 0, 0));
            bdFactory.SetValue(Border.MarginProperty, new Thickness(0, 0, 4, 0));
            bdFactory.SetValue(Border.PaddingProperty, new Thickness(8, 5, 6, 5));
            var cpFactory = new FrameworkElementFactory(typeof(ContentPresenter));
            cpFactory.SetValue(ContentPresenter.ContentSourceProperty, "Header");
            cpFactory.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            bdFactory.AppendChild(cpFactory);
            tpl.VisualTree = bdFactory;
            var selTrig = new Trigger { Property = TabItem.IsSelectedProperty, Value = true };
            selTrig.Setters.Add(new Setter(Border.BackgroundProperty, Hex("#1E293B"), "Bd"));
            selTrig.Setters.Add(new Setter(Border.BorderBrushProperty, Hex("#3B82F6"), "Bd"));
            selTrig.Setters.Add(new Setter(Control.ForegroundProperty, Hex("#FFFFFF")));
            tpl.Triggers.Add(selTrig);
            tabStyle.Setters.Add(new Setter(Control.TemplateProperty, tpl));
            tc.Resources.Add(typeof(TabItem), tabStyle);
            return tc;
        }

        private Grid BuildSerialPage()
        {
            var g = new Grid();
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            bool isZh = (I18n.CurrentLang == "zh");

            var topBar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            _btnLaySingle = new Button
            {
                Content = isZh ? "▭ 单窗" : "▭ Single",
                Style = (Style)Resources["PrimaryBtn"],
                Padding = new Thickness(9, 5, 9, 5),
                FontSize = 11.5,
                ToolTip = isZh ? "单窗标签模式" : "Single tabbed pane"
            };
            _btnLaySingle.Click += (s, e) => SetSerialLayoutMode(0);

            _btnLayLR = new Button
            {
                Content = isZh ? "◫ 左右分屏" : "◫ Split L|R",
                Style = (Style)Resources["SecondaryBtn"],
                Padding = new Thickness(9, 5, 9, 5),
                FontSize = 11.5,
                Margin = new Thickness(4, 0, 0, 0),
                ToolTip = isZh ? "左右双屏对照监控（中间分隔条可拖动）" : "Side-by-side left/right split with draggable divider"
            };
            _btnLayLR.Click += (s, e) => SetSerialLayoutMode(1);

            _btnLayTB = new Button
            {
                Content = isZh ? "⬓ 上下分屏" : "⬓ Split T/B",
                Style = (Style)Resources["SecondaryBtn"],
                Padding = new Thickness(9, 5, 9, 5),
                FontSize = 11.5,
                Margin = new Thickness(4, 0, 10, 0),
                ToolTip = isZh ? "上下双屏对照监控（中间分隔条可拖动）" : "Stacked top/bottom split with draggable divider"
            };
            _btnLayTB.Click += (s, e) => SetSerialLayoutMode(2);

            var btnNewTab = new Button
            {
                Content = isZh ? "+ 新建标签" : "+ New Tab",
                Style = (Style)Resources["PrimaryBtn"],
                Padding = new Thickness(10, 5, 10, 5),
                FontSize = 11.5
            };
            btnNewTab.Click += (s, e) => AddSerialTabTo(_serialTabs, null);

            var btnNewWin = new Button
            {
                Content = isZh ? "❐ 独立窗口" : "❐ Pop-out",
                Style = (Style)Resources["SecondaryBtn"],
                Padding = new Thickness(10, 5, 10, 5),
                FontSize = 11.5,
                Margin = new Thickness(6, 0, 0, 0),
                ToolTip = isZh ? "直接弹出一个可拖拽边缘调整大小、可最大化的独立串口窗口" : "Open a new standalone resizable/maximizable serial window"
            };
            btnNewWin.Click += (s, e) =>
            {
                var ctrl = CreateSerialSession();
                PopoutSerialSession(ctrl);
            };

            btns.Children.Add(_btnLaySingle);
            btns.Children.Add(_btnLayLR);
            btns.Children.Add(_btnLayTB);
            btns.Children.Add(btnNewTab);
            btns.Children.Add(btnNewWin);
            DockPanel.SetDock(btns, Dock.Right);
            topBar.Children.Add(btns);

            var titlePanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titlePanel.Children.Add(MakeSectionTitle(isZh ? "多设备串口监控 / Linux 交互终端" : "Multi-Device Serial Monitor / Linux Terminal"));
            titlePanel.Children.Add(new TextBlock
            {
                Text = isZh
                    ? "支持多设备无线/USB串口同时监控、左右/上下分屏对照（点标签上 ⇄ 切换分屏）、以及弹出独立缩放窗口"
                    : "Multi-device Wi-Fi/USB serial monitor with L|R & T/B split view (click ⇄ on tab to move pane) and standalone pop-out windows",
                Foreground = Hex("#94A3B8"),
                FontSize = 11,
                Margin = new Thickness(0, 2, 0, 0)
            });
            topBar.Children.Add(titlePanel);
            g.Children.Add(topBar);

            _serialTabs = CreateDarkSerialTabControl();
            _serialTabs2 = CreateDarkSerialTabControl();
            _serialLayoutHost = new Grid();
            Grid.SetRow(_serialLayoutHost, 1);
            g.Children.Add(_serialLayoutHost);

            // Start with 1 ready tab in single layout
            AddSerialTabTo(_serialTabs, null);
            SetSerialLayoutMode(0);
            return g;
        }

        private void SetSerialLayoutMode(int mode)
        {
            _serialLayoutMode = mode;
            if (_serialLayoutHost == null) return;

            _serialLayoutHost.Children.Clear();
            _serialLayoutHost.RowDefinitions.Clear();
            _serialLayoutHost.ColumnDefinitions.Clear();

            if (mode == 0)
            {
                // Merge all tabs from pane 2 back into pane 1 without disconnecting
                while (_serialTabs2.Items.Count > 0)
                {
                    var ti = (TabItem)_serialTabs2.Items[0];
                    _serialTabs2.Items.RemoveAt(0);
                    _serialTabs.Items.Add(ti);
                }
                if (_serialTabs.Items.Count == 0) AddSerialTabTo(_serialTabs, null);
                Grid.SetRow(_serialTabs, 0);
                Grid.SetColumn(_serialTabs, 0);
                _serialLayoutHost.Children.Add(_serialTabs);
            }
            else
            {
                // Ensure pane 2 has at least 1 tab for instant side-by-side comparison
                if (_serialTabs2.Items.Count == 0)
                {
                    if (_serialTabs.Items.Count >= 2)
                    {
                        var moveTab = (TabItem)_serialTabs.Items[_serialTabs.Items.Count - 1];
                        _serialTabs.Items.Remove(moveTab);
                        _serialTabs2.Items.Add(moveTab);
                        _serialTabs2.SelectedItem = moveTab;
                    }
                    else
                    {
                        AddSerialTabTo(_serialTabs2, null);
                    }
                }
                if (_serialTabs.Items.Count == 0) AddSerialTabTo(_serialTabs, null);

                if (mode == 1)
                {
                    // Left | Right split
                    _serialLayoutHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 240 });
                    _serialLayoutHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
                    _serialLayoutHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 240 });

                    var splitter = new GridSplitter
                    {
                        Width = 6,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Stretch,
                        Background = Hex("#1E293B"),
                        ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                        Cursor = Cursors.SizeWE
                    };
                    Grid.SetRow(_serialTabs, 0); Grid.SetColumn(_serialTabs, 0);
                    Grid.SetRow(splitter, 0);    Grid.SetColumn(splitter, 1);
                    Grid.SetRow(_serialTabs2, 0); Grid.SetColumn(_serialTabs2, 2);

                    _serialLayoutHost.Children.Add(_serialTabs);
                    _serialLayoutHost.Children.Add(splitter);
                    _serialLayoutHost.Children.Add(_serialTabs2);
                }
                else
                {
                    // Top / Bottom split
                    _serialLayoutHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 160 });
                    _serialLayoutHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
                    _serialLayoutHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 160 });

                    var splitter = new GridSplitter
                    {
                        Height = 6,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        VerticalAlignment = VerticalAlignment.Center,
                        Background = Hex("#1E293B"),
                        ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                        Cursor = Cursors.SizeNS
                    };
                    Grid.SetRow(_serialTabs, 0); Grid.SetColumn(_serialTabs, 0);
                    Grid.SetRow(splitter, 1);    Grid.SetColumn(splitter, 0);
                    Grid.SetRow(_serialTabs2, 2); Grid.SetColumn(_serialTabs2, 0);

                    _serialLayoutHost.Children.Add(_serialTabs);
                    _serialLayoutHost.Children.Add(splitter);
                    _serialLayoutHost.Children.Add(_serialTabs2);
                }
            }

            if (_btnLaySingle != null) _btnLaySingle.Style = (Style)Resources[mode == 0 ? "PrimaryBtn" : "SecondaryBtn"];
            if (_btnLayLR != null)     _btnLayLR.Style     = (Style)Resources[mode == 1 ? "PrimaryBtn" : "SecondaryBtn"];
            if (_btnLayTB != null)     _btnLayTB.Style     = (Style)Resources[mode == 2 ? "PrimaryBtn" : "SecondaryBtn"];
        }

        private SerialSessionControl CreateSerialSession()
        {
            var ctrl = new SerialSessionControl(_app, Resources, OnSerialSessionTitleChanged, PopoutSerialSession);
            _allSerialSessions.Add(ctrl);
            return ctrl;
        }

        private void OnSerialSessionTitleChanged(SerialSessionControl ctrl, string newTitle)
        {
            TabControl[] panes = { _serialTabs, _serialTabs2 };
            foreach (var tc in panes)
            {
                if (tc == null) continue;
                foreach (TabItem ti in tc.Items)
                {
                    if (ti.Content == ctrl)
                    {
                        var sp = ti.Header as StackPanel;
                        if (sp != null && sp.Children.Count > 0 && sp.Children[0] is TextBlock)
                            ((TextBlock)sp.Children[0]).Text = newTitle;
                        break;
                    }
                }
            }
            foreach (var w in _popoutWindows)
            {
                var bd = w.Content as Border;
                if (bd != null && bd.Child == ctrl)
                {
                    w.Title = "Serial Monitor - " + newTitle;
                    break;
                }
            }
        }

        private void AddSerialTab(SerialSessionControl existing)
        {
            AddSerialTabTo(_serialTabs, existing);
        }

        private void AddSerialTabTo(TabControl targetPane, SerialSessionControl existing)
        {
            if (targetPane == null) return;
            var ctrl = existing ?? CreateSerialSession();
            bool isZh = (I18n.CurrentLang == "zh");

            var hdr = new StackPanel { Orientation = Orientation.Horizontal };
            var lbl = new TextBlock
            {
                Text = string.IsNullOrEmpty(ctrl.SessionTitle) ? ("Serial #" + (_allSerialSessions.Count)) : ctrl.SessionTitle,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12,
                Margin = new Thickness(0, 0, 6, 0)
            };
            var btnSwap = new Button
            {
                Content = "⇄",
                Width = 18,
                Height = 18,
                Padding = new Thickness(0),
                FontSize = 11,
                Background = Brushes.Transparent,
                Foreground = Hex("#60A5FA"),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 2, 0),
                ToolTip = isZh ? "移至另一侧分屏（单窗模式下自动开启左右分屏）" : "Move tab to the other split pane"
            };
            var btnClose = new Button
            {
                Content = "✕",
                Width = 18,
                Height = 18,
                Padding = new Thickness(0),
                FontSize = 10,
                Background = Brushes.Transparent,
                Foreground = Hex("#94A3B8"),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center
            };
            hdr.Children.Add(lbl);
            hdr.Children.Add(btnSwap);
            hdr.Children.Add(btnClose);

            var tab = new TabItem { Header = hdr, Content = ctrl };
            btnSwap.Click += (s, e) =>
            {
                e.Handled = true;
                var curPane = _serialTabs.Items.Contains(tab) ? _serialTabs : (_serialTabs2.Items.Contains(tab) ? _serialTabs2 : null);
                if (curPane == null) return;
                if (_serialLayoutMode == 0)
                {
                    if (_serialTabs.Items.Count < 2) AddSerialTabTo(_serialTabs, null);
                    _serialTabs.Items.Remove(tab);
                    _serialTabs2.Items.Add(tab);
                    _serialTabs2.SelectedItem = tab;
                    SetSerialLayoutMode(1);
                }
                else
                {
                    var dstPane = (curPane == _serialTabs) ? _serialTabs2 : _serialTabs;
                    curPane.Items.Remove(tab);
                    dstPane.Items.Add(tab);
                    dstPane.SelectedItem = tab;
                    if (curPane.Items.Count == 0) SetSerialLayoutMode(0);
                }
            };
            btnClose.Click += (s, e) =>
            {
                e.Handled = true;
                ctrl.Disconnect();
                _allSerialSessions.Remove(ctrl);
                tab.Content = null;
                var curPane = _serialTabs.Items.Contains(tab) ? _serialTabs : (_serialTabs2.Items.Contains(tab) ? _serialTabs2 : null);
                if (curPane != null) curPane.Items.Remove(tab);
                if (_serialLayoutMode != 0 && (_serialTabs.Items.Count == 0 || _serialTabs2.Items.Count == 0))
                {
                    SetSerialLayoutMode(0);
                }
                else if (_serialTabs.Items.Count == 0 && _serialTabs2.Items.Count == 0)
                {
                    AddSerialTabTo(_serialTabs, null);
                }
            };

            targetPane.Items.Add(tab);
            targetPane.SelectedItem = tab;
        }

        private void PopoutSerialSession(SerialSessionControl ctrl)
        {
            if (ctrl == null || ctrl.IsPoppedOut) return;
            TabControl[] panes = { _serialTabs, _serialTabs2 };
            foreach (var tc in panes)
            {
                if (tc == null) continue;
                TabItem found = null;
                foreach (TabItem ti in tc.Items)
                {
                    if (ti.Content == ctrl) { found = ti; break; }
                }
                if (found != null)
                {
                    found.Content = null;
                    tc.Items.Remove(found);
                    break;
                }
            }
            if (_serialLayoutMode != 0 && (_serialTabs.Items.Count == 0 || _serialTabs2.Items.Count == 0))
                SetSerialLayoutMode(0);

            SerialPopoutWindow win = null;
            win = new SerialPopoutWindow(ctrl, returnedCtrl =>
            {
                _popoutWindows.Remove(win);
                if (!_app.IsExiting && _serialTabs != null)
                {
                    AddSerialTabTo(_serialTabs, returnedCtrl);
                }
            });
            _popoutWindows.Add(win);
            win.Show();
        }

        private void RefreshAllSerialEndpoints()
        {
            foreach (var s in _allSerialSessions)
            {
                if (!s.IsConnected) s.RefreshEndpoints();
            }
        }

        private static TextBlock MakeSectionTitle(string text)
        {
            return new TextBlock
            {
                Text = text,
                Foreground = Hex("#F8FAFC"),
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold
            };
        }

        private void SetBadgeVisual(int state, string text, string ip)
        {
            // state: 0 = offline (red), 1 = connecting (amber), 2 = online (green)
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (state == 2)
                {
                    _statusBadge.Background = Hex("#064E3B");
                    _statusBadge.BorderBrush = Hex("#10B981");
                    _statusDot.Fill = Hex("#34D399");
                    _lblHeaderStatus.Foreground = Hex("#34D399");
                }
                else if (state == 1)
                {
                    _statusBadge.Background = Hex("#78350F");
                    _statusBadge.BorderBrush = Hex("#F59E0B");
                    _statusDot.Fill = Hex("#FBBF24");
                    _lblHeaderStatus.Foreground = Hex("#FBBF24");
                }
                else
                {
                    _statusBadge.Background = Hex("#7F1D1D");
                    _statusBadge.BorderBrush = Hex("#EF4444");
                    _statusDot.Fill = Hex("#FCA5A5");
                    _lblHeaderStatus.Foreground = Hex("#FCA5A5");
                }
                _lblHeaderStatus.Text = text;
                _lblHeaderIp.Text = string.IsNullOrEmpty(ip) ? "" : ("| " + ip);
                UpdateModeButtons();
            }));
        }

        private void ConnectAndProbeDevice(string alias, string ip)
        {
            string label = string.IsNullOrWhiteSpace(alias) ? ip : (alias + " (" + ip + ")");
            SetBadgeVisual(1, "Connecting...", ip);
            _lblConnFeedback.Foreground = Hex("#FBBF24");
            _lblConnFeedback.Text = "◌ Connecting to " + label + "...";
            _app.SetDeviceIp(ip);

            Task.Run(() =>
            {
                string info;
                bool ok = _app.ProbeDeviceOnline(ip, out info);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (ok)
                    {
                        string modeTag = (_app.WorkMode == "pyocd") ? "Online (pyOCD :3333)" : "Connected (Keil)";
                        SetBadgeVisual(2, modeTag, ip);
                        _lblConnFeedback.Foreground = Hex("#34D399");
                        _lblConnFeedback.Text = "✓ Connected: " + label + "  |  " + info;
                        _lblScanStatus.Text = "✓ Connected to " + label;
                    }
                    else
                    {
                        SetBadgeVisual(0, "Offline", ip);
                        _lblConnFeedback.Foreground = Hex("#F87171");
                        _lblConnFeedback.Text = "✕ Unreachable: " + label + " (" + info + ")";
                    }
                }));
            });
        }

        public void UpdateHeaderStatus(bool connected, string text, string ip)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                int usbCnt = _app.UsbDevices.Count;
                if (connected)
                {
                    string chipTag = _app.IsS3 ? "[S3] " : "[C3] ";
                    string extra = usbCnt > 0 ? string.Format(" (+USB×{0})", usbCnt) : "";
                    SetBadgeVisual(2, chipTag + text + extra, ip);
                }
                else if (usbCnt > 0)
                {
                    string label = string.Format("USB Ready ({0}台) | Wi-Fi 离线", usbCnt);
                    SetBadgeVisual(2, label, _app.UsbComPort);
                }
                else
                {
                    SetBadgeVisual(0, text, ip);
                }
                RefreshActiveConnections();
            }));
        }

        public void RefreshActiveConnections()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_activeConnList == null || _lblActiveSummary == null) return;
                _activeConnList.Children.Clear();

                var usbList = _app.UsbDevices;
                bool wifiUp = _app.WifiOnline;
                int total = usbList.Count + (wifiUp ? 1 : 0);
                bool isZh = (I18n.CurrentLang == "zh");

                _lblActiveSummary.Foreground = total > 0 ? Hex("#34D399") : Hex("#F87171");
                _lblActiveSummary.Text = isZh
                    ? string.Format("已连接 {0} 台  |  🔌 USB: {1}   📶 Wi-Fi: {2}", total, usbList.Count, wifiUp ? 1 : 0)
                    : string.Format("Connected: {0}  |  USB: {1}   Wi-Fi: {2}", total, usbList.Count, wifiUp ? 1 : 0);

                // Sync unified Device ComboBox & Wi-Fi edit row
                RefreshDeviceList();
                UpdateWifiEditRowVisibility();

                // Sync Flash & Read transport ComboBox
                if (_cmbTransport != null)
                {
                    _suppressFlashEvents = true;
                    _cmbTransport.SelectedIndex = (_app.ActiveTransport == "usb") ? 1 : 0;
                    _suppressFlashEvents = false;
                }

                // Update UART card USB COM hint
                if (_lblUsbComHint != null)
                {
                    if (usbList.Count > 0)
                    {
                        var coms = usbList.Where(u => !string.IsNullOrEmpty(u.ComPort)).Select(u => u.ComPort).ToArray();
                        string comStr = coms.Length > 0 ? string.Join(", ", coms) : "CDC";
                        _lblUsbComHint.Text = isZh
                            ? string.Format("🔌 检测到 USB 虚拟串口: {0}（直通 UART1，波特率随串口助手自动同步，无需经过 Wi-Fi）", comStr)
                            : string.Format("🔌 USB Virtual COM: {0} (Direct UART1 bridge, auto baudrate sync)", comStr);
                        _lblUsbComHint.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        _lblUsbComHint.Visibility = Visibility.Collapsed;
                    }
                }

                if (total == 0)
                {
                    _activeConnList.Children.Add(new TextBlock
                    {
                        Text = isZh ? "暂未检测到在线设备：请插上 ESP32-S3 USB，或在下方连接/扫描局域网 Wi-Fi 设备。"
                                    : "No active devices: plug in ESP32-S3 via USB, or connect/scan a Wi-Fi device below.",
                        Foreground = Hex("#64748B"),
                        FontSize = 11.5,
                        Margin = new Thickness(0, 2, 0, 2)
                    });
                    return;
                }

                // Render USB devices
                foreach (var u in usbList)
                {
                    string snCopy = u.Serial;
                    bool isActive = (_app.ActiveTransport == "usb" && (string.IsNullOrEmpty(_app.ActiveUsbSerial) || _app.ActiveUsbSerial == u.Serial));
                    string title = string.IsNullOrEmpty(u.Serial) ? "ESP32-S3" : ("ESP32-S3 [" + u.Serial + "]");
                    string detail = string.IsNullOrEmpty(u.ComPort)
                        ? "CMSIS-DAP v2 (Keil / pyOCD 免驱直连)"
                        : string.Format("CMSIS-DAP v2 + 虚拟串口 {0} (Keil / pyOCD 直连)", u.ComPort);
                    _activeConnList.Children.Add(MakeActiveConnRow("🔌 USB", "#4F46E5", title, detail, isActive,
                        () => _app.SetActiveTransport("usb", snCopy),
                        () => { _app.SetActiveTransport("usb", snCopy); ShowPage(1); },
                        () => ShowUsbWifiConfigDialog(snCopy)));
                }

                // Render online Wi-Fi device
                if (wifiUp)
                {
                    bool isActive = (_app.ActiveTransport == "wifi");
                    var prof = _app.Devices.Find(d => string.Equals(d.Ip, _app.DeviceIp, StringComparison.OrdinalIgnoreCase));
                    string name = (prof != null && !string.IsNullOrWhiteSpace(prof.Name)) ? prof.Name : _app.DeviceIp;
                    string chipLabel = _app.IsS3 ? "ESP32-S3" : "ESP32-C3";
                    string title = string.Format("{0} ({1})", name, chipLabel);
                    string detail = string.Format("{0}  |  {1} 路无线串口  |  {2}",
                        _app.DeviceIp, _app.DeviceUartCount, _app.WorkMode == "pyocd" ? "pyOCD 模式" : "Keil 模式");
                    _activeConnList.Children.Add(MakeActiveConnRow("📶 Wi-Fi", "#059669", title, detail, isActive,
                        () => _app.SetActiveTransport("wifi", ""),
                        () => { _app.SetActiveTransport("wifi", ""); ShowPage(1); },
                        null));
                }
            }));
        }

        private Border MakeActiveConnRow(string tag, string tagColor, string title, string detail, bool isActive, Action onSelect, Action onFlash, Action onUsbWifi)
        {
            var rowBorder = new Border
            {
                Background = isActive ? Hex("#172554") : Hex("#0F172A"),
                BorderBrush = isActive ? Hex("#3B82F6") : Hex("#1E293B"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 0, 6),
                Cursor = Cursors.Hand
            };
            rowBorder.MouseLeftButtonUp += (s, e) => onSelect();

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var pill = new Border
            {
                Background = Hex(tagColor),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 2, 7, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            pill.Child = new TextBlock { Text = tag, Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.SemiBold };
            g.Children.Add(pill);

            var txtStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var topLine = new StackPanel { Orientation = Orientation.Horizontal };
            topLine.Children.Add(new TextBlock { Text = title, Foreground = Hex("#F8FAFC"), FontSize = 12.5, FontWeight = FontWeights.SemiBold });
            if (isActive)
            {
                topLine.Children.Add(new TextBlock
                {
                    Text = (I18n.CurrentLang == "zh") ? "  ✓ 当前烧录通道" : "  ✓ Active",
                    Foreground = Hex("#60A5FA"),
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            txtStack.Children.Add(topLine);
            txtStack.Children.Add(new TextBlock { Text = detail, Foreground = Hex("#94A3B8"), FontSize = 11, Margin = new Thickness(0, 2, 0, 0) });
            Grid.SetColumn(txtStack, 1);
            g.Children.Add(txtStack);

            var btnBox = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (onUsbWifi != null)
            {
                var btnWifi = new Button
                {
                    Content = (I18n.CurrentLang == "zh") ? "📶 USB配网" : "Wi-Fi Setup",
                    Style = (Style)Resources["SecondaryBtn"],
                    Padding = new Thickness(9, 4, 9, 4),
                    FontSize = 11.5,
                    Margin = new Thickness(0, 0, 6, 0)
                };
                btnWifi.Click += (s, e) => { e.Handled = true; onUsbWifi(); };
                btnBox.Children.Add(btnWifi);
            }
            var btnGo = new Button
            {
                Content = (I18n.CurrentLang == "zh") ? "去烧录 →" : "Flash →",
                Style = (Style)Resources[isActive ? "PrimaryBtn" : "SecondaryBtn"],
                Padding = new Thickness(10, 4, 10, 4),
                FontSize = 11.5
            };
            btnGo.Click += (s, e) => { e.Handled = true; onFlash(); };
            btnBox.Children.Add(btnGo);
            Grid.SetColumn(btnBox, 2);
            g.Children.Add(btnBox);

            rowBorder.Child = g;
            return rowBorder;
        }

        private void ShowUsbWifiConfigDialog(string uid)
        {
            bool isZh = (I18n.CurrentLang == "zh");
            var dlg = new Window
            {
                Title = isZh ? "ESP32-S3 USB 扫描配网" : "ESP32-S3 USB Wi-Fi Scan & Setup",
                Width = 440,
                Height = 455,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                Background = Hex("#0F172A"),
                Foreground = Hex("#F8FAFC"),
                FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI")
            };
            dlg.Resources.MergedDictionaries.Add(Resources.MergedDictionaries[0]);
            try
            {
                string icoPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "esp32.ico");
                if (File.Exists(icoPath))
                    dlg.Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri(icoPath, UriKind.Absolute));
            }
            catch { }

            var sp = new StackPanel { Margin = new Thickness(16) };

            // Top scan header + Rescan button
            var topDock = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var btnScan = new Button
            {
                Content = isZh ? "🔄 重新扫描" : "Rescan",
                Style = (Style)Resources["SecondaryBtn"],
                Padding = new Thickness(10, 4, 10, 4),
                FontSize = 11.5
            };
            DockPanel.SetDock(btnScan, Dock.Right);
            var lblScanSt = new TextBlock
            {
                Text = isZh ? "正在命令 S3 扫描附近 2.4GHz Wi-Fi..." : "Scanning nearby 2.4GHz Wi-Fi on S3...",
                Foreground = Hex("#60A5FA"),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            };
            topDock.Children.Add(btnScan);
            topDock.Children.Add(lblScanSt);
            sp.Children.Add(topDock);

            // Scanned AP list
            var lstAps = new ListBox
            {
                Height = 185,
                Background = Hex("#070B14"),
                Foreground = Hex("#E2E8F0"),
                BorderBrush = Hex("#334155"),
                BorderThickness = new Thickness(1),
                FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 12)
            };
            var apSsids = new List<string>();
            sp.Children.Add(lstAps);

            // Selected SSID + Password inputs
            var r1 = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            r1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
            r1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            r1.Children.Add(new TextBlock { Text = "Wi-Fi SSID:", Foreground = Hex("#E2E8F0"), VerticalAlignment = VerticalAlignment.Center });
            var txtSsid = new TextBox { Style = (Style)Resources["DarkTextBox"] };
            Grid.SetColumn(txtSsid, 1);
            r1.Children.Add(txtSsid);
            sp.Children.Add(r1);

            var r2 = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            r2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
            r2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            r2.Children.Add(new TextBlock { Text = isZh ? "Wi-Fi 密码:" : "Password:", Foreground = Hex("#E2E8F0"), VerticalAlignment = VerticalAlignment.Center });
            var txtPass = new TextBox { Style = (Style)Resources["DarkTextBox"] };
            Grid.SetColumn(txtPass, 1);
            r2.Children.Add(txtPass);
            sp.Children.Add(r2);

            lstAps.SelectionChanged += (s, e) =>
            {
                int idx = lstAps.SelectedIndex;
                if (idx >= 0 && idx < apSsids.Count)
                {
                    txtSsid.Text = apSsids[idx];
                    txtPass.Focus();
                }
            };

            var lblSt = new TextBlock
            {
                Text = isZh ? "点击上方列表中的 2.4GHz 热点后输入密码即可连网。" : "Click a 2.4GHz network above, enter password, then Save.",
                Foreground = Hex("#94A3B8"),
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            };
            sp.Children.Add(lblSt);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnCancel = new Button { Content = isZh ? "取消" : "Cancel", Style = (Style)Resources["SecondaryBtn"], Margin = new Thickness(0, 0, 8, 0) };
            btnCancel.Click += (s, e) => dlg.Close();
            var btnSave = new Button { Content = isZh ? "保存并重启连网" : "Save & Reboot S3", Style = (Style)Resources["PrimaryBtn"] };
            btnSave.Click += (s, e) =>
            {
                string ssid = txtSsid.Text.Trim();
                string pass = txtPass.Text;
                if (string.IsNullOrWhiteSpace(ssid))
                {
                    lblSt.Foreground = Hex("#F87171");
                    lblSt.Text = isZh ? "请先在列表中选择或输入 2.4GHz Wi-Fi 名称！" : "Please select or enter a Wi-Fi SSID!";
                    return;
                }
                btnSave.IsEnabled = false;
                btnScan.IsEnabled = false;
                lblSt.Foreground = Hex("#FBBF24");
                lblSt.Text = isZh ? "正在通过 USB 写入 NVS..." : "Saving credentials over USB...";
                Task.Run(() =>
                {
                    string err;
                    bool ok = _app.SetWifiOverUsb(uid, ssid, pass, out err);
                    dlg.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (ok)
                        {
                            lblSt.Foreground = Hex("#34D399");
                            lblSt.Text = isZh
                                ? "✓ 配网已保存！S3 正在重启连接 [" + ssid + "]，稍后点“扫描局域网”即可发现。"
                                : "✓ Saved! S3 is rebooting to join [" + ssid + "]. Scan LAN in a few seconds.";
                            Task.Delay(1800).ContinueWith(_ => dlg.Dispatcher.BeginInvoke(new Action(() => dlg.Close())));
                        }
                        else
                        {
                            btnSave.IsEnabled = true;
                            btnScan.IsEnabled = true;
                            lblSt.Foreground = Hex("#F87171");
                            lblSt.Text = "✕ " + err;
                        }
                    }));
                });
            };
            btnRow.Children.Add(btnCancel);
            btnRow.Children.Add(btnSave);
            sp.Children.Add(btnRow);
            dlg.Content = sp;

            Action doScan = () =>
            {
                btnScan.IsEnabled = false;
                lstAps.Items.Clear();
                apSsids.Clear();
                lblScanSt.Foreground = Hex("#FBBF24");
                lblScanSt.Text = isZh ? "正在命令 S3 扫描附近 2.4GHz Wi-Fi（约 2 秒）..." : "Scanning 2.4GHz Wi-Fi on S3 (~2s)...";
                Task.Run(() =>
                {
                    string err;
                    var aps = _app.ScanWifiOverUsb(uid, out err);
                    dlg.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        btnScan.IsEnabled = true;
                        if (!string.IsNullOrEmpty(err))
                        {
                            lblScanSt.Foreground = Hex("#F87171");
                            lblScanSt.Text = "✕ " + err;
                            return;
                        }
                        if (aps.Count == 0)
                        {
                            lblScanSt.Foreground = Hex("#94A3B8");
                            lblScanSt.Text = isZh ? "未扫描到 2.4GHz Wi-Fi，请点重新扫描" : "No 2.4GHz Wi-Fi found. Click Rescan.";
                            return;
                        }
                        lblScanSt.Foreground = Hex("#34D399");
                        lblScanSt.Text = isZh
                            ? string.Format("共发现 {0} 个 2.4GHz 热点，点击选择：", aps.Count)
                            : string.Format("Found {0} 2.4GHz network(s). Click to select:", aps.Count);
                        foreach (var ap in aps)
                        {
                            string s = ap[0];
                            int rssi = 0;
                            int.TryParse(ap[1], out rssi);
                            bool enc = (ap[2] != "0");
                            string sig = (rssi > -55) ? (isZh ? "极强" : "Strong")
                                       : (rssi > -70) ? (isZh ? "良好" : "Good")
                                       : (rssi > -82) ? (isZh ? "一般" : "Fair")
                                       : (isZh ? "较弱" : "Weak");
                            apSsids.Add(s);
                            lstAps.Items.Add(string.Format("{0} {1,-24}  {2} dBm ({3})", enc ? "🔒" : "🔓", s, rssi, sig));
                        }
                    }));
                });
            };

            btnScan.Click += (s, e) => doScan();
            dlg.Loaded += (s, e) => doScan();
            dlg.ShowDialog();
        }

        public void UpdateChipCapabilities(string chip, int uartCount)
        {
            bool isS3 = string.Equals(chip, "esp32s3", StringComparison.OrdinalIgnoreCase) || uartCount >= 3;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_u3Row != null) _u3Row.Visibility = isS3 ? Visibility.Visible : Visibility.Collapsed;
                if (_lblUartTitle != null)
                {
                    _lblUartTitle.Text = isS3
                        ? (I18n.CurrentLang == "zh" ? "三路高速硬件无线串口 — ESP32-S3（均支持最高 2.5 Mbps）" : "Triple High-Speed Hardware Wireless UART — ESP32-S3 (Up to 2.5 Mbps)")
                        : UT("sec_uart");
                }
                ConfigurePinsUiForChip(isS3);
            }));
        }

        public void UpdateUsbState(bool present, string comPort)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                int cnt = _app.UsbDevices.Count;
                if (_usbBadge != null)
                {
                    _usbBadge.Visibility = present ? Visibility.Visible : Visibility.Collapsed;
                    if (cnt > 1)
                        _lblUsbStatus.Text = string.Format("🔌 USB S3 ×{0} ({1})", cnt, comPort);
                    else
                        _lblUsbStatus.Text = string.IsNullOrEmpty(comPort)
                            ? "🔌 USB S3 CMSIS-DAP"
                            : ("🔌 USB S3 (" + comPort + ")");
                }
                RefreshActiveConnections();
            }));
        }

        private void ConfigurePinsUiForChip(bool isS3)
        {
            if (_pinsAreS3 == isS3 && _pinCombos[0] != null && _pinCombos[0].Items.Count > 0) return;
            _pinsAreS3 = isS3;
            int[] pool = isS3 ? _safeGpiosS3 : _safeGpiosC3;
            for (int i = 0; i < 9; i++)
            {
                if (_pinRows[i] != null)
                    _pinRows[i].Visibility = (i < 7 || isS3) ? Visibility.Visible : Visibility.Collapsed;
                if (_pinCombos[i] != null)
                {
                    _pinCombos[i].Items.Clear();
                    foreach (int gpio in pool) _pinCombos[i].Items.Add("GPIO " + gpio);
                    _pinCombos[i].SelectedIndex = 0;
                }
            }
        }

        private void UpdateWifiEditRowVisibility()
        {
            bool isUsb = (_app.ActiveTransport == "usb" && _app.UsbDevices.Count > 0);
            if (_btnWebConsole != null)
            {
                _btnWebConsole.IsEnabled = true;
                _btnWebConsole.Content = isUsb
                    ? (I18n.CurrentLang == "zh" ? "📶 USB 配网" : "USB Wi-Fi")
                    : UT("btn_web");
            }
            if (_lblConnFeedback != null && isUsb)
            {
                _lblConnFeedback.Foreground = Hex("#A5B4FC");
                _lblConnFeedback.Text = string.Format("✓ 当前使用 USB 通道 ({0}) — 硬件复位 (nRESET) / USB配网 / 烧录 / 离线上传 / 管脚修改均直走 USB",
                    string.IsNullOrEmpty(_app.UsbComPort) ? _app.ActiveUsbSerial : _app.UsbComPort);
            }
        }

        public void RefreshDeviceList()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_cmbDevices == null) return;
                _suppressDevEvents = true;
                _cmbDevices.Items.Clear();
                _dashDeviceTargets.Clear();
                int selIdx = -1;

                foreach (var u in _app.UsbDevices)
                {
                    string lbl = "[🔌 USB] " + u.DisplayLabel;
                    _dashDeviceTargets.Add(Tuple.Create(true, u.Serial ?? "", lbl));
                    _cmbDevices.Items.Add(lbl);
                    if (_app.ActiveTransport == "usb" && (string.IsNullOrEmpty(_app.ActiveUsbSerial) || _app.ActiveUsbSerial == u.Serial))
                        selIdx = _cmbDevices.Items.Count - 1;
                }
                for (int i = 0; i < _app.Devices.Count; i++)
                {
                    var d = _app.Devices[i];
                    string lbl = "[📶 Wi-Fi] " + d.DisplayLabel;
                    _dashDeviceTargets.Add(Tuple.Create(false, d.Ip ?? "", lbl));
                    _cmbDevices.Items.Add(lbl);
                    if (string.Equals(d.Ip, _app.DeviceIp, StringComparison.OrdinalIgnoreCase))
                    {
                        _txtDashName.Text = d.Name;
                        _txtDashIp.Text = d.Ip;
                        if (_app.ActiveTransport != "usb") selIdx = _cmbDevices.Items.Count - 1;
                    }
                }
                if (selIdx >= 0) _cmbDevices.SelectedIndex = selIdx;
                else if (_cmbDevices.Items.Count > 0) _cmbDevices.SelectedIndex = 0;
                else _txtDashIp.Text = _app.DeviceIp;
                _suppressDevEvents = false;
            }));
        }

        public void SyncFromAppState()
        {
            _suppressFlashEvents = true;
            _suppressSettingEvents = true;

            RefreshDeviceList();
            _txtFwFile.Text = _app.PyocdFile;
            _txtBaseAddr.Text = string.IsNullOrWhiteSpace(_app.PyocdBaseAddr) ? "0x08000000" : _app.PyocdBaseAddr;
            _txtReadAddr.Text = string.IsNullOrWhiteSpace(_app.PyocdReadAddr) ? "0x08000000" : _app.PyocdReadAddr;
            _cmbReadSize.Text = string.IsNullOrWhiteSpace(_app.PyocdReadSize) ? "0x20000 (128 KB)" : _app.PyocdReadSize;
            _txtReadFile.Text = string.IsNullOrWhiteSpace(_app.PyocdReadFile)
                ? System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "flash_dump.hex")
                : _app.PyocdReadFile;

            int fi = Array.IndexOf(_swdFreqVals, _app.PyocdFreq);
            _cmbSwdFreq.SelectedIndex = fi >= 0 ? fi : 2;
            _txtKeilRoot.Text = _app.KeilRootDir;
            _chkAutoStart.IsChecked = _app.IsAutoStartEnabled();
            _chkVendorFast.IsChecked = _app.VendorFastMode;
            string[] codes = { "en", "zh", "ru", "ja", "de", "es" };
            int li = Array.IndexOf(codes, I18n.CurrentLang);
            _cmbLang.SelectedIndex = li >= 0 ? li : 0;

            UpdateBaseAddrUi();
            UpdateModeButtons();
            UpdateChipCapabilities(_app.DeviceChip, _app.DeviceUartCount);
            UpdateUsbState(_app.UsbDapPresent, _app.UsbComPort);
            RefreshActiveConnections();

            _suppressSettingEvents = false;
            _suppressFlashEvents = false;
        }

        private void UpdateModeButtons()
        {
            bool isPyocd = (_app.WorkMode == "pyocd");
            bool gdbOn = _app.GdbServerEnabled;
            _btnModeKeil.Style = (Style)Resources[isPyocd ? "SecondaryBtn" : "PrimaryBtn"];
            _btnModePyocd.Style = (Style)Resources[isPyocd ? "PrimaryBtn" : "SecondaryBtn"];
            if (_btnToggleGdb != null)
            {
                _btnToggleGdb.Style = (Style)Resources[gdbOn ? "SuccessBtn" : "SecondaryBtn"];
                _btnToggleGdb.Content = gdbOn ? "GDB :3333 [ON]" : "GDB :3333 [OFF]";
            }
        }

        private void SwitchFlashTab(bool showRead)
        {
            _panelFlash.Visibility = showRead ? Visibility.Collapsed : Visibility.Visible;
            _panelRead.Visibility = showRead ? Visibility.Visible : Visibility.Collapsed;
            _btnTabFlash.Style = (Style)Resources[showRead ? "SecondaryBtn" : "PrimaryBtn"];
            _btnTabRead.Style = (Style)Resources[showRead ? "PrimaryBtn" : "SecondaryBtn"];
        }

        private void UpdateBaseAddrUi()
        {
            bool isBin = _txtFwFile.Text.Trim().Trim('"').EndsWith(".bin", StringComparison.OrdinalIgnoreCase);
            _txtBaseAddr.IsEnabled = isBin;
            _lblBaseHint.Text = isBin ? "Required for .bin (e.g. 0x08020000)" : "Auto from .hex/.elf (.bin only)";
        }

        private string GetSelectedPackPath()
        {
            int idx = _cmbPack.SelectedIndex;
            if (idx >= 0 && idx < _packPaths.Count && _cmbPack.Text == _packLabels[idx])
                return _packPaths[idx];
            string txt = _cmbPack.Text.Trim().Trim('"');
            return txt.StartsWith("(") ? "" : txt;
        }

        private int GetSelectedSwdFreq()
        {
            int idx = (_cmbSwdFreq != null) ? _cmbSwdFreq.SelectedIndex : -1;
            return (idx >= 0 && idx < _swdFreqVals.Length) ? _swdFreqVals[idx] : 10000000;
        }

        private void SaveFlashUiState()
        {
            if (_suppressFlashEvents) return;
            _app.UpdatePyocdConfig(
                _txtFwFile.Text.Trim().Trim('"'),
                GetSelectedPackPath(),
                _cmbTarget.Text.Trim(),
                _txtBaseAddr.Text.Trim(),
                _txtReadAddr.Text.Trim(),
                _cmbReadSize.Text.Trim(),
                _txtReadFile.Text.Trim().Trim('"'),
                GetSelectedSwdFreq());
        }

        private void SelectCustomPack(string path)
        {
            int idx = _packPaths.FindIndex(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            _suppressFlashEvents = true;
            if (idx < 0)
            {
                string lbl = System.IO.Path.GetFileName(path);
                _packLabels.Add(lbl);
                _packPaths.Add(path);
                _cmbPack.Items.Add(lbl);
                idx = _packPaths.Count - 1;
            }
            _cmbPack.SelectedIndex = idx;
            _suppressFlashEvents = false;
            SaveFlashUiState();
            LoadTargetsForPackAsync(path, false);
        }

        private void PopulatePacksAsync()
        {
            string keilDir = _app.KeilRootDir;
            Task.Run(() =>
            {
                var scanned = (!string.IsNullOrWhiteSpace(keilDir) && Directory.Exists(keilDir))
                    ? _app.RunPyocdHelper(string.Format("scan-keil \"{0}\"", keilDir))
                    : new List<string>();

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _suppressFlashEvents = true;
                    _packLabels.Clear();
                    _packPaths.Clear();
                    _cmbPack.Items.Clear();

                    _packLabels.Add("(Built-in pyOCD Targets)");
                    _packPaths.Add("");
                    _cmbPack.Items.Add(_packLabels[0]);

                    foreach (string line in scanned)
                    {
                        string[] parts = line.Split(new[] { '|' }, 2);
                        if (parts.Length == 2)
                        {
                            string lbl = "[Keil] " + parts[0];
                            _packLabels.Add(lbl);
                            _packPaths.Add(parts[1]);
                            _cmbPack.Items.Add(lbl);
                        }
                    }

                    int selIdx = 0;
                    if (!string.IsNullOrWhiteSpace(_app.PyocdPack))
                    {
                        int found = _packPaths.FindIndex(p => string.Equals(p, _app.PyocdPack, StringComparison.OrdinalIgnoreCase));
                        if (found >= 0) selIdx = found;
                        else
                        {
                            string lbl = System.IO.Path.GetFileName(_app.PyocdPack);
                            _packLabels.Add(lbl);
                            _packPaths.Add(_app.PyocdPack);
                            _cmbPack.Items.Add(lbl);
                            selIdx = _packPaths.Count - 1;
                        }
                    }
                    _cmbPack.SelectedIndex = selIdx;
                    _suppressFlashEvents = false;
                    LoadTargetsForPackAsync(_packPaths[selIdx], true);
                }));
            });
        }

        private void LoadTargetsForPackAsync(string packPath, bool keepSavedTarget)
        {
            string[] builtin = { "stm32h743xx", "stm32h750xx", "stm32f407vg", "stm32f103rc", "stm32g431cb", "stm32f429zi", "cortex_m" };
            if (string.IsNullOrWhiteSpace(packPath))
            {
                _suppressFlashEvents = true;
                _cmbTarget.Items.Clear();
                foreach (string b in builtin) _cmbTarget.Items.Add(b);
                _lblPackInfo.Text = "Built-in targets";
                if (keepSavedTarget && !string.IsNullOrWhiteSpace(_app.PyocdTarget))
                    _cmbTarget.Text = _app.PyocdTarget;
                else
                    _cmbTarget.SelectedIndex = 0;
                _suppressFlashEvents = false;
                return;
            }

            _lblPackInfo.Text = "Loading MCUs...";
            _cmbTarget.IsEnabled = false;
            Task.Run(() =>
            {
                var devs = _app.RunPyocdHelper(string.Format("list-pack \"{0}\"", packPath));
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _suppressFlashEvents = true;
                    _cmbTarget.Items.Clear();
                    if (devs.Count > 0)
                    {
                        foreach (string d in devs) _cmbTarget.Items.Add(d);
                        _lblPackInfo.Text = devs.Count + " MCU(s)";
                        if (keepSavedTarget && devs.Contains(_app.PyocdTarget))
                            _cmbTarget.Text = _app.PyocdTarget;
                        else
                            _cmbTarget.SelectedIndex = 0;
                    }
                    else
                    {
                        foreach (string b in builtin) _cmbTarget.Items.Add(b);
                        _lblPackInfo.Text = "No devices found";
                    }
                    _cmbTarget.IsEnabled = true;
                    _suppressFlashEvents = false;
                    SaveFlashUiState();
                }));
            });
        }

        private void SetFlashBusy(bool busy)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _btnDoFlash.IsEnabled = !busy;
                _btnDoRead.IsEnabled = !busy;
                _btnDoConvert.IsEnabled = !busy;
                _btnDoClone.IsEnabled = !busy;
                _btnChipErase.IsEnabled = !busy;
                _btnLockRdp.IsEnabled = !busy;
                _btnUnlockRdp.IsEnabled = !busy;
            }));
        }

        private void AppendLog(string line)
        {
            if (line.StartsWith("ERASE_PROGRESS:"))
            {
                int pct;
                if (int.TryParse(line.Substring(15).Trim(), out pct))
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        int v = Math.Max(0, Math.Min(100, pct));
                        _pbErase.Value = v;
                        _lblErasePct.Text = v + "%";
                    }));
                }
                return;
            }
            if (line.StartsWith("PROG_PROGRESS:") || line.StartsWith("PROGRESS:"))
            {
                int idx = line.IndexOf(':');
                int pct;
                if (idx >= 0 && int.TryParse(line.Substring(idx + 1).Trim(), out pct))
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        int v = Math.Max(0, Math.Min(100, pct));
                        _pbProg.Value = v;
                        _lblProgPct.Text = v + "%";
                    }));
                }
                return;
            }
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _txtLog.AppendText(line + "\r\n");
                _txtLog.ScrollToEnd();
            }));
        }

        private void RunPyocdAction(string pyArgs, string banner, bool needsTargetBus)
        {
            SetFlashBusy(true);
            _pbErase.Value = 0;
            _lblErasePct.Text = "0%";
            _pbProg.Value = 0;
            _lblProgPct.Text = "0%";
            _txtLog.Clear();
            _app.RunPyocdTask(pyArgs, banner, needsTargetBus, AppendLog, () => SetFlashBusy(false));
        }

        private string GetPackArg()
        {
            string pk = GetSelectedPackPath();
            if (!string.IsNullOrWhiteSpace(pk) && (File.Exists(pk) || Directory.Exists(pk)))
                return string.Format(" --pack \"{0}\"", pk);
            return "";
        }

        private string GetLinkArg()
        {
            if (_cmbTransport != null && _cmbTransport.SelectedIndex == 1)
            {
                string uid = _app.ActiveUsbSerial;
                return string.IsNullOrWhiteSpace(uid) ? "--usb" : ("--usb --uid " + uid);
            }
            return "--ip " + _app.DeviceIp;
        }

        private void ExecuteFlash(string fw, string baseAddrStr, string banner)
        {
            SaveFlashUiState();
            if (!File.Exists(fw))
            {
                MessageBox.Show("Firmware file not found:\n" + fw, banner, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            string tgt = string.IsNullOrWhiteSpace(_cmbTarget.Text) ? "cortex_m" : _cmbTarget.Text.Trim();
            string baseArg = "";
            if (fw.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
            {
                uint addr;
                if (!TrayApp.TryParseHexOrDec(baseAddrStr, out addr))
                {
                    MessageBox.Show("Invalid .bin start address: " + baseAddrStr + "\nExample: 0x08020000", banner, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                baseArg = string.Format(" --base-address 0x{0:X8}", addr);
            }
            string script = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "c3_pyocd.py");
            string pyArgs = string.Format("-u \"{0}\" flash \"{1}\" {2} -t {3} -f {4}{5}{6}",
                script, fw, GetLinkArg(), tgt, GetSelectedSwdFreq(), baseArg, GetPackArg());
            RunPyocdAction(pyArgs, banner, _cmbTransport == null || _cmbTransport.SelectedIndex == 0);
        }

        private void ExecuteChipErase()
        {
            SaveFlashUiState();
            if (MessageBox.Show(UT("erase_confirm"), UT("btn_erase"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
            string tgt = string.IsNullOrWhiteSpace(_cmbTarget.Text) ? "stm32h743xx" : _cmbTarget.Text.Trim();
            string script = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "c3_pyocd.py");
            string pyArgs = string.Format("-u \"{0}\" erase {1} -t {2} -f {3}{4}",
                script, GetLinkArg(), tgt, GetSelectedSwdFreq(), GetPackArg());
            RunPyocdAction(pyArgs, "CHIP ERASE", _cmbTransport == null || _cmbTransport.SelectedIndex == 0);
        }

        private void ExecuteLockRdp()
        {
            SaveFlashUiState();
            if (MessageBox.Show(UT("lock_confirm"), UT("btn_lock"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
            string tgt = string.IsNullOrWhiteSpace(_cmbTarget.Text) ? "stm32h743xx" : _cmbTarget.Text.Trim();
            string script = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "c3_pyocd.py");
            string pyArgs = string.Format("-u \"{0}\" lock {1} -t {2} -f {3}{4}",
                script, GetLinkArg(), tgt, GetSelectedSwdFreq(), GetPackArg());
            RunPyocdAction(pyArgs, "LOCK RDP", _cmbTransport == null || _cmbTransport.SelectedIndex == 0);
        }

        private void ExecuteUnlockRdp()
        {
            SaveFlashUiState();
            if (MessageBox.Show(UT("unlock_confirm"), UT("btn_unlock"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
            string tgt = string.IsNullOrWhiteSpace(_cmbTarget.Text) ? "stm32h743xx" : _cmbTarget.Text.Trim();
            string script = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "c3_pyocd.py");
            string pyArgs = string.Format("-u \"{0}\" unlock {1} -t {2} -f {3}{4}",
                script, GetLinkArg(), tgt, GetSelectedSwdFreq(), GetPackArg());
            RunPyocdAction(pyArgs, "UNLOCK RDP", _cmbTransport == null || _cmbTransport.SelectedIndex == 0);
        }

        private void ExecuteReadFlash()
        {
            SaveFlashUiState();
            string outFile = _txtReadFile.Text.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(outFile))
            {
                MessageBox.Show("Please specify an output .hex or .bin file.", "Read Flash", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            uint startAddr, readSize;
            if (!TrayApp.TryParseHexOrDec(_txtReadAddr.Text, out startAddr))
            {
                MessageBox.Show("Invalid Start Addr: " + _txtReadAddr.Text, "Read Flash", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!TrayApp.TryParseHexOrDec(_cmbReadSize.Text, out readSize) || readSize == 0)
            {
                MessageBox.Show("Invalid Size: " + _cmbReadSize.Text, "Read Flash", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            string tgt = string.IsNullOrWhiteSpace(_cmbTarget.Text) ? "cortex_m" : _cmbTarget.Text.Trim();
            string script = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "c3_pyocd.py");
            string pyArgs = string.Format("-u \"{0}\" read \"{1}\" {2} -t {3} -f {4} --addr 0x{5:X8} --size 0x{6:X}{7}",
                script, outFile, GetLinkArg(), tgt, GetSelectedSwdFreq(), startAddr, readSize, GetPackArg());
            RunPyocdAction(pyArgs, "READ FLASH", _cmbTransport == null || _cmbTransport.SelectedIndex == 0);
        }

        private void ExecuteConvert()
        {
            SaveFlashUiState();
            string inFile = _txtReadFile.Text.Trim().Trim('"');
            if (!File.Exists(inFile))
            {
                MessageBox.Show("Please Read Flash first (file not found):\n" + inFile, "Export", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            bool inIsHex = inFile.EndsWith(".hex", StringComparison.OrdinalIgnoreCase);
            using (var sfd = new WinForms.SaveFileDialog())
            {
                sfd.Filter = inIsHex ? "Raw Binary (*.bin)|*.bin|Intel HEX (*.hex)|*.hex"
                                     : "Intel HEX (*.hex)|*.hex|Raw Binary (*.bin)|*.bin";
                sfd.FileName = System.IO.Path.ChangeExtension(System.IO.Path.GetFileName(inFile), inIsHex ? ".bin" : ".hex");
                sfd.InitialDirectory = System.IO.Path.GetDirectoryName(inFile);
                if (sfd.ShowDialog() != WinForms.DialogResult.OK) return;

                uint baseAddr = 0x08000000;
                TrayApp.TryParseHexOrDec(_txtReadAddr.Text, out baseAddr);
                string script = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "c3_pyocd.py");
                string pyArgs = string.Format("-u \"{0}\" convert \"{1}\" \"{2}\" --base-address 0x{3:X8}",
                    script, inFile, sfd.FileName, baseAddr);
                RunPyocdAction(pyArgs, "EXPORT", false);
            }
        }

        private void RefreshPinDeviceList(bool preferActive)
        {
            if (_cmbPinDevice == null) return;
            _suppressPinDevEvents = true;
            string prevKey = null;
            int prevIdx = _cmbPinDevice.SelectedIndex;
            if (!preferActive && prevIdx >= 0 && prevIdx < _pinDeviceTargets.Count)
                prevKey = (_pinDeviceTargets[prevIdx].Item1 ? "usb:" : "wifi:") + _pinDeviceTargets[prevIdx].Item2;

            _pinDeviceTargets.Clear();
            _cmbPinDevice.Items.Clear();

            foreach (var u in _app.UsbDevices)
            {
                string lbl = string.Format("[🔌 USB] {0}", u.DisplayLabel);
                _pinDeviceTargets.Add(Tuple.Create(true, u.Serial ?? "", lbl));
                _cmbPinDevice.Items.Add(lbl);
            }
            foreach (var d in _app.Devices)
            {
                string lbl = string.Format("[📶 Wi-Fi] {0}", d.DisplayLabel);
                _pinDeviceTargets.Add(Tuple.Create(false, d.Ip ?? "", lbl));
                _cmbPinDevice.Items.Add(lbl);
            }

            int selIdx = 0;
            if (preferActive)
            {
                if (_app.ActiveTransport == "usb" && _app.UsbDevices.Count > 0)
                {
                    int idx = _pinDeviceTargets.FindIndex(t => t.Item1 && (string.IsNullOrEmpty(_app.ActiveUsbSerial) || t.Item2 == _app.ActiveUsbSerial));
                    if (idx >= 0) selIdx = idx;
                }
                else
                {
                    int idx = _pinDeviceTargets.FindIndex(t => !t.Item1 && string.Equals(t.Item2, _app.DeviceIp, StringComparison.OrdinalIgnoreCase));
                    if (idx >= 0) selIdx = idx;
                }
            }
            else if (prevKey != null)
            {
                int idx = _pinDeviceTargets.FindIndex(t => ((t.Item1 ? "usb:" : "wifi:") + t.Item2) == prevKey);
                if (idx >= 0) selIdx = idx;
            }
            if (_cmbPinDevice.Items.Count > 0) _cmbPinDevice.SelectedIndex = selIdx;
            _suppressPinDevEvents = false;
        }

        private void LoadPinsFromDeviceAsync()
        {
            if (_pinDeviceTargets.Count == 0) RefreshPinDeviceList(true);
            int sel = (_cmbPinDevice != null) ? _cmbPinDevice.SelectedIndex : -1;
            if (sel < 0 || sel >= _pinDeviceTargets.Count)
            {
                _lblPinStatus.Text = "No device selected.";
                return;
            }
            var target = _pinDeviceTargets[sel];
            bool isUsb = target.Item1;
            string idOrIp = target.Item2;
            string label = target.Item3;
            if (isUsb) ConfigurePinsUiForChip(true);

            _lblPinStatus.Foreground = Hex("#FBBF24");
            _lblPinStatus.Text = "Reading active pins from " + label + "...";
            Task.Run(() =>
            {
                int[] vals;
                string chip;
                string err;
                bool ok = isUsb
                    ? _app.FetchPinsFromUsb(idOrIp, out vals, out chip, out err)
                    : _app.FetchPinsFromWifiDevice(idOrIp, out vals, out chip, out err);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!ok)
                    {
                        _lblPinStatus.Foreground = Hex("#F87171");
                        _lblPinStatus.Text = "Read failed: " + err;
                        return;
                    }
                    bool isS3 = string.Equals(chip, "esp32s3", StringComparison.OrdinalIgnoreCase) && vals.Length >= 9;
                    ConfigurePinsUiForChip(isS3);
                    int[] pool = isS3 ? _safeGpiosS3 : _safeGpiosC3;
                    int count = isS3 ? 9 : 7;
                    for (int i = 0; i < count; i++)
                    {
                        int idx = Array.IndexOf(pool, vals[i]);
                        if (idx >= 0) _pinCombos[i].SelectedIndex = idx;
                    }
                    _lblPinStatus.Foreground = Hex("#34D399");
                    _lblPinStatus.Text = string.Format("✓ Loaded live {0} pins from {1}", isS3 ? "ESP32-S3 (9)" : "ESP32-C3 (7)", label);
                }));
            });
        }

        private void SavePinsToDevice()
        {
            int sel = (_cmbPinDevice != null) ? _cmbPinDevice.SelectedIndex : -1;
            if (sel < 0 || sel >= _pinDeviceTargets.Count) return;
            var target = _pinDeviceTargets[sel];
            bool isUsb = target.Item1;
            string idOrIp = target.Item2;
            string label = target.Item3;

            int count = _pinsAreS3 ? 9 : 7;
            int[] pool = _pinsAreS3 ? _safeGpiosS3 : _safeGpiosC3;
            int[] chosen = new int[count];
            var seen = new HashSet<int>();
            for (int i = 0; i < count; i++)
            {
                int gpio = pool[_pinCombos[i].SelectedIndex];
                if (!seen.Add(gpio))
                {
                    MessageBox.Show("Pin conflict: GPIO " + gpio + " assigned to multiple functions!", "GPIO Pins", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                chosen[i] = gpio;
            }
            _lblPinStatus.Foreground = Hex("#FBBF24");
            _lblPinStatus.Text = "Saving pins & rebooting " + label + "...";
            Task.Run(() =>
            {
                string err;
                bool ok = isUsb
                    ? _app.SavePinsToUsb(idOrIp, chosen, out err)
                    : _app.SavePinsToWifiDevice(idOrIp, chosen, out err);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _lblPinStatus.Foreground = ok ? Hex("#34D399") : Hex("#F87171");
                    _lblPinStatus.Text = ok ? ("✓ Saved! " + label + " is rebooting with new pins...") : ("Save failed: " + err);
                }));
            });
        }
    }
}
