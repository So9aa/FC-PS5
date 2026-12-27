using System;
using System.Threading;
using System.Windows.Forms;

namespace Arise_RTM
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (Array.Exists(args, arg => string.Equals(arg, "--core", StringComparison.OrdinalIgnoreCase)))
            {
                // Headless worker for the ImGui front end: protocol on stdout, nothing else may touch it.
                System.IO.TextWriter protocol = new System.IO.StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)) { AutoFlush = true };
                Console.SetOut(System.IO.TextWriter.Null);
                return new CoreServer(protocol).Run();
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            Application.ThreadException += (s, e) => LogFile.Write("Unhandled UI exception: " + e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => LogFile.Write("Unhandled exception: " + e.ExceptionObject);

            bool preview = Array.Exists(args, arg => string.Equals(arg, "--preview", StringComparison.OrdinalIgnoreCase));

            try
            {
                Application.Run(new MainForm(preview));
            }
            catch (Exception ex)
            {
                LogFile.Write("Fatal error: " + ex);
                MessageBox.Show("Arise - RTM stopped with an error:\n\n" + ex.Message +
                                "\n\nDetails were written to logs.txt next to the tool.",
                    "Arise - RTM", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            return 0;
        }
    }
}
