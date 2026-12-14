using System.Text;
using Xunit;

namespace MasterArbete.Tests;

public class PressureCalibrationTests
{
    // The calibration in "RecVox phon 2.wav": raw ±65534 is shown as ±31.55 Pa.
    private const string Calibrated = "range=-65534,65534\nview=-31.55,31.55,Pa\n";
    private const double PascalPerRawUnit = 31.55 / 65534;

    // 1 Pa RMS is 93.98 dB SPL, what a 94 dB calibrator gives.
    private const double OnePascalDb = 93.979;

    private static WavInfo Info(string? swel, short bits = 16, short format = 1, short channels = 1) => new()
    {
        AudioFormat = format,
        BitsPerSample = bits,
        Channels = channels,
        SampleRate = 16000,
        Swel = swel == null ? null : SwelHeader.Parse(Encoding.Latin1.GetBytes(swel)),
    };

    // A raw sample value as WavFileReader.ReadSamples returns it: divided by full scale.
    private static float Read(double raw, WavInfo info) => (float)(raw / info.FullScale);

    private static double ToPascal(double raw, WavInfo info, int channel = 0) =>
        PressureCalibration.FromHeader(info, channel)!.ToPascal([Read(raw, info)], info)[0];

    [Fact]
    public void Raw_sample_15681_is_7_5493_Pa_as_Swell_shows_it()
    {
        // Checked by hand in Swell on a real recording.
        Assert.Equal(7.5493, ToPascal(15681, Info(Calibrated)), 0.0001);
    }

    [Fact]
    public void The_calibration_is_a_straight_line_through_range_and_view()
    {
        var calibration = PressureCalibration.FromHeader(Info(Calibrated))!;
        Assert.Equal(PascalPerRawUnit, calibration.PascalPerRawUnit, 1e-12);
        Assert.Equal(0, calibration.OffsetPascal, 1e-12);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(65534, 31.55)]
    [InlineData(-65534, -31.55)]
    [InlineData(32767, 15.775)]
    public void Range_maps_onto_view_from_end_to_end(double raw, double pascal)
    {
        // 24-bit, so ±65534 fits in a sample.
        Assert.Equal(pascal, ToPascal(raw, Info(Calibrated, bits: 24)), 1e-5);
    }

    [Theory]
    [InlineData(0, -10)]
    [InlineData(250, 0)]
    [InlineData(500, 10)]
    [InlineData(1000, 30)]
    public void An_asymmetric_range_and_view_get_the_right_offset(double raw, double pascal)
    {
        Assert.Equal(pascal, ToPascal(raw, Info("range=0,1000\nview=-10,30,Pa\n")), 1e-5);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-2937)]
    [InlineData(15681)]
    [InlineData(32767)]
    public void The_same_raw_value_gives_the_same_pressure_in_16_and_24_bit_files(int raw)
    {
        // The reader divides by 32768 or 8388608; the calibration must undo exactly that.
        Assert.Equal(ToPascal(raw, Info(Calibrated, bits: 16)), ToPascal(raw, Info(Calibrated, bits: 24)), 1e-6);
    }

    [Fact]
    public void Float_files_use_the_sample_value_itself_as_the_raw_value()
    {
        var info = Info("range=-1,1\nview=-20,20,Pa\n", bits: 32, format: 3);
        Assert.Equal(10, ToPascal(0.5, info), 1e-5);
    }

    [Fact]
    public void Each_channel_uses_its_own_calibration_when_it_has_one()
    {
        var info = Info("range=-1000,1000\nview=-10,10,Pa\nview1=-2,2,Pa\n", channels: 2);
        Assert.Equal(5, ToPascal(500, info, channel: 0), 1e-5);
        Assert.Equal(1, ToPascal(500, info, channel: 1), 1e-5);
    }

    [Fact]
    public void The_unit_may_be_written_in_any_case()
    {
        Assert.NotNull(PressureCalibration.FromHeader(Info("range=-1,1\nview=-1,1,pa\n")));
    }

    [Theory]
    [InlineData(null)]                                      // no swel header at all
    [InlineData("range=-65534,65534\nview=-31.55,31.55\n")] // view without a unit
    [InlineData("range=-65534,65534\nview=-1,1,V\n")]       // view in volts, not pascals
    [InlineData("range=-65534,65534\n")]                    // no view
    [InlineData("range=100,100\nview=-1,1,Pa\n")]           // range of zero width
    [InlineData("range=100,-100\nview=-1,1,Pa\n")]          // range upside down
    public void A_file_that_is_not_calibrated_in_Pa_gives_no_calibration(string? swel)
    {
        // The app then shows no dB SPL rather than a wrong one.
        Assert.Null(PressureCalibration.FromHeader(Info(swel)));
    }

    [Fact]
    public void A_16_bit_file_without_a_range_uses_Swells_default_range()
    {
        // The Swell manual's default is range=-32768,32768.
        var info = Info("view0=-63.1,63.1,Pa\n");
        Assert.Equal(63.1, ToPascal(32768, info), 1e-4);
        Assert.Equal(-31.55, ToPascal(-16384, info), 1e-4);
    }

    [Theory]
    [InlineData((short)24, (short)1)]
    [InlineData((short)32, (short)3)]
    public void A_file_that_is_not_16_bit_needs_its_range_to_be_calibrated(short bits, short format)
    {
        // The default range only describes 16-bit samples.
        Assert.Null(PressureCalibration.FromHeader(Info("view=-31.55,31.55,Pa\n", bits, format)));
    }

    // Writes a mono WAV file, RIFF or RIFX, with a swel chunk, and returns its path.
    private static string WriteWav(int[] raw, short bits, bool bigEndian, string? swel, bool swelAfterData = false)
    {
        const int sampleRate = 16000;
        int bytesPerSample = bits / 8;

        var data = new List<byte>();
        foreach (int v in raw)
        {
            var little = new byte[bytesPerSample];
            for (int b = 0; b < bytesPerSample; b++) little[b] = (byte)(v >> (8 * b));
            if (bigEndian) Array.Reverse(little);
            data.AddRange(little);
        }

        // Soundswell pads its header text with zero bytes.
        byte[]? swelBytes = swel == null ? null : [.. Encoding.Latin1.GetBytes(swel), .. new byte[64]];

        var file = new List<byte>();
        void Id(string id) => file.AddRange(Encoding.ASCII.GetBytes(id));
        void Number(long value, int size)
        {
            var little = new byte[size];
            for (int b = 0; b < size; b++) little[b] = (byte)(value >> (8 * b));
            if (bigEndian) Array.Reverse(little);
            file.AddRange(little);
        }
        void Chunk(string id, byte[] content)
        {
            Id(id);
            Number(content.Length, 4);
            file.AddRange(content);
            if (content.Length % 2 == 1) file.Add(0);
        }

        Id(bigEndian ? "RIFX" : "RIFF");
        Number(0, 4);   // file size, filled in below
        Id("WAVE");

        Id("fmt ");
        Number(16, 4);
        Number(1, 2);                                   // PCM
        Number(1, 2);                                   // mono
        Number(sampleRate, 4);
        Number(sampleRate * bytesPerSample, 4);
        Number(bytesPerSample, 2);
        Number(bits, 2);

        if (swelBytes != null && !swelAfterData) Chunk("swel", swelBytes);
        Chunk("data", [.. data]);
        if (swelBytes != null && swelAfterData) Chunk("swel", swelBytes);

        byte[] bytes = [.. file];
        var size = new byte[4];
        for (int b = 0; b < 4; b++) size[b] = (byte)((bytes.Length - 8) >> (8 * b));
        if (bigEndian) Array.Reverse(size);
        size.CopyTo(bytes, 4);

        string path = Path.Combine(Path.GetTempPath(), $"MasterArbete-test-{Guid.NewGuid():N}.wav");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    // A 1 kHz tone as raw sample values, with the given RMS pressure under the Calibrated header.
    private static int[] CalibratorTone(double rmsPascal, double seconds = 5)
    {
        double amplitude = rmsPascal * Math.Sqrt(2) / PascalPerRawUnit;
        var raw = new int[(int)(seconds * 16000)];
        for (int i = 0; i < raw.Length; i++)
            raw[i] = (int)Math.Round(amplitude * Math.Sin(2 * Math.PI * 1000 * i / 16000));
        return raw;
    }

    // Reads, calibrates and measures a file the way the app does.
    private static NoiseLevels MeasureFile(string path)
    {
        var info = WavFileReader.ReadHeader(path);
        float[] samples = WavFileReader.ReadSamples(path, info);
        var calibration = PressureCalibration.FromHeader(info)
            ?? throw new InvalidOperationException("The file should be calibrated.");
        float[] pascal = calibration.ToPascal(samples, info);
        return BackgroundNoise.Measure(pascal, info.SampleRate, 0, pascal.Length);
    }

    [Theory]
    [InlineData((short)16, false, false)]
    [InlineData((short)16, false, true)]    // swel after the data, as some files have it
    [InlineData((short)16, true, false)]    // big-endian RIFX
    [InlineData((short)24, false, false)]
    public void A_calibrated_file_with_a_94_dB_calibrator_tone_reads_94_dB(short bits, bool bigEndian, bool swelAfterData)
    {
        // The whole chain on a real file on disk: WAV → swel header → pascals → dB.
        string swel = Calibrated + (bigEndian ? "msb=first\n" : "msb=last\n") + "nchans=1\nsftot=16000\n";
        string path = WriteWav(CalibratorTone(1), bits, bigEndian, swel, swelAfterData);
        try
        {
            Assert.Empty(WavFileReader.ReadHeader(path).CheckSwel());
            var levels = MeasureFile(path);
            Assert.Equal(OnePascalDb, levels.LAeq, 0.02);
            Assert.Equal(OnePascalDb, levels.LCeq, 0.02);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_114_dB_calibrator_tone_reads_114_dB()
    {
        string path = WriteWav(CalibratorTone(10), 16, false, Calibrated);
        try
        {
            Assert.Equal(OnePascalDb + 20, MeasureFile(path).LAeq, 0.02);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_file_without_a_swel_header_reads_as_not_calibrated()
    {
        string path = WriteWav(CalibratorTone(1, seconds: 0.1), 16, false, swel: null);
        try
        {
            var info = WavFileReader.ReadHeader(path);
            Assert.Null(info.Swel);
            Assert.Null(PressureCalibration.FromHeader(info));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
