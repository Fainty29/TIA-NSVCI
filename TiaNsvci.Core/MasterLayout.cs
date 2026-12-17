using System;
using System.Collections.Generic;
using System.IO;

namespace TiaNsvci
{
    // Where things live in the master, as the exporters write it:
    //   <PLC>/ProgramBlocks/..., <PLC>/PlcDataTypes/..., ...   (BlockExporter)
    //   HMI/<device>/<Kind>/<sub folders...>/<file>             (HMI handlers)
    //       Kind = TextLists | Tags | Screens | Popups | Templates | Slideins
    //   Faceplates/<type folders...>/<file>                      (faceplates)
    //
    // Routing reads these fixed positions on the MASTER-RELATIVE path. It
    // used to look for "HMI" + "<Kind>" or "Faceplates" as a segment anywhere
    // in the full path - which also matched the master root folder and PLC
    // block groups (e.g. a group "Faceplates" or "HMI/Tags"), sent PLC blocks
    // past the F-block guard to the HMI importers, and let a screen folder
    // called "Tags" route as a tag table (audit F-10).
    public static class MasterLayout
    {
        public const string HmiRoot = "HMI";
        public const string FaceplatesRoot = "Faceplates";

        // Segments of 'path' relative to masterRoot. 'path' may already be
        // master-relative (then masterRoot is not needed). A rooted path
        // outside masterRoot, or without a masterRoot, gives null - such a
        // path cannot be placed in the layout.
        public static string[] RelativeSegments(string masterRoot, string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string rel = path;
            if (Path.IsPathRooted(path))
            {
                if (string.IsNullOrEmpty(masterRoot)) return null;
                string root = Path.GetFullPath(masterRoot).TrimEnd('\\', '/')
                    + Path.DirectorySeparatorChar;
                string full = Path.GetFullPath(path);
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return null;
                rel = full.Substring(root.Length);
            }
            return rel.Replace('\\', '/').Split(new[] { '/' },
                StringSplitOptions.RemoveEmptyEntries);
        }

        // Master-relative path with '/' separators, or null (see above).
        public static string RelativePath(string masterRoot, string path)
        {
            string[] segs = RelativeSegments(masterRoot, path);
            return segs == null ? null : string.Join("/", segs);
        }

        // HMI/<device>/<kindFolder>/.../<file>
        public static bool IsHmiKind(string[] rel, string kindFolder)
        {
            return rel != null && rel.Length >= 4
                && Same(rel[0], HmiRoot) && Same(rel[2], kindFolder);
        }

        // <device> of HMI/<device>/<Kind>/..., else null.
        public static string HmiDevice(string[] rel)
        {
            return rel != null && rel.Length >= 4 && Same(rel[0], HmiRoot)
                ? rel[1] : null;
        }

        // The folders between <Kind> and the file name.
        public static List<string> HmiSubFolders(string[] rel)
        {
            var result = new List<string>();
            if (rel == null) return result;
            for (int i = 3; i < rel.Length - 1; i++) result.Add(rel[i]);
            return result;
        }

        // Faceplates/.../<file>
        public static bool IsFaceplate(string[] rel)
        {
            return rel != null && rel.Length >= 2 && Same(rel[0], FaceplatesRoot);
        }

        // <PLC>/PlcDataTypes/.../<file>
        public const string PlcDataTypesFolder = "PlcDataTypes";
        public static bool IsPlcDataType(string[] rel)
        {
            return rel != null && rel.Length >= 3 && Same(rel[1], PlcDataTypesFolder)
                && !Same(rel[0], HmiRoot) && !Same(rel[0], FaceplatesRoot);
        }

        private static bool Same(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }
}
