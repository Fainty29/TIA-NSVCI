using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace TiaNsvci.Core.Tests
{
    public class StringsConsistencyTests
    {
        private static Dictionary<string, string> Load(string file)
        {
            string path = Path.Combine(AppContext.BaseDirectory, file);
            return XDocument.Load(path).Root.Elements("data")
                .ToDictionary(
                    d => (string)d.Attribute("name"),
                    d => (string)d.Element("value") ?? "");
        }

        private static string Placeholders(string value)
        {
            return string.Join(",", Regex.Matches(value, @"(?<!\{)\{(\d+)")
                .Cast<Match>().Select(m => m.Groups[1].Value)
                .Distinct().OrderBy(s => s));
        }

        [Fact]
        public void StringsConsistency_same_keys()
        {
            var en = Load("Strings.resx");
            var de = Load("Strings.de.resx");
            Assert.Equal(en.Keys.OrderBy(k => k), de.Keys.OrderBy(k => k));
        }

        [Fact]
        public void StringsConsistency_same_placeholders()
        {
            var en = Load("Strings.resx");
            var de = Load("Strings.de.resx");
            foreach (var key in en.Keys.Where(de.ContainsKey))
            {
                Assert.True(Placeholders(en[key]) == Placeholders(de[key]),
                    "Placeholder mismatch in " + key);
            }
        }

        [Fact]
        public void StringsConsistency_no_empty_values()
        {
            foreach (var file in new[] { "Strings.resx", "Strings.de.resx" })
            {
                foreach (var kv in Load(file))
                {
                    Assert.False(string.IsNullOrWhiteSpace(kv.Value),
                        file + ": empty value for " + kv.Key);
                }
            }
        }
    }
}
