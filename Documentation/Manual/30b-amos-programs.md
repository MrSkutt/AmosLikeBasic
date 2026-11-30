# Running AMOS programs

AMOS Like Basic is inspired by AMOS, but its language is not quite the same. To run a program written for AMOS Professional on the Amiga, AMOS Like Basic has an **AMOS mode**. In it the program follows AMOS's own rules, and the screens work as on the Amiga.

## Importing a program

Choose **Project → Import AMOS program...** and pick the program. AMOS saves its programs in its own format (`.amos`), which cannot be read yet. Use a text version instead:

- many collections have a `.amo` or `.asc` file next to each `.amos` file;
- in AMOS itself, **Save Ascii** makes one.

The program opens in the editor with this line at the top:

```text
' AMOS mode: this program follows AMOS Professional's rules
```

That line is what turns AMOS mode on, so leave it there. Run the program as usual. When you save it, it becomes an ordinary project. Save it in the same folder as the AMOS file, so that it finds its pictures and music: in AMOS mode a file name such as `"assets/ball.iff"` is looked for next to the project first.

You can also write AMOS code yourself. Start a new program with the line above, and the rest is AMOS:

```text
' AMOS mode
Screen Open 0,320,256,16,Lowres
Palette $000,$F00,$FF0
Cls 0
Ink 1 : Bar 40,40 To 280,216
Ink 2 : Circle 160,128,60
Wait Key
```

## What is different in AMOS mode

AMOS mode follows AMOS where it differs from AMOS Like Basic:

| | AMOS mode | AMOS Like Basic |
|---|---|---|
| Numbers | whole numbers, unless the variable ends in `#` (`A#`) or a number has decimals (`2.5`) | always decimals |
| `7 / 2` | 3 | 3.5 |
| True | -1 | 1 |
| `AND`, `OR`, `NOT` | work on the bits too (`J and 16`) | true or false |
| Angles in `Sin`, `Cos` | radians, or degrees after `Degree` | degrees |
| Procedure variables | the procedure's own, unless `Global` or `Shared` | shared, unless `LOCAL` |
| `Data` | read in the order of the program; `Restore` goes to a label | needs a label and `RESTORE` |
| A variable and an array | can have the same name (`A` and `A()`) | cannot |

`Qsin(angle, radius)` and `Qcos` go round in 1024 steps, as AMOS's fast sine tables do.

## The screens

AMOS draws on screens with a palette: every dot holds a colour number, and the palette says what colour each number is. AMOS mode keeps its screens the same way, so:

- `Palette`, `Colour` and the `Ink`, `Paper` and `Pen` numbers work as in AMOS;
- colour 0 is see-through on screens in front of others;
- `Rainbow` changes one colour on every line, as the copper does;
- `Dual Playfield` puts one screen in front of another, the back one in colours 8 – 15 of the front;
- `Screen Display`, `Screen Offset` and `Screen Copy` work, so scrolling screens wider than the display scroll;
- the blitter's bitplane tricks for filled vectors, `Blitter Clear`, `Blitter Fill` and `Turbo Draw` with a negative plane, work dot for dot.

The first screen opened decides the size of the game window: a 320 x 256 screen makes a 320 x 256 game, scaled up to the window.

`Load Iff` reads IFF pictures from Deluxe Paint and other Amiga programs. `Get Bob`, `Bob`, `Paste Bob` and `Sprite` use images grabbed from a screen. `Track Load` and `Pt Play` play MOD modules.

## What does not work yet

Some programs talk straight to the Amiga's hardware: they write copper lists with `Doke` and `Loke`, or use AMOS's animation language AMAL. AMOS mode cannot do that yet. Such commands are left out, and the log says which ones and on which line when the program starts:

```text
Line 29: Doke is not supported in AMOS mode and is left out
```

The program then runs without that part, which is often enough to see most of it. Functions that read the Amiga's memory, such as `Peek`, `Leek` and `Logbase`, give 0.

Not supported yet either:

- AMOS's own `.amos` files and banks (`.abk`) of sprites, icons and music;
- `Fade`, `Sort` and the icon commands (`Get Icon`, `Paste Icon`);
- the mouse: `Mouse Key` is always 0. The arrow keys and space are the joystick (`Joy`, `Jleft`, `Fire`).

> **Try it:** Import an AMOS example, run it, and change a colour in its `Palette` line.
