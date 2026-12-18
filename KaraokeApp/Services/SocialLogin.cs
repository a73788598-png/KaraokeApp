using System.Net.Http.Json;
using System.Text.Json;

namespace KaraokeApp.Services;

/// <summary>
/// Вход и привязка через ВКонтакте и Яндекс ID. Окно входа открывает браузер на нашем сервере (Cloudflare),
/// сервер проверяет вход и выдаёт токен Firebase, приложение ждёт его и входит. Секретов в приложении нет.
/// </summary>
public static class SocialLogin
{
    const string Server = GeminiBack.ProxyUrl;

    public static string Linked
    {
        get => Preferences.Get("linked_methods", "");
        private set => Preferences.Set("linked_methods", value);
    }

    public static bool Has(string prov) => Linked.Split(',').Contains(prov);

    static void Remember(string prov)
    {
        var l = Linked.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (!l.Contains(prov)) l.Add(prov);
        Linked = string.Join(",", l);
    }

    public static void Unlink(string prov)
    {
        var l = Linked.Split(',', StringSplitOptions.RemoveEmptyEntries).Where(x => x != prov);
        Linked = string.Join(",", l);
    }

    public static string Title(string prov) => prov == "vk" ? "ВКонтакте" : "Яндекс ID";

    /// <summary>prov: "vk" или "yandex". link=true — привязать к уже созданному аккаунту как запасной вход.</summary>
    public static async Task SignInAsync(string prov, bool link)
    {
        string sid = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
        string url = $"{Server}/auth/{prov}?sid={sid}";
        if (link)
        {
            var t = await Account.GetIdTokenAsync();
            if (t == null) throw new Exception("Сначала войдите в аккаунт.");
            // токен не кладём в адрес (попадал бы в историю браузера): отдаём серверу отдельным POST, привязанным к sid
            using var lp = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            var resp = await lp.PostAsync($"{Server}/auth/link-prepare", new StringContent(JsonSerializer.Serialize(new { sid, idToken = t }), System.Text.Encoding.UTF8, "application/json"));
            if (!resp.IsSuccessStatusCode) throw new Exception("Не удалось начать привязку. Повторите позже.");
        }

        await Browser.Default.OpenAsync(new Uri(url), BrowserLaunchMode.SystemPreferred);

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        var until = DateTime.UtcNow.AddMinutes(4);
        while (DateTime.UtcNow < until)
        {
            await Task.Delay(2000);
            string raw;
            try { raw = await http.GetStringAsync($"{Server}/auth/result?sid={sid}"); }
            catch { continue; }
            JsonDocument d;
            try { d = JsonDocument.Parse(raw); } catch { continue; }
            using var _d = d;
            var root = d.RootElement;
            // сервер иногда отвечает без поля status (результат ещё не записан) — просто ждём дальше
            var status = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("status", out var st) ? st.GetString() : null;
            if (status == null || status == "pending") continue;
            if (status == "error")
            {
                string msg = root.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
                throw new Exception(string.IsNullOrEmpty(msg) ? "Вход не удался." : (msg.Length > 200 ? msg.Substring(0, 200) : msg));
            }
            if (!root.TryGetProperty("token", out var tk) || string.IsNullOrEmpty(tk.GetString())) continue;

            string token = tk.GetString();
            string name = root.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
            if (name.Length > 60) name = name.Substring(0, 60);
            if (!link)
                await Account.SignInWithCustomTokenAsync(token, Title(prov) + (string.IsNullOrEmpty(name) ? "" : ": " + name));
            Remember(prov);
            if (!link) Account.LoginVia = prov;
            if (string.IsNullOrWhiteSpace(Profile.Name) && !string.IsNullOrWhiteSpace(name)) Profile.SetName(name);
            return;
        }
        throw new Exception("Время ожидания вышло. Нажмите вход ещё раз.");
    }
}
