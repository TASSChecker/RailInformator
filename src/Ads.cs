using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace RailInformator
{
    // Advertising and information announcements: played in a circle on their own hotkey,
    // outside the informator queue.
    public static class Ads
    {
        static int index;

        public static string Dir { get { return Path.Combine(Library.BaseDir, "Ads"); } }

        public static string[] UserFiles()
        {
            Directory.CreateDirectory(Dir);
            string[] files = Directory.GetFiles(Dir, "*.wav");
            Array.Sort(files, StringComparer.CurrentCultureIgnoreCase);
            return files;
        }

        public static Track Next(Library settings, Player player)
        {
            List<Track> all = new List<Track>();
            string info = Path.Combine(Library.BaseDir, "library_info.xml");
            if (settings.AdsInfo && File.Exists(info))
                foreach (Track t in Library.Read(info).Tracks)
                    if (!t.Title.StartsWith("Вся запись")) all.Add(t);
            foreach (string file in UserFiles())
            {
                Track t = new Track();
                t.Title = Path.GetFileNameWithoutExtension(file);
                t.File = Path.Combine("..", "Ads", Path.GetFileName(file));
                all.Add(t);
            }
            if (all.Count == 0) return null;
            Track next = all[index % all.Count];
            index = (index % all.Count) + 1;
            if (next.End <= next.Start) next.End = player.Get(next.File).Duration;
            return next;
        }

        public static void Edit(Window owner, Library settings, Player player)
        {
            Window d = (Window)Ui.Load("Ads.xaml");
            d.Owner = owner;
            d.Topmost = owner.Topmost;
            ListBox list = Ui.Find<ListBox>(d, "Files");
            CheckBox info = Ui.Find<CheckBox>(d, "ChkInfo");
            info.IsChecked = settings.AdsInfo;
            info.Click += delegate { settings.AdsInfo = info.IsChecked == true; };
            Action refresh = delegate
            {
                list.Items.Clear();
                foreach (string f in UserFiles()) list.Items.Add(Path.GetFileName(f));
            };
            Ui.OnClick(d, "BtnAddAd", delegate
            {
                Microsoft.Win32.OpenFileDialog open = new Microsoft.Win32.OpenFileDialog();
                open.Filter = "WAV (*.wav)|*.wav";
                open.Multiselect = true;
                if (open.ShowDialog(d) != true) return;
                foreach (string source in open.FileNames)
                {
                    try
                    {
                        Wave.Read(source);
                        string target = Path.Combine(Dir, Path.GetFileName(source));
                        if (!File.Exists(target)) File.Copy(source, target);
                    }
                    catch (Exception ex) { MessageBox.Show(Path.GetFileName(source) + ": " + ex.Message, "RailInformator"); }
                }
                refresh();
            });
            Ui.OnClick(d, "BtnRemoveAd", delegate
            {
                string name = list.SelectedItem as string;
                if (name == null) return;
                if (MessageBox.Show(d, "Удалить «" + name + "» из рекламы?", "RailInformator",
                    MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                player.Stop();
                File.Delete(Path.Combine(Dir, name));
                player.Forget(Path.Combine("..", "Ads", name));
                refresh();
            });
            refresh();
            d.ShowDialog();
        }
    }
}
