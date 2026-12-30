using Microsoft.Win32;

namespace Zox.Core.Tweaks;

public static partial class TweakSet
{
    private static readonly TweakDefinition[] ThirdParty =
    [
        // ---------------------------------------------------- third party
        // CTT is COPY-ONLY, on purpose. Running "irm christitus.com/win | iex"
        // from inside Zox means a downloaded-and-executed remote script is on
        // Zox's record, and that is exactly the behaviour antivirus
        // heuristics flag — the design has watched it happen. The user copies
        // the command and runs it in their own elevated terminal instead.
        new()
        {
            Id = "official-ctt",
            Title = "CTT WinUtil script (copy command)",
            Description = "Copies Chris Titus Tech's community tweak script command — Zox "
                          + "does not review or run it. Open a terminal as administrator, "
                          + "paste, press Enter.",
            Category = "Third party",
            Command = OfficialCtt,
            CommandRevert = null,
            CopyCommandOnly = true,
        },
    ];
}
