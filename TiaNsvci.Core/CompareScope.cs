using System;
using System.Collections.Generic;

namespace TiaNsvci
{
    // Which object kinds an export/compare covers ("Umfang" in the GUI).
    // PLC data types (<PLC>/PlcDataTypes/...) are their own kind. Everything
    // else that is not a recognised HMI object counts as Software (PLC
    // blocks, tag tables and the .xlsx alarm text lists).
    public class CompareScope
    {
        public bool Software { get; set; } = true;
        public bool PlcTypes { get; set; } = true;
        public bool TextLists { get; set; } = true;
        public bool Tags { get; set; } = true;
        public bool Screens { get; set; } = true;
        public bool Popups { get; set; } = true;
        public bool Templates { get; set; } = true;
        public bool Slideins { get; set; } = true;
        public bool Faceplates { get; set; } = true;

        public static CompareScope All() { return new CompareScope(); }

        // "software,screens" -> only those kinds. Null/empty/"all" -> all.
        public static CompareScope Parse(string list)
        {
            if (string.IsNullOrWhiteSpace(list)
                || list.Trim().Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                return All();
            }
            var s = new CompareScope
            {
                Software = false, PlcTypes = false, TextLists = false, Tags = false,
                Screens = false, Popups = false, Templates = false, Slideins = false,
                Faceplates = false
            };
            foreach (string raw in list.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                switch (raw.Trim().ToLowerInvariant())
                {
                    // "software"/"plc" keep their old meaning (incl. data types)
                    // so existing scripts behave the same.
                    case "software": case "plc": s.Software = s.PlcTypes = true; break;
                    case "blocks": s.Software = true; break;
                    case "plctypes": case "udts": s.PlcTypes = true; break;
                    case "textlists": s.TextLists = true; break;
                    case "tags": s.Tags = true; break;
                    case "screens": s.Screens = true; break;
                    case "popups": s.Popups = true; break;
                    case "templates": s.Templates = true; break;
                    case "slideins": s.Slideins = true; break;
                    case "faceplates": s.Faceplates = true; break;
                    case "hmi":
                        s.TextLists = s.Tags = s.Screens = s.Popups = true;
                        s.Templates = s.Slideins = s.Faceplates = true;
                        break;
                    default:
                        throw new ArgumentException(string.Format(Strings.Scope_Unknown, raw));
                }
            }
            return s;
        }

        public bool IsPathInScope(string relativePath)
        {
            if (HmiTextListHandler.IsHmiTextListFile(relativePath)) return TextLists;
            if (HmiTagTableHandler.IsHmiTagTableFile(relativePath)) return Tags;
            if (HmiScreenHandler.IsHmiScreenFile(relativePath)) return Screens;
            if (HmiScreenPopupHandler.IsHmiScreenPopupFile(relativePath)) return Popups;
            if (HmiScreenTemplateHandler.IsHmiScreenTemplateFile(relativePath)) return Templates;
            if (HmiScreenSlideinHandler.IsHmiScreenSlideinFile(relativePath)) return Slideins;
            if (HmiFaceplateHandler.IsFaceplateFile(relativePath)) return Faceplates;
            if (MasterLayout.IsPlcDataType(MasterLayout.RelativeSegments(null, relativePath)))
            {
                return PlcTypes;
            }
            return Software;
        }
    }
}
