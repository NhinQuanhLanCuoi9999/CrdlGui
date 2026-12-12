using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CrdlGui;
using CrdlGui.Services;
using CrdlGui.ViewModels;

namespace CrdlRender;

/// <summary>
/// Renders the main window offscreen to a PNG so layout can be inspected without
/// ever opening a visible window.
/// Usage: CrdlRender [output] [width] [height] [--demo] [--nonpremium] [--compat] [--lang en|vi]
///
/// The window's content is reparented into a fixed-size Border before rendering,
/// which gives the visual root a definite size and origin. Rendering the content
/// directly produces an offset image because a Window measures its content inside
/// the client area, which never exists here.
/// </summary>
internal static class Program
{
    private const string SanitizedWvdPath = @"C:\widevine\device.wvd";
    private const string SanitizedOutputDirectory = @"C:\Videos\Crunchyroll";

    [STAThread]
    private static int Main(string[] args)
    {
        var demo = false;
        var nonPremium = false;
        var compat = false;
        var lang = "en";
        string? explicitOutput = null;
        var positional = new List<string>();

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (string.Equals(arg, "--demo", StringComparison.OrdinalIgnoreCase))
            {
                demo = true;
            }
            else if (string.Equals(arg, "--nonpremium", StringComparison.OrdinalIgnoreCase))
            {
                nonPremium = true;
            }
            else if (string.Equals(arg, "--compat", StringComparison.OrdinalIgnoreCase))
            {
                compat = true;
            }
            else if (string.Equals(arg, "--lang", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                lang = Loc.Normalize(args[++i]);
            }
            else if (arg.StartsWith("--lang=", StringComparison.OrdinalIgnoreCase))
            {
                lang = Loc.Normalize(arg["--lang=".Length..]);
            }
            else if (string.Equals(arg, "--out", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                explicitOutput = args[++i];
            }
            else if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                positional.Add(arg);
            }
        }

        string output;
        int width;
        int height;

        if (explicitOutput is not null)
        {
            output = explicitOutput;
            width = positional.Count > 0 && int.TryParse(positional[0], out var w) ? w : 1160;
            height = positional.Count > 1 && int.TryParse(positional[1], out var h) ? h : 760;
        }
        else if (positional.Count >= 1 && int.TryParse(positional[0], out var firstWidth))
        {
            // Support: CrdlRender --demo --lang en 1160 760
            output = Path.Combine(Path.GetTempPath(), "crdlgui-render.png");
            width = firstWidth;
            height = positional.Count > 1 && int.TryParse(positional[1], out var h) ? h : 760;
        }
        else
        {
            output = positional.Count > 0
                ? positional[0]
                : Path.Combine(Path.GetTempPath(), "crdlgui-render.png");
            width = positional.Count > 1 && int.TryParse(positional[1], out var w) ? w : 1160;
            height = positional.Count > 2 && int.TryParse(positional[2], out var h) ? h : 760;
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/CrdlGui;component/Themes/Studio.xaml")
        });

        // Pre-set requested language before creating the window, then enforce it
        // again after MainViewModel loads settings so local settings.json never
        // overrides --lang and never gets mutated by the renderer.
        Loc.Instance.CurrentLanguage = lang;

        var window = new MainWindow
        {
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
            Width = width,
            Height = height
        };

        Loc.Instance.CurrentLanguage = lang;

        MainViewModel? vm = window.DataContext as MainViewModel;
        if (vm is not null)
        {
            // Always strip any machine-specific paths and DPAPI-loaded credentials
            // before rendering so no local paths or secrets can ever leak into PNGs.
            vm.WvdPath = SanitizedWvdPath;
            vm.OutputDirectory = SanitizedOutputDirectory;
            vm.CookieInput = "";
            vm.CookieHint = Loc.Instance["Setup.CookieHintDefault"];
            vm.SelectedVideoQuality = "1080p";
            vm.SelectedAudioQuality = "192k";
            vm.DelayMinutes = 3;
            if (window.FindName("CookieBox") is PasswordBox cookieBox)
                cookieBox.Password = "";

            if (demo)
            {
                DemoData.Populate(vm, window, premium: !nonPremium, upstreamCompat: compat);
                Console.WriteLine($"mode     : demo (seeded data, compat={compat}, lang={lang})");
            }
            else
            {
                Console.WriteLine($"mode     : empty (sanitized, lang={lang})");
            }
        }

        var content = (FrameworkElement)window.Content;
        var dataContext = window.DataContext;
        window.Content = null;

        // Background mirrors the window brush so the captured frame has no
        // transparent border.
        var background = (Brush)app.Resources["Bg"];
        var host = new Border
        {
            Width = width,
            Height = height,
            Background = background,
            Child = content,
            // Reparenting breaks the DataContext inheritance chain, so it has to
            // be reattached explicitly or every binding renders empty.
            DataContext = dataContext
        };

        host.Measure(new Size(width, height));
        host.Arrange(new Rect(0, 0, width, height));
        host.UpdateLayout();

        var desired = content.DesiredSize;
        Console.WriteLine($"window   : {width}x{height}");
        Console.WriteLine($"content  : {(int)desired.Width}x{(int)desired.Height}");
        if (desired.Height > height + 0.5)
            Console.WriteLine("WARNING  : content is taller than the frame (will be clipped)");
        if (desired.Width > width + 0.5)
            Console.WriteLine("WARNING  : content is wider than the frame (will be clipped)");

        var dpi = 96.0;
        var bitmap = new RenderTargetBitmap(width, height, dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(host);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        using (var stream = File.Create(output))
            encoder.Save(stream);

        vm?.Shutdown();

        Console.WriteLine($"rendered : {output}");
        Console.WriteLine($"bytes    : {new FileInfo(output).Length}");
        return 0;
    }
}
