using System;
using System.Collections.Generic;
using System.IO;
using Siemens.Engineering;
using Siemens.Engineering.Hmi;
using Siemens.Engineering.Hmi.Screen;
using Siemens.Engineering.HmiUnified;

namespace TiaNsvci
{
    // Exports/imports classic WinCC (Comfort/Advanced) HMI screens to/from the
    // master, mirroring the screen folder tree:
    //   HMI/<HmiName>/Screens/<subfolder...>/<ScreenName>.xml
    //
    // Verified against the V20 DLL:
    //   export : Screen.Export(FileInfo, ExportOptions)        (per screen, XML)
    //   import : ScreenComposition.Import(FileInfo, ImportOptions)
    //   tree   : HmiTarget.ScreenFolder -> ScreenSystemFolder
    //            .Screens (ScreenComposition) + .Folders (user folders)
    //
    // This is the EXPORT-first step toward a screen generator: a real screen
    // XML is the template. Import is included so the compare take-over routes
    // screens correctly (never to the block importer). Caveats on import:
    // referenced tags/graphic-lists/text-lists must already exist in the target
    // project, and not every object round-trips losslessly - verify per screen.
    //
    // WinCC Unified screens use a different API and are out of scope here (the
    // target project is classic Advanced).
    public class HmiScreenHandler : HmiClassicHandler
    {
        private const string ScreensFolder = "Screens";

        protected override string KindFolder { get { return ScreensFolder; } }
        protected override string ObjectLabel { get { return Strings.Hmi_ObjScreen; } }
        protected override string KindLabel { get { return Strings.Kind_HmiScreens; } }
        protected override string UnifiedOnlyText { get { return Strings.Hmi_UnifiedOnlyScreens; } }

        // 'path' is master-relative: HMI/<device>/Screens/... at fixed
        // positions (MasterLayout). A rooted path gives false.
        public static bool IsHmiScreenFile(string path)
        {
            return MasterLayout.IsHmiKind(MasterLayout.RelativeSegments(null, path), ScreensFolder);
        }

        // ---- export -----------------------------------------------------

        protected override void ExportDevice(HmiTarget hmi, string dir, string hmiName)
        {
            ExportLevel(hmi.ScreenFolder.Screens, hmi.ScreenFolder.Folders, dir, hmiName);
        }

        private void ExportLevel(ScreenComposition screens,
            ScreenUserFolderComposition folders, string dir, string hmiName)
        {
            Directory.CreateDirectory(dir);

            foreach (Screen screen in screens)
            {
                ExportOne(dir, hmiName, () => screen.Name,
                    f => screen.Export(f, ExportOptions.WithDefaults));
            }

            foreach (ScreenUserFolder f in folders)
            {
                string sub = Path.Combine(dir, BlockExporter.SanitizeName(f.Name));
                ExportLevel(f.Screens, f.Folders, sub, hmiName);
            }
        }

        // ---- import -----------------------------------------------------

        // Find-or-create the nested user folder described by 'subFolders' and
        // import into its Screens composition. Empty => the system folder.
        protected override void ImportInto(HmiTarget hmi, List<string> subFolders, FileInfo file)
        {
            ScreenComposition screens = hmi.ScreenFolder.Screens;
            ScreenUserFolderComposition folders = hmi.ScreenFolder.Folders;

            foreach (string seg in subFolders)
            {
                ScreenUserFolder grp = FindFolder(folders, f => f.Name, seg)
                    ?? folders.Create(seg);
                screens = grp.Screens;
                folders = grp.Folders;
            }
            screens.Import(file, ImportOptions.Override);
        }
    }
}
