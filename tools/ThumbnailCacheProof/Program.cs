using System.Reflection;
using Quill.Controls;
using Quill.Models;
using Quill.Services;
using Windows.UI;

int failures = 0;
var log = new List<string>();

void Check(string label, bool ok, string detail = "")
{
    log.Add($"{(ok ? "PASS" : "FAIL")} {label}{(detail.Length > 0 ? "   -- " + detail : "")}");
    if (!ok) failures++;
}

void Report()
{
    foreach (var l in log) Console.WriteLine(l);
    Console.WriteLine();
    Console.WriteLine(failures == 0
        ? $"ALL {log.Count} CHECKS PASSED"
        : $"{failures} OF {log.Count} CHECK(S) FAILED");
}

var memField = typeof(ThumbnailCache).GetField("Mem", BindingFlags.NonPublic | BindingFlags.Static)!;
var gateField = typeof(ThumbnailCache).GetField("Gate", BindingFlags.NonPublic | BindingFlags.Static)!;
var memDict = (Dictionary<string, byte[]>)memField.GetValue(null)!;
var gateObj = gateField.GetValue(null)!;

void ClearMem()
{
    lock (gateObj) memDict.Clear();
}

int MemCount()
{
    lock (gateObj) return memDict.Count;
}

string scratch = Path.Combine(Path.GetTempPath(), "quill-thumb-proof-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(scratch);
LibraryStore.SetAllowedTempRoot(scratch);

try
{
    // -----------------------------------------------------------------------
    // 1. Isolation & path guard checks
    // -----------------------------------------------------------------------
    Check("scratch folder is inside %TEMP%",
          scratch.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase),
          scratch);

    bool rejectedOutsideTemp = false;
    try { LibraryStore.ValidateInsideTemp(@"C:\Users\irony\Documents\Quill"); }
    catch (InvalidOperationException) { rejectedOutsideTemp = true; }
    Check("path guard refuses C:\\Users\\irony\\Documents\\Quill", rejectedOutsideTemp);

    bool rejectedLocalQuill = false;
    try
    {
        string localQuill = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Quill");
        LibraryStore.ValidateInsideTemp(localQuill);
    }
    catch (InvalidOperationException) { rejectedLocalQuill = true; }
    Check("path guard refuses %LOCALAPPDATA%\\Quill", rejectedLocalQuill);

    bool rejectedLectureInk = false;
    try
    {
        string lectureInk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LectureInk");
        LibraryStore.ValidateInsideTemp(lectureInk);
    }
    catch (InvalidOperationException) { rejectedLectureInk = true; }
    Check("path guard refuses %LOCALAPPDATA%\\LectureInk", rejectedLectureInk);

    bool rejectedSiblingTemp = false;
    try
    {
        string otherTemp = Path.Combine(Path.GetTempPath(), "other-folder-outside-scratch");
        LibraryStore.ValidateInsideTemp(otherTemp);
    }
    catch (InvalidOperationException) { rejectedSiblingTemp = true; }
    Check("path guard refuses even a sibling %TEMP% folder outside this run's scratch root", rejectedSiblingTemp);

    // -----------------------------------------------------------------------
    // 2. Stamp(page) / ThumbnailStamp.Of(page)
    // -----------------------------------------------------------------------
    var p1 = new NotePage { Name = "StampTest", Background = "#FFFFFF" };
    string s0 = ThumbnailCache.Stamp(p1);
    Check("Stamp returns a 16-char lowercase hex string",
          s0.Length == 16 && s0.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')), s0);
    Check("Stamp is deterministic across repeated calls", ThumbnailCache.Stamp(p1) == s0);

    p1.Background = "#141413";
    string sBg = ThumbnailCache.Stamp(p1);
    Check("Stamp changes when Background changes", sBg != s0, $"{s0} -> {sBg}");

    p1.Background = null!;
    string sBgNull = ThumbnailCache.Stamp(p1);
    Check("Stamp handles null Background and differs from non-null", sBgNull != sBg && sBgNull != s0);
    p1.Background = "#FFFFFF";

    var emptyStroke = new PenStroke();
    p1.Strokes.Add(emptyStroke);
    string sEmptyStroke = ThumbnailCache.Stamp(p1);
    Check("Stamp handles a stroke with 0 points without throwing and changes the stamp",
          sEmptyStroke != s0);

    p1.Strokes.Clear();
    var stroke = new PenStroke
    {
        Size = 4f,
        Color = "#AA0000",
        Points = { new StrokePoint(10, 20, 0.5f), new StrokePoint(30, 40, 0.5f), new StrokePoint(50, 60, 0.5f) }
    };
    p1.Strokes.Add(stroke);
    string sStroke1 = ThumbnailCache.Stamp(p1);
    Check("Stamp changes when a populated stroke is added", sStroke1 != s0);

    stroke.Size = 8f;
    string sStrokeSize = ThumbnailCache.Stamp(p1);
    Check("Stamp changes when stroke Size changes", sStrokeSize != sStroke1);

    stroke.Color = "#00AA00";
    string sStrokeCol = ThumbnailCache.Stamp(p1);
    Check("Stamp changes when stroke Color changes", sStrokeCol != sStrokeSize);

    stroke.Points[0] = new StrokePoint(12, 20, 0.5f);
    string sStrokePt0 = ThumbnailCache.Stamp(p1);
    Check("Stamp changes when stroke first point changes", sStrokePt0 != sStrokeCol);

    stroke.Points[^1] = new StrokePoint(50, 65, 0.5f);
    string sStrokePtEnd = ThumbnailCache.Stamp(p1);
    Check("Stamp changes when stroke last point changes", sStrokePtEnd != sStrokePt0);

    // SUSPECT: middle point, stroke Opacity, and PenType are not mixed into ThumbnailStamp.Of
    stroke.Points[1] = new StrokePoint(999, 999, 0.5f);
    string sStrokeMid = ThumbnailCache.Stamp(p1);
    Check("SUSPECT: Stamp does not change when an interior stroke point (Points[1] of 3) moves",
          sStrokeMid == sStrokePtEnd, $"{sStrokePtEnd} vs {sStrokeMid}");

    stroke.Opacity = 0.25f;
    string sStrokeOpacity = ThumbnailCache.Stamp(p1);
    Check("SUSPECT: Stamp does not change when stroke Opacity changes",
          sStrokeOpacity == sStrokePtEnd);

    // Shapes
    var shape = new ShapeElement { Kind = ShapeKind.Rect, X = 5, Y = 10, W = 100, H = 50, Color = "#112233" };
    p1.Shapes.Add(shape);
    string sShape1 = ThumbnailCache.Stamp(p1);
    Check("Stamp changes when a shape is added", sShape1 != sStrokePtEnd);

    shape.Kind = ShapeKind.Ellipse;
    string sShapeKind = ThumbnailCache.Stamp(p1);
    Check("Stamp changes when shape Kind changes", sShapeKind != sShape1);

    shape.W = 120;
    string sShapeW = ThumbnailCache.Stamp(p1);
    Check("Stamp changes when shape W changes", sShapeW != sShapeKind);

    shape.Color = "#445566";
    string sShapeCol = ThumbnailCache.Stamp(p1);
    Check("Stamp changes when shape Color changes", sShapeCol != sShapeW);

    // Texts
    var txt = new TextElement { X = 15, Y = 25, Width = 200, Rtf = "Hello" };
    p1.Texts.Add(txt);
    string sTxt1 = ThumbnailCache.Stamp(p1);
    Check("Stamp changes when a text element is added", sTxt1 != sShapeCol);

    txt.Rtf = "World";
    string sTxtRtf = ThumbnailCache.Stamp(p1);
    Check("Stamp changes when text Rtf changes", sTxtRtf != sTxt1);

    txt.Width = 300;
    string sTxtW = ThumbnailCache.Stamp(p1);
    Check("Stamp changes when text Width changes", sTxtW != sTxtRtf);

    // SUSPECT: TextElement.TextColor and page.Paper / page.Grid are not mixed into ThumbnailStamp.Of
    txt.TextColor = "#FF00FF";
    Check("SUSPECT: Stamp does not change when TextElement.TextColor changes",
          ThumbnailCache.Stamp(p1) == sTxtW);

    p1.Paper = "blueprint";
    p1.Grid = GridType.Square;
    Check("SUSPECT: Stamp does not change when NotePage.Paper or NotePage.Grid changes",
          ThumbnailCache.Stamp(p1) == sTxtW);

    // Layers in Stamp
    var pLayer = new NotePage();
    pLayer.Strokes.Add(new PenStroke { Points = { new StrokePoint(1, 2, 0.5f) }, LayerKey = 0 });
    string sImplicit = ThumbnailCache.Stamp(pLayer);
    pLayer.Layers = new List<Layer>();
    Check("Stamp with empty Layers list matches null Layers list",
          ThumbnailCache.Stamp(pLayer) == sImplicit);

    pLayer.Layers.Add(new Layer { Key = 0, Hidden = false, Opacity = 1f });
    string sOneLayer = ThumbnailCache.Stamp(pLayer);
    Check("Stamp changes when Layers list has 1 materialised layer", sOneLayer != sImplicit);

    pLayer.Strokes[0].LayerKey = 5;
    Check("Stamp ignores element LayerKey when page has only 1 layer",
          ThumbnailCache.Stamp(pLayer) == sOneLayer);

    pLayer.Layers[0].Hidden = true;
    string sOneLayerHidden = ThumbnailCache.Stamp(pLayer);
    Check("Stamp changes when a layer's Hidden flag changes", sOneLayerHidden != sOneLayer);

    pLayer.Layers[0].Hidden = false;
    pLayer.Layers[0].Opacity = 0.5f;
    string sOneLayerOp = ThumbnailCache.Stamp(pLayer);
    Check("Stamp changes when a layer's Opacity changes", sOneLayerOp != sOneLayer);

    pLayer.Layers.Add(new Layer { Key = 5, Hidden = false, Opacity = 1f });
    pLayer.Strokes[0].LayerKey = 0;
    string sTwoLayersK0 = ThumbnailCache.Stamp(pLayer);
    pLayer.Strokes[0].LayerKey = 5;
    string sTwoLayersK5 = ThumbnailCache.Stamp(pLayer);
    Check("Stamp mixes element LayerKey when page has more than 1 layer",
          sTwoLayersK0 != sTwoLayersK5);

    // -----------------------------------------------------------------------
    // 3. GetAsync, Remember, and Disk Cache behaviour
    // -----------------------------------------------------------------------
    string thumbsDir = Path.Combine(LibraryStore.Dir, "thumbs");
    ClearMem();
    InkSurface.ResetRenderCount();
    InkSurface.CustomRenderer = null;

    // 3a. Missing folder handling on Forget before thumbs/ even exists
    Check("thumbs/ folder does not exist before first render", !Directory.Exists(thumbsDir));
    bool forgetMissingOk = true;
    try
    {
        ThumbnailCache.Forget(Guid.NewGuid());
        ThumbnailCache.Forget(new[] { Guid.NewGuid(), Guid.NewGuid() });
    }
    catch { forgetMissingOk = false; }
    Check("Forget(Guid) and Forget(IEnumerable<Guid>) handle missing thumbs/ folder without throwing",
          forgetMissingOk && !Directory.Exists(thumbsDir));

    // 3b. First GetAsync renders, writes PNG to disk, and caches in Mem
    var pageA = new NotePage { Name = "PageA", Background = "#FFFFFF" };
    pageA.Strokes.Add(new PenStroke { Points = { new StrokePoint(1, 1, 0.5f), new StrokePoint(10, 10, 0.5f) } });
    string stampA1 = ThumbnailCache.Stamp(pageA);
    string expectedKeyA1 = $"{pageA.Id:N}-160x120-{stampA1}";
    string expectedPathA1 = Path.Combine(thumbsDir, expectedKeyA1 + ".png");

    byte[]? bytesA1 = await ThumbnailCache.GetAsync(pageA, 160, 120, cropToContent: false);
    Check("first GetAsync returns non-null bytes from RenderPageThumbnail",
          bytesA1 != null && bytesA1.Length > 0);
    Check("first GetAsync called RenderPageThumbnail once", InkSurface.RenderCount == 1);
    Check("first GetAsync created thumbs/ and wrote the expected .png file on disk",
          File.Exists(expectedPathA1) && File.ReadAllBytes(expectedPathA1).SequenceEqual(bytesA1!));
    Check("first GetAsync stored the result in Mem", MemCount() == 1);

    // 3c. Second GetAsync with same key hits Mem without touching disk or renderer
    File.WriteAllBytes(expectedPathA1, new byte[] { 9, 9, 9 }); // tamper disk to prove Mem serves hit
    byte[]? bytesA1Hit = await ThumbnailCache.GetAsync(pageA, 160, 120, cropToContent: false);
    Check("second GetAsync hits in-memory cache without re-rendering",
          InkSurface.RenderCount == 1 && bytesA1Hit != null && bytesA1Hit.SequenceEqual(bytesA1!));

    // Restore disk file, clear Mem, and verify disk cache hit populates Mem without rendering
    File.WriteAllBytes(expectedPathA1, bytesA1!);
    ClearMem();
    Check("Mem is empty after ClearMem()", MemCount() == 0);
    byte[]? bytesA1Disk = await ThumbnailCache.GetAsync(pageA, 160, 120, cropToContent: false);
    Check("GetAsync with cold Mem and warm disk reads cached .png without calling RenderPageThumbnail",
          InkSurface.RenderCount == 1 && bytesA1Disk != null && bytesA1Disk.SequenceEqual(bytesA1!));
    Check("disk cache hit re-populates Mem via Remember", MemCount() == 1);

    // 3d. Zero-byte disk file is ignored and re-rendered
    ClearMem();
    File.WriteAllBytes(expectedPathA1, Array.Empty<byte>());
    byte[]? bytesAfterEmptyFile = await ThumbnailCache.GetAsync(pageA, 160, 120, cropToContent: false);
    Check("GetAsync ignores a 0-byte .png on disk and re-renders",
          InkSurface.RenderCount == 2 && bytesAfterEmptyFile != null && bytesAfterEmptyFile.Length > 0 &&
          File.ReadAllBytes(expectedPathA1).Length > 0);

    // 3e. RenderPageThumbnail returning null or throwing returns null and writes nothing
    var pageEmpty = new NotePage { Name = "Empty" };
    InkSurface.CustomRenderer = (_, _, _, _, _) => null;
    byte[]? nullRender = await ThumbnailCache.GetAsync(pageEmpty, 160, 120, cropToContent: false);
    Check("GetAsync returns null and writes no file when RenderPageThumbnail returns null",
          nullRender == null && Directory.GetFiles(thumbsDir, $"{pageEmpty.Id:N}-*.png").Length == 0);

    InkSurface.CustomRenderer = (_, _, _, _, _) => throw new InvalidOperationException("simulated Win2D device lost");
    byte[]? throwRender = await ThumbnailCache.GetAsync(pageEmpty, 160, 120, cropToContent: false);
    Check("GetAsync catches renderer exception, returns null, and writes no file",
          throwRender == null && Directory.GetFiles(thumbsDir, $"{pageEmpty.Id:N}-*.png").Length == 0);
    InkSurface.CustomRenderer = null;

    // 3f. cropToContent and bgOverride key formatting
    var ovColor = Color.FromArgb(255, 0xD9, 0x77, 0x57);
    byte[]? bytesCropOv = await ThumbnailCache.GetAsync(pageA, 160, 120, cropToContent: true, bgOverride: ovColor);
    string expectedKeyCropOv = $"{pageA.Id:N}-160x120c-{stampA1}oD97757";
    string expectedPathCropOv = Path.Combine(thumbsDir, expectedKeyCropOv + ".png");
    Check("GetAsync with cropToContent=true and bgOverride writes key with 'c' and 'oRRGGBB'",
          bytesCropOv != null && File.Exists(expectedPathCropOv));

    // -----------------------------------------------------------------------
    // 4. Sweep: deletes ONLY stale cache files for the exact shape, sparing
    //    other sizes, crop modes, other pages, and decoy files
    // -----------------------------------------------------------------------
    var pageB = new NotePage { Name = "PageB" };
    pageB.Strokes.Add(new PenStroke { Points = { new StrokePoint(2, 2, 0.5f), new StrokePoint(8, 8, 0.5f) } });
    await ThumbnailCache.GetAsync(pageA, 240, 180, cropToContent: false); // different size for pageA
    await ThumbnailCache.GetAsync(pageB, 160, 120, cropToContent: false); // different page

    string pageA240Path = Path.Combine(thumbsDir, $"{pageA.Id:N}-240x180-{stampA1}.png");
    string pageB160Path = Path.Combine(thumbsDir, $"{pageB.Id:N}-160x120-{ThumbnailCache.Stamp(pageB)}.png");

    // Plant decoy files in thumbs/ and parent Dir
    string decoyPng = Path.Combine(thumbsDir, "decoy-user-image.png");
    string decoyBarePageIdPng = Path.Combine(thumbsDir, $"{pageA.Id:N}.png");
    string decoyPrefixPng = Path.Combine(thumbsDir, $"backup-{pageA.Id:N}-160x120-{stampA1}.png");
    string decoyTxtSameShape = Path.Combine(thumbsDir, $"{pageA.Id:N}-160x120-notes.txt");
    string decoyBakSameShape = Path.Combine(thumbsDir, $"{pageA.Id:N}-160x120-{stampA1}.png.bak");
    string decoyParentPng = Path.Combine(LibraryStore.Dir, $"{pageA.Id:N}-160x120-{stampA1}.png");

    File.WriteAllText(decoyPng, "decoy1");
    File.WriteAllText(decoyBarePageIdPng, "decoy2");
    File.WriteAllText(decoyPrefixPng, "decoy3");
    File.WriteAllText(decoyTxtSameShape, "decoy4");
    File.WriteAllText(decoyBakSameShape, "decoy5");
    File.WriteAllText(decoyParentPng, "decoy6");

    // Mutate pageA so its Stamp changes, then call GetAsync for (pageA, 160, 120, cropToContent: false)
    pageA.Strokes.Add(new PenStroke { Points = { new StrokePoint(20, 30, 0.5f), new StrokePoint(40, 50, 0.5f) } });
    string stampA2 = ThumbnailCache.Stamp(pageA);
    Check("(setup) edited pageA has a new stamp", stampA2 != stampA1);

    string expectedPathA2 = Path.Combine(thumbsDir, $"{pageA.Id:N}-160x120-{stampA2}.png");
    byte[]? bytesA2 = await ThumbnailCache.GetAsync(pageA, 160, 120, cropToContent: false);

    Check("Sweep wrote the new stamp .png for (pageA, 160x120)", bytesA2 != null && File.Exists(expectedPathA2));
    Check("Sweep deleted the stale .png for (pageA, 160x120)", !File.Exists(expectedPathA1));
    Check("Sweep kept (pageA, 160x120c) cropped variant untouched", File.Exists(expectedPathCropOv));
    Check("Sweep kept (pageA, 240x180) different-size variant untouched", File.Exists(pageA240Path));
    Check("Sweep kept other page's thumbnail (pageB, 160x120) untouched", File.Exists(pageB160Path));
    Check("Sweep kept all decoy files in thumbs/ and parent folder untouched",
          File.Exists(decoyPng) &&
          File.Exists(decoyBarePageIdPng) &&
          File.Exists(decoyPrefixPng) &&
          File.Exists(decoyTxtSameShape) &&
          File.Exists(decoyBakSameShape) &&
          File.Exists(decoyParentPng));

    // 4b. Sweep survives a locked stale file
    string staleLockedPath = Path.Combine(thumbsDir, $"{pageA.Id:N}-160x120-0000000000000001.png");
    string staleUnlockedAfterLocked = Path.Combine(thumbsDir, $"{pageA.Id:N}-160x120-ffffffffffffffff.png");
    File.WriteAllBytes(staleLockedPath, new byte[] { 1, 2, 3 });
    File.WriteAllBytes(staleUnlockedAfterLocked, new byte[] { 4, 5, 6 });

    pageA.Strokes.Add(new PenStroke { Points = { new StrokePoint(70, 80, 0.5f), new StrokePoint(90, 95, 0.5f) } });
    string stampA3 = ThumbnailCache.Stamp(pageA);
    string expectedPathA3 = Path.Combine(thumbsDir, $"{pageA.Id:N}-160x120-{stampA3}.png");

    byte[]? bytesA3;
    using (var lockStream = new FileStream(staleLockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        bytesA3 = await ThumbnailCache.GetAsync(pageA, 160, 120, cropToContent: false);
    }
    Check("Sweep survives a locked stale .png without throwing and still returns and writes the new .png",
          bytesA3 != null && File.Exists(expectedPathA3) && File.Exists(staleLockedPath));

    // SUSPECT: In Sweep, try/catch wraps the entire foreach loop rather than the inner File.Delete(f),
    // so hitting the locked file first aborts the loop and leaves later stale files un-deleted.
    Check("SUSPECT: Sweep aborts its loop on the first locked stale file, leaving subsequent stale files for that shape on disk",
          File.Exists(staleUnlockedAfterLocked) && File.Exists(expectedPathA2));

    // -----------------------------------------------------------------------
    // 5. Forget(Guid) and Forget(IEnumerable<Guid>): deletes ONLY the asked
    //    page or section's .png files, survives locked files, spares decoys
    // -----------------------------------------------------------------------
    // Lock one of pageA's files while calling Forget(pageA.Id), leaving others unlocked
    using (var lockStream = new FileStream(staleLockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        ThumbnailCache.Forget(pageA.Id);
    }
    Check("Forget(pageA.Id) survives a locked file without throwing and deletes all unlocked .png files for pageA",
          File.Exists(staleLockedPath) &&
          !File.Exists(expectedPathA2) &&
          !File.Exists(expectedPathA3) &&
          !File.Exists(expectedPathCropOv) &&
          !File.Exists(pageA240Path) &&
          !File.Exists(staleUnlockedAfterLocked));

    // Now that staleLockedPath is unlocked, Forget(pageA.Id) removes it too
    ThumbnailCache.Forget(pageA.Id);
    Check("Forget(pageA.Id) removes the remaining file once unlocked",
          Directory.GetFiles(thumbsDir, $"{pageA.Id:N}-*.png").Length == 0);
    Check("Forget(pageA.Id) evicted pageA from Mem so next GetAsync re-renders",
          !memDict.Keys.Any(k => k.StartsWith(pageA.Id.ToString("N") + "-", StringComparison.Ordinal)));
    Check("Forget(pageA.Id) left pageB's thumbnail and every decoy file intact",
          File.Exists(pageB160Path) &&
          File.Exists(decoyPng) &&
          File.Exists(decoyBarePageIdPng) &&
          File.Exists(decoyPrefixPng) &&
          File.Exists(decoyTxtSameShape) &&
          File.Exists(decoyBakSameShape) &&
          File.Exists(decoyParentPng));

    // 5b. Section delete: Forget(IEnumerable<Guid>) for a section of pages
    var secPage1 = new NotePage { Name = "Sec1" };
    secPage1.Strokes.Add(new PenStroke { Points = { new StrokePoint(1, 2, 0.5f) } });
    var secPage2 = new NotePage { Name = "Sec2" };
    secPage2.Strokes.Add(new PenStroke { Points = { new StrokePoint(3, 4, 0.5f) } });
    var keepPage = new NotePage { Name = "KeepPage" };
    keepPage.Strokes.Add(new PenStroke { Points = { new StrokePoint(5, 6, 0.5f) } });

    await ThumbnailCache.GetAsync(secPage1, 160, 120, false);
    await ThumbnailCache.GetAsync(secPage1, 320, 240, true);
    await ThumbnailCache.GetAsync(secPage2, 160, 120, false, Color.FromArgb(255, 10, 20, 30));
    await ThumbnailCache.GetAsync(keepPage, 160, 120, false);

    Check("(setup) section pages and keepPage have cached .png files on disk",
          Directory.GetFiles(thumbsDir, $"{secPage1.Id:N}-*.png").Length == 2 &&
          Directory.GetFiles(thumbsDir, $"{secPage2.Id:N}-*.png").Length == 1 &&
          Directory.GetFiles(thumbsDir, $"{keepPage.Id:N}-*.png").Length == 1);

    ThumbnailCache.Forget(new[] { secPage1.Id, secPage2.Id, Guid.NewGuid() });

    Check("Forget(IEnumerable<Guid>) deleted all .png files for every page in the section",
          Directory.GetFiles(thumbsDir, $"{secPage1.Id:N}-*.png").Length == 0 &&
          Directory.GetFiles(thumbsDir, $"{secPage2.Id:N}-*.png").Length == 0);
    Check("Forget(IEnumerable<Guid>) kept keepPage's .png and pageB's .png intact",
          Directory.GetFiles(thumbsDir, $"{keepPage.Id:N}-*.png").Length == 1 &&
          File.Exists(pageB160Path));
    Check("Forget(IEnumerable<Guid>) kept all decoy files intact",
          File.Exists(decoyPng) &&
          File.Exists(decoyBarePageIdPng) &&
          File.Exists(decoyPrefixPng) &&
          File.Exists(decoyTxtSameShape) &&
          File.Exists(decoyBakSameShape) &&
          File.Exists(decoyParentPng));

    // -----------------------------------------------------------------------
    // 6. Remember cap (Mem.Count > 256 clears Mem)
    // -----------------------------------------------------------------------
    ClearMem();
    var rememberMethod = typeof(ThumbnailCache).GetMethod("Remember", BindingFlags.NonPublic | BindingFlags.Static)!;
    for (int i = 1; i <= 256; i++)
        rememberMethod.Invoke(null, new object[] { $"k-{i}", new byte[] { 1 } });
    Check("Remember holds 256 entries without clearing", MemCount() == 256);

    rememberMethod.Invoke(null, new object[] { "k-257", new byte[] { 1 } });
    Check("Remember holds 257th entry (since Mem.Count > 256 is checked before insert)", MemCount() == 257);

    rememberMethod.Invoke(null, new object[] { "k-258", new byte[] { 1 } });
    Check("Remember clears Mem when Mem.Count > 256 before inserting the 258th entry, leaving 1 entry",
          MemCount() == 1 && memDict.ContainsKey("k-258"));
}
finally
{
    try { if (Directory.Exists(scratch)) Directory.Delete(scratch, true); } catch { }
}

Check("scratch folder under %TEMP% was deleted at the end of the run", !Directory.Exists(scratch));

Report();
return failures == 0 ? 0 : 1;
