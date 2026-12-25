using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Quill.Controls;
using Quill.Services;

namespace Quill.Helpers;

/// <summary>§81: the glass a floating window is made of. The page behind the window, softened, drawn
/// towards the window's own colour (<see cref="PageTheme.GlassLook"/>) and stopped at
/// <see cref="PageTheme.GlassLimit"/>, so what is written on the window can be read over anything.
/// Windows works it out while it puts the screen together: nothing here runs per frame.
///
/// <para>The July version (branch liquid-glass, 9c376f9) asked Windows for a displacement effect,
/// which its composition engine does not take ("Unsupported effect type"), so it always fell back to
/// a plain acrylic without saying so. The edge is a picture here (<see cref="GlassRim"/>).</para></summary>
public sealed class GlassBrush : XamlCompositionBrushBase
{
    /// <summary>How soft the page is behind the glass: shapes are still shapes, lines no longer read
    /// as writing.</summary>
    private const float Soft = 7f;

    private CompositionBackdropBrush? _behind;
    private CompositionColorBrush? _limit;
    private bool _connected;

    protected override void OnConnected()
    {
        _connected = true;
        Build();
    }

    protected override void OnDisconnected()
    {
        _connected = false;
        var b = CompositionBrush;
        CompositionBrush = null;
        b?.Dispose();
        _behind?.Dispose();
        _limit?.Dispose();
        _behind = null;
        _limit = null;
    }

    /// <summary>The page took another colour.</summary>
    public void Follow()
    {
        FallbackColor = PageTheme.PaneFill;
        if (_connected) Build();
    }

    private void Build()
    {
        try
        {
            var c = CompositionTarget.GetCompositorForCurrentThread();
            var m = PageTheme.GlassLook;
            var toned = new ColorMatrixEffect
            {
                Source = new GaussianBlurEffect
                {
                    Source = new CompositionEffectSourceParameter("behind"),
                    BlurAmount = Soft,
                    BorderMode = EffectBorderMode.Hard,
                    Optimization = EffectOptimization.Balanced,
                },
                // a column for each channel that comes out
                ColorMatrix = new Matrix5x4
                {
                    M11 = m[0], M21 = m[1], M31 = m[2], M51 = m[3],
                    M12 = m[4], M22 = m[5], M32 = m[6], M52 = m[7],
                    M13 = m[8], M23 = m[9], M33 = m[10], M53 = m[11],
                    M54 = 1,
                },
                ClampOutput = true,
            };
            var held = new BlendEffect
            {
                Mode = PageTheme.PaneIsDark ? BlendEffectMode.Darken : BlendEffectMode.Lighten,
                Background = toned,
                Foreground = new CompositionEffectSourceParameter("limit"),
            };
            var brush = c.CreateEffectFactory(held).CreateBrush();
            _behind ??= c.CreateBackdropBrush();
            _limit ??= c.CreateColorBrush();
            _limit.Color = PageTheme.GlassLimit;
            brush.SetSourceParameter("behind", _behind);
            brush.SetSourceParameter("limit", _limit);
            var old = CompositionBrush;
            CompositionBrush = brush;
            old?.Dispose();
        }
        catch
        {
            // no brush: XAML paints FallbackColor, the solid window of before
            CompositionBrush = null;
        }
    }
}

/// <summary>§81: the light on the glass's edge: a still picture, made once for each kind of page and
/// each screen scale and stretched between its corners like <see cref="PaneShadow"/>'s.</summary>
internal static class GlassRim
{
    private static readonly Dictionary<(GlassEdge.Ground On, int Percent), WriteableBitmap> Cache = new();

    public static Image Create() => new()
    {
        Stretch = Stretch.Fill,
        IsHitTestVisible = false,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
        Visibility = Visibility.Collapsed,
    };

    /// <summary>The picture has one pixel for each pixel of the screen, so it is laid out that much
    /// larger and scaled back.</summary>
    public static void Place(Image rim, double width, double height, double scale)
    {
        if (!(width >= 2 * GlassEdge.Slice) || !(height >= 2 * GlassEdge.Slice) || !(scale > 0)) { rim.Visibility = Visibility.Collapsed; return; }
        try
        {
            var on = GlassEdge.On(PageTheme.Lightness(PageTheme.PaneFill), PageTheme.PaneIsDark);
            var key = (on, (int)Math.Round(scale * 100));
            if (!Cache.TryGetValue(key, out var bmp))
            {
                var (bgra, side) = GlassEdge.Bake(scale, on);
                bmp = new WriteableBitmap(side, side);
                using (var st = bmp.PixelBuffer.AsStream()) st.Write(bgra, 0, bgra.Length);
                bmp.Invalidate();
                Cache[key] = bmp;
            }
            if (!ReferenceEquals(rim.Source, bmp))
            {
                rim.Source = bmp;
                rim.NineGrid = new Thickness(GlassEdge.SlicePixels(scale));
                rim.RenderTransform = new ScaleTransform { ScaleX = 1 / scale, ScaleY = 1 / scale };
            }
            rim.Width = width * scale;
            rim.Height = height * scale;
            rim.Visibility = Visibility.Visible;
        }
        catch { rim.Visibility = Visibility.Collapsed; }
    }
}

/// <summary>§81: whether Windows wants see-through surfaces. Off with "Transparency effects", in a
/// contrast theme and while the energy saver is on; the windows are then solid, as before.</summary>
internal static class GlassPolicy
{
    private static Windows.UI.ViewManagement.UISettings? _ui;
    private static Windows.UI.ViewManagement.AccessibilitySettings? _contrast;
    private static DispatcherQueue? _queue;

    /// <summary>Called by the first floating window, on the UI thread.</summary>
    public static void Start()
    {
        if (_queue != null) return;
        _queue = DispatcherQueue.GetForCurrentThread();
        try
        {
            _ui = new Windows.UI.ViewManagement.UISettings();
            _ui.AdvancedEffectsEnabledChanged += (_, _) => Later();
            // a contrast theme moves Windows' colours, and this is the event a desktop app gets
            _ui.ColorValuesChanged += (_, _) => Later();
        }
        catch { }
        try { _contrast = new Windows.UI.ViewManagement.AccessibilitySettings(); } catch { }
        try { Microsoft.Windows.System.Power.PowerManager.EnergySaverStatusChanged += (_, _) => Later(); } catch { }
        PageTheme.SetGlass(Wanted());
    }

    private static void Later() => _queue?.TryEnqueue(() => PageTheme.SetGlass(Wanted()));

    private static bool Wanted()
    {
        try { if (_ui is { AdvancedEffectsEnabled: false }) return false; } catch { }
        try { if (_contrast is { HighContrast: true }) return false; } catch { }
        try
        {
            if (Microsoft.Windows.System.Power.PowerManager.EnergySaverStatus == Microsoft.Windows.System.Power.EnergySaverStatus.On) return false;
        }
        catch { }
        return true;
    }
}
