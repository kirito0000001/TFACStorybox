using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace GalExcleTools.Controls;

/// <summary>
/// 「配音台本」整页：一份主数据，总表 / 角色台本 / 核对三个视图共用。
///
/// <para>
/// 行与台词正文实时取自剧情和本地化；这里只编辑台本的补充字段，并保存到
/// <c>Tools/story.voice-script.json</c>。角色台本、核对档案都由这些字段派生。
/// </para>
/// </summary>
public sealed partial class VoiceScriptPage : UserControl
{
    private const string AllChaptersLabel = "全部章节";
    private const string UnmarkedSpeakerLabel = "（未标注说话人）";
    private const string EmptyActualText = "（尚未填写实录文本）";
    private const string MissingTranslationLabel = "缺译文";

    private sealed class OptionItem
    {
        public string Label { get; init; } = string.Empty;

        public string? Value { get; init; }

        public bool IsAll { get; init; }

        public bool IsUnmarkedSpeaker { get; init; }

        public override string ToString() => Label;
    }

    private sealed class ScriptLine
    {
        public ProjectTextRow Row { get; init; } = null!;

        public string Language { get; init; } = string.Empty;

        public string ScriptText { get; init; } = string.Empty;

        public bool IsTranslationMissing { get; init; }

        public VoiceScriptEntry Entry { get; set; } = new();

        public string RowId => Row.Id;
    }

    private enum ScriptViewMode
    {
        Total,
        Role,
        Verification
    }

    private enum EffectiveStatus
    {
        NotIncluded,
        Unchecked,
        Match,
        Differs,
        NeedsRecheck
    }

    private enum StatusFilter
    {
        All,
        Unchecked,
        Match,
        Differs,
        NeedsRecheck
    }

    private readonly VoiceScriptStore _store = new();
    private ProjectInfo? _project;
    private IReadOnlyList<ChapterInfo> _chapters = [];
    private IReadOnlyList<ProjectTextRow> _rows = [];
    private ProjectLocalizationState? _localization;
    private VoiceTrackSettings _settings = new();
    private VoiceScriptDocument _document = new();
    private List<string> _languageOptions = [];
    private string _sourceLanguage = VoiceTrackSettings.DefaultLanguage;
    private string _language = VoiceTrackSettings.DefaultLanguage;
    private List<OptionItem> _chapterOptions = [];
    private List<OptionItem> _roleOptions = [];
    private ScriptViewMode _viewMode = ScriptViewMode.Total;
    private List<ScriptLine> _allLines = [];
    private Dictionary<string, ScriptLine> _lineByRowId = new(StringComparer.OrdinalIgnoreCase);
    private VoiceScriptCardItem? _selectedCard;
    private ScriptLine? _selectedLine;
    private bool _isReady;
    private bool _isUpdatingUi;
    private bool _isLoadingDetail;
    private bool _isDirty;
    private Func<string, string?>? _resolveSpeakerDisplayName;
    private Func<string, string?>? _resolveSpeakerKey;

    public VoiceScriptPage()
    {
        InitializeComponent();
    }

    /// <summary>宿主窗口：导出时要用它的句柄打开模态保存框。</summary>
    public Window? HostWindow { get; set; }

    /// <summary>用户点了页面上的返回。</summary>
    internal event EventHandler? BackRequested;

    internal void Initialize(
        ProjectInfo project,
        IReadOnlyList<ChapterInfo> chapters,
        IReadOnlyList<ProjectTextRow> rows,
        ProjectLocalizationState localization,
        VoiceTrackSettings settings,
        string? initialChapterCode,
        Func<string, string?>? resolveSpeakerDisplayName,
        Func<string, string?>? resolveSpeakerKey)
    {
        ArgumentNullException.ThrowIfNull(project);
        _isReady = false;

        // 读文件放在改动 UI 之前；读坏了让宿主报错，不能在界面上一副成功的样子。
        var document = _store.Load(project);

        _isUpdatingUi = true;
        _isLoadingDetail = true;
        try
        {
            _project = project;
            _chapters = chapters ?? [];
            _rows = rows ?? [];
            _localization = localization ?? new ProjectLocalizationState();
            _settings = settings ?? new VoiceTrackSettings();
            _resolveSpeakerDisplayName = resolveSpeakerDisplayName;
            _resolveSpeakerKey = resolveSpeakerKey;
            _document = document;
            _selectedCard = null;
            _selectedLine = null;
            _isDirty = false;

            _languageOptions = BuildLanguageOptions();
            _sourceLanguage = _languageOptions[0];
            _language = ResolveInitialLanguage();
            _roleOptions = BuildRoleOptions();
            _chapterOptions = BuildChapterOptions();

            ProjectNameText.Text = $"· {project.Name}";
            var note = string.IsNullOrWhiteSpace(document.Note)
                ? VoiceScriptStore.DefaultNote
                : document.Note.Trim();
            ReconstructionInfoBar.Message = note +
                (note.EndsWith("。", StringComparison.Ordinal) ? string.Empty : "。") +
                "未核对项不代表实际录音与台词一致。";

            ViewModeBox.ItemsSource = new[] { "总表", "角色台本", "核对" };
            ViewModeBox.SelectedIndex = 0;

            LanguageBox.ItemsSource = _languageOptions;
            LanguageBox.SelectedItem = _language;

            ChapterBox.ItemsSource = _chapterOptions;
            ChapterBox.SelectedItem = _chapterOptions.FirstOrDefault(option =>
                !option.IsAll &&
                string.Equals(option.Value, initialChapterCode, StringComparison.OrdinalIgnoreCase))
                ?? _chapterOptions[0];

            RoleBox.ItemsSource = _roleOptions;
            RoleBox.SelectedItem = _roleOptions.FirstOrDefault(option => !option.IsUnmarkedSpeaker)
                ?? _roleOptions.FirstOrDefault();

            StatusFilterBox.ItemsSource = new[] { "全部状态", "未核对", "一致", "有差异", "需重新核对" };
            StatusFilterBox.SelectedIndex = 0;

            SearchBox.Text = string.Empty;
            _viewMode = ScriptViewMode.Total;
            PageSaveStateText.Text = "已加载";
        }
        finally
        {
            _isLoadingDetail = false;
            _isUpdatingUi = false;
        }

        ApplyViewControls();
        BuildLinesForCurrentLanguage();
        _isReady = true;
        RefreshCards(preferredRowId: null, selectFirstIfMissing: true);
    }

    /// <summary>
    /// 离开页面前把正在编辑的字段提交并落盘。宿主在整页切换、关窗时调用。
    /// 返回 false 时表示写入失败，页面保持脏状态。
    /// </summary>
    internal bool FlushPendingChanges()
    {
        if (!_isReady)
        {
            return true;
        }

        return TryCommitAndSaveDetail();
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isReady || !TryCommitAndSaveDetail())
        {
            return;
        }

        BackRequested?.Invoke(this, EventArgs.Empty);
    }

    private void LinesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isReady || _isUpdatingUi)
        {
            return;
        }

        var newCard = LinesList.SelectedItem as VoiceScriptCardItem;
        if (_isDirty && _selectedLine is not null)
        {
            var oldCard = _selectedCard;
            if (!TryCommitAndSaveDetail())
            {
                _isUpdatingUi = true;
                try
                {
                    LinesList.SelectedItem = oldCard;
                }
                finally
                {
                    _isUpdatingUi = false;
                }

                return;
            }

            RefreshCards(newCard?.RowId, selectFirstIfMissing: newCard is not null);
            return;
        }

        LoadDetailForCard(newCard);
    }

    private void SaveLineButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedLine is null)
        {
            return;
        }

        var hadChanges = _isDirty;
        if (!TryCommitAndSaveDetail())
        {
            return;
        }

        if (hadChanges)
        {
            RefreshCards(_selectedLine?.RowId, selectFirstIfMissing: true);
        }
    }

    private void ReverifyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedLine is null)
        {
            return;
        }

        if (!TryCommitAndSaveDetail(forceReverify: true))
        {
            return;
        }

        RefreshCards(_selectedLine?.RowId, selectFirstIfMissing: true);
    }

    private void CopyLineIdButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedLine is not { } line)
        {
            return;
        }

        try
        {
            var package = new DataPackage();
            package.SetText(line.RowId);
            Clipboard.SetContent(package);
            Clipboard.Flush();
            TipToast.Show(TipToastSeverity.Success, "已复制行 ID", line.RowId, owner: this);
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("[配音台本] 复制行 ID 失败。", error);
            TipToast.Show(TipToastSeverity.Error, "复制失败", error.Message, owner: this);
        }
    }

    private void ViewModeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isReady || _isUpdatingUi)
        {
            return;
        }

        var newMode = ViewModeBox.SelectedIndex switch
        {
            1 => ScriptViewMode.Role,
            2 => ScriptViewMode.Verification,
            _ => ScriptViewMode.Total
        };
        if (newMode == _viewMode)
        {
            return;
        }

        var preferredRowId = _selectedLine?.RowId;
        if (!TryCommitAndSaveDetail())
        {
            _isUpdatingUi = true;
            try
            {
                ViewModeBox.SelectedIndex = (int)_viewMode;
            }
            finally
            {
                _isUpdatingUi = false;
            }

            return;
        }

        _viewMode = newMode;

        if (_viewMode == ScriptViewMode.Role)
        {
            _isUpdatingUi = true;
            try
            {
                // 角色台本是给某个人整份用的，进入时默认覆盖全书。
                var allChapters = _chapterOptions.FirstOrDefault(option => option.IsAll);
                if (allChapters is not null)
                {
                    ChapterBox.SelectedItem = allChapters;
                }

                if (RoleBox.SelectedItem is not OptionItem && _roleOptions.Count > 0)
                {
                    RoleBox.SelectedItem = _roleOptions[0];
                }
            }
            finally
            {
                _isUpdatingUi = false;
            }
        }

        ApplyViewControls();
        RefreshCards(preferredRowId, selectFirstIfMissing: true);
    }

    private void LanguageBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isReady || _isUpdatingUi)
        {
            return;
        }

        var selectedLanguage = LanguageBox.SelectedItem as string;
        if (string.IsNullOrWhiteSpace(selectedLanguage) ||
            string.Equals(selectedLanguage, _language, StringComparison.Ordinal))
        {
            return;
        }

        var preferredRowId = _selectedLine?.RowId;
        if (!TryCommitAndSaveDetail())
        {
            _isUpdatingUi = true;
            try
            {
                LanguageBox.SelectedItem = _language;
            }
            finally
            {
                _isUpdatingUi = false;
            }

            return;
        }

        _language = selectedLanguage;
        BuildLinesForCurrentLanguage();
        RefreshCards(preferredRowId, selectFirstIfMissing: true);
    }

    private void ChapterBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        HandleFilterChanged();
    }

    private void RoleBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isReady || _isUpdatingUi)
        {
            return;
        }

        UpdateRoleExportAvailability();
        HandleFilterChanged();
    }

    private void StatusFilterBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        HandleFilterChanged();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        HandleFilterChanged();
    }

    private void HandleFilterChanged()
    {
        if (!_isReady || _isUpdatingUi)
        {
            return;
        }

        var preferredRowId = _selectedLine?.RowId;
        if (!TryCommitAndSaveDetail())
        {
            return;
        }

        RefreshCards(preferredRowId, selectFirstIfMissing: true);
    }

    private void DetailTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        MarkDirtyUnlessLoading();
    }

    private void DetailVerificationBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        MarkDirtyUnlessLoading();
    }

    private void DetailCheckBox_Click(object sender, RoutedEventArgs e)
    {
        MarkDirtyUnlessLoading();
    }

    private void LimitSecondsBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        MarkDirtyUnlessLoading();
    }

    private void MarkDirtyUnlessLoading()
    {
        if (_isLoadingDetail || _selectedLine is null)
        {
            return;
        }

        _isDirty = true;
        PageSaveStateText.Text = "有未保存修改";
    }

    private bool TryCommitAndSaveDetail(bool forceReverify = false)
    {
        if (_selectedLine is not { } line)
        {
            return true;
        }

        if (!_isDirty && !forceReverify)
        {
            return true;
        }

        if (_project is not { } project)
        {
            return false;
        }

        var entry = line.Entry;
        var verification = ReadVerification();
        var asRecorded = ReadText(AsRecordedBox);
        if (verification == VoiceScriptVerifications.Match)
        {
            // “一致”是对照当前台本台词的断言；实录文本就按这句存，避免两个值互相矛盾。
            asRecorded = line.ScriptText;
        }

        var oldVerification = entry.Verification;
        entry.IncludeInScript = IncludeInScriptCheckBox.IsChecked ?? true;
        entry.Context = ReadText(ContextBox);
        entry.Direction = ReadText(DirectionBox);
        entry.Pronunciation = ReadText(PronunciationBox);
        entry.SoundContext = ReadText(SoundContextBox);
        entry.LimitSeconds = ReadLimitSeconds();
        entry.Notes = ReadText(NotesBox);
        entry.AsRecordedText = asRecorded;
        entry.Verification = verification;
        entry.VerificationNote = ReadText(VerificationNoteBox);

        if (verification == VoiceScriptVerifications.Unchecked)
        {
            entry.ReferenceText = string.Empty;
            entry.ReferenceSpeaker = string.Empty;
            entry.CheckedAt = null;
            entry.CheckedBy = string.Empty;
        }
        else
        {
            var verificationChanged = !string.Equals(oldVerification, verification, StringComparison.Ordinal);
            var referenceMissing = string.IsNullOrWhiteSpace(entry.ReferenceText);
            if (forceReverify || verificationChanged || referenceMissing)
            {
                entry.ReferenceText = line.ScriptText;
                entry.ReferenceSpeaker = line.Row.Speaker ?? string.Empty;
                entry.CheckedAt = DateTimeOffset.Now;
                entry.CheckedBy = Environment.UserName;
            }
        }

        _document.AttachEntry(line.RowId, line.Language, entry);
        try
        {
            _store.Save(project, _document);
        }
        catch (Exception error)
        {
            ToolboxLog.Warn("[配音台本] 保存失败。", error);
            TipToast.Show(
                TipToastSeverity.Error,
                "保存配音台本失败",
                error.Message,
                owner: this);
            _isDirty = true;
            PageSaveStateText.Text = "有未保存修改";
            return false;
        }

        _isDirty = false;
        PageSaveStateText.Text = $"已保存 {DateTime.Now:HH:mm:ss}";
        return true;
    }

    private string ReadVerification() =>
        VerificationBox.SelectedIndex switch
        {
            1 => VoiceScriptVerifications.Match,
            2 => VoiceScriptVerifications.Differs,
            _ => VoiceScriptVerifications.Unchecked
        };

    private double? ReadLimitSeconds()
    {
        var value = LimitSecondsBox.Value;
        if (double.IsNaN(value) || double.IsInfinity(value) || value < 0d)
        {
            return null;
        }

        return value;
    }

    private static string ReadText(TextBox box) => (box.Text ?? string.Empty).Trim();

    private void RefreshCards(string? preferredRowId, bool selectFirstIfMissing)
    {
        if (!_isReady)
        {
            return;
        }

        var scope = GetScopeLines();
        UpdateSummary(scope);

        var query = (SearchBox.Text ?? string.Empty).Trim();
        var statusFilter = GetSelectedStatusFilter();
        var cards = new List<VoiceScriptCardItem>();
        VoiceScriptCardItem? target = null;

        foreach (var line in scope)
        {
            if (!MatchesStatusFilter(GetEffectiveStatus(line), statusFilter) ||
                !MatchesSearch(line, query))
            {
                continue;
            }

            var card = BuildCard(line);
            cards.Add(card);
            if (preferredRowId is not null &&
                string.Equals(card.RowId, preferredRowId, StringComparison.Ordinal))
            {
                target = card;
            }
        }

        if (target is null && selectFirstIfMissing && cards.Count > 0)
        {
            target = cards[0];
        }

        _isUpdatingUi = true;
        try
        {
            LinesList.ItemsSource = cards;
            LinesList.SelectedItem = target;
            _selectedCard = target;
        }
        finally
        {
            _isUpdatingUi = false;
        }

        EmptyHintText.Visibility = cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        VisibleCountText.Text = $"显示 {cards.Count} 句";
        LoadDetailForCard(target);
    }

    private List<ScriptLine> GetScopeLines()
    {
        var chapterCode = (ChapterBox.SelectedItem as OptionItem)?.Value;
        var hasChapterFilter = !string.IsNullOrWhiteSpace(chapterCode);
        OptionItem? role = null;
        if (_viewMode == ScriptViewMode.Role)
        {
            role = RoleBox.SelectedItem as OptionItem;
            if (role is null)
            {
                return [];
            }
        }

        var scope = new List<ScriptLine>();
        foreach (var line in _allLines)
        {
            if (hasChapterFilter &&
                !string.Equals(line.Row.ChapterCode, chapterCode, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (_viewMode == ScriptViewMode.Role)
            {
                if (!line.Entry.IncludeInScript || role is null || !MatchesRole(line, role))
                {
                    continue;
                }
            }

            scope.Add(line);
        }

        return scope;
    }

    private bool MatchesRole(ScriptLine line, OptionItem role) =>
        role.IsUnmarkedSpeaker
            ? string.IsNullOrWhiteSpace(line.Row.Speaker)
            : string.Equals(
                SpeakerRoleKey(line.Row.Speaker),
                role.Value,
                StringComparison.OrdinalIgnoreCase);

    private void UpdateSummary(IReadOnlyList<ScriptLine> scope)
    {
        var total = scope.Count;
        if (total == 0)
        {
            SummaryText.Text = "当前范围没有台词。";
            return;
        }

        var included = 0;
        var uncheckedCount = 0;
        var matchCount = 0;
        var differsCount = 0;
        var needsRecheckCount = 0;
        var missingTranslationCount = 0;

        foreach (var line in scope)
        {
            if (!line.Entry.IncludeInScript)
            {
                continue;
            }

            included++;
            if (line.IsTranslationMissing)
            {
                missingTranslationCount++;
            }

            switch (GetEffectiveStatus(line))
            {
                case EffectiveStatus.Unchecked:
                    uncheckedCount++;
                    break;
                case EffectiveStatus.Match:
                    matchCount++;
                    break;
                case EffectiveStatus.Differs:
                    differsCount++;
                    break;
                case EffectiveStatus.NeedsRecheck:
                    needsRecheckCount++;
                    break;
            }
        }

        var parts = new List<string>
        {
            $"当前范围 {total} 句",
            $"纳入 {included}"
        };
        if (included < total)
        {
            parts.Add($"未纳入 {total - included}");
        }

        parts.Add($"未核对 {uncheckedCount}");
        parts.Add($"一致 {matchCount}");
        parts.Add($"有差异 {differsCount}");
        if (needsRecheckCount > 0)
        {
            parts.Add($"需重新核对 {needsRecheckCount}");
        }

        if (missingTranslationCount > 0)
        {
            parts.Add($"缺译文 {missingTranslationCount}");
        }

        SummaryText.Text = string.Join(" · ", parts);
    }

    private VoiceScriptCardItem BuildCard(ScriptLine line)
    {
        var row = line.Row;
        var entry = line.Entry;
        var metaParts = new List<string>
        {
            LocationText(row),
            SpeakerLabel(row.Speaker)
        };

        if (_viewMode != ScriptViewMode.Role)
        {
            metaParts.Add(StatusLabel(GetEffectiveStatus(line)));
        }

        if (line.IsTranslationMissing)
        {
            metaParts.Add(MissingTranslationLabel);
        }

        var primary = line.ScriptText;
        var secondary = string.Empty;
        var tertiary = $"行ID：{row.Id}";

        if (_viewMode == ScriptViewMode.Role)
        {
            secondary = BuildPerformanceText(line);
        }
        else if (_viewMode == ScriptViewMode.Verification)
        {
            var status = GetEffectiveStatus(line);
            primary = string.IsNullOrWhiteSpace(entry.AsRecordedText)
                ? EmptyActualText
                : entry.AsRecordedText;

            var detailParts = new List<string> { $"当前台词：{line.ScriptText}" };
            if (status == EffectiveStatus.NeedsRecheck &&
                !string.IsNullOrWhiteSpace(entry.ReferenceText))
            {
                detailParts.Add($"上次核对时的台词：{entry.ReferenceText}");
            }

            var note = entry.VerificationNote?.Trim();
            if (!string.IsNullOrWhiteSpace(note))
            {
                detailParts.Add($"核对备注：{note}");
            }

            secondary = string.Join(" ｜ ", detailParts);
            if (entry.CheckedAt is { } checkedAt)
            {
                tertiary += $" · 上次核对：{checkedAt.ToLocalTime():yyyy-MM-dd HH:mm}";
            }
        }
        else
        {
            secondary = BuildPerformanceText(line);
        }

        return new VoiceScriptCardItem
        {
            RowId = row.Id,
            MetaText = string.Join(" · ", metaParts),
            PrimaryText = primary,
            SecondaryText = secondary,
            TertiaryText = tertiary
        };
    }

    private static string BuildPerformanceText(ScriptLine line)
    {
        var entry = line.Entry;
        var parts = new List<string>();
        AddField(parts, "情境", entry.Context);
        AddField(parts, "表演", entry.Direction);
        AddField(parts, "读音", entry.Pronunciation);
        AddField(parts, "音效/环境", entry.SoundContext);
        if (entry.LimitSeconds is { } limit)
        {
            parts.Add($"时长上限：{FormatSeconds(limit)} 秒");
        }

        AddField(parts, "备注", entry.Notes);
        return string.Join(" ｜ ", parts);
    }

    private static void AddField(List<string> parts, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            parts.Add($"{label}：{value.Trim()}");
        }
    }

    private static string LocationText(ProjectTextRow row)
    {
        var parts = new List<string>();
        var chapter = string.IsNullOrWhiteSpace(row.ChapterName) ? row.ChapterCode : row.ChapterName;
        if (!string.IsNullOrWhiteSpace(chapter))
        {
            parts.Add(chapter.Trim());
        }

        parts.Add(StorySectionDisplay.FormatName(row.Section));
        if (!string.IsNullOrWhiteSpace(row.RowName))
        {
            parts.Add($"行 {row.RowName.Trim()}");
        }

        return string.Join(" · ", parts);
    }

    private string SpeakerLabel(string? speaker)
    {
        var raw = (speaker ?? string.Empty).Trim();
        if (raw.Length == 0)
        {
            return UnmarkedSpeakerLabel;
        }

        var display = _resolveSpeakerDisplayName?.Invoke(raw);
        return string.IsNullOrWhiteSpace(display) ? raw : display.Trim();
    }

    /// <summary>核对基准没有记录说话人时保持空白，不能显示成“未标注说话人”。</summary>
    private string ReferenceSpeakerLabel(string? referenceSpeaker) =>
        string.IsNullOrWhiteSpace(referenceSpeaker) ? string.Empty : SpeakerLabel(referenceSpeaker);

    /// <summary>
    /// 角色分组键：能对上角色卡的，代号和中文名都归到同一个角色；对不上的按写入值归组。
    /// 显示名另走 <see cref="SpeakerLabel"/>，入库的核对基准仍存剧情里的原始说话人值。
    /// </summary>
    private string SpeakerRoleKey(string? speaker)
    {
        var normalized = StorySpeakerService.NormalizeKey(speaker);
        if (normalized.Length == 0)
        {
            return string.Empty;
        }

        var canonical = _resolveSpeakerKey?.Invoke(normalized);
        return string.IsNullOrWhiteSpace(canonical)
            ? normalized
            : StorySpeakerService.NormalizeKey(canonical);
    }

    private static string FormatSeconds(double value) =>
        value.ToString("0.###", CultureInfo.InvariantCulture);

    private EffectiveStatus GetEffectiveStatus(ScriptLine line)
    {
        var entry = line.Entry;
        if (!entry.IncludeInScript)
        {
            return EffectiveStatus.NotIncluded;
        }

        var verification = VoiceScriptVerifications.Normalize(entry.Verification);
        if (verification == VoiceScriptVerifications.Unchecked)
        {
            return EffectiveStatus.Unchecked;
        }

        if (!string.Equals(entry.ReferenceText ?? string.Empty, line.ScriptText, StringComparison.Ordinal) ||
            !string.Equals(entry.ReferenceSpeaker ?? string.Empty, line.Row.Speaker ?? string.Empty, StringComparison.Ordinal))
        {
            return EffectiveStatus.NeedsRecheck;
        }

        return verification == VoiceScriptVerifications.Differs
            ? EffectiveStatus.Differs
            : EffectiveStatus.Match;
    }

    private static string StatusLabel(EffectiveStatus status) =>
        status switch
        {
            EffectiveStatus.NotIncluded => "未纳入",
            EffectiveStatus.Unchecked => "未核对",
            EffectiveStatus.Match => "一致",
            EffectiveStatus.Differs => "有差异",
            EffectiveStatus.NeedsRecheck => "需重新核对",
            _ => "未核对"
        };

    private StatusFilter GetSelectedStatusFilter() =>
        StatusFilterBox.SelectedIndex switch
        {
            1 => StatusFilter.Unchecked,
            2 => StatusFilter.Match,
            3 => StatusFilter.Differs,
            4 => StatusFilter.NeedsRecheck,
            _ => StatusFilter.All
        };

    private static bool MatchesStatusFilter(EffectiveStatus status, StatusFilter filter) =>
        filter switch
        {
            StatusFilter.Unchecked => status == EffectiveStatus.Unchecked,
            StatusFilter.Match => status == EffectiveStatus.Match,
            StatusFilter.Differs => status == EffectiveStatus.Differs,
            StatusFilter.NeedsRecheck => status == EffectiveStatus.NeedsRecheck,
            _ => true
        };

    private bool MatchesSearch(ScriptLine line, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }

        static bool Contains(string? value, string query) =>
            !string.IsNullOrEmpty(value) &&
            value.Contains(query, StringComparison.OrdinalIgnoreCase);

        var row = line.Row;
        var entry = line.Entry;
        return Contains(row.Id, query) ||
               Contains(row.RowName, query) ||
               Contains(row.Speaker, query) ||
               Contains(SpeakerLabel(row.Speaker), query) ||
               Contains(row.Text, query) ||
               Contains(line.ScriptText, query) ||
               Contains(entry.Context, query) ||
               Contains(entry.Direction, query) ||
               Contains(entry.Pronunciation, query) ||
               Contains(entry.SoundContext, query) ||
               Contains(entry.Notes, query) ||
               Contains(entry.AsRecordedText, query) ||
               Contains(entry.VerificationNote, query);
    }

    private void LoadDetailForCard(VoiceScriptCardItem? card)
    {
        if (card is null || !_lineByRowId.TryGetValue(card.RowId, out var line))
        {
            ClearDetail();
            return;
        }

        _selectedCard = card;
        _selectedLine = line;
        _isDirty = false;

        var row = line.Row;
        var entry = line.Entry;
        _isLoadingDetail = true;
        try
        {
            DetailHeadingText.Text = $"{SpeakerLabel(row.Speaker)} · {LocationText(row)}";
            DetailLineIdText.Text = $"稳定行 ID：{row.Id}";
            DetailScriptText.Text = line.ScriptText;

            var showSource = !string.Equals(line.ScriptText, row.Text, StringComparison.Ordinal);
            DetailSourceHeader.Visibility = showSource ? Visibility.Visible : Visibility.Collapsed;
            DetailSourceText.Visibility = showSource ? Visibility.Visible : Visibility.Collapsed;
            DetailSourceText.Text = showSource ? row.Text : string.Empty;

            DetailTranslationWarning.Visibility = line.IsTranslationMissing
                ? Visibility.Visible
                : Visibility.Collapsed;

            IncludeInScriptCheckBox.IsChecked = entry.IncludeInScript;
            ContextBox.Text = entry.Context ?? string.Empty;
            DirectionBox.Text = entry.Direction ?? string.Empty;
            PronunciationBox.Text = entry.Pronunciation ?? string.Empty;
            SoundContextBox.Text = entry.SoundContext ?? string.Empty;
            NotesBox.Text = entry.Notes ?? string.Empty;
            LimitSecondsBox.Value = entry.LimitSeconds ?? double.NaN;
            AsRecordedBox.Text = entry.AsRecordedText ?? string.Empty;
            VerificationNoteBox.Text = entry.VerificationNote ?? string.Empty;
            VerificationBox.SelectedIndex = VerificationIndex(entry.Verification);

            var stale = GetEffectiveStatus(line) == EffectiveStatus.NeedsRecheck;
            var hasReference = stale && !string.IsNullOrWhiteSpace(entry.ReferenceText);
            CheckedInfoText.Text = BuildCheckedInfo(entry);
            StaleWarningText.Visibility = stale ? Visibility.Visible : Visibility.Collapsed;
            StaleReferenceHeader.Visibility = hasReference ? Visibility.Visible : Visibility.Collapsed;
            StaleReferenceText.Visibility = hasReference ? Visibility.Visible : Visibility.Collapsed;
            StaleReferenceText.Text = hasReference ? entry.ReferenceText : string.Empty;
            ReverifyButton.Visibility = stale ? Visibility.Visible : Visibility.Collapsed;
            SaveLineButton.IsEnabled = true;

            DetailPlaceholder.Visibility = Visibility.Collapsed;
            DetailScroller.Visibility = Visibility.Visible;
            DetailScroller.ChangeView(null, 0, null, true);
        }
        finally
        {
            _isLoadingDetail = false;
        }
    }

    private void ClearDetail()
    {
        _selectedCard = null;
        _selectedLine = null;
        _isDirty = false;
        SaveLineButton.IsEnabled = false;
        ReverifyButton.Visibility = Visibility.Collapsed;
        DetailScroller.Visibility = Visibility.Collapsed;
        DetailPlaceholder.Visibility = Visibility.Visible;
    }

    private static int VerificationIndex(string? verification) =>
        VoiceScriptVerifications.Normalize(verification) switch
        {
            VoiceScriptVerifications.Match => 1,
            VoiceScriptVerifications.Differs => 2,
            _ => 0
        };

    private static string BuildCheckedInfo(VoiceScriptEntry entry)
    {
        var parts = new List<string>();
        if (entry.CheckedAt is { } checkedAt)
        {
            parts.Add($"上次核对：{checkedAt.ToLocalTime():yyyy-MM-dd HH:mm}");
        }

        if (!string.IsNullOrWhiteSpace(entry.CheckedBy))
        {
            parts.Add(entry.CheckedBy);
        }

        return string.Join(" · ", parts);
    }

    private List<string> BuildLanguageOptions()
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var language in _settings.Languages ?? [])
        {
            if (string.IsNullOrWhiteSpace(language) || !seen.Add(language))
            {
                continue;
            }

            result.Add(language);
        }

        if (result.Count == 0)
        {
            result.Add(VoiceTrackSettings.DefaultLanguage);
        }

        return result;
    }

    private string ResolveInitialLanguage()
    {
        var active = _settings.GetActiveLanguage();
        return _languageOptions.FirstOrDefault(language =>
                   string.Equals(language, active, StringComparison.OrdinalIgnoreCase))
               ?? _languageOptions[0];
    }

    private List<OptionItem> BuildChapterOptions()
    {
        var result = new List<OptionItem>
        {
            new() { Label = AllChaptersLabel, IsAll = true }
        };

        foreach (var chapter in _chapters)
        {
            if (string.IsNullOrWhiteSpace(chapter.Code))
            {
                continue;
            }

            var label = string.IsNullOrWhiteSpace(chapter.Name) ? chapter.Code : chapter.Name;
            result.Add(new OptionItem
            {
                Label = label,
                Value = chapter.Code
            });
        }

        return result;
    }

    private List<OptionItem> BuildRoleOptions()
    {
        var result = new List<OptionItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hasUnmarked = false;

        foreach (var row in _rows)
        {
            if (string.IsNullOrWhiteSpace(row.Speaker))
            {
                hasUnmarked = true;
                continue;
            }

            var roleKey = SpeakerRoleKey(row.Speaker);
            if (roleKey.Length == 0)
            {
                hasUnmarked = true;
                continue;
            }

            if (!seen.Add(roleKey))
            {
                continue;
            }

            result.Add(new OptionItem
            {
                Label = SpeakerLabel(row.Speaker),
                Value = roleKey
            });
        }

        if (hasUnmarked)
        {
            result.Add(new OptionItem
            {
                Label = UnmarkedSpeakerLabel,
                Value = string.Empty,
                IsUnmarkedSpeaker = true
            });
        }

        return result;
    }

    private void BuildLinesForCurrentLanguage()
    {
        var lines = new List<ScriptLine>(_rows.Count);
        var byRowId = new Dictionary<string, ScriptLine>(StringComparer.OrdinalIgnoreCase);
        var localizations = GetLocalizationMapForLanguage(_language);
        var isSourceLanguage = string.Equals(_language, _sourceLanguage, StringComparison.OrdinalIgnoreCase);

        foreach (var row in _rows)
        {
            var scriptText = row.Text ?? string.Empty;
            var translationMissing = false;
            if (!isSourceLanguage)
            {
                if (localizations is not null &&
                    localizations.TryGetValue(row.Id, out var translated) &&
                    !string.IsNullOrWhiteSpace(translated))
                {
                    scriptText = translated;
                }
                else
                {
                    translationMissing = true;
                }
            }

            var entry = _document.FindEntry(row.Id, _language) ?? new VoiceScriptEntry();
            var line = new ScriptLine
            {
                Row = row,
                Language = _language,
                ScriptText = scriptText,
                IsTranslationMissing = translationMissing,
                Entry = entry
            };
            lines.Add(line);
            byRowId[row.Id] = line;
        }

        _allLines = lines;
        _lineByRowId = byRowId;
    }

    private Dictionary<string, string>? GetLocalizationMapForLanguage(string language)
    {
        if (_localization?.Languages is not { } languages)
        {
            return null;
        }

        foreach (var pair in languages)
        {
            if (string.Equals(pair.Key, language, StringComparison.OrdinalIgnoreCase))
            {
                return pair.Value;
            }
        }

        return null;
    }

    private OptionItem? GetSelectedRoleOption() => RoleBox.SelectedItem as OptionItem;

    private void ApplyViewControls()
    {
        var isRoleView = _viewMode == ScriptViewMode.Role;
        RoleBox.Visibility = isRoleView ? Visibility.Visible : Visibility.Collapsed;
        RoleExportButton.Visibility = isRoleView ? Visibility.Visible : Visibility.Collapsed;
        ExportMenuButton.Visibility = isRoleView ? Visibility.Collapsed : Visibility.Visible;
        UpdateRoleExportAvailability();
    }

    private void UpdateRoleExportAvailability()
    {
        RoleExportButton.IsEnabled =
            _viewMode == ScriptViewMode.Role && GetSelectedRoleOption() is not null;
    }
}
