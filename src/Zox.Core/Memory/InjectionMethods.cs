namespace Zox.Core.Memory;

/// <summary>
/// The selectable memory-write path. Every mode still writes data only -
/// no thread is created and no code is injected into the client.
///
/// Auto is the adaptive chain: NtWriteVirtualMemory, then an indirect syscall
/// through ntdll's own syscall;ret gadget, then (when the engine's VPEX
/// fallback is on) NtProtectVirtualMemory + NtWrite and finally VirtualProtectEx.
/// The rest force one explicit native/Win32/protection/syscall route so a page
/// that refuses one path can be tried through another.
/// </summary>
public enum InjectionMethod
{
    Auto,
    NtWriteVirtualMemory,
    WriteProcessMemory,
    VirtualProtectEx,
    NtProtectVirtualMemory,
    DirectSyscall,
    IndirectSyscall,
}

/// <summary>
/// Stable ids, labels, and parsing for <see cref="InjectionMethod"/>.
/// The ids are what settings.json stores, so they must never be renamed.
/// </summary>
public static class InjectionMethods
{
    public const string DefaultId = "auto";

    public static readonly string[] Ids =
    [
        "auto",
        "ntwrite",
        "win32",
        "vpex",
        "ntprotect",
        "syscall",
        "indirect",
    ];

    public static readonly string[] Labels =
    [
        "Auto (NtWrite -> Indirect -> NtProtect -> VPEX)",
        "NtWriteVirtualMemory",
        "WriteProcessMemory (Win32)",
        "VirtualProtectEx + write",
        "NtProtectVirtualMemory + NtWrite",
        "Direct syscall (own stub)",
        "Indirect syscall (ntdll gadget)",
    ];

    public static readonly InjectionMethod[] All =
    [
        InjectionMethod.Auto,
        InjectionMethod.NtWriteVirtualMemory,
        InjectionMethod.WriteProcessMemory,
        InjectionMethod.VirtualProtectEx,
        InjectionMethod.NtProtectVirtualMemory,
        InjectionMethod.DirectSyscall,
        InjectionMethod.IndirectSyscall,
    ];

    public static InjectionMethod Parse(string? id)
    {
        string key = (id ?? "").Trim().ToLowerInvariant();
        return key switch
        {
            "ntwrite" => InjectionMethod.NtWriteVirtualMemory,
            "win32" => InjectionMethod.WriteProcessMemory,
            "vpex" => InjectionMethod.VirtualProtectEx,
            "ntprotect" => InjectionMethod.NtProtectVirtualMemory,
            "syscall" => InjectionMethod.DirectSyscall,
            "indirect" => InjectionMethod.IndirectSyscall,
            _ => InjectionMethod.Auto,
        };
    }

    public static string IdOf(InjectionMethod method) => method switch
    {
        InjectionMethod.NtWriteVirtualMemory => "ntwrite",
        InjectionMethod.WriteProcessMemory => "win32",
        InjectionMethod.VirtualProtectEx => "vpex",
        InjectionMethod.NtProtectVirtualMemory => "ntprotect",
        InjectionMethod.DirectSyscall => "syscall",
        InjectionMethod.IndirectSyscall => "indirect",
        _ => DefaultId,
    };

    public static string LabelOf(InjectionMethod method) =>
        Labels[Math.Max(0, Array.IndexOf(Ids, IdOf(method)))];

    /// <summary>Canonical id for a stored value; unknown text falls back to
    /// Auto instead of silently disabling writes.</summary>
    public static string Normalize(string? id) => IdOf(Parse(id));
}
