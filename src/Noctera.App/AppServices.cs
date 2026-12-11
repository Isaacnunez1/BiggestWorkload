using System.IO;
using Noctera.App.Platform;
using Noctera.Core.Doctor;
using Noctera.Core.Hardware;
using Noctera.Core.Restore;

namespace Noctera.App;

/// <summary>The app's moving parts, wired once at start-up.</summary>
public sealed class AppServices
{
    public required IHardwareScanner Scanner { get; init; }
    public required DoctorEngine Doctor { get; init; }
    public required FixRunner Fixes { get; init; }
    public required RestorePointStore Store { get; init; }
    /// <summary>Demo mode shows a sample PC and changes nothing on this one.</summary>
    public bool IsDemo { get; init; }

    public static AppServices Create(bool demo)
    {
        var doctor = new DoctorEngine(RuleSet.BuiltIn());
        if (demo)
        {
            var folder = Path.Combine(Path.GetTempPath(), "Noctera-demo-" + Environment.ProcessId);
            var store = new RestorePointStore(folder);
            return new AppServices
            {
                IsDemo = true,
                Scanner = new SampleScanner(),
                Doctor = doctor,
                Store = store,
                Fixes = new FixRunner([new DemoFix("set-refresh-rate", "Display refresh rate")], store),
            };
        }

        var realStore = new RestorePointStore(RestorePointStore.DefaultFolder);
        return new AppServices
        {
            Scanner = new WmiHardwareScanner(),
            Doctor = doctor,
            Store = realStore,
            Fixes = new FixRunner([new RefreshRateFix()], realStore),
        };
    }

    private sealed class SampleScanner : IHardwareScanner
    {
        public async Task<HardwareProfile> ScanAsync(CancellationToken ct = default)
        {
            await Task.Delay(900, ct);
            return SampleProfiles.CreatorDesktop(DateTime.Today);
        }
    }
}
