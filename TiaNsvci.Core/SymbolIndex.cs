using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TiaNsvci
{
    // What kind of PLC object a symbol is. Derived from the file's extension
    // and its first token / XML root element - never guessed from the name.
    public enum SymbolKind
    {
        Unknown,
        FunctionBlock,      // FUNCTION_BLOCK    (.scl / .s7dcl)
        Function,           // FUNCTION          (.scl / .s7dcl)
        OrganizationBlock,  // ORGANIZATION_BLOCK(.scl / .s7dcl)
        DataBlock,          // global DB (SW.Blocks.GlobalDB xml / DATA_BLOCK scl)
        Udt,                // SW.Types.PlcStruct xml
        TagTable            // SW.Tags.PlcTagTable xml (holds tags + constants)
    }

    // One indexed PLC object.
    //
    // Name is the identity used in references: TIA writes every user symbol in
    // double quotes ("Name"), and the BlockExporter names each exported file by
    // that symbol, so the file's stem IS the symbol name. That is the only
    // reliable source for UDT/DB names, which do not carry their own name inside
    // the XML.
    public class SymbolInfo
    {
        public string Name { get; set; }
        public SymbolKind Kind { get; set; }
        public string RelativePath { get; set; }   // relative to the master root
        public string FullPath { get; set; }

        // Optimized-access flag where it is meaningful (blocks / DBs). Null when
        // not applicable (UDTs, tag tables) or not determinable from the file.
        // Needed by the later severity engine, not by the graph itself.
        public bool? IsOptimized { get; set; }
    }

    // Scans a master folder once and indexes every file-backed PLC object
    // (blocks, UDTs, global DBs, tag tables). Pure file I/O + regex, no TIA
    // Openness and no WPF dependency, so it is unit-testable offline against a
    // real master repo.
    //
    // Deliberately standalone: it does NOT reuse FolderComparer.ReadTextFile,
    // because FolderComparer pulls in the Excel text extractor (ClosedXML). The
    // read policy here is the same UTF-8-with-BOM-detection, just without that
    // dependency, so this parser can be compiled and tested on its own.
    public class SymbolIndex
    {
        // Extensions that carry a parsable symbol. .s7res is the resource half of
        // a graphical block (.s7dcl is its declaration half) and is skipped so
        // the block is indexed once, from the .s7dcl.
        private static readonly HashSet<string> SymbolExtensions =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".scl", ".s7dcl", ".xml" };

        // TIA identifiers are case-insensitive, so lookups are too.
        private readonly Dictionary<string, SymbolInfo> _byName =
            new Dictionary<string, SymbolInfo>(StringComparer.OrdinalIgnoreCase);

        // Names seen more than once (should not happen - TIA symbol names are
        // globally unique - but surfaced rather than silently dropped).
        public List<string> DuplicateNames { get; } = new List<string>();

        public string MasterRoot { get; private set; }

        public IEnumerable<SymbolInfo> Symbols { get { return _byName.Values; } }
        public int Count { get { return _byName.Count; } }

        // Resolve a referenced name to an indexed symbol, or null if the name is
        // not a file-backed object here (a primitive like Bool, a library type
        // like TimerOn_ms with no exported source, or a constant). This null is
        // exactly what keeps the dependency graph free of non-nodes.
        public SymbolInfo Resolve(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            SymbolInfo info;
            return _byName.TryGetValue(name.Trim(), out info) ? info : null;
        }

        public static SymbolIndex Build(string masterRoot)
        {
            var index = new SymbolIndex { MasterRoot = masterRoot };
            if (!Directory.Exists(masterRoot)) return index;

            foreach (string fullPath in Directory.GetFiles(
                masterRoot, "*.*", SearchOption.AllDirectories))
            {
                string ext = Path.GetExtension(fullPath);
                if (!SymbolExtensions.Contains(ext)) continue;

                // Skip anything living inside a .git / .githooks folder.
                string rel = fullPath.Substring(masterRoot.Length)
                    .TrimStart(Path.DirectorySeparatorChar,
                               Path.AltDirectorySeparatorChar);
                if (IsInIgnoredFolder(rel)) continue;

                var info = Classify(fullPath, rel, ext);
                if (info == null) continue;

                if (_TryAdd(index, info) == false)
                {
                    index.DuplicateNames.Add(info.Name);
                }
            }

            return index;
        }

        private static bool _TryAdd(SymbolIndex index, SymbolInfo info)
        {
            if (index._byName.ContainsKey(info.Name)) return false;
            index._byName[info.Name] = info;
            return true;
        }

        private static bool IsInIgnoredFolder(string relativePath)
        {
            string[] segments = relativePath.Split(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            foreach (string seg in segments)
            {
                if (seg.Equals(".git", StringComparison.OrdinalIgnoreCase)) return true;
                if (seg.Equals(".githooks", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        // Determine kind (and optimized flag) from the file content, not the
        // name. The symbol's identity is always the file stem.
        private static SymbolInfo Classify(string fullPath, string rel, string ext)
        {
            string name = Path.GetFileNameWithoutExtension(fullPath);
            string head = ReadHead(fullPath, 4000);

            SymbolKind kind;
            bool? optimized = null;

            if (ext.Equals(".xml", StringComparison.OrdinalIgnoreCase))
            {
                if (head.IndexOf("SW.Types.PlcStruct", StringComparison.Ordinal) >= 0)
                    kind = SymbolKind.Udt;
                else if (head.IndexOf("SW.Blocks.GlobalDB", StringComparison.Ordinal) >= 0)
                {
                    kind = SymbolKind.DataBlock;
                    optimized = ReadOptimized(head);
                }
                else if (head.IndexOf("SW.Tags.PlcTagTable", StringComparison.Ordinal) >= 0)
                    kind = SymbolKind.TagTable;
                else if (head.IndexOf("SW.Blocks.FB", StringComparison.Ordinal) >= 0)
                { kind = SymbolKind.FunctionBlock; optimized = ReadOptimized(head); }
                else if (head.IndexOf("SW.Blocks.FC", StringComparison.Ordinal) >= 0)
                { kind = SymbolKind.Function; optimized = ReadOptimized(head); }
                else if (head.IndexOf("SW.Blocks.OB", StringComparison.Ordinal) >= 0)
                { kind = SymbolKind.OrganizationBlock; optimized = ReadOptimized(head); }
                else
                    return null;   // some other XML - not a PLC symbol
            }
            else
            {
                // .scl / .s7dcl: kind from the first block keyword. FUNCTION_BLOCK
                // must be tested before FUNCTION (substring), hence the regex with
                // the specific keyword set.
                var m = Regex.Match(head,
                    @"\b(FUNCTION_BLOCK|ORGANIZATION_BLOCK|DATA_BLOCK|FUNCTION)\b");
                if (!m.Success) return null;
                switch (m.Groups[1].Value)
                {
                    case "FUNCTION_BLOCK":     kind = SymbolKind.FunctionBlock; break;
                    case "ORGANIZATION_BLOCK": kind = SymbolKind.OrganizationBlock; break;
                    case "DATA_BLOCK":         kind = SymbolKind.DataBlock; break;
                    default:                   kind = SymbolKind.Function; break;
                }
                optimized = ReadOptimized(head);
            }

            return new SymbolInfo
            {
                Name = name,
                Kind = kind,
                RelativePath = rel,
                FullPath = fullPath,
                IsOptimized = optimized
            };
        }

        // S7_Optimized_Access := 'TRUE'  (SCL attribute) or a MemoryLayout of
        // "Optimized"/"Standard" (XML DB). Best effort; null when absent.
        private static bool? ReadOptimized(string head)
        {
            var m = Regex.Match(head,
                @"S7_Optimized_Access\s*:=\s*'(TRUE|FALSE)'",
                RegexOptions.IgnoreCase);
            if (m.Success)
                return m.Groups[1].Value.Equals("TRUE",
                    StringComparison.OrdinalIgnoreCase);

            var ml = Regex.Match(head,
                @"<MemoryLayout>\s*(Optimized|Standard)\s*</MemoryLayout>",
                RegexOptions.IgnoreCase);
            if (ml.Success)
                return ml.Groups[1].Value.Equals("Optimized",
                    StringComparison.OrdinalIgnoreCase);

            return null;
        }

        // Read at most maxChars characters, honoring a UTF-8 BOM if present.
        private static string ReadHead(string path, int maxChars)
        {
            using (var reader = new StreamReader(
                path, new UTF8Encoding(false), true))
            {
                var buffer = new char[maxChars];
                int read = reader.Read(buffer, 0, maxChars);
                return new string(buffer, 0, read);
            }
        }

        // Full text of a symbol's file, UTF-8 with BOM detection. Used by the
        // dependency graph to scan for references.
        public static string ReadAllText(string path)
        {
            using (var reader = new StreamReader(
                path, new UTF8Encoding(false), true))
            {
                return reader.ReadToEnd();
            }
        }
    }
}
