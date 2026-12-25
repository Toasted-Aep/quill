# Quill

Handwritten notes and sketches for Windows, made for a pen.

Quill is a notebook you write in by hand. Pages can be endless or a fixed size, your tools sit in a dial beside your work, and the ink reacts to how hard you press. It began as an app for lecture notes, and it works for sketching too.

![A page of physics notes in Quill, with the tool dial at the top left](docs/images/quill.png)

*The notes in these pictures are examples made for this page, drawn by Quill.*

## Pens

There are 33 pens in five groups, plus an oil paint brush. Each one has its own size, colour, opacity, smoothing and pressure curve, and you can keep your own versions of them.

![Every pen in Quill, drawn once: writing pens, markers, lines and patterns, pencils and chalk, paint](docs/images/pens.png)

The dial holds eight tools of your choice, with undo and redo between them. Size, opacity and smoothing are in its centre. You can dock it at any edge or corner, resize it, or swap it for a plain bar.

## Colour

Tap the middle of the dial and 370 colours open around it, laid out by COPIC marker code. HSL, RGB, an eyedropper, your recent colours and your own palettes are there as well.

![The colour wheel open around the dial](docs/images/colours.png)

## Layers

Add, name, reorder, fade and hide layers. Each one shows a small picture of what is on it.

![A drawing on four layers: sky, water, hills and pencil](docs/images/layers.jpg)

## What else it does

**Writing**
- Turns handwriting into text, or into maths that it works out for you.
- Searches your handwriting as well as your typing.
- Typed text boxes with fonts, lists, links and colours. Markdown you paste becomes formatted text.
- Tables, shapes and typed equations. Hold the pen still at the end of a stroke and it becomes a clean shape.
- Records audio while you write, and the ink follows the recording when you play it back.
- Dictation through Windows' own speech recognition, comment pins, and a calculator that draws graphs.

**The page**
- Nine papers, from plain white to blueprint, or any colour you like.
- Dot, lined, graph, isometric and triangle grids, and one, two or three point perspective.
- An infinite page, or A0 to A7, US sizes, cards and your own measurements.
- Five ways to erase: the whole stroke, a hard edge, a soft edge, a slice, or a nudge.
- A tool that pushes your notes apart to make room.
- A history of your edits, and a replay that draws the page again stroke by stroke.

**In and out**
- Import PDFs as a section you can write on, and pictures onto a page.
- Export to PDF with sharp ink, selectable text and working links, for one page, a section or a whole notebook.
- Export to SVG, PNG, JPG and Quill's own `.quill` file, or to HTML from the command palette.

**Around it**
- Notebooks, sections and pages, with folders, a gallery of page pictures and a trash that keeps things for 30 days.
- English, with Turkish and Italian translations that are not complete yet.
- `Ctrl+K` opens any page or command. `F1` lists the shortcuts, which can follow Quill, OneNote or Photoshop.
- An optional AI assistant that is off until you choose a provider and enter your own key. It also works with a model on your own computer.

The dial and the windows take their colours from the page you are on, and the page shows softly through the windows.

| | |
|---|---|
| ![Settings over a light page and a black page](docs/images/glass.jpg) | ![Notes on a black page](docs/images/dark-page.png) |

## Your notes

![The gallery, with four notebooks and small pictures of their pages](docs/images/gallery.png)

Your notes are files on your own computer, in `Documents\Quill` unless you choose another folder. Quill saves a moment after you stop writing. It also keeps 12 older copies of your notebooks, at most one every 15 minutes, in a `backups` folder beside them.

Oil paint is kept apart, in `%LOCALAPPDATA%\Quill\paint`. If you use it, copy that folder too when you back up or move your notes.

## Get it running

There is no installer yet, so you build it yourself. You need Windows and the [.NET SDK](https://dotnet.microsoft.com/download), version 8 or newer. Quill is made and tested on Windows 11.

```powershell
git clone https://github.com/Toasted-Aep/quill.git
cd quill
dotnet build src\Quill\Quill.csproj -c Release -p:Platform=x64
.\src\Quill\bin\x64\Release\net8.0-windows10.0.19041.0\Quill.exe
```

To use Visual Studio instead, install its tools for .NET desktop and Windows app development, open `Quill.sln`, choose **x64** and press **F5**.

A pen with pressure makes the most of it. A mouse or a finger works too.

## Good to know before you start

- **Sharing one library between computers is unfinished.** Quill can pick up changes through a synced folder such as OneDrive, but that part is due to be rewritten. Use one computer at a time and keep a copy.
- **Locking a notebook is not encryption.** It asks for a password inside Quill, and the file itself can still be read.
- **Undo starts afresh** when you go to another page. What is on the page is saved first.
- **Pen tilt** is not used, and the taps with several fingers listed in Settings do nothing yet.
- **Photoshop and DXF** are shown in the export window but cannot be written yet. The object market and Pexels tabs are empty.
- **Imported PDF pages are pictures**, so their text cannot be selected.
- **Typed equations** look best with an internet connection. Without one, Quill uses its own simpler editor.

## Inside

Quill is written in C# with WinUI 3 and the Windows App SDK. The ink is drawn on the graphics chip with Win2D, and finished ink is kept as sharp tiles so that full pages still move smoothly.

| Where | What |
|---|---|
| `src/Quill/Controls` | The page and its ink, the dial, the colour wheel and the windows |
| `src/Quill/Models` | Notebooks, pages, strokes, layers and pens |
| `src/Quill/Services` | Saving, backups, exports, audio, tables and the calculator |
| `src/Quill/Strings` | The words, in English, Turkish and Italian |
| `tools` | Small programs that each check one part of Quill |
| `docs` | Design notes and the to-do list |

Found a problem or have an idea? [Open an issue](https://github.com/Toasted-Aep/quill/issues).
