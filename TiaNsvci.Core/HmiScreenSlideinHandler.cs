using System;
using System.Collections.Generic;
using System.IO;
using Siemens.Engineering;
using Siemens.Engineering.Hmi;
using Siemens.Engineering.Hmi.Screen;
using Siemens.Engineering.HmiUnified;

namespace TiaNsvci
{
    // Exports/imports classic WinCC (Comfort/Advanced) HMI slide-in screens
    // to/from the master:
    //   HMI/<HmiName>/Slideins/<SlideinType>.xml
    //
    // Unlike screens/popups/templates, slide-ins are NOT a folder tree: the
    // HmiTarget exposes a single flat composition of at most four fixed
    // slide-ins, one per edge, identified by SlideinType (Top/Bottom/Left/
    // Right) - there is no Name and there are no user subfolders (verified
    // against the V20 DLL):
    //   export : ScreenSlidein.Export(FileInfo, ExportOptions)
    //   import : ScreenSlideinComposition.Import(FileInfo, ImportOptions)
    //   tree   : HmiTarget.ScreenSlideinFolder -> ScreenSlideinSystemFolder
    //            .ScreenSlideins (ScreenSlideinComposition)
    //
    // Import caveats match screens: referenced tags/graphic-lists/text-lists
    // must already exist in the target, and not every object round-trips
    // losslessly - verify per slide-in. Unified HMI is out of scope here.
    public class HmiScreenSlideinHandler : HmiClassicHandler
    {
        private const string SlideinsFolder = "Slideins";

        protected override string KindFolder { get { return SlideinsFolder; } }
        protected override string ObjectLabel { get { return Strings.Hmi_ObjSlidein; } }
        protected override string KindLabel { get { return Strings.Kind_HmiSlideins; } }
        protected override string UnifiedOnlyText { get { return Strings.Hmi_UnifiedOnlySlideins; } }

        // 'path' is master-relative: HMI/<device>/Slideins/... at fixed
        // positions (MasterLayout). A rooted path gives false.
        public static bool IsHmiScreenSlideinFile(string path)
        {
            return MasterLayout.IsHmiKind(MasterLayout.RelativeSegments(null, path), SlideinsFolder);
        }

        // ---- export -----------------------------------------------------

        // Flat: one file per slide-in, named by its type (no name, no folders).
        protected override void ExportDevice(HmiTarget hmi, string dir, string hmiName)
        {
            Directory.CreateDirectory(dir);

            foreach (ScreenSlidein slide in hmi.ScreenSlideinFolder.ScreenSlideins)
            {
                ExportOne(dir, hmiName, () => slide.SlideinType.ToString(),
                    f => slide.Export(f, ExportOptions.WithDefaults),
                    sanitizeFileName: false);
            }
        }

        // ---- import -----------------------------------------------------

        // The composition is flat; TIA matches the slide-in by the type carried
        // in the XML, so there is no folder to resolve.
        protected override void ImportInto(HmiTarget hmi, List<string> subFolders, FileInfo file)
        {
            hmi.ScreenSlideinFolder.ScreenSlideins.Import(file, ImportOptions.Override);
        }
    }
}
