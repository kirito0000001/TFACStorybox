using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using GalExcleTools.Services;
using GalExcleTools.Views;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;

namespace GalExcleTools.Controls;

public sealed partial class TextTablePage
{
    // ---------------- 语音标识 / 查账 ----------------

    /// <summary>这一行在语音映射里的键（和语音页 / TODO 备注同一套口径）。</summary>
    private static string RowIdFor(TextTableRow row) =>
        string.IsNullOrWhiteSpace(row.StableRowId)
            ? string.Empty
            : ProjectTextDataService.BuildStableTextRowId(row.ChapterCode, row.StableRowId);

    /// <summary>
    /// 标识语种下这一句有没有语音。
    ///
    /// 判据走 <see cref="VoiceCoverageService"/>：映射里有这一行 **且** 文件还在
    ///（和语音页的「已设置语音」同一口径）。标识关掉时一律 false ——
    /// 关掉是"不显示 ✅"，不是"没有语音"。
    /// </summary>
    private bool HasVoice(TextTableRow row)
    {
        if (_voiceIndicator is not { } voiceIndicator ||
            _voiceLanguage is not { } voiceLanguage ||
            string.IsNullOrWhiteSpace(row.Text))
        {
            return false;
        }

        var rowId = RowIdFor(row);
        return rowId.Length > 0 &&
            VoiceCoverageService.HasVoice(voiceIndicator.Map, voiceLanguage, rowId, voiceIndicator.FileExists);
    }

    /// <summary>
    /// 重建「语音标识」菜单：关闭 / 各语种 / 两项标注。
    ///
    /// MenuFlyout 没有单选组的原生支持，用 ToggleMenuFlyoutItem 的勾选状态
    /// 表达"现在看的是哪个语种、哪一项标注"；每次选择后重建一次。
    /// </summary>
    private void BuildVoiceIndicatorMenu()
    {
        var flyout = new MenuFlyout();

        var off = new MenuFlyoutItem
        {
            Text = "关闭标识",
            IsEnabled = _voiceLanguage is not null
        };
        off.Click += (_, _) => SetVoiceIndicator(null);
        flyout.Items.Add(off);
        flyout.Items.Add(new MenuFlyoutSeparator());

        if (_voiceIndicator is null || _voiceIndicator.Languages.Count == 0)
        {
            flyout.Items.Add(new MenuFlyoutItem
            {
                Text = "这个项目还没有配语种",
                IsEnabled = false
            });
            VoiceIndicatorButton.Flyout = flyout;
            return;
        }

        foreach (var language in _voiceIndicator.Languages)
        {
            var captured = language;
            var item = new ToggleMenuFlyoutItem
            {
                Text = $"显示「{language}」",
                IsChecked = string.Equals(language, _voiceLanguage, StringComparison.OrdinalIgnoreCase)
            };
            item.Click += (_, _) =>
            {
                // 勾上 = 看这个语种；再点一次取消 = 关掉标识。
                SetVoiceIndicator(item.IsChecked ? captured : null);
            };
            flyout.Items.Add(item);
        }

        flyout.Items.Add(new MenuFlyoutSeparator());
        // 「标注」= 只改标记列，**不筛行**（用户 2026-12-12：我要全看）。
        // ⚠️ 只看"该配的"：旁白和没勾『有语音』的角色不标 ——
        // 全标就是整屏红叉（语音页的「缺少设置」就是这个道理）。
        flyout.Items.Add(BuildVoiceMarkItem(
            "标注未配",
            VoiceMarkScope.Missing,
            "只标本章勾了『有语音』的角色台词；旁白和没勾的角色不算。表格不筛。"));
        flyout.Items.Add(BuildVoiceMarkItem(
            "标注语种缺失",
            VoiceMarkScope.LanguageMissing,
            "给「别的语种配过、当前语种没配」的行打 ❌；表格不筛，所有行都在。补对仗用。"));

        VoiceIndicatorButton.Flyout = flyout;
    }

    private ToggleMenuFlyoutItem BuildVoiceMarkItem(string text, VoiceMarkScope scope, string tip)
    {
        var item = new ToggleMenuFlyoutItem
        {
            Text = text,
            IsChecked = _voiceMark == scope,
            IsEnabled = _voiceLanguage is not null
        };
        ToolTipService.SetToolTip(
            item,
            _voiceLanguage is null ? "先在上面选一个语种。" : $"{tip}（当前语种：{_voiceLanguage}）");
        item.Click += (_, _) => SetVoiceMark(item.IsChecked ? scope : VoiceMarkScope.None);
        return item;
    }

    /// <summary>切换标识语种（null = 关闭）。</summary>
    private void SetVoiceIndicator(string? language)
    {
        _voiceLanguage = language;
        if (language is null)
        {
            _voiceMark = VoiceMarkScope.None;
        }

        // 换语种 = 「别的语种配过」的集合整个失效。
        _rowsVoicedInOtherLanguages = null;
        UpdateVoiceIndicatorButton();
        BuildVoiceIndicatorMenu();

        // 标注只改标记列：表格行、滚动位置、选中都不动（用户 2026-12-12：我要全看）。
        RefreshVoiceMarkers();
    }

    /// <summary>切换标注范围（只改标记列，不筛行）。</summary>
    private void SetVoiceMark(VoiceMarkScope scope)
    {
        _voiceMark = _voiceLanguage is null ? VoiceMarkScope.None : scope;
        BuildVoiceIndicatorMenu();
        RefreshVoiceMarkers();
    }

    private void UpdateVoiceIndicatorButton()
    {
        VoiceIndicatorText.Text = _voiceLanguage is null ? "语音标识" : $"语音标识：{_voiceLanguage}";
    }

    /// <summary>
    /// 这一句"应该配音"吗：说话人在本章勾了『有语音』。
    ///
    /// 旁白（空的 TalkChar）和没勾的角色一律 false —— 语音页「缺少设置」就是这个口径，
    /// 文本分区直接复用，不然"未配"会把旁白全算进来。
    /// </summary>
    private bool IsVoiceExpected(TextTableRow row)
    {
        if (_voiceIndicator?.IsSpeakerVoiced is not { } isSpeakerVoiced)
        {
            return false;
        }

        var speakerKey = StorySpeakerService.NormalizeKey(row.Speaker);
        return speakerKey.Length > 0 && isSpeakerVoiced(row.ChapterCode, speakerKey);
    }

    /// <summary>
    /// 只重刷「标记」列（开标识 / 换语种 / 切标注时用）。
    ///
    /// 【为什么不重铺整表】标注从来不筛行，表格内容没变；标记只是格子里的字，
    /// 已经在场的视觉直接改 Text 就够 —— 滚动位置、选中、编辑状态都不动。
    /// </summary>
    private void RefreshVoiceMarkers()
    {
        foreach (var row in _displayRows)
        {
            if (_visuals.TryGetValue(row.Key, out var visual))
            {
                visual.MarkerBlock.Text = TextTableRowFactory.BuildMarkerText(
                    row,
                    HasVoice(row),
                    ShouldMarkMissing(row));
                if (row.HasIssues && TextTableRowFactory.CautionBrush is { } issueBrush)
                {
                    visual.MarkerBlock.Foreground = issueBrush;
                }
                else if (!row.HasIssues)
                {
                    visual.MarkerBlock.ClearValue(TextBlock.ForegroundProperty);
                }
            }
        }

        UpdateStats();
    }

    /// <summary>
    /// 这一行要不要打 ❌。
    ///
    /// 空正文的行一律不标（语音页也不收它们）；「标注语种缺失」只在
    /// "别的语种配过、当前语种没有"时标 —— 判据和语音页共用一份。
    /// </summary>
    private bool ShouldMarkMissing(TextTableRow row)
    {
        if (_voiceLanguage is not { } voiceLanguage ||
            _voiceIndicator is not { } voiceIndicator ||
            _voiceMark == VoiceMarkScope.None ||
            string.IsNullOrWhiteSpace(row.Text) ||
            HasVoice(row))
        {
            return false;
        }

        if (_voiceMark == VoiceMarkScope.Missing)
        {
            // ⚠️ 只标"该配的"：旁白和没勾『有语音』的角色不标。
            // 全标的话一章 366 行里 278 行旁白都是红叉（用户 2026-12-12 报）。
            return IsVoiceExpected(row);
        }

        var rowId = RowIdFor(row);
        if (rowId.Length == 0)
        {
            return false;
        }

        // 「别的语种配过」的集合按需构建一次，换语种 / 设置完语音才失效。
        _rowsVoicedInOtherLanguages ??=
            VoiceCoverageService.CollectRowsVoicedInOtherLanguages(
                voiceIndicator.Map,
                voiceLanguage,
                voiceIndicator.FileExists);

        return _rowsVoicedInOtherLanguages.Contains(rowId);
    }

    /// <summary>当前语音标识看的是哪个语种；null = 标识关闭。宿主用它决定「设置语音」写进哪一套。</summary>
    internal string? VoiceIndicatorLanguage => _voiceLanguage;

    /// <summary>
    /// 宿主在「设置语音」之后调：映射 / 文件变了，✅ / ❌ 和统计跟着更新。
    /// 只刷标记列 —— 标注从来不筛行，表格内容不受影响。
    /// </summary>
    internal void RefreshVoiceState()
    {
        _rowsVoicedInOtherLanguages = null;
        RefreshVoiceMarkers();
    }

    /// <summary>
    /// 宿主在「按子菜单选定的语种设置完语音」之后调：标识开着就切到那个语种，
    /// 刚设置的这一行立刻能看到 ✅；标识关着不动 —— 它默认关闭，不擅自打开。
    /// </summary>
    internal void ShowVoiceIndicatorLanguage(string language)
    {
        if (_voiceLanguage is null ||
            string.IsNullOrWhiteSpace(language) ||
            string.Equals(_voiceLanguage, language, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        SetVoiceIndicator(language);
    }
}
