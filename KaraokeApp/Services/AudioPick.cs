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
            { DevicePlatform.Android, new[] { "*/*" } }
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
