using System;
using Eto.Drawing;
using Eto.Forms;

namespace x8086NetEmuEto.Renderers {
    // Moves the host's mouse pointer. Platform launchers can replace Move where Eto's own way doesn't work.
    public static class HostPointer {
        // Takes a position in screen coordinates
        public static Action<PointF> Move { get; set; } = location => Mouse.Position = location;
    }
}
