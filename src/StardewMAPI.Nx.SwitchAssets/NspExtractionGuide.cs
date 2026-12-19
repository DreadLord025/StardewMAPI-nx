namespace StardewMAPI.Nx.SwitchAssets;

/// <summary>
/// Documentation shown by <c>nsp extract-help</c>. The tool deliberately does not bundle
/// keys or external extractors and only lists the unencrypted PFS0 container table.
/// </summary>
public static class NspExtractionGuide
{
    /// <summary>Extraction instructions referencing user-supplied hactool or nxdt/nxdumptool.</summary>
    public const string Text = """
        Switch NSP extraction guide (external tools; not bundled)
        ==========================================================

        This tool only reads the unencrypted PFS0 header/table of a user-supplied NSP.
        It contains no keys, performs no decryption and does not extract game files.

        Use your own legally dumped NSP, prod.keys / title keys and an external extractor.
        The commands below are examples; adapt paths and tool flags to your setup.

        1. Extract the outer NSP (PFS0) container with hactool
           hactool -k prod.keys -t pfs0 --outdir=work\nsp game.nsp
           (or: --pfs0dir=work\nsp). This writes the NCA/tik/cert files listed by
           `nsp list game.nsp`.

        2. Find the main NCA (usually the largest .nca containing RomFS) and extract it
           hactool -k prod.keys --titlekey=<TITLEKEY_HEX> --romfsdir=work\romfs work\nsp\<largest>.nca
           - Rights-ID NCA files need --titlekey; the title key is in the .tik file at
             offset 0x180 (the ticket key, AES-encrypted unless handled by your keyset).
           - Add --exefsdir=work\exefs if you also need the executable sections.
           - Use --keyset/-k with your own keyset file and never commit keys to a repo.

        3. Alternative: nxdt / nxdumptool (external; not bundled)
           The nxdt tools (nxdumptool / nxdt_rw_poc + nxdt_host, or forks) can dump and
           extract an NCA FS section (RomFS) directly from your console or NSP. Launch
           nxdt_rw_poc on the console, open "user titles", pick the title, choose
           "NCA / NCA FS dump options", select the Program NCA and "FS section #2: RomFS"
           (or use its NSP dump workflow), then point nxdt_host at the extracted dump.
           Flags and menus differ between nxdt releases; consult `--help` and the
           release README for your build.

        4. Pass the extracted Content directory to this tool
           The extracted dump normally contains:
             work\romfs\...\<title>\romfs\Content\LooseSprites\*
             work\romfs\...\<title>\romfs\Content\Strings\*
             work\romfs\...\<title>\romfs\Content\Data\*
           Point --switch at the directory that directly contains LooseSprites/, Strings/,
           Data/ (the Content directory), not at the repository or the NSP file:

             StardewMAPI.Nx.SwitchAssets.Cli diff --pc "<Steam>\Stardew Valley\Content" --switch "work\romfs\...\Content"
             StardewMAPI.Nx.SwitchAssets.Cli plan --pc "<Steam>\Stardew Valley\Content" --switch "work\romfs\...\Content" --output payload

        Legal note: only use game files and keys you obtained from your own legally
        purchased copy. This repository ships no game assets and no encryption keys.
        """;
}
