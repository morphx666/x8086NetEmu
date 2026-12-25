using System;
using System.IO;
using System.Runtime.InteropServices;
using Eto.Forms;
using x8086NetEmuEto.Renderers;

namespace x8086NetEmuEto.Gtk {
    class Program {
        [DllImport("libgdk-3.so.0")]
        private static extern void gdk_set_allowed_backends([MarshalAs(UnmanagedType.LPUTF8Str)] string backends);

        [STAThread]
        public static void Main(string[] args) {
            if(OperatingSystem.IsLinux()) SetUpLinux();

            Application app = new(Eto.Platforms.Gtk);

            // Without X11 (or with GDK_BACKEND=wayland) the pointer can't be moved
            if(Gdk.Display.Default?.NativeType.ToString() == "GdkWaylandDisplay") HostPointer.CanMove = false;

            // Dark by default: use the GTK theme's dark variant for the native widgets (see x8086NetEmuEto.Theme)
            try {
                global::Gtk.Settings.Default.ApplicationPreferDarkTheme = true;
            } catch {
                // Theme without a dark variant: Theme.Apply still darkens the windows themselves
            }

            FullScreen.Set = SetFullScreen;

            app.Run(new MainForm());
        }

        private static bool isWatchingFullScreen;

        private static void SetFullScreen(Form form, bool active) {
            global::Gtk.Window window = (global::Gtk.Window)form.ControlObject;
            if(!isWatchingFullScreen) {
                isWatchingFullScreen = true;
                // Also tells when the user leaves it through the window manager
                window.WindowStateEvent += (s, e) => {
                    if(e.Event.ChangedMask.HasFlag(Gdk.WindowState.Fullscreen)) FullScreen.OnChanged(e.Event.NewWindowState.HasFlag(Gdk.WindowState.Fullscreen));
                };
            }
            if(active) window.Fullscreen(); else window.Unfullscreen();
        }

        private static void SetUpLinux() {
            try {
                HostPointer.CanMove = !HasAbsoluteMouse(File.ReadAllText("/proc/bus/input/devices"));
            } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {
                // Unknown: assume a regular mouse
            }
            if(!HostPointer.CanMove) return;

            // The captured mouse is kept away from the edges by moving the host pointer, which Wayland doesn't allow.
            // Prefer X11 (XWayland supports it while the cursor is hidden). GDK_BACKEND still overrides this.
            try {
                gdk_set_allowed_backends("x11,*");
            } catch(Exception ex) when(ex is DllNotFoundException or EntryPointNotFoundException) {
                // Keep GTK's default
            }

            // Eto subtracts the monitor's position, but X11 coordinates span all monitors
            HostPointer.Move = location => Gdk.Display.Default.DefaultSeat.Pointer.Warp(Gdk.Screen.Default, (int)location.X, (int)location.Y);
        }

        // Virtual machines (VirtualBox's mouse integration, QEMU's and VMware's tablets) have a mouse that reports
        // absolute positions: moving the pointer has no lasting effect, and locking it (XWayland) stops all movement.
        // Touchpads and touchscreens also report positions, but have device properties (PROP) set.
        private static bool HasAbsoluteMouse(string devices) {
            foreach(string device in devices.Replace("\r", "").Split("\n\n")) {
                bool isMouse = false, hasProperties = false, hasPosition = false;
                foreach(string line in device.Split('\n')) {
                    if(line.StartsWith("H: Handlers=")) isMouse = line.Contains("mouse");
                    if(line.StartsWith("B: PROP=")) hasProperties = line["B: PROP=".Length..].Trim() != "0";
                    if(line.StartsWith("B: ABS=")) {
                        // Bitmap as hexadecimal words, lowest last; bits 0 and 1 are the X and Y axes
                        string lowest = line["B: ABS=".Length..].Trim().Split(' ')[^1];
                        hasPosition = ulong.TryParse(lowest, System.Globalization.NumberStyles.HexNumber, null, out ulong axes) && (axes & 3) == 3;
                    }
                }
                if(isMouse && hasPosition && !hasProperties) return true;
            }
            return false;
        }
    }
}
