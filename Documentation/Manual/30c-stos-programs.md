# Running STOS programs

STOS BASIC was AMOS's older brother on the Atari ST, by the same author, and many games were written in it. AMOS Like Basic runs STOS programs in **STOS mode**, which works the way AMOS mode does (see the chapter before this one) but with STOS's own rules and an Atari ST's screen.

To see it at work, open **STOS Colour Cycling** under **Project → Examples**: a STOS program that moves rings only by turning the palette.

## Importing a program

Choose **Project → Import AMOS, STOS, C64 or Spectrum program...** and pick the program: a `.BAS` file, as STOS saves them, or a listing as text (`.ASC`), where every line starts with its number.

You can also pick an Atari ST disk image (`.ST` or `.MSA`). Its files are copied into a folder next to it, with the name of the disk, and if there are several programs on it you choose one. ST programs name their files from the top of the disk, such as `"\screens\title.neo"` or `"A:\music.mbk"`; STOS mode looks for them from the top of that folder, and capitals do not matter. A disk with only ready-made programs (made with the STOS compiler) has nothing to import, and the log says so.

The program opens in the editor with this line at the top:

```text
' STOS mode: this program follows STOS BASIC's rules
```

That line turns STOS mode on. The editor keeps the mode even if the line is deleted, and the badge in the bar above the editor changes it. A `.BAS` file often has memory banks saved with it, such as screens, sprites and music. They stay in the `.BAS` file, and a second line reads them when the program runs:

```text
' STOS banks: GAME.BAS
```

Save the program as a project in the same folder as the `.BAS` file, so that it finds its banks and pictures. The project keeps the program in STOS, line numbers and all, and the bar above the editor shows **STOS MODE**.

To take the program back to an ST, choose **Project → Export as AMOS, STOS, C64 or Spectrum file...**. It is written as a `.BAS` file, as STOS saves them, with the banks of the `.BAS` file it came from. Every line needs its line number; comment lines without one are left out.

You can write STOS code yourself too. Choose **Project → New → STOS program**, or start with the line above, and give every line a number:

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

STOS mode has AMOS mode's numbers: whole numbers unless a variable ends in `#` or a number has decimals, `7 / 2` is 3, and true is -1. STOS moved its sprites fifty times a second whatever the program did, so a program could wait in a loop such as `repeat : until movon(1)=0` without `wait vbl`. STOS mode lets a frame go by after as many lines as an ST would run in one, so such loops work, and programs without `wait vbl` run at about the speed they had on the ST. On top of that:

- **Line numbers.** `goto 100`, `gosub 1000`, `on x goto 10,20,30` and `restore 500` go to line numbers. The number can be worked out as the program runs, as in `gosub 5000+level*100`.
- **The screens.** The ST shows one screen, `physic`. Programs draw on `logic`, which is `physic` unless the program draws behind the scenes. `back` is the screen behind the sprites. `logic=back`, `screen swap`, `screen copy back to physic` and `cls back` work as in STOS. A screen bank (`reserve as screen 5`) is a screen of its own, and its number can be used wherever a screen goes.
- **Colours.** The ST has one palette of 16 colours with 8 steps each, so `$700` is the reddest red and `$777` the brightest white the ST has, a light grey on today's screens. STOS mode shows them as the Hatari emulator does, and takes the STE's half steps too (`$FFF` is pure white). `palette`, `colour`, `get palette (5)`, `fade` and `shift` change it.
- **Resolutions.** `mode 0` is 320 x 200 in 16 colours, `mode 1` is 640 x 200 in 4 colours and `mode 2` is 640 x 400 in black and white.
- **Pictures.** `load "title.pi1",back` reads Degas pictures (`.PI1` – `.PI3`, packed `.PC1` – `.PC3`) and Neochrome pictures (`.NEO`) into a screen or a screen bank. `unpack 5,physic` unpacks a picture packed with the Compact extension, from a bank or from where `bload` put it. `zoom`, `reduce` and `appear` copy pictures between screens, and `screen$` grabs a block of a screen to put back later.
- **Banks.** `load "sprites.mbk"` loads a bank: sprites become the images of `sprite`, `put sprite` and the like, in the screen's resolution; screens, packed pictures, music and memory banks work too. `bload "file",start(10)` puts a file in memory as it is.
- **Sprites that move by themselves.** `move x 1,"(1,2,100)L"` moves sprite 1 two dots every frame, a hundred times, and then again from the start (`L`); a number before the first bracket is where it starts, and `E` and a number after the last stops the sprite there. `anim 1,"(3,5)(4,5)L"` shows image 3 for five frames, then image 4, and so on. `move on`, `anim on`, `move off`, `anim off` and `move freeze` start and stop them, `movon(1)` tells whether sprite 1 still moves, `detect(1)` gives the colour under it, and `limit sprite` keeps the sprites inside an area of the screen.
- **Music.** `music 1` plays the first tune of the music bank (bank 3) on the ST's sound chip, as STOS's own player does: its notes, envelopes and loops. `music off`, `music freeze`, `music on`, `tempo` and `transpose` work as in STOS.
- **Files.** `open in #1,"scores.dat"`, `input #1,a,b$`, `line input #1,a$`, `print #1,x` and `close #1` read and write files.
- **Text windows.** `windopen 1,5,5,30,10,1` opens a window with a border, `title` names it, and `print`, `locate`, `clw` and `cls` stay inside it. `window n` goes back to another window and `windel` closes one.
- **The sound chip.** `bell`, `shoot` and `boom` play their sounds on the ST's own sound chip, the YM2149, which AMOS Like Basic copies. `play note,delay` plays a note (1 is the lowest C, 12 notes to an octave), and `volume`, `noise`, `envel` and `psg` set the chip as in STOS.
- **Machine code.** `call 8` runs the machine code at the start of bank 8 (or at an address) on an emulated 68000, as on the ST: `dreg(0)=5 : areg(0)=start(8)+60` set the registers it starts with, and `dreg` and `areg` give the ones it ends with. The code sees an ST's memory: the screens (`physic`, `logic`, `back` and screen banks) as ST screen memory, the banks at `start(n)`, the sound chip, the palette and the timers. Music and sound effects that a routine leaves running fifty times a second, or on a timer, play on as the program goes on. `peek`, `poke`, `copy start,end to destination` and `fill start to end,pattern` work on the same memory.
- **Without brackets.** `jleft`, `fire`, `joy`, `x mouse` and `mouse key` need no brackets, as in STOS. `zone`, `set zone` and `collide` tell where sprites and the mouse are.

## What does not work yet

Some programs use parts of STOS that STOS mode does not have yet. Their commands are left out, and when the program starts the log says which and on which lines:

```text
Lines 1890, 1900, 1910, 1920 ...: sprite animation is not in STOS mode yet, and is left out
```

Not in STOS mode yet:

- `get sprite`, which grabs a sprite from a screen;
- extensions other than Compact, such as The Missing Link;
- `trap`, and machine code that changes the screen's address or resolution itself.

> **Try it:** Type the example above, run it, then change the `palette` line to `palette $000,$007,$077,$777`.
