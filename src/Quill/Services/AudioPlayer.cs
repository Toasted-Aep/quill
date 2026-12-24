using System;
using System.Threading.Tasks;
using Windows.Media.Playback;
using Windows.Media.Core;
using Windows.Storage;

namespace Quill.Services;

/// <summary>Plays a page's recording. CONCEPTS-REF 77.2: a recording that was continued has several parts, each its own file; they play one
/// after the other and Position, Duration and SeekTo speak of the whole. One file plays exactly as it always did.</summary>
public class AudioPlayer : IDisposable
{
    private MediaPlayer? _mediaPlayer;
    private System.Threading.Timer? _timer;

    public event Action<TimeSpan>? PositionChanged;
    public event Action? PlaybackEnded;

    // The parts, when there is more than one; empty for one file. MediaOpened, MediaEnded and MediaFailed arrive on other threads, so what
    // says "which part, and where in it" is under one lock. While a part is being opened the player has no position of its own yet:
    // _opening is true, _seek is where it will start and _play whether it will then run.
    private readonly record struct Part(StorageFile File, TimeSpan Offset, TimeSpan Length);
    private readonly object _lock = new();
    private readonly List<Part> _parts = new();
    private int _index;
    private bool _opening, _play;
    private TimeSpan _seek;
    private double _rate = 1.0;

    public bool IsOpen => _mediaPlayer?.Source != null;

    /// <summary>Test seam: a harness plays without making a sound. Nothing in the app sets it.</summary>
    internal bool Muted { get; set; }

    public bool IsPlaying
    {
        get
        {
            lock (_lock) if (_opening) return _play;
            return _mediaPlayer?.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
        }
    }

    public TimeSpan Position
    {
        get
        {
            lock (_lock)
            {
                var local = _opening ? _seek : _mediaPlayer?.PlaybackSession.Position ?? TimeSpan.Zero;
                return _parts.Count > 0 ? _parts[_index].Offset + local : local;
            }
        }
        set => MoveTo(value);
    }

    public TimeSpan Duration
    {
        get
        {
            lock (_lock) if (_parts.Count > 0) return _parts[^1].Offset + _parts[^1].Length;
            return _mediaPlayer?.PlaybackSession.NaturalDuration ?? TimeSpan.Zero;
        }
    }

    public double PlaybackRate
    {
        get { lock (_lock) return _mediaPlayer == null ? 1.0 : _rate; }
        set
        {
            lock (_lock)
            {
                if (_mediaPlayer == null) return;
                _rate = value;
                _mediaPlayer.PlaybackSession.PlaybackRate = value;
            }
        }
    }

    // Round 8 (audit F8): each open takes a number. An open that finds a newer one (or a Close) has happened while it awaited the file throws
    // OperationCanceledException and touches nothing, so two quick page switches can never set the newer page's player to the older page's
    // file or leave a second timer running.
    private int _openEpoch;

    public async Task OpenAsync(string filePath)
    {
        Close();
        int epoch = ++_openEpoch;

        var player = new MediaPlayer { IsMuted = Muted };
        _mediaPlayer = player;
        player.MediaEnded += OnMediaEnded;

        var file = await StorageFile.GetFileFromPathAsync(filePath);
        if (epoch != _openEpoch || !ReferenceEquals(_mediaPlayer, player)) throw new OperationCanceledException();
        player.Source = MediaSource.CreateFromStorageFile(file);

        _timer = new System.Threading.Timer(OnTimerTick, null, 100, 100);
    }

    /// <summary>Opens a recording and says how long each of its files is (null: it cannot be played, so playback goes past it). One file goes
    /// the way it always went and its length is not asked for (TimeSpan.Zero: only a recording with several parts needs it). Throws when
    /// none can be played, and OperationCanceledException when another open or a Close came in between.</summary>
    public async Task<TimeSpan?[]> OpenAsync(IReadOnlyList<string> files)
    {
        if (files.Count == 1) { await OpenAsync(files[0]); return new TimeSpan?[] { TimeSpan.Zero }; }

        Close();
        int epoch = ++_openEpoch;
        var lengths = new TimeSpan?[files.Count];
        var parts = new List<Part>();
        var offset = TimeSpan.Zero;
        for (int i = 0; i < files.Count; i++)
        {
            try
            {
                var file = await StorageFile.GetFileFromPathAsync(files[i]);
                using var source = MediaSource.CreateFromStorageFile(file);
                await source.OpenAsync();
                if (source.Duration is { } length && length > TimeSpan.Zero)
                {
                    lengths[i] = length;
                    parts.Add(new Part(file, offset, length));
                    offset += length;
                }
            }
            catch { }
            if (epoch != _openEpoch) throw new OperationCanceledException();
        }
        if (parts.Count == 0) throw new InvalidOperationException("none of the recording's files can be played");

        var player = new MediaPlayer { IsMuted = Muted };
        player.MediaOpened += OnPartOpened;
        player.MediaEnded += OnMediaEnded;
        player.MediaFailed += OnPartFailed;
        lock (_lock)
        {
            _mediaPlayer = player;
            _parts.AddRange(parts);
            LoadPart(0, TimeSpan.Zero, play: false);
        }
        _timer = new System.Threading.Timer(OnTimerTick, null, 100, 100);
        return lengths;
    }

    /// <summary>Under the lock: the player goes to a part; it starts there, at <paramref name="at"/>, once the part is open.</summary>
    private void LoadPart(int index, TimeSpan at, bool play)
    {
        _index = index;
        _seek = at;
        _play = play;
        _opening = true;
        var before = _mediaPlayer!.Source as MediaSource;
        _mediaPlayer.Source = MediaSource.CreateFromStorageFile(_parts[index].File);
        before?.Dispose();
    }

    private void OnPartOpened(MediaPlayer sender, object args)
    {
        lock (_lock)
        {
            if (!ReferenceEquals(sender, _mediaPlayer) || !_opening) return;
            if (_seek > TimeSpan.Zero) sender.PlaybackSession.Position = _seek;
            sender.PlaybackSession.PlaybackRate = _rate;   // a new source starts at normal speed again
            _opening = false;
            if (_play) sender.Play();
        }
    }

    /// <summary>A part that opened before and does not now (its drive was taken away): playback goes on with the next one.</summary>
    private void OnPartFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        lock (_lock)
        {
            if (!ReferenceEquals(sender, _mediaPlayer)) return;
            if (_opening && !_play) { _opening = false; return; }   // nothing was playing: do not go looking for one that opens
        }
        EndOfPart(sender);
    }

    /// <summary>A part has ended: the next one plays; after the last, the recording is at its beginning again.</summary>
    private void EndOfPart(MediaPlayer sender)
    {
        lock (_lock)
        {
            if (!ReferenceEquals(sender, _mediaPlayer)) return;
            if (_index + 1 < _parts.Count)
            {
                LoadPart(_index + 1, TimeSpan.Zero, play: !_opening || _play);
                return;
            }
            if (_parts.Count > 0) LoadPart(0, TimeSpan.Zero, play: false);
        }
        PlaybackEnded?.Invoke();
    }

    private void MoveTo(TimeSpan position)
    {
        lock (_lock)
        {
            if (_mediaPlayer == null) return;
            if (_parts.Count == 0) { _mediaPlayer.PlaybackSession.Position = position; return; }
            int to = _parts.Count - 1;
            while (to > 0 && position < _parts[to].Offset) to--;
            var local = position - _parts[to].Offset;
            if (local < TimeSpan.Zero) local = TimeSpan.Zero;
            if (to != _index) LoadPart(to, local, play: IsPlaying);
            else if (_opening) _seek = local;
            else _mediaPlayer.PlaybackSession.Position = local;
        }
    }

    public void Play()
    {
        lock (_lock) { if (_opening) _play = true; else _mediaPlayer?.Play(); }
    }

    public void Pause()
    {
        lock (_lock) { if (_opening) _play = false; else _mediaPlayer?.Pause(); }
    }

    public void SeekTo(TimeSpan position)
    {
        if (_mediaPlayer != null)
        {
            MoveTo(position);
            PositionChanged?.Invoke(position);
        }
    }

    private void OnTimerTick(object? state)
    {
        if (IsPlaying)
        {
            PositionChanged?.Invoke(Position);
        }
    }

    private void OnMediaEnded(MediaPlayer sender, object args) => EndOfPart(sender);

    public void Close()
    {
        if (_timer != null)
        {
            _timer.Dispose();
            _timer = null;
        }

        _openEpoch++;   // an open that is still measuring its parts must not bring a player back
        MediaPlayer? old;
        lock (_lock)
        {
            old = _mediaPlayer;
            _mediaPlayer = null;
            _parts.Clear();
            _index = 0;
            _opening = _play = false;
            _seek = TimeSpan.Zero;
            _rate = 1.0;
        }
        if (old != null)
        {
            old.MediaEnded -= OnMediaEnded;
            old.MediaOpened -= OnPartOpened;
            old.MediaFailed -= OnPartFailed;
            old.Dispose();
        }
    }


    public void Dispose()
    {
        Close();
    }
}
