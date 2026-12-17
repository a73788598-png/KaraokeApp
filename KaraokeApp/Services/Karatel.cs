using System.Text;
using System.Text.Json;

namespace KaraokeApp.Services;

/// <summary>
/// Ассистент «Каратель». Вся «голова» (инструкция, белый список действий, лимиты) живёт в Cloudflare Worker (маршрут /assistant),
/// ключей и паролей в приложении нет и ассистенту они не передаются. Приложение только отправляет текст беседы и выполняет
/// действия из белого списка.
/// </summary>
public static class Karatel
{
    public sealed record Msg(string Role, string Text) { public List<ChartEntry> Cards { get; set; } }
    public sealed record Act(string Type, string Query, string Name);
    public sealed record Answer(string Reply, List<Act> Actions);

    public static readonly List<Msg> History = new();
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25) };

    // то же, что разрешает сервер; всё остальное игнорируется и здесь
    static readonly HashSet<string> Allowed = new()
    {
        "suggest_track", "search", "play_pause", "next", "prev", "shuffle", "open_player", "open_home", "open_charts",
        "open_recs", "open_library", "open_settings", "open_backup", "open_account", "check_update"
    };

    public static async Task<Answer> AskAsync(string text)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0) return new Answer("", new());
        if (text.Length > 400) text = text[..400];
        History.Add(new Msg("user", text));
        while (History.Count > 12) History.RemoveAt(0);
        try
        {
            var t = Playback.Track;
            var body = JsonSerializer.Serialize(new
            {
                messages = History.TakeLast(8).Select(m => new { role = m.Role, text = m.Text }).ToArray(),
                ctx = new
                {
                    version = AppInfo.Current.VersionString,
                    platform = DeviceInfo.Platform.ToString(),
                    track = t == null ? "" : $"{t.Artist} — {t.Title}"
                }
            });
            using var resp = await Http.PostAsync(GeminiBack.ProxyUrl + "/assistant", new StringContent(body, Encoding.UTF8, "application/json"));
            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string reply = root.TryGetProperty("reply", out var r) ? r.GetString() ?? "" : "";
            var acts = new List<Act>();
            if (root.TryGetProperty("actions", out var a) && a.ValueKind == JsonValueKind.Array)
                foreach (var x in a.EnumerateArray())
                {
                    string type = x.TryGetProperty("type", out var ty) ? ty.GetString() ?? "" : "";
                    if (!Allowed.Contains(type)) continue;
                    acts.Add(new Act(type,
                        x.TryGetProperty("query", out var q) ? q.GetString() ?? "" : "",
                        x.TryGetProperty("name", out var n) ? n.GetString() ?? "" : ""));
                }
            if (string.IsNullOrWhiteSpace(reply)) reply = "Не расслышал, повтори ещё раз 🙂";
            History.Add(new Msg("model", reply));
            return new Answer(reply, acts);
        }
        catch
        {
            if (History.Count > 0 && History[^1].Role == "user") History.RemoveAt(History.Count - 1);
            return new Answer("Не получилось связаться с сервером. Проверь интернет и попробуй ещё раз.", new());
        }
    }

    /// <summary>Выполнить действия из белого списка. Вызывать на главном потоке после закрытия окна ассистента.</summary>
    public static async Task RunAsync(IEnumerable<Act> acts)
    {
        foreach (var a in acts.Take(3))
        {
            try
            {
                switch (a.Type)
                {
                    case "suggest_track": break;   // карточки показывает окно чата
                    case "search":
                        if (!string.IsNullOrWhiteSpace(a.Query)) Pages.SearchPage.RunQuery(a.Query);
                        break;
                    case "play_pause": if (Playback.Track != null) Playback.Toggle(); break;
                    case "next": if (Playback.Track != null) Playback.Next(false); break;
                    case "prev": if (Playback.Track != null) Playback.Previous(); break;
                    case "shuffle": Playback.ToggleShuffle(); break;
                    case "open_player": if (Playback.Track != null) await Shell.Current.GoToAsync("player"); break;
                    case "open_home": await Shell.Current.GoToAsync("//home"); break;
                    case "open_charts": await Shell.Current.GoToAsync("//charts"); break;
                    case "open_library": await Shell.Current.GoToAsync("//library"); break;
                    case "open_recs": await Shell.Current.GoToAsync("recs"); break;
                    case "open_settings": await Shell.Current.GoToAsync("settings"); break;
                    case "open_backup": await Shell.Current.GoToAsync("backup"); break;
                    case "open_account": await Shell.Current.GoToAsync("account"); break;
                    case "check_update":
                        if (DeviceInfo.Platform == DevicePlatform.Android)
                        {
                            var rel = await Updater.CheckAsync();
                            if (rel != null) { Updater.Pending = rel; await Shell.Current.GoToAsync("update"); }
                            else await Shell.Current.DisplayAlert("Обновления", "У тебя последняя версия " + Updater.CurrentVersion + " 👍", "Ок");
                        }
                        else
                        {
                            // iPhone ставится через Sideloadly, самообновления нет: просто сообщаем, что вышло на GitHub
                            string msg;
                            try
                            {
                                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
                                http.DefaultRequestHeaders.UserAgent.ParseAdd("KaraokeApp");
                                var js = await http.GetStringAsync($"https://api.github.com/repos/{Updater.Repo}/releases/latest");
                                using var d = JsonDocument.Parse(js);
                                string tag = d.RootElement.GetProperty("tag_name").GetString() ?? "";
                                msg = $"Последняя версия на GitHub: {tag}. У тебя: {Updater.CurrentVersion}.";
                            }
                            catch { msg = "Не получилось проверить. У тебя версия " + Updater.CurrentVersion + "."; }
                            await Shell.Current.DisplayAlert("Обновления", msg, "Ок");
                        }
                        break;
                }
            }
            catch { }
        }
    }
}
