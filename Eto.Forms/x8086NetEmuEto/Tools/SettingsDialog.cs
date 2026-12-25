using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Eto.Drawing;
using Eto.Forms;
using x8086NetEmu;

namespace x8086NetEmuEto.Tools {
    public enum SettingsResult { Cancel, Save, SaveAndRestart }

    // The machine's whole configuration in one place: BIOS, processor, memory, cards and drives. It edits a copy of the
    // settings (see Settings) and touches nothing else: MainForm applies the result. What can't change while the
    // machine runs is listed at the bottom and takes effect the next time it's (re)started.
    public class SettingsDialog : Dialog<SettingsResult> {
        // A drop-down list of values
        private sealed class Choice<T> {
            private readonly List<T> values = [];
            public readonly DropDown Control = new() { Width = 300 };

            public Choice(Action changed, params (string Text, T Value)[] items) {
                foreach((string text, T value) in items) Add(text, value);
                Control.SelectedIndexChanged += (s, e) => changed();
            }

            public void Add(string text, T value) {
                values.Add(value);
                Control.Items.Add(text);
            }

            public int Find(Predicate<T> match) => values.FindIndex(match);

            public T Value {
                get => values[Math.Max(0, Control.SelectedIndex)];
                set => Control.SelectedIndex = values.IndexOf(value);
            }

            // Selects a number, adding it when it isn't one of the choices (e.g. settings.dat edited by hand)
            public void Select(Predicate<T> match, string text, T value) {
                if(Find(match) == -1) Add(text, value);
                Control.SelectedIndex = Find(match);
            }
        }

        private sealed class DriveRow {
            public int Index;
            public TextBox FileName;
            public CheckBox ReadOnly;
            public Button Eject;
            public Button Explore;
            public bool HardDisk => Index >= MachineSettings.FirstHardDisk;
        }

        private static int lastTab; // The window reopens where it was left

        private readonly MachineSettings running;
        private bool updating = true;

        private readonly Choice<MachineTypes> machine;
        private readonly Choice<string> bios;
        private readonly CheckBox romBasic = new() { Text = "Install ROM BASIC (starts when there is no disk to boot from)" };
        private readonly Label biosInfo = Hint("");
        private readonly Choice<bool> processor;
        private readonly Choice<double> clock;
        private readonly Choice<double> speed;
        private readonly Choice<int> memory;

        private readonly Choice<VideoCards> video;
        private readonly Choice<double> zoom;
        private readonly Choice<SoundCards> sound;
        private readonly Choice<int> soundIrq;
        private readonly Choice<int> soundDma;
        private readonly CheckBox mouse = new() { Text = "Microsoft serial mouse on COM1" };
        private readonly Choice<double> mouseSpeed;

        private readonly DriveRow[] drives = [.. new[] { 0, 1, 128, 129 }.Select(i => new DriveRow { Index = i })];
        private readonly CheckBox int13 = new() { Text = "Fast disk access (emulate the BIOS disk services, INT 13h)" };

        private readonly Label restartInfo = Theme.Keep(new Label { TextColor = Theme.Warning, Wrap = WrapMode.Word, Height = 36, VerticalAlignment = VerticalAlignment.Center });

        // The edited settings
        public MachineSettings Settings { get; private set; }

        /// <param name="settings">The saved settings, to be edited</param>
        /// <param name="running">The settings the current machine was started with</param>
        public SettingsDialog(MachineSettings settings, MachineSettings running) {
            Settings = settings;
            this.running = running;

            Title = "Settings";
            Resizable = true;
            Padding = 10;
            ClientSize = new Size(840, 500);
            Result = SettingsResult.Cancel;

            machine = new(Changed, ("Automatic (from the BIOS)", MachineTypes.Auto), ("IBM PC (5150)", MachineTypes.PC5150), ("IBM PC/XT (5160)", MachineTypes.XT5160));
            bios = new(Changed);
            processor = new(Changed, ("Intel 8088", false), ("NEC V20 (adds the 80186 instructions)", true));
            clock = new(Changed, [.. new[] { 4_770_000d, 9_540_000, 19_080_000, 38_160_000, 47_700_000 }.Select(hz => (ClockText(hz), hz))]);
            speed = new(Changed, [.. new[] { 0.25, 0.5, 1, 1.5, 2 }.Select(v => ($"{v:P0}", v))]);
            memory = new(Changed, [.. new[] { 64, 128, 256, 384, 512, 640 }.Select(kb => ($"{kb} KB", kb))]);
            video = new(Changed, ("VGA (with a Tseng ET4000 BIOS)", VideoCards.VGA), ("CGA", VideoCards.CGA));
            zoom = new(Changed, [.. MachineSettings.ZoomLevels.Select(v => ($"{v:P0}", v))]);
            sound = new(Changed, ("None (PC speaker only)", SoundCards.None), ("AdLib", SoundCards.AdLib), ("Sound Blaster 2.0 (includes AdLib)", SoundCards.SoundBlaster));
            soundIrq = new(Changed, ("3", 3), ("5", 5), ("7", 7));
            soundDma = new(Changed, ("1", 1), ("3", 3));
            mouseSpeed = new(Changed, [.. new[] { 0.25, 0.4, 0.5, 0.6, 0.75, 0.9, 1, 1.25, 1.5, 2 }.Select(v => ($"{v:P0}", v))]);
            foreach(DropDown d in new[] { soundIrq.Control, soundDma.Control }) d.Width = 80;
            foreach(CheckBox c in new[] { romBasic, mouse, int13 }) c.CheckedChanged += (s, e) => Changed();

            TabControl tabs = new() {
                Pages = {
                    new TabPage { Text = "Machine", Content = BuildMachinePage(), Padding = 10 },
                    new TabPage { Text = "Peripherals", Content = BuildPeripheralsPage(), Padding = 10 },
                    new TabPage { Text = "Drives", Content = BuildDrivesPage(), Padding = 10 }
                }
            };
            tabs.SelectedIndex = lastTab;
            tabs.SelectedIndexChanged += (s, e) => lastTab = Math.Max(0, tabs.SelectedIndex);

            Button ok = new() { Text = "OK" };
            ok.Click += (s, e) => Close(SettingsResult.Save);
            Button restart = new() { Text = "OK && Restart", ToolTip = "Save and restart the emulated machine" };
            restart.Click += (s, e) => Close(SettingsResult.SaveAndRestart);
            Button cancel = new() { Text = "Cancel" };
            cancel.Click += (s, e) => Close(SettingsResult.Cancel);
            DefaultButton = ok;
            AbortButton = cancel;
            PositiveButtons.Add(restart);
            PositiveButtons.Add(ok);
            NegativeButtons.Add(cancel);

            Content = new TableLayout { Spacing = new Size(0, 6), Rows = { new TableRow(tabs) { ScaleHeight = true }, restartInfo } };
            Theme.Apply(this);
            ShowSettings();
        }

        #region Pages
        private static Label Hint(string text) => Theme.Keep(new Label { Text = text, TextColor = Theme.DimText, Wrap = WrapMode.Word });

        private static TableRow Row(string caption, params Control[] controls) {
            StackLayout content = new() { Orientation = Orientation.Horizontal, Spacing = 6, VerticalContentAlignment = VerticalAlignment.Center };
            foreach(Control c in controls) content.Items.Add(c);
            return new TableRow(new Label { Text = caption, Width = 130, VerticalAlignment = VerticalAlignment.Center }, new TableCell(content, true));
        }

        private static GroupBox Group(string title, params TableRow[] rows) {
            TableLayout table = new() { Spacing = new Size(6, 8), Padding = 10 };
            foreach(TableRow r in rows) table.Rows.Add(r);
            return new GroupBox { Text = title, Content = table };
        }

        private static TableLayout Page(params Control[] controls) {
            TableLayout page = new() { Spacing = new Size(0, 10) };
            foreach(Control c in controls) page.Rows.Add(c);
            page.Rows.Add(null);
            return page;
        }

        private Control BuildMachinePage() {
            Button browse = new() { Text = "Browse..." };
            browse.Click += (s, e) => BrowseBios();

            return Page(
                Group("System",
                    Row("BIOS:", bios.Control, browse),
                    Row("", biosInfo),
                    Row("Machine type:", machine.Control),
                    Row("Memory:", memory.Control),
                    Row("", romBasic)),
                Group("Processor",
                    Row("Processor:", processor.Control),
                    Row("Clock:", clock.Control),
                    Row("Emulation speed:", speed.Control, Hint("Speeds up or slows down the whole machine"))));
        }

        private Control BuildPeripheralsPage() => Page(
            Group("Video", Row("Card:", video.Control), Row("Zoom:", zoom.Control)),
            Group("Sound",
                Row("Card:", sound.Control),
                Row("Sound Blaster:", new Label { Text = "IRQ" }, soundIrq.Control, new Label { Text = "DMA" }, soundDma.Control, Hint("Address 220h"))),
            Group("Mouse",
                Row("Type:", mouse),
                Row("Sensitivity:", mouseSpeed.Control, Hint("At 100% it moves as fast as the host's pointer"))));

        private Control BuildDrivesPage() {
            TableLayout table = new() { Spacing = new Size(6, 8), Padding = 10 };
            foreach(DriveRow row in drives) table.Rows.Add(BuildDriveRow(row));

            return Page(
                new GroupBox { Text = "Disk images", Content = table },
                Hint("Drop an image file on a drive to select it. Floppies are swapped right away; hard disks when the machine restarts.\n" +
                     "After changing a disk from the Disk Explorer, restart so DOS doesn't keep using its cached copy."),
                int13,
                Hint("When off, the BIOS drives the floppy controller itself: hard disks aren't available, and XT BIOSes only read 360 KB floppies."));
        }

        private TableRow BuildDriveRow(DriveRow row) {
            Label label = new() { Text = $"{(row.HardDisk ? "Hard disk" : "Floppy")} {MachineSettings.DriveName(row.Index)}", VerticalAlignment = VerticalAlignment.Center, Width = 80 };

            // Fixed width: WPF text boxes otherwise grow to fit long paths, widening the whole dialog
            row.FileName = new TextBox { ReadOnly = true, PlaceholderText = "(empty)", Width = 340 };
            row.ReadOnly = new CheckBox { Text = "Read only" };
            row.ReadOnly.CheckedChanged += (s, e) => {
                if(!updating && Drive(row) is DriveSettings d) SetDrive(row, d with { ReadOnly = row.ReadOnly.Checked == true });
            };

            Button load = new() { Text = "Load..." };
            load.Click += (s, e) => BrowseImage(row);
            row.Eject = new Button { Text = "Eject" };
            row.Eject.Click += (s, e) => SetDrive(row, null);
            row.Explore = new Button { Text = "Explore..." };
            row.Explore.Click += (s, e) => {
                if(Drive(row) is not DriveSettings d) return;
                try {
                    new DiskExplorerForm(MachineSettings.FullPath(d.Image)).ShowModal(this);
                } catch(Exception ex) {
                    Prompt.Show(this, $"Unable to open the image: {ex.Message}", MessageBoxType.Error);
                }
            };

            // Drop a disk image from the host onto the row to select it
            foreach(Control c in new Control[] { label, row.FileName }) {
                c.AllowDrop = true;
                c.DragOver += (s, e) => e.Effects = DroppedFile(e) != null ? DragEffects.Copy : DragEffects.None;
                c.DragDrop += (s, e) => { if(DroppedFile(e) is string file) SelectImage(row, file); };
            }

            return new TableRow(label, new TableCell(row.FileName, true), row.ReadOnly, load, row.Eject, row.Explore);
        }

        private static string DroppedFile(DragEventArgs e) {
            if(!e.Data.ContainsUris) return null;
            Uri uri = e.Data.Uris?.FirstOrDefault(u => u.IsFile);
            return uri != null && File.Exists(uri.LocalPath) ? uri.LocalPath : null;
        }
        #endregion

        #region BIOS
        private static string BiosText(string path) => Path.GetFileName(path) + (MachineSettings.BiosDate(X8086.FixPath(path)) is string date ? $" ({date})" : "");

        private void SelectBios(string path) {
            string full = MachineSettings.FullPath(path);
            bios.Select(b => string.Equals(MachineSettings.FullPath(b), full, StringComparison.OrdinalIgnoreCase), BiosText(path), path);
        }

        // Every system BIOS found in the roms folder
        private void ListBioses() {
            try {
                foreach(string file in Directory.GetFiles(X8086.FixPath("roms")).Order()) {
                    if(MachineSettings.IsSystemBios(file)) SelectBios(MachineSettings.ToStoredPath(file));
                }
            } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {
                X8086.Notify("Unable to list the BIOS images: {0}", X8086.NotificationReasons.Warn, ex.Message);
            }
        }

        private void BrowseBios() {
            using OpenFileDialog dlg = new() { Title = "Select a BIOS Image" };
            dlg.Filters.Add(new FileFilter("ROM Images", ".rom", ".bin"));
            dlg.Filters.Add(new FileFilter("All Files", ".*"));
            SetDirectory(dlg, MachineSettings.FullPath(bios.Value), "roms");
            if(dlg.ShowDialog(this) != DialogResult.Ok) return;

            if(!MachineSettings.IsSystemBios(dlg.FileName)) {
                Prompt.Show(this, $"'{Path.GetFileName(dlg.FileName)}' isn't a PC or XT system BIOS.", MessageBoxType.Error);
                return;
            }
            SelectBios(MachineSettings.ToStoredPath(dlg.FileName));
        }

        private static void SetDirectory(OpenFileDialog dlg, string currentFile, string defaultFolder) {
            string dir = currentFile != null && File.Exists(currentFile) ? Path.GetDirectoryName(currentFile) : X8086.FixPath(defaultFolder);
            if(Directory.Exists(dir)) dlg.Directory = new Uri(Path.GetFullPath(dir) + Path.DirectorySeparatorChar);
        }
        #endregion

        #region Drives
        private DriveSettings Drive(DriveRow row) => Settings.Drives.GetValueOrDefault(row.Index);

        private void SetDrive(DriveRow row, DriveSettings drive) {
            Settings = Settings with { Drives = drive == null ? Settings.Drives.Remove(row.Index) : Settings.Drives.SetItem(row.Index, drive) };
            UpdateState();
        }

        private void BrowseImage(DriveRow row) {
            using OpenFileDialog dlg = new() { Title = $"Select {(row.HardDisk ? "Hard Disk" : "Floppy")} Image" };
            dlg.Filters.Add(new FileFilter("Disk Images", ".img", ".ima", ".vfd", ".flp", ".dsk"));
            dlg.Filters.Add(new FileFilter("All Files", ".*"));
            SetDirectory(dlg, Drive(row) is DriveSettings d ? MachineSettings.FullPath(d.Image) : null, "disks");
            if(dlg.ShowDialog(this) == DialogResult.Ok) SelectImage(row, dlg.FileName);
        }

        private void SelectImage(DriveRow row, string fileName) {
            // Check that it can be mounted
            DiskImage di = new(fileName, true, row.HardDisk);
            DiskImage.ImageStatus status = di.Status;
            di.Close();
            if(status != DiskImage.ImageStatus.DiskLoaded) {
                Prompt.Show(this, $"Unable to use '{fileName}': {status}", MessageBoxType.Error);
                return;
            }
            SetDrive(row, new DriveSettings(MachineSettings.ToStoredPath(fileName), row.ReadOnly.Checked == true));
        }
        #endregion

        private static string ClockText(double hz) => $"{hz / X8086.MHz:F2} MHz";

        // Settings -> controls
        private void ShowSettings() {
            updating = true;
            MachineSettings s = Settings;

            ListBioses();
            SelectBios(s.Bios);
            machine.Value = s.Machine;
            romBasic.Checked = s.RomBasic;
            processor.Value = s.V20;
            clock.Select(hz => Math.Abs(hz - s.Clock) < 10_000, ClockText(s.Clock), s.Clock); // The base clock is also written as 4.77273 MHz
            speed.Select(v => Math.Abs(v - s.Speed) < 0.001, $"{s.Speed:P0}", s.Speed);
            memory.Select(kb => kb == s.MemoryKB, $"{s.MemoryKB} KB", s.MemoryKB);
            video.Value = s.Video;
            zoom.Select(v => Math.Abs(v - s.Zoom) < 0.001, $"{s.Zoom:P0}", s.Zoom);
            sound.Value = s.Sound;
            soundIrq.Value = s.SoundBlasterIrq;
            soundDma.Value = s.SoundBlasterDma;
            mouse.Checked = s.Mouse;
            mouseSpeed.Select(v => Math.Abs(v - s.MouseSpeed) < 0.001, $"{s.MouseSpeed:P0}", s.MouseSpeed);
            int13.Checked = s.EmulateInt13;

            updating = false;
            UpdateState();
        }

        // Controls -> settings (the drives are updated by their own controls)
        private void Changed() {
            if(updating) return;
            Settings = Settings with {
                Machine = machine.Value,
                Bios = bios.Value,
                RomBasic = romBasic.Checked == true,
                V20 = processor.Value,
                Clock = clock.Value,
                Speed = speed.Value,
                MemoryKB = memory.Value,
                Video = video.Value,
                Zoom = zoom.Value,
                Sound = sound.Value,
                SoundBlasterIrq = soundIrq.Value,
                SoundBlasterDma = soundDma.Value,
                Mouse = mouse.Checked == true,
                MouseSpeed = mouseSpeed.Value,
                EmulateInt13 = int13.Checked == true
            };
            UpdateState();
        }

        private void UpdateState() {
            updating = true;
            foreach(DriveRow row in drives) {
                DriveSettings d = Drive(row);
                string file = d == null ? "" : MachineSettings.FullPath(d.Image);
                row.FileName.Text = file;
                row.FileName.ToolTip = file;
                row.ReadOnly.Checked = d?.ReadOnly ?? false;
                row.ReadOnly.Enabled = d != null;
                row.Eject.Enabled = d != null;
                row.Explore.Enabled = d != null && File.Exists(file);
            }
            updating = false;

            soundIrq.Control.Enabled = soundDma.Control.Enabled = Settings.Sound == SoundCards.SoundBlaster;

            mouseSpeed.Control.Enabled = Settings.Mouse;

            bool is5150 = Settings.Model == X8086.Models.IBMPC_5150;
            if(!MachineSettings.IsSystemBios(X8086.FixPath(Settings.Bios))) {
                biosInfo.Text = "Not found, or not a system BIOS";
                biosInfo.TextColor = Theme.ErrorText;
            } else if(is5150 && Settings.Clock > 5_000_000) {
                biosInfo.Text = "The IBM PC BIOS checks the timer against the processor's speed: use the 4.77 MHz clock";
                biosInfo.TextColor = Theme.Warning;
            } else {
                biosInfo.Text = $"For the {(MachineSettings.DetectModel(X8086.FixPath(Settings.Bios)) == X8086.Models.IBMPC_5150 ? "IBM PC (5150)" : "IBM PC/XT (5160) and compatibles")}. " +
                                (MachineSettings.FullPath(Settings.Bios) == MachineSettings.FullPath(MachineSettings.DefaultBios)
                                    ? "Copy more BIOS images to the roms folder to list them here."
                                    : "Original BIOSes only start from a floppy: to start from a hard disk, use pcxtbios.rom.");
                biosInfo.TextColor = Theme.DimText;
            }

            IReadOnlyList<string> changes = Settings.ChangesNeedingRestart(running);
            restartInfo.Text = changes.Count == 0 ? "" : $"Takes effect when the machine restarts: {string.Join(", ", changes)}.";
        }
    }
}
