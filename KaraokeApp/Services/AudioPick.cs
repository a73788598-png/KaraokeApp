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

        // расширение из имени файла — недоверенное: только буквы/цифры, короткое (никаких «/», «..»)
        var ext = Path.GetExtension(file.FileName ?? "") ?? "";
        if (ext.Length > 8 || ext.Length < 2 || !ext.Skip(1).All(char.IsLetterOrDigit)) ext = ".bin";
        var dest = Path.Combine(FileSystem.CacheDirectory, "input_" + Guid.NewGuid().ToString("N") + ext);
        const long MaxBytes = 1L << 30; // 1 ГБ — защита от случайного огромного файла и переполнения памяти
        try
        {
            await using (var src = await file.OpenReadAsync())
            await using (var dst = File.Create(dest))
            {
                var buf = new byte[81920];
                long total = 0;
                int n;
                while ((n = await src.ReadAsync(buf, 0, buf.Length)) > 0)
                {
                    total += n;
                    if (total > MaxBytes) throw new IOException("Файл слишком большой (больше 1 ГБ)");
                    await dst.WriteAsync(buf, 0, n);
                }
            }
        }
        catch
        {
            try { if (File.Exists(dest)) File.Delete(dest); } catch { }
            throw;
        }
        return (dest, file.FileName);
    }
}
