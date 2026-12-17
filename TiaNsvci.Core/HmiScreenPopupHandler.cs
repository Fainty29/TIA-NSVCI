using System;
using System.Collections.Generic;
using System.IO;
using Siemens.Engineering;
using Siemens.Engineering.Hmi;
using Siemens.Engineering.Hmi.Screen;
using Siemens.Engineering.HmiUnified;

namespace TiaNsvci
{
    // Exports/imports classic WinCC (Comfort/Advanced) HMI pop-up screens
    // to/from the master, mirroring the pop-up folder tree:
    //   HMI/<HmiName>/Popups/<subfolder...>/<PopupName>.xml
    //
    // Structurally identical to HmiScreenHandler - the pop-up API mirrors the
    // screen API one-to-one (verified against the V20 DLL):
    //   export : ScreenPopup.Export(FileInfo, ExportOptions)
    //   import : ScreenPopupComposition.Import(FileInfo, ImportOptions)
    //   tree   : HmiTarget.ScreenPopupFolder -> ScreenPopupSystemFolder
    //            .ScreenPopups (ScreenPopupComposition) + .Folders (user folders)
    //
    // Shared flow (log, counters, staged export, single-file import) lives
    // in HmiClassicHandler (audit F-17); only the typed composition access is
    // here, because the compositions share no base carrying Export/Import.
    //
    // Import caveats match screens: referenced tags/graphic-lists/text-lists
    // must already exist in the target, and not every object round-trips
    // losslessly - verify per pop-up. Unified HMI is out of scope here.
    public class HmiScreenPopupHandler : HmiClassicHandler
    {
        private const string PopupsFolder = "Popups";

        protected override string KindFolder { get { return PopupsFolder; } }
        protected override string ObjectLabel { get { return Strings.Hmi_ObjPopup; } }
        protected override string KindLabel { get { return Strings.Kind_HmiPopups; } }
        protected override string UnifiedOnlyText { get { return Strings.Hmi_UnifiedOnlyPopups; } }

        // 'path' is master-relative: HMI/<device>/Popups/... at fixed
        // positions (MasterLayout). A rooted path gives false.
        public static bool IsHmiScreenPopupFile(string path)
        {
            return MasterLayout.IsHmiKind(MasterLayout.RelativeSegments(null, path), PopupsFolder);
        }

        // ---- export -----------------------------------------------------

        protected override void ExportDevice(HmiTarget hmi, string dir, string hmiName)
        {
            ExportLevel(hmi.ScreenPopupFolder.ScreenPopups, hmi.ScreenPopupFolder.Folders, dir, hmiName);
        }

        private void ExportLevel(ScreenPopupComposition popups,
            ScreenPopupUserFolderComposition folders, string dir, string hmiName)
        {
            Directory.CreateDirectory(dir);

            foreach (ScreenPopup popup in popups)
            {
                ExportOne(dir, hmiName, () => popup.Name,
                    f => popup.Export(f, ExportOptions.WithDefaults));
            }

            foreach (ScreenPopupUserFolder f in folders)
            {
                string sub = Path.Combine(dir, BlockExporter.SanitizeName(f.Name));
                ExportLevel(f.ScreenPopups, f.Folders, sub, hmiName);
            }
        }

        // ---- import -----------------------------------------------------

        // Find-or-create the nested user folder described by 'subFolders' and
        // import into its ScreenPopups composition. Empty => the system folder.
        protected override void ImportInto(HmiTarget hmi, List<string> subFolders, FileInfo file)
        {
            ScreenPopupComposition popups = hmi.ScreenPopupFolder.ScreenPopups;
            ScreenPopupUserFolderComposition folders = hmi.ScreenPopupFolder.Folders;

            foreach (string seg in subFolders)
            {
                ScreenPopupUserFolder grp = FindFolder(folders, f => f.Name, seg)
                    ?? folders.Create(seg);
                popups = grp.ScreenPopups;
                folders = grp.Folders;
            }
            popups.Import(file, ImportOptions.Override);
        }
    }
}
