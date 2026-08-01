using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using HtmlAgilityPack;

namespace Kiskadee;

public partial class Form1 : Form
{
    private const string AppName = "Kiskadee";
    private const int MaxUrlHistoryEntries = 20;
    private const int AutoMinAudioWorkers = 3;
    private const int AutoMaxAudioWorkers = 4;
    private const int ManualMinAudioWorkers = 1;
    private const int ManualMaxAudioWorkers = 20;
    private const int FileAccessRetryAttempts = 12;
    private const int MinimumAudioFileBytes = 4096;
    private const int PiperOutputAttempts = 2;
    private const int StableFileRequiredReads = 2;
    private const string DefaultStartUrl = "https://slashrealm.com/novel/aranmtl/chapter-1/";
    private const string TextQueueFolderName = "tts-text-queue";
    private const string TransferBackupFolderName = "_phone_transfer_backup";
    private const string NovelMarkerFileName = ".kiskadee-novel.json";
    private const string RootLogFileName = "Kiskadee.log";
    private static readonly TimeSpan StableFilePollDelay = TimeSpan.FromMilliseconds(150);

    private static string AppVersion => typeof(Form1).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    private readonly HttpClient _httpClient = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.All
    })
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    private readonly Random _random = new();
    private readonly UrlHistoryStore _urlHistory = new(AppName, MaxUrlHistoryEntries, DefaultStartUrl);
    private readonly AppSettingsStore _settingsStore = new(AppName);
    private CancellationTokenSource? _runCts;
    private Task? _runTask;
    private PhoneTransferForm? _phoneTransferForm;
    private string? _activeNovelOutputPath;
    private volatile bool _paused;
    private int _activeSpeechJobs;
    private long _reservedSpeechBytes;
    private readonly object _speechBudgetGate = new();
    private readonly object _rootLogGate = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _outputFileLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<SpeechEngineKind, string> _voiceSelections = [];

    private ComboBox _urlBox = null!;
    private TextBox _outputBox = null!;
    private NumericUpDown _startIndexBox = null!;
    private NumericUpDown _minDelayBox = null!;
    private NumericUpDown _maxDelayBox = null!;
    private NumericUpDown _rateBox = null!;
    private NumericUpDown _volumeBox = null!;
    private NumericUpDown _maxChaptersBox = null!;
    private CheckBox _autoAudioWorkersBox = null!;
    private NumericUpDown _audioWorkersBox = null!;
    private ComboBox _speechEngineBox = null!;
    private ComboBox _voiceBox = null!;
    private Label _rateLabel = null!;
    private Label _speechHintLabel = null!;
    private CheckBox _resumeBox = null!;
    private CheckBox _preferMp3Box = null!;
    private CheckBox _skipNotesBox = null!;
    private CheckBox _editorCleanupBox = null!;
    private CheckBox _localAiEditorBox = null!;
    private Button _startButton = null!;
    private Button _pauseButton = null!;
    private Button _stopButton = null!;
    private Button _openOutputButton = null!;
    private Button _phoneTransferButton = null!;
    private Button _manageNovelsButton = null!;
    private Button _missingChaptersButton = null!;
    private Button _characterDirectoryButton = null!;
    private Label _statusLabel = null!;
    private Label _storageLabel = null!;
    private ProgressBar _progressBar = null!;
    private TextBox _logBox = null!;
    private Panel _contentScrollHost = null!;
    private TableLayoutPanel _contentBody = null!;
    private Control _sourceCard = null!;
    private Control _settingsArea = null!;
    private Control _activityLogCard = null!;
    private System.Windows.Forms.Timer? _activityLogAnimationTimer;
    private bool _activityLogAtTop;
    private bool _activityLogAnimationTargetAtTop;
    private int _activityLogAnimationGeneration;
    private bool _promptedForOutputFolder;
    private string _savedVoiceName = string.Empty;

    public Form1()
    {
        InitializeComponent();
        ConfigureHttpClient();
        BuildUi();
        LoadAppSettings();
        LoadUrlHistory();
        LoadVoices();
        Shown += (_, _) => PromptForDefaultOutputFolderIfMissing();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing
            && _phoneTransferForm is { IsDisposed: false, HasActiveBackupAction: true })
        {
            MessageBox.Show(
                this,
                "Wait for the backup restore or deletion to finish before closing Kiskadee.",
                "Backup Action In Progress",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            e.Cancel = true;
            return;
        }

        if (e.CloseReason == CloseReason.UserClosing
            && _phoneTransferForm is { IsDisposed: false, HasActiveTransfer: true })
        {
            var confirmation = MessageBox.Show(
                this,
                "A phone transfer is still active. Closing Kiskadee will stop ZIP preparation or the current download.\n\nStop the transfer and exit?",
                "Stop Active Transfer?",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);
            if (confirmation != DialogResult.Yes)
            {
                e.Cancel = true;
                return;
            }
        }

        CancelActivityLogAnimation(resetScrollSpace: false);
        SaveCurrentAppSettings();
        base.OnFormClosing(e);
    }

    private void ConfigureHttpClient()
    {
        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/125.0.0.0 Safari/537.36");
        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation(
            "Accept",
            "text/html,application/xhtml+xml,application/xml;q=0.9,image/avif,image/webp,image/apng,*/*;q=0.8");
        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("Cache-Control", "no-cache");
        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("Pragma", "no-cache");
        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("Upgrade-Insecure-Requests", "1");
    }

    private void BuildUi()
    {
        Text = $"Kiskadee v{AppVersion}";
        MinimumSize = new Size(1080, 720);
        Size = new Size(1380, 880);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9.25F);
        Icon = AppLogo.CreateIcon();
        BackColor = Color.FromArgb(246, 247, 251);
        AutoScaleMode = AutoScaleMode.Dpi;
        DoubleBuffered = true;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 252));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Controls.Add(root);

        var sidebar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(15, 25, 45),
            ColumnCount = 1,
            RowCount = 5,
            Padding = new Padding(22, 24, 22, 18),
            Margin = new Padding(0)
        };
        sidebar.RowStyles.Add(new RowStyle(SizeType.Absolute, 82));
        sidebar.RowStyles.Add(new RowStyle(SizeType.Absolute, 92));
        sidebar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        sidebar.RowStyles.Add(new RowStyle(SizeType.Absolute, 212));
        sidebar.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        root.Controls.Add(sidebar, 0, 0);

        var brand = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };
        brand.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 54));
        brand.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        brand.Controls.Add(new PictureBox
        {
            Dock = DockStyle.Fill,
            Image = AppLogo.CreateBitmap(46),
            SizeMode = PictureBoxSizeMode.Zoom,
            Margin = new Padding(0, 0, 10, 12)
        }, 0, 0);
        var brandCopy = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Color.Transparent
        };
        brandCopy.RowStyles.Add(new RowStyle(SizeType.Percent, 58));
        brandCopy.RowStyles.Add(new RowStyle(SizeType.Percent, 42));
        brandCopy.Controls.Add(new Label
        {
            Text = "Kiskadee",
            Dock = DockStyle.Fill,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 16F, FontStyle.Bold),
            TextAlign = ContentAlignment.BottomLeft,
            Margin = new Padding(0)
        }, 0, 0);
        brandCopy.Controls.Add(new Label
        {
            Text = $"AUDIO STUDIO  •  v{AppVersion}",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(142, 164, 196),
            Font = new Font("Segoe UI Semibold", 7.8F, FontStyle.Bold),
            TextAlign = ContentAlignment.TopLeft,
            Margin = new Padding(1, 2, 0, 0)
        }, 0, 1);
        brand.Controls.Add(brandCopy, 1, 0);
        sidebar.Controls.Add(brand, 0, 0);

        var statusCard = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(25, 39, 65),
            ColumnCount = 1,
            RowCount = 2,
            Padding = new Padding(14, 12, 14, 10),
            Margin = new Padding(0, 0, 0, 14)
        };
        _statusLabel = new Label
        {
            Text = "Idle",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(101, 218, 196),
            Font = new Font("Segoe UI Semibold", 10F, FontStyle.Bold),
            TextAlign = ContentAlignment.BottomLeft,
            Margin = new Padding(0),
            AutoEllipsis = true
        };
        _storageLabel = new Label
        {
            Text = "Storage: checking...",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(178, 192, 215),
            TextAlign = ContentAlignment.TopLeft,
            Margin = new Padding(0, 3, 0, 0),
            AutoEllipsis = true
        };
        statusCard.Controls.Add(_statusLabel, 0, 0);
        statusCard.Controls.Add(_storageLabel, 0, 1);
        sidebar.Controls.Add(statusCard, 0, 1);

        var workflow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            BackColor = Color.Transparent,
            Padding = new Padding(2, 16, 0, 0)
        };
        workflow.Controls.Add(new Label
        {
            Text = "CREATE AUDIO",
            AutoSize = true,
            ForeColor = Color.FromArgb(116, 139, 172),
            Font = new Font("Segoe UI Semibold", 8F, FontStyle.Bold),
            Margin = new Padding(0, 0, 0, 12)
        }, 0, 0);
        workflow.Controls.Add(CreateWorkflowLabel("1", "Choose source & folder"), 0, 1);
        workflow.Controls.Add(CreateWorkflowLabel("2", "Pick narration settings"), 0, 2);
        workflow.Controls.Add(CreateWorkflowLabel("3", "Start and monitor"), 0, 3);
        workflow.Controls.Add(new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Text = "Audio is generated locally. Your novel text and voice output stay on this computer.",
            ForeColor = Color.FromArgb(138, 157, 185),
            MaximumSize = new Size(194, 0),
            Margin = new Padding(0, 22, 0, 0)
        }, 0, 4);
        sidebar.Controls.Add(workflow, 0, 2);

        var libraryActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = Color.Transparent,
            Margin = new Padding(0),
            Padding = new Padding(0, 6, 0, 0)
        };
        _phoneTransferButton = new Button { Text = "Phone Transfer", Width = 208, Height = 40 };
        _manageNovelsButton = new Button { Text = "Manage Novels", Width = 208, Height = 40 };
        _openOutputButton = new Button { Text = "Open Audio Folder", Width = 208, Height = 40 };
        _missingChaptersButton = new Button { Text = "Repair Missing Audio", Width = 208, Height = 40 };
        StyleButton(_phoneTransferButton, ButtonKind.Navigation);
        StyleButton(_manageNovelsButton, ButtonKind.Navigation);
        StyleButton(_openOutputButton, ButtonKind.Navigation);
        StyleButton(_missingChaptersButton, ButtonKind.Navigation);
        _phoneTransferButton.Click += (_, _) => OpenPhoneTransfer();
        _manageNovelsButton.Click += (_, _) => OpenNovelLibrary();
        _openOutputButton.Click += (_, _) => OpenOutputFolder();
        _missingChaptersButton.Click += async (_, _) => await ShowMissingAudioAsync();
        libraryActions.Controls.AddRange([_phoneTransferButton, _manageNovelsButton, _openOutputButton, _missingChaptersButton]);
        sidebar.Controls.Add(libraryActions, 0, 3);
        sidebar.Controls.Add(new Label
        {
            Text = "LOCAL • PRIVATE • OFFLINE SPEECH",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(101, 121, 151),
            Font = new Font("Segoe UI Semibold", 7.5F, FontStyle.Bold),
            TextAlign = ContentAlignment.BottomLeft
        }, 0, 4);

        var workspace = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Color.FromArgb(246, 247, 251),
            Padding = new Padding(0),
            Margin = new Padding(0)
        };
        workspace.RowStyles.Add(new RowStyle(SizeType.Absolute, 94));
        workspace.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        workspace.RowStyles.Add(new RowStyle(SizeType.Absolute, 82));
        root.Controls.Add(workspace, 1, 0);

        var pageHeader = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(30, 20, 30, 12),
            BackColor = Color.FromArgb(246, 247, 251),
            Margin = new Padding(0)
        };
        pageHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pageHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var pageCopy = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Color.Transparent
        };
        pageCopy.Controls.Add(new Label
        {
            Text = "Create audiobook chapters",
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 19F, FontStyle.Bold),
            ForeColor = Color.FromArgb(25, 34, 51),
            Margin = new Padding(0)
        }, 0, 0);
        pageCopy.Controls.Add(new Label
        {
            Text = "Paste a chapter link, choose a voice, and Kiskadee handles the rest.",
            AutoSize = true,
            ForeColor = Color.FromArgb(101, 111, 130),
            Font = new Font("Segoe UI", 9.5F),
            Margin = new Padding(1, 4, 0, 0)
        }, 0, 1);
        pageHeader.Controls.Add(pageCopy, 0, 0);
        var engineBadge = new Label
        {
            Text = "SPEECH ENGINE",
            AutoSize = true,
            BackColor = Color.FromArgb(224, 246, 241),
            ForeColor = Color.FromArgb(10, 113, 97),
            Font = new Font("Segoe UI Semibold", 8F, FontStyle.Bold),
            Padding = new Padding(12, 8, 12, 8),
            Margin = new Padding(12, 8, 0, 0)
        };
        pageHeader.Controls.Add(engineBadge, 1, 0);
        workspace.Controls.Add(pageHeader, 0, 0);

        var scrollHost = new BufferedScrollPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            BackColor = Color.FromArgb(246, 247, 251),
            Padding = new Padding(30, 0, 30, 20),
            Margin = new Padding(0)
        };
        _contentScrollHost = scrollHost;
        workspace.Controls.Add(scrollHost, 0, 1);
        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Color.Transparent,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        _contentBody = body;
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 230));
        scrollHost.Controls.Add(body);

        var sourceGrid = CreateCard(body, "1  Source & destination", "Where the novel starts and where finished audio is stored", 0, 0, 4);
        _sourceCard = sourceGrid.Parent!.Parent!;
        sourceGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        sourceGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 126));
        sourceGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 126));
        sourceGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92));
        sourceGrid.Controls.Add(CreateFieldLabel("Start chapter URL"), 0, 0);
        sourceGrid.SetColumnSpan(sourceGrid.GetControlFromPosition(0, 0)!, 4);
        _urlBox = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDown,
            AutoCompleteMode = AutoCompleteMode.SuggestAppend,
            AutoCompleteSource = AutoCompleteSource.ListItems,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 4, 0, 12),
            Text = DefaultStartUrl,
            AccessibleName = "Start chapter URL"
        };
        sourceGrid.Controls.Add(_urlBox, 0, 1);
        sourceGrid.SetColumnSpan(_urlBox, 4);
        sourceGrid.Controls.Add(CreateFieldLabel("Audio output folder"), 0, 2);
        sourceGrid.SetColumnSpan(sourceGrid.GetControlFromPosition(0, 2)!, 4);
        _outputBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 4, 12, 0),
            PlaceholderText = "Choose a base folder for generated audio",
            AccessibleName = "Audio output folder"
        };
        _outputBox.TextChanged += (_, _) => UpdateStorageLabel();
        sourceGrid.Controls.Add(_outputBox, 0, 3);
        var browseFolderButton = new Button { Text = "Browse", Dock = DockStyle.Fill, Height = 32, Margin = new Padding(0, 3, 8, 0) };
        var saveDefaultFolderButton = new Button { Text = "Save default", Dock = DockStyle.Fill, Height = 32, Margin = new Padding(0, 3, 8, 0) };
        var clearDefaultFolderButton = new Button { Text = "Clear", Dock = DockStyle.Fill, Height = 32, Margin = new Padding(0, 3, 0, 0) };
        StyleButton(browseFolderButton, ButtonKind.Secondary);
        StyleButton(saveDefaultFolderButton, ButtonKind.Secondary);
        StyleButton(clearDefaultFolderButton, ButtonKind.Secondary);
        browseFolderButton.Click += (_, _) => ChooseDefaultOutputFolderFromSettings();
        saveDefaultFolderButton.Click += (_, _) => SaveCurrentOutputFolderAsDefault();
        clearDefaultFolderButton.Click += (_, _) => ClearDefaultOutputFolder();
        sourceGrid.Controls.Add(browseFolderButton, 1, 3);
        sourceGrid.Controls.Add(saveDefaultFolderButton, 2, 3);
        sourceGrid.Controls.Add(clearDefaultFolderButton, 3, 3);

        var settingsArea = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 0, 0, 14)
        };
        _settingsArea = settingsArea;
        settingsArea.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        settingsArea.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        body.Controls.Add(settingsArea, 0, 1);

        var speechGrid = CreateCard(settingsArea, "2  Narration", "Fast Windows speech is recommended for clear, dependable reading", 0, 0, 2);
        speechGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 128));
        speechGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        speechGrid.Controls.Add(CreateFieldLabel("Speech engine"), 0, 0);
        _speechEngineBox = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 3, 0, 8),
            AccessibleName = "Speech engine"
        };
        _speechEngineBox.Items.AddRange(
        [
            new SpeechEngineOption(SpeechEngineKind.Windows, "Windows TTS — fast & clear"),
            new SpeechEngineOption(SpeechEngineKind.Piper, "Piper neural — optional")
        ]);
        speechGrid.Controls.Add(_speechEngineBox, 1, 0);
        speechGrid.Controls.Add(CreateFieldLabel("Voice"), 0, 1);
        _voiceBox = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 3, 0, 8),
            AccessibleName = "Narrator voice"
        };
        speechGrid.Controls.Add(_voiceBox, 1, 1);
        _rateLabel = CreateFieldLabel("Speaking rate");
        speechGrid.Controls.Add(_rateLabel, 0, 2);
        _rateBox = AddNumberValue(speechGrid, -10, 10, 0, 1, 2);
        _rateBox.AccessibleName = "Narration speed";
        _volumeBox = AddNumber(speechGrid, "MP3 volume", 1, 100, 100, 0, 3);
        speechGrid.Controls.Add(CreateFieldLabel("Output format"), 0, 4);
        speechGrid.Controls.Add(new Label
        {
            Text = "MP3  •  phone-ready",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            ForeColor = Color.FromArgb(25, 125, 108),
            Font = new Font("Segoe UI Semibold", 9F, FontStyle.Bold),
            Margin = new Padding(0, 7, 0, 6)
        }, 1, 4);
        _speechHintLabel = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(430, 0),
            ForeColor = Color.FromArgb(100, 111, 130),
            Margin = new Padding(0, 8, 0, 0)
        };
        speechGrid.Controls.Add(_speechHintLabel, 0, 5);
        speechGrid.SetColumnSpan(_speechHintLabel, 2);

        var runGrid = CreateCard(settingsArea, "3  Chapters & processing", "Choose the range, pacing, and optional text cleanup", 0, 1, 2);
        runGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        runGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _startIndexBox = AddNumber(runGrid, "Start chapter #", 1, 99999, 1, 0, 0);
        _maxChaptersBox = AddNumber(runGrid, "Chapter limit", 0, 99999, 0, 0, 1);
        _minDelayBox = AddNumber(runGrid, "Minimum delay (sec)", 0, 3600, 60, 0, 2);
        _maxDelayBox = AddNumber(runGrid, "Maximum delay (sec)", 0, 3600, 300, 0, 3);
        _autoAudioWorkersBox = new CheckBox { Text = "Choose MP3 workers automatically", Checked = true, AutoSize = true, Margin = new Padding(0, 7, 0, 3) };
        _autoAudioWorkersBox.CheckedChanged += (_, _) => UpdateAudioWorkerControls();
        runGrid.Controls.Add(_autoAudioWorkersBox, 0, 4);
        runGrid.SetColumnSpan(_autoAudioWorkersBox, 2);
        _audioWorkersBox = AddNumber(runGrid, "MP3 workers", ManualMinAudioWorkers, ManualMaxAudioWorkers, CalculateAutoAudioWorkerCount(), 0, 5);
        _resumeBox = new CheckBox { Text = "Resume saved progress", Checked = true, AutoSize = true, Margin = new Padding(0, 9, 0, 3) };
        _preferMp3Box = new CheckBox { Checked = true, Visible = false };
        _skipNotesBox = new CheckBox { Text = "Skip likely translator notes", Checked = false, AutoSize = true, Margin = new Padding(0, 3, 0, 3) };
        _editorCleanupBox = new CheckBox { Text = "Conservative editor cleanup", Checked = false, AutoSize = true, Margin = new Padding(0, 3, 0, 3) };
        _localAiEditorBox = new CheckBox { Text = "Local AI copy editor (slow)", Checked = false, AutoSize = true, Margin = new Padding(0, 3, 0, 3) };
        runGrid.Controls.Add(_resumeBox, 0, 6);
        runGrid.SetColumnSpan(_resumeBox, 2);
        runGrid.Controls.Add(_skipNotesBox, 0, 7);
        runGrid.SetColumnSpan(_skipNotesBox, 2);
        runGrid.Controls.Add(_editorCleanupBox, 0, 8);
        runGrid.SetColumnSpan(_editorCleanupBox, 2);
        var aiRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(0, 0, 0, 0),
            BackColor = Color.White
        };
        var aiBundleButton = new Button { Text = "Check AI files", Width = 112, Height = 28, Margin = new Padding(12, 0, 0, 0) };
        _characterDirectoryButton = new Button { Text = "Character list", Width = 112, Height = 28, Margin = new Padding(8, 0, 0, 0) };
        StyleButton(aiBundleButton, ButtonKind.Secondary);
        StyleButton(_characterDirectoryButton, ButtonKind.Secondary);
        aiBundleButton.Click += (_, _) => ShowAiEditorBundleStatus();
        _characterDirectoryButton.Click += (_, _) => OpenCharacterDirectory();
        aiRow.Controls.Add(_localAiEditorBox);
        aiRow.Controls.Add(aiBundleButton);
        aiRow.Controls.Add(_characterDirectoryButton);
        runGrid.Controls.Add(aiRow, 0, 9);
        runGrid.SetColumnSpan(aiRow, 2);

        var speechCard = speechGrid.Parent!.Parent!;
        var runCard = runGrid.Parent!.Parent!;
        bool? settingsAreStacked = null;
        void UpdateSettingsCardLayout()
        {
            var scaledBreakpoint = (int)Math.Ceiling(1000 * DeviceDpi / 96.0);
            var stackCards = scrollHost.ClientSize.Width < scaledBreakpoint;
            if (settingsAreStacked == stackCards)
            {
                return;
            }

            settingsAreStacked = stackCards;
            settingsArea.SuspendLayout();
            if (stackCards)
            {
                settingsArea.RowCount = 2;
                settingsArea.SetCellPosition(speechCard, new TableLayoutPanelCellPosition(0, 0));
                settingsArea.SetCellPosition(runCard, new TableLayoutPanelCellPosition(0, 1));
                settingsArea.ColumnCount = 1;
                settingsArea.ColumnStyles.Clear();
                settingsArea.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                settingsArea.RowStyles.Clear();
                settingsArea.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                settingsArea.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                speechCard.Margin = new Padding(0, 0, 0, 14);
                runCard.Margin = new Padding(0, 0, 0, 14);
            }
            else
            {
                settingsArea.ColumnCount = 2;
                settingsArea.RowCount = 1;
                settingsArea.SetCellPosition(speechCard, new TableLayoutPanelCellPosition(0, 0));
                settingsArea.SetCellPosition(runCard, new TableLayoutPanelCellPosition(1, 0));
                settingsArea.ColumnStyles.Clear();
                settingsArea.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
                settingsArea.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
                settingsArea.RowStyles.Clear();
                settingsArea.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                speechCard.Margin = new Padding(0, 0, 7, 14);
                runCard.Margin = new Padding(7, 0, 0, 14);
            }

            settingsArea.ResumeLayout(performLayout: true);
        }

        scrollHost.SizeChanged += (_, _) => UpdateSettingsCardLayout();
        UpdateSettingsCardLayout();

        var logGrid = CreateCard(body, "Activity log", "Current work, warnings, and conversion timing", 2, 0, 1);
        _activityLogCard = logGrid.Parent!.Parent!;
        _logBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ScrollBars = ScrollBars.Vertical,
            ReadOnly = true,
            Font = new Font("Cascadia Mono", 8.75F),
            BackColor = Color.FromArgb(20, 28, 43),
            ForeColor = Color.FromArgb(218, 226, 239),
            BorderStyle = BorderStyle.None,
            Margin = new Padding(0),
            AccessibleName = "Activity log"
        };
        logGrid.Dock = DockStyle.Fill;
        logGrid.Controls.Add(_logBox, 0, 0);

        var commandBar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 5,
            RowCount = 1,
            Padding = new Padding(30, 14, 30, 14),
            BackColor = Color.White,
            Margin = new Padding(0)
        };
        commandBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 176));
        commandBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 118));
        commandBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 118));
        commandBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        commandBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210));
        _startButton = new Button { Text = "Start creating audio", Dock = DockStyle.Fill, Height = 48, Margin = new Padding(0, 0, 10, 0) };
        _pauseButton = new Button { Text = "Pause", Dock = DockStyle.Fill, Height = 48, Enabled = false, Margin = new Padding(0, 0, 10, 0) };
        _stopButton = new Button { Text = "Stop", Dock = DockStyle.Fill, Height = 48, Enabled = false, Margin = new Padding(0, 0, 10, 0) };
        StyleButton(_startButton, ButtonKind.Primary);
        StyleButton(_pauseButton, ButtonKind.Secondary);
        StyleButton(_stopButton, ButtonKind.Danger);
        _startButton.Click += async (_, _) => await StartRunAsync();
        _pauseButton.Click += (_, _) => TogglePause();
        _stopButton.Click += (_, _) => StopRun();
        _progressBar = new ProgressBar
        {
            Dock = DockStyle.Fill,
            Height = 12,
            Visible = false,
            Margin = new Padding(20, 18, 0, 18),
            Style = ProgressBarStyle.Marquee,
            MarqueeAnimationSpeed = 28
        };
        commandBar.Controls.Add(_startButton, 0, 0);
        commandBar.Controls.Add(_pauseButton, 1, 0);
        commandBar.Controls.Add(_stopButton, 2, 0);
        commandBar.Controls.Add(_progressBar, 3, 0);
        commandBar.Controls.Add(new Label
        {
            Text = "Progress is saved after each completed chapter.",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(104, 115, 134),
            TextAlign = ContentAlignment.MiddleRight,
            AutoEllipsis = true
        }, 4, 0);
        workspace.Controls.Add(commandBar, 0, 2);

        _speechEngineBox.SelectedIndexChanged += (_, _) =>
        {
            LoadVoices();
            UpdateSpeechEngineUi();
            engineBadge.Text = ((_speechEngineBox.SelectedItem as SpeechEngineOption)?.Kind ?? SpeechEngineKind.Windows)
                == SpeechEngineKind.Windows
                ? "WINDOWS TTS  •  FAST"
                : "PIPER  •  NEURAL";
        };
        _voiceBox.SelectedIndexChanged += (_, _) =>
        {
            if (_voiceBox.SelectedItem is VoiceOption voice)
            {
                _voiceSelections[voice.Engine] = voice.Id;
            }
        };
        var toolTip = new ToolTip(components);
        toolTip.SetToolTip(_speechEngineBox, "Windows TTS is fastest and avoids neural babbling. Piper remains available if you prefer it.");
        toolTip.SetToolTip(_maxChaptersBox, "Use 0 to continue until the site has no next chapter.");
        toolTip.SetToolTip(_audioWorkersBox, "Workers convert completed WAV files to MP3; speech itself uses one queue.");
        AcceptButton = _startButton;
        UpdateStorageLabel();
    }

    private static NumericUpDown AddNumber(TableLayoutPanel panel, string label, int min, int max, int value, int column, int row)
    {
        panel.Controls.Add(CreateFieldLabel(label), column, row);
        var box = AddNumberValue(panel, min, max, value, column + 1, row);
        box.AccessibleName = label;
        return box;
    }

    private static NumericUpDown AddNumberValue(TableLayoutPanel panel, int min, int max, int value, int column, int row)
    {
        var box = new NumericUpDown
        {
            Minimum = min,
            Maximum = max,
            Value = value,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 3, 0, 7),
            ThousandsSeparator = true
        };
        panel.Controls.Add(box, column, row);
        return box;
    }

    private static TableLayoutPanel CreateCard(TableLayoutPanel parent, string title, string subtitle, int row, int column, int columnCount)
    {
        var card = new Panel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.White,
            Padding = new Padding(18, 16, 18, 18),
            Margin = column == 0 && parent.ColumnCount > 1
                ? new Padding(0, 0, 7, 14)
                : column > 0 ? new Padding(7, 0, 0, 14) : new Padding(0, 0, 0, 14),
            BorderStyle = BorderStyle.FixedSingle
        };
        parent.Controls.Add(card, column, row);
        var shell = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Color.White
        };
        card.Controls.Add(shell);
        var heading = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0, 0, 0, 10)
        };
        heading.Controls.Add(new Label
        {
            Text = title,
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 11F, FontStyle.Bold),
            ForeColor = Color.FromArgb(28, 38, 56),
            Margin = new Padding(0),
            UseMnemonic = false
        }, 0, 0);
        heading.Controls.Add(new Label
        {
            Text = subtitle,
            AutoSize = true,
            ForeColor = Color.FromArgb(103, 113, 132),
            Margin = new Padding(0, 2, 0, 0)
        }, 0, 1);
        shell.Controls.Add(heading, 0, 0);
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = columnCount,
            BackColor = Color.White
        };
        shell.Controls.Add(grid, 0, 1);
        return grid;
    }

    private static Control CreateWorkflowLabel(string number, string text)
    {
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 0, 0, 12)
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 30));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.Controls.Add(new Label
        {
            Text = number,
            AutoSize = false,
            Size = new Size(24, 24),
            BackColor = Color.FromArgb(37, 184, 157),
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 8F, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleCenter,
            Margin = new Padding(0, 0, 6, 0)
        }, 0, 0);
        row.Controls.Add(new Label
        {
            Text = text,
            AutoSize = true,
            ForeColor = Color.FromArgb(211, 220, 235),
            Font = new Font("Segoe UI", 9.25F),
            Margin = new Padding(0, 3, 0, 0)
        }, 1, 0);
        return row;
    }

    private static Label CreateFieldLabel(string text)
    {
        return new Label
        {
            Text = text,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            ForeColor = Color.FromArgb(63, 73, 92),
            Font = new Font("Segoe UI Semibold", 8.75F, FontStyle.Bold),
            Margin = new Padding(0, 7, 8, 6)
        };
    }

    private static void StyleButton(Button button, ButtonKind kind)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 1;
        button.Font = new Font("Segoe UI Semibold", 9F, FontStyle.Bold);
        button.UseVisualStyleBackColor = false;
        button.Cursor = Cursors.Hand;

        switch (kind)
        {
            case ButtonKind.Primary:
                button.BackColor = Color.FromArgb(18, 145, 123);
                button.ForeColor = Color.White;
                button.FlatAppearance.BorderColor = Color.FromArgb(18, 145, 123);
                button.FlatAppearance.MouseOverBackColor = Color.FromArgb(14, 126, 106);
                break;
            case ButtonKind.Danger:
                button.BackColor = Color.White;
                button.ForeColor = Color.FromArgb(180, 59, 66);
                button.FlatAppearance.BorderColor = Color.FromArgb(225, 174, 178);
                button.FlatAppearance.MouseOverBackColor = Color.FromArgb(253, 240, 241);
                break;
            case ButtonKind.Navigation:
                button.BackColor = Color.FromArgb(15, 25, 45);
                button.ForeColor = Color.FromArgb(214, 224, 239);
                button.FlatAppearance.BorderColor = Color.FromArgb(49, 65, 91);
                button.FlatAppearance.MouseOverBackColor = Color.FromArgb(29, 45, 72);
                button.Margin = new Padding(0, 0, 0, 8);
                button.TextAlign = ContentAlignment.MiddleLeft;
                button.Padding = new Padding(14, 0, 0, 0);
                break;
            default:
                button.BackColor = Color.White;
                button.ForeColor = Color.FromArgb(39, 52, 73);
                button.FlatAppearance.BorderColor = Color.FromArgb(207, 213, 224);
                button.FlatAppearance.MouseOverBackColor = Color.FromArgb(244, 247, 251);
                break;
        }
    }

    private void LoadVoices()
    {
        if (_voiceBox.SelectedItem is VoiceOption currentVoice)
        {
            _voiceSelections[currentVoice.Engine] = currentVoice.Id;
        }

        _voiceBox.Items.Clear();
        var engine = (_speechEngineBox.SelectedItem as SpeechEngineOption)?.Kind ?? SpeechEngineKind.Windows;

        if (engine == SpeechEngineKind.Windows)
        {
            foreach (var voice in WindowsSpeechSession.GetInstalledVoices())
            {
                _voiceBox.Items.Add(new VoiceOption(
                    SpeechEngineKind.Windows,
                    voice.Name,
                    voice.Gender,
                    voice.Name,
                    voice.Culture));
            }
        }
        else
        {
            foreach (var voicePath in ResolvePiperVoicePaths())
            {
                var name = Path.GetFileNameWithoutExtension(voicePath);
                _voiceBox.Items.Add(new VoiceOption(
                    SpeechEngineKind.Piper,
                    name,
                    InferPiperVoiceGender(name),
                    voicePath,
                    "local neural model"));
            }
        }

        var preferredVoice = _voiceSelections.TryGetValue(engine, out var selectedVoice)
            ? selectedVoice
            : _savedVoiceName;
        var savedIndex = -1;
        if (!string.IsNullOrWhiteSpace(preferredVoice))
        {
            for (var index = 0; index < _voiceBox.Items.Count; index++)
            {
                if (_voiceBox.Items[index] is VoiceOption option
                    && (string.Equals(option.Id, preferredVoice, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(option.Name, preferredVoice, StringComparison.OrdinalIgnoreCase)))
                {
                    savedIndex = index;
                    break;
                }
            }
        }

        _voiceBox.SelectedIndex = savedIndex >= 0
            ? savedIndex
            : _voiceBox.Items.Count == 0 ? -1 : 0;
    }

    private void LoadAppSettings()
    {
        var settings = _settingsStore.Read();
        _autoAudioWorkersBox.Checked = settings.AutoAudioWorkers;
        _audioWorkersBox.Value = Math.Clamp(settings.AudioWorkers, ManualMinAudioWorkers, ManualMaxAudioWorkers);
        _editorCleanupBox.Checked = settings.EditorCleanup;
        _localAiEditorBox.Checked = settings.LocalAiEditor;
        _rateBox.Value = Math.Clamp(settings.SpeechRate, (int)_rateBox.Minimum, (int)_rateBox.Maximum);
        _volumeBox.Value = Math.Clamp(settings.Mp3Volume, (int)_volumeBox.Minimum, (int)_volumeBox.Maximum);
        _savedVoiceName = settings.SpeechVoice?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(settings.DefaultOutputFolder))
        {
            _outputBox.Text = settings.DefaultOutputFolder.Trim();
        }

        var requestedEngine = Enum.TryParse<SpeechEngineKind>(settings.SpeechEngine, ignoreCase: true, out var parsedEngine)
            ? parsedEngine
            : SpeechEngineKind.Windows;
        if (requestedEngine == SpeechEngineKind.Windows
            && WindowsSpeechSession.GetInstalledVoices().Count == 0
            && ResolvePiperVoicePaths().Any())
        {
            requestedEngine = SpeechEngineKind.Piper;
        }

        var engineIndex = _speechEngineBox.Items
            .OfType<SpeechEngineOption>()
            .Select((option, index) => new { option, index })
            .Where(item => item.option.Kind == requestedEngine)
            .Select(item => item.index)
            .DefaultIfEmpty(0)
            .First();
        _speechEngineBox.SelectedIndex = engineIndex;
        LoadVoices();
        UpdateSpeechEngineUi();
        UpdateAudioWorkerControls();
        UpdateStorageLabel();
    }

    private void SaveAppSettings(bool autoAudioWorkers, int audioWorkers)
    {
        try
        {
            _settingsStore.Save(new AppSettings(
                autoAudioWorkers,
                Math.Clamp(audioWorkers, ManualMinAudioWorkers, ManualMaxAudioWorkers),
                _outputBox?.Text.Trim() ?? string.Empty,
                _editorCleanupBox?.Checked ?? false,
                _localAiEditorBox?.Checked ?? false,
                ((_speechEngineBox?.SelectedItem as SpeechEngineOption)?.Kind ?? SpeechEngineKind.Windows).ToString(),
                (_voiceBox?.SelectedItem as VoiceOption)?.Id ?? string.Empty,
                _rateBox is null ? 0 : (int)_rateBox.Value,
                _volumeBox is null ? 100 : (int)_volumeBox.Value));
        }
        catch (Exception ex) when (IsPathAccessException(ex))
        {
            Log($"Could not save app settings: {ex.GetBaseException().Message}");
        }
    }

    private void SaveCurrentAppSettings()
    {
        SaveAppSettings(_autoAudioWorkersBox.Checked, (int)_audioWorkersBox.Value);
    }

    private void UpdateAudioWorkerControls()
    {
        if (_autoAudioWorkersBox is null || _audioWorkersBox is null)
        {
            return;
        }

        var running = _runTask is { IsCompleted: false };
        _audioWorkersBox.Enabled = !_autoAudioWorkersBox.Checked && !running;
    }

    private void UpdateSpeechEngineUi()
    {
        if (_speechEngineBox is null || _rateLabel is null || _speechHintLabel is null)
        {
            return;
        }

        var engine = (_speechEngineBox.SelectedItem as SpeechEngineOption)?.Kind ?? SpeechEngineKind.Windows;
        if (engine == SpeechEngineKind.Windows)
        {
            _rateLabel.Text = "Speaking rate";
            _speechHintLabel.Text = _voiceBox.Items.Count == 0
                ? "No Windows speech voice is installed. Install a Windows voice or choose Piper."
                : "Recommended: fast, fully local Windows speech with stable pronunciation and no neural babbling.";
        }
        else
        {
            _rateLabel.Text = "Piper speed";
            _speechHintLabel.Text = _voiceBox.Items.Count == 0
                ? "Piper is not installed. Add its runtime and ONNX voice files under tools\\piper."
                : "Optional neural speech. It may sound more natural, but it is slower and can occasionally misread text.";
        }
    }

    private void LoadUrlHistory()
    {
        _urlBox.Items.Clear();

        foreach (var url in _urlHistory.Read())
        {
            _urlBox.Items.Add(url);
        }

        if (_urlBox.Items.Count == 0)
        {
            _urlBox.Items.Add(DefaultStartUrl);
        }

        _urlBox.Text = _urlBox.Items[0]?.ToString() ?? DefaultStartUrl;
    }

    private void RememberStartUrl(string url)
    {
        try
        {
            var urls = _urlHistory.Remember(url);

            _urlBox.Items.Clear();
            foreach (var savedUrl in urls)
            {
                _urlBox.Items.Add(savedUrl);
            }

            _urlBox.Text = url;
        }
        catch (Exception ex) when (IsPathAccessException(ex))
        {
            Log($"Could not save URL history: {ex.GetBaseException().Message}");
            _urlBox.Text = url;
        }
    }

    private bool TryBuildRunConfig(bool rememberStartUrl, out RunConfig? config)
    {
        config = null;

        if (!Uri.TryCreate(_urlBox.Text.Trim(), UriKind.Absolute, out var startUri))
        {
            MessageBox.Show("Enter a valid chapter URL.", "Invalid URL", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        var baseOutput = _outputBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(baseOutput))
        {
            MessageBox.Show("Choose an output folder.", "Missing Output Folder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        var engine = (_speechEngineBox.SelectedItem as SpeechEngineOption)?.Kind ?? SpeechEngineKind.Windows;
        var voice = _voiceBox.SelectedItem as VoiceOption;
        if (voice is null || voice.Engine != engine)
        {
            var message = engine == SpeechEngineKind.Windows
                ? "No Windows speech voice is installed. Add an English voice in Windows Settings, or choose Piper."
                : "No Piper voice model was found. Add a .onnx voice model under tools\\piper\\voices, or choose Windows TTS.";
            MessageBox.Show(message, "Missing Speech Voice", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }

        var minDelay = (int)_minDelayBox.Value;
        var maxDelay = (int)_maxDelayBox.Value;
        if (maxDelay < minDelay)
        {
            MessageBox.Show("Max delay must be greater than or equal to min delay.", "Invalid Delay", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        var novelSlug = ExtractNovelSlug(startUri);
        if (rememberStartUrl)
        {
            RememberStartUrl(startUri.ToString());
        }

        var autoAudioWorkers = _autoAudioWorkersBox.Checked;
        var manualAudioWorkers = (int)_audioWorkersBox.Value;
        var audioWorkerCount = ResolveAudioWorkerCount(autoAudioWorkers, manualAudioWorkers);
        SaveAppSettings(autoAudioWorkers, manualAudioWorkers);

        var novelOutput = Path.Combine(baseOutput, novelSlug);
        config = new RunConfig(
            startUri.ToString(),
            novelSlug,
            baseOutput,
            novelOutput,
            $"chapter_tts_progress_{novelSlug}.json",
            $"chapter_audio_manifest_{novelSlug}.json",
            $"scrape_errors_{novelSlug}.jsonl",
            "scrape-debug",
            (int)_startIndexBox.Value,
            minDelay,
            maxDelay,
            (int)_rateBox.Value,
            (int)_volumeBox.Value,
            (int)_maxChaptersBox.Value,
            engine,
            voice.Id,
            voice.Name,
            _resumeBox.Checked,
            _preferMp3Box.Checked,
            _skipNotesBox.Checked,
            _editorCleanupBox.Checked,
            _localAiEditorBox.Checked,
            autoAudioWorkers,
            audioWorkerCount);
        return true;
    }

    private async Task StartRunAsync()
    {
        if (_runTask is { IsCompleted: false })
        {
            return;
        }

        if (!TryBuildRunConfig(rememberStartUrl: true, out var config) || config is null)
        {
            return;
        }

        if (!TryPrepareOutputFolder(config))
        {
            return;
        }

        _logBox.Clear();
        BeginRootLogSession(config);
        _runCts = new CancellationTokenSource();
        _paused = false;
        ResetSpeechTracking();
        SetActiveNovelOutputPath(config.OutputFolder);
        SetRunningUi(true);
        Log($"Root log: {ResolveRootLogPath()}");
        Log($"Novel: {config.NovelSlug}");
        Log($"Output: {config.OutputFolder}");
        Log($"Speech engine: {config.SpeechEngine} — {config.VoiceDisplayName}");
        Log(config.AutoAudioWorkers
            ? $"MP3 workers: up to {config.AudioWorkerCount} (auto from {Environment.ProcessorCount} logical CPU(s))"
            : $"MP3 workers: up to {config.AudioWorkerCount} (manual)");
        Log($"Editor cleanup: {(config.EditorCleanup ? "on" : "off")}");
        Log($"Local AI editor: {(config.LocalAiEditor ? "on" : "off")}");
        Log("Fetched text is spooled to disk, then processed by one speech queue.");

        _runTask = Task.Run(() => RunCrawlerAsync(config, _runCts.Token));
        try
        {
            await _runTask;
        }
        catch (OperationCanceledException)
        {
            Log("Stop requested.");
        }
        catch (Exception ex) when (IsPathAccessException(ex))
        {
            Log($"ERROR: {ex.GetBaseException().Message}");
            ShowPathAccessError(
                "Run Failed",
                "Kiskadee lost access to the output folder while scraping or writing audio.",
                config.OutputFolder,
                ex);
        }
        catch (Exception ex)
        {
            Log($"ERROR: {ex.Message}");
            MessageBox.Show(ex.Message, "Run Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            SetActiveNovelOutputPath(null);
            SetRunningUi(false);
            SetStatus("Idle");
            _runCts.Dispose();
            _runCts = null;
        }
    }

    private async Task RunCrawlerAsync(RunConfig config, CancellationToken token)
    {
        var statePath = Path.Combine(config.OutputFolder, config.StateFileName);
        var manifestPath = Path.Combine(config.OutputFolder, config.ManifestFileName);
        var currentUrl = config.StartUrl;
        var chapterIndex = config.StartIndex;

        if (config.Resume)
        {
            var missingEntry = FindFirstMissingManifestEntry(manifestPath, config);
            if (missingEntry is not null)
            {
                currentUrl = missingEntry.PageUrl;
                chapterIndex = missingEntry.ChapterIndex;
                Log($"Expected audio is missing for chapter {chapterIndex}; resuming from that chapter: {currentUrl}");
            }
            else if (File.Exists(statePath))
            {
                var state = LoadState(statePath);
                if (state?.Finished == true)
                {
                    Log($"Saved state is already finished at index {state.ChapterIndex}. Delete {statePath} to restart.");
                    return;
                }

                if (!string.IsNullOrWhiteSpace(state?.CurrentUrl) && state.ChapterIndex > 0)
                {
                    currentUrl = state.CurrentUrl;
                    chapterIndex = state.ChapterIndex;
                    Log($"Resuming from saved state: {currentUrl} (index {chapterIndex})");
                }
            }
        }

        var makeMp3 = config.PreferMp3;
        if (makeMp3 && !await IsFfmpegAvailableAsync(token))
        {
            throw new InvalidOperationException("ffmpeg was not found on PATH. Install ffmpeg or add it to PATH to save MP3 files.");
        }

        await using var characterDirectory = await TryLoadCharacterDirectoryAsync(config, token);
        var workerCount = config.AudioWorkerCount;
        while (true)
        {
            try
            {
                await RunCrawlerPipelineAsync(
                    config,
                    statePath,
                    manifestPath,
                    currentUrl,
                    chapterIndex,
                    makeMp3,
                    workerCount,
                    characterDirectory,
                    token);
                return;
            }
            catch (Exception ex) when (ShouldReduceAudioWorkers(config, workerCount, ex))
            {
                var reducedWorkerCount = Math.Max(AutoMinAudioWorkers, workerCount - 1);
                Log($"System pressure detected during audio conversion: {ex.GetBaseException().Message}");
                Log($"Reducing audio workers from {workerCount} to {reducedWorkerCount} for this run.");
                workerCount = reducedWorkerCount;
                (currentUrl, chapterIndex) = ResolveSavedRunPoint(
                    config,
                    statePath,
                    manifestPath,
                    currentUrl,
                    chapterIndex);
                if (string.IsNullOrWhiteSpace(currentUrl))
                {
                    return;
                }

                ResetSpeechTracking();
            }
        }
    }

    private async Task RunCrawlerPipelineAsync(
        RunConfig config,
        string statePath,
        string manifestPath,
        string? currentUrl,
        int chapterIndex,
        bool makeMp3,
        int workerCount,
        NovelCharacterDirectory? characterDirectory,
        CancellationToken token)
    {
        var speechQueue = Channel.CreateUnbounded<ChapterJob>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = true,
            AllowSynchronousContinuations = false
        });

        var conversionQueue = Channel.CreateUnbounded<WavConversionJob>(new UnboundedChannelOptions
        {
            SingleReader = false,
            SingleWriter = true,
            AllowSynchronousContinuations = false
        });

        using var pipelineCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        var completionTracker = new ChapterCompletionTracker(statePath, manifestPath, config.OutputFolder, chapterIndex);
        var scraperTask = ScrapeChaptersAsync(config, statePath, currentUrl, chapterIndex, speechQueue.Writer, config.Resume, pipelineCts.Token);
        var speechTask = ProcessSpeechQueueAsync(
            config,
            speechQueue.Reader,
            conversionQueue.Writer,
            makeMp3,
            completionTracker,
            characterDirectory,
            pipelineCts.Token);
        var conversionTasks = Enumerable
            .Range(1, workerCount)
            .Select(workerNumber => ProcessConversionQueueAsync(
                workerNumber,
                config,
                conversionQueue.Reader,
                makeMp3,
                completionTracker,
                pipelineCts.Token));
        var tasks = conversionTasks
            .Append(speechTask)
            .Append(scraperTask)
            .ToArray();
        var scrapeStopReason = ScrapeStopReason.Unknown;
        var scraperCompleted = false;

        try
        {
            while (tasks.Any(task => !task.IsCompleted))
            {
                var completedTask = await Task.WhenAny(tasks.Where(task => !task.IsCompleted));
                if (completedTask.IsFaulted)
                {
                    pipelineCts.Cancel();
                    break;
                }

                if (completedTask.IsCanceled)
                {
                    pipelineCts.Cancel();
                    break;
                }

                if (completedTask == scraperTask && !scraperCompleted)
                {
                    scrapeStopReason = await scraperTask;
                    scraperCompleted = true;
                    if (scrapeStopReason == ScrapeStopReason.EndOfContent)
                    {
                        SetStatus("Finishing queued audio");
                        Log("Reached the final chapter; finishing speech and MP3 queues, then stopping automatically.");
                    }
                }
            }

            await Task.WhenAll(tasks);

            if (scraperCompleted && scrapeStopReason == ScrapeStopReason.EndOfContent)
            {
                Log("All queued audio work finished; run stopped automatically.");
            }
        }
        finally
        {
            pipelineCts.Cancel();
            while (conversionQueue.Reader.TryRead(out var abandonedJob))
            {
                CleanupAbandonedWavJob(abandonedJob);
            }
        }
    }

    private static int CalculateAutoAudioWorkerCount()
    {
        return Math.Clamp(Environment.ProcessorCount, AutoMinAudioWorkers, AutoMaxAudioWorkers);
    }

    private bool TryPrepareOutputFolder(RunConfig config)
    {
        if (!CanUseNovelOutputFolder(config))
        {
            return false;
        }

        if (!TryPrepareWritableFolder(
                config.OutputFolder,
                "Output Folder Not Accessible",
                "Kiskadee cannot write to the selected output folder."))
        {
            return false;
        }

        return TryWriteNovelMarker(config);
    }

    private bool CanUseNovelOutputFolder(RunConfig config)
    {
        try
        {
            if (Directory.Exists(config.OutputFolder)
                && IsActualFileSystemLink(new DirectoryInfo(config.OutputFolder)))
            {
                MessageBox.Show(
                    this,
                    $"The novel output folder is a symbolic link or junction and cannot be used safely:\n\n{config.OutputFolder}",
                    "Linked Novel Folder Is Not Allowed",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return false;
            }

            if (!Directory.Exists(config.OutputFolder)
                || !Directory.EnumerateFileSystemEntries(config.OutputFolder).Any()
                || IsValidNovelMarker(
                    Path.Combine(config.OutputFolder, NovelMarkerFileName),
                    config.NovelSlug)
                || Directory.EnumerateFiles(config.OutputFolder, "*", SearchOption.TopDirectoryOnly)
                    .Select(Path.GetFileName)
                    .OfType<string>()
                    .Any(fileName => IsLegacyNovelMarker(fileName, config.NovelSlug)))
            {
                return true;
            }

            MessageBox.Show(
                this,
                $"The folder Kiskadee would use for this novel already contains files, but it has no Kiskadee novel marker:\n\n{config.OutputFolder}\n\nChoose a different base output folder or move those unrelated files first. Kiskadee will not claim an existing folder because the novel manager can permanently delete marked novel folders.",
                "Existing Folder Is Not a Kiskadee Novel",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return false;
        }
        catch (Exception ex) when (IsPathAccessException(ex))
        {
            ShowPathAccessError(
                "Output Folder Not Accessible",
                "Kiskadee could not safely inspect the selected novel folder.",
                config.OutputFolder,
                ex);
            return false;
        }
    }

    private static bool IsValidNovelMarker(string markerPath, string novelSlug)
    {
        try
        {
            if (!File.Exists(markerPath))
            {
                return false;
            }

            var marker = JsonSerializer.Deserialize<NovelOwnershipMarker>(
                File.ReadAllText(markerPath, Encoding.UTF8),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            return marker is
                {
                    SchemaVersion: >= 1,
                    Application: AppName
                }
                && string.Equals(marker.NovelSlug, novelSlug, StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsLegacyNovelMarker(string fileName, string novelSlug)
    {
        return IsFileNamePattern(fileName, "chapter_tts_progress_", novelSlug, ".json")
            || IsFileNamePattern(fileName, "chapter_audio_manifest_", novelSlug, ".json")
            || IsFileNamePattern(fileName, "scrape_wait_", novelSlug, ".json")
            || IsFileNamePattern(fileName, "scrape_errors_", novelSlug, ".jsonl");
    }

    private static bool IsFileNamePattern(
        string fileName,
        string prefix,
        string novelSlug,
        string extension)
    {
        return string.Equals(
            fileName,
            $"{prefix}{novelSlug}{extension}",
            StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsActualFileSystemLink(FileSystemInfo info)
    {
        if ((info.Attributes & FileAttributes.ReparsePoint) == 0)
        {
            return false;
        }

        try
        {
            return info.LinkTarget is not null
                || info.ResolveLinkTarget(returnFinalTarget: false) is not null;
        }
        catch
        {
            // OneDrive placeholders can carry ReparsePoint without being links.
            return false;
        }
    }

    private bool TryWriteNovelMarker(RunConfig config)
    {
        var markerPath = Path.Combine(config.OutputFolder, NovelMarkerFileName);
        var tempPath = $"{markerPath}.{Guid.NewGuid():N}.tmp";

        try
        {
            var now = DateTimeOffset.UtcNow;
            var createdUtc = now;
            if (File.Exists(markerPath))
            {
                try
                {
                    var existing = JsonSerializer.Deserialize<NovelOwnershipMarker>(
                        File.ReadAllText(markerPath, Encoding.UTF8));
                    if (existing?.CreatedUtc is { } savedCreatedUtc
                        && savedCreatedUtc != default)
                    {
                        createdUtc = savedCreatedUtc;
                    }
                }
                catch (JsonException)
                {
                    Log("The existing novel ownership marker was invalid and will be replaced.");
                }
            }

            var marker = new NovelOwnershipMarker(
                SchemaVersion: 1,
                Application: AppName,
                NovelSlug: config.NovelSlug,
                StartUrl: config.StartUrl,
                CreatedUtc: createdUtc,
                UpdatedUtc: now);
            var json = JsonSerializer.Serialize(marker, new JsonSerializerOptions { WriteIndented = true });
            RunFileActionWithRetry(() => File.WriteAllText(tempPath, json, Encoding.UTF8));
            RunFileActionWithRetry(() => File.Move(tempPath, markerPath, overwrite: true));
            return true;
        }
        catch (Exception ex) when (IsPathAccessException(ex))
        {
            ShowPathAccessError(
                "Novel Folder Not Accessible",
                "Kiskadee could not create the safety marker for this novel folder.",
                markerPath,
                ex);
            return false;
        }
        finally
        {
            TryDelete(tempPath);
        }
    }

    private bool TryPrepareWritableFolder(
        string folder,
        string title,
        string intro,
        IWin32Window? dialogOwner = null)
    {
        try
        {
            RunFileActionWithRetry(() => Directory.CreateDirectory(folder));
            var probePath = Path.Combine(folder, $".kiskadee-write-test-{Guid.NewGuid():N}.tmp");
            RunFileActionWithRetry(() => File.WriteAllText(probePath, string.Empty, Encoding.UTF8));
            RunFileActionWithRetry(() => File.Delete(probePath));
            return true;
        }
        catch (Exception ex) when (IsPathAccessException(ex))
        {
            ShowPathAccessError(title, intro, folder, ex, dialogOwner);
            return false;
        }
    }

    private void ShowPathAccessError(
        string title,
        string intro,
        string path,
        Exception exception,
        IWin32Window? dialogOwner = null)
    {
        var root = exception.GetBaseException();
        Log($"Path access error at {path}: {root.Message}");
        MessageBox.Show(
            dialogOwner ?? this,
            $"{intro}\n\nPath:\n{path}\n\nWindows said:\n{root.Message}\n\nChoose a normal folder you own, such as Documents\\Kiskadee Audio. Avoid protected system folders, OneDrive folders that are syncing or locked, and files currently open in another app.",
            title,
            MessageBoxButtons.OK,
            MessageBoxIcon.Error);
    }

    private static bool IsPathAccessException(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is UnauthorizedAccessException
                or IOException
                or DirectoryNotFoundException
                or PathTooLongException
                or NotSupportedException)
            {
                return true;
            }

            var message = current.Message.ToLowerInvariant();
            if (message.Contains("access", StringComparison.Ordinal)
                || message.Contains("denied", StringComparison.Ordinal)
                || message.Contains("path", StringComparison.Ordinal)
                || message.Contains("directory", StringComparison.Ordinal)
                || message.Contains("file", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static int ResolveAudioWorkerCount(bool autoAudioWorkers, int manualAudioWorkers)
    {
        return autoAudioWorkers
            ? CalculateAutoAudioWorkerCount()
            : Math.Clamp(manualAudioWorkers, ManualMinAudioWorkers, ManualMaxAudioWorkers);
    }

    private static bool ShouldReduceAudioWorkers(RunConfig config, int workerCount, Exception exception)
    {
        return config.AutoAudioWorkers
            && workerCount > AutoMinAudioWorkers
            && IsSystemPressureException(exception);
    }

    private static bool IsSystemPressureException(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is OutOfMemoryException)
            {
                return true;
            }

            if (current is System.ComponentModel.Win32Exception win32Exception
                && win32Exception.NativeErrorCode is 8 or 14 or 1450 or 1455)
            {
                return true;
            }

            var message = current.Message.ToLowerInvariant();
            if (message.Contains("out of memory", StringComparison.Ordinal)
                || message.Contains("not enough memory", StringComparison.Ordinal)
                || message.Contains("paging file", StringComparison.Ordinal)
                || message.Contains("insufficient system resources", StringComparison.Ordinal)
                || message.Contains("bad allocation", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static (string? CurrentUrl, int ChapterIndex) ResolveSavedRunPoint(
        RunConfig config,
        string statePath,
        string manifestPath,
        string? fallbackUrl,
        int fallbackChapterIndex)
    {
        var missingEntry = FindFirstMissingManifestEntry(manifestPath, config);
        if (missingEntry is not null)
        {
            return (missingEntry.PageUrl, missingEntry.ChapterIndex);
        }

        if (File.Exists(statePath))
        {
            var state = LoadState(statePath);
            if (state?.Finished == true)
            {
                return (null, state.ChapterIndex);
            }

            if (!string.IsNullOrWhiteSpace(state?.CurrentUrl) && state.ChapterIndex > 0)
            {
                return (state.CurrentUrl, state.ChapterIndex);
            }
        }

        return (fallbackUrl, fallbackChapterIndex);
    }

    private async Task<ScrapeStopReason> ScrapeChaptersAsync(
        RunConfig config,
        string statePath,
        string? currentUrl,
        int chapterIndex,
        ChannelWriter<ChapterJob> writer,
        bool resumeQueuedText,
        CancellationToken token)
    {
        Exception? error = null;
        var queuedCount = 0;

        try
        {
            var queuedTextByIndex = new Dictionary<int, ChapterJob>();

            if (resumeQueuedText)
            {
                var queuedTextJobs = LoadQueuedTextJobs(config)
                    .OrderBy(job => job.ChapterIndex)
                    .ToList();

                queuedTextByIndex = queuedTextJobs
                    .GroupBy(job => job.ChapterIndex)
                    .ToDictionary(group => group.Key, group => group.First());

                foreach (var job in queuedTextJobs)
                {
                    token.ThrowIfCancellationRequested();
                    await WaitIfPausedAsync(token);
                    await writer.WriteAsync(job, token);

                    Log($"Requeued fetched text for chapter {job.ChapterIndex}: {job.ChapterTitle}");
                }

                var advanced = AdvancePastQueuedText(currentUrl, chapterIndex, queuedTextByIndex);
                if (advanced.QueuedChapterCount > 0)
                {
                    currentUrl = advanced.CurrentUrl;
                    chapterIndex = advanced.ChapterIndex;

                    if (string.IsNullOrWhiteSpace(currentUrl))
                    {
                        Log($"Found {advanced.QueuedChapterCount} queued fetched chapter(s); no next URL remains after chapter {chapterIndex - 1}.");
                    }
                    else
                    {
                        Log($"Found {advanced.QueuedChapterCount} queued fetched chapter(s); continuing new fetches from chapter {chapterIndex}: {currentUrl}");
                    }
                }
            }

            while (!string.IsNullOrWhiteSpace(currentUrl))
            {
                token.ThrowIfCancellationRequested();
                await WaitIfPausedAsync(token);

                if (resumeQueuedText && queuedTextByIndex.TryGetValue(chapterIndex, out var queuedJob))
                {
                    Log($"Fetched text already queued for chapter {chapterIndex}; advancing to saved next URL.");
                    currentUrl = queuedJob.NextUrl;
                    chapterIndex++;

                    if (string.IsNullOrWhiteSpace(currentUrl))
                    {
                        Log("No next link found after queued text; scraper is done.");
                        return ScrapeStopReason.EndOfContent;
                    }

                    continue;
                }

                SetStatus($"Fetching chapter {chapterIndex}");
                Log($"Fetching: {currentUrl}");
                var chapter = await FetchChapterAsync(config, statePath, currentUrl, chapterIndex, config.SkipLikelyTranslatorNotes, token);
                if (string.IsNullOrWhiteSpace(chapter.Content))
                {
                    Log("No content extracted; stopping.");
                    return ScrapeStopReason.NoContent;
                }

                if (resumeQueuedText && QueuedTextExists(config, chapterIndex))
                {
                    Log($"Fetched text already queued for chapter {chapterIndex}; skipping duplicate fetch result.");
                    currentUrl = chapter.NextUrl;
                    chapterIndex++;
                    continue;
                }

                var textPath = await SaveChapterTextQueueFileUntilAvailableAsync(config, chapterIndex, currentUrl, chapter.Title, chapter.NextUrl, chapter.Content, token);
                await writer.WriteAsync(new ChapterJob(chapterIndex, currentUrl, chapter.Title, chapter.NextUrl, textPath), token);

                Log($"Fetched chapter {chapterIndex}: {chapter.Title}");
                queuedCount++;

                if (string.IsNullOrWhiteSpace(chapter.NextUrl))
                {
                    Log("No next link found; scraper is done.");
                    return ScrapeStopReason.EndOfContent;
                }

                currentUrl = chapter.NextUrl;
                chapterIndex++;

                if (config.MaxChapters > 0 && queuedCount >= config.MaxChapters)
                {
                    Log($"Reached max chapter limit: {config.MaxChapters}.");
                    return ScrapeStopReason.MaxChapters;
                }

                var delaySeconds = config.MinDelaySeconds == config.MaxDelaySeconds
                    ? config.MinDelaySeconds
                    : _random.Next(config.MinDelaySeconds, config.MaxDelaySeconds + 1);
                if (delaySeconds > 0)
                {
                    Log($"Waiting {delaySeconds}s before next chapter...");
                    await DelayWithPauseAsync(TimeSpan.FromSeconds(delaySeconds), token);
                }
            }

            return ScrapeStopReason.EndOfContent;
        }
        catch (Exception ex)
        {
            error = ex;
            throw;
        }
        finally
        {
            writer.TryComplete(error);
        }
    }

    private async Task ProcessSpeechQueueAsync(
        RunConfig config,
        ChannelReader<ChapterJob> reader,
        ChannelWriter<WavConversionJob> writer,
        bool makeMp3,
        ChapterCompletionTracker completionTracker,
        NovelCharacterDirectory? characterDirectory,
        CancellationToken token)
    {
        Exception? error = null;
        await using var speechSession = CreateSpeechSynthesisSession(config);
        await using var aiEditorSession = await LocalAiEditorSession.TryStartAsync(config.LocalAiEditor, config.OutputFolder, Log, token);

        try
        {
            await foreach (var job in reader.ReadAllAsync(token))
            {
                token.ThrowIfCancellationRequested();
                await WaitIfPausedAsync(token);

                try
                {
                    var wavJob = await ProcessSpeechJobAsync(
                        config,
                        makeMp3,
                        completionTracker,
                        speechSession,
                        aiEditorSession,
                        characterDirectory,
                        job,
                        token);
                    if (wavJob is not null)
                    {
                        var queuedForConversion = false;
                        try
                        {
                            await writer.WriteAsync(wavJob, token);
                            queuedForConversion = true;
                        }
                        finally
                        {
                            if (!queuedForConversion)
                            {
                                CleanupAbandonedWavJob(wavJob);
                            }
                        }
                    }
                }
                catch (Exception ex) when (!token.IsCancellationRequested && IsPathAccessException(ex))
                {
                    LogPathAccessAndContinue(config, job, ex);
                }
            }
        }
        catch (Exception ex)
        {
            error = ex;
            throw;
        }
        finally
        {
            writer.TryComplete(error);
        }
    }

    private async Task<WavConversionJob?> ProcessSpeechJobAsync(
        RunConfig config,
        bool makeMp3,
        ChapterCompletionTracker completionTracker,
        ISpeechSynthesisSession speechSession,
        LocalAiEditorSession? aiEditorSession,
        NovelCharacterDirectory? characterDirectory,
        ChapterJob job,
        CancellationToken token)
    {
        var safeTitle = Slugify(job.ChapterTitle);
        var extension = makeMp3 ? ".mp3" : ".wav";
        var outputPath = Path.Combine(config.OutputFolder, $"chapter_{job.ChapterIndex:0000}_{safeTitle}{extension}");
        var chapterTimer = Stopwatch.StartNew();
        SetStatus($"Speech: chapter {job.ChapterIndex}");

        var readTimer = Stopwatch.StartNew();
        var content = await ReadAllTextWithRetryAsync(job.ContentPath, token);
        readTimer.Stop();
        Log($"Chapter {job.ChapterIndex} loaded queued text in {FormatDuration(readTimer.Elapsed)} ({content.Length:N0} chars).");

        if (IsValidAudioFile(outputPath))
        {
            await UpdateNovelCharacterDirectoryAsync(
                characterDirectory,
                job,
                content,
                includeEditorContext: false,
                token);
            Log($"Audio already exists for chapter {job.ChapterIndex}; keeping {outputPath}");
            CompleteChapter(job, outputPath, completionTracker, "existing audio", chapterTimer);
            return null;
        }

        Log($"{speechSession.EngineDisplayName} converting \"{job.ChapterTitle}\" to temporary WAV for {outputPath}");
        return await WriteSpeechWavJobAsync(
            content,
            outputPath,
            makeMp3,
            config,
            speechSession,
            aiEditorSession,
            characterDirectory,
            job,
            chapterTimer,
            token);
    }

    private async Task ProcessConversionQueueAsync(
        int workerNumber,
        RunConfig config,
        ChannelReader<WavConversionJob> reader,
        bool makeMp3,
        ChapterCompletionTracker completionTracker,
        CancellationToken token)
    {
        await foreach (var wavJob in reader.ReadAllAsync(token))
        {
            token.ThrowIfCancellationRequested();
            await WaitIfPausedAsync(token);

            try
            {
                await ProcessWavConversionJobAsync(workerNumber, makeMp3, completionTracker, wavJob, token);
            }
            catch (Exception ex) when (!token.IsCancellationRequested && IsPathAccessException(ex))
            {
                LogPathAccessAndContinue(config, wavJob.Job, ex);
            }
        }
    }

    private async Task ProcessWavConversionJobAsync(
        int workerNumber,
        bool makeMp3,
        ChapterCompletionTracker completionTracker,
        WavConversionJob wavJob,
        CancellationToken token)
    {
        var completed = false;
        try
        {
            var outputLock = GetOutputFileLock(wavJob.OutputPath);
            var lockTimer = Stopwatch.StartNew();
            await outputLock.WaitAsync(token);
            lockTimer.Stop();
            if (lockTimer.Elapsed > TimeSpan.FromSeconds(1))
            {
                Log($"Chapter {wavJob.Job.ChapterIndex} waited {FormatDuration(lockTimer.Elapsed)} for output-file lock.");
            }

            try
            {
                if (IsValidAudioFile(wavJob.OutputPath))
                {
                    Log($"Audio already exists for chapter {wavJob.Job.ChapterIndex}; keeping {wavJob.OutputPath}");
                }
                else
                {
                    if (makeMp3)
                    {
                        SetStatus($"MP3 worker {workerNumber}: chapter {wavJob.Job.ChapterIndex}");
                        Log($"Chapter {wavJob.Job.ChapterIndex} ffmpeg MP3 encoding starting on worker {workerNumber}.");
                        var ffmpegTimer = Stopwatch.StartNew();
                        await ConvertWavToMp3Async(wavJob.TempWavPath, wavJob.TempAudioPath, wavJob.Volume, token);
                        ffmpegTimer.Stop();
                        wavJob.FfmpegElapsed = ffmpegTimer.Elapsed;
                        Log($"Chapter {wavJob.Job.ChapterIndex} ffmpeg finished in {FormatDuration(wavJob.FfmpegElapsed)}; temp MP3 {ProgramStorageBudget.FormatBytes(GetFileLengthSafe(wavJob.TempAudioPath))}.");
                    }

                    Log($"Chapter {wavJob.Job.ChapterIndex} publishing completed audio to output folder.");
                    var publishTimer = Stopwatch.StartNew();
                    await PublishCompletedAudioAsync(wavJob.TempAudioPath, wavJob.OutputPath, token);
                    publishTimer.Stop();
                    wavJob.PublishElapsed = publishTimer.Elapsed;
                }

                if (!IsValidAudioFile(wavJob.OutputPath))
                {
                    throw new InvalidOperationException($"The generated audio file is missing or too small: {wavJob.OutputPath}");
                }
            }
            finally
            {
                outputLock.Release();
            }

            CompleteChapter(wavJob.Job, wavJob.OutputPath, completionTracker, $"MP3 worker {workerNumber}", wavJob.ChapterTimer);
            wavJob.ChapterTimer.Stop();
            Log(
                $"Chapter {wavJob.Job.ChapterIndex} conversion timings: clean {FormatDuration(wavJob.CleanElapsed)}, temp folder {FormatDuration(wavJob.TempFolderElapsed)}, speech {FormatDuration(wavJob.SpeechElapsed)}, ffmpeg {FormatDuration(wavJob.FfmpegElapsed)}, publish {FormatDuration(wavJob.PublishElapsed)}, total {FormatDuration(wavJob.ChapterTimer.Elapsed)}, final {ProgramStorageBudget.FormatBytes(GetFileLengthSafe(wavJob.OutputPath))}.");

            TryDelete(wavJob.Job.ContentPath);
            TryDelete(GetQueuedTextMetadataPath(wavJob.Job.ContentPath));
            completed = true;
        }
        finally
        {
            if (!completed && wavJob.ChapterTimer.IsRunning)
            {
                wavJob.ChapterTimer.Stop();
            }

            ReleaseSpeechBudget(wavJob.EstimatedSpeechBytes);
            CleanupWavConversionJob(wavJob);
        }
    }

    private void CompleteChapter(ChapterJob job, string outputPath, ChapterCompletionTracker completionTracker, string source, Stopwatch chapterTimer)
    {
        var manifestTimer = Stopwatch.StartNew();
        if (completionTracker.RecordCompleted(job, outputPath))
        {
            Log("No next link found; done.");
        }
        manifestTimer.Stop();
        if (manifestTimer.Elapsed > TimeSpan.FromSeconds(1))
        {
            Log($"Chapter {job.ChapterIndex} manifest/state update took {FormatDuration(manifestTimer.Elapsed)}.");
        }

        if (source == "existing audio")
        {
            TryDelete(job.ContentPath);
            TryDelete(GetQueuedTextMetadataPath(job.ContentPath));
            chapterTimer.Stop();
            Log($"Chapter {job.ChapterIndex} completed from existing audio in {FormatDuration(chapterTimer.Elapsed)}.");
        }
    }

    private static void CleanupWavConversionJob(WavConversionJob wavJob)
    {
        TryDelete(wavJob.TempWavPath);
        TryDelete(wavJob.TempAudioPath);
        TryDeleteDirectory(wavJob.ConversionFolder);
    }

    private async Task<NovelCharacterDirectory?> TryLoadCharacterDirectoryAsync(
        RunConfig config,
        CancellationToken token)
    {
        try
        {
            return await NovelCharacterDirectory.LoadAsync(
                config.OutputFolder,
                config.NovelSlug,
                Log,
                token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log(
                $"Character directory is unavailable for this run; audio generation will continue without persistent character context: {ex.GetBaseException().Message}");
            return null;
        }
    }

    private void CleanupAbandonedWavJob(WavConversionJob wavJob)
    {
        if (wavJob.ChapterTimer.IsRunning)
        {
            wavJob.ChapterTimer.Stop();
        }

        ReleaseSpeechBudget(wavJob.EstimatedSpeechBytes);
        CleanupWavConversionJob(wavJob);
    }

    private void LogPathAccessAndContinue(RunConfig config, ChapterJob job, Exception exception)
    {
        var root = exception.GetBaseException();
        Log($"Chapter {job.ChapterIndex} could not finish because Windows blocked file access: {root.Message}");
        Log($"Keeping queued text for chapter {job.ChapterIndex}; the run will continue and Resume can retry it later.");
        SetStatus($"Skipped locked chapter {job.ChapterIndex}");

        _ = TryLogScrapeFailureBestEffortAsync(config, new ScrapeFailureRecord(
            DateTimeOffset.UtcNow,
            job.PageUrl,
            job.ChapterIndex,
            1,
            null,
            root.GetType().Name,
            root.Message,
            true,
            "retry-queued-text-on-resume",
            job.ContentPath));
    }

    private async Task<ChapterResult> FetchChapterAsync(
        RunConfig config,
        string statePath,
        string url,
        int chapterIndex,
        bool skipLikelyTranslatorNotes,
        CancellationToken token)
    {
        var attempt = 1;

        while (true)
        {
            token.ThrowIfCancellationRequested();

            try
            {
                using var request = BuildChapterRequest(url);
                using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);

                if (response.StatusCode == HttpStatusCode.Forbidden)
                {
                    await LogScrapeFailureAsync(config, new ScrapeFailureRecord(
                        DateTimeOffset.UtcNow,
                        url,
                        chapterIndex,
                        attempt,
                        (int)response.StatusCode,
                        null,
                        "HTTP 403 Forbidden.",
                        false,
                        "manual-action-required",
                        null),
                        token);
                    await SaveScrapeWaitStateAsync(config, url, chapterIndex, "manual-action-required", 0, token);
                    SetStatus($"Blocked on chapter {chapterIndex}");

                    if (await PromptRetryAfterManualActionAsync(url, chapterIndex))
                    {
                        attempt++;
                        continue;
                    }

                    throw new InvalidOperationException($"Scraping paused by 403 Forbidden at chapter {chapterIndex}: {url}");
                }

                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    await LogScrapeFailureAsync(config, new ScrapeFailureRecord(
                        DateTimeOffset.UtcNow,
                        url,
                        chapterIndex,
                        attempt,
                        (int)response.StatusCode,
                        null,
                        "HTTP 404 Not Found.",
                        false,
                        "terminal-not-found",
                        null),
                        token);
                    throw new InvalidOperationException($"Chapter URL returned 404 Not Found: {url}");
                }

                if (IsRetryableStatus(response.StatusCode))
                {
                    var delay = GetRetryDelay(response.StatusCode, attempt);
                    await LogScrapeFailureAsync(config, new ScrapeFailureRecord(
                        DateTimeOffset.UtcNow,
                        url,
                        chapterIndex,
                        attempt,
                        (int)response.StatusCode,
                        null,
                        $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}.",
                        true,
                        GetRetryAction(response.StatusCode),
                        null),
                        token);
                    Log($"Server returned {(int)response.StatusCode}; retrying in {FormatDelay(delay)} (attempt {attempt}).");
                    await WaitBeforeRetryAsync(config, statePath, url, chapterIndex, delay, GetRetryAction(response.StatusCode), token);
                    attempt++;
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    await LogScrapeFailureAsync(config, new ScrapeFailureRecord(
                        DateTimeOffset.UtcNow,
                        url,
                        chapterIndex,
                        attempt,
                        (int)response.StatusCode,
                        null,
                        $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}.",
                        false,
                        "terminal-http-error",
                        null),
                        token);
                    response.EnsureSuccessStatusCode();
                }

                var html = await response.Content.ReadAsStringAsync(token);

                try
                {
                    return ParseChapter(html, url, skipLikelyTranslatorNotes);
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
                {
                    var debugPath = await SaveDebugHtmlAsync(config, chapterIndex, html, token);
                    await LogScrapeFailureAsync(config, new ScrapeFailureRecord(
                        DateTimeOffset.UtcNow,
                        url,
                        chapterIndex,
                        attempt,
                        (int)response.StatusCode,
                        ex.GetType().Name,
                        ex.Message,
                        false,
                        "parser-debug-stop",
                        debugPath),
                        token);
                    throw new InvalidOperationException($"Could not parse chapter {chapterIndex}. Debug HTML saved to {debugPath}", ex);
                }
            }
            catch (Exception ex) when (!token.IsCancellationRequested && IsRetryableRequestException(ex))
            {
                var statusCode = GetStatusCode(ex);
                var delay = GetRetryDelay(statusCode, attempt);
                var action = statusCode.HasValue ? GetRetryAction(statusCode.Value) : "wait-network-retry";
                await LogScrapeFailureAsync(config, new ScrapeFailureRecord(
                    DateTimeOffset.UtcNow,
                    url,
                    chapterIndex,
                    attempt,
                    statusCode.HasValue ? (int)statusCode.Value : null,
                    ex.GetType().Name,
                    ex.Message,
                    true,
                    action,
                    null),
                    token);
                Log($"Request failed: {ex.Message}; retrying in {FormatDelay(delay)} (attempt {attempt}).");
                await WaitForNetworkRecoveryAsync(config, statePath, url, chapterIndex, token);
                await WaitBeforeRetryAsync(config, statePath, url, chapterIndex, delay, action, token);
                attempt++;
            }
        }
    }

    private async Task<string> SaveChapterTextQueueFileUntilAvailableAsync(
        RunConfig config,
        int chapterIndex,
        string pageUrl,
        string chapterTitle,
        string? nextUrl,
        string content,
        CancellationToken token)
    {
        while (true)
        {
            try
            {
                return await SaveChapterTextQueueFileAsync(config, chapterIndex, pageUrl, chapterTitle, nextUrl, content, token);
            }
            catch (Exception ex) when (!token.IsCancellationRequested && IsPathAccessException(ex))
            {
                var root = ex.GetBaseException();
                Log($"Could not queue fetched text for chapter {chapterIndex}: {root.Message}");
                Log("Retrying the queue write in 10 seconds without fetching a new chapter.");
                await DelayWithPauseAsync(TimeSpan.FromSeconds(10), token);
            }
        }
    }

    private static async Task<string> SaveChapterTextQueueFileAsync(
        RunConfig config,
        int chapterIndex,
        string pageUrl,
        string chapterTitle,
        string? nextUrl,
        string content,
        CancellationToken token)
    {
        var queueFolder = Path.Combine(config.OutputFolder, TextQueueFolderName);
        await RunFileActionWithRetryAsync(() => Directory.CreateDirectory(queueFolder), token);

        var fileName = $"chapter_{chapterIndex:0000}_{Slugify(chapterTitle)}.txt";
        var path = Path.Combine(queueFolder, fileName);
        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";

        await WriteAllTextWithRetryAsync(tempPath, content, token);
        await MoveFileWithRetryAsync(tempPath, path, token);

        var metadataPath = GetQueuedTextMetadataPath(path);
        var metadataTempPath = $"{metadataPath}.{Guid.NewGuid():N}.tmp";
        var metadata = new QueuedTextMetadata(chapterIndex, pageUrl, chapterTitle, nextUrl, Path.GetFileName(path), DateTimeOffset.Now);
        await WriteAllTextWithRetryAsync(
            metadataTempPath,
            JsonSerializer.Serialize(metadata, new JsonSerializerOptions { WriteIndented = true }),
            token);
        await MoveFileWithRetryAsync(metadataTempPath, metadataPath, token);

        return path;
    }

    private static string GetQueuedTextMetadataPath(string textPath) => $"{textPath}.json";

    private static async Task SaveEditorNameGlossaryAsync(
        RunConfig config,
        IReadOnlyList<string> characterNames,
        CancellationToken token)
    {
        if (characterNames.Count == 0)
        {
            return;
        }

        var glossaryPath = Path.Combine(config.OutputFolder, $"editor_name_glossary_{config.NovelSlug}.txt");
        var existingLines = Array.Empty<string>();
        if (File.Exists(glossaryPath))
        {
            var existingText = await ReadAllTextWithRetryAsync(glossaryPath, token);
            existingLines = existingText
                .Split(["\r\n", "\n"], StringSplitOptions.None);
        }

        var comments = existingLines
            .Select(line => line.TrimEnd())
            .Where(line => line.TrimStart().StartsWith("#", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (comments.Count == 0)
        {
            comments.Add("# Kiskadee editor name glossary");
            comments.Add("# Review this list when line-by-line translations spell names inconsistently.");
        }

        var names = existingLines
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith("#", StringComparison.Ordinal))
            .Concat(characterNames)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var content = string.Join(Environment.NewLine, comments)
            + Environment.NewLine
            + Environment.NewLine
            + string.Join(Environment.NewLine, names)
            + Environment.NewLine;
        await WriteAllTextWithRetryAsync(glossaryPath, content, token);
    }

    private static string FormatNameList(IReadOnlyList<string> characterNames)
    {
        if (characterNames.Count == 0)
        {
            return "none";
        }

        return string.Join(", ", characterNames.Take(8));
    }

    private static bool QueuedTextExists(RunConfig config, int chapterIndex)
    {
        var queueFolder = Path.Combine(config.OutputFolder, TextQueueFolderName);
        if (!Directory.Exists(queueFolder))
        {
            return false;
        }

        try
        {
            return Directory
                .EnumerateFiles(queueFolder, $"chapter_{chapterIndex:0000}_*.txt", SearchOption.TopDirectoryOnly)
                .Any(path => File.Exists(GetQueuedTextMetadataPath(path)));
        }
        catch
        {
            return false;
        }
    }

    private static IEnumerable<ChapterJob> LoadQueuedTextJobs(RunConfig config)
    {
        var queueFolder = Path.Combine(config.OutputFolder, TextQueueFolderName);
        if (!Directory.Exists(queueFolder))
        {
            yield break;
        }

        string[] metadataPaths;
        try
        {
            metadataPaths = Directory.GetFiles(queueFolder, "*.txt.json", SearchOption.TopDirectoryOnly);
        }
        catch
        {
            yield break;
        }

        foreach (var metadataPath in metadataPaths)
        {
            QueuedTextMetadata? metadata;
            try
            {
                metadata = JsonSerializer.Deserialize<QueuedTextMetadata>(File.ReadAllText(metadataPath, Encoding.UTF8));
            }
            catch
            {
                continue;
            }

            if (metadata is null || string.IsNullOrWhiteSpace(metadata.TextFileName))
            {
                continue;
            }

            var textPath = Path.Combine(queueFolder, metadata.TextFileName);
            if (!File.Exists(textPath))
            {
                continue;
            }

            yield return new ChapterJob(
                metadata.ChapterIndex,
                metadata.PageUrl,
                metadata.ChapterTitle,
                metadata.NextUrl,
                textPath);
        }
    }

    private static QueuedFetchAdvance AdvancePastQueuedText(
        string? currentUrl,
        int chapterIndex,
        IReadOnlyDictionary<int, ChapterJob> queuedTextByIndex)
    {
        var advancedCount = 0;

        while (queuedTextByIndex.TryGetValue(chapterIndex, out var queuedJob))
        {
            advancedCount++;
            currentUrl = queuedJob.NextUrl;
            chapterIndex++;

            if (string.IsNullOrWhiteSpace(currentUrl))
            {
                break;
            }
        }

        return new QueuedFetchAdvance(currentUrl, chapterIndex, advancedCount);
    }

    private static HttpRequestMessage BuildChapterRequest(string url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);

        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            request.Headers.Referrer = new Uri(uri.GetLeftPart(UriPartial.Authority) + "/");
            request.Headers.TryAddWithoutValidation("Origin", uri.GetLeftPart(UriPartial.Authority));
        }

        request.Headers.TryAddWithoutValidation("Sec-Fetch-Dest", "document");
        request.Headers.TryAddWithoutValidation("Sec-Fetch-Mode", "navigate");
        request.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "same-origin");
        request.Headers.TryAddWithoutValidation("Sec-Fetch-User", "?1");

        return request;
    }

    private static bool IsRetryableStatus(HttpStatusCode statusCode)
    {
        return statusCode == HttpStatusCode.RequestTimeout
            || statusCode == HttpStatusCode.TooManyRequests
            || (int)statusCode >= 500;
    }

    private static HttpStatusCode? GetStatusCode(Exception exception)
    {
        return exception is HttpRequestException { StatusCode: { } statusCode }
            ? statusCode
            : null;
    }

    private static string GetRetryAction(HttpStatusCode statusCode)
    {
        return statusCode switch
        {
            HttpStatusCode.TooManyRequests => "wait-rate-limit-retry",
            HttpStatusCode.RequestTimeout => "wait-timeout-retry",
            HttpStatusCode.InternalServerError
                or HttpStatusCode.BadGateway
                or HttpStatusCode.ServiceUnavailable
                or HttpStatusCode.GatewayTimeout => "wait-server-retry",
            _ when (int)statusCode >= 500 => "wait-server-retry",
            _ => "wait-http-retry"
        };
    }

    private static TimeSpan GetRetryDelay(HttpStatusCode? statusCode, int attempt)
    {
        if (statusCode == HttpStatusCode.TooManyRequests)
        {
            return TimeSpan.FromSeconds(Math.Min(600, 120 * Math.Max(1, attempt)));
        }

        return TimeSpan.FromSeconds(Math.Min(300, 30 * Math.Max(1, attempt)));
    }

    private static string FormatDelay(TimeSpan delay)
    {
        return delay.TotalMinutes >= 1
            ? $"{Math.Ceiling(delay.TotalMinutes)}m"
            : $"{Math.Ceiling(delay.TotalSeconds)}s";
    }

    private static bool IsRetryableRequestException(Exception exception)
    {
        if (exception is TaskCanceledException)
        {
            return true;
        }

        if (exception is not HttpRequestException httpRequestException)
        {
            return false;
        }

        return !httpRequestException.StatusCode.HasValue
            || IsRetryableStatus(httpRequestException.StatusCode.Value);
    }

    private async Task WaitBeforeRetryAsync(
        RunConfig config,
        string statePath,
        string url,
        int chapterIndex,
        TimeSpan delay,
        string action,
        CancellationToken token)
    {
        await SaveScrapeWaitStateAsync(config, url, chapterIndex, action, (int)Math.Ceiling(delay.TotalSeconds), token);
        await DelayWithPauseAsync(delay, token);
    }

    private async Task WaitForNetworkRecoveryAsync(
        RunConfig config,
        string statePath,
        string url,
        int chapterIndex,
        CancellationToken token)
    {
        while (!NetworkInterface.GetIsNetworkAvailable())
        {
            const int waitSeconds = 15;
            await SaveScrapeWaitStateAsync(config, url, chapterIndex, "wait-network-recovery", waitSeconds, token);
            Log($"Network is unavailable; checking again in {waitSeconds}s...");
            await DelayWithPauseAsync(TimeSpan.FromSeconds(waitSeconds), token);
        }
    }

    private Task<bool> PromptRetryAfterManualActionAsync(string url, int chapterIndex)
    {
        var completion = new TaskCompletionSource<bool>();

        void ShowPrompt()
        {
            var result = MessageBox.Show(
                this,
                $"The site returned 403 Forbidden for chapter {chapterIndex}.\n\nURL:\n{url}\n\nComplete any manual action needed in your browser, then click Retry. Click Cancel to stop scraping.",
                "Manual Action Required",
                MessageBoxButtons.RetryCancel,
                MessageBoxIcon.Warning);
            completion.TrySetResult(result == DialogResult.Retry);
        }

        if (InvokeRequired)
        {
            BeginInvoke(ShowPrompt);
        }
        else
        {
            ShowPrompt();
        }

        return completion.Task;
    }

    private async Task LogScrapeFailureAsync(RunConfig config, ScrapeFailureRecord record, CancellationToken token)
    {
        try
        {
            await WriteScrapeFailureRecordAsync(config, record, token);
            var code = record.StatusCode.HasValue ? $"HTTP {record.StatusCode}" : record.ExceptionType ?? "error";
            Log($"Scrape error logged: chapter {record.ChapterIndex}, {code}, action={record.Action}, attempt={record.Attempt}.");
        }
        catch (Exception ex) when (!token.IsCancellationRequested && IsPathAccessException(ex))
        {
            Log($"Could not write scrape error log: {ex.GetBaseException().Message}");
        }
    }

    private async Task TryLogScrapeFailureBestEffortAsync(RunConfig config, ScrapeFailureRecord record)
    {
        try
        {
            await WriteScrapeFailureRecordAsync(config, record, CancellationToken.None);
        }
        catch (Exception ex) when (IsPathAccessException(ex))
        {
            Log($"Could not write scrape error log: {ex.GetBaseException().Message}");
        }
        catch (Exception ex)
        {
            Log($"Could not write scrape error log: {ex.GetBaseException().Message}");
        }
    }

    private static async Task WriteScrapeFailureRecordAsync(RunConfig config, ScrapeFailureRecord record, CancellationToken token)
    {
        var logPath = Path.Combine(config.OutputFolder, config.FailureLogFileName);
        await RunFileActionWithRetryAsync(() => Directory.CreateDirectory(Path.GetDirectoryName(logPath) ?? config.OutputFolder), token);
        var json = JsonSerializer.Serialize(record);
        await AppendAllTextWithRetryAsync(logPath, json + Environment.NewLine, token);
    }

    private async Task SaveScrapeWaitStateAsync(RunConfig config, string url, int chapterIndex, string action, int waitSeconds, CancellationToken token)
    {
        try
        {
            var waitPath = Path.Combine(config.OutputFolder, $"scrape_wait_{config.NovelSlug}.json");
            var state = new ScrapeWaitState(url, chapterIndex, action, waitSeconds, DateTimeOffset.UtcNow);
            var json = JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true });
            var tempPath = $"{waitPath}.{Guid.NewGuid():N}.tmp";
            await WriteAllTextWithRetryAsync(tempPath, json, token);
            await MoveFileWithRetryAsync(tempPath, waitPath, token);
        }
        catch (Exception ex) when (!token.IsCancellationRequested && IsPathAccessException(ex))
        {
            Log($"Could not write wait state: {ex.GetBaseException().Message}");
        }
    }

    private async Task<string> SaveDebugHtmlAsync(RunConfig config, int chapterIndex, string html, CancellationToken token)
    {
        ProgramStorageBudget.EnsureWithinBudget(
            config.OutputBaseFolder,
            Encoding.UTF8.GetByteCount(html),
            $"save parser debug HTML for chapter {chapterIndex}");

        try
        {
            var debugFolder = Path.Combine(config.OutputFolder, config.DebugFolderName);
            await RunFileActionWithRetryAsync(() => Directory.CreateDirectory(debugFolder), token);
            var path = Path.Combine(debugFolder, $"chapter_{chapterIndex:0000}_{DateTimeOffset.UtcNow:yyyyMMdd_HHmmss}.html");
            await WriteAllTextWithRetryAsync(path, html, token);
            return path;
        }
        catch (Exception ex) when (!token.IsCancellationRequested && IsPathAccessException(ex))
        {
            var message = $"debug HTML not saved: {ex.GetBaseException().Message}";
            Log(message);
            return message;
        }
    }

    private static ChapterResult ParseChapter(string html, string pageUrl, bool skipLikelyTranslatorNotes)
    {
        var doc = new HtmlAgilityPack.HtmlDocument();
        doc.LoadHtml(html);

        var titleNode = doc.DocumentNode.SelectSingleNode("//*[@data-reader-chapter-title-link]")
            ?? doc.DocumentNode.SelectSingleNode("//h2[contains(concat(' ', normalize-space(@class), ' '), ' chr-title ')]")
            ?? doc.DocumentNode.SelectSingleNode("//div[@id='chapter']//h2")
            ?? doc.DocumentNode.SelectSingleNode("//h1[contains(concat(' ', normalize-space(@class), ' '), ' chapter__title ')]")
            ?? doc.DocumentNode.SelectSingleNode("//h1[@id='chapter-heading']")
            ?? doc.DocumentNode.SelectSingleNode("//h1[contains(concat(' ', normalize-space(@class), ' '), ' entry-title ')]")
            ?? doc.DocumentNode.SelectSingleNode("//h1");
        var title = WebUtility.HtmlDecode(titleNode?.InnerText.Trim())
            ?? "(no title)";

        var contentNode = doc.GetElementbyId("chapter-content")
            ?? doc.GetElementbyId("chr-content")
            ?? doc.DocumentNode.SelectSingleNode("//*[contains(concat(' ', normalize-space(@class), ' '), ' chr-c ')]")
            ?? doc.DocumentNode.SelectSingleNode("//div[contains(concat(' ', normalize-space(@class), ' '), ' text-left ')]")
            ?? doc.DocumentNode.SelectSingleNode("//*[contains(concat(' ', normalize-space(@class), ' '), ' entry-content_wrap ')]")
            ?? doc.DocumentNode.SelectSingleNode("//*[contains(concat(' ', normalize-space(@class), ' '), ' entry-content ')]");

        if (contentNode is null)
        {
            if (TryParseNextJsChapterData(html, pageUrl, doc, skipLikelyTranslatorNotes, out var nextJsChapter))
            {
                return nextJsChapter;
            }

            throw new InvalidOperationException("No supported chapter content section found.");
        }

        var content = ExtractChapterParagraphText(
            contentNode.SelectNodes(".//p"),
            title,
            skipLikelyTranslatorNotes,
            "chapter content section");

        var nextNode = doc.DocumentNode
            .SelectSingleNode("//a[contains(concat(' ', normalize-space(@class), ' '), ' js-chapter-nav ') and @data-chapter-nav='next' and not(@disabled)]")
            ?? doc.DocumentNode.SelectSingleNode("//*[@data-reader-next-chapter and @href]")
            ?? doc.DocumentNode.SelectSingleNode("//div[contains(concat(' ', normalize-space(@class), ' '), ' nav-next ')]//a[@href]")
            ?? doc.DocumentNode.SelectSingleNode("//a[contains(concat(' ', normalize-space(@class), ' '), ' _navigation ') and contains(concat(' ', normalize-space(@class), ' '), ' _next ')]")
            ?? doc.DocumentNode.SelectSingleNode("//a[contains(concat(' ', normalize-space(@class), ' '), ' btn ') and contains(concat(' ', normalize-space(@class), ' '), ' next_page ')]")
            ?? doc.DocumentNode.SelectSingleNode("//a[contains(concat(' ', normalize-space(@rel), ' '), ' next ')]");
        var href = nextNode?.GetAttributeValue("data-chapter-url", string.Empty);
        if (string.IsNullOrWhiteSpace(href))
        {
            href = nextNode?.GetAttributeValue("href", string.Empty);
        }
        var nextUrl = string.IsNullOrWhiteSpace(href) ? null : new Uri(new Uri(pageUrl), href).ToString();

        return new ChapterResult(title, content, nextUrl);
    }

    private static bool TryParseNextJsChapterData(
        string html,
        string pageUrl,
        HtmlAgilityPack.HtmlDocument pageDocument,
        bool skipLikelyTranslatorNotes,
        out ChapterResult chapter)
    {
        chapter = default!;

        var chunks = DecodeNextJsFlightChunks(html);
        if (chunks.Count == 0)
        {
            return false;
        }

        var contentReference = FindNextJsFlightReference(chunks, "chapter_content");
        var contentHtml = string.IsNullOrWhiteSpace(contentReference)
            ? null
            : FindNextJsTextRecord(chunks, contentReference);

        if (string.IsNullOrWhiteSpace(contentHtml) || !LooksLikeChapterHtml(contentHtml))
        {
            contentHtml = FindNextJsChapterHtmlChunk(chunks);
        }

        if (string.IsNullOrWhiteSpace(contentHtml))
        {
            return false;
        }

        var title = FindNextJsFlightStringProperty(chunks, "chapter_name")
            ?? GetMetaContent(pageDocument, "og:novel:chapter_name")
            ?? "(no title)";

        var contentDocument = new HtmlAgilityPack.HtmlDocument();
        contentDocument.LoadHtml(contentHtml);
        var content = ExtractChapterParagraphText(
            contentDocument.DocumentNode.SelectNodes("//p"),
            title,
            skipLikelyTranslatorNotes,
            "Next.js chapter payload");

        if (string.IsNullOrWhiteSpace(content))
        {
            return false;
        }

        var nextChapterId = FindNextJsNextChapterId(chunks);
        var nextUrl = string.IsNullOrWhiteSpace(nextChapterId)
            ? null
            : BuildNextJsChapterUrl(pageUrl, nextChapterId, chunks);

        chapter = new ChapterResult(title, content, nextUrl);
        return true;
    }

    private static string ExtractChapterParagraphText(
        IEnumerable<HtmlNode>? paragraphs,
        string title,
        bool skipLikelyTranslatorNotes,
        string sourceDescription)
    {
        if (paragraphs is null)
        {
            throw new InvalidOperationException($"No paragraph tags found inside the {sourceDescription}.");
        }

        var parts = new List<string>();
        foreach (var paragraph in paragraphs)
        {
            var text = Sanitize(WebUtility.HtmlDecode(paragraph.InnerText));
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            if (text.Equals(title, StringComparison.OrdinalIgnoreCase)
                || (text.Contains("###", StringComparison.Ordinal) && text.Contains(title, StringComparison.OrdinalIgnoreCase))
                || text.Equals("Advertisement", StringComparison.OrdinalIgnoreCase)
                || text.Equals("Continue Reading", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (skipLikelyTranslatorNotes && LooksLikeTranslatorNote(text))
            {
                if (parts.Count == 0)
                {
                    continue;
                }

                break;
            }

            parts.Add(text);
        }

        return string.Join(" ", parts);
    }

    private static List<string> DecodeNextJsFlightChunks(string html)
    {
        var chunks = new List<string>();
        var matches = Regex.Matches(
            html,
            @"self\.__next_f\.push\(\[1,""(?<value>(?:\\.|[^""\\])*)""\]\)",
            RegexOptions.Singleline | RegexOptions.CultureInvariant);

        foreach (Match match in matches)
        {
            var decoded = DecodeJsonStringValue(match.Groups["value"].Value);
            if (!string.IsNullOrEmpty(decoded))
            {
                chunks.Add(decoded);
            }
        }

        return chunks;
    }

    private static string? DecodeJsonStringValue(string value)
    {
        try
        {
            return JsonSerializer.Deserialize<string>($"\"{value}\"");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? FindNextJsFlightReference(IReadOnlyList<string> chunks, string propertyName)
    {
        var pattern = $@"""{Regex.Escape(propertyName)}"":""\$(?<id>[0-9A-Za-z]+)""";
        foreach (var chunk in chunks)
        {
            var match = Regex.Match(chunk, pattern, RegexOptions.CultureInvariant);
            if (match.Success)
            {
                return match.Groups["id"].Value;
            }
        }

        return null;
    }

    private static string? FindNextJsTextRecord(IReadOnlyList<string> chunks, string recordId)
    {
        var markerPattern = $@"(?:^|\r?\n){Regex.Escape(recordId)}:T[0-9a-fA-F]+,\s*$";
        for (var i = 0; i + 1 < chunks.Count; i++)
        {
            if (Regex.IsMatch(chunks[i], markerPattern, RegexOptions.CultureInvariant))
            {
                return chunks[i + 1];
            }
        }

        return null;
    }

    private static string? FindNextJsChapterHtmlChunk(IEnumerable<string> chunks)
    {
        return chunks
            .Where(LooksLikeChapterHtml)
            .OrderByDescending(chunk => chunk.Length)
            .FirstOrDefault();
    }

    private static bool LooksLikeChapterHtml(string value)
    {
        return Regex.IsMatch(value, @"<p(?:\s|>)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
            && value.Contains("</p>", StringComparison.OrdinalIgnoreCase);
    }

    private static string? FindNextJsFlightStringProperty(IEnumerable<string> chunks, string propertyName)
    {
        var pattern = $@"""{Regex.Escape(propertyName)}"":""(?<value>(?:\\.|[^""\\])*)""";
        foreach (var chunk in chunks)
        {
            var match = Regex.Match(chunk, pattern, RegexOptions.CultureInvariant);
            if (!match.Success)
            {
                continue;
            }

            var decoded = DecodeJsonStringValue(match.Groups["value"].Value);
            if (!string.IsNullOrWhiteSpace(decoded))
            {
                return WebUtility.HtmlDecode(decoded.Trim());
            }
        }

        return null;
    }

    private static string? FindNextJsNextChapterId(IEnumerable<string> chunks)
    {
        const string pattern = @"""nextChapter"":\{[^}]*""chapter_id"":""(?<value>(?:\\.|[^""\\])*)""";
        foreach (var chunk in chunks)
        {
            var match = Regex.Match(chunk, pattern, RegexOptions.Singleline | RegexOptions.CultureInvariant);
            if (!match.Success)
            {
                continue;
            }

            var decoded = DecodeJsonStringValue(match.Groups["value"].Value);
            if (!string.IsNullOrWhiteSpace(decoded))
            {
                return decoded.Trim();
            }
        }

        return null;
    }

    private static string? BuildNextJsChapterUrl(string pageUrl, string nextChapterId, IReadOnlyList<string> chunks)
    {
        var pageUri = new Uri(pageUrl);
        var novelId = FindNextJsFlightStringProperty(chunks, "initialNovelId");
        if (string.IsNullOrWhiteSpace(novelId))
        {
            var segments = pageUri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var chapterRootIndex = Array.FindIndex(
                segments,
                segment => string.Equals(segment, "chapter", StringComparison.OrdinalIgnoreCase));

            if (chapterRootIndex >= 0 && chapterRootIndex + 1 < segments.Length)
            {
                novelId = Uri.UnescapeDataString(segments[chapterRootIndex + 1]);
            }
        }

        if (string.IsNullOrWhiteSpace(novelId))
        {
            return null;
        }

        return new Uri(pageUri, $"/chapter/{novelId.Trim('/')}/{nextChapterId.Trim('/')}").ToString();
    }

    private static string? GetMetaContent(HtmlAgilityPack.HtmlDocument document, string name)
    {
        var node = document.DocumentNode.SelectSingleNode($"//meta[@name='{name}' or @property='{name}']");
        var content = node?.GetAttributeValue("content", string.Empty);
        return string.IsNullOrWhiteSpace(content)
            ? null
            : WebUtility.HtmlDecode(content.Trim());
    }

    private static bool LooksLikeTranslatorNote(string text)
    {
        var lowered = text.Trim().ToLowerInvariant();
        return lowered.StartsWith("translator:")
            || lowered.StartsWith("translator note")
            || lowered.StartsWith("tl note")
            || lowered.StartsWith("silavin:")
            || lowered.Contains("patreon");
    }

    private async Task<string> UpdateNovelCharacterDirectoryAsync(
        NovelCharacterDirectory? characterDirectory,
        ChapterJob job,
        string originalContent,
        bool includeEditorContext,
        CancellationToken token)
    {
        if (characterDirectory is null)
        {
            return string.Empty;
        }

        var detectedNames = NovelTextEditor.DetectCharacterNames(originalContent);
        try
        {
            var directoryUpdate = await characterDirectory.UpdateChapterAsync(
                job.ChapterIndex,
                job.ChapterTitle,
                originalContent,
                detectedNames,
                token);
            if (directoryUpdate.Changed)
            {
                Log(
                    $"Chapter {job.ChapterIndex} character directory updated: " +
                    $"{directoryUpdate.TotalCharacters:N0} total, {directoryUpdate.NewCharacters:N0} new; " +
                    $"chapter names {FormatNameList(directoryUpdate.ChapterCharacters)}.");
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log(
                $"Chapter {job.ChapterIndex} character directory update was skipped; audio generation will continue: {ex.GetBaseException().Message}");
        }

        if (!includeEditorContext)
        {
            return string.Empty;
        }

        try
        {
            return await characterDirectory.BuildContextAsync(
                originalContent,
                detectedNames,
                token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log(
                $"Chapter {job.ChapterIndex} character context could not be prepared for the AI editor: {ex.GetBaseException().Message}");
            return string.Empty;
        }
    }

    private async Task<WavConversionJob> WriteSpeechWavJobAsync(
        string content,
        string outputPath,
        bool makeMp3,
        RunConfig config,
        ISpeechSynthesisSession speechSession,
        LocalAiEditorSession? aiEditorSession,
        NovelCharacterDirectory? characterDirectory,
        ChapterJob job,
        Stopwatch chapterTimer,
        CancellationToken token)
    {
        var originalCharacterCount = content.Length;
        var originalContent = content;
        var characterContext = await UpdateNovelCharacterDirectoryAsync(
            characterDirectory,
            job,
            originalContent,
            includeEditorContext: config.LocalAiEditor && aiEditorSession is not null,
            token);

        var cleanTimer = Stopwatch.StartNew();
        if (config.EditorCleanup)
        {
            var editorResult = NovelTextEditor.Clean(content);
            content = editorResult.Text;
            await SaveEditorNameGlossaryAsync(config, editorResult.CharacterNames, token);
            Log(
                $"Chapter {job.ChapterIndex} editor cleanup: {originalCharacterCount:N0} raw chars, {content.Length:N0} edited chars, likely names {FormatNameList(editorResult.CharacterNames)}.");
        }

        if (config.LocalAiEditor && aiEditorSession is not null)
        {
            var aiTimer = Stopwatch.StartNew();
            var aiResult = await aiEditorSession.EditAsync(
                content,
                job.ChapterTitle,
                job.ChapterIndex,
                characterContext,
                token);
            aiTimer.Stop();
            if (aiResult.Accepted)
            {
                content = aiResult.Text;
                Log(
                    $"Chapter {job.ChapterIndex} local AI editor accepted in {FormatDuration(aiTimer.Elapsed)}: {aiResult.InputLength:N0} input chars, {content.Length:N0} edited chars.");
            }
            else
            {
                Log($"Chapter {job.ChapterIndex} local AI editor skipped: {aiResult.Reason}");
            }
        }

        content = CleanForTts(content);
        cleanTimer.Stop();

        var estimatedSpeechBytes = ProgramStorageBudget.EstimateSpeechOutputBytes(content, makeMp3);
        ReserveSpeechBudget(config.OutputBaseFolder, estimatedSpeechBytes, job.ChapterIndex);

        var conversionFolder = Path.Combine(Path.GetTempPath(), AppName, "conversion", Guid.NewGuid().ToString("N"));
        var tempFolderTimer = Stopwatch.StartNew();
        await RunFileActionWithRetryAsync(() => Directory.CreateDirectory(conversionFolder), token);
        tempFolderTimer.Stop();

        var outputName = Path.GetFileNameWithoutExtension(outputPath);
        var tempWavPath = Path.Combine(conversionFolder, $"{outputName}.wav");
        var tempAudioPath = makeMp3
            ? Path.Combine(conversionFolder, $"{outputName}.mp3")
            : tempWavPath;
        var speechElapsed = TimeSpan.Zero;
        var activeSpeechJobs = 0;

        try
        {
            activeSpeechJobs = BeginSpeechJob();
            Log(
                $"Chapter {job.ChapterIndex} TTS timing start: {originalCharacterCount:N0} raw chars, {content.Length:N0} TTS chars, output {Path.GetExtension(outputPath).TrimStart('.').ToUpperInvariant()}, estimated {ProgramStorageBudget.FormatBytes(estimatedSpeechBytes)}, active speech jobs {activeSpeechJobs}.");

            SetStatus($"Generating speech for chapter {job.ChapterIndex}");
            Log($"Chapter {job.ChapterIndex} {speechSession.EngineDisplayName} job starting.");
            var speechTimer = Stopwatch.StartNew();
            await speechSession.WriteWavAsync(content, tempWavPath, job.ChapterIndex, token);
            await WaitForStableFileAsync(tempWavPath, token);
            if (!IsValidWavFile(tempWavPath))
            {
                throw new InvalidOperationException(
                    $"{speechSession.EngineDisplayName} did not produce a valid WAV file for chapter {job.ChapterIndex}.");
            }

            speechTimer.Stop();
            speechElapsed = speechTimer.Elapsed;
            Log($"Chapter {job.ChapterIndex} {speechSession.EngineDisplayName} finished in {FormatDuration(speechElapsed)}; temp WAV {ProgramStorageBudget.FormatBytes(GetFileLengthSafe(tempWavPath))}.");

            return new WavConversionJob(
                job,
                outputPath,
                conversionFolder,
                tempWavPath,
                tempAudioPath,
                config.Volume,
                estimatedSpeechBytes,
                cleanTimer.Elapsed,
                tempFolderTimer.Elapsed,
                speechElapsed,
                chapterTimer);
        }
        catch
        {
            chapterTimer.Stop();
            ReleaseSpeechBudget(estimatedSpeechBytes);
            TryDelete(tempWavPath);
            TryDelete(tempAudioPath);
            TryDeleteDirectory(conversionFolder);
            throw;
        }
        finally
        {
            var remainingSpeechJobs = EndSpeechJob();
            Log($"Chapter {job.ChapterIndex} speech stage cleanup: active speech jobs now {remainingSpeechJobs}, elapsed {FormatDuration(chapterTimer.Elapsed)}.");
        }
    }

    private void ResetSpeechTracking()
    {
        Interlocked.Exchange(ref _activeSpeechJobs, 0);
        lock (_speechBudgetGate)
        {
            _reservedSpeechBytes = 0;
        }
    }

    private int BeginSpeechJob()
    {
        var activeJobs = Interlocked.Increment(ref _activeSpeechJobs);
        if (activeJobs == 1)
        {
            SetProgress(true);
        }

        return activeJobs;
    }

    private int EndSpeechJob()
    {
        var activeJobs = Interlocked.Decrement(ref _activeSpeechJobs);
        if (activeJobs <= 0)
        {
            Interlocked.Exchange(ref _activeSpeechJobs, 0);
            SetProgress(false);
            return 0;
        }

        return activeJobs;
    }

    private void ReserveSpeechBudget(string outputBaseFolder, long estimatedSpeechBytes, int chapterIndex)
    {
        var additionalBytes = Math.Max(0, estimatedSpeechBytes);
        lock (_speechBudgetGate)
        {
            ProgramStorageBudget.EnsureWithinBudget(
                outputBaseFolder,
                _reservedSpeechBytes + additionalBytes,
                $"generate chapter {chapterIndex} audio");
            _reservedSpeechBytes += additionalBytes;
        }
    }

    private void ReleaseSpeechBudget(long estimatedSpeechBytes)
    {
        var releasedBytes = Math.Max(0, estimatedSpeechBytes);
        lock (_speechBudgetGate)
        {
            _reservedSpeechBytes = Math.Max(0, _reservedSpeechBytes - releasedBytes);
        }
    }

    private async Task WriteSpeechFileForRepairAsync(
        string content,
        string outputPath,
        bool makeMp3,
        RunConfig config,
        ISpeechSynthesisSession speechSession,
        LocalAiEditorSession? aiEditorSession,
        NovelCharacterDirectory? characterDirectory,
        string chapterTitle,
        int chapterIndex,
        CancellationToken token)
    {
        var repairJob = new ChapterJob(chapterIndex, string.Empty, chapterTitle, null, string.Empty);
        var wavJob = await WriteSpeechWavJobAsync(
            content,
            outputPath,
            makeMp3,
            config,
            speechSession,
            aiEditorSession,
            characterDirectory,
            repairJob,
            Stopwatch.StartNew(),
            token);
        var completed = false;

        try
        {
            var outputLock = GetOutputFileLock(outputPath);
            await outputLock.WaitAsync(token);
            try
            {
                if (!IsValidAudioFile(outputPath))
                {
                    if (makeMp3)
                    {
                        Log($"Chapter {chapterIndex} ffmpeg MP3 encoding starting for repair.");
                        var ffmpegTimer = Stopwatch.StartNew();
                        await ConvertWavToMp3Async(wavJob.TempWavPath, wavJob.TempAudioPath, wavJob.Volume, token);
                        ffmpegTimer.Stop();
                        wavJob.FfmpegElapsed = ffmpegTimer.Elapsed;
                        Log($"Chapter {chapterIndex} ffmpeg finished in {FormatDuration(wavJob.FfmpegElapsed)}; temp MP3 {ProgramStorageBudget.FormatBytes(GetFileLengthSafe(wavJob.TempAudioPath))}.");
                    }

                    Log($"Chapter {chapterIndex} publishing repaired audio to output folder.");
                    var publishTimer = Stopwatch.StartNew();
                    await PublishCompletedAudioAsync(wavJob.TempAudioPath, outputPath, token);
                    publishTimer.Stop();
                    wavJob.PublishElapsed = publishTimer.Elapsed;
                }

                if (!IsValidAudioFile(outputPath))
                {
                    throw new InvalidOperationException($"The repaired audio file is missing or too small: {outputPath}");
                }
            }
            finally
            {
                outputLock.Release();
            }

            wavJob.ChapterTimer.Stop();
            Log(
                $"Chapter {chapterIndex} repair timings: clean {FormatDuration(wavJob.CleanElapsed)}, temp folder {FormatDuration(wavJob.TempFolderElapsed)}, speech {FormatDuration(wavJob.SpeechElapsed)}, ffmpeg {FormatDuration(wavJob.FfmpegElapsed)}, publish {FormatDuration(wavJob.PublishElapsed)}, total {FormatDuration(wavJob.ChapterTimer.Elapsed)}, final {ProgramStorageBudget.FormatBytes(GetFileLengthSafe(outputPath))}.");
            completed = true;
        }
        finally
        {
            if (!completed && wavJob.ChapterTimer.IsRunning)
            {
                wavJob.ChapterTimer.Stop();
            }

            ReleaseSpeechBudget(wavJob.EstimatedSpeechBytes);
            CleanupWavConversionJob(wavJob);
        }
    }

    private static async Task PublishCompletedAudioAsync(string sourcePath, string outputPath, CancellationToken token)
    {
        var outputDirectory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(outputDirectory))
        {
            await RunFileActionWithRetryAsync(() => Directory.CreateDirectory(outputDirectory), token);
        }

        var tempOutputPath = $"{outputPath}.{Guid.NewGuid():N}.tmp";
        var movedToOutputTemp = false;

        try
        {
            await MoveFileWithRetryAsync(sourcePath, tempOutputPath, token);
            movedToOutputTemp = true;
            token.ThrowIfCancellationRequested();
            await MoveFileWithRetryAsync(tempOutputPath, outputPath, token);
        }
        catch
        {
            if (!movedToOutputTemp)
            {
                TryDelete(tempOutputPath);
            }

            throw;
        }
    }

    private static async Task RunFileActionWithRetryAsync(Action action, CancellationToken token)
    {
        for (var attempt = 1; ; attempt++)
        {
            token.ThrowIfCancellationRequested();

            try
            {
                action();
                return;
            }
            catch (Exception ex) when (attempt < FileAccessRetryAttempts && IsTransientFileAccessException(ex))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), token);
            }
        }
    }

    private static void RunFileActionWithRetry(Action action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (attempt < FileAccessRetryAttempts && IsTransientFileAccessException(ex))
            {
                Thread.Sleep(TimeSpan.FromMilliseconds(200 * attempt));
            }
        }
    }

    private static async Task<string> ReadAllTextWithRetryAsync(string path, CancellationToken token)
    {
        string? content = null;
        await RunFileActionWithRetryAsync(() => content = File.ReadAllText(path, Encoding.UTF8), token);
        return content ?? string.Empty;
    }

    private static Task WriteAllTextWithRetryAsync(string path, string content, CancellationToken token)
    {
        return RunFileActionWithRetryAsync(() => File.WriteAllText(path, content, Encoding.UTF8), token);
    }

    private static Task AppendAllTextWithRetryAsync(string path, string content, CancellationToken token)
    {
        return RunFileActionWithRetryAsync(() => File.AppendAllText(path, content, Encoding.UTF8), token);
    }

    private static Task MoveFileWithRetryAsync(string sourcePath, string destinationPath, CancellationToken token)
    {
        return RunFileActionWithRetryAsync(() => File.Move(sourcePath, destinationPath, true), token);
    }

    private static bool IsTransientFileAccessException(Exception exception)
    {
        return exception is IOException or UnauthorizedAccessException;
    }

    private SemaphoreSlim GetOutputFileLock(string outputPath)
    {
        return _outputFileLocks.GetOrAdd(Path.GetFullPath(outputPath), _ => new SemaphoreSlim(1, 1));
    }

    private static async Task ConvertWavToMp3Async(string wavPath, string mp3Path, int volume, CancellationToken token)
    {
        var ffmpegPath = ResolveFfmpegPath();
        var volumeScale = Math.Clamp(volume, 1, 100) / 100.0;
        var startInfo = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            Arguments = $"-y -hide_banner -loglevel error -i {Quote(wavPath)} -filter:a volume={volumeScale.ToString(CultureInfo.InvariantCulture)} -codec:a libmp3lame -q:a 2 {Quote(mp3Path)}",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start ffmpeg.");
        try
        {
            var errorTask = process.StandardError.ReadToEndAsync(token);
            await WaitForProcessExitOrKillAsync(process, token);
            var error = await errorTask;
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"ffmpeg failed: {error}");
            }
        }
        catch (OperationCanceledException)
        {
            await KillProcessTreeAsync(process);
            throw;
        }
    }

    private static async Task WaitForProcessExitOrKillAsync(Process process, CancellationToken token)
    {
        try
        {
            await process.WaitForExitAsync(token);
        }
        catch (OperationCanceledException)
        {
            await KillProcessTreeAsync(process);
            throw;
        }
    }

    private static async Task KillProcessTreeAsync(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            return;
        }

        try
        {
            await process.WaitForExitAsync(CancellationToken.None);
        }
        catch
        {
        }
    }

    private static async Task<bool> IsFfmpegAvailableAsync(CancellationToken token)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = ResolveFfmpegPath(),
                Arguments = "-version",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (process is null)
            {
                return false;
            }

            await process.WaitForExitAsync(token);
            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static string ResolveFfmpegPath()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe"),
            @"C:\ffmpeg\bin\ffmpeg.exe",
            "ffmpeg"
        };

        return candidates.First(candidate => candidate == "ffmpeg" || File.Exists(candidate));
    }

    private static string ResolvePiperPath()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "piper", "piper.exe"),
            Path.Combine(AppContext.BaseDirectory, "tools", "piper", "piper", "piper.exe"),
            FindAncestorFile("tools", "piper", "piper", "piper.exe")
        };

        return candidates.FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path))
            ?? throw new InvalidOperationException("Piper was not found. Expected tools\\piper\\piper\\piper.exe.");
    }

    private static IEnumerable<string> ResolvePiperVoicePaths()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "voices"),
            Path.Combine(AppContext.BaseDirectory, "tools", "piper", "voices"),
            FindAncestorFile("tools", "piper", "voices")
        };

        return candidates
            .OfType<string>()
            .Where(path => Directory.Exists(path))
            .SelectMany(path => Directory.EnumerateFiles(path, "*.onnx"))
            .Where(path => Path.GetFileNameWithoutExtension(path).EndsWith("-high", StringComparison.OrdinalIgnoreCase))
            .Where(path => File.Exists($"{path}.json"))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => Path.GetFileNameWithoutExtension(path));
    }

    private static string? FindAncestorFile(params string[] relativeParts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(new[] { directory.FullName }.Concat(relativeParts).ToArray());
            if (File.Exists(candidate) || Directory.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        return null;
    }

    private async Task DelayWithPauseAsync(TimeSpan delay, CancellationToken token)
    {
        var end = DateTimeOffset.Now + delay;
        while (DateTimeOffset.Now < end)
        {
            token.ThrowIfCancellationRequested();
            await WaitIfPausedAsync(token);
            var remaining = end - DateTimeOffset.Now;
            await Task.Delay(remaining > TimeSpan.FromMilliseconds(500) ? TimeSpan.FromMilliseconds(500) : remaining, token);
        }
    }

    private async Task WaitIfPausedAsync(CancellationToken token)
    {
        while (_paused)
        {
            token.ThrowIfCancellationRequested();
            SetStatus("Paused");
            await Task.Delay(250, token);
        }
    }

    private void TogglePause()
    {
        _paused = !_paused;
        _pauseButton.Text = _paused ? "Resume" : "Pause";
        SetStatus(_paused ? "Paused" : "Running");
        Log(_paused ? "Paused." : "Resumed.");
    }

    private void StopRun()
    {
        AnimateActivityLogPosition(atTop: false);
        _runCts?.Cancel();
        _stopButton.Enabled = false;
        SetStatus("Stopping...");
    }

    private void SetRunningUi(bool running)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => SetRunningUi(running));
            return;
        }

        _startButton.Enabled = !running;
        _pauseButton.Enabled = running;
        _pauseButton.Text = "Pause";
        _stopButton.Enabled = running;
        _urlBox.Enabled = !running;
        _outputBox.Enabled = !running;
        _speechEngineBox.Enabled = !running;
        _voiceBox.Enabled = !running;
        _rateBox.Enabled = !running;
        _volumeBox.Enabled = !running;
        _startIndexBox.Enabled = !running;
        _maxChaptersBox.Enabled = !running;
        _minDelayBox.Enabled = !running;
        _maxDelayBox.Enabled = !running;
        _resumeBox.Enabled = !running;
        _skipNotesBox.Enabled = !running;
        _autoAudioWorkersBox.Enabled = !running;
        _audioWorkersBox.Enabled = !running && !_autoAudioWorkersBox.Checked;
        _editorCleanupBox.Enabled = !running;
        _localAiEditorBox.Enabled = !running;
        _phoneTransferButton.Enabled = true;
        _manageNovelsButton.Enabled = !running;
        _missingChaptersButton.Enabled = !running;
        if (_phoneTransferForm is { IsDisposed: false } transferForm)
        {
            transferForm.HostProcessingActive = running;
        }

        SetProgress(false);
        SetStatus(running ? "Running" : "Idle");
        UpdateStorageLabel();
        AnimateActivityLogPosition(atTop: running);
    }

    private void AnimateActivityLogPosition(bool atTop)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => AnimateActivityLogPosition(atTop));
            return;
        }

        if (_contentScrollHost is null
            || _contentBody is null
            || _activityLogCard is null
            || IsDisposed
            || Disposing)
        {
            return;
        }

        if (_activityLogAnimationTimer is { Enabled: true }
            && _activityLogAnimationTargetAtTop == atTop)
        {
            return;
        }

        if (_activityLogAnimationTimer is null && _activityLogAtTop == atTop)
        {
            return;
        }

        CancelActivityLogAnimation(resetScrollSpace: false);
        _activityLogAnimationTargetAtTop = atTop;
        var generation = _activityLogAnimationGeneration;

        if (!Visible || !IsHandleCreated || _contentScrollHost.ClientSize.Height <= 0)
        {
            ApplyActivityLogPosition(atTop);
            return;
        }

        if (atTop)
        {
            AnimateActivityLogToTop(generation);
        }
        else
        {
            AnimateActivityLogToBottom(generation);
        }
    }

    private void AnimateActivityLogToTop(int generation)
    {
        PrepareActivityLogScrollSpace();
        var startScroll = GetContentScrollY();

        if (_activityLogAtTop)
        {
            StartActivityLogScrollAnimation(startScroll, 0, generation, FinishActivityLogAnimation);
            return;
        }

        var activityVirtualTop = GetActivityLogVirtualTop();
        StartActivityLogScrollAnimation(startScroll, activityVirtualTop, generation, () =>
        {
            if (generation != _activityLogAnimationGeneration)
            {
                return;
            }

            SetActivityLogLayout(atTop: true);
            FinishActivityLogAnimation();
        });
    }

    private void AnimateActivityLogToBottom(int generation)
    {
        PrepareActivityLogScrollSpace();

        if (_activityLogAtTop)
        {
            var oldViewportTop = _contentScrollHost
                .PointToClient(_activityLogCard.PointToScreen(Point.Empty))
                .Y;

            SetActivityLogLayout(atTop: false);
            PrepareActivityLogScrollSpace();

            var newVirtualTop = GetActivityLogVirtualTop();
            SetContentScrollY(Math.Max(0, newVirtualTop - oldViewportTop));
        }

        var startScroll = GetContentScrollY();
        StartActivityLogScrollAnimation(startScroll, 0, generation, FinishActivityLogAnimation);
    }

    private void StartActivityLogScrollAnimation(
        int startScroll,
        int targetScroll,
        int generation,
        Action completed)
    {
        const double durationMilliseconds = 440;
        var stopwatch = Stopwatch.StartNew();
        var timer = new System.Windows.Forms.Timer(components)
        {
            Interval = 15
        };

        _activityLogAnimationTimer = timer;
        timer.Tick += (_, _) =>
        {
            if (generation != _activityLogAnimationGeneration
                || IsDisposed
                || Disposing)
            {
                timer.Stop();
                timer.Dispose();
                if (ReferenceEquals(_activityLogAnimationTimer, timer))
                {
                    _activityLogAnimationTimer = null;
                }

                return;
            }

            var progress = Math.Clamp(stopwatch.Elapsed.TotalMilliseconds / durationMilliseconds, 0, 1);
            var easedProgress = 1 - Math.Pow(1 - progress, 3);
            var currentScroll = (int)Math.Round(startScroll + ((targetScroll - startScroll) * easedProgress));
            SetContentScrollY(currentScroll);

            if (progress < 1)
            {
                return;
            }

            timer.Stop();
            timer.Dispose();
            if (ReferenceEquals(_activityLogAnimationTimer, timer))
            {
                _activityLogAnimationTimer = null;
            }

            completed();
        };
        timer.Start();
    }

    private void PrepareActivityLogScrollSpace()
    {
        var extraBottomSpace = Math.Max(
            0,
            _contentScrollHost.ClientSize.Height - _activityLogCard.Height + ScaleUi(16));
        _contentBody.Padding = new Padding(0, 0, 0, extraBottomSpace);
        _contentBody.PerformLayout();
        _contentScrollHost.PerformLayout();
    }

    private void FinishActivityLogAnimation()
    {
        _contentBody.Padding = Padding.Empty;
        _contentBody.PerformLayout();
        _contentScrollHost.PerformLayout();
        SetContentScrollY(0);
    }

    private void ApplyActivityLogPosition(bool atTop)
    {
        CancelActivityLogAnimation(resetScrollSpace: true);
        _activityLogAnimationTargetAtTop = atTop;
        SetActivityLogLayout(atTop);
        SetContentScrollY(0);
    }

    private void SetActivityLogLayout(bool atTop)
    {
        _contentBody.SuspendLayout();
        try
        {
            _contentBody.RowCount = 3;
            _contentBody.RowStyles.Clear();
            if (atTop)
            {
                _contentBody.SetCellPosition(_activityLogCard, new TableLayoutPanelCellPosition(0, 0));
                _contentBody.SetCellPosition(_sourceCard, new TableLayoutPanelCellPosition(0, 1));
                _contentBody.SetCellPosition(_settingsArea, new TableLayoutPanelCellPosition(0, 2));
                _contentBody.RowStyles.Add(new RowStyle(SizeType.Absolute, ScaleUi(230)));
                _contentBody.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                _contentBody.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            }
            else
            {
                _contentBody.SetCellPosition(_sourceCard, new TableLayoutPanelCellPosition(0, 0));
                _contentBody.SetCellPosition(_settingsArea, new TableLayoutPanelCellPosition(0, 1));
                _contentBody.SetCellPosition(_activityLogCard, new TableLayoutPanelCellPosition(0, 2));
                _contentBody.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                _contentBody.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                _contentBody.RowStyles.Add(new RowStyle(SizeType.Absolute, ScaleUi(230)));
            }

            _activityLogAtTop = atTop;
        }
        finally
        {
            _contentBody.ResumeLayout(performLayout: true);
        }
    }

    private int GetActivityLogVirtualTop()
    {
        var viewportTop = _contentScrollHost
            .PointToClient(_activityLogCard.PointToScreen(Point.Empty))
            .Y;
        return Math.Max(0, GetContentScrollY() + viewportTop);
    }

    private int GetContentScrollY()
    {
        return Math.Max(0, -_contentScrollHost.AutoScrollPosition.Y);
    }

    private void SetContentScrollY(int value)
    {
        var maximum = Math.Max(
            0,
            _contentScrollHost.VerticalScroll.Maximum
            - _contentScrollHost.VerticalScroll.LargeChange
            + 1);
        _contentScrollHost.AutoScrollPosition = new Point(0, Math.Clamp(value, 0, maximum));
    }

    private int ScaleUi(int logicalPixels)
    {
        return (int)Math.Round(logicalPixels * DeviceDpi / 96.0);
    }

    private void CancelActivityLogAnimation(bool resetScrollSpace)
    {
        _activityLogAnimationGeneration++;
        if (_activityLogAnimationTimer is not null)
        {
            _activityLogAnimationTimer.Stop();
            _activityLogAnimationTimer.Dispose();
            _activityLogAnimationTimer = null;
        }

        if (resetScrollSpace && _contentBody is not null)
        {
            _contentBody.Padding = Padding.Empty;
        }
    }

    private void SetProgress(bool active)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => SetProgress(active));
            return;
        }

        _progressBar.Visible = active;
        _progressBar.Style = active ? ProgressBarStyle.Marquee : ProgressBarStyle.Blocks;
        _progressBar.MarqueeAnimationSpeed = active ? 30 : 0;
        if (!active)
        {
            _progressBar.Value = 0;
        }
    }

    private void SetStatus(string text)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => SetStatus(text));
            return;
        }

        _statusLabel.Text = text;
    }

    private void UpdateStorageLabel()
    {
        if (_storageLabel is null)
        {
            return;
        }

        var usage = ProgramStorageBudget.GetUsage(_outputBox?.Text.Trim() ?? string.Empty);
        _storageLabel.Text = $"Storage: {ProgramStorageBudget.FormatBytes(usage.TotalBytes)} / {ProgramStorageBudget.FormatBytes(ProgramStorageBudget.MaxBytes)}";
    }

    private void BeginRootLogSession(RunConfig config)
    {
        var now = DateTimeOffset.Now;
        AppendRootLogLine(string.Empty);
        AppendRootLogLine($"===== Kiskadee v{AppVersion} run started {now:yyyy-MM-dd HH:mm:ss zzz} =====");
        AppendRootLogLine($"StartUrl: {config.StartUrl}");
        AppendRootLogLine($"OutputFolder: {config.OutputFolder}");
        AppendRootLogLine($"AudioWorkers: {config.AudioWorkerCount} ({(config.AutoAudioWorkers ? "auto" : "manual")})");
        AppendRootLogLine($"EditorCleanup: {config.EditorCleanup}");
        AppendRootLogLine($"LocalAiEditor: {config.LocalAiEditor}");
    }

    private void Log(string message)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => Log(message));
            return;
        }

        var now = DateTime.Now;
        _logBox.AppendText($"[{now:HH:mm:ss}] {message}{Environment.NewLine}");
        AppendRootLogLine($"[{now:yyyy-MM-dd HH:mm:ss.fff}] {message}");
    }

    private void AppendRootLogLine(string line)
    {
        try
        {
            lock (_rootLogGate)
            {
                var logPath = ResolveRootLogPath();
                Directory.CreateDirectory(Path.GetDirectoryName(logPath) ?? AppContext.BaseDirectory);

                using var stream = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                using var writer = new StreamWriter(stream, Encoding.UTF8);
                writer.WriteLine(line);
            }
        }
        catch
        {
            // Root logging is diagnostic only; never let it interrupt scraping or conversion.
        }
    }

    private static string ResolveRootLogPath()
    {
        var toolsPath = FindAncestorFile("tools");
        if (!string.IsNullOrWhiteSpace(toolsPath) && Directory.Exists(toolsPath))
        {
            var root = Directory.GetParent(toolsPath)?.FullName;
            if (!string.IsNullOrWhiteSpace(root))
            {
                return Path.Combine(root, RootLogFileName);
            }
        }

        return Path.Combine(AppContext.BaseDirectory, RootLogFileName);
    }

    private void PromptForDefaultOutputFolderIfMissing()
    {
        if (_promptedForOutputFolder || !string.IsNullOrWhiteSpace(_outputBox.Text))
        {
            return;
        }

        _promptedForOutputFolder = true;
        var result = MessageBox.Show(
            "Choose a default output folder for generated audio. You can change it later in Source & destination.",
            "Default Output Folder",
            MessageBoxButtons.OKCancel,
            MessageBoxIcon.Information);

        if (result == DialogResult.OK && TryChooseOutputFolder("Choose the default base folder for generated audio", out var selectedPath))
        {
            _outputBox.Text = selectedPath;
            SaveCurrentAppSettings();
            UpdateStorageLabel();
        }
    }

    private void ChooseDefaultOutputFolderFromSettings()
    {
        if (!TryEnsureSettingsEditable())
        {
            return;
        }

        if (TryChooseOutputFolder("Choose the default base folder for generated audio", out var selectedPath))
        {
            _outputBox.Text = selectedPath;
            SaveCurrentAppSettings();
            UpdateStorageLabel();
            SetStatus("Default output folder saved");
        }
    }

    private void SaveCurrentOutputFolderAsDefault()
    {
        if (!TryEnsureSettingsEditable())
        {
            return;
        }

        var path = _outputBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(path))
        {
            MessageBox.Show("Choose an output folder first.", "Missing Output Folder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        SaveCurrentAppSettings();
        UpdateStorageLabel();
        SetStatus("Default output folder saved");
    }

    private void ClearDefaultOutputFolder()
    {
        if (!TryEnsureSettingsEditable())
        {
            return;
        }

        var result = MessageBox.Show(
            "Clear the saved default output folder? Kiskadee will ask for one again next time it starts.",
            "Clear Default Output Folder",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);
        if (result != DialogResult.Yes)
        {
            return;
        }

        _outputBox.Clear();
        SaveCurrentAppSettings();
        UpdateStorageLabel();
        SetStatus("Default output folder cleared");
    }

    private bool TryEnsureSettingsEditable()
    {
        if (!IsRunInProgress())
        {
            return true;
        }

        MessageBox.Show("Stop the active run before changing settings.", "Run Active", MessageBoxButtons.OK, MessageBoxIcon.Information);
        return false;
    }

    private void ShowAiEditorBundleStatus()
    {
        MessageBox.Show(
            LocalAiEditorSession.DescribeBundleStatus(),
            "AI Editor Bundle",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
    }

    private bool TryChooseOutputFolder(string description, out string selectedPath)
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = description,
            SelectedPath = ResolveFolderDialogStartPath()
        };

        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            selectedPath = dialog.SelectedPath;
            return true;
        }

        selectedPath = string.Empty;
        return false;
    }

    private string ResolveFolderDialogStartPath()
    {
        var current = _outputBox.Text.Trim();
        if (Directory.Exists(current))
        {
            return current;
        }

        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return Directory.Exists(documents)
            ? documents
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    private bool IsRunInProgress()
    {
        return _runTask is { IsCompleted: false };
    }

    private string? GetActiveNovelOutputPath()
    {
        return Volatile.Read(ref _activeNovelOutputPath);
    }

    private void SetActiveNovelOutputPath(string? path)
    {
        var normalizedPath = string.IsNullOrWhiteSpace(path)
            ? null
            : Path.TrimEndingDirectorySeparator(NormalizePathForComparison(path));
        Volatile.Write(ref _activeNovelOutputPath, normalizedPath);
    }

    private void OpenOutputFolder()
    {
        var path = _outputBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(path))
        {
            MessageBox.Show("Choose the output folder first.", "Missing Output Folder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (!TryPrepareWritableFolder(
            path,
            "Output Folder Not Accessible",
            "Kiskadee cannot open or create the selected output folder."))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch (Exception ex) when (IsPathAccessException(ex))
        {
            ShowPathAccessError(
                "Output Folder Not Accessible",
                "Kiskadee cannot open the selected output folder.",
                path,
                ex);
        }
    }

    private void OpenCharacterDirectory()
    {
        if (!TryResolveConfiguredNovelFolder(out var novelOutput, out var novelSlug))
        {
            return;
        }

        var markdownPath = NovelCharacterDirectory.GetMarkdownPath(novelOutput, novelSlug);
        var jsonPath = NovelCharacterDirectory.GetJsonPath(novelOutput, novelSlug);
        var path = File.Exists(markdownPath)
            ? markdownPath
            : File.Exists(jsonPath)
                ? jsonPath
                : string.Empty;
        if (path.Length == 0)
        {
            MessageBox.Show(
                this,
                "No character directory exists for this novel yet.\n\nKiskadee creates and updates it automatically as chapters are processed. The readable list is ordered by occurrence count, with recurring characters at the top.",
                "No Character Directory Yet",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch (Exception ex) when (IsPathAccessException(ex))
        {
            ShowPathAccessError(
                "Character Directory Not Accessible",
                "Kiskadee could not open this novel's character directory.",
                path,
                ex);
        }
    }

    private bool TryResolveConfiguredNovelFolder(out string novelOutput, out string novelSlug)
    {
        novelOutput = string.Empty;
        novelSlug = string.Empty;

        if (!Uri.TryCreate(_urlBox.Text.Trim(), UriKind.Absolute, out var startUri))
        {
            MessageBox.Show(
                this,
                "Enter a valid chapter URL first so Kiskadee can identify the novel.",
                "Invalid URL",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return false;
        }

        var outputRoot = _outputBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(outputRoot))
        {
            MessageBox.Show(
                this,
                "Choose the audio output folder first.",
                "Missing Output Folder",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return false;
        }

        novelSlug = ExtractNovelSlug(startUri);
        novelOutput = Path.Combine(outputRoot, novelSlug);
        return true;
    }

    private void OpenNovelLibrary(
        string? requestedOutputRoot = null,
        string? requestedNovelPath = null,
        PhoneTransferForm? requestSource = null)
    {
        IWin32Window dialogOwner = requestSource is { IsDisposed: false }
            ? requestSource
            : this;

        if (IsRunInProgress() && requestSource is null)
        {
            MessageBox.Show(
                dialogOwner,
                "Wait for the current scraping or repair job to finish before managing novels.",
                "Job Running",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        if (requestSource is not null
            && (requestSource.IsDisposed
                || !ReferenceEquals(_phoneTransferForm, requestSource)))
        {
            MessageBox.Show(
                dialogOwner,
                "That Phone Transfer selection is no longer current. Reopen Phone Transfer and select the novel again.",
                "Selection Expired",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        PhoneTransferForm? transferFormToClose = null;
        if (_phoneTransferForm is { IsDisposed: false } transferForm)
        {
            if (transferForm.HasActiveTransfer || transferForm.HasActiveBackupAction)
            {
                MessageBox.Show(
                    dialogOwner,
                    "Wait for the current phone transfer, backup restore, or backup deletion to finish before managing novels.",
                    "Phone Transfer Busy",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                transferForm.Activate();
                transferForm.BringToFront();
                return;
            }

            transferFormToClose = transferForm;
        }

        var outputRoot = string.IsNullOrWhiteSpace(requestedOutputRoot)
            ? _outputBox.Text.Trim()
            : requestedOutputRoot;
        if (string.IsNullOrWhiteSpace(outputRoot))
        {
            MessageBox.Show(
                dialogOwner,
                "Choose the audio output folder first.",
                "Missing Output Folder",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        if (requestSource is not null
            && !string.Equals(
                Path.TrimEndingDirectorySeparator(NormalizePathForComparison(outputRoot)),
                Path.TrimEndingDirectorySeparator(NormalizePathForComparison(requestSource.OutputRoot)),
                StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(
                dialogOwner,
                "The requested novel does not belong to the current Phone Transfer output folder.",
                "Novel Selection Mismatch",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        if (!TryPrepareWritableFolder(
                outputRoot,
                "Output Folder Not Accessible",
                "Kiskadee cannot open the novel library in the selected output folder.",
                dialogOwner))
        {
            return;
        }

        string? initialCheckedNovelPath = null;
        if (!string.IsNullOrWhiteSpace(requestedNovelPath)
            && !TryValidateDirectNovelFolder(outputRoot, requestedNovelPath, out initialCheckedNovelPath))
        {
            MessageBox.Show(
                dialogOwner,
                "The selected novel folder is no longer available beneath the configured output folder. Refresh Phone Transfer and try again.",
                "Novel No Longer Available",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        if (initialCheckedNovelPath is not null
            && !NovelLibraryForm.IsRecognizedNovelDirectory(initialCheckedNovelPath))
        {
            MessageBox.Show(
                dialogOwner,
                "The selected folder is not a recognized Kiskadee novel. Existing novels are supported when they contain a Kiskadee progress, audio-manifest, scrape-state, or ownership file.",
                "Novel State Not Found",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            requestSource?.Activate();
            requestSource?.BringToFront();
            return;
        }

        var activeNovelPath = GetActiveNovelOutputPath();
        if (initialCheckedNovelPath is not null
            && activeNovelPath is not null
            && string.Equals(
                Path.TrimEndingDirectorySeparator(NormalizePathForComparison(initialCheckedNovelPath)),
                activeNovelPath,
                StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(
                dialogOwner,
                "This novel is currently being generated or repaired and cannot be deleted. Stop that job first, or select a different novel.",
                "Novel Is In Use",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            requestSource?.Activate();
            requestSource?.BringToFront();
            return;
        }

        if (transferFormToClose is not null)
        {
            transferFormToClose.Close();
            if (!transferFormToClose.IsDisposed)
            {
                transferFormToClose.Activate();
                transferFormToClose.BringToFront();
                return;
            }
        }

        using var libraryForm = new NovelLibraryForm(
            outputRoot,
            Log,
            protectedNovelPathProvider: GetActiveNovelOutputPath,
            initialCheckedNovelPath: initialCheckedNovelPath);
        libraryForm.NovelsDeleted += (_, eventArgs) =>
        {
            Log($"Novel library removed {eventArgs.DeletedPaths.Count:N0} novel folder(s).");
            UpdateStorageLabel();
        };
        libraryForm.ShowDialog(this);
        UpdateStorageLabel();
    }

    private static bool TryValidateDirectNovelFolder(
        string outputRoot,
        string requestedNovelPath,
        out string novelPath)
    {
        novelPath = string.Empty;
        if (string.IsNullOrWhiteSpace(outputRoot)
            || string.IsNullOrWhiteSpace(requestedNovelPath)
            || !Path.IsPathRooted(requestedNovelPath))
        {
            return false;
        }

        try
        {
            var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputRoot));
            var candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(requestedNovelPath));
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

            novelPath = candidate;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void OpenPhoneTransfer()
    {
        var path = _outputBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(path))
        {
            MessageBox.Show("Choose the output folder first.", "Missing Output Folder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (_phoneTransferForm is { IsDisposed: false } existingTransferForm)
        {
            var currentPath = Path.TrimEndingDirectorySeparator(NormalizePathForComparison(path));
            var transferPath = Path.TrimEndingDirectorySeparator(NormalizePathForComparison(existingTransferForm.OutputRoot));
            if (!string.Equals(currentPath, transferPath, StringComparison.OrdinalIgnoreCase))
            {
                existingTransferForm.Close();
                if (!existingTransferForm.IsDisposed)
                {
                    existingTransferForm.Activate();
                    existingTransferForm.BringToFront();
                    return;
                }
            }
        }

        if (_phoneTransferForm is { IsDisposed: false })
        {
            if (_phoneTransferForm.WindowState == FormWindowState.Minimized)
            {
                _phoneTransferForm.WindowState = FormWindowState.Normal;
            }

            _phoneTransferForm.Activate();
            _phoneTransferForm.BringToFront();
            return;
        }

        var transferForm = new PhoneTransferForm(path, Log);
        transferForm.HostProcessingActive = IsRunInProgress();
        _phoneTransferForm = transferForm;
        transferForm.NovelDeletionRequested += (sender, eventArgs) =>
        {
            if (IsDisposed
                || Disposing
                || !ReferenceEquals(sender, transferForm)
                || !ReferenceEquals(_phoneTransferForm, transferForm))
            {
                return;
            }

            var requestedOutputRoot = transferForm.OutputRoot;
            var requestedNovelPath = eventArgs.NovelPath;
            var requestedNovelTitle = eventArgs.NovelTitle;
            Log($"Opening novel deletion review requested by Phone Transfer: {requestedNovelTitle}.");
            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (IsDisposed || Disposing)
                    {
                        return;
                    }

                    try
                    {
                        OpenNovelLibrary(
                            requestedOutputRoot,
                            requestedNovelPath,
                            transferForm);
                    }
                    catch (Exception ex)
                    {
                        Log($"ERROR: Could not open the novel deletion review for {requestedNovelTitle}: {ex.GetBaseException().Message}");
                        IWin32Window errorOwner = transferForm.IsDisposed
                            ? this
                            : transferForm;
                        MessageBox.Show(
                            errorOwner,
                            $"Kiskadee could not open the deletion review for {requestedNovelTitle}.\n\n{ex.GetBaseException().Message}",
                            "Deletion Review Failed",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Error);
                        if (!transferForm.IsDisposed)
                        {
                            transferForm.Activate();
                            transferForm.BringToFront();
                        }
                    }
                }));
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                Log($"ERROR: Could not queue the novel deletion review for {requestedNovelTitle}: {ex.Message}");
                if (!IsDisposed && !Disposing)
                {
                    IWin32Window errorOwner = transferForm.IsDisposed
                        ? this
                        : transferForm;
                    MessageBox.Show(
                        errorOwner,
                        "Kiskadee could not open the novel deletion review. Close and reopen Phone Transfer, then try again.",
                        "Deletion Review Unavailable",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
            }
        };
        transferForm.FormClosed += (_, _) =>
        {
            if (ReferenceEquals(_phoneTransferForm, transferForm))
            {
                _phoneTransferForm = null;
            }
        };
        transferForm.Show(this);
    }

    private async Task ShowMissingAudioAsync()
    {
        if (_runTask is { IsCompleted: false })
        {
            MessageBox.Show("Wait for the current scraping or repair job to finish first.", "Job Running", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (!TryBuildRunConfig(rememberStartUrl: false, out var config) || config is null)
        {
            return;
        }

        var manifestPath = Path.Combine(config.OutputFolder, config.ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            MessageBox.Show(
                "No audio manifest exists for this title yet. The app creates it as chapters are generated.",
                "No Manifest",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        var missingEntries = LoadAudioManifest(manifestPath)
            .OrderBy(entry => entry.ChapterIndex)
            .Where(entry => !ManifestAudioExists(config, entry))
            .ToList();

        if (missingEntries.Count == 0)
        {
            MessageBox.Show("No missing audio was found for this title.", "Missing Audio", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var selectedEntries = PromptForMissingAudioEntries(missingEntries);
        if (selectedEntries.Count == 0)
        {
            return;
        }

        await StartMissingAudioRepairAsync(config, selectedEntries);
    }

    private IReadOnlyList<AudioManifestEntry> PromptForMissingAudioEntries(IReadOnlyList<AudioManifestEntry> missingEntries)
    {
        using var dialog = new Form
        {
            Text = "Missing Audio",
            StartPosition = FormStartPosition.CenterParent,
            MinimumSize = new Size(720, 460),
            Size = new Size(820, 560),
            Font = Font
        };

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(12)
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        dialog.Controls.Add(root);

        var intro = new Label
        {
            AutoSize = true,
            Text = "These manifest entries are missing from both the output folder and the phone-transfer backup. Checked chapters will be fetched and regenerated.",
            Margin = new Padding(0, 0, 0, 10)
        };
        root.Controls.Add(intro, 0, 0);

        var list = new CheckedListBox
        {
            Dock = DockStyle.Fill,
            CheckOnClick = true,
            HorizontalScrollbar = true
        };
        root.Controls.Add(list, 0, 1);

        foreach (var entry in missingEntries)
        {
            list.Items.Add(new MissingAudioOption(entry), isChecked: true);
        }

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            Margin = new Padding(0, 10, 0, 0)
        };
        root.Controls.Add(buttons, 0, 2);

        var repairButton = new Button { Text = "Regenerate Selected", Width = 160, Height = 34, DialogResult = DialogResult.OK };
        var cancelButton = new Button { Text = "Cancel", Width = 95, Height = 34, DialogResult = DialogResult.Cancel };
        buttons.Controls.Add(repairButton);
        buttons.Controls.Add(cancelButton);
        dialog.AcceptButton = repairButton;
        dialog.CancelButton = cancelButton;

        return dialog.ShowDialog(this) == DialogResult.OK
            ? list.CheckedItems
                .OfType<MissingAudioOption>()
                .Select(option => option.Entry)
                .ToList()
            : [];
    }

    private async Task StartMissingAudioRepairAsync(RunConfig config, IReadOnlyList<AudioManifestEntry> entries)
    {
        if (_runTask is { IsCompleted: false })
        {
            return;
        }

        if (!TryPrepareOutputFolder(config))
        {
            return;
        }

        _runCts = new CancellationTokenSource();
        _paused = false;
        ResetSpeechTracking();
        SetActiveNovelOutputPath(config.OutputFolder);
        SetRunningUi(true);
        Log($"Repairing {entries.Count} missing audio file(s) for {config.NovelSlug}.");

        _runTask = Task.Run(() => RegenerateMissingAudioAsync(config, entries, _runCts.Token));
        try
        {
            await _runTask;
            Log("Missing audio repair finished.");
        }
        catch (OperationCanceledException)
        {
            Log("Missing audio repair stopped.");
        }
        catch (Exception ex) when (IsPathAccessException(ex))
        {
            Log($"ERROR: {ex.GetBaseException().Message}");
            ShowPathAccessError(
                "Missing Audio Repair Failed",
                "Kiskadee lost access to the output folder while repairing audio.",
                config.OutputFolder,
                ex);
        }
        catch (Exception ex)
        {
            Log($"ERROR: {ex.Message}");
            MessageBox.Show(ex.Message, "Missing Audio Repair Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            SetActiveNovelOutputPath(null);
            SetRunningUi(false);
            SetStatus("Idle");
            _runCts.Dispose();
            _runCts = null;
        }
    }

    private async Task RegenerateMissingAudioAsync(RunConfig config, IReadOnlyList<AudioManifestEntry> entries, CancellationToken token)
    {
        var makeMp3 = config.PreferMp3;
        if (makeMp3 && !await IsFfmpegAvailableAsync(token))
        {
            throw new InvalidOperationException("ffmpeg was not found on PATH. Install ffmpeg or add it to PATH to save MP3 files.");
        }

        var statePath = Path.Combine(config.OutputFolder, config.StateFileName);
        var manifestPath = Path.Combine(config.OutputFolder, config.ManifestFileName);
        await using var speechSession = CreateSpeechSynthesisSession(config, workerNumber: 0);
        await using var aiEditorSession = await LocalAiEditorSession.TryStartAsync(
            config.LocalAiEditor,
            config.OutputFolder,
            Log,
            token);
        await using var characterDirectory = await TryLoadCharacterDirectoryAsync(config, token);

        foreach (var entry in entries.OrderBy(entry => entry.ChapterIndex))
        {
            try
            {
                token.ThrowIfCancellationRequested();
                await WaitIfPausedAsync(token);

                if (ManifestAudioExists(config, entry))
                {
                    Log($"Chapter {entry.ChapterIndex} is no longer missing; skipping.");
                    continue;
                }

                if (string.IsNullOrWhiteSpace(entry.PageUrl))
                {
                    Log($"Chapter {entry.ChapterIndex} has no saved URL; skipping.");
                    continue;
                }

                SetStatus($"Repairing chapter {entry.ChapterIndex}");
                Log($"Repairing chapter {entry.ChapterIndex}: {entry.PageUrl}");

                var chapter = await FetchChapterAsync(config, statePath, entry.PageUrl, entry.ChapterIndex, config.SkipLikelyTranslatorNotes, token);
                if (string.IsNullOrWhiteSpace(chapter.Content))
                {
                    throw new InvalidOperationException($"No content was extracted for chapter {entry.ChapterIndex}: {entry.PageUrl}");
                }

                var safeTitle = Slugify(chapter.Title);
                var extension = makeMp3 ? ".mp3" : ".wav";
                var outputPath = Path.Combine(config.OutputFolder, $"chapter_{entry.ChapterIndex:0000}_{safeTitle}{extension}");

                if (IsValidAudioFile(outputPath))
                {
                    Log($"Audio already exists for chapter {entry.ChapterIndex}; keeping {outputPath}");
                }
                else
                {
                    Log($"Regenerating \"{chapter.Title}\" to {outputPath}");
                    await WriteSpeechFileForRepairAsync(
                        chapter.Content,
                        outputPath,
                        makeMp3,
                        config,
                        speechSession,
                        aiEditorSession,
                        characterDirectory,
                        chapter.Title,
                        entry.ChapterIndex,
                        token);
                }

                if (!IsValidAudioFile(outputPath))
                {
                    throw new InvalidOperationException($"The repaired audio file is missing or too small: {outputPath}");
                }

                SaveManifestEntry(
                    manifestPath,
                    config.OutputFolder,
                    new AudioManifestEntry(
                        entry.ChapterIndex,
                        entry.PageUrl,
                        chapter.Title,
                        Path.GetRelativePath(config.OutputFolder, outputPath),
                        chapter.NextUrl ?? entry.NextUrl,
                        DateTimeOffset.Now));
            }
            catch (Exception ex) when (!token.IsCancellationRequested && IsPathAccessException(ex))
            {
                Log($"Missing-audio repair skipped chapter {entry.ChapterIndex} because Windows blocked file access: {ex.GetBaseException().Message}");
            }
        }
    }

    private static string ExtractNovelSlug(Uri url)
    {
        var segments = url.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var storyIndex = Array.FindIndex(segments, s => string.Equals(s, "story", StringComparison.OrdinalIgnoreCase));
        if (storyIndex >= 0 && storyIndex + 1 < segments.Length)
        {
            return Slugify(segments[storyIndex + 1]);
        }

        var novelIndex = Array.FindIndex(segments, s => string.Equals(s, "novel", StringComparison.OrdinalIgnoreCase));
        if (novelIndex >= 0 && novelIndex + 1 < segments.Length)
        {
            return Slugify(segments[novelIndex + 1]);
        }

        var novelBinIndex = Array.FindIndex(segments, s => string.Equals(s, "b", StringComparison.OrdinalIgnoreCase));
        if (novelBinIndex >= 0 && novelBinIndex + 1 < segments.Length)
        {
            return Slugify(segments[novelBinIndex + 1]);
        }

        var chapterRootIndex = Array.FindIndex(segments, s => string.Equals(s, "chapter", StringComparison.OrdinalIgnoreCase));
        if (chapterRootIndex >= 0 && chapterRootIndex + 2 < segments.Length)
        {
            return Slugify(segments[chapterRootIndex + 1]);
        }

        var chapterSegmentIndex = Array.FindIndex(
            segments,
            s => Regex.IsMatch(s, @"^chapter(?:[-_]\d+|$)", RegexOptions.IgnoreCase));
        if (chapterSegmentIndex > 0)
        {
            return Slugify(segments[chapterSegmentIndex - 1]);
        }

        return "novel";
    }

    private static string Slugify(string text)
    {
        var decoded = WebUtility.HtmlDecode(text).ToLowerInvariant();
        decoded = Regex.Replace(decoded, @"[^a-z0-9]+", "-");
        decoded = Regex.Replace(decoded, "-{2,}", "-");
        return decoded.Trim('-') is { Length: > 0 } slug ? slug : "chapter";
    }

    private static string Sanitize(string text)
    {
        text = (text ?? string.Empty).Replace("**", string.Empty);
        return Regex.Replace(text, @"\s+", " ").Trim();
    }

    private static string CleanForTts(string text)
    {
        text = WebUtility.HtmlDecode(text ?? string.Empty).Normalize(NormalizationForm.FormKC);
        text = text.Replace("*", string.Empty, StringComparison.Ordinal);
        text = Regex.Replace(text, @"[\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F]", " ");
        text = Regex.Replace(text, @"[\u00AD\u200B-\u200F\u202A-\u202E\u2060-\u206F\uFEFF]", string.Empty);
        text = Regex.Replace(text, @"\b(?:https?://|www\.)\S+", " ", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"[\u2018\u2019\u201A\u201B]", "'");
        text = Regex.Replace(text, @"[\u201C\u201D\u201E\u201F]", "\"");
        text = Regex.Replace(text, @"\u2026|\.{3,}", ". ");
        text = Regex.Replace(text, @"[\u2010-\u2015\u2212]", " - ");
        text = Regex.Replace(text, @"[<>|*_~`^=]{2,}", " ");
        text = Regex.Replace(text, @"[!?]{4,}", match => new string(match.Value[0], 3));
        text = Regex.Replace(text, "([.!?])(['\"\\u2019\\u201D])", "$2$1");
        return Regex.Replace(text, @"\s+", " ").Trim();
    }

    private static string InferPiperVoiceGender(string voiceName)
    {
        var lowered = voiceName.ToLowerInvariant();
        if (lowered.Contains("ryan") || lowered.Contains("alan") || lowered.Contains("male"))
        {
            return "Male";
        }

        if (lowered.Contains("lessac") || lowered.Contains("amy") || lowered.Contains("alba") || lowered.Contains("cori") || lowered.Contains("female"))
        {
            return "Female";
        }

        return "Unknown";
    }

    private static void SaveState(string path, ProgressState state)
    {
        var json = JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true });
        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        RunFileActionWithRetry(() => File.WriteAllText(tempPath, json, Encoding.UTF8));
        RunFileActionWithRetry(() => File.Move(tempPath, path, true));
    }

    private static ProgressState? LoadState(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<ProgressState>(File.ReadAllText(path, Encoding.UTF8));
        }
        catch
        {
            return null;
        }
    }

    private static AudioManifestEntry? FindFirstMissingManifestEntry(
        string manifestPath,
        RunConfig config)
    {
        return LoadAudioManifest(manifestPath)
            .OrderBy(entry => entry.ChapterIndex)
            .FirstOrDefault(entry => !ManifestAudioExists(config, entry));
    }

    private static bool ManifestAudioExists(RunConfig config, AudioManifestEntry entry)
    {
        if (!TryResolveContainedFilePath(
                config.OutputFolder,
                entry.RelativeOutputPath,
                out var outputPath))
        {
            return false;
        }

        if (IsValidAudioFile(outputPath))
        {
            return true;
        }

        var backupRoot = Path.Combine(config.OutputBaseFolder, TransferBackupFolderName);
        if (!Directory.Exists(backupRoot))
        {
            return false;
        }

        try
        {
            foreach (var batchPath in Directory.EnumerateDirectories(
                         backupRoot,
                         "*",
                         SearchOption.TopDirectoryOnly))
            {
                var batch = new DirectoryInfo(batchPath);
                if (IsActualFileSystemLink(batch))
                {
                    continue;
                }

                var novelBackupFolder = Path.Combine(batchPath, config.NovelSlug);
                if (!Directory.Exists(novelBackupFolder)
                    || IsActualFileSystemLink(new DirectoryInfo(novelBackupFolder))
                    || !TryResolveContainedFilePath(
                        novelBackupFolder,
                        entry.RelativeOutputPath,
                        out var backupPath))
                {
                    continue;
                }

                if (IsValidAudioFile(backupPath))
                {
                    return true;
                }
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryResolveContainedFilePath(
        string rootFolder,
        string relativePath,
        out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rootFolder)
            || string.IsNullOrWhiteSpace(relativePath)
            || Path.IsPathRooted(relativePath))
        {
            return false;
        }

        try
        {
            var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootFolder));
            var candidate = Path.GetFullPath(Path.Combine(normalizedRoot, relativePath));
            var rootPrefix = normalizedRoot + Path.DirectorySeparatorChar;
            if (!candidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            fullPath = candidate;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void SaveManifestEntry(string manifestPath, string outputFolder, AudioManifestEntry entry)
    {
        var entries = LoadAudioManifest(manifestPath)
            .Where(existing => existing.ChapterIndex != entry.ChapterIndex)
            .Append(entry)
            .OrderBy(existing => existing.ChapterIndex)
            .ToList();

        var manifest = new AudioManifest(entries);
        var json = JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true });
        RunFileActionWithRetry(() => Directory.CreateDirectory(Path.GetDirectoryName(manifestPath) ?? outputFolder));
        var tempPath = $"{manifestPath}.{Guid.NewGuid():N}.tmp";
        RunFileActionWithRetry(() => File.WriteAllText(tempPath, json, Encoding.UTF8));
        RunFileActionWithRetry(() => File.Move(tempPath, manifestPath, true));
    }

    private static List<AudioManifestEntry> LoadAudioManifest(string manifestPath)
    {
        try
        {
            if (!File.Exists(manifestPath))
            {
                return [];
            }

            return JsonSerializer.Deserialize<AudioManifest>(File.ReadAllText(manifestPath, Encoding.UTF8))?.Entries ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static bool IsValidAudioFile(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            if (Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase))
            {
                return IsValidWavFile(path);
            }

            return new FileInfo(path).Length >= MinimumAudioFileBytes;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsValidWavFile(string path)
    {
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length < MinimumAudioFileBytes)
            {
                return false;
            }

            Span<byte> header = stackalloc byte[12];
            if (stream.Read(header) != header.Length)
            {
                return false;
            }

            return header[0] == 'R'
                && header[1] == 'I'
                && header[2] == 'F'
                && header[3] == 'F'
                && header[8] == 'W'
                && header[9] == 'A'
                && header[10] == 'V'
                && header[11] == 'E';
        }
        catch
        {
            return false;
        }
    }

    private static async Task WaitForStableFileAsync(string path, CancellationToken token)
    {
        var previousLength = -1L;
        var stableReads = 0;

        for (var attempt = 0; attempt < 30; attempt++)
        {
            token.ThrowIfCancellationRequested();
            var length = GetFileLengthSafe(path);
            if (length >= MinimumAudioFileBytes && length == previousLength)
            {
                stableReads++;
                if (stableReads >= StableFileRequiredReads)
                {
                    return;
                }
            }
            else
            {
                stableReads = 0;
                previousLength = length;
            }

            await Task.Delay(StableFilePollDelay, token);
        }

        throw new InvalidOperationException($"Speech synthesis did not finish a stable WAV file: {path}");
    }

    private static bool PiperOutputMatchesExpectedPath(string outputLine, string expectedPath)
    {
        var actual = outputLine.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(actual))
        {
            return false;
        }

        if (string.Equals(NormalizePathForComparison(actual), NormalizePathForComparison(expectedPath), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        try
        {
            var actualDirectoryName = Path.GetFileName(Path.GetDirectoryName(actual) ?? string.Empty);
            var expectedDirectoryName = Path.GetFileName(Path.GetDirectoryName(expectedPath) ?? string.Empty);
            return Path.GetFileName(actual).Equals(Path.GetFileName(expectedPath), StringComparison.OrdinalIgnoreCase)
                && actualDirectoryName.Equals(expectedDirectoryName, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string NormalizePathForComparison(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch
        {
            return path;
        }
    }

    private static long GetFileLengthSafe(string path)
    {
        try
        {
            return File.Exists(path) ? new FileInfo(path).Length : 0;
        }
        catch
        {
            return 0;
        }
    }

    private static void TryDelete(string path)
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
            // A leftover WAV is harmless; keep the run moving.
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Temporary conversion files can be cleaned by the OS later if still locked.
        }
    }

    private static string Quote(string value) => $"\"{value.Replace("\"", "\\\"")}\"";

    private static string FormatDuration(TimeSpan duration)
    {
        return duration.TotalMinutes >= 1
            ? $"{duration.TotalMinutes:0.0}m"
            : $"{duration.TotalSeconds:0.0}s";
    }

    private sealed class ChapterCompletionTracker
    {
        private readonly object _gate = new();
        private readonly string _statePath;
        private readonly string _manifestPath;
        private readonly string _outputFolder;
        private readonly SortedDictionary<int, ChapterCompletion> _completed = [];
        private int _nextChapterIndexToPersist;

        public ChapterCompletionTracker(string statePath, string manifestPath, string outputFolder, int startChapterIndex)
        {
            _statePath = statePath;
            _manifestPath = manifestPath;
            _outputFolder = outputFolder;
            _nextChapterIndexToPersist = startChapterIndex;
        }

        public bool RecordCompleted(ChapterJob job, string outputPath)
        {
            var entry = new AudioManifestEntry(
                job.ChapterIndex,
                job.PageUrl,
                job.ChapterTitle,
                Path.GetRelativePath(_outputFolder, outputPath),
                job.NextUrl,
                DateTimeOffset.Now);

            var finished = false;
            lock (_gate)
            {
                SaveManifestEntry(_manifestPath, _outputFolder, entry);
                _completed[job.ChapterIndex] = new ChapterCompletion(job.NextUrl);

                while (_completed.TryGetValue(_nextChapterIndexToPersist, out var completion))
                {
                    _completed.Remove(_nextChapterIndexToPersist);
                    var nextIndex = _nextChapterIndexToPersist + 1;
                    var chapterFinished = string.IsNullOrWhiteSpace(completion.NextUrl);
                    SaveState(
                        _statePath,
                        new ProgressState(
                            chapterFinished ? null : completion.NextUrl,
                            nextIndex,
                            false,
                            chapterFinished,
                            DateTimeOffset.Now));

                    _nextChapterIndexToPersist = nextIndex;
                    finished = finished || chapterFinished;
                }
            }

            return finished;
        }
    }

    private sealed class BufferedScrollPanel : Panel
    {
        public BufferedScrollPanel()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
        }
    }

    private ISpeechSynthesisSession CreateSpeechSynthesisSession(RunConfig config, int workerNumber = -1)
    {
        return config.SpeechEngine switch
        {
            SpeechEngineKind.Windows => new WindowsSpeechSession(config.VoiceId, config.Rate, Log),
            SpeechEngineKind.Piper => new PersistentPiperSession(workerNumber, config, Log),
            _ => throw new InvalidOperationException($"Unsupported speech engine: {config.SpeechEngine}")
        };
    }

    private sealed class PersistentPiperSession : ISpeechSynthesisSession
    {
        private readonly int _workerNumber;
        private readonly RunConfig _config;
        private readonly Action<string> _log;
        private Process? _process;
        private Task<string>? _errorTask;
        private bool _disposed;

        public PersistentPiperSession(RunConfig config, Action<string> log)
            : this(-1, config, log)
        {
        }

        public PersistentPiperSession(int workerNumber, RunConfig config, Action<string> log)
        {
            _workerNumber = workerNumber;
            _config = config;
            _log = log;
        }

        public string EngineDisplayName => $"Piper ({_config.VoiceDisplayName})";

        public async Task WriteWavAsync(string content, string wavPath, int chapterIndex, CancellationToken token)
        {
            var request = JsonSerializer.Serialize(new PiperJsonInput(content, wavPath));

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    var process = EnsureStarted();
                    token.ThrowIfCancellationRequested();
                    await process.StandardInput.WriteLineAsync(request);
                    await process.StandardInput.FlushAsync(token);

                    var outputLine = await process.StandardOutput.ReadLineAsync(token);
                    if (outputLine is null)
                    {
                        throw new InvalidOperationException($"Piper exited before writing chapter {chapterIndex}. {GetErrorText()}");
                    }

                    if (!PiperOutputMatchesExpectedPath(outputLine, wavPath))
                    {
                        throw new InvalidOperationException($"Piper reported an unexpected output path for chapter {chapterIndex}: {outputLine}");
                    }

                    await WaitForStableFileAsync(wavPath, token);
                    if (!IsValidWavFile(wavPath))
                    {
                        throw new InvalidOperationException($"Piper reported output but the WAV file was not valid for chapter {chapterIndex}: {wavPath}");
                    }

                    return;
                }
                catch (OperationCanceledException)
                {
                    await KillAsync();
                    throw;
                }
                catch (Exception ex) when (attempt < PiperOutputAttempts)
                {
                    _log($"Piper output for chapter {chapterIndex} was not usable ({ex.Message}); restarting Piper and retrying once.");
                    await KillAsync();
                    TryDelete(wavPath);
                }
                catch
                {
                    await KillAsync();
                    throw;
                }
            }
        }

        private Process EnsureStarted()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(PersistentPiperSession));
            }

            if (_process is { HasExited: false })
            {
                return _process;
            }

            var piperPath = ResolvePiperPath();
            var lengthScale = Math.Clamp(1.0 - (_config.Rate * 0.025), 0.80, 1.35);
            var startInfo = new ProcessStartInfo
            {
                FileName = piperPath,
                Arguments = $"--model {Quote(_config.VoiceId)} --json-input --length_scale {lengthScale.ToString(CultureInfo.InvariantCulture)} -q",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(piperPath) ?? AppContext.BaseDirectory
            };

            var label = _workerNumber > 0
                ? $"worker {_workerNumber}"
                : _workerNumber == 0 ? "repair" : "speech queue";
            _log($"Starting persistent Piper process for {label}; the voice model will stay loaded for multiple chapters.");
            _process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start Piper.");
            _errorTask = _process.StandardError.ReadToEndAsync();
            return _process;
        }

        private string GetErrorText()
        {
            if (_errorTask?.IsCompletedSuccessfully == true)
            {
                var error = _errorTask.Result.Trim();
                if (!string.IsNullOrWhiteSpace(error))
                {
                    return $"Piper stderr: {error}";
                }
            }

            return string.Empty;
        }

        public async ValueTask DisposeAsync()
        {
            _disposed = true;
            var process = _process;
            if (process is null)
            {
                return;
            }

            try
            {
                process.StandardInput.Close();
            }
            catch
            {
            }

            try
            {
                await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch
            {
                await KillAsync();
            }

            process.Dispose();
        }

        private async Task KillAsync()
        {
            var process = _process;
            if (process is null)
            {
                return;
            }

            await KillProcessTreeAsync(process);
            _process = null;
            _errorTask = null;
        }
    }

    private sealed record SpeechEngineOption(SpeechEngineKind Kind, string DisplayName)
    {
        public override string ToString() => DisplayName;
    }

    private sealed record VoiceOption(
        SpeechEngineKind Engine,
        string Name,
        string Gender,
        string Id,
        string Details)
    {
        public override string ToString()
        {
            var description = string.IsNullOrWhiteSpace(Details)
                ? Gender
                : $"{Gender}, {Details}";
            return $"{Name} ({description})";
        }
    }

    private enum SpeechEngineKind
    {
        Windows,
        Piper
    }

    private enum ButtonKind
    {
        Primary,
        Secondary,
        Danger,
        Navigation
    }

    private enum ScrapeStopReason
    {
        Unknown,
        EndOfContent,
        MaxChapters,
        NoContent
    }

    private sealed record RunConfig(
        string StartUrl,
        string NovelSlug,
        string OutputBaseFolder,
        string OutputFolder,
        string StateFileName,
        string ManifestFileName,
        string FailureLogFileName,
        string DebugFolderName,
        int StartIndex,
        int MinDelaySeconds,
        int MaxDelaySeconds,
        int Rate,
        int Volume,
        int MaxChapters,
        SpeechEngineKind SpeechEngine,
        string VoiceId,
        string VoiceDisplayName,
        bool Resume,
        bool PreferMp3,
        bool SkipLikelyTranslatorNotes,
        bool EditorCleanup,
        bool LocalAiEditor,
        bool AutoAudioWorkers,
        int AudioWorkerCount);

    private sealed record ChapterResult(string Title, string Content, string? NextUrl);

    private sealed record ChapterJob(int ChapterIndex, string PageUrl, string ChapterTitle, string? NextUrl, string ContentPath);

    private sealed class WavConversionJob
    {
        public WavConversionJob(
            ChapterJob job,
            string outputPath,
            string conversionFolder,
            string tempWavPath,
            string tempAudioPath,
            int volume,
            long estimatedSpeechBytes,
            TimeSpan cleanElapsed,
            TimeSpan tempFolderElapsed,
            TimeSpan speechElapsed,
            Stopwatch chapterTimer)
        {
            Job = job;
            OutputPath = outputPath;
            ConversionFolder = conversionFolder;
            TempWavPath = tempWavPath;
            TempAudioPath = tempAudioPath;
            Volume = volume;
            EstimatedSpeechBytes = estimatedSpeechBytes;
            CleanElapsed = cleanElapsed;
            TempFolderElapsed = tempFolderElapsed;
            SpeechElapsed = speechElapsed;
            ChapterTimer = chapterTimer;
        }

        public ChapterJob Job { get; }
        public string OutputPath { get; }
        public string ConversionFolder { get; }
        public string TempWavPath { get; }
        public string TempAudioPath { get; }
        public int Volume { get; }
        public long EstimatedSpeechBytes { get; }
        public TimeSpan CleanElapsed { get; }
        public TimeSpan TempFolderElapsed { get; }
        public TimeSpan SpeechElapsed { get; }
        public TimeSpan FfmpegElapsed { get; set; }
        public TimeSpan PublishElapsed { get; set; }
        public Stopwatch ChapterTimer { get; }
    }

    private sealed record ChapterCompletion(string? NextUrl);

    private sealed record QueuedFetchAdvance(string? CurrentUrl, int ChapterIndex, int QueuedChapterCount);

    private sealed record NovelOwnershipMarker(
        int SchemaVersion,
        string Application,
        string NovelSlug,
        string StartUrl,
        DateTimeOffset CreatedUtc,
        DateTimeOffset UpdatedUtc);

    private sealed record PiperJsonInput(
        [property: JsonPropertyName("text")] string Text,
        [property: JsonPropertyName("output_file")] string OutputFile);

    private sealed record QueuedTextMetadata(
        int ChapterIndex,
        string PageUrl,
        string ChapterTitle,
        string? NextUrl,
        string TextFileName,
        DateTimeOffset QueuedAt);

    private sealed record MissingAudioOption(AudioManifestEntry Entry)
    {
        public override string ToString()
        {
            return $"Chapter {Entry.ChapterIndex:0000}: {Entry.ChapterTitle} ({Entry.RelativeOutputPath})";
        }
    }

    private sealed record ProgressState(string? CurrentUrl, int ChapterIndex, bool InProgress, bool Finished, DateTimeOffset UpdatedAt);

    private sealed record AudioManifest(List<AudioManifestEntry> Entries);

    private sealed record AudioManifestEntry(
        int ChapterIndex,
        string PageUrl,
        string ChapterTitle,
        string RelativeOutputPath,
        string? NextUrl,
        DateTimeOffset UpdatedAt);

    private sealed record ScrapeFailureRecord(
        DateTimeOffset Timestamp,
        string Url,
        int ChapterIndex,
        int Attempt,
        int? StatusCode,
        string? ExceptionType,
        string Message,
        bool Retryable,
        string Action,
        string? DebugPath);

    private sealed record ScrapeWaitState(string CurrentUrl, int ChapterIndex, string Action, int WaitSeconds, DateTimeOffset UpdatedAt);
}
