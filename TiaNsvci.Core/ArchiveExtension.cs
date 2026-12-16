using System.Text.RegularExpressions;

namespace TiaNsvci
{
    // TIA project archives carry the version in their extension (.zap20,
    // .zap21). It follows the PROJECT FILE (.ap20 -> .zap20), not the
    // loaded API version.
    public static class ArchiveExtension
    {
        private static readonly Regex ProjectExt = new Regex(
            @"^\.ap(\d+)$", RegexOptions.IgnoreCase);
        private static readonly Regex ArchiveExt = new Regex(
            @"^\.zap\d+$", RegexOptions.IgnoreCase);

        private const string Fallback = ".zap20";

        public static string FromProjectExtension(string projectExt)
        {
            if (projectExt == null) return Fallback;
            Match m = ProjectExt.Match(projectExt);
            return m.Success ? ".zap" + m.Groups[1].Value : Fallback;
        }

        public static bool IsArchive(string ext) =>
            ext != null && ArchiveExt.IsMatch(ext);
    }
}
