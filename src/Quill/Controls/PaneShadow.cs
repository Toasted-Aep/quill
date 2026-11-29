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
/// <para><b>Zero panning cost.</b> Instead of a live per-frame blur or a
/// <c>ThemeShadow</c> projecting onto the Win2D swap chain, each corner radius
/// (16 DIP for <see cref="FloatingWindow"/>, 12 DIP for <see cref="CanvasPane"/>)
/// is baked once by <see cref="PagePlate.BakePaneShadow"/> into a small cached
/// <see cref="WriteableBitmap"/> and stretched by WinUI's native
/// <see cref="Image.NineGrid"/>. To DirectComposition it is one static cached
/// 9-grid texture quad, untouched while the canvas pans or zooms, and collapsed
/// outright on dark pages.</para></summary>
internal static class PaneShadow
{
    private static readonly Dictionary<int, WriteableBitmap> Cache = new();

    public static Image Create(int cornerRadius, bool insetMargin)
    {
        int r = System.Math.Max(0, cornerRadius);
        int slice = PagePlate.PaneShadowSlice(r);
        var img = new Image
        {
            Tag = r,
            NineGrid = new Thickness(slice),
            Stretch = Stretch.Fill,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = insetMargin ? new Thickness(-PagePlate.PaneShadowBleed) : new Thickness(0),
            IsHitTestVisible = false,
        };
        Sync(img);
        return img;
    }

    public static void Sync(Image shadow)
    {
        if (!PageTheme.PaneHasShadow)
        {
            shadow.Visibility = Visibility.Collapsed;
            return;
        }
        int r = shadow.Tag is int tagged ? tagged : 12;
        try
        {
            shadow.Source ??= BitmapFor(r);
            shadow.Visibility = shadow.Source != null ? Visibility.Visible : Visibility.Collapsed;
        }
        catch
        {
            shadow.Visibility = Visibility.Collapsed;
        }
    }

    private static WriteableBitmap? BitmapFor(int cornerRadius)
    {
        if (Cache.TryGetValue(cornerRadius, out var hit)) return hit;
        var (bgra, side, _) = PagePlate.BakePaneShadow(cornerRadius);
        var bmp = new WriteableBitmap(side, side);
        using (var st = WindowsRuntimeBufferExtensions.AsStream(bmp.PixelBuffer))
            st.Write(bgra, 0, bgra.Length);
        bmp.Invalidate();
        Cache[cornerRadius] = bmp;
        return bmp;
    }
}
