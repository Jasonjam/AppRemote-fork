using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace AppRemote.Windows;

internal sealed record VirtualDisplayDevice(string InstanceId, string? DriverVersion, string? InfName, uint ProblemCode);

internal static class VirtualDisplayDriver
{
    private static readonly Guid DisplayClass = new("4D36E968-E325-11CE-BFC1-08002BE10318");
    private const string HardwareId = @"ROOT\MTTVDD";
    private const uint SpdrpHardwareId = 1;
    private const uint SpdrpDriver = 9;
    private const int ErrorNoMoreItems = 259;
    public const uint DisabledProblemCode = 22;
    public const int RebootRequired = 3010;

    public static bool IsSupported => RuntimeInformation.OSArchitecture == Architecture.X64
        && Environment.OSVersion.Version.Build >= 19041;

    public static string PackageVersion
    {
        get
        {
            if (Environment.OSVersion.Version.Build < 22000) return "24.12.24";
            return "26.12.3";
        }
    }

    public static IReadOnlyList<VirtualDisplayDevice> GetDevices()
    {
        var result = new List<VirtualDisplayDevice>();
        var guid = DisplayClass;
        var set = SetupDiGetClassDevs(ref guid, null, 0, 2); // DIGCF_PRESENT.
        CheckHandle(set);
        try
        {
            for (uint index = 0; ; index++)
            {
                var data = new DeviceInfoData { Size = Marshal.SizeOf<DeviceInfoData>() };
                if (!SetupDiEnumDeviceInfo(set, index, ref data))
                {
                    if (Marshal.GetLastWin32Error() == ErrorNoMoreItems) break;
                    throw new Win32Exception();
                }
                var ids = GetProperty(set, ref data, SpdrpHardwareId);
                if (!ids.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                    .Any(id => string.Equals(id, HardwareId, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(id, "MTTVDD", StringComparison.OrdinalIgnoreCase))) continue;
                var instance = new StringBuilder(512);
                Check(SetupDiGetDeviceInstanceId(set, ref data, instance, instance.Capacity, out _));
                var driverKey = GetProperty(set, ref data, SpdrpDriver).TrimEnd('\0');
                string? version = null;
                string? infName = null;
                if (!string.IsNullOrWhiteSpace(driverKey))
                {
                    using var key = Registry.LocalMachine.OpenSubKey(
                        @"SYSTEM\CurrentControlSet\Control\Class\" + driverKey);
                    version = key?.GetValue("DriverVersion") as string;
                    infName = key?.GetValue("InfPath") as string;
                }
                var status = CM_Get_DevNode_Status(out _, out var problem, data.DevInst, 0);
                if (status != 0) problem = uint.MaxValue;
                result.Add(new VirtualDisplayDevice(instance.ToString(), version, infName, problem));
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return result;
    }

    public static int Execute(string action, string? packagePath = null)
    {
        if (!IsSupported) throw new PlatformNotSupportedException("Virtual display management requires x64 Windows 10 2004 or later.");
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            throw new UnauthorizedAccessException("Administrator permission is required.");

        var devices = GetDevices();
        if (action == "install")
        {
            if (devices.Count != 0) throw new InvalidOperationException("Virtual Display Driver is already installed.");
            return Install(packagePath);
        }
        if (devices.Count != 1)
            throw new InvalidOperationException("Exactly one Virtual Display Driver device is required.");
        var device = devices[0];
        if (action == "enable") return RunPnPUtil("/enable-device", device.InstanceId);
        if (action == "disable") return RunPnPUtil("/disable-device", device.InstanceId);
        if (action == "uninstall")
        {
            var removed = RunPnPUtil("/remove-device", device.InstanceId);
            if (removed == RebootRequired) return removed;
            if (device.InfName is { } inf && Regex.IsMatch(inf, @"^oem\d+\.inf$", RegexOptions.IgnoreCase))
                return RunPnPUtil("/delete-driver", inf);
            return 0;
        }
        throw new ArgumentException("Unknown virtual display driver action.");
    }

    private static int Install(string? packagePath)
    {
        var inf = PreparePackage(packagePath);
        var classGuid = DisplayClass;
        var set = SetupDiCreateDeviceInfoList(ref classGuid, 0);
        CheckHandle(set);
        var data = new DeviceInfoData { Size = Marshal.SizeOf<DeviceInfoData>() };
        var registered = false;
        try
        {
            Check(SetupDiCreateDeviceInfo(set, "Display", ref classGuid, null, 0, 1, ref data));
            var ids = Encoding.Unicode.GetBytes(HardwareId + "\0\0");
            Check(SetupDiSetDeviceRegistryProperty(set, ref data, SpdrpHardwareId, ids, ids.Length));
            Check(SetupDiCallClassInstaller(0x19, set, ref data)); // DIF_REGISTERDEVICE.
            registered = true;
            Check(UpdateDriverForPlugAndPlayDevices(0, HardwareId, inf, 1, out var reboot));
            if (reboot) return RebootRequired;
            return 0;
        }
        catch
        {
            if (registered) SetupDiCallClassInstaller(5, set, ref data); // DIF_REMOVE.
            throw;
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    public static string BundledPackagePath => Path.Combine(AppContext.BaseDirectory, "Drivers", "VirtualDisplay", PackageVersion + "-x64.zip");

    public static string? GetReleaseVersion(string? driverVersion)
    {
        if (driverVersion == "11.30.4.434") return "24.12.24";
        if (driverVersion == "26.12.3.103") return "26.12.3";
        return null;
    }

    private static string PreparePackage(string? packagePath)
    {
        var path = packagePath ?? BundledPackagePath;
        if (!string.Equals(Path.GetExtension(path), ".zip", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Select a signed Virtual Display Driver ZIP package.");
        if (new FileInfo(path).Length > 64 * 1024 * 1024)
            throw new InvalidDataException("Driver package is too large.");
        var bytes = File.ReadAllBytes(path);
        if (packagePath is null)
        {
            var expectedHash = "9238068C6288E05445381E7BFB111D71E1A554D44F5F9293D5156D181C83C066";
            if (PackageVersion == "24.12.24")
                expectedHash = "F93E7CE3D640C83C419B1B72D2C83B2D8E34D83E8B7BA11F3328A40D2DA82FA4";
            if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The bundled driver archive did not pass SHA-256 verification.");
        }

        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        var names = new[] { "MttVDD.cat", "MttVDD.dll", "MttVDD.inf", "vdd_settings.xml" };
        var staging = Path.Combine(Environment.SystemDirectory, "..", "Temp", "AppRemoteVdd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            foreach (var name in names)
            {
                var entries = zip.Entries.Where(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (entries.Length != 1 || entries[0].Length > 32 * 1024 * 1024)
                    throw new InvalidDataException("Missing, duplicate or oversized driver file: " + name);
                using var input = entries[0].Open();
                using var output = File.Create(Path.Combine(staging, name));
                input.CopyTo(output);
            }
            var inf = Path.Combine(staging, "MttVDD.inf");
            var text = File.ReadAllText(inf);
            if (!text.Contains(HardwareId, StringComparison.OrdinalIgnoreCase) ||
                !text.Contains(DisplayClass.ToString(), StringComparison.OrdinalIgnoreCase) ||
                !text.Contains("NTamd64", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("This is not a compatible x64 Virtual Display Driver package.");
            // Stage through Windows first, so Windows validates the driver catalog and package.
            var result = RunPnPUtil("/add-driver", inf);
            if (result != 0) throw new InvalidOperationException("Restart Windows before continuing driver installation.");
            var directory = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "VirtualDisplayDriver");
            Directory.CreateDirectory(directory);
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The driver directory is a reparse point.");
            foreach (var name in names)
            {
                var target = Path.Combine(directory, name);
                if (File.Exists(target) && (File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("The driver file is a reparse point: " + name);
                if (name == "vdd_settings.xml" && File.Exists(target)) continue;
                File.Copy(Path.Combine(staging, name), target, true);
            }
            return Path.Combine(directory, "MttVDD.inf");
        }
        finally { Directory.Delete(staging, true); }
    }

    private static int RunPnPUtil(params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start PnPUtil.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        if (process.ExitCode == 0 || process.ExitCode == RebootRequired) return process.ExitCode;
        throw new InvalidOperationException($"PnPUtil failed ({process.ExitCode}): {output.GetAwaiter().GetResult()} {error.GetAwaiter().GetResult()}");
    }

    private static string GetProperty(nint set, ref DeviceInfoData data, uint property)
    {
        var bytes = new byte[4096];
        if (!SetupDiGetDeviceRegistryProperty(set, ref data, property, out _, bytes, bytes.Length, out var size))
            return "";
        return Encoding.Unicode.GetString(bytes, 0, Math.Min(size, bytes.Length));
    }

    private static void Check(bool success)
    {
        if (!success) throw new Win32Exception();
    }

    private static void CheckHandle(nint handle)
    {
        if (handle == -1) throw new Win32Exception();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInfoData
    {
        public int Size;
        public Guid ClassGuid;
        public uint DevInst;
        public nint Reserved;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint SetupDiGetClassDevs(ref Guid classGuid, string? enumerator, nint parent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(nint set, uint index, ref DeviceInfoData data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceRegistryProperty(nint set, ref DeviceInfoData data, uint property,
        out uint propertyType, byte[] buffer, int bufferSize, out int requiredSize);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInstanceId(nint set, ref DeviceInfoData data, StringBuilder instanceId,
        int capacity, out int requiredSize);
    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_DevNode_Status(out uint status, out uint problem, uint devInst, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern nint SetupDiCreateDeviceInfoList(ref Guid classGuid, nint parent);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiCreateDeviceInfo(nint set, string name, ref Guid classGuid, string? description,
        nint parent, uint flags, ref DeviceInfoData data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiSetDeviceRegistryProperty(nint set, ref DeviceInfoData data, uint property,
        byte[] buffer, int bufferSize);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiCallClassInstaller(uint function, nint set, ref DeviceInfoData data);
    [DllImport("newdev.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool UpdateDriverForPlugAndPlayDevices(nint parent, string hardwareId, string infPath,
        uint flags, [MarshalAs(UnmanagedType.Bool)] out bool rebootRequired);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(nint set);
}
