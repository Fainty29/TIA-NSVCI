using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace TiaNsvci
{
    // Minimal JSON writer for the CLI output and the MCP server (no extra package on net48).
    // Supports: null, string, bool, numbers, IDictionary<string, object>,
    // IEnumerable. Insertion order of dictionaries is kept (use Obj).
    public static class Json
    {
        public static string Write(object value)
        {
            return Write(value, true);
        }

        // indented=false: one line, no spaces after ':' and ',' (MCP stdio).
        public static string Write(object value, bool indented)
        {
            var sb = new StringBuilder();
            WriteValue(sb, value, 0, indented);
            return sb.ToString();
        }

        private static void WriteValue(StringBuilder sb, object v, int indent, bool indented)
        {
            if (v == null) { sb.Append("null"); return; }
            if (v is string s) { WriteString(sb, s); return; }
            if (v is bool b) { sb.Append(b ? "true" : "false"); return; }
            if (v is int || v is long || v is short || v is byte)
            {
                sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture));
                return;
            }
            if (v is double || v is float || v is decimal)
            {
                sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture));
                return;
            }
            if (v is Enum) { WriteString(sb, v.ToString()); return; }
            if (v is IEnumerable<KeyValuePair<string, object>> dict)
            {
                sb.Append("{");
                bool first = true;
                foreach (var kv in dict)
                {
                    if (!first) sb.Append(',');
                    if (indented) { sb.Append('\n'); sb.Append(' ', (indent + 1) * 2); }
                    first = false;
                    WriteString(sb, kv.Key);
                    sb.Append(indented ? ": " : ":");
                    WriteValue(sb, kv.Value, indent + 1, indented);
                }
                if (!first && indented) { sb.Append('\n'); sb.Append(' ', indent * 2); }
                sb.Append("}");
                return;
            }
            if (v is IEnumerable list)
            {
                sb.Append("[");
                bool first = true;
                foreach (object item in list)
                {
                    if (!first) sb.Append(',');
                    if (indented) { sb.Append('\n'); sb.Append(' ', (indent + 1) * 2); }
                    first = false;
                    WriteValue(sb, item, indent + 1, indented);
                }
                if (!first && indented) { sb.Append('\n'); sb.Append(' ', indent * 2); }
                sb.Append("]");
                return;
            }
            WriteString(sb, v.ToString());
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }

    // Ordered JSON object.
    public class Obj : List<KeyValuePair<string, object>>
    {
        public Obj Add(string key, object value)
        {
            base.Add(new KeyValuePair<string, object>(key, value));
            return this;
        }
    }
}
