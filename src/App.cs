using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;

[assembly: AssemblyTitle("RailInformator")]
[assembly: AssemblyProduct("RailInformator")]

namespace RailInformator
{
    public static class Program
    {
        [STAThread]
        public static void Main()
        {
            bool created;
            bool restart = false;
            using (Mutex mutex = new Mutex(true, "RailInformator.SingleInstance", out created))
            {
                if (!created)
                {
                    MessageBox.Show("RailInformator уже запущен.", "RailInformator");
                    return;
                }
                try
                {
                    Application app = new Application();
                    app.Resources = (ResourceDictionary)Ui.Load("Theme.xaml");
                    app.DispatcherUnhandledException += delegate(object s, DispatcherUnhandledExceptionEventArgs e)
                    {
                        MessageBox.Show(e.Exception.Message, "RailInformator");
                        e.Handled = true;
                    };
                    // keeps the application alive while the intro windows open and close
                    app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    Intro.ShowSplash();
                    restart = Updater.Run();
                    if (restart) app.Shutdown();
                    else
                    while (true)
                    {
                        Informator informator = Intro.ChooseInformator();
                        if (informator == null) break;
                        MainWindow main = new MainWindow(informator);
                        main.Window.ShowDialog();
                        if (!main.BackRequested) break;
                    }
                    if (!restart) app.Shutdown();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.ToString(), "RailInformator: ошибка запуска");
                }
            }
            // started after the single-instance lock is released
            if (restart) Process.Start(Assembly.GetExecutingAssembly().Location);
        }
    }

    public static class Ui
    {
        public static object Load(string resource)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
                return XamlReader.Load(s);
        }

        public static T Find<T>(Window w, string name) where T : class
        {
            return w.FindName(name) as T;
        }

        public static void OnClick(Window w, string name, Action action)
        {
            Find<Button>(w, name).Click += delegate { action(); };
        }
    }

    public class MainWindow
    {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int index, int value);

        public readonly Window Window;
        readonly Library lib;
        readonly Player player = new Player();
        readonly ListBox list;
        readonly DispatcherTimer timer = new DispatcherTimer();
        readonly Stopwatch watch = new Stopwatch();
        readonly Dictionary<int, Action> actions = new Dictionary<int, Action>();
        readonly DispatcherTimer adTimer = new DispatcherTimer();
        bool adPlaying;
        bool resumeAfterAd;
        IntPtr handle;
        public bool BackRequested;
        Track current;
        double playingLength;
        bool passive;
        bool paused;
        double offset;

        public MainWindow(Informator informator)
        {
            lib = Library.Load(informator.LibraryFile);
            Directory.CreateDirectory(Library.AudioDir);
            Window = (Window)Ui.Load("Main.xaml");
            list = Ui.Find<ListBox>(Window, "Tracks");

            Ui.Find<TextBlock>(Window, "Header").Text = "RailInformator  v" + Updater.Current.ToString(3) + "  ·  " + informator.Title;
            CheckBox ads = Ui.Find<CheckBox>(Window, "ChkAds");
            ads.IsChecked = lib.AdsEnabled;
            ads.Click += delegate
            {
                lib.AdsEnabled = ads.IsChecked == true;
                if (!lib.AdsEnabled && adPlaying) { player.Stop(); EndAd(); }
                Save();
                RegisterAll();
            };
            Ui.OnClick(Window, "BtnAds", delegate
            {
                Stop();
                Ads.Edit(Window, lib, player);
                Save();
            });
            adTimer.Tick += delegate { EndAd(); };
            Ui.OnClick(Window, "BtnBack", delegate { BackRequested = true; Window.Close(); });
            Ui.OnClick(Window, "BtnPlay", delegate { PlayOrResume(); });
            Ui.OnClick(Window, "BtnPause", TogglePause);
            Ui.OnClick(Window, "BtnStop", Stop);
            Ui.OnClick(Window, "BtnNext", delegate { Step(1); });
            Ui.OnClick(Window, "BtnPrev", delegate { Step(-1); });
            Ui.OnClick(Window, "BtnAdd", AddFile);
            Ui.OnClick(Window, "BtnEdit", Edit);
            Ui.OnClick(Window, "BtnCopy", Duplicate);
            Ui.OnClick(Window, "BtnMerge", Merge);
            Ui.OnClick(Window, "BtnUp", delegate { Move(-1); });
            Ui.OnClick(Window, "BtnDown", delegate { Move(1); });
            Ui.OnClick(Window, "BtnDelete", Delete);
            Ui.OnClick(Window, "BtnKeys", EditKeys);
            Ui.OnClick(Window, "BtnMin", delegate { Window.WindowState = WindowState.Minimized; });
            Ui.OnClick(Window, "BtnClose", delegate { Window.Close(); });

            list.MouseDoubleClick += delegate { Play(list.SelectedItem as Track); };
            list.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Enter) Play(list.SelectedItem as Track);
            };

            Slider volume = Ui.Find<Slider>(Window, "Volume");
            volume.Value = lib.Volume;
            volume.ValueChanged += delegate { lib.Volume = volume.Value; Player.SetVolume(lib.Volume); };
            Player.SetVolume(lib.Volume);

            CheckBox top = Ui.Find<CheckBox>(Window, "ChkTop");
            top.IsChecked = lib.Topmost;
            Window.Topmost = lib.Topmost;
            top.Click += delegate { lib.Topmost = top.IsChecked == true; Window.Topmost = lib.Topmost || passive; };

            CheckBox pas = Ui.Find<CheckBox>(Window, "ChkPassive");
            pas.Click += delegate { SetPassive(pas.IsChecked == true); };

            timer.Interval = TimeSpan.FromMilliseconds(100);
            timer.Tick += delegate { Tick(); };

            Window.SourceInitialized += delegate
            {
                handle = new WindowInteropHelper(Window).Handle;
                HwndSource source = HwndSource.FromHwnd(handle);
                source.AddHook(WndProc);
                ApplyGlass(source);
                RegisterAll();
            };
            Window.Closing += delegate
            {
                UnregisterAll();
                CancelAd();
                player.Stop();
                Save();
            };
            Refresh(lib.Tracks.Count > 0 ? lib.Tracks[0] : null);
        }

        // Real acrylic blur on Windows 11 22H2+, a gradient background elsewhere.
        void ApplyGlass(HwndSource source)
        {
            if (Environment.OSVersion.Version.Build < 22621) return;
            int dark = 1, acrylic = 3;
            DwmSetWindowAttribute(handle, 20, ref dark, 4);
            if (DwmSetWindowAttribute(handle, 38, ref acrylic, 4) != 0) return;
            source.CompositionTarget.BackgroundColor = Colors.Transparent;
            Window.Background = Brushes.Transparent;
            Ui.Find<Border>(Window, "Backdrop").Opacity = 0.72;
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            Action a;
            if (msg == 0x0312 && actions.TryGetValue(w.ToInt32(), out a)) // WM_HOTKEY
            {
                handled = true;
                Window.Dispatcher.BeginInvoke(a);
            }
            return IntPtr.Zero;
        }

        void RegisterAll()
        {
            UnregisterAll();
            List<string> failed = new List<string>();
            Bind(lib.KeyPlay, PlayOrResume, failed);
            Bind(lib.KeyPause, TogglePause, failed);
            Bind(lib.KeyNext, delegate { Step(1); }, failed);
            Bind(lib.KeyPrev, delegate { Step(-1); }, failed);
            Bind(lib.KeyRepeat, delegate { Play(current ?? list.SelectedItem as Track); }, failed);
            Bind(lib.KeyStop, Stop, failed);
            Bind(lib.KeyPassive, delegate { SetPassive(!passive); }, failed);
            if (lib.AdsEnabled) Bind(lib.KeyAd, PlayAd, failed);
            foreach (Track t in lib.Tracks)
            {
                Track track = t;
                Bind(track.Hotkey, delegate { Play(track); }, failed);
            }
            Ui.Find<TextBlock>(Window, "Status").Text = failed.Count == 0
                ? "Пуск: " + Show(lib.KeyPlay) + "   Пауза: " + Show(lib.KeyPause) + "   Далее: " + Show(lib.KeyNext) + "   Стоп: " + Show(lib.KeyStop)
                : "Не удалось назначить (занято): " + string.Join(", ", failed.ToArray());
        }

        static string Show(string key) { return string.IsNullOrEmpty(key) ? "нет" : key; }

        void Bind(string key, Action action, List<string> failed)
        {
            if (string.IsNullOrEmpty(key)) return;
            int id = actions.Count + 1;
            if (Hotkeys.Register(handle, id, key)) actions[id] = action;
            else failed.Add(key);
        }

        void UnregisterAll()
        {
            foreach (int id in actions.Keys) Hotkeys.Unregister(handle, id);
            actions.Clear();
        }

        // Passive window: stays on top and never takes focus away from other programs.
        void SetPassive(bool on)
        {
            passive = on;
            int style = GetWindowLong(handle, -20);
            SetWindowLong(handle, -20, on ? style | 0x08000000 : style & ~0x08000000);
            Window.Topmost = on || lib.Topmost;
            Window.Opacity = on ? 0.9 : 1.0;
            Ui.Find<CheckBox>(Window, "ChkPassive").IsChecked = on;
        }

        void Play(Track t) { PlayFrom(t, 0); }

        // The queue position is untouched; an interrupted announcement continues afterwards.
        void PlayAd()
        {
            if (!lib.AdsEnabled) return;
            TextBlock status = Ui.Find<TextBlock>(Window, "Status");
            try
            {
                Track ad = Ads.Next(lib, player);
                if (ad == null) { status.Text = "Нет рекламных файлов: добавьте WAV"; return; }
                if (!adPlaying && watch.IsRunning)
                {
                    TogglePause();
                    resumeAfterAd = true;
                }
                player.Play(ad, 0);
                adPlaying = true;
                adTimer.Stop();
                adTimer.Interval = TimeSpan.FromSeconds(Math.Max(0.1, ad.End - ad.Start));
                adTimer.Start();
                status.Text = "Объявление вне очереди: " + ad.Title;
            }
            catch (Exception ex) { status.Text = "Ошибка: " + ex.Message; EndAd(); }
        }

        void CancelAd()
        {
            adTimer.Stop();
            adPlaying = false;
            resumeAfterAd = false;
        }

        void EndAd()
        {
            bool resume = resumeAfterAd && paused;
            CancelAd();
            if (resume) PlayFrom(current, offset);
        }

        void PlayFrom(Track t, double from)
        {
            if (t == null) return;
            CancelAd();
            try { player.Play(t, from); }
            catch (Exception ex)
            {
                Ui.Find<TextBlock>(Window, "Status").Text = "Ошибка: " + ex.Message;
                return;
            }
            current = t;
            paused = false;
            offset = from;
            playingLength = Math.Max(0.01, t.End - t.Start);
            list.SelectedItem = t;
            list.ScrollIntoView(t);
            Ui.Find<TextBlock>(Window, "NowTitle").Text = t.Title;
            Ui.Find<TextBlock>(Window, "NowState").Text = "СЕЙЧАС";
            watch.Reset();
            watch.Start();
            timer.Start();
            Tick();
        }

        // Starts the selected item, or resumes it if it is paused. Never restarts what is already playing.
        void PlayOrResume()
        {
            Track t = list.SelectedItem as Track ?? current;
            if (t == current && paused) PlayFrom(current, offset);
            else if (t != current || !watch.IsRunning) Play(t);
        }

        void TogglePause()
        {
            if (adPlaying)
            {
                // pause during an advertisement: silence it and stay paused
                player.Stop();
                CancelAd();
                return;
            }
            if (paused) PlayFrom(current, offset);
            else if (watch.IsRunning)
            {
                player.Stop();
                offset = Math.Min(offset + watch.Elapsed.TotalSeconds, playingLength);
                paused = true;
                watch.Reset();
                timer.Stop();
                Ui.Find<TextBlock>(Window, "NowState").Text = "ПАУЗА";
                Tick();
            }
        }

        void Step(int direction)
        {
            if (lib.Tracks.Count == 0) return;
            int i = current == null ? -1 : lib.Tracks.IndexOf(current);
            if (i < 0) Play(list.SelectedItem as Track ?? lib.Tracks[0]);
            else if (i + direction >= 0 && i + direction < lib.Tracks.Count) Play(lib.Tracks[i + direction]);
        }

        void Stop()
        {
            CancelAd();
            player.Stop();
            timer.Stop();
            watch.Reset();
            paused = false;
            offset = 0;
            Ui.Find<TextBlock>(Window, "NowState").Text = "СЕЙЧАС";
            Tick();
        }

        void Tick()
        {
            double s = Math.Min(offset + watch.Elapsed.TotalSeconds, playingLength);
            Ui.Find<ProgressBar>(Window, "Progress").Value = playingLength > 0 ? s / playingLength : 0;
            Ui.Find<TextBlock>(Window, "NowTime").Text = Library.Time(s) + " / " + Library.Time(playingLength);
            if (watch.IsRunning && s >= playingLength)
            {
                watch.Stop();
                timer.Stop();
            }
        }

        void Refresh(Track select)
        {
            list.ItemsSource = null;
            list.ItemsSource = lib.Tracks;
            list.SelectedItem = select;
            if (select != null) list.ScrollIntoView(select);
        }

        void Save()
        {
            try { lib.Save(); }
            catch (Exception ex) { MessageBox.Show("Не удалось сохранить настройки: " + ex.Message, "RailInformator"); }
        }

        void Changed(Track select)
        {
            Save();
            Refresh(select);
            RegisterAll();
        }

        void AddFile()
        {
            Microsoft.Win32.OpenFileDialog d = new Microsoft.Win32.OpenFileDialog();
            d.Filter = "WAV (*.wav)|*.wav";
            if (d.ShowDialog(Window) != true) return;

            string name = Path.GetFileName(d.FileName);
            string target = Path.Combine(Library.AudioDir, name);
            if (!string.Equals(Path.GetFullPath(d.FileName), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            {
                int n = 2;
                while (File.Exists(target))
                {
                    name = Path.GetFileNameWithoutExtension(d.FileName) + "_" + (n++) + ".wav";
                    target = Path.Combine(Library.AudioDir, name);
                }
                Wave.Read(d.FileName); // validate before copying
                File.Copy(d.FileName, target);
            }
            player.Forget(name);
            Wave wave = player.Get(name);
            List<double[]> parts = wave.FindFragments(1.2);
            bool split = parts.Count > 1 && MessageBox.Show(Window,
                "Найдено фрагментов по паузам: " + parts.Count + ".\nРазрезать файл на них?",
                "Добавление файла", MessageBoxButton.YesNo) == MessageBoxResult.Yes;
            if (!split) parts = new List<double[]> { new double[] { 0, wave.Duration } };

            Track first = null;
            for (int i = 0; i < parts.Count; i++)
            {
                Track t = new Track();
                t.File = name;
                t.Start = parts[i][0];
                t.End = parts[i][1];
                t.Title = Path.GetFileNameWithoutExtension(name) + (parts.Count > 1 ? " " + (i + 1).ToString("00") : "");
                lib.Tracks.Add(t);
                if (first == null) first = t;
            }
            Changed(first);
        }

        void Duplicate()
        {
            Track t = list.SelectedItem as Track;
            if (t == null) return;
            Track c = new Track();
            c.Title = t.Title + " (копия)";
            c.File = t.File;
            c.Start = t.Start;
            c.End = t.End;
            lib.Tracks.Insert(lib.Tracks.IndexOf(t) + 1, c);
            Changed(c);
        }

        void Merge()
        {
            Track t = list.SelectedItem as Track;
            if (t == null) return;
            int i = lib.Tracks.IndexOf(t);
            if (i + 1 >= lib.Tracks.Count || lib.Tracks[i + 1].File != t.File) return;
            Track next = lib.Tracks[i + 1];
            if (MessageBox.Show(Window, "Объединить «" + t.Title + "» и «" + next.Title + "»?",
                "Объединение", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            t.Start = Math.Min(t.Start, next.Start);
            t.End = Math.Max(t.End, next.End);
            lib.Tracks.Remove(next);
            if (current == next) current = t;
            Changed(t);
        }

        void Move(int direction)
        {
            Track t = list.SelectedItem as Track;
            if (t == null) return;
            int i = lib.Tracks.IndexOf(t);
            int j = i + direction;
            if (j < 0 || j >= lib.Tracks.Count) return;
            lib.Tracks.RemoveAt(i);
            lib.Tracks.Insert(j, t);
            Changed(t);
        }

        void Delete()
        {
            Track t = list.SelectedItem as Track;
            if (t == null) return;
            if (MessageBox.Show(Window, "Удалить «" + t.Title + "» из списка? Аудиофайл останется.",
                "Удаление", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            int i = lib.Tracks.IndexOf(t);
            lib.Tracks.Remove(t);
            if (current == t) { current = null; Stop(); }
            Changed(lib.Tracks.Count > 0 ? lib.Tracks[Math.Min(i, lib.Tracks.Count - 1)] : null);
        }

        // Click a hotkey field and press a combination; Delete or Backspace clears it.
        static void Capture(TextBox box)
        {
            box.PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Tab) return;
                e.Handled = true;
                if (Keyboard.Modifiers == ModifierKeys.None && (e.Key == Key.Delete || e.Key == Key.Back))
                {
                    box.Text = "";
                    return;
                }
                string key = Hotkeys.FromEvent(e);
                if (key != null) box.Text = key;
            };
        }

        static bool HasDuplicates(IEnumerable<string> keys)
        {
            HashSet<string> seen = new HashSet<string>();
            foreach (string k in keys)
                if (!string.IsNullOrEmpty(k) && !seen.Add(k))
                {
                    MessageBox.Show("Клавиша " + k + " назначена дважды.", "RailInformator");
                    return true;
                }
            return false;
        }

        List<string> AllKeys(Track except)
        {
            List<string> keys = new List<string> { lib.KeyPlay, lib.KeyPause, lib.KeyNext, lib.KeyPrev, lib.KeyRepeat, lib.KeyStop, lib.KeyPassive, lib.KeyAd };
            foreach (Track t in lib.Tracks)
                if (t != except) keys.Add(t.Hotkey);
            return keys;
        }

        static bool TryNumber(string text, out double value)
        {
            return double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        void Edit()
        {
            Track t = list.SelectedItem as Track;
            if (t == null) return;
            Stop();
            UnregisterAll();
            Window d = (Window)Ui.Load("Edit.xaml");
            d.Owner = Window;
            d.Topmost = Window.Topmost;
            TextBox title = Ui.Find<TextBox>(d, "TitleBox");
            TextBox start = Ui.Find<TextBox>(d, "StartBox");
            TextBox end = Ui.Find<TextBox>(d, "EndBox");
            TextBox key = Ui.Find<TextBox>(d, "KeyBox");
            title.Text = t.Title;
            start.Text = t.Start.ToString("0.00", CultureInfo.InvariantCulture);
            end.Text = t.End.ToString("0.00", CultureInfo.InvariantCulture);
            key.Text = t.Hotkey;
            Capture(key);

            Func<Track> read = delegate
            {
                double a, z;
                if (!TryNumber(start.Text, out a) || !TryNumber(end.Text, out z) || a < 0 || z <= a)
                {
                    MessageBox.Show("Проверьте начало и конец (в секундах).", "RailInformator");
                    return null;
                }
                Track r = new Track();
                r.Title = title.Text.Trim();
                r.File = t.File;
                r.Start = a;
                r.End = z;
                r.Hotkey = key.Text;
                return r;
            };
            Ui.OnClick(d, "BtnListen", delegate { Track r = read(); if (r != null) player.Play(r, 0); });
            Ui.OnClick(d, "BtnSilence", delegate { player.Stop(); });
            Ui.OnClick(d, "BtnOk", delegate
            {
                Track r = read();
                if (r == null) return;
                List<string> keys = AllKeys(t);
                if (!string.IsNullOrEmpty(r.Hotkey) && keys.Contains(r.Hotkey))
                {
                    MessageBox.Show("Эта клавиша уже занята.", "RailInformator");
                    return;
                }
                t.Title = r.Title;
                t.Start = r.Start;
                t.End = r.End;
                t.Hotkey = r.Hotkey;
                d.DialogResult = true;
            });
            d.ShowDialog();
            player.Stop();
            Changed(t);
        }

        void EditKeys()
        {
            UnregisterAll();
            Window d = (Window)Ui.Load("Keys.xaml");
            d.Owner = Window;
            d.Topmost = Window.Topmost;
            string[] names = { "PlayBox", "PauseBox", "NextBox", "PrevBox", "RepeatBox", "StopBox", "PassiveBox", "AdBox" };
            string[] values = { lib.KeyPlay, lib.KeyPause, lib.KeyNext, lib.KeyPrev, lib.KeyRepeat, lib.KeyStop, lib.KeyPassive, lib.KeyAd };
            TextBox[] boxes = new TextBox[names.Length];
            for (int i = 0; i < names.Length; i++)
            {
                boxes[i] = Ui.Find<TextBox>(d, names[i]);
                boxes[i].Text = values[i];
                Capture(boxes[i]);
            }
            Ui.OnClick(d, "BtnOk", delegate
            {
                List<string> keys = new List<string>();
                foreach (TextBox b in boxes) keys.Add(b.Text);
                foreach (Track t in lib.Tracks) keys.Add(t.Hotkey);
                if (HasDuplicates(keys)) return;
                lib.KeyPlay = boxes[0].Text;
                lib.KeyPause = boxes[1].Text;
                lib.KeyNext = boxes[2].Text;
                lib.KeyPrev = boxes[3].Text;
                lib.KeyRepeat = boxes[4].Text;
                lib.KeyStop = boxes[5].Text;
                lib.KeyPassive = boxes[6].Text;
                lib.KeyAd = boxes[7].Text;
                d.DialogResult = true;
            });
            d.ShowDialog();
            Save();
            RegisterAll();
        }
    }
}
