using System;
using System.Collections.Generic;
using Siemens.Engineering;
using Siemens.Engineering.Hmi;
using Siemens.Engineering.Hmi.Screen;
using Siemens.Engineering.Hmi.TextGraphicList;
using Siemens.Engineering.HmiUnified;
using Siemens.Engineering.HmiUnified.TextGraphicList;

namespace TiaNsvci
{
    // Diagnostic: which HMI devices does the open project have, are they
    // classic (WinCC Comfort/Advanced) or WinCC Unified, and which text lists
    // do they contain? Read-only; lists names/counts so the export/import can
    // be judged before running it. Uses HmiTextListHandler.CollectHmi for the
    // same device traversal the handler uses.
    public static class HmiTextListProbe
    {
        public static List<string> Run(Project project)
        {
            var log = new List<string>();
            log.Add(Strings.HmiProbe_Title);
            log.Add(string.Format(Strings.Probe_Time, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")));
            log.Add("");

            if (project == null)
            {
                log.Add(Strings.HmiProbe_NoProject);
                return log;
            }

            var classic = new List<HmiTarget>();
            var unified = new List<HmiSoftware>();
            try
            {
                HmiTextListHandler.CollectHmi(project, classic, unified);
            }
            catch (Exception ex)
            {
                log.Add(string.Format(Strings.HmiProbe_DeviceScanError, ex.Message));
                return log;
            }

            log.Add(string.Format(Strings.HmiProbe_Found, classic.Count, unified.Count));
            log.Add("");

            foreach (HmiTarget hmi in classic)
            {
                log.Add(string.Format(Strings.HmiProbe_ClassicHeader, hmi.Name));
                try
                {
                    int n = 0;
                    foreach (TextList tl in hmi.TextLists)
                    {
                        n++;
                        log.Add("   " + string.Format(Strings.HmiProbe_TextList, tl.Name));
                    }
                    if (n == 0) log.Add("   " + Strings.HmiProbe_NoTextLists);
                    else log.Add("   " + string.Format(Strings.HmiProbe_SumClassic, n));
                }
                catch (Exception ex)
                {
                    log.Add("   " + string.Format(Strings.HmiProbe_TextListsReadError, ex.Message));
                }

                // Screens (classic): count across the whole folder tree.
                try
                {
                    int screens = CountScreens(hmi.ScreenFolder.Screens,
                        hmi.ScreenFolder.Folders);
                    log.Add("   " + string.Format(Strings.HmiProbe_Screens, screens));
                }
                catch (Exception ex)
                {
                    log.Add("   " + string.Format(Strings.HmiProbe_ScreensReadError, ex.Message));
                }
                log.Add("");
            }

            foreach (HmiSoftware hmi in unified)
            {
                log.Add(string.Format(Strings.HmiProbe_UnifiedHeader, hmi.Name));
                try
                {
                    int user = 0, sys = 0;
                    foreach (HmiTextList tl in hmi.HmiTextLists)
                    {
                        user++;
                        log.Add("   " + string.Format(Strings.HmiProbe_UserTextList, tl.Name));
                    }
                    foreach (HmiSystemTextList tl in hmi.HmiSystemTextLists)
                    {
                        sys++;
                    }
                    log.Add("   " + string.Format(Strings.HmiProbe_SumUnified, user, sys));
                    log.Add("   " + Strings.HmiProbe_UnifiedExport);
                }
                catch (Exception ex)
                {
                    log.Add("   " + string.Format(Strings.HmiProbe_TextListsReadError, ex.Message));
                }
                log.Add("");
            }

            log.Add(Strings.Probe_Conclusion);
            if (classic.Count == 0 && unified.Count == 0)
            {
                log.Add(Strings.HmiProbe_NoHmi);
            }
            else
            {
                foreach (string line in Strings.HmiProbe_ConclusionOk.Replace("\r\n", "\n").Split('\n'))
                {
                    log.Add(line);
                }
            }
            return log;
        }

        // Recursively count classic screens across the screen folder tree.
        private static int CountScreens(ScreenComposition screens,
            ScreenUserFolderComposition folders)
        {
            int n = 0;
            foreach (Screen s in screens) { n++; }
            foreach (ScreenUserFolder f in folders)
            {
                n += CountScreens(f.Screens, f.Folders);
            }
            return n;
        }
    }
}
