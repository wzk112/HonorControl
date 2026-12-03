using System.Text.Json;
using HonorControl;
using HonorControl.Shared;

int mode = 3, gpuState = 1, fan = 5;
var operations = new List<string>();
Task<JsonElement> Hardware(string command)
{
    operations.Add(command);
    if (command == "gpu-dual") gpuState = 1;
    if (command == "gpu-integrated") gpuState = 0;
    if (command.StartsWith("fan-", StringComparison.Ordinal)) fan = int.Parse(command[4..]);
    mode = command switch { "firmware-smart" => 0, "firmware-performance" => 1, "firmware-hunter" => 3, _ => mode };
    object status = new { ModeCode = mode, FanPreset = fan, FanPresetLevelsAvailable = 5 };
    return Task.FromResult(JsonSerializer.SerializeToElement(command switch
    {
        "gpu-status" or "gpu-dual" or "gpu-integrated" => (object)new { StateCode = gpuState, HotPlugSupported = true, ActiveOutputAdapters = new[] { "PCI#VEN_8086" } },
        "firmware-mode" => new { ModeCode = mode },
        "firmware-status" => status,
        _ => new { Status = status }
    }));
}
void Require(bool condition, string message) { if (!condition) throw new Exception(message); }

var dra = PlatformProfile.Identify("DRA-XX", "1.13");
Require(dra.Supported() && dra.ModelSupported() && dra.BiosAccepted(), "DRA-XX BIOS 1.13 should be supported.");
Require(!PlatformProfile.Identify("DRA-XX", "1.14").Supported(), "An unverified DRA-XX BIOS was accepted.");
Require(PlatformProfile.Identify("drb-p", "3.04").Supported(), "DRB-P BIOS 3.04 should be supported case-insensitively.");
Require(!PlatformProfile.Identify("DRB-P", "1.13").Supported(), "A BIOS from another model was accepted.");
var unverified = PlatformProfile.Identify("OTHER", "3.04");
Require(!unverified.ModelSupported() && !unverified.Supported(), "An unverified model was accepted.");
Require(!unverified.DttSceneWrites() && !unverified.GpuClockOffsets() && unverified.DttPolicyFile() == "", "An unverified model must not expose DTT writes or GPU clock offsets.");
Require(!PlatformProfile.Identify("DRA-XX", "1.14").DttSceneWrites(), "An unverified BIOS must not expose DTT writes.");
Require(dra.DttSceneWrites() && dra.GpuClockOffsets(), "DRA-XX should enable scene DTT writes and GPU clock offsets.");
Require(dra.DttPolicyFile() == "DraPolicies.tsv" && dra.Profile.CpuToken == "125H", "DRA-XX should use the 125H DTT policy table.");
Require(dra.Profile.GpuName == "NVIDIA GeForce RTX 4060 Laptop GPU", "DRA-XX GPU name should be verified by NVML.");
var drb = PlatformProfile.Identify("DRB-P", "3.04");
Require(drb.DttSceneWrites() && drb.GpuClockOffsets(), "DRB-P should enable scene DTT writes and GPU clock offsets.");
Require(drb.DttPolicyFile() == "DrbPolicies.tsv" && drb.Profile.CpuToken == "225H", "DRB-P should use the 225H DTT policy table.");
Require(drb.Profile.GpuName == "NVIDIA GeForce RTX 5060 Laptop GPU", "DRB-P GPU name should be verified by NVML.");
int[][] ReadPolicies(string name) => File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, name)).Where(line => line.Length > 0)
    .Select(line => line.Split('\t').Select(int.Parse).ToArray()).ToArray();
void CheckPolicyTable(string name)
{
    var rows = ReadPolicies(name);
    Require(rows.Length == 58, name + " should keep 58 scene policies.");
    for (int index = 0; index < rows.Length; index++)
    {
        var row = rows[index];
        Require(row.Length == 10 && row[0] == index, name + " row " + index + " is malformed.");
        Require(row[1] is 0 or 1 && row[2] is 0 or 1, name + " row " + index + " mode or power source is invalid.");
        Require(row[4] is >= -1 and <= 3, name + " row " + index + " load level is invalid.");
        Require(row[5] is >= 0 and <= 140 && row[6] is >= 0 and <= 32, name + " row " + index + " DTT request is outside the probed range.");
        Require(row[7] is >= 160 and <= 173 && row[8] is >= 0 and <= 255, name + " row " + index + " fan table or EPP is invalid.");
        Require(row[9] is >= 9 and <= 65, name + " row " + index + " watt label is invalid.");
    }
}
CheckPolicyTable("DraPolicies.tsv");
CheckPolicyTable("DrbPolicies.tsv");
var draPolicies = ReadPolicies("DraPolicies.tsv");
var drbPolicies = ReadPolicies("DrbPolicies.tsv");
for (int index = 0; index < draPolicies.Length; index++)
{
    var left = draPolicies[index];
    var right = drbPolicies[index];
    for (int column = 0; column <= 8; column++)
        Require(left[column] == right[column], "DRB-P policy " + index + " must keep the probed DTT request bytes.");
    int expected = left[9] == 65 ? 56 : left[9] == 45 ? 35 : left[9];
    Require(right[9] == expected, "DRB-P policy " + index + " watt label should follow the OEM power packages.");
}
Require(!PlatformProfile.Identify("", "").ModelSupported(), "An empty identity was accepted.");
Require(PlatformProfile.HwmiInstanceOrdinal(@"ACPI\PNP0C14\HWMI_0") == 0, "HWMI_0 should be the primary method block.");
Require(PlatformProfile.HwmiInstanceOrdinal(@"ACPI\PNP0C14\HWMI") == 0, "A bare HWMI instance should rank as the primary block.");
Require(PlatformProfile.HwmiInstanceOrdinal(@"ACPI\PNP0C14\HWMI_12") == 12, "A numbered HWMI method block should keep its ordinal.");
Require(PlatformProfile.HwmiInstanceOrdinal(@"ACPI\PNP0C14\HWMI_1") < PlatformProfile.HwmiInstanceOrdinal(@"ACPI\PNP0C14\HWMI_2"), "HWMI method blocks should rank by ordinal.");
Require(PlatformProfile.HwmiInstanceOrdinal(@"ACPI\PNP0C14\DSarDev_0") == int.MaxValue, "A non-HWMI ACPI WMI block must not be selected.");
Require(!PlatformProfile.IsHwmiInstance(""), "An empty instance name must be rejected.");
var fanMap = FanProfile.Parse(new[] { "version=1", "probed=1", "1=161", "2=162", "3=163", "4=164", "5=160" });
Require(FanProfile.IsUsable(fanMap), "A complete learned fan map should be usable.");
Require(FanProfile.LevelForSelector(163, fanMap) == 3, "A learned fan readback value should map back to its level.");
Require(FanProfile.ExpectedReadback(4, fanMap) == 164, "A learned fan level should use its readback value.");
Require(FanProfile.LevelForSelector(0xAB, new FanMap()) == 2, "Without a learned map the legacy selector mapping must stay unchanged.");
Require(FanProfile.ExpectedReadback(2, new FanMap()) == 0xAB, "Without a learned map the selector byte is the expected readback.");
Require(FanProfile.SelectorForLevel(5) == 0xA0 && FanProfile.SelectorForLevel(0) == 0, "Fan selector ordering must stay compatible.");
Require(FanProfile.Parse(FanProfile.Serialize(fanMap)).Readback.Count == 5, "The fan map should round-trip through the persisted format.");
Require(!FanProfile.IsUsable(FanProfile.Parse(new[] { "probed=1", "1=5", "2=5" })), "Duplicate fan readback values must not be treated as usable.");
Require(FanProfile.IsUsable(FanProfile.Parse(new[] { "probed=1", "1=161", "2=162", "3=163" })), "A map for the levels supported by the current power supply should be usable.");
Require(FanProfile.Serialize(new FanMap())[0] == "version=" + FanProfile.MapVersion, "The persisted fan map should carry the current map version.");
Console.WriteLine("Platform profiles: DRA-XX/1.13 and DRB-P/3.04 accepted; DTT writes and GPU offsets scoped per verified CPU and GPU; other model or BIOS rejected.");

Directory.CreateDirectory(RuntimeIdentity.UserState);
if (args is ["manual-performance"])
{
    string config = Path.Combine(RuntimeIdentity.UserState, "auto-performance.txt");
    string journal = Path.Combine(RuntimeIdentity.UserState, "auto-performance-restore.json");
    const string baseline = "{\"Original\":3,\"Fan\":5,\"Applied\":1}";
    File.WriteAllText(config, "1");
    File.WriteAllText(journal, baseline);
    bool reject = true;
    var controller = new PerformanceController(command => reject ? throw new InvalidOperationException("Power condition rejected.") : Hardware(command));
    bool failed = false;
    try { await controller.ApplyManualAsync("firmware-hunter"); } catch (InvalidOperationException) { failed = true; }
    Require(failed && File.ReadAllText(config) == "1" && File.ReadAllText(journal) == baseline, "A rejected switch disabled automatic scheduling or lost its restore record.");
    reject = false;
    await controller.ApplyManualAsync("firmware-hunter");
    Require(mode == 3 && File.ReadAllText(config) == "0" && !File.Exists(journal), "A successful manual switch did not release automatic ownership.");
    var session = new GameSessionTracker();
    var now = DateTimeOffset.UtcNow;
    Require(session.Update(17, "overwatch.exe", ["overwatch.exe"], now) == 17, "The foreground game was not recognized.");
    Require(session.Update(-1, "HonorControl.exe", ["overwatch.exe"], now.AddMinutes(2)) == 17, "Returning to Honor Control lost the running game.");
    Require(session.Update(-1, "explorer.exe", [], now.AddMinutes(2).AddSeconds(20)) == 1, "The game launch transition lost its grace period.");
    Require(session.Update(-1, "explorer.exe", [], now.AddMinutes(3)) == -1, "An exited game kept its mode indefinitely.");
    Require(session.Update(-1, "explorer.exe", ["gtavlauncher.exe"], now.AddMinutes(5)) == -1, "A background launcher incorrectly kept the game mode.");
    Require(session.Update(1, "eadesktop.exe", ["eadesktop.exe"], now.AddMinutes(6)) == -1, "The EA client incorrectly entered game mode.");
    foreach (string executable in new[] { "cs2.exe", "League of Legends.exe", "TslGame.exe", "YuanShen.exe", "StarRail.exe" })
        Require(SceneCatalog.Classify(executable) == 1, "A common game main process is missing.");
    Console.WriteLine("Manual rejection preserves automatic scheduling. Successful switching releases ownership.");
    return;
}
var gpu = new GpuController(Hardware);
string gpuConfig = Path.Combine(RuntimeIdentity.UserState, "gpu-mode.txt");
bool rejected = false;
try { await gpu.ConfigureAsync("integrated"); } catch (InvalidOperationException) { rejected = true; }
Require(rejected && gpuState == 1, "HUNTER integrated-only guard failed.");
mode = 0;
await gpu.ConfigureAsync("integrated");
Require(gpuState == 1, "GPU was disabled before the idle grace period.");
await Task.Delay(11000);
await gpu.ReadAsync();
Require(gpuState == 0 && File.Exists(Path.Combine(RuntimeIdentity.UserState, "gpu-restore.flag")), "GPU idle transition was not journaled.");
await gpu.ConfigureAsync("disabled");
Require(gpuState == 1 && !File.Exists(Path.Combine(RuntimeIdentity.UserState, "gpu-restore.flag")), "GPU ownership restoration failed.");

Require(PerformanceController.SelectMode(1, true, true, false) == 3, "Game HUNTER selection failed.");
Require(PerformanceController.SelectMode(1, true, false, false) == 1, "PD fallback selection failed.");
Require(PerformanceController.SelectMode(13, true, true, false) == 1, "Creative mode selection failed.");
Require(PerformanceController.SelectMode(1, false, true, false) == 0, "Battery mode selection failed.");
Require(PerformanceController.SelectMode(17, true, true, true) == 0, "Battery saver selection failed.");

mode = 1;
File.WriteAllText(Path.Combine(RuntimeIdentity.UserState, "auto-performance-restore.json"), "{\"Original\":3,\"Fan\":5,\"Applied\":1}");
var performance = new PerformanceController(Hardware, firmwareMode => gpu.AlignWithModeAsync(firmwareMode));
using var stop = new CancellationTokenSource(300);
try { await performance.RunAsync(stop.Token); } catch (OperationCanceledException) { }
Require(mode == 3 && fan == 5 && !File.Exists(Path.Combine(RuntimeIdentity.UserState, "auto-performance-restore.json")), "Interrupted automatic performance recovery failed.");
Require(File.ReadAllText(gpuConfig).Trim() == "dual", "Restoring HUNTER did not select both GPUs.");
await performance.ApplyManualAsync("firmware-smart");
Require(File.ReadAllText(gpuConfig).Trim() == "integrated", "Smart mode did not select integrated graphics.");
await performance.ApplyManualAsync("firmware-performance");
Require(File.ReadAllText(gpuConfig).Trim() == "integrated", "Performance mode changed the GPU policy.");
await gpu.ConfigureAsync("dual");
await performance.ApplyManualAsync("firmware-performance");
Require(File.ReadAllText(gpuConfig).Trim() == "dual", "Performance mode changed an explicit dual-GPU policy.");
Require(MicScene.TryCommand("mic-single", out int micSingle) && micSingle == MicScene.Single, "Single-person pickup mapping failed.");
Require(MicScene.TryCommand("mic-group", out int micGroup) && micGroup == MicScene.Group, "Group pickup mapping failed.");
Require(MicScene.TryCommand("mic-ambient", out int micAmbient) && micAmbient == MicScene.Ambient, "Ambient pickup mapping failed.");
Require(!MicScene.TryCommand("mic-noise-off", out _), "An unknown pickup command was accepted.");
Require(MicScene.IsWritable(MicScene.Single) && MicScene.IsWritable(MicScene.Group) && MicScene.IsWritable(MicScene.Ambient) && !MicScene.IsWritable(MicScene.NoiseReductionOff), "Pickup mode writability is wrong.");
Require(MicScene.SceneKey(MicScene.Single) == "Individual" && MicScene.SceneKey(MicScene.Group) == "Multiplayer" && MicScene.SceneKey(MicScene.Ambient) == "ByPass" && MicScene.SceneKey(MicScene.NoiseReductionOff) == "CloseNoiseReduction" && MicScene.SceneKey(0) == "", "Pickup scene keys changed.");
Console.WriteLine(JsonSerializer.Serialize(new { Verified = true, GpuIdleDelay = true, GpuRestored = true, HunterGuard = true, PerformanceSelection = true, PerformanceRestored = true, PickupScenes = true, Operations = operations }));

namespace HonorControl.Shared
{
    internal static class RuntimeIdentity
    {
        public static string UserState => Path.Combine(AppContext.BaseDirectory, "state");
        public static string PauseFile => Path.Combine(UserState, "pause.flag");
    }
}
