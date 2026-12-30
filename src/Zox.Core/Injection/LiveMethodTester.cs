using System.Diagnostics;
using Zox.Core.Memory;

namespace Zox.Core.Injection;

/// <summary>One method's live test result.</summary>
public sealed record MethodTestRow(
    InjectionMethod Method,
    string Label,
    bool PrimitiveAvailable,
    bool DirectOk,
    double DirectMs,
    string DirectDetail,
    bool WithFallbackOk,
    double WithFallbackMs,
    string WithFallbackDetail,
    string Path)
{
    public string DirectLabel =>
        (DirectOk ? "ok" : "failed") + $"  {DirectMs:0.0} ms"
        + (DirectDetail.Length > 0 ? $"  ({DirectDetail})" : "");

    public string WithFallbackLabel =>
        (WithFallbackOk ? "ok" : "failed") + $"  {WithFallbackMs:0.0} ms"
        + (WithFallbackDetail.Length > 0 ? $"  ({WithFallbackDetail})" : "");

    public string StatusLabel => DirectOk && WithFallbackOk ? "OK" : "FAILED";
}

/// <summary>
/// Harmless write test across every selectable method. It writes the exact
/// bytes already at the target back to the same address, so the value never
/// changes; what is measured is whether the selected primitive lands and how
/// long it takes. "With fallback" repeats the method and, when the direct
/// attempt failed, applies the same protection fallback chain the engine uses
/// (Auto: NtProtect + NtWrite, then VirtualProtectEx; other methods:
/// VirtualProtectEx; protection-first methods have no extra fallback).
/// </summary>
public static class LiveMethodTester
{
    public static IReadOnlyList<MethodTestRow> Test(
        ProcessMemory memory, nuint address, byte[] original,
        IReadOnlyList<InjectionMethod>? methods = null)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(original);
        if (original.Length == 0)
            return [];

        methods ??= InjectionMethods.All;
        var results = new List<MethodTestRow>(methods.Count);
        InjectionMethod saved = memory.Method;

        try
        {
            foreach (InjectionMethod method in methods)
            {
                bool available = method switch
                {
                    InjectionMethod.DirectSyscall => DirectSyscall.IsAvailable,
                    InjectionMethod.IndirectSyscall => IndirectSyscall.IsAvailable,
                    _ => true,
                };

                memory.Method = method;

                // Direct: one write through the method's own primitive (write
                // paths that protect pages themselves do that inside Write).
                var sw = Stopwatch.StartNew();
                string directRead = "";
                bool directOk = available
                    && memory.Write(address, original)
                    && ReadMatches(memory, address, original, out directRead);
                sw.Stop();
                string directPath = memory.LastWritePath;
                string directDetail = !available
                    ? "primitive unavailable"
                    : directOk ? directPath : directRead;

                // With fallback: only does extra work when the direct attempt
                // failed; a direct success is already the answer.
                var fb = Stopwatch.StartNew();
                bool fallbackOk;
                string fallbackDetail;
                if (directOk)
                {
                    fallbackOk = true;
                    fallbackDetail = "direct ok";
                }
                else if (!available)
                {
                    fallbackOk = false;
                    fallbackDetail = "primitive unavailable";
                }
                else
                {
                    memory.Method = method;
                    bool wrote = false;

                    if (method == InjectionMethod.Auto)
                        wrote = memory.WriteWithNtProtect(address, original);
                    if (!wrote && method is not (InjectionMethod.VirtualProtectEx
                            or InjectionMethod.NtProtectVirtualMemory))
                    {
                        wrote = memory.WriteWithProtection(address, original);
                    }

                    string fbRead = "";
                    fallbackOk = wrote
                        && ReadMatches(memory, address, original, out fbRead);
                    fallbackDetail = fallbackOk
                        ? memory.LastWritePath
                        : wrote ? fbRead : "fallback refused";
                }
                fb.Stop();

                results.Add(new MethodTestRow(
                    method, InjectionMethods.LabelOf(method), available,
                    directOk, sw.Elapsed.TotalMilliseconds, directDetail,
                    fallbackOk, fb.Elapsed.TotalMilliseconds, fallbackDetail,
                    directOk ? directPath : memory.LastWritePath));

                // Defensive: the same bytes were written back, so the cell
                // must still match. Restore if something external raced it.
                if (!ReadMatches(memory, address, original, out _))
                {
                    memory.Method = InjectionMethod.Auto;
                    memory.Write(address, original);
                }
            }
        }
        finally
        {
            memory.Method = saved;
        }

        return results;
    }

    private static bool ReadMatches(ProcessMemory memory, nuint address,
        byte[] expected, out string detail)
    {
        byte[]? actual = memory.Read(address, expected.Length);
        if (actual is null)
        {
            detail = "read-back unavailable";
            return false;
        }
        if (actual.Length != expected.Length
            || !actual.AsSpan().SequenceEqual(expected))
        {
            detail = "read-back differs";
            return false;
        }
        detail = "";
        return true;
    }
}
