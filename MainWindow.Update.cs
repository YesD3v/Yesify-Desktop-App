// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using Yesify.ViewModels;

namespace Yesify;

/// <summary>
/// The update screen: like Settings, it opens over the blurred app (MainWindow.Overlays.cs). Its mark is the one
/// songs download with, and a button like it: download, pause, carry on, restart. What it says and does at each
/// step is in <see cref="MainViewModel"/> (MainViewModel.Update.cs); here are the notes.
/// </summary>
public partial class MainWindow
{
    private void InitUpdate()
    {
        Vm.PropertyChanged += OnUpdatePropertyChanged;
        RenderUpdateNotes();
        // Opened while there was no window (Yesify in the tray): it's waiting here.
        if (Vm.IsUpdateScreenOpen) Loaded += (_, _) => UpdateOverlays();
    }

    private void UnhookUpdate() => Vm.PropertyChanged -= OnUpdatePropertyChanged;

    private void OnUpdatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.AvailableUpdate)) RenderUpdateNotes();
    }

    // ---------------------------------------------------------------- what's new

    /// <summary>The notes are Markdown: headings, bullets and **bold** are drawn; the rest is plain text.</summary>
    private void RenderUpdateNotes()
    {
        UpdateNotes.Children.Clear();
        UpdateNotesScroller.ScrollToTop();
        var notes = Vm.AvailableUpdate?.Notes ?? "";
        var first = true;
        foreach (var raw in notes.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;

            if (line.StartsWith('#'))
            {
                var heading = new TextBlock
                {
                    FontSize = line.StartsWith("## ") ? 15.5 : 13.5, // a version, or a part of one
                    FontWeight = FontWeights.Bold,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, first ? 0 : line.StartsWith("## ") ? 24 : 16, 0, 4),
                };
                AddInlines(heading, line.TrimStart('#', ' '));
                UpdateNotes.Children.Add(heading);
            }
            else if (line.StartsWith("- ") || line.StartsWith("* "))
            {
                var row = new Grid { Margin = new Thickness(0, 4, 0, 0) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                var dot = new Ellipse
                {
                    Width = 4.5,
                    Height = 4.5,
                    VerticalAlignment = VerticalAlignment.Top,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(2, 7.5, 0, 0),
                };
                dot.SetResourceReference(Shape.FillProperty, "SubtleTextBrush");
                row.Children.Add(dot);
                var text = NoteText();
                AddInlines(text, line[2..]);
                Grid.SetColumn(text, 1);
                row.Children.Add(text);
                UpdateNotes.Children.Add(row);
            }
            else
            {
                var text = NoteText();
                text.Margin = new Thickness(0, first ? 6 : 8, 0, 0);
                AddInlines(text, line);
                UpdateNotes.Children.Add(text);
            }
            first = false;
        }
        if (UpdateNotes.Children.Count == 0)
        {
            var none = NoteText();
            none.Margin = new Thickness(0, 6, 0, 0);
            none.Text = L.T("Fixes and improvements.");
            UpdateNotes.Children.Add(none);
        }
    }

    private static TextBlock NoteText()
    {
        var text = new TextBlock { FontSize = 13, FontWeight = FontWeights.Normal, LineHeight = 19, TextWrapping = TextWrapping.Wrap };
        text.SetResourceReference(TextBlock.ForegroundProperty, "SubtleTextBrush");
        return text;
    }

    /// <summary>**bold** as bold, `code` and [links](url) as their text.</summary>
    private static void AddInlines(TextBlock block, string text)
    {
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\[([^\]]+)\]\([^)]*\)", "$1").Replace("`", "");
        var bold = false;
        foreach (var part in text.Split("**"))
        {
            if (part.Length > 0)
            {
                var run = new Run(part.Replace("*", ""));
                if (bold) { run.FontWeight = FontWeights.SemiBold; run.SetResourceReference(TextElement.ForegroundProperty, "TextBrush"); }
                block.Inlines.Add(run);
            }
            bold = !bold;
        }
    }
}
