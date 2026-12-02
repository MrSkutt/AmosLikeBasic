# Running C64 programs

The Commodore 64 came with BASIC V2, and thousands of programs were typed in from magazines and books. AMOS Like Basic runs them in **C64 mode**. It works the way STOS mode does (see the chapter before this one), but follows the C64's rules on a C64's screen, with its border, its colours, its sprites and its SID sound chip.

To see it at work, open **C64 Raster Bars** under **Project → Examples**: a C64 program that pokes a raster interrupt into memory and scrolls a text over its colour bars.

## Importing a program

Choose **Project → Import AMOS, STOS, C64 or Spectrum program...** and pick the program:

- a `.PRG` file, as the C64 saves programs;
- a listing as text (`.bas` or `.txt`) with a number in front of every line;
- a C64 disk image (`.D64`). Its files are copied into a folder next to it, and if there are several BASIC programs on it you choose one.

The program opens in the editor with this line at the top:

```text
' C64 mode: this program follows Commodore 64 BASIC's rules
```

That line turns C64 mode on, and the bar above the editor shows **C64 MODE**. The editor keeps the mode even if the line, or all of the program, is deleted, and the badge in the bar changes it.

Many programs are a short BASIC line such as `10 SYS 2061` with machine code after it in the same file. The machine code stays in the `.PRG` file, and a second line puts it in the C64's memory when the program runs:

```text
' C64 memory: GAME.PRG
```

Save the program as a project in the same folder as the `.PRG` file, so that it finds the file.

To take the program back to a C64, or to an emulator, choose **Project → Export as AMOS, STOS, C64 or Spectrum file...**. It is written as a `.PRG` file the C64 can `LOAD`. Every line needs its line number.

You can write C64 programs yourself too. Choose **Project → New → C64 program**, or start with the line above:

```text
' C64 mode
10 PRINT "{CLR}{WHT}HELLO, C64!"
20 POKE 53280,0 : POKE 53281,6
30 FOR I=0 TO 15 : POKE 1104+I,160 : POKE 55376+I,I : NEXT
40 GET A$ : IF A$="" THEN 40
```

## Listings and their colour codes

On a C64 the codes that clear the screen, move the cursor and change the colour are typed inside strings, and a listing writes them in braces: `{CLR}`, `{HOME}`, `{DOWN}`, `{RIGHT}`, `{RVS ON}`, `{WHT}`, `{RED}`, `{5 DOWN}` and so on. Graphics characters are `{SHIFT-A}` or `{CBM-+}`, and any code can be written as `{147}` or `{$93}`. `CHR$(147)` does the same as `{CLR}`.

A listing in small letters, as the C64 emulator VICE writes them, has the shifted letters of a string in capitals; one in capitals, as magazines printed them, has every letter unshifted. C64 mode tells which from the program.

## What is different in C64 mode

C64 mode reads a line as the C64 does:

- Keywords are found anywhere outside strings, so `FORI=1TO10:PRINTI:NEXT` works. A name such as `SCORE` holds the keyword `OR`, and is an error on the C64 as well.
- Spaces do not count, and a variable is known by its first two letters: `SCORE` and `SC` are the same variable.
- `A%` holds whole numbers, `A$` text, and every other variable numbers with decimals (`7/2` is 3.5).
- Comparisons give -1 for true, and `AND`, `OR` and `NOT` work on the bits.
- An array that is used without a `DIM` gets 11 places (0 to 10), as on the C64.
- `DEF FN` and `FN` work.

On top of that:

- **The screen.** `PRINT` writes into the C64's screen memory at 1024 and its colours at 55296, so a `POKE` there shows, and `PEEK` reads back what was printed. The border is `POKE 53280,n` and the background `POKE 53281,n`. The VIC-II chip draws the picture at every frame from memory: text, multicolour and extended colour text, bitmap pictures, your own characters (`POKE 53272`), smooth scrolling, the 38-column and 24-row modes, and blanking the screen.
- **Sprites.** The eight sprites are set with `POKE` as on the C64: their positions from 53248, on and off at 53269, their colours from 53287, their data where the pointers at 2040 point, expanded, multicolour and behind the text. `PEEK(53278)` and `PEEK(53279)` tell which sprites have hit each other and which have hit the picture.
- **Sound.** A `POKE` to the SID's registers (54272 – 54296) plays on an emulated SID, at the moment it was made. A note held for a delay loop is held as long as on the C64.
- **Speed.** C64 mode runs about as fast as BASIC on the C64, so `FOR T=1 TO 1000:NEXT` takes about a second and games without waits keep their speed.
- **The keyboard and joysticks.** `GET` and `INPUT` read the keyboard as the C64 does, through its keyboard buffer (`POKE 198,0` empties it). `PEEK(197)` gives the key held. Joystick 2 is `PEEK(56320)`, and the cursor keys and space work as joystick 2.
- **The clock.** `TI` counts sixtieths of a second, `TI$` is the time as `"HHMMSS"`, and `TI$="000000"` sets it.
- **Machine code.** `SYS 49152` runs machine code on an emulated 6510, with `A`, `X` and `Y` from 780 – 782. It sees the C64's memory and chips. The C64's own ROMs cannot come with AMOS Like Basic, so the calls machine code makes most are done by C64 mode itself: printing a character, reading a key, the cursor and clearing the screen. A routine that a program leaves running fifty times a second (music, most often) goes on playing while the program runs.
- **Raster effects.** Machine code that changes the VIC-II's registers while the picture is drawn, waiting for a raster line or with a raster interrupt, changes it from that line down, as on the C64: split screens with text under a bitmap, bands of colour in the border, and sprites moved down the screen to be used again (a multiplexer). `POKE 53280` and `POKE 53281` from BASIC make bands as well, when they come fast enough. Machine code that never returns keeps running a frame at a time, like a game on the C64, until you stop the program.
- **Files and the disk drive.** The disk drive (device 8, and 9 – 11) is the project's folder: a file `HISCORE` of type SEQ is `HISCORE.seq` in it, a program `GAME.prg`, as the files of a `.D64` disk are when it is imported. `OPEN`, `CLOSE`, `PRINT#`, `INPUT#`, `GET#` and `CMD` work as on the C64, with the names the drive knows: `"0:SCORES,S,W"` writes a SEQ file, `,R` reads it and `,A` adds to its end, `"@0:SCORES"` writes over one there is, and `*` and `?` stand for any letters. `ST` is 64 when the last byte of a file has been read. The drive's command channel 15 tells its status (`INPUT#15,E,E$,T,S` gives `0` and `OK`, or `62` and `FILE NOT FOUND`) and takes its commands for files: `S0:NAME` scratches a file, `R0:NEW=OLD` renames one and `C0:NEW=OLD` copies one. `N0:` (a new disk) leaves the folder as it is. `OPEN 1,8,0,"$"` reads the list of files.
- **Relative files and direct access.** A REL file of records is made with `OPEN 2,8,2,"CARDS,L,"+CHR$(64)` (records of 64 bytes) and kept as `CARDS.rel`; `PRINT#15,"P"CHR$(98)CHR$(N)CHR$(0)CHR$(1)` goes to record `N`, and `PRINT#2` and `INPUT#2` write and read it. A record that is not there yet gives `50,RECORD NOT PRESENT`, and writing it makes it. `OPEN 2,8,2,"#"` opens one of the drive's buffers, and `U1`, `U2`, `B-P`, `B-A`, `B-F`, `M-R` and `M-W` work as on a 1541, on a disk made from the folder's files: track 18 has the directory and the BAM, and the files are on the tracks round it. The blocks a program writes itself are kept in the folder (in `.c64blocks`), so they are there the next time. Code run in the drive itself (`M-E`, `B-E`) is not done. The datasette (device 1) uses the same folder; the screen (3) and the keyboard (0) work as files too, and what is printed on the printer (4) comes in the log.
- **LOAD and SAVE in a program.** `LOAD "NEXT",8` runs the program `NEXT` in place of the one running, with its variables, as programs in several parts do. `LOAD "CODE",8,1` puts a file of machine code or data in memory at its own address, and the program starts again from its first line with its variables, so `10 IF A=0 THEN A=1:LOAD "CODE",8,1` loads it once. `SAVE "NAME",8` saves the program as `NAME.prg`, and `VERIFY` compares it.
- **USR.** `USR(X)` runs the machine code that 785 and 786 point to, with `X` in the floating-point accumulator at 97 – 102, and gives what the code leaves there. The routines of BASIC's ROM that such code calls to turn the number into a whole one and back, and to add, multiply and divide, are done by C64 mode.
- **The end.** When a program ends, the C64 says `READY.`; `STOP` says `BREAK IN` and the line.

## What does not work yet

Some programs use parts of the C64 that C64 mode does not have yet. Their commands are left out, and when the program starts the log says which and on which lines:

- machine code that needs routines of the C64's ROMs other than the ones above, and code run in the disk drive itself;
- raster effects finer than a line, such as changes in the middle of a line, opening the side borders, or screen memory changed while the picture is drawn.

> **Try it:** Type the program `10 PRINT CHR$(205.5+RND(1));:GOTO 10` in C64 mode and run it.
