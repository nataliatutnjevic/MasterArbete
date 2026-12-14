using System.Text;
using Xunit;

namespace MasterArbete.Tests;

public class SoundswellFileTests
{
    // The header of "test_efterkl_natta.wav", a native Soundswell file with a .wav name.
    private const string RecordedHeader =
        "msb=last\r\nfile=samp\r\nnchans=1\r\nsftot=48000\r\n" +
        "proc0=SwellMPC Record: Analogue 1 + 2 (Focusrite USB A, 16 bits\r\n" +
        "view0=-63.1,63.1,Pa\r\ncalibrate_truelevel=77.36\r\n=\r\n";

    // Writes a native Soundswell file: the header text zero-padded to headSize,
    // then the 16-bit samples in the given byte order. Returns its path.
    private static string WriteSmp(string header, short[] samples, bool bigEndian = false, int headSize = 1024)
    {
        var bytes = new byte[headSize + samples.Length * 2];
        Encoding.Latin1.GetBytes(header).CopyTo(bytes, 0);
        for (int i = 0; i < samples.Length; i++)
        {
            byte[] sample = BitConverter.GetBytes(samples[i]);
            if (bigEndian) Array.Reverse(sample);
            sample.CopyTo(bytes, headSize + 2 * i);
        }

        string path = Path.Combine(Path.GetTempPath(), $"MasterArbete-test-{Guid.NewGuid():N}.wav");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static void WithFile(string path, Action<string> test)
    {
        try { test(path); }
        finally { File.Delete(path); }
    }

    [Fact]
    public void A_native_Soundswell_file_named_wav_is_read()
    {
        WithFile(WriteSmp(RecordedHeader, new short[48000]), path =>
        {
            var info = WavFileReader.ReadHeader(path);
            Assert.True(info.IsSoundswellFile);
            Assert.False(info.IsBigEndian);
            Assert.Equal(48000, info.SampleRate);
            Assert.Equal(1, info.Channels);
            Assert.Equal(16, info.BitsPerSample);
            Assert.Equal(1.0, info.DurationSeconds, 1e-9);
            Assert.Equal("samp", info.Swel!.FileType);
            Assert.Empty(info.CheckSwel());
        });
    }

    [Fact]
    public void The_header_and_samples_are_shown_as_swel_and_data_chunks()
    {
        WithFile(WriteSmp(RecordedHeader, new short[100]), path =>
        {
            var info = WavFileReader.ReadHeader(path);
            Assert.Equal(new[] { ("swel", 0L, 1024u), ("data", 1024L, 200u) },
                info.Chunks.Select(c => (c.Id, c.Offset, c.Size)));
        });
    }

    [Theory]
    [InlineData(false, "msb=last")]
    [InlineData(true, "msb=first")]
    public void Samples_start_right_after_the_header_in_the_byte_order_msb_gives(bool bigEndian, string msb)
    {
        short[] raw = [0, 1, -1, 2287, -32768, 32767];
        WithFile(WriteSmp($"{msb}\r\nfile=samp\r\nnchans=1\r\nsftot=16000\r\n=\r\n", raw, bigEndian), path =>
        {
            var info = WavFileReader.ReadHeader(path);
            Assert.Equal(bigEndian, info.IsBigEndian);
            Assert.Equal(raw.Select(r => r / 32768f), WavFileReader.ReadSamples(path, info));
        });
    }

    [Fact]
    public void A_header_of_another_size_is_given_by_head()
    {
        short[] raw = [100, 200, 300];
        WithFile(WriteSmp("head=2048\r\nfile=samp\r\nnchans=1\r\nsftot=16000\r\n=\r\n", raw, headSize: 2048), path =>
        {
            var info = WavFileReader.ReadHeader(path);
            Assert.Equal(2048, info.Chunks.Single(c => c.Id == "data").Offset);
            Assert.Equal(raw.Select(r => r / 32768f), WavFileReader.ReadSamples(path, info));
        });
    }

    [Fact]
    public void Sftot_is_shared_between_the_channels()
    {
        // Interleaved: channel 0 then channel 1 for every frame.
        short[] raw = [1, -1, 2, -2, 3, -3];
        WithFile(WriteSmp("file=samp\r\nnchans=2\r\nsftot=96000\r\n=\r\n", raw), path =>
        {
            var info = WavFileReader.ReadHeader(path);
            Assert.Equal(48000, info.SampleRate);
            Assert.Equal(2, info.Channels);
            Assert.Equal(new[] { -1f, -2f, -3f }.Select(r => r / 32768f), WavFileReader.ReadSamples(path, info, channel: 1));
        });
    }

    [Theory]
    [InlineData("msb=last\r\nnchans=1\r\nsftot=16000\r\n=\r\n")]              // not file=samp
    [InlineData("This is just some text that is not a sound file at all.")]
    public void A_file_that_is_neither_WAV_nor_Soundswell_is_refused(string header)
    {
        WithFile(WriteSmp(header, new short[10]), path =>
            Assert.Throws<InvalidDataException>(() => WavFileReader.ReadHeader(path)));
    }

    [Theory]
    [InlineData("file=samp\r\nnchans=1\r\n=\r\n")]                 // no sftot
    [InlineData("file=samp\r\nnchans=2\r\nsftot=16001\r\n=\r\n")]  // sftot not shared evenly
    [InlineData("head=1000\r\nfile=samp\r\nsftot=16000\r\n=\r\n")] // not a multiple of 1024
    [InlineData("head=8192\r\nfile=samp\r\nsftot=16000\r\n=\r\n")] // longer than the file
    public void A_Soundswell_header_that_does_not_describe_the_samples_is_refused(string header)
    {
        WithFile(WriteSmp(header, new short[10]), path =>
            Assert.Throws<InvalidDataException>(() => WavFileReader.ReadHeader(path)));
    }

    [Fact]
    public void Other_sample_types_than_int16_are_refused_rather_than_misread()
    {
        WithFile(WriteSmp("file=samp\r\nnchans=1\r\nsftot=16000\r\ndata=float32\r\n=\r\n", new short[10]), path =>
            Assert.Throws<NotSupportedException>(() => WavFileReader.ReadHeader(path)));
    }

    [Fact]
    public void A_calibrated_Soundswell_file_reads_the_right_level()
    {
        // view0=-63.1,63.1,Pa and no range: Swell's default range ±32768 applies.
        // A 1 kHz tone of 1 Pa RMS is then 1·√2·32768/63.1 raw units at its peak.
        double amplitude = Math.Sqrt(2) * 32768 / 63.1;
        var raw = new short[5 * 48000];
        for (int i = 0; i < raw.Length; i++)
            raw[i] = (short)Math.Round(amplitude * Math.Sin(2 * Math.PI * 1000 * i / 48000));

        WithFile(WriteSmp(RecordedHeader, raw), path =>
        {
            var info = WavFileReader.ReadHeader(path);
            float[] pascal = PressureCalibration.FromHeader(info)!.ToPascal(WavFileReader.ReadSamples(path, info), info);
            Assert.Equal(93.979, BackgroundNoise.Measure(pascal, info.SampleRate, 0, pascal.Length).LAeq, 0.02);
        });
    }

    [Fact]
    public void A_Soundswell_file_can_be_copied_to_a_normal_WAV_file_for_playback()
    {
        short[] raw = [5, -5, 1000, -1000];
        WithFile(WriteSmp("msb=first\r\nfile=samp\r\nnchans=1\r\nsftot=16000\r\n=\r\n", raw, bigEndian: true), path =>
        {
            var info = WavFileReader.ReadHeader(path);
            string copy = Path.Combine(Path.GetTempPath(), $"MasterArbete-test-{Guid.NewGuid():N}.wav");
            WithFile(copy, _ =>
            {
                WavFileReader.WriteLittleEndianCopy(path, info, copy);
                var copied = WavFileReader.ReadHeader(copy);
                Assert.False(copied.IsSoundswellFile);
                Assert.Equal(16000, copied.SampleRate);
                Assert.Equal(raw.Select(r => r / 32768f), WavFileReader.ReadSamples(copy, copied));
            });
        });
    }
}
