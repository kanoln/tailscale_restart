using System.Diagnostics;
using System.Security.Principal;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        try
        {
            if (args is ["--check"])
            {
                Deployment.Defaults().Validate();
                using var form = new Wizard(false);
                form.CreateControl();
                return 0;
            }
            if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
            {
                if (args is not ([] or ["--qr"] or ["--open"])) return 1;
                using var elevated = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, string.Join(" ", args))
                    { UseShellExecute = true, Verb = "runas" });
                return 0;
            }
            if (args is ["--remove"]) Deployment.Remove().GetAwaiter().GetResult();
            else if (args is ["--prepare" or "--resume"])
                Deployment.Service(args[0] == "--prepare" ? "Prepare" : "Resume").GetAwaiter().GetResult();
            else
            {
                using var mutex = new Mutex(true, @"Global\Reconnect.Setup.Wizard", out var first);
                if (!first) throw new InvalidOperationException("配置窗口已打开。");
                Application.Run(new Wizard(args is ["--qr"] or ["--open"], args is ["--open"]));
            }
            return 0;
        }
        catch (Exception ex)
        {
            if (args is not ["--check"])
                MessageBox.Show(ex.Message, "重连 · 配置未完成", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }
    }
}
