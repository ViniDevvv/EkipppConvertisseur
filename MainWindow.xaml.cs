using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using EkipppConvertisseur.Services;
using Microsoft.Win32;

namespace EkipppConvertisseur;

public class FileItem : INotifyPropertyChanged
{
    public required string Source { get; init; } // chemin local ou URL YouTube
    public bool IsUrl { get; init; }

    private string _fileName = "";
    public string FileName { get => _fileName; set { _fileName = value; OnPropertyChanged(); } }

    private string _statusText = "En attente";
    public string StatusText { get => _statusText; set { _statusText = value; OnPropertyChanged(); } }

    private string _statusIcon = "⏳";
    public string StatusIcon { get => _statusIcon; set { _statusIcon = value; OnPropertyChanged(); } }

    private double _progress;
    public double Progress { get => _progress; set { _progress = value; OnPropertyChanged(); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? n = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

public partial class MainWindow : Window
{
    private static readonly string[] SupportedExt = { ".mp4", ".mov", ".mkv", ".avi", ".wmv", ".webm", ".m4v" };

    private readonly ObservableCollection<FileItem> _files = new();
    private string? _outputFolder;
    private bool _converting;

    public MainWindow()
    {
        InitializeComponent();
        FilesList.ItemsSource = _files;
        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        QualityCombo.SelectedIndex = 1; // 256 kbps par défaut
        StatusText.Text = "Préparation de FFmpeg...";
        var progress = new Progress<string>(msg => Dispatcher.Invoke(() => StatusText.Text = msg));
        try
        {
            await FFmpegService.EnsureFFmpegAsync(progress);
            await YtDlpService.EnsureYtDlpAsync();
            StatusText.Text = "Prêt.";
        }
        catch { StatusText.Text = "Erreur : FFmpeg indisponible."; }
    }

    // ── Fenêtre custom ──────────────────────────────────────────────────
    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) DragMove();
    }
    private void BtnMin_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void BtnDiscord_Click(object sender, RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://discord.gg/YUKQRUj9Qs") { UseShellExecute = true }); }
        catch { }
    }

    // ── Glisser-déposer ─────────────────────────────────────────────────
    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            AddFiles(paths);
    }

    private void DropZone_Click(object sender, MouseButtonEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choisir des vidéos",
            Filter = "Vidéos|*.mp4;*.mov;*.mkv;*.avi;*.wmv;*.webm;*.m4v|Tous les fichiers|*.*",
            Multiselect = true
        };
        if (dlg.ShowDialog() == true) AddFiles(dlg.FileNames);
    }

    private void AddFiles(string[] paths)
    {
        foreach (var path in paths)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (!SupportedExt.Contains(ext)) continue;
            if (_files.Any(f => !f.IsUrl && f.Source == path)) continue;
            _files.Add(new FileItem { Source = path, IsUrl = false, FileName = Path.GetFileName(path) });
        }
        RefreshQueueState();
    }

    // ── Lien YouTube ────────────────────────────────────────────────────
    private async void BtnAddUrl_Click(object sender, RoutedEventArgs e)
    {
        var url = UrlInput.Text.Trim();
        if (string.IsNullOrEmpty(url)) return;

        if (!YtDlpService.IsYoutubeUrl(url))
        {
            StatusText.Text = "Lien YouTube invalide.";
            return;
        }
        if (_files.Any(f => f.IsUrl && f.Source == url)) { UrlInput.Text = ""; return; }

        var item = new FileItem { Source = url, IsUrl = true, FileName = url };
        _files.Add(item);
        UrlInput.Text = "";
        RefreshQueueState();

        var title = await YtDlpService.GetTitleAsync(url, CancellationToken.None);
        if (title != null) item.FileName = title;
    }

    private void UrlInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) BtnAddUrl_Click(sender, e);
    }

    private void BtnRemoveItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is FileItem item)
        {
            _files.Remove(item);
            RefreshQueueState();
        }
    }

    private void RefreshQueueState()
    {
        BtnConvert.IsEnabled = _files.Count > 0 && !_converting;
        StatusText.Text = $"{_files.Count} élément(s) prêt(s).";
        EmptyState.Visibility = _files.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    // ── Dossier de sortie ───────────────────────────────────────────────
    private void BtnOutputFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Choisir le dossier de sortie" };
        if (dlg.ShowDialog() == true)
        {
            _outputFolder = dlg.FolderName;
            BtnOutputFolder.Content = _outputFolder;
        }
    }

    // ── Conversion ──────────────────────────────────────────────────────
    private async void BtnConvert_Click(object sender, RoutedEventArgs e)
    {
        if (_converting || _files.Count == 0) return;
        _converting = true;
        BtnConvert.IsEnabled = false;

        int quality = QualityCombo.SelectedIndex switch
        {
            0 => 320, 1 => 256, 2 => 192, 3 => 128, _ => 256
        };

        int done = 0, failed = 0;
        foreach (var item in _files)
        {
            item.StatusText = item.IsUrl ? "Téléchargement..." : "Conversion en cours...";
            item.StatusIcon = "🔄";
            try
            {
                var progress = new Progress<double>(pct => item.Progress = pct);

                if (item.IsUrl)
                {
                    var outDir = _outputFolder ?? Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
                    var produced = await YtDlpService.DownloadAsMp3Async(item.Source, outDir, quality, progress, CancellationToken.None);
                    item.FileName = Path.GetFileNameWithoutExtension(produced);
                }
                else
                {
                    var outDir = _outputFolder ?? Path.GetDirectoryName(item.Source) ?? "";
                    var outPath = Path.Combine(outDir, Path.GetFileNameWithoutExtension(item.Source) + ".mp3");
                    await FFmpegService.ConvertToMp3Async(item.Source, outPath, quality, progress, CancellationToken.None);
                }

                item.Progress = 100;
                item.StatusText = "Terminé ✓";
                item.StatusIcon = "✅";
                done++;
            }
            catch (Exception ex)
            {
                item.StatusText = "Échec : " + ex.Message;
                item.StatusIcon = "❌";
                failed++;
            }
        }

        StatusText.Text = failed == 0
            ? $"{done} élément(s) converti(s) avec succès."
            : $"{done} réussi(s), {failed} échec(s).";
        _converting = false;
        BtnConvert.IsEnabled = _files.Count > 0;
    }
}
