# Sound and music

A game without sound feels empty. AMOS Like Basic has a built-in **synth** that makes sound effects and music in the style of old games consoles, and it can also play sound files and music modules.

> **No sound?** Most sound cards play on channels 1 – 2, and that is where AMOS Like Basic sends its sound. A sound card or mixer with many channels may listen on other ones; the system's own setting for stereo channels is not used. Choose the card and the channels in **View → Sound Output...** (for example *Channels 17 – 18*) and start AMOS Like Basic again.

## Ready-made sound effects

The simplest sounds are ready to use. Write `PLAY` and the name:

```basic
PLAY COIN
WAIT 400
PLAY JUMP
WAIT 400
PLAY LASER
WAIT 400
PLAY HIT
WAIT 400
PLAY POWERUP
WAIT 600
PLAY EXPLOSION
```

| Effect | Good for |
|---|---|
| `PLAY COIN` | picking something up |
| `PLAY JUMP` | jumping |
| `PLAY LASER` | shooting |
| `PLAY HIT` | a hit |
| `PLAY BLIP` | menu choices, button presses |
| `PLAY POWERUP` | a bonus, a new level |
| `PLAY EXPLOSION` | an explosion, a lost life |

If you want sounds of your own, make them in the tracker and play them with `TRACK SFX`; see *Your own sound effects* further on.

## Music with the synth

The synth has eight channels that play at the same time and stay exactly in step with each other. A C64 had three and a NES four, so that goes a long way. Each channel gets a sound type, a volume and a melody:

```basic
PLAY BPM 132
PLAY WAVE 1, "Square"
PLAY WAVE 2, "Triangle"
PLAY WAVE 4, "Drums"
PLAY VOLUME 1, 0.4
PLAY MUSIC 1, "C5:8 E5:8 G5:8 E5:8 F5:8 A5:8 G5:4"
PLAY MUSIC 2, "C3:4 G2:4 F2:4 G2:4"
PLAY MUSIC 4, "BD:8 HH:8 SD:8 HH:8 BD:8 HH:8 SD:8 HH:8"
WAIT MUSIC
```

| Command | Does |
|---|---|
| `PLAY BPM tempo` | tempo in beats per minute |
| `PLAY WAVE channel, "type"` | sound type: `Square`, `Pulse`, `Triangle`, `Sawtooth`, `Sine`, `Noise` or `Drums` |
| `PLAY VOLUME channel, volume` | volume from 0 to 1 |
| `PLAY MUSIC channel, notes` | plays the notes on the channel once |
| `PLAY LOOP channel, notes` | plays the notes over and over |
| `PLAY STOP [channel]` | stops a channel, or all synth music |
| `WAIT MUSIC` | waits until all music has finished |
| `WAIT MUSIC channel` | waits for one channel |

### Notes

A note is written as **name**, **octave** and **length**: `C5:8` is a C in the fifth octave, an eighth note.

- The names are `C D E F G A B`, with `#` for sharp (`C#`, `F#`) or `b` for flat (`Db`, `Bb`).
- Octave 4 is the middle. `A4` is 440 Hz, the note orchestras tune to.
- The length is 1 (whole note), 2 (half note), 4 (quarter), 8 (eighth), 16 (sixteenth) or 32. If you leave out the length, the same as the previous note is used. A dot after the length makes the note half as long again: `C5:4.` is a dotted quarter.
- If you leave out the octave, the same as the previous note is used: `C5:8 E G C6` is C5, E5, G5 and C6.
- `R` is a rest: `R:4` is a quarter rest.

On a channel with `Drums` you play drum sounds instead of notes: `BD` (bass drum), `SD` (snare), `HH` (hi-hat), `OH` (open hi-hat), `CY` (cymbal) and `TM` (tom).

The notes can also be in a text variable: `PLAY MUSIC 1, MELODY$`.

### Music that repeats

`PLAYING(channel)` is 1 as long as the channel is playing, and `ANYPLAYING()` if any channel is playing. This is how you restart the music when it has finished, in the main loop of a game:

```basic nocheck
IF PLAYING(4) = 0 THEN StartMusic
```

If the song should just repeat, `PLAY LOOP` is simpler. The project `Projects/forestsong.amosproj` starts all four channels with `PLAY LOOP`, and since the channels are exactly the same length they stay in step lap after lap.

## Shaping the sound

The sound is worked out while it plays, so everything in this section can be changed at any time, even in the middle of a note. That is how the lively sounds of the C64 and NES were made: a bass that opens up, a melody that wobbles, a chord played so fast that it sounds like three notes at once.

### Envelope: ADSR

`PLAY ADSR channel, attack, decay, sustain, release` decides how each note starts and fades:

- **attack**: how many milliseconds it takes for the note to reach full strength
- **decay**: how many milliseconds it then takes to sink to the sustain level
- **sustain**: the strength while the note is held, 0 – 100
- **release**: how many milliseconds it takes for the note to fade when it is let go

```basic
PLAY WAVE 1, "Square"
PLAY ADSR 1, 2, 150, 0, 50
PLAY MUSIC 1, "C5:8 E5 G5 C6 G5 E5 C5:4"
WAIT MUSIC
PLAY ADSR 1, 300, 100, 80, 600
PLAY MUSIC 1, "C4:2 G4:2"
WAIT MUSIC
```

First short, plucked notes like a harp, then soft notes like an organ. `PLAY GATE channel, percent` decides how much of the note length the note is held before it is let go, normally 90.

### Pulse width

The `Pulse` wave is a square wave where you choose how much of each cycle is "up". A narrow pulse sounds thin and nasal, like NES melodies; 50 % is an ordinary square wave. With two more values the pulse width swings back and forth by itself, the classic C64 sound:

```text
PLAY PULSE channel, width [, depth, rate]
```

```basic
PLAY WAVE 1, "Pulse"
PLAY PULSE 1, 12
PLAY MUSIC 1, "A4:4 C5 E5 A5"
WAIT MUSIC
PLAY PULSE 1, 30, 20, 2
PLAY MUSIC 1, "A3:1"
WAIT MUSIC
```

### Filter

A filter takes away part of the sound. `PLAY FILTER channel, "type", frequency, resonance`:

| Type | Lets through |
|---|---|
| `"LOW"` | the dark part, below the frequency |
| `"HIGH"` | the bright part, above the frequency |
| `"BAND"` | only around the frequency |
| `"OFF"` | everything, the filter is off |

The frequency is in hertz, from 20 to 18 000. The resonance, 0 – 100, boosts the sound right at the frequency and gives the sharp, "squeaky" sound. The fun part is changing the frequency while the note plays:

```basic
PLAY WAVE 1, "Sawtooth"
PLAY ADSR 1, 5, 0, 100, 200
PLAY LOOP 1, "A2:8 A2 A3 A2 G2 G2 G3 G2"
F = 0
Loop:
  F = F + 2
  PLAY FILTER 1, "LOW", 600 + SIN(F) * 500, 75
  WAIT VBL
GOTO Loop
```

The bass opens and closes in a smooth wave, like in an old synth game.

### Filter envelope

If the filter should open and close by itself for every note instead, use `PLAY FILTERENV channel, depth, attack, decay`. On every new note the filter opens by up to `depth` hertz above the frequency in `PLAY FILTER`, over `attack` milliseconds, and then closes again over about `decay` milliseconds. That gives the classic "wah" sound in the bass:

```basic
PLAY WAVE 1, "Sawtooth"
PLAY ADSR 1, 2, 0, 100, 60
PLAY FILTER 1, "LOW", 150, 65
PLAY FILTERENV 1, 2500, 2, 180
PLAY MUSIC 1, "A2:8 A2 A3 A2 F2 F2 F3 F2 C3 C3 C4 C3 G2 G2 G3 G2"
WAIT MUSIC
```

A negative depth closes the filter instead, and `PLAY FILTERENV 1, 0` turns it off. The filter must be on with `PLAY FILTER` for the envelope to be heard.

> **Tip:** The project `Projects/synthdemo.amosproj` is a short song that uses most of this section: PWM, vibrato, filter envelope, arpeggio and drums.

### Vibrato, glide and bend

| Command | Does |
|---|---|
| `PLAY VIBRATO channel, depth, rate` | the pitch wobbles; depth in hundredths of a semitone (100 = one semitone), rate in Hz |
| `PLAY GLIDE channel, milliseconds` | the note glides to the next one instead of jumping |
| `PLAY BEND channel, semitones` | moves the pitch straight away, decimals too; 0 is normal |

```basic
PLAY WAVE 1, "Triangle"
PLAY VIBRATO 1, 25, 6
PLAY GLIDE 1, 80
PLAY MUSIC 1, "E5:4 G5 A5:2 G5:8 E5 D5:2"
WAIT MUSIC
```

### Arpeggio

The C64 and NES had too few channels to play chords. Instead the notes of the chord were played one after the other so fast that the ear hears them as a chord. `PLAY ARP channel, "steps", rate` does that automatically with every note on the channel. The steps are semitones from the note, and the rate is steps per second (50 is like on a C64):

```basic
PLAY WAVE 1, "Pulse"
PLAY PULSE 1, 25
PLAY ARP 1, "0 4 7", 50
PLAY MUSIC 1, "C5:2 A4:2 F4:2 G4:2"
WAIT MUSIC
```

`"0 4 7"` is a major chord and `"0 3 7"` a minor chord. `PLAY ARP 1, ""` turns it off.

### Ring modulation and sync

Two special effects from the SID chip in the C64. Both link one channel to another:

| Command | Does |
|---|---|
| `PLAY RING channel, source` | the channel's sound flips every half cycle of the source channel; gives metallic, bell-like sounds |
| `PLAY SYNC channel, source` | the channel's wave restarts every time the source channel's does; gives sharp, screaming sounds |

`PLAY RING channel, 0` and `PLAY SYNC channel, 0` turn them off. The source channel must be playing a note for anything to happen.

### A second oscillator, LFOs, echo and stereo

The same sound tools as the tracker's instruments work with `PLAY` too:

```basic
PLAY WAVE 1, "Sawtooth"
PLAY OSC2 1, "Sawtooth", 0, 10, 50          ; two saws 10 cents apart: a fat lead
PLAY FILTER 1, "LOW", 1500, 40
PLAY LFO 1, 1, "CUTOFF", "TRIANGLE", 18, 2  ; the filter opens and closes twice a second
PLAY ECHO 1, 30, 330, 45                    ; an echo a third of a second later
PLAY PAN 2, -60                             ; channel 2 to the left
PLAY MUSIC 1, "A3:4 C4 E4 A4"
WAIT MUSIC
```

`PLAY OSC2` mixes in a second oscillator, tuned in semitones and cents from the note. `PLAY LFO` lets LFO 1 or 2 move the pitch, volume, cutoff, resonance, pulse width, oscillator 2 or the pan, with depth in cents (pitch), semitones (cutoff) or percent. `PLAY ECHO` repeats the sound, and `PLAY PAN` places the channel from left (-100) to right (100). The LFOs start again on every note. In a melody they are written `{OSC2 SAW 0 10 50}`, `{LFO 1 CUTOFF TRIANGLE 18 2}`, `{ECHO 30 330 45}` and `{PAN -60}`; `{LFO 1 OFF}`, `{OSC2 OFF}` and `{ECHO 0}` turn them off.

### Effects in the notes

The settings above can also go *inside* the note string, in braces `{ }`. Then the sound changes right there in the melody, without your program having to do anything while the song plays. The effects take no time, so the rhythm is not affected:

```basic
PLAY WAVE 1, "Sawtooth"
PLAY MUSIC 1, "{FILTER LOW 300 40} C3:8 C3 C4 C3 {CUT 3000} C3 C3 C4 C3 {SWEEP 300 1000} C3 C3 C4 C3 C3 C3 C4 C3"
WAIT MUSIC
```

The bass sounds dull, turns sharp in the middle of the bar and then glides back over one second. Several effects at the same place are separated with semicolons: `{WAVE PULSE; PULSE 12; VIBRATO 30}`.

The effects have the same names and values as the `PLAY` commands, but without the channel number and the quotation marks:

| Effect | Does |
|---|---|
| `{WAVE SAW}` | changes the sound type |
| `{VOLUME 0.3}` | volume 0 – 1 |
| `{FADE 0, 2000}` | the volume glides to a new value over a number of milliseconds |
| `{ADSR 5, 100, 60, 200}` | envelope |
| `{GATE 50}` | how much of the note length the note is held |
| `{PULSE 30}` | pulse width; with two more values PWM as well: `{PULSE 30, 15, 2}` |
| `{FILTER LOW, 800, 50}` | filter type, and if you like frequency and resonance |
| `{CUT 800}` | just the filter frequency |
| `{RES 70}` | just the filter resonance |
| `{SWEEP 4000, 1500}` | the filter glides to a new frequency over a number of milliseconds |
| `{FILTERENV 2000, 5, 200}` | filter envelope |
| `{VIBRATO 20, 6}` | vibrato; `{VIBRATO 0}` turns it off |
| `{ARP 0 4 7}` | arpeggio; `{ARP}` turns it off |
| `{ARPRATE 50}` | the arpeggio rate |
| `{GLIDE 50}` | gliding between notes |
| `{BEND 2}` | moves the pitch a number of semitones |
| `{RING 2}`, `{SYNC 2}` | ring modulation and sync with another channel |
| `{OSC2 SAW 0 10 50}` | the second oscillator: wave, semitones, cents and mix; `{OSC2 OFF}` turns it off |
| `{LFO 1 CUTOFF TRIANGLE 18 2}` | LFO 1 or 2: target, wave, depth, rate in Hz and delay in ms; `{LFO 1 OFF}` |
| `{ECHO 30 330 45}` | echo: mix, time and feedback; `{ECHO 0}` turns it off |
| `{PAN -60}` | where in stereo, -100 to 100 |

A common trick in C64 music is to change chords with arpeggio every bar. Then a single channel is enough for a whole chord accompaniment:

```basic
PLAY WAVE 3, "Pulse"
PLAY VOLUME 3, 0.15
PLAY MUSIC 3, "{ARP 0 4 7} C4:2 {ARP 0 3 7} A3:2 {ARP 0 4 7} F3:2 G3:2"
WAIT MUSIC
```

Settings changed by an effect stay when the melody has ended, just as if you had written the `PLAY` command. In a looping melody it is therefore a good idea to set the sound at the start of the string, so that every lap starts the same. The song in `Projects/forestsong.amosproj` does that: the melody switches to a thinner, gliding pulse wave in the second half and back when it starts again, and the bass filter opens slowly with `SWEEP`.

All settings are reset when the program starts again.

## Songs from the tracker

A **tracker** is a music program where the song is written from top to bottom in rows, like a spreadsheet. Each column is a channel, and each row can have a note, an instrument and an effect. ProTracker on the Amiga worked that way, and nearly all game music on the C64 and NES was made the same way.

AMOS Like Basic plays tracker songs with the synth. The song is in a file of its own ending in `.amostrk`:

```basic
TRACK LOAD "Sound/Tracker/forest_song.amostrk"
TRACK PLAY
Loop:
  WAIT VBL
GOTO Loop
```

| Command | Does |
|---|---|
| `TRACK LOAD "file"` | loads a song |
| `TRACK PLAY [position]` | plays the song, from the start or from a place in the order list |
| `TRACK STOP` | stops the song (`PLAY STOP` does too) |
| `TRACK VOLUME volume` | the volume of the song, 0 – 1 |
| `TRACK LOOP 0` | the song plays once instead of starting again (`TRACK LOOP 1` turns looping back on) |

| Function | Gives |
|---|---|
| `TRACKPLAYING()` | 1 while the song plays |
| `TRACKPOS()` | the place in the order list being played, from 0 |
| `TRACKROW()` | the row in the pattern being played, from 0 |

A tracker song has 3 to 32 channels and uses that many synth channels, from channel 1 (the synth has 32 for songs; `PLAY` and the other BASIC commands use channels 1 – 8). A song with four channels uses channels 1 – 4, and channels 5 – 8 are free for `PLAY MUSIC` and sound effects while it plays. A song with more channels takes more of them: with six, channels 7 and 8 are left. Sound effects such as `PLAY COIN` do not affect the song.

The project `Projects/trackerdemo.amosproj` plays Forest Song, the song from Forest Hop.

More songs in C64 style are in `Sound/Tracker` and are used by the example projects:

| Song | Project | Style |
|---|---|---|
| `raster_dream.amostrk` | `raster_bars` | a fast demo tune with arpeggio chords and a filter that opens in the intro |
| `solar_system.amostrk` | `solar_system` | spacey, with the C64 echo: the melody repeats more quietly on another channel |
| `shadow_play.amostrk` | `shadow_text` | funky, with a sawtooth melody through a resonant filter |
| `winter_evening.amostrk` | `weather` | slow and wistful, with bells |
| `snake.amostrk` | `snake` | bouncy game music with short, choppy notes |
| `frog_hop.amostrk` | `froghop` | cheerful game music for Frog Hop |
| `neon_horizon.amostrk` | `oldschool_demo` | eight channels: a lead with a C64 echo, filter bass, arpeggios, two pad voices and drums; open it in the tracker and watch the oscilloscopes |
| `acid_sunrise.amostrk` | `synth_jukebox` | acid techno: an acid bass whose filter opens part by part, a supersaw lead (two detuned saws) with vibrato that grows in, a wobble bass in the breakdown and 808 drums |
| `deep_space.amostrk` | `synth_jukebox` | slow and spacey: a drone whose filter drifts with two LFOs, a glass pad, a music box and UFO sounds |
| `pixel_rush.amostrk` | `synth_jukebox` | fast chip music: a C64 lead whose pulse width moves, chord arpeggios, an NES bass and trills made with a square LFO |
| `steel_sprint.amostrk` | `synth_jukebox` | in the style of 1980s C64 game music, on four channels: a bass that bounces between octaves, fast chord arpeggios, a pulse-wave lead that glides into its notes, and one channel for all the drums |
| `glass_labyrinth.amostrk` | `synth_jukebox` | the same style, slower and mysterious: a square lead and arpeggios with echo on the beat |

Open them in the tracker to see how the sounds and effects are made. The last five are made only with instruments from the library, and are written by `Tools/build_songs.py`.

A game often changes music depending on what happens. Forest Hop has four songs in `Sound/Tracker`: calm music on the title screen, Forest Song while you play, and two short jingles when you win or lose. The jingles play once with `TRACK LOOP 0`:

```basic nocheck
PROC WinMusic
  TRACK LOAD "Sound/Tracker/victory.amostrk"
  TRACK LOOP 0
  TRACK PLAY
END PROC
```

### The tracker in the editor

The **TRACKER** button opens a window where you write the songs. In the middle is the pattern with the song's channels, on the left the order list and on the right the instruments. Above the pattern each channel has an oscilloscope, which shows the channel's sound wave as it plays, and a level meter. They move when you try notes on the keyboard too, so you can see what an instrument sounds like.

**Channels.** **Channels** in the toolbar sets how many channels the song has, from 3 to 32. Three is the sound chip of an Atari ST or a Commodore 64 (a YM, SNDH or SID file is read into three, or four with an STe's DMA sound); four is like ProTracker and leaves four synth channels for sound effects; eight gives room for fuller music. With many channels the text in the pattern gets smaller so that everything fits. If you choose fewer channels and the ones taken away have notes, the tracker asks first: the notes stay until you save, but are not saved.

**The menu.** Above the buttons the menu has what they do and a little more, also when the tracker runs as a program of its own: **File** opens songs, modules and chip music (and the ones opened or saved last, under *Open recent*) and saves as a tracker song, WAV or XM; **Edit** has undo and redo; **Song** plays and stops; **Instrument** adds, clones, deletes and simplifies instruments; **View** switches between the pages and chooses the **theme** (the same as AMOS Like Basic's, in both); **Help** opens the manual (the PDF next to the program, or the tracker's chapter online), lists the keys and tells about the tracker. Cmd+N, Cmd+O, Cmd+Shift+S and Cmd+W (Ctrl on Windows) are new, open, save as and close.

**A new song.** **NEW** asks what kind of song to make, and keeps the song within what that kind can hold:

- **FULL** is the tracker's own song: all it can do, the synth's instruments, samples, 3 – 32 channels and every effect.
- **MOD** is ProTracker's: four channels and up to 31 instruments, saved with **MOD** as a module, the instruments as samples.
- **XM** is FastTracker 2's: up to 32 channels and 128 instruments, saved with **XM** as a module, the instruments as samples.
- **SNDH (maxYMiser)** is a song for gwEm's tracker on the Atari ST, played by its sound chip and saved for maxYMiser (see *maxYMiser songs* below). It starts from a file maxYMiser saved, for its player: an empty song saved in maxYMiser, or any of its songs (its instruments and sequences are kept, its notes are not). The first time, the tracker asks for one and keeps it in `Sound/Tracker/Templates`. An empty one gets three instruments to start with: a square, a bass with a SID on it and a noise drum.
- **GHOST** is a maxYMiser song kept within what a small 68000 player called once a frame (from the VBL) can play, for Atari ST and STe demos: the sound chip without timer effects, and the STe's DMA samples and volume chip on channel 4 (see *GHOST songs* below).
- **SID**, a song for the Commodore 64, is to come.

What a MOD or XM cannot hold (a fifth channel in a MOD, a 32nd instrument) makes the tracker ask first: **Song → Convert to FULL** makes it the tracker's own song. The title bar shows what kind the song is.

**Entering notes.** The keyboard works like a piano, as in ProTracker. The bottom row of letters (`Z S X D C V G B H N J M`) is one octave and the top row (`Q 2 W 3 E R 5 T 6 Y 7 U I`) the next. The note gets the instrument selected in the list, and you hear it while you hold the key. `1` lets go of the note (`===`). After each note the cursor moves down as many rows as **Step** says. **Octave** chooses which octave the piano starts on, and `F1` and `F2` change the octave.

**Instruments, volume and effects.** With the arrow keys the cursor goes to the instrument, volume and effect columns. There you type digits and letters directly: `0`–`9` and `A`–`F` for hex digits, and in the first column of the effect also `G`, `H` and `I`. `Delete` or `Backspace` clears whatever the cursor is on.

**Playing.** `F5` plays the song from the place selected in the order list. `F6` plays the pattern over and over, `F7` plays the pattern from the cursor row and `Esc` stops. **PANIC** silences everything at once (the song, notes that hang, sound effects and echoes). With **Follow** the pattern follows along while the song plays. When the song has more channels than fit in the window, the pattern shows as many as fit and follows the cursor sideways (`Tab`, the arrow keys, or Shift and the mouse wheel); an arrow in the heading shows that there are more. Click a channel's oscilloscope (or its heading) to mute the channel, and right-click to hear only that channel (solo); right-click it again and all are heard. A muted channel's oscilloscope says MUTE, and the one heard alone says SOLO.

**Saving as a sound file.** **WAV** in the toolbar saves the song as a WAV file, to use the music in a video, send it to a friend or play it anywhere. It is made much faster than the song plays, and it is the song as you hear it: muted channels are left out, so you can also save the drums or the melody on their own.

**Saving as XM.** **XM** saves the song as a FastTracker 2 module, which other trackers (MilkyTracker, OpenMPT) and players open. The rows, the order list, the volume column and nearly all effects are XM's own; each channel's own patterns (`+` in the order list) are written out as whole patterns. XM has no synth, so an instrument that is not a plain sample is played by the synth into samples: each note it plays (at most 16 an instrument, the keys between take the nearest) held as long as the song holds it, with its table, filter and envelope in it, and the release after a note off as XM's envelope. A note played with a filter frequency, resonance or pulse width set by `Gxx`, `Hxx` or `Ixx` gets an instrument of its own, and a note they change while it plays is played as it sounds, the changes on their ticks, into one of its own too (*as played*). `E0x` and `EFx` have no XM counterpart and are left out, and `Jxy` becomes the arpeggio `0xy`. XM has at most 128 instruments. A window afterwards says what was changed.

**Saving as MOD.** **MOD** saves the song as a ProTracker module, which plays on an Amiga and in nearly every tracker and player. It works as saving as XM does, within what a MOD can hold:

- one sample an instrument, 31 in all, 8-bit and at most 128 KB each. A plain sampled instrument goes as its sample; any other is played by the synth into a sample, held as long as the song holds it. Samples left over go to the instruments that play over the widest range of notes, so that each part of their notes gets a sample played at its own pitch;
- ProTracker's three octaves, C-1 to B-3. An instrument's notes are moved by whole octaves to fit, all of them the same, so they keep their names (C-4 here is C-2 or C-3 there), and its sample is tuned to match. Notes still outside move by octaves into them;
- slides (`1xx`, `2xx`, `3xx`, `E1x`, `E2x`) are in the Amiga's periods, worked out at the note the channel plays;
- 64 rows a pattern: a longer pattern goes over two or more, and a shorter one ends with `D00`;
- the volume column becomes `Cxx` and a note off `C00`, where the row has no effect of its own; the song's speed and tempo go in as `Fxx` on the first row.

A MOD has no `Vxx`, `Wxy`, `Kxx`, `Lxx`, `Pxy`, `Rxy` or `Txy`, and no filter or pulse width as effects (a note played with them gets a sample of its own, as in XM), and the song is at most 128 patterns long. A window afterwards says what was changed. A MOD read in and saved again is the same song: its samples and notes go back as they were.

**Edit.** `Space` (or **EDIT** in the toolbar) turns edit mode on and off. It is off when the tracker opens, so the keys only play until you turn it on. When it is off you can play on the piano keys without anything being written in the pattern, for example to try out an instrument. The cursor row is red while edit is on. If the song is playing, `Space` stops it instead.

**Selecting and changing.** Hold `Shift` and move the cursor, or drag with the mouse, to select a block. `Cmd+C`, `Cmd+X` and `Cmd+V` copy, cut and paste (`Ctrl` on Windows). `Cmd+↑` and `Cmd+↓` move the notes a semitone, with `Shift` an octave. `Cmd+I` (or `Insert`) inserts an empty row and `Cmd+Backspace` removes the row, in the cursor's channel or with `Shift` in all channels. `Cmd+Z` undoes and `Cmd+Shift+Z` redoes.

**The order list.** Click a place to show its pattern; while the song plays, it goes on playing from there. **INS** adds a place after the selected one, **DEL** removes it. **PAT -** and **PAT +** change which pattern the place plays; after the last pattern **PAT +** makes a new empty one. **CLONE PATTERN** copies the pattern to a new one, so that you can make a variation without changing the original. **Rows** is how many rows the pattern has.

**A channel's own pattern.** A place in the order list can let one channel play another pattern than the place's own, so that a bass line repeats while the melody above it changes, written only once (as the C64's and the Atari's music players did it, with a list of parts for each voice). With the cursor in a channel, **Alt+↑** and **Alt+↓** (Option on a Mac) choose which pattern that channel plays at this place, and **Alt+N** gives it a new pattern of its own, a copy of what it played. The channel's header shows the pattern it plays (`CH2 P07`) when it is not the place's own, and the order list marks such a place with `+`. Editing the channel changes that pattern, wherever it is played. A YM, SNDH or SID file read into the tracker gets this by itself when it saves patterns: each voice's parts are written once. In the file it is `"ChannelOrder"`: for each place, the pattern of each channel, -1 for the place's own (or null for a place whose channels all play its own).

**Choosing an instrument.** Click an instrument in the list to give new notes that instrument. The keyboard stays in the pattern, so you can go on typing notes straight away.

**The instrument page.** **INSTRUMENT** above the pattern (or `F4`, or a double-click in the list) shows the selected instrument like a software synth, and **PATTERN** (or `F3`) goes back. At the top an **oscilloscope** shows the sound of the instrument chosen, as it is right now: play a note on the piano keys and turn a knob, and you see what it does. While the song plays it follows a channel where that instrument sounds, so choosing another instrument in the list shows that one. Below it the sections follow the way the sound is made:

- **OSCILLATORS**: the name, a picture of the wave (both oscillators mixed), and the buttons and knobs for oscillator 1 and 2.
- **FILTER**: the type (off, low pass, high pass, band), a picture of which frequencies come through, cutoff and resonance, and the filter envelope.
- **AMP ENVELOPE**: how the volume rises and falls. With **ADSR** there is a picture and four sliders for attack, decay, sustain and release. With **POINTS** you draw the envelope yourself, as in FastTracker 2 (see below).
- **EFFECTS**: echo and vibrato, ring modulation and sync.
- **LFO 1** and **LFO 2**: what they move, their wave and knobs, with a picture.
- **TABLE**: the steps of the instrument's table.

**Knobs.** Drag a knob up or down to turn it, hold `Shift` for small steps, or turn the mouse wheel. Double-click a knob to type the exact value and press `Enter`. The cutoff and the times turn evenly through short and long values; knobs that go both ways (detune, filter envelope depth, LFO depth) have 0 at the top. The knobs and buttons never take the keyboard, so the piano keys go on playing while you turn them.

Everything you change is heard straight away, even while the song plays, and the pictures change with it. A note you hold down on the piano keys changes too: hold a note and turn the cutoff, and you hear the filter open without playing the note again. When you have typed a value in a box, press `Enter` to go back to playing (`Esc` in the table, where `Enter` makes a new line), or click on an empty part of the page. The table is written with one step per line, and the box turns red if a step is wrong. A new song has six ready-made instruments to start with: lead, bass, chord, kick, snare and hi-hat.

**Saving.** **SAVE** saves the song as an `.amostrk` file, ideally in `Sound/Tracker` in the project folder. The status bar then shows the line that loads the song, for example `TRACK LOAD "Sound/Tracker/mysong.amostrk"`. If you export the game the file comes along, since its name is in quotation marks in the program.

### How a song is built

A song has three parts:

- **Instruments** are sounds: waveform, envelope, filter and so on, with the same values as the `PLAY` commands. The instruments are numbered from 01.
- **Patterns** are blocks of rows, usually 64. A row has one cell for each channel.
- **The order list** says in which order the patterns play. A pattern can play many times, so a chorus only needs to be written once.

The tempo is set by two numbers. **Speed** is how many *ticks* each row lasts, and **tempo** how fast the ticks come: 125 gives 50 ticks a second. With speed 6 and four rows per beat, the tempo is the same number as the beats per minute, so speed 6 and tempo 136 is 136 BPM.

The number boxes in the toolbar (Speed, Tempo, Octave, Step, Channels and the pattern's Rows) are changed with their arrows or the mouse wheel, and the keys stay with the pattern. You can also click in one and type a number: only digits go in, `Enter` keeps it and `Esc` goes back to the one before, and either way you are back in the pattern.

A cell is written as note, instrument, volume and effect:

```text
C-4 01 30 A04
```

That means C in the fourth octave, instrument 01, volume 30, and effect `A04` (the volume goes down). `---` is no new note, `===` lets go of the note, and `..` and `...` are empty. A note keeps sounding until a new note or `===` comes.

The **volume column** sets the channel's volume on the row, `00` – `40` (hex, 40 is full volume), as the effect `Cxx` does, but it leaves the effect column free for something else: a note can start quietly *and* have an arpeggio. A volume written on a row without a note changes the volume of the note that sounds. Typing a first digit above 4 gives 40. An effect `Cxx` on the same row wins over the volume column. Songs saved before the volume column (with three parts in each cell, `C-4 01 A04`) are read as before.

### Effects

The effect is a letter or digit and two hex digits. Most only apply on their own row, so a glide or vibrato that should continue is written on every row. The numbers are as in ProTracker:

| Effect | Does |
|---|---|
| `0xy` | arpeggio: the note switches between the note, x semitones up and y semitones up, one step per tick |
| `Jxy` | an arpeggio counted from the note's start, one step per tick: `Jx0` switches between the note and x semitones up; `Jxy` goes round four, the note, x up, y up and the octave (`J47` is a major chord, `J37` minor) |
| `1xx` | slides up, xx sixteenths of a semitone per tick (`110` is one semitone per tick) |
| `2xx` | slides down |
| `3xx` | glides to the note on the row instead of playing it; `300` carries on at the same speed |
| `4xy` | vibrato: x is the rate, y the depth; `400` carries on |
| `5xy` | carries on `3` and changes the volume like `A` |
| `6xy` | carries on `4` and changes the volume like `A` |
| `7xy` | tremolo: the volume swings, x is the rate, y the depth; `700` carries on |
| `Axy` | the volume goes up by x or down by y per tick |
| `Bxx` | jumps to place xx in the order list |
| `Cxx` | volume 00 – 40 (hex, 40 is full volume) |
| `Dxy` | goes on to row xy (decimal) in the next pattern |
| `E1x`, `E2x` | slides up or down x sixteenths of a semitone once, on the row |
| `E3x` | glissando: `E31` makes `3xx` glide in whole semitones, `E30` smoothly again |
| `E4x`, `E7x` | the wave of the vibrato (`4xy`) or tremolo (`7xy`): 0 sine, 1 ramp, 2 square; add 4 to go on from where it was at a new note |
| `E5x` | finetune for the note on the row, in eighths of a semitone: 1 – 7 up, 8 – F down (F is one eighth down) |
| `E0x` | the Amiga's filter, a low pass at about 3.3 kHz over the song: `E00` on, `E01` off |
| `EFx` | ProTracker's invert loop: the bytes of a sampled instrument's loop are turned over one at a time as it plays, x fast (`EF0` stops); the channel keeps its own copy of the sample |
| `E6x` | pattern loop: `E60` marks a row, `E6x` goes back to it x times |
| `E9x` | strikes the note again every x ticks (drum rolls) |
| `EAx`, `EBx` | the volume up or down by x once, on the row |
| `ECx` | goes silent on tick x |
| `EDx` | the note starts on tick x instead of straight away |
| `EEx` | the row lasts x rows longer (its effects go on, no new notes) |
| `Fxx` | 01 – 1F sets the speed, 20 – FF the tempo |
| `Gxx` | filter frequency: 00 is 20 Hz, 80 about 640 Hz and FF 18 000 Hz; turns on low-pass if the filter is off |
| `Hxx` | filter resonance, 00 – FF |
| `Ixx` | pulse width, 80 is 50 % |
| `8xx` | pan: 00 left, 80 the middle, FF right |
| `9xx` | a sampled instrument starts xx × 256 frames into its sample |
| `Kxx` | lets go of the note on tick xx (as `===`, but later in the row) |
| `Lxx` | an envelope of points goes on from tick xx |
| `Pxy` | pan slide: x to the right or y to the left each tick |
| `Rxy` | strikes the note again every y ticks and changes the volume each time by x: 1 – 5 down 1, 2, 4, 8, 16; 6 to ⅔, 7 to ½; 9 – D up 1, 2, 4, 8, 16; E × 1½, F × 2 |
| `Txy` | tremor: the note is heard for x + 1 ticks and silent for y + 1 |
| `Vxx` | the whole song's volume, 00 – 40 |
| `Wxy` | the whole song's volume up by x or down by y each tick |

`G`, `H`, `I` and `8` stay on the channel until it changes instrument, so a filter can open slowly over many notes.

### Instruments

An instrument has the same settings as the `PLAY` commands: `Wave`, `Volume`, `PulseWidth`, `PwmDepth`, `PwmRate`, `Attack`, `Decay`, `Sustain`, `Release`, `Filter`, `Cutoff`, `Resonance`, `FilterEnvDepth`, `FilterEnvAttack`, `FilterEnvDecay`, `Vibrato`, `VibratoRate`, `Ring` and `Sync`, and besides those a second oscillator and two LFOs (below). Those you leave out get default values.

An instrument can also have a **table** that moves one step per tick from the moment the note starts. Each step can change the waveform, move the note a number of semitones (fractions too: `+0.25` is a quarter of a semitone, for vibrato) and change the pulse width (`P30` is 30 %) or oscillator 2's pitch (`O-12` is an octave below the note, for ring modulation and sync). That is how C64 musicians made drums and chords:

```text
"Table": ["SQUARE +24", "TRIANGLE +12", "+6", "+2", "-2", "-5", "-8", "-10", "-12"]
```

That table is a kick drum: a short click of square wave and then a triangle wave that quickly drops in pitch. `TableLoop` is the step the table starts again from when it reaches the end. Without it the table stays on the last step. A major chord as an arpeggio is `["0", "+4", "+7"]` with `"TableLoop": 0`.

#### The instrument library

**LIBRARY...** under the instrument list opens seventy ready-made instruments, sorted like on a synth: **Bass, Lead, Pad, Keys, Pluck, Brass & Strings, Chip, Drums, Percussion, Samples** and **FX**. Choose one and you hear it straight away (on the channel the cursor is in, in the octave chosen). **Add to song** makes it a new instrument in the song (double-clicking does the same), and **Replace current** puts it in place of the instrument chosen in the tracker, so the notes already written get the new sound. Then you can change it on the instrument page like any other.

**SIMPLIFY**, next to it, makes fewer instruments out of many that are the same sound with something on top, as a song read from a YM file has: an arpeggio in an instrument's table becomes the effect `0xy` in the pattern (or `Jxy`, when it goes round two or four notes, one a tick), a vibrato `4xy`, and a note the table moves becomes the note itself. Instruments that are then nearly the same (the same wave and nearly the same volume envelope) become one, and patterns that then are the same are written once. The song is easier to change, but sounds nearly, not exactly, as before; undo brings the old instruments back. Only instruments with a table and an envelope of points are touched.

**Save current...** puts the tracker's current instrument in the library, in a category you choose or a new one you type. **Load file...** and **Save file...** read and write single instrument files (`.amosinst`) anywhere, for sharing a sound with a friend. The library is the folder `Sound/Instruments`, one folder per category, so you can also tidy it in Finder or Explorer.

#### Sampled instruments

An instrument can play a **sample**, a recorded sound from a WAV file, instead of oscillator 1, like the instruments of an Amiga module. Choose **SAMPLE** as the wave and **Load sample...** on the SAMPLE card (WAV files in 8, 16, 24 or 32 bits, mono or stereo). The sample is played at the note's pitch: **NOTE** says which note the file sounds at as it is recorded, so a sample of an A-3 played as A-4 sounds an octave higher. Slides, vibrato and the LFOs bend it like any other sound, and the envelope, filter, echo, pan and oscillator 2 work as usual.

A sample plays once and then is quiet. A **loop** keeps a held note sounding: **LOOP START** and **LOOP END** (in percent of the sample) mark the part that repeats, shown in the picture of the wave. With **LOOP END** at 0 there is no loop. Effect `9xx` starts the sample further in, as in ProTracker.

The library's **Samples** category has a plucked string, a bell and a choir, made by `Tools/build_samples.py`. In the file a sampled instrument is written `"Wave": "Sample", "Sample": "Sound/Samples/choir.wav", "SampleNote": 57, "LoopStart": 0, "LoopEnd": 44000`.

#### Oscillator 2

A tracker instrument can have a **second oscillator** that is mixed with the first. Choose its **Wave** (Off turns it off), how many **Semitones** above or below the note it plays, a **Detune** in cents and how much of it is heard (**Mix**). Two sawtooth waves a few cents apart (Detune 5 – 12) give the fat, swirling sound of a classic synth lead; +7 or +12 semitones gives a fifth or an octave on top of every note. In the file it is `"Osc2Wave": "Sawtooth", "Osc2Semitones": 0, "Osc2Detune": 8, "Osc2Mix": 50`.

Oscillator 1 also has the SID's **combined waves**: **P+SAW**, **P+TRI**, **SAW+TRI** and **P+S+T**, the waves ANDed together bit by bit as the C64's chip does it. They are thin, nasal and buzzing (the pulse width changes them too), and quieter than the plain waves. In the file and the table: `PulseSaw`, `PulseTri`, `SawTri`, `PulseSawTri` (`PULSESAW P30` in a table step).

**MIX**, **RING** and **SYNC** choose what oscillator 2 does. MIX is the above. With RING and SYNC it is not heard itself but changes the first, as the C64's SID does: RING turns the first oscillator's wave upside down in every other half of oscillator 2's period (on a triangle that is the SID's ring modulation, the metallic, bell-like sound), and SYNC starts the first oscillator again each time oscillator 2 goes round (hard sync: the note is heard at oscillator 2's pitch, and the first oscillator's pitch is the bite in the sound; sweep it for the classic sync lead). Oscillator 2's wave does not matter then, only its pitch, from Semitones and Detune or the table's `O` steps. In the file: `"Osc2Mode": "Ring"`.

#### Stereo

The synth plays in stereo. **PAN** under the amp envelope places an instrument from left (-100) to right (100); the middle (0) sounds the same on both sides, just as before. Effect `8xx` pans a channel in the song as in ProTracker, and an LFO with **Pan** as its target moves the sound from side to side. The WAV file is in stereo too. In the file it is `"Pan": -40`.

#### Echo

**ECHO** makes the sound come back after a while, a little quieter each time, like a voice in a cave or the classic tape echo. **Mix** is how loud the echo is (0 is off), **Time** how long it takes to come back (up to 2000 ms), and **Feedback** how much of each echo comes back again: 0 gives one echo, 70 a long trail. **Sync rows** above 0 sets the time in rows of the song instead, so the echo falls on the beat: 3 rows gives the dotted rhythm that so much synth music uses. The echo goes on after the note has ended. In the file it is `"EchoMix": 35, "EchoTime": 300, "EchoFeedback": 45, "EchoSyncRows": 3`.

#### LFO 1 and LFO 2

An **LFO** (low frequency oscillator) is a slow wave that moves one setting up and down while the note sounds. Each instrument has two. Choose what it **moves**, its **wave** and its **depth**:

| Moves | Depth in | Sounds like |
|---|---|---|
| Pitch | cents | vibrato; with a square wave, a trill |
| Volume | % | tremolo, a pulsing sound |
| Cutoff | semitones | a wah that opens and closes the filter (the filter must be on) |
| Resonance | % | a whistling filter that comes and goes |
| Pulse width | % | the moving, chorus-like pulse sound of the C64 |
| Osc 2 pitch | cents | oscillator 2 swaying against oscillator 1 |
| Osc 2 mix | % | the sound shifting between the two oscillators |
| Pan | % | the sound moving between the left and right speaker (auto-pan) |

The waves are sine, triangle, square, saw up, saw down and **random**, which jumps to a new value every period, the bubbling computer sound of old science fiction. **Rate** is the speed in Hz. **Sync rows** above 0 ties the speed to the song instead: 4 means one period every four rows, so the effect pulses in time with the music even when the tempo changes. **Delay** lets the LFO grow in over that many milliseconds, so that a long note starts straight and then gets vibrato. **Restart on note** starts the wave from the beginning on every note; turned off, it runs on freely. The graph shows the wave, the delay and what it moves.

In the file an LFO is written `"Lfo1": { "Target": "Cutoff", "Shape": "Triangle", "Depth": 24, "SyncRows": 4 }`. The older settings `Vibrato` and `PwmDepth` still work as before.

### Envelopes drawn with points

**POINTS** on the AMP ENVELOPE card swaps the ADSR for an envelope you draw. It starts out shaped like the ADSR it replaces. Click in the picture to add a point, drag a point to move it, and right-click one to take it away; the first point stays at the start. Across is time in *ticks* (one tick is 20 ms at tempo 125, so the envelope follows the song's speed), up is the volume, 0 – 64.

| Knob | Does |
|---|---|
| SUSTAIN | the point a held note stays at until it is let go (`===`); OFF runs through the envelope without stopping |
| LOOP START, LOOP END | the envelope goes round between these points as long as the note sounds, for tremolo or a pulsing sound |
| FADE OUT | after the note is let go, the sound fades out over this time; NONE lets the envelope end it |

When the note is let go, the envelope goes on past the sustain point to its end. Without a fade-out, a sound that ends by itself (the last point at 0, no loop) plays to its end, and one that would go on for ever fades out quickly, so letting go of a key always stops it. **ADSR** takes the points away again. In the file the points are written as `"Envelope": [{"Tick": 0, "Level": 64}, ...]` with `EnvelopeSustain`, `EnvelopeLoopStart`, `EnvelopeLoopEnd` (point numbers from 0, -1 for none) and `FadeOut` (ms).

**PAN ENVELOPE** below it moves the sound between left and right while the note sounds. **POINTS** draws one in the same way: the line across the middle is the centre, up is right and down is left. It starts as a swing from the middle to the right, the left and back, round in a loop. It moves the sound as far as there is room from the instrument's pan (or `8xx`) towards the side. Its SUSTAIN and LOOP knobs work as the volume envelope's, and **OFF** takes it away. In the file it is `PanEnvelope`, with `PanEnvelopeSustain`, `PanEnvelopeLoopStart` and `PanEnvelopeLoopEnd`; its levels are 0 (left) – 32 (the middle) – 64 (right).

### The file

The file is JSON, so it can be opened in an ordinary text editor. Each row of a pattern is a line of text, with the channels separated by `|`:

```text
{
  "Format": "AmosTracker",
  "Version": 1,
  "Title": "Forest Song",
  "Speed": 6,
  "Tempo": 136,
  "Instruments": [
    { "Name": "Bass", "Wave": "Sawtooth", "Volume": 0.25, "Filter": "Low", "Cutoff": 250, ... },
    ...
  ],
  "Order": [0, 1, 2, 3],
  "Patterns": [
    [
      "G-5 01 .. ...|G-2 03 30 G5D|G-3 04 .. 047|C-7 0B .. ...",
      "--- .. .. ...|=== .. .. ...|--- .. .. 047|--- .. .. ...",
      ...
    ]
  ]
}
```

An error in the file gives an error message that tells you the pattern, row and channel.

### Reading MOD and XM files

**LOAD** also opens ProTracker modules (`.mod`, with 4 – 32 channels) and FastTracker 2 modules (`.xm`), so you can open a song from the Amiga or the PC and change it, or add chip sounds on the channels it does not use. The patterns, the order list and the effects are read as they are, since the tracker's effects are ProTracker's. Each sample becomes a sampled instrument with its loop, its volume and its tuning; the samples are written as WAV files in `Sound/Samples/<module name>/`, which the song refers to. The pitches are kept: ProTracker's C-2 and FastTracker's C-4 are C-4 here.

The module becomes a new song that is not saved yet. **SAVE** keeps it as a tracker song (`.amostrk`), and from then on it is an ordinary song: you can change notes, swap a sample for a synth sound, or play it from your program with `TRACK PLAY`. To save it as a MOD or XM file again, use another tracker.

A few things differ from the originals, and the status line says what a module used that was left out:

- ProTracker's `E0x` (the Amiga's filter) and `EFx` (invert loop) are played; in XM files they do nothing, as in FastTracker 2. XM's own effects become the tracker's: global volume `Gxx` and `Hxy` become `Vxx` and `Wxy` (G and H are the filter here), and `Kxx`, `Lxx`, `Pxy`, `Rxy` and `Txy` keep their letters.
- A slide is turned into sixteenths of a semitone where it starts, so in Amiga-style songs a very long slide can end slightly off.
- An XM instrument with several samples over the keys becomes one instrument per sample, and a note gets the one its key plays.
- XM's volume and panning envelopes are kept as envelopes of points, with their sustain points and loops, and the fadeout. An instrument's auto-vibrato becomes LFO 2 on the pitch, with its wave, depth, speed and sweep (as the LFO's delay).
- A volume in XM's volume column goes in the tracker's volume column. Its other commands (volume slides, vibrato, pan and glide) go in the effect column when that is free, and are left out when it is not.
- The tracker plays at most 32 channels, as FastTracker 2 does.

S3M and IT files cannot be read into the tracker, but `MUSIC PLAY` plays them.

### Reading YM files

YM files are music from the Atari ST's sound chip (the YM2149, the same as the Spectrum's AY): not notes, but the chip's registers written down 50 times a second while the music played. **LOAD** turns one into a song that plays as the original and can be edited. Packed files (most YM files are packed with LHA) are unpacked by themselves; YM2 – YM6 are read.

The program works out the song the way it was written:

- **The rows.** It finds how many frames a row lasts (the speed) from where the notes start, so a song made at speed 6 gets speed 6 and a sixth of the rows.
- **The instruments.** An ST music routine plays each note as an instrument that changes the pitch, the sound and the volume every frame: arpeggios, vibrato, drums that switch between noise and tone. Each note's frames become an instrument, the pitch and the sound in its **table** and the volume in its **envelope of points**, and notes that do the same share one. They are named by what they do: *Arp*, *Vibrato*, *Drum*, *Noise*, *Buzzer* (the chip's envelope repeated fast) or *Tone*.
- **The patterns.** The rows are cut into patterns, and a pattern that repeats is written once and played again from the order list. The end jumps back to where the music loops.

Since every note plays its frames exactly from its start, the song sounds as the file does whatever the analysis finds; the analysis only decides how readable it is. The chip's three channels become channels 1 – 3, and channel 4 and up are free for your own sounds.

The window that shows what was found has a **Simplify instruments** button, which does what **SIMPLIFY** does (see the instruments above): fewer instruments, with the arpeggios and vibratos as effects, nearly but not exactly as the file sounds.

When the notes differ too much to share instruments (a song would need more than 255), the file is read one row per frame instead: each frame gets the nearest note and a fine slide (`E1x`, `E2x`), the volume goes in the volume column, and five instruments (*YM tone*, *YM noise*, *YM tone + noise*, *YM buzzer saw*, *YM buzzer triangle*) follow what the chip's mixer lets through. The status line says which way the file was read.

YM5 and YM6 files can have the Atari's special effects, made with a timer:

- **Digidrums**, short samples played through a channel's volume, become sampled instruments called *Digidrum*: the samples are written as WAV files in `Sound/Samples/<song name>/`, and each hit is a note, a few ticks late (`EDx`) when it does not fall on the start of a row.
- **SID voice**, the volume switched on and off fast, is played as a square wave at its pitch.
- **Sync buzzer**, the envelope started again and again, is played as a buzzer at the timer's pitch.

The buzzer itself (the envelope repeated fast) is played with a sample of the chip's own envelope, 32 steps of its volume, so it has the edge a smooth wave lacks.

**SNDH files** (`.sndh`, `.snd`) are Atari ST music as its original player: 68000 code with the notes, often packed with Pack-Ice. The program unpacks them and runs the player on an emulated 68000 and Atari STe, with the MFP's timers and their interrupts, the STe's DMA sound (8-bit samples played straight from memory, with the volume set through the Microwire), and the operating system's Dosound, which some game music uses. `MUSIC PLAY` and the browser play it live: every write to the sound chip is heard the moment the player makes it, so SID voices and digidrums, made with the timers thousands of times a second, sound as on the Atari. In the tracker, an SNDH file is read as the chip's registers at every call of the player, and from there it is a YM file. What the timers do between the calls is recognised: a volume switched on and off fast becomes a SID voice, volumes written as a sample become a *Digidrum* (a digitised tune that plays all the time becomes one long sample), and the envelope started again fast becomes a sync buzzer. Songs played more than 100 times a second (often 200) are read with frames taken together, as the tracker's tempo goes up to about 100 rows a second. The STe's DMA sound comes into the tracker in a channel of its own (the fourth): when the player plays samples once each (as drums), each sample, as the DMA played it, becomes a sampled instrument (DMA 1, DMA 2 ...) and each time it is started a note; when it fills a buffer as it plays (a mixer of its own), the whole DMA sound becomes one long sample, started where it is first heard. The samples are written as WAV files in `Sound/Samples/<song name>/`.

**maxYMiser songs.** Many SNDH files from the last twenty years were made in gwEm's tracker maxYMiser, and carry the song itself after its player: the instruments, their sequences, the order list and the patterns. Such a file opens in the tracker *as maxYMiser has it* (YM mode), and can be saved again for maxYMiser:

- Channels 1 – 3 are its tracks A – C, played by an emulated Atari ST sound chip (the YM2149) the way maxYMiser's own replay plays them: the instrument's sequences stepped tick by tick, and the tone, noise, buzzer, volume, arpeggio, vibrato, portamento and the timer effects (SID, PWM, sync buzzer, digidrum) sent to the chip. A SID on a tone drifts against it as on the Atari, and the older replays in files from before about 2013 are played as they play. When the song has a DMA track it is channel 4, kept but not played.
- Each line is maxYMiser's: the note, the instrument (1 – 32, its own numbers), the volume as maxYMiser writes it, and **two effects** with maxYMiser's letters (`L` volume sequence, `A` arpeggio, `X` extra arpeggio, `P` portamento, `H` pitch slide, `S` speed, `B` pattern break …). The pattern shows the second effect column in YM mode.
- Each track plays its own pattern at each place in the order list, as in maxYMiser (the tracker's own order for each channel, `+` in the order list).
- The instrument page shows maxYMiser's instrument: its speed, volume, detune, pulse width, buzzer shape, start sync and digidrum, what the pitch effects act on (the tone, the buzzer, the timer), and its eight sequences by their numbers. A sequence is the song's, shared by every instrument that uses that number, and is written in hex with `|` before the step it goes round from (without one it stays on its last step).

**File → Save as SNDH for maxYMiser** writes the song into its own file again: the player and all that the tracker does not show stay exactly as they were, and only what has been changed is written over (a song opened and saved unchanged gives the same file, byte for byte). maxYMiser opens it, and SNDH players play it. A pattern that one track has changed while another plays it as it was gets a number of its own. The song can also be saved as a tracker song, which remembers the maxYMiser file it came from.

What maxYMiser does not have (more than four tracks, more or fewer than its 32 instruments, the synth's instruments) makes the tracker ask first: **Song → Convert to tracker format** makes the song the tracker's own, with all the tracker can do, but after it the song can no longer be saved for maxYMiser (Undo takes it back). Converted, each sound an instrument makes is an instrument of the synth (*Bass*, *Bass (2)* …), and the effects become the tracker's (`3xx`, `1xx`/`2xx`, `0xy`, `Fxx`, `D00`). A maxYMiser file with several tunes is read in that way at once.

**GHOST songs.** A GHOST song is made to be played in a demo, where the music may take only a sliver of the processor: once a frame, from the VBL, with no other interrupts. It is a maxYMiser song with some limits, and the tracker keeps it within them (an edit that goes outside asks whether to make the song maxYMiser instead):

- Channels 1 – 3 are the sound chip, with maxYMiser's instruments 1 – 32, but without the timer effects (SID, PWM, sync buzzer, digidrum), which need faster interrupts.
- Channel 4 is the STe's DMA sound: sample instruments (33 and up, a WAV file each), played at the sample's own pitch, at 6258, 12517, 25033 or 50066 Hz. Its effects set the volume chip (the LMC1992): `Mxx` master volume, `Lxx` left, `Rxx` right, `Bxx` bass, `Txx` treble and `Xxx` how the sound chip is mixed in. `Sxx` sets the speed (VBLs a row), and a note with `Q00` follows the sample playing without a gap. Queued notes are drawn in blue.
- **Instrument → Load sample sequence...** loads a long sound cut in parts (WAV, or raw 8-bit files at a rate you give), puts each part in a place of its own on channel 4, chained, and fits the rows to each part with `S05`/`S06` so the song keeps time with it. The tracker finds the sound's tempo by itself. A single sample loaded on channel 4 gets the same: **Fit the rows to it** on its page.

**File → Save as GHOST for the Atari ST** writes the song as one file (`.GHS`): the sound chip's registers each frame, the DMA's samples and the volume chip's commands, with a 68000 player and a test program next to it, for Devpac (`GHSPLAY.S`, `GHSTEST.S`) and for rmac (`GHSPLAY_RMAC.S`, `GHSTEST_RMAC.S`). The player takes about 500 cycles a frame, a third of a percent. **File → Save as DHS for the Atari ST** writes the same song as three files for a player of your own: `.GYM` (the sound chip's 14 registers each frame), `.GPC` (the samples and when they start) and `.GLM` (the volume chip's commands). A GHOST song can be saved for maxYMiser too, as SNDH (channels 1 – 3).

**SID files** (`.sid`, PSID and RSID) are Commodore 64 music as its original player: 6502 code with the notes. The program runs the player on an emulated 6510 and C64, with the SID chip's three voices (triangle, saw, pulse and noise, ring modulation and hard sync, the ADSR envelopes), its filter, the main volume (so that samples played through it are heard), the CIA timers and the raster interrupt. Files for the newer 8580 chip, for NTSC machines and with two or three SID chips play as such. The C64's own ROMs cannot come with the program; a small stand-in has what players need, so nearly every tune plays, but the few that are partly BASIC programs (marked `_BASIC` in the High Voltage SID Collection) stay silent. With the collection's `DOCUMENTS/Songlengths.md5` in a folder above the file, each tune plays for its own length.

In the tracker a SID file is read the way a YM file is: at every call of its player each voice's wave, pitch, pulse width and envelope level is taken, a gate switched on starts a note, and the analysis finds the rows, the instruments and the patterns. A voice that goes through the filter gets the filter's type and resonance in its instrument and the cutoff as `Gxx` on the rows where it changes. Ring modulation and hard sync become oscillator 2's RING and SYNC, at the pitch of the voice that does it (in the table's `O` steps). Combined waves become the tracker's combined waves. Noise combined with another wave (played as noise) and the second and third chips are not brought into the tracker; the window after reading says which the tune uses.

**CHIP...** next to LOAD opens the chip music in `Sound` (or another folder, with **Folder...**): YM and SNDH files from the Atari ST and SID files from the Commodore 64, by the folders in it. Choose a song and it plays at once, as the chip played it; a search finds songs by name or folder, and **YM**, **SNDH** and **SID** choose which kinds are listed. A file with several tunes shows **Tune**, to hear another and open that one. **Open in tracker** (or a double-click) reads it into the tracker.

`MUSIC PLAY "music.ym"` plays a YM file as it is, through a copy of the chip in the program, special effects and all; `MUSIC PLAY "music.sndh"` plays an SNDH file the same way, and `MUSIC PLAY "music.sid"` a SID file on the emulated C64.

A song played once (not looping) ends when it jumps back to a place it has already played, with `Bxx` or `Dxx`, as in ProTracker; that is how a song says it repeats.

## Your own sound effects

On the C64 sound effects were made the same way as instruments: a table that changes the pitch and waveform every frame. A jump is a note that rises, an explosion noise that falls. In AMOS Like Basic you make them in the tracker and play them with `TRACK SFX`.

A **sound bank** is an ordinary tracker file, and its instruments are the sounds. `Sound/Tracker/sfx.amostrk` comes with eleven sounds to start with:

```basic
TRACK SFX LOAD "Sound/Tracker/sfx.amostrk"
TRACK SFX "Jump", "C-4"
WAIT 400
TRACK SFX "Coin", "B-5"
WAIT 400
TRACK SFX "Explosion", "C-4"
WAIT 800
```

| Command | Does |
|---|---|
| `TRACK SFX LOAD "file"` | loads a sound bank |
| `TRACK SFX instrument, note` | plays a sound; the instrument is a name or number, the note text such as `"C-4"` or `"C4"`, or a number (60 is C-4) |
| `TRACK SFX instrument, note, ms` | holds the note for that many milliseconds |
| `TRACK SFX instrument, note, ms, channel` | plays on a given channel |
| `TRACK SFX VOLUME volume` | the volume of the sound effects, 0 – 1 |
| `TRACK SFX STOP` | silences all sound effects |

| Sound in `sfx.amostrk` | Good for |
|---|---|
| `Jump` | jumping, a note that rises |
| `Bonk` | hitting the ceiling or a wall |
| `Fall` | falling, a whistle that drops |
| `Coin` | picking something up |
| `Explosion` | an explosion |
| `Laser` | shooting |
| `Powerup` | a bonus, a rising arpeggio |
| `Ouch` | getting hurt |
| `Blip` | menu choices |
| `Step` | footsteps |
| `Complete` | level complete |

The sounds play on synth channels 5 – 8, and each new sound takes the channel that becomes free first. A tracker song on channels 1 – 4 therefore carries on undisturbed. While a song with more channels plays, the sounds only use the channels above the song's; with six channels, 7 and 8. A song with eight channels or more lends channel 8 to the sound while it plays, as in many C64 games, and that channel of the song comes back at its next note. If you use `PLAY MUSIC` on channels 5 – 8, the sound effect borrows the channel and gives it back with the same settings afterwards.

Without a length the sound lasts as long as the instrument is made for: a sound with sustain 0 until it has faded, one with a table until the table ends, and otherwise a quarter of a second. The note decides the pitch, so the same sound can be played higher or lower, for example a coin that sounds brighter for each coin in a row.

### Making your own sounds

Open the sound bank in the tracker, or make a new song and remove the ready-made instruments. Each instrument is a sound. Give it a name that you use in `TRACK SFX`, and try it with the piano keys while you change it.

The table is the most important part. It moves one step per tick, 50 times a second. Some examples:

| Table | Sounds like |
|---|---|
| `0`, `+2`, `+4`, `+6`, `+8`, `+10`, `+12` | a jump: the note rises an octave |
| `NOISE +24`, `TRIANGLE 0`, `-3`, `-6`, `-9` | a thud: a click of noise followed by a falling note |
| `0`, `0`, `0`, `+5` | a coin: two notes after each other |
| `+24`, `+20`, `+16`, `+12`, `+8`, `+4`, `0` | a laser shot: the note falls fast |

Keep the tempo of the sound bank at 125. Then the tables run just as fast in the tracker as in the game.

## Sound files and music modules

You can also play recorded sounds and ready-made music:

| Command | Does |
|---|---|
| `SAM PLAY "file"` | plays a sound file (WAV, MP3, OGG) once |
| `SAM LOOP "file"` | plays a sound file over and over |
| `SAM STOP "file"` | stops the sound (`SAM STOP ""` stops all) |
| `MUSIC PLAY "file"` | plays a music module (MOD, XM, S3M, IT) or chip music from the Atari ST and the Spectrum (YM) |
| `MUSIC STOP` | stops the music |

```basic nocheck
MUSIC PLAY "Sound/Tracker/MODs/mus2.mod"
SAM PLAY "Sound/Effects/ding.mp3"
```

Sound effects go in `Sound/Effects`, where there are a few to start with (`ding.mp3`, `ding2.mp3`, `rain.mp3`, `stairs.mp3`). Music modules are the music format of the Amiga days, and there are thousands of them freely available online. If your music is an MP3, use `SAM LOOP`. Remember to check that you are allowed to use the music if you are going to share your game.

> **Try it:** Compose a little tune of your own on two channels: melody on channel 1 and bass on channel 2.
