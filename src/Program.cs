using System;
using System.Threading;
using System.Windows.Forms;

namespace BBMusicPlayer
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            bool createdNew;
            using (var mutex = new Mutex(true, "Local\\BBMusicPlayer_SingleInstance", out createdNew))
            {
                if (!createdNew)
                {
                    PipeControlServer.SendCommandToRunningInstance("show");
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (var form = new MainForm())
                {
                    Application.Run(form);
                }
            }
        }
    }
}
