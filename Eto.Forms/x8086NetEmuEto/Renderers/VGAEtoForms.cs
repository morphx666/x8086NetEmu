using System;
using Eto.Drawing;
using Eto.Forms;
using x8086NetEmu;

namespace x8086NetEmuEto.Renderers {
    // Eto presenter for the register-level VGAAdapter: the adapter generates complete frames (see
    // VGAAdapter.GetFrame); this class only paints them, scaled to the surface.
    public class VGAEtoForms : VGAAdapter, IEtoVideoAdapter {
        private Drawable renderControl;
        private EtoVideoInputController inputController;
        private readonly FramePresenter presenter = new();

        public VGAEtoForms(X8086 cpu, Drawable renderControl) : base(cpu) {
            RenderControl = renderControl;
        }

        protected Drawable RenderControl {
            get => renderControl;
            set {
                DetachRenderControl();
                renderControl = value;

                InitAdapter();

                inputController = new EtoVideoInputController(renderControl, this);
                inputController.Attach();
                renderControl.Paint += Paint;
            }
        }

        private void DetachRenderControl() {
            if(renderControl != null) {
                inputController?.Detach();
                renderControl.Paint -= Paint;
            }
        }

        public override void CloseAdapter() {
            base.CloseAdapter();
            DetachRenderControl();
        }

        protected override void AutoSize() => ResizeRenderControl();

        protected override void ResizeRenderControl() {
            Size frmSize = new((int)(640 * Zoom), (int)(400 * Zoom));
            Application.Instance.AsyncInvoke(() => {
                if(FullScreen.IsActive) return;
                if(renderControl?.FindParent(typeof(Window)) is Window frm && frm.ClientSize != frmSize) frm.ClientSize = frmSize;
            });
        }

        // Called on the emulation thread after every generated frame
        protected override void Render() {
            int[] frame = GetFrame(out int w, out int h);
            if(renderControl != null) presenter.Present(renderControl, frame, w, h);
        }

        private void Paint(object sender, PaintEventArgs e) {
            Bitmap bmp = presenter.Bitmap;
            if(bmp == null) return;

            Graphics g = e.Graphics;
            g.AntiAlias = false;
            g.ImageInterpolation = ImageInterpolation.None;

            XPaintEventArgs ex = new(g, new XRectangle((int)e.ClipRectangle.X, (int)e.ClipRectangle.Y,
                                                       (int)e.ClipRectangle.Width, (int)e.ClipRectangle.Height));
            OnPreRender(sender, ex);
            g.DrawImage(bmp, new RectangleF(PointF.Empty, renderControl.Size));
            OnPostRender(sender, ex);
        }

        EtoVideoInputController IEtoVideoAdapter.InputController => inputController;

        int[] IEtoVideoAdapter.CaptureFrame(out int width, out int height) {
            int[] frame = GetFrame(out width, out height);
            return (int[])frame.Clone();
        }

        public override string Description => "VGA Eto.Forms Adapter";

        public override string Name => "VGA Eto.Forms";
    }
}
