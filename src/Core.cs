using System;
using System.Collections.Generic;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Input;
using System.Xml.Serialization;

namespace RailInformator
{
    public class Track
    {
        public string Title = "";
        public string File = "";
        public double Start;
        public double End;
        public string Hotkey = "";

        [XmlIgnore] public string DisplayTitle { get { return Title; } }
        [XmlIgnore] public string DurationText { get { return Library.Time(Math.Max(0, End - Start)); } }
        [XmlIgnore] public string HotkeyText { get { return Hotkey; } }
    }

    public class Library
    {
        public double Volume = 0.9;
        public bool Topmost = false;
        public string KeyPlay = "Ctrl+Alt+Up";
        public string KeyPause = "Ctrl+Alt+Space";
        public string KeyNext = "Ctrl+Alt+Right";
        public string KeyPrev = "Ctrl+Alt+Left";
        public string KeyRepeat = "Ctrl+Alt+Down";
        public string KeyStop = "Ctrl+Alt+End";
        public string KeyPassive = "Ctrl+Alt+P";
        public string KeyAd = "Ctrl+Alt+A";
        public bool AdsEnabled = false;
        public bool AdsInfo = true;
        public List<Track> Tracks = new List<Track>();

        public static string BaseDir { get { return AppDomain.CurrentDomain.BaseDirectory; } }
        public static string AudioDir { get { return Path.Combine(BaseDir, "Audio"); } }
        string path;

        public static string Time(double s)
        {
            TimeSpan t = TimeSpan.FromSeconds(s);
            return string.Format("{0}:{1:00}", (int)t.TotalMinutes, t.Seconds);
        }

        public static Library Read(string file)
        {
            using (FileStream f = System.IO.File.OpenRead(file))
                return (Library)new XmlSerializer(typeof(Library)).Deserialize(f);
        }

        // Each informator has its own list; hotkeys and volume are shared through settings.xml.
        public static Library Load(string name)
        {
            string own = Path.Combine(BaseDir, name);
            Library lib = System.IO.File.Exists(own) ? Read(own) : new Library();
            lib.path = own;
            string shared = Path.Combine(BaseDir, "settings.xml");
            // first start after 1.0: take the settings from the old single list
            if (!System.IO.File.Exists(shared)) shared = Path.Combine(BaseDir, "library.xml");
            if (System.IO.File.Exists(shared)) lib.CopySettings(Read(shared));
            return lib;
        }

        void CopySettings(Library from)
        {
            Volume = from.Volume;
            Topmost = from.Topmost;
            KeyPlay = from.KeyPlay;
            KeyPause = from.KeyPause;
            KeyNext = from.KeyNext;
            KeyPrev = from.KeyPrev;
            KeyRepeat = from.KeyRepeat;
            KeyStop = from.KeyStop;
            KeyPassive = from.KeyPassive;
            KeyAd = from.KeyAd;
            AdsEnabled = from.AdsEnabled;
            AdsInfo = from.AdsInfo;
        }

        public void Save()
        {
            Write(path);
            Library shared = new Library();
            shared.CopySettings(this);
            shared.Write(Path.Combine(BaseDir, "settings.xml"));
        }

        void Write(string file)
        {
            string tmp = file + ".tmp";
            using (FileStream f = System.IO.File.Create(tmp))
                new XmlSerializer(typeof(Library)).Serialize(f, this);
            if (System.IO.File.Exists(file)) System.IO.File.Replace(tmp, file, file + ".bak");
            else System.IO.File.Move(tmp, file);
        }
    }

    // PCM WAV, converted to 16 bit in memory so that fragments are cut sample-accurately.
    public class Wave
    {
        public int Rate;
        public int Channels;
        public short[] Data;

        public double Duration { get { return (double)Data.Length / Channels / Rate; } }

        public static Wave Read(string path)
        {
            using (BinaryReader r = new BinaryReader(System.IO.File.OpenRead(path)))
            {
                if (Tag(r) != "RIFF") throw new InvalidDataException("Это не WAV-файл");
                r.ReadInt32();
                if (Tag(r) != "WAVE") throw new InvalidDataException("Это не WAV-файл");
                int format = 0, bits = 0;
                Wave w = new Wave();
                while (r.BaseStream.Position + 8 <= r.BaseStream.Length)
                {
                    string id = Tag(r);
                    int size = r.ReadInt32();
                    long next = r.BaseStream.Position + size + (size & 1);
                    if (id == "fmt ")
                    {
                        format = r.ReadUInt16();
                        w.Channels = r.ReadUInt16();
                        w.Rate = r.ReadInt32();
                        r.ReadInt32();
                        r.ReadUInt16();
                        bits = r.ReadUInt16();
                        if (format == 0xFFFE && size >= 40)
                        {
                            r.ReadBytes(8);
                            format = r.ReadUInt16();
                        }
                    }
                    else if (id == "data")
                    {
                        bool pcm = format == 1 && (bits == 8 || bits == 16 || bits == 24 || bits == 32);
                        bool flt = format == 3 && bits == 32;
                        if ((!pcm && !flt) || w.Channels < 1 || w.Channels > 2 || w.Rate <= 0)
                            throw new InvalidDataException("Поддерживается только PCM WAV, моно или стерео");
                        byte[] b = r.ReadBytes(size);
                        int step = bits / 8;
                        int n = b.Length / step;
                        n -= n % w.Channels;
                        w.Data = new short[n];
                        for (int i = 0; i < n; i++)
                        {
                            int p = i * step;
                            if (flt) w.Data[i] = (short)(Math.Max(-1f, Math.Min(1f, BitConverter.ToSingle(b, p))) * 32767);
                            else if (bits == 8) w.Data[i] = (short)((b[p] - 128) << 8);
                            else w.Data[i] = BitConverter.ToInt16(b, p + step - 2);
                        }
                        return w;
                    }
                    r.BaseStream.Position = next;
                }
                throw new InvalidDataException("В WAV-файле нет звуковых данных");
            }
        }

        static string Tag(BinaryReader r) { return Encoding.ASCII.GetString(r.ReadBytes(4)); }

        public MemoryStream Slice(double start, double end)
        {
            int frames = Data.Length / Channels;
            int a = (int)Math.Max(0, Math.Min(frames, start * Rate));
            int z = (int)Math.Max(a, Math.Min(frames, end * Rate));
            int count = (z - a) * Channels;
            short[] part = new short[count];
            Array.Copy(Data, a * Channels, part, 0, count);

            // short fade at both edges to avoid clicks
            int fade = Math.Min(Rate / 200, (z - a) / 2);
            for (int i = 0; i < fade; i++)
                for (int c = 0; c < Channels; c++)
                {
                    int head = i * Channels + c;
                    int tail = (z - a - 1 - i) * Channels + c;
                    part[head] = (short)(part[head] * i / fade);
                    part[tail] = (short)(part[tail] * i / fade);
                }

            byte[] bytes = new byte[count * 2];
            Buffer.BlockCopy(part, 0, bytes, 0, bytes.Length);
            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(Encoding.ASCII.GetBytes("RIFF"));
            w.Write(36 + bytes.Length);
            w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            w.Write(16);
            w.Write((short)1);
            w.Write((short)Channels);
            w.Write(Rate);
            w.Write(Rate * Channels * 2);
            w.Write((short)(Channels * 2));
            w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data"));
            w.Write(bytes.Length);
            w.Write(bytes);
            w.Flush();
            ms.Position = 0;
            return ms;
        }

        // Split by pauses: returns pairs {start, end} in seconds.
        public List<double[]> FindFragments(double minPause)
        {
            List<double[]> result = new List<double[]>();
            int hop = Math.Max(1, Rate / 50);
            int frames = Data.Length / Channels;
            double first = -1, last = 0;
            for (int pos = 0; pos < frames; pos += hop)
            {
                int n = Math.Min(hop, frames - pos);
                double sum = 0, sq = 0;
                for (int i = pos; i < pos + n; i++)
                {
                    double v = Data[i * Channels] / 32768.0;
                    sum += v;
                    sq += v * v;
                }
                double mean = sum / n;
                if (Math.Sqrt(Math.Max(0, sq / n - mean * mean)) < 0.012) continue;
                double t = (double)pos / Rate;
                double te = (double)(pos + n) / Rate;
                if (first >= 0 && t - last >= minPause)
                {
                    Add(result, first, last);
                    first = -1;
                }
                if (first < 0) first = t;
                last = te;
            }
            if (first >= 0) Add(result, first, last);
            return result;
        }

        void Add(List<double[]> list, double a, double z)
        {
            if (z - a > 0.2)
                list.Add(new double[] { Math.Round(Math.Max(0, a - 0.2), 2), Math.Round(Math.Min(Duration, z + 0.3), 2) });
        }
    }

    public class Player
    {
        [DllImport("winmm.dll")] static extern int waveOutSetVolume(IntPtr h, uint volume);

        readonly Dictionary<string, Wave> cache = new Dictionary<string, Wave>(StringComparer.OrdinalIgnoreCase);
        SoundPlayer player;

        public Wave Get(string file)
        {
            Wave w;
            if (!cache.TryGetValue(file, out w))
            {
                w = Wave.Read(Path.Combine(Library.AudioDir, file));
                cache[file] = w;
            }
            return w;
        }

        public void Forget(string file) { cache.Remove(file); }

        // offset: seconds from the start of the fragment, used to resume after a pause
        public void Play(Track t, double offset)
        {
            Stop();
            player = new SoundPlayer(Get(t.File).Slice(t.Start + offset, t.End));
            player.Load();
            player.Play();
        }

        public void Stop()
        {
            if (player == null) return;
            player.Stop();
            player.Dispose();
            player = null;
        }

        public static void SetVolume(double v)
        {
            uint u = (uint)(Math.Max(0, Math.Min(1, v)) * 0xFFFF);
            waveOutSetVolume(IntPtr.Zero, u | (u << 16));
        }
    }

    public static class Hotkeys
    {
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);

        public static bool Register(IntPtr window, int id, string text)
        {
            uint mods = 0x4000; // MOD_NOREPEAT
            Key key = Key.None;
            foreach (string part in text.Split('+'))
            {
                if (part == "Ctrl") mods |= 2;
                else if (part == "Alt") mods |= 1;
                else if (part == "Shift") mods |= 4;
                else if (part == "Win") mods |= 8;
                else if (!Enum.TryParse<Key>(part, out key)) return false;
            }
            if (key == Key.None) return false;
            return RegisterHotKey(window, id, mods, (uint)KeyInterop.VirtualKeyFromKey(key));
        }

        public static void Unregister(IntPtr window, int id) { UnregisterHotKey(window, id); }

        // Returns null while only modifier keys are held.
        public static string FromEvent(KeyEventArgs e)
        {
            Key k = e.Key == Key.System ? e.SystemKey : (e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key);
            if (k == Key.LeftCtrl || k == Key.RightCtrl || k == Key.LeftAlt || k == Key.RightAlt ||
                k == Key.LeftShift || k == Key.RightShift || k == Key.LWin || k == Key.RWin) return null;
            ModifierKeys m = Keyboard.Modifiers;
            string s = "";
            if ((m & ModifierKeys.Control) != 0) s += "Ctrl+";
            if ((m & ModifierKeys.Alt) != 0) s += "Alt+";
            if ((m & ModifierKeys.Shift) != 0) s += "Shift+";
            if ((m & ModifierKeys.Windows) != 0) s += "Win+";
            return s + k.ToString();
        }
    }
}
