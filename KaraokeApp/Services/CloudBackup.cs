using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using KaraokeApp.Models;

namespace KaraokeApp.Services;

// ===================================================================================
//  Резервная копия библиотеки на ЛИЧНЫЕ диски пользователя (Google Диск, позже Яндекс Диск).
//  Файлы лежат в скрытой папке приложения на диске самого человека — не на нашем сервере,
//  и никому, кроме него, недоступны. Пароли и токены в приложении не вводятся: вход идёт
//  в окне браузера, токен обновления хранится в SecureStorage.
// ===================================================================================

public class StorageFullException : Exception { public StorageFullException() : base("На диске не хватает места.") { } }
public class ReauthException : Exception { public ReauthException(string m) : base(m) { } }

/// <summary>Предельные размеры того, что принимаем из облака (имена/размеры оттуда недоверенные).</summary>
internal static class CloudLimits
{
    public const long MaxFile = 3L << 30;      // 3 ГБ на файл
    public const long MaxManifest = 4L << 20;  // 4 МБ на описание трека / профиль
    public const int MaxTracks = 5000;
    public static void CheckUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps)
            throw new Exception("Сервер диска дал небезопасный адрес.");
    }
}

public sealed class RemoteFile
{
    public string Id;
    public string Name;
    public long Size;
}

public interface IBackupStore
{
    string Slot { get; }
    string Title { get; }
    Task<long> FreeBytesAsync(CancellationToken ct);
    Task<Dictionary<string, RemoteFile>> ListAsync(CancellationToken ct);
    Task UploadAsync(string name, Func<Stream> open, long length, Action<long> progress, CancellationToken ct);
    Task DownloadAsync(RemoteFile file, string destPath, Action<long> progress, CancellationToken ct);
    Task DeleteAsync(RemoteFile file, CancellationToken ct);
}

/// <summary>Google Диск, скрытая папка приложения (appDataFolder). Нужные права: drive.appdata.</summary>
public sealed class GoogleDriveStore : IBackupStore
{
#if IOS
    const string ClientId = "938391071985-8g7ivogi6c1hpjdpc6o7e0bp8ds9dcr4.apps.googleusercontent.com";
    const string Redirect = "com.googleusercontent.apps.938391071985-8g7ivogi6c1hpjdpc6o7e0bp8ds9dcr4:/oauth2redirect";
#else
    const string ClientId = "938391071985-tkfoaovd74hvapfe0kmfq0qu0t68f9an.apps.googleusercontent.com";
    const string Redirect = "com.karaoke.app:/oauth2redirect";
#endif
    const string Scope = "https://www.googleapis.com/auth/drive.appdata openid email";
    const int Chunk = 8 * 1024 * 1024; // кратно 256 КиБ — требование Google

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };

    public string Slot { get; }
    public string Email { get; }
    public string Title => "Google Диск · " + Email;

    string access;
    DateTime accessExp = DateTime.MinValue;

    public GoogleDriveStore(string slot, string email) { Slot = slot; Email = email; }

    static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    static JsonElement JwtPayload(string jwt)
    {
        var p = jwt.Split('.')[1].Replace('-', '+').Replace('_', '/');
        p = p.PadRight(p.Length + (4 - p.Length % 4) % 4, '=');
        using var d = JsonDocument.Parse(Convert.FromBase64String(p));
        return d.RootElement.Clone();
    }

    static string Short(string s) => s == null ? "" : (s.Length > 200 ? s.Substring(0, 200) : s);

    /// <summary>Окно входа Google: человек сам выбирает аккаунт и разрешает доступ к папке приложения.</summary>
    public static async Task<GoogleDriveStore> ConnectAsync()
    {
        string verifier = B64Url(RandomNumberGenerator.GetBytes(48));
        string challenge = B64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        string state = B64Url(RandomNumberGenerator.GetBytes(16));
        string url = "https://accounts.google.com/o/oauth2/v2/auth?client_id=" + ClientId +
            "&redirect_uri=" + Uri.EscapeDataString(Redirect) +
            "&response_type=code&scope=" + Uri.EscapeDataString(Scope) +
            "&code_challenge=" + challenge + "&code_challenge_method=S256&state=" + state +
            "&access_type=offline&prompt=" + Uri.EscapeDataString("select_account consent");

        WebAuthenticatorResult res;
        try
        {
            res = await WebAuthenticator.Default.AuthenticateAsync(new WebAuthenticatorOptions
            {
                Url = new Uri(url),
                CallbackUrl = new Uri(Redirect)
            });
        }
        catch (TaskCanceledException) { throw new Exception("Подключение отменено."); }

        if (!res.Properties.TryGetValue("code", out var code) || string.IsNullOrEmpty(code))
        {
            res.Properties.TryGetValue("error", out var err);
            throw new Exception("Google не вернул код входа" + (err != null ? ": " + err : "."));
        }
        if (!res.Properties.TryGetValue("state", out var st) || st != state) throw new Exception("Ответ Google не прошёл проверку.");

        var resp = await Http.PostAsync("https://oauth2.googleapis.com/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = ClientId,
            ["code"] = code,
            ["code_verifier"] = verifier,
            ["redirect_uri"] = Redirect,
            ["grant_type"] = "authorization_code"
        }));
        var raw = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode) throw new Exception("Google отказал: " + Short(raw));

        using var d = JsonDocument.Parse(raw);
        var root = d.RootElement;
        string scope = root.TryGetProperty("scope", out var sc) ? sc.GetString() ?? "" : "";
        if (!scope.Contains("drive.appdata")) throw new Exception("Нужно разрешить доступ к папке приложения на Google Диске. Попробуйте ещё раз и оставьте галочку включённой.");
        if (!root.TryGetProperty("refresh_token", out var rtEl) || string.IsNullOrEmpty(rtEl.GetString()))
            throw new Exception("Google не выдал постоянный доступ. Откройте myaccount.google.com/permissions, уберите доступ KaraNova и подключитесь заново.");

        var payload = JwtPayload(root.GetProperty("id_token").GetString());
        string sub = payload.GetProperty("sub").GetString();
        string email = payload.TryGetProperty("email", out var em) ? em.GetString() : sub;
        string slot = "g" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sub))).Substring(0, 10).ToLowerInvariant();

        await SecureStorage.Default.SetAsync("bk_rt_" + slot, rtEl.GetString());
        var store = new GoogleDriveStore(slot, email);
        store.access = root.GetProperty("access_token").GetString();
        store.accessExp = DateTime.UtcNow.AddSeconds(root.GetProperty("expires_in").GetInt32() - 120);
        return store;
    }

    public static void Forget(string slot)
    {
        // при отключении диска отзываем токен у Google (чтобы он не оставался действующим), потом стираем у себя
        try
        {
            string rt = null;
            try { rt = SecureStorage.Default.GetAsync("bk_rt_" + slot).GetAwaiter().GetResult(); } catch { }
            if (!string.IsNullOrEmpty(rt))
                _ = Task.Run(async () =>
                {
                    try
                    {
                        using var h = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                        await h.PostAsync("https://oauth2.googleapis.com/revoke", new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = rt }));
                    }
                    catch { }
                });
        }
        catch { }
        try { SecureStorage.Default.Remove("bk_rt_" + slot); } catch { }
    }

    async Task<string> TokenAsync(CancellationToken ct)
    {
        if (access != null && DateTime.UtcNow < accessExp) return access;
        string rt = null;
        try { rt = await SecureStorage.Default.GetAsync("bk_rt_" + Slot); } catch { }
        if (string.IsNullOrEmpty(rt)) throw new ReauthException("Нужно заново подключить " + Email + ".");
        var r = await Http.PostAsync("https://oauth2.googleapis.com/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = ClientId,
            ["refresh_token"] = rt,
            ["grant_type"] = "refresh_token"
        }), ct);
        var raw = await r.Content.ReadAsStringAsync(ct);
        if (!r.IsSuccessStatusCode)
        {
            if (raw.Contains("invalid_grant") || raw.Contains("unauthorized_client")) throw new ReauthException("Доступ к " + Email + " отозван или истёк. Подключите диск заново.");
            throw new Exception("Google отказал: " + Short(raw));
        }
        using var d = JsonDocument.Parse(raw);
        access = d.RootElement.GetProperty("access_token").GetString();
        accessExp = DateTime.UtcNow.AddSeconds(d.RootElement.GetProperty("expires_in").GetInt32() - 120);
        return access;
    }

    async Task<HttpResponseMessage> SendAsync(HttpMethod m, string url, HttpContent content, CancellationToken ct,
        HttpCompletionOption opt = HttpCompletionOption.ResponseContentRead)
    {
        var req = new HttpRequestMessage(m, url) { Content = content };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(ct));
        return await Http.SendAsync(req, opt, ct);
    }

    async Task Check(HttpResponseMessage r)
    {
        if (r.IsSuccessStatusCode) return;
        string body = "";
        try { body = await r.Content.ReadAsStringAsync(); } catch { }
        int code = (int)r.StatusCode;
        if (code == 403 && body.Contains("storageQuotaExceeded")) throw new StorageFullException();
        if (code == 401) { access = null; throw new ReauthException("Доступ к " + Email + " не подтверждён. Подключите диск заново."); }
        throw new Exception("Google Диск: " + code + " " + Short(body));
    }

    public async Task<long> FreeBytesAsync(CancellationToken ct)
    {
        using var r = await SendAsync(HttpMethod.Get, "https://www.googleapis.com/drive/v3/about?fields=storageQuota", null, ct);
        await Check(r);
        using var d = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
        var q = d.RootElement.GetProperty("storageQuota");
        long usage = q.TryGetProperty("usage", out var u) && long.TryParse(u.GetString(), out var uu) ? uu : 0;
        if (!q.TryGetProperty("limit", out var l) || !long.TryParse(l.GetString(), out var limit)) return long.MaxValue / 4;
        return Math.Max(0, limit - usage);
    }

    public async Task<Dictionary<string, RemoteFile>> ListAsync(CancellationToken ct)
    {
        var res = new Dictionary<string, RemoteFile>();
        string page = null;
        do
        {
            string url = "https://www.googleapis.com/drive/v3/files?spaces=appDataFolder&pageSize=1000&fields=" +
                Uri.EscapeDataString("nextPageToken,files(id,name,size)") + (page != null ? "&pageToken=" + Uri.EscapeDataString(page) : "");
            using var r = await SendAsync(HttpMethod.Get, url, null, ct);
            await Check(r);
            using var d = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
            if (d.RootElement.TryGetProperty("files", out var files))
                foreach (var f in files.EnumerateArray())
                {
                    string name = f.GetProperty("name").GetString();
                    long size = f.TryGetProperty("size", out var sz) && long.TryParse(sz.GetString(), out var s) ? s : 0;
                    res[name] = new RemoteFile { Id = f.GetProperty("id").GetString(), Name = name, Size = size };
                }
            page = d.RootElement.TryGetProperty("nextPageToken", out var np) ? np.GetString() : null;
        } while (page != null);
        return res;
    }

    static long CommittedBytes(HttpResponseMessage r)
    {
        // «Range: bytes=0-N» — сколько байт Google уже принял; нет заголовка — ещё ничего
        string v = null;
        try
        {
            if (r.Headers.TryGetValues("Range", out var hv)) v = string.Join(",", hv);
            else if (r.Content != null && r.Content.Headers.TryGetValues("Range", out var cv)) v = string.Join(",", cv);
        }
        catch { }
        if (string.IsNullOrEmpty(v)) return 0;
        var m = Regex.Match(v, @"bytes=\d+-(\d+)");
        return m.Success ? long.Parse(m.Groups[1].Value) + 1 : 0;
    }

    async Task<long> QueryOffsetAsync(string session, long length, CancellationToken ct)
    {
        using var q = new HttpRequestMessage(HttpMethod.Put, session) { Content = new ByteArrayContent(Array.Empty<byte>()) };
        q.Content.Headers.ContentRange = new ContentRangeHeaderValue(length);
        using var r = await Http.SendAsync(q, ct);
        if ((int)r.StatusCode == 308) return CommittedBytes(r);
        if (r.IsSuccessStatusCode) return length;
        await Check(r);
        return 0;
    }

    public async Task UploadAsync(string name, Func<Stream> open, long length, Action<long> progress, CancellationToken ct)
    {
        if (length <= 0) return;
        string session;
        using (var start = new HttpRequestMessage(HttpMethod.Post, "https://www.googleapis.com/upload/drive/v3/files?uploadType=resumable&fields=id"))
        {
            start.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(ct));
            start.Headers.TryAddWithoutValidation("X-Upload-Content-Type", "application/octet-stream");
            start.Headers.TryAddWithoutValidation("X-Upload-Content-Length", length.ToString());
            start.Content = new StringContent(JsonSerializer.Serialize(new { name, parents = new[] { "appDataFolder" } }), Encoding.UTF8, "application/json");
            using var r = await Http.SendAsync(start, ct);
            await Check(r);
            session = r.Headers.Location?.ToString();
            if (string.IsNullOrEmpty(session)) throw new Exception("Google Диск не дал адрес для загрузки.");
            CloudLimits.CheckUrl(session);
        }

        using var s = open();
        var buf = new byte[Chunk];
        long sent = 0;
        int fails = 0;
        while (sent < length)
        {
            ct.ThrowIfCancellationRequested();
            if (s.CanSeek) s.Seek(sent, SeekOrigin.Begin);
            int n = 0;
            while (n < buf.Length)
            {
                int k = await s.ReadAsync(buf.AsMemory(n, buf.Length - n), ct);
                if (k <= 0) break;
                n += k;
            }
            if (n == 0) throw new IOException("Файл оказался короче, чем ожидалось.");
            try
            {
                using var put = new HttpRequestMessage(HttpMethod.Put, session) { Content = new ByteArrayContent(buf, 0, n) };
                put.Content.Headers.ContentRange = new ContentRangeHeaderValue(sent, sent + n - 1, length);
                using var resp = await Http.SendAsync(put, ct);
                int code = (int)resp.StatusCode;
                if (code == 308)
                {
                    sent += n; // порция кратна 256 КиБ — Google принимает её целиком
                    fails = 0;
                    progress?.Invoke(sent);
                    continue;
                }
                if (resp.IsSuccessStatusCode) { progress?.Invoke(length); return; }
                if (code >= 500 || code == 429) throw new HttpRequestException("Сервер Google ответил " + code);
                await Check(resp);
                throw new Exception("Google Диск: " + code);
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is IOException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
            {
                if (++fails > 4) throw;
                await Task.Delay(1500 * fails, ct);
                sent = await QueryOffsetAsync(session, length, ct);
                progress?.Invoke(sent);
            }
        }
        progress?.Invoke(length);
    }

    public async Task DownloadAsync(RemoteFile file, string destPath, Action<long> progress, CancellationToken ct)
    {
        using var r = await SendAsync(HttpMethod.Get, "https://www.googleapis.com/drive/v3/files/" + Uri.EscapeDataString(file.Id) + "?alt=media",
            null, ct, HttpCompletionOption.ResponseHeadersRead);
        await Check(r);
        string part = destPath + ".part";
        Directory.CreateDirectory(Path.GetDirectoryName(destPath));
        long total = 0;
        using (var fs = File.Create(part))
        using (var src = await r.Content.ReadAsStreamAsync(ct))
        {
            var buf = new byte[256 * 1024];
            int k;
            while ((k = await src.ReadAsync(buf.AsMemory(0, buf.Length), ct)) > 0)
            {
                await fs.WriteAsync(buf.AsMemory(0, k), ct);
                total += k;
                if (total > CloudLimits.MaxFile || (file.Size > 0 && total > file.Size)) throw new IOException("Файл на диске больше заявленного размера.");
                progress?.Invoke(total);
            }
        }
        if (file.Size > 0 && total != file.Size)
        {
            try { File.Delete(part); } catch { }
            throw new IOException("Файл скачался не полностью.");
        }
        File.Move(part, destPath, true);
    }

    public async Task DeleteAsync(RemoteFile file, CancellationToken ct)
    {
        using var r = await SendAsync(HttpMethod.Delete, "https://www.googleapis.com/drive/v3/files/" + Uri.EscapeDataString(file.Id), null, ct);
        if ((int)r.StatusCode == 404) return;
        await Check(r);
    }
}

/// <summary>Яндекс Диск, папка приложения (Диск/Приложения/KaraNova). Право: cloud_api:disk.app_folder.</summary>
public sealed class YandexDiskStore : IBackupStore
{
    /// <summary>ID приложения из oauth.yandex.ru. Это не секрет. Пока приложение не зарегистрировано — подключение выключено.</summary>
    public const string ClientId = "a77338a678cc4cb88c08097eb2f9f6c9";
    public static bool Configured => !ClientId.StartsWith("YANDEX_", StringComparison.Ordinal);
    const string Redirect = "com.karaoke.app://yandex";
    const string Scope = "cloud_api:disk.app_folder login:info";
    const string Api = "https://cloud-api.yandex.net/v1/disk";

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(20) };

    public string Slot { get; }
    public string Login { get; }
    public string Title => "Яндекс Диск · " + Login;

    string access;
    DateTime accessExp = DateTime.MinValue;

    public YandexDiskStore(string slot, string login) { Slot = slot; Login = login; }

    static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    static string Short(string s) => s == null ? "" : (s.Length > 200 ? s.Substring(0, 200) : s);

    sealed class Saved { public string Access { get; set; } public string Refresh { get; set; } public long Expires { get; set; } }

    public static async Task<YandexDiskStore> ConnectAsync()
    {
        if (!Configured) throw new Exception("Яндекс Диск пока не настроен в приложении.");
        string verifier = B64Url(RandomNumberGenerator.GetBytes(48));
        string challenge = B64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        string state = B64Url(RandomNumberGenerator.GetBytes(16));
        string url = "https://oauth.yandex.ru/authorize?response_type=code&client_id=" + ClientId +
            "&redirect_uri=" + Uri.EscapeDataString(Redirect) +
            "&scope=" + Uri.EscapeDataString(Scope) +
            "&code_challenge=" + challenge + "&code_challenge_method=S256&state=" + state +
            "&force_confirm=yes";
        WebAuthenticatorResult res;
        try
        {
            res = await WebAuthenticator.Default.AuthenticateAsync(new WebAuthenticatorOptions { Url = new Uri(url), CallbackUrl = new Uri(Redirect) });
        }
        catch (TaskCanceledException) { throw new Exception("Подключение отменено."); }
        if (!res.Properties.TryGetValue("code", out var code) || string.IsNullOrEmpty(code))
        {
            res.Properties.TryGetValue("error_description", out var err);
            throw new Exception("Яндекс не вернул код входа" + (err != null ? ": " + err : "."));
        }
        if (!res.Properties.TryGetValue("state", out var st) || st != state) throw new Exception("Ответ Яндекса не прошёл проверку.");

        var resp = await Http.PostAsync("https://oauth.yandex.ru/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["client_id"] = ClientId,
            ["code_verifier"] = verifier
        }));
        var raw = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode) throw new Exception("Яндекс отказал: " + Short(raw));
        using var d = JsonDocument.Parse(raw);
        var saved = new Saved
        {
            Access = d.RootElement.GetProperty("access_token").GetString(),
            Refresh = d.RootElement.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null,
            Expires = DateTimeOffset.UtcNow.AddSeconds(d.RootElement.GetProperty("expires_in").GetInt64() - 3600).ToUnixTimeSeconds()
        };

        // кто это: логин и постоянный ID
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://login.yandex.ru/info?format=json");
        req.Headers.TryAddWithoutValidation("Authorization", "OAuth " + saved.Access);
        using var ir = await Http.SendAsync(req);
        var iraw = await ir.Content.ReadAsStringAsync();
        if (!ir.IsSuccessStatusCode) throw new Exception("Яндекс не назвал аккаунт: " + Short(iraw));
        using var id = JsonDocument.Parse(iraw);
        string uid = id.RootElement.GetProperty("id").GetString();
        string login = id.RootElement.TryGetProperty("login", out var lg) ? lg.GetString() : uid;
        string slot = "y" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(uid))).Substring(0, 10).ToLowerInvariant();

        await SecureStorage.Default.SetAsync("bk_yt_" + slot, JsonSerializer.Serialize(saved));
        var store = new YandexDiskStore(slot, login);
        store.access = saved.Access;
        store.accessExp = DateTime.UtcNow.AddSeconds(Math.Max(60, saved.Expires - DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        return store;
    }

    public static void Forget(string slot)
    {
        try { SecureStorage.Default.Remove("bk_yt_" + slot); } catch { }
    }

    async Task<string> TokenAsync(CancellationToken ct)
    {
        if (access != null && DateTime.UtcNow < accessExp) return access;
        Saved sv = null;
        try { var j = await SecureStorage.Default.GetAsync("bk_yt_" + Slot); if (!string.IsNullOrEmpty(j)) sv = JsonSerializer.Deserialize<Saved>(j); } catch { }
        if (sv == null || string.IsNullOrEmpty(sv.Access)) throw new ReauthException("Нужно заново подключить Яндекс Диск (" + Login + ").");
        if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() < sv.Expires)
        {
            access = sv.Access;
            accessExp = DateTime.UtcNow.AddSeconds(Math.Max(60, sv.Expires - DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
            return access;
        }
        if (!string.IsNullOrEmpty(sv.Refresh))
        {
            try
            {
                var r = await Http.PostAsync("https://oauth.yandex.ru/token", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token", ["refresh_token"] = sv.Refresh, ["client_id"] = ClientId
                }), ct);
                var raw = await r.Content.ReadAsStringAsync(ct);
                if (r.IsSuccessStatusCode)
                {
                    using var d = JsonDocument.Parse(raw);
                    sv.Access = d.RootElement.GetProperty("access_token").GetString();
                    if (d.RootElement.TryGetProperty("refresh_token", out var nr) && !string.IsNullOrEmpty(nr.GetString())) sv.Refresh = nr.GetString();
                    sv.Expires = DateTimeOffset.UtcNow.AddSeconds(d.RootElement.GetProperty("expires_in").GetInt64() - 3600).ToUnixTimeSeconds();
                    await SecureStorage.Default.SetAsync("bk_yt_" + Slot, JsonSerializer.Serialize(sv));
                    access = sv.Access;
                    accessExp = DateTime.UtcNow.AddSeconds(Math.Max(60, sv.Expires - DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
                    return access;
                }
            }
            catch (HttpRequestException) { throw; }
        }
        throw new ReauthException("Доступ к Яндекс Диску (" + Login + ") истёк. Подключите диск заново.");
    }

    async Task<HttpResponseMessage> SendAsync(HttpMethod m, string url, CancellationToken ct, HttpCompletionOption opt = HttpCompletionOption.ResponseContentRead)
    {
        var req = new HttpRequestMessage(m, url);
        req.Headers.TryAddWithoutValidation("Authorization", "OAuth " + await TokenAsync(ct));
        return await Http.SendAsync(req, opt, ct);
    }

    async Task Check(HttpResponseMessage r)
    {
        if (r.IsSuccessStatusCode) return;
        string body = "";
        try { body = await r.Content.ReadAsStringAsync(); } catch { }
        int code = (int)r.StatusCode;
        if (code == 507) throw new StorageFullException();
        if (code == 401) { access = null; throw new ReauthException("Яндекс не подтвердил доступ. Подключите диск заново."); }
        throw new Exception("Яндекс Диск: " + code + " " + Short(body));
    }

    static string P(string name) => Uri.EscapeDataString("app:/" + name);

    /// <summary>Условное «место неизвестно»: очень большое число, чтобы выбор диска не считал его заполненным.</summary>
    public const long UnknownSpace = 1L << 52;

    public async Task<long> FreeBytesAsync(CancellationToken ct)
    {
        // У приложения доступ только к своей папке, а общие сведения о месте на Диске требуют отдельного права.
        // Если Яндекс его не даёт, место узнать нельзя: это не ошибка, копирование идёт, а нехватку места покажет сама загрузка (507).
        try
        {
            using var r = await SendAsync(HttpMethod.Get, Api + "/?fields=total_space,used_space", ct);
            int code = (int)r.StatusCode;
            if (code == 401) { access = null; throw new ReauthException("Яндекс не подтвердил доступ. Подключите диск заново."); }
            if (!r.IsSuccessStatusCode) return UnknownSpace;
            using var d = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
            long total = d.RootElement.GetProperty("total_space").GetInt64();
            long used = d.RootElement.GetProperty("used_space").GetInt64();
            return Math.Max(0, total - used);
        }
        catch (ReauthException) { throw; }
        catch (HttpRequestException) { throw; }
        catch (TaskCanceledException) { throw; }
        catch (Exception) { return UnknownSpace; }
    }

    public async Task<Dictionary<string, RemoteFile>> ListAsync(CancellationToken ct)
    {
        var res = new Dictionary<string, RemoteFile>();
        int offset = 0;
        while (true)
        {
            using var r = await SendAsync(HttpMethod.Get, Api + "/resources?path=" + Uri.EscapeDataString("app:/") + "&limit=1000&offset=" + offset +
                "&fields=" + Uri.EscapeDataString("_embedded.items.name,_embedded.items.size,_embedded.items.type,_embedded.total"), ct);
            if ((int)r.StatusCode == 404) return res; // папки приложения ещё нет
            await Check(r);
            using var d = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
            if (!d.RootElement.TryGetProperty("_embedded", out var emb)) return res;
            int n = 0;
            foreach (var it in emb.GetProperty("items").EnumerateArray())
            {
                n++;
                if (it.TryGetProperty("type", out var ty) && ty.GetString() != "file") continue;
                string name = it.GetProperty("name").GetString();
                long size = it.TryGetProperty("size", out var sz) ? sz.GetInt64() : 0;
                res[name] = new RemoteFile { Id = name, Name = name, Size = size };
            }
            long total = emb.TryGetProperty("total", out var tt) ? tt.GetInt64() : n;
            offset += n;
            if (n == 0 || offset >= total) break;
        }
        return res;
    }

    sealed class ProgressStream : Stream
    {
        readonly Stream inner; readonly Action<long> cb; long pos;
        public ProgressStream(Stream s, Action<long> c) { inner = s; cb = c; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) { int k = inner.Read(buffer, offset, count); pos += k; cb?.Invoke(pos); return k; }
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) { int k = await inner.ReadAsync(buffer, offset, count, ct); pos += k; cb?.Invoke(pos); return k; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) { int k = await inner.ReadAsync(buffer, ct); pos += k; cb?.Invoke(pos); return k; }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }

    public async Task UploadAsync(string name, Func<Stream> open, long length, Action<long> progress, CancellationToken ct)
    {
        if (length <= 0) return;
        string href;
        using (var r = await SendAsync(HttpMethod.Get, Api + "/resources/upload?overwrite=true&path=" + P(name), ct))
        {
            await Check(r);
            using var d = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
            href = d.RootElement.GetProperty("href").GetString();
            CloudLimits.CheckUrl(href);
        }
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var s = new ProgressStream(open(), progress);
                using var put = new HttpRequestMessage(HttpMethod.Put, href) { Content = new StreamContent(s, 81920) };
                put.Content.Headers.ContentLength = length;
                using var resp = await Http.SendAsync(put, ct);
                int code = (int)resp.StatusCode;
                if (code == 201 || code == 202 || code == 200) { progress?.Invoke(length); return; }
                if (code == 507) throw new StorageFullException();
                if (code >= 500 || code == 429) throw new HttpRequestException("Яндекс ответил " + code);
                throw new Exception("Яндекс Диск: " + code);
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is IOException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
            {
                if (attempt >= 3) throw;
                await Task.Delay(2000 * (attempt + 1), ct);
            }
        }
    }

    public async Task DownloadAsync(RemoteFile file, string destPath, Action<long> progress, CancellationToken ct)
    {
        string href;
        using (var r = await SendAsync(HttpMethod.Get, Api + "/resources/download?path=" + P(file.Name), ct))
        {
            await Check(r);
            using var d = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
            href = d.RootElement.GetProperty("href").GetString();
            CloudLimits.CheckUrl(href);
        }
        using var resp = await Http.GetAsync(href, HttpCompletionOption.ResponseHeadersRead, ct);
        await Check(resp);
        string part = destPath + ".part";
        Directory.CreateDirectory(Path.GetDirectoryName(destPath));
        long total = 0;
        using (var fs = File.Create(part))
        using (var src = await resp.Content.ReadAsStreamAsync(ct))
        {
            var buf = new byte[256 * 1024];
            int k;
            while ((k = await src.ReadAsync(buf.AsMemory(0, buf.Length), ct)) > 0)
            {
                await fs.WriteAsync(buf.AsMemory(0, k), ct);
                total += k;
                if (total > CloudLimits.MaxFile || (file.Size > 0 && total > file.Size)) throw new IOException("Файл на диске больше заявленного размера.");
                progress?.Invoke(total);
            }
        }
        if (file.Size > 0 && total != file.Size)
        {
            try { File.Delete(part); } catch { }
            throw new IOException("Файл скачался не полностью.");
        }
        File.Move(part, destPath, true);
    }

    public async Task DeleteAsync(RemoteFile file, CancellationToken ct)
    {
        using var r = await SendAsync(HttpMethod.Delete, Api + "/resources?permanently=true&path=" + P(file.Name), ct);
        if ((int)r.StatusCode == 404) return;
        await Check(r);
    }
}

public sealed class BackupStoreInfo
{
    public string Kind { get; set; } = "gdrive";
    public string Slot { get; set; }
    public string Email { get; set; }
}

public sealed class BackupTrackState
{
    public string Slot { get; set; }
    public string Meta { get; set; }
    public string AudioSig { get; set; }
}

public sealed class BackupManifest
{
    public int V { get; set; } = 1;
    public TrackItem Track { get; set; }
    public Dictionary<string, long> Files { get; set; } = new();
}

public sealed class RestorableTrack
{
    public string Id;
    public TrackItem Track;
    public IBackupStore Store;
    public Dictionary<string, RemoteFile> Files = new();
    public long Bytes;
}

public static class CloudBackup
{
    static readonly SemaphoreSlim Gate = new(1, 1);
    static readonly object L = new();
    static readonly Dictionary<string, IBackupStore> cache = new();
    static CancellationTokenSource sched;
    static CancellationTokenSource runCts;
    static bool initialized;

    public static string Status { get; private set; } = "";
    public static bool Running => Gate.CurrentCount == 0;
    public static event Action Changed;

    /// <summary>Вопрос с кнопками «Да/Нет» (задаётся в AppShell).</summary>
    public static Func<string, string, string, string, Task<bool>> Ask;
    public static Func<string, string, Task> Tell;

    // ---------- настройки ----------
    /// <summary>Как часто копировать: daily, weekly, monthly, yearly, never.</summary>
    public static string Freq
    {
        get => Preferences.Get("backup_freq", "daily");
        set { Preferences.Set("backup_freq", value); Reschedule(); Changed?.Invoke(); }
    }
    /// <summary>Время суток для копии, минут от полуночи (по умолчанию 4:30).</summary>
    public static int TimeMin
    {
        get => Preferences.Get("backup_time", 270);
        set { Preferences.Set("backup_time", value); Reschedule(); Changed?.Invoke(); }
    }
    public static bool Auto => Freq != "never";
    public static DateTime? LastOk
    {
        get { long t = Preferences.Get("backup_last", 0L); return t == 0 ? null : new DateTime(t, DateTimeKind.Local); }
    }
    static void MarkOk() { Preferences.Set("backup_last", DateTime.Now.Ticks); Reschedule(); }

    public static string FreqTitle(string f) => f switch
    {
        "weekly" => "Еженедельно", "monthly" => "Ежемесячно", "yearly" => "Ежегодно", "never" => "Никогда", _ => "Ежедневно"
    };

    /// <summary>Когда по расписанию пора делать следующую копию (null — никогда).</summary>
    public static DateTime? NextDue()
    {
        if (Freq == "never") return null;
        var at = TimeSpan.FromMinutes(TimeMin);
        var last = LastOk;
        if (last == null) return DateTime.Now.Date + at;
        var d = last.Value.Date;
        d = Freq switch { "weekly" => d.AddDays(7), "monthly" => d.AddMonths(1), "yearly" => d.AddYears(1), _ => d.AddDays(1) };
        return d + at;
    }

    /// <summary>Пора ли делать копию прямо сейчас (например, телефон был выключен в назначенное время).</summary>
    public static void RunIfDue()
    {
        var n = NextDue();
        if (n == null || !HasStores || n.Value > DateTime.Now) return;
        _ = Task.Run(() => RunAsync(false));
    }

    /// <summary>Переставить будильник Android на ближайшее время копии.</summary>
    public static void Reschedule()
    {
        try
        {
#if ANDROID
            var n = NextDue();
            if (n == null || !HasStores) { KaraokeApp.BackupAlarm.Cancel(); return; }
            var t = n.Value;
            var now = DateTime.Now;
            if (t <= now.AddMinutes(1))
            {
                t = now.Date + TimeSpan.FromMinutes(TimeMin);
                if (t <= now.AddMinutes(1)) t = t.AddDays(1);
            }
            KaraokeApp.BackupAlarm.Set(t);
#endif
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("Reschedule: " + ex); }
    }
    public static bool UseWifi { get => Preferences.Get("backup_use_wifi", true); set => Preferences.Set("backup_use_wifi", value); }
    public static bool UseMobile { get => Preferences.Get("backup_use_mobile", !Preferences.Get("backup_wifi", true)); set => Preferences.Set("backup_use_mobile", value); }

    static T Read<T>(string key, T def)
    {
        try { var s = Preferences.Get(key, ""); return string.IsNullOrEmpty(s) ? def : (JsonSerializer.Deserialize<T>(s) ?? def); }
        catch { return def; }
    }
    static void Write(string key, object v) => Preferences.Set(key, JsonSerializer.Serialize(v));

    static List<BackupStoreInfo> Infos => Read(L_Stores, new List<BackupStoreInfo>());
    const string L_Stores = "backup_stores";
    static Dictionary<string, BackupTrackState> States { get => Read("backup_state", new Dictionary<string, BackupTrackState>()); }
    static void SaveStates(Dictionary<string, BackupTrackState> s) => Write("backup_state", s);
    static HashSet<string> Full => Read("backup_full", new HashSet<string>());
    static void MarkFull(string slot) { var f = Full; f.Add(slot); Write("backup_full", f); }
    static void ClearFull() => Preferences.Remove("backup_full");

    public static bool HasStores => Infos.Count > 0;
    public static IReadOnlyList<IBackupStore> Stores => Infos.Select(GetStore).ToList();

    static IBackupStore GetStore(BackupStoreInfo i)
    {
        lock (L)
        {
            if (!cache.TryGetValue(i.Slot, out var s))
                cache[i.Slot] = s = i.Kind == "yandex" ? new YandexDiskStore(i.Slot, i.Email) : new GoogleDriveStore(i.Slot, i.Email);
            return s;
        }
    }

    static void SetStatus(string s) { Status = s; Changed?.Invoke(); }

    // ---------- запуск ----------
    public static void Init()
    {
        if (initialized) return;
        initialized = true;
        Library.Removed += OnRemoved;
        Library.Saved += OnLibrarySaved;
        Reschedule();
        _ = Task.Run(async () => { await Task.Delay(30000); RunIfDue(); });
    }

    // ---------- быстрое сохранение правок: текст, отметки подпевок, избранное ----------
    // Звук не трогаем (он по расписанию): на диск уходит только маленькое описание трека, чтобы правки не терялись.
    static CancellationTokenSource metaCts;

    static void OnLibrarySaved()
    {
        if (!HasStores) return;
        CancellationToken t;
        lock (L)
        {
            metaCts?.Cancel();
            metaCts = new CancellationTokenSource();
            t = metaCts.Token;
        }
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(20000, t); await SyncMetaAsync(); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine("CloudBackup meta: " + ex); }
        });
    }

    static async Task SyncMetaAsync()
    {
        var infos = Infos;
        if (infos.Count == 0) return;
        if (OnWifi() ? !UseWifi : !UseMobile) return;
        if (!await Gate.WaitAsync(0)) { OnLibrarySaved(); return; } // идёт полное копирование — вернёмся позже
        try
        {
            var stores = infos.Select(GetStore).ToList();
            var states = States;
            var todo = Library.Items.ToList().Where(t =>
                HasAudio(t) && states.TryGetValue(t.Id, out var st) && stores.Any(x => x.Slot == st.Slot)
                && st.AudioSig == AudioSigOf(t) && st.Meta != MetaOf(t)).ToList();
            if (todo.Count == 0) return;
            var listings = new Dictionary<string, Dictionary<string, RemoteFile>>();
            foreach (var t in todo)
            {
                int res = await BackupTrackAsync(t, stores, listings, CancellationToken.None);
                if (res != 0) break;
            }
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("CloudBackup meta: " + ex); }
        finally { Gate.Release(); }
    }

    public static void ScheduleRun(int seconds)
    {
        if (!Auto || !HasStores) return;
        CancellationToken t;
        lock (L)
        {
            sched?.Cancel();
            sched = new CancellationTokenSource();
            t = sched.Token;
        }
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(seconds * 1000, t); await RunAsync(false); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine("CloudBackup: " + ex); }
        });
    }

    public static void Stop() { try { runCts?.Cancel(); } catch { } }

    static bool OnWifi()
    {
        try
        {
            var p = Connectivity.Current.ConnectionProfiles;
            return p.Contains(ConnectionProfile.WiFi) || p.Contains(ConnectionProfile.Ethernet);
        }
        catch { return true; }
    }

    // ---------- подключение дисков ----------
    public static async Task<IBackupStore> AddGoogleAsync()
    {
        var st = await GoogleDriveStore.ConnectAsync();
        var infos = Infos;
        if (!infos.Any(x => x.Slot == st.Slot)) infos.Add(new BackupStoreInfo { Slot = st.Slot, Email = st.Email });
        Write(L_Stores, infos);
        lock (L) cache[st.Slot] = st;
        var full = Full; full.Remove(st.Slot); Write("backup_full", full);
        SetStatus("Подключено: " + st.Email);
        Reschedule();
        ScheduleRun(3);
        return st;
    }

    public static async Task<IBackupStore> AddYandexAsync()
    {
        var st = await YandexDiskStore.ConnectAsync();
        var infos = Infos;
        if (!infos.Any(x => x.Slot == st.Slot)) infos.Add(new BackupStoreInfo { Kind = "yandex", Slot = st.Slot, Email = st.Login });
        Write(L_Stores, infos);
        lock (L) cache[st.Slot] = st;
        var full = Full; full.Remove(st.Slot); Write("backup_full", full);
        SetStatus("Подключено: " + st.Login);
        Reschedule();
        ScheduleRun(3);
        return st;
    }

    public static void Remove(string slot)
    {
        var infos = Infos;
        if (infos.FirstOrDefault(x => x.Slot == slot)?.Kind == "yandex") YandexDiskStore.Forget(slot); else GoogleDriveStore.Forget(slot);
        infos.RemoveAll(x => x.Slot == slot);
        Write(L_Stores, infos);
        lock (L) cache.Remove(slot);
        var s = States;
        foreach (var k in s.Where(x => x.Value.Slot == slot).Select(x => x.Key).ToList()) s.Remove(k);
        SaveStates(s);
        var f = Full; f.Remove(slot); Write("backup_full", f);
        SetStatus("Диск отключён. Файлы на нём остались нетронутыми.");
        Reschedule();
    }

    public static async Task<List<(IBackupStore store, string free)>> FreeSpaceAsync(CancellationToken ct = default)
    {
        var res = new List<(IBackupStore, string)>();
        foreach (var s in Stores)
        {
            string text;
            try
            {
                long b = await s.FreeBytesAsync(ct);
                if (s is YandexDiskStore && b >= YandexDiskStore.UnknownSpace) text = "копируется в папку приложения (свободное место Яндекс не сообщает)";
                else text = b > (1L << 50) ? "без ограничений" : "свободно " + (b / 1073741824.0).ToString("0.0") + " ГБ";
            }
            catch (ReauthException ex) { text = ex.Message; }
            catch (Exception) { text = "не удалось проверить"; }
            res.Add((s, text));
        }
        ClearFull(); // человек мог освободить место — пробуем снова
        return res;
    }

    // ---------- что нужно копировать ----------
    static List<(string name, string path)> FilesOf(TrackItem t)
    {
        var l = new List<(string, string)>
        {
            ("lead.pcm", Library.LeadPath(t.Id)),
            ("back.pcm", Library.BackPath(t.Id)),
            ("music.pcm", Library.MusicPath(t.Id))
        };
        if (File.Exists(Library.EnvPath(t.Id))) l.Add(("env.bin", Library.EnvPath(t.Id)));
        var c = t.CoverFile;
        if (c != null) l.Add(("cover", c));
        return l;
    }

    static bool HasAudio(TrackItem t) =>
        !string.IsNullOrWhiteSpace(t.Id) && File.Exists(Library.LeadPath(t.Id)) && File.Exists(Library.BackPath(t.Id)) && File.Exists(Library.MusicPath(t.Id));

    static string MetaOf(TrackItem t)
    {
        var h = SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(t)));
        return Convert.ToHexString(h).Substring(0, 16);
    }

    static string AudioSigOf(TrackItem t)
    {
        var sb = new StringBuilder();
        foreach (var p in new[] { Library.LeadPath(t.Id), Library.BackPath(t.Id), Library.MusicPath(t.Id), Library.EnvPath(t.Id) })
        {
            try
            {
                var fi = new FileInfo(p);
                sb.Append(fi.Exists ? fi.Length + ":" + fi.LastWriteTimeUtc.Ticks : "-").Append('|');
            }
            catch { sb.Append("?|"); }
        }
        return sb.ToString();
    }

    static bool NeedsWork(TrackItem t, Dictionary<string, BackupTrackState> states, List<IBackupStore> stores)
    {
        if (!HasAudio(t)) return false;
        if (!states.TryGetValue(t.Id, out var st)) return true;
        if (!stores.Any(s => s.Slot == st.Slot)) return true;
        return st.Meta != MetaOf(t) || st.AudioSig != AudioSigOf(t);
    }

    static async Task<Dictionary<string, RemoteFile>> ListingAsync(IBackupStore s, Dictionary<string, Dictionary<string, RemoteFile>> listings, CancellationToken ct)
    {
        if (!listings.TryGetValue(s.Slot, out var l)) listings[s.Slot] = l = await s.ListAsync(ct);
        return l;
    }

    // ---------- главный цикл ----------
    public static async Task RunAsync(bool manual)
    {
        bool ok = false;
        if (manual) BgJob.Start("sync", "Синхронизация", "Резервная копия");
        try { await RunCoreAsync(manual); ok = true; }
        finally { if (manual) BgJob.End("sync", ok); }
    }

    static async Task RunCoreAsync(bool manual)
    {
        if (!await Gate.WaitAsync(0)) { if (manual) SetStatus("Копирование уже идёт."); return; }
        runCts = new CancellationTokenSource();
        var ct = runCts.Token;
        try
        {
            var infos = Infos;
            if (infos.Count == 0) { if (manual) SetStatus("Сначала подключите диск."); return; }
            bool wifi = OnWifi();
            if (wifi ? !UseWifi : !UseMobile)
            {
                if (manual) SetStatus(wifi ? "Копирование по Wi-Fi выключено в настройках." : "Копирование по мобильной сети выключено. Включите его или подключитесь к Wi-Fi.");
                return;
            }
            var stores = infos.Select(GetStore).ToList();
            var listings = new Dictionary<string, Dictionary<string, RemoteFile>>();
            await ProcessDeletesAsync(stores, listings, ct);

            var states = States;
            var todo = Library.Items.ToList().Where(t => NeedsWork(t, states, stores)).ToList();
            if (todo.Count == 0) { MarkOk(); SetStatus(manual ? "Готово! Все треки уже сохранены." : "Копия актуальна."); return; }
            int done = 0;
            bool warnedFull = false;
            foreach (var t in todo)
            {
                ct.ThrowIfCancellationRequested();
                SetStatus($"Копирую «{t.Title}» ({done + 1} из {todo.Count})…");
                var res = await BackupTrackAsync(t, stores, listings, ct);
                if (res == 2)
                {
                    if (!warnedFull && Tell != null)
                    {
                        warnedFull = true;
                        await Tell("Нет места на дисках", "Все подключённые диски заполнены. Подключите ещё один диск в настройках «Резервная копия» или освободите место — копирование продолжится само.");
                    }
                    break;
                }
                if (res == 1) break;
                done++;
            }
            if (done == todo.Count) MarkOk();
            SetStatus($"Готово! Сохранено {done} из {todo.Count}.");
        }
        catch (OperationCanceledException) { SetStatus("Остановлено."); }
        catch (ReauthException ex) { SetStatus(ex.Message); }
        catch (Exception ex) { SetStatus("Не получилось: " + ex.Message); }
        finally { Gate.Release(); }
    }

    /// <summary>0 — сохранён, 1 — остановились (отказ), 2 — нет места нигде.</summary>
    static async Task<int> BackupTrackAsync(TrackItem t, List<IBackupStore> stores, Dictionary<string, Dictionary<string, RemoteFile>> listings, CancellationToken ct)
    {
        var states = States;
        states.TryGetValue(t.Id, out var st);
        var files = FilesOf(t);
        long need = files.Sum(f => new FileInfo(f.path).Length) + 2_000_000;
        string sig = AudioSigOf(t);

        IBackupStore store = st != null ? stores.FirstOrDefault(s => s.Slot == st.Slot) : null;
        int mode = store == null ? 0 : (st.AudioSig == sig ? 2 : 1); // 0 — всё заново, 1 — заменить звук, 2 — только описание

        while (true)
        {
            if (store == null)
            {
                var pick = await PickStoreAsync(stores, need, ct);
                if (pick.status != 0) return pick.status;
                store = pick.store;
                mode = 0;
            }
            try
            {
                await UploadTrackAsync(t, store, files, mode, listings, ct);
                states = States;
                states[t.Id] = new BackupTrackState { Slot = store.Slot, Meta = MetaOf(t), AudioSig = sig };
                SaveStates(states);
                return 0;
            }
            catch (StorageFullException)
            {
                MarkFull(store.Slot);
                store = null;
            }
        }
    }

    static async Task<(int status, IBackupStore store)> PickStoreAsync(List<IBackupStore> stores, long need, CancellationToken ct)
    {
        var full = Full;
        IBackupStore skipped = null;
        foreach (var s in stores)
        {
            if (full.Contains(s.Slot)) { skipped ??= s; continue; }
            long free;
            try { free = await s.FreeBytesAsync(ct); }
            catch (ReauthException ex) { SetStatus(ex.Message); skipped ??= s; continue; }
            if (free < need) { MarkFull(s.Slot); skipped ??= s; continue; }
            if (skipped != null && !Preferences.Get("backup_ok_" + s.Slot, false))
            {
                bool yes = Ask != null && await Ask("Диск заполнен",
                    $"На «{skipped.Title}» не осталось места. Продолжить копирование на «{s.Title}»?", "Да", "Нет");
                if (!yes) { SetStatus("Копирование приостановлено: нет места на основном диске."); return (1, null); }
                Preferences.Set("backup_ok_" + s.Slot, true);
            }
            return (0, s);
        }
        return (2, null);
    }

    static async Task UploadTrackAsync(TrackItem t, IBackupStore store, List<(string name, string path)> files, int mode,
        Dictionary<string, Dictionary<string, RemoteFile>> listings, CancellationToken ct)
    {
        string pre = "t_" + t.Id + ".";
        var uploaded = new List<string>();
        try
        {
            var remote = await ListingAsync(store, listings, ct);
            long total = Math.Max(1, files.Sum(f => new FileInfo(f.path).Length));
            long before = 0;
            int lastPct = -1;
            var sizes = new Dictionary<string, long>();

            foreach (var f in files)
            {
                long len = new FileInfo(f.path).Length;
                if (len == 0) continue;
                sizes[f.name] = len;
                bool audio = f.name != "cover";
                string name = pre + f.name;
                bool skip = false;
                if (audio && mode == 2) skip = true; // звук не менялся
                else if (audio && mode == 0 && remote.TryGetValue(name, out var ex0) && ex0.Size == len) skip = true; // докачка после обрыва
                if (skip) { before += len; continue; }
                if (remote.TryGetValue(name, out var old)) { await store.DeleteAsync(old, ct); remote.Remove(name); }
                long baseBytes = before;
                string path = f.path;
                await store.UploadAsync(name, () => File.OpenRead(path), len, b =>
                {
                    int pct = (int)((baseBytes + b) * 100 / total);
                    if (pct != lastPct) { lastPct = pct; SetStatus($"Копирую «{t.Title}»: {pct}%"); }
                }, ct);
                uploaded.Add(name);
                before += len;
            }

            // описание трека — последним: если оно есть, значит, комплект целый
            string mname = pre + "json";
            if (remote.TryGetValue(mname, out var oldM)) { await store.DeleteAsync(oldM, ct); remote.Remove(mname); }
            var manifest = new BackupManifest { Track = t, Files = sizes };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(manifest);
            await store.UploadAsync(mname, () => new MemoryStream(bytes), bytes.Length, null, ct);
        }
        catch (StorageFullException)
        {
            // подчищаем недокачанное, чтобы не занимать чужое место
            try
            {
                var l = await store.ListAsync(CancellationToken.None);
                foreach (var n in uploaded) if (l.TryGetValue(n, out var rf)) await store.DeleteAsync(rf, CancellationToken.None);
                listings.Remove(store.Slot);
            }
            catch { }
            throw;
        }
    }

    // ---------- удаление ----------
    static void OnRemoved(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        var s = States;
        if (!s.TryGetValue(id, out var st)) return;
        s.Remove(id);
        SaveStates(s);
        var pend = Read("backup_pending_del", new List<string>());
        pend.Add(st.Slot + "|" + id);
        Write("backup_pending_del", pend);
        ScheduleRun(5);
    }

    static async Task ProcessDeletesAsync(List<IBackupStore> stores, Dictionary<string, Dictionary<string, RemoteFile>> listings, CancellationToken ct)
    {
        var pend = Read("backup_pending_del", new List<string>());
        if (pend.Count == 0) return;
        var keep = new List<string>();
        foreach (var p in pend)
        {
            var parts = p.Split('|');
            var store = parts.Length == 2 ? stores.FirstOrDefault(s => s.Slot == parts[0]) : null;
            if (store == null) continue; // диск отключён — забываем
            try
            {
                var remote = await ListingAsync(store, listings, ct);
                string pre = "t_" + parts[1] + ".";
                foreach (var f in remote.Values.Where(v => v.Name.StartsWith(pre)).ToList())
                {
                    await store.DeleteAsync(f, ct);
                    remote.Remove(f.Name);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { keep.Add(p); }
        }
        Write("backup_pending_del", keep);
    }

    // ---------- восстановление ----------
    static bool ValidId(string id) => !string.IsNullOrEmpty(id) && Regex.IsMatch(id, @"^[A-Za-z0-9_-]{1,80}$");

    public static async Task<List<RestorableTrack>> FindRestorableAsync(CancellationToken ct = default)
    {
        var res = new List<RestorableTrack>();
        var local = Library.Items.Select(t => t.Id).ToHashSet();
        foreach (var info in Infos)
        {
            var s = GetStore(info);
            Dictionary<string, RemoteFile> list;
            try { list = await s.ListAsync(ct); }
            catch (ReauthException ex) { SetStatus(ex.Message); continue; }
            foreach (var kv in list.Where(k => k.Key.StartsWith("t_") && k.Key.EndsWith(".json")).ToList())
            {
                string id = kv.Key.Substring(2, kv.Key.Length - 7);
                if (!ValidId(id) || local.Contains(id) || res.Any(r => r.Id == id)) continue;
                if (kv.Value.Size <= 0 || kv.Value.Size > CloudLimits.MaxManifest || res.Count >= CloudLimits.MaxTracks) continue;
                string tmp = Path.Combine(FileSystem.CacheDirectory, "bk_" + id + ".json");
                try
                {
                    await s.DownloadAsync(kv.Value, tmp, null, ct);
                    BackupManifest m;
                    try { m = JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(tmp)); }
                    finally { try { File.Delete(tmp); } catch { } }
                    if (m?.Track == null || m.Track.Id != id || m.Files == null) continue;
                    var r = new RestorableTrack { Id = id, Track = m.Track, Store = s };
                    bool ok = true;
                    foreach (var need in new[] { "lead.pcm", "back.pcm", "music.pcm" })
                    {
                        if (list.TryGetValue("t_" + id + "." + need, out var rf) && m.Files.TryGetValue(need, out var sz) && rf.Size == sz && rf.Size > 0 && rf.Size <= CloudLimits.MaxFile) { r.Files[need] = rf; r.Bytes += rf.Size; }
                        else ok = false;
                    }
                    if (!ok) continue;
                    foreach (var opt in new[] { "env.bin", "cover" })
                        if (list.TryGetValue("t_" + id + "." + opt, out var rf2) && rf2.Size >= 0 && rf2.Size <= CloudLimits.MaxFile) { r.Files[opt] = rf2; r.Bytes += rf2.Size; }
                    res.Add(r);
                }
                catch (OperationCanceledException) { throw; }
                catch (ReauthException) { throw; }
                catch { }
            }
        }
        return res;
    }

    // имя обложки пришло из облака: только простое имя файла с расширением картинки, без путей и «..»
    static string SafeName(string n)
    {
        if (string.IsNullOrWhiteSpace(n) || n.Length > 100 || Path.GetFileName(n) != n || n == "." || n == ".." ||
            n.IndexOfAny(new[] { '/', '\\', ':', '\0' }) >= 0 || n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "cover.jpg";
        string ext = Path.GetExtension(n).ToLowerInvariant();
        return ext is ".jpg" or ".jpeg" or ".png" or ".webp" ? n : "cover.jpg";
    }

    public static async Task<int> RestoreAsync(List<RestorableTrack> items, Action<string> note, CancellationToken ct = default)
    {
        int ok = 0, i = 0;
        foreach (var r in items.OrderBy(x => x.Track.Created))
        {
            ct.ThrowIfCancellationRequested();
            i++;
            note?.Invoke($"Восстанавливаю «{r.Track.Title}» ({i} из {items.Count})…");
            string dir = Library.TrackDir(r.Id);
            try
            {
                Directory.CreateDirectory(dir);
                var map = new Dictionary<string, string>
                {
                    ["lead.pcm"] = Library.LeadPath(r.Id),
                    ["back.pcm"] = Library.BackPath(r.Id),
                    ["music.pcm"] = Library.MusicPath(r.Id),
                    ["env.bin"] = Library.EnvPath(r.Id),
                    ["cover"] = Library.CoverPath(r.Id, SafeName(r.Track.CoverName))
                };
                foreach (var f in r.Files)
                {
                    long last = -1;
                    string fname = f.Key;
                    await r.Store.DownloadAsync(f.Value, map[f.Key], b =>
                    {
                        long mb = b >> 20;
                        if (mb != last) { last = mb; note?.Invoke($"«{r.Track.Title}»: {fname} — {mb} МБ"); }
                    }, ct);
                }
                r.Track.CoverName = SafeName(r.Track.CoverName);
                var states = States;
                states[r.Id] = new BackupTrackState { Slot = r.Store.Slot, Meta = MetaOf(r.Track), AudioSig = AudioSigOf(r.Track) };
                SaveStates(states);
                Library.Add(r.Track);
                ok++;
            }
            catch (OperationCanceledException) { try { Directory.Delete(dir, true); } catch { } throw; }
            catch
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }
        return ok;
    }
}
