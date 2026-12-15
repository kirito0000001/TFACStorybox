using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Services;

public interface IDialogService
{
    Task<DialogResultKind> ShowAsync(DialogRequest request, CancellationToken cancellationToken = default);

    Task<bool> ConfirmAsync(DialogRequest request, CancellationToken cancellationToken = default);

    Task<string?> PromptTextAsync(TextInputDialogRequest request, CancellationToken cancellationToken = default);

    Task<DialogResultKind> ShowContentAsync(ContentDialogRequest request, CancellationToken cancellationToken = default);

    Task<T?> SelectAsync<T>(SelectionDialogRequest<T> request, CancellationToken cancellationToken = default);

    /// <summary>
    /// 选择弹窗 + 一个附加勾选项（显示在列表上方）。取消返回 null。
    /// </summary>
    Task<SelectionDialogOptionResult<T>?> SelectWithOptionAsync<T>(
        SelectionDialogRequest<T> request,
        string optionLabel,
        bool optionChecked = false,
        CancellationToken cancellationToken = default);
}
