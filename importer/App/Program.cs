using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FarewellImporter
{
    internal static class Program
    {
        [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length > 1 || (args.Length == 1 && args[0].StartsWith("-")))
            {
                AttachConsole(-1);
                return Cli.Run(args);
            }
            ApplicationConfiguration.Initialize();
            Application.Run(new MainForm(args.Length == 1 ? args[0] : null));
            return 0;
        }
    }
}
