using System.Collections;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Virgil.Core.Diagnostic;

namespace Virgil.Infrastructure.Windows.Diagnostic;

public sealed class WindowsHardwareSensorProbe : IHardwareSensorProbe
{
    private static readonly HardwareSensorRaw Empty = new(null, null, [], null);
    private const int FileNotFound = 2;
    private const uint ShareReadWrite = 3;
    private const uint OpenExisting = 3;
    private const uint StoragePredictFailure = 0x002D1100;

    public async Task<HardwareSensorRaw> ReadAsync(CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        var token = deadline.Token;
        try
        {
            // A native call can outlive cancellation. Its worker still owns and releases its handles.
            var raw = await Task.Run(() => Read(token), cancellationToken).WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return raw;
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Empty;
        }
    }

    private static HardwareSensorRaw Read(CancellationToken token)
    {
        var battery = TryRead(ReadBattery, token);
        var wear = battery is { CallSucceeded: true } && (battery.BatteryFlag & 128) == 0
            ? TryRead(() => ReadWmi(ReadWear, token), token)
            : null;
        var disks = TryRead(() => ReadDisks(token), token);
        var thermal = TryRead(() => ReadWmi(ReadThermal, token), token);
        token.ThrowIfCancellationRequested();
        return new HardwareSensorRaw(battery, wear, disks ?? [], thermal);
    }

    private static T? TryRead<T>(Func<T?> read, CancellationToken token) where T : class
    {
        token.ThrowIfCancellationRequested();
        try { return read(); }
        catch (Exception)
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static BatteryRaw ReadBattery()
    {
        var succeeded = GetSystemPowerStatus(out var status);
        return new BatteryRaw(succeeded, status.AcLineStatus, status.BatteryFlag, status.BatteryLifePercent);
    }

    private static IReadOnlyList<DiskHealthRaw> ReadDisks(CancellationToken token)
    {
        var disks = new List<DiskHealthRaw>();
        var buffer = new byte[516]; // ULONG PredictFailure followed by 512 vendor bytes.
        for (var index = 0; index < 16; index++)
        {
            token.ThrowIfCancellationRequested();
            var path = @"\\.\PhysicalDrive" + index.ToString(CultureInfo.InvariantCulture);
            using var handle = CreateFile(path, 0, ShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                if (Marshal.GetLastPInvokeError() != FileNotFound) disks.Add(new(index, false, false, false));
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
        var designed = ReadWmiValues(services, "SELECT DesignedCapacity FROM BatteryStaticData", "DesignedCapacity", token, firstOnly: true);
        var full = ReadWmiValues(services, "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity", "FullChargedCapacity", token, firstOnly: true);
        return new WearRaw(designed.Count > 0 ? designed[0] : null, full.Count > 0 ? full[0] : null);
    }

    private static ThermalRaw? ReadThermal(object services, CancellationToken token)
    {
        var values = ReadWmiValues(services, "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature", "CurrentTemperature", token);
        return values.Count == 0 ? null : new ThermalRaw(values);
    }

    private static T? ReadWmi<T>(Func<object, CancellationToken, T?> read, CancellationToken token) where T : class
    {
        var locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
        if (locatorType is null) return null;

        var locator = Activator.CreateInstance(locatorType);
        object? services = null;
        try
        {
            if (locator is null) return null;
            token.ThrowIfCancellationRequested();
            services = ((dynamic)locator).ConnectServer(".", @"root\wmi");
            return services is null ? null : read(services, token);
        }
        finally
        {
            ReleaseCom(services);
            ReleaseCom(locator);
        }
    }

    private static List<double> ReadWmiValues(object services, string query, string propertyName,
        CancellationToken token, bool firstOnly = false)
    {
        token.ThrowIfCancellationRequested();
        object? results = null;
        IEnumerator? rows = null;
        var values = new List<double>();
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
                    var value = ReadWmiProperty(row, propertyName);
                    if (value is not null) values.Add(Convert.ToDouble(value, CultureInfo.InvariantCulture));
                }
                finally { ReleaseCom(row); }
                if (firstOnly) break;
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
