# Screenwriter

A lightweight, native Windows screen annotation tool inspired by [gInk](https://github.com/geovens/gInk) — draw, highlight, annotate, and write cleanly over anything on your screen.

Built with **C# / .NET 9 WPF** with zero external NuGet dependencies and published as a single compact executable.

---

## Features

### Drawing & Annotation Tools
- **Pen (`1`) & Highlighter (`2`)** — Smooth vector strokes with 9 high-contrast colors and adjustable brush thickness (presets + mouse-wheel / `[` `]` fine-tuning).
- **Laser Pointer (`3`)** — Glowing pointer with smooth fading ink trails (~1.7s lifetime) for presentations and demos.
- **Shapes (`4`–`7`)** — Arrows, straight lines, rectangles, and ellipses. Hold `Shift` to snap angles to 45° increments or draw perfect squares and circles.
- **Inline Text (`8`)** — Click anywhere on screen to type directly (`Enter` to commit, `Shift+Enter` for newline, `Esc` to cancel).
- **Object Eraser (`E`), Undo / Redo (`Ctrl+Z` / `Ctrl+Y`), Clear (`C`)** — Drag across strokes or shapes to erase cleanly; every action (including Clear and shape/text conversions) is undoable.
- **Mouse Pass-Through (`M`)** — Keep your annotations visible on screen while clicking and interacting with apps underneath.

### Handwriting Assistance
- **Real-Time Stroke Stabilization (`S`)** — Cycles between **Smooth** (adaptive StreamLine filter), **Strong** (Lazy-Brush pulled-string tether), and **Off**. Includes corner-preserving post-stroke smoothing and subtle velocity-based calligraphic taper so mouse and trackpad writing looks neat and natural.
- **Hold-to-Snap Auto-Shape (`A`)** — Write normally without unwanted snapping; pause for ~0.36s at the end of a pen stroke to snap rough **lines, arrows (1-stroke or 2-stroke), circles, ellipses, squares, and rectangles** into crisp geometry. Keep holding to re-aim or resize live, and press `Ctrl+Z` once to revert to the original freehand stroke.
- **Scribble-to-Erase (`X`)** — GoodNotes-style scratch-out erasing: scribble back-and-forth (horizontally, vertically, diagonally, or in a tight zig-zag) over any ink, shape, or text with the Pen to erase it instantly without switching tools. Never triggers in empty space, and `Ctrl+Z` restores erased items.
- **Offline Handwriting-to-Text (`H` / `Ctrl+Shift+T`)** — Powered by Windows' built-in offline Ink recognizer (`Windows.UI.Input.Inking`):
  - Toggle **Live Mode (`H`)** to write words naturally and pause ~1s (or press `Enter`) to convert them into crisp text in place.
  - Press **`Ctrl+Shift+T`** anytime to convert all handwritten strokes on screen into clean text blocks, with spatial clustering that preserves separate notes in their original locations.

### Boards, Screenshots & Tray Workflow
- **Whiteboard (`W`) & Blackboard (`B`)** — Instant full-screen clean writing surfaces with automatic black/white ink contrast switching.
- **Clean Screenshots (`Ctrl+Shift+C` / `Ctrl+S`)** — Copy to clipboard or save as PNG/JPG while automatically hiding the floating toolbar.
- **System Tray, Global Hotkey & Single Instance** — Runs quietly in the system tray. Press **`Alt+Shift+D`**, click the tray icon, or re-launch `Screenwriter.exe` to summon the overlay without spawning duplicate instances.
- **Floating Draggable Toolbar** — Compact, Per-Monitor DPI-aware dark toolbar that stays out of your way and hides from `Alt+Tab`.

---

## Download & Quick Start

1. Download **`Screenwriter.exe`** from the [Releases](https://github.com/Popilworck/Screenwriter/releases) page.
   - Requires Windows 10/11 (x64) and the [.NET 9 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/9.0).
2. Run `Screenwriter.exe` — drawing mode activates immediately.
3. Press **`Esc`** to hide the overlay back to the system tray, and **`Alt+Shift+D`** anytime to bring it back.

---

## Keyboard Shortcuts

| Shortcut | Action |
| :--- | :--- |
| `Alt + Shift + D` | Global hotkey — toggle drawing overlay from anywhere |
| `Esc` | Hide drawing overlay (stays running in system tray) |
| `1` – `8` | Pen, Highlighter, Laser, Arrow, Line, Rectangle, Ellipse, Text |
| `E` | Object Eraser |
| `M` | Toggle Mouse Pass-Through (click apps underneath) |
| `S` | Cycle Stroke Stabilizer (Smooth / Strong / Off) |
| `A` | Toggle Hold-to-Snap Auto-Shape Recognition |
| `X` | Toggle Scribble-to-Erase (scratch over ink to erase) |
| `H` | Toggle Live Handwriting-to-Text Mode (`Enter` converts immediately) |
| `Ctrl + Shift + T` | Convert all handwritten strokes on screen to text |
| `Mouse Wheel` / `[` `]` | Adjust brush thickness |
| `W` / `B` | Toggle Whiteboard / Blackboard mode |
| `Ctrl + Z` / `Ctrl + Y` | Undo / Redo (`Ctrl + Shift + Z` also redoes) |
| `C` / `Delete` | Clear canvas |
| `Ctrl + Shift + C` | Copy annotated screenshot to clipboard |
| `Ctrl + S` | Save annotated screenshot as PNG/JPG |

---

## Build from Source

Requires the [.NET 9 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/9.0) on Windows 10/11.

```powershell
# Clone and run
git clone https://github.com/Popilworck/Screenwriter.git
cd Screenwriter
dotnet run

# Publish a single-file Release executable
dotnet publish -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -o publish
```

The standalone executable is output to `publish/Screenwriter.exe`.

---

## Project Structure

```text
Screenwriter/
├── App.xaml / App.xaml.cs               # App lifecycle, shortcuts, wiring
├── Controls/
│   └── AnnotationCanvas.cs              # Vector renderer, pointer input, hold-to-snap & ink-to-text queue
├── Models/
│   ├── AnnotationItem.cs                # Freehand ribbon, lines, arrows, rectangles, ellipses, text
│   ├── DrawingTool.cs                   # Tool & board mode enums
│   ├── HistoryManager.cs                # Atomic undo/redo command stack
│   ├── LaserStroke.cs                   # Glowing time-fading laser trail
│   └── StabilizationMode.cs             # Off / Smooth / Strong stabilizer modes
├── Services/
│   ├── GlobalHotkeyService.cs           # Win32 RegisterHotKey (Alt+Shift+D)
│   ├── HandwritingRecognitionService.cs # Windows offline Ink recognizer + spatial clustering
│   ├── ScreenshotService.cs             # Multi-monitor screen capture, clipboard & PNG/JPG save
│   ├── ScribbleEraseDetector.cs         # GoodNotes-style scribble-to-erase gesture detection
│   ├── ShapeRecognizer.cs               # Geometric line, arrow, circle/ellipse, rectangle/square snapper
│   ├── SingleInstanceService.cs         # Per-user mutex & tray reactivation signal
│   ├── StrokeStabilizer.cs              # Real-time EMA/Lazy-Brush + corner-preserving Chaikin smoothing
│   └── TrayIconService.cs               # System tray icon & context menu
├── Windows/
│   ├── OverlayWindow.xaml(.cs)          # Full virtual-screen transparent click-through overlay + toasts
│   └── ToolbarWindow.xaml(.cs)          # Draggable floating pill toolbar
└── Interop/
    └── NativeMethods.cs                 # Win32 P/Invoke helpers
```

---

## License

MIT — see [LICENSE](LICENSE).
