using System;
using Eto.Forms;
using x8086NetEmuEto.Renderers;

namespace x8086NetEmuEto.Wpf {
    class Program {
        [STAThread]
        public static void Main(string[] args) {
            Application app = new(Eto.Platforms.Wpf);
            DarkTheme.Install();

            Action<Form, bool> setFullScreen = FullScreen.Set;
            FullScreen.Set = (form, active) => {
                setFullScreen(form, active);
                // Eto's default style is WPF's 3D border, which is thicker than the one windows start with
                if(!active) ((System.Windows.Window)form.ControlObject).WindowStyle = System.Windows.WindowStyle.SingleBorderWindow;
            };

            app.Run(new MainForm());
        }
    }
}
