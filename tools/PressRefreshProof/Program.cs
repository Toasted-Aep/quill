using System.Diagnostics;
using System.Text.RegularExpressions;
using Quill.Controls;
using Quill.Models;
using QuillProof;

// Speed round 2, step 3 (F3 + F4 part 2): headless proof of PenStripPolicy and
// DialRefreshSignature, plus source pins on MainWindow.xaml.cs and ToolWheel.cs.
// Exit code = number of failed checks. Touches no user data, opens no window.

int checks = 0, fails = 0;

void Check(string name, bool ok, string detail = "")
{
    checks++;
    if (!ok) fails++;
    Console.WriteLine((ok ? "PASS  " : "FAIL  ") + name + (!ok && detail.Length > 0 ? "  -> " + detail : ""));
}

static List<PenPreset> SamplePens() => new()
{
    new PenPreset
    {
        Id = Guid.Parse("11111111-1111-1111-1111-111111111111"),
        Name = "Ink", Pen = PenType.Standard, Color = "#141413",
        Size = 3.5f, Opacity = 1f, Sens = 1f, Stabiliser = 0.2f,
    },
    new PenPreset
    {
        Id = Guid.Parse("22222222-2222-2222-2222-222222222222"),
        Name = "Pencil", Pen = PenType.Pencil, Color = "#333333",
        Size = 4.0f, Opacity = 0.9f, Sens = 1.1f, Stabiliser = 0.1f,
        PressureCurve = new List<float> { 0.1f, 0.5f, 1.0f },
    },
    new PenPreset
    {
        Id = Guid.Parse("33333333-3333-3333-3333-333333333333"),
        Name = "Charcoal", Pen = PenType.Charcoal, Color = "#1E1E1E",
        Size = 8.0f, Opacity = 0.85f, Sens = 1.0f, Stabiliser = 0.0f,
        PressureResponse = new PressureCurve2 { Out0 = 0.15f, Out100 = 1.0f, Bend = 0.2f },
    },
    new PenPreset
    {
        Id = Guid.Parse("44444444-4444-4444-4444-444444444444"),
        Name = "Airbrush", Pen = PenType.Airbrush, Color = "#2B6CB0",
        Size = 18.0f, Opacity = 0.6f, Sens = 0.8f, Stabiliser = 0.0f,
    },
    new PenPreset
    {
        Id = Guid.Parse("55555555-5555-5555-5555-555555555555"),
        Name = "Oil", Pen = PenType.Oil, Color = "#C1440E",
        Size = 14.0f, Opacity = 1.0f, Sens = 1.0f, Stabiliser = 0.0f,
    },
};

uint pgWhite = PenStripPolicy.PackArgb(255, 0xFA, 0xF9, 0xF5);
uint pgBlue = PenStripPolicy.PackArgb(255, 0x2E, 0x80, 0xC2);
uint pgDark = PenStripPolicy.PackArgb(255, 0x26, 0x2B, 0x31);

Console.WriteLine("== 1. F3: PenStripPolicy ==");
{
    var pens = SamplePens();
    var baseSig = PenStripPolicy.Capture(pens, "Normal", "Bottom", touchMode: false, darkTheme: false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0);
    var sameSig = PenStripPolicy.Capture(SamplePens(), null, "Bottom", touchMode: false, darkTheme: false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, -0.0);

    Check("F3: null previous always requires rebuild", PenStripPolicy.NeedsRebuild(null, baseSig));
    Check("F3: identical strip inputs do not rebuild (pressing another pen changes only active id; -0.0 == +0.0)",
          !PenStripPolicy.NeedsRebuild(baseSig, sameSig) && baseSig.Equals(sameSig) && baseSig.GetHashCode() == sameSig.GetHashCode());

    // Pressing every pen in the strip (including Oil, Charcoal, Airbrush) never alters the signature
    bool anyPressRebuilt = false;
    foreach (var pressed in pens)
    {
        Guid activeId = pressed.Id;
        var afterPress = PenStripPolicy.Capture(pens, "Normal", "Bottom", touchMode: false, darkTheme: false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0);
        if (PenStripPolicy.NeedsRebuild(baseSig, afterPress) || activeId == Guid.Empty) anyPressRebuilt = true;
    }
    Check("F3: switching active pen across Standard, Pencil, Charcoal, Airbrush and Oil triggers 0 rebuilds", !anyPressRebuilt);

    // Every single input flips NeedsRebuild -> true
    var pId = SamplePens(); pId[0].Id = Guid.NewGuid();
    Check("F3: pen id change flips signature", PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(pId, "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0)));

    var pName = SamplePens(); pName[0].Name = "Ink 2";
    Check("F3: pen name change flips signature", PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(pName, "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0)));

    var pCol = SamplePens(); pCol[0].Color = "#D9381E";
    Check("F3: pen colour change flips signature", PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(pCol, "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0)));

    var pType = SamplePens(); pType[0].Pen = PenType.Fountain;
    Check("F3: pen type change flips signature", PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(pType, "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0)));

    var pSize = SamplePens(); pSize[1].Size = 5.5f;
    Check("F3: pen size change flips signature", PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(pSize, "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0)));

    var pOpac = SamplePens(); pOpac[1].Opacity = 0.5f;
    Check("F3: pen opacity change flips signature", PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(pOpac, "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0)));

    var pSens = SamplePens(); pSens[1].Sens = 1.6f;
    Check("F3: pen sensitivity change flips signature", PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(pSens, "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0)));

    var pStab = SamplePens(); pStab[0].Stabiliser = 0.8f;
    Check("F3: pen stabiliser change flips signature", PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(pStab, "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0)));

    var pCurve = SamplePens(); pCurve[1].PressureCurve = new List<float> { 0.1f, 0.7f, 1.0f };
    Check("F3: pen PressureCurve change flips signature", PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(pCurve, "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0)));

    var pResp0 = SamplePens(); pResp0[2].PressureResponse!.Out0 = 0.25f;
    var pResp1 = SamplePens(); pResp1[2].PressureResponse!.Out100 = 0.9f;
    var pRespB = SamplePens(); pRespB[2].PressureResponse!.Bend = -0.3f;
    Check("F3: pen PressureResponse (Out0, Out100, Bend) changes flip signature",
          PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(pResp0, "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0)) &&
          PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(pResp1, "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0)) &&
          PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(pRespB, "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0)));

    var pAdd = SamplePens(); pAdd.Add(new PenPreset { Name = "Extra", Pen = PenType.Marker, Color = "#11AA22" });
    Check("F3: adding a pen flips signature", PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(pAdd, "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0)));

    var pRem = SamplePens(); pRem.RemoveAt(0);
    Check("F3: removing a pen flips signature", PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(pRem, "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0)));

    var pReorder = SamplePens(); (pReorder[0], pReorder[1]) = (pReorder[1], pReorder[0]);
    Check("F3: reordering pens flips signature", PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(pReorder, "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0)));

    // Oil pen specifically
    var pNoOil = SamplePens().Where(p => p.Pen != PenType.Oil).ToList();
    var sigNoOil = PenStripPolicy.Capture(pNoOil, "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0);
    var pOilCol = SamplePens(); pOilCol.First(p => p.Pen == PenType.Oil).Color = "#224488";
    Check("F3: Oil pen presence (HasOilPen) and Oil pen edits flip signature",
          baseSig.HasOilPen && !sigNoOil.HasOilPen &&
          PenStripPolicy.NeedsRebuild(baseSig, sigNoOil) &&
          PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(pOilCol, "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0)));

    // Texture quality
    Check("F3: PenQuality Fast and High both flip signature from Normal",
          PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(SamplePens(), "Fast", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0)) &&
          PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(SamplePens(), "High", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0)));

    // Dock
    Check("F3: dock change (Top, Left, Right) flips signature",
          PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(SamplePens(), "Normal", "Top", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0)) &&
          PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(SamplePens(), "Normal", "Left", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0)) &&
          PenStripPolicy.NeedsRebuild(
              PenStripPolicy.Capture(SamplePens(), "Normal", "Left", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0),
              PenStripPolicy.Capture(SamplePens(), "Normal", "Right", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0)));

    // Touch mode, theme, page ground, language
    Check("F3: touch mode flips signature",
          PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(SamplePens(), "Normal", "Bottom", true, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0)));
    Check("F3: dark theme flips signature",
          PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(SamplePens(), "Normal", "Bottom", false, true, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0)));
    Check("F3: page ground flips signature",
          PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(SamplePens(), "Normal", "Bottom", false, false, pgBlue, "en", EraserMode.Object, EraserStyle.HardMask, 0)));
    Check("F3: language flips signature",
          PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(SamplePens(), "Normal", "Bottom", false, false, pgWhite, "tr", EraserMode.Object, EraserStyle.HardMask, 0)));

    // Eraser mode, style, and size (Review 136b Problem 1)
    Check("F3: eraser mode change (Object -> Point) flips signature",
          PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(SamplePens(), "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Point, EraserStyle.HardMask, 0)));
    Check("F3: eraser style changes (SoftMask, Slice, Nudge) each flip signature",
          PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(SamplePens(), "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.SoftMask, 0)) &&
          PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(SamplePens(), "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.Slice, 0)) &&
          PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(SamplePens(), "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.Nudge, 0)));
    var erSize24 = PenStripPolicy.Capture(SamplePens(), "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 24);
    var erSize40 = PenStripPolicy.Capture(SamplePens(), "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 40);
    Check("F3: eraser size changes (0 -> 24, 24 -> 40, 24 -> 0) flip signature and non-finite normalizes to 0",
          PenStripPolicy.NeedsRebuild(baseSig, erSize24) &&
          PenStripPolicy.NeedsRebuild(erSize24, erSize40) &&
          PenStripPolicy.NeedsRebuild(erSize24, baseSig) &&
          !PenStripPolicy.NeedsRebuild(baseSig, PenStripPolicy.Capture(SamplePens(), "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, double.NaN)));
    var erCustomA = PenStripPolicy.Capture(SamplePens(), "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Point, EraserStyle.Slice, 18);
    var erCustomB = PenStripPolicy.Capture(SamplePens(), "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Point, EraserStyle.Slice, 18);
    Check("F3: equal non-default eraser state matches with same hash and triggers 0 rebuilds on pen press",
          !PenStripPolicy.NeedsRebuild(erCustomA, erCustomB) && erCustomA.GetHashCode() == erCustomB.GetHashCode());
}

Console.WriteLine();
Console.WriteLine("== 2. F4 part 2: DialRefreshSignature ==");
{
    var pens = SamplePens();
    uint inkDark = DialRefreshSignature.PackArgb(255, 0x14, 0x14, 0x13);
    uint inkBlue = DialRefreshSignature.PackArgb(255, 0x2B, 0x6C, 0xB0);
    uint inkRed = DialRefreshSignature.PackArgb(255, 0xD9, 0x38, 0x1E);

    // Tool segment (pen)
    var pen = pens[2]; // Charcoal with PressureResponse
    var sBase = DialRefreshSignature.ForTool(
        roleSlot: 2, id: "pen:" + pen.Id, pageGroundArgb: pgWhite,
        active: false, hover: false, live: true,
        hasSlotColour: true, slotColourArgb: inkDark,
        previewPx: 46, pen: pen, penQuality: PenQualityLevel.Normal);
    var sSame = DialRefreshSignature.ForTool(
        roleSlot: 2, id: "pen:" + pen.Id, pageGroundArgb: pgWhite,
        active: false, hover: false, live: true,
        hasSlotColour: true, slotColourArgb: inkDark,
        previewPx: 46, pen: SamplePens()[2], penQuality: PenQualityLevel.Normal);

    Check("F4.2: null previous segment requires update", DialRefreshSignature.NeedsSegmentUpdate(null, sBase));
    Check("F4.2: identical tool segment does not update", !DialRefreshSignature.NeedsSegmentUpdate(sBase, sSame));

    // Every single tool segment input flips it
    Check("F4.2: roleSlot change flips segment",
          DialRefreshSignature.NeedsSegmentUpdate(sBase, DialRefreshSignature.ForTool(3, "pen:" + pen.Id, pgWhite, false, false, true, true, inkDark, 46, pen, PenQualityLevel.Normal)));
    Check("F4.2: id change flips segment",
          DialRefreshSignature.NeedsSegmentUpdate(sBase, DialRefreshSignature.ForTool(2, "tool:Eraser", pgWhite, false, false, true, false, 0u, 0, null, PenQualityLevel.Normal)));
    Check("F4.2: page ground change flips segment",
          DialRefreshSignature.NeedsSegmentUpdate(sBase, DialRefreshSignature.ForTool(2, "pen:" + pen.Id, pgBlue, false, false, true, true, inkDark, 46, pen, PenQualityLevel.Normal)));
    Check("F4.2: active flag flips segment",
          DialRefreshSignature.NeedsSegmentUpdate(sBase, DialRefreshSignature.ForTool(2, "pen:" + pen.Id, pgWhite, true, false, true, true, inkDark, 46, pen, PenQualityLevel.Normal)));
    Check("F4.2: hover flag flips segment",
          DialRefreshSignature.NeedsSegmentUpdate(sBase, DialRefreshSignature.ForTool(2, "pen:" + pen.Id, pgWhite, false, true, true, true, inkDark, 46, pen, PenQualityLevel.Normal)));
    Check("F4.2: live flag flips segment",
          DialRefreshSignature.NeedsSegmentUpdate(sBase, DialRefreshSignature.ForTool(2, "pen:" + pen.Id, pgWhite, false, false, false, true, inkDark, 46, pen, PenQualityLevel.Normal)));
    Check("F4.2: slot colour presence flips segment",
          DialRefreshSignature.NeedsSegmentUpdate(sBase, DialRefreshSignature.ForTool(2, "pen:" + pen.Id, pgWhite, false, false, true, false, inkDark, 46, pen, PenQualityLevel.Normal)));
    Check("F4.2: slot colour value flips segment",
          DialRefreshSignature.NeedsSegmentUpdate(sBase, DialRefreshSignature.ForTool(2, "pen:" + pen.Id, pgWhite, false, false, true, true, inkRed, 46, pen, PenQualityLevel.Normal)));
    Check("F4.2: preview pixel size flips pen segment",
          DialRefreshSignature.NeedsSegmentUpdate(sBase, DialRefreshSignature.ForTool(2, "pen:" + pen.Id, pgWhite, false, false, true, true, inkDark, 64, pen, PenQualityLevel.Normal)) &&
          DialRefreshSignature.NeedsSegmentUpdate(sBase, DialRefreshSignature.ForTool(2, "pen:" + pen.Id, pgWhite, false, false, true, true, inkDark, 0, pen, PenQualityLevel.Normal)));

    var penTypeEdit = SamplePens()[2]; penTypeEdit.Pen = PenType.Airbrush;
    var penSizeEdit = SamplePens()[2]; penSizeEdit.Size = 11f;
    var penOpacEdit = SamplePens()[2]; penOpacEdit.Opacity = 0.4f;
    var penSensEdit = SamplePens()[2]; penSensEdit.Sens = 1.5f;
    var penRespEdit = SamplePens()[2]; penRespEdit.PressureResponse!.Bend = -0.4f;
    var penCurveEdit = SamplePens()[1]; penCurveEdit.PressureCurve = new List<float> { 0.2f, 0.8f, 1.0f };
    var penCurveBase = DialRefreshSignature.ForTool(1, "pen:" + pens[1].Id, pgWhite, false, false, true, true, inkDark, 46, pens[1], PenQualityLevel.Normal);

    Check("F4.2: pen look changes (type, size, opacity, sens, PressureResponse, PressureCurve, PenQuality) each flip segment",
          DialRefreshSignature.NeedsSegmentUpdate(sBase, DialRefreshSignature.ForTool(2, "pen:" + pen.Id, pgWhite, false, false, true, true, inkDark, 46, penTypeEdit, PenQualityLevel.Normal)) &&
          DialRefreshSignature.NeedsSegmentUpdate(sBase, DialRefreshSignature.ForTool(2, "pen:" + pen.Id, pgWhite, false, false, true, true, inkDark, 46, penSizeEdit, PenQualityLevel.Normal)) &&
          DialRefreshSignature.NeedsSegmentUpdate(sBase, DialRefreshSignature.ForTool(2, "pen:" + pen.Id, pgWhite, false, false, true, true, inkDark, 46, penOpacEdit, PenQualityLevel.Normal)) &&
          DialRefreshSignature.NeedsSegmentUpdate(sBase, DialRefreshSignature.ForTool(2, "pen:" + pen.Id, pgWhite, false, false, true, true, inkDark, 46, penSensEdit, PenQualityLevel.Normal)) &&
          DialRefreshSignature.NeedsSegmentUpdate(sBase, DialRefreshSignature.ForTool(2, "pen:" + pen.Id, pgWhite, false, false, true, true, inkDark, 46, penRespEdit, PenQualityLevel.Normal)) &&
          DialRefreshSignature.NeedsSegmentUpdate(penCurveBase, DialRefreshSignature.ForTool(1, "pen:" + pens[1].Id, pgWhite, false, false, true, true, inkDark, 46, penCurveEdit, PenQualityLevel.Normal)) &&
          DialRefreshSignature.NeedsSegmentUpdate(sBase, DialRefreshSignature.ForTool(2, "pen:" + pen.Id, pgWhite, false, false, true, true, inkDark, 46, pen, PenQualityLevel.High)));

    // Extra command icon & stroked flag
    var cmdBase = DialRefreshSignature.ForTool(6, "cmd:Shape", pgWhite, false, false, true, false, 0u, 0, null, PenQualityLevel.Normal, extraIcon: "M0 0 L10 10", extraStroked: false);
    Check("F4.2: extra command icon and stroked flag flip segment",
          DialRefreshSignature.NeedsSegmentUpdate(cmdBase, DialRefreshSignature.ForTool(6, "cmd:Shape", pgWhite, false, false, true, false, 0u, 0, null, PenQualityLevel.Normal, extraIcon: "M0 0 L20 20", extraStroked: false)) &&
          DialRefreshSignature.NeedsSegmentUpdate(cmdBase, DialRefreshSignature.ForTool(6, "cmd:Shape", pgWhite, false, false, true, false, 0u, 0, null, PenQualityLevel.Normal, extraIcon: "M0 0 L10 10", extraStroked: true)));

    // Action segments (Undo / Redo)
    var undoOff = DialRefreshSignature.ForAction(DialRing.SegmentKind.Undo, pgWhite, canAct: false);
    var undoOff2 = DialRefreshSignature.ForAction(DialRing.SegmentKind.Undo, pgWhite, canAct: false);
    Check("F4.2: identical action segment does not update", !DialRefreshSignature.NeedsSegmentUpdate(undoOff, undoOff2));
    Check("F4.2: action segment role (Undo vs Redo), page ground, and enabled (canAct) each flip segment",
          DialRefreshSignature.NeedsSegmentUpdate(undoOff, DialRefreshSignature.ForAction(DialRing.SegmentKind.Redo, pgWhite, false)) &&
          DialRefreshSignature.NeedsSegmentUpdate(undoOff, DialRefreshSignature.ForAction(DialRing.SegmentKind.Undo, pgDark, false)) &&
          DialRefreshSignature.NeedsSegmentUpdate(undoOff, DialRefreshSignature.ForAction(DialRing.SegmentKind.Undo, pgWhite, true)) &&
          DialRefreshSignature.NeedsSegmentUpdate(undoOff, sBase));

    // Centre glyphs
    var gBase = DialRefreshSignature.ForCenterGlyph("M1 1 L10 10", inkDark, stroked: false, enabled: true);
    var gSame = DialRefreshSignature.ForCenterGlyph("M1 1 L10 10", inkDark, stroked: false, enabled: true);
    Check("F4.2: null previous centre glyph updates; identical does not",
          DialRefreshSignature.NeedsCenterGlyphUpdate(null, gBase) &&
          !DialRefreshSignature.NeedsCenterGlyphUpdate(gBase, gSame));
    Check("F4.2: centre glyph icon, colour, stroked, and enabled each flip signature",
          DialRefreshSignature.NeedsCenterGlyphUpdate(gBase, DialRefreshSignature.ForCenterGlyph("M2 2 L12 12", inkDark, false, true)) &&
          DialRefreshSignature.NeedsCenterGlyphUpdate(gBase, DialRefreshSignature.ForCenterGlyph("M1 1 L10 10", inkBlue, false, true)) &&
          DialRefreshSignature.NeedsCenterGlyphUpdate(gBase, DialRefreshSignature.ForCenterGlyph("M1 1 L10 10", inkDark, true, true)) &&
          DialRefreshSignature.NeedsCenterGlyphUpdate(gBase, DialRefreshSignature.ForCenterGlyph("M1 1 L10 10", inkDark, false, false)));

    // 10-segment + 3-glyph ring simulation
    var segCache = new DialRefreshSignature.Segment?[10];
    var glyphCache = new DialRefreshSignature.CenterGlyph?[3];
    string[] slotIds = { "pen:" + pens[0].Id, "pen:" + pens[1].Id, "pen:" + pens[2].Id, "pen:" + pens[3].Id, "pen:" + pens[4].Id, "tool:Eraser", "tool:Select", "" };
    int RunRefresh(int activeSlot, int hoverSlot, bool canUndo, bool canRedo, uint pg, bool onRight, PenQualityLevel q, bool[] en)
    {
        int touchedSegs = 0;
        for (int s = 0; s < 10; s++)
        {
            var role = DialRing.RoleOfSegment(s, onRight);
            DialRefreshSignature.Segment next;
            if (role.Kind != DialRing.SegmentKind.Tool)
            {
                next = DialRefreshSignature.ForAction(role.Kind, pg, role.Kind == DialRing.SegmentKind.Undo ? canUndo : canRedo);
            }
            else
            {
                int i = role.Slot;
                string id = slotIds[i];
                var p = i < pens.Count ? pens[i] : null;
                bool act = i == activeSlot;
                bool live = id.Length > 0;
                bool hover = DialRing.HoverWash(hoverSlot == i, act, live, id.Length == 0);
                next = DialRefreshSignature.ForTool(i, id, pg, act, hover, live, p != null, p != null ? inkDark : 0u, p != null ? 46 : 0, p, q);
            }
            if (DialRefreshSignature.NeedsSegmentUpdate(segCache[s], next))
            {
                segCache[s] = next;
                touchedSegs++;
            }
        }
        return touchedSegs;
    }
    int RunGlyphs(bool[] en, uint fgOn, uint fgOff)
    {
        string[] data = { "SIZE", "OPAC", "SMOOTH" };
        bool[] stroked = { false, false, true };
        int touched = 0;
        for (int k = 0; k < 3; k++)
        {
            var next = DialRefreshSignature.ForCenterGlyph(data[k], en[k] ? fgOn : fgOff, stroked[k], en[k]);
            if (DialRefreshSignature.NeedsCenterGlyphUpdate(glyphCache[k], next))
            {
                glyphCache[k] = next;
                touched++;
            }
        }
        return touched;
    }

    bool[] allOn = { true, true, true }, allOff = { false, false, false };
    int tInit = RunRefresh(0, -1, false, false, pgWhite, false, PenQualityLevel.Normal, allOn);
    int gInit = RunGlyphs(allOn, inkDark, inkBlue);
    Check("F4.2 sim: initial Refresh updates all 10 segments and all 3 centre glyphs", tInit == 10 && gInit == 3, $"segs={tInit}, glyphs={gInit}");

    int tSame = RunRefresh(0, -1, false, false, pgWhite, false, PenQualityLevel.Normal, allOn);
    int gRepeat = RunGlyphs(allOn, inkDark, inkBlue);
    Check("F4.2 sim: repeat Refresh with identical state updates 0 segments and 0 centre glyphs", tSame == 0 && gRepeat == 0, $"segs={tSame}, glyphs={gRepeat}");

    int tPenPress = RunRefresh(2, -1, false, false, pgWhite, false, PenQualityLevel.Normal, allOn);
    int gPenPress = RunGlyphs(allOn, inkDark, inkBlue);
    Check("F4.2 sim: pen press (slot 0 -> slot 2) updates only 2/10 segments and 0/3 centre glyphs", tPenPress == 2 && gPenPress == 0, $"segs={tPenPress}, glyphs={gPenPress}");

    int tToolPress = RunRefresh(6, -1, false, false, pgWhite, false, PenQualityLevel.Normal, allOff);
    int gToolPress = RunGlyphs(allOff, inkDark, inkBlue);
    Check("F4.2 sim: neutral tool press (Select) updates 2/10 segments and 3/3 centre glyphs", tToolPress == 2 && gToolPress == 3, $"segs={tToolPress}, glyphs={gToolPress}");

    int tUndo = RunRefresh(6, -1, true, false, pgWhite, false, PenQualityLevel.Normal, allOff);
    int gUndo = RunGlyphs(allOff, inkDark, inkBlue);
    Check("F4.2 sim: Undo availability flip updates only 1/10 segments and 0/3 centre glyphs", tUndo == 1 && gUndo == 0, $"segs={tUndo}, glyphs={gUndo}");

    int tHover = RunRefresh(6, 5, true, false, pgWhite, false, PenQualityLevel.Normal, allOff);
    Check("F4.2 sim: hover entering an inactive slot updates only 1/10 segments", tHover == 1, $"segs={tHover}");

    int tQuality = RunRefresh(6, 5, true, false, pgWhite, false, PenQualityLevel.High, allOff);
    Check("F4.2 sim: PenQuality change updates only the 5 pen segments (leaves 3 non-pen tools + Undo/Redo untouched)", tQuality == 5, $"segs={tQuality}");

    int tMirror = RunRefresh(6, 5, true, false, pgWhite, true, PenQualityLevel.High, allOff);
    Check("F4.2 sim: moving dial to right column updates the 7 segments whose role changes (segments 0..2 keep slots 0..2)", tMirror == 7, $"segs={tMirror}");
}

Console.WriteLine();
Console.WriteLine("== 3. Source pins (F3 + F4 part 2 wiring) ==");
{
    string mainRaw = File.ReadAllText(SourcePins.FindUp(Path.Combine("src", "Quill", "MainWindow.xaml.cs"))!).Replace("\r\n", "\n");
    string trayRaw = File.ReadAllText(SourcePins.FindUp(Path.Combine("src", "Quill", "MainWindow.PenTray.cs"))!).Replace("\r\n", "\n");
    string wheelRaw = File.ReadAllText(SourcePins.FindUp(Path.Combine("src", "Quill", "Controls", "ToolWheel.cs"))!).Replace("\r\n", "\n");

    string mainCode = SourcePins.Code(mainRaw);
    string wheelCode = SourcePins.Code(wheelRaw);

    var apNoRebuild = SourcePins.AbsentIn(mainCode, "private void ApplyPreset(PenPreset p)", "BuildPenStrip();");
    var apCallsSync = SourcePins.PinIn(mainCode, "private void ApplyPreset(PenPreset p)", "SelectTool(\"Pen\");", "SyncPenStrip();", "SyncPenRowColour();", "ToolUiChanged?.Invoke();");
    Check("pin F3: MainWindow.ApplyPreset no longer calls BuildPenStrip unconditionally and routes through SyncPenStrip",
          apNoRebuild.Ok && apCallsSync.Ok, apNoRebuild.Why + " " + apCallsSync.Why);

    var syncPin = SourcePins.PinIn(mainCode, "private void SyncPenStrip(bool force = false)",
        "var next = CurrentPenStripSignature();",
        "if (!force && !PenStripPolicy.NeedsRebuild(_penStripSig, next))",
        "RefreshPenSelection();",
        "SyncPenRowColour();",
        "return;",
        "_penStripSig = next;",
        "BuildPenStrip();",
        "HookEraserFlyoutSync();");
    Check("pin F3: SyncPenStrip gates BuildPenStrip behind PenStripPolicy.NeedsRebuild, refreshes selection + swatch on skip, and hooks eraser flyout close",
          syncPin.Ok, syncPin.Why);

    var hookEraserPin = SourcePins.PinIn(mainCode, "private void HookEraserFlyoutSync()",
        "_eraserChip?.ContextFlyout",
        "fly.Closed += (_, _) => SyncPenStrip();");
    Check("pin F3: HookEraserFlyoutSync syncs strip signature when the eraser chip's own flyout closes",
          hookEraserPin.Ok, hookEraserPin.Why);

    var sigPin = SourcePins.PinIn(mainCode, "private PenStripPolicy.Signature CurrentPenStripSignature()",
        "PenStripPolicy.Capture(",
        "_library?.Pens,",
        "_library?.PenQuality,",
        "_library?.PenDock,",
        "_library?.TouchMode",
        "PageTheme.IsDark,",
        "PenStripPolicy.PackArgb(",
        "Loc.Current,",
        "Surface?.EraserMode",
        "Surface?.EraserStyle",
        "_library?.EraserSize");
    Check("pin F3: CurrentPenStripSignature feeds Pens, PenQuality, PenDock, TouchMode, PageTheme.IsDark, PageGround, Loc.Current, EraserMode, EraserStyle and EraserSize",
          sigPin.Ok, sigPin.Why);

    // Every edit caller in MainWindow.xaml.cs goes through SyncPenStrip (only SyncPenStrip calls BuildPenStrip directly in MainWindow.xaml.cs)
    var directBuildCalls = Regex.Matches(mainCode, @"\bBuildPenStrip\(\);").Count;
    Check("pin F3: BuildPenStrip() is called directly in exactly one place in MainWindow.xaml.cs (inside SyncPenStrip)",
          directBuildCalls == 1, $"count={directBuildCalls}");

    Check("pin F3: MainWindow.PenTray.cs keeps _penStripSig and eraser flyout close hook in sync after dock rebuilds",
          Regex.Matches(trayRaw, @"_penStripSig = CurrentPenStripSignature\(\);").Count == 2 &&
          Regex.Matches(trayRaw, @"HookEraserFlyoutSync\(\);").Count == 2);

    // Review 136b Problem 2: CreatePresetFlyout rebuilds fresh on every open (no built latch), ApplyAccentLive drops dead SyncPenStrip
    var flyoutNoLatch = SourcePins.AbsentIn(mainCode, "private Flyout CreatePresetFlyout(", "bool built = false;", "if (built) return;", "built = true;");
    var flyoutFresh = SourcePins.PinIn(mainCode, "private Flyout CreatePresetFlyout(", "fly.Opening += (_, _) =>", "fly.Content = panel;", "fly.Closed += (_, _) => SyncPenStrip();");
    Check("pin F3 (136b #2): CreatePresetFlyout has no built latch and rebuilds fresh on every Opening",
          flyoutNoLatch.Ok && flyoutFresh.Ok, flyoutNoLatch.Why + " " + flyoutFresh.Why);

    var accentNoSync = SourcePins.AbsentIn(mainCode, "private void ApplyAccentLive(Color c)", "SyncPenStrip();");
    Check("pin F3 (136b #2): ApplyAccentLive no longer calls dead SyncPenStrip()",
          accentNoSync.Ok, accentNoSync.Why);

    // Review 136b Problems 1 & 3 + audit: all eraser, dial, Brushes, Settings, surface-switch, touch and dial-toggle callers sync the strip
    var surfChangedPin = SourcePins.PinIn(mainCode, "private void FinishStartup()",
        "ToolSurfaceService.Changed += _ => { SyncPenStrip(); ApplyPenRowVisibility(); ApplyToolbarVisibility(); };",
        "SyncPenStrip = () => SyncPenStrip(),");
    Check("pin F3 (136b #1/#3): FinishStartup wires ToolSurfaceService.Changed and ToolWheel.Host.SyncPenStrip to SyncPenStrip",
          surfChangedPin.Ok, surfChangedPin.Why);

    var slotPickerPin = SourcePins.PinIn(mainCode, "private bool BrushPickerForSlot(int slot)",
        "Pick = (_, preset) => { dial.SetSlotPen(slot, preset); SyncPenStrip(); },",
        "if (style is EraserStyle st) { Surface.EraserStyle = st; _library.LastEraserStyle = st; SyncPenStrip(); }");
    Check("pin F3 (136b #1/#3): BrushPickerForSlot calls SyncPenStrip on pen pick and eraser style pick",
          slotPickerPin.Ok, slotPickerPin.Why);

    var brushesEraserPin = SourcePins.PinIn(mainCode, "private BrushesWindow? EnsureBrushesWindow()",
        "SetEraserStyle = st => { Surface.EraserStyle = st; _library.LastEraserStyle = st; SyncPenStrip(); },");
    Check("pin F3 (136b #1): EnsureBrushesWindow SetEraserStyle calls SyncPenStrip",
          brushesEraserPin.Ok, brushesEraserPin.Why);

    var settingsEraserPin = SourcePins.PinIn(mainCode, "private SettingsWindow.Host PageOps =>",
        "SetEraserStyle = st => { Surface.EraserStyle = st; _library.LastEraserStyle = st; SyncPenStrip(); },",
        "SetEraserSize = v => { Surface.EraserSize = v; SyncPenStrip(); },");
    Check("pin F3 (136b #1): SettingsWindow PageOps SetEraserStyle and SetEraserSize both call SyncPenStrip",
          settingsEraserPin.Ok, settingsEraserPin.Why);

    var wheelEraserPin = SourcePins.PinIn(wheelCode, "private void BuildToolOptions(",
        "_surface.EraserMode = EraserMode.Point; _surface.EraserStyle = s; _h.SyncPenStrip?.Invoke(); Refresh();",
        "_surface.EraserMode = EraserMode.Object; _h.SyncPenStrip?.Invoke(); Refresh();");
    Check("pin F3 (136b #1): ToolWheel eraser options (point styles and whole-stroke) both call _h.SyncPenStrip",
          wheelEraserPin.Ok, wheelEraserPin.Why);

    var legacyTogglesPin = SourcePins.PinIn(mainCode, "private async Task<bool> ShowSettingsDialogAsync(",
        "_library.TouchMode = touchToggle.IsOn;",
        "ApplyTouchMode(touchToggle.IsOn);",
        "SyncPenStrip();",
        "_library.RadialToolDial = radialDial.IsOn;",
        "SyncPenStrip();",
        "ApplyPenRowVisibility();");
    Check("pin F3 (136b audit): legacy Settings TouchMode and RadialToolDial toggles both call SyncPenStrip",
          legacyTogglesPin.Ok, legacyTogglesPin.Why);

    var wheelSegPin = SourcePins.PinIn(wheelCode, "public void Refresh()",
        "var penQuality = PenRenderVersion.ParseQuality(lib.PenQuality);",
        "if (penQuality != _lastPenQuality)",
        "_penPreviews.Clear();",
        "var segSig = DialRefreshSignature.ForAction(role.Kind, pgArgb, canAct);",
        "if (!DialRefreshSignature.NeedsSegmentUpdate(_segSig[s], segSig)) continue;",
        "var segSig = DialRefreshSignature.ForTool(",
        "if (!DialRefreshSignature.NeedsSegmentUpdate(_segSig[s], segSig)) continue;",
        "SyncCenterGlyph(0, _sizeGlyph, Icons.Size,",
        "SyncCenterGlyph(1, _opacGlyph, Icons.Opacity,",
        "SyncCenterGlyph(2, _smoothGlyph, Icons.Smoothness,",
        "PlaceHover(ring.Hover);");
    Check("pin F4.2: ToolWheel.Refresh gates action & tool segments and 3 centre glyphs via DialRefreshSignature, clears _penPreviews on quality change, and keeps PlaceHover",
          wheelSegPin.Ok, wheelSegPin.Why);

    var wheelGlyphPin = SourcePins.PinIn(wheelCode, "private void SyncCenterGlyph(",
        "DialRefreshSignature.ForCenterGlyph(",
        "if (!DialRefreshSignature.NeedsCenterGlyphUpdate(_glyphSig[idx], sig)) return;",
        "_glyphSig[idx] = sig;",
        "Glyph(host, data, fg, stroked);");
    Check("pin F4.2: ToolWheel.SyncCenterGlyph gates Glyph rebuilds via DialRefreshSignature.NeedsCenterGlyphUpdate",
          wheelGlyphPin.Ok, wheelGlyphPin.Why);

    Check("pin F4.2: ToolWheel preserves all 5 AutosavePolicy.NoteInput() lines",
          Regex.Matches(wheelRaw, @"\bAutosavePolicy\.NoteInput\(\);").Count == 5);

    string penBarCode = SourcePins.Code(File.ReadAllText(SourcePins.FindUp(Path.Combine("src", "Quill", "Controls", "PenBar.cs"))!).Replace("\r\n", "\n"));
    var penBarQPin = SourcePins.PinIn(penBarCode, "public void Refresh()",
        "var penQuality = PenRenderVersion.ParseQuality(lib.PenQuality);",
        "if (penQuality != _lastPenQuality)",
        "_penPreviewCache.Clear();");
    Check("pin F4.2: PenBar.Refresh clears _penPreviewCache when PenQuality changes",
          penBarQPin.Ok, penBarQPin.Why);

    string brushesCode = SourcePins.Code(File.ReadAllText(SourcePins.FindUp(Path.Combine("src", "Quill", "Controls", "BrushesWindow.cs"))!).Replace("\r\n", "\n"));
    var brushesQPin = SourcePins.PinIn(brushesCode, "private FrameworkElement MarkFor(PenType type, Color ink)",
        "var penQuality = PenRenderVersion.ParseQuality(_h.Library().PenQuality);",
        "if (penQuality != _lastPenQuality)",
        "_marks.Clear();");
    Check("pin F4.2: BrushesWindow.MarkFor clears _marks when PenQuality changes",
          brushesQPin.Ok, brushesQPin.Why);
}

Console.WriteLine();
Console.WriteLine("== 4. Headless micro-benchmark ==");
{
    const int N = 10_000;
    var pens = SamplePens();
    var prevStrip = PenStripPolicy.Capture(pens, "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0);
    // Warmup
    for (int i = 0; i < 200; i++) _ = PenStripPolicy.NeedsRebuild(prevStrip, PenStripPolicy.Capture(pens, "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0));

    long alloc0 = GC.GetAllocatedBytesForCurrentThread();
    var swStrip = Stopwatch.StartNew();
    int stripRebuilds = 0;
    for (int i = 0; i < N; i++)
    {
        var next = PenStripPolicy.Capture(pens, "Normal", "Bottom", false, false, pgWhite, "en", EraserMode.Object, EraserStyle.HardMask, 0);
        if (PenStripPolicy.NeedsRebuild(prevStrip, next)) stripRebuilds++;
    }
    swStrip.Stop();
    long stripAlloc = GC.GetAllocatedBytesForCurrentThread() - alloc0;

    uint inkDark = DialRefreshSignature.PackArgb(255, 0x14, 0x14, 0x13);
    var segs = new DialRefreshSignature.Segment?[10];
    var glyphs = new DialRefreshSignature.CenterGlyph?[3];
    string[] ids = { "pen:" + pens[0].Id, "pen:" + pens[1].Id, "pen:" + pens[2].Id, "pen:" + pens[3].Id, "pen:" + pens[4].Id, "tool:Eraser", "tool:Select", "" };
    for (int s = 0; s < 10; s++)
    {
        var r = DialRing.RoleOfSegment(s, false);
        segs[s] = r.Kind != DialRing.SegmentKind.Tool
            ? DialRefreshSignature.ForAction(r.Kind, pgWhite, false)
            : DialRefreshSignature.ForTool(r.Slot, ids[r.Slot], pgWhite, r.Slot == 0, false, ids[r.Slot].Length > 0, r.Slot < 5, inkDark, r.Slot < 5 ? 46 : 0, r.Slot < 5 ? pens[r.Slot] : null, PenQualityLevel.Normal);
    }
    for (int k = 0; k < 3; k++) glyphs[k] = DialRefreshSignature.ForCenterGlyph("G" + k, inkDark, k == 2, true);

    long dAlloc0 = GC.GetAllocatedBytesForCurrentThread();
    var swDial = Stopwatch.StartNew();
    int dialTouches = 0;
    for (int iter = 0; iter < N; iter++)
    {
        int active = iter % 5;
        for (int s = 0; s < 10; s++)
        {
            var r = DialRing.RoleOfSegment(s, false);
            var next = r.Kind != DialRing.SegmentKind.Tool
                ? DialRefreshSignature.ForAction(r.Kind, pgWhite, false)
                : DialRefreshSignature.ForTool(r.Slot, ids[r.Slot], pgWhite, r.Slot == active, false, ids[r.Slot].Length > 0, r.Slot < 5, inkDark, r.Slot < 5 ? 46 : 0, r.Slot < 5 ? pens[r.Slot] : null, PenQualityLevel.Normal);
            if (DialRefreshSignature.NeedsSegmentUpdate(segs[s], next)) { segs[s] = next; dialTouches++; }
        }
        for (int k = 0; k < 3; k++)
        {
            var gNext = DialRefreshSignature.ForCenterGlyph("G" + k, inkDark, k == 2, true);
            if (DialRefreshSignature.NeedsCenterGlyphUpdate(glyphs[k], gNext)) { glyphs[k] = gNext; dialTouches++; }
        }
    }
    swDial.Stop();
    long dialAlloc = GC.GetAllocatedBytesForCurrentThread() - dAlloc0;

    Console.WriteLine($"  PenStripPolicy ({N} pen-press checks, 5 pens): {swStrip.Elapsed.TotalMilliseconds:F2} ms ({swStrip.Elapsed.TotalMilliseconds * 1000 / N:F2} us/press), rebuilds={stripRebuilds}, alloc={stripAlloc / N} B/press");
    Console.WriteLine($"  DialRefreshSignature ({N} alternating pen presses, 10 segs + 3 glyphs): {swDial.Elapsed.TotalMilliseconds:F2} ms ({swDial.Elapsed.TotalMilliseconds * 1000 / N:F2} us/refresh), touched={dialTouches}/{N * 13} ({dialTouches / (double)N:F2} items/press vs 13 before), alloc={dialAlloc / N} B/refresh");
    Check("bench: 10,000 pen presses trigger 0 strip rebuilds and touch <= 2.00 dial items per press (down from 13)",
          stripRebuilds == 0 && dialTouches <= N * 2);
}

Console.WriteLine($"\n{checks - fails}/{checks} checks passed");
return fails;
