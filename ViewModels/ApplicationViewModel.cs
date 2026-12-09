using System.Collections.Generic;
using AxTools.UpdateKit;

namespace GalExcleTools.ViewModels;

internal sealed class ApplicationViewModel : ObservableObject
{
    private ToolboxModuleKey _selectedModule = ToolboxModuleKey.Workbench;

    public ApplicationViewModel(SettingsViewModel settings)
    {
        Settings = settings;
        Workbench = new ProjectWorkbenchViewModel();
        AssetLibrary = new AssetLibraryViewModel();
        StoryEditor = new StoryEditorViewModel();
        UnrealSync = new UnrealSyncViewModel();

        // 热更新面板：ViewModel 自己不发请求、不起进程，只把用户动作翻成对
        // Services/Update/UpdateService 的一次调用。进度条与「退出前收尾」由窗口提供
        // （窗口构造完调 AttachUpdateHost 把它自己接上）。
        Update = new UpdateViewModel(settings);
    }

    public SettingsViewModel Settings { get; }

    public ProjectWorkbenchViewModel Workbench { get; }

    public AssetLibraryViewModel AssetLibrary { get; }

    public StoryEditorViewModel StoryEditor { get; }

    public UnrealSyncViewModel UnrealSync { get; }

    public UpdateViewModel Update { get; }

    /// <summary>
    /// 左栏清单 —— 顺序就是**制作顺序**（用户 2026-11-30 定）：
    /// 选项目 → 备素材 → 写剧情 → 配音 → 翻译 → 同步。
    ///
    /// Group / RequiresProject 决定界面怎么摆、什么时候禁用；
    /// 加一项时在这里加一行，左栏与门禁会自动跟上。
    /// </summary>
    public IReadOnlyList<ToolboxModuleDefinition> Modules { get; } =
    [
        new(ToolboxModuleKey.Workbench, "Workbench", "项目概览", ToolboxModuleCategory.Project, "项目列表、项目介绍与整体统计")
        {
            Group = ToolboxModuleGroup.Overview,
            RequiresProject = false
        },
        new(ToolboxModuleKey.AssetLibrary, "Assets", "素材", ToolboxModuleCategory.Asset, "背景、音频、视频、角色立绘与函数素材")
        {
            Group = ToolboxModuleGroup.Production
        },
        new(ToolboxModuleKey.StoryEditor, "Story", "剧情", ToolboxModuleCategory.Story, "章节正文与剧情编辑")
        {
            Group = ToolboxModuleGroup.Production
        },
        new(ToolboxModuleKey.Text, "Text", "文本", ToolboxModuleCategory.Story, "全项目剧情文本的表格：查找、批量修改、导出")
        {
            Group = ToolboxModuleGroup.Production
        },
        new(ToolboxModuleKey.Voice, "Voice", "语音", ToolboxModuleCategory.Story, "按章节维护配音映射")
        {
            Group = ToolboxModuleGroup.Production
        },
        new(ToolboxModuleKey.Localization, "Localization", "本地化", ToolboxModuleCategory.Story, "按章节维护目标语言文本")
        {
            Group = ToolboxModuleGroup.Production
        },
        new(ToolboxModuleKey.SourceFiles, "SourceFiles", "源文件", ToolboxModuleCategory.Story, "按素材用途存放的原始件")
        {
            Group = ToolboxModuleGroup.Production
        },
        new(ToolboxModuleKey.UnrealSync, "UnrealSync", "虚幻同步台", ToolboxModuleCategory.Integration, "工具箱数据与 Unreal 资源同步")
        {
            Group = ToolboxModuleGroup.Integration
        },
        new(ToolboxModuleKey.Collaboration, "Git", "协作", ToolboxModuleCategory.Integration, "版本管理、推送、更新与合并请求")
        {
            Group = ToolboxModuleGroup.Collaboration
        },
        new(ToolboxModuleKey.Toolbox, "Toolbox", "工具箱", ToolboxModuleCategory.Settings, "立绘规整、图集等加工工具（当前占位）")
        {
            Group = ToolboxModuleGroup.Footer,
            RequiresProject = false
        },
        new(ToolboxModuleKey.Settings, "Settings", "整体设置", ToolboxModuleCategory.Settings, "全局路径、辅助显示与工具箱偏好")
        {
            Group = ToolboxModuleGroup.Footer,
            RequiresProject = false
        }
    ];

    public ToolboxModuleKey SelectedModule
    {
        get => _selectedModule;
        set => SetProperty(ref _selectedModule, value);
    }

    public ToolboxModuleDefinition? FindModuleByTag(string tag)
    {
        foreach (var module in Modules)
        {
            if (string.Equals(module.Tag, tag, System.StringComparison.Ordinal))
            {
                return module;
            }
        }

        return null;
    }
}
