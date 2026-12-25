# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

x8086NetEmu is a cycle-scheduled 8088/8086/80186 IBM PC (5150/5160) emulator. The CPU core and all
hardware emulation live in a VB.NET class library (`x8086NetEmu`); everything else (console app, GUI
frontends, test runners, code generators) consumes that library. No BIOS hacks are required — the
emulator boots real ROMs.

## Building and running

All projects target **net11.0**. There are two solutions:

- `x8086NetEmu.slnx` — full solution: core library, console, tooling (GenOpCodes, RunTests, RunTests2),
  legacy renderers, and the Eto.Forms frontends.
- `Eto.Forms/Eto.Forms.slnx` — just the cross-platform Eto GUI frontends.

```powershell
dotnet build x8086NetEmu.slnx -c Debug          # or -c Release
dotnet run --project Eto.Forms/x8086NetEmuEto.Wpf   # run the Windows (WPF) GUI
dotnet run --project x8086NetEmuConsole             # run the console frontend
```

Build outputs go **directly to `Release/`**, not framework subfolders — the core `.vbproj` sets
`AppendTargetFrameworkToOutputPath=false` and `OutputPath=..\Release\`. Do not "fix" paths to expect
`Release/net11.0/`. **Never `dotnet publish -r <rid>` with the default output path:** the publish's build step
writes the self-contained runtime (`hostfxr.dll`, `coreclr.dll`, ...) into `Release/`, after which the normal
framework-dependent `Release\x8086NetEmuEto.Wpf.exe` treats that folder as its .NET install and fails with "You must
install or update .NET". Publish with `-p:OutputPath=<some temp folder>\` (plus `-o` for the publish folder).
The launchers set `RollForward=Major`, so dev builds also run where only a newer .NET is installed.
The running emulator resolves ROMs, fonts, `settings.dat`, and disk images relative
to this folder via `X8086.BasePath` + `X8086.FixPath(...)`; ROMs are expected under `Release\roms\`.
`Release\disks\freedos-dist.img` is the bundled FreeDOS disk (see `Release\disks\README.md`); the default settings mount
`disks\freedos.img`, which `DiskImage` creates from the `-dist` copy on first use. Never mount or modify the `-dist`
file itself; rebuild it inside the emulator and keep the README's contents list in sync.

## Running the CPU conformance tests

The emulator is validated against the TomHarte 8088 ProcessorTests (per-opcode JSON `.gz` files under
`Release/8088_ProcessorTests/v1/`). Two runners exist and do the same job:

- `RunTests2` (C#) — the current runner. `dotnet run --project RunTests2` (run from `Release/` so the
  relative `8088_ProcessorTests/v1` path resolves). It drives the CPU one opcode at a time via
  `cpu.PreExecute()` / `cpu.Execute_DEBUG()` / `cpu.PostExecute()` and diffs registers, flags, and RAM.
- `RunTests` (VB) — older equivalent.

`RunTests2/Program.cs` maintains explicit `skipOpCodes` / `ignoreFlags` lists for opcodes that are
unsupported or have known flag discrepancies (Group 2 shifts/rotates, Group 3 MUL/DIV/IDIV, AAM/AAD).
When touching opcode or flag logic, check whether an entry there should be removed.

## Architecture

**CPU core — `x8086NetEmu/x8086.vb`** (the `X8086` class, ~2200 lines). Holds registers, flags, memory,
the instruction decoder, and owns the chipset. The fetch/decode/execute loop runs on a background `Task`
started by `cpu.Run()`. `x8087.vb` is the FPU.

**Scheduler — `x8086NetEmu/Helpers/Misc/Scheduler.vb`.** Timing is cycle-driven: peripherals register
`SchTask`s and are clocked against `X8086.BASECLOCK` (4.77 MHz). Video adapters, PIT, etc. advance via
this scheduler rather than wall-clock timers.

**Chipset — `x8086NetEmu/Chipset/`.** Faithful part-numbered peripherals: `PIC8259` (interrupts),
`PIT8254` (timer), `DMA8237`, `PPI8255`, `RTC`. All are I/O-port devices built on `IOPortHandler` /
`IIOPortHandler`; the CPU dispatches `IN`/`OUT` to whichever handler claimed the port.

**Machine variants.** The `X8086` constructor takes the BIOS image, ROM BASIC and memory size. `Models.IBMPC_5150` and
`IBMPC_5160` differ in how `PPI8255` wires the configuration switches, so the model must match the BIOS. Guest writes to
the system ROM area are ignored on a normal boot (CS = FFFFh) but not when a test runs code elsewhere.

**Adapters — `x8086NetEmu/Adapters/`.** This is the extension model. `Adapter` (`Adapters/Adapter.vb`)
is `MustInherit` and inherits `IOPortHandler`. You register adapters with `cpu.Adapters.Add(...)`, which
calls `SetUpAdapter` to wire ports. Categories: `Video/`, `Audio/` (Adlib, SoundBlaster, Speaker),
`Disk/` (floppy + hard disk controllers, plus a `FileSystem/` FAT12/16 explorer), `Keyboard/`, `Serial/`.

**Host-agnostic rendering.** Video is split into two layers. The base classes (`VideoAdapter` →
`CGAAdapter`, `VGAAdapter`) live in the core library and are `MustInherit` — they emulate the video
hardware and character generation but leave actual pixel blitting abstract (`Render`, `AutoSize`,
`ResizeRenderControl`). Each host UI provides a concrete subclass that draws onto its native surface.
The Eto subclasses are in `Eto.Forms/x8086NetEmuEto/Renderers/` (e.g. `CGAEtoForms : CGAAdapter`);
legacy WinForms/Console/WebUI subclasses are in `x8086NetEmuRenderers/`. To add a rendering backend,
subclass the core video adapter — don't fork it.

## Frontends and the .NET upgrade

The repo is mid-upgrade. Guidance that overrides appearances in the tree:

- **Eto.Forms is the frontend going forward; the WinForms version is discarded.** `Eto.Forms/` contains
  `x8086NetEmuEto` (shared UI) plus platform launchers `.Wpf`, `.Gtk`, `.Mac`. Do not invest in the old
  `x8086NetEmuWinForms` project. `MainForm.jeto.cs` shows the canonical wiring: construct `X8086`, then
  `Adapters.Add` a floppy controller, a CGA renderer, keyboard, mouse, and the audio adapters; load
  `settings.dat`; call `cpu.Run()`.
- **Eto emulator menu is keyboard-only:** shown solely via **Shift+Alt+Home**, never attached to the
  canvas right-click/context behavior, so canvas mouse input stays available to the emulated machine.
  On macOS the same options are also in the menu bar (`MainForm.BuildMacMenuBar`); both menus share
  `AddEmulatorItems` and `AddToolsItems`, so add new options there.
- **Eto mouse is hover-based and sticky:** while the cursor is over the emulator surface, hide the host
  cursor and forward all mouse events (including translating a host double-click into two full emulator
  click cycles). Once captured, input stays captured — the hidden host cursor is re-centered so it never
  hits a screen edge, and moving outside the window does not release it. It is released only by
  Shift+Alt+Home or by pushing the pointer firmly past any corner of the emulator surface.
  On macOS this works without Eto's `CaptureMouse` (`HostPointer.UseCapture`): it swallows the clicks meant for dialogs
  and menus. There the mouse is captured only while the emulator window is active.
- **Mouse speed:** host pixels are divided by the video Zoom before being sent as mickeys, so the guest
  pointer tracks the host pointer's on-screen speed; `MachineSettings.MouseSpeed` (Settings > Peripherals > Mouse) scales it.
- **Full screen:** `Renderers/FullScreen.cs` holds the state; GTK and macOS launchers replace `FullScreen.Set` with the
  native mode. While active, video adapters must not resize the window: `MainForm.ApplyZoom` picks the Zoom that fits
  and centers the canvas with the padding of `Surface`. `settings.Zoom` always stays the windowed zoom.
- **Tool windows** live in `Eto.Forms/x8086NetEmuEto/Tools/` (Debugger, Console/log viewer, Settings,
  Disk Explorer, text copy/paste helpers). The debugger captures CPU state on the emulation thread inside
  `InstructionDecoded` (never decode from the UI while the CPU may be executing — `Decode` borrows CS:IP).
  Text copy uses `ScreenText` (video memory in text modes, BIOS-font glyph matching in graphics modes);
  paste uses `TextPaster`, which types through the keyboard path paced by `PPI8255.PendingKeyData`.
  Video presenters expose input/frame access to these tools through `IEtoVideoAdapter`.
- **Machine setup:** `MachineSettings.cs` is an immutable record of the whole configuration and loads/saves
  `settings.dat` (keep the existing element names, the legacy frontends share the file; unknown elements are kept).
  `Tools/SettingsDialog.cs` edits it (tabs Machine, Peripherals, Drives). `MainForm` applies floppies, clock, speed,
  zoom and mouse sensitivity live; `MachineSettings.ChangesNeedingRestart` lists the rest. A new option goes in those three places.
- **Dark theme (default):** `x8086NetEmuEto/Theme.cs` holds the palette; call `Theme.Apply(window)` after building
  a window's content (then set any special colors, or mark controls with `Theme.Keep`). Native chrome is themed
  per launcher: `x8086NetEmuEto.Wpf/DarkTheme.cs` (WPF styles, including styles for Eto's control subclasses, and
  dark title bars), GTK's prefer-dark setting, and macOS's DarkAqua appearance. Use `Tools/Prompt` instead of
  `MessageBox`, which can't be themed. WPF's own Fluent dark theme conflicts with Eto's styling; don't use it.
- **Hard reset** in the Eto frontend rebuilds the whole machine through the `X8086` restart callback
  (`MainForm.RestartEmulation`), re-attaching open tool windows to the new instance.

## Conventions

- The core library is VB.NET with `Option Strict Off`, `Option Explicit On`, `Option Infer On`. Frontends
  and the C# test runner are C#. Match the language and style of the file you are editing.
- Sound uses **ManagedBass** (cross-platform), with native `bass` libraries copied per-RID from
  `x8086NetEmu/Bass/`. A `Win32` compile constant (`Debug` config) historically gated the Windows-only
  audio path; when adding audio code keep it working with `Win32=False` for non-Windows builds.
- `Helpers/OpCodes.vb` (the delegate table Release builds execute) is **generated** from the `Select Case opCode`
  in `x8086.vb` (`Execute_DEBUG`) by `GenOpCodes`. Every Release build of the core runs `GenOpCodes --auto` first
  (see the `GenerateOpCodes` target in `x8086NetEmu.vbproj`), so edit opcodes in `x8086.vb` only. Inside that
  Select Case, avoid the `:` statement separator (the generator splits it awkwardly) and keep each `Case &Hxx`
  line's trailing comment, which becomes the table comment.
- During the upgrade workflow: run the ProcessorTests before opening a PR, and do not merge/rebase the
  working branch back into its source branch automatically — open the PR and let a human merge.
