using System;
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

            // Dark by default: use the GTK theme's dark variant for the native widgets (see x8086NetEmuEto.Theme)
            try {
                global::Gtk.Settings.Default.ApplicationPreferDarkTheme = true;
            } catch {
                // Theme without a dark variant: Theme.Apply still darkens the windows themselves
            }

            app.Run(new MainForm());
        }

        private static void SetUpLinux() {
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
    }
}
