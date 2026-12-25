using System;
using Eto.Forms;

namespace x8086NetEmuEto.Mac {
    class Program {
        [STAThread]
        public static void Main(string[] args) {
            Application app = new(Eto.Platforms.Mac64);

            // Dark by default: the dark Aqua appearance for all native controls (macOS 10.14+; see x8086NetEmuEto.Theme)
            try {
                MonoMac.AppKit.NSApplication.SharedApplication.Appearance =
                    MonoMac.AppKit.NSAppearance.GetAppearance(MonoMac.AppKit.NSAppearance.NameDarkAqua);
            } catch {
                // Older macOS: Theme.Apply still darkens the windows themselves
            }

            x8086NetEmuEto.Renderers.HostPointer.UseCapture = false;

            x8086NetEmuEto.Renderers.FullScreen.Set = SetFullScreen;

            app.Run(new MainForm());
        }

        private static bool isWatchingFullScreen;

        private static void SetFullScreen(Form form, bool active) {
            MonoMac.AppKit.NSWindow window = (MonoMac.AppKit.NSWindow)form.ControlObject;
            if(!isWatchingFullScreen) {
                isWatchingFullScreen = true;
                window.CollectionBehavior |= MonoMac.AppKit.NSWindowCollectionBehavior.FullScreenPrimary;
                // Also tell when the user leaves it through the menu bar or the title bar
                window.DidEnterFullScreen += (s, e) => x8086NetEmuEto.Renderers.FullScreen.OnChanged(true);
                window.DidExitFullScreen += (s, e) => x8086NetEmuEto.Renderers.FullScreen.OnChanged(false);
            }
            if(x8086NetEmuEto.Renderers.FullScreen.IsActive != active) window.ToggleFullScreen(window);
        }
    }
}
