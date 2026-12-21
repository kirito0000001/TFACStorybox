using System;
using System.IO;
using System.Threading.Tasks;
using GalExcleTools.Controls;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools
{
    public sealed partial class MainWindow
    {
        /// <summary>
        /// 标识值修改第一步：输入新值。空值、非法文件名、与当前相同，以及调用方追加的校验
        /// （重名目录等）不通过时不能进入下一步。
        /// </summary>
        private async Task<string?> PromptIdentityValueAsync(
            string title,
            string label,
            string oldValue,
            Func<string, string?>? validateExtra = null)
        {
            var inputBox = new TextBox
            {
                Header = $"新的{label}",
                Text = oldValue,
                PlaceholderText = $"输入新的{label}"
            };
            var validationText = new TextBlock
            {
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = GetThemeBrush("SystemFillColorCriticalBrush"),
                Visibility = Visibility.Collapsed
            };
            var panel = new StackPanel { Spacing = 8, MinWidth = 380 };
            panel.Children.Add(inputBox);
            panel.Children.Add(validationText);

            string? Validate(string? raw)
            {
                var value = (raw ?? string.Empty).Trim();
                if (value.Length == 0)
                {
                    return $"请输入新的{label}。";
                }

                if (value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                {
                    return "不能包含文件名非法字符（\\ / : * ? \" < > |）。";
                }

                if (value is "." or "..")
                {
                    return "名称不能是 . 或 ..。";
                }

                if (string.Equals(value, oldValue, StringComparison.OrdinalIgnoreCase))
                {
                    return $"和当前{label}相同。";
                }

                return validateExtra?.Invoke(value);
            }

            void UpdatePrimary(ContentDialog dialog)
            {
                var value = inputBox.Text.Trim();
                var error = Validate(inputBox.Text);
                dialog.IsPrimaryButtonEnabled = error is null;
                // 打开时预填的是旧值：这时只禁用按钮，不挂一条红色「和当前相同」。
                var showError = error is not null &&
                                !(value.Length > 0 &&
                                  string.Equals(value, oldValue, StringComparison.OrdinalIgnoreCase));
                validationText.Text = showError ? error! : string.Empty;
                validationText.Visibility = showError ? Visibility.Visible : Visibility.Collapsed;
            }

            var result = await ToolboxDialog.ShowWithResultAsync(
                RootGrid.XamlRoot,
                title,
                panel,
                "下一步",
                "取消",
                dialog =>
                {
                    dialog.PrimaryButtonClick += (_, args) =>
                    {
                        if (Validate(inputBox.Text) is not null)
                        {
                            args.Cancel = true;
                        }
                    };
                    inputBox.TextChanged += (_, _) => UpdatePrimary(dialog);
                    dialog.Opened += (_, _) =>
                    {
                        inputBox.Focus(FocusState.Programmatic);
                        inputBox.SelectAll();
                    };
                    UpdatePrimary(dialog);
                });
            if (result != ContentDialogResult.Primary)
            {
                return null;
            }

            var value = inputBox.Text.Trim();
            var finalError = Validate(value);
            if (finalError is not null)
            {
                ShowFloatingTip(InfoBarSeverity.Warning, $"无法修改{label}", finalError);
                return null;
            }

            return value;
        }

        /// <summary>
        /// 标识值修改第二步：列出影响范围，并要求逐字符输入新值本身才能确认。
        /// 中文名和英文代号都按原样比对（区分全半角/空格）。
        /// </summary>
        private async Task<bool> ConfirmIdentityChangeAsync(
            string title,
            string valueLabel,
            string oldValue,
            string newValue,
            string impactText,
            string confirmHeader,
            bool multilineValues = false)
        {
            var content = new StackPanel { Spacing = 10, MinWidth = 420 };
            content.Children.Add(new TextBlock
            {
                Text = multilineValues
                    ? $"{valueLabel}：\n{oldValue}\n→ {newValue}"
                    : $"{valueLabel}：{oldValue} → {newValue}",
                TextWrapping = TextWrapping.Wrap,
                FontWeight = FontWeights.SemiBold
            });
            content.Children.Add(new TextBlock
            {
                Text = impactText,
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.8
            });

            var confirmBox = new TextBox { Header = confirmHeader };
            content.Children.Add(confirmBox);
            content.Children.Add(CreateSecondaryText("输入一致后才能确认。"));

            bool Matches(string? typed)
            {
                return string.Equals(
                    (typed ?? string.Empty).Trim(),
                    newValue,
                    StringComparison.Ordinal);
            }

            var result = await ToolboxDialog.ShowWithResultAsync(
                RootGrid.XamlRoot,
                title,
                content,
                "确认修改",
                "取消",
                dialog =>
                {
                    dialog.PrimaryButtonClick += (_, args) =>
                    {
                        if (!Matches(confirmBox.Text))
                        {
                            args.Cancel = true;
                        }
                    };
                    confirmBox.TextChanged += (_, _) =>
                    {
                        dialog.IsPrimaryButtonEnabled = Matches(confirmBox.Text);
                    };
                    dialog.Opened += (_, _) => confirmBox.Focus(FocusState.Programmatic);
                    dialog.IsPrimaryButtonEnabled = Matches(confirmBox.Text);
                });
            return result == ContentDialogResult.Primary && Matches(confirmBox.Text);
        }
    }
}
