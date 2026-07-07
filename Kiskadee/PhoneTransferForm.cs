using System.IO.Compression;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using QRCoder;

namespace Kiskadee;

public sealed class PhoneTransferForm : Form
{
    private const int ShareTimeoutMinutes = 15;
    private const string TransferBackupFolderName = "_phone_transfer_backup";
    private const string BackupBatchTimestampFormat = "yyyyMMdd_HHmmss";

    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3",
        ".wav",
        ".m4a",
        ".aac",
        ".flac",
        ".ogg"
    };

    private readonly string _outputRoot;
    private readonly Action<string> _log;
    private readonly ComboBox _titleBox = new();
    private readonly CheckedListBox _fileList = new();
    private readonly Label _summaryLabel = new();
    private readonly Label _backupStatusLabel = new();
    private readonly Label _statusLabel = new();
    private readonly PictureBox _qrBox = new();
    private readonly TextBox _urlBox = new();
    private readonly Button _shareButton = new();
    private readonly Button _stopButton = new();
    private readonly Button _refreshButton = new();
    private readonly Button _select50Button = new();
    private readonly Button _select100Button = new();
    private readonly Button _selectAllButton = new();
    private readonly Button _clearButton = new();
    private readonly Button _openBackupButton = new();
    private readonly Button _restoreBackupButton = new();
    private readonly Button _purgeBackupButton = new();
    private readonly System.Windows.Forms.Timer _shareTimeoutTimer = new();
    private readonly System.Windows.Forms.Timer _watcherDebounceTimer = new();
    private readonly System.Windows.Forms.Timer _fallbackRefreshTimer = new();

    private TransferServer? _server;
    private TransferPayload? _activePayload;
    private FileSystemWatcher? _outputWatcher;
    private Image? _qrImage;
    private List<TransferFileItem> _allFiles = [];
    private string _readyFileSnapshot = string.Empty;
    private bool _isFileScanRunning;
    private bool _runQueuedFileScan;
    private bool _queuedFileScanForce;
    private bool _queuedFileScanPreserveChecked = true;
    private bool _isBackupActionRunning;
    private bool _isBulkSelectionChanging;
    private int? _lastBulkSelectCount;
    private int? _pendingAutoSelectCount;
    private string? _pendingAutoSelectTitleKey;

    public PhoneTransferForm(string outputRoot, Action<string> log)
    {
        _outputRoot = outputRoot;
        _log = log;
        _shareTimeoutTimer.Interval = (int)TimeSpan.FromMinutes(ShareTimeoutMinutes).TotalMilliseconds;
        _shareTimeoutTimer.Tick += ShareTimeoutTimerTick;
        _watcherDebounceTimer.Interval = 1200;
        _watcherDebounceTimer.Tick += (_, _) =>
        {
            _watcherDebounceTimer.Stop();
            if (_server is null)
            {
                QueueFileScan(preserveChecked: true, force: false);
            }
        };
        _fallbackRefreshTimer.Interval = (int)TimeSpan.FromSeconds(60).TotalMilliseconds;
        _fallbackRefreshTimer.Tick += (_, _) =>
        {
            if (_outputWatcher is null)
            {
                StartOutputWatcher();
            }

            if (_server is null)
            {
                QueueFileScan(preserveChecked: true, force: false);
            }
        };

        BuildUi();
        UpdateBackupStatus();
        QueueFileScan(preserveChecked: false, force: true);
        StartOutputWatcher();
        _fallbackRefreshTimer.Start();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _watcherDebounceTimer.Stop();
        _fallbackRefreshTimer.Stop();
        _outputWatcher?.Dispose();
        _outputWatcher = null;
        StopShare();
        base.OnFormClosing(e);
    }

    private void BuildUi()
    {
        Text = "Phone Transfer";
        MinimumSize = new Size(900, 650);
        Size = new Size(980, 720);
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Segoe UI", 9F);
        Icon = AppLogo.CreateIcon();
        BackColor = Color.FromArgb(244, 247, 249);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 4,
            Padding = new Padding(18),
            BackColor = Color.FromArgb(244, 247, 249)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(root);

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            Padding = new Padding(14, 12, 14, 12),
            BackColor = Color.FromArgb(22, 52, 72),
            Margin = new Padding(0, 0, 0, 10)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 46));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.Controls.Add(header, 0, 0);
        root.SetColumnSpan(header, 2);

        header.Controls.Add(new PictureBox
        {
            Image = AppLogo.CreateBitmap(36),
            SizeMode = PictureBoxSizeMode.Zoom,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 10, 0)
        }, 0, 0);
        var headerCopy = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            RowCount = 2,
            ColumnCount = 1,
            BackColor = Color.Transparent
        };
        header.Controls.Add(headerCopy, 1, 0);
        headerCopy.Controls.Add(new Label
        {
            Text = "Phone Transfer",
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 14F, FontStyle.Bold),
            ForeColor = Color.White,
            Margin = new Padding(0)
        }, 0, 0);
        headerCopy.Controls.Add(new Label
        {
            Text = "Select a title batch, scan the private Wi-Fi link, then download one ZIP container.",
            AutoSize = true,
            ForeColor = Color.FromArgb(191, 207, 216),
            Margin = new Padding(0, 3, 0, 0)
        }, 0, 1);

        var filePanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Margin = new Padding(0),
            Padding = new Padding(12),
            BackColor = Color.White
        };
        filePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        filePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        filePanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.Controls.Add(filePanel, 0, 1);

        var titleLabel = new Label
        {
            AutoSize = true,
            Text = "Title",
            ForeColor = Color.FromArgb(54, 69, 79),
            Font = new Font("Segoe UI Semibold", 9F, FontStyle.Bold),
            Margin = new Padding(0, 0, 0, 4)
        };
        filePanel.Controls.Add(titleLabel, 0, 0);

        _titleBox.Dock = DockStyle.Top;
        _titleBox.DropDownStyle = ComboBoxStyle.DropDownList;
        _titleBox.Margin = new Padding(0, 0, 0, 10);
        _titleBox.SelectedIndexChanged += TitleBoxSelectedIndexChanged;
        filePanel.Controls.Add(_titleBox, 0, 1);

        _fileList.Dock = DockStyle.Fill;
        _fileList.CheckOnClick = true;
        _fileList.HorizontalScrollbar = true;
        _fileList.BorderStyle = BorderStyle.FixedSingle;
        _fileList.ItemCheck += (_, _) =>
        {
            if (!_isBulkSelectionChanging)
            {
                _lastBulkSelectCount = null;
            }

            BeginInvoke((Action)UpdateSelectedCountSummary);
        };
        filePanel.Controls.Add(_fileList, 0, 2);

        var qrPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(12),
            Margin = new Padding(10, 0, 0, 0),
            BackColor = Color.White
        };
        qrPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        qrPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        qrPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 270));
        qrPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        qrPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.Controls.Add(qrPanel, 1, 1);

        _statusLabel.Text = "No active transfer.";
        _statusLabel.AutoSize = false;
        _statusLabel.Dock = DockStyle.Fill;
        _statusLabel.Margin = new Padding(0, 0, 0, 8);
        _statusLabel.ForeColor = Color.FromArgb(22, 52, 72);
        _statusLabel.Font = new Font("Segoe UI Semibold", 9F, FontStyle.Bold);
        qrPanel.Controls.Add(_statusLabel, 0, 0);

        var qrHost = new Panel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0)
        };
        qrHost.Resize += (_, _) => CenterQrBox(qrHost);
        qrPanel.Controls.Add(qrHost, 0, 1);

        _qrBox.Width = 250;
        _qrBox.Height = 250;
        _qrBox.BackColor = Color.White;
        _qrBox.BorderStyle = BorderStyle.FixedSingle;
        _qrBox.Padding = new Padding(12);
        _qrBox.SizeMode = PictureBoxSizeMode.Zoom;
        qrHost.Controls.Add(_qrBox);
        CenterQrBox(qrHost);

        _urlBox.ReadOnly = true;
        _urlBox.Dock = DockStyle.Top;
        _urlBox.Margin = new Padding(0, 8, 0, 8);
        qrPanel.Controls.Add(_urlBox, 0, 2);

        var note = new Label
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            Text = $"Phone and PC must be on the same Wi-Fi. The link is private-token protected and expires after {ShareTimeoutMinutes} minutes.",
            ForeColor = SystemColors.GrayText
        };
        qrPanel.Controls.Add(note, 0, 3);

        var summaryPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0, 10, 0, 0)
        };
        summaryPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        summaryPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(summaryPanel, 0, 2);
        root.SetColumnSpan(summaryPanel, 2);

        _summaryLabel.AutoSize = true;
        _summaryLabel.Margin = new Padding(0, 0, 0, 3);
        summaryPanel.Controls.Add(_summaryLabel, 0, 0);

        _backupStatusLabel.AutoSize = true;
        _backupStatusLabel.ForeColor = SystemColors.GrayText;
        _backupStatusLabel.Margin = new Padding(0);
        summaryPanel.Controls.Add(_backupStatusLabel, 0, 1);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = new Padding(0, 10, 0, 0)
        };
        root.Controls.Add(buttons, 0, 3);
        root.SetColumnSpan(buttons, 2);

        _shareButton.Text = "Download to Phone";
        _shareButton.Width = 150;
        _shareButton.Height = 34;
        StyleButton(_shareButton, ButtonKind.Primary);
        _shareButton.Click += async (_, _) => await StartShareAsync();

        _stopButton.Text = "Stop Sharing";
        _stopButton.Width = 120;
        _stopButton.Height = 34;
        _stopButton.Enabled = false;
        StyleButton(_stopButton, ButtonKind.Danger);
        _stopButton.Click += (_, _) => StopShare();

        _refreshButton.Text = "Refresh";
        _refreshButton.Width = 95;
        _refreshButton.Height = 34;
        StyleButton(_refreshButton, ButtonKind.Secondary);
        _refreshButton.Click += (_, _) => RefreshFiles();

        _select50Button.Text = "First 50";
        _select50Button.Width = 85;
        _select50Button.Height = 34;
        StyleButton(_select50Button, ButtonKind.Secondary);
        _select50Button.Click += (_, _) => SelectFirstVisibleFiles(50);

        _select100Button.Text = "First 100";
        _select100Button.Width = 95;
        _select100Button.Height = 34;
        StyleButton(_select100Button, ButtonKind.Secondary);
        _select100Button.Click += (_, _) => SelectFirstVisibleFiles(100);

        _selectAllButton.Text = "All";
        _selectAllButton.Width = 95;
        _selectAllButton.Height = 34;
        StyleButton(_selectAllButton, ButtonKind.Secondary);
        _selectAllButton.Click += (_, _) => SetAllChecked(true);

        _clearButton.Text = "Clear";
        _clearButton.Width = 85;
        _clearButton.Height = 34;
        StyleButton(_clearButton, ButtonKind.Secondary);
        _clearButton.Click += (_, _) => SetAllChecked(false);

        _openBackupButton.Text = "Open Backup";
        _openBackupButton.Width = 120;
        _openBackupButton.Height = 34;
        StyleButton(_openBackupButton, ButtonKind.Secondary);
        _openBackupButton.Click += (_, _) => OpenTransferBackupFolder();

        _restoreBackupButton.Text = "Restore Backup";
        _restoreBackupButton.Width = 130;
        _restoreBackupButton.Height = 34;
        StyleButton(_restoreBackupButton, ButtonKind.Secondary);
        _restoreBackupButton.Click += async (_, _) => await RestoreTransferBackupAsync();

        _purgeBackupButton.Text = "Purge Old Backups";
        _purgeBackupButton.Width = 145;
        _purgeBackupButton.Height = 34;
        StyleButton(_purgeBackupButton, ButtonKind.Secondary);
        _purgeBackupButton.Click += async (_, _) => await PurgeOldTransferBackupsAsync();

        var closeButton = new Button { Text = "Close", Width = 95, Height = 34 };
        StyleButton(closeButton, ButtonKind.Secondary);
        closeButton.Click += (_, _) => Close();

        buttons.Controls.AddRange([_shareButton, _stopButton, _refreshButton, _select50Button, _select100Button, _selectAllButton, _clearButton, _openBackupButton, _restoreBackupButton, _purgeBackupButton, closeButton]);
    }

    private void CenterQrBox(Control host)
    {
        _qrBox.Left = Math.Max(0, (host.ClientSize.Width - _qrBox.Width) / 2);
        _qrBox.Top = Math.Max(0, (host.ClientSize.Height - _qrBox.Height) / 2);
    }

    private void RefreshFiles(bool preserveChecked = true)
    {
        QueueFileScan(preserveChecked, force: true);
    }

    private void StartOutputWatcher()
    {
        if (_outputWatcher is not null || !Directory.Exists(_outputRoot))
        {
            return;
        }

        try
        {
            _outputWatcher = new FileSystemWatcher(_outputRoot)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName
                    | NotifyFilters.DirectoryName
                    | NotifyFilters.LastWrite
                    | NotifyFilters.Size
            };

            _outputWatcher.Created += OutputWatcherChanged;
            _outputWatcher.Changed += OutputWatcherChanged;
            _outputWatcher.Deleted += OutputWatcherChanged;
            _outputWatcher.Renamed += OutputWatcherChanged;
            _outputWatcher.Error += (_, _) =>
            {
                _outputWatcher?.Dispose();
                _outputWatcher = null;
            };
            _outputWatcher.EnableRaisingEvents = true;
        }
        catch (Exception ex)
        {
            _outputWatcher?.Dispose();
            _outputWatcher = null;
            _log($"Phone transfer file watcher unavailable; using fallback refresh. {ex.Message}");
        }
    }

    private void OutputWatcherChanged(object sender, FileSystemEventArgs e)
    {
        if (IsDisposed || Disposing || _server is not null || IsTransferBackupPath(e.FullPath))
        {
            return;
        }

        try
        {
            BeginInvoke(() =>
            {
                _watcherDebounceTimer.Stop();
                _watcherDebounceTimer.Start();
            });
        }
        catch (InvalidOperationException)
        {
            // The form may be closing while a file event is being delivered.
        }
    }

    private void QueueFileScan(bool preserveChecked, bool force)
    {
        if (_isFileScanRunning)
        {
            _runQueuedFileScan = true;
            _queuedFileScanForce |= force;
            _queuedFileScanPreserveChecked &= preserveChecked;
            return;
        }

        _isFileScanRunning = true;
        if (force)
        {
            _summaryLabel.Text = "Scanning completed audio files...";
        }

        _ = Task.Run(ScanReadyFiles)
            .ContinueWith(task =>
            {
                if (IsDisposed || Disposing)
                {
                    return;
                }

                try
                {
                    BeginInvoke(() => CompleteFileScan(task, preserveChecked, force));
                }
                catch (InvalidOperationException)
                {
                    // The window may have closed while the background scan finished.
                }
            }, TaskScheduler.Default);
    }

    private FileScanResult ScanReadyFiles()
    {
        if (!Directory.Exists(_outputRoot))
        {
            return new FileScanResult(false, [], "<missing>", null);
        }

        try
        {
            var files = Directory
                .EnumerateFiles(_outputRoot, "*", SearchOption.AllDirectories)
                .Where(path => AudioExtensions.Contains(Path.GetExtension(path)))
                .Where(path => !IsTransferBackupPath(path))
                .Where(IsTransferReadyFile)
                .Select(CreateTransferFileItem)
                .OrderBy(item => item.TitleName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return new FileScanResult(true, files, BuildReadyFileSnapshot(files), null);
        }
        catch (Exception ex)
        {
            return new FileScanResult(true, [], $"<error:{ex.GetType().Name}:{ex.Message}>", ex.Message);
        }
    }

    private void CompleteFileScan(Task<FileScanResult> task, bool preserveChecked, bool force)
    {
        _isFileScanRunning = false;

        if (task.IsFaulted)
        {
            _summaryLabel.Text = $"Could not scan audio files: {task.Exception?.GetBaseException().Message}";
            UpdateBackupStatus();
            StartQueuedFileScanIfNeeded();
            return;
        }

        var result = task.Result;
        if (!force && string.Equals(result.Snapshot, _readyFileSnapshot, StringComparison.Ordinal))
        {
            UpdateBackupStatus();
            StartQueuedFileScanIfNeeded();
            return;
        }

        ApplyFileScanResult(result, preserveChecked);
        UpdateBackupStatus();
        StartQueuedFileScanIfNeeded();
    }

    private void StartQueuedFileScanIfNeeded()
    {
        if (!_runQueuedFileScan)
        {
            return;
        }

        var force = _queuedFileScanForce;
        var preserveChecked = _queuedFileScanPreserveChecked;
        _runQueuedFileScan = false;
        _queuedFileScanForce = false;
        _queuedFileScanPreserveChecked = true;
        QueueFileScan(preserveChecked, force);
    }

    private void ApplyFileScanResult(FileScanResult result, bool preserveChecked)
    {
        var checkedPaths = preserveChecked
            ? GetCheckedFilePaths()
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var previousTitleKey = (_titleBox.SelectedItem as TransferTitleOption)?.Key;

        _readyFileSnapshot = result.Snapshot;
        _allFiles = result.Files;

        if (!result.OutputExists)
        {
            UpdateTitleOptions([], null);
            PatchFileList([], checkedPaths);
            _summaryLabel.Text = $"Output folder does not exist: {_outputRoot}";
            _titleBox.Enabled = false;
            return;
        }

        if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
        {
            _summaryLabel.Text = $"Could not scan audio files: {result.ErrorMessage}";
            return;
        }

        var titleOptions = _allFiles
            .GroupBy(file => file.TitleKey, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var first = group.First();
                return new TransferTitleOption(first.TitleKey, first.TitleName, group.Count());
            })
            .OrderBy(option => option.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        UpdateTitleOptions(titleOptions, previousTitleKey);
        ShowFilesForSelectedTitle(checkedPaths);
        ApplyPendingAutoSelection();
    }

    private void UpdateTitleOptions(IReadOnlyList<TransferTitleOption> titleOptions, string? preferredTitleKey)
    {
        var existingOptions = _titleBox.Items
            .OfType<TransferTitleOption>()
            .ToList();
        var optionsChanged = existingOptions.Count != titleOptions.Count
            || existingOptions.Zip(titleOptions).Any(pair => pair.First != pair.Second);

        _titleBox.SelectedIndexChanged -= TitleBoxSelectedIndexChanged;
        try
        {
            _titleBox.BeginUpdate();
            try
            {
                if (optionsChanged)
                {
                    _titleBox.Items.Clear();
                    foreach (var titleOption in titleOptions)
                    {
                        _titleBox.Items.Add(titleOption);
                    }
                }

                _titleBox.Enabled = titleOptions.Count > 0 && _server is null;
                if (titleOptions.Count == 0)
                {
                    _titleBox.SelectedIndex = -1;
                    return;
                }

                var selectedIndex = preferredTitleKey is null
                    ? Math.Max(0, _titleBox.SelectedIndex)
                    : FindTitleOptionIndex(titleOptions, preferredTitleKey);
                if (selectedIndex < 0 || selectedIndex >= titleOptions.Count)
                {
                    selectedIndex = 0;
                }

                if (_titleBox.SelectedIndex != selectedIndex)
                {
                    _titleBox.SelectedIndex = selectedIndex;
                }
            }
            finally
            {
                _titleBox.EndUpdate();
            }
        }
        finally
        {
            _titleBox.SelectedIndexChanged += TitleBoxSelectedIndexChanged;
        }
    }

    private static int FindTitleOptionIndex(IReadOnlyList<TransferTitleOption> titleOptions, string titleKey)
    {
        for (var index = 0; index < titleOptions.Count; index++)
        {
            if (string.Equals(titleOptions[index].Key, titleKey, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        return -1;
    }

    private void TitleBoxSelectedIndexChanged(object? sender, EventArgs e)
    {
        ShowFilesForSelectedTitle();
    }

    private TransferFileItem CreateTransferFileItem(string path)
    {
        var relativePath = GetRelativeDisplayPath(path);
        var parts = relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var hasTitleFolder = parts.Length > 1;
        var titleKey = hasTitleFolder ? parts[0] : string.Empty;
        var titleName = hasTitleFolder ? HumanizeTitle(titleKey) : "Files in output folder";
        var fileDisplayName = hasTitleFolder
            ? Path.Combine(parts.Skip(1).ToArray())
            : relativePath;
        var fileInfo = new FileInfo(path);

        return new TransferFileItem(path, titleKey, titleName, fileDisplayName, fileInfo.Length, File.GetLastWriteTime(path));
    }

    private void ShowFilesForSelectedTitle(ISet<string>? checkedPaths = null)
    {
        var effectiveCheckedPaths = checkedPaths ?? GetCheckedFilePaths();

        var selectedTitle = _titleBox.SelectedItem as TransferTitleOption;
        if (selectedTitle is null)
        {
            PatchFileList([], effectiveCheckedPaths);
            _summaryLabel.Text = _allFiles.Count == 0
            ? $"No audio files found under {_outputRoot}."
                : "Select a title to show its files.";
            return;
        }

        var visibleFiles = _allFiles
            .Where(file => string.Equals(file.TitleKey, selectedTitle.Key, StringComparison.OrdinalIgnoreCase))
            .Where(file => File.Exists(file.FullPath))
            .Where(file => IsTransferReadyFile(file.FullPath))
            .OrderBy(file => file.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        PatchFileList(visibleFiles, effectiveCheckedPaths);
        UpdateSelectedCountSummary();
    }

    private HashSet<string> GetCheckedFilePaths()
    {
        return _fileList.CheckedItems
            .OfType<TransferFileItem>()
            .Select(item => item.FullPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private void PatchFileList(IReadOnlyList<TransferFileItem> desiredFiles, ISet<string> checkedPaths)
    {
        _fileList.BeginUpdate();
        try
        {
            for (var desiredIndex = 0; desiredIndex < desiredFiles.Count; desiredIndex++)
            {
                var desiredFile = desiredFiles[desiredIndex];
                if (desiredIndex < _fileList.Items.Count
                    && _fileList.Items[desiredIndex] is TransferFileItem currentFile
                    && string.Equals(currentFile.FullPath, desiredFile.FullPath, StringComparison.OrdinalIgnoreCase))
                {
                    if (currentFile != desiredFile)
                    {
                        var isChecked = _fileList.GetItemChecked(desiredIndex);
                        _fileList.Items.RemoveAt(desiredIndex);
                        _fileList.Items.Insert(desiredIndex, desiredFile);
                        _fileList.SetItemChecked(desiredIndex, isChecked || checkedPaths.Contains(desiredFile.FullPath));
                    }
                    else if (_fileList.GetItemChecked(desiredIndex) != checkedPaths.Contains(desiredFile.FullPath))
                    {
                        _fileList.SetItemChecked(desiredIndex, checkedPaths.Contains(desiredFile.FullPath));
                    }

                    continue;
                }

                var existingIndex = FindFileListIndex(desiredFile.FullPath, desiredIndex + 1);
                var shouldCheck = checkedPaths.Contains(desiredFile.FullPath);
                if (existingIndex >= 0)
                {
                    shouldCheck |= _fileList.GetItemChecked(existingIndex);
                    _fileList.Items.RemoveAt(existingIndex);
                }

                _fileList.Items.Insert(desiredIndex, desiredFile);
                _fileList.SetItemChecked(desiredIndex, shouldCheck);
            }

            while (_fileList.Items.Count > desiredFiles.Count)
            {
                _fileList.Items.RemoveAt(_fileList.Items.Count - 1);
            }
        }
        finally
        {
            _fileList.EndUpdate();
        }
    }

    private int FindFileListIndex(string fullPath, int startIndex)
    {
        for (var index = Math.Max(0, startIndex); index < _fileList.Items.Count; index++)
        {
            if (_fileList.Items[index] is TransferFileItem file
                && string.Equals(file.FullPath, fullPath, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        return -1;
    }

    private string GetRelativeDisplayPath(string path)
    {
        try
        {
            return Path.GetRelativePath(_outputRoot, path);
        }
        catch
        {
            return Path.GetFileName(path);
        }
    }

    private static string HumanizeTitle(string title)
    {
        var normalized = Regex.Replace(title, @"[-_]+", " ").Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return "Untitled";
        }

        return string.Join(
            " ",
            normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(word => word.Length == 1
                    ? word.ToUpperInvariant()
                    : char.ToUpperInvariant(word[0]) + word[1..]));
    }

    private void SetAllChecked(bool isChecked)
    {
        _isBulkSelectionChanging = true;
        try
        {
            for (var index = 0; index < _fileList.Items.Count; index++)
            {
                _fileList.SetItemChecked(index, isChecked);
            }
        }
        finally
        {
            _isBulkSelectionChanging = false;
        }

        _lastBulkSelectCount = isChecked ? _fileList.Items.Count : null;
        UpdateSelectedCountSummary();
    }

    private void SelectFirstVisibleFiles(int count)
    {
        _isBulkSelectionChanging = true;
        _fileList.BeginUpdate();
        try
        {
            for (var index = 0; index < _fileList.Items.Count; index++)
            {
                _fileList.SetItemChecked(index, index < count);
            }
        }
        finally
        {
            _fileList.EndUpdate();
            _isBulkSelectionChanging = false;
        }

        _lastBulkSelectCount = count;
        UpdateSelectedCountSummary();
    }

    private void UpdateSelectedCountSummary()
    {
        if (_titleBox.SelectedItem is not TransferTitleOption selectedTitle)
        {
            return;
        }

        _summaryLabel.Text = $"{selectedTitle.DisplayName}: {_fileList.Items.Count} audio file(s), {_fileList.CheckedItems.Count} selected.";
    }

    private void ApplyPendingAutoSelection()
    {
        if (!_pendingAutoSelectCount.HasValue || string.IsNullOrWhiteSpace(_pendingAutoSelectTitleKey))
        {
            return;
        }

        var titleIndex = FindTitleOptionIndex(
            _titleBox.Items.OfType<TransferTitleOption>().ToList(),
            _pendingAutoSelectTitleKey);
        if (titleIndex < 0)
        {
            _pendingAutoSelectCount = null;
            _pendingAutoSelectTitleKey = null;
            return;
        }

        if (_titleBox.SelectedIndex != titleIndex)
        {
            _titleBox.SelectedIndex = titleIndex;
        }

        var count = _pendingAutoSelectCount.Value;
        _pendingAutoSelectCount = null;
        _pendingAutoSelectTitleKey = null;
        SelectFirstVisibleFiles(count);
    }

    private void OpenTransferBackupFolder()
    {
        var backupRoot = GetTransferBackupRoot();
        Directory.CreateDirectory(backupRoot);
        NormalizeTransferBackupBatchNames(backupRoot);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = backupRoot,
            UseShellExecute = true
        });
    }

    private async Task RestoreTransferBackupAsync()
    {
        if (_server is not null)
        {
            MessageBox.Show("Stop the active transfer before restoring backup files.", "Transfer Active", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var backupRoot = GetTransferBackupRoot();
        if (!Directory.Exists(backupRoot) || !HasTransferBackupFiles())
        {
            MessageBox.Show("There are no transfer backup files to restore.", "Backup Empty", MessageBoxButtons.OK, MessageBoxIcon.Information);
            UpdateBackupStatus();
            return;
        }

        NormalizeTransferBackupBatchNames(backupRoot);
        using var dialog = new FolderBrowserDialog
        {
            Description = "Choose a transfer backup batch folder to restore. Choose the backup root to restore every batch.",
            SelectedPath = backupRoot
        };

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        List<BackupRestoreFile> restoreFiles;
        try
        {
            restoreFiles = GetBackupRestoreFiles(backupRoot, dialog.SelectedPath);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Invalid Backup Folder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (restoreFiles.Count == 0)
        {
            MessageBox.Show("The selected backup folder does not contain audio files.", "Nothing To Restore", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var confirmation = MessageBox.Show(
            $"Restore {restoreFiles.Count} file(s), {FormatBytes(restoreFiles.Sum(file => file.Length))}, back into the output folder?\n\nExisting files will not be overwritten; restored duplicates get a suffix.",
            "Restore Backup Files",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);
        if (confirmation != DialogResult.Yes)
        {
            return;
        }

        _isBackupActionRunning = true;
        SetBackupButtonsEnabled(false);
        _statusLabel.Text = "Restoring backup files...";

        try
        {
            var result = await Task.Run(() => RestoreBackupFiles(backupRoot, restoreFiles));
            RefreshFiles(preserveChecked: false);
            UpdateBackupStatus();

            _statusLabel.Text = $"Restored {result.RestoredCount} backup file(s).";
            _log($"Phone transfer backup restore completed: {result.RestoredCount} file(s) restored.");

            if (result.Failures.Count > 0)
            {
                MessageBox.Show(
                    string.Join(Environment.NewLine, result.Failures.Take(20)),
                    "Some Backup Files Were Not Restored",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }
        catch (Exception ex)
        {
            _statusLabel.Text = "Could not restore backup files.";
            MessageBox.Show(ex.Message, "Restore Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _isBackupActionRunning = false;
            UpdateBackupStatus();
        }
    }

    private async Task PurgeOldTransferBackupsAsync()
    {
        if (_server is not null)
        {
            MessageBox.Show("Stop the active transfer before purging backup files.", "Transfer Active", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var backupRoot = GetTransferBackupRoot();
        if (!Directory.Exists(backupRoot) || !HasTransferBackupFiles())
        {
            MessageBox.Show("There are no transfer backup files to purge.", "Backup Empty", MessageBoxButtons.OK, MessageBoxIcon.Information);
            UpdateBackupStatus();
            return;
        }

        NormalizeTransferBackupBatchNames(backupRoot);
        var cutoff = DateTime.Now.AddDays(-30);
        var oldBatches = await Task.Run(() => GetOldBackupBatches(backupRoot, cutoff));
        if (oldBatches.Count == 0)
        {
            MessageBox.Show("No backup batches are older than 30 days.", "Nothing To Purge", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var fileCount = oldBatches.Sum(batch => batch.FileCount);
        var totalBytes = oldBatches.Sum(batch => batch.TotalBytes);
        var confirmation = MessageBox.Show(
            $"Permanently delete {oldBatches.Count} backup batch(es) older than 30 days?\n\nThis removes {fileCount} file(s), {FormatBytes(totalBytes)}, from {TransferBackupFolderName}.",
            "Purge Old Backup Files",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);
        if (confirmation != DialogResult.Yes)
        {
            return;
        }

        _isBackupActionRunning = true;
        SetBackupButtonsEnabled(false);
        _statusLabel.Text = "Purging old backup batches...";

        try
        {
            var result = await Task.Run(() => PurgeBackupBatches(backupRoot, oldBatches));
            UpdateBackupStatus();

            _statusLabel.Text = $"Purged {result.PurgedCount} old backup batch(es).";
            _log($"Phone transfer backup purge completed: {result.PurgedCount} batch(es), {result.FileCount} file(s), {FormatBytes(result.TotalBytes)}.");

            if (result.Failures.Count > 0)
            {
                MessageBox.Show(
                    string.Join(Environment.NewLine, result.Failures.Take(20)),
                    "Some Backup Batches Were Not Purged",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }
        catch (Exception ex)
        {
            _statusLabel.Text = "Could not purge backup files.";
            MessageBox.Show(ex.Message, "Purge Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _isBackupActionRunning = false;
            UpdateBackupStatus();
        }
    }

    private void UpdateBackupStatus()
    {
        var summary = GetTransferBackupSummary();
        if (!string.IsNullOrWhiteSpace(summary.ErrorMessage))
        {
            _backupStatusLabel.Text = $"Backup: could not scan ({summary.ErrorMessage})";
            SetBackupButtonsEnabled(false);
            return;
        }

        _backupStatusLabel.Text = summary.FileCount == 0
            ? "Backup: empty"
            : $"Backup: {summary.FileCount} file(s), {FormatBytes(summary.TotalBytes)} in {summary.BatchCount} batch(es).";

        SetBackupButtonsEnabled(_server is null && !_isBackupActionRunning && summary.FileCount > 0);
    }

    private void SetBackupButtonsEnabled(bool enabled)
    {
        _restoreBackupButton.Enabled = enabled;
        _purgeBackupButton.Enabled = enabled;
    }

    private bool HasTransferBackupFiles()
    {
        try
        {
            var backupRoot = GetTransferBackupRoot();
            return Directory.Exists(backupRoot)
                && NormalizeTransferBackupBatchNames(backupRoot)
                && Directory.EnumerateFiles(backupRoot, "*", SearchOption.AllDirectories).Any();
        }
        catch
        {
            return false;
        }
    }

    private BackupSummary GetTransferBackupSummary()
    {
        var backupRoot = GetTransferBackupRoot();
        if (!Directory.Exists(backupRoot))
        {
            return new BackupSummary(0, 0, 0, null);
        }

        try
        {
            NormalizeTransferBackupBatchNames(backupRoot);

            var fileCount = 0;
            long totalBytes = 0;

            foreach (var file in Directory.EnumerateFiles(backupRoot, "*", SearchOption.AllDirectories))
            {
                fileCount++;
                totalBytes += GetFileLength(file);
            }

            var batchCount = Directory.EnumerateDirectories(backupRoot).Count();
            return new BackupSummary(fileCount, totalBytes, batchCount, null);
        }
        catch (Exception ex)
        {
            return new BackupSummary(0, 0, 0, ex.Message);
        }
    }

    private List<BackupRestoreFile> GetBackupRestoreFiles(string backupRoot, string selectedPath)
    {
        if (!Directory.Exists(selectedPath))
        {
            throw new DirectoryNotFoundException("The selected backup folder does not exist.");
        }

        if (!IsPathWithinDirectory(backupRoot, selectedPath))
        {
            throw new InvalidOperationException($"Choose a folder inside {TransferBackupFolderName}.");
        }

        return GetSelectedBackupBatchRoots(backupRoot, selectedPath)
            .SelectMany(batchRoot => Directory
                .EnumerateFiles(batchRoot, "*", SearchOption.AllDirectories)
                .Where(path => AudioExtensions.Contains(Path.GetExtension(path)))
                .Select(path => new BackupRestoreFile(
                    path,
                    batchRoot,
                    Path.GetRelativePath(batchRoot, path),
                    GetFileLength(path))))
            .Where(file => file.Length > 0)
            .OrderBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<string> GetSelectedBackupBatchRoots(string backupRoot, string selectedPath)
    {
        if (IsSameDirectory(backupRoot, selectedPath))
        {
            return Directory.EnumerateDirectories(backupRoot)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        var relativePath = Path.GetRelativePath(backupRoot, selectedPath);
        var firstSegment = relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
        var batchRoot = Path.Combine(backupRoot, firstSegment);
        return Directory.Exists(batchRoot) ? [batchRoot] : [];
    }

    private BackupRestoreResult RestoreBackupFiles(string backupRoot, IReadOnlyList<BackupRestoreFile> restoreFiles)
    {
        var failures = new List<string>();
        var restoredCount = 0;

        foreach (var restoreFile in restoreFiles)
        {
            try
            {
                if (!IsPathWithinDirectory(backupRoot, restoreFile.SourcePath))
                {
                    failures.Add($"{restoreFile.RelativePath}: source is outside the backup folder.");
                    continue;
                }

                if (restoreFile.RelativePath.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(restoreFile.RelativePath))
                {
                    failures.Add($"{restoreFile.RelativePath}: invalid restore path.");
                    continue;
                }

                var destinationPath = GetUniqueDestinationPath(Path.Combine(_outputRoot, restoreFile.RelativePath));
                if (!IsPathWithinDirectory(_outputRoot, destinationPath) || IsPathWithinDirectory(backupRoot, destinationPath))
                {
                    failures.Add($"{restoreFile.RelativePath}: destination is not allowed.");
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destinationPath) ?? _outputRoot);
                File.Move(restoreFile.SourcePath, destinationPath);
                restoredCount++;

                RemoveEmptyParentDirectories(Path.GetDirectoryName(restoreFile.SourcePath), backupRoot);
            }
            catch (Exception ex)
            {
                failures.Add($"{restoreFile.RelativePath}: {ex.Message}");
            }
        }

        return new BackupRestoreResult(restoredCount, failures);
    }

    private static List<BackupBatchInfo> GetOldBackupBatches(string backupRoot, DateTime cutoff)
    {
        if (!Directory.Exists(backupRoot))
        {
            return [];
        }

        var batches = new List<BackupBatchInfo>();
        NormalizeTransferBackupBatchNames(backupRoot);

        foreach (var batchPath in Directory.EnumerateDirectories(backupRoot))
        {
            if (!IsPathWithinDirectory(backupRoot, batchPath) || IsSameDirectory(backupRoot, batchPath))
            {
                continue;
            }

            var batchTime = GetBackupBatchTime(batchPath);
            if (batchTime >= cutoff)
            {
                continue;
            }

            var fileCount = 0;
            long totalBytes = 0;
            foreach (var file in Directory.EnumerateFiles(batchPath, "*", SearchOption.AllDirectories))
            {
                fileCount++;
                totalBytes += GetFileLength(file);
            }

            batches.Add(new BackupBatchInfo(batchPath, batchTime, fileCount, totalBytes));
        }

        return batches
            .OrderBy(batch => batch.BatchTime)
            .ToList();
    }

    private static BackupPurgeResult PurgeBackupBatches(string backupRoot, IReadOnlyList<BackupBatchInfo> batches)
    {
        var failures = new List<string>();
        var purgedCount = 0;
        var fileCount = 0;
        long totalBytes = 0;

        foreach (var batch in batches)
        {
            try
            {
                if (!IsPathWithinDirectory(backupRoot, batch.Path) || IsSameDirectory(backupRoot, batch.Path))
                {
                    failures.Add($"{Path.GetFileName(batch.Path)}: path is outside the backup folder.");
                    continue;
                }

                if (Directory.Exists(batch.Path))
                {
                    Directory.Delete(batch.Path, recursive: true);
                    purgedCount++;
                    fileCount += batch.FileCount;
                    totalBytes += batch.TotalBytes;
                }
            }
            catch (Exception ex)
            {
                failures.Add($"{Path.GetFileName(batch.Path)}: {ex.Message}");
            }
        }

        return new BackupPurgeResult(purgedCount, fileCount, totalBytes, failures);
    }

    private static DateTime GetBackupBatchTime(string batchPath)
    {
        var folderName = Path.GetFileName(batchPath);
        var timestampMatch = Regex.Match(
            folderName,
            @"(?<timestamp>\d{8}_\d{6})(?:$|\D)",
            RegexOptions.CultureInvariant);
        var timestamp = timestampMatch.Success
            ? timestampMatch.Groups["timestamp"].Value
            : folderName;

        return DateTime.TryParseExact(
            timestamp,
            BackupBatchTimestampFormat,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal,
            out var parsed)
            ? parsed
            : Directory.GetLastWriteTime(batchPath);
    }

    private static string BuildBackupBatchFolderName(string backupTitle, DateTime batchTime)
    {
        var safeTitle = SanitizePathSegment(backupTitle);
        return $"{safeTitle} - {batchTime.ToString(BackupBatchTimestampFormat, CultureInfo.InvariantCulture)}";
    }

    private static string SanitizePathSegment(string value)
    {
        var invalidCharacters = Regex.Escape(new string(Path.GetInvalidFileNameChars()));
        var cleaned = Regex.Replace(value ?? string.Empty, $"[{invalidCharacters}]+", " ");
        cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim(' ', '.');

        if (cleaned.Length > 80)
        {
            cleaned = cleaned[..80].Trim(' ', '.');
        }

        return string.IsNullOrWhiteSpace(cleaned) ? "Audio Files" : cleaned;
    }

    private static bool NormalizeTransferBackupBatchNames(string backupRoot)
    {
        if (!Directory.Exists(backupRoot))
        {
            return false;
        }

        try
        {
            foreach (var batchPath in Directory.EnumerateDirectories(backupRoot).ToList())
            {
                try
                {
                    var folderName = Path.GetFileName(batchPath);
                    if (!IsTimestampOnlyBackupBatchName(folderName) || !TryInferBackupBatchTitle(batchPath, out var backupTitle))
                    {
                        continue;
                    }

                    var targetName = BuildBackupBatchFolderName(backupTitle, GetBackupBatchTime(batchPath));
                    var targetPath = GetUniqueDirectoryPath(Path.Combine(backupRoot, targetName));
                    if (!IsPathWithinDirectory(backupRoot, targetPath) || IsSameDirectory(batchPath, targetPath))
                    {
                        continue;
                    }

                    Directory.Move(batchPath, targetPath);
                }
                catch
                {
                    // Best-effort readability upgrade; backup scanning should continue if a folder is locked.
                }
            }
        }
        catch
        {
            return true;
        }

        return true;
    }

    private static bool IsTimestampOnlyBackupBatchName(string folderName)
    {
        return DateTime.TryParseExact(
            folderName,
            BackupBatchTimestampFormat,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal,
            out _);
    }

    private static bool TryInferBackupBatchTitle(string batchPath, out string backupTitle)
    {
        backupTitle = string.Empty;

        try
        {
            var titleKey = Directory
                .EnumerateFiles(batchPath, "*", SearchOption.AllDirectories)
                .Where(path => AudioExtensions.Contains(Path.GetExtension(path)))
                .Select(path =>
                {
                    var relativePath = Path.GetRelativePath(batchPath, path);
                    var parts = relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    return parts.Length > 1 ? parts[0] : string.Empty;
                })
                .GroupBy(key => key, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(group => group.Count())
                .ThenBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.Key)
                .FirstOrDefault();

            if (titleKey is null)
            {
                return false;
            }

            backupTitle = string.IsNullOrWhiteSpace(titleKey)
                ? "Files in output folder"
                : HumanizeTitle(titleKey);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string GetUniqueDirectoryPath(string directoryPath)
    {
        if (!Directory.Exists(directoryPath) && !File.Exists(directoryPath))
        {
            return directoryPath;
        }

        for (var suffix = 2; suffix < 10000; suffix++)
        {
            var candidate = $"{directoryPath}-{suffix}";
            if (!Directory.Exists(candidate) && !File.Exists(candidate))
            {
                return candidate;
            }
        }

        return $"{directoryPath}-{Guid.NewGuid():N}";
    }

    private static long GetFileLength(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch
        {
            return 0;
        }
    }

    private static void RemoveEmptyParentDirectories(string? startDirectory, string stopDirectory)
    {
        if (string.IsNullOrWhiteSpace(startDirectory))
        {
            return;
        }

        var current = Path.GetFullPath(startDirectory);
        while (IsPathWithinDirectory(stopDirectory, current) && !IsSameDirectory(stopDirectory, current))
        {
            try
            {
                if (Directory.EnumerateFileSystemEntries(current).Any())
                {
                    return;
                }

                Directory.Delete(current);
                var parent = Directory.GetParent(current);
                if (parent is null)
                {
                    return;
                }

                current = parent.FullName;
            }
            catch
            {
                return;
            }
        }
    }

    private static bool IsPathWithinDirectory(string directory, string path)
    {
        var normalizedDirectory = NormalizeDirectoryPath(directory);
        var normalizedPath = Directory.Exists(path)
            ? NormalizeDirectoryPath(path)
            : Path.GetFullPath(path);
        return normalizedPath.StartsWith(normalizedDirectory, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSameDirectory(string left, string right)
    {
        var normalizedLeft = NormalizeDirectoryPath(left);
        var normalizedRight = NormalizeDirectoryPath(right);
        return string.Equals(normalizedLeft, normalizedRight, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeDirectoryPath(string path)
    {
        return Path.GetFullPath(path)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
    }

    private string GetTransferBackupRoot()
    {
        return Path.Combine(_outputRoot, TransferBackupFolderName);
    }

    private bool IsTransferBackupPath(string path)
    {
        try
        {
            var relativePath = Path.GetRelativePath(_outputRoot, path);
            var firstSegment = relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
            return string.Equals(firstSegment, TransferBackupFolderName, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsTransferReadyFile(string path)
    {
        try
        {
            var fileInfo = new FileInfo(path);
            if (!fileInfo.Exists || fileInfo.Length < 4096)
            {
                return false;
            }

            if (DateTime.Now - fileInfo.LastWriteTime < TimeSpan.FromSeconds(3))
            {
                return false;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return stream.Length == fileInfo.Length;
        }
        catch
        {
            return false;
        }
    }

    private static string BuildReadyFileSnapshot(IEnumerable<TransferFileItem> files)
    {
        return BuildReadyFileSnapshot(files.Select(file =>
            new TransferFileSnapshot(file.FullPath, file.Length, file.LastWriteTime.ToUniversalTime().Ticks)));
    }

    private static string BuildReadyFileSnapshot(IEnumerable<TransferFileSnapshot> files)
    {
        return string.Join(
            "\n",
            files
                .OrderBy(file => file.FullPath, StringComparer.OrdinalIgnoreCase)
                .Select(file => $"{file.FullPath}|{file.Length}|{file.LastWriteTimeUtcTicks}"));
    }

    private async Task StartShareAsync()
    {
        if (_server is not null)
        {
            MessageBox.Show("Stop the current transfer before starting another one.", "Transfer Active", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var selectedItems = _fileList.CheckedItems
            .OfType<TransferFileItem>()
            .Where(item => File.Exists(item.FullPath))
            .Where(item => IsTransferReadyFile(item.FullPath))
            .DistinctBy(item => item.FullPath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (selectedItems.Count == 0)
        {
            MessageBox.Show("Select at least one audio file.", "No Files Selected", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var confirmation = MessageBox.Show(
            $"After a successful phone download, {selectedItems.Count} selected original file(s) will be moved into {TransferBackupFolderName}. Continue?",
            "Move After Transfer",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);
        if (confirmation != DialogResult.Yes)
        {
            return;
        }

        try
        {
            ProgramStorageBudget.EnsureWithinBudget(
                _outputRoot,
                selectedItems.Sum(item => item.Length),
                "create phone transfer ZIP container");

            SetTransferControls(active: true);
            var selectedTitle = _titleBox.SelectedItem as TransferTitleOption;
            var archiveTitle = selectedTitle?.DisplayName ?? "Audio Files";
            var bulkSelectCount = _lastBulkSelectCount.HasValue && selectedItems.Count <= _lastBulkSelectCount.Value
                ? _lastBulkSelectCount
                : null;
            _activePayload = CreatePayload(selectedItems, archiveTitle, selectedTitle?.Key, bulkSelectCount);
            var token = CreateToken();
            var ipAddress = GetLocalIPv4Address();
            _server = TransferServer.Start(_activePayload, token, ipAddress, _outputRoot, HandleTransferFinished);
            var url = $"http://{ipAddress}:{_server.Port}/{token}/";
            _server.SetDisplayUrl(url);
            _urlBox.Text = url;
            SetQrCode(url);
            _shareTimeoutTimer.Start();
            _statusLabel.Text = $"Sharing {selectedItems.Count} file(s) as one ZIP container. Originals will move to backup after download.";
            _log($"Phone transfer ready on private address {ipAddress}: {url}");
            await Task.CompletedTask;
        }
        catch (Exception ex)
        {
            StopShare();
            MessageBox.Show(ex.Message, "Failed to Start Transfer", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private TransferPayload CreatePayload(IReadOnlyList<TransferFileItem> sourceFiles, string archiveTitle, string? titleKey, int? bulkSelectCount)
    {
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = sourceFiles
            .Select((sourceFile, index) =>
            {
                var downloadName = GetUniqueDownloadName(sourceFile.FullPath, index, usedNames);
                return new TransferDownload(CreateToken(), sourceFile.FullPath, sourceFile.DisplayName, downloadName, sourceFile.Length);
            })
            .ToList();

        return new TransferPayload(files, GetArchiveDownloadName(archiveTitle), titleKey, bulkSelectCount, archiveTitle);
    }

    private static string GetArchiveDownloadName(string archiveTitle)
    {
        var cleaned = Regex.Replace(archiveTitle, @"[<>:""/\\|?*\x00-\x1F]+", " ").Trim();
        cleaned = Regex.Replace(cleaned, @"\s+", " ");
        return string.IsNullOrWhiteSpace(cleaned) ? "audio-files.zip" : $"{cleaned}.zip";
    }

    private static string GetUniqueDownloadName(string sourceFile, int index, HashSet<string> usedNames)
    {
        var fileName = Path.GetFileName(sourceFile);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            fileName = $"audio-{index + 1}{Path.GetExtension(sourceFile)}";
        }

        var unique = fileName;
        var suffix = 2;
        while (!usedNames.Add(unique))
        {
            var nameWithoutExtension = Path.GetFileNameWithoutExtension(fileName);
            var extension = Path.GetExtension(fileName);
            unique = $"{nameWithoutExtension}-{suffix}{extension}";
            suffix++;
        }

        return unique;
    }

    private void HandleTransferFinished(TransferResult result)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => HandleTransferFinished(result));
            return;
        }

        var payload = _activePayload;

        if (!result.Success || payload is null || result.Files.Count == 0)
        {
            _statusLabel.Text = $"Transfer did not finish: {result.Message}";
            _log($"Phone transfer did not finish: {result.Message}");
            return;
        }

        try
        {
            var movedCount = 0;
            var failedMoves = new List<string>();
            var transferBackupFolder = Path.Combine(
                GetTransferBackupRoot(),
                BuildBackupBatchFolderName(payload.BackupTitle, DateTime.Now));

            foreach (var file in result.Files)
            {
                try
                {
                    if (File.Exists(file.SourcePath))
                    {
                        MoveFileToTransferBackup(file, transferBackupFolder);
                    }

                    file.MarkMovedToBackup();
                    movedCount++;
                }
                catch (Exception ex)
                {
                    failedMoves.Add($"{file.DownloadName}: {ex.Message}");
                    _log($"Phone transfer backup move failed for {file.SourcePath}: {ex.Message}");
                }
            }

            if (payload.BulkSelectCount is 50 or 100 && !string.IsNullOrWhiteSpace(payload.TitleKey))
            {
                _pendingAutoSelectCount = payload.BulkSelectCount;
                _pendingAutoSelectTitleKey = payload.TitleKey;
            }

            RefreshFiles(preserveChecked: false);
            if (failedMoves.Count > 0)
            {
                _statusLabel.Text = $"ZIP downloaded. Moved {movedCount} file(s) to backup, but {failedMoves.Count} move(s) failed.";
                MessageBox.Show(
                    string.Join(Environment.NewLine, failedMoves),
                    "Archive Downloaded But Some Files Were Not Moved",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            _statusLabel.Text = $"Transfer complete. Moved {movedCount} file(s) to backup.";
            _log($"Phone transfer ZIP complete. Moved {movedCount} file(s) to backup: {transferBackupFolder}");
        }
        catch (Exception ex)
        {
            _statusLabel.Text = "ZIP downloaded but could not move the selected files to backup.";
            _log($"Phone transfer backup move failed after ZIP download: {ex.Message}");
            MessageBox.Show(ex.Message, "Archive Downloaded But Files Were Not Moved", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void MoveFileToTransferBackup(TransferDownload file, string transferBackupFolder)
    {
        var relativePath = GetRelativeDisplayPath(file.SourcePath);
        if (relativePath.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relativePath))
        {
            relativePath = file.DownloadName;
        }

        var destinationPath = GetUniqueDestinationPath(Path.Combine(transferBackupFolder, relativePath));
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath) ?? transferBackupFolder);
        File.Move(file.SourcePath, destinationPath);
    }

    private static string GetUniqueDestinationPath(string destinationPath)
    {
        if (!File.Exists(destinationPath))
        {
            return destinationPath;
        }

        var directory = Path.GetDirectoryName(destinationPath) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(destinationPath);
        var extension = Path.GetExtension(destinationPath);

        for (var suffix = 2; suffix < 10000; suffix++)
        {
            var candidate = Path.Combine(directory, $"{name}-{suffix}{extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(directory, $"{name}-{Guid.NewGuid():N}{extension}");
    }

    private void StopShare()
    {
        _shareTimeoutTimer.Stop();
        _server?.Dispose();
        _server = null;
        _activePayload = null;

        SetTransferControls(active: false);
        ClearQrCode();
        _statusLabel.Text = "No active transfer.";
        _urlBox.Clear();
    }

    private void ShareTimeoutTimerTick(object? sender, EventArgs e)
    {
        if (_server is null)
        {
            _shareTimeoutTimer.Stop();
            return;
        }

        StopShare();
        _statusLabel.Text = $"Transfer link expired after {ShareTimeoutMinutes} minutes.";
        _log($"Phone transfer expired after {ShareTimeoutMinutes} minutes.");
    }

    private void SetTransferControls(bool active)
    {
        _shareButton.Enabled = !active;
        _stopButton.Enabled = active;
        _refreshButton.Enabled = !active;
        _select50Button.Enabled = !active;
        _select100Button.Enabled = !active;
        _selectAllButton.Enabled = !active;
        _clearButton.Enabled = !active;
        _fileList.Enabled = !active;
        _titleBox.Enabled = !active && _titleBox.Items.Count > 0;
        _openBackupButton.Enabled = !active;
        SetBackupButtonsEnabled(!active && !_isBackupActionRunning && HasTransferBackupFiles());
    }

    private void SetQrCode(string url)
    {
        ClearQrCode();

        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.Q);
        var qrCode = new PngByteQRCode(data);
        var bytes = qrCode.GetGraphic(14, drawQuietZones: true);
        using var stream = new MemoryStream(bytes);
        _qrImage = new Bitmap(stream);
        _qrBox.Image = _qrImage;
    }

    private void ClearQrCode()
    {
        _qrBox.Image = null;
        _qrImage?.Dispose();
        _qrImage = null;
    }

    private static string CreateToken()
    {
        return Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
    }

    private static IPAddress GetLocalIPv4Address()
    {
        var candidates = NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up)
            .Where(adapter => adapter.NetworkInterfaceType is not NetworkInterfaceType.Loopback and not NetworkInterfaceType.Tunnel)
            .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses)
            .Select(address => address.Address)
            .Where(address => address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address))
            .ToList();

        var privateAddress = candidates.FirstOrDefault(IsPrivateIPv4Address);
        if (privateAddress is not null)
        {
            return privateAddress;
        }

        var fallback = candidates.FirstOrDefault();
        if (fallback is not null)
        {
            return fallback;
        }

        return IPAddress.Loopback;
    }

    private static bool IsPrivateIPv4Address(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return bytes[0] == 10
            || bytes[0] == 192 && bytes[1] == 168
            || bytes[0] == 172 && bytes[1] is >= 16 and <= 31;
    }

    private static void StyleButton(Button button, ButtonKind kind)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 1;
        button.Font = new Font("Segoe UI Semibold", 9F, FontStyle.Bold);
        button.Margin = new Padding(0, 0, 8, 6);
        button.UseVisualStyleBackColor = false;

        switch (kind)
        {
            case ButtonKind.Primary:
                button.BackColor = Color.FromArgb(18, 132, 121);
                button.ForeColor = Color.White;
                button.FlatAppearance.BorderColor = Color.FromArgb(18, 132, 121);
                break;
            case ButtonKind.Danger:
                button.BackColor = Color.FromArgb(174, 64, 67);
                button.ForeColor = Color.White;
                button.FlatAppearance.BorderColor = Color.FromArgb(174, 64, 67);
                break;
            default:
                button.BackColor = Color.White;
                button.ForeColor = Color.FromArgb(22, 52, 72);
                button.FlatAppearance.BorderColor = Color.FromArgb(199, 210, 217);
                break;
        }
    }

    private enum ButtonKind
    {
        Primary,
        Secondary,
        Danger
    }

    private sealed record TransferTitleOption(string Key, string DisplayName, int Count)
    {
        public override string ToString()
        {
            return $"{DisplayName} ({Count})";
        }
    }

    private sealed record TransferFileItem(string FullPath, string TitleKey, string TitleName, string DisplayName, long Length, DateTime LastWriteTime)
    {
        public override string ToString()
        {
            return $"{DisplayName} ({FormatBytes(Length)}, {LastWriteTime:g})";
        }
    }

    private sealed record TransferFileSnapshot(string FullPath, long Length, long LastWriteTimeUtcTicks);

    private sealed record FileScanResult(bool OutputExists, List<TransferFileItem> Files, string Snapshot, string? ErrorMessage);

    private sealed record BackupSummary(int FileCount, long TotalBytes, int BatchCount, string? ErrorMessage);

    private sealed record BackupRestoreFile(string SourcePath, string BatchRoot, string RelativePath, long Length);

    private sealed record BackupRestoreResult(int RestoredCount, List<string> Failures);

    private sealed record BackupBatchInfo(string Path, DateTime BatchTime, int FileCount, long TotalBytes);

    private sealed record BackupPurgeResult(int PurgedCount, int FileCount, long TotalBytes, List<string> Failures);

    private sealed record TransferPayload(List<TransferDownload> Files, string ArchiveName, string? TitleKey, int? BulkSelectCount, string BackupTitle);

    private sealed record TransferResult(bool Success, string Message, IReadOnlyList<TransferDownload> Files);

    private sealed class TransferDownload(string id, string sourcePath, string displayName, string downloadName, long length)
    {
        public string Id { get; } = id;

        public string SourcePath { get; } = sourcePath;

        public string DisplayName { get; } = displayName;

        public string DownloadName { get; } = downloadName;

        public long Length { get; } = length;

        public bool WasMovedToBackup { get; private set; }

        public void MarkMovedToBackup()
        {
            WasMovedToBackup = true;
        }
    }

    private sealed class TransferServer : IDisposable
    {
        private readonly TransferPayload _payload;
        private readonly string _token;
        private readonly string _storageRoot;
        private readonly Action<TransferResult> _onFinished;
        private readonly CancellationTokenSource _cts = new();
        private readonly TcpListener _listener;
        private readonly Task _serverTask;
        private int _disposed;
        private string _displayUrl = string.Empty;

        private TransferServer(TransferPayload payload, string token, IPAddress bindAddress, string storageRoot, Action<TransferResult> onFinished)
        {
            _payload = payload;
            _token = token;
            _storageRoot = storageRoot;
            _onFinished = onFinished;
            _listener = new TcpListener(bindAddress, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _serverTask = Task.Run(AcceptLoopAsync);
        }

        public int Port { get; }

        public static TransferServer Start(TransferPayload payload, string token, IPAddress bindAddress, string storageRoot, Action<TransferResult> onFinished)
        {
            var files = payload.Files;
            if (files.Count == 0)
            {
                throw new InvalidOperationException("No files were selected for transfer.");
            }

            foreach (var file in files)
            {
                if (!File.Exists(file.SourcePath))
                {
                    throw new FileNotFoundException("A selected file is no longer available.", file.SourcePath);
                }
            }

            return new TransferServer(payload, token, bindAddress, storageRoot, onFinished);
        }

        public void SetDisplayUrl(string url)
        {
            _displayUrl = url;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                _cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            try
            {
                _listener.Stop();
            }
            catch
            {
                // Listener may already be stopped after a successful transfer.
            }

            _cts.Dispose();
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient? client = null;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token);
                    _ = Task.Run(() => ProcessClientAsync(client), _cts.Token);
                }
                catch (OperationCanceledException)
                {
                    client?.Dispose();
                    return;
                }
                catch (ObjectDisposedException)
                {
                    client?.Dispose();
                    return;
                }
                catch
                {
                    client?.Dispose();
                }
            }
        }

        private async Task ProcessClientAsync(TcpClient client)
        {
            using (client)
            {
                using var stream = client.GetStream();

                try
                {
                    var requestLine = await ReadRequestLineAsync(stream, _cts.Token);
                    if (string.IsNullOrWhiteSpace(requestLine))
                    {
                        return;
                    }

                    await DrainHeadersAsync(stream, _cts.Token);
                    var requestParts = requestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (requestParts.Length < 2 || !string.Equals(requestParts[0], "GET", StringComparison.OrdinalIgnoreCase))
                    {
                        await WriteTextResponseAsync(stream, "405 Method Not Allowed", "Only GET is supported.", _cts.Token);
                        return;
                    }

                    var path = requestParts[1].Split('?', 2)[0];
                    if (path == "/favicon.ico")
                    {
                        await WriteTextResponseAsync(stream, "404 Not Found", "Not found.", _cts.Token);
                        return;
                    }

                    var expectedRoot = $"/{_token}/";
                    if (path == $"/{_token}" || path == expectedRoot)
                    {
                        await WriteLandingPageAsync(stream, _cts.Token);
                        return;
                    }

                    if (path != $"/{_token}/download")
                    {
                        await WriteTextResponseAsync(stream, "404 Not Found", "This transfer link is not valid.", _cts.Token);
                        return;
                    }

                    var sentFiles = await SendZipArchiveAsync(stream, _cts.Token);
                    if (sentFiles.Count > 0)
                    {
                        _onFinished(new TransferResult(true, "Archive download finished.", sentFiles));
                    }
                }
                catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
                {
                    if (!_cts.IsCancellationRequested)
                    {
                        _onFinished(new TransferResult(false, ex.Message, []));
                    }
                }
            }
        }

        private async Task WriteLandingPageAsync(NetworkStream stream, CancellationToken token)
        {
            var availableFiles = _payload.Files
                .Where(file => !file.WasMovedToBackup && File.Exists(file.SourcePath))
                .ToList();
            var archiveUrl = $"/{_token}/download";
            var archiveName = WebUtility.HtmlEncode(_payload.ArchiveName);
            var disabled = availableFiles.Count == 0 ? " disabled" : string.Empty;
            var selectedCount = availableFiles.Count;
            var totalSize = WebUtility.HtmlEncode(FormatBytes(availableFiles.Sum(file => file.Length)));
            var html = $$"""
                <!doctype html>
                <html>
                <head>
                    <meta charset="utf-8">
                    <meta name="viewport" content="width=device-width, initial-scale=1">
                    <title>Phone Transfer</title>
                    <style>
                        body { font-family: system-ui, -apple-system, Segoe UI, sans-serif; margin: 24px; color: #111; background: #f7f7f8; }
                        main { max-width: 560px; margin: 0 auto; }
                        .download { display: block; padding: 17px 18px; margin: 10px 0; background: #198754; color: #fff; border-radius: 8px; text-decoration: none; font-size: 18px; font-weight: 800; text-align: center; }
                        .download[aria-disabled="true"] { pointer-events: none; background: #8aa99a; }
                        .download span { display: block; margin-top: 4px; font-size: 13px; font-weight: 500; opacity: .9; }
                        p { line-height: 1.5; color: #333; }
                        .done { padding: 14px; background: #fff; border: 1px solid #ddd; border-radius: 8px; }
                    </style>
                </head>
                <body>
                    <main>
                        <h1>Download Audio Archive</h1>
                        <p>Tap once to download {{archiveName}}. It is a single ZIP container with {{selectedCount}} audio file(s), about {{totalSize}} before archive overhead. After the download finishes, the selected originals are moved to the computer backup folder.</p>
                        <a class="download" href="{{archiveUrl}}"{{disabled}} aria-disabled="{{availableFiles.Count == 0}}">
                            Download ZIP
                            <span>{{archiveName}}</span>
                        </a>
                        {{(availableFiles.Count == 0 ? "<p class=\"done\">All selected files have already been downloaded from this computer.</p>" : "")}}
                    </main>
                </body>
                </html>
                """;
            await WriteBytesResponseAsync(stream, "200 OK", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(html), null, token);
        }

        private async Task<IReadOnlyList<TransferDownload>> SendZipArchiveAsync(NetworkStream stream, CancellationToken token)
        {
            var availableFiles = _payload.Files
                .Where(file => !file.WasMovedToBackup && File.Exists(file.SourcePath))
                .ToList();
            if (availableFiles.Count == 0)
            {
                await WriteTextResponseAsync(stream, "404 Not Found", "The selected files are no longer available.", token);
                return [];
            }

            var tempPath = Path.Combine(Path.GetTempPath(), $"KiskadeePhoneTransfer_{Guid.NewGuid():N}.zip");
            try
            {
                ProgramStorageBudget.EnsureWithinBudget(
                    _storageRoot,
                    availableFiles.Sum(file => file.Length),
                    "create phone transfer ZIP container");

                await CreateZipArchiveAsync(tempPath, availableFiles, token);

                var zipInfo = new FileInfo(tempPath);
                var header = BuildHeader("200 OK", "application/zip", zipInfo.Length, _payload.ArchiveName);
                await stream.WriteAsync(Encoding.ASCII.GetBytes(header), token);
                await using var fileStream = new FileStream(tempPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                await fileStream.CopyToAsync(stream, token);
                await stream.FlushAsync(token);
                return availableFiles;
            }
            finally
            {
                TryDeleteTempFile(tempPath);
            }
        }

        private static async Task CreateZipArchiveAsync(string zipPath, IReadOnlyList<TransferDownload> files, CancellationToken token)
        {
            await using var zipStream = new FileStream(zipPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            using var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: true);

            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();

                var entry = archive.CreateEntry(file.DownloadName, CompressionLevel.NoCompression);
                await using var entryStream = entry.Open();
                await using var sourceStream = new FileStream(file.SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                await sourceStream.CopyToAsync(entryStream, token);
            }
        }

        private static void TryDeleteTempFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // Temp cleanup failure should not change transfer behavior.
            }
        }

        private static async Task WriteTextResponseAsync(NetworkStream stream, string status, string message, CancellationToken token)
        {
            await WriteBytesResponseAsync(stream, status, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(message), null, token);
        }

        private static async Task WriteBytesResponseAsync(NetworkStream stream, string status, string contentType, byte[] body, string? downloadName, CancellationToken token)
        {
            var header = BuildHeader(status, contentType, body.Length, downloadName);
            await stream.WriteAsync(Encoding.ASCII.GetBytes(header), token);
            await stream.WriteAsync(body, token);
            await stream.FlushAsync(token);
        }

        private static string BuildHeader(string status, string contentType, long contentLength, string? downloadName)
        {
            var builder = new StringBuilder()
                .Append("HTTP/1.1 ").Append(status).Append("\r\n")
                .Append("Content-Type: ").Append(contentType).Append("\r\n")
                .Append("Content-Length: ").Append(contentLength).Append("\r\n")
                .Append("Connection: close\r\n")
                .Append("X-Content-Type-Options: nosniff\r\n")
                .Append("Cache-Control: no-store\r\n")
                .Append("Referrer-Policy: no-referrer\r\n")
                .Append("X-Frame-Options: DENY\r\n")
                .Append("Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'\r\n");

            if (!string.IsNullOrWhiteSpace(downloadName))
            {
                var asciiName = SanitizeAsciiFileName(downloadName);
                var encodedName = Uri.EscapeDataString(downloadName);
                builder
                    .Append("Content-Disposition: attachment; filename=\"")
                    .Append(asciiName)
                    .Append("\"; filename*=UTF-8''")
                    .Append(encodedName)
                    .Append("\r\n");
            }

            return builder.Append("\r\n").ToString();
        }

        private static string SanitizeAsciiFileName(string fileName)
        {
            var builder = new StringBuilder();
            foreach (var ch in fileName)
            {
                if (ch is >= ' ' and <= '~' && ch != '"' && ch != '\\')
                {
                    builder.Append(ch);
                }
                else
                {
                    builder.Append('_');
                }
            }

            return builder.Length == 0 ? "download" : builder.ToString();
        }

        private static async Task<string?> ReadRequestLineAsync(NetworkStream stream, CancellationToken token)
        {
            var bytes = new List<byte>(128);
            while (bytes.Count < 8192)
            {
                var buffer = new byte[1];
                var read = await stream.ReadAsync(buffer.AsMemory(0, 1), token);
                if (read == 0)
                {
                    break;
                }

                if (buffer[0] == '\n')
                {
                    break;
                }

                if (buffer[0] != '\r')
                {
                    bytes.Add(buffer[0]);
                }
            }

            return bytes.Count == 0 ? null : Encoding.ASCII.GetString(bytes.ToArray());
        }

        private static async Task DrainHeadersAsync(NetworkStream stream, CancellationToken token)
        {
            for (var index = 0; index < 200; index++)
            {
                var line = await ReadRequestLineAsync(stream, token);
                if (string.IsNullOrEmpty(line))
                {
                    return;
                }
            }
        }
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return $"{value:0.##} {units[unit]}";
    }
}
