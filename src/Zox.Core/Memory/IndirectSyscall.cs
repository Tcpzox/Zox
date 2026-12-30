using System.Runtime.InteropServices;

namespace Zox.Core.Memory;

/// <summary>
/// Indirect-syscall memory operations. SSNs and a <c>syscall; ret</c> gadget
/// are resolved from ntdll exports; the private RX page only holds
/// <c>mov r10, rcx; mov eax, ssn; jmp [rip+0]; &lt;gadget&gt;</c> so the actual
/// <c>syscall</c> instruction that executes is ntdll's own, not a copy.
///
/// The debugger-visible syscall return address is therefore inside ntdll,
/// the same shape a regular ntdll call has. If the prologue or gadget cannot
/// be found (unusual Windows build / hardened ntdll) availability stays false
/// and ProcessMemory falls back to the normal ntdll/Win32 path.
/// </summary>
internal static class IndirectSyscall
{
    // 3 + 5 + 6 + 8 = 22 bytes; 24 keeps each stub 8-byte aligned.
    internal const int StubSize = 24;
    private const int StubCount = 3;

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
                IntPtr ntdll = NativeMethods.GetModuleHandleW("ntdll.dll");
                if (ntdll == IntPtr.Zero)
                    return;

                if (!TryResolveExport(ntdll, "NtWriteVirtualMemory",
                        out int ssnWrite, out IntPtr gadget, out int stubOffset)
                    || !TryResolveExport(ntdll, "NtReadVirtualMemory",
                        out int ssnRead, out _, out _)
                    || !TryResolveExport(ntdll, "NtProtectVirtualMemory",
                        out int ssnProtect, out _, out _))
                    return;

                int total = StubSize * StubCount;
                IntPtr page = NativeMethods.VirtualAlloc(
                    IntPtr.Zero, (nuint)total,
                    NativeMethods.MEM_COMMIT | NativeMethods.MEM_RESERVE,
                    NativeMethods.PAGE_READWRITE);
                if (page == IntPtr.Zero)
                    return;

                byte[] code = new byte[total];
                BuildStub(code, 0, ssnWrite, gadget);
                BuildStub(code, StubSize, ssnRead, gadget);
                BuildStub(code, StubSize * 2, ssnProtect, gadget);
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
                _ = stubOffset;
            }
            catch
            {
                _available = false;
            }
        }
    }

    private static bool TryResolveExport(IntPtr ntdll, string exportName,
        out int ssn, out IntPtr gadget, out int stubOffset)
    {
        ssn = -1;
        gadget = IntPtr.Zero;
        stubOffset = -1;

        IntPtr fn = NativeMethods.GetProcAddress(ntdll, exportName);
        if (fn == IntPtr.Zero)
            return false;

        byte[] code = new byte[32];
        try
        {
            Marshal.Copy(fn, code, 0, code.Length);
        }
        catch
        {
            return false;
        }

        if (!DirectSyscall.TryParseSsn(code, out ssn))
            return false;
        if (!TryFindSyscallGadget(code, out stubOffset))
            return false;

        gadget = IntPtr.Add(fn, stubOffset);
        return true;
    }

    /// <summary>
    /// Find the ntdll <c>syscall; ret</c> sequence (<c>0F 05 C3</c>). Standard
    /// Win10/11 stubs put it after the SharedUserData test; the older short
    /// form has it right after the SSN.
    /// </summary>
    internal static bool TryFindSyscallGadget(ReadOnlySpan<byte> code, out int offset)
    {
        for (int i = 0; i + 2 < code.Length; i++)
        {
            if (code[i] == 0x0F && code[i + 1] == 0x05 && code[i + 2] == 0xC3)
            {
                offset = i;
                return true;
            }
        }
        offset = -1;
        return false;
    }

    /// <summary>
    /// Build one indirect stub:
    ///   4C 8B D1             mov r10, rcx
    ///   B8 ss ss 00 00       mov eax, ssn
    ///   FF 25 00 00 00 00    jmp qword ptr [rip+0]
    ///   &lt;8-byte gadget address&gt;
    /// No syscall opcode lives in this buffer - execution jumps to ntdll's.
    /// </summary>
    internal static byte[] BuildStub(int ssn, IntPtr gadget)
    {
        byte[] code = new byte[StubSize];
        BuildStub(code, 0, ssn, gadget);
        return code;
    }

    private static void BuildStub(byte[] code, int offset, int ssn, IntPtr gadget)
    {
        code[offset] = 0x4C;         // mov r10, rcx
        code[offset + 1] = 0x8B;
        code[offset + 2] = 0xD1;
        code[offset + 3] = 0xB8;     // mov eax, ssn
        code[offset + 4] = (byte)ssn;
        code[offset + 5] = (byte)(ssn >> 8);
        code[offset + 6] = (byte)(ssn >> 16);
        code[offset + 7] = (byte)(ssn >> 24);
        code[offset + 8] = 0xFF;     // jmp qword ptr [rip+0]
        code[offset + 9] = 0x25;
        code[offset + 10] = 0x00;
        code[offset + 11] = 0x00;
        code[offset + 12] = 0x00;
        code[offset + 13] = 0x00;
        ulong address = (ulong)(long)gadget;
        for (int i = 0; i < 8; i++)
            code[offset + 14 + i] = (byte)(address >> (8 * i));
    }
}
