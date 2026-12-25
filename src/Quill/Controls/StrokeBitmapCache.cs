using System.Diagnostics;
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI;
using Quill.Models;
using Windows.Foundation;
using Windows.UI;

namespace Quill.Controls;

/// <summary>
/// Per-stroke <see cref="CanvasRenderTarget"/> bitmap cache with a 96 MB LRU cap and
/// pan/zoom level-of-detail gating, paired with <see cref="WetStampBuffer"/> for
/// incremental wet-stroke stamping (CONCEPTS-REF 63).
/// </summary>
public sealed class StrokeBitmapCache : IDisposable
{
    public const long DefaultMaxBytes = 96L * 1024 * 1024;
    public const float LodMinRatio = 0.72f;
    public const float LodMaxRatio = 1.38f;
    public const double DefaultBakeBudgetMs = 3.5;
    public const double PanBakeBudgetMs = 1.5;
    public const int DefaultMaxBakesPerFrame = 4;
    public const int PanMaxBakesPerFrame = 1;
    private const int MaxBitmapSidePx = 2048;

    private readonly long _maxBytes;
    private readonly Dictionary<Guid, LinkedListNode<CacheEntry>> _map = new();
    private readonly LinkedList<CacheEntry> _lru = new();
    private CanvasDevice? _device;
    private bool _frameBudgetActive;
    private long _frameBakeBudgetTicks;
    private long _frameBakeElapsedTicks;
    private int _frameMaxBakes = int.MaxValue;
    private int _frameEvictions;

    public StrokeBitmapCache(long maxBytes = DefaultMaxBytes)
    {
        _maxBytes = Math.Max(4L * 1024 * 1024, maxBytes);
    }

    private float _displayScale = 1f;

    /// <summary>The thin writing pens among the stamped ones: Ballpoint, which used to be a clean line, and the two
    /// mechanical pencils. Made at the page's size and enlarged by a sharp screen they would look out of focus beside
    /// the pens drawn as lines, so they are made at the screen's size (CONCEPTS-REF 75).</summary>
    internal static bool IsFine(PenType pen) => pen is PenType.Ballpoint or PenType.Pencil1 or PenType.Pencil2;

    /// <summary>Screen pixels per page unit at 100% zoom, for the pens of <see cref="IsFine"/>.</summary>
    public float DisplayScale
    {
        get => _displayScale;
        set
        {
            float v = float.IsFinite(value) ? Math.Clamp(value, 1f, 3f) : 1f;
            if (Math.Abs(v - _displayScale) < 0.01f) return;
            _displayScale = v;
            Clear();
        }
    }

    private const double SharpMaxPixels = 1.5e6;

    /// <summary>How much finer than the zoom a stroke is baked. A long line stays at the plain size, so that a few
    /// of them cannot fill the cache.</summary>
    private float SharpFactor(PenType pen, double pixels)
    {
        if (_displayScale <= 1f || !IsFine(pen)) return 1f;
        return (float)Math.Clamp(Math.Sqrt(SharpMaxPixels / Math.Max(1.0, pixels)), 1.0, _displayScale);
    }

    public long MaxBytes => _maxBytes;
    public long CurrentBytes { get; private set; }
    public int EntryCount => _map.Count;

    public long TotalBakes { get; private set; }
    public long TotalBlits { get; private set; }
    public long TotalEvictions { get; private set; }
    public int LastFrameStamps { get; private set; }
    public int LastFrameSprites { get; private set; }
    public int LastFrameBakes { get; private set; }
    public int LastFrameDirectDraws { get; private set; }
    public bool HasPendingBakes { get; private set; }
    public bool HitCapThisFrame { get; private set; }
    public bool HasFastPreviewThisFrame { get; private set; }

    public void BeginFrame(double bakeBudgetMs = DefaultBakeBudgetMs, int maxBakesPerFrame = DefaultMaxBakesPerFrame)
    {
        LastFrameStamps = 0;
        LastFrameSprites = 0;
        LastFrameBakes = 0;
        LastFrameDirectDraws = 0;
        HasPendingBakes = false;
        HitCapThisFrame = false;
        HasFastPreviewThisFrame = false;
        _frameEvictions = 0;
        if (double.IsFinite(bakeBudgetMs) && bakeBudgetMs > 0.0)
        {
            _frameBudgetActive = true;
            _frameBakeBudgetTicks = Math.Max(1L, (long)(bakeBudgetMs * Stopwatch.Frequency / 1000.0));
            _frameBakeElapsedTicks = 0;
            _frameMaxBakes = maxBakesPerFrame > 0 ? maxBakesPerFrame : int.MaxValue;
        }
        else
        {
            _frameBudgetActive = false;
            _frameBakeBudgetTicks = long.MaxValue;
            _frameBakeElapsedTicks = 0;
            _frameMaxBakes = int.MaxValue;
        }
    }

    public void ResetFrameStats()
    {
        LastFrameStamps = 0;
        LastFrameSprites = 0;
        LastFrameBakes = 0;
        LastFrameDirectDraws = 0;
        HasPendingBakes = false;
        HitCapThisFrame = false;
        HasFastPreviewThisFrame = false;
        _frameBudgetActive = false;
        _frameBakeElapsedTicks = 0;
        _frameMaxBakes = int.MaxValue;
        _frameEvictions = 0;
    }

    public bool IsCached(Guid strokeId) => _map.ContainsKey(strokeId);

    public bool Remove(Guid strokeId)
    {
        if (!_map.TryGetValue(strokeId, out var node)) return false;
        RemoveNode(node);
        return true;
    }

    public int Prune(HashSet<Guid> liveIds)
    {
        if (_map.Count == 0) return 0;
        int removed = 0;
        var node = _lru.First;
        while (node != null)
        {
            var next = node.Next;
            if (!liveIds.Contains(node.Value.StrokeId))
            {
                RemoveNode(node);
                removed++;
            }
            node = next;
        }
        return removed;
    }

    public bool NeedsLodRefresh(float viewZoom) => NeedsLodRefresh(viewZoom, null);

    public bool NeedsLodRefresh(float viewZoom, CanvasDevice? currentDevice)
    {
        if (currentDevice != null && _device != null && !ReferenceEquals(_device, currentDevice))
        {
            Clear();
            return false;
        }
        if (_lru.Count == 0) return false;
        float z = ClampZoom(viewZoom);
        foreach (var entry in _lru)
        {
            float ratio = z / entry.RequestedZoom;
            if (ratio < LodMinRatio || ratio > LodMaxRatio)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Bakes <paramref name="s"/> into the cache at commit time (pen lift) so the
    /// next page frame blits the finished bitmap with zero stamping.
    /// </summary>
    public (int Stamps, int Sprites) WarmBake(
        ICanvasResourceCreator rc,
        PenStroke s,
        Color color,
        PenQualityLevel quality,
        float viewZoom,
        PenLook? look = null)
    {
        EnsureDevice(rc.Device);
        if (s.Points.Count == 0) return (0, 0);

        var sig = StrokeSignature.Of(s, color, quality, look);
        float reqZoom = ClampZoom(viewZoom);
        if (_map.TryGetValue(s.Id, out var existing))
        {
            float ratio = reqZoom / existing.Value.RequestedZoom;
            if (existing.Value.Signature.Equals(sig) && ratio is >= LodMinRatio and <= LodMaxRatio)
            {
                TouchNode(existing);
                return (0, 0);
            }
            RemoveNode(existing);
        }

        var (entry, stamps, sprites) = BakeEntry(rc, s, color, quality, sig, reqZoom, look);
        InsertEntry(entry);
        return (stamps, sprites);
    }

    /// <summary>
    /// Draws <paramref name="s"/> from its cached <see cref="CanvasRenderTarget"/>,
    /// baking on cache miss or (when <paramref name="isPanningOrZooming"/> is false)
    /// when zoom has drifted outside <c>[0.72x, 1.38x]</c>. During pan/zoom an
    /// already-cached stroke is always blitted scaled with zero stamping.
    /// </summary>
    public void DrawCached(
        CanvasDrawingSession ds,
        ICanvasResourceCreator rc,
        PenStroke s,
        Vector2 offset,
        Color color,
        float layerMul,
        PenQualityLevel quality,
        float viewZoom,
        bool isPanningOrZooming,
        PenLook? look = null,
        float fade = 0f,
        Color fadeTo = default)
    {
        // 76.8: fade / fadeTo pull this one drawing toward a grey while something else on the page is
        // selected. The kept picture stays in the stroke's own colour and only the copy put on the screen
        // is mixed, so a fade never throws a picture away or bakes a grey one.
        if (s.Points.Count == 0 || layerMul <= 0f) return;
        EnsureDevice(rc.Device);
        Color shown = fade <= 0f ? color : Color.FromArgb(color.A,
            (byte)Math.Clamp(color.R + (fadeTo.R - color.R) * fade, 0f, 255f),
            (byte)Math.Clamp(color.G + (fadeTo.G - color.G) * fade, 0f, 255f),
            (byte)Math.Clamp(color.B + (fadeTo.B - color.B) * fade, 0f, 255f));

        var sig = StrokeSignature.Of(s, color, quality, look);
        float reqZoom = ClampZoom(viewZoom);
        CacheEntry? entry = null;

        if (_map.TryGetValue(s.Id, out var node))
        {
            bool sigOk = node.Value.Signature.Equals(sig);
            float ratio = reqZoom / node.Value.RequestedZoom;
            bool lodOk = isPanningOrZooming || (ratio >= LodMinRatio && ratio <= LodMaxRatio);
            if (sigOk && lodOk)
            {
                TouchNode(node);
                entry = node.Value;
            }
            else if (sigOk && !CanBakeInFrame())
            {
                // Spread settled LOD re-bakes across frames under the time budget:
                // keep blitting the previous bitmap until this stroke's turn arrives.
                TouchNode(node);
                entry = node.Value;
                if (!HitCapThisFrame) HasPendingBakes = true;
            }
            else
            {
                RemoveNode(node);
                if (CanBakeInFrame())
                    entry = BakeIntoCacheTimed(rc, s, color, quality, sig, reqZoom, look);
            }
        }
        else if (CanBakeInFrame())
        {
            entry = BakeIntoCacheTimed(rc, s, color, quality, sig, reqZoom, look);
        }

        if (entry == null)
        {
            // Frame bake budget reached for uncached strokes: keep the single-band preview
            // while panning/zooming or while a follow-up bake is still queued (under the
            // 96 MB LRU cap) so settling after panning stays under budget. Once settled
            // and the LRU cap is hit (no follow-up bake will replace it), draw all three
            // bands at Fast quality so a single-band fallback never stays on screen.
            bool useFastPreview = isPanningOrZooming || !HitCapThisFrame;
            var (stamps, sprites) = useFastPreview && look == null
                ? StampRenderer.DrawDirectFastPreview(ds, rc, s, offset, s.Points.Count, shown, layerMul)
                : StampRenderer.DrawDirect(ds, rc, s, offset, s.Points.Count, shown, layerMul, PenQualityLevel.Fast, look);
            if (useFastPreview) HasFastPreviewThisFrame = true;
            LastFrameStamps += stamps;
            LastFrameSprites += sprites;
            LastFrameDirectDraws++;
            if (!HitCapThisFrame) HasPendingBakes = true;
            return;
        }

        var dst = new Rect(
            entry.WorldRect.X + offset.X,
            entry.WorldRect.Y + offset.Y,
            entry.WorldRect.Width,
            entry.WorldRect.Height);
        if (fade > 0f)
        {
            float k = 1f - Math.Clamp(fade, 0f, 1f);
            using var grey = new ColorMatrixEffect
            {
                Source = entry.Target,
                ColorMatrix = new Matrix5x4
                {
                    M11 = k, M22 = k, M33 = k, M44 = 1f,
                    M51 = fadeTo.R / 255f * (1f - k), M52 = fadeTo.G / 255f * (1f - k), M53 = fadeTo.B / 255f * (1f - k),
                },
            };
            ds.DrawImage(grey, dst, entry.SrcRect, Math.Clamp(layerMul, 0f, 1f), CanvasImageInterpolation.Linear);
        }
        else if (layerMul >= 0.999f)
            ds.DrawImage((CanvasBitmap)entry.Target, dst);
        else
            ds.DrawImage((CanvasBitmap)entry.Target, dst, entry.SrcRect, Math.Clamp(layerMul, 0f, 1f), CanvasImageInterpolation.Linear);
        TotalBlits++;
    }

    public void Clear()
    {
        foreach (var entry in _lru)
            SafeDispose(entry.Target);
        _lru.Clear();
        _map.Clear();
        CurrentBytes = 0;
        _device = null;
        HasPendingBakes = false;
        HitCapThisFrame = false;
        HasFastPreviewThisFrame = false;
    }

    public void Dispose() => Clear();

    private bool CanBakeInFrame() =>
        !_frameBudgetActive || (LastFrameBakes < _frameMaxBakes && _frameBakeElapsedTicks < _frameBakeBudgetTicks);

    private CacheEntry BakeIntoCacheTimed(
        ICanvasResourceCreator rc,
        PenStroke s,
        Color color,
        PenQualityLevel quality,
        StrokeSignature sig,
        float reqZoom,
        PenLook? look = null)
    {
        long t0 = _frameBudgetActive ? Stopwatch.GetTimestamp() : 0L;
        var (baked, stamps, sprites) = BakeEntry(rc, s, color, quality, sig, reqZoom, look);
        InsertEntry(baked);
        if (_frameBudgetActive)
            _frameBakeElapsedTicks += Math.Max(1L, Stopwatch.GetTimestamp() - t0);
        LastFrameStamps += stamps;
        LastFrameSprites += sprites;
        LastFrameBakes++;
        return baked;
    }

    private static void SafeDispose(CanvasRenderTarget? target)
    {
        if (target == null) return;
        try { target.Dispose(); } catch { }
    }

    private void EnsureDevice(CanvasDevice dev)
    {
        if (!ReferenceEquals(_device, dev))
        {
            Clear();
            _device = dev;
        }
    }

    private static float ClampZoom(float viewZoom) =>
        float.IsFinite(viewZoom) && viewZoom > 0f ? Math.Clamp(viewZoom, 0.25f, 6f) : 1f;

    private (CacheEntry Entry, int Stamps, int Sprites) BakeEntry(
        ICanvasResourceCreator rc,
        PenStroke s,
        Color color,
        PenQualityLevel quality,
        StrokeSignature sig,
        float reqZoom,
        PenLook? look = null)
    {
        s.GetBounds(out float bx0, out float by0, out float bx1, out float by1);
        float pad = StampRenderer.BakePadFor(s, look);
        double rawWx = bx0 - pad;
        double rawWy = by0 - pad;
        double rawWw = Math.Max(2.0, (bx1 - bx0) + pad * 2.0);
        double rawWh = Math.Max(2.0, (by1 - by0) + pad * 2.0);

        int maxSide = Math.Min(MaxBitmapSidePx, (int)rc.Device.MaximumBitmapSizeInPixels);
        float scale = reqZoom * SharpFactor(s.Pen, rawWw * rawWh * reqZoom * reqZoom);
        if (rawWw * scale > maxSide - 2 || rawWh * scale > maxSide - 2)
        {
            float f = (float)Math.Min((maxSide - 2) / (rawWw * scale), (maxSide - 2) / (rawWh * scale));
            scale *= f;
        }

        double wx = Math.Floor(rawWx * scale) / scale;
        double wy = Math.Floor(rawWy * scale) / scale;
        int pxW = Math.Clamp((int)Math.Ceiling((bx1 + pad - wx) * scale), 1, maxSide);
        int pxH = Math.Clamp((int)Math.Ceiling((by1 + pad - wy) * scale), 1, maxSide);
        double ww = pxW / (double)scale;
        double wh = pxH / (double)scale;

        var rt = new CanvasRenderTarget(rc, pxW, pxH, 96f);
        int stamps, sprites;
        using (var bds = rt.CreateDrawingSession())
        {
            bds.Clear(Colors.Transparent);
            bds.Transform = Matrix3x2.CreateTranslation((float)-wx, (float)-wy) *
                            Matrix3x2.CreateScale(scale);
            (stamps, sprites) = StampRenderer.DrawDirect(
                bds, rc, s, Vector2.Zero, s.Points.Count, color, 1f, quality, look);
        }

        TotalBakes++;
        long bytes = (long)pxW * pxH * 4L;
        var entry = new CacheEntry(
            s.Id,
            sig,
            rt,
            new Rect(wx, wy, ww, wh),
            new Rect(0, 0, pxW, pxH),
            reqZoom,
            bytes);
        return (entry, stamps, sprites);
    }

    private void InsertEntry(CacheEntry entry)
    {
        while (CurrentBytes + entry.ByteSize > _maxBytes && _lru.Last != null)
        {
            RemoveNode(_lru.Last);
            TotalEvictions++;
            _frameEvictions++;
            HitCapThisFrame = true;
        }
        var node = _lru.AddFirst(entry);
        _map[entry.StrokeId] = node;
        CurrentBytes += entry.ByteSize;
    }

    private void TouchNode(LinkedListNode<CacheEntry> node)
    {
        if (!ReferenceEquals(node, _lru.First))
        {
            _lru.Remove(node);
            _lru.AddFirst(node);
        }
    }

    private void RemoveNode(LinkedListNode<CacheEntry> node)
    {
        _map.Remove(node.Value.StrokeId);
        _lru.Remove(node);
        CurrentBytes -= node.Value.ByteSize;
        SafeDispose(node.Value.Target);
    }

    private sealed record CacheEntry(
        Guid StrokeId,
        StrokeSignature Signature,
        CanvasRenderTarget Target,
        Rect WorldRect,
        Rect SrcRect,
        float RequestedZoom,
        long ByteSize);

    private readonly record struct StrokeSignature(
        int PointCount,
        int FirstXBits,
        int FirstYBits,
        int LastXBits,
        int LastYBits,
        PenType Pen,
        int SizeBits,
        int SensBits,
        int OpacityBits,
        uint ColorArgb,
        int Rv,
        int Seed,
        int ArcStartBits,
        int CurveHash,
        PenQualityLevel Quality,
        PenLook? Look)
    {
        public static StrokeSignature Of(PenStroke s, Color color, PenQualityLevel quality, PenLook? look = null)
        {
            int n = s.Points.Count;
            var first = n > 0 ? s.Points[0] : new StrokePoint();
            var last = n > 0 ? s.Points[n - 1] : new StrokePoint();
            int curve = 17;
            if (s.PressureCurve != null)
            {
                for (int i = 0; i < s.PressureCurve.Count; i++)
                    curve = curve * 31 + BitConverter.SingleToInt32Bits(s.PressureCurve[i]);
            }
            uint argb = ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
            return new StrokeSignature(
                n,
                BitConverter.SingleToInt32Bits(first.X),
                BitConverter.SingleToInt32Bits(first.Y),
                BitConverter.SingleToInt32Bits(last.X),
                BitConverter.SingleToInt32Bits(last.Y),
                s.Pen,
                BitConverter.SingleToInt32Bits(s.Size),
                BitConverter.SingleToInt32Bits(s.Sens),
                BitConverter.SingleToInt32Bits(s.Opacity ?? 1f),
                argb,
                s.Rv,
                s.Seed,
                BitConverter.SingleToInt32Bits(s.ArcStart),
                curve,
                quality,
                look);
        }
    }
}

/// <summary>
/// Incremental wet-stroke tile accumulator: stamps ONLY newly appended points each
/// frame into pooled 512x512 <see cref="CanvasRenderTarget"/> tiles, keeping wet
/// drawing cost constant (<c>&lt; 1 ms</c>) regardless of total stroke length.
/// For looks with a world-locked grain mask (<see cref="GrainSpec.Mask"/>), tiles
/// accumulate unmasked sprites per pressure band and composite through the page's
/// shared <see cref="GrainField"/> masks on draw so the wet stroke matches the
/// committed bake pixel-for-pixel with no pop on pen lift.
/// </summary>
public sealed class WetStampBuffer : IDisposable
{
    private const int TilePx = 512;
    private const int MaxActiveTiles = 32;
    private const int MaxPooledTargets = 24;
    private const float MinBakeScale = 0.0625f;

    private readonly Dictionary<(int Tx, int Ty), WetTile> _tiles = new();
    private readonly Stack<CanvasRenderTarget> _pool = new();
    private readonly List<StampRenderer.SpriteCmd> _newSprites = new(128);
    private readonly List<StampRenderer.SpriteCmd> _overflowSprites = new();
    private CanvasDevice? _device;

    private int _stampedPoints;
    private float _accumArc;
    private int _activeSeed;
    private PenType _activePen;
    private float _activeArcStart;
    private GrainSpec? _activeGrain;
    private bool _activeStraightTint;
    private PenLook? _activeLook;
    private float _bakeScale = 1f;
    private Vector2 _originWorld;
    private bool _hasOrigin;
    private int _markerFrom;                    // first point of the marker piece still growing
    private bool _markerTooBig;                 // the stroke outgrew the tiles: draw it whole instead
    private CanvasRenderTarget? _markerWork;    // one tile-sized scratch target for marker pieces

    /// <summary>Tiles of these looks hold an inverted mask (white = no ink) that is coloured in once, into Band0.</summary>
    private bool MaskTiles => _activeLook is WatercolorLook or MarkerLook;

    /// <summary>As <see cref="StrokeBitmapCache.DisplayScale"/>, so that a fine pen is as sharp live as saved.</summary>
    public float DisplayScale { get; set; } = 1f;

    public int StampedPoints => _stampedPoints;
    public int ActiveTileCount => _tiles.Count;
    public float BakeScale => _bakeScale;
    public int CoarsenCount { get; private set; }
    public int OverflowSpriteCount => _overflowSprites.Count;
    public int DroppedSpriteCount { get; private set; }

    public (int NewStamps, int NewSprites) DrawIncremental(
        CanvasDrawingSession ds,
        ICanvasResourceCreator rc,
        PenStroke wetStroke,
        Color color,
        PenQualityLevel quality,
        float viewZoom,
        PenLook? look = null)
    {
        EnsureDevice(rc.Device);
        var pts = wetStroke.Points;
        int n = pts.Count;
        if (n == 0) return (0, 0);

        var resolvedLook = look != null && look.Pen == wetStroke.Pen ? look : PenLooks.Default(wetStroke.Pen);
        if (n == 1 || (resolvedLook is MarkerLook && n <= StampRenderer.MarkerChunk))
        {
            // Single-point press before movement begins: draw tap preview directly;
            // segment stamping begins as soon as the second point arrives and fixes tangent.
            // A short marker stroke is one small outline: drawing it whole is the cheapest way.
            return StampRenderer.DrawDirect(ds, rc, wetStroke, Vector2.Zero, n, color, 1f, quality, resolvedLook);
        }

        if (!_hasOrigin || wetStroke.Seed != _activeSeed || wetStroke.Pen != _activePen ||
            wetStroke.ArcStart != _activeArcStart || !ReferenceEquals(resolvedLook, _activeLook) || n < _stampedPoints)
        {
            Reset();
            _activeSeed = wetStroke.Seed;
            _activePen = wetStroke.Pen;
            _activeArcStart = wetStroke.ArcStart;
            _activeLook = resolvedLook;
            _activeGrain = resolvedLook is not WatercolorLook && resolvedLook?.Grain is { Mask: true } g ? g : null;
            _activeStraightTint = resolvedLook?.StraightTint ?? false;
            float screen = StrokeBitmapCache.IsFine(wetStroke.Pen) && float.IsFinite(DisplayScale) ? Math.Clamp(DisplayScale, 1f, 3f) : 1f;
            _bakeScale = float.IsFinite(viewZoom) && viewZoom > 0f ? Math.Clamp(viewZoom * screen, 0.5f, 4f) : 1f;
            _originWorld = new Vector2(
                MathF.Floor(pts[0].X * _bakeScale) / _bakeScale,
                MathF.Floor(pts[0].Y * _bakeScale) / _bakeScale);
            _hasOrigin = true;
            _accumArc = wetStroke.ArcStart;
            _stampedPoints = 1;
        }

        int newStamps = 0;
        int newSprites = 0;

        if (resolvedLook is MarkerLook markerLook)
            return DrawMarkerTiles(ds, rc, wetStroke, n, color, quality, markerLook);

        if (n > _stampedPoints)
        {
            _newSprites.Clear();
            (newStamps, newSprites, _accumArc) = StampRenderer.CollectSprites(
                wetStroke, Vector2.Zero, _stampedPoints, n, _accumArc, color, 1f, quality, _newSprites, resolvedLook);
            _stampedPoints = n;

            if (_newSprites.Count > 0)
                StampSpritesIntoTiles(rc, _newSprites);
        }

        if (resolvedLook is WatercolorLook wcLook)
        {
            float op = Math.Clamp(wetStroke.Opacity ?? 1f, 0.02f, 1f) * (color.A / 255f);
            foreach (var tile in _tiles.Values)
            {
                if (tile.Target == null) continue;
                if (tile.WaterDirty || tile.Band0 == null)
                {
                    tile.Band0 ??= RentClearTarget(rc);
                    using var cds = tile.Band0.CreateDrawingSession();
                    cds.Clear(Colors.Transparent);
                    // Only run the wet-fringe effect over the tile's inked pixel sub-rect
                    float tw = (float)tile.WorldRect.Width;
                    float th = (float)tile.WorldRect.Height;
                    int px0 = Math.Clamp((int)MathF.Floor((tile.InkMinX - (float)tile.WorldRect.X) * _bakeScale) - 2, 0, TilePx - 1);
                    int py0 = Math.Clamp((int)MathF.Floor((tile.InkMinY - (float)tile.WorldRect.Y) * _bakeScale) - 2, 0, TilePx - 1);
                    int px1 = Math.Clamp((int)MathF.Ceiling((tile.InkMaxX - (float)tile.WorldRect.X) * _bakeScale) + 2, px0 + 1, TilePx);
                    int py1 = Math.Clamp((int)MathF.Ceiling((tile.InkMaxY - (float)tile.WorldRect.Y) * _bakeScale) + 2, py0 + 1, TilePx);
                    var subPx = new Rect(px0, py0, px1 - px0, py1 - py0);
                    if (wcLook.Grain is { Mask: true })
                    {
                        // Align world-locked grain mask with tile world origin
                        cds.Transform = Matrix3x2.CreateTranslation((float)-tile.WorldRect.X, (float)-tile.WorldRect.Y) *
                                        Matrix3x2.CreateScale(_bakeScale);
                        var subWorld = new Rect(
                            tile.WorldRect.X + px0 / (double)_bakeScale,
                            tile.WorldRect.Y + py0 / (double)_bakeScale,
                            (px1 - px0) / (double)_bakeScale,
                            (py1 - py0) / (double)_bakeScale);
                        StampRenderer.CompositeWatercolorScratch(cds, rc, tile.Target, subWorld, subPx, color, op, wcLook, Vector2.Zero);
                    }
                    else
                    {
                        StampRenderer.CompositeWatercolorScratch(cds, rc, tile.Target, subPx, subPx, color, op, wcLook, Vector2.Zero);
                    }
                    tile.WaterDirty = false;
                }
                ds.DrawImage((CanvasBitmap)tile.Band0, tile.WorldRect);
            }
            return (newStamps, newSprites);
        }

        float strokeOp = resolvedLook is BrushLook br && br.StrokeOpacity < 0.999f ? br.StrokeOpacity : 1f;
        CanvasActiveLayer? opLayer = null;
        if (strokeOp < 0.999f && _tiles.Count > 0)
        {
            double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
            foreach (var tile in _tiles.Values)
            {
                var r = tile.WorldRect;
                if (r.X < x0) x0 = r.X; if (r.Y < y0) y0 = r.Y;
                if (r.X + r.Width > x1) x1 = r.X + r.Width;
                if (r.Y + r.Height > y1) y1 = r.Y + r.Height;
            }
            opLayer = ds.CreateLayer(strokeOp, new Rect(x0, y0, Math.Max(1.0, x1 - x0), Math.Max(1.0, y1 - y0)));
        }

        try
        {
            if (_activeGrain != null)
            {
                DrawMaskedTiles(ds, rc, _activeGrain);
            }
            else
            {
                foreach (var tile in _tiles.Values)
                {
                    if (tile.Target != null)
                        ds.DrawImage((CanvasBitmap)tile.Target, tile.WorldRect);
                }
            }

            if (_overflowSprites.Count > 0)
            {
                var atlas = StampRenderer.AtlasFor(rc, resolvedLook);
                if (_activeGrain != null)
                {
                    StampRenderer.DrawSpriteListMasked(ds, rc, atlas, _overflowSprites, _activeGrain, Vector2.Zero, _activeStraightTint);
                }
                else
                {
                    StampRenderer.DrawSpriteListFast(ds, atlas, _overflowSprites);
                }
            }
        }
        finally
        {
            opLayer?.Dispose();
        }

        return (newStamps, newSprites);
    }

    /// <summary>The long marker stroke: only the piece still growing is laid down again each frame, so a
    /// frame costs the same however long the stroke already is.</summary>
    private (int NewStamps, int NewSprites) DrawMarkerTiles(
        CanvasDrawingSession ds, ICanvasResourceCreator rc, PenStroke s, int n,
        Color color, PenQualityLevel quality, MarkerLook L)
    {
        int added = n - _stampedPoints;
        if (added > 0 && !_markerTooBig)
        {
            while (true)
            {
                var (last, next) = StampRenderer.MarkerPiece(_markerFrom, n);
                if (!AddMarkerPieceToTiles(rc, s, _markerFrom, last, quality, L)) { _markerTooBig = true; break; }
                if (next >= n) break;
                _markerFrom = next;
            }
        }
        _stampedPoints = n;
        if (_markerTooBig)
            return StampRenderer.DrawDirect(ds, rc, s, Vector2.Zero, n, color, 1f, quality, L);

        float op = StampRenderer.MarkerOpacity(s, color, 1f, L);
        foreach (var tile in _tiles.Values)
        {
            if (tile.Target == null) continue;
            if (tile.WaterDirty || tile.Band0 == null)
            {
                tile.Band0 ??= RentClearTarget(rc);
                using var cds = tile.Band0.CreateDrawingSession();
                cds.Clear(Colors.Transparent);
                var all = new Rect(0, 0, TilePx, TilePx);
                StampRenderer.CompositeMarkerMask(cds, tile.Target, all, all, color, op);
                tile.WaterDirty = false;
            }
            ds.DrawImage((CanvasBitmap)tile.Band0, tile.WorldRect);
        }
        return (added, added);
    }

    private bool AddMarkerPieceToTiles(
        ICanvasResourceCreator rc, PenStroke s, int first, int last, PenQualityLevel quality, MarkerLook L)
    {
        var pts = s.Points;
        float pad = StampRenderer.BakePadFor(s, L);
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        for (int i = first; i <= last; i++)
        {
            minX = MathF.Min(minX, pts[i].X); maxX = MathF.Max(maxX, pts[i].X);
            minY = MathF.Min(minY, pts[i].Y); maxY = MathF.Max(maxY, pts[i].Y);
        }

        bool Touches(float x0, float y0, float x1, float y1)
        {
            for (int i = first; i <= last; i++)
            {
                var a = pts[Math.Max(first, i - 1)];
                var b = pts[i];
                if (MathF.Max(a.X, b.X) + pad >= x0 && MathF.Min(a.X, b.X) - pad <= x1 &&
                    MathF.Max(a.Y, b.Y) + pad >= y0 && MathF.Min(a.Y, b.Y) - pad <= y1)
                    return true;
            }
            return false;
        }

        var wanted = new List<(int Tx, int Ty)>();
        float tileWorld;
        while (true)
        {
            tileWorld = TilePx / _bakeScale;
            wanted.Clear();
            int tx0 = (int)MathF.Floor((minX - pad - _originWorld.X) / tileWorld), tx1 = (int)MathF.Floor((maxX + pad - _originWorld.X) / tileWorld);
            int ty0 = (int)MathF.Floor((minY - pad - _originWorld.Y) / tileWorld), ty1 = (int)MathF.Floor((maxY + pad - _originWorld.Y) / tileWorld);
            int missing = 0;
            for (int ty = ty0; ty <= ty1 && missing <= MaxActiveTiles; ty++)
                for (int tx = tx0; tx <= tx1 && missing <= MaxActiveTiles; tx++)
                {
                    float wx = _originWorld.X + tx * tileWorld, wy = _originWorld.Y + ty * tileWorld;
                    if (!Touches(wx, wy, wx + tileWorld, wy + tileWorld)) continue;
                    wanted.Add((tx, ty));
                    if (!_tiles.ContainsKey((tx, ty))) missing++;
                }
            if (_tiles.Count + missing <= MaxActiveTiles) break;
            if (_bakeScale * 0.5f < MinBakeScale) return false;
            CoarsenTiles(rc);
        }

        _markerWork ??= new CanvasRenderTarget(rc, TilePx, TilePx, 96f);
        using var piece = StampRenderer.BuildMarkerRibbon(rc, s, Vector2.Zero, first, last, quality, L);
        foreach (var key in wanted)
        {
            float wx = _originWorld.X + key.Tx * tileWorld, wy = _originWorld.Y + key.Ty * tileWorld;
            if (!_tiles.TryGetValue(key, out var tile))
                _tiles[key] = tile = new WetTile(new Rect(wx, wy, tileWorld, tileWorld));
            tile.Target ??= RentClearTarget(rc, clearWhite: true);
            StampRenderer.AddMarkerPiece(tile.Target, _markerWork,
                Matrix3x2.CreateTranslation(-wx, -wy) * Matrix3x2.CreateScale(_bakeScale), piece, L);
            tile.WaterDirty = true;
        }
        return true;
    }

    private void DrawMaskedTiles(CanvasDrawingSession ds, ICanvasResourceCreator rc, GrainSpec grain)
    {
        if (_tiles.Count == 0) return;

        Span<bool> hasBand = stackalloc bool[3];
        Span<double> minX = stackalloc double[3];
        Span<double> minY = stackalloc double[3];
        Span<double> maxX = stackalloc double[3];
        Span<double> maxY = stackalloc double[3];
        for (int b = 0; b < 3; b++)
        {
            minX[b] = double.MaxValue; minY[b] = double.MaxValue;
            maxX[b] = double.MinValue; maxY[b] = double.MinValue;
        }
        bool hasUnmasked = false;

        foreach (var tile in _tiles.Values)
        {
            var r = tile.WorldRect;
            for (int b = 0; b < 3; b++)
            {
                if (tile.GetBand(b) == null) continue;
                hasBand[b] = true;
                if (r.X < minX[b]) minX[b] = r.X;
                if (r.Y < minY[b]) minY[b] = r.Y;
                if (r.X + r.Width > maxX[b]) maxX[b] = r.X + r.Width;
                if (r.Y + r.Height > maxY[b]) maxY[b] = r.Y + r.Height;
            }
            if (tile.Unmasked != null) hasUnmasked = true;
        }

        if (hasBand[0] || hasBand[1] || hasBand[2])
        {
            var brushes = GrainField.GetDefaultBrushes(rc, grain);
            for (int b = 0; b < 3; b++)
            {
                if (!hasBand[b]) continue;
                var clipRect = new Rect(minX[b], minY[b],
                    Math.Max(1.0, maxX[b] - minX[b]),
                    Math.Max(1.0, maxY[b] - minY[b]));
                using var layer = ds.CreateLayer(brushes[b], clipRect);
                foreach (var tile in _tiles.Values)
                {
                    var rt = tile.GetBand(b);
                    if (rt != null)
                        ds.DrawImage((CanvasBitmap)rt, tile.WorldRect);
                }
            }
        }

        if (hasUnmasked)
        {
            foreach (var tile in _tiles.Values)
            {
                if (tile.Unmasked != null)
                    ds.DrawImage((CanvasBitmap)tile.Unmasked, tile.WorldRect);
            }
        }
    }

    public void Reset()
    {
        foreach (var tile in _tiles.Values)
            ReleaseTileTargets(tile, toPool: true);
        _tiles.Clear();
        _newSprites.Clear();
        _overflowSprites.Clear();
        _stampedPoints = 0;
        _markerFrom = 0;
        _markerTooBig = false;
        _accumArc = 0f;
        _activeArcStart = 0f;
        _activeGrain = null;
        _activeStraightTint = false;
        _activeLook = null;
        _hasOrigin = false;
        CoarsenCount = 0;
        DroppedSpriteCount = 0;
    }

    public void Dispose()
    {
        SafeDispose(_markerWork);
        _markerWork = null;
        _markerFrom = 0;
        _markerTooBig = false;
        foreach (var tile in _tiles.Values)
            ReleaseTileTargets(tile, toPool: false);
        _tiles.Clear();
        while (_pool.Count > 0)
            SafeDispose(_pool.Pop());
        _newSprites.Clear();
        _overflowSprites.Clear();
        _stampedPoints = 0;
        _accumArc = 0f;
        _activeArcStart = 0f;
        _activeGrain = null;
        _activeStraightTint = false;
        _activeLook = null;
        _hasOrigin = false;
        _device = null;
        CoarsenCount = 0;
        DroppedSpriteCount = 0;
    }

    private void ReleaseTileTargets(WetTile tile, bool toPool)
    {
        void Drop(CanvasRenderTarget? rt)
        {
            if (rt == null) return;
            if (toPool && _pool.Count < MaxPooledTargets) _pool.Push(rt);
            else SafeDispose(rt);
        }
        Drop(tile.Target);
        Drop(tile.Band0);
        Drop(tile.Band1);
        Drop(tile.Band2);
        Drop(tile.Unmasked);
        tile.Target = tile.Band0 = tile.Band1 = tile.Band2 = tile.Unmasked = null;
    }

    private CanvasRenderTarget RentClearTarget(ICanvasResourceCreator rc, bool clearWhite = false)
    {
        var rt = _pool.Count > 0 ? _pool.Pop() : new CanvasRenderTarget(rc, TilePx, TilePx, 96f);
        using var clearDs = rt.CreateDrawingSession();
        clearDs.Clear(clearWhite ? Colors.White : Colors.Transparent);
        return rt;
    }

    private static void SafeDispose(CanvasRenderTarget? target)
    {
        if (target == null) return;
        try { target.Dispose(); } catch { }
    }

    private void EnsureDevice(CanvasDevice dev)
    {
        if (!ReferenceEquals(_device, dev))
        {
            Dispose();
            _device = dev;
        }
    }

    private void StampSpritesIntoTiles(ICanvasResourceCreator rc, List<StampRenderer.SpriteCmd> sprites)
    {
        float minX = float.MaxValue, minY = float.MaxValue;
        float maxX = float.MinValue, maxY = float.MinValue;
        for (int i = 0; i < sprites.Count; i++)
        {
            var sp = sprites[i];
            float r = StampRenderer.EffectiveRadius(in sp);
            if (sp.Position.X - r < minX) minX = sp.Position.X - r;
            if (sp.Position.Y - r < minY) minY = sp.Position.Y - r;
            if (sp.Position.X + r > maxX) maxX = sp.Position.X + r;
            if (sp.Position.Y + r > maxY) maxY = sp.Position.Y + r;
        }

        // If new sprites would push active tiles past MaxActiveTiles, halve _bakeScale
        // and GPU-downsample existing tiles 2x2 so the full wet stroke keeps drawing
        // incrementally with zero dropped stamps and bounded VRAM.
        float tileWorld;
        int tx0, ty0, tx1, ty1;
        while (true)
        {
            tileWorld = TilePx / _bakeScale;
            float invTileWorld = 1f / tileWorld;
            tx0 = (int)MathF.Floor((minX - _originWorld.X) * invTileWorld);
            ty0 = (int)MathF.Floor((minY - _originWorld.Y) * invTileWorld);
            tx1 = (int)MathF.Floor((maxX - _originWorld.X) * invTileWorld);
            ty1 = (int)MathF.Floor((maxY - _originWorld.Y) * invTileWorld);

            int missingNeeded = CountMissingTiles(sprites, tx0, ty0, tx1, ty1, tileWorld);
            if (_tiles.Count + missingNeeded <= MaxActiveTiles || _bakeScale * 0.5f < MinBakeScale)
                break;

            CoarsenTiles(rc);
        }

        var atlas = StampRenderer.AtlasFor(rc, _activeLook);
        bool anyUnallocated = false;
        bool masked = _activeGrain != null;
        bool isWatercolor = _activeLook is WatercolorLook;

        for (int ty = ty0; ty <= ty1; ty++)
        {
            for (int tx = tx0; tx <= tx1; tx++)
            {
                float wx = _originWorld.X + tx * tileWorld;
                float wy = _originWorld.Y + ty * tileWorld;
                float wx1 = wx + tileWorld;
                float wy1 = wy + tileWorld;

                if (!TileIntersectsAny(sprites, wx, wy, wx1, wy1)) continue;

                if (!_tiles.TryGetValue((tx, ty), out var tile))
                {
                    if (_tiles.Count >= MaxActiveTiles)
                    {
                        anyUnallocated = true;
                        continue;
                    }
                    tile = new WetTile(new Rect(wx, wy, tileWorld, tileWorld));
                    if (!masked) tile.Target = RentClearTarget(rc, clearWhite: isWatercolor);
                    _tiles[(tx, ty)] = tile;
                }

                var tileXf = Matrix3x2.CreateTranslation(-wx, -wy) * Matrix3x2.CreateScale(_bakeScale);

                if (isWatercolor)
                {
                    tile.Target ??= RentClearTarget(rc, clearWhite: true);
                    using var tds = tile.Target.CreateDrawingSession();
                    tds.Transform = tileXf;
                    StampRenderer.DrawWatercolorSubsetMin(tds, atlas, sprites, wx, wy, wx1, wy1);
                    for (int i = 0; i < sprites.Count; i++)
                    {
                        var sp = sprites[i];
                        float r = StampRenderer.EffectiveRadius(in sp);
                        if (sp.Position.X + r < wx || sp.Position.X - r > wx1 ||
                            sp.Position.Y + r < wy || sp.Position.Y - r > wy1)
                            continue;
                        if (sp.Position.X - r < tile.InkMinX) tile.InkMinX = sp.Position.X - r;
                        if (sp.Position.Y - r < tile.InkMinY) tile.InkMinY = sp.Position.Y - r;
                        if (sp.Position.X + r > tile.InkMaxX) tile.InkMaxX = sp.Position.X + r;
                        if (sp.Position.Y + r > tile.InkMaxY) tile.InkMaxY = sp.Position.Y + r;
                    }
                    tile.WaterDirty = true;
                }
                else if (!masked)
                {
                    tile.Target ??= RentClearTarget(rc);
                    using var tds = tile.Target.CreateDrawingSession();
                    tds.Transform = tileXf;
                    StampRenderer.DrawSpriteSubsetFast(tds, atlas, sprites, wx, wy, wx1, wy1,
                        band: -1, unmaskedOnly: false, straightTint: _activeStraightTint);
                }
                else
                {
                    bool need0 = false, need1 = false, need2 = false;
                    bool needUnmasked = false;
                    for (int i = 0; i < sprites.Count; i++)
                    {
                        var sp = sprites[i];
                        float r = StampRenderer.EffectiveRadius(in sp);
                        if (sp.Position.X + r < wx || sp.Position.X - r > wx1 ||
                            sp.Position.Y + r < wy || sp.Position.Y - r > wy1)
                            continue;
                        if (sp.Unmasked) { needUnmasked = true; continue; }
                        float u = Math.Clamp(sp.Pressure, 0f, 1f) * 2f;
                        if (1f - u > 0.002f) need0 = true;
                        if (1f - MathF.Abs(u - 1f) > 0.002f) need1 = true;
                        if (u - 1f > 0.002f) need2 = true;
                    }

                    for (int b = 0; b < 3; b++)
                    {
                        if ((b == 0 && !need0) || (b == 1 && !need1) || (b == 2 && !need2)) continue;
                        var rt = tile.GetBand(b);
                        if (rt == null)
                        {
                            rt = RentClearTarget(rc);
                            tile.SetBand(b, rt);
                        }
                        using var tds = rt.CreateDrawingSession();
                        tds.Transform = tileXf;
                        StampRenderer.DrawSpriteSubsetFast(tds, atlas, sprites, wx, wy, wx1, wy1,
                            band: b, unmaskedOnly: false, straightTint: _activeStraightTint);
                    }

                    if (needUnmasked)
                    {
                        tile.Unmasked ??= RentClearTarget(rc);
                        using var tds = tile.Unmasked.CreateDrawingSession();
                        tds.Transform = tileXf;
                        StampRenderer.DrawSpriteSubsetFast(tds, atlas, sprites, wx, wy, wx1, wy1,
                            band: -1, unmaskedOnly: true, straightTint: _activeStraightTint);
                    }
                }
            }
        }

        // Ultimate safety net (only reachable past MinBakeScale, > 262k world units):
        // render sprites whose home tile was not allocated via direct sprite batch
        // so stamps are never silently discarded.
        if (anyUnallocated)
        {
            float invTileWorld = 1f / tileWorld;
            for (int i = 0; i < sprites.Count; i++)
            {
                var sp = sprites[i];
                int htx = (int)MathF.Floor((sp.Position.X - _originWorld.X) * invTileWorld);
                int hty = (int)MathF.Floor((sp.Position.Y - _originWorld.Y) * invTileWorld);
                if (!_tiles.ContainsKey((htx, hty)))
                    _overflowSprites.Add(sp);
            }
        }
    }

    private int CountMissingTiles(
        List<StampRenderer.SpriteCmd> sprites,
        int tx0, int ty0, int tx1, int ty1, float tileWorld)
    {
        int missing = 0;
        for (int ty = ty0; ty <= ty1; ty++)
        {
            float wy = _originWorld.Y + ty * tileWorld;
            float wy1 = wy + tileWorld;
            for (int tx = tx0; tx <= tx1; tx++)
            {
                if (_tiles.ContainsKey((tx, ty))) continue;
                float wx = _originWorld.X + tx * tileWorld;
                if (TileIntersectsAny(sprites, wx, wy, wx + tileWorld, wy1))
                {
                    missing++;
                    if (_tiles.Count + missing > MaxActiveTiles) return missing;
                }
            }
        }
        return missing;
    }

    private static bool TileIntersectsAny(
        List<StampRenderer.SpriteCmd> sprites,
        float wx, float wy, float wx1, float wy1)
    {
        for (int i = 0; i < sprites.Count; i++)
        {
            var sp = sprites[i];
            float r = StampRenderer.EffectiveRadius(in sp);
            if (sp.Position.X + r >= wx && sp.Position.X - r <= wx1 &&
                sp.Position.Y + r >= wy && sp.Position.Y - r <= wy1)
                return true;
        }
        return false;
    }

    private void CoarsenTiles(ICanvasResourceCreator rc)
    {
        float newScale = _bakeScale * 0.5f;
        if (newScale < MinBakeScale) return;
        float newTileWorld = TilePx / newScale;

        var groups = new Dictionary<(int Tx, int Ty), List<((int Otx, int Oty) Key, WetTile Tile)>>();
        foreach (var kv in _tiles)
        {
            var nkey = (kv.Key.Tx >> 1, kv.Key.Ty >> 1);
            if (!groups.TryGetValue(nkey, out var list))
            {
                list = new List<((int, int), WetTile)>(4);
                groups[nkey] = list;
            }
            list.Add((kv.Key, kv.Value));
        }

        var newTiles = new Dictionary<(int Tx, int Ty), WetTile>(groups.Count);
        try
        {
            double half = TilePx * 0.5;
            CanvasRenderTarget? DownsampleSlot(
                (int Tx, int Ty) nkey,
                List<((int Otx, int Oty) Key, WetTile Tile)> members,
                Func<WetTile, CanvasRenderTarget?> pick)
            {
                bool any = false;
                for (int i = 0; i < members.Count; i++)
                    if (pick(members[i].Tile) != null) { any = true; break; }
                if (!any) return null;

                var rt = _pool.Count > 0 ? _pool.Pop() : new CanvasRenderTarget(rc, TilePx, TilePx, 96f);
                using var cds = rt.CreateDrawingSession();
                cds.Clear(MaskTiles ? Colors.White : Colors.Transparent);
                foreach (var (okey, oldTile) in members)
                {
                    var src = pick(oldTile);
                    if (src == null) continue;
                    int qx = okey.Otx - (nkey.Tx << 1);
                    int qy = okey.Oty - (nkey.Ty << 1);
                    cds.DrawImage((CanvasBitmap)src, new Rect(qx * half, qy * half, half, half));
                }
                return rt;
            }

            foreach (var (nkey, members) in groups)
            {
                float nwx = _originWorld.X + nkey.Tx * newTileWorld;
                float nwy = _originWorld.Y + nkey.Ty * newTileWorld;
                var nt = new WetTile(new Rect(nwx, nwy, newTileWorld, newTileWorld))
                {
                    Target = DownsampleSlot(nkey, members, t => t.Target),
                    Band0 = MaskTiles ? null : DownsampleSlot(nkey, members, t => t.Band0),
                    Band1 = DownsampleSlot(nkey, members, t => t.Band1),
                    Band2 = DownsampleSlot(nkey, members, t => t.Band2),
                    Unmasked = DownsampleSlot(nkey, members, t => t.Unmasked),
                    WaterDirty = MaskTiles,
                    InkMinX = nwx, InkMinY = nwy, InkMaxX = nwx + newTileWorld, InkMaxY = nwy + newTileWorld,
                };
                newTiles[nkey] = nt;
            }
        }
        catch
        {
            foreach (var nt in newTiles.Values)
                ReleaseTileTargets(nt, toPool: false);
            throw;
        }

        foreach (var oldTile in _tiles.Values)
            ReleaseTileTargets(oldTile, toPool: true);
        _tiles.Clear();
        foreach (var kv in newTiles)
            _tiles[kv.Key] = kv.Value;

        _bakeScale = newScale;
        CoarsenCount++;
    }

    private sealed class WetTile
    {
        public Rect WorldRect { get; }
        public CanvasRenderTarget? Target;
        public CanvasRenderTarget? Band0;
        public CanvasRenderTarget? Band1;
        public CanvasRenderTarget? Band2;
        public CanvasRenderTarget? Unmasked;
        public bool WaterDirty;
        public float InkMinX = float.MaxValue, InkMinY = float.MaxValue;
        public float InkMaxX = float.MinValue, InkMaxY = float.MinValue;

        public WetTile(Rect worldRect) { WorldRect = worldRect; }

        public CanvasRenderTarget? GetBand(int band) => band switch
        {
            0 => Band0,
            1 => Band1,
            _ => Band2
        };

        public void SetBand(int band, CanvasRenderTarget rt)
        {
            switch (band)
            {
                case 0: Band0 = rt; break;
                case 1: Band1 = rt; break;
                default: Band2 = rt; break;
            }
        }
    }
}
