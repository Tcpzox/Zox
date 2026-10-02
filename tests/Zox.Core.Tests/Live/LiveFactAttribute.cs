using Xunit;

namespace Zox.Core.Tests;

/// <summary>
/// A fact that only runs when ZOX_LIVE_ROBLOX=1. Keeps `dotnet test` hermetic
/// while making it possible to deliberately exercise the real Win32 memory
/// layer against a running Roblox process.
/// </summary>
public sealed class LiveFactAttribute : FactAttribute
{
    public const string EnvVar = "ZOX_LIVE_ROBLOX";

    public LiveFactAttribute()
    {
        if (Environment.GetEnvironmentVariable(EnvVar) != "1")
            Skip = $"set {EnvVar}=1 to run tests that touch a live Roblox process";
    }

    /// <summary>True when the caller opted in.</summary>
    public static bool Enabled => Environment.GetEnvironmentVariable(EnvVar) == "1";
}