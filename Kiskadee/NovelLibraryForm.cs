using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Kiskadee;

/// <summary>
/// Displays the immediate novel folders stored beneath an output root and provides
/// guarded, checked-only permanent deletion.
/// </summary>
public sealed class NovelLibraryForm : Form
{
    private const string TransferBackupFolderName = "_phone_transfer_backup";

    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".aac",
        ".flac",
        ".m4a",
        ".mp3",
        ".ogg",
        ".opus",
        ".wav"
    };

    private readonly string _outputRoot;
    private readonly string? _initialCheckedNovelPath;
    private readonly Action<string> _log;
    private readonly Func<string?>? _protectedNovelPathProvider;
    private readonly ListView _novelList = new();
    private readonly Label _locationLabel = new();
    private readonly Label _summaryLabel = new();
    private readonly Label _statusLabel = new();
    private readonly Button _refreshButton = new();
    private readonly Button _openButton = new();
    private readonly Button _deleteButton = new();

    private bool _isRefreshing;
    private bool _isDeleting;
    private bool _isClosing;
    private bool _isPopulatingNovelList;
    private bool _initialCheckedNovelApplied;
    private int _refreshGeneration;
    private string? _protectedNovelPath;

    public NovelLibraryForm(
        string outputRoot,
        Action<string>? log = null,
        Func<string?>? protectedNovelPathProvider = null,
        string? initialCheckedNovelPath = null)
    {
        if (string.IsNullOrWhiteSpace(outputRoot))
        {
            throw new ArgumentException("An output root is required.", nameof(outputRoot));
        }

        _outputRoot = NormalizeDirectoryPath(outputRoot);
        _initialCheckedNovelPath = string.IsNullOrWhiteSpace(initialCheckedNovelPath)
            ? null
            : NormalizeDirectoryPath(initialCheckedNovelPath);
        _log = log ?? (_ => { });
        _protectedNovelPathProvider = protectedNovelPathProvider;

        BuildUi();
    }

    public string OutputRoot => _outputRoot;

    public bool HasActiveDeletion => _isDeleting;

    /// <summary>
    /// Gets or sets an additional novel path that must not be deleted. A provider
    /// supplied to the constructor is evaluated separately at deletion time.
    /// </summary>
    [System.ComponentModel.Browsable(false)]
    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string? ProtectedNovelPath
    {
        get => _protectedNovelPath;
        set
        {
            _protectedNovelPath = value;
            if (IsHandleCreated && !_isClosing)
            {
                _ = RefreshLibraryAsync(preserveChecked: true);
            }
        }
    }

    public event EventHandler<NovelsDeletedEventArgs>? NovelsDeleted;

    public Task RefreshLibraryAsync()
    {
        return RefreshLibraryAsync(preserveChecked: true);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _ = RefreshLibraryAsync(preserveChecked: false);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_isDeleting)
        {
            e.Cancel = true;
            if (e.CloseReason == CloseReason.UserClosing)
            {
                MessageBox.Show(
                    this,
                    "Wait for the checked novels to finish deleting before closing this window.",
                    "Novel Deletion In Progress",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }

            return;
        }

        _isClosing = true;
        _refreshGeneration++;
        base.OnFormClosing(e);
    }

    private void BuildUi()
    {
        Text = "Novel Library";
        MinimumSize = new Size(900, 640);
        Size = new Size(1080, 740);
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
            BackColor = Color.FromArgb(244, 247, 249),
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 94));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 66));
        Controls.Add(root);

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = Color.FromArgb(22, 52, 72),
            Margin = new Padding(0),
            Padding = new Padding(24, 17, 24, 15)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 54));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        root.Controls.Add(header, 0, 0);

        header.Controls.Add(new PictureBox
        {
            Dock = DockStyle.Fill,
            Image = AppLogo.CreateBitmap(44),
            Margin = new Padding(0, 0, 10, 0),
            SizeMode = PictureBoxSizeMode.Zoom
        }, 0, 0);

        var headerCopy = new TableLayoutPanel
        {
            AutoSize = true,
            BackColor = Color.Transparent,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            RowCount = 2
        };
        headerCopy.Controls.Add(new Label
        {
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 16F, FontStyle.Bold),
            ForeColor = Color.White,
            Margin = new Padding(0),
            Text = "Novel Library"
        }, 0, 0);
        headerCopy.Controls.Add(new Label
        {
            AutoEllipsis = true,
            AutoSize = true,
            ForeColor = Color.FromArgb(191, 207, 216),
            Margin = new Padding(0, 3, 0, 0),
            Text = "Review completed novels, open their folders, or permanently remove checked novels."
        }, 0, 1);
        header.Controls.Add(headerCopy, 1, 0);

        header.Controls.Add(new Label
        {
            Anchor = AnchorStyles.Right,
            AutoSize = true,
            BackColor = Color.FromArgb(174, 64, 67),
            Font = new Font("Segoe UI Semibold", 8.5F, FontStyle.Bold),
            ForeColor = Color.White,
            Margin = new Padding(16, 10, 0, 0),
            Padding = new Padding(11, 7, 11, 7),
            Text = "CHECKED-ONLY DELETE"
        }, 2, 0);

        var content = new Panel
        {
            BackColor = Color.FromArgb(244, 247, 249),
            Dock = DockStyle.Fill,
            Padding = new Padding(18)
        };
        root.Controls.Add(content, 0, 1);

        var card = new LibraryCardPanel
        {
            BackColor = Color.White,
            Dock = DockStyle.Fill,
            Padding = new Padding(18)
        };
        content.Controls.Add(card);

        var cardLayout = new TableLayoutPanel
        {
            BackColor = Color.White,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            RowCount = 4
        };
        cardLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        cardLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        cardLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        cardLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        cardLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        card.Controls.Add(cardLayout);

        cardLayout.Controls.Add(new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI Semibold", 12F, FontStyle.Bold),
            ForeColor = Color.FromArgb(22, 52, 72),
            Margin = new Padding(0, 0, 0, 7),
            Text = "Saved novels"
        }, 0, 0);

        _locationLabel.AutoEllipsis = true;
        _locationLabel.Dock = DockStyle.Fill;
        _locationLabel.ForeColor = Color.FromArgb(91, 108, 119);
        _locationLabel.Margin = new Padding(0, 0, 0, 8);
        _locationLabel.Text = _outputRoot;
        cardLayout.Controls.Add(_locationLabel, 0, 1);

        _novelList.CheckBoxes = true;
        _novelList.Dock = DockStyle.Fill;
        _novelList.FullRowSelect = true;
        _novelList.GridLines = true;
        _novelList.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        _novelList.HideSelection = false;
        _novelList.MultiSelect = false;
        _novelList.ShowItemToolTips = true;
        _novelList.UseCompatibleStateImageBehavior = false;
        _novelList.View = View.Details;
        _novelList.Columns.Add("Title", 240);
        _novelList.Columns.Add("Folder", 215);
        _novelList.Columns.Add("Last modified", 150);
        _novelList.Columns.Add("Audio", 80, HorizontalAlignment.Right);
        _novelList.Columns.Add("Size", 105, HorizontalAlignment.Right);
        _novelList.Columns.Add("Status", 165);
        _novelList.ItemCheck += NovelListItemCheck;
        _novelList.ItemChecked += (_, _) =>
        {
            if (!_isPopulatingNovelList)
            {
                UpdateSelectionSummary();
            }
        };
        _novelList.SelectedIndexChanged += (_, _) => UpdateControlState();
        _novelList.DoubleClick += (_, _) => OpenSelectedNovel();
        cardLayout.Controls.Add(_novelList, 0, 2);

        var selectionPanel = new TableLayoutPanel
        {
            BackColor = Color.White,
            ColumnCount = 2,
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
            Padding = new Padding(0, 9, 0, 0),
            RowCount = 1
        };
        selectionPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        selectionPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        cardLayout.Controls.Add(selectionPanel, 0, 3);

        _summaryLabel.AutoEllipsis = true;
        _summaryLabel.Dock = DockStyle.Fill;
        _summaryLabel.ForeColor = Color.FromArgb(91, 108, 119);
        _summaryLabel.Margin = new Padding(0, 3, 12, 0);
        _summaryLabel.Text = "No novels loaded.";
        selectionPanel.Controls.Add(_summaryLabel, 0, 0);

        _statusLabel.Anchor = AnchorStyles.Right;
        _statusLabel.AutoSize = true;
        _statusLabel.Font = new Font("Segoe UI Semibold", 9F, FontStyle.Bold);
        _statusLabel.ForeColor = Color.FromArgb(18, 132, 121);
        _statusLabel.Margin = new Padding(0, 3, 0, 0);
        _statusLabel.Text = "Ready";
        selectionPanel.Controls.Add(_statusLabel, 1, 0);

        var footer = new TableLayoutPanel
        {
            BackColor = Color.White,
            ColumnCount = 2,
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
            Padding = new Padding(20, 11, 20, 9),
            RowCount = 1
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        root.Controls.Add(footer, 0, 2);

        footer.Controls.Add(new Label
        {
            AutoEllipsis = true,
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(91, 108, 119),
            Margin = new Padding(0, 8, 16, 0),
            Text = "Only checked rows are deleted. Active or linked folders are always blocked."
        }, 0, 0);

        var buttons = new FlowLayoutPanel
        {
            Anchor = AnchorStyles.Right,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = new Padding(0),
            WrapContents = false
        };
        footer.Controls.Add(buttons, 1, 0);

        _refreshButton.AutoSize = true;
        _refreshButton.Height = 38;
        _refreshButton.Padding = new Padding(10, 0, 10, 0);
        _refreshButton.Text = "Refresh";
        StyleButton(_refreshButton, ButtonKind.Secondary);
        _refreshButton.Click += async (_, _) => await RefreshLibraryAsync(preserveChecked: true);
        buttons.Controls.Add(_refreshButton);

        _openButton.AutoSize = true;
        _openButton.Height = 38;
        _openButton.Padding = new Padding(10, 0, 10, 0);
        _openButton.Text = "Open Selected";
        StyleButton(_openButton, ButtonKind.Secondary);
        _openButton.Click += (_, _) => OpenSelectedNovel();
        buttons.Controls.Add(_openButton);

        _deleteButton.AutoSize = true;
        _deleteButton.Height = 38;
        _deleteButton.Padding = new Padding(10, 0, 10, 0);
        _deleteButton.Text = "Delete Checked";
        StyleButton(_deleteButton, ButtonKind.Danger);
        _deleteButton.Click += async (_, _) => await DeleteCheckedNovelsAsync();
        buttons.Controls.Add(_deleteButton);

        UpdateControlState();
    }

    private async Task RefreshLibraryAsync(bool preserveChecked)
    {
        if (_isDeleting || _isClosing)
        {
            return;
        }

        var generation = ++_refreshGeneration;
        var checkedPaths = preserveChecked
            ? GetCheckedNovels().Select(novel => novel.Path).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : !_initialCheckedNovelApplied && _initialCheckedNovelPath is not null
                ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) { _initialCheckedNovelPath }
                : [];

        _isRefreshing = true;
        _statusLabel.Text = "Scanning...";
        UpdateControlState();

        try
        {
            var protectedPaths = ResolveProtectedNovelPaths();
            var novels = await Task.Run(() => ScanNovelDirectories(_outputRoot, protectedPaths));
            if (_isClosing || generation != _refreshGeneration)
            {
                return;
            }

            PopulateNovelList(novels, checkedPaths);
            _initialCheckedNovelApplied = true;
            _statusLabel.Text = novels.Count == 0 ? "No novels found" : $"{novels.Count} found";
        }
        catch (Exception ex)
        {
            if (!_isClosing && generation == _refreshGeneration)
            {
                _novelList.Items.Clear();
                _summaryLabel.Text = "The novel library could not be scanned.";
                _statusLabel.Text = "Scan failed";
                MessageBox.Show(
                    this,
                    $"The novel library could not be scanned.\n\n{ex.Message}",
                    "Novel Library Unavailable",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }
        finally
        {
            if (generation == _refreshGeneration)
            {
                _isRefreshing = false;
                if (!_isClosing)
                {
                    UpdateControlState();
                }
            }
        }
    }

    private void PopulateNovelList(
        IReadOnlyList<NovelDirectoryInfo> novels,
        IReadOnlySet<string> checkedPaths)
    {
        ListViewItem? focusedItem = null;
        _isPopulatingNovelList = true;
        _novelList.BeginUpdate();
        try
        {
            _novelList.Items.Clear();
            foreach (var novel in novels)
            {
                var item = new ListViewItem(novel.Title)
                {
                    Checked = novel.CanDelete && checkedPaths.Contains(novel.Path),
                    ForeColor = novel.CanDelete
                        ? Color.FromArgb(37, 52, 61)
                        : Color.FromArgb(137, 90, 60),
                    Tag = novel,
                    ToolTipText = BuildNovelToolTip(novel)
                };
                item.SubItems.Add(novel.FolderName);
                item.SubItems.Add(novel.LastModifiedLocal.ToString("g", CultureInfo.CurrentCulture));
                item.SubItems.Add(novel.AudioFileCount.ToString("N0", CultureInfo.CurrentCulture));
                item.SubItems.Add(FormatBytes(novel.TotalBytes));
                item.SubItems.Add(novel.Status);
                _novelList.Items.Add(item);
                if (focusedItem is null && item.Checked)
                {
                    focusedItem = item;
                }
            }
        }
        finally
        {
            _novelList.EndUpdate();
            _isPopulatingNovelList = false;
        }

        AutoSizeListColumns();
        if (focusedItem is not null)
        {
            focusedItem.Selected = true;
            focusedItem.Focused = true;
            focusedItem.EnsureVisible();
        }

        UpdateSelectionSummary();
        UpdateControlState();
    }

    private void AutoSizeListColumns()
    {
        if (_novelList.ClientSize.Width <= 0 || _novelList.Columns.Count != 6)
        {
            return;
        }

        var available = Math.Max(700, _novelList.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 4);
        _novelList.Columns[0].Width = Math.Max(190, (int)(available * 0.24));
        _novelList.Columns[1].Width = Math.Max(170, (int)(available * 0.21));
        _novelList.Columns[2].Width = Math.Max(135, (int)(available * 0.15));
        _novelList.Columns[3].Width = Math.Max(70, (int)(available * 0.08));
        _novelList.Columns[4].Width = Math.Max(95, (int)(available * 0.11));
        _novelList.Columns[5].Width = Math.Max(145, available
            - _novelList.Columns.Cast<ColumnHeader>().Take(5).Sum(column => column.Width));
    }

    private void NovelListItemCheck(object? sender, ItemCheckEventArgs e)
    {
        if (e.NewValue == CheckState.Unchecked
            || e.Index < 0
            || e.Index >= _novelList.Items.Count)
        {
            return;
        }

        if (_isDeleting
            || _isRefreshing && !_isPopulatingNovelList
            || _novelList.Items[e.Index].Tag is not NovelDirectoryInfo novel
            || !novel.CanDelete)
        {
            e.NewValue = CheckState.Unchecked;
        }
    }

    private void UpdateSelectionSummary()
    {
        if (_isClosing)
        {
            return;
        }

        var checkedNovels = GetCheckedNovels();
        if (checkedNovels.Count == 0)
        {
            var allNovels = _novelList.Items
                .Cast<ListViewItem>()
                .Select(item => item.Tag)
                .OfType<NovelDirectoryInfo>()
                .ToList();
            _summaryLabel.Text = allNovels.Count == 0
                ? "No novels loaded."
                : $"{allNovels.Count:N0} novel(s) • {allNovels.Sum(novel => novel.AudioFileCount):N0} audio file(s) • {FormatBytes(allNovels.Sum(novel => novel.TotalBytes))}";
        }
        else
        {
            _summaryLabel.Text =
                $"{checkedNovels.Count:N0} checked • {checkedNovels.Sum(novel => novel.AudioFileCount):N0} audio file(s) • " +
                $"{checkedNovels.Sum(novel => novel.FileCount):N0} total file(s) • {FormatBytes(checkedNovels.Sum(novel => novel.TotalBytes))}";
        }

        UpdateControlState();
    }

    private void UpdateControlState()
    {
        if (_isClosing)
        {
            return;
        }

        var busy = _isDeleting || _isRefreshing;
        _novelList.Enabled = !busy;
        _refreshButton.Enabled = !busy;
        _openButton.Enabled = !busy
            && _novelList.SelectedItems.Count == 1
            && _novelList.SelectedItems[0].Tag is NovelDirectoryInfo;
        _deleteButton.Enabled = !busy && GetCheckedNovels().Count > 0;

        if (_isDeleting)
        {
            _deleteButton.Text = "Deleting...";
        }
        else
        {
            _deleteButton.Text = "Delete Checked";
        }
    }

    private void OpenSelectedNovel()
    {
        if (_isDeleting
            || _isRefreshing
            || _novelList.SelectedItems.Count != 1
            || _novelList.SelectedItems[0].Tag is not NovelDirectoryInfo novel)
        {
            return;
        }

        try
        {
            if (!IsDirectNovelPath(_outputRoot, novel.Path) || !Directory.Exists(novel.Path))
            {
                throw new InvalidOperationException("The selected novel is no longer a direct folder in this library.");
            }

            var rootInfo = new DirectoryInfo(novel.Path);
            if (IsActualFileSystemLink(rootInfo))
            {
                throw new InvalidOperationException("Linked novel folders cannot be opened from the library.");
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = novel.Path,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                $"The selected novel folder could not be opened.\n\n{ex.Message}",
                "Open Novel Folder",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private async Task DeleteCheckedNovelsAsync()
    {
        if (_isDeleting || _isRefreshing)
        {
            return;
        }

        var checkedNovels = GetCheckedNovels();
        if (checkedNovels.Count == 0)
        {
            MessageBox.Show(
                this,
                "Check one or more novels before choosing Delete Checked.",
                "No Checked Novels",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        SetDeleting(true);
        _statusLabel.Text = "Reviewing...";
        try
        {
            await DeleteCheckedNovelsCoreAsync(checkedNovels);
        }
        finally
        {
            SetDeleting(false);
            await RefreshLibraryAsync(preserveChecked: false);
        }
    }

    private async Task DeleteCheckedNovelsCoreAsync(IReadOnlyList<NovelDirectoryInfo> checkedNovels)
    {
        IReadOnlyList<NovelDeletionPlan> initialPlans;
        try
        {
            var protectedPaths = ResolveProtectedNovelPaths();
            initialPlans = await Task.Run(() =>
                BuildDeletionPlans(_outputRoot, checkedNovels.Select(novel => novel.Path), protectedPaths));
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                $"The checked novels cannot be deleted safely.\n\n{ex.Message}",
                "Novel Deletion Blocked",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            await RefreshLibraryAsync(preserveChecked: true);
            return;
        }

        var firstConfirmation = MessageBox.Show(
            this,
            BuildDeletionConfirmation(
                "Review the permanent deletion scope",
                initialPlans,
                "Only the checked novel folders listed above are included."),
            "Delete Checked Novels?",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);
        if (firstConfirmation != DialogResult.Yes)
        {
            return;
        }

        IReadOnlyList<NovelDeletionPlan> confirmedPlans;
        try
        {
            var protectedPaths = ResolveProtectedNovelPaths();
            confirmedPlans = await Task.Run(() =>
                BuildDeletionPlans(_outputRoot, checkedNovels.Select(novel => novel.Path), protectedPaths));
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                $"The deletion scope changed or became unsafe.\n\n{ex.Message}",
                "Novel Deletion Cancelled",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            await RefreshLibraryAsync(preserveChecked: true);
            return;
        }

        if (!DeletionPlansMatch(initialPlans, confirmedPlans))
        {
            MessageBox.Show(
                this,
                "One or more checked novel folders changed after the first confirmation. Nothing was deleted.\n\nRefresh the list, review the new totals, and try again.",
                "Novel Deletion Scope Changed",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            await RefreshLibraryAsync(preserveChecked: true);
            return;
        }

        var secondConfirmation = MessageBox.Show(
            this,
            BuildDeletionConfirmation(
                "Final confirmation — this cannot be undone",
                confirmedPlans,
                "Permanently delete this exact checked scope now?"),
            "Permanently Delete Checked Novels?",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Stop,
            MessageBoxDefaultButton.Button2);
        if (secondConfirmation != DialogResult.Yes)
        {
            return;
        }

        _statusLabel.Text = "Validating...";
        try
        {
            var protectedPaths = ResolveProtectedNovelPaths();
            var result = await Task.Run(() =>
            {
                var finalPlans = BuildDeletionPlans(
                    _outputRoot,
                    confirmedPlans.Select(plan => plan.NovelPath),
                    protectedPaths);
                if (!DeletionPlansMatch(confirmedPlans, finalPlans))
                {
                    return NovelDeletionResult.ScopeChanged();
                }

                return DeleteNovelPlans(_outputRoot, finalPlans, protectedPaths);
            });

            if (result.WasScopeChanged)
            {
                MessageBox.Show(
                    this,
                    "A checked novel folder changed after the final confirmation, so nothing was deleted.",
                    "Novel Deletion Cancelled",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            if (result.Failures.Count > 0)
            {
                MessageBox.Show(
                    this,
                    $"Deleted {result.DeletedPaths.Count} novel(s), but some folders could not be removed:\n\n" +
                    string.Join("\n", result.Failures.Take(8)),
                    "Novel Deletion Incomplete",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
            else
            {
                MessageBox.Show(
                    this,
                    $"Permanently deleted {result.DeletedPaths.Count:N0} checked novel(s), " +
                    $"{result.FileCount:N0} file(s), and {FormatBytes(result.TotalBytes)}.",
                    "Checked Novels Deleted",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }

            if (result.DeletedPaths.Count > 0)
            {
                _log(
                    $"Novel library deletion completed: {result.DeletedPaths.Count} novel(s), " +
                    $"{result.FileCount} file(s), {FormatBytes(result.TotalBytes)}.");
                NovelsDeleted?.Invoke(this, new NovelsDeletedEventArgs(result.DeletedPaths));
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                $"The checked novels could not be deleted.\n\n{ex.Message}",
                "Novel Deletion Failed",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private void SetDeleting(bool deleting)
    {
        _isDeleting = deleting;
        _statusLabel.Text = deleting ? "Deleting..." : "Ready";
        UpdateControlState();
    }

    private List<NovelDirectoryInfo> GetCheckedNovels()
    {
        return _novelList.CheckedItems
            .Cast<ListViewItem>()
            .Select(item => item.Tag)
            .OfType<NovelDirectoryInfo>()
            .ToList();
    }

    private IReadOnlyList<string> ResolveProtectedNovelPaths()
    {
        var values = new[]
        {
            _protectedNovelPath,
            _protectedNovelPathProvider?.Invoke()
        };

        var protectedPaths = new List<string>();
        foreach (var value in values)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            protectedPaths.Add(NormalizeDirectoryPath(value));
        }

        return protectedPaths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static List<NovelDirectoryInfo> ScanNovelDirectories(
        string outputRoot,
        IReadOnlyList<string> protectedPaths)
    {
        ValidateOutputRoot(outputRoot);

        var novels = new List<NovelDirectoryInfo>();
        foreach (var novelPath in Directory.EnumerateDirectories(outputRoot, "*", SearchOption.TopDirectoryOnly))
        {
            var folderName = new DirectoryInfo(novelPath).Name;
            if (string.Equals(folderName, TransferBackupFolderName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!IsDirectNovelPath(outputRoot, novelPath))
            {
                continue;
            }

            if (!IsRecognizedNovelDirectory(novelPath))
            {
                continue;
            }

            try
            {
                var scope = InspectNovelDirectory(outputRoot, novelPath);
                var isProtected = IsNovelProtected(scope.Path, protectedPaths);
                novels.Add(new NovelDirectoryInfo(
                    scope.Path,
                    folderName,
                    FormatNovelTitle(folderName),
                    scope.LastModifiedUtc.ToLocalTime(),
                    scope.AudioFileCount,
                    scope.FileCount,
                    scope.TotalBytes,
                    isProtected ? "In use — protected" : "Ready",
                    !isProtected));
            }
            catch (UnsafeNovelDirectoryException ex)
            {
                novels.Add(new NovelDirectoryInfo(
                    NormalizeDirectoryPath(novelPath),
                    folderName,
                    FormatNovelTitle(folderName),
                    Directory.GetLastWriteTime(novelPath),
                    0,
                    0,
                    0,
                    $"Blocked — {ex.ShortReason}",
                    false));
            }
            catch (Exception ex)
            {
                novels.Add(new NovelDirectoryInfo(
                    NormalizeDirectoryPath(novelPath),
                    folderName,
                    FormatNovelTitle(folderName),
                    Directory.GetLastWriteTime(novelPath),
                    0,
                    0,
                    0,
                    "Unavailable",
                    false,
                    ex.Message));
            }
        }

        return novels
            .OrderByDescending(novel => novel.LastModifiedLocal)
            .ThenBy(novel => novel.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static IReadOnlyList<NovelDeletionPlan> BuildDeletionPlans(
        string outputRoot,
        IEnumerable<string> selectedPaths,
        IReadOnlyList<string> protectedPaths)
    {
        ValidateOutputRoot(outputRoot);

        var paths = selectedPaths
            .Select(NormalizeDirectoryPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (paths.Count == 0)
        {
            throw new InvalidOperationException("No checked novel folders were supplied.");
        }

        var plans = new List<NovelDeletionPlan>();
        foreach (var path in paths)
        {
            if (!IsDirectNovelPath(outputRoot, path))
            {
                throw new UnsafeNovelDirectoryException(
                    path,
                    "outside library",
                    "A checked path is not an immediate novel folder beneath the configured output root.");
            }

            if (IsNovelProtected(path, protectedPaths))
            {
                throw new UnsafeNovelDirectoryException(
                    path,
                    "in use",
                    $"{new DirectoryInfo(path).Name} is the current or active novel and cannot be deleted.");
            }

            if (!IsRecognizedNovelDirectory(path))
            {
                throw new UnsafeNovelDirectoryException(
                    path,
                    "ownership marker missing",
                    $"{new DirectoryInfo(path).Name} is no longer a recognized Kiskadee novel folder.");
            }

            var novelScope = InspectNovelDirectory(outputRoot, path);
            var backupScopes = InspectNovelBackupScopes(outputRoot, novelScope.FolderName);
            plans.Add(new NovelDeletionPlan(novelScope, backupScopes));
        }

        var batchPathsToRemove = plans
            .SelectMany(plan => plan.BackupScopes)
            .GroupBy(scope => scope.BatchPath, StringComparer.OrdinalIgnoreCase)
            .Where(group => WillBatchBeEmptyAfterDeletion(group.Key, group.Select(scope => scope.Scope.Path)))
            .Select(group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return plans
            .Select(plan => plan with
            {
                BackupScopes = plan.BackupScopes
                    .Select(scope => scope with
                    {
                        RemoveBatchWhenEmpty = batchPathsToRemove.Contains(scope.BatchPath)
                    })
                    .ToList()
            })
            .OrderBy(plan => plan.FolderName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static bool WillBatchBeEmptyAfterDeletion(
        string batchPath,
        IEnumerable<string> deletedSubtreePaths)
    {
        var deletedPaths = deletedSubtreePaths
            .Select(NormalizeDirectoryPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existingEntries = new DirectoryInfo(batchPath)
            .EnumerateFileSystemInfos(
                "*",
                new EnumerationOptions
                {
                    AttributesToSkip = 0,
                    IgnoreInaccessible = false,
                    RecurseSubdirectories = false,
                    ReturnSpecialDirectories = false
                })
            .Select(entry => NormalizeDirectoryPath(entry.FullName))
            .ToList();
        return existingEntries.Count > 0
            && existingEntries.All(deletedPaths.Contains);
    }

    private static NovelDeletionScope InspectNovelDirectory(string outputRoot, string novelPath)
    {
        ValidateOutputRoot(outputRoot);
        var normalizedPath = NormalizeDirectoryPath(novelPath);
        if (!IsDirectNovelPath(outputRoot, normalizedPath)
            || string.Equals(normalizedPath, NormalizeDirectoryPath(outputRoot), StringComparison.OrdinalIgnoreCase)
            || string.Equals(
                new DirectoryInfo(normalizedPath).Name,
                TransferBackupFolderName,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new UnsafeNovelDirectoryException(
                normalizedPath,
                "invalid path",
                "Only immediate novel folders beneath the output root can be managed.");
        }

        return InspectDirectoryTree(normalizedPath);
    }

    private static NovelDeletionScope InspectDirectoryTree(string directoryPath)
    {
        var normalizedPath = NormalizeDirectoryPath(directoryPath);
        if (!Directory.Exists(normalizedPath))
        {
            throw new DirectoryNotFoundException($"The novel folder no longer exists: {normalizedPath}");
        }

        var rootInfo = new DirectoryInfo(normalizedPath);
        if (IsActualFileSystemLink(rootInfo))
        {
            throw new UnsafeNovelDirectoryException(
                normalizedPath,
                "linked folder",
                $"{rootInfo.Name} is a symbolic link or junction.");
        }

        var entries = new List<NovelScopeEntry>
        {
            NovelScopeEntry.ForDirectory(string.Empty, rootInfo.LastWriteTimeUtc)
        };
        var pendingDirectories = new Stack<DirectoryInfo>();
        pendingDirectories.Push(rootInfo);
        var audioFileCount = 0;
        var fileCount = 0;
        long totalBytes = 0;
        var lastModifiedUtc = rootInfo.LastWriteTimeUtc;

        while (pendingDirectories.Count > 0)
        {
            var current = pendingDirectories.Pop();
            foreach (var entry in current.EnumerateFileSystemInfos(
                         "*",
                         new EnumerationOptions
                         {
                             AttributesToSkip = 0,
                             IgnoreInaccessible = false,
                             RecurseSubdirectories = false,
                             ReturnSpecialDirectories = false
                         }))
            {
                entry.Refresh();
                if (IsActualFileSystemLink(entry))
                {
                    throw new UnsafeNovelDirectoryException(
                        normalizedPath,
                        "linked content",
                        $"{rootInfo.Name} contains a symbolic link or junction: {Path.GetRelativePath(normalizedPath, entry.FullName)}");
                }

                if (!IsPathWithinDirectory(normalizedPath, entry.FullName)
                    || string.Equals(
                        NormalizeDirectoryPath(entry.FullName),
                        NormalizeDirectoryPath(normalizedPath),
                        StringComparison.OrdinalIgnoreCase))
                {
                    throw new UnsafeNovelDirectoryException(
                        normalizedPath,
                        "outside library",
                        $"{rootInfo.Name} contains an entry whose path could not be contained safely.");
                }

                var relativePath = Path.GetRelativePath(normalizedPath, entry.FullName);
                lastModifiedUtc = entry.LastWriteTimeUtc > lastModifiedUtc
                    ? entry.LastWriteTimeUtc
                    : lastModifiedUtc;

                if ((entry.Attributes & FileAttributes.Directory) != 0)
                {
                    entries.Add(NovelScopeEntry.ForDirectory(relativePath, entry.LastWriteTimeUtc));
                    pendingDirectories.Push(new DirectoryInfo(entry.FullName));
                    continue;
                }

                var file = entry as FileInfo ?? new FileInfo(entry.FullName);
                var length = file.Length;
                totalBytes = checked(totalBytes + length);
                fileCount++;
                if (AudioExtensions.Contains(file.Extension))
                {
                    audioFileCount++;
                }

                entries.Add(NovelScopeEntry.ForFile(relativePath, length, file.LastWriteTimeUtc));
            }
        }

        entries.Sort((left, right) =>
            StringComparer.OrdinalIgnoreCase.Compare(left.RelativePath, right.RelativePath));
        return new NovelDeletionScope(
            normalizedPath,
            rootInfo.Name,
            fileCount,
            entries.Count(entry => entry.IsDirectory),
            audioFileCount,
            totalBytes,
            lastModifiedUtc,
            ComputeScopeFingerprint(entries));
    }

    private static IReadOnlyList<BackupNovelScope> InspectNovelBackupScopes(
        string outputRoot,
        string novelFolderName)
    {
        var backupRoot = NormalizeDirectoryPath(Path.Combine(outputRoot, TransferBackupFolderName));
        if (!Directory.Exists(backupRoot))
        {
            return [];
        }

        if (!IsDirectChildPath(outputRoot, backupRoot)
            || IsActualFileSystemLink(new DirectoryInfo(backupRoot)))
        {
            throw new UnsafeNovelDirectoryException(
                backupRoot,
                "linked backup root",
                "The phone-transfer backup root is not a safe direct folder beneath the output root.");
        }

        var backupScopes = new List<BackupNovelScope>();
        foreach (var batchPath in Directory.EnumerateDirectories(backupRoot, "*", SearchOption.TopDirectoryOnly))
        {
            var normalizedBatchPath = NormalizeDirectoryPath(batchPath);
            if (!IsDirectChildPath(backupRoot, normalizedBatchPath))
            {
                throw new UnsafeNovelDirectoryException(
                    normalizedBatchPath,
                    "unsafe backup batch",
                    "A phone-transfer backup batch is not contained safely beneath the backup root.");
            }

            var batchInfo = new DirectoryInfo(normalizedBatchPath);
            if (IsActualFileSystemLink(batchInfo))
            {
                throw new UnsafeNovelDirectoryException(
                    normalizedBatchPath,
                    "linked backup batch",
                    $"The phone-transfer backup batch {batchInfo.Name} is a symbolic link or junction.");
            }

            var batchEntries = batchInfo
                .EnumerateFileSystemInfos(
                    "*",
                    new EnumerationOptions
                    {
                        AttributesToSkip = 0,
                        IgnoreInaccessible = false,
                        RecurseSubdirectories = false,
                        ReturnSpecialDirectories = false
                    })
                .ToList();
            var matchingEntries = batchEntries
                .Where(entry => string.Equals(entry.Name, novelFolderName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matchingEntries.Count == 0)
            {
                continue;
            }

            if (matchingEntries.Count != 1
                || (matchingEntries[0].Attributes & FileAttributes.Directory) == 0)
            {
                throw new UnsafeNovelDirectoryException(
                    normalizedBatchPath,
                    "invalid backup subtree",
                    $"Backup batch {batchInfo.Name} contains an invalid first-segment entry named {novelFolderName}.");
            }

            var matchingEntry = matchingEntries[0];
            if (IsActualFileSystemLink(matchingEntry))
            {
                throw new UnsafeNovelDirectoryException(
                    matchingEntry.FullName,
                    "linked backup subtree",
                    $"Backup batch {batchInfo.Name} contains a linked {novelFolderName} subtree.");
            }

            var scope = InspectDirectoryTree(matchingEntry.FullName);
            backupScopes.Add(new BackupNovelScope(
                normalizedBatchPath,
                scope,
                RemoveBatchWhenEmpty: batchEntries.Count == 1));
        }

        return backupScopes
            .OrderBy(scope => scope.BatchPath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static NovelDeletionResult DeleteNovelPlans(
        string outputRoot,
        IReadOnlyList<NovelDeletionPlan> plans,
        IReadOnlyList<string> protectedPaths)
    {
        ValidateOutputRoot(outputRoot);
        var currentPlans = BuildDeletionPlans(
            outputRoot,
            plans.Select(plan => plan.NovelPath),
            protectedPaths);
        if (!DeletionPlansMatch(plans, currentPlans))
        {
            return NovelDeletionResult.ScopeChanged();
        }

        var deletedPaths = new List<string>();
        var failures = new List<string>();
        var removableBatchPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fileCount = 0;
        long totalBytes = 0;

        foreach (var plan in plans)
        {
            try
            {
                if (!IsDirectNovelPath(outputRoot, plan.NovelPath)
                    || IsNovelProtected(plan.NovelPath, protectedPaths))
                {
                    throw new UnsafeNovelDirectoryException(
                        plan.NovelPath,
                        "unsafe path",
                        "The novel path is no longer safe to delete.");
                }

                Directory.Delete(plan.NovelPath, recursive: true);
                deletedPaths.Add(plan.NovelPath);
                fileCount += plan.NovelScope.FileCount;
                totalBytes = checked(totalBytes + plan.NovelScope.TotalBytes);

                foreach (var backupScope in plan.BackupScopes)
                {
                    try
                    {
                        Directory.Delete(backupScope.Scope.Path, recursive: true);
                        fileCount += backupScope.Scope.FileCount;
                        totalBytes = checked(totalBytes + backupScope.Scope.TotalBytes);

                        if (backupScope.RemoveBatchWhenEmpty)
                        {
                            removableBatchPaths.Add(backupScope.BatchPath);
                        }
                    }
                    catch (Exception ex)
                    {
                        failures.Add(
                            $"{plan.FolderName} backup ({new DirectoryInfo(backupScope.BatchPath).Name}): {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                failures.Add($"{plan.FolderName}: {ex.Message}");
            }
        }

        foreach (var batchPath in removableBatchPaths)
        {
            try
            {
                if (Directory.Exists(batchPath)
                    && !Directory.EnumerateFileSystemEntries(batchPath).Any())
                {
                    Directory.Delete(batchPath, recursive: false);
                }
            }
            catch (Exception ex)
            {
                failures.Add($"{new DirectoryInfo(batchPath).Name}: empty backup batch could not be removed: {ex.Message}");
            }
        }

        return new NovelDeletionResult(deletedPaths, fileCount, totalBytes, failures, false);
    }

    private static bool DeletionPlansMatch(
        IReadOnlyList<NovelDeletionPlan> left,
        IReadOnlyList<NovelDeletionPlan> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        var leftByPath = left.ToDictionary(plan => plan.NovelPath, StringComparer.OrdinalIgnoreCase);
        foreach (var rightPlan in right)
        {
            if (!leftByPath.TryGetValue(rightPlan.NovelPath, out var leftPlan)
                || !DeletionScopesMatch([leftPlan.NovelScope], [rightPlan.NovelScope])
                || leftPlan.BackupScopes.Count != rightPlan.BackupScopes.Count)
            {
                return false;
            }

            var leftBackups = leftPlan.BackupScopes.ToDictionary(
                scope => scope.Scope.Path,
                StringComparer.OrdinalIgnoreCase);
            foreach (var rightBackup in rightPlan.BackupScopes)
            {
                if (!leftBackups.TryGetValue(rightBackup.Scope.Path, out var leftBackup)
                    || leftBackup.RemoveBatchWhenEmpty != rightBackup.RemoveBatchWhenEmpty
                    || !string.Equals(
                        leftBackup.BatchPath,
                        rightBackup.BatchPath,
                        StringComparison.OrdinalIgnoreCase)
                    || !DeletionScopesMatch([leftBackup.Scope], [rightBackup.Scope]))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool DeletionScopesMatch(
        IReadOnlyList<NovelDeletionScope> left,
        IReadOnlyList<NovelDeletionScope> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        var leftByPath = left.ToDictionary(scope => scope.Path, StringComparer.OrdinalIgnoreCase);
        return right.All(rightScope =>
            leftByPath.TryGetValue(rightScope.Path, out var leftScope)
            && leftScope.FileCount == rightScope.FileCount
            && leftScope.DirectoryCount == rightScope.DirectoryCount
            && leftScope.AudioFileCount == rightScope.AudioFileCount
            && leftScope.TotalBytes == rightScope.TotalBytes
            && string.Equals(leftScope.Fingerprint, rightScope.Fingerprint, StringComparison.Ordinal));
    }

    private static void ValidateOutputRoot(string outputRoot)
    {
        var normalizedRoot = NormalizeDirectoryPath(outputRoot);
        if (!Directory.Exists(normalizedRoot))
        {
            throw new DirectoryNotFoundException($"The output root does not exist: {normalizedRoot}");
        }

        if (IsActualFileSystemLink(new DirectoryInfo(normalizedRoot)))
        {
            throw new UnsafeNovelDirectoryException(
                normalizedRoot,
                "linked root",
                "The configured output root is a symbolic link or junction.");
        }
    }

    private static bool IsDirectNovelPath(string outputRoot, string candidatePath)
    {
        try
        {
            var normalizedRoot = NormalizeDirectoryPath(outputRoot);
            var normalizedCandidate = NormalizeDirectoryPath(candidatePath);
            if (!IsPathWithinDirectory(normalizedRoot, normalizedCandidate)
                || string.Equals(normalizedRoot, normalizedCandidate, StringComparison.OrdinalIgnoreCase)
                || string.Equals(
                    new DirectoryInfo(normalizedCandidate).Name,
                    TransferBackupFolderName,
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return IsDirectChildPath(normalizedRoot, normalizedCandidate);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsDirectChildPath(string rootPath, string candidatePath)
    {
        var normalizedRoot = NormalizeDirectoryPath(rootPath);
        var normalizedCandidate = NormalizeDirectoryPath(candidatePath);
        if (!IsPathWithinDirectory(normalizedRoot, normalizedCandidate)
            || string.Equals(normalizedRoot, normalizedCandidate, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var parent = Directory.GetParent(normalizedCandidate);
        return parent is not null
            && string.Equals(
                NormalizeDirectoryPath(parent.FullName),
                normalizedRoot,
                StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsNovelProtected(string novelPath, IReadOnlyList<string> protectedPaths)
    {
        var normalizedNovel = NormalizeDirectoryPath(novelPath);
        foreach (var protectedPath in protectedPaths)
        {
            var normalizedProtected = NormalizeDirectoryPath(protectedPath);
            if (string.Equals(normalizedNovel, normalizedProtected, StringComparison.OrdinalIgnoreCase)
                || IsPathWithinDirectory(normalizedNovel, normalizedProtected)
                || IsPathWithinDirectory(normalizedProtected, normalizedNovel))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsPathWithinDirectory(string rootPath, string candidatePath)
    {
        var normalizedRoot = NormalizeDirectoryPath(rootPath);
        var normalizedCandidate = NormalizeDirectoryPath(candidatePath);
        if (string.Equals(normalizedRoot, normalizedCandidate, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var rootPrefix = normalizedRoot.EndsWith(Path.DirectorySeparatorChar)
            || normalizedRoot.EndsWith(Path.AltDirectorySeparatorChar)
            ? normalizedRoot
            : normalizedRoot + Path.DirectorySeparatorChar;
        return normalizedCandidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsRecognizedNovelDirectory(string directoryPath)
    {
        try
        {
            var directory = new DirectoryInfo(directoryPath);
            if (!directory.Exists || IsActualFileSystemLink(directory))
            {
                return false;
            }

            foreach (var file in directory.EnumerateFiles("*", SearchOption.TopDirectoryOnly))
            {
                var name = file.Name;
                if ((string.Equals(name, ".kiskadee-novel.json", StringComparison.OrdinalIgnoreCase)
                        && IsValidNovelMarker(file.FullName, directory.Name))
                    || IsLegacyNovelMarker(name, "chapter_tts_progress_", directory.Name, ".json")
                    || IsLegacyNovelMarker(name, "chapter_audio_manifest_", directory.Name, ".json")
                    || IsLegacyNovelMarker(name, "scrape_wait_", directory.Name, ".json")
                    || IsLegacyNovelMarker(name, "scrape_errors_", directory.Name, ".jsonl"))
                {
                    return true;
                }
            }
        }
        catch
        {
            // Unreadable or linked candidates are not eligible library entries.
        }

        return false;
    }

    private static bool IsValidNovelMarker(string markerPath, string folderName)
    {
        try
        {
            var marker = JsonSerializer.Deserialize<NovelMarkerIdentity>(
                File.ReadAllText(markerPath, Encoding.UTF8),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            return marker is
                {
                    SchemaVersion: >= 1,
                    Application: "Kiskadee"
                }
                && string.Equals(marker.NovelSlug, folderName, StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsLegacyNovelMarker(
        string fileName,
        string prefix,
        string folderName,
        string extension)
    {
        return string.Equals(
            fileName,
            $"{prefix}{folderName}{extension}",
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
            if (info.LinkTarget is not null)
            {
                return true;
            }

            return info.ResolveLinkTarget(returnFinalTarget: false) is not null;
        }
        catch
        {
            // OneDrive Files On-Demand placeholders can carry ReparsePoint while
            // exposing no LinkTarget. They remain contained entries, not links.
            return false;
        }
    }

    private static string NormalizeDirectoryPath(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var root = Path.GetPathRoot(fullPath);
        if (root is not null
            && string.Equals(
                fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase))
        {
            return root;
        }

        return fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static string ComputeScopeFingerprint(IEnumerable<NovelScopeEntry> entries)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var entry in entries)
        {
            var line =
                $"{(entry.IsDirectory ? 'D' : 'F')}\0{entry.RelativePath}\0{entry.Length}\0{entry.LastWriteTimeUtc.Ticks}\n";
            hash.AppendData(Encoding.UTF8.GetBytes(line));
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static string BuildDeletionConfirmation(
        string heading,
        IReadOnlyList<NovelDeletionPlan> plans,
        string closingLine)
    {
        var names = plans
            .Take(8)
            .Select(plan => $"• {plan.FolderName}")
            .ToList();
        if (plans.Count > names.Count)
        {
            names.Add($"• …and {plans.Count - names.Count:N0} more");
        }

        var fileCount = plans.Sum(plan => plan.FileCount);
        var removedBatchCount = plans
            .SelectMany(plan => plan.BackupScopes)
            .Where(scope => scope.RemoveBatchWhenEmpty)
            .Select(scope => scope.BatchPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        var directoryCount = plans.Sum(plan => plan.DirectoryCount) + removedBatchCount;
        var audioCount = plans.Sum(plan => plan.AudioFileCount);
        var totalBytes = plans.Sum(plan => plan.TotalBytes);
        var backupSubtreeCount = plans.Sum(plan => plan.BackupScopes.Count);
        var backupFileCount = plans.Sum(plan => plan.BackupFileCount);
        var backupBytes = plans.Sum(plan => plan.BackupBytes);
        return
            $"{heading}\n\n" +
            $"{string.Join("\n", names)}\n\n" +
            $"{plans.Count:N0} checked novel folder(s)\n" +
            $"{directoryCount:N0} total folder(s), including the novel and matching backup subfolders\n" +
            $"{fileCount:N0} total file(s), including {audioCount:N0} audio file(s)\n" +
            $"{FormatBytes(totalBytes)} ({totalBytes:N0} bytes)\n" +
            $"{backupSubtreeCount:N0} exact-name phone-transfer backup subtree(s): " +
            $"{backupFileCount:N0} file(s), {FormatBytes(backupBytes)}\n\n" +
            $"{closingLine}\n\nThe backup root and backup data for every other novel are preserved.";
    }

    private static string BuildNovelToolTip(NovelDirectoryInfo novel)
    {
        var detail =
            $"{novel.Path}\n" +
            $"{novel.AudioFileCount:N0} audio file(s), {novel.FileCount:N0} total file(s), {FormatBytes(novel.TotalBytes)}\n" +
            novel.Status;
        return string.IsNullOrWhiteSpace(novel.ErrorDetail)
            ? detail
            : $"{detail}\n{novel.ErrorDetail}";
    }

    private static string FormatNovelTitle(string folderName)
    {
        var words = folderName
            .Replace('_', ' ')
            .Replace('-', ' ')
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0)
        {
            return folderName;
        }

        return CultureInfo.CurrentCulture.TextInfo.ToTitleCase(
            string.Join(' ', words).ToLower(CultureInfo.CurrentCulture));
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unitIndex = 0;
        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return unitIndex == 0
            ? $"{bytes:N0} {units[unitIndex]}"
            : $"{value:N1} {units[unitIndex]}";
    }

    private static void StyleButton(Button button, ButtonKind kind)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 1;
        button.Font = new Font("Segoe UI Semibold", 9F, FontStyle.Bold);
        button.Margin = new Padding(0, 0, 8, 0);
        button.UseVisualStyleBackColor = false;

        switch (kind)
        {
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
        Secondary,
        Danger
    }

    private sealed record NovelDirectoryInfo(
        string Path,
        string FolderName,
        string Title,
        DateTime LastModifiedLocal,
        int AudioFileCount,
        int FileCount,
        long TotalBytes,
        string Status,
        bool CanDelete,
        string? ErrorDetail = null);

    private sealed record NovelDeletionScope(
        string Path,
        string FolderName,
        int FileCount,
        int DirectoryCount,
        int AudioFileCount,
        long TotalBytes,
        DateTime LastModifiedUtc,
        string Fingerprint);

    private sealed record BackupNovelScope(
        string BatchPath,
        NovelDeletionScope Scope,
        bool RemoveBatchWhenEmpty);

    private sealed record NovelDeletionPlan(
        NovelDeletionScope NovelScope,
        IReadOnlyList<BackupNovelScope> BackupScopes)
    {
        public string NovelPath => NovelScope.Path;

        public string FolderName => NovelScope.FolderName;

        public int FileCount =>
            NovelScope.FileCount + BackupScopes.Sum(backup => backup.Scope.FileCount);

        public int DirectoryCount =>
            NovelScope.DirectoryCount
            + BackupScopes.Sum(backup => backup.Scope.DirectoryCount);

        public int AudioFileCount =>
            NovelScope.AudioFileCount + BackupScopes.Sum(backup => backup.Scope.AudioFileCount);

        public long TotalBytes =>
            NovelScope.TotalBytes + BackupScopes.Sum(backup => backup.Scope.TotalBytes);

        public int BackupFileCount => BackupScopes.Sum(backup => backup.Scope.FileCount);

        public long BackupBytes => BackupScopes.Sum(backup => backup.Scope.TotalBytes);
    }

    private sealed record NovelMarkerIdentity(
        int SchemaVersion,
        string? Application,
        string? NovelSlug);

    private sealed record NovelScopeEntry(
        string RelativePath,
        bool IsDirectory,
        long Length,
        DateTime LastWriteTimeUtc)
    {
        public static NovelScopeEntry ForDirectory(string relativePath, DateTime lastWriteTimeUtc)
        {
            return new NovelScopeEntry(relativePath, true, 0, lastWriteTimeUtc);
        }

        public static NovelScopeEntry ForFile(string relativePath, long length, DateTime lastWriteTimeUtc)
        {
            return new NovelScopeEntry(relativePath, false, length, lastWriteTimeUtc);
        }
    }

    private sealed record NovelDeletionResult(
        IReadOnlyList<string> DeletedPaths,
        int FileCount,
        long TotalBytes,
        IReadOnlyList<string> Failures,
        bool WasScopeChanged)
    {
        public static NovelDeletionResult ScopeChanged()
        {
            return new NovelDeletionResult([], 0, 0, [], true);
        }
    }

    private sealed class UnsafeNovelDirectoryException(
        string path,
        string shortReason,
        string message) : IOException(message)
    {
        public string Path { get; } = path;

        public string ShortReason { get; } = shortReason;
    }

    private sealed class LibraryCardPanel : Panel
    {
        public LibraryCardPanel()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using var border = new Pen(Color.FromArgb(218, 226, 231));
            e.Graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
        }
    }
}

public sealed class NovelsDeletedEventArgs(IReadOnlyList<string> deletedPaths) : EventArgs
{
    public IReadOnlyList<string> DeletedPaths { get; } = deletedPaths;
}
