using System.Numerics;
using Microsoft.Graphics.Canvas;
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
    private const int MaxBitmapSidePx = 2048;

    private readonly long _maxBytes;
    private readonly Dictionary<Guid, LinkedListNode<CacheEntry>> _map = new();
    private readonly LinkedList<CacheEntry> _lru = new();
    private CanvasDevice? _device;

    public StrokeBitmapCache(long maxBytes = DefaultMaxBytes)
    {
        _maxBytes = Math.Max(4L * 1024 * 1024, maxBytes);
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

    public void ResetFrameStats()
    {
        LastFrameStamps = 0;
        LastFrameSprites = 0;
        LastFrameBakes = 0;
    }

    public bool IsCached(Guid strokeId) => _map.ContainsKey(strokeId);

    public bool NeedsLodRefresh(float viewZoom)
    {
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
        float viewZoom)
    {
        EnsureDevice(rc.Device);
        if (s.Points.Count == 0) return (0, 0);

        var sig = StrokeSignature.Of(s, color, quality);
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

        var (entry, stamps, sprites) = BakeEntry(rc, s, color, quality, sig, reqZoom);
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
        bool isPanningOrZooming)
    {
        if (s.Points.Count == 0 || layerMul <= 0f) return;
        EnsureDevice(rc.Device);

        var sig = StrokeSignature.Of(s, color, quality);
        float reqZoom = ClampZoom(viewZoom);
        CacheEntry entry;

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
            else
            {
                RemoveNode(node);
                var (baked, stamps, sprites) = BakeEntry(rc, s, color, quality, sig, reqZoom);
                InsertEntry(baked);
                entry = baked;
                LastFrameStamps += stamps;
                LastFrameSprites += sprites;
                LastFrameBakes++;
            }
        }
        else
        {
            var (baked, stamps, sprites) = BakeEntry(rc, s, color, quality, sig, reqZoom);
            InsertEntry(baked);
            entry = baked;
            LastFrameStamps += stamps;
            LastFrameSprites += sprites;
            LastFrameBakes++;
        }

        var dst = new Rect(
            entry.WorldRect.X + offset.X,
            entry.WorldRect.Y + offset.Y,
            entry.WorldRect.Width,
            entry.WorldRect.Height);
        if (layerMul >= 0.999f)
            ds.DrawImage((CanvasBitmap)entry.Target, dst);
        else
            ds.DrawImage((CanvasBitmap)entry.Target, dst, entry.SrcRect, Math.Clamp(layerMul, 0f, 1f), CanvasImageInterpolation.Linear);
        TotalBlits++;
    }

    public void Clear()
    {
        foreach (var entry in _lru)
            entry.Target.Dispose();
        _lru.Clear();
        _map.Clear();
        CurrentBytes = 0;
    }

    public void Dispose() => Clear();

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
        float reqZoom)
    {
        s.GetBounds(out float bx0, out float by0, out float bx1, out float by1);
        float pad = StampRenderer.PadFor(s);
        double wx = bx0 - pad;
        double wy = by0 - pad;
        double ww = Math.Max(2.0, (bx1 - bx0) + pad * 2.0);
        double wh = Math.Max(2.0, (by1 - by0) + pad * 2.0);

        int maxSide = Math.Min(MaxBitmapSidePx, (int)rc.Device.MaximumBitmapSizeInPixels);
        float scale = reqZoom;
        if (ww * scale > maxSide || wh * scale > maxSide)
        {
            float f = (float)Math.Min(maxSide / (ww * scale), maxSide / (wh * scale));
            scale *= f;
        }

        int pxW = Math.Max(1, (int)Math.Ceiling(ww * scale));
        int pxH = Math.Max(1, (int)Math.Ceiling(wh * scale));

        var rt = new CanvasRenderTarget(rc, pxW, pxH, 96f);
        int stamps, sprites;
        using (var bds = rt.CreateDrawingSession())
        {
            bds.Clear(Colors.Transparent);
            bds.Transform = Matrix3x2.CreateTranslation((float)-wx, (float)-wy) *
                            Matrix3x2.CreateScale(scale);
            (stamps, sprites) = StampRenderer.DrawDirect(
                bds, rc, s, Vector2.Zero, s.Points.Count, color, 1f, quality);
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
        node.Value.Target.Dispose();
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
        PenQualityLevel Quality)
    {
        public static StrokeSignature Of(PenStroke s, Color color, PenQualityLevel quality)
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
                quality);
        }
    }
}

/// <summary>
/// Incremental wet-stroke tile accumulator: stamps ONLY newly appended points each
/// frame into pooled 512x512 <see cref="CanvasRenderTarget"/> tiles, keeping wet
/// drawing cost constant (<c>&lt; 1 ms</c>) regardless of total stroke length.
/// </summary>
public sealed class WetStampBuffer : IDisposable
{
    private const int TilePx = 512;
    private const int MaxActiveTiles = 32;
    private const int MaxPooledTargets = 8;

    private readonly Dictionary<(int Tx, int Ty), WetTile> _tiles = new();
    private readonly Stack<CanvasRenderTarget> _pool = new();
    private readonly List<StampRenderer.SpriteCmd> _newSprites = new(128);
    private CanvasDevice? _device;

    private int _stampedPoints;
    private float _accumArc;
    private int _activeSeed;
    private PenType _activePen;
    private float _bakeScale = 1f;
    private Vector2 _originWorld;
    private bool _hasOrigin;

    public int StampedPoints => _stampedPoints;
    public int ActiveTileCount => _tiles.Count;

    public (int NewStamps, int NewSprites) DrawIncremental(
        CanvasDrawingSession ds,
        ICanvasResourceCreator rc,
        PenStroke wetStroke,
        Color color,
        PenQualityLevel quality,
        float viewZoom)
    {
        EnsureDevice(rc.Device);
        var pts = wetStroke.Points;
        int n = pts.Count;
        if (n == 0) return (0, 0);

        if (n == 1)
        {
            // Single-point press before movement begins: draw tap preview directly;
            // segment stamping begins as soon as the second point arrives and fixes tangent.
            return StampRenderer.DrawDirect(ds, rc, wetStroke, Vector2.Zero, 1, color, 1f, quality);
        }

        if (!_hasOrigin || wetStroke.Seed != _activeSeed || wetStroke.Pen != _activePen || n < _stampedPoints)
        {
            Reset();
            _activeSeed = wetStroke.Seed;
            _activePen = wetStroke.Pen;
            _bakeScale = float.IsFinite(viewZoom) && viewZoom > 0f ? Math.Clamp(viewZoom, 0.5f, 4f) : 1f;
            _originWorld = new Vector2(pts[0].X, pts[0].Y);
            _hasOrigin = true;
            _accumArc = wetStroke.ArcStart;
            _stampedPoints = 1;
        }

        int newStamps = 0;
        int newSprites = 0;

        if (n > _stampedPoints)
        {
            _newSprites.Clear();
            (newStamps, newSprites, _accumArc) = StampRenderer.CollectSprites(
                wetStroke, Vector2.Zero, _stampedPoints, n, _accumArc, color, 1f, quality, _newSprites);
            _stampedPoints = n;

            if (_newSprites.Count > 0)
                StampSpritesIntoTiles(rc, _newSprites);
        }

        foreach (var tile in _tiles.Values)
        {
            ds.DrawImage((CanvasBitmap)tile.Target, tile.WorldRect);
        }

        return (newStamps, newSprites);
    }

    public void Reset()
    {
        foreach (var tile in _tiles.Values)
        {
            if (_pool.Count < MaxPooledTargets)
                _pool.Push(tile.Target);
            else
                tile.Target.Dispose();
        }
        _tiles.Clear();
        _newSprites.Clear();
        _stampedPoints = 0;
        _accumArc = 0f;
        _hasOrigin = false;
    }

    public void Dispose()
    {
        foreach (var tile in _tiles.Values)
            tile.Target.Dispose();
        _tiles.Clear();
        while (_pool.Count > 0)
            _pool.Pop().Dispose();
        _newSprites.Clear();
        _stampedPoints = 0;
        _hasOrigin = false;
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
        float tileWorld = TilePx / _bakeScale;
        float invTileWorld = 1f / tileWorld;

        float minX = float.MaxValue, minY = float.MaxValue;
        float maxX = float.MinValue, maxY = float.MinValue;
        for (int i = 0; i < sprites.Count; i++)
        {
            var sp = sprites[i];
            float r = sp.WorldRadius + 2f;
            if (sp.Position.X - r < minX) minX = sp.Position.X - r;
            if (sp.Position.Y - r < minY) minY = sp.Position.Y - r;
            if (sp.Position.X + r > maxX) maxX = sp.Position.X + r;
            if (sp.Position.Y + r > maxY) maxY = sp.Position.Y + r;
        }

        int tx0 = (int)MathF.Floor((minX - _originWorld.X) * invTileWorld);
        int ty0 = (int)MathF.Floor((minY - _originWorld.Y) * invTileWorld);
        int tx1 = (int)MathF.Floor((maxX - _originWorld.X) * invTileWorld);
        int ty1 = (int)MathF.Floor((maxY - _originWorld.Y) * invTileWorld);

        var atlas = StampAtlas.GetBitmap(rc);

        for (int ty = ty0; ty <= ty1; ty++)
        {
            for (int tx = tx0; tx <= tx1; tx++)
            {
                float wx = _originWorld.X + tx * tileWorld;
                float wy = _originWorld.Y + ty * tileWorld;
                float wx1 = wx + tileWorld;
                float wy1 = wy + tileWorld;

                bool any = false;
                for (int i = 0; i < sprites.Count; i++)
                {
                    var sp = sprites[i];
                    float r = sp.WorldRadius + 2f;
                    if (sp.Position.X + r >= wx && sp.Position.X - r <= wx1 &&
                        sp.Position.Y + r >= wy && sp.Position.Y - r <= wy1)
                    {
                        any = true;
                        break;
                    }
                }
                if (!any) continue;

                if (!_tiles.TryGetValue((tx, ty), out var tile))
                {
                    if (_tiles.Count >= MaxActiveTiles) continue;
                    var rt = _pool.Count > 0 ? _pool.Pop() : new CanvasRenderTarget(rc, TilePx, TilePx, 96f);
                    using (var clearDs = rt.CreateDrawingSession())
                        clearDs.Clear(Colors.Transparent);
                    tile = new WetTile(rt, new Rect(wx, wy, tileWorld, tileWorld));
                    _tiles[(tx, ty)] = tile;
                }

                using var tds = tile.Target.CreateDrawingSession();
                tds.Transform = Matrix3x2.CreateTranslation(-wx, -wy) *
                                Matrix3x2.CreateScale(_bakeScale);
                using var sb = tds.CreateSpriteBatch();
                for (int i = 0; i < sprites.Count; i++)
                {
                    var sp = sprites[i];
                    float r = sp.WorldRadius + 2f;
                    if (sp.Position.X + r < wx || sp.Position.X - r > wx1 ||
                        sp.Position.Y + r < wy || sp.Position.Y - r > wy1)
                        continue;

                    sb.DrawFromSpriteSheet(
                        atlas,
                        sp.Position,
                        sp.SourceRect,
                        sp.PremulTint,
                        StampAtlas.CenterOrigin,
                        sp.Rotation,
                        sp.Scale,
                        CanvasSpriteFlip.None);
                }
            }
        }
    }

    private sealed record WetTile(CanvasRenderTarget Target, Rect WorldRect);
}
