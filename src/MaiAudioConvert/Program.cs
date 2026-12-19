using System.Globalization;
using NAudio.Wave;
using VGAudio;
using VGAudio.Cli;
using Xv2CoreLib.ACB;

namespace MaiAudioConvert;

/// <summary>
/// Converts an MP3/WAV/OGG to a maimai DX song audio pair (.acb + .awb) using the same
/// approach as MaiChartManager: decode to PCM, encode HCA (VGAudio), wrap in the small
/// nopreview.acb template via Xv2CoreLib's ACB writer.
/// </summary>
internal static class Program
{
    private const ulong HcaKey = 9170825592834449000UL;

    private static int Main(string[] args)
    {
        if (args.Length >= 3 && args[0] == "--decode")
        {
            return DecodeAcb(args[1], args[2]);
        }
        if (args.Length < 3)
        {
            Console.Error.WriteLine("usage: MaiAudioConvert <input.mp3|wav|ogg> <output.acb> <template.acb> [paddingSeconds]");
            return 2;
        }
        var input = args[0];
        var output = args[1];
        var template = args[2];
        var padding = args.Length > 3 && float.TryParse(args[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var p) ? p : 0f;

        try
        {
            if (!File.Exists(input)) throw new FileNotFoundException("input audio not found", input);
            if (!File.Exists(template)) throw new FileNotFoundException("ACB template not found", template);

            byte[] wavBytes;
            try
            {
                wavBytes = DecodeToWav(input, padding);
                Console.WriteLine($"[MaiAudioConvert] decoded {Path.GetFileName(input)} -> wav {wavBytes.Length} bytes");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("[MaiAudioConvert] decode failed: " + ex);
                return 1;
            }

            byte[] trackBytes;
            {
                using var wav = new MemoryStream(wavBytes);
                var options = new Options { KeyCode = HcaKey, Loop = false };
                ConvertStatics.SetLoop(false, 0, 0);
                trackBytes = ConvertStream.ConvertFile(options, wav, FileType.Wave, FileType.Hca);
            }
            Console.WriteLine($"[MaiAudioConvert] encoded HCA {trackBytes.Length} bytes");

            var acb = ACB_File.Load(File.ReadAllBytes(template), null);
            var wrapper = new ACB_Wrapper(acb);
            Console.WriteLine($"[MaiAudioConvert] template cues={wrapper.Cues.Count}");
            if (wrapper.Cues.Count == 0) throw new InvalidOperationException("template has no cues");
            wrapper.Cues[0].AddTrackToCue(trackBytes, true, false, EncodeType.HCA);
            var outDir = Path.GetDirectoryName(Path.GetFullPath(output));
            if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);
            wrapper.AcbFile.Save(output);
            var awb = Path.ChangeExtension(output, ".awb");
            Console.WriteLine($"[MaiAudioConvert] wrote {output} ({new FileInfo(output).Length}) + {awb} ({new FileInfo(awb).Length})");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("[MaiAudioConvert] ERROR: " + ex);
            return 1;
        }
    }

    private static int DecodeAcb(string acbPath, string wavPath)
    {
        try
        {
            var acb = ACB_File.Load(acbPath);
            var wave = acb.GetWaveformsFromCue(acb.Cues[0])[0];
            var entry = acb.GetAfs2Entry(wave.AwbId);
            using var stream = new MemoryStream(entry.bytes);
            var fileType = wave.EncodeType switch
            {
                EncodeType.HCA => FileType.Hca,
                EncodeType.ADX => FileType.Adx,
                EncodeType.ATRAC9 => FileType.Atrac9,
                EncodeType.DSP => FileType.Dsp,
                EncodeType.BCWAV => FileType.Bcwav,
                _ => FileType.Hca,
            };
            var wav = ConvertStream.ConvertFile(new Options(), stream, fileType, FileType.Wave);
            File.WriteAllBytes(wavPath, wav);
            var seconds = wav.Length / (44100.0 * 2 * 2);
            Console.WriteLine($"[MaiAudioConvert] decoded {acbPath} -> {wavPath} ({wav.Length} bytes ≈ {seconds:0.00}s)");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("[MaiAudioConvert] decode ERROR: " + ex);
            return 1;
        }
    }

    private static byte[] DecodeToWav(string path, float padding)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".wav")
        {
            using var reader = new WaveFileReader(path);
            return ToWavBytes(reader, padding);
        }

        Exception firstError = null;
        // Media Foundation (Windows) handles mp3/ogg/m4a etc. and is what MCM uses in its
        // "MP3 compatibility" mode. Fall back to NAudio's managed MP3 reader.
        try
        {
            using var reader = new MediaFoundationReader(path);
            return ToWavBytes(reader, padding);
        }
        catch (Exception ex)
        {
            firstError = ex;
            Console.Error.WriteLine("[MaiAudioConvert] MediaFoundationReader failed, trying fallback: " + ex.Message);
        }

        if (ext == ".mp3")
        {
            using var reader = new Mp3FileReader(path);
            return ToWavBytes(reader, padding);
        }
        throw firstError ?? new InvalidDataException("unsupported audio format: " + ext);
    }

    private static byte[] ToWavBytes(WaveStream reader, float padding)
    {
        var sample = reader.ToSampleProvider();
        if (padding > 0)
        {
            var sp = new SilenceProvider(reader.WaveFormat);
            var silence = sp.ToSampleProvider().Take(TimeSpan.FromSeconds(padding));
            sample = silence.FollowedBy(sample);
        }
        else if (padding < 0)
        {
            sample = sample.Skip(TimeSpan.FromSeconds(-padding));
        }
        using var ms = new MemoryStream();
        WaveFileWriter.WriteWavFileToStream(ms, sample.ToWaveProvider16());
        return ms.ToArray();
    }
}
