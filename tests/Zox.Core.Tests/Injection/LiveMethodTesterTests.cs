using Zox.Core.Injection;
using Zox.Core.Memory;
using Xunit;

namespace Zox.Core.Tests;

public class LiveMethodTesterTests
{
    [Fact]
    public void Test_runs_every_method_and_leaves_the_cell_and_selected_method_unchanged()
    {
        byte[] original = [0x34, 0x12, 0x00, 0x00];
        var mem = new ScriptedMemory().SetCell(0x1000, (byte[])original.Clone());
        mem.Method = InjectionMethod.DirectSyscall;

        var rows = LiveMethodTester.Test(mem, 0x1000, original);

        Assert.Equal(InjectionMethods.All.Length, rows.Count);
        Assert.Equal(InjectionMethods.All, rows.Select(r => r.Method).ToArray());
        Assert.All(rows, r => Assert.True(r.WithFallbackOk));
        Assert.Equal(original, mem.Cells[0x1000]);
        Assert.Equal(InjectionMethod.DirectSyscall, mem.Method);
        Assert.Equal(InjectionMethods.All.Length, mem.Writes.Count(w => w.Address == 0x1000));
    }

    [Fact]
    public void Failed_direct_attempt_falls_back_through_the_chain_and_reports_it()
    {
        byte[] original = [0x34, 0x12, 0x00, 0x00];
        var mem = new ScriptedMemory().SetCell(0x1000, (byte[])original.Clone());
        // Auto's direct NtWrite fails; NtProtect + NtWrite lands.
        mem.FailNextPlainWrites = 1;
        mem.NtProtectSucceeds = true;

        var rows = LiveMethodTester.Test(mem, 0x1000, original, [InjectionMethod.Auto]);
        var auto = Assert.Single(rows);

        Assert.False(auto.DirectOk);
        Assert.True(auto.WithFallbackOk);
        Assert.Equal(1, mem.NtProtectCalls);
        Assert.Equal(0, mem.VpexCalls);
        Assert.Equal("FAILED", auto.StatusLabel);
        Assert.Equal(original, mem.Cells[0x1000]);
    }

    [Fact]
    public void Empty_original_bytes_returns_no_rows_without_touching_memory()
    {
        var mem = new ScriptedMemory();
        Assert.Empty(LiveMethodTester.Test(mem, 0x1000, []));
        Assert.Empty(mem.Writes);
    }

    [Fact]
    public void Auto_falls_back_to_vpex_when_ntprotect_also_fails()
    {
        byte[] original = [0x34, 0x12, 0x00, 0x00];
        var mem = new ScriptedMemory().SetCell(0x1000, (byte[])original.Clone());
        mem.FailNextPlainWrites = 1;
        mem.NtProtectSucceeds = false;

        var rows = LiveMethodTester.Test(mem, 0x1000, original, [InjectionMethod.Auto]);
        var auto = Assert.Single(rows);

        Assert.False(auto.DirectOk);
        Assert.True(auto.WithFallbackOk);
        Assert.Equal(1, mem.NtProtectCalls);
        Assert.Equal(1, mem.VpexCalls);
        Assert.Equal(original, mem.Cells[0x1000]);
    }
}
