using FileDateRenamer.Core;
using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace FileDateRenamer.Admin;

public partial class MainWindow : Window
{
    private readonly ConfigService _configService = new();
    private readonly ObservableCollection<LogEntry> _allLogs = new();
    private AppConfig _config = new();
    private Process? _watchProcess;
    private bool _isLoaded;
    private bool _loadingLogSelection;
    private bool _closing;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += MainWindow_Loaded;
        Closed += MainWindow_Closed;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_isLoaded) return;
        _isLoaded = true;
        await LoadConfigAsync();
    }

    private string GetDefaultConfigPath() =>
        Path.Combine(AppContext.BaseDirectory, "appsettings.json");

    private async Task LoadConfigAsync()
    {
        try
        {
            _config = await _configService.LoadAsync(GetDefaultConfigPath());
            BindConfig();
            RefreshLogs();
            UpdateConfigSummary();
            StatusText.Text = "Prêt";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Erreur";
            ShowError($"Impossible de charger la configuration.\n\n{ex.Message}");
        }
    }

    private void BindConfig()
    {
        RootFoldersBox.Text = string.Join(Environment.NewLine, _config.RootFolders);
        ExcludedFoldersBox.Text = string.Join(Environment.NewLine, _config.ExcludedFolders);
        IncludeSubfoldersBox.IsChecked = _config.IncludeSubfolders;
        WorkersBox.Text = _config.WorkerCount.ToString(CultureInfo.InvariantCulture);
        AttemptsBox.Text = _config.FileReadyAttempts.ToString(CultureInfo.InvariantCulture);
        DelayBox.Text = _config.FileReadyDelayMs.ToString(CultureInfo.InvariantCulture);
        RecoveryBox.Text = _config.RecoveryScanMinutes.ToString(CultureInfo.InvariantCulture);
        ExeBox.Text = ResolveConsolePath(_config.ConsoleExecutable);
        LogsFolderBox.Text = _config.LogsFolder ?? "Logs";
        //YHM 25/09/2026
        LogScanAndDateProtectedInfoMsgsBox.IsChecked = _config.LogScanAndDateProtectedInfoMsgs;

        ConfigDateModeBox.SelectedIndex =
            _config.DateConversionMode.Equals("CompactToHyphen", StringComparison.OrdinalIgnoreCase) ? 1 :
            _config.DateConversionMode.Equals("Auto", StringComparison.OrdinalIgnoreCase) ? 2 : 0;

        AutoTargetBox.SelectedIndex =
            _config.AutoTargetFormat.Equals("YYYY-MM-DD", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

        DateModeBox.SelectedIndex = ConfigDateModeBox.SelectedIndex;

        if (DateTime.TryParseExact(
            _config.ProtectionDate,
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out DateTime protectionDate))
        {
            ProtectionDatePicker.SelectedDate = protectionDate;
        }
        else
        {
            ProtectionDatePicker.SelectedDate = null;
        }

        //YHM 17/11/2026
        chBxProtectionDateAutoReset.IsChecked = _config.ProtectionDateAutoReset;
        

        EmailNotificationConfig email = _config.EmailNotifications ?? new();
        EmailEnabledBox.IsChecked = email.Enabled;
        EmailAfterScanBox.IsChecked = email.AfterScan;
        EmailAfterRenameBox.IsChecked = email.AfterRename;
        EmailWatchStartBox.IsChecked = email.OnWatchStart;
        EmailWatchStopBox.IsChecked = email.OnWatchStop;
        EmailWatchErrorBox.IsChecked = email.OnWatchError;
        SmtpServerBox.Text = email.SmtpServer;
        SmtpPortBox.Text = email.SmtpPort.ToString(CultureInfo.InvariantCulture);
        SmtpSslBox.IsChecked = email.EnableSsl;
        SmtpAuthBox.IsChecked = email.UseAuthentication;
        SmtpUserBox.Text = email.SmtpUsername;
        SmtpPasswordBox.Clear();
        SmtpFromBox.Text = email.FromAddress;
        SmtpRecipientsBox.Text = string.Join(Environment.NewLine, email.Recipients);
        SmtpSubjectPrefixBox.Text = email.SubjectPrefix;
        SmtpMaxPathsBox.Text = email.MaxPathsInEmail.ToString(CultureInfo.InvariantCulture);

        UpdateDateModeHelp();
    }

    private string ResolveConsolePath(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
            return Path.Combine(AppContext.BaseDirectory, "FileDateRenamer.Console.exe");

        if (Path.IsPathRooted(configured))
            return configured;

        return Path.Combine(AppContext.BaseDirectory, configured);
    }

    private bool ReadConfigFromUi(out AppConfig config, out string error)
    {
        error = string.Empty;

        if (!int.TryParse(WorkersBox.Text.Trim(), out int workers) ||
            !int.TryParse(AttemptsBox.Text.Trim(), out int attempts) ||
            !int.TryParse(DelayBox.Text.Trim(), out int delay) ||
            !int.TryParse(RecoveryBox.Text.Trim(), out int recovery))
        {
            config = new AppConfig();
            error = "Un des paramètres numériques est invalide.";
            return false;
        }

        config = new AppConfig
        {
            RootFolders = ReadLines(RootFoldersBox.Text),
            ExcludedFolders = ReadLines(ExcludedFoldersBox.Text),
            IncludeSubfolders = IncludeSubfoldersBox.IsChecked == true,
            WorkerCount = workers,
            FileReadyAttempts = attempts,
            FileReadyDelayMs = delay,
            RecoveryScanMinutes = recovery,
            ConsoleExecutable = ExeBox.Text.Trim(),
            LogsFolder = string.IsNullOrWhiteSpace(LogsFolderBox.Text) ? "Logs" : LogsFolderBox.Text.Trim(),
            //YHM 25/09/2026
            LogScanAndDateProtectedInfoMsgs = LogScanAndDateProtectedInfoMsgsBox.IsChecked == true,
            DateConversionMode = GetDateModeFromIndex(ConfigDateModeBox.SelectedIndex),
            AutoTargetFormat = AutoTargetBox.SelectedIndex == 1 ? "YYYY-MM-DD" : "YYYYMMDD",
            ProtectionDate = ProtectionDatePicker.SelectedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            //YHM 17/11/2026
            ProtectionDateAutoReset = chBxProtectionDateAutoReset.IsChecked == true,

            EmailNotifications = BuildEmailConfig()
        };

        return true;
    }

    private EmailNotificationConfig BuildEmailConfig()
    {
        int.TryParse(SmtpPortBox.Text.Trim(), out int port);
        int.TryParse(SmtpMaxPathsBox.Text.Trim(), out int maxPaths);
        string protectedPassword = _config.EmailNotifications?.SmtpPasswordProtected ?? string.Empty;
        if (!string.IsNullOrEmpty(SmtpPasswordBox.Password))
            protectedPassword = DpapiProtector.Protect(SmtpPasswordBox.Password);
        return new EmailNotificationConfig
        {
            Enabled = EmailEnabledBox.IsChecked == true,
            AfterScan = EmailAfterScanBox.IsChecked == true,
            AfterRename = EmailAfterRenameBox.IsChecked == true,
            OnWatchStart = EmailWatchStartBox.IsChecked == true,
            OnWatchStop = EmailWatchStopBox.IsChecked == true,
            OnWatchError = EmailWatchErrorBox.IsChecked == true,
            SmtpServer = SmtpServerBox.Text.Trim(),
            SmtpPort = port,
            EnableSsl = SmtpSslBox.IsChecked == true,
            UseAuthentication = SmtpAuthBox.IsChecked == true,
            SmtpUsername = SmtpUserBox.Text.Trim(),
            SmtpPasswordProtected = protectedPassword,
            FromAddress = SmtpFromBox.Text.Trim(),
            Recipients = ReadLines(SmtpRecipientsBox.Text),
            SubjectPrefix = string.IsNullOrWhiteSpace(SmtpSubjectPrefixBox.Text) ? "[FileDateRenamer]" : SmtpSubjectPrefixBox.Text.Trim(),
            MaxPathsInEmail = maxPaths
        };
    }

    private static List<string> ReadLines(string? value) =>
        (value ?? string.Empty)
        .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    private static string GetDateModeFromIndex(int index) => index switch
    {
        1 => "CompactToHyphen",
        2 => "Auto",
        _ => "HyphenToCompact"
    };

    private void DateModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isLoaded || DateModeBox == null || ConfigDateModeBox == null)
            return;

        ConfigDateModeBox.SelectedIndex = DateModeBox.SelectedIndex;
        UpdateDateModeHelp();
    }

    private void UpdateDateModeHelp()
    {
        if (DateModeHelp == null || DateModeBox == null)
            return;

        string autoTarget =
            AutoTargetBox?.SelectedIndex == 1 ? "YYYY-MM-DD" : _config.AutoTargetFormat;

        DateModeHelp.Text = DateModeBox.SelectedIndex switch
        {
            1 => "Exemple : rapport_20260909.pdf → rapport_2026-09-09.pdf",
            2 => $"Détection automatique. Cible : {autoTarget}",
            _ => "Exemple : rapport_2026-09-09.pdf → rapport_20260909.pdf"
        };
    }

    private async void SaveDateMode_Click(object sender, RoutedEventArgs e)
    {
        if (!ReadConfigFromUi(out AppConfig config, out string readError))
        {
            ShowWarning(readError);
            return;
        }

        IReadOnlyList<string> errors = _configService.Validate(config);
        if (errors.Count > 0)
        {
            ShowWarning(string.Join(Environment.NewLine, errors));
            return;
        }

        try
        {
            await _configService.SaveAsync(GetDefaultConfigPath(), config);
            _config = config;
            UpdateConfigSummary();
            UpdateDateModeHelp();
            StatusText.Text = "Format de date sauvegardé";
            System.Windows.MessageBox.Show(
                "Le format de date et la configuration courante ont été sauvegardés.\nLa console utilisera le même appsettings.json.",
                "FileDateRenamer",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ShowError($"Impossible d'enregistrer la configuration.\n\n{ex.Message}");
        }
    }

    private async void SaveConfig_Click(object sender, RoutedEventArgs e)
    {
        if (!ReadConfigFromUi(out AppConfig config, out string readError))
        {
            ShowWarning(readError);
            return;
        }

        IReadOnlyList<string> errors = _configService.Validate(config);
        if (errors.Count > 0)
        {
            ShowWarning(string.Join(Environment.NewLine, errors));
            return;
        }

        try
        {
            await _configService.SaveAsync(GetDefaultConfigPath(), config);
            _config = config;
            BindConfig();
            RefreshLogs();
            UpdateConfigSummary();
            StatusText.Text = "Configuration enregistrée";
            System.Windows.MessageBox.Show(
                "Configuration enregistrée.",
                "FileDateRenamer",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ShowError($"Impossible d'enregistrer la configuration.\n\n{ex.Message}");
        }
    }

    private async void LoadConfig_Click(object sender, RoutedEventArgs e) =>
        await LoadConfigAsync();

    private void ValidateConfig_Click(object sender, RoutedEventArgs e)
    {
        if (!ReadConfigFromUi(out AppConfig config, out string readError))
        {
            ShowWarning(readError);
            return;
        }

        IReadOnlyList<string> errors = _configService.Validate(config);
        if (errors.Count == 0)
        {
            System.Windows.MessageBox.Show(
                "Configuration valide.",
                "Validation",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        else
        {
            ShowWarning(string.Join(Environment.NewLine, errors));
        }
    }

    private void ClearProtectionDate_Click(object sender, RoutedEventArgs e) =>
        ProtectionDatePicker.SelectedDate = null;

    private void AddRoot_Click(object sender, RoutedEventArgs e) =>
        AddFolder(RootFoldersBox);

    private void AddExcluded_Click(object sender, RoutedEventArgs e) =>
        AddFolder(ExcludedFoldersBox);

    private static void AddFolder(TextBox target)
    {
        var dialog = new OpenFolderDialog { Title = "Choisir un dossier" };
        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            string current = target.Text?.TrimEnd() ?? string.Empty;
            target.Text = string.IsNullOrWhiteSpace(current)
                ? dialog.FolderName
                : current + Environment.NewLine + dialog.FolderName;
        }
    }

    private static void RemoveLastLine(TextBox target)
    {
        List<string> lines = ReadLines(target.Text);
        if (lines.Count == 0)
            return;

        lines.RemoveAt(lines.Count - 1);
        target.Text = string.Join(Environment.NewLine, lines);
    }

    private void RemoveRoot_Click(object sender, RoutedEventArgs e) =>
        RemoveLastLine(RootFoldersBox);

    private void RemoveExcluded_Click(object sender, RoutedEventArgs e) =>
        RemoveLastLine(ExcludedFoldersBox);

    private void BrowseExe_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Exécutable (*.exe)|*.exe|Tous les fichiers (*.*)|*.*",
            Title = "Sélectionner FileDateRenamer.Console.exe",
            CheckFileExists = true
        };

        if (dialog.ShowDialog() == true)
            ExeBox.Text = dialog.FileName;
    }

    private string GetLogsFolder()
    {
        string logs = _config.LogsFolder?.Trim() ?? "Logs";
        return Path.IsPathRooted(logs)
            ? logs
            : Path.Combine(AppContext.BaseDirectory, logs);
    }

    private void RefreshDashboard_Click(object sender, RoutedEventArgs e) =>
        RefreshLogs();

    private void RefreshLogs_Click(object sender, RoutedEventArgs e) =>
        RefreshLogs();

    private void RefreshLogs()
    {
        if (!_isLoaded || LogsGrid == null) return;
        var logService = new LogService(GetLogsFolder());
        _loadingLogSelection = true;
        try
        {
            string previous = LogFileBox?.SelectedItem as string ?? string.Empty;
            LogFileBox.Items.Clear();
            LogFileBox.Items.Add("Tous les logs");
            foreach (string file in logService.ListLogFiles()) LogFileBox.Items.Add(file);
            int index = !string.IsNullOrWhiteSpace(previous) ? LogFileBox.Items.IndexOf(previous) : -1;
            LogFileBox.SelectedIndex = index >= 0 ? index : 0;
        }
        finally { _loadingLogSelection = false; }

        _allLogs.Clear();
        foreach (LogEntry entry in logService.ReadFolder()) _allLogs.Add(entry);
        ApplyLogFilter();
        TotalCount.Text = _allLogs.Count.ToString(CultureInfo.InvariantCulture);
        OkCount.Text = _allLogs.Count(x => x.Level == "OK").ToString(CultureInfo.InvariantCulture);
        ErrorCount.Text = _allLogs.Count(x => x.Level == "ERROR").ToString(CultureInfo.InvariantCulture);
        LastEvent.Text = _allLogs.Count == 0 ? "Aucun événement" : $"{_allLogs[0].Timestamp:yyyy-MM-dd HH:mm:ss} — {_allLogs[0].Message}";
    }

    private void LogFileChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isLoaded || _loadingLogSelection || LogFileBox.SelectedItem is null) return;
        var logService = new LogService(GetLogsFolder());
        string selected = LogFileBox.SelectedItem.ToString() ?? string.Empty;
        _allLogs.Clear();
        if (selected.Equals("Tous les logs", StringComparison.OrdinalIgnoreCase))
            foreach (LogEntry entry in logService.ReadFolder()) _allLogs.Add(entry);
        else
            foreach (LogEntry entry in logService.ReadFile(selected)) _allLogs.Add(entry);
        ApplyLogFilter();
    }

    private void LogFilterChanged(object sender, RoutedEventArgs e)
    {
        if (_isLoaded)
            ApplyLogFilter();
    }

    private void ApplyLogFilter()
    {
        if (LogsGrid == null)
            return;

        string search = SearchBox?.Text?.Trim() ?? string.Empty;
        string level = LevelBox?.SelectedItem is ComboBoxItem item
            ? item.Content?.ToString() ?? "Tous"
            : "Tous";

        List<LogEntry> filtered = _allLogs
            .Where(entry =>
                entry != null &&
                (level == "Tous" ||
                 string.Equals(entry.Level, level, StringComparison.OrdinalIgnoreCase)) &&
                (string.IsNullOrWhiteSpace(search) ||
                 (entry.Message?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false) ||
                 (entry.SourceFolder?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false) ||
                 (entry.SourceFile?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)))
            .ToList();

        LogsGrid.ItemsSource = filtered;
        LogCountText.Text = $"{filtered.Count} entrée(s) affichée(s) sur {_allLogs.Count}";
    }

    private void OpenSourceFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button)
            return;

        string? folder = button.Tag?.ToString();
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            ShowWarning("Le dossier associé à cette entrée de log n'est pas disponible.");
            return;
        }

        OpenFolderInExplorer(folder);
    }

    private void OpenLogsFolder_Click(object sender, RoutedEventArgs e)
    {
        string folder = GetLogsFolder();
        Directory.CreateDirectory(folder);
        OpenFolderInExplorer(folder);
    }

    private static void OpenFolderInExplorer(string folder)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"\"{folder}\"",
            UseShellExecute = true
        });
    }

    private async void RunScan_Click(object sender, RoutedEventArgs e) =>
        await RunOneShotAsync("scan");

    private async void RunRename_Click(object sender, RoutedEventArgs e)
    {
        MessageBoxResult answer = System.Windows.MessageBox.Show(
            $"Le renommage réel va convertir les dates selon :\n\n{GetDateModeDescription()}\n\n" +
            $"{GetProtectionDescription()}\n\nVoulez-vous continuer ?",
            "Confirmation du renommage",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        if (answer == MessageBoxResult.Yes)
            await RunOneShotAsync("rename");
    }

    private async void RunWatch_Click(object sender, RoutedEventArgs e) =>
        await StartWatchAsync();

    private string GetDateModeDescription() => DateModeBox.SelectedIndex switch
    {
        1 => "YYYYMMDD → YYYY-MM-DD",
        2 => $"Auto → cible {(AutoTargetBox.SelectedIndex == 1 ? "YYYY-MM-DD" : "YYYYMMDD")}",
        _ => "YYYY-MM-DD → YYYYMMDD"
    };

    private string GetProtectionDescription() =>
        ProtectionDatePicker.SelectedDate.HasValue
            ? $"Protection active : les dates antérieures au {ProtectionDatePicker.SelectedDate.Value:yyyy-MM-dd} seront ignorées."
            : "Protection par date désactivée.";

    private async Task RunOneShotAsync(string command)
    {
        if (!TryGetExecutable(out string executable, out string workingDirectory))
            return;

        if (!ReadConfigFromUi(out AppConfig uiConfig, out string readError))
        {
            ShowWarning(readError);
            return;
        }

        IReadOnlyList<string> errors = _configService.Validate(uiConfig);
        if (errors.Count > 0)
        {
            ShowWarning(string.Join(Environment.NewLine, errors));
            return;
        }

        await _configService.SaveAsync(GetDefaultConfigPath(), uiConfig);
        _config = uiConfig;
        UpdateConfigSummary();

        SetBusy(true, $"Exécution : {command}");

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = workingDirectory,
                Arguments = $"{command} --config \"{GetDefaultConfigPath()}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var process = new Process { StartInfo = startInfo };
            if (!process.Start())
                throw new InvalidOperationException("Impossible de démarrer FileDateRenamer.Console.exe.");

            Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
            Task<string> errorTask = process.StandardError.ReadToEndAsync();

            await process.WaitForExitAsync();

            string output = await outputTask;
            string error = await errorTask;

            RefreshLogs();

            ResultSummary.Text = string.IsNullOrWhiteSpace(output)
                ? $"Commande : {command} — code retour : {process.ExitCode}"
                : output.Trim();

            if (process.ExitCode == 0)
            {
                StatusText.Text = $"Terminé : {command}";
                ShowInfo(string.IsNullOrWhiteSpace(output) ? $"Opération {command} terminée." : $"Opération {command} terminée.\n\n{output.Trim()}");
            }
            else
            {
                StatusText.Text = $"Erreur : {command}";
                ShowError(
                    $"Code retour : {process.ExitCode}\n\n" +
                    $"{(string.IsNullOrWhiteSpace(error) ? output : error)}");
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = "Erreur";
            ShowError($"Impossible d'exécuter '{command}'.\n\n{ex.Message}");
        }
        finally
        {
            SetBusy(false, StatusText.Text);
            RefreshLogs();
        }
    }

    private async Task StartWatchAsync()
    {
        if (_watchProcess is { HasExited: false })
        {
            ShowWarning("La surveillance est déjà active.");
            return;
        }

        if (!TryGetExecutable(out string executable, out string workingDirectory))
            return;

        if (!ReadConfigFromUi(out AppConfig uiConfig, out string readError))
        {
            ShowWarning(readError);
            return;
        }

        IReadOnlyList<string> errors = _configService.Validate(uiConfig);
        if (errors.Count > 0)
        {
            ShowWarning(string.Join(Environment.NewLine, errors));
            return;
        }

        await _configService.SaveAsync(GetDefaultConfigPath(), uiConfig);
        _config = uiConfig;
        UpdateConfigSummary();

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = workingDirectory,
                Arguments = $"watch --config \"{GetDefaultConfigPath()}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            _watchProcess = new Process
            {
                StartInfo = startInfo,
                EnableRaisingEvents = true
            };

            _watchProcess.Exited += WatchProcess_Exited;

            if (!_watchProcess.Start())
                throw new InvalidOperationException("Impossible de démarrer la surveillance.");

            _ = ConsumeProcessOutputAsync(_watchProcess);

            StartWatchButton.IsEnabled = false;
            StopWatchButton.IsEnabled = true;
            StatusText.Text = "Surveillance ACTIVE";
            ShowInfo($"Surveillance démarrée.\n\n{GetDateModeDescription()}\n{GetProtectionDescription()}");
            ResultSummary.Text = $"Watch actif — {GetDateModeDescription()} — {GetProtectionDescription()}";
        }
        catch (Exception ex)
        {
            _watchProcess?.Dispose();
            _watchProcess = null;
            ShowError($"Impossible de démarrer la surveillance.\n\n{ex.Message}");
        }
    }

    private static async Task ConsumeProcessOutputAsync(Process process)
    {
        try
        {
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            await Task.WhenAll(stdout, stderr);
        }
        catch
        {
            // Process may already be closed.
        }
    }

    private void WatchProcess_Exited(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            StartWatchButton.IsEnabled = true;
            StopWatchButton.IsEnabled = false;
            StatusText.Text = "Surveillance arrêtée";
            if (!_closing)
            {
                int exitCode = (sender as Process)?.ExitCode ?? 0;
                ShowInfo(exitCode == 0
                    ? "La surveillance s'est arrêtée normalement."
                    : $"La surveillance s'est arrêtée avec le code retour {exitCode}. Consultez les logs pour le diagnostic.");
            }
            RefreshLogs();
        });
    }

    private void StopWatch_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_watchProcess is { HasExited: false })
            {
                _watchProcess.Kill(entireProcessTree: true);
                _watchProcess.WaitForExit(3000);
            }
        }
        catch (Exception ex)
        {
            ShowError($"Impossible d'arrêter la surveillance.\n\n{ex.Message}");
        }
        finally
        {
            StartWatchButton.IsEnabled = true;
            StopWatchButton.IsEnabled = false;
            StatusText.Text = "Surveillance arrêtée";
            RefreshLogs();
        }
    }

    private bool TryGetExecutable(out string executable, out string workingDirectory)
    {
        executable = ResolveConsolePath(ExeBox.Text);
        workingDirectory = Path.GetDirectoryName(executable) ?? AppContext.BaseDirectory;

        if (!File.Exists(executable))
        {
            ShowWarning($"Exécutable console introuvable :\n{executable}");
            return false;
        }

        return true;
    }

    private void SetBusy(bool busy, string? status)
    {
        RunScanButton.IsEnabled = !busy;
        RunRenameButton.IsEnabled = !busy;
        StartWatchButton.IsEnabled = !busy && !(_watchProcess is { HasExited: false });
        StopWatchButton.IsEnabled = !busy && _watchProcess is { HasExited: false };
        StatusText.Text = status ?? (busy ? "Traitement..." : "Prêt");
    }

    private void UpdateConfigSummary()
    {
        string protection = string.IsNullOrWhiteSpace(_config.ProtectionDate)
            ? "Protection date : désactivée"
            : $"Protection date : à partir du {_config.ProtectionDate}";

        ConfigSummary.Text =
            $"{_config.RootFolders.Count} dossier(s) source • " +
            $"{_config.ExcludedFolders.Count} exclusion(s) • " +
            $"Workers : {_config.WorkerCount} • " +
            $"Sous-dossiers : {(_config.IncludeSubfolders ? "Oui" : "Non")} • " +
            $"Date : {_config.DateConversionMode} • {protection}";
    }

    private async void TestSmtp_Click(object sender, RoutedEventArgs e)
    {
        if (!ReadConfigFromUi(out AppConfig config, out string readError)) { ShowWarning(readError); return; }
        if (!config.EmailNotifications.Enabled) { ShowWarning("Activez les notifications e-mail avant de tester SMTP."); return; }
        IReadOnlyList<string> errors = _configService.Validate(config);
        if (errors.Count > 0) { ShowWarning(string.Join(Environment.NewLine, errors)); return; }
        string logsFolder = GetLogsFolder();
        var log = new LogService(logsFolder);
        SetBusy(true, "Test SMTP en cours...");
        try
        {
            (bool ok, string error) = await Task.Run(() =>
            {
                bool success = EmailNotificationService.TrySendTest(config, log, out string message);
                return (success, message);
            });
            if (ok) ShowInfo("E-mail de test envoyé avec succès."); else ShowError(error);
            _config = config;
            await _configService.SaveAsync(GetDefaultConfigPath(), config);
            RefreshLogs();
        }
        catch (Exception ex) { ShowError($"Test SMTP impossible.\n\n{ex.Message}"); }
        finally { SetBusy(false, "Prêt"); }
    }

    private static void ShowInfo(string message) => System.Windows.MessageBox.Show(message, "FileDateRenamer", MessageBoxButton.OK, MessageBoxImage.Information);

    private void OpenHelp_Click(object sender, RoutedEventArgs e)
    {
        string helpFile = Path.Combine(AppContext.BaseDirectory, "Help", "FileDateRenamer-Aide.html");

        if (!File.Exists(helpFile))
        {
            ShowWarning($"Fichier d'aide introuvable :\n{helpFile}");
            return;
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = helpFile,
            UseShellExecute = true
        });
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _closing = true;
        try
        {
            if (_watchProcess is { HasExited: false })
                _watchProcess.Kill(entireProcessTree: true);
        }
        catch
        {
            // Best effort on application shutdown.
        }
        finally
        {
            _watchProcess?.Dispose();
        }
    }

    private static void ShowWarning(string message) =>
        System.Windows.MessageBox.Show(
            message,
            "FileDateRenamer",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);

    private static void ShowError(string message) =>
        System.Windows.MessageBox.Show(
            message,
            "FileDateRenamer",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
}
