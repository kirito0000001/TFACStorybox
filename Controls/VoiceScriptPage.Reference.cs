using System;
using System.Collections.Generic;
using System.Linq;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools.Controls;

public sealed partial class VoiceScriptPage
{
    private sealed class RoleStatAccumulator
    {
        public string RoleKey { get; init; } = string.Empty;

        public string Label { get; set; } = string.Empty;

        public int Order { get; set; }

        public List<string> Chapters { get; } = [];

        public HashSet<string> ChapterSet { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> Sections { get; } = new(StringComparer.Ordinal);

        public int LineCount { get; set; }

        public int CharacterCount { get; set; }

        public int MappedCount { get; set; }

        public int UnmappedCount { get; set; }

        public int MissingFileCount { get; set; }

        public double AudioDurationSeconds { get; set; }
    }

    private sealed class RoleStatRow
    {
        public string RoleKey { get; init; } = string.Empty;

        public string Label { get; init; } = string.Empty;

        public int ChapterCount { get; init; }

        public string ChapterNames { get; init; } = string.Empty;

        public int SectionCount { get; init; }

        public int LineCount { get; init; }

        public int CharacterCount { get; init; }

        public int MappedCount { get; init; }

        public int UnmappedCount { get; init; }

        public int MissingFileCount { get; init; }

        public double AudioDurationSeconds { get; init; }
    }

    private VoiceScriptCardItem? _selectedCastCard;
    private string? _selectedCastRoleKey;
    private VoiceScriptCardItem? _selectedAppendixCard;
    private string? _selectedAppendixId;

    // ---------------- 声源 / 授权登记 ----------------

    private static string GetCastRoleKey(OptionItem role) =>
        role.IsUnmarkedSpeaker
            ? UnmarkedCastRoleKey
            : role.Value ?? string.Empty;

    private void RefreshCastView(string? preferredRoleKey, bool selectFirstIfMissing)
    {
        if (!_isReady)
        {
            return;
        }

        var cards = new List<VoiceScriptCardItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var role in _roleOptions)
        {
            var roleKey = GetCastRoleKey(role);
            if (roleKey.Length == 0 || !seen.Add(roleKey))
            {
                continue;
            }

            cards.Add(BuildCastCard(role.Label, roleKey, isOrphan: false));
        }

        if (_document.Cast.TryGetValue(_language, out var castByRole) && castByRole is not null)
        {
            var orphans = castByRole.Keys
                .Where(roleKey => !seen.Contains(roleKey))
                .OrderBy(roleKey => roleKey, StringComparer.OrdinalIgnoreCase);
            foreach (var roleKey in orphans)
            {
                seen.Add(roleKey);
                var label = string.Equals(roleKey, UnmarkedCastRoleKey, StringComparison.OrdinalIgnoreCase)
                    ? UnmarkedSpeakerLabel
                    : roleKey;
                cards.Add(BuildCastCard(label, roleKey, isOrphan: true));
            }
        }

        VoiceScriptCardItem? target = null;
        if (!string.IsNullOrWhiteSpace(preferredRoleKey))
        {
            target = cards.FirstOrDefault(card =>
                string.Equals(card.RowId, preferredRoleKey, StringComparison.OrdinalIgnoreCase));
        }

        if (target is null && selectFirstIfMissing && cards.Count > 0)
        {
            target = cards[0];
        }

        _isUpdatingUi = true;
        try
        {
            CastList.ItemsSource = cards;
            CastList.SelectedItem = target;
            _selectedCastCard = target;
        }
        finally
        {
            _isUpdatingUi = false;
        }

        CastEmptyHintText.Visibility = cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var registered = cards.Count(card => _document.FindCastEntry(_language, card.RowId) is not null);
        SummaryText.Text =
            $"声源与授权 · 语种：{_language} · 已登记 {registered} / {cards.Count} 个角色";
        LoadCastDetailForCard(target);
    }

    private VoiceScriptCardItem BuildCastCard(string roleLabel, string roleKey, bool isOrphan)
    {
        var entry = _document.FindCastEntry(_language, roleKey);
        var metaParts = new List<string>();
        if (isOrphan)
        {
            metaParts.Add("当前剧情未出现");
        }

        metaParts.Add(entry is null
            ? "未登记"
            : $"声源：{VoiceScriptSourceTypes.Label(entry.SourceType)}");

        string secondary;
        string tertiary;
        if (entry is null)
        {
            secondary = "尚未登记演员 / 供应商";
            tertiary = string.Empty;
        }
        else
        {
            var secondaryParts = new List<string>();
            AddField(secondaryParts, "演员", entry.Performer);
            AddField(secondaryParts, "供应商", entry.Provider);
            secondary = secondaryParts.Count > 0
                ? string.Join(" ｜ ", secondaryParts)
                : "未填演员 / 供应商";

            var tertiaryParts = new List<string>();
            AddField(tertiaryParts, "授权", entry.Authorization);
            AddField(tertiaryParts, "日期", entry.RecordedOn);
            tertiary = string.Join(" ｜ ", tertiaryParts);
        }

        return new VoiceScriptCardItem
        {
            RowId = roleKey,
            MetaText = string.Join(" · ", metaParts),
            PrimaryText = roleLabel,
            SecondaryText = secondary,
            TertiaryText = tertiary
        };
    }

    private void CastList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isReady || _isUpdatingUi)
        {
            return;
        }

        var newCard = CastList.SelectedItem as VoiceScriptCardItem;
        if (_isDirty)
        {
            var oldCard = _selectedCastCard;
            if (!TryCommitCastAndSave())
            {
                _isUpdatingUi = true;
                try
                {
                    CastList.SelectedItem = oldCard;
                }
                finally
                {
                    _isUpdatingUi = false;
                }

                return;
            }

            RefreshCastView(newCard?.RowId, selectFirstIfMissing: newCard is not null);
            return;
        }

        LoadCastDetailForCard(newCard);
    }

    private void LoadCastDetailForCard(VoiceScriptCardItem? card)
    {
        if (card is null || string.IsNullOrWhiteSpace(card.RowId))
        {
            ClearCastDetail();
            return;
        }

        _selectedCastCard = card;
        _selectedCastRoleKey = card.RowId;
        var saved = _document.FindCastEntry(_language, card.RowId);
        var entry = saved ?? new VoiceScriptCastEntry();
        _isLoadingDetail = true;
        try
        {
            CastHeadingText.Text = $"{card.PrimaryText} · {_language}";
            CastRoleKeyText.Text = string.Equals(
                card.RowId,
                UnmarkedCastRoleKey,
                StringComparison.OrdinalIgnoreCase)
                ? "角色：未标注说话人"
                : $"角色键：{card.RowId}";
            CastRegistrationHintText.Text = saved is null
                ? "尚未登记。补齐来源、演员或供应商后点“保存本角色”。"
                : "已登记；修改后点“保存本角色”。把来源设为未知并清空其余字段保存，会移除登记。";
            CastSourceTypeBox.SelectedIndex = SourceTypeIndex(entry.SourceType);
            CastPerformerBox.Text = entry.Performer ?? string.Empty;
            CastProviderBox.Text = entry.Provider ?? string.Empty;
            CastRecordedOnBox.Text = entry.RecordedOn ?? string.Empty;
            CastAuthorizationBox.Text = entry.Authorization ?? string.Empty;
            CastNotesBox.Text = entry.Notes ?? string.Empty;
            CastSaveButton.IsEnabled = true;
            CastDetailPlaceholder.Visibility = Visibility.Collapsed;
            CastScroller.Visibility = Visibility.Visible;
            CastScroller.ChangeView(null, 0, null, true);
        }
        finally
        {
            _isLoadingDetail = false;
            _isDirty = false;
        }
    }

    private void ClearCastDetail()
    {
        _selectedCastCard = null;
        _selectedCastRoleKey = null;
        _isDirty = false;
        CastSaveButton.IsEnabled = false;
        CastScroller.Visibility = Visibility.Collapsed;
        CastDetailPlaceholder.Visibility = Visibility.Visible;
    }

    private void CastTextBox_TextChanged(object sender, TextChangedEventArgs e) =>
        MarkDirtyUnlessLoading();

    private void CastSourceTypeBox_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        MarkDirtyUnlessLoading();

    private void CastSaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isReady || !TryCommitCastAndSave())
        {
            return;
        }

        RefreshCastView(_selectedCastRoleKey, selectFirstIfMissing: true);
    }

    private bool TryCommitCastAndSave()
    {
        if (!_isDirty)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(_selectedCastRoleKey))
        {
            _isDirty = false;
            return true;
        }

        var entry = _document.GetOrAddCastEntry(_language, _selectedCastRoleKey);
        entry.SourceType = ReadCastSourceType();
        entry.Performer = ReadText(CastPerformerBox);
        entry.Provider = ReadText(CastProviderBox);
        entry.RecordedOn = ReadText(CastRecordedOnBox);
        entry.Authorization = ReadText(CastAuthorizationBox);
        entry.Notes = ReadText(CastNotesBox);
        return SaveDocumentWithFeedback();
    }

    private static int SourceTypeIndex(string? value) =>
        VoiceScriptSourceTypes.Normalize(value) switch
        {
            VoiceScriptSourceTypes.Human => 1,
            VoiceScriptSourceTypes.Ai => 2,
            _ => 0
        };

    private string ReadCastSourceType() =>
        CastSourceTypeBox.SelectedIndex switch
        {
            1 => VoiceScriptSourceTypes.Human,
            2 => VoiceScriptSourceTypes.Ai,
            _ => VoiceScriptSourceTypes.Unknown
        };

    // ---------------- 读音 / 称谓附录 ----------------

    private void RefreshAppendixView(string? preferredEntryId, bool selectFirstIfMissing)
    {
        if (!_isReady)
        {
            return;
        }

        var entries = _document.GetAppendixEntries(_language);
        var cards = new List<VoiceScriptCardItem>(entries.Count);
        foreach (var entry in entries)
        {
            cards.Add(new VoiceScriptCardItem
            {
                RowId = entry.Id,
                MetaText = VoiceScriptAppendixKinds.Label(entry.Kind),
                PrimaryText = string.IsNullOrWhiteSpace(entry.Term) ? "（未命名条目）" : entry.Term,
                SecondaryText = entry.Reading ?? string.Empty,
                TertiaryText = entry.Note ?? string.Empty
            });
        }

        VoiceScriptCardItem? target = null;
        if (!string.IsNullOrWhiteSpace(preferredEntryId))
        {
            target = cards.FirstOrDefault(card =>
                string.Equals(card.RowId, preferredEntryId, StringComparison.Ordinal));
        }

        if (target is null && selectFirstIfMissing && cards.Count > 0)
        {
            target = cards[0];
        }

        _isUpdatingUi = true;
        try
        {
            AppendixList.ItemsSource = cards;
            AppendixList.SelectedItem = target;
            _selectedAppendixCard = target;
        }
        finally
        {
            _isUpdatingUi = false;
        }

        AppendixEmptyHintText.Visibility = cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SummaryText.Text = $"读音 / 称谓附录 · 语种：{_language} · {cards.Count} 条";
        LoadAppendixDetailForCard(target);
    }

    private void AppendixList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isReady || _isUpdatingUi)
        {
            return;
        }

        var newCard = AppendixList.SelectedItem as VoiceScriptCardItem;
        if (_isDirty)
        {
            var oldCard = _selectedAppendixCard;
            if (!TryCommitAppendixAndSave())
            {
                _isUpdatingUi = true;
                try
                {
                    AppendixList.SelectedItem = oldCard;
                }
                finally
                {
                    _isUpdatingUi = false;
                }

                return;
            }

            RefreshAppendixView(newCard?.RowId, selectFirstIfMissing: newCard is not null);
            return;
        }

        LoadAppendixDetailForCard(newCard);
    }

    private void LoadAppendixDetailForCard(VoiceScriptCardItem? card)
    {
        if (card is null || string.IsNullOrWhiteSpace(card.RowId))
        {
            ClearAppendixDetail();
            return;
        }

        var entry = _document.GetAppendixEntries(_language).FirstOrDefault(item =>
            string.Equals(item.Id, card.RowId, StringComparison.Ordinal));
        if (entry is null)
        {
            ClearAppendixDetail();
            return;
        }

        _selectedAppendixCard = card;
        _selectedAppendixId = entry.Id;
        _isLoadingDetail = true;
        try
        {
            AppendixHeadingText.Text = $"附录条目 · {_language}";
            AppendixKindBox.SelectedIndex = AppendixKindIndex(entry.Kind);
            AppendixTermBox.Text = entry.Term ?? string.Empty;
            AppendixReadingBox.Text = entry.Reading ?? string.Empty;
            AppendixNoteBox.Text = entry.Note ?? string.Empty;
            AppendixSaveButton.IsEnabled = true;
            AppendixDeleteButton.IsEnabled = true;
            AppendixDetailPlaceholder.Visibility = Visibility.Collapsed;
            AppendixScroller.Visibility = Visibility.Visible;
            AppendixScroller.ChangeView(null, 0, null, true);
        }
        finally
        {
            _isLoadingDetail = false;
            _isDirty = false;
        }
    }

    private void ClearAppendixDetail()
    {
        _selectedAppendixCard = null;
        _selectedAppendixId = null;
        _isDirty = false;
        AppendixSaveButton.IsEnabled = false;
        AppendixDeleteButton.IsEnabled = false;
        AppendixScroller.Visibility = Visibility.Collapsed;
        AppendixDetailPlaceholder.Visibility = Visibility.Visible;
    }

    private void AppendixAddButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isReady || !TryCommitAppendixAndSave())
        {
            return;
        }

        var entry = new VoiceScriptAppendixEntry
        {
            Id = Guid.NewGuid().ToString("N"),
            Kind = VoiceScriptAppendixKinds.Pronunciation
        };
        _document.GetOrAddAppendixEntries(_language).Add(entry);
        RefreshAppendixView(entry.Id, selectFirstIfMissing: true);
    }

    private void AppendixTextBox_TextChanged(object sender, TextChangedEventArgs e) =>
        MarkDirtyUnlessLoading();

    private void AppendixKindBox_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        MarkDirtyUnlessLoading();

    private void AppendixSaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isReady || !TryCommitAppendixAndSave())
        {
            return;
        }

        RefreshAppendixView(_selectedAppendixId, selectFirstIfMissing: true);
    }

    private async void AppendixDeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isReady || string.IsNullOrWhiteSpace(_selectedAppendixId))
        {
            return;
        }

        var entries = _document.GetOrAddAppendixEntries(_language);
        var entry = entries.FirstOrDefault(item =>
            string.Equals(item.Id, _selectedAppendixId, StringComparison.Ordinal));
        if (entry is null)
        {
            return;
        }

        var term = string.IsNullOrWhiteSpace(entry.Term) ? "这条附录" : $"「{entry.Term}」";
        if (!await ToolboxDialog.ConfirmAsync(
                XamlRoot,
                "删除附录条目",
                $"删除{term}？删除会立即保存。",
                "删除",
                "取消"))
        {
            return;
        }

        var index = entries.IndexOf(entry);
        entries.RemoveAt(index);
        if (!SaveDocumentWithFeedback())
        {
            var current = _document.GetOrAddAppendixEntries(_language);
            if (!current.Any(item => string.Equals(item.Id, entry.Id, StringComparison.Ordinal)))
            {
                current.Insert(Math.Min(index, current.Count), entry);
            }

            return;
        }

        _selectedAppendixCard = null;
        _selectedAppendixId = null;
        RefreshAppendixView(null, selectFirstIfMissing: true);
        TipToast.Show(TipToastSeverity.Success, "已删除附录条目", term, owner: this);
    }

    private bool TryCommitAppendixAndSave()
    {
        if (!_isDirty)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(_selectedAppendixId))
        {
            _isDirty = false;
            return true;
        }

        var entry = _document.GetAppendixEntries(_language).FirstOrDefault(item =>
            string.Equals(item.Id, _selectedAppendixId, StringComparison.Ordinal));
        if (entry is null)
        {
            _isDirty = false;
            return true;
        }

        entry.Kind = ReadAppendixKind();
        entry.Term = ReadText(AppendixTermBox);
        entry.Reading = ReadText(AppendixReadingBox);
        entry.Note = ReadText(AppendixNoteBox);
        return SaveDocumentWithFeedback();
    }

    private static int AppendixKindIndex(string? kind) =>
        VoiceScriptAppendixKinds.Normalize(kind) == VoiceScriptAppendixKinds.Appellation ? 1 : 0;

    private string ReadAppendixKind() =>
        AppendixKindBox.SelectedIndex == 1
            ? VoiceScriptAppendixKinds.Appellation
            : VoiceScriptAppendixKinds.Pronunciation;

    // ---------------- 香盘表 ----------------

    private List<RoleStatRow> BuildRoleStats()
    {
        var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < _roleOptions.Count; index++)
        {
            var option = _roleOptions[index];
            var roleKey = option.IsUnmarkedSpeaker ? string.Empty : option.Value ?? string.Empty;
            if (!option.IsUnmarkedSpeaker && roleKey.Length == 0)
            {
                continue;
            }

            order.TryAdd(roleKey, index);
            labels.TryAdd(roleKey, option.Label);
        }

        var map = new Dictionary<string, RoleStatAccumulator>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in GetChapterLines(includedOnly: true))
        {
            var roleKey = SpeakerRoleKey(line.Row.Speaker);
            if (!map.TryGetValue(roleKey, out var role))
            {
                role = new RoleStatAccumulator
                {
                    RoleKey = roleKey,
                    Label = labels.TryGetValue(roleKey, out var knownLabel)
                        ? knownLabel
                        : SpeakerLabel(line.Row.Speaker),
                    Order = order.TryGetValue(roleKey, out var knownOrder)
                        ? knownOrder
                        : int.MaxValue
                };
                map[roleKey] = role;
            }

            var chapterName = ChapterLabel(line.Row);
            if (role.ChapterSet.Add(chapterName))
            {
                role.Chapters.Add(chapterName);
            }

            role.Sections.Add($"{line.Row.ChapterCode}\u001f{line.Row.Section}");
            role.LineCount++;
            role.CharacterCount += line.ScriptText.Count(character => !char.IsWhiteSpace(character));
            if (!line.HasAudioMapping)
            {
                role.UnmappedCount++;
            }
            else
            {
                role.MappedCount++;
                if (!line.AudioExists)
                {
                    role.MissingFileCount++;
                }
                else if (GetAudioDurationSeconds(line) is { } seconds)
                {
                    role.AudioDurationSeconds += seconds;
                }
            }
        }

        return map.Values
            .OrderBy(role => role.Order)
            .ThenBy(role => role.Label, StringComparer.CurrentCultureIgnoreCase)
            .Select(role => new RoleStatRow
            {
                RoleKey = role.RoleKey,
                Label = role.Label,
                ChapterCount = role.Chapters.Count,
                ChapterNames = string.Join("、", role.Chapters),
                SectionCount = role.Sections.Count,
                LineCount = role.LineCount,
                CharacterCount = role.CharacterCount,
                MappedCount = role.MappedCount,
                UnmappedCount = role.UnmappedCount,
                MissingFileCount = role.MissingFileCount,
                AudioDurationSeconds = role.AudioDurationSeconds
            })
            .ToList();
    }

    private void RefreshStatsView()
    {
        if (!_isReady)
        {
            return;
        }

        var stats = BuildRoleStats();
        var cards = new List<VoiceScriptCardItem>(stats.Count);
        foreach (var stat in stats)
        {
            var metaParts = new List<string>
            {
                $"{stat.ChapterCount} 章",
                $"{stat.SectionCount} 小节"
            };
            if (stat.UnmappedCount > 0)
            {
                metaParts.Add($"未映射 {stat.UnmappedCount}");
            }

            if (stat.MissingFileCount > 0)
            {
                metaParts.Add($"文件丢失 {stat.MissingFileCount}");
            }

            var foundAudio = stat.MappedCount - stat.MissingFileCount;
            var duration = VoiceLoudnessDisplay.FormatDuration(
                TimeSpan.FromSeconds(stat.AudioDurationSeconds));
            cards.Add(new VoiceScriptCardItem
            {
                RowId = stat.RoleKey,
                MetaText = string.Join(" · ", metaParts),
                PrimaryText = stat.Label,
                SecondaryText =
                    $"{stat.LineCount} 句 · {stat.CharacterCount} 字 · 音频 {foundAudio}/{stat.LineCount} · 总时长 {duration}",
                TertiaryText = string.IsNullOrWhiteSpace(stat.ChapterNames)
                    ? string.Empty
                    : $"出现章节：{stat.ChapterNames}"
            });
        }

        StatsList.ItemsSource = cards;
        StatsEmptyHintText.Visibility = cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var totalLines = stats.Sum(stat => stat.LineCount);
        var totalCharacters = stats.Sum(stat => stat.CharacterCount);
        var totalSeconds = stats.Sum(stat => stat.AudioDurationSeconds);
        SummaryText.Text =
            $"香盘表 · {_language} · {SelectedChapterDisplayLabel()} · " +
            $"{stats.Count} 个角色 / {totalLines} 句 / {totalCharacters} 字 / " +
            $"音频总时长 {VoiceLoudnessDisplay.FormatDuration(TimeSpan.FromSeconds(totalSeconds))}";
    }
}
