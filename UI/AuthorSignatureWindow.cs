using System.Collections.Concurrent;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using KRLZPen.Core.Interop;
using KRLZPen.Core.Localization;
using KRLZPen.Core.Models;
using KRLZPen.Core.Security;
using KRLZPen.UI.Popovers;

namespace KRLZPen.UI;

/// <summary>
/// Hidden Fluent Frosted Glass Author Signature & Build Verification card triggered by Ctrl+Shift+Alt+K.
/// Displays the KRLZ icon, official author stamp (KRLZ / @Milyka), build timestamp,
/// deterministic assembly SHA-256 short hash, and repository link.
/// </summary>
public sealed class AuthorSignatureWindow : Window
{
    private static readonly ConcurrentDictionary<int, BitmapImage> AvatarBitmapCache = new();
    private static readonly FontFamily MonoFont = new("Cascadia Code, Consolas, Segoe UI");

    private readonly AppState _state;
    private IntPtr _hwnd;

    public IntPtr Handle => _hwnd;

    public AuthorSignatureWindow(AppState state)
    {
        _state = state;
        Title = "KRLZ Pen — Author Verification";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        UseLayoutRounding = true;

        try
        {
            Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/KRLZPen.ico", UriKind.Absolute));
        }
        catch
        {
        }

        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            GlassFrameThickness = new Thickness(-1),
            CaptionHeight = 0,
            ResizeBorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false
        });

        SourceInitialized += OnSourceInitialized;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                SafeClose();
                e.Handled = true;
            }
        };
        Deactivated += (_, _) => SafeClose();

        Content = BuildCard();
    }

    private bool _isClosing;

    private void SafeClose()
    {
        if (_isClosing)
            return;
        _isClosing = true;
        try { Close(); } catch { }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        FluentBackdropHelper.Apply(this, !_state.IsLightTheme);
        ApplyObsStealth();
    }

    public void ApplyObsStealth()
    {
        if (_hwnd != IntPtr.Zero)
        {
            uint affinity = _state.IsObsStealthEnabled
                ? NativeMethods.WDA_EXCLUDEFROMCAPTURE
                : NativeMethods.WDA_NONE;
            NativeMethods.SetWindowDisplayAffinity(_hwnd, affinity);
        }
    }

    private UIElement BuildCard()
    {
        var report = BuildIntegrityService.Current;

        var outer = new Border
        {
            Width = 348,
            Padding = new Thickness(18, 16, 18, 16),
            Background = FluentThemeManager.GetBrush("FluentAcrylicTint", PopoverUi.MakeFrozenBrush(Color.FromArgb(228, 0x1B, 0x1D, 0x22))),
            BorderBrush = FluentThemeManager.GetBrush("FluentElevationRim", PopoverUi.BorderSubtle),
            BorderThickness = new Thickness(1),
            CornerRadius = FluentBackdropHelper.IsWindows11OrNewer ? new CornerRadius(8) : new CornerRadius(0)
        };

        var root = new StackPanel();

        // Top Header: Icon + Product + Verified Badge + Close Button
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };

        var closeBtn = new Button
        {
            Width = 26,
            Height = 26,
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            ToolTip = L.T("sig.close"),
            VerticalAlignment = VerticalAlignment.Top,
            Content = IconFactory.MakeStrokePath("M4.5,4.5 L13.5,13.5 M13.5,4.5 L4.5,13.5", PopoverUi.TextMuted, 11, 1.6),
            Template = PopoverUi.BuildRoundedButtonTemplate(6)
        };
        closeBtn.Click += (_, _) => SafeClose();
        DockPanel.SetDock(closeBtn, Dock.Right);
        header.Children.Add(closeBtn);

        var avatarImg = LoadAppAvatarImage(54);
        if (avatarImg is not null)
        {
            avatarImg.Margin = new Thickness(0, 0, 12, 0);
            DockPanel.SetDock(avatarImg, Dock.Left);
            header.Children.Add(avatarImg);
        }

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = $"{report.Product} v{report.Version}",
            FontFamily = PopoverUi.FluentFont,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = PopoverUi.TextPrimary
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = L.T("sig.title"),
            FontFamily = PopoverUi.FluentFont,
            FontSize = 11.5,
            Foreground = PopoverUi.TextMuted,
            Margin = new Thickness(0, 1, 0, 5)
        });

        var badgeBg = report.IsOfficialBuild
            ? PopoverUi.MakeFrozenBrush(Color.FromArgb(42, 0x3D, 0xDC, 0x84))
            : PopoverUi.DangerSoft;
        var badgeFg = report.IsOfficialBuild
            ? PopoverUi.GreenAccent
            : PopoverUi.Danger;

        titleStack.Children.Add(new Border
        {
            Background = badgeBg,
            BorderBrush = badgeFg,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 2, 8, 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock
            {
                Text = report.IsOfficialBuild ? L.T("about.verified") : L.T("about.modified"),
                FontFamily = PopoverUi.FluentFont,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = badgeFg
            }
        });
        header.Children.Add(titleStack);
        root.Children.Add(header);

        // Provenance Info Card
        var infoStack = new StackPanel();
        infoStack.Children.Add(MakeInfoRow(L.T("sig.author"), BuildIntegrityService.OfficialAuthorStamp, mono: false));
        infoStack.Children.Add(MakeInfoRow(L.T("sig.build_time"), report.BuildTimestampUtc, mono: true));
        infoStack.Children.Add(MakeInfoRow(L.T("sig.hash"), report.AssemblyShortHash, mono: true));
        root.Children.Add(PopoverUi.MakeSectionCard(infoStack, new Thickness(0, 0, 0, 10), new Thickness(10, 8, 10, 8)));

        // Clickable Repository Link & Copyright Footer
        var linkBtn = new Button
        {
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(2, 2, 2, 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            Cursor = Cursors.Hand,
            Content = new TextBlock
            {
                Text = report.RepositoryUrl,
                FontFamily = PopoverUi.FluentFont,
                FontSize = 11.5,
                Foreground = PopoverUi.Accent,
                TextDecorations = TextDecorations.Underline
            },
            Template = PopoverUi.BuildRoundedButtonTemplate(4)
        };
        linkBtn.Click += (_, _) => OpenExternalUrl(report.RepositoryUrl);
        root.Children.Add(linkBtn);

        root.Children.Add(new TextBlock
        {
            Text = report.Copyright,
            FontFamily = PopoverUi.FluentFont,
            FontSize = 10.5,
            Foreground = PopoverUi.TextMuted,
            Margin = new Thickness(2, 3, 0, 0)
        });

        outer.Child = root;
        return outer;
    }

    private static DockPanel MakeInfoRow(string label, string value, bool mono)
    {
        var row = new DockPanel { Margin = new Thickness(0, 2.5, 0, 2.5) };
        var valTxt = new TextBlock
        {
            Text = value,
            FontFamily = mono ? MonoFont : PopoverUi.FluentFont,
            FontSize = mono ? 11 : 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = PopoverUi.TextPrimary,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(valTxt, Dock.Right);
        row.Children.Add(valTxt);

        row.Children.Add(new TextBlock
        {
            Text = label,
            FontFamily = PopoverUi.FluentFont,
            FontSize = 11,
            Foreground = PopoverUi.TextMuted,
            VerticalAlignment = VerticalAlignment.Center
        });
        return row;
    }

    public static Image? LoadAppAvatarImage(double size)
    {
        try
        {
            int decodePx = Math.Max(16, (int)Math.Ceiling(size * 2));
            var bmp = AvatarBitmapCache.GetOrAdd(decodePx, static px =>
            {
                var decoded = new BitmapImage();
                decoded.BeginInit();
                decoded.UriSource = new Uri("pack://application:,,,/Assets/krlzpen_icon.png", UriKind.Absolute);
                decoded.DecodePixelWidth = px;
                decoded.CacheOption = BitmapCacheOption.OnLoad;
                decoded.EndInit();
                decoded.Freeze();
                return decoded;
            });

            return new Image
            {
                Source = bmp,
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform
            };
        }
        catch
        {
            return null;
        }
    }

    public static bool IsSafeExternalUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase));

    public static void OpenExternalUrl(string url)
    {
        if (!IsSafeExternalUrl(url))
            return;

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
        }
    }
}
