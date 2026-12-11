namespace Noctera.Core.Hardware;

public interface IHardwareScanner
{
    Task<HardwareProfile> ScanAsync(CancellationToken cancellationToken = default);
}
