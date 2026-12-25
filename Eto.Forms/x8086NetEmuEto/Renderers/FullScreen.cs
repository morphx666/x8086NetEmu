using System;
using Eto.Forms;

namespace x8086NetEmuEto.Renderers {
    // Full screen state of the emulator window. While it's active, the window's size isn't tied to the video Zoom:
    // MainForm sets the Zoom that fits the screen instead. Platform launchers can replace Set where there is a native
    // full screen mode, reporting every change (including those made by the user through the system) with OnChanged.
    public static class FullScreen {
        public static bool IsActive { get; private set; }

        // Raised on the UI thread
        public static event Action Changed;

        public static Action<Form, bool> Set { get; set; } = SetBorderless;

        public static void OnChanged(bool active) {
            if(IsActive == active) return;
            IsActive = active;
            Changed?.Invoke();
        }

        // A borderless maximized window covers the taskbar too, but only if it isn't resizable
        private static void SetBorderless(Form form, bool active) {
            if(active) {
                form.Resizable = false;
                form.WindowStyle = WindowStyle.None;
                form.WindowState = WindowState.Maximized;
            } else {
                form.WindowState = WindowState.Normal;
                form.WindowStyle = WindowStyle.Default;
                form.Resizable = true;
            }
            OnChanged(active);
        }
    }
}
