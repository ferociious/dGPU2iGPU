using dGPU2iGPU.App.Auth;
using dGPU2iGPU.App.Backends;
using dGPU2iGPU.Core;
using dGPU2iGPU.Core.Backends;

namespace dGPU2iGPU.App;

internal static class Program
{
    private enum CliMode
    {
        Host,
        ToIGpu,
        ToDGpu,
        Toggle,
        PrintConfig,
        Login,
        Register,
        Logout,
        Account,
        PairLg,
    }

    private sealed record CliOptions(CliMode Mode, string? ConfigPath, bool DryRun, string? Email = null, string? LgHost = null);

    private sealed record ParseResult(CliOptions? Options, bool ShowHelp, bool ShowVersion, string? Error);

    private const string Usage = """
        dGPU2iGPU - switch the desktop between the discrete and integrated GPU

        Usage:
          dGPU2iGPU                  Start the hotkey host (hidden; Ctrl+Alt+G toggles)
          dGPU2iGPU --to-igpu        Switch to the integrated GPU once, then exit
          dGPU2iGPU --to-dgpu        Switch to the discrete GPU once, then exit
          dGPU2iGPU --toggle         Toggle once, then exit
          dGPU2iGPU --dry-run --toggle   Print what would happen, without switching
          dGPU2iGPU --print-config   Print the effective config as JSON
          dGPU2iGPU --login [email]       Sign in (prompts for password)
          dGPU2iGPU --register [email]    Create an account and sign in
          dGPU2iGPU --logout              Sign out and clear the saved sign-in
          dGPU2iGPU --account             Show sign-in and plan status
          dGPU2iGPU --pair-lg [host]      Pair with an LG webOS TV over SSAP WebSocket
          dGPU2iGPU --config <path>  Use another config file (any mode)
          dGPU2iGPU --version        Print the version

        Config and logs live in %LOCALAPPDATA%\dGPU2iGPU by default.
        """;

    [STAThread]
    private static async Task<int> Main(string[] args)
    {
        try
        {
            var parse = ParseArgs(args);
            if (parse.ShowHelp)
            {
                Console.WriteLine(Usage);
                return 0;
            }

            if (parse.ShowVersion)
            {
                var version = typeof(Program).Assembly.GetName().Version;
                Console.WriteLine($"dGPU2iGPU {version?.ToString(3) ?? "0.1.0"}");
                return 0;
            }

            if (parse.Options is null)
            {
                Console.Error.WriteLine(parse.Error);
                Console.Error.WriteLine();
                Console.Error.WriteLine(Usage);
                return 2;
            }

            return parse.Options.Mode switch
            {
                CliMode.PrintConfig => RunPrintConfig(parse.Options.ConfigPath),
                CliMode.Host => RunHost(parse.Options.ConfigPath),
                CliMode.Login or CliMode.Register or CliMode.Logout or CliMode.Account =>
                    await RunAuthAsync(parse.Options).ConfigureAwait(false),
                CliMode.PairLg =>
                    await RunPairLgAsync(parse.Options).ConfigureAwait(false),
                _ => await RunOnceAsync(parse.Options).ConfigureAwait(false),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            try
            {
                new FileSwitchLog(ConfigStore.DefaultLogPath()).Error("Fatal error.", ex);
            }
            catch
            {
                // Nothing sensible left to do.
            }

            return 1;
        }
    }

    private static ParseResult ParseArgs(string[] args)
    {
        CliMode? mode = null;
        string? configPath = null;
        string? cliEmail = null;
        string? lgHost = null;
        var dryRun = false;

        bool TrySetMode(CliMode value)
        {
            if (mode is not null && mode.Value != value)
            {
                return false;
            }

            mode = value;
            return true;
        }

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--help":
                case "-h":
                    return new ParseResult(null, ShowHelp: true, false, null);
                case "--version":
                case "-v":
                    return new ParseResult(null, false, ShowVersion: true, null);
                case "--to-igpu":
                    if (!TrySetMode(CliMode.ToIGpu)) return Error(arg);
                    break;
                case "--to-dgpu":
                    if (!TrySetMode(CliMode.ToDGpu)) return Error(arg);
                    break;
                case "--toggle":
                    if (!TrySetMode(CliMode.Toggle)) return Error(arg);
                    break;
                case "--print-config":
                    if (!TrySetMode(CliMode.PrintConfig)) return Error(arg);
                    break;
                case "--login":
                    if (!TrySetMode(CliMode.Login)) return Error(arg);
                    if (i + 1 < args.Length && !args[i + 1].StartsWith('-')) cliEmail = args[++i];
                    break;
                case "--register":
                    if (!TrySetMode(CliMode.Register)) return Error(arg);
                    if (i + 1 < args.Length && !args[i + 1].StartsWith('-')) cliEmail = args[++i];
                    break;
                case "--logout":
                    if (!TrySetMode(CliMode.Logout)) return Error(arg);
                    break;
                case "--account":
                    if (!TrySetMode(CliMode.Account)) return Error(arg);
                    break;
                case "--pair-lg":
                    if (!TrySetMode(CliMode.PairLg)) return Error(arg);
                    if (i + 1 < args.Length && !args[i + 1].StartsWith('-')) lgHost = args[++i];
                    break;
                case "--dry-run":
                    dryRun = true;
                    break;
                case "--config":
                    if (i + 1 >= args.Length)
                    {
                        return new ParseResult(null, false, false, "Argument '--config' requires a path value.");
                    }

                    configPath = args[++i];
                    break;
                default:
                    return new ParseResult(null, false, false, $"Unknown argument '{arg}'.");
            }
        }

        if (dryRun && mode is not (CliMode.ToIGpu or CliMode.ToDGpu or CliMode.Toggle))
        {
            return new ParseResult(null, false, false,
                "Argument '--dry-run' only works with --to-igpu, --to-dgpu, or --toggle.");
        }

        return new ParseResult(
            new CliOptions(mode ?? CliMode.Host, configPath, dryRun, cliEmail, lgHost), false, false, null);

        static ParseResult Error(string arg) =>
            new(null, false, false, $"Argument '{arg}' conflicts with an earlier mode argument.");
    }

    private static int RunPrintConfig(string? configPathOption)
    {
        var (configPath, _) = ResolvePaths(configPathOption);
        var config = ConfigStore.Load(configPath);
        Console.WriteLine(ConfigStore.ToJson(config));
        return 0;
    }

    private static async Task<int> RunOnceAsync(CliOptions options)
    {
        var (configPath, logPath) = ResolvePaths(options.ConfigPath);
        var fileLog = new FileSwitchLog(logPath);
        ISwitchLog log = new CompositeSwitchLog(new ConsoleSwitchLog(), fileLog);
        var config = LoadOrCreate(configPath, log);
        var initialMode = config.ActiveMode;

        ITopologyBackend topology = options.DryRun
            ? new DryRunTopologyBackend(log)
            : new DisplaySwitchTopologyBackend();
        IMonitorInputBackend input = CreateMonitorInputBackend(config, configPath, log, options.DryRun);
        var engine = new SwitchEngine(config, topology, input, log);

        var result = options.Mode switch
        {
            CliMode.ToIGpu => await engine.SwitchToAsync(GpuMode.IGpu).ConfigureAwait(false),
            CliMode.ToDGpu => await engine.SwitchToAsync(GpuMode.DGpu).ConfigureAwait(false),
            _ => await engine.ToggleAsync().ConfigureAwait(false),
        };

        if (!options.DryRun && engine.CurrentMode != initialMode)
        {
            try
            {
                ConfigStore.Save(config, configPath);
            }
            catch (Exception ex)
            {
                log.Error($"Switched, but could not save config '{configPath}'.", ex);
                Console.WriteLine($"Warning: could not save config: {ex.Message}");
                return 1;
            }
        }

        var display = result.TargetMode.ToDisplayName();
        if (result.AlreadyActive)
        {
            Console.WriteLine($"Already using the {display}. Nothing to do.");
        }
        else if (result.Success)
        {
            Console.WriteLine(options.DryRun
                ? $"Dry run: would switch to the {display}."
                : $"Switched to the {display}.");
        }
        else
        {
            Console.WriteLine(options.DryRun
                ? $"Dry run: switching to the {display} would not fully succeed:"
                : result.PartialSuccess
                    ? $"Switched to the {display}, but the switch did not fully complete:"
                    : $"Switch to the {display} failed:");
            foreach (var error in result.Errors)
            {
                Console.WriteLine($"  - {error}");
            }
        }

        return result.Success ? 0 : 1;
    }

    private static async Task<int> RunAuthAsync(CliOptions options)
    {
        var (configPath, logPath) = ResolvePaths(options.ConfigPath);
        var fileLog = new FileSwitchLog(logPath);
        ISwitchLog log = new CompositeSwitchLog(new ConsoleSwitchLog(), fileLog);
        var config = LoadOrCreate(configPath, log);
        var storePath = Path.Combine(Path.GetDirectoryName(configPath)!, "auth.dat");
        var auth = new AuthService(new DpapiTokenStore(storePath, log), new PocketBaseAuthClient(), log);
        auth.Load();

        return options.Mode switch
        {
            CliMode.Logout => SignOut(auth),
            CliMode.Account => await RunAccountAsync(auth).ConfigureAwait(false),
            _ => await RunSignInAsync(options, config, auth, log).ConfigureAwait(false),
        };
    }

    private static int SignOut(AuthService auth)
    {
        auth.SignOut();
        Console.WriteLine("Signed out.");
        return 0;
    }

    private static async Task<int> RunAccountAsync(AuthService auth)
    {
        if (!auth.IsSignedIn)
        {
            Console.WriteLine("Not signed in. Free features work without an account. Use --login to sign in.");
            return 0;
        }

        await auth.RefreshAsync().ConfigureAwait(false);
        var current = auth.Current;
        if (current is null || !current.IsSignedIn)
        {
            Console.WriteLine("Saved sign-in was rejected by the server and cleared. Use --login to sign in again.");
            return 1;
        }

        Console.WriteLine($"Email: {current.Email}");
        Console.WriteLine($"Plan: {current.Plan}");
        if (current.ExpiresAt is { } expiry)
        {
            Console.WriteLine($"Subscription ends: {expiry:yyyy-MM-dd}");
        }
        else if (string.Equals(current.Plan, "paid", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("Subscription: lifetime (no expiry)");
        }

        Console.WriteLine($"Last checked: {current.CheckedAtUtc:yyyy-MM-dd HH:mm} UTC");
        Console.WriteLine($"Paid features available: {(auth.IsPaidValid ? "yes" : "no")}");
        return 0;
    }

    private static async Task<int> RunSignInAsync(
        CliOptions options, AppConfig config, AuthService auth, ISwitchLog log)
    {
        var register = options.Mode == CliMode.Register;
        if (string.IsNullOrWhiteSpace(config.AuthServerUrl))
        {
            Console.Error.WriteLine("Sign-in is disabled: authServerUrl is empty in config.");
            return 1;
        }

        if (!Console.IsInputRedirected)
        {
            return await RunSignInGuiAsync(options.Email, register, config.AuthServerUrl, auth, log)
                .ConfigureAwait(true);
        }

        var email = options.Email ?? PromptLine("Email: ");
        if (string.IsNullOrWhiteSpace(email))
        {
            Console.Error.WriteLine("Email is required.");
            return 2;
        }

        var password = ReadPasswordMasked("Password: ");
        if (register)
        {
            var confirm = ReadPasswordMasked("Confirm password: ");
            if (password != confirm)
            {
                Console.Error.WriteLine("Passwords do not match.");
                return 2;
            }
        }

        try
        {
            var result = register
                ? await auth.RegisterAsync(config.AuthServerUrl, email, password).ConfigureAwait(false)
                : await auth.SignInAsync(config.AuthServerUrl, email, password).ConfigureAwait(false);
            Console.WriteLine(register
                ? $"Account created. Signed in as {result.Email} (plan: {result.Plan})."
                : $"Signed in as {result.Email} (plan: {result.Plan}).");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"{(register ? "Registration" : "Sign-in")} failed: {ex.Message}");
            log.Error("CLI sign-in failed.", ex);
            return 1;
        }
    }

    private static async Task<int> RunSignInGuiAsync(
        string? initialEmail, bool defaultRegister, string serverUrl, AuthService auth, ISwitchLog log)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        using var form = new SignInForm(initialEmail, defaultRegister);
        while (true)
        {
            if (form.ShowDialog() != DialogResult.OK)
            {
                return 0;
            }

            if (string.IsNullOrWhiteSpace(form.Email) || string.IsNullOrEmpty(form.Password))
            {
                form.ShowError("Email and password are required.");
                continue;
            }

            try
            {
                var result = form.RegisterMode
                    ? await auth.RegisterAsync(serverUrl, form.Email, form.Password).ConfigureAwait(true)
                    : await auth.SignInAsync(serverUrl, form.Email, form.Password).ConfigureAwait(true);

                var msg = form.RegisterMode
                    ? $"Account created. Signed in as {result.Email} (plan: {result.Plan})."
                    : $"Signed in as {result.Email} (plan: {result.Plan}).";
                Console.WriteLine(msg);
                MessageBox.Show(msg, "dGPU2iGPU", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
            catch (Exception ex)
            {
                form.ShowError(ex.Message);
                log.Error("GUI sign-in failed.", ex);
            }
        }
    }

    private static string PromptLine(string prompt)
    {
        Console.Write(prompt);
        return Console.ReadLine()?.Trim() ?? "";
    }

    private static string ReadPasswordMasked(string prompt)
    {
        Console.Write(prompt);
        if (Console.IsInputRedirected)
        {
            return Console.ReadLine() ?? "";
        }

        var chars = new List<char>();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                break;
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (chars.Count > 0)
                {
                    chars.RemoveAt(chars.Count - 1);
                    Console.Write("\b \b");
                }

                continue;
            }

            if (!char.IsControl(key.KeyChar))
            {
                chars.Add(key.KeyChar);
                Console.Write('*');
            }
        }

        Console.WriteLine();
        return new string(chars.ToArray());
    }

    private static int RunHost(string? configPathOption)
    {
        using var mutex = new Mutex(initiallyOwned: true, @"Local\dGPU2iGPU", out var createdNew);
        if (!createdNew)
        {
            return 0;
        }

        var (configPath, logPath) = ResolvePaths(configPathOption);
        var log = new FileSwitchLog(logPath);
        var isFirstRun = !File.Exists(configPath);
        var config = LoadOrCreate(configPath, log);

        SwitchEngine BuildEngine(AppConfig cfg)
        {
            var eng = new SwitchEngine(
                cfg,
                new DisplaySwitchTopologyBackend(),
                CreateMonitorInputBackend(cfg, configPath, log, dryRun: false),
                log);
            eng.ModeChanged += mode =>
            {
                try
                {
                    ConfigStore.Save(cfg, configPath);
                    log.Info($"Active mode saved: {mode.ToDisplayName()}.");
                }
                catch (Exception ex)
                {
                    log.Error("Could not save config after switch.", ex);
                }
            };
            return eng;
        }

        var engine = BuildEngine(config);

        var authStorePath = Path.Combine(Path.GetDirectoryName(configPath)!, "auth.dat");
        var auth = new AuthService(new DpapiTokenStore(authStorePath, log), new PocketBaseAuthClient(), log);
        auth.Load();
        _ = auth.RefreshAsync();

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new HotkeyHostForm(engine, config, configPath, BuildEngine, log, auth, isFirstRun));
        return 0;
    }

    private static async Task<int> RunPairLgAsync(CliOptions options)
    {
        var (configPath, logPath) = ResolvePaths(options.ConfigPath);
        var fileLog = new FileSwitchLog(logPath);
        ISwitchLog log = new CompositeSwitchLog(new ConsoleSwitchLog(), fileLog);
        var config = LoadOrCreate(configPath, log);

        var lg = config.LgTv ?? new LgTvConfig();
        if (!string.IsNullOrWhiteSpace(options.LgHost))
        {
            lg.Host = options.LgHost.Trim();
        }

        if (string.IsNullOrWhiteSpace(lg.Host))
        {
            Console.Error.WriteLine("LG TV host is required. Run: dGPU2iGPU --pair-lg <tv-ip>");
            return 2;
        }

        config.InputBackend = "lg-ssap";
        config.LgTv = lg;

        // Modern LG webOS TVs (webOS 22/23/24+, e.g. C2/C3/C4) require WSS on port 3001;
        // older webOS TVs use WS on port 3000. Try 3001 (TLS) first, then fall back to 3000.
        string? key = null;
        if (!lg.UseTls && lg.Port == 3000)
        {
            lg.UseTls = true;
            lg.Port = 3001;
            try
            {
                Console.WriteLine($"Connecting to LG TV at {lg.BuildUri()} — accept the pairing prompt on your TV...");
                key = await new LgSsapMonitorInputBackend(lg).PairAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is System.Net.WebSockets.WebSocketException or IOException)
            {
                log.Warn($"WSS pairing on port 3001 failed ({ex.Message}); retrying WS on port 3000.");
                lg.UseTls = false;
                lg.Port = 3000;
                Console.WriteLine($"Connecting to LG TV at {lg.BuildUri()} — accept the pairing prompt on your TV...");
                key = await new LgSsapMonitorInputBackend(lg).PairAsync().ConfigureAwait(false);
            }
        }
        else
        {
            Console.WriteLine($"Connecting to LG TV at {lg.BuildUri()} — accept the pairing prompt on your TV...");
            key = await new LgSsapMonitorInputBackend(lg).PairAsync().ConfigureAwait(false);
        }

        ConfigStore.Save(config, configPath);

        Console.WriteLine(string.IsNullOrWhiteSpace(key)
            ? $"Paired with LG TV at {lg.Host} and saved config."
            : $"Paired with LG TV at {lg.Host}. Client key saved to '{configPath}'.");
        return 0;
    }

    private static IMonitorInputBackend CreateMonitorInputBackend(
        AppConfig config, string configPath, ISwitchLog log, bool dryRun)
    {
        var isLgSsap = string.Equals(config.InputBackend, "lg-ssap", StringComparison.OrdinalIgnoreCase);
        if (dryRun)
        {
            return new DryRunMonitorInputBackend(log, config);
        }

        if (isLgSsap)
        {
            var lg = config.LgTv ?? throw new InvalidOperationException(
                "inputBackend is 'lg-ssap' but lgTv is not configured. Run --pair-lg <tv-ip>.");
            return new LgSsapMonitorInputBackend(lg, onClientKeyIssued: issuedKey =>
            {
                lg.ClientKey = issuedKey;
                try
                {
                    ConfigStore.Save(config, configPath);
                    log.Info("Saved new LG TV client key to config.");
                }
                catch (Exception ex)
                {
                    log.Error("Could not save LG TV client key to config.", ex);
                }
            });
        }

        return new Dxva2MonitorInputBackend();
    }

    private static (string ConfigPath, string LogPath) ResolvePaths(string? configPathOption)
    {
        var configPath = configPathOption ?? ConfigStore.DefaultConfigPath();
        var dir = Path.GetDirectoryName(Path.GetFullPath(configPath))!;
        var logPath = Path.Combine(dir, "logs", $"dgpu2igpu-{DateTime.Now:yyyyMMdd}.log");
        return (configPath, logPath);
    }

    private static AppConfig LoadOrCreate(string configPath, ISwitchLog log)
    {
        if (File.Exists(configPath))
        {
            return ConfigStore.Load(configPath);
        }

        var config = new AppConfig();
        ConfigStore.Save(config, configPath);
        log.Info(
            $"Created default config at '{configPath}'. " +
            "Edit igpuInput and dgpuInput to match your monitor cabling.");
        return config;
    }

    private sealed class ConsoleSwitchLog : ISwitchLog
    {
        public void Info(string message) => Console.WriteLine($"[INFO] {message}");

        public void Warn(string message) => Console.WriteLine($"[WARN] {message}");

        public void Error(string message, Exception? exception = null) =>
            Console.WriteLine(exception is null
                ? $"[ERROR] {message}"
                : $"[ERROR] {message} ({exception.GetType().Name}: {exception.Message})");
    }

    private sealed class DryRunTopologyBackend(ISwitchLog log) : ITopologyBackend
    {
        public Task SwitchAsync(GpuMode mode, CancellationToken cancellationToken = default)
        {
            var argument = mode == GpuMode.IGpu ? "/internal" : "/external";
            log.Info($"[dry-run] Would run DisplaySwitch.exe {argument} (topology -> {mode.ToDisplayName()}).");
            return Task.CompletedTask;
        }
    }

    private sealed class DryRunMonitorInputBackend(ISwitchLog log, AppConfig config) : IMonitorInputBackend
    {
        public Task SetInputAsync(DdcInput input, CancellationToken cancellationToken = default)
        {
            if (string.Equals(config.InputBackend, "lg-ssap", StringComparison.OrdinalIgnoreCase) && config.LgTv is not null)
            {
                var inputId = new LgSsapMonitorInputBackend(config.LgTv).MapInputId(input);
                log.Info($"[dry-run] Would send LG SSAP switchInput '{inputId}' to {config.LgTv.BuildUri()}.");
            }
            else
            {
                log.Info($"[dry-run] Would send DDC/CI input select 0x{input.Value:X2} ({input}) to the monitor.");
            }
            return Task.CompletedTask;
        }
    }
}
