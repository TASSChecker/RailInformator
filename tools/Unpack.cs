using System;
using System.IO;
using System.IO.Compression;

// Restores WAV files from *.packed (lossless).
// Packed form: gzip of the WAV whose samples are stored per channel as differences;
// the right channel is first replaced by right minus left. 16 bit: low bytes, then high bytes.
class Unpack
{
    static int Main(string[] args)
    {
        foreach (string source in Directory.GetFiles(args[0], "*.packed"))
        {
            string target = Path.Combine(args[1], Path.GetFileNameWithoutExtension(source) + ".wav");
            if (File.Exists(target)) continue;
            MemoryStream plain = new MemoryStream();
            using (GZipStream gzip = new GZipStream(File.OpenRead(source), CompressionMode.Decompress))
                gzip.CopyTo(plain);
            byte[] b = plain.ToArray();
            int p = 12, bits = 0;
            while (b[p] != 'd' || b[p + 1] != 'a' || b[p + 2] != 't' || b[p + 3] != 'a')
            {
                if (b[p] == 'f' && b[p + 1] == 'm' && b[p + 2] == 't') bits = BitConverter.ToUInt16(b, p + 22);
                int size = BitConverter.ToInt32(b, p + 4);
                p += 8 + size + (size & 1);
            }
            int start = p + 8;
            int length = BitConverter.ToInt32(b, p + 4);
            if (bits != 8 && bits != 16) return 1;
            int width = bits / 8;
            int frames = length / (2 * width);
            int mask = bits == 8 ? 0xFF : 0xFFFF;
            int[] left = new int[frames];
            byte[] pcm = new byte[length];
            for (int channel = 0; channel < 2; channel++)
            {
                int plane = start + channel * frames * width;
                int sum = 0;
                for (int i = 0; i < frames; i++)
                {
                    int v = b[plane + i];
                    if (width == 2) v |= b[plane + frames + i] << 8;
                    sum = (sum + v) & mask;
                    int sample = sum;
                    if (channel == 0) left[i] = sum;
                    else sample = (sum + left[i]) & mask;
                    int at = (i * 2 + channel) * width;
                    pcm[at] = (byte)(sample & 0xFF);
                    if (width == 2) pcm[at + 1] = (byte)(sample >> 8);
                }
            }
            Array.Copy(pcm, 0, b, start, length);
            File.WriteAllBytes(target, b);
        }
        return 0;
    }
}
