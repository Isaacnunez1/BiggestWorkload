using System.Diagnostics;
using System.Runtime.InteropServices;
using Noctera.Core.Hardware;
using Noctera.Core.Render;
using Noctera.Core.WorkModes;

namespace Noctera.App.Platform;

/// <summary>
/// Notices a render by how hard a render app works, keeps the PC from sleeping while it runs,
/// and says when it is done. Reads each app's share of the processor and of the graphics card; changes nothing else.
/// </summary>
public sealed class RenderWatchService : IDisposable
{
    private readonly bool _demo;
    private readonly RenderWatchStore _store;
    private readonly RenderDetector _detector;
    private readonly Dictionary<int, (TimeSpan Cpu, DateTime At)> _lastCpu = [];
    private readonly Dictionary<string, PerformanceCounter> _gpu = [];
    private readonly object _gate = new();
    private IntPtr _awake;

    public RenderWatchService(bool demo, string folder)
    {
        _demo = demo;
        _store = new RenderWatchStore(folder);
        Settings = _store.LoadSettings();
        _detector = demo
            ? new RenderDetector { StartAfter = TimeSpan.FromSeconds(2), EndAfter = TimeSpan.FromHours(1) }
            : new RenderDetector();
    }

    public RenderWatchSettings Settings { get; private set; }
    public RenderSession? Current { get { lock (_gate) return _detector.Current; } }
    public RenderSample? Last { get; private set; }
    public IReadOnlyList<RenderSession> History => _store.LoadHistory();
    public bool KeepingAwake => _awake != IntPtr.Zero;

    /// <summary>Raised on a background thread when anything changes; Finished carries a render that just ended.</summary>
    public event Action<RenderSession?>? Changed;

    public void Update(RenderWatchSettings s)
    {
        Settings = s;
        _store.SaveSettings(s);
        if (!s.Enabled) { lock (_gate) _detector.Update(null, DateTimeOffset.Now); Awake(false); }
        Changed?.Invoke(null);
    }

    /// <summary>Called every few seconds with what is running.</summary>
    public void Tick(IReadOnlyList<RunningProcess> running)
    {
        if (!Settings.Enabled) return;
        var apps = running
            .Select(p => (p, App: AppCatalog.ByExe(p.ExeName)?.Name))
            .Where(x => x.App is not null && RenderDetector.Apps.Contains(x.App))
            .GroupBy(x => x.App!, x => x.p)
            .ToList();

        RenderSample? busiest = null;
        foreach (var app in apps)
        {
            var sample = _demo ? new RenderSample(app.Key, 0.92, 0.35) : Measure(app.Key, app.ToList());
            if (busiest is null || Math.Max(sample.Cpu, sample.Gpu) > Math.Max(busiest.Cpu, busiest.Gpu)) busiest = sample;
        }
        Last = busiest;

        RenderSession? done;
        bool rendering;
        lock (_gate)
        {
            var wasRendering = _detector.Current is not null;
            done = _detector.Update(busiest, DateTimeOffset.Now);
            rendering = _detector.Current is not null;
            if (rendering == wasRendering && done is null) { Changed?.Invoke(null); return; }
        }
        Awake(rendering);
        if (done is not null) _store.Add(done);
        Changed?.Invoke(done);
    }

    private RenderSample Measure(string app, List<RunningProcess> procs)
    {
        var now = DateTime.UtcNow;
        double cores = 0;
        foreach (var p in procs)
        {
            try
            {
                using var proc = Process.GetProcessById(p.Pid);
                var cpu = proc.TotalProcessorTime;
                if (_lastCpu.TryGetValue(p.Pid, out var last) && now > last.At)
                    cores += (cpu - last.Cpu).TotalSeconds / (now - last.At).TotalSeconds;
                _lastCpu[p.Pid] = (cpu, now);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        return new RenderSample(app, Math.Clamp(cores / Environment.ProcessorCount, 0, 1), GpuShare(procs.Select(p => p.Pid).ToHashSet()));
    }

    /// <summary>The app's busiest graphics engine (3D, compute or CUDA), from Windows' own GPU counters.</summary>
    private double GpuShare(HashSet<int> pids)
    {
        try
        {
            var category = new PerformanceCounterCategory("GPU Engine");
            var wanted = category.GetInstanceNames()
                .Where(n => pids.Any(pid => n.StartsWith($"pid_{pid}_", StringComparison.Ordinal)))
                .ToHashSet();
            foreach (var stale in _gpu.Keys.Where(k => !wanted.Contains(k)).ToList()) { _gpu[stale].Dispose(); _gpu.Remove(stale); }
            var byEngine = new Dictionary<string, double>();
            foreach (var name in wanted)
            {
                if (!_gpu.TryGetValue(name, out var counter))
                {
                    counter = new PerformanceCounter("GPU Engine", "Utilization Percentage", name, readOnly: true);
                    _gpu[name] = counter;
                    counter.NextValue(); // the first reading is always 0
                    continue;
                }
                var type = name[(name.LastIndexOf("engtype_", StringComparison.Ordinal) + 8)..];
                byEngine[type] = byEngine.GetValueOrDefault(type) + counter.NextValue();
            }
            return byEngine.Count == 0 ? 0 : Math.Clamp(byEngine.Values.Max() / 100, 0, 1);
        }
        catch (Exception e) when (e is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return 0;
        }
    }

    // A power request keeps the PC from sleeping; the screen can still turn off.
    private void Awake(bool on)
    {
        if (_demo) return;
        lock (_gate)
        {
            if (on && _awake == IntPtr.Zero)
            {
                var reason = new ReasonContext { Version = 0, Flags = 1, Text = "Noctera: a render is running" };
                var h = PowerCreateRequest(ref reason);
                if (h != IntPtr.Zero && h != new IntPtr(-1) && PowerSetRequest(h, 1)) _awake = h;
            }
            else if (!on && _awake != IntPtr.Zero)
            {
                PowerClearRequest(_awake, 1);
                CloseHandle(_awake);
                _awake = IntPtr.Zero;
            }
        }
    }

    public void Dispose()
    {
        Awake(false);
        foreach (var c in _gpu.Values) c.Dispose();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ReasonContext
    {
        public uint Version;
        public uint Flags;  // POWER_REQUEST_CONTEXT_SIMPLE_STRING
        [MarshalAs(UnmanagedType.LPWStr)] public string Text;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr PowerCreateRequest(ref ReasonContext context);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool PowerSetRequest(IntPtr request, int type); // 1 = system required
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool PowerClearRequest(IntPtr request, int type);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);
}
