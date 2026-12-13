using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using GalExcleTools.Services;
using Microsoft.UI.Xaml.Media.Imaging;

namespace GalExcleTools.ViewModels;

internal sealed class StoryEditorViewModel : ObservableObject
{
    private ChapterInfo? _chapter;
    private AssetLibraryInfo? _assetLibrary;
    private string? _csvPath;
    private int _currentRowIndex;
    private bool _isLoadingRow;
    private bool _isRowDirty;
    private bool _isUpdatingRowIndexText;
    private bool _isUpdatingSectionOptions;
    private bool _isDebugModeEnabled;
    private bool _canUndo;
    private bool _canRedo;
    private string _rowIndexText = "1";
    private string _rowTotalText = "/ 1 句";
    private string _title = string.Empty;
    private string _csvPathText = string.Empty;
    private string _speakerText = string.Empty;
    // 「本句 → 说话人」分区（2026-12-04）。
    // 和 _speakerText 分开：那个是编辑态，这个分区展示的是"这一位现在怎么配的"。
    private string _currentSpeakerCountText = string.Empty;
    private bool _hasCurrentPersistingFunctions;
    private bool _hasCurrentSpeaker = true;
    // 「语音」行的悬停提示（文件名 / 为什么缺）。
    private string _currentVoiceStatusTip = "打开语音设置并定位到这一句";
    private string _storyText = string.Empty;
    private string _currentBackgroundText = "当前背景图：无";
    private string _currentBgmText = "当前BGM：无";
    private string _currentSceneText = "当前环境音：无";
    private string _currentFunctionText = "当前函数：无";
    private string _currentTransitionText = "默认转场";
    private string _currentBackgroundValue = "无";
    private string _currentBgmValue = "无";
    private string _currentSceneValue = "无";
    private string _currentBgmRowValue = "无";
    private string _currentSceneRowValue = "无";
    private string _currentBgmStatusText = "播放中";
    private string _currentBgmStatusTip = string.Empty;
    private string _currentVoiceStatusText = "无";
    private string _currentAssetWarningText = string.Empty;
    private bool _hasCurrentAssetWarning;
    private string _currentFunctionCountText = "0 项";
    private string _currentPersistingFunctionCountText = "0 项";
    private string _currentChoiceCountText = "0 项";
    private bool _hasCurrentChoiceItems;
    private bool _hasCurrentTransitionFunction;
    private bool _hasCurrentBranch;
    private string _assetStatusText = string.Empty;
    private string _todoText = string.Empty;
    private bool _isLoadingTodo;
    private string _saveStatusText = "已加载";
    private bool _hasCurrentFunction;
    private bool _hasMultipleCurrentFunctions;
    private bool _hasCurrentChoices;
    private StoryCharacterSlotClipboard? _characterSlotClipboard;
    private StoryAssetClipboard? _assetClipboard;
    private string? _backgroundPreviewKey;
    private string? _itemPreviewKey;
    private int _backgroundTransitionMode;
    private bool _bgmPlaybackSuppressed;
    private int? _hoveredCharacterSlotIndex;
    private string? _hoveredAssetFieldName;
    private string _findQuery = string.Empty;
    private bool _findSectionOnly;

    public StoryEditorViewModel()
    {
        UndoCommand = new RelayCommand(() => { });
        RedoCommand = new RelayCommand(() => { });
        PreviousRowCommand = new RelayCommand(() => { });
        NextRowCommand = new RelayCommand(() => { });
        InsertRowCommand = new RelayCommand(() => { });
        InsertAfterRowCommand = new RelayCommand(() => { });
        DeleteRowCommand = new RelayCommand(() => { });
        PreviousSectionCommand = new RelayCommand(() => { });
        NextSectionCommand = new RelayCommand(() => { });
        AddSectionCommand = new RelayCommand(() => { });
        MergePreviousSectionCommand = new RelayCommand(() => { });
        MergeNextSectionCommand = new RelayCommand(() => { });
        ChangeBackgroundCommand = new AsyncRelayCommand(() => Task.CompletedTask);
        ChangeBgmCommand = new AsyncRelayCommand(() => Task.CompletedTask);
        ChangeSceneCommand = new AsyncRelayCommand(() => Task.CompletedTask);
        ChangeSoundEffectCommand = new AsyncRelayCommand(() => Task.CompletedTask);
        ChooseFunctionCommand = new AsyncRelayCommand(() => Task.CompletedTask);
        ViewChoicesCommand = new AsyncRelayCommand(() => Task.CompletedTask);
        RemoveFunctionCommand = new AsyncRelayCommand(() => Task.CompletedTask);
        ClearFunctionCommand = new RelayCommand(() => { });
        ClearCurrentRowCommand = new RelayCommand(() => { });
    }

    public event EventHandler<Exception>? CommandExecutionFailed;

    public StoryDocument Document { get; } = new();

    public StoryUndoService UndoService { get; } = new();

    public List<StoryRow> Rows => Document.Rows;

    public Dictionary<string, int> RowSections => Document.RowSections;

    public Dictionary<string, BitmapImage> PreviewImageCache { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<int, string> CharacterPreviewKeys { get; } = [];

    public ObservableCollection<StoryFunctionRow> CurrentFunctionItems { get; } = [];

    public ObservableCollection<StoryBranchInspectorItem> CurrentBranchItems { get; } = [];

    /// <summary>本句触发的选项（「选项」那一组的一行行；没有选项时是空表）。</summary>
    public ObservableCollection<StoryChoiceInspectorItem> CurrentChoiceItems { get; } = [];

    public RelayCommand UndoCommand { get; private set; }

    public RelayCommand RedoCommand { get; private set; }

    public RelayCommand PreviousRowCommand { get; private set; }

    public RelayCommand NextRowCommand { get; private set; }

    public RelayCommand InsertRowCommand { get; private set; }

    public RelayCommand InsertAfterRowCommand { get; private set; }

    public RelayCommand DeleteRowCommand { get; private set; }

    public RelayCommand PreviousSectionCommand { get; private set; }

    public RelayCommand NextSectionCommand { get; private set; }

    public RelayCommand AddSectionCommand { get; private set; }

    /// <summary>把当前小节并进前面那一节。</summary>
    public RelayCommand MergePreviousSectionCommand { get; private set; }

    /// <summary>把后面那一节并进当前小节。</summary>
    public RelayCommand MergeNextSectionCommand { get; private set; }

    public AsyncRelayCommand ChangeBackgroundCommand { get; private set; }

    public AsyncRelayCommand ChangeBgmCommand { get; private set; }

    public AsyncRelayCommand ChangeSceneCommand { get; private set; }

    /// <summary>基础素材里的常驻「特殊音效」：选一个音效，补/换当前句的音效函数。</summary>
    public AsyncRelayCommand ChangeSoundEffectCommand { get; private set; }

    public AsyncRelayCommand ChooseFunctionCommand { get; private set; }

    public AsyncRelayCommand ViewChoicesCommand { get; private set; }

    public AsyncRelayCommand RemoveFunctionCommand { get; private set; }

    public RelayCommand ClearFunctionCommand { get; private set; }

    public RelayCommand ClearCurrentRowCommand { get; private set; }

    public ChapterInfo? Chapter
    {
        get => _chapter;
        set => SetProperty(ref _chapter, value);
    }

    public AssetLibraryInfo? AssetLibrary
    {
        get => _assetLibrary;
        set => SetProperty(ref _assetLibrary, value);
    }

    public string? DocumentPath
    {
        get => _csvPath;
        set
        {
            if (SetProperty(ref _csvPath, value))
            {
                DocumentPathText = value ?? string.Empty;
            }
        }
    }

    public int CurrentRowIndex
    {
        get => _currentRowIndex;
        set
        {
            if (SetProperty(ref _currentRowIndex, Math.Max(0, value)))
            {
                OnPropertyChanged(nameof(CurrentRowNumber));
            }
        }
    }

    public int CurrentRowNumber => CurrentRowIndex + 1;

    public bool IsLoadingRow
    {
        get => _isLoadingRow;
        set => SetProperty(ref _isLoadingRow, value);
    }

    public bool IsRowDirty
    {
        get => _isRowDirty;
        set => SetProperty(ref _isRowDirty, value);
    }

    public bool IsUpdatingRowIndexText
    {
        get => _isUpdatingRowIndexText;
        set => SetProperty(ref _isUpdatingRowIndexText, value);
    }

    public bool IsUpdatingSectionOptions
    {
        get => _isUpdatingSectionOptions;
        set => SetProperty(ref _isUpdatingSectionOptions, value);
    }

    public bool IsDebugModeEnabled
    {
        get => _isDebugModeEnabled;
        set
        {
            if (SetProperty(ref _isDebugModeEnabled, value))
            {
                RefreshCommandStates();
            }
        }
    }

    public bool CanUndo
    {
        get => _canUndo;
        set => SetProperty(ref _canUndo, value);
    }

    public bool CanRedo
    {
        get => _canRedo;
        set => SetProperty(ref _canRedo, value);
    }

    public string RowIndexText
    {
        get => _rowIndexText;
        set => SetProperty(ref _rowIndexText, value);
    }

    /// <summary>
    /// 当前句的 TODO 备注正文（右边那个多行文本框，双向绑定）。
    ///
    /// 回车在这里**就是换行**，不做任何拦截 —— 备注经常要写好几行，
    /// 拿回车当"提交"会让它没法用。存盘交给编辑器本来那套自动保存
    /// （<c>ScheduleStoryTodoSave</c> 走同一个 debounce 计时器）。
    /// </summary>
    public string TodoText
    {
        get => _todoText;
        set => SetProperty(ref _todoText, value);
    }

    /// <summary>
    /// 全部备注（按章节 + 行号稳定排序）。
    ///
    /// 为什么用 <see cref="ObservableCollection{T}"/>：增删一条要能立刻反映到界面上，
    /// 而每次改动都整体重建列表会把滚动位置和勾选状态一起丢掉。
    /// </summary>
    public ObservableCollection<StoryTodoRowViewModel> TodoItems { get; } = [];

    /// <summary>载入某一句的备注时把它置起来，免得 TextChanged 又把"载入"当成"用户编辑"。</summary>
    public bool IsLoadingTodo
    {
        get => _isLoadingTodo;
        set => SetProperty(ref _isLoadingTodo, value);
    }

    public string RowTotalText
    {
        get => _rowTotalText;
        set => SetProperty(ref _rowTotalText, value);
    }

    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value);
    }

    public string DocumentPathText
    {
        get => _csvPathText;
        set => SetProperty(ref _csvPathText, value);
    }

    public string SpeakerText
    {
        get => _speakerText;
        set => SetProperty(ref _speakerText, value);
    }

    public string StoryText
    {
        get => _storyText;
        set => SetProperty(ref _storyText, value);
    }

    public string CurrentBackgroundText
    {
        get => _currentBackgroundText;
        set => SetProperty(ref _currentBackgroundText, value);
    }

    public string CurrentBgmText
    {
        get => _currentBgmText;
        set => SetProperty(ref _currentBgmText, value);
    }

    public string CurrentSceneText
    {
        get => _currentSceneText;
        set => SetProperty(ref _currentSceneText, value);
    }

    public string CurrentFunctionText
    {
        get => _currentFunctionText;
        set => SetProperty(ref _currentFunctionText, value);
    }

    public string CurrentTransitionText
    {
        get => _currentTransitionText;
        set => SetProperty(ref _currentTransitionText, value);
    }

    public string CurrentBackgroundValue
    {
        get => _currentBackgroundValue;
        set => SetProperty(ref _currentBackgroundValue, value);
    }

    public string CurrentBgmValue
    {
        get => _currentBgmValue;
        set => SetProperty(ref _currentBgmValue, value);
    }

    public string CurrentSceneValue
    {
        get => _currentSceneValue;
        set => SetProperty(ref _currentSceneValue, value);
    }

    /// <summary>
    /// BGM 的**持续状态**：播放中 / 暂停中（前面有 BGM_Stop、还没遇到 BGM_Start）。
    ///
    /// 和 <see cref="CurrentBgmValue"/> 是两件事：值说"这一句指向哪首"，
    /// 状态说"到这一句为止它到底响不响" —— 用户 2026-11-24 要的就是后者。
    /// </summary>
    public string CurrentBgmStatusText
    {
        get => _currentBgmStatusText;
        set => SetProperty(ref _currentBgmStatusText, value);
    }

    public string CurrentBgmStatusTip
    {
        get => _currentBgmStatusTip;
        set => SetProperty(ref _currentBgmStatusTip, value);
    }

    /// <summary>这一句的语音映射状态：已映射 / 已映射（文件缺失）/ 无。</summary>
    /// <summary>环境音行的显示值：SoundAir 表示"没有环境音"，显示成「无音效」。</summary>
    public string CurrentSceneRowValue
    {
        get => _currentSceneRowValue;
        set => SetProperty(ref _currentSceneRowValue, value);
    }

    /// <summary>BGM 行的显示值：暂停中就直接显示「暂停中」，不显示曲名。</summary>
    public string CurrentBgmRowValue
    {
        get => _currentBgmRowValue;
        set => SetProperty(ref _currentBgmRowValue, value);
    }

    public string CurrentVoiceStatusText
    {
        get => _currentVoiceStatusText;
        set => SetProperty(ref _currentVoiceStatusText, value);
    }

    /// <summary>素材号的问题提示（越界 / 素材库为空）；没问题时是空串，那一行隐藏。</summary>
    public string CurrentAssetWarningText
    {
        get => _currentAssetWarningText;
        set
        {
            if (SetProperty(ref _currentAssetWarningText, value))
            {
                HasCurrentAssetWarning = !string.IsNullOrWhiteSpace(value);
            }
        }
    }

    public bool HasCurrentAssetWarning
    {
        get => _hasCurrentAssetWarning;
        private set => SetProperty(ref _hasCurrentAssetWarning, value);
    }

    public string CurrentFunctionCountText
    {
        get => _currentFunctionCountText;
        set => SetProperty(ref _currentFunctionCountText, value);
    }

    /// <summary>
    /// 「本句 → 说话人」分区的四行：角色 / 服装 / 表情 / 滤镜（2026-12-04）。
    ///
    /// <para>和 <see cref="CurrentFunctionItems"/> 同一套喂法 —— 内容由窗口算好，
    /// 这里只负责装。分区的意思是"这一位现在怎么配的"，不是"一个名字"。</para>
    /// </summary>
    public ObservableCollection<StorySpeakerInspectorItem> CurrentSpeakerItems { get; } = [];

    /// <summary>
    /// 这一句有没有说话人（2026-12-13）：旁白时整个「说话人」分区收起。
    ///
    /// <para>旁白没有角色，下面四行全是「—」，白占一大块版面。</para>
    /// </summary>
    public bool HasCurrentSpeaker
    {
        get => _hasCurrentSpeaker;
        set => SetProperty(ref _hasCurrentSpeaker, value);
    }

    /// <summary>「本句 → 说话人」分区标题右侧的小字（旁白 / 自定义 / 角色 / 别名）。</summary>
    public string CurrentSpeakerCountText
    {
        get => _currentSpeakerCountText;
        set => SetProperty(ref _currentSpeakerCountText, value);
    }

    /// <summary>
    /// 「语音」那一行的悬停提示（2026-12-04）。
    ///
    /// <para>状态文字只说「有 / 无」，文件名太长塞不进去 ——
    /// 但"到底是哪个文件"是排错时最先要看的信息，所以放 tooltip。</para>
    /// </summary>
    public string CurrentVoiceStatusTip
    {
        get => _currentVoiceStatusTip;
        set => SetProperty(ref _currentVoiceStatusTip, value);
    }

    /// <summary>
    /// 「本句 → 持续中函数」分区（2026-12-13）：现在仍然生效、等着被关掉的东西
    /// （开了还没关的特效、正在显示的道具图）。
    /// </summary>
    public ObservableCollection<StoryPersistingFunctionItem> CurrentPersistingFunctionItems { get; } = [];

    /// <summary>有没有持续中的函数：没有的话整块分区不显示。</summary>
    public bool HasCurrentPersistingFunctions
    {
        get => _hasCurrentPersistingFunctions;
        set => SetProperty(ref _hasCurrentPersistingFunctions, value);
    }

    /// <summary>「持续中函数」标题右侧的小字（N 项），和「函数 / 选项」同一个写法。</summary>
    public string CurrentPersistingFunctionCountText
    {
        get => _currentPersistingFunctionCountText;
        set => SetProperty(ref _currentPersistingFunctionCountText, value);
    }

    public void SetCurrentPersistingFunctionItems(IReadOnlyList<StoryPersistingFunctionItem> values)
    {
        CurrentPersistingFunctionItems.Clear();
        foreach (var value in values)
        {
            CurrentPersistingFunctionItems.Add(value);
        }

        CurrentPersistingFunctionCountText = $"{values.Count} 项";
        OnPropertyChanged(nameof(CurrentPersistingFunctionItems));
        HasCurrentPersistingFunctions = values.Count > 0;
    }

    public void SetCurrentSpeakerItems(IReadOnlyList<StorySpeakerInspectorItem> values)
    {
        CurrentSpeakerItems.Clear();
        foreach (var value in values)
        {
            CurrentSpeakerItems.Add(value);
        }

        OnPropertyChanged(nameof(CurrentSpeakerItems));
    }

    public string CurrentChoiceCountText
    {
        get => _currentChoiceCountText;
        set => SetProperty(ref _currentChoiceCountText, value);
    }

    /// <summary>这一句有没有选项：没有的话「选项」那一组整块不显示。</summary>
    public bool HasCurrentChoiceItems
    {
        get => _hasCurrentChoiceItems;
        private set => SetProperty(ref _hasCurrentChoiceItems, value);
    }

    public bool HasCurrentTransitionFunction
    {
        get => _hasCurrentTransitionFunction;
        set => SetProperty(ref _hasCurrentTransitionFunction, value);
    }

    public string AssetStatusText
    {
        get => _assetStatusText;
        set => SetProperty(ref _assetStatusText, value);
    }

    public string SaveStatusText
    {
        get => _saveStatusText;
        set => SetProperty(ref _saveStatusText, value);
    }

    public bool HasCurrentFunction
    {
        get => _hasCurrentFunction;
        set
        {
            if (SetProperty(ref _hasCurrentFunction, value))
            {
                ClearFunctionCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool HasMultipleCurrentFunctions
    {
        get => _hasMultipleCurrentFunctions;
        set
        {
            if (SetProperty(ref _hasMultipleCurrentFunctions, value))
            {
                RemoveFunctionCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool HasCurrentChoices
    {
        get => _hasCurrentChoices;
        set
        {
            if (SetProperty(ref _hasCurrentChoices, value))
            {
                ViewChoicesCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public StoryCharacterSlotClipboard? CharacterSlotClipboard
    {
        get => _characterSlotClipboard;
        set => SetProperty(ref _characterSlotClipboard, value);
    }

    public StoryAssetClipboard? AssetClipboard
    {
        get => _assetClipboard;
        set => SetProperty(ref _assetClipboard, value);
    }

    public string? BackgroundPreviewKey
    {
        get => _backgroundPreviewKey;
        set => SetProperty(ref _backgroundPreviewKey, value);
    }

    public int BackgroundTransitionMode
    {
        get => _backgroundTransitionMode;
        set => SetProperty(ref _backgroundTransitionMode, value);
    }

    /// <summary>道具图预览"这一格已经画成哪张图"的 key（切句去重用，口径同 <see cref="BackgroundPreviewKey"/>）。</summary>
    public string? ItemPreviewKey
    {
        get => _itemPreviewKey;
        set => SetProperty(ref _itemPreviewKey, value);
    }

    public bool BgmPlaybackSuppressed
    {
        get => _bgmPlaybackSuppressed;
        set => SetProperty(ref _bgmPlaybackSuppressed, value);
    }

    public int? HoveredCharacterSlotIndex
    {
        get => _hoveredCharacterSlotIndex;
        set => SetProperty(ref _hoveredCharacterSlotIndex, value);
    }

    public string? HoveredAssetFieldName
    {
        get => _hoveredAssetFieldName;
        set => SetProperty(ref _hoveredAssetFieldName, value);
    }

    public void RefreshCollectionState()
    {
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(RowSections));
        OnPropertyChanged(nameof(CurrentRowNumber));
    }

    public bool HasCurrentBranch
    {
        get => _hasCurrentBranch;
        set => SetProperty(ref _hasCurrentBranch, value);
    }

    /// <summary>
    /// 上一次「本章文本查找」的关键字 / 「只搜当前小节」勾选。
    ///
    /// 放在 ViewModel 里是因为它是**编辑状态**，不是窗口字段：同一个编辑器打开后又关掉、
    /// 或者以后把查找搬到别处（按钮 / 弹窗），状态都该跟着编辑器走。
    /// </summary>
    public string FindQuery
    {
        get => _findQuery;
        set => SetProperty(ref _findQuery, value);
    }

    public bool FindSectionOnly
    {
        get => _findSectionOnly;
        set => SetProperty(ref _findSectionOnly, value);
    }

    public void SetCurrentFunctionItems(IReadOnlyList<StoryFunctionRow> values)
    {
        CurrentFunctionItems.Clear();
        foreach (var value in values)
        {
            CurrentFunctionItems.Add(value);
        }

        CurrentFunctionCountText = $"{values.Count} 项";

        OnPropertyChanged(nameof(CurrentFunctionItems));
    }

    /// <summary>
    /// 本句触发的选项：一组行喂给「选项」那一块，没有选项时整块隐藏。
    /// 行本身（文字 / 去向）由 <c>StoryBranchService.GetOptionsForChoices</c> 算好。
    /// </summary>
    public void SetCurrentChoiceItems(IReadOnlyList<StoryChoiceInspectorItem> values)
    {
        CurrentChoiceItems.Clear();
        foreach (var value in values)
        {
            CurrentChoiceItems.Add(value);
        }

        HasCurrentChoiceItems = values.Count > 0;
        CurrentChoiceCountText = $"{values.Count} 项";
        OnPropertyChanged(nameof(CurrentChoiceItems));
    }

    public void SetCurrentBranchItems(IReadOnlyList<StoryBranchInspectorItem> values)
    {
        CurrentBranchItems.Clear();
        foreach (var value in values)
        {
            CurrentBranchItems.Add(value);
        }

        HasCurrentBranch = values.Count > 0;
        OnPropertyChanged(nameof(CurrentBranchItems));
    }

    public void RefreshUndoState()
    {
        CanUndo = UndoService.CanUndo;
        CanRedo = UndoService.CanRedo;
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
    }

    public void ConfigureCommands(
        Action undo,
        Action redo,
        Action previousRow,
        Action nextRow,
        Action insertRow,
        Action insertAfterRow,
        Action deleteRow,
        Action previousSection,
        Action nextSection,
        Action addSection,
        Action mergePreviousSection,
        Action mergeNextSection,
        Func<Task> changeBackground,
        Func<Task> changeBgm,
        Func<Task> changeScene,
        Func<Task> changeSoundEffect,
        Func<Task> chooseFunction,
        Func<Task> viewChoices,
        Func<Task> removeFunction,
        Action clearFunction,
        Action clearCurrentRow)
    {
        UndoCommand = new RelayCommand(undo, () => CanUndo && !IsDebugModeEnabled);
        RedoCommand = new RelayCommand(redo, () => CanRedo && !IsDebugModeEnabled);
        PreviousRowCommand = new RelayCommand(previousRow, () => Rows.Count > 0 && CurrentRowIndex > 0);
        NextRowCommand = new RelayCommand(nextRow, () => Rows.Count > 0 && CurrentRowIndex < Rows.Count - 1);
        InsertRowCommand = new RelayCommand(insertRow, () => Rows.Count > 0 && DocumentPath is not null && !IsDebugModeEnabled);
        InsertAfterRowCommand = new RelayCommand(insertAfterRow, () => Rows.Count > 0 && DocumentPath is not null && !IsDebugModeEnabled);
        DeleteRowCommand = new RelayCommand(deleteRow, () => Rows.Count > 0 && DocumentPath is not null && !IsDebugModeEnabled);
        PreviousSectionCommand = new RelayCommand(previousSection, () => Rows.Count > 0);
        NextSectionCommand = new RelayCommand(nextSection, () => Rows.Count > 0);
        AddSectionCommand = new RelayCommand(addSection, () => Rows.Count > 0 && DocumentPath is not null && !IsDebugModeEnabled);
        // 合并的可用性和"创建新小节"一样由文档条件决定；"是不是已经在头/尾那一节"
        // 交给处理器判断 —— 那里能顺手给一句"为什么不能合"的提示，比把按钮灰掉更有用。
        MergePreviousSectionCommand = new RelayCommand(mergePreviousSection, () => Rows.Count > 0 && DocumentPath is not null && !IsDebugModeEnabled);
        MergeNextSectionCommand = new RelayCommand(mergeNextSection, () => Rows.Count > 0 && DocumentPath is not null && !IsDebugModeEnabled);
        ChangeBackgroundCommand = new AsyncRelayCommand(changeBackground, () => Rows.Count > 0 && DocumentPath is not null && !IsDebugModeEnabled);
        ChangeBgmCommand = new AsyncRelayCommand(changeBgm, () => Rows.Count > 0 && DocumentPath is not null && !IsDebugModeEnabled);
        ChangeSceneCommand = new AsyncRelayCommand(changeScene, () => Rows.Count > 0 && DocumentPath is not null && !IsDebugModeEnabled);
        ChangeSoundEffectCommand = new AsyncRelayCommand(changeSoundEffect, () => Rows.Count > 0 && DocumentPath is not null && !IsDebugModeEnabled);
        ChooseFunctionCommand = new AsyncRelayCommand(chooseFunction, () => Rows.Count > 0 && DocumentPath is not null && !IsDebugModeEnabled);
        ViewChoicesCommand = new AsyncRelayCommand(viewChoices, () => Rows.Count > 0 && HasCurrentChoices);
        RemoveFunctionCommand = new AsyncRelayCommand(removeFunction, () => Rows.Count > 0 && HasMultipleCurrentFunctions && !IsDebugModeEnabled);
        ClearFunctionCommand = new RelayCommand(clearFunction, () => Rows.Count > 0 && HasCurrentFunction && !IsDebugModeEnabled);
        ClearCurrentRowCommand = new RelayCommand(clearCurrentRow, () => Rows.Count > 0 && DocumentPath is not null && !IsDebugModeEnabled);
        foreach (var command in new[]
                 {
                     ChangeBackgroundCommand,
                     ChangeBgmCommand,
                     ChangeSceneCommand,
                     ChangeSoundEffectCommand,
                     ChooseFunctionCommand,
                     ViewChoicesCommand,
                     RemoveFunctionCommand
                 })
        {
            command.ExecutionFailed += (_, exception) => CommandExecutionFailed?.Invoke(this, exception);
        }
        OnPropertyChanged(nameof(UndoCommand));
        OnPropertyChanged(nameof(RedoCommand));
        OnPropertyChanged(nameof(PreviousRowCommand));
        OnPropertyChanged(nameof(NextRowCommand));
        OnPropertyChanged(nameof(InsertRowCommand));
        OnPropertyChanged(nameof(InsertAfterRowCommand));
        OnPropertyChanged(nameof(DeleteRowCommand));
        OnPropertyChanged(nameof(PreviousSectionCommand));
        OnPropertyChanged(nameof(NextSectionCommand));
        OnPropertyChanged(nameof(AddSectionCommand));
        OnPropertyChanged(nameof(MergePreviousSectionCommand));
        OnPropertyChanged(nameof(MergeNextSectionCommand));
        OnPropertyChanged(nameof(ChangeBackgroundCommand));
        OnPropertyChanged(nameof(ChangeBgmCommand));
        OnPropertyChanged(nameof(ChangeSceneCommand));
        OnPropertyChanged(nameof(ChangeSoundEffectCommand));
        OnPropertyChanged(nameof(ChooseFunctionCommand));
        OnPropertyChanged(nameof(ViewChoicesCommand));
        OnPropertyChanged(nameof(RemoveFunctionCommand));
        OnPropertyChanged(nameof(ClearFunctionCommand));
        OnPropertyChanged(nameof(ClearCurrentRowCommand));
        RefreshCommandStates();
    }

    public void RefreshCommandStates()
    {
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        PreviousRowCommand.NotifyCanExecuteChanged();
        NextRowCommand.NotifyCanExecuteChanged();
        InsertRowCommand.NotifyCanExecuteChanged();
        InsertAfterRowCommand.NotifyCanExecuteChanged();
        DeleteRowCommand.NotifyCanExecuteChanged();
        PreviousSectionCommand.NotifyCanExecuteChanged();
        NextSectionCommand.NotifyCanExecuteChanged();
        AddSectionCommand.NotifyCanExecuteChanged();
        MergePreviousSectionCommand.NotifyCanExecuteChanged();
        MergeNextSectionCommand.NotifyCanExecuteChanged();
        ChangeBackgroundCommand.NotifyCanExecuteChanged();
        ChangeBgmCommand.NotifyCanExecuteChanged();
        ChangeSceneCommand.NotifyCanExecuteChanged();
        ChangeSoundEffectCommand.NotifyCanExecuteChanged();
        ChooseFunctionCommand.NotifyCanExecuteChanged();
        ViewChoicesCommand.NotifyCanExecuteChanged();
        RemoveFunctionCommand.NotifyCanExecuteChanged();
        ClearFunctionCommand.NotifyCanExecuteChanged();
        ClearCurrentRowCommand.NotifyCanExecuteChanged();
    }

    public (int LocalIndex, int Total) GetCurrentSectionPositionInfo()
    {
        if (Rows.Count == 0)
        {
            return (1, 1);
        }

        var currentSection = GetCurrentSection();
        var total = 0;
        var localIndex = 1;
        for (var i = 0; i < Rows.Count; i++)
        {
            if (GetSectionAtRowIndex(i) != currentSection)
            {
                continue;
            }

            total++;
            if (i == CurrentRowIndex)
            {
                localIndex = total;
            }
        }

        return (Math.Max(1, localIndex), Math.Max(1, total));
    }

    public int GetCurrentSection()
    {
        return Rows.Count == 0 ? 1 : GetSectionAtRowIndex(CurrentRowIndex);
    }

    public int GetSectionAtRowIndex(int rowIndex)
    {
        if (rowIndex < 0 || rowIndex >= Rows.Count)
        {
            return 1;
        }

        var rowName = Rows[rowIndex].Get("Name");
        return RowSections.TryGetValue(rowName, out var section) ? Math.Max(1, section) : 1;
    }
}
