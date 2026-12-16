using System;
using System.Collections.Generic;
using Xunit;

namespace TiaNsvci.Core.Tests.Mcp
{
    public class JsonTests
    {
        [Fact]
        public void Write_compact_has_no_newlines()
        {
            string s = Json.Write(new Obj().Add("a", "x\ny").Add("b", new[] { 1, 2 }), false);
            Assert.Equal("{\"a\":\"x\\ny\",\"b\":[1,2]}", s);
        }

        [Fact]
        public void Write_indented_is_unchanged()
        {
            Assert.Equal("{\n  \"a\": 1\n}", Json.Write(new Obj().Add("a", 1)));
        }

        [Fact]
        public void Parse_roundtrips_nested()
        {
            var d = (Dictionary<string, object>)JsonRead.Parse("{\"x\":[1,\"\u00e4\",true,null],\"y\":{\"z\":2.5}}");
            var x = Assert.IsType<object[]>(d["x"]);
            Assert.Equal(4, x.Length);
            Assert.Equal("\u00e4", x[1]);
            Assert.Equal(2.5m, ((Dictionary<string, object>)d["y"])["z"]);
        }

        [Theory]
        [InlineData("{")]
        [InlineData("nope")]
        public void Parse_invalid_throws_FormatException(string text)
        {
            Assert.Throws<FormatException>(() => JsonRead.Parse(text));
        }

        [Fact]
        public void Write_parse_roundtrip_of_parsed_dictionary()
        {
            const string s = "{\"a\":[1,{\"b\":\"c\"}],\"d\":null}";
            Assert.Equal(s, Json.Write(JsonRead.Parse(s), false));
        }
    }
}
