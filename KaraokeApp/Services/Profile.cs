using System.Text;
using System.Text.Json;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Graphics.Platform;

namespace KaraokeApp.Services;

/// <summary>
/// Профиль пользователя: своё имя и своя аватарка. Хранится на телефоне, а копия лежит на тех же дисках,
/// что и резервная копия треков (Google Диск / Яндекс Диск, скрытая папка приложения), поэтому после
/// переустановки профиль возвращается сам.
/// </summary>
public static class Profile
{
    const string KName = "pf_name";
    const string KStamp = "pf_stamp";
    const string RemoteJson = "p_profile.json";
    const string RemoteAvatar = "p_avatar.jpg";

    public static event Action Changed;

    static string AvatarFile => Path.Combine(FileSystem.AppDataDirectory, "avatar.jpg");

    public static string Name => Preferences.Get(KName, "");
    public static string AvatarPath => File.Exists(AvatarFile) ? AvatarFile : null;
    public static bool HasAvatar => File.Exists(AvatarFile);

    /// <summary>Имя для показа: своё, а если не задано — по почте.</summary>
    public static string DisplayName
    {
        get
        {
            var n = Name;
            if (!string.IsNullOrWhiteSpace(n)) return n;
            return KaraokeApp.Controls.AvatarButton.NameFrom(Account.Email);
        }
    }

    public static void SetName(string name)
    {
        var nm = (name ?? "").Trim();
        if (nm.Length > 60) nm = nm.Substring(0, 60);
        Preferences.Set(KName, nm);
        Touch();
    }

    /// <summary>Принимает выбранную картинку, уменьшает до 512 px и сохраняет как аватарку.</summary>
    public static async Task SetAvatarAsync(Stream source)
    {
        byte[] data;
        using (var ms = new MemoryStream())
        {
            await source.CopyToAsync(ms);
            data = ms.ToArray();
        }
        byte[] jpg;
        try
        {
            using var inp = new MemoryStream(data);
            Microsoft.Maui.Graphics.IImage img = PlatformImage.FromStream(inp);
            using var small = img.Downsize(512, true);
            jpg = small.AsBytes(ImageFormat.Jpeg, 0.88f);
        }
        catch { jpg = data; }
        await File.WriteAllBytesAsync(AvatarFile, jpg);
        Touch();
    }

    public static void RemoveAvatar()
    {
        try { if (File.Exists(AvatarFile)) File.Delete(AvatarFile); } catch { }
        Touch();
    }

    static void Touch()
    {
        Preferences.Set(KStamp, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        MainThread.BeginInvokeOnMainThread(() => Changed?.Invoke());
        _ = SyncUpAsync();
    }

    // ----- копия на диск -----
    sealed class Card { public string Name { get; set; } public long Stamp { get; set; } public bool Avatar { get; set; } }

    static readonly SemaphoreSlim gate = new(1, 1);

    public static async Task SyncUpAsync()
    {
        if (!CloudBackup.HasStores) return;
        if (!await gate.WaitAsync(0)) return;
        try
        {
            var card = new Card { Name = Name, Stamp = Preferences.Get(KStamp, 0L), Avatar = HasAvatar };
            var json = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(card));
            foreach (var s in CloudBackup.Stores)
            {
                try
                {
                    var remote = await s.ListAsync(CancellationToken.None);
                    await s.UploadAsync(RemoteJson, () => new MemoryStream(json), json.Length, null, CancellationToken.None);
                    if (card.Avatar)
                    {
                        var bytes = await File.ReadAllBytesAsync(AvatarFile);
                        await s.UploadAsync(RemoteAvatar, () => new MemoryStream(bytes), bytes.Length, null, CancellationToken.None);
                    }
                    else if (remote.TryGetValue(RemoteAvatar, out var old))
                    {
                        await s.DeleteAsync(old, CancellationToken.None);
                    }
                }
                catch { }
            }
        }
        catch { }
        finally { gate.Release(); }
    }

    static bool restoreTried;

    /// <summary>Если на диске лежит более свежий профиль, забирает его (после переустановки и т. п.).</summary>
    public static async Task RestoreAsync()
    {
        if (restoreTried || !CloudBackup.HasStores) return;
        restoreTried = true;
        try
        {
            long mine = Preferences.Get(KStamp, 0L);
            foreach (var s in CloudBackup.Stores)
            {
                try
                {
                    var list = await s.ListAsync(CancellationToken.None);
                    if (!list.TryGetValue(RemoteJson, out var rj) || rj.Size <= 0 || rj.Size > 65536) continue;
                    string tmp = Path.Combine(FileSystem.CacheDirectory, "pf_" + Guid.NewGuid().ToString("N") + ".json");
                    await s.DownloadAsync(rj, tmp, null, CancellationToken.None);
                    Card card;
                    try { card = JsonSerializer.Deserialize<Card>(await File.ReadAllTextAsync(tmp)); }
                    finally { try { File.Delete(tmp); } catch { } }
                    // метка времени из облака недоверенная: «из будущего» блокировала бы все следующие обновления
                    long maxStamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 86400;
                    if (card == null || card.Stamp <= mine || card.Stamp > maxStamp) continue;
                    string cname = (card.Name ?? "").Trim();
                    if (cname.Length > 60) cname = cname.Substring(0, 60);
                    Preferences.Set(KName, cname);
                    Preferences.Set(KStamp, card.Stamp);
                    if (card.Avatar && list.TryGetValue(RemoteAvatar, out var ra) && ra.Size > 0 && ra.Size <= 8 * 1024 * 1024)
                        await s.DownloadAsync(ra, AvatarFile, null, CancellationToken.None);
                    else if (!card.Avatar) { try { if (File.Exists(AvatarFile)) File.Delete(AvatarFile); } catch { } }
                    MainThread.BeginInvokeOnMainThread(() => Changed?.Invoke());
                    return;
                }
                catch { }
            }
        }
        catch { }
    }
}
