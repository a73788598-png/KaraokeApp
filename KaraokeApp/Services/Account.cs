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
    /// <summary>Чем вошли сейчас: google / email / vk / yandex.</summary>
    public static string LoginVia { get => Preferences.Get("login_via", ""); set => Preferences.Set("login_via", value ?? ""); }
    /// <summary>Основной вход: почта аккаунта (Google или обычная), запоминается при первом входе по почте/Google.</summary>
    public static string PrimaryEmail { get => Preferences.Get("primary_email", ""); }
    public static string PrimaryVia { get => Preferences.Get("primary_via", ""); }
    static void RememberPrimary(string via, string mail)
    {
        LoginVia = via;
        if (!string.IsNullOrWhiteSpace(mail) && mail.Contains('@')) { Preferences.Set("primary_email", mail); Preferences.Set("primary_via", via); }
    }

    static string SessionFile => Path.Combine(FileSystem.AppDataDirectory, "session.dat");

    static void Load()
    {
        if (loaded) return;
        loaded = true;
        try
        {
            try { refreshToken = Task.Run(() => SecureStorage.Default.GetAsync("fb_refresh")).GetAwaiter().GetResult(); }
            catch { refreshToken = null; }
            // На iPhone с самоподписанным приложением Keychain недоступен: берём запасное хранилище
            if (string.IsNullOrEmpty(refreshToken)) refreshToken = Preferences.Get("fb_refresh_fb", null);
            if (string.IsNullOrEmpty(refreshToken))
            {
                try { var f = SessionFile; if (File.Exists(f)) refreshToken = File.ReadAllText(f).Trim(); } catch { }
            }
            email = Preferences.Get("fb_email", null);
            uid = Preferences.Get("fb_uid", null);
        }
        catch { refreshToken = null; }
    }

    static void Save()
    {
        bool secureOk = false;
        try
        {
            if (string.IsNullOrEmpty(refreshToken)) { SecureStorage.Default.Remove("fb_refresh"); secureOk = true; }
            else
            {
                string rt = refreshToken;
                Task.Run(() => SecureStorage.Default.SetAsync("fb_refresh", rt)).GetAwaiter().GetResult();
                // проверяем, что запись реально легла в защищённое хранилище (на самоподписанном iOS Keychain бывает «немым»)
                secureOk = Task.Run(() => SecureStorage.Default.GetAsync("fb_refresh")).GetAwaiter().GetResult() == rt;
            }
        }
        catch { secureOk = false; }
        // Запасные копии токена (Preferences / файл) — только если защищённое хранилище не сработало,
        // либо на iOS (там Keychain у самоподписанного приложения ненадёжен). Иначе токена в открытом виде нет.
        bool keepFallback = !string.IsNullOrEmpty(refreshToken) && (!secureOk || DeviceInfo.Platform == DevicePlatform.iOS);
        if (keepFallback) Preferences.Set("fb_refresh_fb", refreshToken); else Preferences.Remove("fb_refresh_fb");
        Preferences.Set("fb_email", email ?? "");
        Preferences.Set("fb_uid", uid ?? "");
        try
        {
            if (keepFallback) File.WriteAllText(SessionFile, refreshToken);
            else if (File.Exists(SessionFile)) File.Delete(SessionFile);
        }
        catch { }
#if IOS
        try { Foundation.NSUserDefaults.StandardUserDefaults.Synchronize(); } catch { }
#endif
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
        ApplyAuth(raw, mail.Trim());
        RememberPrimary("email", mail.Trim());
    }

    static string UidFromToken(string jwt)
    {
        try
        {
            var part = jwt.Split('.')[1].Replace('-', '+').Replace('_', '/');
            part = part.PadRight(part.Length + (4 - part.Length % 4) % 4, '=');
            using var d = JsonDocument.Parse(Convert.FromBase64String(part));
            if (d.RootElement.TryGetProperty("user_id", out var u)) return u.GetString();
            if (d.RootElement.TryGetProperty("sub", out var sb)) return sb.GetString();
        }
        catch { }
        return "";
    }

    static void ApplyAuth(string raw, string fallbackEmail)
    {
        using var d = JsonDocument.Parse(raw);
        var r = d.RootElement;
        loaded = true;
        idToken = r.GetProperty("idToken").GetString();
        refreshToken = r.GetProperty("refreshToken").GetString();
        // у входа по токену сервера (ВК, Яндекс) в ответе нет localId — берём uid из самого токена
        uid = r.TryGetProperty("localId", out var lid) ? lid.GetString() : UidFromToken(idToken);
        email = r.TryGetProperty("email", out var em) ? em.GetString() : fallbackEmail;
        expires = DateTime.UtcNow.AddSeconds(double.Parse(r.GetProperty("expiresIn").GetString()) - 60);
        Save();
    }

    // ----- вход через Google: окно браузера (OAuth + PKCE) → токен Google → вход в Firebase -----
#if IOS
    // iOS-клиент OAuth (Google Cloud, проект karanova-7667f): схема возврата = обращённый идентификатор клиента
    const string GoogleClientId = "938391071985-8g7ivogi6c1hpjdpc6o7e0bp8ds9dcr4.apps.googleusercontent.com";
    const string GoogleRedirect = "com.googleusercontent.apps.938391071985-8g7ivogi6c1hpjdpc6o7e0bp8ds9dcr4:/oauth2redirect";
#else
    const string GoogleClientId = "938391071985-tkfoaovd74hvapfe0kmfq0qu0t68f9an.apps.googleusercontent.com";
    const string GoogleRedirect = "com.karaoke.app:/oauth2redirect";
#endif

    public static async Task SignInWithGoogleAsync()
    {
        var rnd = System.Security.Cryptography.RandomNumberGenerator.GetBytes(48);
        string verifier = B64Url(rnd);
        string challenge = B64Url(System.Security.Cryptography.SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        string state = B64Url(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        string url = "https://accounts.google.com/o/oauth2/v2/auth?client_id=" + GoogleClientId +
            "&redirect_uri=" + Uri.EscapeDataString(GoogleRedirect) +
            "&response_type=code&scope=" + Uri.EscapeDataString("openid email profile") +
            "&code_challenge=" + challenge + "&code_challenge_method=S256&state=" + state;

        WebAuthenticatorResult res;
        try
        {
            res = await WebAuthenticator.Default.AuthenticateAsync(new WebAuthenticatorOptions
            {
                Url = new Uri(url),
                CallbackUrl = new Uri(GoogleRedirect)
            });
        }
        catch (TaskCanceledException) { throw new Exception("Вход через Google отменён."); }

        if (!res.Properties.TryGetValue("code", out var code) || string.IsNullOrEmpty(code))
        {
            res.Properties.TryGetValue("error", out var err);
            throw new Exception("Google не вернул код входа" + (err != null ? ": " + err : "."));
        }
        // state обязателен: ответ без него (или с чужим) отклоняем — защита от подмены ответа
        if (!res.Properties.TryGetValue("state", out var st) || st != state) throw new Exception("Ответ Google не прошёл проверку.");

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var tok = await http.PostAsync("https://oauth2.googleapis.com/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = GoogleClientId,
            ["code"] = code,
            ["code_verifier"] = verifier,
            ["redirect_uri"] = GoogleRedirect,
            ["grant_type"] = "authorization_code"
        }));
        var traw = await tok.Content.ReadAsStringAsync();
        if (!tok.IsSuccessStatusCode) throw new Exception("Google отказал (" + (int)tok.StatusCode + ").");
        string gid = JsonDocument.Parse(traw).RootElement.GetProperty("id_token").GetString();

        var resp = await http.PostAsJsonAsync($"{Base}signInWithIdp?key={ApiKey}", new
        {
            postBody = "id_token=" + Uri.EscapeDataString(gid) + "&providerId=google.com",
            requestUri = "http://localhost",
            returnIdpCredential = true,
            returnSecureToken = true
        });
        var raw = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode) throw new Exception(Explain(raw));
        ApplyAuth(raw, "");
        RememberPrimary("google", Email);
    }

    /// <summary>Вход по токену нашего сервера (после входа через ВК или Яндекс).</summary>
    public static async Task SignInWithCustomTokenAsync(string token, string label)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var resp = await http.PostAsJsonAsync($"{Base}signInWithCustomToken?key={ApiKey}", new { token, returnSecureToken = true });
        var raw = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode) throw new Exception(Explain(raw));
        ApplyAuth(raw, label ?? "");
    }

    static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static async Task ResetPasswordAsync(string mail)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var resp = await http.PostAsJsonAsync($"{Base}sendOobCode?key={ApiKey}", new { requestType = "PASSWORD_RESET", email = mail.Trim() });
        if (!resp.IsSuccessStatusCode) throw new Exception(Explain(await resp.Content.ReadAsStringAsync()));
    }

    public static void SignOut()
    {
        LoginVia = "";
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
