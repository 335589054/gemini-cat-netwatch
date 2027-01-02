using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace GeminiNetWatch
{
    public class MonitorConfig
    {
        public int port = 8787;
        public int intervalSeconds = 15;
        public int timeoutMs = 5000;
        public int minPassRatePercent = 60;
        public int passRateWindow = 5;
        public string pingHost = "8.8.8.8";
        public string secondaryPingHost = "1.1.1.1";
        public string geminiApiUrl = "https://generativelanguage.googleapis.com/v1beta/models";
        public string geminiWebUrl = "https://gemini.google.com/";
        public string googleCheckUrl = "https://www.google.com/generate_204";
        public string proxyMode = "auto"; // auto | custom | direct
        public string customProxy = "";
        public string geminiRule = "api_only"; // api_only | both | any
        public bool notifyEnabled = true;
        public string notifyMode = "pet"; // pet | pet_toast | toast_only (legacy: toast | popup | both)
        public bool notifyOnRecovery = true;
        public bool notifyOnIpChange = false;
        public bool soundEnabled = true;
        public int failureThreshold = 1;

        // Desktop Pet & Persistent Bubble settings
        public bool petEnabled = true;
        public bool petAlwaysOnTop = true;
        public bool petEdgeCling = true;
        public bool petAutoRoam = true;
        public double petScale = 1.0;
        public double petOpacity = 1.0;
        public double petBubbleOpacity = 0.94;
        public bool petBubbleEnabled = true;
        public bool petBubbleMinimalMode = false;
        public string theme = "dark"; // dark | light
        public bool petBubbleShowCpu = true;
        public bool petBubbleShowGpu = true;
        public bool petBubbleShowRam = false;
        public bool petBubbleShowGemini = true;
        public bool petBubbleShowApiMs = true;
        public bool petBubbleShowPingMs = false;
        public bool petBubbleShowIp = false;
        public bool petBubbleShowPassRate = false;
        public bool petClickSoundEnabled = true;
        public bool autoStartEnabled = false;
        public int petPosX = -1;
        public int petPosY = -1;
        // Per-state relative offsets (keys: "top" | "bottom" | "left" | "right" | "float"; absent key = use default)
        public Dictionary<string, RelativeOffset> petBubbleOffsets = new Dictionary<string, RelativeOffset>();
        public Dictionary<string, RelativeOffset> petDialogOffsets = new Dictionary<string, RelativeOffset>();

        // Multi-target / custom IP monitoring profiles
        public string activeProfileId = "gemini";
        public List<MonitorTargetProfile> monitorProfiles = null;

        public static List<MonitorTargetProfile> CreateDefaultProfiles()
        {
            return new List<MonitorTargetProfile>
            {
                new MonitorTargetProfile { id = "gemini", name = "Gemini 服务", type = "gemini", target = "https://generativelanguage.googleapis.com/v1beta/models", useProxy = "inherit" },
                new MonitorTargetProfile { id = "cf_1111", name = "Cloudflare 1.1.1.1", type = "icmp", target = "1.1.1.1", useProxy = "direct" },
                new MonitorTargetProfile { id = "google_8888", name = "Google 8.8.8.8", type = "icmp", target = "8.8.8.8", useProxy = "direct" },
                new MonitorTargetProfile { id = "ali_223", name = "国内 223.5.5.5", type = "icmp", target = "223.5.5.5", useProxy = "direct" },
                new MonitorTargetProfile { id = "github_https", name = "GitHub API", type = "http", target = "https://api.github.com", useProxy = "inherit" }
            };
        }
    }

    public class RelativeOffset
    {
        public int dx = 0;
        public int dy = 0;
    }

    public class MonitorTargetProfile
    {
        public string id = "";
        public string name = "";
        public string type = "icmp"; // gemini | icmp | tcp | http
        public string target = "";
        public string useProxy = "inherit"; // inherit | direct
    }

    public class SystemMetrics
    {
        public double cpuPercent = 0;
        public double gpuPercent = 0;
        public string gpuName = "";
        public double ramPercent = 0;
        public double ramUsedGb = 0;
        public double ramTotalGb = 0;
        public string updatedAt = "";
    }

    public class SystemMetricsCollector : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct FILETIME
        {
            public uint dwLowDateTime;
            public uint dwHighDateTime;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private class MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
            public MEMORYSTATUSEX()
            {
                dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PDH_FMT_COUNTERVALUE_ITEM_DOUBLE
        {
            public IntPtr szName;
            public uint CStatus;
            public double doubleValue;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemTimes(out FILETIME idleTime, out FILETIME kernelTime, out FILETIME userTime);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhOpenQuery(string szDataSource, IntPtr dwUserData, out IntPtr phQuery);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhAddEnglishCounterW(IntPtr hQuery, string szFullCounterPath, IntPtr dwUserData, out IntPtr phCounter);

        [DllImport("pdh.dll")]
        private static extern uint PdhCollectQueryData(IntPtr hQuery);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhGetFormattedCounterArrayW(IntPtr hCounter, uint dwFormat, ref uint lpdwBufferSize, ref uint lpdwItemCount, IntPtr itemBuffer);

        [DllImport("pdh.dll")]
        private static extern uint PdhCloseQuery(IntPtr hQuery);

        private const uint PDH_FMT_DOUBLE = 0x00000200;
        private const uint PDH_MORE_DATA = 0x800007D2;

        private readonly object _lock = new object();
        private ulong _prevIdle = 0;
        private ulong _prevKernel = 0;
        private ulong _prevUser = 0;
        private bool _hasPrevCpu = false;

        private IntPtr _pdhQuery = IntPtr.Zero;
        private IntPtr _gpuCounter = IntPtr.Zero;
        private bool _pdhPrimed = false;
        private DateTime _pdhCreatedAt = DateTime.MinValue;
        private string _gpuName = "";

        private SystemMetrics _latest = new SystemMetrics();

        public SystemMetricsCollector()
        {
            _gpuName = DetectGpuName();
            SampleCpuInternal();
            InitPdhQuery();
        }

        public SystemMetrics GetSnapshot()
        {
            lock (_lock)
            {
                return new SystemMetrics
                {
                    cpuPercent = _latest.cpuPercent,
                    gpuPercent = _latest.gpuPercent,
                    gpuName = _latest.gpuName,
                    ramPercent = _latest.ramPercent,
                    ramUsedGb = _latest.ramUsedGb,
                    ramTotalGb = _latest.ramTotalGb,
                    updatedAt = _latest.updatedAt
                };
            }
        }

        public void Collect()
        {
            double cpu = SampleCpuInternal();
            double gpu = SampleGpuInternal();
            double ramPct = 0, ramUsed = 0, ramTotal = 0;
            SampleMemoryInternal(out ramPct, out ramUsed, out ramTotal);

            lock (_lock)
            {
                _latest.cpuPercent = Math.Round(cpu, 1);
                _latest.gpuPercent = Math.Round(gpu, 1);
                _latest.gpuName = _gpuName;
                _latest.ramPercent = Math.Round(ramPct, 1);
                _latest.ramUsedGb = Math.Round(ramUsed, 1);
                _latest.ramTotalGb = Math.Round(ramTotal, 1);
                _latest.updatedAt = DateTime.Now.ToString("HH:mm:ss");
            }
        }

        private static ulong ToUInt64(FILETIME ft)
        {
            return ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime;
        }

        private double SampleCpuInternal()
        {
            FILETIME idleFt, kernelFt, userFt;
            if (!GetSystemTimes(out idleFt, out kernelFt, out userFt)) return 0;
            ulong idle = ToUInt64(idleFt);
            ulong kernel = ToUInt64(kernelFt);
            ulong user = ToUInt64(userFt);

            if (!_hasPrevCpu)
            {
                _prevIdle = idle;
                _prevKernel = kernel;
                _prevUser = user;
                _hasPrevCpu = true;
                return 0;
            }

            ulong idleDiff = idle >= _prevIdle ? (idle - _prevIdle) : 0;
            ulong kernelDiff = kernel >= _prevKernel ? (kernel - _prevKernel) : 0;
            ulong userDiff = user >= _prevUser ? (user - _prevUser) : 0;

            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;

            ulong total = kernelDiff + userDiff;
            if (total == 0) return 0;
            double busy = total > idleDiff ? (double)(total - idleDiff) : 0.0;
            double pct = (busy * 100.0) / total;
            if (pct < 0) pct = 0;
            if (pct > 100) pct = 100;
            return pct;
        }

        private static void SampleMemoryInternal(out double pct, out double usedGb, out double totalGb)
        {
            pct = 0; usedGb = 0; totalGb = 0;
            try
            {
                var ms = new MEMORYSTATUSEX();
                if (GlobalMemoryStatusEx(ms) && ms.ullTotalPhys > 0)
                {
                    totalGb = ms.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
                    usedGb = (ms.ullTotalPhys - ms.ullAvailPhys) / (1024.0 * 1024.0 * 1024.0);
                    pct = (usedGb / totalGb) * 100.0;
                }
            }
            catch { }
        }

        private void InitPdhQuery()
        {
            ClosePdhQuery();
            try
            {
                IntPtr q, c;
                if (PdhOpenQuery(null, IntPtr.Zero, out q) == 0)
                {
                    if (PdhAddEnglishCounterW(q, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out c) == 0)
                    {
                        _pdhQuery = q;
                        _gpuCounter = c;
                        _pdhCreatedAt = DateTime.Now;
                        _pdhPrimed = (PdhCollectQueryData(_pdhQuery) == 0);
                        return;
                    }
                    PdhCloseQuery(q);
                }
            }
            catch { }
        }

        private void ClosePdhQuery()
        {
            if (_pdhQuery != IntPtr.Zero)
            {
                try { PdhCloseQuery(_pdhQuery); } catch { }
                _pdhQuery = IntPtr.Zero;
                _gpuCounter = IntPtr.Zero;
                _pdhPrimed = false;
            }
        }

        private double SampleGpuInternal()
        {
            try
            {
                // Periodically refresh wildcard query so newly launched GPU processes are captured
                if (_pdhQuery == IntPtr.Zero || (DateTime.Now - _pdhCreatedAt).TotalSeconds >= 20)
                {
                    double cached = _latest.gpuPercent;
                    InitPdhQuery();
                    return cached;
                }

                if (PdhCollectQueryData(_pdhQuery) != 0)
                {
                    InitPdhQuery();
                    return _latest.gpuPercent;
                }
                if (!_pdhPrimed)
                {
                    _pdhPrimed = true;
                    return 0;
                }

                uint bufSize = 0;
                uint itemCount = 0;
                uint st = PdhGetFormattedCounterArrayW(_gpuCounter, PDH_FMT_DOUBLE, ref bufSize, ref itemCount, IntPtr.Zero);
                if (st != PDH_MORE_DATA || bufSize == 0 || itemCount == 0)
                {
                    return 0;
                }

                IntPtr buf = Marshal.AllocHGlobal((int)bufSize);
                try
                {
                    st = PdhGetFormattedCounterArrayW(_gpuCounter, PDH_FMT_DOUBLE, ref bufSize, ref itemCount, buf);
                    if (st != 0) return 0;

                    int itemSize = Marshal.SizeOf(typeof(PDH_FMT_COUNTERVALUE_ITEM_DOUBLE));
                    var engineSums = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

                    for (int i = 0; i < (int)itemCount; i++)
                    {
                        IntPtr ptr = new IntPtr(buf.ToInt64() + (long)i * itemSize);
                        var item = (PDH_FMT_COUNTERVALUE_ITEM_DOUBLE)Marshal.PtrToStructure(ptr, typeof(PDH_FMT_COUNTERVALUE_ITEM_DOUBLE));
                        if (item.CStatus != 0) continue;
                        double val = item.doubleValue;
                        if (double.IsNaN(val) || double.IsInfinity(val) || val <= 0) continue;

                        string name = item.szName != IntPtr.Zero ? (Marshal.PtrToStringUni(item.szName) ?? "") : "";
                        // Strip pid_XXXX_ prefix so utilization sums per physical GPU engine (matching Task Manager)
                        string engineKey = name;
                        int luidIdx = name.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
                        if (luidIdx >= 0) engineKey = name.Substring(luidIdx);

                        double prev;
                        engineSums.TryGetValue(engineKey, out prev);
                        engineSums[engineKey] = prev + val;
                    }

                    double maxEng = 0;
                    foreach (var kv in engineSums)
                    {
                        if (kv.Value > maxEng) maxEng = kv.Value;
                    }
                    if (maxEng < 0) maxEng = 0;
                    if (maxEng > 100) maxEng = 100;
                    return maxEng;
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
            catch
            {
                return 0;
            }
        }

        private static string DetectGpuName()
        {
            string fallback = "";
            try
            {
                using (var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                {
                    if (cls != null)
                    {
                        foreach (string sub in cls.GetSubKeyNames())
                        {
                            if (sub.Length != 4) continue;
                            using (var k = cls.OpenSubKey(sub))
                            {
                                if (k == null) continue;
                                string desc = k.GetValue("DriverDesc") as string;
                                if (string.IsNullOrWhiteSpace(desc)) continue;
                                string low = desc.ToLowerInvariant();
                                if (low.Contains("virtual") || low.Contains("basic display") || low.Contains("gameviewer") || low.Contains("parsec"))
                                {
                                    if (string.IsNullOrEmpty(fallback)) fallback = desc;
                                    continue;
                                }
                                if (low.Contains("nvidia") || low.Contains("rtx") || low.Contains("gtx") || low.Contains("radeon"))
                                {
                                    return desc;
                                }
                                if (string.IsNullOrEmpty(fallback)) fallback = desc;
                            }
                        }
                    }
                }
            }
            catch { }
            return fallback;
        }

        public void Dispose()
        {
            ClosePdhQuery();
        }
    }

    public class AlertEvent
    {
        public string id;
        public string level; // error | warning | info | success
        public string title;
        public string message;
        public string mode; // toast | popup | both
        public bool playSound;
        public string timestamp;
    }

    public class ProbeResult
    {
        public string key;
        public string name;
        public string target;
        public string type; // https | icmp
        public bool ok;
        public bool regionBlocked;
        public int statusCode;
        public long latencyMs;
        public string statusText;
        public string error;
        public string checkedAt;
    }

    public class IpInfo
    {
        public string ip = "";
        public string country = "";
        public string countryCode = "";
        public string region = "";
        public string city = "";
        public string isp = "";
        public string org = "";
        public string asn = "";
        public string provider = "";
        public string updatedAt = "";
        public bool changed = false;
        public string previousIp = "";
        public string error = "";
    }

    public class NetworkInfo
    {
        public List<string> localIps = new List<string>();
        public List<string> activeAdapters = new List<string>();
        public bool tunDetected = false;
        public string effectiveProxy = "";
        public string proxySource = "direct"; // registry | env | custom | direct | registry_pac
        public string proxyNotice = "";
    }

    public class HistoryPoint
    {
        public string t;
        public long ts;
        public bool geminiOk;
        public bool apiOk;
        public bool webOk;
        public bool googleOk;
        public bool pingOk;
        public long apiMs;
        public long webMs;
        public long googleMs;
        public long pingMs;
        public string ip;
        public string targetName;
        public string summary;
    }

    public class EventLogEntry
    {
        public string id;
        public string time;
        public long ts;
        public string level; // ok | warn | error | info | alert
        public string category; // probe | alert | ip | system
        public string message;
        public string detail;
    }

    public class ProxyResolution
    {
        public IWebProxy WebProxy;
        public string EffectiveProxy = "";
        public string Source = "direct";
        public string Notice = "";
    }

    public class MonitorEngine : IDisposable
    {
        private readonly string _baseDir;
        private readonly string _publicDir;
        private readonly string _configPath;
        private readonly object _stateLock = new object();
        private readonly object _probeLock = new object();

        private static JavaScriptSerializer CreateJson()
        {
            return new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
        }

        private TcpListener _listener;
        private Thread _httpThread;
        private Thread _monitorThread;
        private Thread _metricsThread;
        private SystemMetricsCollector _metricsCollector;
        private volatile bool _running = false;
        private volatile bool _paused = false;
        private volatile bool _checking = false;
        private volatile bool _manualCheckRequested = false;
        private volatile bool _manualIpRefreshRequested = false;
        private int _ipLookupInFlight = 0;
        private long _profileGeneration = 0;

        private readonly AutoResetEvent _wakeSignal = new AutoResetEvent(false);
        public readonly ConcurrentQueue<AlertEvent> AlertQueue = new ConcurrentQueue<AlertEvent>();
        public readonly AutoResetEvent AlertSignal = new AutoResetEvent(false);
        public event Action<MonitorConfig> ConfigChanged;
        public event Action WakePetRequested;
        public Func<bool> WakePetHandler;
        public volatile string CurrentPetState = "float";
        private const string AutoStartRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AutoStartRegName = "GeminiNetWatchPet";

        private MonitorConfig _config = new MonitorConfig();
        private int _actualPort = 8787;
        private DateTime _startedAt = DateTime.Now;
        private DateTime _lastCheckAt = DateTime.MinValue;
        private DateTime _nextCheckAt = DateTime.Now;
        private DateTime _lastIpCheckAt = DateTime.MinValue;
        private DateTime _lastAlertSentAt = DateTime.MinValue;
        private DateTime _downSince = DateTime.MinValue;
        private string _lastAlertMessage = "";
        private string _lastNotifyTitle = "";
        private string _lastNotifyLevel = "";
        private int _totalAlerts = 0;
        private int _notifySeq = 0;

        private string _overallStatus = "checking"; // ok | degraded | down | checking
        private bool _geminiAccessible = false;
        private bool _hasCompletedFirstCheck = false;
        private bool _wasInAlertState = false;
        private bool _isRetrying = false;
        private int _consecutiveFailures = 0;
        private int _totalChecks = 0;
        private int _geminiOkChecks = 0;
        private string _lastProxySignature = "";
        private readonly Queue<bool> _alertWindow = new Queue<bool>();

        private IpInfo _ipInfo = new IpInfo();
        private NetworkInfo _networkInfo = new NetworkInfo();
        private Dictionary<string, ProbeResult> _probes = new Dictionary<string, ProbeResult>();
        private readonly List<HistoryPoint> _history = new List<HistoryPoint>();
        private readonly List<EventLogEntry> _events = new List<EventLogEntry>();

        private const int MaxHistory = 100;
        private const int MaxEvents = 120;

        public int ActualPort { get { return _actualPort; } }
        public bool IsRunning { get { return _running; } }
        public bool IsPaused { get { return _paused; } }

        public MonitorEngine(string baseDir, int preferredPort)
        {
            _baseDir = baseDir;
            _publicDir = Path.Combine(baseDir, "public");
            _configPath = Path.Combine(baseDir, "config.json");

            try
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;
            }
            catch
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            }
            ServicePointManager.DefaultConnectionLimit = 32;
            ServicePointManager.Expect100Continue = false;

            LoadConfig();
            if (preferredPort > 0)
            {
                _config.port = preferredPort;
            }
        }

        private void LoadConfig()
        {
            try
            {
                if (File.Exists(_configPath))
                {
                    string raw = File.ReadAllText(_configPath, Encoding.UTF8);
                    var loaded = CreateJson().Deserialize<MonitorConfig>(raw);
                    if (loaded != null)
                    {
                        SanitizeConfig(loaded);
                        _config = loaded;
                    }
                }
            }
            catch
            {
                _config = new MonitorConfig();
            }
        }

        private void SaveConfig()
        {
            try
            {
                string raw = CreateJson().Serialize(_config);
                File.WriteAllText(_configPath, raw, Encoding.UTF8);
            }
            catch
            {
                // Non-fatal
            }
        }

        private static void SanitizeConfig(MonitorConfig cfg)
        {
            if (cfg.port < 1024 || cfg.port > 65535) cfg.port = 8787;
            if (cfg.intervalSeconds < 3) cfg.intervalSeconds = 3;
            if (cfg.intervalSeconds > 3600) cfg.intervalSeconds = 3600;
            if (cfg.timeoutMs < 1000) cfg.timeoutMs = 1000;
            if (cfg.timeoutMs > 60000) cfg.timeoutMs = 60000;
            if (cfg.minPassRatePercent < 0) cfg.minPassRatePercent = 0;
            if (cfg.minPassRatePercent > 100) cfg.minPassRatePercent = 100;
            if (cfg.passRateWindow < 1) cfg.passRateWindow = 1;
            if (cfg.passRateWindow > 50) cfg.passRateWindow = 50;
            if (string.IsNullOrWhiteSpace(cfg.pingHost)) cfg.pingHost = "8.8.8.8";
            if (string.IsNullOrWhiteSpace(cfg.secondaryPingHost)) cfg.secondaryPingHost = "1.1.1.1";
            if (string.IsNullOrWhiteSpace(cfg.geminiApiUrl)) cfg.geminiApiUrl = "https://generativelanguage.googleapis.com/v1beta/models";
            if (string.IsNullOrWhiteSpace(cfg.geminiWebUrl)) cfg.geminiWebUrl = "https://gemini.google.com/";
            if (string.IsNullOrWhiteSpace(cfg.googleCheckUrl)) cfg.googleCheckUrl = "https://www.google.com/generate_204";
            if (cfg.proxyMode != "auto" && cfg.proxyMode != "custom" && cfg.proxyMode != "direct") cfg.proxyMode = "auto";
            if (cfg.customProxy == null) cfg.customProxy = "";
            cfg.customProxy = cfg.customProxy.Trim();
            if (cfg.geminiRule != "api_only" && cfg.geminiRule != "both" && cfg.geminiRule != "any") cfg.geminiRule = "api_only";
            // Migrate legacy notifyMode values seamlessly to pet cat alert dialog
            if (cfg.notifyMode == "popup" || cfg.notifyMode == "toast") cfg.notifyMode = "pet";
            else if (cfg.notifyMode == "both") cfg.notifyMode = "pet_toast";
            if (cfg.notifyMode != "pet" && cfg.notifyMode != "pet_toast" && cfg.notifyMode != "toast_only") cfg.notifyMode = "pet";
            if (cfg.failureThreshold < 1) cfg.failureThreshold = 1;
            if (cfg.failureThreshold > 10) cfg.failureThreshold = 10;
            if (double.IsNaN(cfg.petScale) || cfg.petScale < 0.65) cfg.petScale = 0.65;
            if (cfg.petScale > 1.5) cfg.petScale = 1.5;
            if (double.IsNaN(cfg.petOpacity) || cfg.petOpacity < 0.25) cfg.petOpacity = 0.25;
            if (cfg.petOpacity > 1.0) cfg.petOpacity = 1.0;
            if (double.IsNaN(cfg.petBubbleOpacity) || cfg.petBubbleOpacity < 0.25) cfg.petBubbleOpacity = 0.25;
            if (cfg.petBubbleOpacity > 1.0) cfg.petBubbleOpacity = 1.0;
            if (cfg.theme != "dark" && cfg.theme != "light") cfg.theme = "dark";
            cfg.petBubbleOffsets = SanitizeOffsetMap(cfg.petBubbleOffsets);
            cfg.petDialogOffsets = SanitizeOffsetMap(cfg.petDialogOffsets);

            if (cfg.monitorProfiles == null || cfg.monitorProfiles.Count == 0)
            {
                cfg.monitorProfiles = MonitorConfig.CreateDefaultProfiles();
            }
            var cleanProfiles = new List<MonitorTargetProfile>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool hasGemini = false;
            foreach (var p in cfg.monitorProfiles)
            {
                if (p == null) continue;
                string pid = string.IsNullOrWhiteSpace(p.id) ? ("ip_" + Guid.NewGuid().ToString("N").Substring(0, 6)) : p.id.Trim();
                if (seenIds.Contains(pid)) continue;
                string ptype = (p.type ?? "icmp").Trim().ToLowerInvariant();
                if (ptype != "gemini" && ptype != "icmp" && ptype != "tcp" && ptype != "http") ptype = DetectTargetType(p.target);
                string ptarget = (p.target ?? "").Trim();
                if (ptype == "gemini" && string.IsNullOrEmpty(ptarget)) ptarget = cfg.geminiApiUrl;
                if (string.IsNullOrEmpty(ptarget)) continue;
                string pname = string.IsNullOrWhiteSpace(p.name) ? ptarget : p.name.Trim();
                string pproxy = (p.useProxy == "direct") ? "direct" : "inherit";
                seenIds.Add(pid);
                if (pid.Equals("gemini", StringComparison.OrdinalIgnoreCase)) hasGemini = true;
                cleanProfiles.Add(new MonitorTargetProfile { id = pid, name = pname, type = ptype, target = ptarget, useProxy = pproxy });
            }
            if (!hasGemini)
            {
                cleanProfiles.Insert(0, new MonitorTargetProfile { id = "gemini", name = "Gemini 服务", type = "gemini", target = cfg.geminiApiUrl, useProxy = "inherit" });
            }
            cfg.monitorProfiles = cleanProfiles;
            if (string.IsNullOrWhiteSpace(cfg.activeProfileId) || !cfg.monitorProfiles.Any(x => x.id.Equals(cfg.activeProfileId, StringComparison.OrdinalIgnoreCase)))
            {
                cfg.activeProfileId = cfg.monitorProfiles[0].id;
            }
        }

        public static string DetectTargetType(string rawTarget)
        {
            string t = (rawTarget ?? "").Trim();
            if (t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || t.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return "http";
            // Detect host:port or [ipv6]:port
            int lastColon = t.LastIndexOf(':');
            if (lastColon > 0 && lastColon < t.Length - 1)
            {
                string portPart = t.Substring(lastColon + 1);
                int portNum;
                if (int.TryParse(portPart, out portNum) && portNum >= 1 && portNum <= 65535)
                {
                    // Ensure it's not a bare IPv6 address without brackets
                    int firstColon = t.IndexOf(':');
                    if (firstColon == lastColon || t.StartsWith("["))
                        return "tcp";
                }
            }
            return "icmp";
        }

        public static MonitorTargetProfile GetActiveProfile(MonitorConfig cfg)
        {
            if (cfg != null && cfg.monitorProfiles != null && cfg.monitorProfiles.Count > 0)
            {
                foreach (var p in cfg.monitorProfiles)
                {
                    if (p != null && p.id.Equals(cfg.activeProfileId, StringComparison.OrdinalIgnoreCase))
                        return p;
                }
                return cfg.monitorProfiles[0];
            }
            return new MonitorTargetProfile { id = "gemini", name = "Gemini 服务", type = "gemini", target = "https://generativelanguage.googleapis.com/v1beta/models", useProxy = "inherit" };
        }

        public MonitorConfig SwitchProfile(string profileId)
        {
            MonitorConfig updated;
            MonitorTargetProfile active;
            lock (_stateLock)
            {
                if (!string.IsNullOrWhiteSpace(profileId) && _config.monitorProfiles != null &&
                    _config.monitorProfiles.Any(x => x.id.Equals(profileId.Trim(), StringComparison.OrdinalIgnoreCase)))
                {
                    _config.activeProfileId = profileId.Trim();
                }
                SanitizeConfig(_config);
                active = GetActiveProfile(_config);
                _alertWindow.Clear();
                _wasInAlertState = false;
                _consecutiveFailures = 0;
                _downSince = DateTime.MinValue;
                _isRetrying = false;
                _probes.Remove("activeTarget");
                _overallStatus = "checking";
                Interlocked.Increment(ref _profileGeneration);
                SaveConfig();
                updated = CloneConfig(_config);
            }
            AddEvent("info", "system", string.Format("已切换检测目标：{0}", active.name), string.Format("{0} ({1})", active.target, active.type.ToUpperInvariant()));
            _manualCheckRequested = true;
            _wakeSignal.Set();
            var handler = ConfigChanged;
            if (handler != null) { try { handler(updated); } catch { } }
            return updated;
        }

        public MonitorConfig AddOrUpdateProfile(string id, string name, string target, string type, string useProxy, bool activateNow)
        {
            string cleanTarget = (target ?? "").Trim();
            if (string.IsNullOrEmpty(cleanTarget)) return GetConfigSnapshot();

            string cleanType = (type ?? "auto").Trim().ToLowerInvariant();
            if (cleanType == "auto" || (cleanType != "gemini" && cleanType != "icmp" && cleanType != "tcp" && cleanType != "http"))
            {
                cleanType = DetectTargetType(cleanTarget);
            }
            string cleanName = string.IsNullOrWhiteSpace(name) ? cleanTarget : name.Trim();
            string cleanProxy = (useProxy == "direct") ? "direct" : "inherit";

            MonitorConfig updated;
            string finalId;
            lock (_stateLock)
            {
                if (_config.monitorProfiles == null) _config.monitorProfiles = MonitorConfig.CreateDefaultProfiles();
                MonitorTargetProfile existing = null;
                if (!string.IsNullOrWhiteSpace(id))
                {
                    existing = _config.monitorProfiles.FirstOrDefault(x => x.id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase));
                }
                if (existing == null)
                {
                    existing = _config.monitorProfiles.FirstOrDefault(x => x.type == cleanType && x.target.Equals(cleanTarget, StringComparison.OrdinalIgnoreCase));
                }
                if (existing != null)
                {
                    existing.name = cleanName;
                    existing.target = cleanTarget;
                    existing.type = cleanType;
                    existing.useProxy = cleanProxy;
                    finalId = existing.id;
                }
                else
                {
                    finalId = "custom_" + Guid.NewGuid().ToString("N").Substring(0, 6);
                    _config.monitorProfiles.Add(new MonitorTargetProfile
                    {
                        id = finalId,
                        name = cleanName,
                        type = cleanType,
                        target = cleanTarget,
                        useProxy = cleanProxy
                    });
                }

                if (activateNow)
                {
                    _config.activeProfileId = finalId;
                    _alertWindow.Clear();
                    _wasInAlertState = false;
                    _consecutiveFailures = 0;
                    _downSince = DateTime.MinValue;
                    _isRetrying = false;
                    _probes.Remove("activeTarget");
                    _overallStatus = "checking";
                    Interlocked.Increment(ref _profileGeneration);
                }
                SanitizeConfig(_config);
                SaveConfig();
                updated = CloneConfig(_config);
            }

            AddEvent("info", "system", activateNow ? string.Format("已添加并切换目标：{0}", cleanName) : string.Format("已保存检测目标：{0}", cleanName),
                string.Format("{0} ({1})", cleanTarget, cleanType.ToUpperInvariant()));
            if (activateNow)
            {
                _manualCheckRequested = true;
                _wakeSignal.Set();
            }
            var handler = ConfigChanged;
            if (handler != null) { try { handler(updated); } catch { } }
            return updated;
        }

        public MonitorConfig DeleteProfile(string profileId)
        {
            if (string.IsNullOrWhiteSpace(profileId) || profileId.Equals("gemini", StringComparison.OrdinalIgnoreCase))
            {
                return GetConfigSnapshot();
            }
            MonitorConfig updated;
            bool switched = false;
            lock (_stateLock)
            {
                if (_config.monitorProfiles != null)
                {
                    _config.monitorProfiles.RemoveAll(x => x != null && x.id.Equals(profileId.Trim(), StringComparison.OrdinalIgnoreCase));
                }
                if (_config.activeProfileId.Equals(profileId.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    _config.activeProfileId = "gemini";
                    _alertWindow.Clear();
                    _wasInAlertState = false;
                    _consecutiveFailures = 0;
                    switched = true;
                }
                SanitizeConfig(_config);
                SaveConfig();
                updated = CloneConfig(_config);
            }
            if (switched)
            {
                _manualCheckRequested = true;
                _wakeSignal.Set();
            }
            var handler = ConfigChanged;
            if (handler != null) { try { handler(updated); } catch { } }
            return updated;
        }

        private static readonly string[] ValidPositionStates = new string[] { "top", "bottom", "left", "right", "float" };

        private static Dictionary<string, RelativeOffset> SanitizeOffsetMap(Dictionary<string, RelativeOffset> map)
        {
            var clean = new Dictionary<string, RelativeOffset>(StringComparer.OrdinalIgnoreCase);
            if (map == null) return clean;
            foreach (string key in ValidPositionStates)
            {
                foreach (var kv in map)
                {
                    if (kv.Key != null && kv.Key.Equals(key, StringComparison.OrdinalIgnoreCase) && kv.Value != null)
                    {
                        int dx = Math.Max(-4000, Math.Min(4000, kv.Value.dx));
                        int dy = Math.Max(-4000, Math.Min(4000, kv.Value.dy));
                        clean[key] = new RelativeOffset { dx = dx, dy = dy };
                        break;
                    }
                }
            }
            return clean;
        }

        private static Dictionary<string, RelativeOffset> ParseOffsetMapFromPatch(object rawObj)
        {
            var res = new Dictionary<string, RelativeOffset>(StringComparer.OrdinalIgnoreCase);
            var dict = rawObj as Dictionary<string, object>;
            if (dict == null) return res;
            foreach (var kv in dict)
            {
                if (kv.Key == null || kv.Value == null) continue;
                string k = kv.Key.Trim().ToLowerInvariant();
                if (!ValidPositionStates.Contains(k)) continue;
                var entry = kv.Value as Dictionary<string, object>;
                if (entry == null) continue;
                if (!entry.ContainsKey("dx") || !entry.ContainsKey("dy") || entry["dx"] == null || entry["dy"] == null) continue;
                string sdx = entry["dx"].ToString().Trim();
                string sdy = entry["dy"].ToString().Trim();
                if (string.IsNullOrEmpty(sdx) || string.IsNullOrEmpty(sdy)) continue;
                int dx, dy;
                if (int.TryParse(sdx, out dx) && int.TryParse(sdy, out dy))
                {
                    res[k] = new RelativeOffset
                    {
                        dx = Math.Max(-4000, Math.Min(4000, dx)),
                        dy = Math.Max(-4000, Math.Min(4000, dy))
                    };
                }
            }
            return res;
        }

        public MonitorConfig SetBoxRelativeOffset(string box, string state, int dx, int dy)
        {
            string k = (state ?? "float").Trim().ToLowerInvariant();
            if (!ValidPositionStates.Contains(k)) k = "float";
            bool isDialog = string.Equals(box, "dialog", StringComparison.OrdinalIgnoreCase);

            MonitorConfig updated;
            lock (_stateLock)
            {
                var map = isDialog ? _config.petDialogOffsets : _config.petBubbleOffsets;
                if (map == null)
                {
                    map = new Dictionary<string, RelativeOffset>(StringComparer.OrdinalIgnoreCase);
                    if (isDialog) _config.petDialogOffsets = map;
                    else _config.petBubbleOffsets = map;
                }
                map[k] = new RelativeOffset
                {
                    dx = Math.Max(-4000, Math.Min(4000, dx)),
                    dy = Math.Max(-4000, Math.Min(4000, dy))
                };
                SanitizeConfig(_config);
                SaveConfig();
                updated = CloneConfig(_config);
            }
            var handler = ConfigChanged;
            if (handler != null) { try { handler(updated); } catch { } }
            return updated;
        }

        public MonitorConfig ResetBoxPositions(string box, string state)
        {
            string b = (box ?? "all").Trim().ToLowerInvariant();
            string s = (state ?? "all").Trim().ToLowerInvariant();

            MonitorConfig updated;
            lock (_stateLock)
            {
                if (b == "all" || b == "bubble")
                {
                    if (_config.petBubbleOffsets == null) _config.petBubbleOffsets = new Dictionary<string, RelativeOffset>();
                    if (s == "all") _config.petBubbleOffsets.Clear();
                    else _config.petBubbleOffsets.Remove(s);
                }
                if (b == "all" || b == "dialog")
                {
                    if (_config.petDialogOffsets == null) _config.petDialogOffsets = new Dictionary<string, RelativeOffset>();
                    if (s == "all") _config.petDialogOffsets.Clear();
                    else _config.petDialogOffsets.Remove(s);
                }
                SanitizeConfig(_config);
                SaveConfig();
                updated = CloneConfig(_config);
            }
            var handler = ConfigChanged;
            if (handler != null) { try { handler(updated); } catch { } }
            return updated;
        }

        public MonitorConfig ResetBoxPositions()
        {
            return ResetBoxPositions("all", "all");
        }

        public void Start()
        {
            if (_running) return;
            _running = true;
            _startedAt = DateTime.Now;

            _metricsCollector = new SystemMetricsCollector();
            _metricsThread = new Thread(MetricsLoop) { IsBackground = true, Name = "MetricsLoop" };
            _metricsThread.Start();

            StartHttpListener();

            AddEvent("info", "system", "监控服务已启动", string.Format("Web 面板地址: http://127.0.0.1:{0}", _actualPort));

            _monitorThread = new Thread(MonitorLoop) { IsBackground = true, Name = "MonitorLoop" };
            _monitorThread.Start();
        }

        private void MetricsLoop()
        {
            while (_running)
            {
                try
                {
                    if (_metricsCollector != null)
                    {
                        _metricsCollector.Collect();
                    }
                }
                catch { }
                for (int i = 0; i < 15 && _running; i++)
                {
                    Thread.Sleep(100);
                }
            }
        }

        public void Stop()
        {
            _running = false;
            try { _wakeSignal.Set(); } catch { }
            try { AlertSignal.Set(); } catch { }
            try { if (_listener != null) _listener.Stop(); } catch { }
        }

        public void Dispose()
        {
            Stop();
            try { if (_metricsCollector != null) _metricsCollector.Dispose(); } catch { }
            try { _wakeSignal.Dispose(); } catch { }
            try { AlertSignal.Dispose(); } catch { }
        }

        public void TriggerCheckNow(bool refreshIp)
        {
            _manualCheckRequested = true;
            if (refreshIp) _manualIpRefreshRequested = true;
            _wakeSignal.Set();
        }

        public void TriggerIpRefresh()
        {
            _manualIpRefreshRequested = true;
            _wakeSignal.Set();
        }

        public bool TogglePause()
        {
            _paused = !_paused;
            AddEvent("info", "system", _paused ? "已暂停定时检测" : "已恢复定时检测", "");
            if (!_paused)
            {
                _nextCheckAt = DateTime.Now;
                _wakeSignal.Set();
            }
            return _paused;
        }

        public void EnqueueTestNotification()
        {
            MonitorConfig cfg;
            lock (_stateLock) { cfg = CloneConfig(_config); }

            string ipText = string.IsNullOrEmpty(_ipInfo.ip) ? "未获取" : _ipInfo.ip;
            string statusText = !_hasCompletedFirstCheck ? "正在初始化检测" : (_geminiAccessible ? "当前可访问" : "当前不可访问");
            EnqueueAlert(
                "error",
                "嘶哈！Gemini 猫猫告警测试",
                string.Format("喵呜告警演习触发！Gemini 状态：{0}，当前出口 IP：{1}\n（发生断网或异常时，猫猫会这样哈气并提醒你哦~）", statusText, ipText),
                cfg.notifyMode,
                cfg.soundEnabled
            );
            AddEvent("alert", "alert", "已发送猫猫哈气告警测试", string.Format("提醒模式: {0}", cfg.notifyMode));
        }

        public MonitorConfig GetConfigSnapshot()
        {
            bool autoStart = ReadAutoStartFromRegistry();
            lock (_stateLock)
            {
                _config.autoStartEnabled = autoStart;
                return CloneConfig(_config);
            }
        }

        public bool ReadAutoStartFromRegistry()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AutoStartRegPath, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(AutoStartRegName);
                    return val != null && !string.IsNullOrWhiteSpace(val.ToString());
                }
            }
            catch
            {
                return false;
            }
        }

        public bool WriteAutoStartToRegistry(bool enabled)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(AutoStartRegPath))
                {
                    if (key == null) return false;
                    if (enabled)
                    {
                        string vbsPath = Path.Combine(_baseDir, "start-silent.vbs");
                        string cmd = string.Format("wscript.exe \"{0}\"", vbsPath);
                        key.SetValue(AutoStartRegName, cmd, RegistryValueKind.String);
                    }
                    else
                    {
                        if (key.GetValue(AutoStartRegName) != null)
                        {
                            key.DeleteValue(AutoStartRegName, false);
                        }
                    }
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        public SystemMetrics GetSystemMetrics()
        {
            return _metricsCollector != null ? _metricsCollector.GetSnapshot() : new SystemMetrics();
        }

        public MonitorConfig UpdateConfigPatch(Dictionary<string, object> patch, bool silentLog)
        {
            bool proxyChanged = false;
            if (patch != null && patch.ContainsKey("autoStartEnabled"))
            {
                bool wantAuto = Convert.ToBoolean(patch["autoStartEnabled"]);
                WriteAutoStartToRegistry(wantAuto);
            }
            bool actualAutoStart = ReadAutoStartFromRegistry();

            MonitorConfig updated;
            lock (_stateLock)
            {
                string oldProxy = _config.proxyMode + "|" + _config.customProxy;
                ApplyConfigPatch(_config, patch);
                _config.autoStartEnabled = actualAutoStart;
                SanitizeConfig(_config);
                while (_alertWindow.Count > _config.passRateWindow)
                {
                    _alertWindow.Dequeue();
                }
                SaveConfig();
                string newProxy = _config.proxyMode + "|" + _config.customProxy;
                proxyChanged = (oldProxy != newProxy);
                updated = CloneConfig(_config);
            }
            if (!silentLog)
            {
                AddEvent("info", "system", "已更新监控与桌宠配置", string.Format("检测间隔 {0}s · 超时 {1}ms · 气泡常驻 {2} · 提醒模式 {3}", updated.intervalSeconds, updated.timeoutMs, updated.petBubbleEnabled ? "开启" : "关闭", updated.notifyMode));
            }
            if (proxyChanged)
            {
                _manualIpRefreshRequested = true;
                _manualCheckRequested = true;
            }
            else if (patch != null && (patch.ContainsKey("intervalSeconds") || patch.ContainsKey("timeoutMs")))
            {
                _nextCheckAt = _isRetrying
                    ? DateTime.Now.AddMilliseconds(Math.Max(1000, updated.timeoutMs))
                    : DateTime.Now.AddSeconds(updated.intervalSeconds);
            }
            _wakeSignal.Set();
            var handler = ConfigChanged;
            if (handler != null)
            {
                try { handler(updated); } catch { }
            }
            return updated;
        }

        public Dictionary<string, object> GetPetSnapshot()
        {
            var metrics = GetSystemMetrics();
            lock (_stateLock)
            {
                MonitorTargetProfile active = GetActiveProfile(_config);
                int winCount = _alertWindow.Count;
                int winOk = 0;
                foreach (bool b in _alertWindow) { if (b) winOk++; }
                int winFail = winCount - winOk;
                double effectivePassRate = Math.Round((double)(_config.passRateWindow - winFail) * 100.0 / _config.passRateWindow, 1);

                long activeMs = -1L;
                if (_probes.ContainsKey("activeTarget") && _probes["activeTarget"].ok)
                    activeMs = _probes["activeTarget"].latencyMs;
                else if (active.type == "gemini" && _probes.ContainsKey("geminiApi") && _probes["geminiApi"].ok)
                    activeMs = _probes["geminiApi"].latencyMs;

                var d = new Dictionary<string, object>();
                d["status"] = _paused ? "paused" : (_hasCompletedFirstCheck ? _overallStatus : "checking");
                d["checking"] = _checking;
                d["retrying"] = _isRetrying;
                d["paused"] = _paused;
                d["geminiAccessible"] = _geminiAccessible;
                d["hasCompletedFirstCheck"] = _hasCompletedFirstCheck;
                d["activeProfileId"] = active.id;
                d["activeTargetName"] = active.name;
                d["activeTargetAddress"] = active.target;
                d["activeTargetType"] = active.type;
                d["activeTargetMs"] = activeMs;
                d["apiMs"] = activeMs;
                d["webMs"] = (_probes.ContainsKey("geminiWeb") && _probes["geminiWeb"].ok) ? _probes["geminiWeb"].latencyMs : -1L;
                d["pingMs"] = (_probes.ContainsKey("pingPrimary") && _probes["pingPrimary"].ok) ? _probes["pingPrimary"].latencyMs : -1L;
                d["ip"] = _ipInfo.ip ?? "";
                d["country"] = _ipInfo.countryCode ?? _ipInfo.country ?? "";
                d["passRate"] = effectivePassRate;
                d["minPassRate"] = _config.minPassRatePercent;
                d["lastCheckAt"] = _lastCheckAt == DateTime.MinValue ? "--:--:--" : _lastCheckAt.ToString("HH:mm:ss");
                d["cpuPercent"] = metrics.cpuPercent;
                d["gpuPercent"] = metrics.gpuPercent;
                d["gpuName"] = metrics.gpuName ?? "";
                d["ramPercent"] = metrics.ramPercent;
                d["ramUsedGb"] = metrics.ramUsedGb;
                d["ramTotalGb"] = metrics.ramTotalGb;
                d["port"] = _actualPort;
                d["config"] = CloneConfig(_config);
                return d;
            }
        }

        public Dictionary<string, object> GetTraySummary()
        {
            lock (_stateLock)
            {
                MonitorTargetProfile active = GetActiveProfile(_config);
                var d = new Dictionary<string, object>();
                d["status"] = _paused ? "paused" : _overallStatus;
                d["geminiAccessible"] = _geminiAccessible;
                d["activeTargetName"] = active.name;
                d["ip"] = _ipInfo.ip ?? "";
                d["paused"] = _paused;
                long apiMs = (_probes.ContainsKey("activeTarget") && _probes["activeTarget"].ok)
                    ? _probes["activeTarget"].latencyMs
                    : ((_probes.ContainsKey("geminiApi") && _probes["geminiApi"].ok) ? _probes["geminiApi"].latencyMs : -1);
                d["apiMs"] = apiMs;
                d["port"] = _actualPort;
                return d;
            }
        }

        private void StartHttpListener()
        {
            int startPort = _config.port;
            Exception lastErr = null;
            for (int p = startPort; p < startPort + 20 && p <= 65535; p++)
            {
                try
                {
                    var listener = new TcpListener(IPAddress.Loopback, p);
                    listener.Start();
                    _listener = listener;
                    _actualPort = p;
                    break;
                }
                catch (Exception ex)
                {
                    lastErr = ex;
                }
            }
            if (_listener == null)
            {
                throw new Exception("无法监听本地端口: " + (lastErr != null ? lastErr.Message : "unknown"));
            }

            _httpThread = new Thread(HttpAcceptLoop) { IsBackground = true, Name = "HttpAcceptLoop" };
            _httpThread.Start();
        }

        private void HttpAcceptLoop()
        {
            while (_running)
            {
                try
                {
                    TcpClient client = _listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(HandleHttpClient, client);
                }
                catch
                {
                    if (!_running) break;
                    Thread.Sleep(50);
                }
            }
        }

        private void HandleHttpClient(object state)
        {
            using (TcpClient client = (TcpClient)state)
            {
                try
                {
                    client.ReceiveTimeout = 5000;
                    client.SendTimeout = 5000;
                    using (NetworkStream stream = client.GetStream())
                    {
                        string method;
                        string rawPath;
                        string body;
                        if (!ReadHttpRequest(stream, out method, out rawPath, out body))
                        {
                            return;
                        }

                        string path = rawPath;
                        string query = "";
                        int qIdx = rawPath.IndexOf('?');
                        if (qIdx >= 0)
                        {
                            path = rawPath.Substring(0, qIdx);
                            query = rawPath.Substring(qIdx + 1);
                        }

                        if (method == "OPTIONS")
                        {
                            WriteHttpResponse(stream, 204, "No Content", "text/plain", new byte[0]);
                            return;
                        }

                        if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
                        {
                            HandleApiRequest(stream, method, path, query, body);
                        }
                        else
                        {
                            HandleStaticRequest(stream, path);
                        }
                    }
                }
                catch
                {
                    // Ignore aborted client connections
                }
            }
        }

        private bool ReadHttpRequest(NetworkStream stream, out string method, out string path, out string body)
        {
            method = "";
            path = "/";
            body = "";

            var headerBytes = new MemoryStream();
            byte[] buf = new byte[4096];
            int headerEndIndex = -1;
            byte[] leftover = null;

            while (headerBytes.Length < 65536)
            {
                int n = stream.Read(buf, 0, buf.Length);
                if (n <= 0) break;
                headerBytes.Write(buf, 0, n);

                byte[] arr = headerBytes.ToArray();
                headerEndIndex = FindHeaderEnd(arr);
                if (headerEndIndex >= 0)
                {
                    int bodyStart = headerEndIndex + 4;
                    int extraLen = arr.Length - bodyStart;
                    if (extraLen > 0)
                    {
                        leftover = new byte[extraLen];
                        Buffer.BlockCopy(arr, bodyStart, leftover, 0, extraLen);
                    }
                    break;
                }
            }

            if (headerEndIndex < 0) return false;

            string headerText = Encoding.ASCII.GetString(headerBytes.ToArray(), 0, headerEndIndex);
            string[] lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0) return false;

            string[] reqLine = lines[0].Split(' ');
            if (reqLine.Length < 2) return false;
            method = reqLine[0].ToUpperInvariant();
            path = reqLine[1];

            int contentLength = 0;
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon > 0)
                {
                    string hName = lines[i].Substring(0, colon).Trim();
                    string hVal = lines[i].Substring(colon + 1).Trim();
                    if (hName.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                    {
                        int.TryParse(hVal, out contentLength);
                    }
                }
            }

            if (contentLength > 0 && contentLength <= 1048576)
            {
                byte[] bodyBytes = new byte[contentLength];
                int filled = 0;
                if (leftover != null)
                {
                    int toCopy = Math.Min(leftover.Length, contentLength);
                    Buffer.BlockCopy(leftover, 0, bodyBytes, 0, toCopy);
                    filled += toCopy;
                }
                while (filled < contentLength)
                {
                    int n = stream.Read(bodyBytes, filled, contentLength - filled);
                    if (n <= 0) break;
                    filled += n;
                }
                body = Encoding.UTF8.GetString(bodyBytes, 0, filled);
            }

            return true;
        }

        private static int FindHeaderEnd(byte[] arr)
        {
            for (int i = 0; i <= arr.Length - 4; i++)
            {
                if (arr[i] == 13 && arr[i + 1] == 10 && arr[i + 2] == 13 && arr[i + 3] == 10)
                    return i;
            }
            return -1;
        }

        private void HandleApiRequest(NetworkStream stream, string method, string path, string query, string body)
        {
            try
            {
                if (method == "GET" && path == "/api/status")
                {
                    WriteJson(stream, 200, BuildStatusSnapshot());
                    return;
                }
                if (method == "POST" && path == "/api/check-now")
                {
                    bool refreshIp = query.IndexOf("refreshIp=1", StringComparison.OrdinalIgnoreCase) >= 0;
                    TriggerCheckNow(refreshIp);
                    WriteJson(stream, 200, new { ok = true, message = "已触发立即检测" });
                    return;
                }
                if (method == "POST" && path == "/api/refresh-ip")
                {
                    TriggerIpRefresh();
                    WriteJson(stream, 200, new { ok = true, message = "正在刷新出口 IP" });
                    return;
                }
                if (method == "POST" && path == "/api/toggle-pause")
                {
                    bool p = TogglePause();
                    WriteJson(stream, 200, new { ok = true, paused = p });
                    return;
                }
                if (method == "POST" && path == "/api/test-notify")
                {
                    EnqueueTestNotification();
                    WriteJson(stream, 200, new { ok = true, message = "已发送系统提醒" });
                    return;
                }
                if (method == "POST" && path == "/api/wake-pet")
                {
                    bool petAlive = false;
                    var syncHandler = WakePetHandler;
                    if (syncHandler != null)
                    {
                        try { petAlive = syncHandler(); } catch { petAlive = false; }
                    }
                    else
                    {
                        var wakeHandler = WakePetRequested;
                        if (wakeHandler != null)
                        {
                            try { wakeHandler(); petAlive = true; } catch { petAlive = false; }
                        }
                    }
                    int pid = 0;
                    try { pid = Process.GetCurrentProcess().Id; } catch { }
                    WriteJson(stream, 200, new
                    {
                        ok = petAlive,
                        petAlive = petAlive,
                        pid = pid,
                        port = _actualPort,
                        message = petAlive ? "已唤醒现有猫猫桌宠" : "现有桌宠界面线程无响应"
                    });
                    return;
                }
                if (method == "POST" && path == "/api/clear-history")
                {
                    lock (_stateLock)
                    {
                        _history.Clear();
                        _events.Clear();
                        _alertWindow.Clear();
                        _totalChecks = 0;
                        _geminiOkChecks = 0;
                    }
                    AddEvent("info", "system", "已清空历史记录与日志", "");
                    WriteJson(stream, 200, new { ok = true });
                    return;
                }
                if (method == "POST" && path == "/api/config")
                {
                    var patch = CreateJson().Deserialize<Dictionary<string, object>>(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                    MonitorConfig updated = UpdateConfigPatch(patch, false);
                    WriteJson(stream, 200, new { ok = true, config = updated });
                    return;
                }
                if (method == "POST" && path == "/api/switch-profile")
                {
                    var req = CreateJson().Deserialize<Dictionary<string, object>>(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                    string id = GetDictStr(req, "id");
                    string target = GetDictStr(req, "target");
                    MonitorConfig updated;
                    if (!string.IsNullOrEmpty(target))
                    {
                        updated = AddOrUpdateProfile(id, GetDictStr(req, "name"), target, GetDictStr(req, "type"), GetDictStr(req, "useProxy"), true);
                    }
                    else
                    {
                        updated = SwitchProfile(id);
                    }
                    WriteJson(stream, 200, new { ok = true, config = updated });
                    return;
                }
                if (method == "POST" && path == "/api/profiles")
                {
                    var req = CreateJson().Deserialize<Dictionary<string, object>>(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                    string action = GetDictStr(req, "action").ToLowerInvariant();
                    MonitorConfig updated;
                    if (action == "delete")
                    {
                        updated = DeleteProfile(GetDictStr(req, "id"));
                    }
                    else if (action == "switch")
                    {
                        updated = SwitchProfile(GetDictStr(req, "id"));
                    }
                    else
                    {
                        bool activate = !req.ContainsKey("activate") || Convert.ToBoolean(req["activate"]);
                        updated = AddOrUpdateProfile(GetDictStr(req, "id"), GetDictStr(req, "name"), GetDictStr(req, "target"), GetDictStr(req, "type"), GetDictStr(req, "useProxy"), activate);
                    }
                    WriteJson(stream, 200, new { ok = true, config = updated });
                    return;
                }
                if (method == "POST" && path == "/api/reset-positions")
                {
                    var req = string.IsNullOrWhiteSpace(body)
                        ? new Dictionary<string, object>()
                        : CreateJson().Deserialize<Dictionary<string, object>>(body);
                    string box = GetDictStr(req, "box");
                    string stKey = GetDictStr(req, "state");
                    MonitorConfig updated = ResetBoxPositions(string.IsNullOrEmpty(box) ? "all" : box, string.IsNullOrEmpty(stKey) ? "all" : stKey);
                    WriteJson(stream, 200, new { ok = true, config = updated });
                    return;
                }
                if (method == "POST" && path == "/api/box-offsets")
                {
                    var req = CreateJson().Deserialize<Dictionary<string, object>>(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                    string box = GetDictStr(req, "box");
                    string stKey = GetDictStr(req, "state");
                    bool reset = req.ContainsKey("reset") && Convert.ToBoolean(req["reset"]);
                    MonitorConfig updated;
                    if (reset)
                    {
                        updated = ResetBoxPositions(string.IsNullOrEmpty(box) ? "bubble" : box, string.IsNullOrEmpty(stKey) ? "all" : stKey);
                    }
                    else
                    {
                        int dx = req.ContainsKey("dx") ? Convert.ToInt32(req["dx"]) : 0;
                        int dy = req.ContainsKey("dy") ? Convert.ToInt32(req["dy"]) : 0;
                        updated = SetBoxRelativeOffset(string.IsNullOrEmpty(box) ? "bubble" : box, string.IsNullOrEmpty(stKey) ? "float" : stKey, dx, dy);
                    }
                    WriteJson(stream, 200, new { ok = true, config = updated });
                    return;
                }

                WriteJson(stream, 404, new { ok = false, error = "API endpoint not found" });
            }
            catch (Exception ex)
            {
                WriteJson(stream, 500, new { ok = false, error = ex.Message });
            }
        }

        private void ApplyConfigPatch(MonitorConfig cfg, Dictionary<string, object> patch)
        {
            if (patch == null) return;
            object v;
            if (patch.TryGetValue("intervalSeconds", out v)) cfg.intervalSeconds = Convert.ToInt32(v);
            if (patch.TryGetValue("timeoutMs", out v)) cfg.timeoutMs = Convert.ToInt32(v);
            if (patch.TryGetValue("minPassRatePercent", out v)) cfg.minPassRatePercent = Convert.ToInt32(v);
            if (patch.TryGetValue("passRateWindow", out v)) cfg.passRateWindow = Convert.ToInt32(v);
            if (patch.TryGetValue("pingHost", out v) && v != null) cfg.pingHost = v.ToString().Trim();
            if (patch.TryGetValue("secondaryPingHost", out v) && v != null) cfg.secondaryPingHost = v.ToString().Trim();
            if (patch.TryGetValue("proxyMode", out v) && v != null) cfg.proxyMode = v.ToString().Trim();
            if (patch.TryGetValue("customProxy", out v) && v != null) cfg.customProxy = v.ToString().Trim();
            if (patch.TryGetValue("geminiRule", out v) && v != null) cfg.geminiRule = v.ToString().Trim();
            if (patch.TryGetValue("notifyEnabled", out v)) cfg.notifyEnabled = Convert.ToBoolean(v);
            if (patch.TryGetValue("notifyMode", out v) && v != null) cfg.notifyMode = v.ToString().Trim();
            if (patch.TryGetValue("notifyOnRecovery", out v)) cfg.notifyOnRecovery = Convert.ToBoolean(v);
            if (patch.TryGetValue("notifyOnIpChange", out v)) cfg.notifyOnIpChange = Convert.ToBoolean(v);
            if (patch.TryGetValue("soundEnabled", out v)) cfg.soundEnabled = Convert.ToBoolean(v);
            if (patch.TryGetValue("failureThreshold", out v)) cfg.failureThreshold = Convert.ToInt32(v);
            if (patch.TryGetValue("petEnabled", out v)) cfg.petEnabled = Convert.ToBoolean(v);
            if (patch.TryGetValue("petAlwaysOnTop", out v)) cfg.petAlwaysOnTop = Convert.ToBoolean(v);
            if (patch.TryGetValue("petEdgeCling", out v)) cfg.petEdgeCling = Convert.ToBoolean(v);
            if (patch.TryGetValue("petAutoRoam", out v)) cfg.petAutoRoam = Convert.ToBoolean(v);
            if (patch.TryGetValue("petScale", out v)) cfg.petScale = Convert.ToDouble(v);
            if (patch.TryGetValue("petOpacity", out v)) cfg.petOpacity = Convert.ToDouble(v);
            if (patch.TryGetValue("petBubbleOpacity", out v)) cfg.petBubbleOpacity = Convert.ToDouble(v);
            if (patch.TryGetValue("petBubbleEnabled", out v)) cfg.petBubbleEnabled = Convert.ToBoolean(v);
            if (patch.TryGetValue("petBubbleMinimalMode", out v)) cfg.petBubbleMinimalMode = Convert.ToBoolean(v);
            if (patch.TryGetValue("theme", out v) && v != null) cfg.theme = v.ToString().Trim().ToLowerInvariant();
            if (patch.TryGetValue("petBubbleShowCpu", out v)) cfg.petBubbleShowCpu = Convert.ToBoolean(v);
            if (patch.TryGetValue("petBubbleShowGpu", out v)) cfg.petBubbleShowGpu = Convert.ToBoolean(v);
            if (patch.TryGetValue("petBubbleShowRam", out v)) cfg.petBubbleShowRam = Convert.ToBoolean(v);
            if (patch.TryGetValue("petBubbleShowGemini", out v)) cfg.petBubbleShowGemini = Convert.ToBoolean(v);
            if (patch.TryGetValue("petBubbleShowApiMs", out v)) cfg.petBubbleShowApiMs = Convert.ToBoolean(v);
            if (patch.TryGetValue("petBubbleShowPingMs", out v)) cfg.petBubbleShowPingMs = Convert.ToBoolean(v);
            if (patch.TryGetValue("petBubbleShowIp", out v)) cfg.petBubbleShowIp = Convert.ToBoolean(v);
            if (patch.TryGetValue("petBubbleShowPassRate", out v)) cfg.petBubbleShowPassRate = Convert.ToBoolean(v);
            if (patch.TryGetValue("petClickSoundEnabled", out v)) cfg.petClickSoundEnabled = Convert.ToBoolean(v);
            if (patch.TryGetValue("autoStartEnabled", out v)) cfg.autoStartEnabled = Convert.ToBoolean(v);
            if (patch.TryGetValue("petPosX", out v)) cfg.petPosX = Convert.ToInt32(v);
            if (patch.TryGetValue("petPosY", out v)) cfg.petPosY = Convert.ToInt32(v);
            if (patch.TryGetValue("petBubbleOffsets", out v)) cfg.petBubbleOffsets = ParseOffsetMapFromPatch(v);
            if (patch.TryGetValue("petDialogOffsets", out v)) cfg.petDialogOffsets = ParseOffsetMapFromPatch(v);
            if (patch.TryGetValue("activeProfileId", out v) && v != null) cfg.activeProfileId = v.ToString().Trim();
        }

        private void HandleStaticRequest(NetworkStream stream, string path)
        {
            if (string.IsNullOrEmpty(path) || path == "/")
            {
                path = "/index.html";
            }
            string cleanRel = path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
            if (cleanRel.Contains(".."))
            {
                WriteHttpResponse(stream, 403, "Forbidden", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Forbidden"));
                return;
            }
            string fullPath = Path.GetFullPath(Path.Combine(_publicDir, cleanRel));
            string pubFull = Path.GetFullPath(_publicDir);
            if (!fullPath.StartsWith(pubFull, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
            {
                WriteHttpResponse(stream, 404, "Not Found", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Not Found"));
                return;
            }
            byte[] data = File.ReadAllBytes(fullPath);
            WriteHttpResponse(stream, 200, "OK", GetMimeType(fullPath), data);
        }

        private static string GetMimeType(string filePath)
        {
            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            switch (ext)
            {
                case ".html": return "text/html; charset=utf-8";
                case ".css": return "text/css; charset=utf-8";
                case ".js": return "application/javascript; charset=utf-8";
                case ".svg": return "image/svg+xml";
                case ".json": return "application/json; charset=utf-8";
                case ".png": return "image/png";
                case ".ico": return "image/x-icon";
                default: return "application/octet-stream";
            }
        }

        private void WriteJson(NetworkStream stream, int statusCode, object payload)
        {
            string json = CreateJson().Serialize(payload);
            byte[] data = Encoding.UTF8.GetBytes(json);
            string reason = statusCode == 200 ? "OK" : (statusCode == 404 ? "Not Found" : "Error");
            WriteHttpResponse(stream, statusCode, reason, "application/json; charset=utf-8", data);
        }

        private static void WriteHttpResponse(NetworkStream stream, int statusCode, string reason, string contentType, byte[] body)
        {
            var sb = new StringBuilder();
            sb.AppendFormat("HTTP/1.1 {0} {1}\r\n", statusCode, reason);
            sb.AppendFormat("Content-Type: {0}\r\n", contentType);
            sb.AppendFormat("Content-Length: {0}\r\n", body.Length);
            sb.Append("Cache-Control: no-store, no-cache, must-revalidate\r\n");
            sb.Append("Access-Control-Allow-Origin: *\r\n");
            sb.Append("Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n");
            sb.Append("Access-Control-Allow-Headers: Content-Type\r\n");
            sb.Append("Connection: close\r\n\r\n");
            byte[] headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
            stream.Write(headerBytes, 0, headerBytes.Length);
            if (body.Length > 0)
            {
                stream.Write(body, 0, body.Length);
            }
            stream.Flush();
        }

        private void MonitorLoop()
        {
            // Initial probe immediately on startup
            RunCheckCycle(true);

            while (_running)
            {
                MonitorConfig cfg;
                lock (_stateLock) { cfg = CloneConfig(_config); }

                if (_manualCheckRequested)
                {
                    bool doIp = _manualIpRefreshRequested;
                    _manualCheckRequested = false;
                    _manualIpRefreshRequested = false;
                    RunCheckCycle(doIp);
                    continue;
                }

                if (_manualIpRefreshRequested)
                {
                    _manualIpRefreshRequested = false;
                    RefreshIpOnly();
                    continue;
                }

                if (_paused)
                {
                    _wakeSignal.WaitOne(500);
                    continue;
                }

                int waitMs = (int)(_nextCheckAt - DateTime.Now).TotalMilliseconds;
                if (waitMs <= 0)
                {
                    RunCheckCycle(false);
                }
                else
                {
                    _wakeSignal.WaitOne(Math.Min(waitMs, 500));
                }
            }
        }

        private void RefreshIpOnly()
        {
            MonitorConfig cfg;
            lock (_stateLock) { cfg = CloneConfig(_config); }
            ProxyResolution proxy = ResolveProxy(cfg);
            NetworkInfo netInfo = CollectLocalNetworkInfo(proxy);
            lock (_stateLock) { _networkInfo = netInfo; }
            StartAsyncIpRefresh(proxy, netInfo, cfg);
        }

        private void StartAsyncIpRefresh(ProxyResolution proxy, NetworkInfo netInfo, MonitorConfig cfg)
        {
            if (Interlocked.CompareExchange(ref _ipLookupInFlight, 1, 0) != 0)
            {
                return;
            }
            StartWorker(() =>
            {
                try
                {
                    IpInfo ipRes = FetchPublicIp(proxy, Math.Min(Math.Max(cfg.timeoutMs, 3000), 8000));
                    ApplyIpUpdate(ipRes, netInfo, cfg);
                }
                finally
                {
                    Interlocked.Exchange(ref _ipLookupInFlight, 0);
                }
            });
        }

        private void RunCheckCycle(bool forceIpRefresh)
        {
            lock (_probeLock)
            {
                _checking = true;
                DateTime cycleStart = DateTime.Now;
                MonitorConfig cfg;
                lock (_stateLock) { cfg = CloneConfig(_config); }

                try
                {
                    ProxyResolution proxy = ResolveProxy(cfg);
                    NetworkInfo netInfo = CollectLocalNetworkInfo(proxy);
                    string proxySig = proxy.Source + "|" + proxy.EffectiveProxy;
                    bool proxyChanged = !string.IsNullOrEmpty(_lastProxySignature) && _lastProxySignature != proxySig;
                    _lastProxySignature = proxySig;

                    if (proxyChanged)
                    {
                        AddEvent("info", "system", "检测到代理配置发生变化", string.IsNullOrEmpty(proxy.EffectiveProxy) ? "已切换为直连 / TUN 模式" : ("当前代理: " + proxy.EffectiveProxy));
                    }

                    // Run probes in parallel according to active target profile
                    long cycleGen = Interlocked.Read(ref _profileGeneration);
                    MonitorTargetProfile active = GetActiveProfile(cfg);
                    bool isGeminiMode = (active.type == "gemini");

                    ProbeResult activeRes = null;
                    ProbeResult apiRes = null;
                    ProbeResult webRes = null;
                    ProbeResult googleRes = null;
                    ProbeResult ping1Res = null;
                    ProbeResult ping2Res = null;

                    bool shouldRefreshIp = forceIpRefresh || proxyChanged || string.IsNullOrEmpty(_ipInfo.ip) || (DateTime.Now - _lastIpCheckAt).TotalSeconds >= 60;

                    lock (_stateLock) { _networkInfo = netInfo; }

                    // Refresh public IP asynchronously so slow IP providers never delay alerts
                    if (shouldRefreshIp)
                    {
                        StartAsyncIpRefresh(proxy, netInfo, cfg);
                    }

                    var threads = new List<Thread>();
                    if (isGeminiMode)
                    {
                        threads.Add(StartWorker(() => { apiRes = ProbeHttps("geminiApi", "Gemini API", cfg.geminiApiUrl, proxy, cfg.timeoutMs, true); }));
                        threads.Add(StartWorker(() => { webRes = ProbeHttps("geminiWeb", "Gemini Web", cfg.geminiWebUrl, proxy, cfg.timeoutMs, false); }));
                        threads.Add(StartWorker(() => { googleRes = ProbeHttps("google204", "Google 连通性", cfg.googleCheckUrl, proxy, cfg.timeoutMs, false); }));
                        threads.Add(StartWorker(() => { ping1Res = ProbeIcmp("pingPrimary", "主 Ping 节点", cfg.pingHost, Math.Min(cfg.timeoutMs, 3500)); }));
                        threads.Add(StartWorker(() => { ping2Res = ProbeIcmp("pingSecondary", "备 Ping 节点", cfg.secondaryPingHost, Math.Min(cfg.timeoutMs, 3500)); }));
                    }
                    else
                    {
                        threads.Add(StartWorker(() =>
                        {
                            if (active.type == "icmp")
                                activeRes = ProbeIcmp("activeTarget", active.name, active.target, cfg.timeoutMs);
                            else if (active.type == "tcp")
                                activeRes = ProbeTcp("activeTarget", active.name, active.target, cfg.timeoutMs);
                            else
                            {
                                ProxyResolution effProxy = (active.useProxy == "direct")
                                    ? new ProxyResolution { WebProxy = null, EffectiveProxy = "", Source = "direct" }
                                    : proxy;
                                activeRes = ProbeHttps("activeTarget", active.name, active.target, effProxy, cfg.timeoutMs, false);
                            }
                        }));
                        // Fast non-blocking reference pings capped at 1500ms so custom IP switches feel instant
                        int refPingTimeout = Math.Min(cfg.timeoutMs, 1500);
                        threads.Add(StartWorker(() => { ping1Res = ProbeIcmp("pingPrimary", "主 Ping 节点", cfg.pingHost, refPingTimeout); }));
                        threads.Add(StartWorker(() => { ping2Res = ProbeIcmp("pingSecondary", "备 Ping 节点", cfg.secondaryPingHost, refPingTimeout); }));
                    }

                    foreach (var t in threads) t.Join();

                    // Discard stale probe results if user switched target profile mid-flight
                    if (Interlocked.Read(ref _profileGeneration) != cycleGen)
                    {
                        return;
                    }

                    // Evaluate primary target accessibility
                    bool geminiOk;
                    bool webAccessible = true;
                    bool regionBlocked = false;
                    long primaryMs = -1;
                    string targetLabel = active.name;

                    if (isGeminiMode)
                    {
                        activeRes = apiRes;
                        bool apiAccessible = apiRes.ok;
                        webAccessible = webRes.ok && !webRes.regionBlocked;
                        regionBlocked = webRes.regionBlocked;
                        if (cfg.geminiRule == "both")
                            geminiOk = apiAccessible && webAccessible;
                        else if (cfg.geminiRule == "any")
                            geminiOk = apiAccessible || webAccessible;
                        else
                            geminiOk = apiAccessible;
                        primaryMs = apiRes.ok ? apiRes.latencyMs : -1;
                    }
                    else
                    {
                        geminiOk = (activeRes != null && activeRes.ok);
                        primaryMs = (activeRes != null && activeRes.ok) ? activeRes.latencyMs : -1;
                    }

                    bool prevAccessible;
                    bool wasFirst;
                    lock (_stateLock)
                    {
                        prevAccessible = _geminiAccessible;
                        wasFirst = !_hasCompletedFirstCheck;
                    }

                    // If transitioning from offline -> online, refresh IP right away in background
                    if (!shouldRefreshIp && !wasFirst && !prevAccessible && geminiOk)
                    {
                        StartAsyncIpRefresh(proxy, netInfo, cfg);
                    }

                    // Update status, sliding pass-rate window, counters, history, and alert state
                    DateTime now = DateTime.Now;
                    string nowStr = now.ToString("HH:mm:ss");

                    bool triggerDownAlert = false;
                    bool triggerRecoveryAlert = false;
                    bool isFluctuatingOnly = false;
                    int consecFailsSnapshot = 0;
                    int downDurationSec = 0;
                    double effectivePassRate = 100.0;
                    int winOk = 0;
                    int winCount = 0;
                    string overall;

                    lock (_stateLock)
                    {
                        _hasCompletedFirstCheck = true;
                        _lastCheckAt = now;
                        if (activeRes != null) _probes["activeTarget"] = activeRes;
                        if (isGeminiMode)
                        {
                            _probes["geminiApi"] = apiRes;
                            _probes["geminiWeb"] = webRes;
                            _probes["google204"] = googleRes;
                        }
                        _probes["pingPrimary"] = ping1Res;
                        _probes["pingSecondary"] = ping2Res;

                        _totalChecks++;
                        if (geminiOk)
                        {
                            _geminiOkChecks++;
                            _consecutiveFailures = 0;
                            _isRetrying = false;
                            _nextCheckAt = now.AddSeconds(cfg.intervalSeconds);
                            if (_downSince != DateTime.MinValue)
                            {
                                downDurationSec = Math.Max(1, (int)Math.Round((now - _downSince).TotalSeconds));
                            }
                            if (_wasInAlertState)
                            {
                                if (cfg.notifyEnabled && cfg.notifyOnRecovery)
                                {
                                    triggerRecoveryAlert = true;
                                }
                                _wasInAlertState = false;
                                // Reset alert window cleanly after recovery so old outages don't trigger immediate false alarms
                                _alertWindow.Clear();
                            }
                            _downSince = DateTime.MinValue;
                            _alertWindow.Enqueue(true);
                            while (_alertWindow.Count > cfg.passRateWindow) _alertWindow.Dequeue();
                        }
                        else
                        {
                            _consecutiveFailures++;
                            consecFailsSnapshot = _consecutiveFailures;
                            _isRetrying = true;

                            // Retry pacing follows timeoutMs directly (with a 1s breather so UI/sockets stay healthy)
                            DateTime targetRetry = cycleStart.AddMilliseconds(cfg.timeoutMs);
                            DateTime minRetry = now.AddMilliseconds(1000);
                            _nextCheckAt = targetRetry > minRetry ? targetRetry : minRetry;

                            _alertWindow.Enqueue(false);
                            while (_alertWindow.Count > cfg.passRateWindow) _alertWindow.Dequeue();
                        }

                        winCount = _alertWindow.Count;
                        winOk = 0;
                        foreach (bool b in _alertWindow) { if (b) winOk++; }
                        int winFail = winCount - winOk;
                        effectivePassRate = Math.Round((double)(cfg.passRateWindow - winFail) * 100.0 / cfg.passRateWindow, 1);

                        if (geminiOk)
                        {
                            if (isGeminiMode)
                                overall = (!webAccessible || !googleRes.ok || webRes.regionBlocked) ? "degraded" : "ok";
                            else
                                overall = "ok";
                        }
                        else
                        {
                            bool breachedThreshold = (cfg.minPassRatePercent > 0) && (effectivePassRate < cfg.minPassRatePercent);
                            if (_wasInAlertState)
                            {
                                overall = "down";
                            }
                            else if (breachedThreshold && _consecutiveFailures >= cfg.failureThreshold)
                            {
                                overall = "down";
                                if (_downSince == DateTime.MinValue) _downSince = now;
                                if (cfg.notifyEnabled)
                                {
                                    triggerDownAlert = true;
                                    _wasInAlertState = true;
                                    _lastAlertSentAt = now;
                                    _totalAlerts++;
                                }
                            }
                            else
                            {
                                overall = "degraded";
                                isFluctuatingOnly = true;
                            }
                        }

                        _geminiAccessible = geminiOk;
                        _overallStatus = overall;

                        string failReasonText = isGeminiMode
                            ? BuildFailureReason(apiRes, webRes, googleRes, cfg)
                            : string.Format("{0} ({1}): {2}", active.name, active.target, (activeRes != null && !string.IsNullOrEmpty(activeRes.error)) ? activeRes.error : "目标不可达");

                        string summary;
                        if (geminiOk)
                        {
                            if (isGeminiMode)
                            {
                                summary = regionBlocked
                                    ? string.Format("API 可达 ({0}ms)，但 Web 提示地区受限", apiRes.latencyMs)
                                    : string.Format("Gemini 正常 · API {0}ms · Web {1}ms", apiRes.latencyMs, webRes.ok ? webRes.latencyMs.ToString() : "异常");
                            }
                            else
                            {
                                summary = string.Format("{0} 正常 · {1}ms ({2})", active.name, primaryMs, active.target);
                            }
                        }
                        else if (isFluctuatingOnly)
                        {
                            summary = string.Format("轻微波动 (近期通过率 {0}% >= 门槛 {1}%) · {2}", effectivePassRate, cfg.minPassRatePercent, failReasonText);
                        }
                        else
                        {
                            summary = failReasonText;
                        }

                        _history.Add(new HistoryPoint
                        {
                            t = nowStr,
                            ts = ToUnixMs(now),
                            geminiOk = geminiOk,
                            apiOk = isGeminiMode ? apiRes.ok : geminiOk,
                            webOk = isGeminiMode ? webAccessible : true,
                            googleOk = isGeminiMode ? googleRes.ok : true,
                            pingOk = ping1Res.ok,
                            apiMs = primaryMs,
                            webMs = (isGeminiMode && webRes.ok) ? webRes.latencyMs : -1,
                            googleMs = (isGeminiMode && googleRes.ok) ? googleRes.latencyMs : -1,
                            pingMs = ping1Res.ok ? ping1Res.latencyMs : -1,
                            ip = _ipInfo.ip ?? "",
                            targetName = active.name,
                            summary = summary
                        });
                        if (_history.Count > MaxHistory)
                        {
                            _history.RemoveRange(0, _history.Count - MaxHistory);
                        }
                    }

                    // Write probe log & trigger cat alerts dynamically for active target
                    if (!geminiOk)
                    {
                        string reason = isGeminiMode
                            ? BuildFailureReason(apiRes, webRes, googleRes, cfg)
                            : string.Format("{0} ({1}): {2}", active.name, active.target, (activeRes != null && !string.IsNullOrEmpty(activeRes.error)) ? activeRes.error : "目标不可达");
                        if (isFluctuatingOnly)
                        {
                            AddEvent("warn", "probe",
                                string.Format("[{0}] 轻微波动未触发告警 (近期通过率 {1}% >= {2}%，跟随超时 {3}ms 重试)", targetLabel, effectivePassRate, cfg.minPassRatePercent, cfg.timeoutMs),
                                reason);
                        }
                        else
                        {
                            string probeMsg = triggerDownAlert
                                ? string.Format("{0} 无法访问 (近期通过率 {1}% < {2}%，跟随超时 {3}ms 自动重试)", targetLabel, effectivePassRate, cfg.minPassRatePercent, cfg.timeoutMs)
                                : string.Format("[{0}] 重试仍不可达 (第 {1} 次连续失败，跟随超时 {2}ms 继续重试)", targetLabel, consecFailsSnapshot, cfg.timeoutMs);
                            AddEvent("error", "probe", probeMsg, reason);

                            if (triggerDownAlert)
                            {
                                string ipStr = string.IsNullOrEmpty(_ipInfo.ip) ? "未知" : _ipInfo.ip;
                                string alertTitle = string.Format("⚠️ {0} 无法访问！请检查网络环境", targetLabel);
                                string alertMsg = string.Format("{0}\n近期通过率: {1}% (低于门槛 {2}%) | 出口 IP: {3} | 代理: {4}\n将跟随超时 ({5}ms) 持续重试，恢复后弹出通知。",
                                    reason, effectivePassRate, cfg.minPassRatePercent, ipStr,
                                    string.IsNullOrEmpty(netInfo.effectiveProxy) ? "直连/TUN" : netInfo.effectiveProxy, cfg.timeoutMs);
                                lock (_stateLock)
                                {
                                    _lastAlertMessage = alertMsg;
                                    _lastNotifyTitle = alertTitle;
                                    _lastNotifyLevel = "error";
                                    _notifySeq++;
                                }
                                EnqueueAlert("error", alertTitle, alertMsg, cfg.notifyMode, cfg.soundEnabled);
                                AddEvent("alert", "alert", "已触发猫猫哈气告警（重试期间不再重复提醒）", reason);
                            }
                        }
                    }
                    else if (triggerRecoveryAlert)
                    {
                        string ipStr = string.IsNullOrEmpty(_ipInfo.ip) ? "未知" : _ipInfo.ip;
                        string recTitle = string.Format("✅ {0} 已恢复访问", targetLabel);
                        string recMsg = string.Format("中断约 {0} 秒后已恢复！{1} 延迟 {2}ms，当前出口 IP: {3}", downDurationSec, targetLabel, primaryMs, ipStr);
                        lock (_stateLock)
                        {
                            _lastAlertMessage = recMsg;
                            _lastNotifyTitle = recTitle;
                            _lastNotifyLevel = "success";
                            _notifySeq++;
                        }
                        EnqueueAlert("success", recTitle, recMsg, cfg.notifyMode, cfg.soundEnabled);
                        AddEvent("ok", "alert", string.Format("{0} 已恢复访问（中断 {1}s），已弹出恢复通知", targetLabel, downDurationSec), recMsg);
                    }
                    else if (isGeminiMode && regionBlocked)
                    {
                        AddEvent("warn", "probe", "Gemini Web 提示当前节点地区不支持", string.Format("API {0}ms · 当前 IP {1} ({2})", apiRes.latencyMs, _ipInfo.ip, _ipInfo.country));
                    }
                    else if (isGeminiMode)
                    {
                        AddEvent("ok", "probe", string.Format("检测通过 · API {0}ms · Ping {1}", apiRes.latencyMs, ping1Res.ok ? (ping1Res.latencyMs + "ms") : "超时"),
                            string.Format("Web: {0} · Google: {1}", webRes.ok ? (webRes.latencyMs + "ms") : webRes.error, googleRes.ok ? (googleRes.latencyMs + "ms") : googleRes.error));
                    }
                    else
                    {
                        AddEvent("ok", "probe", string.Format("[{0}] 检测通过 · {1}ms", targetLabel, primaryMs),
                            string.Format("目标: {0} ({1}) · 备选 Ping: {2}", active.target, active.type.ToUpperInvariant(), ping1Res.ok ? (ping1Res.latencyMs + "ms") : "超时"));
                    }
                }
                catch (Exception ex)
                {
                    AddEvent("error", "system", "检测周期发生异常", ex.Message);
                    lock (_stateLock)
                    {
                        _nextCheckAt = DateTime.Now.AddSeconds(cfg.intervalSeconds);
                    }
                }
                finally
                {
                    _checking = false;
                }
            }
        }

        private void ApplyIpUpdate(IpInfo ipRes, NetworkInfo netInfo, MonitorConfig cfg)
        {
            bool changed = false;
            string prevIp = "";
            string newIp = ipRes.ip ?? "";

            lock (_stateLock)
            {
                _networkInfo = netInfo;
                _lastIpCheckAt = DateTime.Now;
                if (!string.IsNullOrEmpty(newIp))
                {
                    if (!string.IsNullOrEmpty(_ipInfo.ip) && _ipInfo.ip != newIp)
                    {
                        changed = true;
                        prevIp = _ipInfo.ip;
                        ipRes.changed = true;
                        ipRes.previousIp = prevIp;
                    }
                    else
                    {
                        ipRes.changed = _ipInfo.changed;
                        ipRes.previousIp = _ipInfo.previousIp;
                    }
                    _ipInfo = ipRes;
                }
                else
                {
                    _ipInfo.error = ipRes.error;
                    _ipInfo.updatedAt = ipRes.updatedAt;
                }
            }

            if (changed)
            {
                string loc = FormatLocation(ipRes);
                string detail = string.Format("{0} → {1} ({2})", prevIp, newIp, string.IsNullOrEmpty(loc) ? "未知归属地" : loc);
                AddEvent("warn", "ip", "检测到出口 IP 发生变化", detail);
                if (cfg.notifyEnabled && cfg.notifyOnIpChange)
                {
                    EnqueueAlert("warning", "🌐 出口 IP 已变更", detail, cfg.notifyMode, cfg.soundEnabled);
                }
            }
        }

        private static string FormatLocation(IpInfo info)
        {
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(info.country)) parts.Add(info.country);
            if (!string.IsNullOrEmpty(info.city) && info.city != info.country) parts.Add(info.city);
            if (!string.IsNullOrEmpty(info.isp)) parts.Add(info.isp);
            else if (!string.IsNullOrEmpty(info.org)) parts.Add(info.org);
            return string.Join(" · ", parts);
        }

        private static string BuildFailureReason(ProbeResult api, ProbeResult web, ProbeResult google, MonitorConfig cfg)
        {
            var parts = new List<string>();
            if (!api.ok) parts.Add("Gemini API: " + api.error);
            if (cfg.geminiRule == "both" || !api.ok)
            {
                if (web.regionBlocked) parts.Add("Gemini Web: 节点地区不支持");
                else if (!web.ok) parts.Add("Gemini Web: " + web.error);
            }
            if (!google.ok) parts.Add("Google 204: " + google.error);
            return parts.Count > 0 ? string.Join("；", parts) : "Gemini 目标不可达";
        }

        private static Thread StartWorker(Action action)
        {
            var t = new Thread(() =>
            {
                try { action(); } catch { }
            }) { IsBackground = true };
            t.Start();
            return t;
        }

        private ProxyResolution ResolveProxy(MonitorConfig cfg)
        {
            var res = new ProxyResolution();
            if (cfg.proxyMode == "direct")
            {
                res.WebProxy = null;
                res.EffectiveProxy = "";
                res.Source = "direct";
                res.Notice = "已强制直连（忽略系统代理）";
                return res;
            }

            if (cfg.proxyMode == "custom")
            {
                if (!string.IsNullOrWhiteSpace(cfg.customProxy))
                {
                    string normalized = NormalizeProxyUrl(cfg.customProxy);
                    try
                    {
                        res.WebProxy = new WebProxy(new Uri(normalized));
                        res.EffectiveProxy = normalized;
                        res.Source = "custom";
                        return res;
                    }
                    catch
                    {
                        res.Notice = "自定义代理格式无效，已回退直连";
                    }
                }
                res.WebProxy = null;
                res.Source = "direct";
                return res;
            }

            // Auto mode: inspect live Windows Registry first (always fresh!)
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings"))
                {
                    if (key != null)
                    {
                        object enableObj = key.GetValue("ProxyEnable");
                        int proxyEnable = enableObj != null ? Convert.ToInt32(enableObj) : 0;
                        string proxyServer = key.GetValue("ProxyServer") as string;
                        string autoConfig = key.GetValue("AutoConfigURL") as string;

                        if (proxyEnable == 1 && !string.IsNullOrWhiteSpace(proxyServer))
                        {
                            string parsed = ParseRegistryProxyServer(proxyServer);
                            if (!string.IsNullOrEmpty(parsed))
                            {
                                res.WebProxy = new WebProxy(new Uri(parsed));
                                res.EffectiveProxy = parsed;
                                res.Source = "registry";
                                return res;
                            }
                            else
                            {
                                res.Notice = "系统代理为 SOCKS 协议 (" + proxyServer + ")，建议使用 HTTP 代理端口或 TUN 模式";
                            }
                        }
                        else if (!string.IsNullOrWhiteSpace(autoConfig))
                        {
                            res.WebProxy = WebRequest.GetSystemWebProxy();
                            res.EffectiveProxy = "PAC: " + autoConfig;
                            res.Source = "registry_pac";
                            return res;
                        }
                    }
                }
            }
            catch
            {
                // Ignore registry read errors
            }

            // Fallback to environment variables
            string envProxy = Environment.GetEnvironmentVariable("HTTPS_PROXY")
                ?? Environment.GetEnvironmentVariable("https_proxy")
                ?? Environment.GetEnvironmentVariable("HTTP_PROXY")
                ?? Environment.GetEnvironmentVariable("http_proxy");

            if (!string.IsNullOrWhiteSpace(envProxy))
            {
                string normalized = NormalizeProxyUrl(envProxy.Trim());
                try
                {
                    res.WebProxy = new WebProxy(new Uri(normalized));
                    res.EffectiveProxy = normalized;
                    res.Source = "env";
                    return res;
                }
                catch { }
            }

            res.WebProxy = null;
            res.EffectiveProxy = "";
            res.Source = "direct";
            return res;
        }

        private static string ParseRegistryProxyServer(string raw)
        {
            raw = raw.Trim();
            if (raw.Contains("="))
            {
                string httpsVal = null;
                string httpVal = null;
                foreach (string part in raw.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    int eq = part.IndexOf('=');
                    if (eq <= 0) continue;
                    string proto = part.Substring(0, eq).Trim().ToLowerInvariant();
                    string addr = part.Substring(eq + 1).Trim();
                    if (proto == "https") httpsVal = addr;
                    else if (proto == "http") httpVal = addr;
                }
                string chosen = httpsVal ?? httpVal;
                if (string.IsNullOrEmpty(chosen)) return "";
                return NormalizeProxyUrl(chosen);
            }
            if (raw.StartsWith("socks", StringComparison.OrdinalIgnoreCase))
            {
                return "";
            }
            return NormalizeProxyUrl(raw);
        }

        private static string NormalizeProxyUrl(string raw)
        {
            raw = raw.Trim();
            if (!raw.Contains("://"))
            {
                return "http://" + raw;
            }
            return raw;
        }

        private NetworkInfo CollectLocalNetworkInfo(ProxyResolution proxy)
        {
            var info = new NetworkInfo
            {
                effectiveProxy = proxy.EffectiveProxy,
                proxySource = proxy.Source,
                proxyNotice = proxy.Notice
            };
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                    string desc = (ni.Name + " " + ni.Description).ToLowerInvariant();
                    if (desc.Contains("tun") || desc.Contains("wintun") || desc.Contains("clash") || desc.Contains("mihomo") ||
                        desc.Contains("sing-box") || desc.Contains("wireguard") || desc.Contains("tap") || desc.Contains("vpn") ||
                        desc.Contains("tailscale") || desc.Contains("warp"))
                    {
                        info.tunDetected = true;
                    }

                    var props = ni.GetIPProperties();
                    foreach (UnicastIPAddressInformation addr in props.UnicastAddresses)
                    {
                        if (addr.Address.AddressFamily == AddressFamily.InterNetwork)
                        {
                            string ip = addr.Address.ToString();
                            if (!ip.StartsWith("169.254."))
                            {
                                if (!info.localIps.Contains(ip)) info.localIps.Add(ip);
                                string label = ni.Name + " (" + ip + ")";
                                if (!info.activeAdapters.Contains(label)) info.activeAdapters.Add(label);
                            }
                        }
                    }
                }
            }
            catch { }
            return info;
        }

        private ProbeResult ProbeHttps(string key, string name, string url, ProxyResolution proxy, int timeoutMs, bool isGeminiApi)
        {
            var res = new ProbeResult
            {
                key = key,
                name = name,
                target = url,
                type = "https",
                checkedAt = DateTime.Now.ToString("HH:mm:ss")
            };

            var sw = Stopwatch.StartNew();
            HttpWebRequest req = null;
            ProbeResult workerRes = null;
            var done = new ManualResetEventSlim(false);

            var worker = new Thread(() =>
            {
                var r = new ProbeResult
                {
                    key = key,
                    name = name,
                    target = url,
                    type = "https",
                    checkedAt = res.checkedAt
                };
                try
                {
                    req = (HttpWebRequest)WebRequest.Create(url);
                    req.Method = "GET";
                    req.Timeout = timeoutMs;
                    req.ReadWriteTimeout = timeoutMs;
                    req.AllowAutoRedirect = false;
                    req.KeepAlive = false;
                    req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) GeminiNetWatch/1.0";
                    req.Proxy = proxy.WebProxy;

                    HttpWebResponse resp = null;
                    try
                    {
                        resp = (HttpWebResponse)req.GetResponse();
                    }
                    catch (WebException wex)
                    {
                        if (wex.Response is HttpWebResponse)
                        {
                            resp = (HttpWebResponse)wex.Response;
                        }
                        else
                        {
                            r.latencyMs = sw.ElapsedMilliseconds;
                            r.ok = false;
                            r.error = TranslateWebException(wex, proxy);
                            r.statusText = "连接失败";
                            workerRes = r;
                            return;
                        }
                    }

                    using (resp)
                    {
                        int code = (int)resp.StatusCode;
                        r.latencyMs = sw.ElapsedMilliseconds;
                        r.statusCode = code;
                        r.statusText = "HTTP " + code;

                        if (code == 407)
                        {
                            r.ok = false;
                            r.error = "代理需要身份认证 (HTTP 407)";
                            workerRes = r;
                            return;
                        }
                        if (code >= 500)
                        {
                            r.ok = false;
                            r.error = string.Format("服务端或代理错误 (HTTP {0})", code);
                            workerRes = r;
                            return;
                        }

                        if (!isGeminiApi && code >= 300 && code < 400)
                        {
                            string loc = resp.Headers["Location"] ?? "";
                            if (loc.IndexOf("unavailable", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                loc.IndexOf("not-supported", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                loc.IndexOf("support.google.com", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                loc.IndexOf("faq", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                r.ok = true;
                                r.regionBlocked = true;
                                r.statusText = "地区受限 (" + code + ")";
                                r.error = "当前出口 IP 地区不支持 Gemini";
                                workerRes = r;
                                return;
                            }
                        }

                        if (isGeminiApi && (code == 400 || code == 403))
                        {
                            string snippet = ReadSmallBody(resp, 1024);
                            if (snippet.IndexOf("location is not supported", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                r.ok = false;
                                r.regionBlocked = true;
                                r.statusText = "地区受限 (" + code + ")";
                                r.error = "当前出口 IP 地区不支持 Gemini API";
                                workerRes = r;
                                return;
                            }
                        }

                        r.ok = (code >= 200 && code < 500);
                        if (!r.ok)
                        {
                            r.error = "异常状态码 HTTP " + code;
                        }
                        workerRes = r;
                    }
                }
                catch (Exception ex)
                {
                    r.latencyMs = sw.ElapsedMilliseconds;
                    r.ok = false;
                    r.statusText = "异常";
                    r.error = ex.Message;
                    workerRes = r;
                }
                finally
                {
                    try { done.Set(); } catch { }
                }
            }) { IsBackground = true };

            worker.Start();
            if (done.Wait(timeoutMs + 200) && workerRes != null)
            {
                sw.Stop();
                try { done.Dispose(); } catch { }
                return workerRes;
            }

            sw.Stop();
            HttpWebRequest toAbort = req;
            if (toAbort != null)
            {
                ThreadPool.QueueUserWorkItem(_ => { try { toAbort.Abort(); } catch { } });
            }
            res.latencyMs = sw.ElapsedMilliseconds;
            res.ok = false;
            res.statusText = "超时";
            res.error = string.IsNullOrEmpty(proxy.EffectiveProxy)
                ? string.Format("请求超时 (>{0}ms)", timeoutMs)
                : string.Format("请求超时 (>{0}ms，请检查代理 {1})", timeoutMs, proxy.EffectiveProxy);
            return res;
        }

        private static string ReadSmallBody(HttpWebResponse resp, int maxBytes)
        {
            try
            {
                using (Stream s = resp.GetResponseStream())
                {
                    if (s == null) return "";
                    byte[] buf = new byte[maxBytes];
                    int n = s.Read(buf, 0, buf.Length);
                    if (n <= 0) return "";
                    return Encoding.UTF8.GetString(buf, 0, n);
                }
            }
            catch
            {
                return "";
            }
        }

        private static string TranslateWebException(WebException wex, ProxyResolution proxy)
        {
            switch (wex.Status)
            {
                case WebExceptionStatus.Timeout:
                    return "请求超时";
                case WebExceptionStatus.NameResolutionFailure:
                    return "DNS 解析失败";
                case WebExceptionStatus.ProxyNameResolutionFailure:
                    return "代理域名解析失败";
                case WebExceptionStatus.ConnectFailure:
                    return string.IsNullOrEmpty(proxy.EffectiveProxy) ? "无法连接目标服务器" : ("无法连接代理 " + proxy.EffectiveProxy);
                case WebExceptionStatus.SecureChannelFailure:
                case WebExceptionStatus.TrustFailure:
                    return "TLS/SSL 握手失败";
                case WebExceptionStatus.ConnectionClosed:
                case WebExceptionStatus.ReceiveFailure:
                case WebExceptionStatus.SendFailure:
                case WebExceptionStatus.KeepAliveFailure:
                    return string.IsNullOrEmpty(proxy.EffectiveProxy)
                        ? string.Format("远端断开/重置连接 ({0})", wex.Status)
                        : string.Format("代理或远端提前断开连接 ({0}，非本工具超时)", wex.Status);
                default:
                    return wex.Message;
            }
        }

        private ProbeResult ProbeTcp(string key, string name, string hostPort, int timeoutMs)
        {
            var res = new ProbeResult
            {
                key = key,
                name = name,
                target = hostPort,
                type = "tcp",
                checkedAt = DateTime.Now.ToString("HH:mm:ss")
            };

            string host = (hostPort ?? "").Trim();
            int port = 443;
            try
            {
                if (host.StartsWith("["))
                {
                    int close = host.IndexOf(']');
                    if (close > 1)
                    {
                        string hPart = host.Substring(1, close - 1);
                        if (close + 2 < host.Length && host[close + 1] == ':')
                        {
                            int.TryParse(host.Substring(close + 2), out port);
                        }
                        host = hPart;
                    }
                }
                else
                {
                    int colon = host.LastIndexOf(':');
                    if (colon > 0 && colon < host.Length - 1)
                    {
                        int p;
                        if (int.TryParse(host.Substring(colon + 1), out p) && p >= 1 && p <= 65535)
                        {
                            port = p;
                            host = host.Substring(0, colon);
                        }
                    }
                }
            }
            catch { }

            var sw = Stopwatch.StartNew();
            try
            {
                using (var client = new TcpClient())
                {
                    IAsyncResult ar = client.BeginConnect(host, port, null, null);
                    bool connected = ar.AsyncWaitHandle.WaitOne(timeoutMs, false);
                    if (!connected)
                    {
                        sw.Stop();
                        res.ok = false;
                        res.latencyMs = -1;
                        res.statusText = "超时";
                        res.error = string.Format("TCP 连接超时 (>{0}ms)", timeoutMs);
                        return res;
                    }
                    client.EndConnect(ar);
                    sw.Stop();
                    res.ok = true;
                    res.latencyMs = sw.ElapsedMilliseconds;
                    res.statusText = string.Format("TCP {0} 可达", port);
                    return res;
                }
            }
            catch (Exception ex)
            {
                sw.Stop();
                res.ok = false;
                res.latencyMs = -1;
                res.statusText = "连接失败";
                res.error = ex.InnerException != null ? ex.InnerException.Message : ex.Message;
                return res;
            }
        }

        private ProbeResult ProbeIcmp(string key, string name, string host, int timeoutMs)
        {
            var res = new ProbeResult
            {
                key = key,
                name = name,
                target = host,
                type = "icmp",
                checkedAt = DateTime.Now.ToString("HH:mm:ss")
            };

            ProbeResult workerRes = null;
            var done = new ManualResetEventSlim(false);
            var worker = new Thread(() =>
            {
                var r = new ProbeResult
                {
                    key = key,
                    name = name,
                    target = host,
                    type = "icmp",
                    checkedAt = res.checkedAt
                };
                try
                {
                    using (var pinger = new Ping())
                    {
                        PingReply reply = pinger.Send(host, timeoutMs);
                        if (reply != null && reply.Status == IPStatus.Success)
                        {
                            r.ok = true;
                            r.latencyMs = reply.RoundtripTime;
                            r.statusText = "可达";
                        }
                        else
                        {
                            r.ok = false;
                            r.latencyMs = -1;
                            r.statusText = reply != null ? reply.Status.ToString() : "失败";
                            r.error = reply != null ? TranslatePingStatus(reply.Status) : "Ping 失败";
                        }
                    }
                }
                catch (Exception ex)
                {
                    r.ok = false;
                    r.latencyMs = -1;
                    r.statusText = "异常";
                    r.error = ex.InnerException != null ? ex.InnerException.Message : ex.Message;
                }
                finally
                {
                    workerRes = r;
                    try { done.Set(); } catch { }
                }
            }) { IsBackground = true };

            worker.Start();
            if (done.Wait(timeoutMs + 300) && workerRes != null)
            {
                try { done.Dispose(); } catch { }
                return workerRes;
            }

            res.ok = false;
            res.latencyMs = -1;
            res.statusText = "超时";
            res.error = "Ping 超时";
            return res;
        }

        private static string TranslatePingStatus(IPStatus status)
        {
            switch (status)
            {
                case IPStatus.TimedOut: return "Ping 超时";
                case IPStatus.DestinationNetworkUnreachable: return "目标网络不可达";
                case IPStatus.DestinationHostUnreachable: return "目标主机不可达";
                case IPStatus.TtlExpired: return "TTL 超时";
                default: return status.ToString();
            }
        }

        private IpInfo FetchPublicIp(ProxyResolution proxy, int timeoutMs)
        {
            string nowStr = DateTime.Now.ToString("HH:mm:ss");
            var errors = new List<string>();

            // Provider 1: ip.sb geoip
            try
            {
                string raw = SimpleHttpGet("https://api.ip.sb/geoip", proxy, timeoutMs);
                var obj = CreateJson().Deserialize<Dictionary<string, object>>(raw);
                string ip = GetDictStr(obj, "ip");
                if (!string.IsNullOrEmpty(ip))
                {
                    return new IpInfo
                    {
                        ip = ip,
                        country = GetDictStr(obj, "country"),
                        countryCode = GetDictStr(obj, "country_code"),
                        region = GetDictStr(obj, "region"),
                        city = GetDictStr(obj, "city"),
                        isp = GetDictStr(obj, "isp"),
                        org = GetDictStr(obj, "organization"),
                        asn = GetDictStr(obj, "asn") != "" ? ("AS" + GetDictStr(obj, "asn")) : "",
                        provider = "ip.sb",
                        updatedAt = nowStr
                    };
                }
            }
            catch (Exception ex) { errors.Add("ip.sb: " + ex.Message); }

            // Provider 2: ipwho.is
            try
            {
                string raw = SimpleHttpGet("https://ipwho.is/", proxy, timeoutMs);
                var obj = CreateJson().Deserialize<Dictionary<string, object>>(raw);
                string ip = GetDictStr(obj, "ip");
                if (!string.IsNullOrEmpty(ip))
                {
                    string isp = "";
                    string org = "";
                    string asn = "";
                    if (obj.ContainsKey("connection") && obj["connection"] is Dictionary<string, object>)
                    {
                        var conn = (Dictionary<string, object>)obj["connection"];
                        isp = GetDictStr(conn, "isp");
                        org = GetDictStr(conn, "org");
                        string a = GetDictStr(conn, "asn");
                        if (!string.IsNullOrEmpty(a)) asn = "AS" + a;
                    }
                    return new IpInfo
                    {
                        ip = ip,
                        country = GetDictStr(obj, "country"),
                        countryCode = GetDictStr(obj, "country_code"),
                        region = GetDictStr(obj, "region"),
                        city = GetDictStr(obj, "city"),
                        isp = isp,
                        org = org,
                        asn = asn,
                        provider = "ipwho.is",
                        updatedAt = nowStr
                    };
                }
            }
            catch (Exception ex) { errors.Add("ipwho.is: " + ex.Message); }

            // Provider 3: ipinfo.io
            try
            {
                string raw = SimpleHttpGet("https://ipinfo.io/json", proxy, timeoutMs);
                var obj = CreateJson().Deserialize<Dictionary<string, object>>(raw);
                string ip = GetDictStr(obj, "ip");
                if (!string.IsNullOrEmpty(ip))
                {
                    return new IpInfo
                    {
                        ip = ip,
                        country = GetDictStr(obj, "country"),
                        countryCode = GetDictStr(obj, "country"),
                        region = GetDictStr(obj, "region"),
                        city = GetDictStr(obj, "city"),
                        isp = GetDictStr(obj, "org"),
                        org = GetDictStr(obj, "org"),
                        provider = "ipinfo.io",
                        updatedAt = nowStr
                    };
                }
            }
            catch (Exception ex) { errors.Add("ipinfo.io: " + ex.Message); }

            // Provider 4: Cloudflare trace (almost never rate-limited)
            try
            {
                string raw = SimpleHttpGet("https://www.cloudflare.com/cdn-cgi/trace", proxy, timeoutMs);
                string ip = "";
                string loc = "";
                foreach (string line in raw.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (line.StartsWith("ip=")) ip = line.Substring(3).Trim();
                    else if (line.StartsWith("loc=")) loc = line.Substring(4).Trim();
                }
                if (!string.IsNullOrEmpty(ip))
                {
                    return new IpInfo
                    {
                        ip = ip,
                        country = loc,
                        countryCode = loc,
                        provider = "cloudflare",
                        updatedAt = nowStr
                    };
                }
            }
            catch (Exception ex) { errors.Add("cloudflare: " + ex.Message); }

            // Provider 5: ipify fallback
            try
            {
                string raw = SimpleHttpGet("https://api.ipify.org?format=json", proxy, timeoutMs);
                var obj = CreateJson().Deserialize<Dictionary<string, object>>(raw);
                string ip = GetDictStr(obj, "ip");
                if (!string.IsNullOrEmpty(ip))
                {
                    return new IpInfo
                    {
                        ip = ip,
                        provider = "ipify",
                        updatedAt = nowStr
                    };
                }
            }
            catch (Exception ex) { errors.Add("ipify: " + ex.Message); }

            return new IpInfo
            {
                updatedAt = nowStr,
                error = "无法获取公网 IP（请检查网络或代理）"
            };
        }

        private static string SimpleHttpGet(string url, ProxyResolution proxy, int timeoutMs)
        {
            HttpWebRequest req = null;
            string result = null;
            Exception err = null;
            var done = new ManualResetEventSlim(false);

            var worker = new Thread(() =>
            {
                try
                {
                    req = (HttpWebRequest)WebRequest.Create(url);
                    req.Method = "GET";
                    req.Timeout = timeoutMs;
                    req.ReadWriteTimeout = timeoutMs;
                    req.KeepAlive = false;
                    req.UserAgent = "curl/8.5.0";
                    req.Accept = "application/json, text/plain, */*";
                    req.Proxy = proxy.WebProxy;

                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var s = resp.GetResponseStream())
                    using (var reader = new StreamReader(s, Encoding.UTF8))
                    {
                        result = reader.ReadToEnd();
                    }
                }
                catch (Exception ex)
                {
                    err = ex;
                }
                finally
                {
                    try { done.Set(); } catch { }
                }
            }) { IsBackground = true };

            worker.Start();
            if (!done.Wait(timeoutMs + 200))
            {
                HttpWebRequest toAbort = req;
                if (toAbort != null)
                {
                    ThreadPool.QueueUserWorkItem(_ => { try { toAbort.Abort(); } catch { } });
                }
                throw new TimeoutException("IP 查询超时");
            }
            try { done.Dispose(); } catch { }
            if (err != null) throw err;
            return result ?? "";
        }

        private static string GetDictStr(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return "";
            return dict[key].ToString().Trim();
        }

        private void EnqueueAlert(string level, string title, string message, string mode, bool playSound)
        {
            AlertQueue.Enqueue(new AlertEvent
            {
                id = Guid.NewGuid().ToString("N").Substring(0, 8),
                level = level,
                title = title,
                message = message,
                mode = mode,
                playSound = playSound,
                timestamp = DateTime.Now.ToString("HH:mm:ss")
            });
            AlertSignal.Set();
        }

        private void AddEvent(string level, string category, string message, string detail)
        {
            DateTime now = DateTime.Now;
            var entry = new EventLogEntry
            {
                id = Guid.NewGuid().ToString("N").Substring(0, 8),
                time = now.ToString("HH:mm:ss"),
                ts = ToUnixMs(now),
                level = level,
                category = category,
                message = message,
                detail = detail ?? ""
            };
            lock (_stateLock)
            {
                _events.Insert(0, entry);
                if (_events.Count > MaxEvents)
                {
                    _events.RemoveRange(MaxEvents, _events.Count - MaxEvents);
                }
            }
        }

        private Dictionary<string, object> BuildStatusSnapshot()
        {
            bool autoStartLive = ReadAutoStartFromRegistry();
            lock (_stateLock)
            {
                _config.autoStartEnabled = autoStartLive;
                DateTime now = DateTime.Now;
                long nextInMs = _paused ? -1 : Math.Max(0, (long)(_nextCheckAt - now).TotalMilliseconds);
                double uptimePct = _totalChecks > 0 ? Math.Round((double)_geminiOkChecks * 100.0 / _totalChecks, 1) : 100.0;

                int winCount = _alertWindow.Count;
                int winOk = 0;
                foreach (bool b in _alertWindow) { if (b) winOk++; }
                int winFail = winCount - winOk;
                double recentPassRate = winCount > 0 ? Math.Round((double)winOk * 100.0 / winCount, 1) : 100.0;
                double effectivePassRate = Math.Round((double)(_config.passRateWindow - winFail) * 100.0 / _config.passRateWindow, 1);
                int maxAllowedFails = _config.minPassRatePercent <= 0
                    ? _config.passRateWindow
                    : (int)Math.Floor(_config.passRateWindow * (100.0 - _config.minPassRatePercent) / 100.0);

                MonitorTargetProfile activeProf = GetActiveProfile(_config);
                var d = new Dictionary<string, object>();
                d["running"] = _running;
                d["paused"] = _paused;
                d["checking"] = _checking;
                d["retrying"] = _isRetrying;
                d["serverPort"] = _actualPort;
                d["startedAt"] = _startedAt.ToString("yyyy-MM-dd HH:mm:ss");
                d["uptimeSeconds"] = (long)(now - _startedAt).TotalSeconds;
                d["lastCheckAt"] = _lastCheckAt == DateTime.MinValue ? "" : _lastCheckAt.ToString("HH:mm:ss");
                d["nextCheckInMs"] = nextInMs;
                d["overallStatus"] = _overallStatus;
                d["geminiAccessible"] = _geminiAccessible;
                d["activeProfile"] = activeProf;
                d["petState"] = CurrentPetState ?? "float";
                d["hasCompletedFirstCheck"] = _hasCompletedFirstCheck;
                d["consecutiveFailures"] = _consecutiveFailures;
                d["totalChecks"] = _totalChecks;
                d["geminiOkChecks"] = _geminiOkChecks;
                d["uptimePercent"] = uptimePct;
                d["passRateInfo"] = new Dictionary<string, object>
                {
                    { "windowSize", _config.passRateWindow },
                    { "windowSamples", winCount },
                    { "windowOk", winOk },
                    { "windowFail", winFail },
                    { "recentPassRate", recentPassRate },
                    { "effectivePassRate", effectivePassRate },
                    { "minPassRatePercent", _config.minPassRatePercent },
                    { "maxAllowedFailures", maxAllowedFails },
                    { "isFluctuating", !_geminiAccessible && _hasCompletedFirstCheck && !_wasInAlertState && _overallStatus == "degraded" }
                };
                d["ipInfo"] = _ipInfo;
                d["networkInfo"] = _networkInfo;
                d["systemMetrics"] = GetSystemMetrics();
                d["probes"] = new Dictionary<string, ProbeResult>(_probes);
                d["config"] = CloneConfig(_config);
                d["history"] = new List<HistoryPoint>(_history);
                d["events"] = new List<EventLogEntry>(_events);
                d["alertStats"] = new Dictionary<string, object>
                {
                    { "totalAlerts", _totalAlerts },
                    { "lastAlertAt", _lastAlertSentAt == DateTime.MinValue ? "" : _lastAlertSentAt.ToString("HH:mm:ss") },
                    { "lastAlertMessage", _lastAlertMessage },
                    { "lastNotifyTitle", _lastNotifyTitle },
                    { "lastNotifyLevel", _lastNotifyLevel },
                    { "notifySeq", _notifySeq },
                    { "waitingRecovery", _wasInAlertState }
                };
                return d;
            }
        }

        private static MonitorConfig CloneConfig(MonitorConfig c)
        {
            return new MonitorConfig
            {
                port = c.port,
                intervalSeconds = c.intervalSeconds,
                timeoutMs = c.timeoutMs,
                minPassRatePercent = c.minPassRatePercent,
                passRateWindow = c.passRateWindow,
                pingHost = c.pingHost,
                secondaryPingHost = c.secondaryPingHost,
                geminiApiUrl = c.geminiApiUrl,
                geminiWebUrl = c.geminiWebUrl,
                googleCheckUrl = c.googleCheckUrl,
                proxyMode = c.proxyMode,
                customProxy = c.customProxy,
                geminiRule = c.geminiRule,
                notifyEnabled = c.notifyEnabled,
                notifyMode = c.notifyMode,
                notifyOnRecovery = c.notifyOnRecovery,
                notifyOnIpChange = c.notifyOnIpChange,
                soundEnabled = c.soundEnabled,
                failureThreshold = c.failureThreshold,
                petEnabled = c.petEnabled,
                petAlwaysOnTop = c.petAlwaysOnTop,
                petEdgeCling = c.petEdgeCling,
                petAutoRoam = c.petAutoRoam,
                petScale = c.petScale,
                petOpacity = c.petOpacity,
                petBubbleOpacity = c.petBubbleOpacity,
                petBubbleEnabled = c.petBubbleEnabled,
                petBubbleMinimalMode = c.petBubbleMinimalMode,
                theme = c.theme,
                petBubbleShowCpu = c.petBubbleShowCpu,
                petBubbleShowGpu = c.petBubbleShowGpu,
                petBubbleShowRam = c.petBubbleShowRam,
                petBubbleShowGemini = c.petBubbleShowGemini,
                petBubbleShowApiMs = c.petBubbleShowApiMs,
                petBubbleShowPingMs = c.petBubbleShowPingMs,
                petBubbleShowIp = c.petBubbleShowIp,
                petBubbleShowPassRate = c.petBubbleShowPassRate,
                petClickSoundEnabled = c.petClickSoundEnabled,
                autoStartEnabled = c.autoStartEnabled,
                petPosX = c.petPosX,
                petPosY = c.petPosY,
                petBubbleOffsets = CloneOffsetMap(c.petBubbleOffsets),
                petDialogOffsets = CloneOffsetMap(c.petDialogOffsets),
                activeProfileId = c.activeProfileId,
                monitorProfiles = c.monitorProfiles != null
                    ? c.monitorProfiles.Select(p => new MonitorTargetProfile
                    {
                        id = p.id,
                        name = p.name,
                        type = p.type,
                        target = p.target,
                        useProxy = p.useProxy
                    }).ToList()
                    : MonitorConfig.CreateDefaultProfiles()
            };
        }

        private static Dictionary<string, RelativeOffset> CloneOffsetMap(Dictionary<string, RelativeOffset> src)
        {
            var copy = new Dictionary<string, RelativeOffset>(StringComparer.OrdinalIgnoreCase);
            if (src != null)
            {
                foreach (var kv in src)
                {
                    if (kv.Key != null && kv.Value != null)
                    {
                        copy[kv.Key] = new RelativeOffset { dx = kv.Value.dx, dy = kv.Value.dy };
                    }
                }
            }
            return copy;
        }

        private static long ToUnixMs(DateTime dt)
        {
            return (long)(dt.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        }
    }
}
