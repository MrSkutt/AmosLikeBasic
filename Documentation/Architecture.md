# AMOS Like Basic – architecture

How the program is built, which parts talk to which, and in what order the important functions
are called. It is written for someone who is about to change the code. For *using* the program,
see the manual; for the finer points of the game screen, see `Info.txt`.

The app is a C# / .NET 9 desktop program built on **Avalonia 12** (windows, controls),
**SkiaSharp** (drawing and shaders, on the GPU where there is one) and **BASS** through
ManagedBass (sound output, samples and music modules). It is one project, `AmosLikeBasic.csproj`,
plus the test project in `Tests/`.

## 1. The big picture

The code is in four projects in this repository:

| Project | What it is |
|---|---|
| `AmosLikeBasic.Core` | The engine, no windows: `ChiptuneSynth` (the synth, tracker playback, sound effects, WAV export), `TrackerSong` and its instruments, `SampleBank`, the `Ym2149` with `YmFile` / `YmPlayer`, the readers `ModImport`, `XmImport`, `YmImport`, `InstrumentSimplifier`, and the basics: `Workspace`, `ResourceLoader`, `ConfigService`, `AudioOutput` |
| `AmosLikeBasic.Tracker` | The tracker's windows and controls (`TrackerWindow`, `PatternView`, `ChannelScopes`, `Knob`, `InstrumentGraphs`, `InstrumentLibraryWindow`, `YmBrowserWindow`) and the AMOS look shared by both apps: `AmosStyles.axaml` (theme colours and control styles), `AmosThemes`, `ThemeResources` |
| `AmosLikeBasic` | The IDE: `MainWindow`, the interpreter, graphics, the sprite and map editors, `AudioEngine` for `SAM` and `MUSIC` |
| `AmosTracker` | AMOS Tracker: the tracker as an app of its own, with the same settings, theme and sound card |

The IDE uses both libraries, the tracker app only the two libraries; the tests use the IDE (and so all of them). All the code is in the namespace `AmosLikeBasic`.

```mermaid
flowchart TB
    subgraph IDE["IDE windows (UI thread)"]
        MW["MainWindow<br/>editor, toolbar, log,<br/>variable watch, debugger"]
        SE["SpriteEditorWindow"]
        ME["MapEditorWindow"]
        TW["TrackerWindow<br/>PatternView, ChannelScopes,<br/>instrument page, library"]
        CRT["CrtSettingsWindow"]
        FW["FoldersWindow"]
    end

    subgraph RUN["Running a program (worker thread)"]
        AR["AmosRunner.ExecuteAsync<br/>the BASIC interpreter"]
        EX["AmosRunner.Compiled<br/>expressions compiled to trees"]
        AN["AnimationManager"]
    end

    subgraph GFX["Graphics"]
        AG["AmosGraphics<br/>layers, sprites, fonts, tiles, map"]
        GV["AmosGpuView + ScreenDrawOperation<br/>(render thread)"]
        DC["DisplayClock<br/>WAIT VBL"]
        SH["Shaders.cs<br/>layer and CRT shaders"]
    end

    subgraph SND["Sound"]
        CS["ChiptuneSynth<br/>8 voices, tracker, PLAY"]
        AE["AudioEngine<br/>samples, MOD music"]
        BASS[("BASS")]
    end

    SW["ScreenWindow<br/>the game window"]
    WS["Workspace / ResourceLoader<br/>folders and files"]

    MW -- "Run" --> AR
    AR --> EX
    AR --> AG
    AR --> AN
    AR --> CS
    AR --> AE
    AR -- "@@ commands, PRINT" --> MW
    MW --> SW
    SW --> GV
    GV --> AG
    GV --> SH
    GV -- "each screen refresh" --> DC
    AR -- "WAIT VBL" --> DC
    CS --> BASS
    AE --> BASS
    TW --> CS
    SE --> AG
    ME --> AG
    AR --> WS
    SE --> WS
    ME --> WS
    TW --> WS
```

The IDE and an exported game share the same engine. The only difference is who starts it: the
IDE (`MainWindow`) or the player (`GamePlayer`), which runs a game bundled into the app.

## 2. Threads

Four threads take part, and most of the design is about handing data safely between them.

| Thread | What runs there | Owns |
|---|---|---|
| **UI** (Avalonia) | the windows, the editor, the tracker, `ScreenConsole` (the `PRINT` text box) | controls; it reads `AmosGraphics` under `LockObject` |
| **BASIC worker** (`Task.Run`) | `AmosRunner.ExecuteAsync`: the whole program | the variables; draws into the layer bitmaps |
| **Render** (Avalonia/Skia) | `ScreenDrawOperation.Render`: layers, shaders, scaling, CRT | GPU surfaces; it only reads snapshots |
| **Audio** (BASS callback) | `ChiptuneSynth.RenderStereo`: every sample | the synth's voices and tracker state |

The rules that keep them apart:

- The BASIC thread **never touches controls**. It sends text such as `@@PRINT hello` through
  `appendLineAsync`, and `MainWindow.AppendConsoleLineAsync` carries it out on the UI thread
  (`ScreenConsole.Apply`).
- The render thread **draws snapshots**, not the live state: `WAIT VBL` hands over a frame with
  `PresentFrame`, and each screen refresh locks one in with `LatchShownFrame` (section 5).
- The UI and BASIC threads talk to the synth through a **command queue**
  (`_trackCommands`), which the audio thread empties at the start of every sample, or by writing
  whole settings (an LFO's `LfoSettings` is never changed, only replaced).
- The variable watch reads and changes variables **only while the program is paused** at
  `waitForStep`, when the BASIC thread stands still (`DebugVariables`).

## 3. Starting the app

```mermaid
sequenceDiagram
    participant Main as Program.Main
    participant GP as GamePlayer
    participant WS as Workspace
    participant App as App
    participant MW as MainWindow
    participant SW as ScreenWindow

    Main->>GP: FindGame(args)  (--play file, or a game bundled in the app)
    alt no game: the IDE
        Main->>WS: Setup()  working folder, copy the examples, read folders.json
        Main->>App: StartWithClassicDesktopLifetime
        App->>MW: new MainWindow()  theme, editor, examples menu, config.json
    else a game: player mode
        Main->>App: StartWithClassicDesktopLifetime
        App->>GP: LoadGame(path)
        App->>SW: new ScreenWindow()
        SW-->>GP: Opened → RunAsync(program)
    end
```

`Workspace.Setup` decides where relative paths in programs count from:

- **From the source code** it is the repository.
- **Installed** it is `Documents/AmosLikeBasic`.
  - `Projects`, `Graphics` and `Sound` are copied there, and unchanged examples are updated by
    new versions, using fingerprints in `.copied.json`.
  - An `Export` folder is made.
- **Project → Folders** can move the four folders; the choice is kept in `folders.json`.

`ResourceLoader.GetPath` finds a file in this order:

1. a moved `Graphics` or `Sound` folder,
2. the working folder,
3. the files inside the app.

## 4. Running a program

### 4.1 From the Run button to the interpreter

```mermaid
sequenceDiagram
    participant U as User
    participant MW as MainWindow
    participant SW as ScreenWindow
    participant AR as AmosRunner.ExecuteAsync
    participant G as AmosGraphics

    U->>MW: RUN (or F5)
    MW->>MW: RunButton_OnClick → StartProgramAsync(startPaused)
    MW->>G: reset: Screen(640,480), ClearAllResources, text settings
    MW->>SW: show the game window, connect ScreenControl.Graphics
    MW->>AR: Task.Run(ExecuteAsync(program, callbacks, token, DebugVariables))
    Note over AR: callbacks: appendLineAsync (PRINT, @@ commands),<br/>clearAsync, onGraphicsChanged, getInkey / isKeyDown,<br/>onVariablesChanged, waitForStep, getConsoleInputAsync
    AR-->>MW: "OK", "STOPPED" or a runtime error in the log
```

### 4.2 Inside `ExecuteAsync`

The interpreter works on the program text, prepared once, then runs it line by line. In order:

1. **Split into lines** and reset the run state: the variables, the stacks for `FOR`, `WHILE`,
   `REPEAT`, `GOSUB`, `PROC` and functions, the tracker song, the start time and `CONST`s.
2. **Rewrite** the lines into a simpler form, keeping a map back to the editor's line numbers
   (`sourceLines`) for the debugger and error messages:
   - `ExpandInlineIf` turns `IF x THEN a : b ELSE c` into a block `IF`;
   - `RewriteElseIf` turns `ELSEIF` into nested `IF`s;
   - comments are stripped (`StripComments`) and line numbers removed (`StripLeadingLineNumber`).
3. **One scanning pass** over the lines builds the jump tables, so that nothing is searched for
   while the program runs:
   - labels (`Loop:`, line numbers);
   - `FUNCTION ... END FUNCTION`;
   - `PROC ... END PROC`;
   - `FOR` → its `NEXT` (`forNext`);
   - `WHILE`/`DO` → `WEND`/`LOOP`;
   - `SELECT` → its `CASE`s and `END SELECT`;
   - `DATA` values.
4. **Prepare** each line as a `PreparedLine` with its `PreparedCommand`s: the statements split at
   `:`, each split into command and argument. Things such as an assignment or an `IF` condition
   are worked out the first time the statement runs and kept on the command (see 4.4).
5. **The main loop** (`while pc < lines.Length`), for every line:
   1. `await waitForStep(line)` once per source line. That is where the debugger pauses, stops
      at a breakpoint and lets the variable watch read and change variables.
   2. For every command: an assignment (`A = …`, `A(i) = …`), or the big `switch (cmd)` with
      one `case` per command (`PRINT`, `SPRITE`, `WAIT`, `PLAY`, `TRACK`, `MAP` …). Commands
      with sub-commands check them (`CheckSubCommand`), so a misspelt one gives a clear error.
   3. Jumps (`GOTO`, `GOSUB`, `NEXT`, `WEND`, procedure calls) set `pc` and leave the command loop.
   4. An exception becomes `ERR$`/`ERL`, and depending on `ON ERROR`:
      - `RESUME NEXT` goes on;
      - `GOTO` jumps;
      - otherwise the run ends with "Runtime Error at line …".

      A cancelled run (Stop, a new run) ends quietly.
6. **Variables** live in one dictionary (`vars`) and are set through `setVar`, which:
   - refuses changes to a `CONST`;
   - drops the decimals of `A%`;
   - reports the variables to the watch at most twice a second (`onVariablesChanged`).

   `LOCAL` variables in a `PROC` are saved and put back around the call.

### 4.3 Expressions

`EvalValue(text, …)` turns the text of an expression into a tree of `ExprNode`s the first time
(`CompileExpression`, cached in `ExprCache`), and evaluates the tree after that (more in 4.4).
The grammar is in levels, from loosest to tightest:

`CompileExpr` (OR, XOR) → `CompileAnd` → `CompileNot` → `CompileCompare` → `CompileSum`
(+, −, `&`) → `CompileTerm` (\*, /, `\`, MOD) → `CompilePower` (^) → factors: numbers, strings,
variables (`VarNode` reads `vars` every time), array elements, built-in functions (the table
`BuiltinFunctions`, e.g. `CHR$`, `PETSCII$`, `TILE`, `MICROS`) and user `FUNCTION`s.

Anything the compiler does not know yet falls back to the older recursive interpreter
(`ParseExpr` → `ParseAnd` → … → `ParseFactor`, wrapped as `InterpretedFactorNode`). Both read
the same variables, so it makes no difference to a program which one ran.

### 4.4 Precompilation: what is done once, and what every time

The interpreter does not compile the whole program to code before it runs. It does the work in
three steps, as early as each piece can be done, and keeps the result, so that a line that runs
again and again (a game loop) costs as little as possible.

```mermaid
flowchart TB
    subgraph START["When the program starts (once)"]
        direction TB
        C0["ClearCompiledCache()<br/>empties the caches of the last run"]
        C1["ExpandInlineIf, RewriteElseIf<br/>simpler lines"]
        C2["the scanning pass<br/>labels, PROC, FUNCTION, FOR→NEXT,<br/>WHILE/DO, SELECT, DATA"]
        C3["PrepareLines<br/>PreparedLine per line: skip or not,<br/>split at ':' into PreparedCommand (Cmd, Arg)"]
        C0 --> C1 --> C2 --> C3
    end
    subgraph FIRST["The first time a statement runs (then kept)"]
        direction TB
        F1["CheckSubCommand<br/>(SubCommandChecked)"]
        F2["IfCondition: the condition text of an IF"]
        F3["Assignment: PrepareAssignment<br/>target, value, array name and indexes"]
        F4["each expression text → ExprNode tree<br/>(ExprCache) or CondNode (CondCache)"]
        F5["argument lists split once per text<br/>(CsvOrSpacesCache, TopLevelCsvCache,<br/>ScreenPrefixCache)"]
    end
    subgraph EVERY["Every time it runs"]
        direction TB
        E1["switch (cmd): straight to the command's code"]
        E2["node.Eval(context): walk the tree;<br/>variables are read from vars each time"]
    end
    START --> FIRST --> EVERY
```

**When the program starts.** `ExecuteAsync` empties the caches (`ClearCompiledCache`), rewrites
the lines and builds the jump tables (4.2). `PrepareLines` then makes one `PreparedLine` per line:
- empty lines, comments, `REM` and labels are marked `Skip`;
- the rest is split at `:` into `PreparedCommand`s, each with its command word (`Cmd`) and the
  rest (`Arg`).

So the main loop never splits a line or looks for a label while it runs.

**The first time a statement runs**, the rest of the parsing is done and stored on the
`PreparedCommand`:
- `SubCommandChecked` – the sub-command was checked against `SubCommands` (`SPRITE MOOVE`
  gives an error once, and correct ones are not checked again);
- `IfCondition` – the condition text of an `IF`;
- `Assignment` – `PrepareAssignment` splits `A(I, 2) = X + 1` into target, value, array name
  and index texts.

**Expressions** are compiled by their text:
- `EvalValue(text)` looks the text up in `ExprCache`, and the first time compiles it with
  `CompileExpression` into a tree of `ExprNode`s;
- conditions get `CondNode` trees in `CondCache`.

The tree is made of small node classes:
- `ConstNode` – a number or string worked out once;
- `VarNode` – reads the variable;
- `AddNode`, `ConcatNode`, `CompareNode`, `AndNode` and the other operators;
- `CallNode` – a function or an array element.

The same text on two lines shares one tree.

**Every time**, what is left is cheap:
- the `switch (cmd)` jumps straight to the command's code;
- `node.Eval(context)` walks the tree.

Variables are read from the `vars` dictionary each time. That is why the debugger can change a
variable while the program is paused and the program uses the new value straight away.

**A `CallNode`** decides each time, in this order:
1. a user `FUNCTION` with that name;
2. a built-in function compiled to C# (`NativeBuiltins`, e.g. `SIN`, `CHR$`, `PETSCII$`,
   `TILE`), when the number of arguments fits;
3. an array element (`A(3)`);
4. otherwise the old interpreter (`InterpretFactor`) runs the call.

**When the compiler does not understand something**, it does not fail. It wraps that part for the
old recursive interpreter (`ParseExpr` … `ParseFactor`), which reads the same variables, so the
program behaves the same either way:
- a whole expression it cannot parse becomes an `InterpretedExpr`;
- a call with unusual arguments becomes an `InterpretedFactorNode`.

That made it possible to move the common cases over to compiled trees step by step without
changing any program's behaviour.

**What is not precompiled.** A command's own arguments, such as the four values of
`SPRITE POS`, are still taken apart in the command's `case` each time it runs. The splitting is
cached by text, and each value goes through `EvalValue` and its tree, so it is mostly lookups.
A real compile of whole statements to code (for example with `System.Linq.Expressions`) would be
the next step if a program ever needs more speed.

### 4.5 AMOS mode

A program whose first line starts with `' AMOS mode` (`AmosDialect.Marker`) is an AMOS
Professional program. `ExecuteAsync` sees the line and works in three steps:

1. **`AmosDialect.Translate`** turns the AMOS text into the statements the interpreter runs, line
   for line, and keeps a map back to the AMOS lines (`sourceLines` is mapped through it, so errors
   and the debugger show the AMOS line). The language becomes ours (`Procedure` → `PROC` with
   `LOCAL` for its own variables, `Add v,n,a To b` → `AMOS_WRAP`, `A#` → `A__F`, `A()` → `A__A`,
   `$FF` → 255, `2.5` → `AMOS_FLT(2.5)`). AMOS commands become `AMOS <COMMAND> arguments`, with
   `To` turned into a comma. Hardware commands (`Doke`, `Amal`) are left out with a warning.
2. **`AmosRunner.AmosMode.cs`** runs the `AMOS` commands and the `AMOS_` functions. While an AMOS
   program runs, `AmosRunner.Amos` is set, and the expression nodes follow AMOS's numbers: whole
   numbers are doubles without decimals, decimal numbers are floats; `/` of two whole numbers is
   whole; `AND`, `OR`, `XOR` and `NOT` work on bits and true is -1; `setVar` drops the decimals of
   variables without `#`.
3. **`AmosMachine`** keeps the AMOS screens: one colour index per pixel and a palette, as on the
   Amiga, with rainbows, bobs, hardware sprites, `Screen Offset`, `Dual Playfield` and the
   blitter's plane operations. At each `WAIT VBL` (`AmosPresent`) the screens are turned into
   colours and written straight into the layers (`AmosGraphics.AmosWriteLayer`), the back screen in
   layer 0. `IffImage` (in Core) reads IFF ILBM pictures.

An Amiga disk image is unpacked by `AdfDisk` (OFS and FFS) into a folder with a `.amigadisk` file
naming the disk; `AmosRunner.AmosPath` finds names such as `"Disk:gfx/pic.iff"` from there, without
caring about capitals.

`AmosMachine.Hardware.cs` adds AMAL (`AmalChannel` in `AmosAmal.cs`, ticked at each `WAIT VBL`
before the screens are drawn), the mouse (`GameMouse`, kept up to date by the game window) and a
copper: hardware writes (`$DFFxxx`) are caught, and when a program has turned AMOS's copper off and
given its own list (`Loke $DFF080` or `Cop Swap`), `RenderCopper` makes the picture line by line from
the list's colour, bitplane pointer, modulo and window registers. `Logbase` addresses read a screen's
colour indexes back as bitplanes.

`AmosImport.ReadProgram` reads an AMOS or STOS program (Project → Import AMOS or STOS program) and adds the mode
line. A tokenised `.amos` file is turned into text by `AmosTokenised` (in Core, with the token names
in `AmosTokens.txt`, made by `Tools/make_amos_tokens.py`); its banks are saved next to it as `.abs`,
and `AmosBanks` reads them and `.abk` files: sprites and icons become `AmosMachine.Images` and
`Icons`, Pac.Pic. pictures are unpacked into a screen, Tracker banks are played as MOD files. `ResourceLoader.ProjectFolder` is the folder of the running project, where
an imported program's files are looked for first.

### 4.6 STOS mode

A program whose first line starts with `' STOS mode` (`StosDialect.Marker`) is a STOS BASIC program
of the Atari ST. STOS was made by AMOS's author before AMOS, so STOS mode runs on AMOS mode:
`StosDialect.ToAmos` turns the STOS text into AMOS text line for line (the line numbers become
labels, `100 print` → `100: print`) and `AmosDialect.Translate` does the rest. What is STOS's own
becomes `Stos <Command>` (STOS's screens, colours, windows and sounds), carried out by
`AmosRunner.StosMode.cs`, and functions such as `physic` and `x mouse` become `STOS_` functions.
`GOTO`, `GOSUB` and `RESTORE` work out a line number from an expression when there is no such
label (`ComputedLabel`).

`AmosMachine` has STOS's screens in `AmosMachine.Stos.cs`: `physic`, `logic` and `back` are AMOS
screens 0 and 1, and screen banks are hidden screens 100 + n. In STOS programs a screen is a
number: a bank number (1 – 15) or an address from `physic`, `logic`, `back` or `start(n)`
(`StosScreenAddress` + screen × `StosScreenStep`), and `AmosMachine.StosScreen` finds the screen.
The screens share one palette (`StosPalette`), as the ST has one. Sprites are drawn over `physic`
in screen coordinates. `AmosScreen.WinX`/`WinY`/`WinW`/`WinH` are a text window (`windopen`).

In Core, `StosTokenised` reads `.BAS` files and `.MBK` banks (the token names in `StosTokens.txt`,
made by `Tools/make_stos_tokens.py` from STOS's interpreter), `StPicture` reads ST screens and Degas
and Neochrome pictures, and `StosSound` plays `bell`, `shoot`, `boom`, `play` and the chip's
registers on a `Ym2149`, given to `ChiptuneSynth.PlayChipMusic`. `StosBanks` reads sprite banks
($19861987) and pictures packed by the Compact extension ($06071963, the same steps as STOS's
unpacker), and `StosMusic` plays a tune of a music bank ($13490157) one frame at a time, as STOS's
music player does; `StosSound` runs it on the audio thread fifty times a second. `StDisk` reads ST
disk images (`.ST`, `.MSA`, FAT12). An ST path such as `"\screens\title.neo"` is looked for from
the top of the disk (`AmosRunner.AmosPath`); string literals keep their backslashes, as AMOS and
STOS have no escapes in strings.

`StosEncoder` (in `StosTokenised.cs`) and `AmosEncoder` write a program back as a `.BAS` or `.AMOS`
file (Project → Export as AMOS or STOS file, `AmosImport.Export`), the reverse of the readers. The
AMOS file is marked as not tested ("AMOS Basic v134" with a small v), so AMOS fills in the jumps of
If, For and the like when it loads it; the encoder chooses the token for the number of parameters
(the parameter lists are in `AmosTokens.txt`), numbers the variables and measures the procedures.
Reading every example back after writing it gives the same text, and the same tokens as the
originals apart from what AMOS's test fills in.

`move x`, `move y` and `anim` strings become `StosMove` and `StosAnim` (`AmosMachine.Stos.cs`),
which `AmosMachine.TickStosSprites` steps at every frame. As STOS moved sprites in an interrupt,
programs wait for them in loops without `wait vbl`; so the interpreter's main loop presents a frame
after `StosLinesPerFrame` STOS lines without one (a line counts when the program comes to a new source line or jumps back) (`StosLinesSinceFrame`, reset by `AmosPresent`).

Machine code runs on `StosMachine`, the 68000 of the SNDH player (`M68000`) with the ST's memory
map laid over STOS mode: low memory with the vectors and the system's variables, the screens as
ST screen memory (`$100000` + 64 KB a screen, made from and written back to the screens' colour
numbers), banks 1 – 15 at `$900000` + 256 KB a bank, the sound chip, the palette and the MFP.
`call` runs a routine to its end on the program's thread, with the registers of `dreg` and `areg`
(`AmosRunner.StosDregs`/`StosAregs`); a routine that does not return in 50 seconds of 68000 time
is an error. The handful of TOS calls such routines make (Super, Supexec, Setexc, Dosound, Xbtimer,
Giaccess, Physbase, Setpalette ...) are done by `StosMachine.SystemCall`. What a routine leaves
running, its routines in the VBL list (`$4CE`), its own VBL vector or MFP timers, runs on the audio
thread: `StosSound.Render` gives `StosMachine` (an `IStosBackground`) each sample's 68000 time, so
its writes to the chip are heard when they are made, as in `SndhSound`. `StosMachine.Lock` keeps the
two threads apart; the audio thread skips a buffer rather than wait for a `call`. `peek`, `poke`,
`copy`, `fill` and `bload` to an address go through the same memory map.

### 4.7 C64 mode

A program whose first line starts with `' C64 mode` (`C64Dialect.Marker`) is a Commodore 64 BASIC V2
program, and runs on AMOS mode as STOS mode does. `C64Dialect.ToAmos` crunches every line as the C64
does (`C64Basic.Crunch` in Core: keywords are found anywhere outside strings, REM and DATA, in the
C64's order) and reads the tokens with the C64's rules: spaces do not count, a variable is known by
its first two letters (`A%` becomes `A__I`), arrays without a `DIM` get one of 11 places before the
first line, `DEF FN` is put in where `FN` is used, and expressions are written out with brackets in the
C64's order (`^`, unary minus, `* /`, `+ -`, comparisons, `NOT`, `AND`, `OR`). Strings are PETSCII,
one character a code; codes that are not plain characters become `C64_CHR$(n)`. The C64's own things
become `C64 <Command>` (Print, Input, Poke, Sys, Wait ...) and `C64_` functions, carried out by
`AmosRunner.C64Mode.cs`. `AmosMachine.C64` is set; `AmosStore` then keeps decimals in every variable
but `__I` ones (which take `INT`'s whole number) and `AmosWholeDivision` is off, so `7/2` is 3.5, while
true is still -1 and `AND`/`OR` work on bits.

`C64Machine` is the C64: 64 KB of RAM, colour RAM, the VIC-II's and the CIAs' registers, banking by
the processor port at `$01`, and the character ROM (`C64Font`, read from the C64 Pro Mono font). PRINT
goes through its screen editor (`Out`, as the C64's CHROUT), which keeps its cursor, colour and screen
page in the C64's own places (211, 214, 646, 648), and the keyboard is scanned once a frame into the
keyboard buffer (631, 198) that GET and INPUT read. At every frame (`C64Present`, from `AmosPresent`)
`C64Machine.Render` draws the picture from memory into AMOS screen 0, 384 x 272 with the border: text,
multicolour, extended colour and bitmap modes, scrolling, and sprites with their collisions. The main
loop adds `C64CyclesPerStatement` of the C64's time for each statement and lets a frame go by after
a frame's worth (19656 cycles), which keeps the C64's BASIC speed; the raster line, TI and the CIA
timers are worked out from that time.

`C64Files` (`C64Machine.Files`) is the KERNAL's files and its devices: `C64 Open`, `Close`, `Printf`
(PRINT#), `Inputf` (INPUT#), `C64_GETF$` (GET#) and `Cmd` go to it. The drive (8 – 11) and the datasette (1)
are the project folder, a C64 file `NAME` of type SEQ being `NAME.seq` there, as `D64Disk.Extract` writes
them; files written are kept in memory and written when they are closed (or the program ends). The
command channel (15) keeps the 1541's status text and takes S, R, C, I, V, N (which leaves the folder
alone) and UJ. `C64 Load` of a BASIC program throws `C64ChainException`: the main loop's handler keeps
the variables in it, and `ExecuteAsync`, a loop round `ExecuteOnceAsync`, runs the loaded program on the
same `C64Machine` with them. Other files go into memory at their address, and the line goes on with
`Goto` to the first line, as the C64 starts a program again after a LOAD.

Commands on channel 15 are done when the `PRINT#` ends (its EOI), not at a RETURN, since `P` and `M-W`
carry bytes. Direct access works on a disk image `D64Disk.Build` makes from the folder's files (cached
until a file changes); `"#"` channels are the drive's buffers 0 – 4 in `C64Files.DriveRam` ($0300 – $07FF),
and U1/B-R, U2/B-W, B-P, B-A, B-F, M-R and M-W work on them. The blocks a program writes or allocates
are kept in the folder's `.c64blocks` (track, sector, 256 bytes each), and `Build` leaves them out
when it places the files, so they stay where the program put them. REL files are `NAME.rel` with the
records one after another; their lengths are in `.c64rel` (`NAME=64`), which `Extract` writes from a
.D64 too. A string holds a byte 97 – 122 as U+E000 + code (`C64Machine.FromPetscii`), so `CHR$` and
`GET#` give back the byte they were given.

Raster effects: `LogWrite` keeps each write to the VIC's registers (0 – $2E), to the VIC bank
(CIA 2) and to the sprite pointers with the raster line it was made on, in two logs: one for the main
thread (BASIC and SYS, swapped at `Frame`) and one for the interrupts in the background (on the audio
thread, swapped when the CPU's cycles pass a frame, the line from `Cpu.Cycles`). BASIC itself logs only
$D020 – $D024, so a sprite moved with POKE is not torn. `Render` takes the last whole frame of each log,
starts from its last writes (the registers as the frame before left them) and draws bands of rows with
`RenderLines`, each with the registers as they were from its line; with no writes it draws the frame in
one go. The picture's top row is raster line 16. `Raster` ($D012) is read from the same clock as the
code reading it, so a loop waiting for a line in SYS sees the line move.

`USR` (`C64Machine.Usr`) puts its number in FAC1 ($61 – $66), runs the code at 785/786 at once (at most
a second of C64 time) and takes FAC1 back. BASIC's number routines that such code calls (`$B1AA`,
`$B391`, `$B7F7`, `$BBA2`, `$BBD4`, FADD, FMULT, FDIV, FOUT and others) are traps in `FloatTrap`.

`C64Sound` (Core) plays the SID (`SidChip`). Each write carries the C64's time when the program made it,
and the audio thread plays the writes that far apart, a little later. `SYS` runs the 6510 (`Mos6502`)
on the program's thread a frame at a time, with interrupts from CIA 1's timer and the raster; a small
stand-in for the KERNAL (as in `SidPlayer`'s `C64`) and `C64Machine.Trap` do the ROM routines machine
code calls most (CHROUT, GETIN, PLOT, clearing the screen, STROUT). When a SYS leaves its own interrupt
routine behind, the 6510 waits at an idle loop and its interrupts run on the audio thread through
`IStosBackground`, as in STOS mode. A `.PRG` with machine code after its BASIC keeps it in the file:
the import adds `' C64 memory: FILE.PRG` and `C64 Memory` loads the file at its address. The program
itself is put at `$0801`. `C64Basic` reads and writes `.PRG` files (petcat's listing style,
with `Petscii`'s `{clr}` names), and `D64Disk` reads `.D64` disk images.

## 5. A frame: from `WAIT VBL` to the screen

Layers are `GpuLayer`s in `AmosGraphics.ActiveFrame`, each with one `WriteableBitmap` at the
game's resolution. Drawing commands (`PLOT`, `BAR`, `PRINTG`, `TILE DRAW` …) write straight into
it on the BASIC thread. Sprites, bobs and `FONT PRINT` texts are kept as lists and drawn on top
when the screen is drawn.

```mermaid
sequenceDiagram
    participant AR as BASIC thread (WAIT VBL)
    participant G as AmosGraphics
    participant DC as DisplayClock
    participant V as AmosGpuView (UI)
    participant R as ScreenDrawOperation (render)

    AR->>G: TickSpriteFades, TickLayerFades, TickSpriteEffects
    AR->>G: EndFrame, layer timers += 1/60 s
    AR->>AR: AnimationManager.Tick (ANIM sequences)
    AR->>G: PresentFrame  (snapshot: sprites, texts, 3D objects, shader values, visible layers)
    AR->>DC: await WaitFrameAsync
    V->>V: OnRefresh  (RequestAnimationFrame, every screen refresh)
    V->>G: LatchShownFrame  (lock in the presented frame, copy pixels)
    V->>DC: Tick  → WAIT VBL may return
    DC-->>AR: the frame is due (60 a second)
    AR->>G: BeginFrame  (draw the next frame)
    V->>R: Render → ScreenDrawOperation
    R->>R: per layer: LayerDrawOperation.DrawTo  (bitmap + 3D objects + texts + sprites through the layer shader)
    R->>R: PAPER and PRINT text when CRT is on (DrawConsole)
    R->>R: scale to the window: whole pixels, then smoothly ("sharp bilinear"), or DrawCrt
```

**Handover.** The frame is handed over *before* the wait. That way the refresh always shows the
frame the program has just finished, with everything from the same frame.

**DisplayClock.**
- `WAIT VBL` follows the window's real refreshes: every refresh at 60 Hz, every second one at
  120 Hz.
- After 100 ms without refreshes it falls back to a timer (a hidden window, tests).
- Two refreshes within 3 ms count as one (`IsDuplicateRefresh`).

**The layer shader** (`Shaders.cs`, `RasterShaderCode`) does in one pass, per layer:
- scrolling,
- raster bars,
- `RASTER COLOUR` (raster on one colour),
- `PARTICLE` weather,
- other effects.

**3D objects** (`Scene3D.cs`, state in `AmosGraphics.ThreeD.cs`): `OBJECT`, `CAMERA`, `LIGHT`.
- The shapes (`Mesh3D`) are lists of triangles, never changed once made.
- `Renderer3D` turns and projects the corners on the CPU, shades them per corner, cuts them at
  the near plane, sorts all the triangles of a layer from the back to the front (no depth
  buffer) and draws each run from one object with one `DrawVertices`, the texture times the
  corner colours.

**Measuring.** `AMOS_FRAMELOG=file` logs every refresh, `WAIT VBL` and draw (`FrameLog.cs`).

## 6. Sound

Two engines share the BASS output:

- **ChiptuneSynth** – a synthesizer written in C#: `PLAY` commands and melodies, the tracker's
  songs and sound effects (`TRACK`), and the tracker window's preview.
- **AudioEngine** – BASS's own streams: sample files (`SAM PLAY`, sound effects) and music
  modules (`MUSIC` with `.mod` files).

### 6.1 One sample of the synth

BASS calls the stream callback for a buffer of stereo samples. For every sample:

```mermaid
flowchart TB
    CB["StreamCallback (BASS)"] --> RS["RenderStereo"]
    RS --> RF["RenderFrame"]
    RF --> TS["TrackSample<br/>new song? run queued commands,<br/>sound effects, then one tracker tick<br/>every 2.5 / tempo seconds"]
    TS --> TT["TrackTick<br/>ReadRow (tick 0) → TickEffects → UpdateTrackVoice<br/>→ AdvanceRow after Speed ticks"]
    RF --> RV["RenderVoice × 8"]
    RV --> RD["RenderDry"]
    RD --> SQ["StepSequencer<br/>(PLAY MUSIC notes and {effects})"]
    RD --> NM["NextModulation<br/>LFO 1 and 2 → pitch, volume, cutoff,<br/>resonance, pulse width, osc 2, pan"]
    RD --> OS["Oscillator (osc 1) + Oscillator (osc 2), mixed<br/>PolyBLEP pulse and saw, triangle, sine, noise"]
    RD --> EN["NextEnvelope (ADSR) × volume × tremolo"]
    RD --> FI["ApplyFilter<br/>state variable filter + filter envelope + LFO"]
    RV --> EC["echo: delay line per voice"]
    RF --> PN["pan → left and right, + sound effect clips"]
    PN --> SC["SoftClip → output"]
    RV --> SCOPE["_scope: the last samples per channel<br/>(oscilloscopes)"]
```

Notes:

- **A tracker song** is compiled once (`CompileSong`, `CompileInstrument`), from the
  `TrackerSong` read from the `.amostrk` JSON, into `TrackData` and `TrackInstrument`s with
  everything in the synth's units.
- **Instrument settings on a note.** `TriggerTrackNote` starts a note and calls
  `SetVoiceFromInstrument`. When an instrument is changed while it sounds,
  `TrackInstrumentChanged` calls `SetVoiceFromInstrument` again without starting the note, so a
  turn of a knob is heard at once.
- **Mono render.** `Render` (mono) is the middle of the stereo mix. The tests measure with it,
  and a voice in the middle sounds exactly as in mono.
- **WAV export.** `RenderSong` renders a song faster than real time, for the export (`WriteWav`).
- **Where the settings come from.** The same synth settings come from three places:
  - **tracker instruments:** `TrackerInstrument` → `CompileInstrument`;
  - **`PLAY` commands:** `SetOsc2`, `SetLfo`, `SetEcho`, `SetPan` …;
  - **`{ }` effects in melodies:** `ParseEffect`.

  The LFO parsing (`MakeLfo`) is shared, so they all mean the same.

### 6.2 The tracker window

`TrackerWindow` keeps a `TrackerSong` and its parts:

- **`PatternView`** – the pattern grid, keys, editing, mute and solo;
- **`ChannelScopes`** – an oscilloscope and level meter per channel; click to mute,
  right-click for solo;
- **the instrument page**:
  - `InstrumentScope`;
  - the graphs in `InstrumentGraphs.cs`;
  - `Knob`s, sliders and choice buttons;
- **`InstrumentLibraryWindow`** – the instrument library (`InstrumentLibrary`, files in
  `Sound/Instruments/<category>/`).

Every edit goes through `EditInstrument` or the pattern's own editing. These:

- push an undo step (the whole song as JSON);
- tell the synth: `TrackUpdate` while playing, `TrackInstrumentChanged` for sounding notes.

## 7. The editors

| Window | Works on | Notes |
|---|---|---|
| `SpriteEditorWindow` | a sprite in `AmosGraphics` (its frames are `WriteableBitmap`s) | <ul><li>tools from `GridTools` (line, rectangle, ellipse, fill) on BGRA pixels</li><li>"Pictures in the program" from `ProgramAssets.Find`</li><li>the sheet dialog guesses frames with `SheetGuess`</li></ul> |
| `MapEditorWindow` | the tile bank and map in `AmosGraphics` | <ul><li>the same `GridTools` on tile numbers</li><li>`MapView` and `TilePaletteView` draw it</li><li>figures for marker tiles are kept in the map file and ignored by `MAP LOAD`</li></ul> |
| `TrackerWindow` | a `TrackerSong` | see 6.2 |
| `CrtSettingsWindow` | `AmosGraphics.Crt*` | shows the `SCREEN CRT` line to copy |
| `FoldersWindow` | `Workspace` | |
| `ArrayViewerWindow` | an array from the variable watch | elements can be changed while paused |

`ProgramAssets.Find(programText)` reads the program's `SPRITE`, `IMAGE`, `TILE` and `MAP LOAD`
lines (with their sizes, or sizes from file names like `_W32_H56_B11`). That is how the editors
offer "the files in the program".

## 8. Exporting and releasing

```mermaid
flowchart LR
    EXP["Project → Export app<br/>(ExportDialog)"] --> AX["AppExporter.RunAsync"]
    AX --> PY["Tools/export_app.py<br/>dotnet publish + the game file<br/>+ its graphics and sounds"]
    PY --> OUT["Export/ (Mac .app, Windows folder)"]
    OUT --> GP["the app starts → GamePlayer<br/>runs the bundled game"]

    TAG["git tag v*"] --> CI["GitHub Actions release.yml"]
    CI --> BR["Tools/build_release.py<br/>the IDE for Mac and Windows"]
    BR --> REL["GitHub release: two zips"]
```

`tests.yml` runs the tests on macOS and Windows for every push. Failed tests, or the end of the
output when the run crashes, appear as annotations on the run.

## 9. Generated content

Some files are made by scripts, so edit the script, not the file:

| File | Made by |
|---|---|
| `Projects/foresthop.amosproj`, `Graphics/ForestHop/level.amosmap` | `Graphics/ForestHop/build_game.py` |
| `Graphics/ForestHop/*.png` | `Graphics/ForestHop/generate_assets.py` |
| `Sound/Instruments/**/*.amosinst` | `Tools/build_instruments.py` |
| `Sound/Tracker/acid_sunrise`, `deep_space`, `pixel_rush` | `Tools/build_songs.py` |
| `Documentation/AMOS Like Basic - Manual.pdf` | `Tools/build_manual.py` from `Documentation/Manual/*.md` |

## 10. Tests

`Tests/` is an xUnit v3 project. Window tests run with `Avalonia.Headless` (real Skia drawing,
no screen), so they can capture frames.

| Test helper | What it does |
|---|---|
| `BasicRunner.Run(program, seconds, …)` | runs a BASIC program in a hidden window; returns the printed lines, errors, variables and optionally a captured frame. `input:` feeds `INPUT`, `onStep:` acts as the debugger's pause |
| `Repo.PathOf(...)` | files in the repository |
| synth tests | `ChiptuneSynth.ManualRendering = true`, then `Render` / `RenderStereo` into buffers and measure pitch and loudness |

The main groups:

- `LanguageTests` – the BASIC language;
- `ProgramTests` – every example runs;
- `GraphicsTests`, `FontTests` – drawing;
- `SynthTests`, `InstrumentLibraryTests` – the synth, the instruments and the songs;
- `TrackerEditorTests`, `TrackerViewTests` – the tracker window;
- `WorkspaceTests`, `DebugVariablesTests`, `SpriteEditorTests` – the other parts.

## 11. Where to start for a change

| To change … | Start in |
|---|---|
| a BASIC command | the `case "NAME":` in `AmosRunner.ExecuteAsync`; its sub-commands in `Words(...)` in `AmosRunner.Compiled.cs`; the manual in `42-commands.md` |
| a function | `BuiltinFunctions` in `AmosRunner.Compiled.cs` (and `ParseFactor` for the old path); `43-functions.md` |
| how the screen is drawn | `ScreenDrawOperation` / `LayerDrawOperation` in `AmosGraphics.cs`, the shaders in `Shaders.cs`; read `Info.txt` first |
| 3D objects | `Scene3D.cs` (shapes, camera, drawing) and `AmosGraphics.ThreeD.cs` (the program's objects) |
| AMOS mode | `AmosDialect.cs` (AMOS text to our statements), `AmosRunner.AmosMode.cs` (the commands), `AmosMachine.cs` (the screens); see 4.5 |
| STOS mode | `StosDialect.cs` (STOS text to AMOS text), `AmosRunner.StosMode.cs` (the commands), `AmosMachine.Stos.cs` (the screens), `StosMachine.cs` (machine code); see 4.6 |
| C64 mode | `C64Dialect.cs` (C64 BASIC to AMOS text), `AmosRunner.C64Mode.cs` (the commands), `C64Machine.cs` (memory, screen editor, VIC-II, SYS), `C64Files.cs` (files, disk drive, LOAD/SAVE), `C64Basic.cs` and `C64Sound.cs` in Core; see 4.7 |
| frame timing | `DisplayClock.cs`, `PresentFrame` / `LatchShownFrame`; measure with `AMOS_FRAMELOG` |
| the synth's sound | `RenderDry`, `NextModulation`, `Oscillator`, `ApplyFilter` in `ChiptuneSynth.cs` |
| a tracker effect | `ReadRow` / `TickEffects` in `ChiptuneSynth.Tracker.cs` |
| an instrument setting | `TrackerInstrument` (`Tracker.cs`) → `CompileInstrument` → `SetVoiceFromInstrument`, and a knob on the instrument page |
| the IDE | `MainWindow.axaml(.cs)`; themes in `AmosThemes.cs` and `ThemeResources.cs` |
