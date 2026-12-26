using System.Runtime.InteropServices;

namespace XtremePlays.App.Services;

/// <summary>
/// Routes one process's render audio to a chosen endpoint through the
/// same per-app policy Windows Settings > Sound > Volume mixer uses
/// (IAudioPolicyConfigFactory.SetPersistedDefaultAudioEndpoint).
/// Browser pages hide output-device labels until media permission is
/// granted, so the web setSinkId route alone cannot reliably move
/// WebView2 audio; this moves the whole browser process instead.
/// Undocumented interface: activation IID differs before/after
/// Windows build 21390, vtable layout is the same; both are tried and
/// every failure is reported as false so callers can fall back.
/// </summary>
public static class PerAppAudioRouting
{
    private const int ERender = 0;
    private static readonly int[] Roles = [0, 1, 2]; // Console, Multimedia, Communications

    /// <summary>Point processId (and its child processes) at endpointId,
    /// or back at the Windows default when endpointId is null.</summary>
    public static bool RouteProcessTree(uint processId, string? endpointId)
    {
        if (processId == 0) return false;
        var device = endpointId is null
            ? ""
            : @"\\?\SWD#MMDEVAPI#" + endpointId + @"#{e6327cad-dcec-4949-ae8a-991e976a79d2}";
        var pids = new List<uint> { processId };
        pids.AddRange(DescendantPids(processId));
        var any = false;
        foreach (var pid in pids)
            any |= RouteProcess(pid, device);
        return any;
    }

    private static bool RouteProcess(uint processId, string device)
    {
        foreach (var factory in Factories())
        {
            try
            {
                var ok = true;
                foreach (var role in Roles)
                {
                    var hr = factory.Set(processId, ERender, role, device);
                    ok &= hr >= 0;
                }
                if (ok) return true;
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException
                                       or EntryPointNotFoundException or DllNotFoundException)
            {
                CrashLog.Write("PerAppAudioRouting", ex);
            }
            finally
            {
                factory.Dispose();
            }
        }
        return false;
    }

    private sealed class Factory(object com) : IDisposable
    {
        public int Set(uint pid, int flow, int role, string device)
        {
            var hr = WindowsCreateString(device, device.Length, out var hstring);
            if (hr < 0) return hr;
            try
            {
                return com switch
                {
                    IAudioPolicyConfigFactory21H2 f =>
                        f.SetPersistedDefaultAudioEndpoint(pid, flow, role, hstring),
                    IAudioPolicyConfigFactoryDownlevel f =>
                        f.SetPersistedDefaultAudioEndpoint(pid, flow, role, hstring),
                    _ => unchecked((int)0x80004002),
                };
            }
            finally
            {
                WindowsDeleteString(hstring);
            }
        }

        public void Dispose()
        {
            if (Marshal.IsComObject(com)) Marshal.ReleaseComObject(com);
        }
    }

    private static IEnumerable<Factory> Factories()
    {
        // Newer IID first on current Windows, older first downlevel;
        // the other is still tried if activation fails.
        var modernFirst = Environment.OSVersion.Version.Build >= 21390;
        var iids = modernFirst
            ? new[] { typeof(IAudioPolicyConfigFactory21H2), typeof(IAudioPolicyConfigFactoryDownlevel) }
            : new[] { typeof(IAudioPolicyConfigFactoryDownlevel), typeof(IAudioPolicyConfigFactory21H2) };
        foreach (var type in iids)
        {
            var factory = TryActivate(type);
            if (factory is not null) yield return factory;
        }
    }

    private static Factory? TryActivate(Type interfaceType)
    {
        var className = "Windows.Media.Internal.AudioPolicyConfig";
        if (WindowsCreateString(className, className.Length, out var hstring) < 0)
            return null;
        try
        {
            var iid = interfaceType.GUID;
            var hr = RoGetActivationFactory(hstring, ref iid, out var obj);
            return hr >= 0 && obj is not null ? new Factory(obj) : null;
        }
        catch (Exception ex) when (ex is COMException or EntryPointNotFoundException
                                   or DllNotFoundException)
        {
            CrashLog.Write("PerAppAudioRouting.Activate", ex);
            return null;
        }
        finally
        {
            WindowsDeleteString(hstring);
        }
    }

    // ------------------------------------------------ child processes
    private static IReadOnlyList<uint> DescendantPids(uint rootPid)
    {
        var children = new Dictionary<uint, List<uint>>();
        var snapshot = CreateToolhelp32Snapshot(0x2, 0); // TH32CS_SNAPPROCESS
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1)) return [];
        try
        {
            var entry = new ProcessEntry32 { Size = (uint)Marshal.SizeOf<ProcessEntry32>() };
            if (!Process32First(snapshot, ref entry)) return [];
            do
            {
                if (!children.TryGetValue(entry.ParentProcessId, out var list))
                    children[entry.ParentProcessId] = list = [];
                list.Add(entry.ProcessId);
            } while (Process32Next(snapshot, ref entry));
        }
        finally
        {
            CloseHandle(snapshot);
        }
        var result = new List<uint>();
        var queue = new Queue<uint>([rootPid]);
        var seen = new HashSet<uint> { rootPid };
        while (queue.Count > 0)
        {
            var pid = queue.Dequeue();
            if (!children.TryGetValue(pid, out var list)) continue;
            foreach (var child in list)
            {
                if (!seen.Add(child)) continue;
                result.Add(child);
                queue.Enqueue(child);
            }
        }
        return result;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("combase.dll")]
    private static extern int WindowsCreateString(
        [MarshalAs(UnmanagedType.LPWStr)] string source, int length, out IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(
        IntPtr classId, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object factory);

    // Vtable: IInspectable (6 slots, handled by the runtime) + 19
    // unrelated methods, then the persisted-endpoint trio.
    [ComImport]
    [Guid("ab3d4648-e242-459f-b02f-541c70306324")]
    [InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
    private interface IAudioPolicyConfigFactory21H2
    {
        int __incomplete01(); int __incomplete02(); int __incomplete03();
        int __incomplete04(); int __incomplete05(); int __incomplete06();
        int __incomplete07(); int __incomplete08(); int __incomplete09();
        int __incomplete10(); int __incomplete11(); int __incomplete12();
        int __incomplete13(); int __incomplete14(); int __incomplete15();
        int __incomplete16(); int __incomplete17(); int __incomplete18();
        int __incomplete19();
        [PreserveSig]
        int SetPersistedDefaultAudioEndpoint(uint processId, int flow, int role, IntPtr deviceId);
        [PreserveSig]
        int GetPersistedDefaultAudioEndpoint(uint processId, int flow, int role, out IntPtr deviceId);
        [PreserveSig]
        int ClearAllPersistedApplicationDefaultEndpoints();
    }

    [ComImport]
    [Guid("2a59116d-6c4f-45e0-a74f-707e3fef9258")]
    [InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
    private interface IAudioPolicyConfigFactoryDownlevel
    {
        int __incomplete01(); int __incomplete02(); int __incomplete03();
        int __incomplete04(); int __incomplete05(); int __incomplete06();
        int __incomplete07(); int __incomplete08(); int __incomplete09();
        int __incomplete10(); int __incomplete11(); int __incomplete12();
        int __incomplete13(); int __incomplete14(); int __incomplete15();
        int __incomplete16(); int __incomplete17(); int __incomplete18();
        int __incomplete19();
        [PreserveSig]
        int SetPersistedDefaultAudioEndpoint(uint processId, int flow, int role, IntPtr deviceId);
        [PreserveSig]
        int GetPersistedDefaultAudioEndpoint(uint processId, int flow, int role, out IntPtr deviceId);
        [PreserveSig]
        int ClearAllPersistedApplicationDefaultEndpoints();
    }
}
