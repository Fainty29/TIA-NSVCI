using System;
using System.IO;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Alarm;

namespace TiaNsvci
{
    // Exports / imports the PLC alarm text lists (the multilingual DE/EN
    // texts that Program_Alarm references by INT). Uses the
    // PlcAlarmTextListProvider, which works with a single .xlsx file
    // containing all user text lists in all project languages.
    public class TextListHandler
    {
        private readonly PlcSoftware _plcSoftware;

        // Standard file name for the exported text lists inside the master.
        public const string TextListFileName = "PlcAlarmTextLists.xlsx";

        public TextListHandler(PlcSoftware plcSoftware)
        {
            _plcSoftware = plcSoftware;
        }

        // Export all PLC alarm text lists into one .xlsx at the given folder.
        // Returns a short status string for the log.
        public string ExportToFolder(string targetFolder)
        {
            Directory.CreateDirectory(targetFolder);
            string path = Path.Combine(targetFolder, TextListFileName);

            var provider = _plcSoftware.GetService<PlcAlarmTextListProvider>();
            if (provider == null)
            {
                return Strings.TextList_ExportNoProvider;
            }

            // TIA export fails if the file already exists, so it writes into
            // an empty staging folder; the master file is only replaced once
            // the export succeeded (it used to be deleted up front).
            // No file produced -> the master file stays as it is.
            TextListXlsxResult result;
            string stage = StagedFile.NewStagingDir();
            try
            {
                string staged = Path.Combine(stage, TextListFileName);
                result = provider.ExportToXlsx(new FileInfo(staged));
                if (File.Exists(staged)) StagedFile.Commit(staged, path);
            }
            finally
            {
                StagedFile.TryDeleteDir(stage);
            }

            return string.Format(Strings.TextList_Exported, path, DescribeResult(result));
        }

        // Import the text lists from a given .xlsx back into the project,
        // overwriting existing entries. Returns true if TIA reports the
        // import as done (State OK or Warning); false for a missing file or
        // provider and for State Error. 'message' is the log line either way.
        // (It used to return only text, and every call counted as imported.)
        public bool ImportFromFile(string xlsxPath, out string message)
        {
            if (!File.Exists(xlsxPath))
            {
                message = string.Format(Strings.TextList_ImportFileNotFound, xlsxPath);
                return false;
            }

            var provider = _plcSoftware.GetService<PlcAlarmTextListProvider>();
            if (provider == null)
            {
                message = Strings.TextList_ImportNoProvider;
                return false;
            }

            TextListXlsxResult result = provider.ImportFromXlsx(
                new FileInfo(xlsxPath),
                ImportOptions.Override);

            return EvaluateImport(xlsxPath,
                result != null ? result.State.ToString() : null,
                result != null && result.LogFilePath != null
                    ? result.LogFilePath.FullName : null,
                out message);
        }

        // TIA-free so it can be tested: TextListXlsxResultState as text
        // ("OK" | "Warning" | "Error"; null = no result object).
        //   OK      -> imported.
        //   Warning -> imported, TIA says partially; the line says so and
        //              names TIA's log file.
        //   else    -> failed.
        internal static bool EvaluateImport(string xlsxPath, string state,
            string logFilePath, out string message)
        {
            string log = string.IsNullOrWhiteSpace(logFilePath)
                ? Strings.TextList_NoLogFile
                : logFilePath;

            if (state == "OK")
            {
                message = string.Format(Strings.TextList_Imported, xlsxPath, state);
                return true;
            }
            if (state == "Warning")
            {
                message = string.Format(Strings.TextList_ImportedWithWarnings, xlsxPath, log);
                return true;
            }
            message = string.Format(Strings.TextList_ImportFailed, xlsxPath,
                state ?? Strings.TextList_NoResult, log);
            return false;
        }

        // Turn the result object into a readable string. The exact members of
        // TextListXlsxResult aren't documented here, so we fall back to
        // ToString() if needed - refine once we see what it offers.
        private string DescribeResult(TextListXlsxResult result)
        {
            if (result == null) return Strings.TextList_NoResult;
            return result.ToString();
        }
    }
}