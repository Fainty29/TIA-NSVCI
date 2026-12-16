using System;
using System.Web.Script.Serialization;

namespace TiaNsvci
{
    // Minimal JSON reader for MCP requests. Returns Dictionary<string, object>,
    // object[], string, bool, int, long, decimal or null.
    public static class JsonRead
    {
        public static object Parse(string text)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            try
            {
                return serializer.DeserializeObject(text);
            }
            catch (ArgumentException ex)
            {
                throw new FormatException("Invalid JSON: " + ex.Message, ex);
            }
            catch (InvalidOperationException ex)
            {
                throw new FormatException("Invalid JSON: " + ex.Message, ex);
            }
        }
    }
}
