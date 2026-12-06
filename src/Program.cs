using System;

namespace deskmonitor
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            // The one-shot plugin poll runs before WPF and the application's elevation gate.
            if (args.Length > 0 && args[0] == PluginProbe.Argument)
                return PluginProbe.RunWorker(args);
            if (args.Length > 0 && args[0] == AppUpdateInstaller.Argument)
                return AppUpdateInstaller.Apply(args);
            if (args.Length == 2 && args[0] == AppUpdateInstaller.CleanupArgument)
                AppUpdateInstaller.CleanAfterRestart(args[1]);

            var app = new App();
            app.InitializeComponent();
            return app.Run();
        }
    }
}
