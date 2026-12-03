namespace HonorControl.Shared;

// Pickup scenes shared by the DRA-XX Fortemedia APO and the DRB-P Realtek
// service. The numeric values are the vendor scenes, not UI indices.
internal static class MicScene
{
    public const int Single = 2;
    public const int Group = 3;
    public const int Ambient = 19;
    public const int NoiseReductionOff = 33;

    public static bool TryCommand(string command, out int mode)
    {
        switch (command)
        {
            case "mic-single": mode = Single; return true;
            case "mic-group": mode = Group; return true;
            case "mic-ambient": mode = Ambient; return true;
            default: mode = 0; return false;
        }
    }

    public static bool IsWritable(int mode) => mode is Single or Group or Ambient;

    // Scene names used by the Realtek service and the HONOR PC Manager settings.
    public static string SceneKey(int mode) => mode switch
    {
        Single => "Individual",
        Group => "Multiplayer",
        Ambient => "ByPass",
        NoiseReductionOff => "CloseNoiseReduction",
        _ => ""
    };
}
