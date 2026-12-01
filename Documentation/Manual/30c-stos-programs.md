# Running STOS programs

STOS BASIC was AMOS's older brother on the Atari ST, by the same author, and many games were written in it. AMOS Like Basic runs STOS programs in **STOS mode**, which works the way AMOS mode does (see the chapter before this one) but with STOS's own rules and an Atari ST's screen.

## Importing a program

Choose **Project → Import AMOS or STOS program...** and pick the program: a `.BAS` file, as STOS saves them, or a listing as text (`.ASC`), where every line starts with its number.

The program opens in the editor with this line at the top:

```text
' STOS mode: this program follows STOS BASIC's rules
```

That line turns STOS mode on, so leave it there. A `.BAS` file often has memory banks saved with it, such as screens, sprites and music. They stay in the `.BAS` file, and a second line reads them when the program runs:

```text
' STOS banks: GAME.BAS
```

Save the program as a project in the same folder as the `.BAS` file, so that it finds its banks and pictures.

You can write STOS code yourself too. Start with the line above and give every line a number:

```text
' STOS mode
10 mode 0 : key off : curs off : hide
20 palette $000,$700,$770,$777
30 ink 1 : bar 20,20 to 300,180
40 ink 2 : circle 160,100,60
50 locate 13,12 : pen 3 : print "Hello, ST!"
60 bell : wait key
```

## What is different in STOS mode

STOS mode has AMOS mode's numbers: whole numbers unless a variable ends in `#` or a number has decimals, `7 / 2` is 3, and true is -1. On top of that:

- **Line numbers.** `goto 100`, `gosub 1000`, `on x goto 10,20,30` and `restore 500` go to line numbers. The number can be worked out as the program runs, as in `gosub 5000+level*100`.
- **The screens.** The ST shows one screen, `physic`. Programs draw on `logic`, which is `physic` unless the program draws behind the scenes. `back` is the screen behind the sprites. `logic=back`, `screen swap`, `screen copy back to physic` and `cls back` work as in STOS. A screen bank (`reserve as screen 5`) is a screen of its own, and its number can be used wherever a screen goes.
- **Colours.** The ST has one palette of 16 colours with 8 steps each, so `$700` is full red and `$777` is white. `palette`, `colour`, `get palette (5)`, `fade` and `shift` change it.
- **Resolutions.** `mode 0` is 320 x 200 in 16 colours, `mode 1` is 640 x 200 in 4 colours and `mode 2` is 640 x 400 in black and white.
- **Pictures.** `load "title.pi1",back` reads Degas pictures (`.PI1` – `.PI3`, packed `.PC1` – `.PC3`) and Neochrome pictures (`.NEO`) into a screen or a screen bank. `load "x.mbk"` loads a bank. `zoom`, `reduce` and `appear` copy pictures between screens, and `screen$` grabs a block of a screen to put back later.
- **Text windows.** `windopen 1,5,5,30,10,1` opens a window with a border, `title` names it, and `print`, `locate`, `clw` and `cls` stay inside it. `window n` goes back to another window and `windel` closes one.
- **The sound chip.** `bell`, `shoot` and `boom` play their sounds on the ST's own sound chip, the YM2149, which AMOS Like Basic copies. `play note,delay` plays a note (1 is the lowest C, 12 notes to an octave), and `volume`, `noise`, `envel` and `psg` set the chip as in STOS.
- **Without brackets.** `jleft`, `fire`, `joy`, `x mouse` and `mouse key` need no brackets, as in STOS. `zone`, `set zone` and `collide` tell where sprites and the mouse are.

## What does not work yet

Some programs use parts of STOS that STOS mode does not have yet. Their commands are left out, and when the program starts the log says which and on which lines:

```text
Lines 1890, 1900, 1910, 1920 ...: sprite animation is not in STOS mode yet, and is left out
```

Not in STOS mode yet:

- sprite banks, so sprites have no images yet;
- `move` and `anim`, which move and animate sprites by themselves;
- music banks (`music`);
- packed pictures (`unpack`, from the Compact extension);
- other extensions, such as The Missing Link;
- files and machine code.

> **Try it:** Type the example above, run it, then change the `palette` line to `palette $000,$007,$077,$777`.
