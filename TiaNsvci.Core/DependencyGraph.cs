using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaNsvci
{
    // A directed reference graph over the objects in a SymbolIndex.
    //
    // Edge A -> B means "A references B" (A uses B in a declaration, an instance,
    // a call, or a member datatype). Two adjacencies are kept:
    //   forward[A] = the objects A uses.
    //   reverse[B] = the objects that use B.
    //
    // The question that matters for impact is the REVERSE direction: "if I change
    // B, who is affected?" = the transitive closure over reverse edges. Getting
    // this direction right is what separates a correct impact answer from a
    // merely pretty neighbourhood picture.
    //
    // Only names that resolve to a file-backed symbol in the index become nodes.
    // Primitives (Bool, Int, Struct, Array), library types with no exported
    // source (e.g. TimerOn_ms), and constants (MODULE_ID_*, MAX_*) do not resolve
    // and are silently dropped, so the graph stays free of non-nodes instead of
    // guessing.
    public class DependencyGraph
    {
        private readonly Dictionary<string, HashSet<string>> _forward =
            new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, HashSet<string>> _reverse =
            new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        private readonly SymbolIndex _index;

        public int EdgeCount { get; private set; }

        private DependencyGraph(SymbolIndex index)
        {
            _index = index;
        }

        public static DependencyGraph Build(SymbolIndex index)
        {
            var g = new DependencyGraph(index);

            foreach (SymbolInfo sym in index.Symbols)
            {
                string text;
                try
                {
                    text = SymbolIndex.ReadAllText(sym.FullPath);
                }
                catch
                {
                    continue;   // unreadable file: no edges, not a crash
                }

                foreach (string candidate in ExtractReferences(sym, text))
                {
                    SymbolInfo target = index.Resolve(candidate);
                    if (target == null) continue;                 // not a node
                    if (target.Name.Equals(sym.Name,
                        StringComparison.OrdinalIgnoreCase)) continue; // self
                    g.AddEdge(sym.Name, target.Name);
                }
            }

            return g;
        }

        private void AddEdge(string from, string to)
        {
            HashSet<string> fwd;
            if (!_forward.TryGetValue(from, out fwd))
            {
                fwd = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                _forward[from] = fwd;
            }
            if (!fwd.Add(to)) return;   // already known - count distinct edges only

            HashSet<string> rev;
            if (!_reverse.TryGetValue(to, out rev))
            {
                rev = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                _reverse[to] = rev;
            }
            rev.Add(from);

            EdgeCount++;
        }

        // ------------------------------------------------------------------
        // Queries
        // ------------------------------------------------------------------

        // Objects that DIRECTLY reference 'name' (one hop up the reverse graph).
        public IReadOnlyCollection<string> DirectDependents(string name)
        {
            HashSet<string> rev;
            return _reverse.TryGetValue(name, out rev)
                ? (IReadOnlyCollection<string>)rev
                : Array.Empty<string>();
        }

        // Objects 'name' DIRECTLY references (one hop down the forward graph).
        public IReadOnlyCollection<string> DirectDependencies(string name)
        {
            HashSet<string> fwd;
            return _forward.TryGetValue(name, out fwd)
                ? (IReadOnlyCollection<string>)fwd
                : Array.Empty<string>();
        }

        // Every object transitively affected by a change to 'name' (the reverse
        // reachable set, excluding 'name' itself). Cycle-safe.
        public HashSet<string> TransitiveDependents(string name)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var queue = new Queue<string>();
            queue.Enqueue(name);

            while (queue.Count > 0)
            {
                string current = queue.Dequeue();
                HashSet<string> rev;
                if (!_reverse.TryGetValue(current, out rev)) continue;

                foreach (string dependent in rev)
                {
                    if (seen.Add(dependent))
                    {
                        queue.Enqueue(dependent);
                    }
                }
            }

            seen.Remove(name);   // a self-cycle must not list the start node
            return seen;
        }

        // Order the given object names so every object comes AFTER the objects
        // it references (its dependencies first). Only edges WITHIN 'names' are
        // considered, so the result is a valid import order for that subset:
        // for UDTs, a UDT that uses another UDT is emitted after it, which is
        // what TIA's XML type import needs - importing a UDT whose referenced
        // type is not yet in the project fails.
        //
        // Kahn's algorithm over the forward graph. Every name passed in comes
        // back exactly once: nodes are emitted in ascending name order among
        // those whose dependencies are already placed, for a deterministic
        // result. A UDT cannot contain another by value, so the subset is
        // normally a DAG; should a cycle occur anyway (e.g. via pointer/array
        // constructs), the nodes still stuck in it are appended in name order
        // rather than dropped.
        public List<string> TopologicalOrder(IEnumerable<string> names)
        {
            var subset = new HashSet<string>(names,
                StringComparer.OrdinalIgnoreCase);

            // dependencyCount[X] = X's not-yet-emitted dependencies inside the
            // subset. dependents[Y]  = subset members that depend on Y.
            var dependencyCount = new Dictionary<string, int>(
                StringComparer.OrdinalIgnoreCase);
            var dependents = new Dictionary<string, List<string>>(
                StringComparer.OrdinalIgnoreCase);

            foreach (string n in subset)
            {
                int count = 0;
                HashSet<string> fwd;
                if (_forward.TryGetValue(n, out fwd))
                {
                    foreach (string dep in fwd)
                    {
                        if (!subset.Contains(dep)) continue;   // edge leaves subset
                        count++;
                        List<string> list;
                        if (!dependents.TryGetValue(dep, out list))
                        {
                            list = new List<string>();
                            dependents[dep] = list;
                        }
                        list.Add(n);
                    }
                }
                dependencyCount[n] = count;
            }

            // Ready = nodes with no unplaced dependency, kept in name order.
            var ready = subset.Where(n => dependencyCount[n] == 0).ToList();
            ready.Sort(StringComparer.OrdinalIgnoreCase);

            var result = new List<string>(subset.Count);
            while (ready.Count > 0)
            {
                string n = ready[0];
                ready.RemoveAt(0);
                result.Add(n);

                List<string> deps;
                if (!dependents.TryGetValue(n, out deps)) continue;
                foreach (string dep in deps)
                {
                    if (--dependencyCount[dep] != 0) continue;
                    int idx = ready.BinarySearch(dep,
                        StringComparer.OrdinalIgnoreCase);
                    if (idx < 0) idx = ~idx;   // keep the ready list sorted
                    ready.Insert(idx, dep);
                }
            }

            // Whatever is left sits in a cycle - append it deterministically so
            // the caller still gets every name back.
            if (result.Count < subset.Count)
            {
                var placed = new HashSet<string>(result,
                    StringComparer.OrdinalIgnoreCase);
                foreach (string n in subset
                    .Where(x => !placed.Contains(x))
                    .OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    result.Add(n);
                }
            }

            return result;
        }

        // Indexed symbols ranked by how many objects directly reference them -
        // the blast-radius leaders. A change to a top-ranked object ripples the
        // widest, so these are where impact analysis earns its keep.
        public List<KeyValuePair<string, int>> MostReferenced(int topN)
        {
            return _index.Symbols
                .Select(s => new KeyValuePair<string, int>(
                    s.Name, DirectDependents(s.Name).Count))
                .Where(kv => kv.Value > 0)
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Take(topN)
                .ToList();
        }

        // ------------------------------------------------------------------
        // Reference extraction
        // ------------------------------------------------------------------

        // All candidate referenced names in a symbol's file. Resolution against
        // the index (done by the caller) decides which are real nodes.
        private static IEnumerable<string> ExtractReferences(
            SymbolInfo sym, string text)
        {
            string ext = Path.GetExtension(sym.RelativePath ?? "");
            return ext.Equals(".xml", StringComparison.OrdinalIgnoreCase)
                ? ExtractFromXml(text)
                : ExtractFromScl(text);
        }

        // SCL / .s7dcl: every user symbol appears double-quoted. String literals
        // use single quotes, so double-quoted tokens are exclusively symbol
        // references. Comments are stripped first so a name mentioned in a
        // comment does not create a phantom edge.
        private static IEnumerable<string> ExtractFromScl(string text)
        {
            text = StripSclComments(text);
            foreach (Match m in Regex.Matches(text, "\"([^\"\r\n]+)\""))
            {
                yield return m.Groups[1].Value.Trim();
            }
        }

        private static string StripSclComments(string text)
        {
            // Block comments (* ... *) may span lines.
            text = Regex.Replace(text, @"\(\*.*?\*\)", " ",
                RegexOptions.Singleline);

            // Line comments // ... to end of line.
            var sb = new System.Text.StringBuilder(text.Length);
            foreach (string line in text.Split('\n'))
            {
                int idx = line.IndexOf("//", StringComparison.Ordinal);
                sb.Append(idx >= 0 ? line.Substring(0, idx) : line);
                sb.Append('\n');
            }
            return sb.ToString();
        }

        // UDT / global-DB XML: custom type references live inside Datatype
        // attributes and <DataTypeName> elements, escaped as &quot;Name&quot;
        // (primitives appear bare, so they are not captured). One attribute can
        // carry two references, e.g. Array[0..&quot;CONST&quot;] of
        // &quot;UDT_X&quot; - both are yielded, the constant simply won't resolve.
        private static IEnumerable<string> ExtractFromXml(string text)
        {
            foreach (Match attr in Regex.Matches(text, "Datatype\\s*=\\s*\"([^\"]*)\""))
            {
                foreach (string r in QuotedInside(attr.Groups[1].Value))
                    yield return r;
            }
            foreach (Match el in Regex.Matches(
                text, "<DataTypeName>([^<]*)</DataTypeName>"))
            {
                foreach (string r in QuotedInside(el.Groups[1].Value))
                    yield return r;
            }
        }

        private static IEnumerable<string> QuotedInside(string value)
        {
            foreach (Match q in Regex.Matches(value, "&quot;([^&]+)&quot;"))
            {
                yield return q.Groups[1].Value.Trim();
            }
        }
    }
}
