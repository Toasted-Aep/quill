using System;
using System.Collections.Generic;

namespace Quill.Controls;

/// <summary>What the dial does with a finger that has just landed on it.</summary>
public enum PinchTake
{
    /// <summary>Not a second finger: the dial's one-pointer machine runs as it always did.</summary>
    Ordinary,
    /// <summary>A second (or third) finger the dial claims and ignores - it must NOT re-arm the one-pointer machine.</summary>
    Swallowed,
    /// <summary>The second finger of a pinch: the first finger's own gesture ends and the size follows the two.</summary>
    Started,
}

/// <summary>What a lifted finger meant.</summary>
public enum PinchLift
{
    Ordinary,
    /// <summary>A finger of the pinch lifted: the size is final.</summary>
    Ended,
    /// <summary>The finger left down when a pinch ended has now lifted too.</summary>
    RestLifted,
}

/// <summary>
/// §60 (the owner's ruling of 2026-09-29, "Dial pinch"): THE PINCH'S STATE
/// MACHINE - the pure half, with no WinUI in it, so that <c>tools/DialProof</c>
/// runs the very decisions <see cref="ToolWheel"/> takes about each finger.
///
/// <para><b>What a pinch is.</b> Two FINGERS that BOTH went down on the dial (its
/// shield, which only ever sees a press that starts on the dial - a pinch that
/// starts on the page never reaches this class, so InkSurface zooms the page as
/// it always did). The first finger must still be just resting there: not
/// scrubbing a value and not carrying the dial to a new dock. After that the
/// size is the size when the second finger landed times the ratio of the gap
/// between the fingers now and then (<see cref="DialSize.FromPinch"/>), held to
/// 70%..160%. A third finger is swallowed. When either finger of the pair lifts
/// the pinch is over; the finger still down is ignored until it lifts, so it can
/// neither tap nor scrub.</para>
///
/// <para><b>Fingers only.</b> The caller routes touch pointers here and nothing
/// else; a pen or a mouse never starts a pinch and never lands in this class.</para>
/// </summary>
public sealed class DialPinch
{
    private readonly Dictionary<uint, (double X, double Y)> _down = new();
    private uint _a, _b;
    private uint? _rest;
    private double _d0, _s0;

    /// <summary>True from the second finger's landing to the first lift.</summary>
    public bool Active { get; private set; }

    /// <summary>The size the fingers ask for right now (meaningful while <see cref="Active"/>).</summary>
    public double Scale { get; private set; }

    /// <summary>Is the first finger still just resting on the dial? It is a finger
    /// (not a pen or a mouse), has not moved past the slop into a drag of the dial
    /// and is not scrubbing a value. Only then may a second finger start a pinch
    /// (the reviewer's Q1 mutant - <c>resting = true</c> - let a pinch start while
    /// the first finger was scrubbing or carrying the dial). tools/DialProof runs
    /// the whole table and pins the call.</summary>
    public static bool FirstResting(bool firstIsFinger, bool dragMoved, bool scrubbing) =>
        firstIsFinger && !dragMoved && !scrubbing;

    /// <summary>A finger the dial has armed its one-pointer machine on: tracked so
    /// that a second finger has a first to pinch against.</summary>
    public void Register(uint id, double x, double y) => _down[id] = (x, y);

    /// <summary>A finger landed on the dial.</summary>
    /// <param name="id">The new finger.</param>
    /// <param name="first">The finger the one-pointer machine is armed on, or null.</param>
    /// <param name="firstResting">The first finger is a finger, has not moved past the
    /// slop into a scrub and is not dragging the dial.</param>
    /// <param name="startScale">The size now (the library's), the pinch's baseline.</param>
    public PinchTake Down(uint id, double x, double y, uint? first, bool firstResting, double startScale)
    {
        if (Active || _rest != null) return PinchTake.Swallowed;
        if (first is not { } f || f == id) return PinchTake.Ordinary;
        if (!firstResting || !_down.TryGetValue(f, out var p0)) return PinchTake.Swallowed;
        _down[id] = (x, y);
        _a = f; _b = id;
        _d0 = Math.Sqrt((p0.X - x) * (p0.X - x) + (p0.Y - y) * (p0.Y - y));
        _s0 = startScale;
        Scale = DialSize.Clamp(startScale);
        Active = true;
        return PinchTake.Started;
    }

    /// <summary>The caller could not capture the second finger: undo
    /// <see cref="PinchTake.Started"/> and forget it.</summary>
    public void Cancel(uint secondFinger)
    {
        Active = false;
        _down.Remove(secondFinger);
    }

    /// <summary>A finger moved. Returns the new size when it is one of the pinch's
    /// two fingers, otherwise null.</summary>
    public double? Move(uint id, double x, double y)
    {
        if (_down.ContainsKey(id)) _down[id] = (x, y);
        if (!Active || (id != _a && id != _b)) return null;
        if (!_down.TryGetValue(_a, out var p) || !_down.TryGetValue(_b, out var q)) return null;
        Scale = DialSize.FromPinch(_s0, _d0, Math.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Y - q.Y) * (p.Y - q.Y)));
        return Scale;
    }

    /// <summary>True for the finger a pinch left down: its moves are ignored.</summary>
    public bool IsRest(uint id) => _rest == id;

    /// <summary>True for either finger of the running pinch.</summary>
    public bool Involves(uint id) => Active && (id == _a || id == _b);

    /// <summary>A finger lifted (or its pointer was lost).</summary>
    public PinchLift Up(uint id)
    {
        _down.Remove(id);
        if (Active && (id == _a || id == _b))
        {
            Active = false;
            uint other = id == _a ? _b : _a;
            _rest = _down.ContainsKey(other) ? other : null;
            return PinchLift.Ended;
        }
        if (_rest == id) { _rest = null; return PinchLift.RestLifted; }
        return PinchLift.Ordinary;
    }

    /// <summary>The dial went away: forget every finger.</summary>
    public void Reset()
    {
        Active = false; _rest = null; _down.Clear();
    }

    public int Fingers => _down.Count;
}
