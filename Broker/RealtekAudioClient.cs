using System.ComponentModel;
using System.Runtime.InteropServices;
using HonorControl.Shared;

namespace HonorControl;

// Realtek Audio Universal Service bridge. DRB-P exposes the internal microphone
// pickup presets through this COM service; DRA-XX keeps using the Fortemedia APO.
internal sealed class RealtekAudioClient : IDisposable
{
    // Vendor service protocol observed on DRB-P (Realtek Audio Universal Service 1.1.716.1).
    private const int AllowAccessOffset = 0x38;
    private const int ServiceCommandIntOffset = 0x48;
    private const int ReleaseOffset = 0x10;
    private const int MicrophoneSupportCommand = 0x10000220;
    private const int MicrophoneModeCommand = 0x10000222;
    private const int SetMicrophoneModeCommand = 0x10000223;
    private const int AccessCode = 0x9C6BE2;
    private const uint ChangedModeError = 0x80010106;
    private const uint LocalServerContext = 4;
    private const uint AllContext = 0x17;
    private const int CaptureFlow = 1;
    private const int ActiveState = 1;
    private const int CommunicationsRole = 1;
    private const int ConsoleRole = 0;
    private const int MultimediaRole = 2;

    private static readonly Guid ServiceClass = new("615ac66b-72c3-4deb-8f22-19b372142787");
    private static readonly Guid ServiceInterface = new("5ff6484c-1bc1-49e6-b61f-a207d656cbdc");
    private static readonly Guid EnumeratorClass = new("bcde0395-e52f-467c-8e3d-c4579291692e");
    private static readonly Guid EnumeratorInterface = new("a95664d2-9614-4f35-a746-de8db63617e6");

    private readonly bool _uninitializeCom;
    private readonly nint _service;
    private readonly AllowAccessDelegate _allowAccess;
    private readonly ServiceCommandDelegate _command;

    public RealtekAudioClient()
    {
        int initialized = CoInitializeEx(0, 0); // COINIT_MULTITHREADED
        _uninitializeCom = initialized >= 0;
        if (initialized < 0 && initialized != unchecked((int)ChangedModeError))
            throw new InvalidOperationException("无法初始化 Realtek 音频服务所需的 COM 环境。", new Win32Exception(initialized));
        try
        {
            Guid classId = ServiceClass;
            Guid interfaceId = ServiceInterface;
            int result = CoCreateInstance(ref classId, 0, LocalServerContext, ref interfaceId, out _service);
            if (result < 0 || _service == 0)
                throw new InvalidOperationException("无法连接 Realtek 音频服务。", new Win32Exception(result));
            _allowAccess = Delegate<AllowAccessDelegate>(_service, AllowAccessOffset);
            _command = Delegate<ServiceCommandDelegate>(_service, ServiceCommandIntOffset);
            result = _allowAccess(_service, AccessCode);
            if (result < 0)
                throw new InvalidOperationException("Realtek 音频服务拒绝了拾音模式访问。", new Win32Exception(result));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public int Mode(string endpoint)
    {
        Check(Command(endpoint, MicrophoneModeCommand, 0, out int mode), "无法读取 Realtek 麦克风拾音模式。");
        return mode;
    }

    public int Apply(string endpoint, int mode)
    {
        if (!MicScene.IsWritable(mode)) throw new ArgumentException("未知的麦克风拾音模式。");
        if (!SupportsMicrophone(endpoint)) throw new InvalidOperationException("Realtek 驱动未确认内置麦克风阵列的拾音支持。");
        if (Mode(endpoint) == mode) return mode;
        int result = Command(endpoint, SetMicrophoneModeCommand, mode, out _);
        if (result == 1) throw new InvalidOperationException("当前 Realtek 音频驱动未提供所选的拾音模式。");
        Check(result, "Realtek 驱动拒绝拾音模式设置。");
        if (Mode(endpoint) != mode) throw new InvalidOperationException("Realtek 麦克风拾音模式读回不一致。");
        return mode;
    }

    // The internal array is the only capture endpoint that answers the pickup
    // capability command; prefer the current communications default among those.
    public string FindMicrophone()
    {
        string? preferred = DefaultCapture();
        using var enumerator = new ComHandle(CreateEnumerator());
        nint devices = 0;
        string? fallback = null;
        try
        {
            int result = Delegate<EnumAudioEndpointsDelegate>(enumerator.Value, 0x18)(enumerator.Value, CaptureFlow, ActiveState, out devices);
            if (result < 0 || devices == 0) throw new InvalidOperationException("找不到 Windows 录音端点。", new Win32Exception(result));
            result = Delegate<CollectionCountDelegate>(devices, 0x18)(devices, out int count);
            if (result < 0) throw new InvalidOperationException("无法枚举 Windows 录音端点。", new Win32Exception(result));
            var item = Delegate<CollectionItemDelegate>(devices, 0x20);
            for (int index = 0; index < count; index++)
            {
                nint device = 0;
                if (item(devices, index, out device) < 0 || device == 0) continue;
                try
                {
                    string? id = DeviceId(device);
                    if (id is null || !SupportsMicrophone(id)) continue;
                    if (preferred is not null && string.Equals(id, preferred, StringComparison.OrdinalIgnoreCase)) return id;
                    fallback ??= id;
                }
                finally { Release(device); }
            }
        }
        finally { if (devices != 0) Release(devices); }
        return fallback ?? throw new InvalidOperationException("未找到支持拾音模式的 Realtek 内置麦克风阵列。");
    }

    private bool SupportsMicrophone(string endpoint) =>
        Command(endpoint, MicrophoneSupportCommand, 0, out int supported) >= 0 && supported != 0;

    private int Command(string endpoint, int command, int value, out int response) =>
        _command(_service, endpoint, unchecked((uint)command), 0, value, out response);

    private static void Check(int result, string message)
    {
        if (result == 0) return;
        throw new InvalidOperationException(message, result < 0 ? new Win32Exception(result) : null);
    }

    private static nint CreateEnumerator()
    {
        Guid classId = EnumeratorClass;
        Guid interfaceId = EnumeratorInterface;
        int result = CoCreateInstance(ref classId, 0, AllContext, ref interfaceId, out nint enumerator);
        if (result < 0 || enumerator == 0) throw new InvalidOperationException("无法枚举 Windows 录音端点。", new Win32Exception(result));
        return enumerator;
    }

    private static string? DefaultCapture()
    {
        using var enumerator = new ComHandle(CreateEnumerator());
        var getDefault = Delegate<GetDefaultAudioEndpointDelegate>(enumerator.Value, 0x20);
        foreach (int role in new[] { CommunicationsRole, ConsoleRole, MultimediaRole })
        {
            nint device = 0;
            if (getDefault(enumerator.Value, CaptureFlow, role, out device) < 0 || device == 0) continue;
            try
            {
                string? id = DeviceId(device);
                if (id is not null) return id;
            }
            finally { Release(device); }
        }
        return null;
    }

    private static string? DeviceId(nint device)
    {
        nint text = 0;
        try
        {
            if (Delegate<DeviceIdDelegate>(device, 0x28)(device, out text) < 0 || text == 0) return null;
            return Marshal.PtrToStringUni(text);
        }
        finally { if (text != 0) CoTaskMemFree(text); }
    }

    private static T Delegate<T>(nint instance, int offset) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), offset));

    private static void Release(nint instance) =>
        Delegate<ReleaseDelegate>(instance, ReleaseOffset)(instance);

    public void Dispose()
    {
        if (_service != 0) Release(_service);
        if (_uninitializeCom) CoUninitialize();
    }

    private sealed class ComHandle : IDisposable
    {
        public nint Value { get; }
        public ComHandle(nint value) => Value = value;
        public void Dispose() { if (Value != 0) Release(Value); }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int AllowAccessDelegate(nint instance, int accessCode);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int ServiceCommandDelegate(nint instance, [MarshalAs(UnmanagedType.LPWStr)] string endpoint, uint command, int index, int value, out int response);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int ReleaseDelegate(nint instance);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int GetDefaultAudioEndpointDelegate(nint instance, int flow, int role, out nint device);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int EnumAudioEndpointsDelegate(nint instance, int flow, int state, out nint devices);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int CollectionCountDelegate(nint instance, out int count);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int CollectionItemDelegate(nint instance, int index, out nint device);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int DeviceIdDelegate(nint instance, out nint id);

    [DllImport("ole32.dll", PreserveSig = true)]
    private static extern int CoCreateInstance(ref Guid classId, nint outer, uint context, ref Guid interfaceId, out nint instance);
    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(nint reserved, uint mode);
    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();
    [DllImport("ole32.dll")]
    private static extern void CoTaskMemFree(nint memory);
}
