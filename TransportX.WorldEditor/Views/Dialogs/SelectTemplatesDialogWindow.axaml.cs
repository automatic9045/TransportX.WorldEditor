using System;
using System.Collections.Generic;
using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;
using TransportX.WorldEditor.Services;

namespace TransportX.WorldEditor.Views.Dialogs;

/// <summary>
/// Modal dialog allowing the user to select which spline/junction templates to import
/// when a single hand-written <c>.csx</c> file defines multiple templates.
/// </summary>
public partial class SelectTemplatesDialogWindow : Window
{
    private readonly List<(CheckBox Box, StandaloneImportCandidate Candidate)> CandidateCheckBoxes = new();

    public SelectTemplatesDialogWindow()
    {
        InitializeComponent();
    }

    public void SetCandidates(string sourceFilePath, IReadOnlyList<StandaloneImportCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        string fileName = Path.GetFileName(sourceFilePath);
        HeaderTextBlock.Text = $"'{fileName}' には {candidates.Count} 件のテンプレートが定義されています。インポートするテンプレートを選択してください。";

        CandidateCheckBoxes.Clear();
        CandidatesPanel.Children.Clear();

        foreach (StandaloneImportCandidate candidate in candidates)
        {
            CheckBox checkBox = new()
            {
                Content = candidate.DisplayLabel,
                IsChecked = true,
                FontSize = 12.5,
            };
            checkBox.IsCheckedChanged += (_, _) => UpdateImportButtonState();
            CandidateCheckBoxes.Add((checkBox, candidate));
            CandidatesPanel.Children.Add(checkBox);
        }

        UpdateImportButtonState();
    }

    private void UpdateImportButtonState()
    {
        bool anySelected = false;
        foreach ((CheckBox box, _) in CandidateCheckBoxes)
        {
            if (box.IsChecked == true)
            {
                anySelected = true;
                break;
            }
        }

        ImportButton.IsEnabled = anySelected;
    }

    private void OnSelectAllClicked(object? sender, RoutedEventArgs e)
    {
        foreach ((CheckBox box, _) in CandidateCheckBoxes)
        {
            box.IsChecked = true;
        }
    }

    private void OnClearAllClicked(object? sender, RoutedEventArgs e)
    {
        foreach ((CheckBox box, _) in CandidateCheckBoxes)
        {
            box.IsChecked = false;
        }
    }

    private void OnImportClicked(object? sender, RoutedEventArgs e)
    {
        List<StandaloneImportCandidate> selected = new();
        foreach ((CheckBox box, StandaloneImportCandidate candidate) in CandidateCheckBoxes)
        {
            if (box.IsChecked == true)
            {
                selected.Add(candidate);
            }
        }

        Close(selected);
    }

    private void OnCancelClicked(object? sender, RoutedEventArgs e)
    {
        Close(null);
    }
}
