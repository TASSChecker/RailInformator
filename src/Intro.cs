using System;
using System.IO;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace RailInformator
{
    public class Informator
    {
        public readonly string Title, Details, LibraryFile;

        public Informator(string title, string details, string libraryFile)
        {
            Title = title;
            Details = details;
            LibraryFile = libraryFile;
        }

        public static readonly Informator[] All =
        {
            new Informator("Курский вокзал — Серпухов", "РЭКС · ЦППК · туда и обратно", "library.xml"),
            new Informator("Москва-Киевская — Калуга-1", "УПУ · МЦД · ЦППК", "library_kaluga1.xml"),
            new Informator("Москва-Киевская — Аэропорт", "УПУ", "library_aeroport2.xml"),
            new Informator("Киевский вокзал — Малоярославец", "САВПЭ · РЭКС · туда и обратно", "library_malo_savpe.xml"),
            new Informator("Киевский вокзал — Малоярославец", "УПУ · РЭКС · туда и обратно", "library_malo_upu.xml"),
            new Informator("Сухиничи-Главные — Калуга-1", "САВПЭ", "library_suhinichi.xml"),
            new Informator("Калуга-1 — Москва-Киевская", "ЦППК · САВПЭ · экспресс", "library_express.xml"),
            new Informator("Новопеределкино — Москва-Киевская", "САВПЭ", "library_novoper.xml"),
            new Informator("Информационные объявления", "ЦППК · УПУ", "library_info.xml")
        };
    }

    // Start-up preview and the choice of informator.
    public static class Intro
    {
        static ImageBrush Picture(string resource)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
                return Decode(s);
        }

        static ImageBrush Decode(Stream s)
        {
            BitmapImage image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = s;
            image.EndInit();
            ImageBrush brush = new ImageBrush(image);
            brush.Stretch = Stretch.UniformToFill;
            return brush;
        }

        const string SplashUrl = "https://raw.githubusercontent.com/TASSChecker/RailInformator/main/assets/splash.jpg";

        // The splash is taken from the repository, so it can change without a new release.
        // Offline: the last downloaded picture, otherwise the one built into the exe.
        static ImageBrush Splash()
        {
            string cache = Path.Combine(Library.BaseDir, "splash.jpg");
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
                byte[] data = null;
                Thread download = new Thread(delegate()
                {
                    try
                    {
                        using (WebClient c = new WebClient()) data = c.DownloadData(SplashUrl);
                    }
                    catch (WebException) { }
                });
                download.IsBackground = true;
                download.Start();
                if (download.Join(3000) && data != null)
                {
                    ImageBrush fresh = Decode(new MemoryStream(data)); // throws if it is not a picture
                    try { File.WriteAllBytes(cache, data); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    return fresh;
                }
                if (File.Exists(cache)) return Decode(new MemoryStream(File.ReadAllBytes(cache)));
            }
            catch (Exception) { } // a bad download or cache must not stop the program
            return Picture("splash.jpg");
        }

        static DoubleAnimation Fade(double from, double to, double seconds)
        {
            return new DoubleAnimation(from, to, new Duration(TimeSpan.FromSeconds(seconds)));
        }

        // Fade in 1 s, hold 1.8 s, fade out 0.8 s. A click skips the preview.
        public static void ShowSplash()
        {
            Window w = (Window)Ui.Load("Splash.xaml");
            Border picture = Ui.Find<Border>(w, "Picture");
            picture.Background = Splash();
            bool closed = false;
            Action close = delegate
            {
                if (closed) return;
                closed = true;
                w.Close();
            };
            w.Closing += delegate { closed = true; };
            w.MouseLeftButtonDown += delegate { close(); };
            w.ContentRendered += delegate
            {
                DoubleAnimation appear = Fade(0, 1, 1.0);
                appear.Completed += delegate
                {
                    DoubleAnimation vanish = Fade(1, 0, 0.8);
                    vanish.BeginTime = TimeSpan.FromSeconds(1.8);
                    vanish.Completed += delegate { close(); };
                    picture.BeginAnimation(UIElement.OpacityProperty, vanish);
                };
                picture.BeginAnimation(UIElement.OpacityProperty, appear);
            };
            w.ShowDialog();
        }

        // Returns null if the user closed the window without choosing.
        public static Informator ChooseInformator()
        {
            Window w = (Window)Ui.Load("Catalog.xaml");
            Border root = Ui.Find<Border>(w, "Root");
            Informator chosen = null;
            Panel cards = Ui.Find<Panel>(w, "Cards");
            foreach (Informator item in Informator.All)
            {
                Informator informator = item;
                StackPanel text = new StackPanel();
                TextBlock title = new TextBlock();
                title.Text = informator.Title;
                title.FontSize = 15;
                title.FontWeight = FontWeights.SemiBold;
                title.TextWrapping = TextWrapping.Wrap;
                TextBlock details = new TextBlock();
                details.Text = informator.Details;
                details.Opacity = 0.65;
                details.Margin = new Thickness(0, 4, 0, 0);
                text.Children.Add(title);
                text.Children.Add(details);
                Button card = new Button();
                card.Content = text;
                card.Width = 340;
                card.Height = 86;
                card.Focusable = true;
                card.Click += delegate { chosen = informator; w.Close(); };
                cards.Children.Add(card);
            }
            Ui.OnClick(w, "BtnClose", delegate { w.Close(); });
            w.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                if (e.ButtonState == MouseButtonState.Pressed) w.DragMove();
            };
            w.ContentRendered += delegate { root.BeginAnimation(UIElement.OpacityProperty, Fade(0, 1, 0.5)); };
            w.ShowDialog();
            return chosen;
        }
    }
}
