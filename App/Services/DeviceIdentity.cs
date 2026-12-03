using System.Text.RegularExpressions;
using HonorControl.Shared;
using Microsoft.Win32;

namespace HonorControl;

// Read-only view of the detected hardware, shared by the title bar and the About page.
// Nothing here writes to the registry or touches files outside the workspace.
internal static class DeviceIdentity
{
    private const string ProcessorKey = @"HARDWARE\DESCRIPTION\System\CentralProcessor\0";
    private const string DisplayClassKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
    private static readonly Regex FourDigits = new(@"^\d{4}$", RegexOptions.CultureInvariant);
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.CultureInvariant);

    private static readonly Lazy<PlatformIdentity> Identity = new(PlatformProfile.Read);
    private static readonly Lazy<string> CpuName = new(ReadCpu);
    private static readonly Lazy<string> GraphicsName = new(ReadGraphics);
    private static readonly Lazy<string> ConfigName = new(ReadConfiguration);

    public static PlatformIdentity Platform => Identity.Value;
    public static string Cpu => CpuName.Value;
    public static string Graphics => GraphicsName.Value;
    public static string Configuration => ConfigName.Value;

    private static string ReadCpu()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(ProcessorKey);
            string name = (Convert.ToString(key?.GetValue("ProcessorNameString")) ?? "").Trim();
            if (name.Length == 0) return "";
            foreach (string token in new[] { "(R)", "(TM)", "(R) ", " CPU" })
                name = name.Replace(token, "", StringComparison.OrdinalIgnoreCase);
            return Whitespace.Replace(name, " ").Trim();
        }
        catch { return ""; }
    }

    private static string ReadGraphics()
    {
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(DisplayClassKey);
            if (root is null) return "";
            var all = new List<string>();
            foreach (string child in root.GetSubKeyNames())
            {
                if (!FourDigits.IsMatch(child)) continue;
                try
                {
                    using var adapter = root.OpenSubKey(child);
                    string name = (Convert.ToString(adapter?.GetValue("DriverDesc")) ?? "").Trim();
                    if (name.Length > 0) all.Add(name);
                }
                catch { }
            }
            var visible = all
                .Where(name => !name.Contains("Virtual", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (visible.Length == 0) visible = all.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            return string.Join(" / ", visible);
        }
        catch { return ""; }
    }

    private static string ReadConfiguration()
    {
        var parts = new[] { Cpu, Graphics }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .ToArray();
        return parts.Length > 0 ? string.Join(" / ", parts) : Platform.ModelSupported() ? Platform.Profile.Configuration : "";
    }
}