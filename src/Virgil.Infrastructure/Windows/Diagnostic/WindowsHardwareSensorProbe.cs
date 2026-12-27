using System.Collections;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Virgil.Core.Diagnostic;

namespace Virgil.Infrastructure.Windows.Diagnostic;

public sealed class WindowsHardwareSensorProbe : IHardwareSensorProbe
{
    private static readonly HardwareSensorRaw Empty = new(null, null, [], null);
    private const int AccessDenied = 5;
    private const int SharingViolation = 32;
    private const uint ShareReadWrite = 3;
    private const uint OpenExisting = 3;
    private const uint StoragePredictFailure = 0x002D1100;
    private const string CimV2 = @"root\cimv2";
    private const string Storage = @"root\Microsoft\Windows\Storage";

    public async Task<HardwareSensorRaw> ReadAsync(CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        var token = deadline.Token;
        try
        {
            var raw = await Read(token).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return raw;
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Empty;
        }
    }

    private static async Task<HardwareSensorRaw> Read(CancellationToken token)
    {
        var disks = ReadDisksAsync(token);
        var thermal = ReadThermalAsync(token);
        var battery = await TryReadAsync(ReadBattery, token).ConfigureAwait(false);
        var wear = battery is { CallSucceeded: true } && (battery.BatteryFlag & 128) == 0
            ? await TryReadAsync(() => ReadWmi(ReadWear, token), token).ConfigureAwait(false)
            : null;
        return new HardwareSensorRaw(battery, wear, await disks.ConfigureAwait(false), await thermal.ConfigureAwait(false));
    }

    private static async Task<T?> TryReadAsync<T>(Func<T?> read, CancellationToken token) where T : class
    {
        // A native call may outlive the deadline. The worker owns its handles until it returns.
        try { return await Task.Run(read, token).WaitAsync(token).ConfigureAwait(false); }
        catch (Exception)
        {
            return null;
        }
    }

    private static BatteryRaw ReadBattery()
    {
        var succeeded = GetSystemPowerStatus(out var status);
        return new BatteryRaw(succeeded, status.AcLineStatus, status.BatteryFlag, status.BatteryLifePercent);
    }

    private static async Task<IReadOnlyList<DiskHealthRaw>> ReadDisksAsync(CancellationToken token)
    {
        var drives = await TryReadAsync(() => ReadWmi(ReadDiskDrives, token, CimV2), token).ConfigureAwait(false);
        Dictionary<int, int?>? storage = null;
        if (drives is null)
            storage = await TryReadAsync(() => ReadWmi(ReadStorageHealth, token, Storage), token).ConfigureAwait(false);

        IEnumerable<int>? enumerated = drives?.Keys;
        enumerated ??= storage?.Keys;
        var disks = await TryReadAsync(() => ReadDisks(enumerated, token), token).ConfigureAwait(false) ?? [];
        if (disks.All(disk => disk.IoctlSucceeded)) return disks;
        if (drives is not null)
            storage = await TryReadAsync(() => ReadWmi(ReadStorageHealth, token, Storage), token).ConfigureAwait(false);

        return disks.Select(disk => disk.IoctlSucceeded ? disk : disk with
        {
            WmiPredictFailure = HardwareSensorMeasurements.WmiPredictFailure(
                storage?.GetValueOrDefault(disk.Index), drives?.GetValueOrDefault(disk.Index))
        }).ToArray();
    }

    public static IReadOnlyList<int> DiskCandidates(IEnumerable<int>? enumerated) =>
        enumerated?.Where(index => index >= 0).Distinct().Order().ToArray() ?? Enumerable.Range(0, 16).ToArray();

    public static bool IsPresentDisk(bool enumerated, int? openError) =>
        enumerated || openError is null or AccessDenied or SharingViolation;

    private static IReadOnlyList<DiskHealthRaw> ReadDisks(IEnumerable<int>? enumerated, CancellationToken token)
    {
        var disks = new List<DiskHealthRaw>();
        var buffer = new byte[516]; // ULONG PredictFailure followed by 512 vendor bytes.
        foreach (var index in DiskCandidates(enumerated))
        {
            token.ThrowIfCancellationRequested();
            var path = @"\\.\PhysicalDrive" + index.ToString(CultureInfo.InvariantCulture);
            using var handle = CreateFile(path, 0, ShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                if (IsPresentDisk(enumerated is not null, Marshal.GetLastPInvokeError()))
                    disks.Add(new(index, false, false, false));
                continue;
            }
            var succeeded = DeviceIoControl(handle, StoragePredictFailure, IntPtr.Zero, 0,
                buffer, (uint)buffer.Length, out var returned, IntPtr.Zero) && returned >= sizeof(uint);
            disks.Add(new(index, true, succeeded, succeeded && BitConverter.ToUInt32(buffer, 0) != 0));
        }
        return disks;
    }

    private static WearRaw ReadWear(object services, CancellationToken token)
    {
        var designed = ReadWmiRows(services, "SELECT InstanceName, DesignedCapacity FROM BatteryStaticData",
            row => ReadCapacity(row, "DesignedCapacity"), token);
        var full = ReadWmiRows(services, "SELECT InstanceName, FullChargedCapacity FROM BatteryFullChargedCapacity",
            row => ReadCapacity(row, "FullChargedCapacity"), token);
        return HardwareSensorMeasurements.MatchBatteryCapacities(designed, full);
    }

    private static (string? InstanceName, double? Capacity) ReadCapacity(object row, string property) =>
        (ReadWmiProperty(row, "InstanceName") as string, ReadNumber(row, property));

    private static Dictionary<int, string?> ReadDiskDrives(object services, CancellationToken token) =>
        ByDiskIndex(ReadWmiRows(services, "SELECT Index, Status FROM Win32_DiskDrive",
            row => (ReadIndex(row, "Index"), ReadWmiProperty(row, "Status") as string), token));

    private static Dictionary<int, int?> ReadStorageHealth(object services, CancellationToken token) =>
        ByDiskIndex(ReadWmiRows(services, "SELECT DeviceId, HealthStatus FROM MSFT_PhysicalDisk",
            row => (ReadIndex(row, "DeviceId"), ReadIndex(row, "HealthStatus")), token));

    private static Dictionary<int, T?> ByDiskIndex<T>(IEnumerable<(int? Index, T? Health)> rows) =>
        rows.Where(row => row.Index.HasValue).GroupBy(row => row.Index!.Value)
            .ToDictionary(group => group.Key, group => group.Count() == 1 ? group.Single().Health : default);

    private static async Task<ThermalRaw?> ReadThermalAsync(CancellationToken token) =>
        await TryReadAsync(() => ReadWmi(ReadThermal, token), token).ConfigureAwait(false)
        ?? await TryReadAsync(() => ReadPdhThermal(token), token).ConfigureAwait(false)
        ?? await TryReadAsync(() => ReadWmi(ReadCimThermal, token, CimV2), token).ConfigureAwait(false);

    private static ThermalRaw? ReadThermal(object services, CancellationToken token)
    {
        var values = ReadWmiRows(services, "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature",
            row => ReadNumber(row, "CurrentTemperature"), token);
        return Thermal(values, value => HardwareSensorMeasurements.IsValidTenthsKelvin(value) ? value : null);
    }

    private static ThermalRaw? ReadPdhThermal(CancellationToken token)
    {
        using var pdh = new PdhReader();
        var paths = pdh.Expand($@"\Thermal Zone Information(*)\{nameof(Temperature)}");
        token.ThrowIfCancellationRequested();
        pdh.Collect();
        var readings = paths.Select(path =>
        {
            token.ThrowIfCancellationRequested();
            var value = pdh.Gauge(path);
            return value.IsAvailable ? value.Value : (double?)null;
        });
        return Thermal(readings, HardwareSensorMeasurements.ToTenthsKelvin);
    }

    private static ThermalRaw? ReadCimThermal(object services, CancellationToken token) =>
        Thermal(ReadWmiRows(services, $"SELECT {nameof(Temperature)} FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation",
            Temperature, token), HardwareSensorMeasurements.ToTenthsKelvin);

    // Both Windows providers expose the same counter name.
    private static double? Temperature(object row) => ReadNumber(row, nameof(Temperature));

    private static ThermalRaw? Thermal(IEnumerable<double?> readings, Func<double, double?> convert)
    {
        var values = readings.OfType<double>().Select(convert).OfType<double>().ToList();
        return values.Count == 0 ? null : new ThermalRaw(values);
    }

    private static T? ReadWmi<T>(Func<object, CancellationToken, T?> read, CancellationToken token, string scope = @"root\wmi") where T : class
    {
        var locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
        if (locatorType is null) return null;

        var locator = Activator.CreateInstance(locatorType);
        object? services = null;
        try
        {
            if (locator is null) return null;
            token.ThrowIfCancellationRequested();
            services = ((dynamic)locator).ConnectServer(".", scope);
            return services is null ? null : read(services, token);
        }
        finally
        {
            ReleaseCom(services);
            ReleaseCom(locator);
        }
    }

    private static List<T> ReadWmiRows<T>(object services, string query, Func<object, T> project, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        object? results = null;
        IEnumerator? rows = null;
        var values = new List<T>();
        try
        {
            results = ((dynamic)services).ExecQuery(query);
            token.ThrowIfCancellationRequested();
            rows = ((IEnumerable)results!).GetEnumerator();
            while (rows.MoveNext())
            {
                var row = rows.Current;
                try
                {
                    token.ThrowIfCancellationRequested();
                    values.Add(project(row));
                }
                finally { ReleaseCom(row); }
                token.ThrowIfCancellationRequested();
            }
            return values;
        }
        finally
        {
            (rows as IDisposable)?.Dispose();
            ReleaseCom(rows);
            ReleaseCom(results);
        }
    }

    private static int? ReadIndex(object row, string property) =>
        int.TryParse(Convert.ToString(ReadWmiProperty(row, property), CultureInfo.InvariantCulture),
            NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static double? ReadNumber(object row, string property) =>
        double.TryParse(Convert.ToString(ReadWmiProperty(row, property), CultureInfo.InvariantCulture),
            NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static object? ReadWmiProperty(object row, string propertyName)
    {
        object? properties = null;
        object? property = null;
        try
        {
            properties = ((dynamic)row).Properties_;
            property = ((dynamic)properties!).Item(propertyName);
            return ((dynamic)property!).Value;
        }
        finally
        {
            ReleaseCom(property);
            ReleaseCom(properties);
        }
    }

    private static void ReleaseCom(object? value)
    {
        if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint sharing, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint control, IntPtr input, uint inputSize,
        [Out] byte[] output, uint outputSize, out uint returned, IntPtr overlapped);
}
