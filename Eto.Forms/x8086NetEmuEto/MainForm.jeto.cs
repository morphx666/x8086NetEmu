using Eto.Drawing;
using Eto.Forms;
using Eto.Serialization.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using x8086NetEmu;
using x8086NetEmuEto.Renderers;
using x8086NetEmuEto.Tools;

// http://pages.picoe.ca/docs/api/html/R_Project_EtoForms.htm

namespace x8086NetEmuEto {
    public class MainForm : Form {
        private X8086 cpu;
        protected Panel Surface;   // Fills the window; in full screen, its padding centers the Canvas
        protected Drawable Canvas;
        // Resolve ROMs, fonts, settings.dat and disk images relative to the executable's folder,
        // not the process working directory (which differs between Visual Studio, dotnet run,
        // shortcuts, etc.)
        private readonly string basePath = AppContext.BaseDirectory;
        private string runningApp = "";

        private MachineSettings settings;        // As saved: what the next (re)start uses
        private MachineSettings runningSettings; // What the current machine was built with

        private DebuggerForm debugger;
        private ConsoleForm console;
        private bool isClosing;
        private bool startFullScreen;

        // Text selection (Copy Text)
        private ScreenText selectionText;
        private bool isSelecting;
        private bool isDraggingSelection;
        private bool wasPausedBeforeSelection;
        private Point selectionFrom;
        private Point selectionTo;

        public MainForm() {
            JsonReader.Load(this);

            // On macOS the executable lives inside the .app bundle (App.app/Contents/MacOS),
            // so the emulator's data folder is three levels up
            if(Platform.IsMac) basePath = System.IO.Path.GetFullPath(System.IO.Path.Combine(basePath, "../../../"));

            // Collect the emulator's log from the start, so the Console shows it whenever it's opened
            ConsoleForm.LogStore.Start();

            Canvas.MouseDown += SelectionMouseDown;
            Canvas.MouseMove += SelectionMouseMove;
            Canvas.MouseUp += SelectionMouseUp;
            Canvas.KeyDown += SelectionKeyDown;

            // On macOS the surface doesn't lose the focus when another window or a dialog becomes active
            if(Platform.IsMac) LostFocus += (s, e) => ReleaseInput();

            Surface.SizeChanged += (s, e) => { if(FullScreen.IsActive) Application.Instance.AsyncInvoke(ApplyZoom); };
            FullScreen.Changed += () => {
                ReleaseInput(); // The surface moves under the pointer
                Application.Instance.AsyncInvoke(ApplyZoom);
            };

            X8086.BasePath = basePath; // Needed to find settings.dat before there is a machine
            settings = MachineSettings.Load();
            StartEmulation();
            BuildEmulatorMenu();
            if(Platform.IsMac) BuildMacMenuBar();
            RestoreToolWindows();
        }

        private void StartEmulation() {
            runningSettings = settings;

            string bios = settings.Bios;
            X8086.Models model = settings.Model;
            if(!MachineSettings.IsSystemBios(X8086.FixPath(bios))) {
                X8086.Notify("BIOS '{0}' not found (or not a system BIOS): using the default one", X8086.NotificationReasons.Err, bios);
                bios = MachineSettings.DefaultBios;
                model = X8086.Models.IBMPC_5160;
            }

            cpu = new X8086(settings.V20, settings.EmulateInt13, RestartEmulation, model, basePath,
                            bios, settings.RomBasic ? X8086.DEFAULT_BASIC : "", settings.MemoryKB);

            cpu.Adapters.Add(new FloppyControllerAdapter(cpu));

            cpu.Adapters.Add(settings.Video switch {
                VideoCards.CGA => new CGAEtoForms(cpu, Canvas),
                _ => new VGAEtoForms(cpu, Canvas)
            });

            cpu.Adapters.Add(new KeyboardAdapter(cpu));
            if(settings.Mouse) cpu.Adapters.Add(new MouseAdapter(cpu));

            cpu.Adapters.Add(new SpeakerAdapter(cpu));
            if(settings.Sound != SoundCards.None) {
                AdlibAdapter adlib = new(cpu);
                cpu.Adapters.Add(adlib);
                if(settings.Sound == SoundCards.SoundBlaster) {
                    cpu.Adapters.Add(new SoundBlaster(cpu, adlib, 0x220, (byte)settings.SoundBlasterIrq, (byte)settings.SoundBlasterDma));
                }
            }

            SetupCpuEventHandlers();
            ApplyLiveSettings();
            foreach(int index in settings.Drives.Keys) MountDrive(index);

            cpu.Run();

            AddCustomHooks();

            // Drawn after (on top of) the video adapter's own Paint handler
            Canvas.Paint -= PaintSelection;
            Canvas.Paint += PaintSelection;
        }

        // Invoked by X8086.HardReset() once the old machine has been shut down: build a new one in its place
        private void RestartEmulation() {
            if(isClosing) return;
            X8086 old = cpu;

            Task.Run(async () => {
                await Task.Delay(500);
                Application.Instance.AsyncInvoke(() => {
                    if(isClosing) return;
                    EndTextSelection(false);
                    for(int i = 0; i < 512; i++) old.FloppyController?.get_DiskImage(i)?.Close();

                    runningApp = "";
                    StartEmulation();
                    BuildEmulatorMenu();
                    debugger?.Attach(cpu);
                    SetTitleText();
                });
            });
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e) {
            base.OnClosing(e);
            if(e.Cancel) return;

            isClosing = true;
            SaveExtras(("consoleVisible", console != null), ("debuggerVisible", debugger != null),
                       ("fullScreen", FullScreen.IsActive), ("lastZoomLevel", settings.Zoom)); // The legacy frontend needs both
            EndTextSelection(false);
            debugger?.Close();
            console?.Close();

            try {
                cpu?.Close();
            } catch {
                // Shutting down anyway
            }
        }

        protected override void OnShown(EventArgs e) {
            base.OnShown(e);

            // Ensure the render surface starts with keyboard focus so the Shift+Alt+Home
            // handler in EtoVideoInputController receives keys without requiring the pointer
            // to hover over the Canvas first.
            Canvas?.Focus();

            if(startFullScreen) Application.Instance.AsyncInvoke(() => FullScreen.Set(this, true));
        }

        // The settings that can change while the machine runs (besides the floppies)
        private void ApplyLiveSettings() {
            cpu.SimulationMultiplier = settings.Speed;
            cpu.Clock = settings.Clock;
            if(FullScreen.IsActive || cpu.VideoAdapter.Zoom != settings.Zoom) ApplyZoom();
            if(cpu.VideoAdapter is IEtoVideoAdapter eva) eva.InputController.MouseSpeed = settings.MouseSpeed;
        }

        // In a window, the Zoom sets the window's size. In full screen the size is given: use the Zoom that fits.
        private void ApplyZoom() {
            if(isClosing || cpu?.VideoAdapter == null) return;

            if(!FullScreen.IsActive) {
                Surface.Padding = Padding.Empty;
                cpu.VideoAdapter.Zoom = settings.Zoom;
            } else {
                Size screen = Surface.Size;
                if(screen.Width <= 0 || screen.Height <= 0) return;

                double zoom = Math.Min(screen.Width / 640.0, screen.Height / 400.0);
                int x = screen.Width - (int)Math.Round(640 * zoom);
                int y = screen.Height - (int)Math.Round(400 * zoom);
                Surface.Padding = new Padding(x / 2, y / 2, x - x / 2, y - y / 2);
                if(cpu.VideoAdapter.Zoom != zoom) cpu.VideoAdapter.Zoom = zoom;
            }
            SetTitleText();
        }

        // Chosen by the user from the menu or the keyboard. Leaves the full screen, as the zoom only applies to the window.
        private void SetZoom(double zoom) {
            settings = settings with { Zoom = zoom };
            settings.Save();

            if(FullScreen.IsActive) {
                FullScreen.Set(this, false);
            } else {
                ApplyZoom();
            }
        }

        private void StepZoom(double step) => SetZoom(Math.Clamp(settings.Zoom + step, 0.25, 4));

        private void ToggleFullScreen() => FullScreen.Set(this, !FullScreen.IsActive);

        // Mounts (or ejects) a drive's image as set in the settings
        private void MountDrive(int index) {
            DiskImage di = null;
            if(settings.Drives.TryGetValue(index, out DriveSettings drive)) {
                di = new DiskImage(drive.Image, drive.ReadOnly, index >= MachineSettings.FirstHardDisk);
                if(di.Status != DiskImage.ImageStatus.DiskLoaded) {
                    X8086.Notify("Drive {0} left empty: unable to mount '{1}' ({2})", X8086.NotificationReasons.Err, MachineSettings.DriveName(index), drive.Image, di.Status);
                    di.Close();
                    di = null;
                }
            }
            cpu.FloppyController.set_DiskImage(index, di);
        }

        private void SetupCpuEventHandlers() {
            if(cpu.VideoAdapter != null) {
                cpu.VideoAdapter.KeyDown += (object s1, Adapter.XKeyEventArgs e1) => {
                    if(e1.Shift && e1.Alt && e1.KeyValue == (int)Adapter.XEventArgs.Keys.Home) {
                        ShowEmulatorMenu();
                        e1.Handled = true;
                    }
                };
            }

            cpu.MIPsUpdated += () => SetTitleText();

            // Something switched the CPU into debug mode (e.g. a breakpoint hook): bring up the debugger
            X8086 thisCpu = cpu;
            cpu.DebugModeChanged += (s, e) => Application.Instance.AsyncInvoke(() => {
                if(thisCpu == cpu && cpu.DebugMode && !isClosing) ShowDebugger();
            });

            if(cpu.VideoAdapter is IEtoVideoAdapter eva && eva.InputController != null) {
                eva.InputController.HotKeyPressed += key => {
                    switch(key) {
                        case Keys.C: BeginTextSelection(); break;
                        case Keys.V: PasteText(); break;
                        case Keys.Enter: ToggleFullScreen(); break;
                        case Keys.Add: StepZoom(0.25); break;
                        case Keys.Subtract: StepZoom(-0.25); break;
                        case Keys.D0: SetZoom(1); break;
                    }
                };
            }
        }

        #region Settings
        // Updates elements under <extras>, preserving the rest of settings.dat
        private void SaveExtras(params (string Name, object Value)[] values) {
            string fileName = X8086.FixPath("settings.dat");
            try {
                XDocument xml = XDocument.Load(fileName);
                XElement settings = xml.Element("settings");
                XElement extras = settings.Element("extras");
                if(extras == null) settings.Add(extras = new XElement("extras"));

                foreach((string name, object value) in values) {
                    extras.SetElementValue(name, Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture).ToLowerInvariant());
                }
                xml.Save(fileName);
            } catch(Exception ex) {
                X8086.Notify($"Unable to save settings: {ex.Message}", X8086.NotificationReasons.Err);
            }
        }

        private void RestoreToolWindows() {
            try {
                XElement extras = XDocument.Load(X8086.FixPath("settings.dat")).Element("settings")?.Element("extras");
                if(bool.TryParse(extras?.Element("consoleVisible")?.Value, out bool c) && c) ShowConsole();
                if(bool.TryParse(extras?.Element("debuggerVisible")?.Value, out bool d) && d) ShowDebugger();
                startFullScreen = bool.TryParse(extras?.Element("fullScreen")?.Value, out bool f) && f;
            } catch {
                // No settings: nothing to restore
            }
        }
        #endregion

        #region Tools
        private void ShowDebugger() {
            if(debugger != null) {
                debugger.BringToFront();
                return;
            }

            debugger = new DebuggerForm(cpu);
            debugger.Closed += (s, e) => {
                debugger = null;
                SetTitleText();
            };
            debugger.Show();
        }

        private void ShowConsole() {
            if(console != null) {
                console.BringToFront();
                return;
            }

            console = new ConsoleForm();
            console.Closed += (s, e) => console = null;
            console.Show();
        }

        private void ShowSettings() {
            bool wasPaused = cpu.IsPaused;
            cpu.Pause();

            SettingsDialog dlg = new(settings, runningSettings);
            SettingsResult result = dlg.ShowModal(this);

            if(result != SettingsResult.Cancel) {
                MachineSettings old = settings;
                settings = dlg.Settings;
                if(!settings.Save()) Prompt.Show(this, "The settings couldn't be saved to settings.dat, so they will be lost when the emulator is closed.", MessageBoxType.Warning);

                if(result == SettingsResult.SaveAndRestart) {
                    HardReset();
                    return;
                }

                ApplyLiveSettings();
                foreach(int index in old.Drives.Keys.Union(settings.Drives.Keys).Where(i => i < MachineSettings.FirstHardDisk)) {
                    if(old.Drives.GetValueOrDefault(index) != settings.Drives.GetValueOrDefault(index)) MountDrive(index);
                }
                SetTitleText();
            }

            if(!wasPaused) cpu.Resume();
        }

        private void HardReset() {
            EndTextSelection(false);
            runningApp = "";
            cpu.HardReset();
        }

        private void SoftReset() {
            runningApp = "";
            SetTitleText();
            cpu.SoftReset();
        }

        private void PasteText() {
            if(isSelecting || !Clipboard.Instance.ContainsText) return;
            TextPaster.Paste(cpu, Clipboard.Instance.Text);
            Canvas?.Focus();
        }
        #endregion

        #region Text selection (Copy Text)
        // Works in every video mode: see ScreenText. The machine is paused while selecting so the text doesn't
        // change under the selection; drag over the text to copy it, Esc or the right button cancels.
        private void BeginTextSelection() {
            if(isSelecting || cpu?.VideoAdapter is not IEtoVideoAdapter eva) return;

            wasPausedBeforeSelection = cpu.IsPaused;
            cpu.Pause();

            ScreenText text = ScreenText.Capture(cpu);
            if(text == null || text.Columns == 0 || text.Rows == 0) {
                if(!wasPausedBeforeSelection) cpu.Resume();
                Prompt.Show(this, "There is no text on the screen to copy.", MessageBoxType.Information);
                return;
            }

            selectionText = text;
            isSelecting = true;
            isDraggingSelection = false;
            eva.InputController.Suspended = true;
            Canvas.Cursor = Cursors.IBeam;
            Canvas.Focus();
            SetTitleText();
        }

        private void EndTextSelection(bool copy) {
            if(!isSelecting) return;

            if(copy && selectionText != null) {
                string text = selectionText.GetText(selectionFrom.X, selectionFrom.Y, selectionTo.X, selectionTo.Y);
                if(text.Length > 0) Clipboard.Instance.Text = text;
            }

            isSelecting = false;
            isDraggingSelection = false;
            selectionText = null;
            if(cpu?.VideoAdapter is IEtoVideoAdapter eva) eva.InputController.Suspended = false;
            Canvas.Cursor = Cursors.Default;
            if(!wasPausedBeforeSelection) cpu?.Resume();
            Canvas.Invalidate();
            SetTitleText();
        }

        private Point CellAt(PointF location) {
            int col = (int)(location.X / Math.Max(1, Canvas.Width) * selectionText.Columns);
            int row = (int)(location.Y / Math.Max(1, Canvas.Height) * selectionText.Rows);
            return new Point(Math.Clamp(col, 0, selectionText.Columns - 1), Math.Clamp(row, 0, selectionText.Rows - 1));
        }

        private void SelectionMouseDown(object sender, MouseEventArgs e) {
            if(!isSelecting) return;
            if(e.Buttons == MouseButtons.Alternate) {
                EndTextSelection(false);
            } else if(e.Buttons == MouseButtons.Primary) {
                selectionFrom = selectionTo = CellAt(e.Location);
                isDraggingSelection = true;
                Canvas.Invalidate();
            }
            e.Handled = true;
        }

        private void SelectionMouseMove(object sender, MouseEventArgs e) {
            if(!isSelecting || !isDraggingSelection) return;
            Point cell = CellAt(e.Location);
            if(cell != selectionTo) {
                selectionTo = cell;
                Canvas.Invalidate();
            }
            e.Handled = true;
        }

        private void SelectionMouseUp(object sender, MouseEventArgs e) {
            if(!isSelecting || !isDraggingSelection) return;
            selectionTo = CellAt(e.Location);
            EndTextSelection(true);
            e.Handled = true;
        }

        private void SelectionKeyDown(object sender, KeyEventArgs e) {
            if(isSelecting && e.Key == Keys.Escape) {
                EndTextSelection(false);
                e.Handled = true;
            }
        }

        private void PaintSelection(object sender, PaintEventArgs e) {
            if(!isSelecting || !isDraggingSelection || selectionText == null) return;

            Point a = selectionFrom, b = selectionTo;
            if(b.Y < a.Y || (b.Y == a.Y && b.X < a.X)) (a, b) = (b, a);

            float cw = Canvas.Width / (float)selectionText.Columns;
            float ch = Canvas.Height / (float)selectionText.Rows;
            Color highlight = Color.FromArgb(72, 61, 139, 140);

            for(int row = a.Y; row <= b.Y; row++) {
                int c0 = row == a.Y ? a.X : 0;
                int c1 = row == b.Y ? b.X : selectionText.Columns - 1;
                e.Graphics.FillRectangle(highlight, c0 * cw, row * ch, (c1 - c0 + 1) * cw, ch);
            }
        }
        #endregion

        private void ShowEmulatorMenu() {
            if(cpu?.Mouse != null) {
                cpu.Mouse.IsCaptured = false;
            }

            Application.Instance.Invoke(() => {
                if(Canvas.IsMouseCaptured) {
                    Canvas.ReleaseMouseCapture();
                }

                ContextMenu?.Show();
            });
        }

        private void SetTitleText() {
            string title = string.Format("x8086NetEmu [Menu: {0}]  {1:F2}MHz ● {2}% | {3} | {4:N2} MIPs | {5} {6}",
                            "Shift + Alt + Home",
                            cpu.Clock / X8086.MHz,
                            cpu.SimulationMultiplier * 100,
                            $"{cpu.VideoAdapter?.Name.Split(' ')[0]} Mode {cpu.VideoAdapter?.VideoMode:X2}{(cpu.VideoAdapter?.MainMode == VideoAdapter.MainModes.Text ? "T" : "G")} | Zoom {cpu.VideoAdapter?.Zoom * 100:0.#}%",
                            cpu.MIPs,
                            (cpu.IsHalted ? "Halted" : (cpu.DebugMode ? "Debugging" : (cpu.IsPaused ? "Paused" : "Running"))),
                            (runningApp != "" ? $" | {runningApp}" : ""));
            if(isSelecting) title = "Drag over the text to copy (Esc cancels) | " + title;

            Application.Instance.AsyncInvoke(() => { this.Title = title; });
        }

        // Code demonstration on how to attach custom hooks
        // http://stanislavs.org/helppc/int_21.html
        private void AddCustomHooks() {
            cpu.TryAttachHook(0x19, () => {
                runningApp = "";
                return false;
            });

            cpu.TryAttachHook(0x20, () => {
                runningApp = "";
                return false;
            });

            cpu.TryAttachHook(0x21, () => {
                /* TODO ERROR: Skipped IfDirectiveTrivia *//* TODO ERROR: Skipped DisabledTextTrivia *//* TODO ERROR: Skipped EndIfDirectiveTrivia */
                switch(cpu.Registers.AH) {
                    case 0x0:
                    case 0x4:
                    case 0x31: {
                        runningApp = "";
                        break;
                    }

                    case 0x4B: { // http://stanislavs.org/helppc/int_21-4b.html
                        string mode = "";

                        runningApp = GetInt21FunctionFileName(false);

                        switch(cpu.Registers.AL) {
                            case 0: {
                                mode = "L&X"; // Load & Execute
                                break;
                            }

                            case 1: {
                                mode = "LOD"; // Load
                                break;
                            }

                            case 2: {
                                mode = "UNK"; // Unknown
                                break;
                            }

                            case 3: {
                                mode = "LOO"; // Load Overlay
                                break;
                            }

                            case 4: {
                                mode = "LXB"; // Load & Execute in background
                                break;
                            }
                        }
                        X8086.Notify($"INT21:{cpu.Registers.AH} {mode}: {runningApp} -> {cpu.Registers.ES}:{cpu.Registers.BX}", X8086.NotificationReasons.Dbg);
                        break;
                    }
                }

                // Return False to notify the emulator that the interrupt was not handled.
                // Code execution will be transferred to the "native" interrupt handler.
                // Return True if you want to prevent the emulator from executing the code associated with this interrupt.
                // See INT13.vb for more information
                return false;
            });
        }

        private string GetInt21FunctionFileName(bool isFCB) {
            List<byte> b = [];
            UInt32 addr = X8086.SegmentOffsetToAbsolute(cpu.Registers.DS, cpu.Registers.DX);
            if(isFCB) {
                for(int i = 1; i <= 11; i++)
                    b.Add(cpu.Memory[addr + i]);
            } else
                while(cpu.Memory[addr] != 0) {
                    b.Add(cpu.Memory[addr]);
                    addr += 1;
                }
            return System.Text.Encoding.ASCII.GetString(b.ToArray());
        }

        private void BuildEmulatorMenu() {
            ContextMenu cm = new();

            // AsyncInvoke: let the menu close first
            cm.Items.Add(new ButtonMenuItem() { Text = "Settings...", Command = new Command((s, e) => Application.Instance.AsyncInvoke(ShowSettings)) });

            ButtonMenuItem emulator = new() { Text = "Emulator" };
            Action updateChecks = AddEmulatorItems(emulator.Items);
            cm.Opening += (s, e) => updateChecks();
            emulator.Items.Add(new SeparatorMenuItem());
            emulator.Items.Add(new ButtonMenuItem() { Text = "Exit", Command = new Command((s, e) => Application.Instance.Quit()) });
            cm.Items.Add(emulator);

            ButtonMenuItem tools = new() { Text = "Tools" };
            AddToolsItems(tools.Items);
            cm.Items.Add(tools);

            // Hand keyboard focus back to the emulator surface once the menu is dismissed
            cm.Closed += (s, e) => Application.Instance.AsyncInvoke(() => Canvas?.Focus());

            this.ContextMenu = cm;
        }

        // The same options in macOS's menu bar, with Settings and Quit in the application menu as usual on a Mac.
        // Built only once, as its commands always act on the current machine: Eto would keep showing a replaced menu
        // bar while a tool window is active.
        private void BuildMacMenuBar() {
            MenuBar menuBar = new(); // Eto adds the standard items (Hide, Quit, Close, Edit, Window...)

            menuBar.ApplicationItems.Add(new ButtonMenuItem() {
                Text = "Settings...",
                Order = 100,
                Shortcut = Keys.Application | Keys.Comma,
                Command = new Command((s, e) => Application.Instance.AsyncInvoke(ShowSettings))
            });

            // Eto's own menus: File = 100, Edit = 200, Window = 900
            SubMenuItem emulator = new() { Text = "Emulator", Order = 300 };
            Action updateChecks = AddEmulatorItems(emulator.Items);
            emulator.Opening += (s, e) => updateChecks();
            SubMenuItem tools = new() { Text = "Tools", Order = 400 };
            AddToolsItems(tools.Items);

            foreach(SubMenuItem menu in new[] { emulator, tools }) {
                // The surface keeps the focus, but gets no key-ups while the menu is open
                menu.Opening += (s, e) => ReleaseInput();
                menuBar.Items.Add(menu);
            }

            this.Menu = menuBar;
        }

        // Releases the keys held down in the guest and the captured mouse
        private void ReleaseInput() {
            if(isClosing || cpu?.VideoAdapter is not IEtoVideoAdapter eva || eva.InputController == null) return;
            eva.InputController.ReleaseKeys();
            eva.InputController.ReleaseMouse();
        }

        // Returns an action that updates the items' check marks, to be called when the menu opens
        private Action AddEmulatorItems(MenuItemCollection items) {
            items.Add(new ButtonMenuItem() { Text = "Soft Reset (CTRL+ALT+DEL)", Command = new Command((s, e) => SoftReset()) });
            items.Add(new ButtonMenuItem() { Text = "Hard Reset", Command = new Command((s, e) => HardReset()) });

            items.Add(new SeparatorMenuItem());

            SubMenuItem zoom = new() { Text = "Zoom" };
            List<(CheckMenuItem Item, double Zoom)> levels = [];
            foreach(double level in MachineSettings.ZoomLevels) {
                CheckMenuItem item = new() { Text = $"{level * 100:0.#}%", Command = new Command((s, e) => Application.Instance.AsyncInvoke(() => SetZoom(level))) };
                levels.Add((item, level));
                zoom.Items.Add(item);
            }
            zoom.Items.Add(new SeparatorMenuItem());
            zoom.Items.Add(new ButtonMenuItem() { Text = "Zoom In (Shift+Alt+Plus)", Command = new Command((s, e) => Application.Instance.AsyncInvoke(() => StepZoom(0.25))) });
            zoom.Items.Add(new ButtonMenuItem() { Text = "Zoom Out (Shift+Alt+Minus)", Command = new Command((s, e) => Application.Instance.AsyncInvoke(() => StepZoom(-0.25))) });
            items.Add(zoom);
            CheckMenuItem fullScreen = new() { Text = "Full Screen (Shift+Alt+Enter)", Command = new Command((s, e) => Application.Instance.AsyncInvoke(ToggleFullScreen)) };
            items.Add(fullScreen);

            items.Add(new SeparatorMenuItem());

            items.Add(new ButtonMenuItem() { Text = "Load State...", Command = new Command((s, e) => Application.Instance.AsyncInvoke(() => ShowComingSoon("Load State"))) });
            items.Add(new ButtonMenuItem() { Text = "Save State...", Command = new Command((s, e) => Application.Instance.AsyncInvoke(() => ShowComingSoon("Save State"))) });

            return () => {
                foreach((CheckMenuItem item, double level) in levels) item.Checked = !FullScreen.IsActive && Math.Abs(level - settings.Zoom) < 0.001;
                fullScreen.Checked = FullScreen.IsActive;
            };
        }

        private void ShowComingSoon(string feature) {
            ReleaseInput();
            Prompt.Show(this, $"{feature} isn't available yet: it's still being worked on.", MessageBoxType.Information);
        }

        private void AddToolsItems(MenuItemCollection items) {
            items.Add(new ButtonMenuItem() { Text = "Debugger...", Command = new Command((s, e) => ShowDebugger()) });
            items.Add(new ButtonMenuItem() { Text = "Console...", Command = new Command((s, e) => ShowConsole()) });

            items.Add(new SeparatorMenuItem());

            // AsyncInvoke: let the menu close (and the surface regain focus) first
            items.Add(new ButtonMenuItem() { Text = "Copy Text (Shift+Alt+C)", Command = new Command((s, e) => Application.Instance.AsyncInvoke(() => {
                if(Platform.IsMac) Focus(); // The menu bar can also be used from a tool window
                BeginTextSelection();
            })) });
            items.Add(new ButtonMenuItem() { Text = "Paste Text (Shift+Alt+V)", Command = new Command((s, e) => Application.Instance.AsyncInvoke(PasteText)) });
        }

    }
}