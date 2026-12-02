# Running ZX Spectrum programs

The ZX Spectrum was the home computer of the 1980s in Britain and much of Europe, and thousands of games and programs were typed in from magazines and books. AMOS Like Basic runs Spectrum BASIC programs in **Spectrum mode**. It works the way C64 mode does (see the chapter before this one), but follows the Spectrum's rules on a Spectrum's screen, with its colours, its border and its beeper.

To see it at work, open **ZX Spectrum Bounce** under **Project → Examples**: a Spectrum program with a ball of its own graphic that bounces and beeps.

## Importing a program

Choose **Project → Import AMOS, STOS, C64 or Spectrum program...** and pick the program:

- a tape, `.TAP` or `.TZX`, as Spectrum emulators and archives keep programs. The first BASIC program on it is imported;
- a listing as text (`.bas` or `.txt`) with a number in front of every line, written the way the tool zmakebas reads it (see below).

The program opens in the editor with this line at the top:

```text
' Spectrum mode: this program follows ZX Spectrum BASIC's rules
```

That line turns Spectrum mode on, and the bar above the editor shows **SPECTRUM MODE**. The editor keeps the mode even if the line, or all of the program, is deleted, and the badge in the bar changes it.

Many programs on tapes load a picture or some bytes after themselves with `LOAD "" SCREEN$` or `LOAD "" CODE`, or the next program with `LOAD ""`. Those parts stay on the tape, and a second line tells the program where it is:

```text
' Spectrum tape: GAME.TAP
```

Save the program as a project in the same folder as the tape, so that it finds it.

To take the program back to a Spectrum, or to an emulator, choose **Project → Export as AMOS, STOS, C64 or Spectrum file...**. It is written as a `.TAP` tape that starts the program when it is loaded with `LOAD ""`. Every line needs its line number.

You can write Spectrum programs yourself too. Choose **Project → New → ZX Spectrum program**, or start with the line above:

```text
' Spectrum mode
10 BORDER 1: PAPER 1: INK 7: CLS
20 PRINT AT 10,8;"HELLO, SPECTRUM!"
30 BEEP .2,12
```

## Listings and their graphics

On a Spectrum every keyword is one key, so a listing only has to write the words: `GO TO` and `GOTO` are the same, as are `GO SUB` and `GOSUB`. Write the keywords as words of their own, with a space or a sign on each side; a keyword inside a name is not one.

The Spectrum's own characters are written with a backslash, as zmakebas writes them:

- `\a` to `\u` are the user-defined graphics A to U (some listings write them `Ⓐ` to `Ⓤ`, which works too);
- the block graphics are `\` and two signs, one for the left half of the square and one for the right: a space for nothing, `'` for the top quarter, `.` for the bottom one and `:` for both. `\::` is a full square, `\''` its top half;
- `£` and `©` are themselves, `\\` is a backslash, and any character is `\{code}`, such as `\{16}`.

## What is different in Spectrum mode

Spectrum mode reads a program as the Spectrum does:

- A numeric variable's name may be long and have spaces in it (`high score` is `highscore`). A string variable, an array and the variable of a `FOR` are one letter.
- Every number has decimals. Comparisons give 1 for true. `a AND b` is `a` if `b` is true and 0 if not, `a OR b` is 1 if `b` is true and `a` if not, and `a$ AND b` is `a$` or `""`.
- Functions take what follows them: `SIN x*2` is `(SIN x)*2`, and `SIN (x*2)` needs its brackets.
- Arrays count from 1 and need a `DIM`. A string array's last size is the length of its strings: after `DIM n$(10,8)` each `n$(i)` is 8 characters, filled out with spaces or cut to fit.
- Strings are cut with `TO`: `a$(2 TO 5)`, `a$( TO 3)`, `a$(4 TO )`, and `a$(3)` is one character. `LET a$(2 TO 4)="xyz"` puts characters in the middle of a string.
- `GO TO` and `GO SUB` a line that is not there go on at the next line, and the line may be worked out: `GO SUB 1000+n*10`. `RESTORE 100` reads `DATA` from line 100 on.
- `DEF FN` with several parameters, and string functions (`DEF FN a$(x)`), work. `RND` gives the Spectrum's own numbers, and `RANDOMIZE n` starts them where the Spectrum would.
- When a program stops, the report comes in the lower part of the screen, as on the Spectrum: `0 OK, 30:1`, `9 STOP statement`, `6 Number too big`, `B Integer out of range` and the rest.

On top of that:

- **The screen.** The screen is in the Spectrum's memory at 16384, with its colours at 22528: each square of 8 × 8 pixels has one ink and one paper colour, and `BRIGHT` and `FLASH`. A `POKE` there shows, `PEEK` reads back what was printed, and colours clash as they did. `INK`, `PAPER`, `FLASH`, `BRIGHT`, `INVERSE` and `OVER` work on their own (from then on) and inside `PRINT`, `PLOT`, `DRAW` and `CIRCLE` (for that statement only), with 8 for "as it is" and 9 for "contrast". `BORDER` sets the border; changing it quickly makes bands, as on the Spectrum.
- **PRINT.** `PRINT` works as the Spectrum's: `AT`, `TAB`, `,` and `'`, the control codes inside strings (`CHR$ 16` for INK and so on), and `PRINT #0` or `#1` for the two lines at the bottom. When the screen is full it asks `scroll?`; a key goes on, and `N`, `SPACE` or BREAK stops. `POKE 23692,255` lets a program scroll on without asking. `ATTR (y,x)` and `SCREEN$ (y,x)` read the screen back.
- **Graphics.** `PLOT`, `DRAW` (with a third number, an arc), `CIRCLE` and `POINT`, with y from the bottom, as on the Spectrum. `PEEK 23677` and `PEEK 23678` give the last point.
- **Your own characters.** The user-defined graphics are at `USR "a"` (65368) and are changed with `POKE`. The character set is at 15616 and found through CHARS (23606), so a `POKE` to 23606 and 23607 gives a font of your own.
- **The keyboard.** `INKEY$` gives the key held, as the Spectrum gives it: small letters, capitals with Shift (CAPS SHIFT). Ctrl or Alt is SYMBOL SHIFT. `IN 65278` and the other half rows read the keyboard as the Spectrum's games do, and `IN 31` is a Kempston joystick on the cursor keys and space. `PAUSE 0` waits for a key, `PAUSE n` for n fiftieths of a second or a key. Esc is BREAK.
- **INPUT** reads a line in the lower part of the screen, with its prompts, `AT` and colours; a string is typed between quotes, and `INPUT LINE a$` reads one without them.
- **Sound.** `BEEP` plays on an emulated beeper and waits while it plays, as on the Spectrum. `OUT 254` sets the border and moves the loudspeaker.
- **Speed.** Spectrum mode runs about as fast as BASIC on the Spectrum: `FOR k=1 TO 1000: NEXT k` takes four and a half seconds.
- **Tapes.** `LOAD "" SCREEN$` and `LOAD "name" CODE` read the next blocks from the program's tape, `LOAD ""` runs the next program on it in place of this one, and `SAVE "name"` writes the program as `name.tap` in the project's folder.
- `LPRINT` writes in the log.
- **Machine code.** `USR 32768` (in `RANDOMIZE USR`, `PRINT USR` or `LET x=USR`) runs machine code on an emulated Z80 with the Spectrum's memory, until it returns to BASIC with its value in BC. Code that never returns, a whole game, runs a frame at a time as on the Spectrum, with the interrupt fifty times a second (`IM 1`, or `IM 2` through the table that I points to). It reads the keyboard and the Kempston joystick with `IN`, and changes the border and moves the loudspeaker with `OUT`, so beeper music plays. An `IM 2` routine still running when the code returns, music most often, goes on while BASIC runs. `CLEAR n` sets RAMTOP, and `LOAD "" CODE` puts the code where it goes. The Spectrum's ROM cannot come with AMOS Like Basic, so the routines machine code calls most are done by Spectrum mode itself: printing with `RST 16` and `PR-STRING`, `CLS`, `BEEPER`, `CHAN-OPEN`, `WAIT-KEY`, `BREAK-KEY`, `KEY-SCAN`, `PLOT`, the error reports of `RST 8`, and `LD-BYTES`, which loads the next block from the program's tape, so custom loaders written in BASIC and machine code work.

## What does not work yet

Some programs use parts of the Spectrum that Spectrum mode does not have yet. Their commands are left out, and when the program starts the log says which and on which lines:

- machine code that uses routines of the ROM other than the ones above, such as the calculator (`RST 40`), or that reads BASIC's own lines;
- the Spectrum 128's `PLAY`, its sound chip and its memory banks;
- Microdrives and the commands for them (`CAT`, `FORMAT`, `MOVE`, `ERASE`, `OPEN #`, `CLOSE #`), `MERGE`, `VERIFY`, and `LOAD` and `SAVE` of `DATA`;
- expressions in `DATA` that are not numbers or strings.

The character set is drawn for AMOS Like Basic in the Spectrum's style, as the Spectrum's own is part of its ROM, which cannot come with it. Programs that read the ROM itself get the stand-in there.

> **Try it:** Type `10 PRINT AT RND*21,RND*31; INK RND*7;"\::";: GO TO 10` in Spectrum mode and run it.
