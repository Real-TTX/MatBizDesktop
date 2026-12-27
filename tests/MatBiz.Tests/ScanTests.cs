using System.Text;
using MatBiz.Core.Business;

namespace MatBiz.Tests;

/// <summary>What is a scan and what is typing, with a clock in the hand of the test.</summary>
public sealed class ScanTests
{
    private const string Code = "4006381333931";

    private readonly ScanDetector _detector = new(TimeSpan.FromMilliseconds(30), 6);
    private readonly List<string> _scans = [];
    private readonly StringBuilder _field = new();
    private TimeSpan _now = TimeSpan.FromMinutes(5);

    public ScanTests()
    {
        _detector.Scanned += _scans.Add;
        _detector.Typed += text => _field.Append(text);
    }

    [Fact]
    public void A_fast_burst_ending_with_enter_is_a_scan_and_typing_is_not()
    {
        Assert.Equal(ScanKey.Scan, Keys(Code + "\r", 5));
        Assert.Equal([Code], _scans);
        Assert.Equal("", _field.ToString()); // not a letter of it gets into a field

        // the same letters from a person
        Wait(2000);
        Assert.Equal(ScanKey.Passes, Keys(Code + "\r", 120));
        Assert.Single(_scans);
        Assert.Equal(Code, _field.ToString());
    }

    [Fact]
    public void Two_scans_right_after_each_other_are_two()
    {
        Keys(Code + "\r", 5);
        Keys("A-00087\r", 5);
        Assert.Equal([Code, "A-00087"], _scans);
        Assert.Equal("", _field.ToString());
    }

    [Theory]
    [InlineData("12345\r", 5)] // too short
    [InlineData("4006381333931\r", 30)] // the bound itself is too slow
    [InlineData("4006381333931\r", 29.9, true)]
    [InlineData("123456\r", 5, true)]
    public void Only_long_and_fast_is_a_scan(string keys, double gap, bool isScan = false)
    {
        Assert.Equal(isScan ? ScanKey.Scan : ScanKey.Passes, Keys(keys, gap));
        Assert.Equal(isScan ? "" : keys.TrimEnd('\r'), _field.ToString()); // what is no scan stands in the field, in its order
    }

    [Fact]
    public void A_fast_roll_in_the_middle_of_typing_is_none_and_a_late_Enter_is_an_Enter()
    {
        Keys("Meier", 90);
        Keys("456789\r", 10); // no silence before it
        Assert.Empty(_scans);
        Assert.Equal("Meier456789", _field.ToString());

        Wait(1000);
        Keys(Code, 5);
        Wait(200);
        Assert.Equal(ScanKey.Passes, Keys("\r", 0));
        Assert.Empty(_scans);
        Assert.Equal("Meier456789" + Code, _field.ToString());
    }

    [Fact]
    public void A_scan_that_stutters_is_no_scan_and_its_rest_is_no_other_code()
    {
        Keys("40063", 5);
        Wait(60);
        Keys("81333931\r", 5);
        Assert.Empty(_scans);
        Assert.Equal(Code, _field.ToString());
    }

    [Fact]
    public void A_clock_that_goes_back_makes_no_scan()
    {
        Keys("4006381", 5);
        _now -= TimeSpan.FromSeconds(10);
        Keys("333931\r", 5);
        Assert.Empty(_scans);
        Assert.Equal(Code, _field.ToString());
    }

    [Fact]
    public void A_flood_of_keys_is_none_and_nothing_of_it_is_lost()
    {
        var flood = new string('x', ScanDetector.Longest + 40);
        Keys(flood + "\r", 2);
        Assert.Empty(_scans);
        Assert.Equal(flood, _field.ToString());
    }

    /// <summary>The first key comes at once; a held key counts as typed only when it is given back, one that passes at once.</summary>
    private ScanKey Keys(string keys, double gap)
    {
        var last = ScanKey.Passes;
        foreach (var key in keys)
        {
            last = _detector.Feed(key, _now);
            if (last == ScanKey.Passes && key != ScanDetector.Enter)
            {
                _field.Append(key);
            }

            _now += TimeSpan.FromMilliseconds(gap);
        }

        if (gap >= 30)
        {
            _detector.Release(); // what the window does when no key follows
        }

        return last;
    }

    private void Wait(int milliseconds)
    {
        _now += TimeSpan.FromMilliseconds(milliseconds);
        _detector.Release();
    }
}
