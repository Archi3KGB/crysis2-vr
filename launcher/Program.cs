using System.ComponentModel;
using System.Diagnostics;


return Launch(args);

static int Launch(string[] args)
{
    try
    {
        if (args.Length > 1)
            throw new ArgumentException("Choose VirtualDesktop, Link, or System.");

        string root = AppContext.BaseDirectory;
        string runtime = args.Length == 0 ? "virtualdesktop" : args[0].ToLowerInvariant();
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string? runtimePath = runtime switch
        {
            "virtualdesktop" => Path.Combine(programFiles, @"Virtual Desktop Streamer\OpenXR\virtualdesktop-openxr.json"),
            "link" => new[] { "Meta Horizon", "Oculus" }
                .Select(folder => Path.Combine(programFiles, folder, @"Support\oculus-runtime\oculus_openxr_64.json"))
                .FirstOrDefault(File.Exists) ?? throw new FileNotFoundException("Install Meta Quest Link to use the Link option."),
            "system" => null,
            _ => throw new ArgumentException("Choose VirtualDesktop, Link, or System.")
        };
        if (runtimePath != null && !File.Exists(runtimePath))
            throw new FileNotFoundException("The Virtual Desktop OpenXR runtime is missing. Check the Streamer installation.", runtimePath);

        string game = Path.Combine(root, "game");
        if (!File.Exists(Path.Combine(game, "Bin64", "Crysis2VR-Campaign.exe")))
            throw new FileNotFoundException("Install Crysis 2 VR using the Windows setup program first.");

        const string gateName = @"Local\Crysis2-VR-Preview-Bootstrap";
        using var gate = new Mutex(false, gateName);
        bool ownsGate;
        try { ownsGate = gate.WaitOne(0); }
        catch (AbandonedMutexException) { ownsGate = true; }
        if (!ownsGate)
            throw new InvalidOperationException("The Crysis 2 VR launcher is already running.");
        try
        {
            foreach (string name in new[] { "Crysis2", "Crysis2VR-Campaign", "Crysis2VR-MenuAudit", "OpenXRPreflight" })
            {
                var matches = Process.GetProcessesByName(name);
                foreach (var process in matches) process.Dispose();
                if (matches.Length != 0)
                    throw new InvalidOperationException("Close the other Crysis 2 or VR launcher window first.");
            }

            var start = new ProcessStartInfo(Path.Combine(root, "bridge", "OpenXRPreflight.exe"))
            {
                WorkingDirectory = root
            };
            foreach (string option in new[] { "--launch-campaign", "--campaign-directory", root,
                "--campaign-prepared-scene", "--campaign-system-runtime", "--campaign-runtime-sized",
                "--campaign-paced-render", "--campaign-longer-cover-test", "--campaign-tracked-sequences",
                "--campaign-scope-lens", "--campaign-scope-fade", "--campaign-local-optic-materials" })
                start.ArgumentList.Add(option);
            if (runtimePath != null) start.Environment["XR_RUNTIME_JSON"] = runtimePath;
            using var bridge = Process.Start(start) ?? throw new InvalidOperationException("Could not start the VR launcher.");
            bridge.WaitForExit();
            if (bridge.ExitCode != 0)
                throw new InvalidOperationException($"Crysis 2 VR ended with code {bridge.ExitCode}. See game\\Game.log and the latest folder in sessions.");
            return 0;
        }
        finally { gate.ReleaseMutex(); }
    }
    catch (Exception ex) when (ex is IOException or Win32Exception or ArgumentException or InvalidOperationException
        or UnauthorizedAccessException)
    {
        Console.Error.WriteLine(ex.Message);
        if (!Console.IsInputRedirected && !Console.IsOutputRedirected)
        {
            Console.Error.WriteLine("Press Enter to close.");
            Console.ReadLine();
        }
        return 1;
    }
}

