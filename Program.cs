using System;
using System.Reflection;
using System.Runtime.Versioning;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("AutoDL Watch")]
[assembly: AssemblyDescription("AutoDL GPU availability monitor")]
[assembly: AssemblyProduct("AutoDL Watch")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]
[assembly: AssemblyInformationalVersion("1.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8")]

namespace AutoDLWatch
{
    internal static class Program
    {
        internal static readonly int RestoreMessage = RegisterWindowMessage("AutoDLWatch.ShowMainWindow");

        [STAThread]
        private static void Main()
        {
            bool first;
            using (var instance = new Mutex(false, @"Local\AutoDLWatch", out first))
            {
                if (!first)
                {
                    if (RestoreMessage != 0)
                        PostMessage(new IntPtr(0xffff), RestoreMessage, IntPtr.Zero, IntPtr.Zero);
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (var api = new AutoDlClient())
                using (var window = new MainForm(api, new SettingsStore()))
                    Application.Run(window);
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegisterWindowMessage(string name);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    }
}
