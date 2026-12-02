# Running AMOS programs

AMOS Like Basic is inspired by AMOS, but its language is not quite the same. To run a program written for AMOS Professional on the Amiga, AMOS Like Basic has an **AMOS mode**. In it the program follows AMOS's own rules, and the screens work as on the Amiga.

To see it at work, open **AMOS Rainbows** under **Project → Examples**: an AMOS program with a copper rainbow.

## Importing a program

Choose **Project → Import AMOS, STOS, C64 or Spectrum program...** and pick the program: an `.amos` file, as AMOS saves them, or a text version (`.asc`, `.amo`), as **Save Ascii** in AMOS makes.

You can also pick an Amiga disk image (`.adf`). Its files are copied into a folder next to it, with the name of the disk, and if there are several AMOS programs on it you choose one. Programs on disks often name their files with the disk in front, such as `"MyDisk:gfx/title.iff"` or `"df0:music/song.mod"`; in AMOS mode such names are looked for from the top of that folder, and capitals do not matter, as on the Amiga. A disk with only ready-made programs (made with the AMOS compiler) has no AMOS code to import, and the log says so.

An `.amos` file often has memory banks saved with it: sprites, icons, packed pictures or music. They are saved next to it as a file of their own, with the program's name and `.abs`, and a line at the top of the program loads them when it runs.

The program opens in the editor with this line at the top:

```text
' AMOS mode: this program follows AMOS Professional's rules
```

That line is what turns AMOS mode on, and the bar above the editor shows **AMOS MODE** (or **STOS MODE**, **C64 MODE** or **AMOS LIKE BASIC** for the other kinds of program). The editor keeps the mode even if you delete the line, or all of the program, and puts the line back when you run or save it. To change the mode, click the badge in the bar and choose another one; that changes the first line too. Run the program as usual. When you save it, it becomes an ordinary project, with the program still written in AMOS. Save it in the same folder as the AMOS file, so that it finds its pictures and music: in AMOS mode a file name such as `"assets/ball.iff"` is looked for next to the project first.

To take the program back to an Amiga, choose **Project → Export as AMOS, STOS, C64 or Spectrum file...**. It is written as an `.AMOS` file, as AMOS Professional saves them, with the banks of its `.abs` file. AMOS tests the program when it loads it, as it does with a program it has not run yet.

You can also write AMOS code yourself. Choose **Project → New → AMOS program**, or start a program with the line above, and the rest is AMOS:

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

The game window is as big as the screens that are shown: a 320 x 256 screen makes a 320 x 256 game, scaled up to the window.

`Load Iff` reads IFF pictures from Deluxe Paint and other Amiga programs. `Load "file.abk"` loads AMOS banks:

- a sprite bank gives the images of `Bob`, `Sprite` and `Paste Bob`, and its colours with `Get Sprite Palette`;
- an icon bank gives the images of `Paste Icon`, and its colours with `Get Icon Palette`;
- a packed picture is unpacked to a screen with `Unpack`;
- a music bank, or a module loaded with `Track Load` or `Load "song.mod"`, plays with `Pt Play` or `Track Play`.

`Get Bob` and `Get Icon` grab images from a screen too. `Fade` fades the colours, and `Sort` sorts an array.

`Reserve As Work` makes a bank of memory, and `Start`, `Poke`, `Doke`, `Loke`, `Peek`, `Deek` and `Leek` work inside it, as AMOS programs use them to keep tables.

## AMAL

AMAL is AMOS's animation language: small programs in a string that move a bob, a sprite, a screen or a rainbow by themselves, one step each frame, while the BASIC program goes on with other things. `Channel` says what a channel moves, `Amal` gives it its program and `Amal On` starts it:

```text
' AMOS mode
Screen Open 0,320,256,16,Lowres
Ink 2 : Circle 8,8,7 : Get Bob 1,0,0 To 16,16 : Cls 0
Bob 1,20,100,1
Channel 1 To Bob 1
Amal 1,"Start: Move 280,0,140 ; Move -280,0,140 ; Jump Start"
Amal On
Wait Key
```

Only the capital letters count in AMAL, so `Move` is `M` and `Jump Start` is `J S`. AMOS mode knows:

| | Does |
|---|---|
| `M dx,dy,steps` | moves so far in so many frames |
| `A n,(image,frames)(image,frames)...` | animates: each image for so many frames, n times (0 for ever), beside the rest of the program |
| `L register=expression` | sets a register: `R0` – `R9` are the channel's own, `RA` – `RZ` are shared with BASIC as `Amreg(0)` – `Amreg(25)`, and `X`, `Y` and `A` are the position and the image |
| `I condition J label` | jumps if the condition holds |
| `J label`, `S:` | jumps to a label: a capital letter and a colon |
| `F R0=1 T 10` ... `N R0` | a loop |
| `P` | waits for the next frame |
| `E` | ends the program |

In an expression `XM` and `YM` are the mouse, `K1` its left button, `J1` the joystick and `Z(n)` a random number from 0 to n.

## The copper

The copper is the Amiga chip that changes the display's registers on given lines: colours, where the bitplanes are, and how far each line moves on. AMOS mode has one too. A program that turns AMOS's own off with `Copper Off` can make its own list in two ways:

- with `Cop Move register,value`, `Cop Wait x,y` and `Cop Swap`, as the AMOS manual shows;
- by writing it into chip memory from `Reserve As Chip Work` with `Doke` and starting it with `Loke $DFF080,address`, as many demos do.

The list can set the colours (`$180` – `$1BE`), the number of bitplanes (`$100`), the display window (`$8E`, `$90`, `$92`, `$94`), the modulos (`$108`, `$10A`, for mirror effects) and the bitplane pointers (`$E0` – `$F6`). `Logbase(plane)` gives the address of a bitplane of the current screen, so a list can show it. `Copper On` goes back to AMOS's screens.

## The mouse

`Mouse Key` is 1 while the left button is down over the game and 2 for the right one, `Mouse Click` tells if a button was pressed since the last time, and `X Mouse` and `Y Mouse` give the position in AMOS's hardware coordinates (`X Screen(X Mouse)` gives the screen's). `Btst(6,$BFE001)` reads the left button the hardware way, and `Btst(7,$BFE001)` the fire button. The arrow keys and space are the joystick (`Joy`, `Jleft`, `Fire`).

## What does not work yet

Some programs use parts of the Amiga that AMOS mode does not have. Such commands are left out, and the log says which ones and on which line when the program starts:

```text
Line 16: Blitter Copy is not supported in AMOS mode and is left out
```

The program then runs without that part, which is often enough to see most of it. Functions that read other parts of the Amiga's memory, such as `Varptr` and `Execall`, give 0, and so do `Peek` and `Deek` outside reserved banks and screens. Commands of AMOS extensions that AMOS mode does not know are left out the same way.

Not supported yet either: samples (`Sam Play`), `Blitter Copy`, saving banks, and the hardware sprites' own registers.

> **Try it:** Import an AMOS example, run it, and change a colour in its `Palette` line.
