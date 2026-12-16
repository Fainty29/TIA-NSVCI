using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaNsvci
{
    public enum StatusSeverity
    {
        Info,
        Warning,
        Error
    }

    // Tells how serious a status-line message is, so the GUI banner can show
    // the right icon and colour. The status line is set from ~130 places with
    // formatted resource strings; instead of threading a severity through all
    // of them, the message is matched back to the resource it came from: the
    // longest literal part of each listed format must occur in the text.
    // A message from an unlisted resource is Info.
    public static class StatusClassifier
    {
        private static readonly string[] ErrorKeys =
        {
            "Main_Status_CompareError", "Main_Status_ConnectError", "Main_Status_LoadError",
            "Main_Status_ReconnectFailed", "Main_Status_ArchiveError", "Main_Status_ExportError",
            "Main_Status_RefreshError", "Main_Status_BackupErrorTakeover",
            "Main_Status_BackupErrorAborted", "Main_Status_TakeoverError",
            "Main_Status_HmiExportError", "Main_Status_HmiScreenExportError",
            "Main_Status_HmiImportError", "Main_Status_AutoCommitFailed",
            "Main_Status_VersionDbFailed", "Main_Status_HashFailed",
            "Main_Status_ConnectionLost", "Main_Status_InvalidMaster",
            "Main_Status_TakeoverBlocked", "Tia_NoApiStatus", "Tia_ApiLoadFailed",
            "Tia_PlcNotFound"
        };

        private static readonly string[] WarningKeys =
        {
            "Main_Status_CompareCancelled", "Main_Status_ConnectCancelled",
            "Main_Status_ExportCancelled", "Main_Status_ExportCancelledUnchanged",
            "Main_Status_ExportCancelledPartial", "Main_Status_HmiExportCancelledUnchanged",
            "Main_Status_HmiExportCancelledPartial", "Main_Status_ImportCancelledNothing",
            "Main_Status_TakeoverCancelled", "Main_Status_TakeoverCancelledLocked",
            "Main_Status_NoBackupFolder", "Main_Status_SkipWarning",
            "Main_Status_ErrorsSuffix", "Main_Status_MasterPathMissing",
            "Main_Status_ArchivePathMissing", "Main_Status_StoredMasterMissing",
            "Main_Status_FixedMasterMissing"
        };

        // Shorter literals ("Fehler: ") would match too much.
        private const int MinLiteralLength = 8;

        public static StatusSeverity Classify(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return StatusSeverity.Info;
            if (Matches(text, ErrorKeys)) return StatusSeverity.Error;
            if (Matches(text, WarningKeys)) return StatusSeverity.Warning;
            return StatusSeverity.Info;
        }

        private static bool Matches(string text, IEnumerable<string> keys)
        {
            foreach (string key in keys)
            {
                string literal = LongestLiteral(
                    Strings.ResourceManager.GetString(key, Strings.Culture));
                if (literal != null
                    && text.IndexOf(literal, StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        // "Error during comparison: {0}" -> "Error during comparison:".
        public static string LongestLiteral(string format)
        {
            if (format == null) return null;
            string best = Regex.Split(format, @"\{\d+\}")
                .Select(s => s.Trim())
                .OrderByDescending(s => s.Length)
                .FirstOrDefault();
            return best != null && best.Length >= MinLiteralLength ? best : null;
        }
    }
}
