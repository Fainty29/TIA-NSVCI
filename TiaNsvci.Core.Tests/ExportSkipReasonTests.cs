using Xunit;

namespace TiaNsvci
{
    public class ExportSkipReasonTests
    {
        [Fact]
        public void MissingLicense_extracts_product_name()
        {
            var reasons = new[]
            {
                "Main -> Error when calling method 'Export' of type '...OB'.\n\n" +
                "Necessary license 'STEP 7 Professional' is missing."
            };
            Assert.Equal("STEP 7 Professional", ExportSkipReason.MissingLicense(reasons));
        }

        [Fact]
        public void MissingLicense_found_even_when_mixed_with_other_reasons()
        {
            var reasons = new[]
            {
                "UDT_1 -> inconsistent, cannot be exported",
                "FC1 -> Necessary license 'WinCC Professional' is missing."
            };
            Assert.Equal("WinCC Professional", ExportSkipReason.MissingLicense(reasons));
        }

        [Fact]
        public void MissingLicense_null_when_no_license_reason()
        {
            var reasons = new[] { "UDT_1 -> inconsistent", "DB2 -> know-how protected" };
            Assert.Null(ExportSkipReason.MissingLicense(reasons));
        }

        [Fact]
        public void MissingLicense_null_for_empty_or_null()
        {
            Assert.Null(ExportSkipReason.MissingLicense(null));
            Assert.Null(ExportSkipReason.MissingLicense(new string[0]));
            Assert.Null(ExportSkipReason.MissingLicense(new string[] { null, "" }));
        }
    }
}
