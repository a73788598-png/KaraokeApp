using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace KaraokeApp.Services;

/// <summary>
/// Аккаунт KaraNova на Firebase Authentication (вход по почте и паролю через REST, без тяжёлых библиотек).
/// Web API key у Firebase — не секрет, это открытый идентификатор проекта.
/// </summary>
public static class Account
{
    public const string ProjectId = "karanova-7667f";
    const string ApiKey = "AIzaSyA9w_8avUAunmSVpuJsqs6La5M_70L2Zbg";
    const string Base = "https://identitytoolkit.googleapis.com/v1/accounts:";

    static string idToken, refreshToken, email, uid;
    static DateTime expires = DateTime.MinValue;
    static bool loaded;

    public static event Action Changed;

    public static bool IsSignedIn { get { Load(); return !string.IsNullOrEmpty(refreshToken); } }
    public static string Email { get { Load(); return email; } }
    public static string Uid { get { Load(); return uid; } }

    static void Load()
    {
        if (loaded) return;
        loaded = true;
        try
        {
            refreshToken = Task.Run(() => SecureStorage.Default.GetAsync("fb_refresh")).GetAwaiter().GetResult();
            email = Preferences.Get("fb_email", null);
            uid = Preferences.Get("fb_uid", null);
        }
        catch { refreshToken = null; }
    }

    static void Save()
    {
        try
        {
            if (string.IsNullOrEmpty(refreshToken)) SecureStorage.Default.Remove("fb_refresh");
            else Task.Run(() => SecureStorage.Default.SetAsync("fb_refresh", refreshToken)).GetAwaiter().GetResult();
        }
        catch { }
        Preferences.Set("fb_email", email ?? "");
        Preferences.Set("fb_uid", uid ?? "");
        Changed?.Invoke();
    }

    public static Task SignUpAsync(string mail, string pass) => AuthAsync("signUp", mail, pass);
    public static Task SignInAsync(string mail, string pass) => AuthAsync("signInWithPassword", mail, pass);

    static async Task AuthAsync(string method, string mail, string pass)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var resp = await http.PostAsJsonAsync($"{Base}{method}?key={ApiKey}", new { email = mail.Trim(), password = pass, returnSecureToken = true });
        var raw = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode) throw new Exception(Explain(raw));
        using var d = JsonDocument.Parse(raw);
        var r = d.RootElement;
        loaded = true;
        idToken = r.GetProperty("idToken").GetString();
        refreshToken = r.GetProperty("refreshToken").GetString();
        uid = r.GetProperty("localId").GetString();
        email = r.TryGetProperty("email", out var em) ? em.GetString() : mail.Trim();
        expires = DateTime.UtcNow.AddSeconds(double.Parse(r.GetProperty("expiresIn").GetString()) - 60);
        Save();
    }

    public static async Task ResetPasswordAsync(string mail)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var resp = await http.PostAsJsonAsync($"{Base}sendOobCode?key={ApiKey}", new { requestType = "PASSWORD_RESET", email = mail.Trim() });
        if (!resp.IsSuccessStatusCode) throw new Exception(Explain(await resp.Content.ReadAsStringAsync()));
    }

    public static void SignOut()
    {
        idToken = refreshToken = email = uid = null;
        expires = DateTime.MinValue;
        loaded = true;
        Save();
    }

    /// <summary>Свежий токен для запросов к серверу KaraNova (сам обновляется). null — не вошли.</summary>
    public static async Task<string> GetIdTokenAsync()
    {
        Load();
        if (string.IsNullOrEmpty(refreshToken)) return null;
        if (idToken != null && DateTime.UtcNow < expires) return idToken;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            var resp = await http.PostAsync($"https://securetoken.googleapis.com/v1/token?key={ApiKey}",
                new StringContent($"grant_type=refresh_token&refresh_token={Uri.EscapeDataString(refreshToken)}", Encoding.UTF8, "application/x-www-form-urlencoded"));
            var raw = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode) return null;
            using var d = JsonDocument.Parse(raw);
            idToken = d.RootElement.GetProperty("id_token").GetString();
            refreshToken = d.RootElement.GetProperty("refresh_token").GetString();
            expires = DateTime.UtcNow.AddSeconds(double.Parse(d.RootElement.GetProperty("expires_in").GetString()) - 60);
            Save();
            return idToken;
        }
        catch { return null; }
    }

    static string Explain(string raw)
    {
        string code = raw;
        try { code = JsonDocument.Parse(raw).RootElement.GetProperty("error").GetProperty("message").GetString() ?? raw; } catch { }
        if (code.StartsWith("WEAK_PASSWORD")) return "Пароль слишком простой: нужно минимум 6 символов.";
        if (code.StartsWith("TOO_MANY_ATTEMPTS")) return "Слишком много попыток. Подождите немного и повторите.";
        return code switch
        {
            "EMAIL_EXISTS" => "Эта почта уже зарегистрирована. Нажмите «Войти».",
            "INVALID_EMAIL" => "Почта написана неверно.",
            "INVALID_LOGIN_CREDENTIALS" or "INVALID_PASSWORD" or "EMAIL_NOT_FOUND" => "Неверная почта или пароль.",
            "MISSING_PASSWORD" => "Введите пароль.",
            "USER_DISABLED" => "Аккаунт отключён.",
            "OPERATION_NOT_ALLOWED" => "Вход по почте не включён в Firebase.",
            _ => "Не получилось: " + code
        };
    }
}
