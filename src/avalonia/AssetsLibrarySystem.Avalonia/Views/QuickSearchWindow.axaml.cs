using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using AssetsLibrarySystem.Avalonia;
using AssetsLibrarySystem.Application.Models;
using AssetsLibrarySystem.Avalonia.ViewModels;
using CommunityToolkit.Mvvm.Input;

namespace AssetsLibrarySystem.Avalonia.Views;

public partial class QuickSearchWindow : Window
{
    /// <summary>搜索框 + 状态/指标行 + 标题栏 + 底部边距的固定高度（不含结果列表）</summary>
    private const double HeaderHeight = 118;

    /// <summary>结果列表区最大高度（与 XAML 中 ScrollViewer.MaxHeight 保持一致）</summary>
    private const double ListMaxHeight = 420;

    /// <summary>窗口最大总高度</summary>
    private const double WindowMaxHeight = 600;

    public QuickSearchWindow()
    {
        InitializeComponent();
        Opened += (_, _) => FocusSearchBox();
        Closing += QuickSearchWindow_Closing;
        DataContextChanged += QuickSearchWindow_DataContextChanged;
    }

    private void QuickSearchWindow_DataContextChanged(object? sender, EventArgs e)
    {
        if (DataContext is not QuickSearchViewModel viewModel)
        {
            return;
        }

        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(QuickSearchViewModel.IsHistoryDropdownVisible)
                or nameof(QuickSearchViewModel.SearchStatus))
            {
                // 历史下拉展开/收起、搜索状态变化后，内容高度可能改变，等一帧布局完成再调窗口高度
                Dispatcher.UIThread.Post(UpdateWindowHeight);
            }
        };

        viewModel.SearchResults.CollectionChanged += (_, args) =>
        {
            // 只在新条目加入时调整（清空时交给 SearchStatus 变化兜底，
            // 避免搜索中窗口先收缩再撑开的闪跳）
            if (args.NewItems is { Count: > 0 })
            {
                Dispatcher.UIThread.Post(UpdateWindowHeight);
            }
        };
    }

    /// <summary>
    /// 根据内容（结果列表实际高度 + 历史下拉）调整窗口高度。
    /// 不用 SizeToContent：ScrollViewer 的期望高度依赖视口、视口又依赖窗口高度，
    /// 两者在 SizeToContent 下形成循环依赖，结果就绪后窗口不会自动撑开。
    /// </summary>
    private void UpdateWindowHeight()
    {
        if (!IsVisible || DataContext is not QuickSearchViewModel viewModel)
        {
            return;
        }

        var listHeight = ResultsScrollViewer.Extent.Height;
        if (listHeight <= 0 && viewModel.SearchResults.Count > 0)
        {
            // 布局尚未完成（Extent 还没更新）时兜底到最大高度，避免先收缩后弹跳
            listHeight = ListMaxHeight;
        }

        listHeight = Math.Min(listHeight, ListMaxHeight);

        double dropdownHeight = 0;
        if (viewModel.IsHistoryDropdownVisible && viewModel.HistorySuggestions.Count > 0)
        {
            // 每条历史建议约 32px + 间距/分隔线
            dropdownHeight = Math.Min(viewModel.HistorySuggestions.Count * 32.0 + 16.0, 240.0);
        }

        var target = Math.Min(HeaderHeight + listHeight + dropdownHeight, WindowMaxHeight);
        if (Math.Abs(Height - target) > 0.5)
        {
            Height = target;
        }
    }

    private void ResultsScrollViewer_ScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentDelta.Y != 0 || e.ViewportDelta.Y != 0)
        {
            UpdateWindowHeight();
        }
    }

    public void FocusSearchBox()
    {
        SearchTextBox.Focus();
        SearchTextBox.SelectAll();
    }

    private void QuickSearchWindow_Closing(object? sender, WindowClosingEventArgs e)
    {
        if (global::Avalonia.Application.Current is App app && app.ShellViewModel?.IsShuttingDown == false)
        {
            e.Cancel = true;
            Hide();
        }
    }

    private void QuickSearchWindow_Deactivated(object? sender, EventArgs e)
    {
        // 失焦自动隐藏已按用户要求默认关闭（2026-08-08）：
        // 快速检索窗打开后保持可见，便于对照素材；如需恢复，取消上方构造中的订阅即可
    }

    private void CloseWindow_Click(object? sender, RoutedEventArgs e)
    {
        Hide();
    }

    /// <summary>
    /// 窗口任意空白区域（含底部、状态区）按下左键可拖动窗口。
    /// 交互控件（TextBox/ComboBox/Button/ScrollViewer 滚动条）会自行处理 PointerPressed，
    /// 事件不会冒泡到这里，因此不影响它们的正常点击。
    /// </summary>
    private void RootBorder_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            BeginMoveDrag(e);
        }
    }

    private void SearchTextBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not QuickSearchViewModel viewModel)
            return;

        if (e.Key == Key.Enter)
        {
            if (viewModel.IsHistoryDropdownVisible)
            {
                // 回车时如果有历史建议，关闭下拉并直接搜索当前文本
                viewModel.IsHistoryDropdownVisible = false;
            }

            if (viewModel.ExecuteSearchCommand is IAsyncRelayCommand command)
            {
                _ = command.ExecuteAsync(null);
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (viewModel.IsHistoryDropdownVisible)
            {
                // 如果下拉可见，先关闭下拉
                viewModel.IsHistoryDropdownVisible = false;
                e.Handled = true;
                return;
            }

            // 搜索框为空时 Esc 隐藏窗口
            if (string.IsNullOrWhiteSpace(SearchTextBox.Text))
            {
                Hide();
                e.Handled = true;
                return;
            }

            // 搜索框有内容时 Esc 清空
            SearchTextBox.Text = string.Empty;
            e.Handled = true;
            return;
        }

        // 下箭头展开历史下拉
        if (e.Key == Key.Down && !viewModel.IsHistoryDropdownVisible && viewModel.HistorySuggestions.Count > 0)
        {
            viewModel.IsHistoryDropdownVisible = true;
            e.Handled = true;
        }
    }

    private void SearchTextBox_TextChanged(object? sender, global::Avalonia.Controls.TextChangedEventArgs e)
    {
        if (DataContext is QuickSearchViewModel viewModel)
        {
            viewModel.UpdateHistorySuggestions(SearchTextBox.Text);
        }
    }

    private void RevealSearchResult_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button ||
            button.CommandParameter is not AssetSearchDocument result ||
            DataContext is not QuickSearchViewModel viewModel)
        {
            return;
        }

        viewModel.RevealSearchResultInExplorerCommand.Execute(result);
    }
}
