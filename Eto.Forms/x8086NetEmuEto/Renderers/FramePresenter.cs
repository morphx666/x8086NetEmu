using System;
using System.Runtime.InteropServices;
using System.Threading;
using Eto.Drawing;
using Eto.Forms;

namespace x8086NetEmuEto.Renderers {
    // Hands frames over from the emulation thread to the UI thread. Only the UI thread may touch the bitmap: GTK
    // locks bitmaps while painting them, so locking one from the emulation thread at that moment throws.
    internal sealed class FramePresenter {
        private sealed record Frame(int[] Pixels, int Width, int Height);

        private volatile Frame latest;
        private int repaintPending;
        private int[] scanline = [];

        // The last frame shown, or null if there is none yet (UI thread only)
        public Bitmap Bitmap { get; private set; }

        // Called on the emulation thread with a complete frame (ARGB, row-major; the alpha is ignored)
        public void Present(Drawable renderControl, int[] pixels, int width, int height) {
            if(width <= 0 || height <= 0 || pixels.Length < width * height) return;
            latest = new Frame(pixels, width, height);

            // Coalesce repaint requests so frames are skipped (not queued) while the UI thread is busy
            if(Interlocked.Exchange(ref repaintPending, 1) == 1) return;
            Application.Instance.AsyncInvoke(() => {
                Volatile.Write(ref repaintPending, 0);
                if(renderControl.IsDisposed) return;
                UpdateBitmap(latest);
                renderControl.Invalidate();
            });
        }

        public int[] Capture(out int width, out int height) {
            Frame frame = latest;
            width = frame?.Width ?? 0;
            height = frame?.Height ?? 0;
            return frame == null ? [] : (int[])frame.Pixels.Clone();
        }

        private void UpdateBitmap(Frame frame) {
            int w = frame.Width;
            int h = frame.Height;

            if(Bitmap == null || Bitmap.Width != w || Bitmap.Height != h) {
                Bitmap?.Dispose();
                Bitmap = new Bitmap(w, h, PixelFormat.Format32bppRgb);
            }
            if(scanline.Length < w) scanline = new int[w];

            using BitmapData data = Bitmap.Lock();
            // The order of the color channels depends on the platform (GTK swaps red and blue)
            const int probe = unchecked((int)0xFF112233);
            bool translate = data.TranslateArgbToData(probe) != probe;

            for(int y = 0; y < h; y++) {
                IntPtr row = IntPtr.Add(data.Data, (data.Flipped ? h - 1 - y : y) * data.ScanWidth);
                if(translate) {
                    for(int x = 0, i = y * w; x < w; x++, i++) {
                        scanline[x] = data.TranslateArgbToData(frame.Pixels[i] | unchecked((int)0xFF000000));
                    }
                    Marshal.Copy(scanline, 0, row, w);
                } else {
                    Marshal.Copy(frame.Pixels, y * w, row, w);
                }
            }
        }
    }
}
