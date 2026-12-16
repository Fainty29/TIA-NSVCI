namespace TiaNsvci
{
    /// <summary>The `instructions` text sent at MCP initialize (spec 5.5).</summary>
    public static class McpInstructions
    {
        public const string Text =
            "nsvci works on a Siemens TIA Portal project and its master folder (exported sources).\n" +
            "1. Start with `nsvci_status`.\n" +
            "2. Before changing a block, run `nsvci_where_used` on it.\n" +
            "3. Edit master files with `nsvci_write_file`, then `nsvci_import` with `apply=false`; show the plan (refusals, origin) to the user; only then `apply=true`. Set `origin` to a short note (project + chat topic + what changed); if a SessionStart hook put a sessionId/transcript in your context, pass them too so the import links back to this chat.\n" +
            "4. After import read `compile.messages`; fix and repeat.\n" +
            "5. Before `nsvci_export` with `check=false`, run it with `check=true`.\n" +
            "6. Exit 2 = a guard stopped you: do not retry in a loop, tell the user.\n" +
            "7. Calls attach to TIA each time and can take seconds to minutes. `meaning: \"running\"` → call `nsvci_job` with the `jobId` until it is done; do not start the same tool again.\n" +
            "8. To change a file: `nsvci_read_file` first, then `nsvci_write_file` with its `sha256` as `expectedSha256`.\n" +
            "9. If the user switches the project in TIA, call nsvci_status again.";
    }
}
