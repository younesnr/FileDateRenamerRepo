using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Net;
using System.Net.Mail;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading.Channels;

namespace FileDateRenamer.Core;

public sealed class ConfigService
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public async Task<AppConfig> LoadAsync(string path)
    {
        if (!File.Exists(path))
            return new AppConfig();

        await using FileStream stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<AppConfig>(stream, Options)
               ?? new AppConfig();
    }

    public async Task SaveAsync(string path, AppConfig config)
    {
        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        await using FileStream stream = File.Create(fullPath);
        await JsonSerializer.SerializeAsync(stream, config, Options);
    }

    public IReadOnlyList<string> Validate(AppConfig config)
    {
        var errors = new List<string>();

        if (config.RootFolders.Count == 0)
            errors.Add("Au moins un dossier source doit être configuré.");

        if (config.WorkerCount is < 1 or > 32)
            errors.Add("Nombre de workers : 1 à 32.");

        if (config.FileReadyAttempts is < 1 or > 100)
            errors.Add("Tentatives fichier stable : 1 à 100.");

        if (config.FileReadyDelayMs is < 100 or > 60000)
            errors.Add("Délai fichier stable : 100 à 60000 ms.");

        if (config.RecoveryScanMinutes is < 1 or > 1440)
            errors.Add("Scan de rattrapage : 1 à 1440 minutes.");

        string mode = config.DateConversionMode.Trim();
        if (!new[] { "HyphenToCompact", "CompactToHyphen", "Auto" }
            .Contains(mode, StringComparer.OrdinalIgnoreCase))
            errors.Add("DateConversionMode doit être HyphenToCompact, CompactToHyphen ou Auto.");

        string target = config.AutoTargetFormat.Trim();
        if (!new[] { "YYYYMMDD", "YYYY-MM-DD" }
            .Contains(target, StringComparer.OrdinalIgnoreCase))
            errors.Add("AutoTargetFormat doit être YYYYMMDD ou YYYY-MM-DD.");

        if (!string.IsNullOrWhiteSpace(config.ProtectionDate) &&
            !DateTime.TryParseExact(
                config.ProtectionDate,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out _))
            errors.Add("ProtectionDate doit être au format yyyy-MM-dd.");

        EmailNotificationConfig email = config.EmailNotifications ?? new();
        if (email.SmtpPort is < 1 or > 65535)
            errors.Add("Port SMTP : 1 à 65535.");
        if (email.MaxPathsInEmail is < 1 or > 5000)
            errors.Add("Nombre maximum de chemins dans l'e-mail : 1 à 5000.");
        if (email.Enabled)
        {
            if (string.IsNullOrWhiteSpace(email.SmtpServer)) errors.Add("Serveur SMTP obligatoire si les notifications sont activées.");
            if (string.IsNullOrWhiteSpace(email.FromAddress) || !email.FromAddress.Contains('@')) errors.Add("Adresse expéditeur SMTP invalide.");
            if (email.Recipients.Count == 0) errors.Add("Au moins un destinataire SMTP est requis si les notifications sont activées.");
        }

        foreach (string folder in config.RootFolders.Where(x => !string.IsNullOrWhiteSpace(x)))
            if (!Directory.Exists(folder))
                errors.Add($"Dossier source inaccessible : {folder}");

        return errors;
    }
}

public sealed class LogService
{
    private static readonly Regex LineRegex = new(
        @"^\[(?<date>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2})\]\s*\[(?<level>[^\]]+)\](?:\s*\[PATH=(?<path>[^\]]*)\])?\s*(?<message>.*)$",
        RegexOptions.Compiled);

    private readonly string _folder;
    private readonly object _sync = new();

    public LogService(string folder)
    {
        _folder = folder;
        Directory.CreateDirectory(_folder);
    }

    public void Write(string level, string message, string? sourcePath = null)
    {
        string pathToken = string.IsNullOrWhiteSpace(sourcePath)
            ? string.Empty
            : $" [PATH={SanitizePathToken(sourcePath)}]";

        string line =
            $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{level.ToUpperInvariant()}]{pathToken} {message}{Environment.NewLine}";

        lock (_sync)
        {
            Directory.CreateDirectory(_folder);
            File.AppendAllText(
                Path.Combine(_folder, $"FileDateRenamer_{DateTime.Now:yyyyMMdd}.log"),
                line,
                Encoding.UTF8);
        }
    }

    private static string SanitizePathToken(string path) =>
        path.Replace("]", ")", StringComparison.Ordinal);

    public IReadOnlyList<LogEntry> ReadFile(string logFile)
    {
        var result = new List<LogEntry>();
        if (string.IsNullOrWhiteSpace(logFile) || !File.Exists(logFile)) return result;
        try
        {
            foreach (string line in File.ReadLines(logFile))
            {
                Match match = LineRegex.Match(line);
                if (!match.Success) continue;
                if (!DateTime.TryParseExact(match.Groups["date"].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime timestamp)) continue;
                string path = match.Groups["path"].Success ? match.Groups["path"].Value.Trim() : string.Empty;
                string folder = string.Empty;
                if (!string.IsNullOrWhiteSpace(path)) { try { folder = Path.GetDirectoryName(path) ?? string.Empty; } catch { } }
                result.Add(new LogEntry(timestamp, match.Groups["level"].Value.Trim().ToUpperInvariant(), match.Groups["message"].Value, logFile, folder));
            }
        } catch { }
        return result.OrderByDescending(x => x.Timestamp).ToList();
    }

    public IReadOnlyList<string> ListLogFiles()
    {
        try { return Directory.Exists(_folder) ? Directory.EnumerateFiles(_folder, "*.log", SearchOption.TopDirectoryOnly).OrderByDescending(File.GetLastWriteTimeUtc).ToList() : Array.Empty<string>(); }
        catch { return Array.Empty<string>(); }
    }

    public IReadOnlyList<LogEntry> ReadFolder()
    {
        var result = new List<LogEntry>();
        foreach (string logFile in ListLogFiles()) result.AddRange(ReadFile(logFile));
        return result.OrderByDescending(x => x.Timestamp).ToList();
    }
}

public sealed class DateRenameEngine
{
    private static readonly Regex HyphenDate = new(
        @"(?<!\d)(?<y>\d{4})-(?<m>\d{2})-(?<d>\d{2})(?!\d)",
        RegexOptions.Compiled);

    private static readonly Regex CompactDate = new(
        @"(?<!\d)(?<y>\d{4})(?<m>\d{2})(?<d>\d{2})(?!\d)",
        RegexOptions.Compiled);

    public RenameCandidate? GetCandidate(string sourcePath, AppConfig config)
    {
        string fileName = Path.GetFileName(sourcePath);
        if (string.IsNullOrEmpty(fileName))
            return null;

        string mode = config.DateConversionMode.Trim();

        if (mode.Equals("HyphenToCompact", StringComparison.OrdinalIgnoreCase))
            return ConvertFirst(fileName, sourcePath, HyphenDate, useHyphenTarget: false, "YYYY-MM-DD → YYYYMMDD");

        if (mode.Equals("CompactToHyphen", StringComparison.OrdinalIgnoreCase))
            return ConvertFirst(fileName, sourcePath, CompactDate, useHyphenTarget: true, "YYYYMMDD → YYYY-MM-DD");

        if (mode.Equals("Auto", StringComparison.OrdinalIgnoreCase))
        {
            string target = config.AutoTargetFormat.Trim();

            if (target.Equals("YYYYMMDD", StringComparison.OrdinalIgnoreCase))
                return ConvertFirst(fileName, sourcePath, HyphenDate, useHyphenTarget: false, "Auto: YYYY-MM-DD → YYYYMMDD");

            if (target.Equals("YYYY-MM-DD", StringComparison.OrdinalIgnoreCase))
                return ConvertFirst(fileName, sourcePath, CompactDate, useHyphenTarget: true, "Auto: YYYYMMDD → YYYY-MM-DD");
        }

        return null;
    }

    public static DateTime? GetProtectionDate(AppConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.ProtectionDate))
            return null;

        return DateTime.TryParseExact(
            config.ProtectionDate,
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out DateTime value)
            ? value.Date
            : null;
    }

    private static RenameCandidate? ConvertFirst(
        string fileName,
        string sourcePath,
        Regex regex,
        bool useHyphenTarget,
        string reason)
    {
        Match match = regex.Match(fileName);
        if (!match.Success)
            return null;

        if (!int.TryParse(match.Groups["y"].Value, out int year) ||
            !int.TryParse(match.Groups["m"].Value, out int month) ||
            !int.TryParse(match.Groups["d"].Value, out int day))
            return null;

        DateTime embeddedDate;
        try
        {
            embeddedDate = new DateTime(year, month, day);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }

        string replacement = useHyphenTarget
            ? embeddedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : embeddedDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

        string newName = fileName.Remove(match.Index, match.Length).Insert(match.Index, replacement);
        if (newName.Equals(fileName, StringComparison.Ordinal))
            return null;

        return new RenameCandidate(
            sourcePath,
            Path.Combine(Path.GetDirectoryName(sourcePath) ?? string.Empty, newName),
            embeddedDate,
            reason);
    }
}

public sealed class RenameEngine
{
    private readonly DateRenameEngine _dateEngine;
    private readonly LogService _log;

    public RenameEngine(DateRenameEngine dateEngine, LogService log)
    {
        _dateEngine = dateEngine;
        _log = log;
    }

    public IEnumerable<string> EnumerateFiles(AppConfig config)
    {
        foreach (string root in config.RootFolders.Where(x => !string.IsNullOrWhiteSpace(x)))
        {
            if (!Directory.Exists(root))
            {
                _log.Write("ERROR", $"Dossier source inaccessible: {root}");
                continue;
            }

            SearchOption option = config.IncludeSubfolders
                ? SearchOption.AllDirectories
                : SearchOption.TopDirectoryOnly;

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(root, "*", option);
            }
            catch (Exception ex)
            {
                _log.Write("ERROR", $"Impossible de parcourir {root}: {ex.Message}", root);
                continue;
            }

            foreach (string file in files)
                if (!IsExcluded(file, config))
                    yield return file;
        }
    }

    public Task<ProcessingResult> ScanAsync(
        AppConfig config,
        CancellationToken cancellationToken = default) =>
        ProcessBatchAsync(EnumerateFiles(config), config, ProcessingAction.Scan, cancellationToken);

    public Task<ProcessingResult> RenameAsync(
        AppConfig config,
        CancellationToken cancellationToken = default) =>
        ProcessBatchAsync(EnumerateFiles(config), config, ProcessingAction.Rename, cancellationToken);

    private async Task<ProcessingResult> ProcessBatchAsync(
        IEnumerable<string> files,
        AppConfig config,
        ProcessingAction action,
        CancellationToken cancellationToken)
    {
        int examined = 0;
        int candidates = 0;
        int renamed = 0;
        int skippedByProtection = 0;
        int collisions = 0;
        int errors = 0;
        var processedPaths = new ConcurrentBag<string>();
        //YHM 28/09/2026 : suite au commentaire plus bas
        ProcessingResult processingResult = new ProcessingResult(
            examined,
            candidates,
            renamed,
            skippedByProtection,
            collisions,
            errors);

        int workerCount = Math.Max(1, config.WorkerCount);
        var queue = Channel.CreateBounded<string>(new BoundedChannelOptions(Math.Max(256, workerCount * 64))
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleWriter = true,
            SingleReader = false
        });

        var queuedOrRunning = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

        Task producer = Task.Run(async () =>
        {
            try
            {
                foreach (string file in files)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (!queuedOrRunning.TryAdd(file, 0))
                        continue;

                    await queue.Writer.WriteAsync(file, cancellationToken);
                }
            }
            finally
            {
                queue.Writer.TryComplete();
            }
        }, cancellationToken);

        Task[] workers = Enumerable.Range(0, workerCount)
            .Select(_ => Task.Run(async () =>
            {
                await foreach (string file in queue.Reader.ReadAllAsync(cancellationToken))
                {
                    try
                    {
                        Interlocked.Increment(ref examined);

                        ItemOutcome outcome = await ProcessOneAsync(file, config, action, cancellationToken);

                        if (outcome.IsCandidate)
                        {
                            Interlocked.Increment(ref candidates);
                            processedPaths.Add(file);
                        }
                        if (outcome.Renamed)
                        {
                            Interlocked.Increment(ref renamed);
                            //YHM 28/09/2026
                            processingResult.RenamedFilePaths.Add(file);
                        }
                        if (outcome.SkippedByProtection)
                        {
                            Interlocked.Increment(ref skippedByProtection);
                            //YHM 28/09/2026
                            processingResult.SkippedByProtectionFilePaths.Add(file);
                        }
                        if (outcome.Collision)
                        {
                            Interlocked.Increment(ref collisions);
                            //YHM 28/09/2026
                            processingResult.CollisionsFilePaths.Add(file);
                        }
                        if (outcome.Error)
                        {
                            Interlocked.Increment(ref errors);
                            //YHM 28/09/2026
                            processingResult.ErrorsFilePaths.Add(file);
                        }
                    }
                    finally
                    {
                        //YHM : erreur de compilation sur la ligne suivante, je l'ai remplacée par la ligne suivante
                        //queuedOrRunning.TryRemove(file, out _);
                        byte removed;
                        queuedOrRunning.TryRemove(file, out removed);
                    }
                }
            }, cancellationToken))
            .ToArray();

        await producer;
        await Task.WhenAll(workers);

        //YHM 28/09/2026 :  commenté afin d'alimenter les nouvelles listes dans l'objet de retour pour étailler le mail de reporting par les listes de renamed, collisions...etc
        //return new ProcessingResult(
        //    examined,
        //    candidates,
        //    renamed,
        //    skippedByProtection,
        //    collisions,
        //    errors)
        //{
        //    FilePaths = processedPaths.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList()
        //};

        //YHM 28/09/2026
        return new ProcessingResult(
            examined,
            candidates,
            renamed,
            skippedByProtection,
            collisions,
            errors)
        {
            FilePaths = processedPaths.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
            CollisionsFilePaths = processingResult.CollisionsFilePaths,
            ErrorsFilePaths = processingResult.ErrorsFilePaths,
            RenamedFilePaths=processingResult.RenamedFilePaths,
            SkippedByProtectionFilePaths=processingResult.SkippedByProtectionFilePaths
        };
    }

    public async Task WatchAsync(AppConfig config, CancellationToken cancellationToken)
    {
        int workerCount = Math.Max(1, config.WorkerCount);

        var queue = Channel.CreateBounded<string>(new BoundedChannelOptions(Math.Max(512, workerCount * 128))
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleWriter = false,
            SingleReader = false
        });

        var queuedOrRunning = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

        bool Enqueue(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || IsExcluded(path, config))
                return false;

            if (!queuedOrRunning.TryAdd(path, 0))
                return false;

            if (queue.Writer.TryWrite(path))
                return true;

            queuedOrRunning.TryRemove(path, out _);
            return false;
        }

        using var watchers = new WatcherGroup(config, path => Enqueue(path));

        Task[] workers = Enumerable.Range(0, workerCount)
            .Select(_ => Task.Run(async () =>
            {
                await foreach (string file in queue.Reader.ReadAllAsync(cancellationToken))
                {
                    try
                    {
                        if (File.Exists(file))
                            await ProcessOneAsync(file, config, ProcessingAction.Rename, cancellationToken);
                    }
                    finally
                    {
                        //YHM : erreur de compilation sur la ligne suivante, je l'ai remplacée par la ligne suivante
                        //queuedOrRunning.TryRemove(file, out _);
                        byte removed;
                        queuedOrRunning.TryRemove(file, out removed);
                    }
                }
            }, cancellationToken))
            .ToArray();

        _log.Write("INFO", $"Surveillance démarrée. Workers={workerCount}");

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(1, config.RecoveryScanMinutes)));

        Task recovery = Task.Run(async () =>
        {
            try
            {
                while (await timer.WaitForNextTickAsync(cancellationToken))
                {
                    foreach (string file in EnumerateFiles(config))
                        Enqueue(file);

                    _log.Write("SCAN", "Scan de rattrapage terminé.");
                }
            }
            catch (OperationCanceledException)
            {
                // Normal shutdown.
            }
        }, cancellationToken);

        try
        {
            await recovery;
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        finally
        {
            queue.Writer.TryComplete();
            try { await Task.WhenAll(workers); } catch (OperationCanceledException) { }
            _log.Write("INFO", "Surveillance arrêtée.");
        }
    }

    private async Task<ItemOutcome> ProcessOneAsync(
        string file,
        AppConfig config,
        ProcessingAction action,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(file) || IsExcluded(file, config))
            return ItemOutcome.None;

        RenameCandidate? candidate = _dateEngine.GetCandidate(file, config);
        if (candidate is null)
            return ItemOutcome.None;

        DateTime? protectionDate = DateRenameEngine.GetProtectionDate(config);
        if (protectionDate.HasValue && candidate.EmbeddedDate.Date < protectionDate.Value)
        {
            //YHM 21/09/2026 : optimisation des logs
            if (config.LogScanAndDateProtectedInfoMsgs)
            {
                _log.Write(
                    "INFO",
                    $"Protégé (date {candidate.EmbeddedDate:yyyy-MM-dd} < seuil {protectionDate:yyyy-MM-dd}) : {Path.GetFileName(file)}",
                    file);
            }
            return ItemOutcome.Protected;
        }

        if (File.Exists(candidate.TargetPath))
        {
            _log.Write(
                "ERROR",
                $"Collision : {Path.GetFileName(file)} -> {Path.GetFileName(candidate.TargetPath)}",
                file);
            return ItemOutcome.CollisionFound;
        }
       
        if (action == ProcessingAction.Scan) 
        {
            //YHM 21/09/2026 : optimisation des logs
            if (config.LogScanAndDateProtectedInfoMsgs)
            {
                _log.Write(
                    "SCAN",
                    $"{Path.GetFileName(file)} -> {Path.GetFileName(candidate.TargetPath)}",
                    file);
            }
            return ItemOutcome.Candidate;
        }

        if (!await WaitForStableFileAsync(file, config, cancellationToken))
        {
            _log.Write("ERROR", $"Fichier non stable/non accessible : {Path.GetFileName(file)}", file);
            return ItemOutcome.ErrorFound;
        }

        try
        {
            File.Move(file, candidate.TargetPath);
            _log.Write(
                "OK",
                $"{Path.GetFileName(file)} -> {Path.GetFileName(candidate.TargetPath)}",
                candidate.TargetPath);
            return ItemOutcome.RenamedOk;
        }
        catch (Exception ex)
        {
            _log.Write(
                "ERROR",
                $"Renommage impossible {Path.GetFileName(file)} : {ex.Message}",
                file);
            return ItemOutcome.ErrorFound;
        }
    }

    private static async Task<bool> WaitForStableFileAsync(
        string file,
        AppConfig config,
        CancellationToken cancellationToken)
    {
        // Fast path: existing/static files are often immediately available.
        if (TryOpenExclusive(file))
            return true;

        long? previousLength = null;

        for (int attempt = 0; attempt < config.FileReadyAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                long currentLength = new FileInfo(file).Length;

                if (previousLength.HasValue &&
                    previousLength.Value == currentLength &&
                    TryOpenExclusive(file))
                    return true;

                previousLength = currentLength;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            await Task.Delay(config.FileReadyDelayMs, cancellationToken);
        }

        return false;
    }

    private static bool TryOpenExclusive(string file)
    {
        try
        {
            using FileStream stream = new(
                file,
                FileMode.Open,
                FileAccess.Read,
                FileShare.None);

            return stream.Length >= 0;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsExcluded(string file, AppConfig config)
    {
        string fullFile;
        try { fullFile = Path.GetFullPath(file); }
        catch { return true; }

        foreach (string excluded in config.ExcludedFolders.Where(x => !string.IsNullOrWhiteSpace(x)))
        {
            string value = excluded.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.IsNullOrWhiteSpace(value))
                continue;

            if (Path.IsPathRooted(value))
            {
                try
                {
                    string fullExcluded = Path.GetFullPath(value)
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

                    if (fullFile.StartsWith(fullExcluded + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                        fullFile.Equals(fullExcluded, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch { }
            }
            else
            {
                string[] parts = fullFile.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (parts.Any(p => p.Equals(value, StringComparison.OrdinalIgnoreCase)))
                    return true;
            }
        }

        return false;
    }

    private readonly record struct ItemOutcome(
        bool IsCandidate,
        bool Renamed,
        bool SkippedByProtection,
        bool Collision,
        bool Error)
    {
        public static ItemOutcome None => new(false, false, false, false, false);
        public static ItemOutcome Candidate => new(true, false, false, false, false);
        public static ItemOutcome RenamedOk => new(true, true, false, false, false);
        public static ItemOutcome Protected => new(true, false, true, false, false);
        public static ItemOutcome CollisionFound => new(true, false, false, true, false);
        public static ItemOutcome ErrorFound => new(true, false, false, false, true);
    }
}

public sealed class WatcherGroup : IDisposable
{
    private readonly List<FileSystemWatcher> _watchers = new();

    public WatcherGroup(AppConfig config, Action<string> onFile)
    {
        foreach (string root in config.RootFolders.Where(Directory.Exists))
            AddWatcher(root, config.IncludeSubfolders, onFile);
    }

    private void AddWatcher(string root, bool recursive, Action<string> onFile)
    {
        var watcher = new FileSystemWatcher(root)
        {
            IncludeSubdirectories = recursive,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            Filter = "*.*",
            EnableRaisingEvents = true
        };

        watcher.Created += (_, e) => onFile(e.FullPath);
        watcher.Changed += (_, e) => onFile(e.FullPath);
        watcher.Renamed += (_, e) => onFile(e.FullPath);

        _watchers.Add(watcher);
    }

    public void Dispose()
    {
        foreach (FileSystemWatcher watcher in _watchers)
            watcher.Dispose();

        _watchers.Clear();
    }
}


public sealed class EmailNotificationService
{
    private readonly LogService _log;
    public EmailNotificationService(LogService log) => _log = log;

    public async Task<bool> SendSafeAsync(AppConfig config, string operation, ProcessingResult? result = null, string? extraMessage = null)
    {
        try
        {
            if (config.EmailNotifications is null || !config.EmailNotifications.Enabled) return true;

            // YHM 13/11/2026 : ajout de la condition d'envoie de mail (que si rennommage ou erreur ou collision)
            // pour éviter de spammer les boites des destinataires en cas d'executions multiples
            if (result is not null && result.Errors == 0 && result.Collisions == 0 && result.Renamed==0) return true;

            EmailNotificationConfig e = config.EmailNotifications;
            using var message = new MailMessage();
            message.From = new MailAddress(e.FromAddress);
            foreach (string recipient in e.Recipients.Where(x => !string.IsNullOrWhiteSpace(x))) message.To.Add(recipient.Trim());
            
            //YHM 13/11/2026 : Collision assimilé à erreur pour alerter dès l'objet du mail
            string status = result is null ? "Information" : ((result.Errors > 0 || result.Collisions > 0)  ? "avec erreurs" : "terminé");
            message.Subject = $"{e.SubjectPrefix} {operation} — {status}";
            var body = new StringBuilder();
            body.AppendLine("Reporting File Date Renamer: ");
            body.AppendLine($"Opération : {operation} - Format : {config.DateConversionMode} ");
            body.AppendLine($"Date opération: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            if (!string.IsNullOrWhiteSpace(extraMessage)) { body.AppendLine(); body.AppendLine(extraMessage); }
            if (result is not null)
            {
                body.AppendLine(); body.AppendLine("Résultats :");
                body.AppendLine($"- Fichiers examinés : {result.Examined}");
                body.AppendLine($"- Candidats : {result.Candidates}");
                body.AppendLine($"- Renommés : {result.Renamed}");
                body.AppendLine($"- Protégés : {result.SkippedByProtection}" + ((config.ProtectionDate == null)? "" : " (Les fichiers dont la date est < " + config.ProtectionDate.ToString() + " sont ignorés)"));

                body.AppendLine($"- Collisions : {result.Collisions}");
                body.AppendLine($"- Erreurs : {result.Errors}");

                //YHM 28/09/2026 : commenté pour manque d'utilité 
                //if (result.FilePaths.Count > 0)
                //{
                //    int max = Math.Min(Math.Max(1, e.MaxPathsInEmail), result.FilePaths.Count);
                //    body.AppendLine(); body.AppendLine($"Liste de fichiers à renommer ({max}/{result.FilePaths.Count}) :");
                //    foreach (string path in result.FilePaths.Take(max)) body.AppendLine($"- {path}");
                //    if (result.FilePaths.Count > max) body.AppendLine($"... + {result.FilePaths.Count - max} fichier(s) supplémentaire(s) dans les logs.");
                //}

                //YHM 28/09/2026 : Ajouté pour un reporting plus complet
                if (result.RenamedFilePaths.Count > 0)
                {
                    int max = Math.Min(Math.Max(1, e.MaxPathsInEmail), result.RenamedFilePaths.Count);
                    body.AppendLine(); body.AppendLine($"Liste de fichiers renommés ({max}/{result.RenamedFilePaths.Count}) :");
                    foreach (string path in result.RenamedFilePaths.Take(max)) body.AppendLine($"- {path}");
                    if (result.RenamedFilePaths.Count > max) body.AppendLine($"... + {result.RenamedFilePaths.Count - max} fichier(s) supplémentaire(s) dans les logs.");
                }

                //YHM 28/09/2026 : Ajouté pour un reporting plus complet
                if (result.CollisionsFilePaths.Count > 0)
                {
                    int max = Math.Min(Math.Max(1, e.MaxPathsInEmail), result.CollisionsFilePaths.Count);
                    body.AppendLine(); body.AppendLine($"Liste de fichiers en collision de noms ({max}/{result.CollisionsFilePaths.Count}) :");
                    foreach (string path in result.CollisionsFilePaths.Take(max)) body.AppendLine($"- {path}");
                    if (result.CollisionsFilePaths.Count > max) body.AppendLine($"... + {result.CollisionsFilePaths.Count - max} fichier(s) supplémentaire(s) dans les logs.");
                }

                //YHM 28/09/2026 : Ajouté pour un reporting plus complet
                if (result.ErrorsFilePaths.Count > 0)
                {
                    int max = Math.Min(Math.Max(1, e.MaxPathsInEmail), result.ErrorsFilePaths.Count);
                    body.AppendLine(); body.AppendLine($"Liste de fichiers générants des erreurs ({max}/{result.ErrorsFilePaths.Count}) :");
                    foreach (string path in result.ErrorsFilePaths.Take(max)) body.AppendLine($"- {path}");
                    if (result.ErrorsFilePaths.Count > max) body.AppendLine($"... + {result.ErrorsFilePaths.Count - max} fichier(s) supplémentaire(s) dans les logs.");
                }

                //YHM 28/09/2026 : Ajouté pour un reporting plus complet
                if (result.SkippedByProtectionFilePaths.Count > 0)
                {
                    int max = Math.Min(Math.Max(1, e.MaxPathsInEmail), result.SkippedByProtectionFilePaths.Count);
                    body.AppendLine(); body.AppendLine($"Liste de fichiers ignorés grâce à la condition de date ({max}/{result.SkippedByProtectionFilePaths.Count}) :");
                    foreach (string path in result.SkippedByProtectionFilePaths.Take(max)) body.AppendLine($"- {path}");
                    if (result.SkippedByProtectionFilePaths.Count > max) body.AppendLine($"... + {result.SkippedByProtectionFilePaths.Count - max} fichier(s) supplémentaire(s) dans les logs.");
                }

            }
            message.Body = body.ToString();
            using var client = new SmtpClient(e.SmtpServer, e.SmtpPort) { EnableSsl = e.EnableSsl, DeliveryMethod = SmtpDeliveryMethod.Network, UseDefaultCredentials = !e.UseAuthentication };
            if (e.UseAuthentication) client.Credentials = new NetworkCredential(e.SmtpUsername, DpapiProtector.Unprotect(e.SmtpPasswordProtected));
            await client.SendMailAsync(message);
            _log.Write("INFO", $"Notification e-mail envoyée : {operation}");
            return true;
        }
        catch (Exception ex)
        {
            _log.Write("ERROR", $"Notification e-mail échouée ({operation}) : {ex.Message}");
            return false;
        }
    }

    public static bool TrySendTest(AppConfig config, LogService log, out string error)
    {
        error = string.Empty;
        try
        {
            var service = new EmailNotificationService(log);
            bool ok = service.SendSafeAsync(config, "Test SMTP", null, "Ceci est un e-mail de test de la configuration SMTP.").GetAwaiter().GetResult();
            if (!ok) error = "L'envoi du mail de test a échoué. Consultez les logs pour le détail.";
            return ok;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }
}

public static class DpapiProtector
{
    public static string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext)) return string.Empty;
        byte[] bytes = Encoding.UTF8.GetBytes(plaintext);
        byte[] protectedBytes = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(protectedBytes);
    }
    public static string Unprotect(string protectedText)
    {
        if (string.IsNullOrEmpty(protectedText)) return string.Empty;
        byte[] bytes = Convert.FromBase64String(protectedText);
        return Encoding.UTF8.GetString(ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser));
    }
}
