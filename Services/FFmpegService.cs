using System.IO;
using Xabe.FFmpeg;

namespace EkipppConvertisseur.Services;

public static class FFmpegService
{
    private static readonly string FfmpegDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "EKIPPP", "ffmpeg");

    public static bool IsReady { get; private set; }

    public static async Task EnsureFFmpegAsync(IProgress<string>? progress = null)
    {
        if (!Directory.Exists(FfmpegDir))
            Directory.CreateDirectory(FfmpegDir);

        var ffmpegExe  = Path.Combine(FfmpegDir, "ffmpeg.exe");
        var ffprobeExe = Path.Combine(FfmpegDir, "ffprobe.exe");
        if (!File.Exists(ffmpegExe) || !File.Exists(ffprobeExe))
        {
            var bundledFfmpeg  = Path.Combine(AppContext.BaseDirectory, "ffmpeg_bin", "ffmpeg.exe");
            var bundledFfprobe = Path.Combine(AppContext.BaseDirectory, "ffmpeg_bin", "ffprobe.exe");
            if (File.Exists(bundledFfmpeg) && File.Exists(bundledFfprobe))
            {
                progress?.Report("Installation de FFmpeg (une seule fois)...");
                File.Copy(bundledFfmpeg, ffmpegExe, overwrite: true);
                File.Copy(bundledFfprobe, ffprobeExe, overwrite: true);
            }
            else
            {
                progress?.Report("Téléchargement de FFmpeg (une seule fois)...");
                await Xabe.FFmpeg.Downloader.FFmpegDownloader.GetLatestVersion(
                    Xabe.FFmpeg.Downloader.FFmpegVersion.Official, FfmpegDir);
            }
        }

        FFmpeg.SetExecutablesPath(FfmpegDir);
        IsReady = true;
    }

    // qualityKbps : 320 (max), 256, 192, 128 (léger)
    public static async Task ConvertToMp3Async(
        string inputPath, string outputPath, int qualityKbps,
        IProgress<double>? progress, CancellationToken ct)
    {
        var info = await FFmpeg.GetMediaInfo(inputPath, ct);
        var totalSec = Math.Max(0.1, info.Duration.TotalSeconds);

        var conv = FFmpeg.Conversions.New()
            .AddParameter($"-i \"{inputPath}\"")
            .AddParameter($"-vn -c:a libmp3lame -b:a {qualityKbps}k")
            .SetOutput(outputPath)
            .SetOverwriteOutput(true);

        conv.OnProgress += (_, args) =>
            progress?.Report(Math.Clamp(args.Duration.TotalSeconds / totalSec * 100.0, 0, 100));

        await conv.Start(ct);
    }
}
