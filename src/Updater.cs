using System;
using System.ComponentModel;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace RailInformator
{
    // Installs a newer GitHub release at start-up. User lists, settings and Ads are kept.
    public static class Updater
    {
        const string Repo = "TASSChecker/RailInformator";
        const string Asset = "RailInformator.zip";

        public static Version Current { get { return Assembly.GetExecutingAssembly().GetName().Version; } }

        static WebClient Client()
        {
            WebClient c = new WebClient();
            c.Headers[HttpRequestHeader.UserAgent] = "RailInformator";
            c.Encoding = Encoding.UTF8;
            return c;
        }

        // Returns true if the program was updated and has to be restarted.
        public static bool Run()
        {
            string exe = Assembly.GetExecutingAssembly().Location;
            try
            {
                if (File.Exists(exe + ".old")) File.Delete(exe + ".old");
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2

                string json = null;
                Thread check = new Thread(delegate()
                {
                    try
                    {
                        using (WebClient c = Client())
                            json = c.DownloadString("https://api.github.com/repos/" + Repo + "/releases/latest");
                    }
                    catch (WebException) { }
                });
                check.IsBackground = true;
                check.Start();
                if (!check.Join(4000) || json == null) return false; // offline: start as usual

                Match tag = Regex.Match(json, "\"tag_name\"\\s*:\\s*\"v?(\\d+\\.\\d+\\.\\d+)\"");
                if (!tag.Success) return false;
                Version latest = new Version(tag.Groups[1].Value + ".0");
                if (latest <= Current) return false;

                // the asset object: its digest precedes its download address
                string url = "https://github.com/" + Repo + "/releases/download/v" + tag.Groups[1].Value + "/" + Asset;
                int at = json.IndexOf(url, StringComparison.OrdinalIgnoreCase);
                if (at < 0) return false;
                MatchCollection digests = Regex.Matches(json.Substring(0, at), "\"digest\"\\s*:\\s*(\"sha256:([0-9a-f]{64})\"|null)");
                if (digests.Count == 0) return false;
                string sha = digests[digests.Count - 1].Groups[2].Value;
                if (sha.Length == 0) return false;

                string zip = Path.Combine(Path.GetTempPath(), "RailInformator-update.zip");
                if (!Download(url, zip, latest.ToString(3))) return false;
                using (SHA256 hash = SHA256.Create())
                using (FileStream f = File.OpenRead(zip))
                    if (BitConverter.ToString(hash.ComputeHash(f)).Replace("-", "").ToLowerInvariant() != sha)
                        throw new InvalidDataException("файл обновления повреждён");
                Install(zip, exe);
                File.Delete(zip);
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show("Не удалось обновить: " + ex.Message, "RailInformator");
                return false;
            }
        }

        static bool Download(string url, string target, string version)
        {
            Window w = new Window();
            w.Title = "RailInformator";
            w.Width = 380;
            w.Height = 130;
            w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            StackPanel panel = new StackPanel();
            panel.Margin = new Thickness(18);
            TextBlock text = new TextBlock();
            text.Text = "Обновление до версии " + version + "…";
            ProgressBar bar = new ProgressBar();
            bar.Height = 10;
            bar.Margin = new Thickness(0, 12, 0, 0);
            panel.Children.Add(text);
            panel.Children.Add(bar);
            w.Content = panel;

            bool ok = false;
            using (WebClient c = Client())
            {
                c.DownloadProgressChanged += delegate(object s, DownloadProgressChangedEventArgs e) { bar.Value = e.ProgressPercentage; };
                c.DownloadFileCompleted += delegate(object s, AsyncCompletedEventArgs e)
                {
                    ok = e.Error == null && !e.Cancelled;
                    w.Close();
                };
                w.ContentRendered += delegate { c.DownloadFileAsync(new Uri(url), target); };
                w.ShowDialog();
                if (!ok) c.CancelAsync(); // closed by the user: skip this time
            }
            return ok;
        }

        static bool IsUserData(string name)
        {
            return name.StartsWith("Ads/", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase);
        }

        static void Install(string zip, string exe)
        {
            string root = Path.GetFullPath(Library.BaseDir);
            bool replaced = false;
            try
            {
                using (ZipArchive archive = ZipFile.OpenRead(zip))
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        string name = entry.FullName.Replace('\\', '/');
                        if (name.EndsWith("/")) continue;
                        string target = Path.GetFullPath(Path.Combine(root, name));
                        if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                        if (IsUserData(name) && File.Exists(target)) continue;
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        if (name == "RailInformator.exe")
                        {
                            // a running exe can be renamed, not overwritten
                            File.Move(exe, exe + ".old");
                            replaced = true;
                        }
                        entry.ExtractToFile(name == "RailInformator.exe" ? exe : target, true);
                    }
            }
            catch
            {
                if (replaced && !File.Exists(exe)) File.Move(exe + ".old", exe);
                throw;
            }
        }
    }
}
