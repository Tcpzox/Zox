using System.IO;
using System.Runtime.InteropServices;
using Zox.Core.Storage;

namespace Zox.App;

/// <summary>
/// The bundled WinDivert 2.2.2 runtime: extracts WinDivert.dll and the signed
/// WinDivert64.sys beside it under %LOCALAPPDATA%\Zox\native and resolves the
/// entry points the character desync needs.
///
/// WHY DYNAMIC LOADING. Zox ships as a single-file exe, so there is no loose
/// WinDivert.dll next to it for DllImport to find. The pair is embedded as
/// resources, written out once, and loaded by absolute path. The driver stays
/// the official signed file from the upstream release; nothing here patches
/// or re-signs it. Needs administrator: WinDivert installs its kernel service
/// on the first WinDivertOpen.
/// </summary>
internal static class WinDivert
{
    public const int LayerNetwork = 0;

    /// <summary>
    /// Size of WINDIVERT_ADDRESS in WinDivert 2.2.x: INT64 Timestamp (8),
    /// 32 bits of Layer/Event/flags (4), Reserved2 (4), 64-byte union.
    /// </summary>
    public const int AddressSize = 80;

    /// <summary>
    /// The Layer..Reserved1 bitfield word sits at offset 8; the Outbound bit is
    /// bit 17 of the struct - bit 1 of byte 10 (Sniffed is bit 0 there).
    /// </summary>
    public const int OutboundByteOffset = 10;
    public const byte OutboundMask = 0x02;

    /// <summary>WINDIVERT_MTU_MAX from windivert.h: 40 + 0xFFFF.</summary>
    public const int MtuMax = 40 + 0xFFFF;

    /// <summary>WINDIVERT_SHUTDOWN_BOTH: wake both a blocked recv and send.</summary>
    public const int ShutdownBoth = 0x3;

    private const string DllResource = "Zox.Native.WinDivert.dll";
    private const string SysResource = "Zox.Native.WinDivert64.sys";
    private const string FolderName = "windivert-2.2.2";

    private static readonly object Gate = new();
    private static IntPtr _library;
    private static OpenFn? _open;
    private static RecvFn? _recv;
    private static SendFn? _send;
    private static ShutdownFn? _shutdown;
    private static CloseFn? _close;

    // WinDivert uses the default C calling convention (cdecl on x86; the single
    // Windows x64 convention on x64, which is the only platform Zox builds for).
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr OpenFn(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string filter, int layer, short priority, ulong flags);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate bool RecvFn(
        IntPtr handle, IntPtr packet, uint packetLen, out uint recvLen, IntPtr address);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate bool SendFn(
        IntPtr handle, IntPtr packet, uint packetLen, IntPtr sendLen, IntPtr address);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate bool ShutdownFn(IntPtr handle, int how);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate bool CloseFn(IntPtr handle);

    public static bool IsInvalid(IntPtr handle) =>
        handle == IntPtr.Zero || handle == new IntPtr(-1);

    /// <summary>
    /// Extract the embedded pair (when missing or a different size) and load
    /// the DLL by absolute path. Returns false with a human reason when the
    /// resources are missing or the DLL cannot be loaded.
    /// </summary>
    public static bool TryEnsureLoaded(out string error)
    {
        lock (Gate)
        {
            if (_open is not null)
            {
                error = "";
                return true;
            }

            try
            {
                string directory = Path.Combine(AppPaths.Instance.NativeDir, FolderName);
                Directory.CreateDirectory(directory);
                string dllPath = Path.Combine(directory, "WinDivert.dll");
                string sysPath = Path.Combine(directory, "WinDivert64.sys");

                Extract(DllResource, dllPath);
                Extract(SysResource, sysPath);

                IntPtr library = NativeLibrary.Load(dllPath);
                _open = Resolve<OpenFn>(library, "WinDivertOpen");
                _recv = Resolve<RecvFn>(library, "WinDivertRecv");
                _send = Resolve<SendFn>(library, "WinDivertSend");
                _shutdown = Resolve<ShutdownFn>(library, "WinDivertShutdown");
                _close = Resolve<CloseFn>(library, "WinDivertClose");
                _library = library;
                error = "";
                return true;
            }
            catch (Exception ex)
            {
                _open = null;
                _recv = null;
                _send = null;
                _shutdown = null;
                _close = null;
                error = ex.Message;
                return false;
            }
        }
    }

    /// <summary>Open a capture+reinject handle. INVALID_HANDLE_VALUE on failure.</summary>
    public static IntPtr Open(string filter, out int win32Error)
    {
        win32Error = 0;
        if (_open is null)
            return new IntPtr(-1);

        IntPtr handle = _open(filter, LayerNetwork, 0, 0);
        if (IsInvalid(handle))
        {
            win32Error = Marshal.GetLastWin32Error();
            return new IntPtr(-1);
        }

        return handle;
    }

    public static bool Recv(
        IntPtr handle, IntPtr packet, uint packetLen, out uint recvLen, IntPtr address)
    {
        recvLen = 0;
        return _recv is not null && _recv(handle, packet, packetLen, out recvLen, address);
    }

    public static bool Send(IntPtr handle, IntPtr packet, uint packetLen, IntPtr address) =>
        _send is not null && _send(handle, packet, packetLen, IntPtr.Zero, address);

    public static void Shutdown(IntPtr handle, int how) => _shutdown?.Invoke(handle, how);

    public static void Close(IntPtr handle) => _close?.Invoke(handle);

    /// <summary>
    /// The Win32 codes WinDivertOpen actually returns in the field, phrased as
    /// something a person can act on. "It does nothing" is answered with the
    /// reason instead of a silent no-op.
    /// </summary>
    public static string DescribeOpenError(int code) => code switch
    {
        5 => "access denied - run Zox as administrator",
        577 or 1275 => "Windows blocked the WinDivert driver (signature or driver policy)",
        2 or 3 => "the WinDivert driver files could not be written under %LOCALAPPDATA%\\Zox\\native",
        87 => "Windows rejected the WinDivert filter",
        1060 or 1117 => "the WinDivert driver service failed to start",
        _ => $"WinDivert could not open the filter (Win32 error {code})",
    };

    private static void Extract(string resourceName, string path)
    {
        using Stream? stream = typeof(WinDivert).Assembly.GetManifestResourceStream(resourceName);
        if (stream is null)
            throw new InvalidOperationException($"the embedded resource '{resourceName}' is missing");

        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);

        // Same length means the previous extraction is still there (same pair,
        // same version). Rewriting a driver file that a live handle has loaded
        // only invites a sharing violation.
        if (File.Exists(path) && new FileInfo(path).Length == bytes.Length)
            return;

        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
            catch
            {
                // A stale temp file is harmless; the real pair is what matters.
            }
        }
    }

    private static T Resolve<T>(IntPtr library, string export) where T : Delegate
    {
        IntPtr address = NativeLibrary.GetExport(library, export);
        if (address == IntPtr.Zero)
            throw new InvalidOperationException($"WinDivert.dll is missing {export}");

        return Marshal.GetDelegateForFunctionPointer<T>(address);
    }
}
