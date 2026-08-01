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
    private const int ShareInactivityTimeoutMinutes = 60;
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
    private readonly ListView _backupList = new();
    private readonly Label _statusLabel = new();
    private readonly Label _transferDetailLabel = new();
    private readonly Label _expiryLabel = new();
    private readonly PictureBox _qrBox = new();
    private readonly TextBox _urlBox = new();
    private readonly ProgressBar _transferProgressBar = new();
    private readonly Button _shareButton = new();
    private readonly Button _stopButton = new();
    private readonly Button _copyLinkButton = new();
    private readonly Button _refreshButton = new();
    private readonly Button _select50Button = new();
    private readonly Button _select100Button = new();
    private readonly Button _selectAllButton = new();
    private readonly Button _clearButton = new();
    private readonly Button _deleteNovelButton = new();
    private readonly Button _openBackupButton = new();
    private readonly Button _refreshBackupButton = new();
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
    private bool _isBackupListRefreshing;
    private bool _isBulkSelectionChanging;
    private bool _hostProcessingActive;
    private bool _runtimeStarted;
    private int? _lastBulkSelectCount;
    private int? _pendingAutoSelectCount;
    private string? _pendingAutoSelectTitleKey;
    private BackupSummary _backupSummary = new(0, 0, 0, null);

    public PhoneTransferForm(string outputRoot, Action<string> log)
    {
        _outputRoot = outputRoot;
        _log = log;
        _shareTimeoutTimer.Interval = 1000;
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
    }

    public string OutputRoot => _outputRoot;

    public bool HasActiveTransfer => _server is not null;

    public bool HasActiveBackupAction => _isBackupActionRunning;

    [System.ComponentModel.Browsable(false)]
    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool HostProcessingActive
    {
        get => _hostProcessingActive;
        set
        {
            if (_hostProcessingActive == value)
            {
                return;
            }

            _hostProcessingActive = value;
            if (IsHandleCreated && InvokeRequired)
            {
                BeginInvoke((Action)UpdateDeleteNovelButtonState);
                return;
            }

            UpdateDeleteNovelButtonState();
        }
    }

    public event EventHandler<NovelDeletionRequestedEventArgs>? NovelDeletionRequested;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_runtimeStarted)
        {
            return;
        }

        _runtimeStarted = true;
        QueueFileScan(preserveChecked: false, force: true);
        StartOutputWatcher();
        _fallbackRefreshTimer.Start();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_isBackupActionRunning)
        {
            e.Cancel = true;
            if (e.CloseReason == CloseReason.UserClosing)
            {
                MessageBox.Show(
                    this,
                    "Wait for the backup restore or deletion to finish before closing this window.",
                    "Backup Action In Progress",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }

            return;
        }

        if (_server is not null && e.CloseReason == CloseReason.UserClosing)
        {
            var confirmation = MessageBox.Show(
                "A secure phone transfer is still active. Closing this window will stop ZIP preparation or download progress.\n\nStop the transfer and close?",
                "Stop Active Transfer?",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);
            if (confirmation != DialogResult.Yes)
            {
                e.Cancel = true;
                return;
            }
        }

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
        MinimumSize = new Size(980, 720);
        Size = new Size(1120, 780);
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Segoe UI", 9F);
        Icon = AppLogo.CreateIcon();
        BackColor = Color.FromArgb(244, 247, 249);
        AutoScaleMode = AutoScaleMode.Dpi;
        DoubleBuffered = true;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(0),
            BackColor = Color.FromArgb(244, 247, 249)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 94));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        Controls.Add(root);

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            Padding = new Padding(24, 17, 24, 15),
            BackColor = Color.FromArgb(22, 52, 72),
            Margin = new Padding(0)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 54));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        root.Controls.Add(header, 0, 0);

        header.Controls.Add(new PictureBox
        {
            Image = AppLogo.CreateBitmap(44),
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
            Font = new Font("Segoe UI Semibold", 16F, FontStyle.Bold),
            ForeColor = Color.White,
            Margin = new Padding(0)
        }, 0, 0);
        headerCopy.Controls.Add(new Label
        {
            Text = "Choose completed audio, create a private Wi-Fi link, and download with resume support.",
            AutoSize = true,
            ForeColor = Color.FromArgb(191, 207, 216),
            Margin = new Padding(0, 3, 0, 0)
        }, 0, 1);

        var privacyBadge = new Label
        {
            Text = "PRIVATE LOCAL LINK",
            AutoSize = true,
            Anchor = AnchorStyles.Right,
            BackColor = Color.FromArgb(18, 132, 121),
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 8.5F, FontStyle.Bold),
            Padding = new Padding(11, 7, 11, 7),
            Margin = new Padding(16, 10, 0, 0)
        };
        header.Controls.Add(privacyBadge, 2, 0);

        var content = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(18),
            BackColor = Color.FromArgb(244, 247, 249),
            Margin = new Padding(0)
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.Controls.Add(content, 0, 1);

        var selectionCard = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            Margin = new Padding(0, 0, 12, 0),
            Padding = new Padding(16),
            BackColor = Color.White
        };
        selectionCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        selectionCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        selectionCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        selectionCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        selectionCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.Controls.Add(selectionCard, 0, 0);

        selectionCard.Controls.Add(
            CreateStepHeader(
                "1",
                "Choose audio",
                "Pick a title and select the completed files to include in one ZIP container."),
            0,
            0);

        var titlePanel = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0, 0, 0, 8)
        };
        titlePanel.Controls.Add(new Label
        {
            AutoSize = true,
            Text = "Title",
            ForeColor = Color.FromArgb(54, 69, 79),
            Font = new Font("Segoe UI Semibold", 9F, FontStyle.Bold),
            Margin = new Padding(0, 0, 0, 4)
        }, 0, 0);

        _titleBox.Dock = DockStyle.Fill;
        _titleBox.DropDownStyle = ComboBoxStyle.DropDownList;
        _titleBox.Margin = new Padding(0);
        _titleBox.AccessibleName = "Audio title";
        _titleBox.SelectedIndexChanged += TitleBoxSelectedIndexChanged;
        titlePanel.Controls.Add(_titleBox, 0, 1);
        selectionCard.Controls.Add(titlePanel, 0, 1);

        var selectionToolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            WrapContents = true,
            BackColor = Color.White,
            Margin = new Padding(0, 0, 0, 8)
        };
        selectionCard.Controls.Add(selectionToolbar, 0, 2);

        _fileList.Dock = DockStyle.Fill;
        _fileList.CheckOnClick = true;
        _fileList.HorizontalScrollbar = true;
        _fileList.BorderStyle = BorderStyle.FixedSingle;
        _fileList.IntegralHeight = false;
        _fileList.AccessibleName = "Completed audio files";
        _fileList.ItemCheck += (_, _) =>
        {
            if (!_isBulkSelectionChanging)
            {
                _lastBulkSelectCount = null;
            }

            BeginInvoke((Action)UpdateSelectedCountSummary);
        };
        selectionCard.Controls.Add(_fileList, 0, 3);

        _summaryLabel.AutoSize = true;
        _summaryLabel.ForeColor = Color.FromArgb(22, 52, 72);
        _summaryLabel.Font = new Font("Segoe UI Semibold", 9F, FontStyle.Bold);
        _summaryLabel.Margin = new Padding(0, 10, 0, 0);
        selectionCard.Controls.Add(_summaryLabel, 0, 4);

        var rightColumn = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0),
            BackColor = Color.FromArgb(244, 247, 249)
        };
        rightColumn.RowStyles.Add(new RowStyle(SizeType.Percent, 62));
        rightColumn.RowStyles.Add(new RowStyle(SizeType.Percent, 38));
        content.Controls.Add(rightColumn, 1, 0);

        var transferCard = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 8,
            Padding = new Padding(12),
            Margin = new Padding(0, 0, 0, 8),
            BackColor = Color.White
        };
        transferCard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        transferCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        transferCard.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        transferCard.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        transferCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        transferCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        transferCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        transferCard.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        transferCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rightColumn.Controls.Add(transferCard, 0, 0);

        var transferHeader = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 34,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, 6)
        };
        transferHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42));
        transferHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        transferHeader.Controls.Add(new Label
        {
            Text = "2",
            AutoSize = false,
            Width = 32,
            Height = 32,
            BackColor = Color.FromArgb(18, 132, 121),
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 10F, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleCenter,
            Margin = new Padding(0, 0, 10, 0)
        }, 0, 0);
        transferHeader.Controls.Add(new Label
        {
            Text = "Secure link and download",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Font = new Font("Segoe UI Semibold", 11F, FontStyle.Bold),
            ForeColor = Color.FromArgb(22, 52, 72),
            Margin = new Padding(0)
        }, 1, 0);
        transferCard.Controls.Add(transferHeader, 0, 0);

        _statusLabel.Text = "Ready to create a secure link.";
        _statusLabel.AutoSize = false;
        _statusLabel.Dock = DockStyle.Fill;
        _statusLabel.Margin = new Padding(0);
        _statusLabel.ForeColor = Color.FromArgb(22, 52, 72);
        _statusLabel.Font = new Font("Segoe UI Semibold", 9.5F, FontStyle.Bold);
        _statusLabel.TextAlign = ContentAlignment.MiddleLeft;
        _statusLabel.AutoEllipsis = true;
        transferCard.Controls.Add(_statusLabel, 0, 1);

        _transferDetailLabel.Text = "The archive is prepared when the phone begins its download.";
        _transferDetailLabel.AutoSize = false;
        _transferDetailLabel.Dock = DockStyle.Fill;
        _transferDetailLabel.AutoEllipsis = true;
        _transferDetailLabel.ForeColor = Color.FromArgb(92, 108, 119);
        _transferDetailLabel.Margin = new Padding(0, 0, 0, 2);
        _transferDetailLabel.TextAlign = ContentAlignment.MiddleLeft;
        transferCard.Controls.Add(_transferDetailLabel, 0, 2);

        _transferProgressBar.Dock = DockStyle.Fill;
        _transferProgressBar.Style = ProgressBarStyle.Continuous;
        _transferProgressBar.Visible = false;
        _transferProgressBar.Margin = new Padding(0, 2, 0, 4);
        transferCard.Controls.Add(_transferProgressBar, 0, 3);

        var qrHost = new Panel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 2, 0, 4),
            BackColor = Color.FromArgb(250, 252, 253)
        };
        qrHost.Resize += (_, _) => CenterQrBox(qrHost);
        transferCard.Controls.Add(qrHost, 0, 4);

        _qrBox.Width = 96;
        _qrBox.Height = 96;
        _qrBox.BackColor = Color.White;
        _qrBox.BorderStyle = BorderStyle.FixedSingle;
        _qrBox.Padding = new Padding(9);
        _qrBox.SizeMode = PictureBoxSizeMode.Zoom;
        _qrBox.AccessibleName = "Secure phone transfer QR code";
        qrHost.Controls.Add(_qrBox);
        CenterQrBox(qrHost);

        var linkPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 2, 0, 4)
        };
        linkPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        linkPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88));
        _urlBox.ReadOnly = true;
        _urlBox.Dock = DockStyle.Fill;
        _urlBox.Margin = new Padding(0, 0, 8, 0);
        _urlBox.AccessibleName = "Secure transfer link";
        linkPanel.Controls.Add(_urlBox, 0, 0);

        _copyLinkButton.Text = "Copy Link";
        _copyLinkButton.Dock = DockStyle.Fill;
        _copyLinkButton.Enabled = false;
        StyleButton(_copyLinkButton, ButtonKind.Secondary);
        _copyLinkButton.Margin = new Padding(0);
        _copyLinkButton.Click += (_, _) => CopyShareLink();
        linkPanel.Controls.Add(_copyLinkButton, 1, 0);
        transferCard.Controls.Add(linkPanel, 0, 5);

        _expiryLabel.AutoSize = false;
        _expiryLabel.Dock = DockStyle.Fill;
        _expiryLabel.AutoEllipsis = true;
        _expiryLabel.Text = $"{ShareInactivityTimeoutMinutes}-minute idle timeout; active downloads never expire.";
        _expiryLabel.ForeColor = Color.FromArgb(92, 108, 119);
        _expiryLabel.Margin = new Padding(0, 0, 0, 4);
        _expiryLabel.TextAlign = ContentAlignment.MiddleLeft;
        transferCard.Controls.Add(_expiryLabel, 0, 6);

        var transferActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            WrapContents = true,
            Margin = new Padding(0)
        };
        transferCard.Controls.Add(transferActions, 0, 7);

        _shareButton.Text = "Create Secure Link";
        _shareButton.Width = 170;
        _shareButton.Height = 34;
        StyleButton(_shareButton, ButtonKind.Primary);
        _shareButton.Click += async (_, _) => await StartShareAsync();

        _stopButton.Text = "Stop Sharing";
        _stopButton.Width = 120;
        _stopButton.Height = 34;
        _stopButton.Enabled = false;
        StyleButton(_stopButton, ButtonKind.Danger);
        _stopButton.Click += (_, _) => StopShare();

        transferActions.Controls.AddRange([_shareButton, _stopButton]);

        _refreshButton.Text = "Refresh";
        _refreshButton.Width = 84;
        _refreshButton.Height = 30;
        StyleButton(_refreshButton, ButtonKind.Secondary);
        _refreshButton.Click += (_, _) => RefreshFiles();

        _select50Button.Text = "First 50";
        _select50Button.Width = 78;
        _select50Button.Height = 30;
        StyleButton(_select50Button, ButtonKind.Secondary);
        _select50Button.Click += (_, _) => SelectFirstVisibleFiles(50);

        _select100Button.Text = "First 100";
        _select100Button.Width = 88;
        _select100Button.Height = 30;
        StyleButton(_select100Button, ButtonKind.Secondary);
        _select100Button.Click += (_, _) => SelectFirstVisibleFiles(100);

        _selectAllButton.Text = "Select All";
        _selectAllButton.Width = 86;
        _selectAllButton.Height = 30;
        StyleButton(_selectAllButton, ButtonKind.Secondary);
        _selectAllButton.Click += (_, _) => SetAllChecked(true);

        _clearButton.Text = "Clear";
        _clearButton.Width = 68;
        _clearButton.Height = 30;
        StyleButton(_clearButton, ButtonKind.Secondary);
        _clearButton.Click += (_, _) => SetAllChecked(false);

        _deleteNovelButton.Text = "Delete Entire Novel...";
        _deleteNovelButton.Width = 156;
        _deleteNovelButton.Height = 30;
        _deleteNovelButton.AccessibleName = "Delete the selected entire novel";
        _deleteNovelButton.AccessibleDescription =
            "Opens the guarded novel deletion flow for the currently selected title.";
        StyleButton(_deleteNovelButton, ButtonKind.Danger);
        _deleteNovelButton.Click += (_, _) => RequestDeleteSelectedNovel();

        selectionToolbar.Controls.AddRange(
            [_select50Button, _select100Button, _selectAllButton, _clearButton, _refreshButton, _deleteNovelButton]);

        var backupCard = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(12),
            Margin = new Padding(0),
            BackColor = Color.White
        };
        backupCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        backupCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        backupCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        backupCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rightColumn.Controls.Add(backupCard, 0, 1);

        var backupHeader = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 34,
            ColumnCount = 3,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, 4)
        };
        backupHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42));
        backupHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        backupHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76));
        backupHeader.Controls.Add(new Label
        {
            Text = "3",
            AutoSize = false,
            Width = 32,
            Height = 32,
            BackColor = Color.FromArgb(18, 132, 121),
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 10F, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleCenter,
            Margin = new Padding(0, 0, 10, 0)
        }, 0, 0);
        backupHeader.Controls.Add(new Label
        {
            Text = "Backup management",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Font = new Font("Segoe UI Semibold", 11F, FontStyle.Bold),
            ForeColor = Color.FromArgb(22, 52, 72),
            Margin = new Padding(0)
        }, 1, 0);
        backupCard.Controls.Add(backupHeader, 0, 0);

        _backupStatusLabel.AutoSize = false;
        _backupStatusLabel.Dock = DockStyle.Fill;
        _backupStatusLabel.Height = 20;
        _backupStatusLabel.AutoEllipsis = true;
        _backupStatusLabel.ForeColor = Color.FromArgb(92, 108, 119);
        _backupStatusLabel.Margin = new Padding(0, 0, 0, 4);
        _backupStatusLabel.TextAlign = ContentAlignment.MiddleLeft;
        _backupStatusLabel.AccessibleName = "Backup selection summary";
        backupCard.Controls.Add(_backupStatusLabel, 0, 1);

        _refreshBackupButton.Text = "Refresh";
        _refreshBackupButton.Dock = DockStyle.Fill;
        _refreshBackupButton.Height = 28;
        _refreshBackupButton.Margin = new Padding(0);
        _refreshBackupButton.AccessibleName = "Refresh backup list";
        StyleButton(_refreshBackupButton, ButtonKind.Secondary);
        _refreshBackupButton.Click += (_, _) => UpdateBackupStatus();
        backupHeader.Controls.Add(_refreshBackupButton, 2, 0);

        _backupList.Dock = DockStyle.Fill;
        _backupList.View = View.Details;
        _backupList.CheckBoxes = true;
        _backupList.FullRowSelect = true;
        _backupList.GridLines = true;
        _backupList.HideSelection = false;
        _backupList.MultiSelect = true;
        _backupList.ShowItemToolTips = true;
        _backupList.BorderStyle = BorderStyle.FixedSingle;
        _backupList.AccessibleName = "Recoverable transfer backup batches";
        _backupList.AccessibleDescription = "Check one or more batches before using Restore Selected or Delete Selected.";
        _backupList.Columns.Add("Title", 145);
        _backupList.Columns.Add("Saved", 125);
        _backupList.Columns.Add("Files", 48, HorizontalAlignment.Right);
        _backupList.Columns.Add("Size", 74, HorizontalAlignment.Right);
        _backupList.ItemChecked += (_, _) =>
        {
            if (!_isBackupListRefreshing && !IsDisposed && !Disposing)
            {
                BeginInvoke((Action)UpdateBackupSelectionState);
            }
        };
        _backupList.SelectedIndexChanged += (_, _) => UpdateBackupSelectionState();
        _backupList.DoubleClick += (_, _) => OpenSelectedBackupBatch();
        _backupList.Resize += (_, _) => ResizeBackupListColumns();
        backupCard.Controls.Add(_backupList, 0, 2);

        var backupActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            WrapContents = true,
            Margin = new Padding(0, 7, 0, 0)
        };
        backupCard.Controls.Add(backupActions, 0, 3);

        _openBackupButton.Text = "Open Folder";
        _openBackupButton.Width = 96;
        _openBackupButton.Height = 32;
        StyleButton(_openBackupButton, ButtonKind.Secondary);
        _openBackupButton.Click += (_, _) => OpenTransferBackupFolder();

        _restoreBackupButton.Text = "Restore Selected";
        _restoreBackupButton.Width = 124;
        _restoreBackupButton.Height = 32;
        StyleButton(_restoreBackupButton, ButtonKind.Secondary);
        _restoreBackupButton.Click += async (_, _) => await RestoreTransferBackupAsync();

        _purgeBackupButton.Text = "Delete Selected";
        _purgeBackupButton.Width = 116;
        _purgeBackupButton.Height = 32;
        StyleButton(_purgeBackupButton, ButtonKind.Danger);
        _purgeBackupButton.Click += async (_, _) => await DeleteSelectedTransferBackupsAsync();

        backupActions.Controls.AddRange([_openBackupButton, _restoreBackupButton, _purgeBackupButton]);

        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(18, 9, 18, 9),
            BackColor = Color.White,
            Margin = new Padding(0)
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        root.Controls.Add(footer, 0, 2);
        footer.Controls.Add(new Label
        {
            Text = "Only devices that know the private token can open this local-network link.",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            ForeColor = Color.FromArgb(92, 108, 119),
            Margin = new Padding(0)
        }, 0, 0);

        var closeButton = new Button { Text = "Close", Width = 92, Height = 32 };
        StyleButton(closeButton, ButtonKind.Secondary);
        closeButton.Margin = new Padding(0);
        closeButton.Click += (_, _) => Close();
        footer.Controls.Add(closeButton, 1, 0);
        CancelButton = closeButton;
    }

    private static Control CreateStepHeader(string step, string title, string subtitle, int bottomMargin = 12)
    {
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, bottomMargin)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        header.Controls.Add(new Label
        {
            Text = step,
            AutoSize = false,
            Width = 32,
            Height = 32,
            BackColor = Color.FromArgb(18, 132, 121),
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 10F, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleCenter,
            Margin = new Padding(0, 1, 10, 0)
        }, 0, 0);

        var copy = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0)
        };
        copy.Controls.Add(new Label
        {
            Text = title,
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 11F, FontStyle.Bold),
            ForeColor = Color.FromArgb(22, 52, 72),
            Margin = new Padding(0)
        }, 0, 0);
        copy.Controls.Add(new Label
        {
            Text = subtitle,
            AutoSize = true,
            ForeColor = Color.FromArgb(92, 108, 119),
            MaximumSize = new Size(520, 0),
            Margin = new Padding(0, 2, 0, 0)
        }, 0, 1);
        header.Controls.Add(copy, 1, 0);
        return header;
    }

    private void CenterQrBox(Control host)
    {
        const int maximumSize = 96;
        const int minimumUsefulSize = 48;
        var availableSize = Math.Min(
            Math.Max(0, host.ClientSize.Width - 8),
            Math.Max(0, host.ClientSize.Height - 4));
        if (availableSize <= 0)
        {
            return;
        }

        var squareSize = availableSize >= minimumUsefulSize
            ? Math.Clamp(availableSize, minimumUsefulSize, maximumSize)
            : availableSize;
        _qrBox.Size = new Size(squareSize, squareSize);
        _qrBox.Padding = new Padding(Math.Clamp(squareSize / 12, 3, 9));
        _qrBox.Left = Math.Max(0, (host.ClientSize.Width - squareSize) / 2);
        _qrBox.Top = Math.Max(0, (host.ClientSize.Height - squareSize) / 2);
    }

    private void CopyShareLink()
    {
        var url = _urlBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        try
        {
            Clipboard.SetText(url);
            _statusLabel.Text = "Secure link copied to the clipboard.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Could Not Copy Link", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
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
        UpdateDeleteNovelButtonState();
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
        UpdateDeleteNovelButtonState();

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
            UpdateDeleteNovelButtonState();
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
        UpdateDeleteNovelButtonState();
    }

    private void RequestDeleteSelectedNovel()
    {
        if (_server is not null || _isBackupActionRunning)
        {
            MessageBox.Show(
                this,
                "Wait for the active phone transfer, backup restore, or backup deletion to finish before deleting a novel.",
                "Kiskadee Is Busy",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        if (!TryGetSelectedNovelFolder(out var novelKey, out var novelPath, out var novelTitle))
        {
            MessageBox.Show(
                this,
                "Select a novel title stored in its own output folder first. Loose audio files in the output root cannot be deleted as a novel.",
                "No Novel Selected",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        var handler = NovelDeletionRequested;
        if (handler is null)
        {
            MessageBox.Show(
                this,
                "Kiskadee could not open the novel deletion review. Close and reopen Phone Transfer, then try again.",
                "Deletion Review Unavailable",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        _statusLabel.Text = $"Deletion review requested for {novelTitle}.";
        _log($"Phone Transfer requested deletion review for novel: {novelTitle} ({novelPath})");
        handler.Invoke(
            this,
            new NovelDeletionRequestedEventArgs(novelKey, novelPath, novelTitle));
    }

    private bool TryGetSelectedNovelFolder(
        out string novelKey,
        out string novelPath,
        out string novelTitle)
    {
        novelKey = string.Empty;
        novelPath = string.Empty;
        novelTitle = string.Empty;
        if (_titleBox.SelectedItem is not TransferTitleOption selectedTitle
            || string.IsNullOrWhiteSpace(selectedTitle.Key)
            || Path.IsPathRooted(selectedTitle.Key)
            || selectedTitle.Key is "." or ".."
            || selectedTitle.Key.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) >= 0)
        {
            return false;
        }

        try
        {
            var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_outputRoot));
            var candidate = Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(Path.Combine(normalizedRoot, selectedTitle.Key)));
            var parent = Directory.GetParent(candidate);
            if (parent is null
                || !string.Equals(
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent.FullName)),
                    normalizedRoot,
                    StringComparison.OrdinalIgnoreCase)
                || !Directory.Exists(candidate))
            {
                return false;
            }

            novelKey = selectedTitle.Key;
            novelPath = candidate;
            novelTitle = selectedTitle.DisplayName;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void UpdateDeleteNovelButtonState()
    {
        // Keep this action clickable once a real novel is selected. The click handler
        // explains blocking transfer/backup work, while the host protects only the
        // novel that is actively being generated or repaired. Background audio scans
        // are read-only and must not make the button appear to ignore the user.
        _deleteNovelButton.Enabled = TryGetSelectedNovelFolder(out _, out _, out _);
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

        var selectedFiles = _fileList.CheckedItems.OfType<TransferFileItem>().ToList();
        var selectedBytes = selectedFiles.Sum(file => file.Length);
        _summaryLabel.Text =
            $"{selectedTitle.DisplayName}: {_fileList.Items.Count} available · " +
            $"{selectedFiles.Count} selected ({FormatBytes(selectedBytes)})";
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
        if (_isBackupActionRunning)
        {
            return;
        }

        if (_server is not null)
        {
            MessageBox.Show("Stop the active transfer before restoring backup files.", "Transfer Active", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var selectedBatches = GetCheckedBackupBatches();
        if (selectedBatches.Count == 0)
        {
            MessageBox.Show(
                this,
                "Check one or more backup batches in the list, then choose Restore Selected.",
                "Select Backups To Restore",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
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
        List<BackupRestoreFile> restoreFiles;
        try
        {
            if (selectedBatches.Any(batch => !IsDirectBackupBatchPath(backupRoot, batch.Path)))
            {
                throw new InvalidOperationException(
                    "One or more selected backup batches are no longer safe or are outside the backup folder. Refresh the list and try again.");
            }

            restoreFiles = selectedBatches
                .SelectMany(batch => GetBackupRestoreFiles(backupRoot, batch.Path))
                .GroupBy(file => file.SourcePath, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .ToList();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Invalid Backup Selection", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (restoreFiles.Count == 0)
        {
            MessageBox.Show("The selected backup batches do not contain restorable audio files.", "Nothing To Restore", MessageBoxButtons.OK, MessageBoxIcon.Information);
            UpdateBackupStatus();
            return;
        }

        var confirmation = MessageBox.Show(
            this,
            $"Restore {selectedBatches.Count} selected backup batch(es), containing {restoreFiles.Count} audio file(s) ({FormatBytes(restoreFiles.Sum(file => file.Length))})?\n\n" +
            $"{FormatBackupBatchSelection(selectedBatches)}\n\n" +
            "Files return to the output folder and leave the backup list. Existing files are never overwritten; restored duplicates receive a numbered suffix.",
            "Restore Selected Backups",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2);
        if (confirmation != DialogResult.Yes)
        {
            return;
        }

        SetBackupActionRunning(true);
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
            SetBackupActionRunning(false);
            UpdateBackupStatus();
        }
    }

    private async Task DeleteSelectedTransferBackupsAsync()
    {
        if (_isBackupActionRunning)
        {
            return;
        }

        if (_server is not null)
        {
            MessageBox.Show("Stop the active transfer before deleting backup files.", "Transfer Active", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var selectedBatches = GetCheckedBackupBatches();
        if (selectedBatches.Count == 0)
        {
            MessageBox.Show(
                this,
                "Check one or more backup batches in the list, then choose Delete Selected.",
                "Select Backups To Delete",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        var backupRoot = GetTransferBackupRoot();
        if (!Directory.Exists(backupRoot) || !HasTransferBackupFiles())
        {
            MessageBox.Show("There are no transfer backup files to delete.", "Backup Empty", MessageBoxButtons.OK, MessageBoxIcon.Information);
            UpdateBackupStatus();
            return;
        }

        SetBackupActionRunning(true);
        _statusLabel.Text = "Reviewing selected backup batches...";

        try
        {
            NormalizeTransferBackupBatchNames(backupRoot);
            var selectedPaths = selectedBatches
                .Select(batch => Path.GetFullPath(batch.Path))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var currentBatches = await Task.Run(() => GetBackupBatches(backupRoot)
                .Where(batch => selectedPaths.Contains(Path.GetFullPath(batch.Path)))
                .ToList());
            if (currentBatches.Count == 0)
            {
                MessageBox.Show("The selected backup batches no longer exist.", "Nothing To Delete", MessageBoxButtons.OK, MessageBoxIcon.Information);
                _statusLabel.Text = "Selected backup batches no longer exist.";
                return;
            }

            var fileCount = currentBatches.Sum(batch => batch.DeletionFileCount);
            var totalBytes = currentBatches.Sum(batch => batch.DeletionTotalBytes);
            var confirmation = MessageBox.Show(
                this,
                $"Permanently delete {currentBatches.Count} selected backup batch(es), including all {fileCount} stored file(s) ({FormatBytes(totalBytes)})?\n\n" +
                $"{FormatBackupBatchSelection(currentBatches)}\n\nThis cannot be undone.",
                "Delete Selected Backups?",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (confirmation != DialogResult.Yes)
            {
                _statusLabel.Text = "Backup deletion cancelled.";
                return;
            }

            var finalConfirmation = MessageBox.Show(
                this,
                $"Final confirmation: permanently delete the {currentBatches.Count} selected backup batch(es) now?\n\nThe audio files cannot be restored after deletion.",
                "Confirm Permanent Deletion",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (finalConfirmation != DialogResult.Yes)
            {
                _statusLabel.Text = "Backup deletion cancelled.";
                return;
            }

            _statusLabel.Text = "Deleting selected backup batches...";
            var result = await Task.Run(() => PurgeBackupBatches(backupRoot, currentBatches));
            RefreshFiles(preserveChecked: true);
            UpdateBackupStatus();

            _statusLabel.Text = $"Deleted {result.PurgedCount} selected backup batch(es).";
            _log($"Phone transfer backup deletion completed: {result.PurgedCount} batch(es), {result.FileCount} file(s), {FormatBytes(result.TotalBytes)}.");

            if (result.Failures.Count > 0)
            {
                MessageBox.Show(
                    string.Join(Environment.NewLine, result.Failures.Take(20)),
                    "Some Backup Batches Were Not Deleted",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }
        catch (Exception ex)
        {
            _statusLabel.Text = "Could not delete backup files.";
            MessageBox.Show(ex.Message, "Delete Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            SetBackupActionRunning(false);
            UpdateBackupStatus();
        }
    }

    private void UpdateBackupStatus()
    {
        if (_isBackupActionRunning)
        {
            return;
        }

        var backupRoot = GetTransferBackupRoot();
        List<BackupBatchInfo> batches;
        try
        {
            batches = Directory.Exists(backupRoot)
                ? GetBackupBatches(backupRoot)
                : [];
            _backupSummary = new BackupSummary(
                batches.Sum(batch => batch.FileCount),
                batches.Sum(batch => batch.TotalBytes),
                batches.Count,
                null);
        }
        catch (Exception ex)
        {
            batches = [];
            _backupSummary = new BackupSummary(0, 0, 0, ex.Message);
        }

        PopulateBackupList(batches);
        if (!string.IsNullOrWhiteSpace(_backupSummary.ErrorMessage))
        {
            _backupStatusLabel.Text = $"Could not scan backup: {_backupSummary.ErrorMessage}";
            SetBackupButtonsEnabled(false);
            return;
        }

        UpdateBackupSelectionState();
    }

    private void PopulateBackupList(IReadOnlyList<BackupBatchInfo> batches)
    {
        var checkedPaths = _backupList.Items
            .Cast<ListViewItem>()
            .Where(item => item.Checked && item.Tag is BackupBatchInfo)
            .Select(item => ((BackupBatchInfo)item.Tag!).Path)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selectedPaths = _backupList.SelectedItems
            .Cast<ListViewItem>()
            .Where(item => item.Tag is BackupBatchInfo)
            .Select(item => ((BackupBatchInfo)item.Tag!).Path)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        _isBackupListRefreshing = true;
        _backupList.BeginUpdate();
        try
        {
            _backupList.Items.Clear();
            foreach (var batch in batches
                         .OrderByDescending(batch => batch.BatchTime)
                         .ThenBy(batch => batch.Path, StringComparer.OrdinalIgnoreCase))
            {
                var item = new ListViewItem(GetBackupBatchDisplayName(batch.Path))
                {
                    Tag = batch,
                    Checked = checkedPaths.Contains(batch.Path),
                    Selected = selectedPaths.Contains(batch.Path),
                    ToolTipText = $"{Path.GetFileName(batch.Path)}\n{batch.FileCount} audio file(s), {FormatBytes(batch.TotalBytes)}"
                };
                item.SubItems.Add(batch.BatchTime.ToString("yyyy-MM-dd h:mm tt", CultureInfo.CurrentCulture));
                item.SubItems.Add(batch.FileCount.ToString(CultureInfo.CurrentCulture));
                item.SubItems.Add(FormatBytes(batch.TotalBytes));
                _backupList.Items.Add(item);
            }
        }
        finally
        {
            _backupList.EndUpdate();
            _isBackupListRefreshing = false;
        }

        ResizeBackupListColumns();
    }

    private void UpdateBackupSelectionState()
    {
        if (_isBackupListRefreshing || IsDisposed || Disposing)
        {
            return;
        }

        var canManage = _server is null && !_isBackupActionRunning;
        var selectedBatches = GetCheckedBackupBatches();
        var hasSelection = selectedBatches.Count > 0;
        var hasBackups = _backupSummary.FileCount > 0;

        _backupList.Enabled = canManage && hasBackups;
        _openBackupButton.Enabled = canManage;
        _refreshBackupButton.Enabled = canManage;
        _restoreBackupButton.Enabled = canManage && hasSelection;
        _purgeBackupButton.Enabled = canManage && hasSelection;

        if (!string.IsNullOrWhiteSpace(_backupSummary.ErrorMessage))
        {
            _backupStatusLabel.Text = $"Could not scan backup: {_backupSummary.ErrorMessage}";
        }
        else if (!hasBackups)
        {
            _backupStatusLabel.Text = "No recoverable audio backups.";
        }
        else if (hasSelection)
        {
            _backupStatusLabel.Text =
                $"{selectedBatches.Count} selected • " +
                $"{selectedBatches.Sum(batch => batch.FileCount)} audio • " +
                $"{FormatBytes(selectedBatches.Sum(batch => batch.TotalBytes))}";
        }
        else
        {
            _backupStatusLabel.Text =
                $"{_backupSummary.BatchCount} batch(es) • {_backupSummary.FileCount} audio • " +
                $"{FormatBytes(_backupSummary.TotalBytes)}";
        }
    }

    private void SetBackupButtonsEnabled(bool enabled)
    {
        _backupList.Enabled = enabled;
        _openBackupButton.Enabled = enabled;
        _refreshBackupButton.Enabled = enabled;
        var hasSelection = GetCheckedBackupBatches().Count > 0;
        _restoreBackupButton.Enabled = enabled && hasSelection;
        _purgeBackupButton.Enabled = enabled && hasSelection;
    }

    private bool HasTransferBackupFiles()
    {
        try
        {
            var backupRoot = GetTransferBackupRoot();
            return Directory.Exists(backupRoot)
                && NormalizeTransferBackupBatchNames(backupRoot)
                && GetBackupBatches(backupRoot).Count > 0;
        }
        catch
        {
            return false;
        }
    }

    private List<BackupBatchInfo> GetCheckedBackupBatches()
    {
        return _backupList.CheckedItems
            .Cast<ListViewItem>()
            .Select(item => item.Tag)
            .OfType<BackupBatchInfo>()
            .ToList();
    }

    private void OpenSelectedBackupBatch()
    {
        var backupRoot = GetTransferBackupRoot();
        var selectedBatch = _backupList.SelectedItems
            .Cast<ListViewItem>()
            .Select(item => item.Tag)
            .OfType<BackupBatchInfo>()
            .FirstOrDefault();
        var folder = selectedBatch is not null && IsDirectBackupBatchPath(backupRoot, selectedBatch.Path)
            ? selectedBatch.Path
            : backupRoot;
        Directory.CreateDirectory(folder);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = folder,
            UseShellExecute = true
        });
    }

    private void ResizeBackupListColumns()
    {
        if (_backupList.Columns.Count != 4 || _backupList.ClientSize.Width <= 0)
        {
            return;
        }

        const int savedWidth = 125;
        const int filesWidth = 48;
        const int sizeWidth = 74;
        var titleWidth = Math.Max(90, _backupList.ClientSize.Width - savedWidth - filesWidth - sizeWidth - 5);
        _backupList.Columns[0].Width = titleWidth;
        _backupList.Columns[1].Width = savedWidth;
        _backupList.Columns[2].Width = filesWidth;
        _backupList.Columns[3].Width = sizeWidth;
    }

    private static string GetBackupBatchDisplayName(string batchPath)
    {
        var folderName = Path.GetFileName(batchPath);
        var match = Regex.Match(
            folderName,
            @"^(?<title>.+?)\s+-\s+\d{8}_\d{6}(?:-\d+)?$",
            RegexOptions.CultureInvariant);
        return match.Success
            ? match.Groups["title"].Value
            : folderName;
    }

    private static string FormatBackupBatchSelection(IReadOnlyList<BackupBatchInfo> batches)
    {
        const int maxNames = 5;
        var lines = batches
            .Take(maxNames)
            .Select(batch => $"• {GetBackupBatchDisplayName(batch.Path)} — {batch.BatchTime:g}")
            .ToList();
        if (batches.Count > maxNames)
        {
            lines.Add($"• …and {batches.Count - maxNames} more");
        }

        return string.Join(Environment.NewLine, lines);
    }

    private List<BackupRestoreFile> GetBackupRestoreFiles(string backupRoot, string selectedPath)
    {
        if (!IsSafeBackupRootPath(backupRoot))
        {
            throw new InvalidOperationException("The transfer backup folder is linked to another location.");
        }

        if (!Directory.Exists(selectedPath))
        {
            throw new DirectoryNotFoundException("The selected backup folder does not exist.");
        }

        if (!IsPathWithinDirectory(backupRoot, selectedPath))
        {
            throw new InvalidOperationException($"Choose a folder inside {TransferBackupFolderName}.");
        }

        return GetSelectedBackupBatchRoots(backupRoot, selectedPath)
            .Where(batchRoot => IsDirectBackupBatchPath(backupRoot, batchRoot))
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
                if (!IsDirectBackupBatchPath(backupRoot, restoreFile.BatchRoot)
                    || !IsPathWithinDirectory(backupRoot, restoreFile.SourcePath))
                {
                    failures.Add($"{restoreFile.RelativePath}: source is not in a safe backup batch.");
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

                var destinationParent = Path.GetDirectoryName(destinationPath) ?? _outputRoot;
                if (!TryValidateDestinationAncestors(_outputRoot, destinationParent, out var destinationError))
                {
                    failures.Add($"{restoreFile.RelativePath}: {destinationError}");
                    continue;
                }

                Directory.CreateDirectory(destinationParent);
                if (!TryValidateDestinationAncestors(_outputRoot, destinationParent, out destinationError))
                {
                    failures.Add($"{restoreFile.RelativePath}: {destinationError}");
                    continue;
                }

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

    private static List<BackupBatchInfo> GetBackupBatches(string backupRoot)
    {
        if (!IsSafeBackupRootPath(backupRoot)
            || !NormalizeTransferBackupBatchNames(backupRoot))
        {
            return [];
        }

        var batches = new List<BackupBatchInfo>();

        foreach (var batchPath in Directory.EnumerateDirectories(backupRoot))
        {
            if (!IsDirectBackupBatchPath(backupRoot, batchPath))
            {
                continue;
            }

            var batchTime = GetBackupBatchTime(batchPath);
            var fileCount = 0;
            long totalBytes = 0;
            var deletionFileCount = 0;
            long deletionTotalBytes = 0;
            foreach (var file in Directory.EnumerateFiles(batchPath, "*", SearchOption.AllDirectories))
            {
                var length = new FileInfo(file).Length;
                deletionFileCount++;
                deletionTotalBytes += length;
                if (length <= 0 || !AudioExtensions.Contains(Path.GetExtension(file)))
                {
                    continue;
                }

                fileCount++;
                totalBytes += length;
            }

            if (fileCount == 0)
            {
                continue;
            }

            batches.Add(new BackupBatchInfo(
                batchPath,
                batchTime,
                fileCount,
                totalBytes,
                deletionFileCount,
                deletionTotalBytes));
        }

        return batches
            .OrderByDescending(batch => batch.BatchTime)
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
                if (!IsDirectBackupBatchPath(backupRoot, batch.Path))
                {
                    failures.Add($"{Path.GetFileName(batch.Path)}: path is not a safe backup batch.");
                    continue;
                }

                if (Directory.Exists(batch.Path))
                {
                    Directory.Delete(batch.Path, recursive: true);
                    purgedCount++;
                    fileCount += batch.DeletionFileCount;
                    totalBytes += batch.DeletionTotalBytes;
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
        if (!IsSafeBackupRootPath(backupRoot))
        {
            return false;
        }

        try
        {
            foreach (var batchPath in Directory.EnumerateDirectories(backupRoot).ToList())
            {
                try
                {
                    if (!IsDirectBackupBatchPath(backupRoot, batchPath))
                    {
                        continue;
                    }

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
            return false;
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

    private static bool TryValidateDestinationAncestors(
        string outputRoot,
        string destinationParent,
        out string errorMessage)
    {
        errorMessage = string.Empty;
        var normalizedRoot = Path.GetFullPath(outputRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var current = Path.GetFullPath(destinationParent)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!string.Equals(normalizedRoot, current, StringComparison.OrdinalIgnoreCase)
            && !IsPathWithinDirectory(normalizedRoot, current))
        {
            errorMessage = "destination parent is outside the output folder.";
            return false;
        }

        while (true)
        {
            if (Directory.Exists(current))
            {
                var attributes = File.GetAttributes(current);
                if (IsActualFileSystemLink(current, attributes))
                {
                    errorMessage =
                        $"destination uses a linked folder ({Path.GetRelativePath(normalizedRoot, current)}).";
                    return false;
                }
            }
            else if (File.Exists(current))
            {
                errorMessage =
                    $"destination folder path is occupied by a file ({Path.GetRelativePath(normalizedRoot, current)}).";
                return false;
            }

            if (string.Equals(normalizedRoot, current, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var parent = Directory.GetParent(current);
            if (parent is null)
            {
                errorMessage = "destination ancestry could not be validated.";
                return false;
            }

            current = parent.FullName
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }

    private static bool IsDirectBackupBatchPath(string backupRoot, string batchPath)
    {
        try
        {
            if (!IsSafeBackupRootPath(backupRoot)
                || !Directory.Exists(batchPath)
                || !IsPathWithinDirectory(backupRoot, batchPath)
                || IsSameDirectory(backupRoot, batchPath))
            {
                return false;
            }

            var parent = Directory.GetParent(Path.GetFullPath(batchPath));
            if (parent is null || !IsSameDirectory(backupRoot, parent.FullName))
            {
                return false;
            }

            var attributes = File.GetAttributes(batchPath);
            return !IsActualFileSystemLink(batchPath, attributes)
                && !ContainsUnsafeFileSystemLink(batchPath);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsSafeBackupRootPath(string backupRoot)
    {
        try
        {
            if (!Directory.Exists(backupRoot))
            {
                return false;
            }

            var attributes = File.GetAttributes(backupRoot);
            if (IsActualFileSystemLink(backupRoot, attributes))
            {
                return false;
            }

            var outputRoot = Directory.GetParent(Path.GetFullPath(backupRoot));
            if (outputRoot is null || !Directory.Exists(outputRoot.FullName))
            {
                return false;
            }

            var outputAttributes = File.GetAttributes(outputRoot.FullName);
            return !IsActualFileSystemLink(outputRoot.FullName, outputAttributes);
        }
        catch
        {
            return false;
        }
    }

    private static bool ContainsUnsafeFileSystemLink(string rootDirectory)
    {
        var pendingDirectories = new Stack<string>();
        pendingDirectories.Push(rootDirectory);
        while (pendingDirectories.Count > 0)
        {
            var directory = pendingDirectories.Pop();
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory, "*", SearchOption.TopDirectoryOnly))
            {
                var attributes = File.GetAttributes(entry);
                if (IsActualFileSystemLink(entry, attributes))
                {
                    return true;
                }

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pendingDirectories.Push(entry);
                }
            }
        }

        return false;
    }

    private static bool IsActualFileSystemLink(string path, FileAttributes attributes)
    {
        if ((attributes & FileAttributes.ReparsePoint) == 0)
        {
            return false;
        }

        FileSystemInfo info = (attributes & FileAttributes.Directory) != 0
            ? new DirectoryInfo(path)
            : new FileInfo(path);
        if (info.LinkTarget is not null)
        {
            return true;
        }

        try
        {
            return info.ResolveLinkTarget(returnFinalTarget: false) is not null;
        }
        catch
        {
            // Cloud placeholder reparse points (for example OneDrive Files On-Demand)
            // are contained entries, not filesystem links.
            return false;
        }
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
        if (_isBackupActionRunning)
        {
            MessageBox.Show(
                "Wait for the backup restore or deletion to finish before creating a transfer link.",
                "Backup Action In Progress",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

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

        var selectedSize = selectedItems.Sum(item => item.Length);
        var confirmation = MessageBox.Show(
            $"Create a private link for {selectedItems.Count} file(s), {FormatBytes(selectedSize)}?\n\n" +
            $"After a successful phone download, the originals will move into {TransferBackupFolderName}.",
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
                selectedSize,
                "create phone transfer ZIP container");

            SetTransferControls(active: true);
            var selectedTitle = _titleBox.SelectedItem as TransferTitleOption;
            var archiveTitle = selectedTitle?.DisplayName ?? "Audio Files";
            var bulkSelectCount = _lastBulkSelectCount.HasValue && selectedItems.Count <= _lastBulkSelectCount.Value
                ? _lastBulkSelectCount
                : null;
            var payload = CreatePayload(selectedItems, archiveTitle, selectedTitle?.Key, bulkSelectCount);
            _activePayload = payload;
            var token = CreateToken();
            var ipAddress = GetLocalIPv4Address();
            _server = TransferServer.Start(
                payload,
                token,
                ipAddress,
                _outputRoot,
                TimeSpan.FromMinutes(ShareInactivityTimeoutMinutes),
                result => HandleTransferFinished(payload, result));
            var url = $"http://{ipAddress}:{_server.Port}/{token}/";
            _server.SetDisplayUrl(url);
            _urlBox.Text = url;
            _copyLinkButton.Enabled = true;
            SetQrCode(url);
            _shareTimeoutTimer.Start();
            UpdateTransferStatus(_server.GetSnapshot());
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

    private void HandleTransferFinished(TransferPayload payload, TransferResult result)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }

        if (InvokeRequired)
        {
            try
            {
                BeginInvoke(() => HandleTransferFinished(payload, result));
            }
            catch (InvalidOperationException)
            {
                // The transfer window closed while the final socket write completed.
            }

            return;
        }

        if (!ReferenceEquals(_activePayload, payload))
        {
            return;
        }

        if (!result.Success || result.Files.Count == 0)
        {
            _statusLabel.Text = $"Transfer did not finish: {result.Message}";
            _transferDetailLabel.Text = "The prepared archive remains available. Retry from the phone before the inactivity window closes.";
            _log($"Phone transfer did not finish: {result.Message}");
            return;
        }

        _statusLabel.Text = "Download finished. Moving originals into the transfer backup...";
        _transferDetailLabel.Text = "The secure link is closing after the completed download.";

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
            CloseCompletedShareLink();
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
            CloseCompletedShareLink();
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
        var destinationParent = Path.GetDirectoryName(destinationPath) ?? transferBackupFolder;
        if (!TryValidateDestinationAncestors(_outputRoot, destinationParent, out var destinationError))
        {
            throw new IOException($"The transfer backup path is not safe: {destinationError}");
        }

        Directory.CreateDirectory(destinationParent);
        if (!TryValidateDestinationAncestors(_outputRoot, destinationParent, out destinationError))
        {
            throw new IOException($"The transfer backup path is not safe: {destinationError}");
        }

        File.Move(file.SourcePath, destinationPath);
    }

    private static string GetUniqueDestinationPath(string destinationPath)
    {
        if (!File.Exists(destinationPath) && !Directory.Exists(destinationPath))
        {
            return destinationPath;
        }

        var directory = Path.GetDirectoryName(destinationPath) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(destinationPath);
        var extension = Path.GetExtension(destinationPath);

        for (var suffix = 2; suffix < 10000; suffix++)
        {
            var candidate = Path.Combine(directory, $"{name}-{suffix}{extension}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        while (true)
        {
            var fallback = Path.Combine(directory, $"{name}-{Guid.NewGuid():N}{extension}");
            if (!File.Exists(fallback) && !Directory.Exists(fallback))
            {
                return fallback;
            }
        }
    }

    private void StopShare()
    {
        _shareTimeoutTimer.Stop();
        _server?.Dispose();
        _server = null;
        _activePayload = null;

        SetTransferControls(active: false);
        ClearQrCode();
        _statusLabel.Text = "Ready to create a secure link.";
        _transferDetailLabel.Text = "The archive is prepared when the phone begins its download.";
        _expiryLabel.Text = $"Links close after {ShareInactivityTimeoutMinutes} minutes without activity. Active downloads never expire.";
        _transferProgressBar.Visible = false;
        _transferProgressBar.Value = 0;
        _urlBox.Clear();
        _copyLinkButton.Enabled = false;
    }

    private void ShareTimeoutTimerTick(object? sender, EventArgs e)
    {
        var server = _server;
        if (server is null)
        {
            _shareTimeoutTimer.Stop();
            return;
        }

        var snapshot = server.GetSnapshot();
        UpdateTransferStatus(snapshot);
        if (!server.TryExpireIfInactive(DateTimeOffset.UtcNow))
        {
            return;
        }

        if (!ReferenceEquals(_server, server))
        {
            return;
        }

        _shareTimeoutTimer.Stop();
        _server = null;
        _activePayload = null;
        SetTransferControls(active: false);
        ClearQrCode();
        _urlBox.Clear();
        _copyLinkButton.Enabled = false;
        _transferProgressBar.Visible = false;
        _transferProgressBar.Value = 0;
        _statusLabel.Text = "Secure link expired because it was inactive.";
        _transferDetailLabel.Text = "Select the files again and create a new private link when you are ready.";
        _expiryLabel.Text = $"Expired after {ShareInactivityTimeoutMinutes} minutes without a request.";
        _log($"Phone transfer expired after {ShareInactivityTimeoutMinutes} minutes of inactivity.");
    }

    private void UpdateTransferStatus(TransferServerSnapshot snapshot)
    {
        switch (snapshot.Phase)
        {
            case TransferServerPhase.PreparingArchive:
                _statusLabel.Text = "Preparing the ZIP container...";
                _transferDetailLabel.Text =
                    $"{FormatBytes(snapshot.ProcessedBytes)} of {FormatBytes(snapshot.TotalBytes)} copied into the archive.";
                break;
            case TransferServerPhase.Downloading:
                _statusLabel.Text = snapshot.ProcessedBytes > 0
                    ? "Downloading to the phone..."
                    : "Phone connected. Starting download...";
                _transferDetailLabel.Text =
                    $"{FormatBytes(snapshot.ProcessedBytes)} of {FormatBytes(snapshot.TotalBytes)} sent. Range resume is available.";
                break;
            case TransferServerPhase.RetryAvailable:
                _statusLabel.Text = "Download interrupted. The link is ready for a retry.";
                _transferDetailLabel.Text = string.IsNullOrWhiteSpace(snapshot.Detail)
                    ? "Open the same link on the phone to resume or restart the download."
                    : snapshot.Detail;
                break;
            case TransferServerPhase.Completed:
                _statusLabel.Text = "Download finished. Finalizing the transfer...";
                _transferDetailLabel.Text = "The originals are being moved into the recoverable backup.";
                break;
            default:
                _statusLabel.Text = "Secure link ready. Scan the QR code to continue.";
                _transferDetailLabel.Text =
                    $"{_activePayload?.Files.Count ?? 0} file(s), " +
                    $"{FormatBytes(_activePayload?.Files.Sum(file => file.Length) ?? 0)}. The ZIP is prepared on the first download request.";
                break;
        }

        var showProgress = snapshot.Phase is TransferServerPhase.PreparingArchive or TransferServerPhase.Downloading;
        _transferProgressBar.Visible = showProgress;
        if (showProgress)
        {
            var percent = snapshot.TotalBytes <= 0
                ? 0
                : (int)Math.Clamp(snapshot.ProcessedBytes * 100.0 / snapshot.TotalBytes, 0, 100);
            _transferProgressBar.Value = percent;
        }

        if (snapshot.IsBusy)
        {
            _expiryLabel.Text = "Expiry is paused while the ZIP is being prepared or downloaded.";
            return;
        }

        var remaining = snapshot.ExpiresAtUtc - DateTimeOffset.UtcNow;
        if (remaining < TimeSpan.Zero)
        {
            remaining = TimeSpan.Zero;
        }

        _expiryLabel.Text =
            $"Inactive link closes in {(int)remaining.TotalMinutes:00}:{remaining.Seconds:00}. " +
            "Each valid request refreshes the 60-minute window.";
    }

    private void CloseCompletedShareLink()
    {
        _shareTimeoutTimer.Stop();
        _server?.Dispose();
        _server = null;
        _activePayload = null;
        SetTransferControls(active: false);
        ClearQrCode();
        _urlBox.Clear();
        _copyLinkButton.Enabled = false;
        _transferProgressBar.Visible = false;
        _transferProgressBar.Value = 0;
        _expiryLabel.Text = "Download complete. The private link is now closed.";
    }

    private void SetTransferControls(bool active)
    {
        var canSelectFiles = !active && !_isBackupActionRunning;
        _shareButton.Enabled = canSelectFiles;
        _stopButton.Enabled = active;
        _refreshButton.Enabled = canSelectFiles;
        _select50Button.Enabled = canSelectFiles;
        _select100Button.Enabled = canSelectFiles;
        _selectAllButton.Enabled = canSelectFiles;
        _clearButton.Enabled = canSelectFiles;
        _fileList.Enabled = canSelectFiles;
        _titleBox.Enabled = canSelectFiles && _titleBox.Items.Count > 0;
        _copyLinkButton.Enabled = active && !string.IsNullOrWhiteSpace(_urlBox.Text);
        SetBackupButtonsEnabled(canSelectFiles && HasTransferBackupFiles());
        UpdateDeleteNovelButtonState();
    }

    private void SetBackupActionRunning(bool running)
    {
        _isBackupActionRunning = running;
        SetTransferControls(_server is not null);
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

    private sealed record BackupBatchInfo(
        string Path,
        DateTime BatchTime,
        int FileCount,
        long TotalBytes,
        int DeletionFileCount,
        long DeletionTotalBytes);

    private sealed record BackupPurgeResult(int PurgedCount, int FileCount, long TotalBytes, List<string> Failures);

    private sealed record TransferPayload(List<TransferDownload> Files, string ArchiveName, string? TitleKey, int? BulkSelectCount, string BackupTitle);

    private sealed record TransferResult(bool Success, string Message, IReadOnlyList<TransferDownload> Files);

    private enum TransferServerPhase
    {
        Waiting,
        PreparingArchive,
        Downloading,
        RetryAvailable,
        Completed
    }

    private sealed record TransferServerSnapshot(
        TransferServerPhase Phase,
        long ProcessedBytes,
        long TotalBytes,
        DateTimeOffset ExpiresAtUtc,
        bool IsBusy,
        string Detail);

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
        private const int CopyBufferSize = 1024 * 1024;
        private static readonly TimeSpan RequestHeaderTimeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan TransferStallTimeout = TimeSpan.FromMinutes(10);

        private readonly TransferPayload _payload;
        private readonly string _token;
        private readonly string _storageRoot;
        private readonly TimeSpan _inactivityTimeout;
        private readonly Action<TransferResult> _onFinished;
        private readonly CancellationTokenSource _lifetimeCts = new();
        private readonly TcpListener _listener;
        private readonly SemaphoreSlim _downloadGate = new(1, 1);
        private readonly object _stateGate = new();

        private int _disposed;
        private int _completionSignaled;
        private int _activeRequests;
        private bool _downloadBusy;
        private DateTimeOffset _lastActivityUtc;
        private TransferServerPhase _phase = TransferServerPhase.Waiting;
        private long _processedBytes;
        private long _totalBytes;
        private long _contiguousDeliveredBytes;
        private string _detail = string.Empty;
        private string _displayUrl = string.Empty;
        private PreparedArchive? _preparedArchive;

        private TransferServer(
            TransferPayload payload,
            string token,
            IPAddress bindAddress,
            string storageRoot,
            TimeSpan inactivityTimeout,
            Action<TransferResult> onFinished)
        {
            _payload = payload;
            _token = token;
            _storageRoot = storageRoot;
            _inactivityTimeout = inactivityTimeout;
            _onFinished = onFinished;
            _lastActivityUtc = DateTimeOffset.UtcNow;
            _totalBytes = payload.Files.Sum(file => file.Length);
            _listener = new TcpListener(bindAddress, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoopAsync);
        }

        public int Port { get; }

        public static TransferServer Start(
            TransferPayload payload,
            string token,
            IPAddress bindAddress,
            string storageRoot,
            TimeSpan inactivityTimeout,
            Action<TransferResult> onFinished)
        {
            if (payload.Files.Count == 0)
            {
                throw new InvalidOperationException("No files were selected for transfer.");
            }

            foreach (var file in payload.Files)
            {
                if (!File.Exists(file.SourcePath))
                {
                    throw new FileNotFoundException("A selected file is no longer available.", file.SourcePath);
                }
            }

            if (inactivityTimeout <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(inactivityTimeout));
            }

            return new TransferServer(payload, token, bindAddress, storageRoot, inactivityTimeout, onFinished);
        }

        public void SetDisplayUrl(string url)
        {
            lock (_stateGate)
            {
                _displayUrl = url;
            }
        }

        public TransferServerSnapshot GetSnapshot()
        {
            lock (_stateGate)
            {
                return new TransferServerSnapshot(
                    _phase,
                    _processedBytes,
                    _totalBytes,
                    _lastActivityUtc + _inactivityTimeout,
                    _downloadBusy,
                    _detail);
            }
        }

        public bool TryExpireIfInactive(DateTimeOffset nowUtc)
        {
            lock (_stateGate)
            {
                if (Volatile.Read(ref _disposed) != 0
                    || _phase == TransferServerPhase.Completed
                    || _downloadBusy
                    || _activeRequests > 0
                    || nowUtc < _lastActivityUtc + _inactivityTimeout)
                {
                    return false;
                }

                if (Interlocked.CompareExchange(ref _disposed, 1, 0) != 0)
                {
                    return false;
                }
            }

            StopCore();
            return true;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            StopCore();
        }

        private void StopCore()
        {
            try
            {
                _lifetimeCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The source is intentionally retained until all client work exits.
            }

            try
            {
                _listener.Stop();
            }
            catch
            {
                // Listener may already be stopped after a completed or expired link.
            }

            CleanupPreparedArchive();
        }

        private async Task AcceptLoopAsync()
        {
            while (!_lifetimeCts.IsCancellationRequested)
            {
                TcpClient? client = null;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_lifetimeCts.Token);
                    client.NoDelay = true;
                    client.SendBufferSize = CopyBufferSize;
                    _ = ProcessClientAsync(client);
                    client = null;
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
            if (!TryBeginRequest())
            {
                client.Dispose();
                return;
            }

            var refreshActivity = false;
            using (client)
            using (var stream = client.GetStream())
            {
                try
                {
                    using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
                    requestCts.CancelAfter(RequestHeaderTimeout);
                    var request = await ReadRequestAsync(stream, requestCts.Token);
                    if (request is null)
                    {
                        return;
                    }

                    if (!string.Equals(request.Method, "GET", StringComparison.OrdinalIgnoreCase))
                    {
                        await WriteTextResponseAsync(stream, "405 Method Not Allowed", "Only GET is supported.", _lifetimeCts.Token);
                        return;
                    }

                    if (request.Path == "/favicon.ico")
                    {
                        await WriteTextResponseAsync(stream, "404 Not Found", "Not found.", _lifetimeCts.Token);
                        return;
                    }

                    var expectedRoot = $"/{_token}/";
                    if (request.Path == $"/{_token}" || request.Path == expectedRoot)
                    {
                        refreshActivity = true;
                        RefreshActivity();
                        await WriteLandingPageAsync(stream, _lifetimeCts.Token);
                        return;
                    }

                    if (request.Path != $"/{_token}/download")
                    {
                        await WriteTextResponseAsync(stream, "404 Not Found", "This transfer link is not valid.", _lifetimeCts.Token);
                        return;
                    }

                    refreshActivity = true;
                    RefreshActivity();
                    if (Volatile.Read(ref _completionSignaled) != 0)
                    {
                        await WriteTextResponseAsync(stream, "410 Gone", "This transfer has already completed.", _lifetimeCts.Token);
                        return;
                    }

                    var sendResult = await SendZipArchiveAsync(stream, request.Headers, _lifetimeCts.Token);
                    if (sendResult.Completed
                        && Interlocked.CompareExchange(ref _completionSignaled, 1, 0) == 0)
                    {
                        SetPhase(TransferServerPhase.Completed, sendResult.ArchiveLength, sendResult.ArchiveLength, string.Empty);
                        _onFinished(new TransferResult(true, "Archive download finished.", sendResult.Files));
                    }
                }
                catch (OperationCanceledException) when (_lifetimeCts.IsCancellationRequested)
                {
                    // Manual stop, form close, or idle expiry intentionally ends the request.
                }
                catch (Exception ex)
                {
                    if (!_lifetimeCts.IsCancellationRequested)
                    {
                        SetRetryAvailable($"The connection ended before the download finished: {ex.GetBaseException().Message}");
                        _onFinished(new TransferResult(false, ex.GetBaseException().Message, []));
                    }
                }
                finally
                {
                    EndRequest(refreshActivity);
                }
            }
        }

        private bool TryBeginRequest()
        {
            lock (_stateGate)
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    return false;
                }

                _activeRequests++;
                return true;
            }
        }

        private void EndRequest(bool refreshActivity)
        {
            lock (_stateGate)
            {
                _activeRequests = Math.Max(0, _activeRequests - 1);
                if (refreshActivity && Volatile.Read(ref _disposed) == 0)
                {
                    _lastActivityUtc = DateTimeOffset.UtcNow;
                }
            }
        }

        private void RefreshActivity()
        {
            lock (_stateGate)
            {
                if (Volatile.Read(ref _disposed) == 0)
                {
                    _lastActivityUtc = DateTimeOffset.UtcNow;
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
            var selectedCount = availableFiles.Count;
            var totalSize = WebUtility.HtmlEncode(FormatBytes(availableFiles.Sum(file => file.Length)));
            string displayUrl;
            lock (_stateGate)
            {
                displayUrl = WebUtility.HtmlEncode(_displayUrl);
            }

            var downloadControl = availableFiles.Count == 0
                ? "<div class=\"unavailable\">The selected files are no longer available.</div>"
                : $$"""
                    <a class="download" href="{{archiveUrl}}">
                        Download ZIP
                        <span>{{archiveName}}</span>
                    </a>
                    """;
            var html = $$"""
                <!doctype html>
                <html lang="en">
                <head>
                    <meta charset="utf-8">
                    <meta name="viewport" content="width=device-width, initial-scale=1">
                    <title>Kiskadee Phone Transfer</title>
                    <style>
                        :root { color-scheme: light; }
                        * { box-sizing: border-box; }
                        body { margin: 0; padding: 24px 16px; font-family: system-ui, -apple-system, "Segoe UI", sans-serif; color: #163448; background: #f4f7f9; }
                        main { max-width: 580px; margin: 0 auto; }
                        .brand { margin-bottom: 16px; color: #128479; font-size: 13px; font-weight: 800; letter-spacing: .08em; text-transform: uppercase; }
                        .card { padding: 24px; background: #fff; border: 1px solid #d8e1e6; border-radius: 14px; box-shadow: 0 8px 30px rgba(22,52,72,.08); }
                        h1 { margin: 0 0 8px; font-size: 28px; line-height: 1.2; }
                        p { margin: 8px 0; color: #526976; line-height: 1.55; }
                        .facts { margin: 18px 0; padding: 14px; background: #f3f8f8; border-radius: 10px; color: #294958; font-weight: 650; }
                        .download { display: block; padding: 17px 18px; margin: 18px 0 12px; background: #128479; color: #fff; border-radius: 10px; text-decoration: none; font-size: 19px; font-weight: 800; text-align: center; }
                        .download:focus, .download:hover { background: #0e6f67; outline: 3px solid rgba(18,132,121,.2); }
                        .download span { display: block; margin-top: 4px; font-size: 13px; font-weight: 550; opacity: .92; overflow-wrap: anywhere; }
                        .note { padding-top: 12px; border-top: 1px solid #e4eaed; font-size: 14px; }
                        .unavailable { margin-top: 18px; padding: 14px; color: #7c3437; background: #fff1f1; border-radius: 8px; }
                        .url { margin-top: 14px; color: #71838d; font-size: 11px; overflow-wrap: anywhere; }
                    </style>
                </head>
                <body>
                    <main>
                        <div class="brand">Kiskadee &middot; Private local transfer</div>
                        <section class="card">
                            <h1>Download audio archive</h1>
                            <p>The computer will prepare one no-compression ZIP containing the selected completed audio.</p>
                            <div class="facts">{{selectedCount}} audio file(s) &middot; about {{totalSize}}</div>
                            {{downloadControl}}
                            <p class="note">Keep Kiskadee open until the download finishes. The link does not expire while the ZIP is being prepared or sent, and interrupted downloads support byte-range resume.</p>
                            <div class="url">{{displayUrl}}</div>
                        </section>
                    </main>
                </body>
                </html>
                """;
            await WriteBytesResponseAsync(
                stream,
                "200 OK",
                "text/html; charset=utf-8",
                Encoding.UTF8.GetBytes(html),
                null,
                token);
        }

        private async Task<ArchiveSendResult> SendZipArchiveAsync(
            NetworkStream stream,
            IReadOnlyDictionary<string, string> requestHeaders,
            CancellationToken lifetimeToken)
        {
            if (!await _downloadGate.WaitAsync(0, lifetimeToken))
            {
                await WriteTextResponseAsync(
                    stream,
                    "409 Conflict",
                    "Another download is already active. Wait for it to finish or stop it on the computer.",
                    lifetimeToken);
                return ArchiveSendResult.NotCompleted;
            }

            SetDownloadBusy(true);
            using var transferCts = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken);
            transferCts.CancelAfter(TransferStallTimeout);
            var token = transferCts.Token;

            try
            {
                var prepared = await GetOrCreatePreparedArchiveAsync(
                    () => transferCts.CancelAfter(TransferStallTimeout),
                    token);
                if (!TryResolveByteRange(
                        requestHeaders.TryGetValue("Range", out var rangeHeader) ? rangeHeader : null,
                        prepared.Length,
                        out var range,
                        out var isPartial))
                {
                    await WriteRangeNotSatisfiableAsync(stream, prepared.Length, token);
                    SetRetryAvailable("The phone requested an invalid byte range. Retry the download from the same page.");
                    return ArchiveSendResult.NotCompleted;
                }

                SetPhase(TransferServerPhase.Downloading, range.Start, prepared.Length, string.Empty);
                var status = isPartial ? "206 Partial Content" : "200 OK";
                var contentRange = isPartial ? $"bytes {range.Start}-{range.End}/{prepared.Length}" : null;
                var header = BuildHeader(
                    status,
                    "application/zip",
                    range.Length,
                    _payload.ArchiveName,
                    acceptRanges: true,
                    contentRange);
                await stream.WriteAsync(Encoding.ASCII.GetBytes(header), token);
                transferCts.CancelAfter(TransferStallTimeout);

                await using var fileStream = new FileStream(
                    prepared.Path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    CopyBufferSize,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                fileStream.Position = range.Start;
                var buffer = new byte[CopyBufferSize];
                var remaining = range.Length;
                var overallPosition = range.Start;
                while (remaining > 0)
                {
                    var requested = (int)Math.Min(buffer.Length, remaining);
                    var read = await fileStream.ReadAsync(buffer.AsMemory(0, requested), token);
                    if (read == 0)
                    {
                        throw new EndOfStreamException("The prepared ZIP ended before the requested range was complete.");
                    }

                    var writeStart = overallPosition;
                    await stream.WriteAsync(buffer.AsMemory(0, read), token);
                    remaining -= read;
                    overallPosition += read;
                    RecordDeliveredRange(writeStart, overallPosition);
                    SetPhase(TransferServerPhase.Downloading, overallPosition, prepared.Length, string.Empty);
                    transferCts.CancelAfter(TransferStallTimeout);
                }

                await stream.FlushAsync(token);
                transferCts.CancelAfter(TransferStallTimeout);
                if (GetContiguousDeliveredBytes() >= prepared.Length)
                {
                    return new ArchiveSendResult(true, prepared.Files, prepared.Length);
                }

                SetRetryAvailable(
                    $"Sent bytes {range.Start}-{range.End}. The link remains available for the rest of the archive.");
                return ArchiveSendResult.NotCompleted;
            }
            catch (OperationCanceledException ex) when (!lifetimeToken.IsCancellationRequested)
            {
                SetRetryAvailable(
                    $"No archive progress was detected for {TransferStallTimeout.TotalMinutes:0} minutes. Retry from the phone.");
                throw new IOException("The transfer stopped because no data moved for several minutes.", ex);
            }
            finally
            {
                SetDownloadBusy(false);
                _downloadGate.Release();
                if (Volatile.Read(ref _disposed) != 0)
                {
                    CleanupPreparedArchive();
                }
            }
        }

        private async Task<PreparedArchive> GetOrCreatePreparedArchiveAsync(Action reportProgress, CancellationToken token)
        {
            lock (_stateGate)
            {
                if (_preparedArchive is not null && File.Exists(_preparedArchive.Path))
                {
                    return _preparedArchive;
                }
            }

            var availableFiles = _payload.Files
                .Where(file => !file.WasMovedToBackup && File.Exists(file.SourcePath))
                .ToList();
            if (availableFiles.Count == 0)
            {
                throw new FileNotFoundException("The selected files are no longer available.");
            }

            var estimatedBytes = availableFiles.Sum(file => file.Length);
            ProgramStorageBudget.EnsureWithinBudget(
                _storageRoot,
                estimatedBytes,
                "create phone transfer ZIP container");
            EnsureTemporaryDriveSpace(estimatedBytes);

            var tempPath = Path.Combine(Path.GetTempPath(), $"KiskadeePhoneTransfer_{Guid.NewGuid():N}.zip");
            lock (_stateGate)
            {
                _contiguousDeliveredBytes = 0;
            }
            SetPhase(TransferServerPhase.PreparingArchive, 0, estimatedBytes, string.Empty);
            try
            {
                await CreateZipArchiveAsync(
                    tempPath,
                    availableFiles,
                    processedBytes =>
                    {
                        SetPhase(TransferServerPhase.PreparingArchive, processedBytes, estimatedBytes, string.Empty);
                        reportProgress();
                    },
                    token);

                var info = new FileInfo(tempPath);
                if (!info.Exists || info.Length <= 0)
                {
                    throw new InvalidDataException("The temporary phone-transfer ZIP was not created correctly.");
                }

                var prepared = new PreparedArchive(tempPath, info.Length, availableFiles);
                lock (_stateGate)
                {
                    if (Volatile.Read(ref _disposed) != 0)
                    {
                        throw new OperationCanceledException(token);
                    }

                    _preparedArchive = prepared;
                }

                return prepared;
            }
            catch
            {
                TryDeleteTempFile(tempPath);
                throw;
            }
        }

        private static async Task CreateZipArchiveAsync(
            string zipPath,
            IReadOnlyList<TransferDownload> files,
            Action<long> reportProgress,
            CancellationToken token)
        {
            await using var zipStream = new FileStream(
                zipPath,
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.None,
                CopyBufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: true);
            var buffer = new byte[CopyBufferSize];
            long processedBytes = 0;

            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                var entry = archive.CreateEntry(file.DownloadName, CompressionLevel.NoCompression);
                await using var entryStream = entry.Open();
                await using var sourceStream = new FileStream(
                    file.SourcePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    CopyBufferSize,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                while (true)
                {
                    var read = await sourceStream.ReadAsync(buffer, token);
                    if (read == 0)
                    {
                        break;
                    }

                    await entryStream.WriteAsync(buffer.AsMemory(0, read), token);
                    processedBytes += read;
                    reportProgress(processedBytes);
                }
            }
        }

        private static void EnsureTemporaryDriveSpace(long estimatedArchiveBytes)
        {
            try
            {
                var tempRoot = Path.GetPathRoot(Path.GetFullPath(Path.GetTempPath()));
                if (string.IsNullOrWhiteSpace(tempRoot))
                {
                    return;
                }

                var availableBytes = new DriveInfo(tempRoot).AvailableFreeSpace;
                const long safetyReserve = 64L * 1024 * 1024;
                var requiredBytes = estimatedArchiveBytes > long.MaxValue - safetyReserve
                    ? long.MaxValue
                    : estimatedArchiveBytes + safetyReserve;
                if (availableBytes < requiredBytes)
                {
                    throw new IOException(
                        $"The temporary drive does not have enough free space for the ZIP. " +
                        $"Required: {FormatBytes(requiredBytes)}. Available: {FormatBytes(availableBytes)}.");
                }
            }
            catch (IOException)
            {
                throw;
            }
            catch
            {
                // If Windows cannot report the temp drive, archive creation remains the authoritative check.
            }
        }

        private void CleanupPreparedArchive()
        {
            string? path;
            lock (_stateGate)
            {
                path = _preparedArchive?.Path;
            }

            if (string.IsNullOrWhiteSpace(path) || !TryDeleteTempFile(path))
            {
                return;
            }

            lock (_stateGate)
            {
                if (string.Equals(_preparedArchive?.Path, path, StringComparison.OrdinalIgnoreCase))
                {
                    _preparedArchive = null;
                }
            }
        }

        private static bool TryDeleteTempFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }

                return true;
            }
            catch
            {
                // An active range response may still have the archive open; its finally block retries.
                return false;
            }
        }

        private void SetDownloadBusy(bool busy)
        {
            lock (_stateGate)
            {
                _downloadBusy = busy;
            }
        }

        private void SetPhase(TransferServerPhase phase, long processedBytes, long totalBytes, string detail)
        {
            lock (_stateGate)
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    return;
                }

                _phase = phase;
                _processedBytes = Math.Max(0, processedBytes);
                _totalBytes = Math.Max(0, totalBytes);
                _detail = detail;
            }
        }

        private void SetRetryAvailable(string detail)
        {
            lock (_stateGate)
            {
                if (Volatile.Read(ref _disposed) != 0 || _phase == TransferServerPhase.Completed)
                {
                    return;
                }

                _phase = TransferServerPhase.RetryAvailable;
                _detail = detail;
            }
        }

        private void RecordDeliveredRange(long start, long endExclusive)
        {
            lock (_stateGate)
            {
                if (start <= _contiguousDeliveredBytes && endExclusive > _contiguousDeliveredBytes)
                {
                    _contiguousDeliveredBytes = endExclusive;
                }
            }
        }

        private long GetContiguousDeliveredBytes()
        {
            lock (_stateGate)
            {
                return _contiguousDeliveredBytes;
            }
        }

        private static bool TryResolveByteRange(
            string? headerValue,
            long fullLength,
            out ByteRange range,
            out bool isPartial)
        {
            range = new ByteRange(0, Math.Max(0, fullLength - 1));
            isPartial = false;
            if (string.IsNullOrWhiteSpace(headerValue))
            {
                return fullLength > 0;
            }

            var value = headerValue.Trim();
            if (!value.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)
                || value.Contains(','))
            {
                return false;
            }

            var specification = value[6..].Trim();
            var dashIndex = specification.IndexOf('-');
            if (dashIndex < 0)
            {
                return false;
            }

            var startText = specification[..dashIndex].Trim();
            var endText = specification[(dashIndex + 1)..].Trim();
            long start;
            long end;
            if (startText.Length == 0)
            {
                if (!long.TryParse(endText, NumberStyles.None, CultureInfo.InvariantCulture, out var suffixLength)
                    || suffixLength <= 0)
                {
                    return false;
                }

                suffixLength = Math.Min(suffixLength, fullLength);
                start = fullLength - suffixLength;
                end = fullLength - 1;
            }
            else
            {
                if (!long.TryParse(startText, NumberStyles.None, CultureInfo.InvariantCulture, out start)
                    || start < 0
                    || start >= fullLength)
                {
                    return false;
                }

                if (endText.Length == 0)
                {
                    end = fullLength - 1;
                }
                else if (!long.TryParse(endText, NumberStyles.None, CultureInfo.InvariantCulture, out end)
                         || end < start)
                {
                    return false;
                }

                end = Math.Min(end, fullLength - 1);
            }

            range = new ByteRange(start, end);
            isPartial = true;
            return true;
        }

        private static async Task WriteRangeNotSatisfiableAsync(
            NetworkStream stream,
            long fullLength,
            CancellationToken token)
        {
            var body = Encoding.UTF8.GetBytes("The requested byte range is not available.");
            var header = BuildHeader(
                "416 Range Not Satisfiable",
                "text/plain; charset=utf-8",
                body.Length,
                null,
                acceptRanges: true,
                $"bytes */{fullLength}");
            await stream.WriteAsync(Encoding.ASCII.GetBytes(header), token);
            await stream.WriteAsync(body, token);
            await stream.FlushAsync(token);
        }

        private static async Task WriteTextResponseAsync(
            NetworkStream stream,
            string status,
            string message,
            CancellationToken token)
        {
            await WriteBytesResponseAsync(
                stream,
                status,
                "text/plain; charset=utf-8",
                Encoding.UTF8.GetBytes(message),
                null,
                token);
        }

        private static async Task WriteBytesResponseAsync(
            NetworkStream stream,
            string status,
            string contentType,
            byte[] body,
            string? downloadName,
            CancellationToken token)
        {
            var header = BuildHeader(status, contentType, body.Length, downloadName);
            await stream.WriteAsync(Encoding.ASCII.GetBytes(header), token);
            await stream.WriteAsync(body, token);
            await stream.FlushAsync(token);
        }

        private static string BuildHeader(
            string status,
            string contentType,
            long contentLength,
            string? downloadName,
            bool acceptRanges = false,
            string? contentRange = null)
        {
            var builder = new StringBuilder()
                .Append("HTTP/1.1 ").Append(status).Append("\r\n")
                .Append("Content-Type: ").Append(contentType).Append("\r\n")
                .Append("Content-Length: ").Append(contentLength.ToString(CultureInfo.InvariantCulture)).Append("\r\n")
                .Append("Connection: close\r\n")
                .Append("X-Content-Type-Options: nosniff\r\n")
                .Append("Cache-Control: no-store\r\n")
                .Append("Referrer-Policy: no-referrer\r\n")
                .Append("X-Frame-Options: DENY\r\n")
                .Append("Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'\r\n");

            if (acceptRanges)
            {
                builder.Append("Accept-Ranges: bytes\r\n");
            }

            if (!string.IsNullOrWhiteSpace(contentRange))
            {
                builder.Append("Content-Range: ").Append(contentRange).Append("\r\n");
            }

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

        private static async Task<HttpRequest?> ReadRequestAsync(NetworkStream stream, CancellationToken token)
        {
            var requestLine = await ReadRequestLineAsync(stream, token);
            if (string.IsNullOrWhiteSpace(requestLine))
            {
                return null;
            }

            var requestParts = requestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (requestParts.Length < 2)
            {
                return null;
            }

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < 200; index++)
            {
                var line = await ReadRequestLineAsync(stream, token);
                if (string.IsNullOrEmpty(line))
                {
                    break;
                }

                var separator = line.IndexOf(':');
                if (separator <= 0)
                {
                    continue;
                }

                var name = line[..separator].Trim();
                var value = line[(separator + 1)..].Trim();
                if (name.Length > 0)
                {
                    headers[name] = value;
                }
            }

            var path = requestParts[1].Split('?', 2)[0];
            return new HttpRequest(requestParts[0], path, headers);
        }

        private static async Task<string?> ReadRequestLineAsync(NetworkStream stream, CancellationToken token)
        {
            var bytes = new List<byte>(128);
            var buffer = new byte[1];
            while (bytes.Count < 8192)
            {
                var read = await stream.ReadAsync(buffer, token);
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

        private sealed record PreparedArchive(
            string Path,
            long Length,
            IReadOnlyList<TransferDownload> Files);

        private sealed record HttpRequest(
            string Method,
            string Path,
            IReadOnlyDictionary<string, string> Headers);

        private readonly record struct ByteRange(long Start, long End)
        {
            public long Length => End - Start + 1;
        }

        private sealed record ArchiveSendResult(
            bool Completed,
            IReadOnlyList<TransferDownload> Files,
            long ArchiveLength)
        {
            public static ArchiveSendResult NotCompleted { get; } = new(false, [], 0);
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

public sealed class NovelDeletionRequestedEventArgs(
    string novelKey,
    string novelPath,
    string novelTitle) : EventArgs
{
    public string NovelKey { get; } = novelKey;

    public string NovelPath { get; } = novelPath;

    public string NovelTitle { get; } = novelTitle;
}
