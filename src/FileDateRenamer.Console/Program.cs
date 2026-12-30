using FileDateRenamer.Core;

static async Task<int> MainAsync(string[] args)
{
// YHM : Debugger launch for development purposes. Remove or comment out in production.
#if DEBUG
    System.Diagnostics.Debugger.Launch();
#endif

string command = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal))?.ToLowerInvariant()
        ?? "scan";

    string configPath = GetOption(args, "--config")
        ?? Path.Combine(AppContext.BaseDirectory, "appsettings.json");

    try
    {
        var configService = new ConfigService();
        AppConfig config = await configService.LoadAsync(configPath);

        //YHM 17/11/2026 : si ProtectionDateAutoReset=True => ProtectionDate = Today
        if (config.ProtectionDateAutoReset)
        {
            config.ProtectionDate = DateTime.Today.ToString("yyyy-MM-dd");
            await configService.SaveAsync(configPath, config);
        }

        IReadOnlyList<string> validation = configService.Validate(config);
        if (validation.Count > 0)
        {
            foreach (string error in validation)
                Console.Error.WriteLine(error);
            return 2;
        }

        string logsFolder = Path.IsPathRooted(config.LogsFolder)
            ? config.LogsFolder
            : Path.Combine(
                Path.GetDirectoryName(Path.GetFullPath(configPath)) ?? AppContext.BaseDirectory,
                config.LogsFolder);

        var log = new LogService(logsFolder);
        var engine = new RenameEngine(new DateRenameEngine(), log);
        var email = new EmailNotificationService(log);

        switch (command)
        {
            case "scan":
                {
                    ProcessingResult result = await engine.ScanAsync(config);
                    Console.WriteLine(
                        $"Examinés={result.Examined}; Candidats={result.Candidates}; Protégés={result.SkippedByProtection}; Collisions={result.Collisions}; Erreurs={result.Errors}");

                    //YHM 21/09/2026 : log du résumé de l'opération 
                    log.Write("Résumé", $"Opération Scan : Examinés={result.Examined}; Candidats={result.Candidates}; Protégés={result.SkippedByProtection}; Collisions={result.Collisions}; Erreurs={result.Errors}");

                    if (config.EmailNotifications?.Enabled == true && config.EmailNotifications.AfterScan)
                        await email.SendSafeAsync(config, "Scan", result);
                    return result.Errors > 0 ? 4 : 0;
                }

            case "rename":
            {
                ProcessingResult result = await engine.RenameAsync(config);
                Console.WriteLine(
                    $"Examinés={result.Examined}; Candidats={result.Candidates}; Renommés={result.Renamed}; Protégés={result.SkippedByProtection}; Collisions={result.Collisions}; Erreurs={result.Errors}");

                    //YHM 21/09/2026 : log du résumé de l'opération
                    log.Write("Résumé", $"Opération Rename : Examinés={result.Examined}; Candidats={result.Candidates}; Renommés={result.Renamed}; Protégés={result.SkippedByProtection}; Collisions={result.Collisions}; Erreurs={result.Errors}");

                    if (config.EmailNotifications?.Enabled == true && config.EmailNotifications.AfterRename)
                    await email.SendSafeAsync(config, "Rename", result);
                return result.Errors > 0 ? 4 : 0;
            }

            case "watch":
                using (var cts = new CancellationTokenSource())
                {
                    Console.CancelKeyPress += (_, e) =>
                    {
                        e.Cancel = true;
                        cts.Cancel();
                    };

                    if (config.EmailNotifications?.Enabled == true && config.EmailNotifications.OnWatchStart)
                        _ = email.SendSafeAsync(config, "Watch — démarrage", null, $"Dossiers surveillés : {config.RootFolders.Count}\nWorkers : {config.WorkerCount}");
                    try
                    {
                        await engine.WatchAsync(config, cts.Token);
                    }
                    catch (Exception ex)
                    {
                        if (config.EmailNotifications?.Enabled == true && config.EmailNotifications.OnWatchError)
                            await email.SendSafeAsync(config, "Watch — erreur", null, ex.Message);
                        Console.Error.WriteLine(ex);
                        return 3;
                    }
                    if (config.EmailNotifications?.Enabled == true && config.EmailNotifications.OnWatchStop)
                        await email.SendSafeAsync(config, "Watch — arrêt", null, "La surveillance a été arrêtée normalement.");
                    return 0;
                }

            default:
                Console.Error.WriteLine("Commande inconnue. Utilisez: scan, rename ou watch.");
                return 1;
        }


    }
    catch (OperationCanceledException)
    {
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        return 3;
    }
}

static string? GetOption(string[] args, string name)
{
    for (int i = 0; i < args.Length - 1; i++)
        if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
            return args[i + 1];

    return null;
}

return await MainAsync(args);
