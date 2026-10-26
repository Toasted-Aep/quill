namespace Windows.UI
{
    /// <summary>Stand-in for the WinRT Color struct so Util.cs compiles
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
        public override string ToString() => $"#{A:X2}{R:X2}{G:X2}{B:X2}";
    }
}
