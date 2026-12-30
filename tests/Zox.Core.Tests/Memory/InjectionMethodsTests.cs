using System.Reflection;
using System.Runtime.InteropServices;
using Zox.Core.Memory;
using Xunit;

namespace Zox.Core.Tests;

public class InjectionMethodsTests
{
    [Fact]
    public void Every_id_round_trips_through_parse_and_normalize()
    {
        Assert.Equal(InjectionMethods.All.Length, InjectionMethods.Ids.Length);
        Assert.Equal(InjectionMethods.All.Length, InjectionMethods.Labels.Length);

        for (int i = 0; i < InjectionMethods.All.Length; i++)
        {
            InjectionMethod method = InjectionMethods.All[i];
            string id = InjectionMethods.Ids[i];
            Assert.Equal(id, InjectionMethods.IdOf(method));
            Assert.Equal(method, InjectionMethods.Parse(id));
            Assert.Equal(id, InjectionMethods.Normalize(id));
            Assert.Equal(InjectionMethods.Labels[i], InjectionMethods.LabelOf(method));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("nonsense")]
    public void Unknown_or_missing_id_normalizes_to_auto(string? id)
    {
        Assert.Equal(InjectionMethod.Auto, InjectionMethods.Parse(id));
        Assert.Equal(InjectionMethods.DefaultId, InjectionMethods.Normalize(id));
    }

    [Fact]
    public void Ids_are_case_insensitive_and_trimmed()
    {
        Assert.Equal(InjectionMethod.DirectSyscall, InjectionMethods.Parse("  SYSCALL "));
        Assert.Equal(InjectionMethod.IndirectSyscall, InjectionMethods.Parse("  INDIRECT "));
        Assert.Equal("ntprotect", InjectionMethods.Normalize(" NtProtect "));
        Assert.Equal("indirect", InjectionMethods.Normalize(" Indirect "));
    }

    [Fact]
    public void Indirect_stub_jumps_to_the_ntdll_gadget_and_contains_no_syscall_opcode()
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
            return;

        byte[] code = IndirectSyscall.BuildStub(0x3A, new IntPtr(0x00007FFB12345678));
        Assert.Equal(IndirectSyscall.StubSize, code.Length);

        // mov r10, rcx; mov eax, 0x3A; jmp qword ptr [rip+0]
        Assert.Equal(new byte[] { 0x4C, 0x8B, 0xD1, 0xB8, 0x3A, 0x00, 0x00, 0x00,
                                  0xFF, 0x25, 0x00, 0x00, 0x00, 0x00 }, code[..14]);
        Assert.Equal(0x00007FFB12345678UL, BitConverter.ToUInt64(code, 14));

        // The stub itself must not carry a syscall instruction - execution
        // jumps to ntdll's own `syscall; ret`.
        for (int i = 0; i + 1 < code.Length; i++)
            Assert.False(code[i] == 0x0F && code[i + 1] == 0x05);
    }

    [Fact]
    public void Indirect_gadget_finder_finds_syscall_ret_in_an_ntdll_stub()
    {
        byte[] win11 =
        [
            0x4C, 0x8B, 0xD1, 0xB8, 0x3A, 0x00, 0x00, 0x00,
            0xF6, 0x04, 0x25, 0x08, 0x03, 0xFE, 0x7F, 0x01,
            0x75, 0x03, 0x0F, 0x05, 0xC3, 0xCD, 0x2E, 0xC3,
        ];
        Assert.True(IndirectSyscall.TryFindSyscallGadget(win11, out int at));
        Assert.Equal(18, at);

        byte[] shortForm = [0x4C, 0x8B, 0xD1, 0xB8, 0x12, 0x00, 0x00, 0x00, 0x0F, 0x05, 0xC3];
        Assert.True(IndirectSyscall.TryFindSyscallGadget(shortForm, out at));
        Assert.Equal(8, at);

        Assert.False(IndirectSyscall.TryFindSyscallGadget([0x90, 0x90, 0xC3], out _));
    }

    [Fact]
    public void Indirect_syscall_is_available_and_roundtrips_own_memory()
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
            return;

        Assert.True(DirectSyscall.IsAvailable);
        Assert.True(IndirectSyscall.IsAvailable);

        byte[] source = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];
        byte[] target = new byte[source.Length];
        GCHandle pin = GCHandle.Alloc(target, GCHandleType.Pinned);
        IntPtr process = NativeMethods.OpenProcess(
            NativeMethods.PROCESS_ALL_ACCESS, false, (uint)Environment.ProcessId);
        Assert.NotEqual(IntPtr.Zero, process);
        try
        {
            nuint address = (nuint)pin.AddrOfPinnedObject();

            Assert.True(IndirectSyscall.TryWrite(process, address, source, out nint written));
            Assert.Equal(source.Length, (int)written);
            Assert.Equal(source, target);

            byte[] back = new byte[source.Length];
            Assert.True(IndirectSyscall.TryRead(process, address, back, back.Length,
                out nint read));
            Assert.Equal(source.Length, (int)read);
            Assert.Equal(source, back);

            Assert.True(IndirectSyscall.TryProtect(process, address,
                (nuint)source.Length, NativeMethods.PAGE_READWRITE, out uint oldProt));
            Assert.True(IndirectSyscall.TryProtect(process, address,
                (nuint)source.Length, oldProt, out _));
        }
        finally
        {
            NativeMethods.CloseHandle(process);
            pin.Free();
        }
    }

    [Fact]
    public void Stub_parser_reads_the_standard_x64_prologue()
    {
        byte[] code =
        [
            0x4C, 0x8B, 0xD1, 0xB8,       // mov r10, rcx; mov eax, imm32
            0x3A, 0x00, 0x00, 0x00,       // ssn = 0x3A
            0xF6, 0x04, 0x25, 0x08, 0x03, 0xFE, 0x7F, 0x01,
            0x75, 0x03, 0x0F, 0x05, 0xC3, 0xCD, 0x2E, 0xC3,
        ];

        Assert.True(DirectSyscall.TryParseSsn(code, out int ssn));
        Assert.Equal(0x3A, ssn);
    }

    [Fact]
    public void Stub_parser_reads_the_old_mov_eax_form()
    {
        byte[] code = [0xB8, 0x12, 0x00, 0x00, 0x00, 0x0F, 0x05, 0xC3];

        Assert.True(DirectSyscall.TryParseSsn(code, out int ssn));
        Assert.Equal(0x12, ssn);
    }

    [Fact]
    public void Stub_parser_rejects_garbage_or_implausible_ssn()
    {
        Assert.False(DirectSyscall.TryParseSsn([0x90, 0x90, 0x90, 0x90], out _));
        Assert.False(DirectSyscall.TryParseSsn(
            [0x4C, 0x8B, 0xD1, 0xB8, 0x00, 0x10, 0x00, 0x00], out _));
    }

    [Fact]
    public void Direct_syscall_stubs_are_available_and_roundtrip_own_memory()
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
            return;

        Assert.True(DirectSyscall.IsAvailable);

        byte[] source = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];
        byte[] target = new byte[source.Length];
        GCHandle pin = GCHandle.Alloc(target, GCHandleType.Pinned);
        IntPtr process = NativeMethods.OpenProcess(
            NativeMethods.PROCESS_ALL_ACCESS, false, (uint)Environment.ProcessId);
        Assert.NotEqual(IntPtr.Zero, process);
        try
        {
            nuint address = (nuint)pin.AddrOfPinnedObject();

            Assert.True(DirectSyscall.TryWrite(process, address, source, out nint written));
            Assert.Equal(source.Length, (int)written);
            Assert.Equal(source, target);

            byte[] back = new byte[source.Length];
            Assert.True(DirectSyscall.TryRead(process, address, back, back.Length,
                out nint read));
            Assert.Equal(source.Length, (int)read);
            Assert.Equal(source, back);

            Assert.True(DirectSyscall.TryProtect(process, address,
                (nuint)source.Length, NativeMethods.PAGE_READWRITE, out uint oldProt));
            Assert.True(DirectSyscall.TryProtect(process, address,
                (nuint)source.Length, oldProt, out _));
        }
        finally
        {
            NativeMethods.CloseHandle(process);
            pin.Free();
        }
    }
}

public class ProcessMemoryMethodTests
{
    private static ProcessMemory OpenOwnProcess(out IntPtr handle)
    {
        handle = NativeMethods.OpenProcess(
            NativeMethods.PROCESS_ALL_ACCESS, false, (uint)Environment.ProcessId);
        Assert.NotEqual(IntPtr.Zero, handle);

        var memory = new ProcessMemory();
        typeof(ProcessMemory)
            .GetField("_handle", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(memory, handle);
        return memory;
    }

    [Theory]
    [InlineData(InjectionMethod.Auto)]
    [InlineData(InjectionMethod.NtWriteVirtualMemory)]
    [InlineData(InjectionMethod.WriteProcessMemory)]
    [InlineData(InjectionMethod.VirtualProtectEx)]
    [InlineData(InjectionMethod.NtProtectVirtualMemory)]
    [InlineData(InjectionMethod.DirectSyscall)]
    [InlineData(InjectionMethod.IndirectSyscall)]
    public void Every_method_writes_reads_and_protects_own_memory(InjectionMethod method)
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
            return;

        byte[] cell = new byte[16];
        GCHandle pin = GCHandle.Alloc(cell, GCHandleType.Pinned);
        using ProcessMemory memory = OpenOwnProcess(out _);
        try
        {
            memory.Method = method;
            nuint address = (nuint)pin.AddrOfPinnedObject();

            byte[] first = [1, 2, 3, 4, 5, 6, 7, 8, 0, 0, 0, 0, 0, 0, 0, 0];
            Assert.True(memory.Write(address, first));
            Assert.Equal(first, cell);
            Assert.False(string.IsNullOrWhiteSpace(memory.LastWritePath));
            Assert.Equal(first, memory.Read(address, first.Length)!);

            byte[] into = new byte[first.Length];
            Assert.True(memory.ReadInto(address, into, into.Length));
            Assert.Equal(first, into);

            byte[] second = [9, 8, 7, 6, 5, 4, 3, 2, 0, 0, 0, 0, 0, 0, 0, 0];
            Assert.True(memory.WriteWithProtection(address, second));
            Assert.Equal(second, cell);
            Assert.Equal(second, memory.Read(address, second.Length)!);
        }
        finally
        {
            pin.Free();
        }
    }

    [Theory]
    [InlineData(InjectionMethod.VirtualProtectEx, true)]
    [InlineData(InjectionMethod.NtProtectVirtualMemory, true)]
    [InlineData(InjectionMethod.Auto, false)]
    [InlineData(InjectionMethod.NtWriteVirtualMemory, false)]
    [InlineData(InjectionMethod.WriteProcessMemory, false)]
    [InlineData(InjectionMethod.DirectSyscall, false)]
    [InlineData(InjectionMethod.IndirectSyscall, false)]
    public void UsesProtectionFirst_reports_only_the_protection_methods(
        InjectionMethod method, bool expected)
    {
        using var memory = new ProcessMemory { Method = method };
        Assert.Equal(expected, memory.UsesProtectionFirst);
    }
}
