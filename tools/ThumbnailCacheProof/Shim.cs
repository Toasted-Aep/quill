using Quill.Models;
using Windows.UI;

namespace Windows.UI
{
    /// <summary>Stand-in for the WinRT Color struct so ThumbnailCache compiles
    /// into a headless console harness without WinUI.</summary>
    public readonly struct Color : IEquatable<Color>
    {
        public byte A { get; init; }
        public byte R { get; init; }
        public byte G { get; init; }
        public byte B { get; init; }

        public static Color FromArgb(byte a, byte r, byte g, byte b) =>
            new() { A = a, R = r, G = g, B = b };

        public bool Equals(Color o) => A == o.A && R == o.R && G == o.G && B == o.B;
        public override bool Equals(object? o) => o is Color c && Equals(c);
        public override int GetHashCode() => (A << 24) | (R << 16) | (G << 8) | B;
        public static bool operator ==(Color x, Color y) => x.Equals(y);
        public static bool operator !=(Color x, Color y) => !x.Equals(y);
        public override string ToString() => $"#{R:X2}{G:X2}{B:X2}";
    }
}

namespace Quill.Services
{
    /// <summary>Stand-in for LibraryStore.Dir that strictly enforces %TEMP%
    /// isolation and throws on any path outside the active scratch root.</summary>
    internal static class LibraryStore
    {
        private static string _allowedRoot = "";
        private static string _dir = "";

        public static void SetAllowedTempRoot(string root)
        {
            string fullRoot = ValidateInsideTemp(root);
            _allowedRoot = fullRoot;
            _dir = fullRoot;
        }

        public static string ValidateInsideTemp(string candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate))
                throw new InvalidOperationException("Refusing empty path.");

            string full = Path.GetFullPath(candidate);
            string tempRoot = Path.GetFullPath(Path.GetTempPath())
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            string fullWithSep = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            if (!fullWithSep.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Refusing path outside %TEMP%: " + full);

            string lower = fullWithSep.ToLowerInvariant();
            if (lower.Contains("\\documents\\quill\\") ||
                lower.Contains("\\lectureink\\") ||
                lower.Contains("\\appdata\\local\\quill\\"))
            {
                throw new InvalidOperationException("Refusing forbidden user data path: " + full);
            }

            if (_allowedRoot.Length > 0)
            {
                string allowedWithSep = _allowedRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;
                if (!fullWithSep.StartsWith(allowedWithSep, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Refusing path outside scratch root: " + full);
            }

            return full;
        }

        public static string Dir
        {
            get => ValidateInsideTemp(_dir);
            set => _dir = ValidateInsideTemp(value);
        }
    }
}

namespace Quill.Controls
{
    /// <summary>Stand-in for InkSurface.RenderPageThumbnail so ThumbnailCache's
    /// worker-thread render seam can be driven deterministically without Win2D.</summary>
    internal static class InkSurface
    {
        private static int _renderCount;
        public static int RenderCount => Volatile.Read(ref _renderCount);
        public static void ResetRenderCount() => Interlocked.Exchange(ref _renderCount, 0);

        public static Func<NotePage, int, int, bool, Color?, byte[]?>? CustomRenderer { get; set; }

        public static byte[]? RenderPageThumbnail(NotePage page, int w, int h, bool cropToContent, Color? bgOverride)
        {
            Interlocked.Increment(ref _renderCount);
            if (CustomRenderer is { } fn)
                return fn(page, w, h, cropToContent, bgOverride);

            // Default deterministic fake PNG header + page/shape signature
            string tag = $"PNG:{page.Id:N}:{w}x{h}:{(cropToContent ? 1 : 0)}:{bgOverride?.ToString() ?? "none"}:{Quill.Services.ThumbnailCache.Stamp(page)}";
            return System.Text.Encoding.ASCII.GetBytes(tag);
        }
    }
}
