using System;
using Eto.Drawing;
using Eto.Forms;

namespace x8086NetEmuEto.Renderers {
    // Moves the host's mouse pointer. Platform launchers can replace Move where Eto's own way doesn't work.
    public static class HostPointer {
        // False where moving the pointer is impossible (Wayland) or pointless (virtual machines whose mouse reports
        // absolute positions). The mouse is then not captured: the guest follows it only while it is over the surface.
        public static bool CanMove { get; set; } = true;

        // Takes a position in screen coordinates
        public static Action<PointF> Move { get; set; } = location => Mouse.Position = location;
    }
}
