namespace KaraokeApp.Services;

/// <summary>Выбор аудиофайла на телефоне и копирование во временную папку приложения.</summary>
public static class AudioPick
{
    /// <returns>(путь к копии, исходное имя файла) или (null, null), если отменили.</returns>
    public static async Task<(string path, string name)> PickAsync(string title = "Выберите песню")
    {
        // любые файлы: многие треки с обложкой Android помечает как видео (mp4/m4a),
        // и с фильтром audio/* их нельзя было выбрать
        var types = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
        {
            { DevicePlatform.Android, new[] { "*/*" } },
            { DevicePlatform.iOS, new[] { "public.audio", "public.mp3", "public.mpeg-4-audio", "com.apple.m4a-audio", "public.aiff-audio", "com.microsoft.waveform-audio", "org.xiph.flac", "public.mpeg-4", "public.movie" } }
        });
        var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = title, FileTypes = types });
        if (file == null) return (null, null);

        var ext = Path.GetExtension(file.FileName);
        var dest = Path.Combine(FileSystem.CacheDirectory, "input_" + Guid.NewGuid().ToString("N") + ext);
        await using (var src = await file.OpenReadAsync())
        await using (var dst = File.Create(dest))
        {
            await src.CopyToAsync(dst);
        }
        return (dest, file.FileName);
    }
}
