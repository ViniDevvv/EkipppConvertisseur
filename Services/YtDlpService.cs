using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace EkipppConvertisseur.Services;

public static class YtDlpService
{
    private static readonly string YtDlpDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "EKIPPP", "yt-dlp");

    private static string YtDlpExe => Path.Combine(YtDlpDir, "yt-dlp.exe");

    public static bool IsReady { get; private set; }

    public static Task EnsureYtDlpAsync()
    {
        if (!Directory.Exists(YtDlpDir)) Directory.CreateDirectory(YtDlpDir);
        if (!File.Exists(YtDlpExe))
        {
            var bundled = Path.Combine(AppContext.BaseDirectory, "ytdlp_bin", "yt-dlp.exe");
            if (File.Exists(bundled))
                File.Copy(bundled, YtDlpExe, overwrite: true);
        }
        IsReady = File.Exists(YtDlpExe);
        return Task.CompletedTask;
    }

    public static bool IsYoutubeUrl(string text) =>
        Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) &&
        (uri.Host.Contains("youtube.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.Contains("youtu.be", StringComparison.OrdinalIgnoreCase));

    // Récupère le titre de la vidéo sans la télécharger (pour l'affichage dans la liste).
    // --print-to-file écrit directement sur le disque (encodage UTF-8 fiable), au lieu de lire
    // stdout via un pipe redirigé qui corrompt les caractères accentués/spéciaux dans cet environnement.
    public static async Task<string?> GetTitleAsync(string url, CancellationToken ct)
    {
        var tmpFile = Path.Combine(Path.GetTempPath(), "ekippp_title_" + Guid.NewGuid().ToString("N")[..8] + ".txt");
        try
        {
            var psi = new ProcessStartInfo(YtDlpExe,
                $"--print-to-file \"%(title)s\" \"{tmpFile}\" --no-playlist --no-warnings --skip-download \"{url}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi)!;
            await proc.WaitForExitAsync(ct);
            if (!File.Exists(tmpFile)) return null;
            var title = (await File.ReadAllTextAsync(tmpFile, System.Text.Encoding.UTF8, ct)).Trim();
            return string.IsNullOrWhiteSpace(title) ? null : title;
        }
        catch { return null; }
        finally { try { File.Delete(tmpFile); } catch { } }
    }

    // Télécharge l'audio d'une vidéo YouTube et l'extrait en MP3 dans outputDir.
    // Renvoie le chemin du fichier .mp3 produit.
    public static async Task<string> DownloadAsMp3Async(
        string url, string outputDir, int qualityKbps,
        IProgress<double>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(outputDir);
        var ffmpegDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EKIPPP", "ffmpeg");

        // Téléchargement + extraction dans un dossier temporaire caché : yt-dlp télécharge d'abord
        // l'audio brut (webm/m4a) PUIS le convertit en mp3 en supprimant l'original — ce fichier
        // intermédiaire ne doit jamais apparaître dans le dossier de sortie choisi par l'utilisateur
        // (ça se voyait comme un "doublon qui se supprime" dans l'Explorateur).
        var tempDir = Path.Combine(Path.GetTempPath(), "EkipppConvertisseur_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);

        try
        {
            var outTemplate = Path.Combine(tempDir, "%(title)s.%(ext)s");
            var args = $"-x --audio-format mp3 --audio-quality {qualityKbps}K --no-playlist " +
                       $"--ffmpeg-location \"{ffmpegDir}\" --no-warnings --newline " +
                       $"-o \"{outTemplate}\" \"{url}\"";

            var psi = new ProcessStartInfo(YtDlpExe, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            var progressRegex = new Regex(@"\[download\]\s+(\d+(?:\.\d+)?)%", RegexOptions.Compiled);

            using var proc = new Process { StartInfo = psi };
            proc.OutputDataReceived += (_, e) =>
            {
                if (string.IsNullOrEmpty(e.Data)) return;
                var m = progressRegex.Match(e.Data);
                if (m.Success && double.TryParse(m.Groups[1].Value, out var pct))
                    progress?.Report(Math.Clamp(pct, 0, 100) * 0.95); // 0-95% : téléchargement/extraction
            };
            proc.Start();
            proc.BeginOutputReadLine();
            var stderr = await proc.StandardError.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);

            // yt-dlp a déjà nettoyé son propre fichier intermédiaire à ce stade : il ne reste que le mp3 final.
            var tempMp3 = Directory.GetFiles(tempDir, "*.mp3").FirstOrDefault();

            if (proc.ExitCode != 0 || tempMp3 == null)
                throw new InvalidOperationException(
                    "Échec du téléchargement YouTube" + (string.IsNullOrWhiteSpace(stderr) ? "" : $" : {stderr[..Math.Min(200, stderr.Length)]}"));

            var finalPath = Path.Combine(outputDir, Path.GetFileName(tempMp3));
            finalPath = UniquePath(finalPath);
            File.Move(tempMp3, finalPath);

            progress?.Report(100);
            return finalPath;
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        int i = 2;
        string candidate;
        do { candidate = Path.Combine(dir, $"{name} ({i++}){ext}"); } while (File.Exists(candidate));
        return candidate;
    }
}
