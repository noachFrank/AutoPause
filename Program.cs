namespace AutoPause;

static class Program
{
    [STAThread]
    static void Main()
    {
        using var mutex = new Mutex(true, "AutoPause-single-instance", out bool first);
        if (!first) return; // already running

        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApp());
    }
}
