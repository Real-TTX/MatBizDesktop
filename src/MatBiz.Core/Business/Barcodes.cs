using MatBiz.Core.Models;

namespace MatBiz.Core.Business;

/// <summary>How a code is written in bars.</summary>
public enum BarcodeKind
{
    Ean13 = 0,
    Code128 = 1,
}

/// <summary>A code as bars: the widths of its bars and gaps in turn, a bar first and last, each in modules (the narrowest bar is one).</summary>
/// <param name="Kind">How it is written.</param>
/// <param name="Text">What a scanner reads.</param>
/// <param name="Widths">Bar, gap, bar …</param>
public sealed record Barcode(BarcodeKind Kind, string Text, IReadOnlyList<int> Widths)
{
    /// <summary>The white room a scanner needs at each side, in modules.</summary>
    public const int QuietZone = 11;

    /// <summary>How wide it is, without the white room.</summary>
    public int Modules => Widths.Sum();
}

/// <summary>EAN-13 and Code 128 (set B) as pure functions: which bars stand for a text. Nothing is drawn here.</summary>
public static class Barcodes
{
    private const int StartB = 104;

    // the digits of the left half of an EAN-13 (gap, bar, gap, bar); the right half has the same widths and begins with a bar
    private static readonly int[][] Digits = [[3, 2, 1, 1], [2, 2, 2, 1], [2, 1, 2, 2], [1, 4, 1, 1], [1, 1, 3, 2], [1, 2, 3, 1], [1, 1, 1, 4], [1, 3, 1, 2], [1, 2, 1, 3], [3, 1, 1, 2]];

    // which digits of the left half are written mirrored: that is how the first digit is written
    private static readonly string[] Mirrored = ["------", "--m-mm", "--mm-m", "--mmm-", "-m--mm", "-mm--m", "-mmm--", "-m-m-m", "-m-mm-", "-mm-m-"];

    // the 103 signs of Code 128 and its three starts, six widths each; the stop has seven
    private const string Signs =
        "212222222122222221121223121322131222122213122312132212221213221312231212112232122132122231113222123122123221223211221132221231213212223112312131311222321122321221312212322112322211" +
        "212123212321232121111323131123131321112313132113132311211313231113231311112133112331132131113123113321133121313121211331231131213113213311213131311123311321331121312113312311332111" +
        "314111221411431111111224111422121124121421141122141221112214112412122114122411142112142211241211221114413111241112134111111242121142121241114212124112124211411212421112421211212141" +
        "214121412121111143111341131141114113114311411113411311113141114131311141411131211412211214211232";

    private static readonly int[] Stop = [2, 3, 3, 1, 1, 1, 2];

    /// <summary>Thirteen digits whose last one is the right check digit.</summary>
    public static bool IsEan13(string? text) => text is { Length: 13 } && text.All(char.IsAsciiDigit) && text[12] == CheckDigit(text[..12]);

    /// <summary>The bars of an EAN-13. Twelve digits get their check digit, with thirteen it has to be right.</summary>
    /// <exception cref="BusinessException">These are not twelve or thirteen digits, or the check digit is wrong.</exception>
    public static Barcode Ean13(string digits)
    {
        ArgumentNullException.ThrowIfNull(digits);
        if (digits.Length is not (12 or 13) || !digits.All(char.IsAsciiDigit))
        {
            throw new BusinessException(F("„{0}“ ist keine EAN mit 13 Ziffern.", "“{0}” is no EAN of 13 digits.", digits));
        }

        var text = digits[..12] + CheckDigit(digits[..12]);
        if (digits.Length == 13 && digits != text)
        {
            throw new BusinessException(F("Die Prüfziffer von „{0}“ stimmt nicht.", "The check digit of “{0}” is wrong.", digits));
        }

        List<int> widths = [1, 1, 1];
        for (var place = 1; place <= 6; place++)
        {
            var digit = Digits[text[place] - '0'];
            widths.AddRange(Mirrored[text[0] - '0'][place - 1] == 'm' ? digit.Reverse() : digit);
        }

        widths.AddRange([1, 1, 1, 1, 1]);
        for (var place = 7; place <= 12; place++)
        {
            widths.AddRange(Digits[text[place] - '0']);
        }

        widths.AddRange([1, 1, 1]);
        return new Barcode(BarcodeKind.Ean13, text, widths);
    }

    /// <summary>The bars of a text in Code 128, set B: letters, digits and the signs of ASCII.</summary>
    /// <exception cref="BusinessException">The text is empty or has a letter this code does not know (ä, €).</exception>
    public static Barcode Code128(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0 || text.Any(letter => letter is < ' ' or > '~'))
        {
            throw new BusinessException(F("Aus „{0}“ lässt sich kein Strichcode machen.", "“{0}” can’t be made into a barcode.", text));
        }

        List<int> widths = [.. Sign(StartB)];
        var sum = StartB;
        for (var place = 0; place < text.Length; place++)
        {
            var value = text[place] - ' ';
            widths.AddRange(Sign(value));
            sum += value * (place + 1);
        }

        widths.AddRange(Sign(sum % 103));
        widths.AddRange(Stop);
        return new Barcode(BarcodeKind.Code128, text, widths);
    }

    /// <summary>From the right the digits count three times and once in turn; the check digit fills up to the next ten.</summary>
    private static char CheckDigit(string twelve) => (char)('0' + ((10 - (twelve.Select((digit, place) => (digit - '0') * (place % 2 == 0 ? 1 : 3)).Sum() % 10)) % 10));

    private static IEnumerable<int> Sign(int value) => Signs.Substring(value * 6, 6).Select(width => width - '0');
}
