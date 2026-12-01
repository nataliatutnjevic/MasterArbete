using System.Globalization;
using System.Text;
using Xunit;

namespace MasterArbete.Tests;

public class SwelHeaderTests
{
    private static SwelHeader Parse(string text) => SwelHeader.Parse(Encoding.Latin1.GetBytes(text));

    // The calibrated header seen in "RecVox phon 2.wav".
    private const string Calibrated = "file=wave\nmsb=last\nnchans=1\nsftot=16000\nrange=-65534,65534\nview=-31.55,31.55,Pa\n";

    [Fact]
    public void A_calibrated_header_gives_range_view_and_the_unit_Pa()
    {
        var header = Parse(Calibrated);
        Assert.Equal((-65534.0, 65534.0), header.Range);
        Assert.Equal((-31.55, 31.55), header.View);
        Assert.Equal("Pa", header.ViewUnit);
    }

    [Fact]
    public void The_standard_keys_are_read()
    {
        var header = Parse(Calibrated);
        Assert.Equal("wave", header.FileType);
        Assert.False(header.IsBigEndian);
        Assert.Equal(1, header.Channels);
        Assert.Equal(16000, header.TotalSampleRate);
        Assert.True(Parse("msb=first\n").IsBigEndian);
    }

    [Theory]
    [InlineData("sv-SE")]
    [InlineData("de-DE")]
    [InlineData("en-US")]
    public void Decimal_points_are_read_the_same_whatever_the_language_of_Windows(string culture)
    {
        // Swedish Windows writes 31,55, but the header always uses a point.
        var saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(culture);
            Assert.Equal((-31.55, 31.55), Parse(Calibrated).View);
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    [Fact]
    public void Windows_line_endings_spaces_and_padding_do_not_matter()
    {
        // CR LF, spaces around '=', a closing "=" line and zero bytes after the text.
        byte[] bytes = [.. Encoding.Latin1.GetBytes("range = -65534,65534\r\nview= -31.55,31.55,Pa \r\n=\r\n"), .. new byte[200]];
        var header = SwelHeader.Parse(bytes);
        Assert.Equal((-65534.0, 65534.0), header.Range);
        Assert.Equal((-31.55, 31.55), header.View);
        Assert.Equal("Pa", header.ViewUnit);
        Assert.Equal(2, header.Fields.Count);
    }

    [Fact]
    public void Keys_ignore_case_and_a_repeated_key_takes_the_last_value()
    {
        var header = Parse("VIEW=-1,1,Pa\nview=-2,2,Pa\n");
        Assert.Equal((-2.0, 2.0), header.View);
        Assert.Equal("-2,2,Pa", header.Get("View"));
    }

    [Fact]
    public void A_value_may_itself_contain_an_equals_sign()
    {
        Assert.Equal("swell -o out.wav gain=3", Parse("proc0=swell -o out.wav gain=3\n").Get("proc0"));
    }

    [Fact]
    public void Swedish_letters_come_through()
    {
        Assert.Equal("Röst, mätning å", Parse("channel0=Röst, mätning å\n").GetChannelTitle(0));
    }

    [Fact]
    public void A_channel_of_its_own_overrides_the_general_range_and_view()
    {
        var header = Parse("range=-32768,32768\nview=-10,10,Pa\nrange1=-1000,1000\nview1=-2,2,Pa\n");
        Assert.Equal((-32768.0, 32768.0), header.GetRange(0));
        Assert.Equal((-10.0, 10.0), header.GetView(0));
        Assert.Equal((-1000.0, 1000.0), header.GetRange(1));
        Assert.Equal((-2.0, 2.0), header.GetView(1));
    }

    [Fact]
    public void A_channel_view_without_a_unit_does_not_borrow_the_general_unit()
    {
        // view1 is in some other unit than Pa, so channel 1 must not count as calibrated.
        var header = Parse("view=-10,10,Pa\nview1=-1,1\n");
        Assert.Equal("Pa", header.GetViewUnit(0));
        Assert.Null(header.GetViewUnit(1));
    }

    [Fact]
    public void A_view_without_a_unit_is_read_but_has_no_unit()
    {
        var header = Parse("view=-10,10\n");
        Assert.Equal((-10.0, 10.0), header.View);
        Assert.Null(header.ViewUnit);
    }

    [Theory]
    [InlineData("")]                        // missing
    [InlineData("range=\n")]                // empty
    [InlineData("range=65534\n")]           // one number
    [InlineData("range=abc,65534\n")]       // not a number
    [InlineData("range=-1,1,2,3\n")]        // too many parts
    [InlineData("range=-1,1,5\n")]          // a third part that is a number, not a unit
    public void A_missing_or_broken_range_gives_no_value_instead_of_an_error(string text)
    {
        Assert.Null(Parse(text).Range);
    }
}
