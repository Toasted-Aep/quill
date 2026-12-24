using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

// What the linked store needs from outside its own files (as tools/DataSafetyProof/Shim.cs).
namespace Quill.Services
{
    internal static class ThumbnailCache
    {
        public static void Forget(System.Guid pageId) { }
        public static void Forget(System.Collections.Generic.IEnumerable<System.Guid> pageIds) { }
    }
}

namespace Quill.Tools
{
    /// <summary>Made-up recordings: a pure tone, encoded by Windows with the profile the recorder uses (CreateM4a, Medium), so the files are
    /// built the way a real recording is, without a microphone. And the way back: what tone a stretch of an .m4a holds.</summary>
    internal static class Sound
    {
        public static async Task<string> Tone(string path, double hz, double seconds, uint? rate = null)
        {
            const int wavRate = 44100;
            var wav = path + ".wav";
            int n = (int)(wavRate * seconds);
            using (var f = new BinaryWriter(File.Create(wav)))
            {
                f.Write("RIFF"u8); f.Write(36 + n * 2); f.Write("WAVEfmt "u8); f.Write(16); f.Write((short)1); f.Write((short)1);
                f.Write(wavRate); f.Write(wavRate * 2); f.Write((short)2); f.Write((short)16); f.Write("data"u8); f.Write(n * 2);
                for (int i = 0; i < n; i++) f.Write((short)(12000 * Math.Sin(2 * Math.PI * hz * i / wavRate)));
            }
            var profile = MediaEncodingProfile.CreateM4a(AudioEncodingQuality.Medium);
            if (rate is { } r) profile.Audio.SampleRate = r;
            await Transcode(wav, path, profile);
            File.Delete(wav);
            return path;
        }

        private static async Task Transcode(string from, string to, MediaEncodingProfile profile)
        {
            File.WriteAllBytes(to, Array.Empty<byte>());
            var ready = await new MediaTranscoder().PrepareFileTranscodeAsync(await StorageFile.GetFileFromPathAsync(from), await StorageFile.GetFileFromPathAsync(to), profile);
            if (!ready.CanTranscode) throw new InvalidOperationException("cannot transcode: " + ready.FailureReason);
            await ready.TranscodeAsync();
        }

        /// <summary>The whole file as mono samples at 44100, decoded by Windows.</summary>
        public static async Task<short[]> Samples(string m4a)
        {
            var wav = m4a + ".back.wav";
            var profile = MediaEncodingProfile.CreateWav(AudioEncodingQuality.High);
            profile.Audio = AudioEncodingProperties.CreatePcm(44100, 1, 16);
            await Transcode(m4a, wav, profile);
            var b = File.ReadAllBytes(wav);
            File.Delete(wav);
            int at = 12;
            while (System.Text.Encoding.ASCII.GetString(b, at, 4) != "data") at += 8 + BitConverter.ToInt32(b, at + 4);
            int len = Math.Min(BitConverter.ToInt32(b, at + 4), b.Length - at - 8);
            var s = new short[len / 2];
            Buffer.BlockCopy(b, at + 8, s, 0, s.Length * 2);
            return s;
        }

        /// <summary>The pitch of half a second from <paramref name="second"/>, by counting how often the wave goes up through zero.</summary>
        public static double Pitch(short[] s, double second)
        {
            int from = (int)(second * 44100), n = 22050, ups = 0;
            for (int i = from + 1; i < from + n && i < s.Length; i++) if (s[i - 1] < 0 && s[i] >= 0) ups++;
            return ups * 2;
        }
    }
}
