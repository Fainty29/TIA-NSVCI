using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ClosedXML.Excel;

namespace TiaNsvci
{
    // Reads a TIA "PlcAlarmTextLists.xlsx" and turns it into readable, aligned
    // text so the existing line-diff can show what changed between versions.
    //
    // The TIA export has two worksheets:
    //   "TextList"      -> Name | ListRange | Comment [de-DE] | [en-GB] | [fr-FR]
    //   "TextListEntry" -> Parent | From | To | Text [de-DE] | [en-GB] | [fr-FR]
    //
    // Languages are separate columns whose header contains the locale in
    // square brackets, e.g. "Text [de-DE]". We keep all languages side by side.
    public static class XlsxTextExtractor
    {
        public static string ToText(string xlsxPath)
        {
            var sb = new StringBuilder();

            using (var workbook = new XLWorkbook(xlsxPath))
            {
                foreach (IXLWorksheet sheet in workbook.Worksheets)
                {
                    sb.AppendLine(string.Format(Strings.Xlsx_Worksheet, sheet.Name));

                    var range = sheet.RangeUsed();
                    if (range == null)
                    {
                        sb.AppendLine(Strings.Xlsx_Empty);
                        sb.AppendLine();
                        continue;
                    }

                    // Header row -> column names.
                    var headers = range.FirstRow().Cells()
                        .Select(c => c.GetString().Trim())
                        .ToList();

                    // Figure out the column widths so values line up nicely
                    // in the diff (monospace font in the diff window).
                    var colWidths = ComputeColumnWidths(range, headers.Count);

                    // Header line.
                    sb.AppendLine(FormatRow(headers, colWidths));
                    sb.AppendLine(SeparatorLine(colWidths));

                    // Data rows.
                    foreach (var row in range.RowsUsed().Skip(1))
                    {
                        var cells = new List<string>();
                        for (int i = 1; i <= headers.Count; i++)
                        {
                            cells.Add(row.Cell(i).GetString().Trim());
                        }
                        sb.AppendLine(FormatRow(cells, colWidths));
                    }

                    sb.AppendLine();
                }
            }

            return sb.ToString();
        }

        // Determine the max width of each column (header + all data).
        // Capped generously so long comments stay fully visible but a single
        // extreme outlier still can't blow the layout up completely.
        private static List<int> ComputeColumnWidths(IXLRange range, int colCount)
        {
            const int maxWidth = 200;
            var widths = new List<int>();

            for (int i = 1; i <= colCount; i++)
            {
                int max = 0;
                foreach (var row in range.RowsUsed())
                {
                    string val = row.Cell(i).GetString().Trim();
                    if (val.Length > max) max = val.Length;
                }
                widths.Add(Math.Min(max, maxWidth));
            }
            return widths;
        }

        // Format one row as "col1 | col2 | col3" with padding for alignment.
        private static string FormatRow(List<string> cells, List<int> widths)
        {
            var parts = new List<string>();
            for (int i = 0; i < widths.Count; i++)
            {
                string val = (i < cells.Count) ? cells[i] : "";
                if (val.Length > widths[i]) val = val.Substring(0, widths[i]);
                parts.Add(val.PadRight(widths[i]));
            }
            return string.Join(" | ", parts);
        }

        private static string SeparatorLine(List<int> widths)
        {
            var parts = widths.Select(w => new string('-', w));
            return string.Join("-+-", parts);
        }
    }
}