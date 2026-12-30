namespace FileDateRenamer.Core;

public sealed class AppConfig
{
    public List<string> RootFolders { get; set; } = new();
    public List<string> ExcludedFolders { get; set; } = new();
    public bool IncludeSubfolders { get; set; } = true;
    public int WorkerCount { get; set; } = 4;
    public int FileReadyAttempts { get; set; } = 10;
    public int FileReadyDelayMs { get; set; } = 1000;
    public int RecoveryScanMinutes { get; set; } = 15;
    public string ConsoleExecutable { get; set; } = "FileDateRenamer.Console.exe";
    public string LogsFolder { get; set; } = "Logs";
    /// <summary>
    /// YHM 21/09/2026 : si true, le prg log les msg Info relatifs aux opération de scan, de protection de fichiers..etc
    /// Si false, il va sauter ces logs pour optimiser le temps de traitemet et l'espace de stockage (util en prod)
    /// </summary>
    public bool LogScanAndDateProtectedInfoMsgs { get; set; } = false;

    // HyphenToCompact = YYYY-MM-DD -> YYYYMMDD
    // CompactToHyphen = YYYYMMDD -> YYYY-MM-DD
    // Auto = detect source format and normalize to AutoTargetFormat
    public string DateConversionMode { get; set; } = "HyphenToCompact";
    public string AutoTargetFormat { get; set; } = "YYYYMMDD";

    // Optional protection date based on the date embedded in the filename.
    // A candidate whose embedded date is strictly before this date is ignored.
    // ISO format: yyyy-MM-dd. Null/empty means no protection threshold.
    public string? ProtectionDate { get; set; }

    /// <summary>
    /// YHM 17/11/2026 :  si true, le prg peut initialiser la date de protection à la date du jour à chaque lancement. Ceci limitera les fichiers à traiter. 
    /// Si false, le prg prend la date configurée si saisie par l'utilisateur, si aucune date n'est précisée il va traiter tous les fichiers.
    /// </summary>
    public bool ProtectionDateAutoReset { get; set; } = false;

    public EmailNotificationConfig EmailNotifications { get; set; } = new();
}

public sealed class EmailNotificationConfig
{
    public bool Enabled { get; set; }
    public bool AfterScan { get; set; } = true;
    public bool AfterRename { get; set; } = true;
    public bool OnWatchStart { get; set; } = true;
    public bool OnWatchStop { get; set; } = true;
    public bool OnWatchError { get; set; } = true;
    public string SmtpServer { get; set; } = string.Empty;
    public int SmtpPort { get; set; } = 587;
    public bool EnableSsl { get; set; } = true;
    public bool UseAuthentication { get; set; } = true;
    public string SmtpUsername { get; set; } = string.Empty;
    public string SmtpPasswordProtected { get; set; } = string.Empty;
    public string FromAddress { get; set; } = string.Empty;
    public List<string> Recipients { get; set; } = new();
    public string SubjectPrefix { get; set; } = "[FileDateRenamer]";
    public int MaxPathsInEmail { get; set; } = 100;
}


public sealed record LogEntry(
    DateTime Timestamp,
    string Level,
    string Message,
    string SourceFile,
    string SourceFolder);

public enum ProcessingAction
{
    Scan,
    Rename
}

public sealed record RenameCandidate(
    string SourcePath,
    string TargetPath,
    DateTime EmbeddedDate,
    string Reason);

public sealed record ProcessingResult(
    int Examined,
    int Candidates,
    int Renamed,
    int SkippedByProtection,
    int Collisions,
    int Errors)
{
    public List<string> FilePaths { get; init; } = new();
    //YHM 28/09/2026 : pour ajout ds un reporting plus précis
    public List<string> RenamedFilePaths { get; init; } = new();
    public List<string> SkippedByProtectionFilePaths { get; init; } = new();
    public List<string> CollisionsFilePaths { get; init; } = new();
    public List<string> ErrorsFilePaths { get; init; } = new();
}
