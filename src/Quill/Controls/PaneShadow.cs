using System.Collections.Generic;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Quill.Services;

namespace Quill.Controls;

/// <summary>§63 (owner ruling, 2026-11-29): the slight soft drop shadow cast by
/// floating panels (<see cref="FloatingWindow"/>) and canvas panes
/// (<see cref="CanvasPane"/>) on light pages only.
///
/// <para><b>Zero panning cost and zero measure/input impact.</b> Instead of a
/// live per-frame blur or a <c>ThemeShadow</c> projecting onto the Win2D swap
/// chain, each corner radius (16 DIP for <see cref="FloatingWindow"/>, 12 DIP
/// for <see cref="CanvasPane"/>) is baked once by
/// <see cref="PagePlate.BakePaneShadow"/> into a small cached
/// <see cref="WriteableBitmap"/> and stretched by WinUI's native
/// <see cref="Image.NineGrid"/>. Every shadow <see cref="Image"/> is
/// <c>Left/Top</c>-aligned with an explicit <c>Width</c>/<c>Height</c> inside a
/// zero-size, non-hit-testable <see cref="Canvas"/> (<see cref="CreateHost"/>),
/// so it never drives its parent's measure pass, never intercepts pointer/pen/
/// touch input, costs zero per-frame blur while panning or zooming, and
/// collapses outright on dark pages.</para></summary>
internal static class PaneShadow
{
    private static readonly Dictionary<(int Radius, bool Hollow), WriteableBitmap> Cache = new();

    public static Canvas CreateHost(Image shadow) => new()
    {
        Width = 0,
        Height = 0,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
        IsHitTestVisible = false,
        Children = { shadow },
    };

    /// <param name="hollow">§81: no shadow inside the plate's own outline, for a plate one can see through.</param>
    public static Image Create(int cornerRadius, bool hollow = false)
    {
        int r = System.Math.Max(0, cornerRadius);
        int slice = PagePlate.PaneShadowSlice(r);
        var img = new Image
        {
            Tag = hollow ? -r : r,
            Width = 0,
            Height = 0,
            NineGrid = new Thickness(slice),
            Stretch = Stretch.Fill,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        return img;
    }

    public static void Place(Image shadow, double x, double y, double plateWidth, double plateHeight)
    {
        var (sx, sy, sw, sh) = PagePlate.PaneShadowRect(x, y, plateWidth, plateHeight);
        Canvas.SetLeft(shadow, sx);
        Canvas.SetTop(shadow, sy);
        shadow.Width = sw;
        shadow.Height = sh;
    }

    public static void Sync(Image shadow)
    {
        if (!PageTheme.PaneHasShadow || shadow.Width <= 0 || shadow.Height <= 0)
        {
            shadow.Visibility = Visibility.Collapsed;
            return;
        }
        int r = shadow.Tag is int tagged ? tagged : 12;   // under zero: hollow
        try
        {
            shadow.Source ??= BitmapFor(System.Math.Abs(r), r < 0);
            shadow.Visibility = shadow.Source != null ? Visibility.Visible : Visibility.Collapsed;
        }
        catch
        {
            shadow.Visibility = Visibility.Collapsed;
        }
    }

    private static WriteableBitmap? BitmapFor(int cornerRadius, bool hollow)
    {
        if (Cache.TryGetValue((cornerRadius, hollow), out var hit)) return hit;
        var (bgra, side, _) = PagePlate.BakePaneShadow(cornerRadius);
        if (hollow) GlassEdge.Hollow(bgra, side, PagePlate.PaneShadowBleed, cornerRadius);
        var bmp = new WriteableBitmap(side, side);
        using (var st = WindowsRuntimeBufferExtensions.AsStream(bmp.PixelBuffer))
            st.Write(bgra, 0, bgra.Length);
        bmp.Invalidate();
        Cache[(cornerRadius, hollow)] = bmp;
        return bmp;
    }
}
