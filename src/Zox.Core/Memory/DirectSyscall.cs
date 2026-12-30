using System.Runtime.InteropServices;

namespace Zox.Core.Memory;

/// <summary>
/// Direct-syscall memory operations for the optional "Direct syscall" method.
/// SSNs are read from the ntdll Nt* export prologues once at startup, then
/// three tiny stubs are emitted in our own executable page:
///
///   4C 8B D1       mov r10, rcx
///   B8 xx xx 00 00 mov eax, ssn
///   0F 05          syscall
///   C3             ret
///
/// A user-mode hook on the ntdll wrapper is never entered. If the expected
/// prologue is not found (unusual Windows build / hardened ntdll), the
/// availability flag stays false and ProcessMemory falls back to the normal
/// P/Invoke path rather than making every write fail.
/// </summary>
internal static class DirectSyscall
{
    private const int StubSize = 16;
    private const int StubCount = 3;
    private const int SsnMax = 0x1000;

    private static readonly object Gate = new();
    private static volatile bool _tried;
    private static volatile bool _available;
    private static NtWriteFn? _write;
    private static NtReadFn? _read;
    private static NtProtectFn? _protect;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int NtWriteFn(
        IntPtr process, nuint address, IntPtr buffer, nint size, out nint written);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int NtReadFn(
        IntPtr process, nuint address, IntPtr buffer, nint size, out nint read);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int NtProtectFn(
        IntPtr process, ref nuint baseAddress, ref nuint regionSize,
        uint newProtect, out uint oldProtect);

    public static bool IsAvailable
    {
        get
        {
            EnsureInit();
            return _available;
        }
    }

    public static bool TryWrite(IntPtr process, nuint address,
        ReadOnlySpan<byte> data, out nint written)
    {
        written = 0;
        EnsureInit();
        if (_write is null || data.Length == 0)
            return false;

        byte[] bytes = data.ToArray();
        GCHandle pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            int status = _write(process, address, pin.AddrOfPinnedObject(),
                bytes.Length, out written);
            return status == 0 && written == bytes.Length;
        }
        finally
        {
            pin.Free();
        }
    }

    public static bool TryRead(IntPtr process, nuint address, byte[] buffer,
        int count, out nint read)
    {
        read = 0;
        EnsureInit();
        if (_read is null || count <= 0 || buffer.Length < count)
            return false;

        GCHandle pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            int status = _read(process, address, pin.AddrOfPinnedObject(),
                count, out read);
            return status == 0 && read == count;
        }
        finally
        {
            pin.Free();
        }
    }

    public static bool TryProtect(IntPtr process, nuint address, nuint size,
        uint newProtect, out uint oldProtect)
    {
        oldProtect = 0;
        EnsureInit();
        if (_protect is null)
            return false;

        nuint baseAddress = address;
        nuint regionSize = size;
        int status = _protect(process, ref baseAddress, ref regionSize,
            newProtect, out oldProtect);
        return status == 0;
    }

    private static void EnsureInit()
    {
        if (_tried)
            return;
        lock (Gate)
        {
            if (_tried)
                return;
            _tried = true;
            try
            {
                int ssnWrite = ResolveSsn("NtWriteVirtualMemory");
                int ssnRead = ResolveSsn("NtReadVirtualMemory");
                int ssnProtect = ResolveSsn("NtProtectVirtualMemory");
                if (ssnWrite < 0 || ssnRead < 0 || ssnProtect < 0)
                    return;

                IntPtr page = NativeMethods.VirtualAlloc(
                    IntPtr.Zero, (nuint)(StubSize * StubCount),
                    NativeMethods.MEM_COMMIT | NativeMethods.MEM_RESERVE,
                    NativeMethods.PAGE_READWRITE);
                if (page == IntPtr.Zero)
                    return;

                byte[] code = new byte[StubSize * StubCount];
                WriteStub(code, 0, ssnWrite);
                WriteStub(code, StubSize, ssnRead);
                WriteStub(code, StubSize * 2, ssnProtect);
                Marshal.Copy(code, 0, page, code.Length);

                if (!NativeMethods.VirtualProtect(page, (nuint)code.Length,
                        NativeMethods.PAGE_EXECUTE_READ, out _))
                {
                    NativeMethods.VirtualFree(page, 0, NativeMethods.MEM_RELEASE);
                    return;
                }

                _write = Marshal.GetDelegateForFunctionPointer<NtWriteFn>(page);
                _read = Marshal.GetDelegateForFunctionPointer<NtReadFn>(
                    IntPtr.Add(page, StubSize));
                _protect = Marshal.GetDelegateForFunctionPointer<NtProtectFn>(
                    IntPtr.Add(page, StubSize * 2));
                _available = true;
            }
            catch
            {
                _available = false;
            }
        }
    }

    private static int ResolveSsn(string exportName)
    {
        IntPtr ntdll = NativeMethods.GetModuleHandleW("ntdll.dll");
        if (ntdll == IntPtr.Zero)
            return -1;
        IntPtr fn = NativeMethods.GetProcAddress(ntdll, exportName);
        if (fn == IntPtr.Zero)
            return -1;

        // Read enough for both the standard x64 stub and the older mov-eax form.
        byte[] code = new byte[24];
        try
        {
            Marshal.Copy(fn, code, 0, code.Length);
        }
        catch
        {
            return -1;
        }
        return TryParseSsn(code, out int ssn) ? ssn : -1;
    }

    /// <summary>
    /// Parse the syscall number from an ntdll x64 Nt* export prologue.
    /// Standard Win10/11 layout: <c>4C 8B D1 B8 &lt;ssn:4&gt;</c>.
    /// Old layout: <c>B8 &lt;ssn:4&gt;</c>.
    /// </summary>
    internal static bool TryParseSsn(ReadOnlySpan<byte> code, out int ssn)
    {
        if (code.Length >= 8 && code[0] == 0x4C && code[1] == 0x8B
            && code[2] == 0xD1 && code[3] == 0xB8)
        {
            ssn = BitConverter.ToInt32(code.Slice(4, 4));
            if (ssn >= 0 && ssn < SsnMax)
                return true;
        }

        if (code.Length >= 5 && code[0] == 0xB8)
        {
            ssn = BitConverter.ToInt32(code.Slice(1, 4));
            if (ssn >= 0 && ssn < SsnMax)
                return true;
        }

        ssn = -1;
        return false;
    }

    private static void WriteStub(byte[] code, int offset, int ssn)
    {
        code[offset] = 0x4C;         // mov r10, rcx
        code[offset + 1] = 0x8B;
        code[offset + 2] = 0xD1;
        code[offset + 3] = 0xB8;     // mov eax, ssn
        code[offset + 4] = (byte)ssn;
        code[offset + 5] = (byte)(ssn >> 8);
        code[offset + 6] = (byte)(ssn >> 16);
        code[offset + 7] = (byte)(ssn >> 24);
        code[offset + 8] = 0x0F;     // syscall
        code[offset + 9] = 0x05;
        code[offset + 10] = 0xC3;    // ret
    }
}
