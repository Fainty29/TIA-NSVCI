using System;
using System.Collections.Generic;
using System.IO;
using Siemens.Engineering;
using Siemens.Engineering.Hmi;
using Siemens.Engineering.Hmi.Tag;
using Siemens.Engineering.HmiUnified;

namespace TiaNsvci
{
    // Exports/imports classic WinCC (Comfort/Advanced) HMI tag tables to/from the
    // master, mirroring the tag folder tree:
    //   HMI/<HmiName>/Tags/<subfolder...>/<TableName>.xml
    //
    // Motivation: HMI tags carry limits (Ober-/Untergrenze, MinValue/MaxValue in
    // the project). These occasionally vanish from the live project, and until now
    // there was no versioned master copy to diff against or restore from. Versioning
    // the tag tables makes such changes visible in git; whether Openness exports the
    // limits losslessly (so an Override-import truly restores them, rather than only
    // surfacing the loss as a diff) is a known classic-WinCC question that is verified
    // against a real export - see the module docs / hand-over notes.
    //
    // Verified against the V20 DLL (namespace Siemens.Engineering.Hmi.Tag):
    //   export : TagTable.Export(FileInfo, ExportOptions)              (per table, XML)
    //   import : TagTableComposition.Import(FileInfo, ImportOptions)   (-> IList)
    //   tree   : HmiTarget.TagFolder -> TagSystemFolder
    //            .TagTables (TagTableComposition) + .Folders (TagUserFolderComposition)
    //            TagUserFolder has its own .TagTables + .Folders (nested groups)
    //
    // WinCC Unified tags use a different API (HmiSoftware.HmiTags) and are out of
    // scope here (the target project is classic Advanced).
    public class HmiTagTableHandler : HmiClassicHandler
    {
        private const string TagsFolder = "Tags";

        protected override string KindFolder { get { return TagsFolder; } }
        protected override string ObjectLabel { get { return Strings.Hmi_ObjTagTable; } }
        protected override string KindLabel { get { return Strings.Kind_HmiTagTables; } }
        protected override string UnifiedOnlyText { get { return Strings.Hmi_UnifiedOnlyTagTables; } }

        // 'path' is master-relative: HMI/<device>/Tags/... at fixed
        // positions (MasterLayout). A rooted path gives false.
        public static bool IsHmiTagTableFile(string path)
        {
            return MasterLayout.IsHmiKind(MasterLayout.RelativeSegments(null, path), TagsFolder);
        }

        // ---- export -----------------------------------------------------

        protected override void ExportDevice(HmiTarget hmi, string dir, string hmiName)
        {
            ExportLevel(hmi.TagFolder.TagTables, hmi.TagFolder.Folders, dir, hmiName);
        }

        private void ExportLevel(TagTableComposition tables,
            TagUserFolderComposition folders, string dir, string hmiName)
        {
            Directory.CreateDirectory(dir);

            foreach (TagTable table in tables)
            {
                ExportOne(dir, hmiName, () => table.Name,
                    f => table.Export(f, ExportOptions.WithDefaults));
            }

            foreach (TagUserFolder f in folders)
            {
                string sub = Path.Combine(dir, BlockExporter.SanitizeName(f.Name));
                ExportLevel(f.TagTables, f.Folders, sub, hmiName);
            }
        }

        // ---- import -----------------------------------------------------

        // Find-or-create the nested user folder described by 'subFolders' and
        // import into its TagTables composition. Empty => the system folder.
        protected override void ImportInto(HmiTarget hmi, List<string> subFolders, FileInfo file)
        {
            TagTableComposition tables = hmi.TagFolder.TagTables;
            TagUserFolderComposition folders = hmi.TagFolder.Folders;

            foreach (string seg in subFolders)
            {
                TagUserFolder grp = FindFolder(folders, f => f.Name, seg)
                    ?? folders.Create(seg);
                tables = grp.TagTables;
                folders = grp.Folders;
            }
            tables.Import(file, ImportOptions.Override);
        }
    }
}
