using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using QuickPin.Helpers;
using QuickPin.Models;

namespace QuickPin.Views;

public partial class BatchImportWindow : Window
{
    public sealed class CategoryOption
    {
        public long? Id { get; init; }
        public required string DisplayName { get; init; }
    }

    public List<ParsedTodoInput> RecognizedItems { get; private set; } = new();
    public long? SelectedCategoryId { get; private set; }

    public BatchImportWindow(
        IEnumerable<CategoryItem> categories,
        long? currentCategoryId,
        string initialText = "")
    {
        InitializeComponent();

        var options = new List<CategoryOption>
        {
            new() { Id = null, DisplayName = "未分类 (全部)" }
        };
        foreach (var c in categories)
        {
            options.Add(new CategoryOption { Id = c.Id, DisplayName = c.Name });
        }

        CategoryCombo.ItemsSource = options;
        CategoryCombo.SelectedItem = options.FirstOrDefault(o => o.Id == currentCategoryId) ?? options[0];

        if (!string.IsNullOrEmpty(initialText))
        {
            ImportTextBox.Text = initialText;
            ImportTextBox.CaretIndex = initialText.Length;
        }

        UpdatePreview();
        Loaded += (_, _) => ImportTextBox.Focus();
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void ImportTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        PlaceholderText.Visibility = string.IsNullOrEmpty(ImportTextBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
        UpdatePreview();
    }

    private void OptionChanged(object sender, RoutedEventArgs e) => UpdatePreview();

    private void UpdatePreview()
    {
        if (ImportTextBox is null || PreviewCountText is null || ConfirmImportButton is null)
            return;

        var splitPlain = SplitPlainLinesCheck?.IsChecked == true;
        RecognizedItems = TagParser.ParseImportText(ImportTextBox.Text, splitPlain);
        var count = RecognizedItems.Count;

        PreviewCountText.Text = $"已识别 {count} 条待办";
        ConfirmImportButton.Content = count > 0 ? $"一键添加 ({count})" : "一键添加";
        ConfirmImportButton.IsEnabled = count > 0;
    }

    private void ImportFileButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择要导入的文本或备忘录文件",
            Filter = "文本与备忘录 (*.txt;*.md;*.csv;*.log;*.org)|*.txt;*.md;*.csv;*.log;*.org|所有文件 (*.*)|*.*",
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            var text = ReadTextAutoEncoding(dialog.FileName);
            if (!string.IsNullOrWhiteSpace(ImportTextBox.Text))
            {
                ImportTextBox.Text = ImportTextBox.Text.TrimEnd() + Environment.NewLine + text;
            }
            else
            {
                ImportTextBox.Text = text;
            }
            StatusHintText.Text = $"已读取：{Path.GetFileName(dialog.FileName)}";
        }
        catch (Exception ex)
        {
            StatusHintText.Text = $"读取失败：{ex.Message}";
        }
    }

    private static string ReadTextAutoEncoding(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length == 0) return string.Empty;

        // Check UTF-8 / UTF-16 BOM
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

        // Try strict UTF-8 first; fall back to system ANSI/GBK for legacy Windows txt files
        try
        {
            var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            return strictUtf8.GetString(bytes);
        }
        catch
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(936).GetString(bytes);
        }
    }

    private void PasteClipboardButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Clipboard.ContainsText())
            {
                var text = Clipboard.GetText();
                if (!string.IsNullOrEmpty(text))
                {
                    ImportTextBox.Text = string.IsNullOrWhiteSpace(ImportTextBox.Text)
                        ? text
                        : ImportTextBox.Text.TrimEnd() + Environment.NewLine + text;
                    ImportTextBox.CaretIndex = ImportTextBox.Text.Length;
                }
            }
        }
        catch { }
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        ImportTextBox.Text = string.Empty;
        StatusHintText.Text = "提示：Ctrl+Enter 一键导入，Esc 取消";
    }

    private void ConfirmImportButton_Click(object sender, RoutedEventArgs e)
    {
        if (RecognizedItems.Count == 0) return;

        SelectedCategoryId = (CategoryCombo.SelectedItem as CategoryOption)?.Id;
        DialogResult = true;
        Close();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            Close();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            if (RecognizedItems.Count > 0)
            {
                ConfirmImportButton_Click(sender, e);
                e.Handled = true;
            }
        }
    }
}
