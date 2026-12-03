using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Win32;

namespace HonorControl.Shared
{
    internal sealed class PlatformModel
    {
        public PlatformModel(string model, string marketingName, string configuration, string cpuToken, string gpuName, string dttPolicy, bool dttSceneWrites, bool gpuClockOffsets, params string[] biosVersions)
        {
            Model = model;
            MarketingName = marketingName;
            Configuration = configuration;
            CpuToken = cpuToken ?? "";
            GpuName = gpuName ?? "";
            DttPolicy = dttPolicy ?? "";
            DttSceneWrites = dttSceneWrites;
            GpuClockOffsets = gpuClockOffsets;
            BiosVersions = biosVersions ?? new string[0];
        }
        public string Model { get; private set; }
        public string MarketingName { get; private set; }
        public string Configuration { get; private set; }
        // CPU name fragment and exact NVML name that identify the verified configuration.
        // DTT scene writes and GPU clock offsets are enabled only when both the platform
        // profile and that configuration are present, so a same-model device with another
        // CPU or GPU keeps the conservative path.
        public string CpuToken { get; private set; }
        public string GpuName { get; private set; }
        // Scene DTT policy table shipped next to the backend executable.
        public string DttPolicy { get; private set; }
        public bool DttSceneWrites { get; private set; }
        public bool GpuClockOffsets { get; private set; }
        public string[] BiosVersions { get; private set; }
        public bool AcceptsBios(string version)
        {
            return BiosVersions.Any(value => string.Equals(value, (version ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
        }
        public string BiosList()
        {
            return string.Join(" / ", BiosVersions);
        }
    }

    internal sealed class PlatformIdentity
    {
        public PlatformIdentity(string model, string bios, PlatformModel profile)
        {
            Model = model ?? "";
            Bios = bios ?? "";
            Profile = profile;
        }
        public string Model { get; private set; }
        public string Bios { get; private set; }
        public PlatformModel Profile { get; private set; }
        public bool ModelSupported()
        {
            return Profile != null && Profile.Model.Length > 0;
        }
        public bool BiosAccepted()
        {
            return ModelSupported() && Profile.AcceptsBios(Bios);
        }
        public bool Supported()
        {
            return BiosAccepted();
        }
        public string BiosList()
        {
            return ModelSupported() ? Profile.BiosList() : "";
        }
        public bool DttSceneWrites()
        {
            return Supported() && Profile.DttSceneWrites;
        }
        public bool GpuClockOffsets()
        {
            return Supported() && Profile.GpuClockOffsets;
        }
        public string DttPolicyFile()
        {
            return Supported() ? Profile.DttPolicy : "";
        }
    }

    internal static class PlatformProfile
    {
        // SMBIOS identity exposed by Windows under HARDWARE\DESCRIPTION\System\BIOS.
        // SystemProductName is the OEM model code; BIOSVersion is the same SMBIOS BIOS release reported by Win32_BIOS.
        private const string BiosKey = @"HARDWARE\DESCRIPTION\System\BIOS";

        private static readonly PlatformModel[] KnownModels =
        {
            new PlatformModel("DRA-XX", "HONOR MagicBook Pro 16", "Core Ultra 5 125H / GeForce RTX 4060", "125H", "NVIDIA GeForce RTX 4060 Laptop GPU", "DraPolicies.tsv", true, true, "1.13"),
            new PlatformModel("DRB-P", "HONOR MagicBook Pro 16", "Core Ultra 5 225H / GeForce RTX 5060 Laptop GPU", "225H", "NVIDIA GeForce RTX 5060 Laptop GPU", "DrbPolicies.tsv", true, true, "3.04")
        };

        private static readonly PlatformModel Unsupported = new PlatformModel("", "", "", "", "", "", false, false);

        public static PlatformModel[] Models()
        {
            return KnownModels;
        }

        public static PlatformIdentity Read()
        {
            string model = "";
            string bios = "";
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(BiosKey))
                {
                    if (key != null)
                    {
                        model = (Convert.ToString(key.GetValue("SystemProductName")) ?? "").Trim();
                        bios = (Convert.ToString(key.GetValue("BIOSVersion")) ?? "").Trim();
                    }
                }
            }
            catch (Exception) { }
            return Identify(model, bios);
        }

        public static PlatformIdentity Identify(string model, string bios)
        {
            string normalizedModel = (model ?? "").Trim();
            string normalizedBios = (bios ?? "").Trim();
            PlatformModel profile = KnownModels.FirstOrDefault(value => string.Equals(value.Model, normalizedModel, StringComparison.OrdinalIgnoreCase)) ?? Unsupported;
            return new PlatformIdentity(normalizedModel, normalizedBios, profile);
        }

        public static string SupportedSummary()
        {
            return string.Join(" / ", KnownModels.Select(value => value.Model + " BIOS " + value.BiosList()));
        }

        // The OEM firmware method is exposed through ACPI PNP0C14. DRA-XX names
        // the WMI instance HWMI_0 while DRB-P may expose HWMI or several HWMI_*
        // method blocks, so callers must rank the instances instead of assuming one.
        public static bool IsHwmiInstance(string name)
        {
            return !String.IsNullOrEmpty(name) && name.StartsWith(@"ACPI\PNP0C14\HWMI", StringComparison.OrdinalIgnoreCase);
        }

        // 0 for the verified HWMI_0 block (and for a bare HWMI instance), the
        // numeric suffix for HWMI_<n>, and Int32.MaxValue for anything else.
        public static int HwmiInstanceOrdinal(string name)
        {
            if (!IsHwmiInstance(name)) return Int32.MaxValue;
            int separator = name.LastIndexOf('\\');
            string leaf = separator >= 0 ? name.Substring(separator + 1) : name;
            if (String.Equals(leaf, "HWMI", StringComparison.OrdinalIgnoreCase)) return 0;
            int value;
            if (leaf.Length > 5 && Int32.TryParse(leaf.Substring(5), out value)) return value;
            return Int32.MaxValue;
        }
    }
}