#if WINDOWS
namespace PhoneBox.Agent;

/// <summary>Uses Spotify's native Windows album art as the actual PhoneBox wallpaper.</summary>
public sealed class SpotifyWallpaperSync(
    MediaMonitor media, WallpaperStore wallpaper, ConfigStore config,
    ILogger<SpotifyWallpaperSync> log) : BackgroundService
{
    private readonly object _gate = new();
    private readonly string _backup = Path.Combine(config.DataDir, "wallpaper.spotify-backup");
    private readonly string _backupInfo = Path.Combine(config.DataDir, "wallpaper.spotify-backup-info");
    private string? _lastTrack;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                lock (_gate)
                {
                    if (!config.Get().Display.SpotifyAlbumArtWallpaper)
                    {
                        RestoreOriginal();
                        _lastTrack = null;
                    }
                }

                if (config.Get().Display.SpotifyAlbumArtWallpaper
                    && media.Snapshot() is { App: var app, Playing: true } snap
                    && string.Equals(app, "Spotify", StringComparison.OrdinalIgnoreCase)
                    && media.Art is { Bytes.Length: > 0 } art
                    && art.Bytes.Length <= WallpaperStore.MaxBytes)
                {
                    var track = $"{snap.SourceId}\u001f{snap.Title}\u001f{snap.Artist}\u001f{snap.ArtId}";
                    lock (_gate)
                    {
                        if (config.Get().Display.SpotifyAlbumArtWallpaper
                            && !string.Equals(track, _lastTrack, StringComparison.Ordinal))
                        {
                            SaveOriginalOnce();
                            var error = wallpaper.Save(art.Bytes);
                            if (error is null)
                            {
                                config.Touch();
                                _lastTrack = track;
                                log.LogInformation("Spotify wallpaper updated for {Artist} — {Title}", snap.Artist, snap.Title);
                            }
                            else log.LogWarning("Spotify wallpaper: {Error}", error);
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogWarning("Spotify wallpaper: {Message}", ex.Message); }

            try { await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    private void SaveOriginalOnce()
    {
        if (File.Exists(_backupInfo)) return;
        Directory.CreateDirectory(config.DataDir);
        var original = wallpaper.Read();
        if (original is null) { WriteAtomic(_backupInfo, "none"); return; }
        WriteAtomic(_backup, Convert.ToBase64String(original.Value.Bytes));
        WriteAtomic(_backupInfo, original.Value.ContentType);
    }

    private void RestoreOriginal()
    {
        if (!File.Exists(_backupInfo)) return;
        var kind = File.ReadAllText(_backupInfo).Trim();
        string? error;
        if (kind == "none") error = wallpaper.Remove();
        else if ((kind is "image/jpeg" or "image/png" or "image/webp") && File.Exists(_backup))
            error = wallpaper.Save(Convert.FromBase64String(File.ReadAllText(_backup)));
        else { log.LogWarning("Spotify wallpaper: backup metadata is invalid; retaining backup."); return; }

        if (error is not null) { log.LogWarning("Spotify wallpaper restore failed: {Error}", error); return; }
        config.Touch();
        TryDelete(_backup);
        TryDelete(_backupInfo);
        log.LogInformation("Spotify wallpaper: restored the previous wallpaper.");
    }

    private static void WriteAtomic(string path, string value)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, value);
        File.Move(temp, path, overwrite: true);
    }

    private static void TryDelete(string path) { try { File.Delete(path); } catch { } }
}
#endif
