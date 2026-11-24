using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GalExcleTools.Views;

namespace GalExcleTools.Services;

internal sealed class FunctionDialogService
{
    private readonly IDialogService _dialogService;

    public FunctionDialogService(IDialogService dialogService)
    {
        _dialogService = dialogService;
    }

    public async Task<FunctionEntry?> SelectFunctionAsync(
        string title,
        IReadOnlyList<FunctionEntry> functions,
        string nextChoiceIndicator)
    {
        var selectionContent = StoryDialogContentFactory.CreateFunctionSelectionContent(
            functions,
            nextChoiceIndicator);
        var result = await _dialogService.ShowContentAsync(new ContentDialogRequest(
            title,
            selectionContent.Content,
            "确定",
            "取消",
            ConfigureDialog: selectionContent.AttachDialog));
        return result == DialogResultKind.Primary
            ? selectionContent.SelectedFunction
            : null;
    }
}
