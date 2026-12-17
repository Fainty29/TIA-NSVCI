using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace TiaNsvci
{
    // Core engine for GENERATING WinCC (classic) screen XML from a template,
    // ready to be imported via Openness (HmiScreenHandler).
    //
    // This is pure System.Xml.Linq - no Openness dependency - so it is unit-
    // testable on its own and runs without TIA.
    //
    // Why this is simple for these screens (verified on the real exports):
    //   * objects reference tags/faceplates/lists BY NAME (<Name>…</Name> in a
    //     LinkList), so retargeting an object to another station is plain text
    //     substitution;
    //   * every TargetID is the symbolic "@OpenLink" - there are NO internal
    //     numeric cross-references between objects, so the per-object hex "ID"
    //     is just an identity tag. Cloning only needs fresh, unique IDs; there
    //     is nothing to re-link.
    //
    // Two patterns, both reduced to: substitute + (clone in-doc | separate docs)
    //   1) RepeatFragment  : one screen, a fragment (e.g. a FaceplateInstance)
    //                        repeated N times with per-instance substitutions.
    //   2) GenerateScreens : N whole screens from one template screen.
    public class HmiScreenGenerator
    {
        public List<string> Log { get; } = new List<string>();

        // A find→replace rule applied to element text and attribute values.
        // 'Find' can be a literal ("DB_Hmi_Ofc") or a token ("{{BASE}}").
        public struct Rule
        {
            public string Find;
            public string Replace;
            public Rule(string find, string replace) { Find = find; Replace = replace; }
        }

        public static XDocument Load(string path)
        {
            return XDocument.Load(path, LoadOptions.PreserveWhitespace);
        }

        // ---- substitution ----------------------------------------------

        // Apply the rules to every text node and attribute value under 'scope'.
        // Rules are applied in order, so later rules see earlier results.
        public static void Substitute(XElement scope, IEnumerable<Rule> rules)
        {
            var list = rules as IList<Rule> ?? new List<Rule>(rules);

            foreach (XText text in scope.DescendantNodes().OfType<XText>())
            {
                text.Value = Apply(text.Value, list);
            }
            foreach (XElement el in scope.DescendantsAndSelf())
            {
                foreach (XAttribute attr in el.Attributes())
                {
                    string replaced = Apply(attr.Value, list);
                    if (!ReferenceEquals(replaced, attr.Value)
                        && replaced != attr.Value)
                    {
                        attr.Value = replaced;
                    }
                }
            }
        }

        private static string Apply(string value, IList<Rule> rules)
        {
            if (string.IsNullOrEmpty(value)) return value;
            foreach (Rule r in rules)
            {
                if (!string.IsNullOrEmpty(r.Find) && value.IndexOf(r.Find,
                        StringComparison.Ordinal) >= 0)
                {
                    value = value.Replace(r.Find, r.Replace);
                }
            }
            return value;
        }

        // ---- ID handling -----------------------------------------------

        // Highest numeric value among all ID="…" (hex) attributes under 'root'.
        // Returns -1 if none found.
        public static long MaxId(XElement root)
        {
            long max = -1;
            foreach (XElement el in root.DescendantsAndSelf())
            {
                XAttribute id = el.Attribute("ID");
                long v;
                if (id != null && TryParseHex(id.Value, out v) && v > max)
                {
                    max = v;
                }
            }
            return max;
        }

        // Give every element under 'scope' that carries an ID attribute a fresh
        // unique ID, starting at 'next' (which is advanced). Format matches the
        // export: uppercase hex, no leading zeros.
        public static void ReassignIds(XElement scope, ref long next)
        {
            foreach (XElement el in scope.DescendantsAndSelf())
            {
                XAttribute id = el.Attribute("ID");
                if (id != null)
                {
                    id.Value = ToHexId(next);
                    next++;
                }
            }
        }

        public static string ToHexId(long value)
        {
            return value.ToString("X", CultureInfo.InvariantCulture);
        }

        // Set the text of <AttributeList>/<attrLocalName> on a screen item
        // (e.g. "Left", "Top", "Width", "ObjectName"). No-op if absent -
        // positions/geometry can't be done via text substitution because the
        // text node is just the value (e.g. "0"), not "<Left>0</Left>".
        public static void SetValue(XElement item, string attrLocalName, string value)
        {
            XElement al = item.Elements()
                .FirstOrDefault(e => e.Name.LocalName == "AttributeList");
            XElement el = al?.Elements()
                .FirstOrDefault(e => e.Name.LocalName == attrLocalName);
            if (el != null) el.Value = value;
        }

        private static bool TryParseHex(string s, out long value)
        {
            return long.TryParse(s, NumberStyles.HexNumber,
                CultureInfo.InvariantCulture, out value);
        }

        // ---- pattern 1: repeat a fragment inside one screen ------------

        // Clone 'fragment' once per instance (each instance = a rule set),
        // substitute, give fresh unique IDs, and append the clones where the
        // fragment sat. The original fragment is removed (instance 0 is just the
        // first clone), so no IDs collide. Returns the number of clones added.
        public int RepeatFragment(XDocument doc, XElement fragment,
            IList<IList<Rule>> instances)
        {
            if (fragment == null || instances == null || instances.Count == 0)
                return 0;

            XElement parent = fragment.Parent;
            long next = MaxId(doc.Root) + 1;

            XElement anchor = fragment;
            int added = 0;
            foreach (IList<Rule> rules in instances)
            {
                XElement clone = new XElement(fragment); // deep copy
                Substitute(clone, rules);
                ReassignIds(clone, ref next);
                anchor.AddAfterSelf(clone);
                anchor = clone;
                added++;
            }
            fragment.Remove();   // drop the template original
            Log.Add(string.Format(Strings.Gen_RepeatFragment, added, ToHexId(MaxId(doc.Root))));
            return added;
        }

        // ---- pattern 2: N whole screens from one template --------------

        // For each instance (a rule set), produce a full screen document:
        // deep-copy the template, substitute, and set the screen Name/Number.
        // Each document is independent, so IDs need no reassignment.
        public IList<XDocument> GenerateScreens(XDocument template,
            IList<ScreenInstance> instances)
        {
            var result = new List<XDocument>();
            foreach (ScreenInstance inst in instances)
            {
                XDocument copy = new XDocument(template);
                XElement screen = copy.Root
                    .Elements().FirstOrDefault(e => e.Name.LocalName == "Hmi.Screen.Screen");
                if (screen == null)
                {
                    Log.Add(Strings.Gen_NoScreenInTemplate);
                    continue;
                }
                Substitute(screen, inst.Rules);
                SetScreenAttribute(screen, "Name", inst.Name);
                if (inst.Number.HasValue)
                {
                    SetScreenAttribute(screen, "Number",
                        inst.Number.Value.ToString(CultureInfo.InvariantCulture));
                }
                result.Add(copy);
                Log.Add(string.Format(Strings.Gen_ScreenCreated, inst.Name)
                    + (inst.Number.HasValue ? " " + string.Format(Strings.Gen_ScreenNumberSuffix, inst.Number) : ""));
            }
            return result;
        }

        public class ScreenInstance
        {
            public string Name;
            public int? Number;
            public IList<Rule> Rules = new List<Rule>();
        }

        private static void SetScreenAttribute(XElement screen, string name,
            string value)
        {
            XElement attrList = screen.Elements()
                .FirstOrDefault(e => e.Name.LocalName == "AttributeList");
            if (attrList == null) return;
            XElement el = attrList.Elements()
                .FirstOrDefault(e => e.Name.LocalName == name);
            if (el != null) el.Value = value;
        }

        // ---- helpers to locate a fragment ------------------------------

        // Find a ScreenItem (rectangle, faceplate instance, I/O field, …) by its
        // <ObjectName>. Returns the first match or null.
        public static XElement FindByObjectName(XElement root, string objectName)
        {
            foreach (XElement el in root.Descendants())
            {
                XElement on = el.Elements()
                    .FirstOrDefault(e => e.Name.LocalName == "AttributeList")
                    ?.Elements().FirstOrDefault(e => e.Name.LocalName == "ObjectName");
                if (on != null && on.Value == objectName) return el;
            }
            return null;
        }
    }
}
