using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TiaNsvci
{
    // How dangerous a change to a block/UDT is for the objects that depend on it.
    // Ordered by rank (higher = more severe) so the compare view can sort the
    // dangerous few to the top. This ordering is what fights alarm fatigue:
    // cosmetic churn never outranks a real interface break.
    public enum ChangeSeverity
    {
        None = 0,
        Cosmetic = 1,    // comments / whitespace / version-history header only
        Behavioral = 2,  // body logic changed, interface intact (behaviour, not shape)
        Additive = 3,    // member added to an optimized interface (usually safe)
        Breaking = 4,    // member removed / renamed / retyped (callers break)
        HmiBreaking = 5  // a breaking change on an HMI-bound member - and the HMI
                         // side is not exportable, so nothing downstream catches it
    }

    // The classification plus the human-readable reasons behind it.
    public class SeverityResult
    {
        public ChangeSeverity Severity { get; set; }
        public List<string> Reasons { get; } = new List<string>();

        public string ShortText
        {
            get
            {
                switch (Severity)
                {
                    case ChangeSeverity.HmiBreaking: return Strings.Severity_HmiBreaking;
                    case ChangeSeverity.Breaking:    return Strings.Severity_Breaking;
                    case ChangeSeverity.Additive:    return Strings.Severity_Additive;
                    case ChangeSeverity.Behavioral:  return Strings.Severity_Behavioral;
                    case ChangeSeverity.Cosmetic:    return Strings.Severity_Cosmetic;
                    default:                         return "";
                }
            }
        }
    }

    // Classifies the change between the OLD and NEW text of one block/UDT by
    // comparing their INTERFACES (the part dependents actually rely on), not by
    // counting changed lines.
    //
    // Assumption baked in (confirmed for this shop): blocks are almost all
    // optimized, so adding a member is safe (Additive) while removing / renaming
    // / retyping breaks callers (Breaking). The optimized flag is still checked
    // per object; a non-optimized block escalates an add to Breaking because of
    // the absolute-offset shift. A breaking change on an HMI-visible member
    // becomes HmiBreaking, because HMI screens cannot be exported and so no
    // compile or compare will ever flag the break.
    public static class SeverityClassifier
    {
        // One interface element other objects can depend on by name.
        private class Member
        {
            public string Name;       // dotted path for nested UDT members
            public string TypeSig;    // normalized datatype text
            public bool HmiVisible;   // ExternalVisible / ExternalAccessible
        }

        // isXml: the object is stored as an Openness XML member tree (a UDT or a
        // global DB) - parse members from <Section>/<Member>. Otherwise it is an
        // SCL block and the caller-visible VAR_INPUT/OUTPUT/IN_OUT sections apply.
        public static SeverityResult Classify(
            string oldText, string newText, bool isXml, bool? isOptimized)
        {
            var result = new SeverityResult();

            if (oldText == null || newText == null)
            {
                // One-sided (added/removed whole object): not an interface delta
                // this engine reasons about; leave as None and let the caller's
                // status ("only in ...") carry it.
                result.Severity = ChangeSeverity.None;
                return result;
            }

            List<Member> oldM = isXml ? ParseUdt(oldText) : ParseSclInterface(oldText);
            List<Member> newM = isXml ? ParseUdt(newText) : ParseSclInterface(newText);

            var oldByName = ToMap(oldM);
            var newByName = ToMap(newM);

            var removed = oldByName.Keys.Where(k => !newByName.ContainsKey(k)).ToList();
            var added = newByName.Keys.Where(k => !oldByName.ContainsKey(k)).ToList();
            var retyped = oldByName.Keys
                .Where(k => newByName.ContainsKey(k)
                    && !SameType(oldByName[k].TypeSig, newByName[k].TypeSig))
                .ToList();

            // Pair a removed+added with the same type as a rename (nicer wording;
            // severity is Breaking either way).
            var renames = new List<string>();
            foreach (string r in removed.ToList())
            {
                string match = added.FirstOrDefault(
                    a => SameType(oldByName[r].TypeSig, newByName[a].TypeSig));
                if (match != null)
                {
                    renames.Add(r + " -> " + match);
                    removed.Remove(r);
                    added.Remove(match);
                }
            }

            bool breaking = removed.Count > 0 || retyped.Count > 0 || renames.Count > 0;

            // Members whose break the HMI cannot see.
            bool hmiHit =
                removed.Any(k => oldByName[k].HmiVisible)
                || retyped.Any(k => oldByName[k].HmiVisible || newByName[k].HmiVisible)
                || renames.Any(rn => oldByName.ContainsKey(rn.Split(' ')[0])
                        && oldByName[rn.Split(' ')[0]].HmiVisible);

            if (breaking)
            {
                foreach (var rn in renames) result.Reasons.Add(string.Format(Strings.Severity_MemberRenamed, rn));
                foreach (var k in removed) result.Reasons.Add(string.Format(Strings.Severity_MemberRemoved, k)
                    + (oldByName[k].HmiVisible ? " " + Strings.Severity_HmiVisibleSuffix : ""));
                foreach (var k in retyped) result.Reasons.Add(string.Format(Strings.Severity_TypeChanged,
                    k, oldByName[k].TypeSig, newByName[k].TypeSig));
                result.Severity = hmiHit ? ChangeSeverity.HmiBreaking : ChangeSeverity.Breaking;
                return result;
            }

            if (added.Count > 0)
            {
                bool optimized = isOptimized ?? true;   // shop default: optimized
                foreach (var k in added) result.Reasons.Add(string.Format(Strings.Severity_MemberAdded, k)
                    + (newByName[k].HmiVisible ? " " + Strings.Severity_HmiVisibleSuffix : ""));

                if (!optimized)
                {
                    result.Reasons.Add(Strings.Severity_NotOptimized);
                    result.Severity = ChangeSeverity.Breaking;
                }
                else
                {
                    result.Severity = ChangeSeverity.Additive;
                }
                return result;
            }

            // No interface delta. Distinguish pure cosmetics from a body change.
            if (NormalizeForCosmetic(oldText) == NormalizeForCosmetic(newText))
            {
                result.Severity = ChangeSeverity.Cosmetic;
                result.Reasons.Add(Strings.Severity_OnlyCosmetic);
            }
            else
            {
                result.Severity = ChangeSeverity.Behavioral;
                result.Reasons.Add(Strings.Severity_BodyChanged);
            }
            return result;
        }

        private static Dictionary<string, Member> ToMap(List<Member> members)
        {
            var map = new Dictionary<string, Member>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in members) map[m.Name] = m;   // last wins on dup
            return map;
        }

        private static bool SameType(string a, string b)
        {
            return string.Equals(Collapse(a), Collapse(b),
                StringComparison.OrdinalIgnoreCase);
        }

        private static string Collapse(string s)
        {
            return Regex.Replace(s ?? "", @"\s+", "").Trim();
        }

        // ------------------------------------------------------------------
        // UDT XML: members (nested, dotted paths) with their datatype and
        // HMI visibility. Parsed with the XML reader (robust to nesting), by
        // local element name so the Openness namespace is irrelevant.
        // ------------------------------------------------------------------
        private static List<Member> ParseUdt(string xml)
        {
            var members = new List<Member>();
            XDocument doc;
            try { doc = XDocument.Parse(xml); }
            catch { return members; }

            var sections = doc.Descendants()
                .Where(e => e.Name.LocalName == "Section");
            foreach (var section in sections)
            {
                foreach (var m in section.Elements()
                    .Where(e => e.Name.LocalName == "Member"))
                {
                    WalkMember(m, "", members);
                }
            }
            return members;
        }

        private static void WalkMember(XElement el, string prefix, List<Member> acc)
        {
            string name = (string)el.Attribute("Name");
            if (string.IsNullOrEmpty(name)) return;
            string path = prefix.Length == 0 ? name : prefix + "." + name;
            string type = (string)el.Attribute("Datatype") ?? "";

            acc.Add(new Member
            {
                Name = path,
                TypeSig = type,
                HmiVisible = ReadHmiVisible(el)
            });

            // Recurse into nested struct members.
            foreach (var child in el.Elements()
                .Where(e => e.Name.LocalName == "Member"))
            {
                WalkMember(child, path, acc);
            }
        }

        private static bool ReadHmiVisible(XElement member)
        {
            var attrList = member.Elements()
                .FirstOrDefault(e => e.Name.LocalName == "AttributeList");
            if (attrList == null) return true;   // no attrs -> default visible

            bool vis = true, acc = true;
            foreach (var ba in attrList.Elements()
                .Where(e => e.Name.LocalName == "BooleanAttribute"))
            {
                string n = (string)ba.Attribute("Name");
                bool val = string.Equals((ba.Value ?? "").Trim(), "true",
                    StringComparison.OrdinalIgnoreCase);
                if (n == "ExternalVisible") vis = val;
                else if (n == "ExternalAccessible") acc = val;
            }
            return vis || acc;
        }

        // ------------------------------------------------------------------
        // SCL block: top-level members of the caller-visible sections
        // (VAR_INPUT / VAR_OUTPUT / VAR_IN_OUT). Static/temp/constant are
        // internal and do not change the call contract of an optimized block.
        // ------------------------------------------------------------------
        private static readonly Regex MemberStart = new Regex(
            @"^\s*""?([A-Za-z_][A-Za-z0-9_]*)""?\s*(\{[^{}]*\})?\s*:\s*(.*)$",
            RegexOptions.Compiled);

        private static List<Member> ParseSclInterface(string scl)
        {
            var members = new List<Member>();
            string[] lines = scl.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');

            int section = 0;   // 0=none 1=input 2=output 3=inout 9=other
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                string u = line.Trim().ToUpperInvariant();

                if (u.StartsWith("BEGIN")) break;
                if (u.StartsWith("VAR_INPUT")) { section = 1; continue; }
                if (u.StartsWith("VAR_OUTPUT")) { section = 2; continue; }
                if (u.StartsWith("VAR_IN_OUT")) { section = 3; continue; }
                if (u.StartsWith("VAR_TEMP") || u.StartsWith("VAR_CONSTANT")
                    || u.StartsWith("VAR CONSTANT") || u.StartsWith("VAR_STAT")
                    || u == "VAR" || u.StartsWith("VAR ")) { section = 9; continue; }
                if (u.StartsWith("END_VAR")) { section = 0; continue; }
                if (section != 1 && section != 2 && section != 3) continue;

                var m = MemberStart.Match(line);
                if (!m.Success) continue;

                string name = m.Groups[1].Value;
                string attrs = m.Groups[2].Value;
                string typeSig = StripLineComment(m.Groups[3].Value);

                // Multi-line Struct type: consume to END_STRUCT, dropping each
                // line's trailing comment so a comment edit never looks like a
                // type change.
                if (Regex.IsMatch(typeSig, @"\bSTRUCT\b", RegexOptions.IgnoreCase)
                    && !Regex.IsMatch(typeSig, @"\bEND_STRUCT\b", RegexOptions.IgnoreCase))
                {
                    while (++i < lines.Length)
                    {
                        typeSig += " " + StripLineComment(lines[i].Trim());
                        if (Regex.IsMatch(lines[i], @"\bEND_STRUCT\b",
                            RegexOptions.IgnoreCase)) break;
                    }
                }

                // The type ends at the statement terminator ';'. Anything after
                // it (the comment) is not part of the signature.
                int sc = typeSig.IndexOf(';');
                if (sc >= 0) typeSig = typeSig.Substring(0, sc);
                typeSig = typeSig.Trim();

                members.Add(new Member
                {
                    Name = name,
                    TypeSig = typeSig,
                    HmiVisible = SclHmiVisible(attrs)
                });
            }
            return members;
        }

        // Drop a trailing // line comment from a declaration fragment.
        private static string StripLineComment(string s)
        {
            int idx = s.IndexOf("//", StringComparison.Ordinal);
            return idx >= 0 ? s.Substring(0, idx) : s;
        }

        // Interface params default to externally visible; only an explicit
        // ExternalVisible := 'False' (and Accessible false) hides them.
        private static bool SclHmiVisible(string attrs)
        {
            if (string.IsNullOrEmpty(attrs)) return true;
            bool visFalse = Regex.IsMatch(attrs,
                @"ExternalVisible\s*:=\s*'False'", RegexOptions.IgnoreCase);
            bool accFalse = Regex.IsMatch(attrs,
                @"ExternalAccessible\s*:=\s*'False'", RegexOptions.IgnoreCase);
            return !(visFalse && accFalse);
        }

        // ------------------------------------------------------------------
        // Cosmetic normalization: strip the things that are not a real change
        // so "interface identical + normalized-equal" means cosmetic-only.
        // ------------------------------------------------------------------
        private static string NormalizeForCosmetic(string text)
        {
            text = text.Replace("\r\n", "\n").Replace("\r", "\n");
            text = Regex.Replace(text, @"<Created>.*?</Created>", "",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            // XML comment / description elements: a wording change there is not a
            // real change to the object's shape or behaviour.
            text = Regex.Replace(text,
                @"<(Comment|MultiLanguageText|MultilingualText|MultilingualTextItem)\b[^>]*>.*?</\1>",
                "", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            // SCL block comments and line comments.
            text = Regex.Replace(text, @"\(\*.*?\*\)", " ", RegexOptions.Singleline);

            var kept = new List<string>();
            foreach (string raw in text.Split('\n'))
            {
                string line = raw;
                int idx = line.IndexOf("//", StringComparison.Ordinal);
                if (idx >= 0) line = line.Substring(0, idx);
                line = line.Trim();
                if (line.Length == 0) continue;
                if (IsVersionHistoryLine(raw)) continue;   // auto-header hook churn
                kept.Add(line);
            }
            return string.Join("\n", kept);
        }

        // Mirrors MainWindow.IsVersionHistoryLine: a "//  vX.Y ..." header line
        // written by the master repo's post-commit hook. Duplicated here to keep
        // the engine standalone/testable; the two must agree.
        private static bool IsVersionHistoryLine(string line)
        {
            string t = line.Trim();
            if (!t.StartsWith("//")) return false;
            t = t.Substring(2).TrimStart();
            if (t.Length < 4) return false;
            if (t[0] != 'v' && t[0] != 'V') return false;
            int i = 1, digits = 0;
            while (i < t.Length && char.IsDigit(t[i])) { i++; digits++; }
            if (digits == 0) return false;
            if (i >= t.Length || t[i] != '.') return false;
            i++;
            return i < t.Length && char.IsDigit(t[i]);
        }
    }
}
