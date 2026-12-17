using System;
using System.Collections.Generic;
using System.IO;
using Siemens.Engineering;
using Siemens.Engineering.Hmi;
using Siemens.Engineering.Hmi.Screen;
using Siemens.Engineering.HmiUnified;

namespace TiaNsvci
{
    // Exports/imports classic WinCC (Comfort/Advanced) HMI screen templates
    // (Vorlagen) to/from the master, mirroring the template folder tree:
    //   HMI/<HmiName>/Templates/<subfolder...>/<TemplateName>.xml
    //
    // Structurally identical to HmiScreenHandler/HmiScreenPopupHandler - the
    // template API mirrors the screen API one-to-one (verified against the
    // V20 DLL):
    //   export : ScreenTemplate.Export(FileInfo, ExportOptions)
    //   import : ScreenTemplateComposition.Import(FileInfo, ImportOptions)
    //   tree   : HmiTarget.ScreenTemplateFolder -> ScreenTemplateSystemFolder
    //            .ScreenTemplates (ScreenTemplateComposition) + .Folders
    //
    // Shared flow (log, counters, staged export, single-file import) lives
    // in HmiClassicHandler (audit F-17); only the typed composition access is
    // here, because the compositions share no base carrying Export/Import.
    //
    // Import caveats match screens: referenced tags/graphic-lists/text-lists
    // must already exist in the target, and not every object round-trips
    // losslessly - verify per template. Unified HMI is out of scope here.
    public class HmiScreenTemplateHandler : HmiClassicHandler
    {
        private const string TemplatesFolder = "Templates";

        protected override string KindFolder { get { return TemplatesFolder; } }
        protected override string ObjectLabel { get { return Strings.Hmi_ObjTemplate; } }
        protected override string KindLabel { get { return Strings.Kind_HmiTemplates; } }
        protected override string UnifiedOnlyText { get { return Strings.Hmi_UnifiedOnlyTemplates; } }

        // 'path' is master-relative: HMI/<device>/Templates/... at fixed
        // positions (MasterLayout). A rooted path gives false.
        public static bool IsHmiScreenTemplateFile(string path)
        {
            return MasterLayout.IsHmiKind(MasterLayout.RelativeSegments(null, path), TemplatesFolder);
        }

        // ---- export -----------------------------------------------------

        protected override void ExportDevice(HmiTarget hmi, string dir, string hmiName)
        {
            ExportLevel(hmi.ScreenTemplateFolder.ScreenTemplates, hmi.ScreenTemplateFolder.Folders, dir, hmiName);
        }

        private void ExportLevel(ScreenTemplateComposition templates,
            ScreenTemplateUserFolderComposition folders, string dir, string hmiName)
        {
            Directory.CreateDirectory(dir);

            foreach (ScreenTemplate template in templates)
            {
                ExportOne(dir, hmiName, () => template.Name,
                    f => template.Export(f, ExportOptions.WithDefaults));
            }

            foreach (ScreenTemplateUserFolder f in folders)
            {
                string sub = Path.Combine(dir, BlockExporter.SanitizeName(f.Name));
                ExportLevel(f.ScreenTemplates, f.Folders, sub, hmiName);
            }
        }

        // ---- import -----------------------------------------------------

        // Find-or-create the nested user folder described by 'subFolders' and
        // import into its ScreenTemplates composition. Empty => the system folder.
        protected override void ImportInto(HmiTarget hmi, List<string> subFolders, FileInfo file)
        {
            ScreenTemplateComposition templates = hmi.ScreenTemplateFolder.ScreenTemplates;
            ScreenTemplateUserFolderComposition folders = hmi.ScreenTemplateFolder.Folders;

            foreach (string seg in subFolders)
            {
                ScreenTemplateUserFolder grp = FindFolder(folders, f => f.Name, seg)
                    ?? folders.Create(seg);
                templates = grp.ScreenTemplates;
                folders = grp.Folders;
            }
            templates.Import(file, ImportOptions.Override);
        }
    }
}
