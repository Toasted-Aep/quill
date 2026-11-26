namespace Quill.Services;

/// <summary>
/// §59.6 (TODO 8.23): WHEN AN IMAGE ON THE PAGE MAY BE LOADED, KEPT, AND
/// ASKED TO DRAW.
///
/// <para><b>What was seen.</b> Screen run 26 launched <c>main</c> on a page
/// holding an image. <c>crash.log</c> got a <c>COMException 0x80004005</c> from
/// <c>CanvasVirtualControl.Invalidate</c>, called by
/// <c>InkSurface.RequestBitmap</c>, and the image was still not drawn 3.5 s
/// after launch; it appeared later.</para>
///
/// <para><b>What the source shows.</b> <c>RequestBitmap</c> is an
/// <c>async void</c>. It awaited <c>CanvasBitmap.LoadAsync</c> inside a
/// <c>try</c>, stored the bitmap, and then called <c>_canvas.Invalidate()</c>
/// OUTSIDE the <c>try</c>. When that call threw, the exception left the
/// method, reached <c>App.UnhandledException</c> (hence <c>crash.log</c>, and
/// no crash, since that handler marks it handled) - and the repaint that was
/// to draw the just-stored bitmap was never asked for. Nothing else asked
/// either until an unrelated repaint, which is exactly "drawn late". Two
/// neighbours of the same kind were also there: a load that failed because
/// the control had no device was cached as "this image cannot load" for the
/// rest of the page's life, and a device replacement kept every bitmap made
/// on the dead device.</para>
///
/// <para><b>What is NOT established.</b> Why <c>Invalidate</c> failed at that
/// moment. The hypothesis is §47.4's class - the control between devices, or
/// not yet (or no longer) loaded - but E_FAIL carries no reason and the run
/// did not capture the control's state. So this gate does not bet on one
/// cause: a repaint is asked for only when the control is ready, a failed or
/// deferred one is OWED and paid by the next ready moment (a new device, the
/// control loading, or a retry that slows down but does not give up), and a load that straddled a device
/// change is not cached.</para>
///
/// <para><b>Pure on purpose.</b> No Win2D: <c>InkSurface</c> drives it with
/// what it reads from the control, and <c>tools/BitmapGateProof</c> links this
/// file and plays launch sequences through it.</para>
/// </summary>
public sealed class BitmapLoadGate
{
    public enum Start
    {
        /// <summary>Already cached (a bitmap or a real failure), or loading.</summary>
        Skip,
        /// <summary>The control has no device yet: nothing is loaded, and the
        /// path is asked for again by the draw that follows the device.</summary>
        WaitForDevice,
        /// <summary>Load it now, on the current device.</summary>
        Load,
    }

    public enum Outcome
    {
        /// <summary>Loaded on the device still in use: cache the bitmap.</summary>
        Keep,
        /// <summary>The FILE could not be loaded on a live device: cache the
        /// failure, so a broken image is not reloaded on every frame.</summary>
        KeepFailure,
        /// <summary>The device changed (or went) during the load: cache
        /// nothing, dispose what came back, and let the next draw ask again.</summary>
        Retry,
    }

    private readonly HashSet<string> _loading = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _loadGeneration = new(StringComparer.Ordinal);
    private bool _repaintOwed;

    /// <summary>How many repaint attempts in a row have failed. Reset by any
    /// repaint that goes through.</summary>
    public int FailedRepaints { get; private set; }

    /// <summary>§59.14 (TODO 8.23): the first this many failed repaints in a
    /// row are retried every <see cref="FastRetryMs"/>; after that every
    /// <see cref="SlowRetryMs"/>, for as long as the repaint is owed. Round 1
    /// GAVE UP after 20 x 100 ms (about 2 s): an image whose Invalidate kept
    /// failing then waited for an unrelated repaint, and crash.log gained a
    /// line per attempt.</summary>
    public const int FastRetries = 20;

    /// <summary>The retry interval for the first <see cref="FastRetries"/>
    /// failed repaints, in milliseconds.</summary>
    public const int FastRetryMs = 100;

    /// <summary>The retry interval after that, in milliseconds - until the
    /// repaint goes through. Never given up.</summary>
    public const int SlowRetryMs = 1000;

    /// <summary>The delay before the next retry of a failed repaint.</summary>
    public int RetryDelayMs => FailedRepaints <= FastRetries ? FastRetryMs : SlowRetryMs;

    public bool RepaintOwed => _repaintOwed;
    public bool IsLoading(string path) => _loading.Contains(path);

    /// <param name="cached">The page's bitmap cache already has this path.</param>
    /// <param name="deviceReady">The control has a device and is in the tree.</param>
    /// <param name="generation">The device generation the load would run on.</param>
    public Start Request(string path, bool cached, bool deviceReady, int generation)
    {
        if (cached || _loading.Contains(path)) return Start.Skip;
        if (!deviceReady)
        {
            _repaintOwed = true;   // the draw after the device arrives asks again
            return Start.WaitForDevice;
        }
        _loading.Add(path);
        _loadGeneration[path] = generation;
        return Start.Load;
    }

    /// <summary>A load finished. Whatever the outcome, a repaint is owed: the
    /// placeholder on screen has to become the image, or stay a placeholder
    /// knowingly.</summary>
    public Outcome Finished(string path, bool succeeded, bool deviceReady, int generation)
    {
        _loading.Remove(path);
        bool sameDevice = _loadGeneration.TryGetValue(path, out int g) && g == generation;
        _loadGeneration.Remove(path);
        _repaintOwed = true;
        if (!deviceReady || !sameDevice) return Outcome.Retry;
        return succeeded ? Outcome.Keep : Outcome.KeepFailure;
    }

    /// <summary>A path left the page (the stale sweep): forget any load of it.</summary>
    public void Forget(string path)
    {
        _loading.Remove(path);
        _loadGeneration.Remove(path);
    }

    /// <summary>Win2D handed the control a new device. Every cached bitmap
    /// belongs to the dead one and must be dropped by the caller; loads in
    /// flight will finish as <see cref="Outcome.Retry"/>.</summary>
    public void DeviceReplaced() => _repaintOwed = true;

    /// <summary>Should the caller call Invalidate now? True takes the debt; the
    /// caller reports back with <see cref="RepaintDone"/> or
    /// <see cref="RepaintFailed"/>.</summary>
    public bool TakeRepaint(bool deviceReady)
    {
        if (!_repaintOwed || !deviceReady) return false;
        _repaintOwed = false;
        return true;
    }

    public void RepaintDone() => FailedRepaints = 0;

    /// <summary>Invalidate threw. The debt stands and is retried after
    /// <see cref="RetryDelayMs"/>, however many times it takes. Returns true
    /// only for the FIRST failure of a run of failures - the one attempt that
    /// is logged - so crash.log gains one line per run, not one per
    /// attempt.</summary>
    public bool RepaintFailed()
    {
        _repaintOwed = true;
        FailedRepaints++;
        return FailedRepaints == 1;
    }
}
