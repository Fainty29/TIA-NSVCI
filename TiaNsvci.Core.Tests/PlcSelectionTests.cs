using System;
using System.Collections.Generic;
using Xunit;

namespace TiaNsvci.Core.Tests
{
    // The first PLC found in project.Devices used to be taken silently: in a
    // multi-PLC project the "wrong" PLC was exported/imported, PLCs in device
    // groups were not found at all (audit F-14). Selection is now explicit.
    public class PlcSelectionTests : IDisposable
    {
        static PlcSelectionTests()
        {
            TiaApiResolver.Register();
        }

        private readonly UiCultureScope _culture = new UiCultureScope("en");

        public void Dispose()
        {
            _culture.Dispose();
        }

        [Fact]
        public void no_plc_is_an_error()
        {
            string error;
            Assert.Equal(-1, TiaSession.SelectPlcIndex(new List<string>(), null, out error));
            Assert.Equal(Strings.Tia_NoPlcInProject, error);
        }

        [Fact]
        public void single_plc_is_used_without_a_name()
        {
            string error;
            Assert.Equal(0, TiaSession.SelectPlcIndex(new[] { "PLC_1" }, null, out error));
            Assert.Null(error);
        }

        [Fact]
        public void several_plcs_without_a_name_are_refused_and_listed()
        {
            string error;
            Assert.Equal(-1, TiaSession.SelectPlcIndex(new[] { "PLC_1", "PLC_2" }, "", out error));
            Assert.Contains("PLC_1, PLC_2", error);
        }

        [Fact]
        public void name_matches_case_insensitive_and_trimmed()
        {
            string error;
            Assert.Equal(1, TiaSession.SelectPlcIndex(new[] { "PLC_1", "Station Süd" }, " station süd ", out error));
            Assert.Null(error);
        }

        [Fact]
        public void unknown_name_is_an_error_even_with_one_plc()
        {
            string error;
            Assert.Equal(-1, TiaSession.SelectPlcIndex(new[] { "PLC_1" }, "PLC_9", out error));
            Assert.Contains("PLC_9", error);
            Assert.Contains("PLC_1", error);
        }
    }
}
