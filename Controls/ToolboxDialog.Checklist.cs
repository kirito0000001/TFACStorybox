using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools.Controls;

/// <summary>
/// <see cref="ToolboxDialog"/> 的公共弹窗内容样式：分组勾选 + 两列排布 + 自定义项。
/// </summary>
internal static partial class ToolboxDialog
{
    /// <summary>
    /// 样式：分组勾选列表（固定项按分组两列排，最下方「自定义」区可输入、勾选、移除自定义项）。
    ///
    /// <para>【适用场景】选项是一组有限枚举、需要同时选多个、又允许多选之外的
    /// 自定义补充：项目平台、类型/标签、语言、内容提示。选项自带分组标题时最合适，
    /// 组内自动两列排布，勾选/取消通过 <see cref="Changed"/> 交给调用方保存。</para>
    ///
    /// <para>【不适用】单选（用 ComboBox / RadioButtons）、需要搜索或分页的大量选项
    /// （另做带搜索的列表），以及需要排序 / 拖拽的自定义列表（另做列表编辑器）。</para>
    /// </summary>
    internal sealed class ChecklistEditor
    {
        private readonly (string Group, string[] Items)[] _groups;
        private readonly HashSet<string> _selected;
        private readonly List<string> _custom = [];
        private readonly Dictionary<string, CheckBox> _knownChecks = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, CheckBox> _customChecks = new(StringComparer.OrdinalIgnoreCase);
        private readonly StackPanel _customPanel = new() { Spacing = 6 };
        private readonly TextBlock _customEmptyText;
        private readonly TextBox _customInput;
        private readonly Func<string, string> _normalizeCustomName;
        private bool _isSyncing;

        /// <summary>用户勾选或自定义项变化时触发（由调用方负责写盘/刷新摘要）。</summary>
        public event Action? Changed;

        /// <param name="groups">固定选项分组；组内按数组顺序两列排布。</param>
        /// <param name="initialSelected">已选值；不在固定选项里的值会归入自定义项并勾选。</param>
        /// <param name="host">把各分组和自定义区追加到这个容器里。</param>
        /// <param name="customInputPlaceholder">自定义输入框占位文字。</param>
        /// <param name="normalizeCustomName">自定义名称规整（例如把分隔符折叠成空格）；返回空串时忽略输入。</param>
        /// <param name="customEmptyHint">还没有自定义项时的提示。</param>
        public ChecklistEditor(
            (string Group, string[] Items)[] groups,
            IEnumerable<string> initialSelected,
            StackPanel host,
            string customInputPlaceholder,
            Func<string, string> normalizeCustomName,
            string customEmptyHint = "还没有自定义项。")
        {
            ArgumentNullException.ThrowIfNull(groups);
            ArgumentNullException.ThrowIfNull(initialSelected);
            ArgumentNullException.ThrowIfNull(host);
            ArgumentNullException.ThrowIfNull(normalizeCustomName);

            _groups = groups;
            _normalizeCustomName = normalizeCustomName;
            _selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var value in initialSelected)
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    continue;
                }

                var trimmed = value.Trim();
                var known = FindKnown(trimmed);
                if (known is not null)
                {
                    _selected.Add(known);
                    continue;
                }

                var normalized = normalizeCustomName(trimmed);
                if (normalized.Length == 0)
                {
                    continue;
                }

                var existingCustom = _custom.FirstOrDefault(item =>
                    string.Equals(item, normalized, StringComparison.OrdinalIgnoreCase));
                if (existingCustom is not null)
                {
                    _selected.Add(existingCustom);
                }
                else
                {
                    _custom.Add(normalized);
                    _selected.Add(normalized);
                }
            }

            foreach (var group in _groups)
            {
                var grid = new Grid { ColumnSpacing = 8, RowSpacing = 2 };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var rowCount = (group.Items.Length + 1) / 2;
                for (var rowIndex = 0; rowIndex < rowCount; rowIndex++)
                {
                    grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                }

                for (var index = 0; index < group.Items.Length; index++)
                {
                    var item = group.Items[index];
                    var checkBox = new CheckBox
                    {
                        Content = item,
                        IsChecked = _selected.Contains(item),
                        Tag = item
                    };
                    _knownChecks[item] = checkBox;
                    checkBox.Checked += (_, _) =>
                    {
                        if (_isSyncing)
                        {
                            return;
                        }

                        _selected.Add(item);
                        Changed?.Invoke();
                    };
                    checkBox.Unchecked += (_, _) =>
                    {
                        if (_isSyncing)
                        {
                            return;
                        }

                        _selected.Remove(item);
                        Changed?.Invoke();
                    };
                    Grid.SetRow(checkBox, index / 2);
                    Grid.SetColumn(checkBox, index % 2);
                    grid.Children.Add(checkBox);
                }

                host.Children.Add(ToolboxDialog.BuildSection(group.Group, grid));
            }

            _customEmptyText = CreateHint(customEmptyHint);
            _customPanel.Children.Add(_customEmptyText);
            _customInput = new TextBox
            {
                PlaceholderText = customInputPlaceholder,
                TextWrapping = TextWrapping.Wrap
            };
            var addButton = new Button { Content = "添加", MinWidth = 64 };
            var customInputRow = new Grid { ColumnSpacing = 8 };
            customInputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            customInputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            customInputRow.Children.Add(_customInput);
            Grid.SetColumn(addButton, 1);
            customInputRow.Children.Add(addButton);

            foreach (var customItem in _custom.ToList())
            {
                AddCustomRow(customItem);
            }

            UpdateCustomEmptyHint();
            host.Children.Add(ToolboxDialog.BuildSection("自定义", _customPanel, customInputRow));

            _customInput.KeyDown += (_, args) =>
            {
                if (args.Key == Windows.System.VirtualKey.Enter)
                {
                    AddCustomFromInput();
                    args.Handled = true;
                }
            };
            addButton.Click += (_, _) => AddCustomFromInput();
        }

        /// <summary>
        /// 按固定分组顺序输出当前选中值（自定义选中项排在后面）；
        /// 用于写回字符串或列表字段。未勾选的自定义项不会返回。
        /// </summary>
        public List<string> GetSelectedValues()
        {
            var selectedSet = new HashSet<string>(_selected, StringComparer.OrdinalIgnoreCase);
            var result = new List<string>();
            foreach (var group in _groups)
            {
                foreach (var item in group.Items)
                {
                    if (selectedSet.Contains(item) && !result.Contains(item, StringComparer.OrdinalIgnoreCase))
                    {
                        result.Add(item);
                    }
                }
            }

            foreach (var customItem in _custom)
            {
                if (string.IsNullOrWhiteSpace(customItem))
                {
                    continue;
                }

                var trimmed = customItem.Trim();
                if (selectedSet.Contains(trimmed) && !result.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                {
                    result.Add(trimmed);
                }
            }

            return result;
        }

        private static TextBlock CreateHint(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush
            };
        }

        private string? FindKnown(string name)
        {
            foreach (var group in _groups)
            {
                foreach (var item in group.Items)
                {
                    if (string.Equals(item, name, StringComparison.OrdinalIgnoreCase))
                    {
                        return item;
                    }
                }
            }

            return null;
        }

        private void AddCustomRow(string name)
        {
            var checkBox = new CheckBox
            {
                Content = name,
                IsChecked = _selected.Contains(name),
                Tag = name
            };
            var removeButton = new Button { Content = "移除" };
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(checkBox);
            Grid.SetColumn(removeButton, 1);
            row.Children.Add(removeButton);

            _customChecks[name] = checkBox;
            checkBox.Checked += (_, _) =>
            {
                if (_isSyncing)
                {
                    return;
                }

                _selected.Add(name);
                Changed?.Invoke();
            };
            checkBox.Unchecked += (_, _) =>
            {
                if (_isSyncing)
                {
                    return;
                }

                _selected.Remove(name);
                Changed?.Invoke();
            };
            removeButton.Click += (_, _) =>
            {
                _selected.Remove(name);
                _custom.RemoveAll(existing =>
                    string.Equals(existing, name, StringComparison.OrdinalIgnoreCase));
                _customChecks.Remove(name);
                _customPanel.Children.Remove(row);
                UpdateCustomEmptyHint();
                Changed?.Invoke();
            };

            _customPanel.Children.Add(row);
        }

        private void AddCustomFromInput()
        {
            var name = _normalizeCustomName(_customInput.Text);
            if (name.Length == 0)
            {
                return;
            }

            var known = FindKnown(name);
            if (known is not null)
            {
                if (_knownChecks.TryGetValue(known, out var knownCheck))
                {
                    SetChecked(knownCheck);
                }

                _selected.Add(known);
                _customInput.Text = string.Empty;
                Changed?.Invoke();
                return;
            }

            var existingCustom = _custom.FirstOrDefault(existing =>
                string.Equals(existing, name, StringComparison.OrdinalIgnoreCase));
            if (existingCustom is not null)
            {
                if (_customChecks.TryGetValue(existingCustom, out var customCheck))
                {
                    SetChecked(customCheck);
                }

                _selected.Add(existingCustom);
                _customInput.Text = string.Empty;
                Changed?.Invoke();
                return;
            }

            _custom.Add(name);
            _selected.Add(name);
            AddCustomRow(name);
            UpdateCustomEmptyHint();
            _customInput.Text = string.Empty;
            Changed?.Invoke();
        }

        private void SetChecked(CheckBox checkBox)
        {
            _isSyncing = true;
            try
            {
                checkBox.IsChecked = true;
            }
            finally
            {
                _isSyncing = false;
            }
        }

        private void UpdateCustomEmptyHint()
        {
            _customEmptyText.Visibility = _custom.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
