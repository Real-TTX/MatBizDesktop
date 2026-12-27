using MatBiz.Core.Business;
using MatBiz.Core.Models;

namespace MatBiz.Tests;

/// <summary>The bars of the labels, against patterns that stand in the standards, written down here and not worked out with the code that draws them.</summary>
public sealed class BarcodeTests
{
    [Fact]
    public void Ean13_and_code128_match_known_patterns_and_a_wrong_check_digit_is_refused()
    {
        // 4 006381 333931: the 4 stands in the parity LGLLGG of the left half
        Assert.Equal(string.Concat(
            "101", "0001101", "0100111", "0101111", "0111101", "0001001", "0110011",
            "01010", "1000010", "1000010", "1000010", "1110100", "1000010", "1100110", "101"), BitsOf(Barcodes.Ean13("4006381333931")));

        // PJJ123C in Code 128 B: start B, the letters, the check sign 55 (104 + 48·1 + 42·2 + 42·3 + 17·4 + 18·5 + 19·6 + 35·7 = 879), stop
        Assert.Equal(string.Concat(
            "11010010000", "11101110110", "10110111000", "10110111000", "10011100110", "11001110010", "11001011100", "10001000110", "11101000110", "1100011101011"), BitsOf(Barcodes.Code128("PJJ123C")));

        Assert.True(Barcodes.IsEan13("4006381333931"));
        Assert.False(Barcodes.IsEan13("4006381333932"));
        Assert.Contains("4006381333932", Assert.Throws<BusinessException>(() => Barcodes.Ean13("4006381333932")).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Größe 5")]
    [InlineData("A\t5")]
    public void What_code128_cannot_write_is_refused(string text) => Assert.Throws<BusinessException>(() => Barcodes.Code128(text));

    [Fact]
    public void Every_sign_of_code_B_has_a_pattern_of_its_own()
    {
        var signs = Enumerable.Range(' ', 95).Select(sign => BitsOf(Barcodes.Code128(((char)sign).ToString()))[11..22]).ToList();
        Assert.Equal(95, signs.Distinct().Count());
        Assert.All(signs, bits => Assert.True(bits[0] == '1' && bits[^1] == '0'));
    }

    [Fact]
    public void An_item_gets_its_EAN_else_its_number()
    {
        var turntable = SampleCompany.Items().Single(item => item.Id == SampleCompany.IdOf(SampleCompany.Turntable));
        Assert.Equal((BarcodeKind.Ean13, "4006381333931"), KindOf(LabelContent.Of(turntable)));
        Assert.Equal((BarcodeKind.Code128, "A-00044"), KindOf(LabelContent.Of(turntable with { Gtin = null })));
        Assert.Equal((BarcodeKind.Ean13, "0012345678905"), KindOf(LabelContent.Of(turntable with { Gtin = "012345678905" }))); // an American code is an EAN with a zero before it
        Assert.Null(LabelContent.Of(turntable with { Gtin = null, Number = "Größe-5" }).Code);

        static (BarcodeKind, string) KindOf(LabelContent content) => (content.Code!.Kind, content.Code.Text);
    }

    private static string BitsOf(Barcode code) => string.Concat(code.Widths.Select((width, place) => new string(place % 2 == 0 ? '1' : '0', width)));
}
