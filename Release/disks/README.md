# Bundled disk: FreeDOS 1.4

`freedos-dist.img` is a 64 MB hard disk (one FAT16 partition, 130 cylinders × 16 heads × 63 sectors) with
[FreeDOS](https://www.freedos.org/) 1.4, a few free games and programs to test the sound. The default settings mount it as drive C:, so a fresh
clone boots straight into DOS.

The emulator never writes to this file. The first time `disks/freedos.img` is mounted, it is created as a copy of
`freedos-dist.img` (any image named `<name>-dist.<ext>` works this way). To start over with a clean disk, delete
`freedos.img`.

## Contents

- **FreeDOS 1.4**, the 8086 package set, installed by the official FreeDOS 1.4 Floppy-Only Edition
  (`FD14-FloppyEdition.zip`, SHA-256 `45b1fa7c52dd996c3bfa5e352ffcd410781b952a6ad629f15a4c9ec4bbaefc5a`). The installer
  ran unattended inside x8086NetEmu on an 8088.
- **Games and a mouse driver** from the FreeDOS 1.4 package repository, installed with FreeDOS's `FDINST`. Every game
  runs on an 8088 except Sudoku86, which needs the mouse.

  | Command    | Package        | License                     | Notes                                      |
  |------------|----------------|-----------------------------|--------------------------------------------|
  | `INVADERS` | psrinvad 1.1l  | Freely distributable (with source) | Space Invaders, VGA                 |
  | `EV4DE`    | ev4de 1.2a     | GPL-3                       | 4D: fly through an asteroid field, EGA     |
  | `ZMIY`     | zmiy 0.85.2    | BSD-2-Clause                | Snake                                      |
  | `TETRIS`   | vitetris 0.55a | BSD-2-Clause                | Tetris (16-bit build), uses NANSI.SYS      |
  | `SENET`    | senet 1.0a     | GPL-2                       | Ancient Egyptian board game                |
  | `ELIZA`    | eliza 1.01a    | Public domain               | The classic chatbot                        |
  | `SUDOKU`   | sudoku86 1.0.3a| BSD-2-Clause                | Needs the mouse, so V20 mode only          |
  | (driver)   | ctmouse 2.1b4  | GPL-2                       | CuteMouse, for the serial mouse on COM1    |

  Type `GAMES` at the prompt for the list. The commands are small batch files in `C:\FREEDOS\LINKS`.

- **Sound**, for the AdLib and the Sound Blaster. Both run on an 8088 at 4.77 MHz.

  | Command  | What it does                                                                                    |
  |----------|-------------------------------------------------------------------------------------------------|
  | `MUSIC`  | Plays the songs in `C:\MUSIC` on the AdLib, or the MIDI file given (`MUSIC SONG.MID`). Enter skips to the next song, Esc quits. |
  | `SBTEST` | Checks the Sound Blaster's chip, interrupt and DMA while playing a few notes. Esc stops it.      |

  - `MUSIC` uses [DOSMid](https://dosmid.sourceforge.net/) 0.9.8 (BSD-2-Clause), from the FreeDOS 1.4 package repository,
    installed with `FDINST` in `C:\APPS\DOSMID`.
  - The songs are Beethoven's Ode to Joy, Bach's Prelude in C major (BWV 846) and Pachelbel's Canon in D. The music is
    in the public domain, and the arrangements were made for x8086NetEmu and released under CC0.
  - `SBTEST` was written for x8086NetEmu (MIT). Its source is [src/sbtest.asm](src/sbtest.asm), also on the disk in
    `C:\APPS\SBTEST`. Build it with [NASM](https://www.nasm.us/): `nasm -o sbtest.com sbtest.asm`.

## Changes from a stock install

- `FDAUTO.BAT`: FreeDOS's template sends boot menu option 1 (the normal boot) to the end of the file. It is meant
  for option 2 (Emergency Mode), so the check now uses option 2, and the normal boot shows FreeDOS's welcome text again.
  CuteMouse is loaded only when `VINFO /M` reports a 186 or better. It uses 186 instructions, so in 8088 mode it
  is skipped and the mouse isn't available. Lines pointing to `GAMES`, `MUSIC` and `SBTEST` were added after the welcome.
  `BLASTER` is set to match the emulated Sound Blaster's default settings (`A220 I5 D1 T3`); if you change them in the
  Settings window, change this line too.
- `FDCONFIG.SYS`: NANSI.SYS (already installed by FreeDOS) is loaded for the normal boot.

## Source code

FreeDOS and these packages are free software. The Floppy-Only Edition omits the source code to save space. The
source for every FreeDOS 1.4 package, including the games, CuteMouse and DOSMid above, is in the same package files
(`SOURCE\` folder) in the
[FreeDOS 1.4 repository](https://www.ibiblio.org/pub/micro/pc-stuff/freedos/files/repositories/1.4/) and on the
FreeDOS 1.4 BonusCD, both linked from <https://www.freedos.org/download/>.
