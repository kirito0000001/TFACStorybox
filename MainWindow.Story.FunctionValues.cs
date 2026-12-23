using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using GalExcleTools.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        private async Task<string?> BuildStoryFunctionValueAsync(
            FunctionEntry function,
            IReadOnlyList<FunctionEntry>? knownFunctions = null)
        {
            var indicator = function.Indicator.Trim();
            var kind = StoryFunctionService.ResolveKind(function);

            if (kind == FunctionKind.Choice)
            {
                var choiceIndicator = BuildNextStoryChoiceFunctionIndicator();
                var choiceResult = await ShowStoryChoiceEditorAsync(
                    choiceIndicator,
                    StoryBranchService.GetTargetOptions(_storyEditorViewModel.Document));
                if (choiceResult is null)
                {
                    return null;
                }

                SaveChoiceFunctionDefinition(choiceIndicator, choiceResult);
                return choiceIndicator;
            }

            if (kind == FunctionKind.ChapterJump)
            {
                return await ChooseChapterJumpFunctionValueAsync();
            }

            if (kind == FunctionKind.SegmentJump)
            {
                return await ChooseSegmentJumpFunctionValueAsync();
            }

            // 「播放视频」：值 = 视频分类下标（视频有名字，列出来选）。
            if (kind == FunctionKind.AssetIndex && StoryFunctionService.IsVideoFunctionTemplate(function))
            {
                var videoIndex = await ChooseStoryVideoIndexAsync(function.Name);
                return videoIndex is null ? null : $"{indicator}_{videoIndex.Value}";
            }

            // 「播放一次性特殊音效」：值 = Scene_{特殊音效下标}。
            // ⚠️ 必须在"有分支"之前处理：旧数据里这条函数的分支可能是扫描来的 0..6 快照，
            // 先走分支会把新导入的音效挡住（用户 2026-11-24 报的那条）。
            // 只认内置模板本身 —— 自定义的 AssetIndex 函数下标指向什么由用户自己决定。
            if (kind == FunctionKind.AssetIndex && StoryFunctionService.IsSoundEffectFunctionTemplate(function))
            {
                var soundEffectIndex = await ChooseStorySoundEffectIndexAsync(function.Name);
                return soundEffectIndex is null ? null : $"{indicator}_{soundEffectIndex.Value}";
            }

            // 「显示道具」：值 = ItemShow_{道具图下标}（2026-12-05）。
            // 和特殊音效一样，必须在"有分支"之前拦下 —— 这两条本身没有分支，
            // 会一路落到最后那个 `return indicator`，变成只写个 ItemShow 什么都没说。
            if (StoryFunctionService.IsItemShowFunctionTemplate(function))
            {
                // 本句已经指定过道具就预选上，换的时候不用再找一遍。
                var currentItemIndex = -1;
                if (_storyRows.Count > 0)
                {
                    foreach (var existing in StoryFunctionService.SplitFunctionValues(
                                 _storyRows[_currentStoryRowIndex].Get("Custom")))
                    {
                        if (StoryFunctionService.TryParseItemShowIndex(existing, out var parsedItem, indicator))
                        {
                            currentItemIndex = parsedItem;
                            break;
                        }
                    }
                }

                var itemIndex = await ChooseStoryItemIndexAsync(function.Name, currentItemIndex);
                return itemIndex is null ? null : $"{indicator}_{itemIndex.Value}";
            }

            // 「关闭道具图显示」：取值就是主代号本身，一个开关没有参数。
            if (StoryFunctionService.IsItemOffFunctionTemplate(function))
            {
                return indicator;
            }

            // 「关闭指定特效」的候选**必须用「开启指定特效」的分支表**（2026-12-06）。
            //
            // 两张卡描述的是同一批特效，各存一份就必然会不同步：老数据里 VFXOFF 少了两条
            // （ChromaGlitch / WaterOnce），备注还全空 —— 用户在关闭列表里看到的是一列裸代号，
            // 和开启那边完全对不上。目录归一化会持续把 VFXOFF 的分支表对齐过去
            // （StoryFunctionService.SyncVfxOffBranches），这里直接用对齐后的来源取候选，
            // 值仍然写成 VFXOFF_{code}。
            if (StoryFunctionService.IsVfxOffFunctionTemplate(function))
            {
                var pairedVfx = (knownFunctions ?? GetStoryFunctions())
                    .FirstOrDefault(StoryFunctionService.IsVfxOnFunctionTemplate);
                if (pairedVfx is { Branches.Count: > 0 })
                {
                    // 只列"有对应的关闭"的分支：一次性特效（WaterOnce）在 VFXON 那边勾掉之后，
                    // 这里也不该再给一个关不掉的 VFXOFF_x（2026-12-13）。
                    var closableBranches = pairedVfx.Branches
                        .Where(branch => branch.HasClose)
                        .ToList();
                    if (closableBranches.Count == 0)
                    {
                        return null;
                    }

                    var pairedChoices = StoryFunctionService.CreateFunctionBranchChoices(
                        function,
                        closableBranches);
                    return await _storyDialogService.SelectSimpleChoiceAsync(
                        function.Name,
                        pairedChoices) as string;
                }
            }

            // 「数值取值」函数（2026-12-12）：值 = 代号_数字，数字让用户直接敲。
            // 排在"有分支"之前 —— 这类函数没有分支表，落下去只会变成一个裸代号。
            if (kind == FunctionKind.Numeric)
            {
                var number = await PromptStoryFunctionNumberAsync(function);
                return number is null ? null : $"{indicator}_{number.Value}";
            }

            // 「文本取值」函数：值 = 代号_文本，文本现场输入（Flag_QuestStarted 这种）。
            if (kind == FunctionKind.Text)
            {
                var textValue = await PromptStoryFunctionTextAsync(function);
                return textValue is null ? null : $"{indicator}_{textValue}";
            }

            // 「开关取值」函数：值 = 代号_ON / 代号_OFF，二选一（2026-12-12）。
            if (kind == FunctionKind.Toggle)
            {
                var toggleChoices = new List<StoryObjectChoice>
                {
                    new("ON", $"开（{indicator}_ON）", $"{indicator}_ON"),
                    new("OFF", $"关（{indicator}_OFF）", $"{indicator}_OFF")
                };
                return await _storyDialogService.SelectSimpleChoiceAsync(
                    function.Name,
                    toggleChoices) as string;
            }

            // 「运镜」（2026-12-15）：只列**当前章节 + 通用**的分支，
            // 另给一个「反向播放」开关（勾上值后面加 B，M1c1B）。反向不复制分支。
            if (StoryFunctionService.IsCameraFunctionTemplate(function))
            {
                return await ChooseCameraFunctionValueAsync(function);
            }

            // 固定分支（以及老数据里"有分支"的自定义函数）：从分支表里选一个。
            if (function.Branches.Count > 0)
            {
                return await _storyDialogService.SelectSimpleChoiceAsync(
                    function.Name,
                    StoryFunctionService.CreateFunctionBranchChoices(function)) as string;
            }

            if (function.BranchMode is FunctionBranchMode.Fixed or FunctionBranchMode.AssetIndex)
            {
                ShowStoryStatus(InfoBarSeverity.Warning, "函数没有可用分支", $"请先到素材库为 {function.Name} 添加分支。");
                return null;
            }

            return indicator;
        }

        /// <summary>
        /// 运镜取值（2026-12-15）：只列**当前章节**的分支 + 通用分支（没有章节前缀的那些）。
        ///
        /// <para>章节判定按代号前缀（章节短码 <c>WHK-M1-00 → M1</c>），和素材库里创建分支时
        /// 用的同一条规则 —— 前缀不带章节的就是跨章控制（KeyTime / NoCM），永远列出来。</para>
        ///
        /// <para>「反向播放」是**值上的标记**（<c>CM_M1c1B</c>），不是分支：
        /// 勾上就在代号后面加 B，游戏侧据此反向播放。</para>
        /// </summary>
        private async Task<string?> ChooseCameraFunctionValueAsync(FunctionEntry function)
        {
            if (_currentProject is null)
            {
                return null;
            }

            var indicator = function.Indicator.Trim();
            var projectCode = _currentProject.Code;
            var chapters = _projectWorkspaceService.GetChapters(_currentProject)
                .OrderBy(chapter => chapter.Code, NaturalSortComparer.Instance)
                .ToList();
            var shortCodes = chapters
                .Select(chapter => StoryFunctionService.GetChapterShortCode(chapter, projectCode))
                .Where(code => !string.IsNullOrWhiteSpace(code))
                // 长的排前面：同时存在 M1 / M10 时，"M10c1" 必须先匹配到 M10，不能算成 M1。
                .OrderByDescending(code => code.Length)
                .ToList();
            var currentShortCode = _currentStoryChapter is null
                ? string.Empty
                : StoryFunctionService.GetChapterShortCode(_currentStoryChapter, projectCode);

            var candidates = function.Branches
                .Select(branch => new
                {
                    Branch = branch,
                    OwnerShortCode = shortCodes.FirstOrDefault(shortCode =>
                        branch.Code.Trim().StartsWith(shortCode, StringComparison.OrdinalIgnoreCase))
                })
                .Where(item =>
                    item.OwnerShortCode is null ||
                    (currentShortCode.Length > 0 &&
                        string.Equals(item.OwnerShortCode, currentShortCode, StringComparison.OrdinalIgnoreCase)))
                // 当前章节的排前面，通用的排最后 —— 常用的跨章控制不用每次都往下翻。
                .OrderBy(item => item.OwnerShortCode is null ? 1 : 0)
                .ThenBy(item => item.Branch.Code, NaturalSortComparer.Instance)
                .Select(item =>
                {
                    var label = string.IsNullOrWhiteSpace(item.Branch.Remark)
                        ? item.Branch.Code
                        : $"{item.Branch.Remark} / {item.Branch.Code}";
                    if (item.OwnerShortCode is null)
                    {
                        label = $"通用 · {label}";
                    }

                    return new StoryObjectChoice(item.Branch.Code, label, item.Branch.Code);
                })
                .ToList();

            if (candidates.Count == 0)
            {
                ShowStoryStatus(
                    InfoBarSeverity.Warning,
                    "没有可用的运镜",
                    "当前章节还没有运镜分支，也没有通用运镜。先去素材库给「运镜」建分支。");
                return null;
            }

            // 和普通分支取值**同一个选择弹窗**（ListView 那一套，2026-12-15 用户要求「样式和之前一样」）；
            // 「反向播放」勾选项由弹窗放在列表上方 —— 运镜多了也翻不到下面，不能放表单尾部。
            var picked = await _storyDialogService.SelectSimpleChoiceWithOptionAsync(
                function.Name,
                candidates,
                "反向播放（代号后面加 B）");
            if (picked is not { } result || result.Value is not string code)
            {
                return null;
            }

            return $"{indicator}_{code}{(result.OptionChecked ? "B" : string.Empty)}";
        }

        private async Task<string?> ChooseChapterJumpFunctionValueAsync()
        {
            if (_currentProject is null)
            {
                ShowStoryStatus(InfoBarSeverity.Warning, "没有可跳转章节", "当前没有打开项目。");
                return null;
            }

            List<ChapterInfo> chapters = _projectWorkspaceService.GetChapters(_currentProject)
                .OrderBy(chapter => chapter.Code)
                .ToList();
            if (chapters.Count == 0)
            {
                ShowStoryStatus(InfoBarSeverity.Warning, "没有可跳转章节", "当前项目还没有章节。");
                return null;
            }

            var choices = StoryFunctionService.CreateChapterJumpChoices(chapters, _currentProject.Code);
            return await _storyDialogService.SelectSimpleChoiceAsync("跳转章节", choices) as string;
        }

        private async Task<string?> ChooseSegmentJumpFunctionValueAsync()
        {
            if (_currentStoryChapter is null || _storyRows.Count == 0)
            {
                ShowStoryStatus(InfoBarSeverity.Warning, "没有可跳转小节", "请先打开一个章节。");
                return null;
            }

            var sectionCount = GetCurrentStorySectionCount();
            var choices = StoryFunctionService.CreateSegmentJumpChoices(sectionCount);
            return await _storyDialogService.SelectSimpleChoiceAsync("跳转小节", choices) as string;
        }

        private int GetCurrentStorySectionCount()
        {
            var sectionCount = Math.Max(1, _storyRowSections.Values.DefaultIfEmpty(1).Max());

            foreach (var item in StorySectionComboBox.Items.OfType<ComboBoxItem>())
            {
                if (item.Tag is int section)
                {
                    sectionCount = Math.Max(sectionCount, section);
                }
            }

            return sectionCount;
        }

        /// <summary>「播放视频」候选：视频分类里的素材（带名字），值 = 函数代号_下标。</summary>
        private async Task<int?> ChooseStoryVideoIndexAsync(string title)
        {
            if (_currentStoryAssetLibrary is null)
            {
                return null;
            }

            var choices = VideoAssetService.GetFilePaths(GetVideoFolderPath(_currentStoryAssetLibrary))
                .Select((path, index) =>
                {
                    var (cardTitle, cardSubtitle) = VideoAssetService.BuildCardText(path);
                    var label = string.IsNullOrWhiteSpace(cardTitle)
                        ? cardSubtitle
                        : $"{index} · {cardTitle}";
                    return new StoryObjectChoice(index.ToString(), label, index);
                })
                .ToList();
            if (choices.Count == 0)
            {
                ShowStoryStatus(InfoBarSeverity.Warning, "没有视频", "当前素材库里还没有导入视频。");
                return null;
            }

            var selected = await _storyDialogService.SelectSimpleChoiceAsync(title, choices);
            return selected is int index ? index : null;
        }

        /// <summary>
        /// 选一张道具图（「显示道具」用）。返回道具图在**道具图片目录**里的下标，取消返回 <c>null</c>。
        ///
        /// <para>和 <see cref="ChooseStorySoundEffectIndexAsync"/> 是同一类：候选永远从素材目录现取，
        /// 不落在函数卡的分支表上（素材会导入 / 删除 / 重排，分支表跟不上）。</para>
        ///
        /// <para>不同的是这里带**图片预览**：道具图是给人看的，只列名字没法挑。
        /// 走 <see cref="StoryDialogService.SelectAssetChoiceAsync"/> 而不是 SelectSimpleChoiceAsync，
        /// 就是为了那个悬停预览。</para>
        /// </summary>
        private async Task<int?> ChooseStoryItemIndexAsync(string title, int currentIndex)
        {
            var choices = GetStoryItemChoices();
            if (choices.Count == 0)
            {
                ShowStoryStatus(
                    InfoBarSeverity.Warning,
                    "没有道具图",
                    "请先在素材库的「道具图片」里导入图片。");
                return null;
            }

            var selected = await _storyDialogService.SelectAssetChoiceAsync(title, choices, currentIndex);
            return selected is null || selected.IsAction ? null : selected.Index;
        }

        /// <summary>
        /// 道具图开关是**互斥的一对**（<c>ItemShow_n</c> / <c>ItemOFF</c>），同一句只留一条。
        ///
        /// <para>为什么必须互斥：这两条描述的是"道具图现在显不显示"这一个状态。
        /// 同一句里两个都写，引擎按顺序执行、最终状态取决于谁在后面 —— 用户在界面上看到的
        /// 却是"两条函数都挂着"，右栏还会出现两行互相矛盾的状态。所以写入前先把
        /// **同类的那一条**（不管是显示还是关闭）摘掉，再追加新的。</para>
        ///
        /// <para>返回处理好的 <c>Custom</c> 全文；<paramref name="newValue"/> 不是道具图开关时原样返回。</para>
        /// </summary>
        private string ApplyStoryItemToggleExclusion(string custom, string newValue, IReadOnlyList<FunctionEntry> functions)
        {
            var showIndicator = functions
                .FirstOrDefault(StoryFunctionService.IsItemShowFunctionTemplate)
                ?.Indicator.Trim();
            var offIndicator = functions
                .FirstOrDefault(StoryFunctionService.IsItemOffFunctionTemplate)
                ?.Indicator.Trim();

            var isNewShow = showIndicator is not null &&
                StoryFunctionService.TryParseItemShowIndex(newValue, out _, showIndicator);
            var isNewOff = offIndicator is not null &&
                string.Equals(newValue, offIndicator, StringComparison.OrdinalIgnoreCase);
            if (!isNewShow && !isNewOff)
            {
                // 不是道具图开关，别碰别人的函数。
                return custom;
            }

            var values = StoryFunctionService.SplitFunctionValues(custom)
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Where(value =>
                {
                    if (showIndicator is not null &&
                        StoryFunctionService.TryParseItemShowIndex(value, out _, showIndicator))
                    {
                        return false;
                    }

                    return offIndicator is null ||
                        !string.Equals(value.Trim(), offIndicator, StringComparison.OrdinalIgnoreCase);
                })
                .ToList();
            values.Add(newValue);
            return string.Join("/", values);
        }

        /// <summary>
        /// 「数值取值」函数：让用户直接敲一个数字（2026-12-12）。
        ///
        /// <para>这类函数在素材库里被标成"数值取值"，取值就是 <c>代号_数字</c>，
        /// 数字本身没有枚举可列（「解锁图鉴」的 1 / 2 / 3 是游戏侧约定），
        /// 所以不弹选项列表，直接给输入框。</para>
        ///
        /// <para>会预填本句已经用过的数字 —— "更换取值"时只想改一位，不用从头敲。</para>
        /// </summary>
        private async Task<int?> PromptStoryFunctionNumberAsync(FunctionEntry function)
        {
            var indicator = function.Indicator.Trim();
            var existing = string.Empty;
            if (_storyRows.Count > 0)
            {
                foreach (var value in StoryFunctionService.SplitFunctionValues(
                             _storyRows[_currentStoryRowIndex].Get("Custom")))
                {
                    var trimmedValue = value.Trim();
                    if (trimmedValue.StartsWith($"{indicator}_", StringComparison.OrdinalIgnoreCase) &&
                        int.TryParse(trimmedValue[(indicator.Length + 1)..], out var parsedValue))
                    {
                        existing = parsedValue.ToString(CultureInfo.InvariantCulture);
                        break;
                    }
                }
            }

            var numberBox = new TextBox
            {
                Text = existing,
                PlaceholderText = "数字，例如 1",
                MinWidth = 320
            };
            var form = ToolboxDialog.BuildForm(ToolboxDialog.BuildField("取值数字", numberBox));
            var result = await ToolboxDialog.ShowWithResultAsync(
                RootGrid.XamlRoot,
                function.Name,
                form,
                "确定",
                "取消",
                dialog =>
                {
                    dialog.Opened += (_, _) =>
                    {
                        numberBox.Focus(FocusState.Programmatic);
                        numberBox.SelectAll();
                    };
                });
            if (result != ContentDialogResult.Primary)
            {
                return null;
            }

            if (!int.TryParse(numberBox.Text.Trim(), out var number) || number < 0)
            {
                ShowStoryStatus(InfoBarSeverity.Warning, "取值不合法", "请填一个不小于 0 的整数。");
                return null;
            }

            return number;
        }

        /// <summary>
        /// 「文本取值」函数：让用户直接敲一段文本（2026-12-12）。
        ///
        /// <para>取值 = <c>代号_文本</c>，文本不校验内容，但**不许带斜杠和空白** ——
        /// 斜杠是 <c>Custom</c> 列里多个函数的分隔符，写进去读回来会变成两条函数；
        /// 空白在 CSV/同步链路里也容易被裁掉。</para>
        /// </summary>
        private async Task<string?> PromptStoryFunctionTextAsync(FunctionEntry function)
        {
            var indicator = function.Indicator.Trim();
            var existing = string.Empty;
            if (_storyRows.Count > 0)
            {
                foreach (var value in StoryFunctionService.SplitFunctionValues(
                             _storyRows[_currentStoryRowIndex].Get("Custom")))
                {
                    var trimmedValue = value.Trim();
                    if (trimmedValue.StartsWith($"{indicator}_", StringComparison.OrdinalIgnoreCase))
                    {
                        existing = trimmedValue[(indicator.Length + 1)..];
                        break;
                    }
                }
            }

            var textBox = new TextBox
            {
                Text = existing,
                PlaceholderText = "文本值，例如 Flag_QuestStarted",
                MinWidth = 320
            };
            var form = ToolboxDialog.BuildForm(ToolboxDialog.BuildField("取值文本", textBox));
            var result = await ToolboxDialog.ShowWithResultAsync(
                RootGrid.XamlRoot,
                function.Name,
                form,
                "确定",
                "取消",
                dialog =>
                {
                    dialog.Opened += (_, _) =>
                    {
                        textBox.Focus(FocusState.Programmatic);
                        textBox.SelectAll();
                    };
                });
            if (result != ContentDialogResult.Primary)
            {
                return null;
            }

            var text = textBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(text) ||
                text.Contains('/') ||
                text.Any(char.IsWhiteSpace))
            {
                ShowStoryStatus(
                    InfoBarSeverity.Warning,
                    "取值不合法",
                    "文本不能为空，也不能包含斜杠或空格（斜杠是多个函数之间的分隔符）。");
                return null;
            }

            return text;
        }

        /// <summary>
        /// 选一个特殊音效（「播放一次性特殊音效」这类函数要填的值是 <c>Scene_下标</c>）。
        ///
        /// ⚠️ **候选表读的是当前素材目录，不是函数卡里记的分支**。
        /// 分支表是「从剧情里收集到的旧值」的快照（<c>CollectFunctionsFromChapters</c>），
        /// 新导入的音效不会自己长进去 —— 表现就是用户说的"导入了一首、弹窗里还是没有它"。
        /// 标签沿用素材卡的读法（<c>索引 · 中文备注</c>），和在素材库里看到的名字对得上。
        /// </summary>
        private async Task<int?> ChooseStorySoundEffectIndexAsync(string title)
        {
            if (_currentStoryAssetLibrary is null)
            {
                return null;
            }

            var choices = AudioAssetService.GetFilePaths(GetSoundEffectFolderPath(_currentStoryAssetLibrary))
                .Select((path, index) =>
                {
                    var (cardTitle, cardSubtitle) = AudioAssetService.BuildCardText(AudioAssetKind.SoundEffect, path);
                    // 备注可能是空的 —— 退回到 "SE00 · 英文名" 里的英文名，别只给一个号。
                    var label = string.IsNullOrWhiteSpace(cardTitle)
                        ? cardSubtitle
                        : $"{index} · {cardTitle}";
                    // 特殊音效试听从头播（用户口径）。
                    return new StoryObjectChoice(index.ToString(), label, index, AudioPath: path);
                })
                .ToList();
            if (choices.Count == 0)
            {
                ShowStoryStatus(InfoBarSeverity.Warning, "没有特殊音效", "请先在素材库里导入特殊音效。");
                return null;
            }

            var selected = await _storyDialogService.SelectSimpleChoiceAsync(title, choices);
            return selected is int index ? index : null;
        }
    }
}
