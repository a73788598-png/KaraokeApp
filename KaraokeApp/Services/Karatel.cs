using KaraokeApp.Models;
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
    static async Task SafeGo(string route)
    {
        try { await Shell.Current.GoToAsync(route); }
        catch (Exception ex) { Dbg.Log("nav", "переход «" + route + "» не удался: " + ex.Message); }
    }

    public sealed record Msg(string Role, string Text) { public List<ChartEntry> Cards { get; set; } }
    public sealed record Act(string Type, string Query, string Name);
    public sealed record Answer(string Reply, List<Act> Actions, bool Local = false);

    public static List<Msg> History = new();

    // ---------- сохранённые чаты (локально, в файле на телефоне; на сервер не уходят) ----------
    public sealed class StoredMsg { public string Role { get; set; } public string Text { get; set; } }
    public sealed class Chat { public string Id { get; set; } public string Title { get; set; } public DateTime Updated { get; set; } public List<StoredMsg> Msgs { get; set; } = new(); }
    static List<Chat> chats;
    static Chat curChat;
    static string ChatsPath => Path.Combine(FileSystem.AppDataDirectory, "karatel_chats.json");

    public static IReadOnlyList<Chat> Chats { get { LoadChats(); return chats.OrderByDescending(c => c.Updated).ToList(); } }

    static void LoadChats()
    {
        if (chats != null) return;
        try
        {
            var fi = new FileInfo(ChatsPath);
            chats = fi.Exists && fi.Length < 8_000_000 ? JsonSerializer.Deserialize<List<Chat>>(File.ReadAllText(ChatsPath)) ?? new() : new();
            // битый/подменённый файл: убираем пустые записи и нулевые поля, режем длину
            chats = chats.Where(c => c != null && !string.IsNullOrEmpty(c.Id)).ToList();
            foreach (var c in chats)
            {
                c.Title ??= "";
                if (c.Title.Length > 60) c.Title = c.Title[..60];
                c.Msgs = (c.Msgs ?? new()).Where(m => m != null && (m.Role == "user" || m.Role == "model") && !string.IsNullOrEmpty(m.Text)).Take(400)
                    .Select(m => new StoredMsg { Role = m.Role, Text = m.Text.Length > 4000 ? m.Text[..4000] : m.Text }).ToList();
            }
        }
        catch { chats = new(); }
    }

    static void SaveChats()
    {
        try { File.WriteAllText(ChatsPath, JsonSerializer.Serialize(chats)); } catch { }
    }

    /// <summary>Новый пустой чат.</summary>
    public static void NewChat() { History = new(); curChat = null; Dbg.Log("каратель", "новый чат"); }

    /// <summary>Открыть сохранённый чат.</summary>
    public static void OpenChat(string id)
    {
        LoadChats();
        var c = chats.FirstOrDefault(x => x.Id == id);
        if (c == null) return;
        curChat = c;
        History = c.Msgs.Select(m => new Msg(m.Role, m.Text)).ToList();
        Dbg.Log("каратель", "открыт чат «" + c.Title + "» (" + c.Msgs.Count + " сообщений)");
    }

    public static void DeleteChat(string id)
    {
        LoadChats();
        chats.RemoveAll(x => x.Id == id);
        if (curChat != null && curChat.Id == id) { curChat = null; History = new(); }
        SaveChats();
    }

    static void Persist(string role, string text)
    {
        try
        {
            LoadChats();
            if (curChat == null || !chats.Contains(curChat))
            {
                curChat = new Chat { Id = Guid.NewGuid().ToString("N"), Title = text.Length > 42 ? text[..42] + "…" : text };
                chats.Add(curChat);
            }
            if (curChat.Msgs.Count > 400) curChat.Msgs.RemoveRange(0, curChat.Msgs.Count - 400);
            curChat.Msgs.Add(new StoredMsg { Role = role, Text = text });
            curChat.Updated = DateTime.Now;
            while (chats.Count > 40) chats.Remove(chats.OrderBy(c => c.Updated).First());
            SaveChats();
        }
        catch { }
    }
    const string NoConnectMsg = "Не получилось получить ответ. Проверь интернет. Если интернет в порядке — возможно, Gemini недоступен в твоём регионе: попробуй включить VPN и повтори.";
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25), MaxResponseContentBufferSize = 1_000_000 };
    const int MaxReply = 1500, MaxArg = 200;
    // названия треков уходят в ctx как данные: убираем переводы строк/управляющие символы и режем длину (защита от prompt-injection через названия)
    static string Clean(string s, int n = 80)
    {
        s ??= "";
        var sb = new StringBuilder(Math.Min(s.Length, n));
        foreach (var ch in s) { if (sb.Length >= n) break; sb.Append(char.IsControl(ch) ? ' ' : ch); }
        return sb.ToString().Trim();
    }
    static string lastUserText = "";
    static string Cap(string s, int n) { s ??= ""; return s.Length > n ? s[..n] : s; }

    // то же, что разрешает сервер; всё остальное игнорируется и здесь
    static readonly HashSet<string> Allowed = new()
    {
        "suggest_track", "play_track", "offer_track", "set_setting", "open_debug", "search", "play_pause", "next", "prev", "shuffle", "open_player", "open_home", "open_charts",
        "open_recs", "open_library", "open_settings", "open_backup", "open_account", "check_update"
    };


    // настройки, которые Каратель может менять сам (белый список; ключи, аккаунты, пароли и адреса — никогда)
    static bool BarSupported()
    {
#if IOS
        try { return UIKit.UIDevice.CurrentDevice.CheckSystemVersion(26, 0); } catch { return false; }
#else
        return false;
#endif
    }

    static void ApplySetting(string key, string val)
    {
        key = (key ?? "").Trim().ToLowerInvariant(); val = (val ?? "").Trim().ToLowerInvariant();
        bool on = val is "on" or "true" or "1" or "вкл" or "включить" or "yes" or "да";
        try
        {
            switch (key)
            {
                case "dark_bar":
                    if (!BarSupported()) { Dbg.Log("каратель", "dark_bar: недоступно на этом устройстве"); return; }
                    Preferences.Set("tint_bar", on);
#if IOS
                    MainThread.BeginInvokeOnMainThread(() => KaraokeApp.IosTabs.ApplyBarStyle());
#endif
                    break;
                case "karatel_voice":
                    if (val is "voice" or "always" or "off") KaratelVoice.Mode = val;
                    break;
                case "wake_word":
                    // включение микрофонного прослушивания — только если человек сам об этом просил (иначе это могла вставить инъекция)
                    { var u = Norm(lastUserText); if (on && !(u.Contains("слов") || u.Contains("актив") || u.Contains("кара") || u.Contains("прослуш"))) { Dbg.Log("каратель", "wake_word on отклонён: человек не просил"); return; } }
                    if (WakeWord.Supported) KaratelVoice.Wake = on;
                    break;
                case "shuffle":
                    if (Playback.Shuffle != on) Playback.ToggleShuffle();
                    break;
                default: Dbg.Log("каратель", "set_setting: неизвестная настройка " + key); return;
            }
            Dbg.Log("каратель", $"настройка {key} = {val}");
        }
        catch (Exception ex) { Dbg.Log("каратель", "set_setting: " + ex.Message); }
    }


    // ---------- «Включить этот трек?» → «да» / «нет» без сервера и без раздумий ----------
    static List<(string Id, string Title)> offers = new();
    public static bool HasOffers => offers.Count > 0;

    static (string Reply, Act Act)? MatchOffer(string text)
    {
        if (offers.Count == 0)
        {
            // запасной вариант: сервер назвал скачанный трек в тексте, но не поставил offer_track — берём его из последнего ответа
            try
            {
                var lm = History.Count >= 2 && History[^2].Role == "model" ? Norm(History[^2].Text) : "";
                if (lm.Length > 0 && lm.Contains("включ"))
                {
                    var found = Library.Items.Where(x => !string.IsNullOrWhiteSpace(x.Title) && Norm(x.Title).Length >= 3 && lm.Contains(Norm(x.Title))).Take(2).ToList();
                    if (found.Count == 1) offers.Add((found[0].Id, string.IsNullOrWhiteSpace(found[0].Artist) ? found[0].Title : found[0].Title + " — " + found[0].Artist));
                }
            }
            catch { }
        }
        if (offers.Count == 0) return null;
        var list = offers.ToList();
        var t = Norm(text);
        var words = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0 || words.Length > 6) { offers.Clear(); return null; }
        string[] yesExact = { "да", "го", "ок", "yes", "точно", "жги", "норм", "ага", "угу", "окей", "ладно", "лады", "добро", "можно", "хочу", "давай", "давайте", "поехали", "конечно" };
        string[] yesStem = { "включ", "запуск", "запуст", "можешь", "валяй", "пойдет", "хорошо", "отлично", "супер", "класс", "согласен", "пускай", "пусть", "играй", "поставь", "разумеет", "естествен", "обязательно", "врубай", "врубь", "нормально" };
        bool IsYes(string w) => yesExact.Contains(w) || yesStem.Any(w.StartsWith);
        string[] filler = { "ну", "же", "тогда", "то", "это", "его", "её", "ее", "этот", "эту", "трек", "песню", "песня", "мне", "пожалуйста", "тоже", "и", "а", "тут", "бы", "нет", "давайте", "играть", "сейчас", "уже", "да", "можно", "ладно" };
        string[] no = { "нет", "не", "неа", "ненадо", "надо", "включай", "включи", "хочу", "отмена", "отмени", "стоп", "пока", "потом", "его", "этот", "трек", "не-а", "спасибо", "нужно", "сейчас", "ну", "нельзя", "стоит", "пожалуйста", "сегодня" };
        bool hasNo = words.Any(w => w is "нет" or "не" or "неа" or "отмена" or "отмени" or "не-а");
        bool wantOther = words.Any(w => w.StartsWith("друг") || w.StartsWith("ещ") || w.StartsWith("посовет") || w.StartsWith("предлож"));
        if (hasNo && wantOther) { offers.Clear(); return null; }   // «нет, посоветуй другой» — думает сервер
        (string Id, string Title)? pick = null;
        if (list.Count == 1) { if (!hasNo && words.All(w => filler.Contains(w) || IsYes(w)) && words.Any(IsYes)) pick = list[0]; }
        else if (!hasNo)
        {
            // несколько вариантов: «первый / второй / третий / последний / номер»
            int idx = -1;
            foreach (var w in words)
            {
                if (w.StartsWith("перв") || w == "1" || w == "один") idx = 0;
                else if (w.StartsWith("втор") || w == "2" || w == "два") idx = 1;
                else if (w.StartsWith("трет") || w == "3" || w == "три") idx = 2;
                else if (w.StartsWith("послед")) idx = list.Count - 1;
            }
            if (idx >= 0 && idx < list.Count) pick = list[idx];
            else if (words.All(w => filler.Contains(w) || IsYes(w)) && words.Any(IsYes))
                return ("Какой из них включить — первый, второй или третий?", null);   // варианты остаются
        }
        if (pick != null)
        {
            offers.Clear();
            if (Library.Items.All(x => x.Id != pick.Value.Id)) return null;
            return ($"Включаю «{pick.Value.Title}»", new Act("play_track", "", pick.Value.Id));
        }
        if (hasNo && words.All(w => no.Contains(w)))
        {
            offers.Clear();
            return ("Хорошо, не буду включать 🙂 Скажи, если захочешь другой трек.", null);
        }
        offers.Clear();   // ответили чем-то другим — предложение забываем
        return null;
    }

    // скачанные треки человека (до 60, свежие первыми) — чтобы Каратель мог советовать из них; номер → Id для play_track
    // верх чартов и рекомендации (то, что уже загружено на телефоне) — без ключей и личных данных
    static string[] BuildChartsCtx(bool recs)
    {
        try
        {
            var l = recs ? HomeFeed.Recommendations(15) : HomeFeed.LoadCached(HomeFeed.All);
            return (l ?? new()).Take(recs ? 15 : 25).Select(e => Clean($"{e.Artist} — {e.Title}", 100)).ToArray();
        }
        catch { return Array.Empty<string>(); }
    }

    // только безопасные безличные настройки (никаких ключей, аккаунтов и адресов)
    static string BuildSettingsCtx()
    {
        try
        {
            return $"перемешивание: {(Playback.Shuffle ? "вкл" : "выкл")}; озвучка Карателя: {KaratelVoice.Mode}; слово «Кара»: {(KaratelVoice.Wake ? "вкл" : "выкл")}; чарт на вкладке: {HomeFeed.TitleOf(HomeFeed.Filter)}; тёмная панель: {(Preferences.Get("tint_bar", false) ? "вкл" : "выкл")} (менять можно: {(BarSupported() ? "да" : "нет, нужен iPhone с iOS 26+")}); слово «Кара» доступно: {(WakeWord.Supported ? "да" : "нет, только iPhone")}";
        }
        catch { return ""; }
    }

    static List<string> libIds = new();
    static string[] BuildLibraryCtx()
    {
        try
        {
            var rnd = new Random();
            var items = Library.Items.Where(x => !string.IsNullOrWhiteSpace(x.Title)).Reverse().Take(60).OrderBy(_ => rnd.Next()).ToList();   // каждый раз в другом порядке — не зацикливается на одном треке
            libIds = items.Select(x => x.Id).ToList();
            Dictionary<string, int> top = new();
            try
            {
                var tl = HomeFeed.LoadCached(HomeFeed.All) ?? new();
                for (int k = 0; k < tl.Count; k++) top.TryAdd(Norm(tl[k].Title), k + 1);
            }
            catch { }
            return items.Select((x, i) => $"{i + 1}. " + Clean($"{x.Artist} — {x.Title}", 100)).ToArray();
        }
        catch { libIds = new(); return Array.Empty<string>(); }
    }


    // ---------- простые команды плеера: понимаем сами, без сервера и без раздумий ----------
    static readonly System.Text.RegularExpressions.Regex Fill = new(@"\b(кара|каратель|карателя|карась|карат|карать|карал|каратели|привет|эй|слушай|пожалуйста|плиз|давай|ну|а|и|мне|нам|ка|быстро|сейчас)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Фиксированные ответы на простые команды.</summary>
    public static readonly List<string> FixedReplies = new()
    {
        "Включаю следующий трек", "Включаю предыдущий трек", "Перемешал треки", "Треки уже перемешаны",
        "Выключил перемешивание", "Перемешивание и так выключено", "Ставлю на паузу", "Уже на паузе", "Включаю", "Уже играет",
        "Сейчас ничего не играет — выбери трек", "Сейчас ничего не играет",
        "Похоже, нет интернета — проверь подключение. Без него я умею простые команды: следующий трек, предыдущий, пауза, играть, перемешать — и отвечаю на частые вопросы про приложение."
    };

    /// <summary>Частые вопросы про приложение — отвечаем сами, без интернета. Все слова вопроса сопоставляются по началу слова; нужна хотя бы одна из каждой группы.</summary>
    static readonly (string[][] Groups, string Answer)[] Faq =
    {
        (new[]{ new[]{"ключ","gemini","джемини","гемини"} },
            "Ключ Gemini нужен, только если встроенный перестал работать. Получить его можно на сайте aistudio точка google точка com: Get API key, потом Create API key. Вставьте ключ в Настройках, в блоке про подпевки."),
        (new[]{ new[]{"копи","бэкап","бекап","резерв","диск","восстанов","синхрон"} },
            "Резервная копия: Настройки, затем «Настроить копию на Google Диск». Там можно подключить Google Диск или Яндекс Диск, настроить расписание и восстановить треки."),
        (new[]{ new[]{"подпев"} },
            "Подпевки отмечает Gemini по дорожке голоса, поэтому для этого нужен интернет. Поправить их вручную можно в разделе «Изменить подпевки»."),
        (new[]{ new[]{"караоке","минус"}, new[]{"сдела","созда","как","получ"} },
            "Чтобы сделать караоке, найдите трек в поиске или в чартах, откройте карточку и нажмите «Сделать караоке». Обработка идёт на телефоне и занимает несколько минут."),
        (new[]{ new[]{"свой","свою","загруз","добав"}, new[]{"файл","трек","песн","музык"} },
            "На Главной нажмите «Загрузить свой файл». Подойдут MP3, M4A, WAV, FLAC и OGG."),
        (new[]{ new[]{"аккаунт","вход","войти","зайти","логин","регистр"} },
            "Войти можно через почту, Google, ВКонтакте или Яндекс ID. Откройте Настройки и нажмите на карточку с вашим профилем."),
        (new[]{ new[]{"греет","нагрев","горяч","жарк","перегре","тормоз"} },
            "Телефон греется, пока нейросети обрабатывают трек. Подключите зарядку и не сворачивайте приложение на время обработки. Если стало слишком горячо — подождите, пока остынет."),
        (new[]{ new[]{"обновл","верси","нового","изменен"} },
            "Список изменений откройте в Настройках, кнопка «Что нового». Проверить, вышла ли новая версия, я смогу, когда появится интернет."),
        (new[]{ new[]{"умеешь","можешь","помощь","помоги","команд","функци"} },
            "Без интернета я умею простые команды: следующий трек, предыдущий, пауза, играть, перемешать — и отвечаю на частые вопросы про приложение. С интернетом ещё ищу треки и отвечаю на любые вопросы."),
    };

    public static IEnumerable<string> PackPhrases => FixedReplies.Concat(Faq.Select(f => f.Answer)).Concat(KaratelChat.AllReplies);
    public const int PhrasesVersion = 4;

    /// <summary>Ответ на частый вопрос без интернета; null — не нашли.</summary>
    public static string MatchFaq(string text)
    {
        string t = (text ?? "").ToLowerInvariant().Replace('ё', 'е');
        t = System.Text.RegularExpressions.Regex.Replace(t, @"[^\p{L}\p{N}\s]", " ");
        var words = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var (groups, answer) in Faq)
            if (groups.All(g => words.Any(w => g.Any(k => w.StartsWith(k))))) return answer;
        return null;
    }

    /// <summary>Распознать базовую команду («следующий трек», «перемешай», «пауза»…). null — это не простая команда.</summary>
    public static (string Reply, Act Act)? MatchLocal(string text)
    {
        string t = (text ?? "").ToLowerInvariant().Replace('ё', 'е');
        t = System.Text.RegularExpressions.Regex.Replace(t, @"[^\p{L}\p{N}\s]", " ");
        t = Fill.Replace(t, " ");
        t = System.Text.RegularExpressions.Regex.Replace(t, @"\s+", " ").Trim();
        if (t.Length == 0 || t.Split(' ').Length > 7) return null;
        // вопросы («как работает перемешивание?», «что такое пауза», «почему не…») — не команды, их отвечает сервер
        if ((text ?? "").Contains('?')) return null;
        string first = t.Split(' ')[0];
        if (first is "как" or "что" or "почему" or "зачем" or "где" or "когда" or "какой" or "какая" or "какие" or "можно" or "можешь" or "расскажи" or "объясни" or "помоги" or "скажи" or "чем" or "для" or "сколько") return null;
        // Команда — только если ВСЕ слова из «командного» набора; любое лишнее слово («работает», «почему», «не», имя…) — значит это не команда, а разговор → сервер.
        // Так работает и для безграмотных фраз без «?» и вопросительных слов.
        string[] stems = { "включ", "постав", "пауз", "стоп", "трек", "песн", "музык", "следующ", "дальш", "предыдущ", "прошл", "перемеш", "смеш",
            "вперемешку", "выключ", "отключ", "останов", "игра", "продолж", "возобнов", "снов", "обратн", "назад", "верн", "пропуст", "скип", "next", "play", "shuffle",
            "previous", "шафл", "замолч", "запуст", "сним", "воспроизвед", "плейлист", "убери", "хватит", "все", "всё", "мои", "мой", "эту", "это" };
        foreach (var w in t.Split(' '))
            if (!(w is "на" or "в" or "с" or "по" or "от") && !stems.Any(w.StartsWith)) return null;
        bool has = Playback.Track != null;
        bool Any(params string[] k) => k.Any(x => t.Contains(x));

        if (Any("перемеша", "смеша", "вперемешку", "шафл", "shuffle"))
        {
            if (Any("выключи", "отключи", "не мешай", "убери", "останови", "хватит"))
                { if (Playback.Shuffle) return ("Выключил перемешивание", new Act("shuffle", "", "")); return ("Перемешивание и так выключено", null); }
            if (Playback.Shuffle) return ("Треки уже перемешаны 😉", null);
            return ("Перемешал треки", new Act("shuffle", "", ""));
        }
        if (Any("следующ", "дальше", "скип", "пропусти", "переключи", "next") && !Any("предыдущ"))
            return has ? ("Включаю следующий трек", new Act("next", "", "")) : ("Сейчас ничего не играет — выбери трек", null);
        if (Any("предыдущ", "прошл", "вернись", "верни трек", "верни песн", "назад", "previous"))
            return has ? ("Включаю предыдущий трек", new Act("prev", "", "")) : ("Сейчас ничего не играет — выбери трек", null);
        if (Any("пауза", "паузу", "стоп", "останови", "замолч", "выключи музыку", "выключи трек", "выключи песню"))
        {
            if (!has) return ("Сейчас ничего не играет", null);
            if (!Playback.IsPlaying) return ("Уже на паузе", null);
            return ("Ставлю на паузу", new Act("play_pause", "", ""));
        }
        if (t is "играй" or "продолжай" or "продолжи" or "плей" or "включи" or "включи музыку" or "включи трек" or "включи песню" or "play" or "запусти"
            || Any("сними с паузы", "продолжи воспроизведение", "продолжи музыку", "продолжи трек", "продолжи песню", "продолжай трек", "продолжай песню", "продолжи играть", "продолжай играть", "возобнови"))
        {
            if (!has) return ("Сейчас ничего не играет — выбери трек", null);
            if (Playback.IsPlaying) return ("Уже играет 🎶", null);
            return ("Включаю", new Act("play_pause", "", ""));
        }
        return null;
    }

    /// <summary>Каратель только что включил трек (голосовой режим после этого закрывается, чтобы не ставить музыку на паузу).</summary>
    public static bool TrackStarted;

    static string Norm(string x)
    {
        x = (x ?? "").ToLowerInvariant().Replace('ё', 'е');
        x = System.Text.RegularExpressions.Regex.Replace(x, @"[^\p{L}\p{N}\s]", " ");
        return System.Text.RegularExpressions.Regex.Replace(x, @"\s+", " ").Trim();
    }

    /// <summary>«включи/поставь/запусти (трек/песню) X» → ищем X среди скачанных треков (по названию и исполнителю).</summary>
    public static (string Reply, Act Act)? MatchPlayTrack(string text)
    {
        try
        {
            var t = Norm(text);
            var m = System.Text.RegularExpressions.Regex.Match(t, @"^(?:(?:привет|эй|слушай|ну|а) )?(?:(?:кара|каратель|карась|карат|карать|карал) )?(?:пожалуйста )?(?:включи|включай|поставь|запусти|играй|врубай|врубь|давай)(?: мне)?(?: пожалуйста)?(?: трек| песню| песня| композицию| музыку)?(?: под названием| называется)? (.{2,})$");
            if (!m.Success) return null;
            var want = m.Groups[1].Value.Trim();
            if (want.Length < 2 || want is "музыку" or "дальше" or "следующий" or "предыдущий" or "трек") return null;
            TrackItem best = null; int bestScore = 0;
            foreach (var it in Library.Items.ToList())
            {
                string title = Norm(it.Title), full = Norm(it.Title + " " + it.Artist);
                int score = 0;
                if (title == want) score = 100;
                else if (full.Contains(want) || title.Contains(want)) score = 80;
                else if (want.Contains(title) && title.Length >= 3) score = 70;
                else
                {
                    var ws = want.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    int hit = ws.Count(w => w.Length >= 3 && full.Contains(w.Length > 5 ? w[..5] : w));
                    if (ws.Length > 0 && hit == ws.Count(w => w.Length >= 3) && hit > 0) score = 40 + hit;
                }
                if (score > bestScore) { bestScore = score; best = it; }
            }
            if (best == null || bestScore < 40) return null;   // не нашли среди скачанных — пусть ищет сервер (поиск)
            return ($"Включаю «{best.Title}»" + (string.IsNullOrWhiteSpace(best.Artist) ? "" : " — " + best.Artist), new Act("play_track", "", best.Id));
        }
        catch { return null; }
    }

    public static async Task<Answer> AskAsync(string text)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0) return new Answer("", new());
        if (text.Length > 400) text = text[..400];
        lastUserText = text;
        History.Add(new Msg("user", text));
        Persist("user", text);
        while (History.Count > 200) History.RemoveAt(0);
        Dbg.Log("каратель", "вопрос: " + (text.Length > 60 ? text[..60] + "…" : text));
        var offerAns = MatchOffer(text);
        if (offerAns != null)
        {
            History.Add(new Msg("model", offerAns.Value.Reply));
            Persist("model", offerAns.Value.Reply);
            Dbg.Log("каратель", "ответ на предложение трека без сервера: " + offerAns.Value.Reply);
            return new Answer(offerAns.Value.Reply, offerAns.Value.Act == null ? new() : new List<Act> { offerAns.Value.Act }, true);
        }
        var loc = MatchLocal(text);
        if (loc != null)
        {
            History.Add(new Msg("model", loc.Value.Reply));
            Persist("model", loc.Value.Reply);
            Dbg.Log("каратель", "простая команда без сервера: " + loc.Value.Reply);
            return new Answer(loc.Value.Reply, loc.Value.Act == null ? new() : new List<Act> { loc.Value.Act }, true);
        }
        // «включи трек Кубик льда» — если такой трек уже скачан, находим и включаем сами (руками тянуться не нужно)
        var pt = MatchPlayTrack(text);
        if (pt != null)
        {
            History.Add(new Msg("model", pt.Value.Reply));
            Persist("model", pt.Value.Reply);
            Dbg.Log("каратель", "включаю скачанный трек без сервера: " + pt.Value.Reply);
            return new Answer(pt.Value.Reply, new List<Act> { pt.Value.Act }, true);
        }
        // лёгкое общение («привет», «как дела», «спасибо», «пока»…) — отвечаем сами, мгновенно и с интернетом, и без
        var chat = KaratelChat.Match(text);
        if (chat != null)
        {
            History.Add(new Msg("model", chat));
            Persist("model", chat);
            Dbg.Log("каратель", "разговорная фраза без сервера");
            return new Answer(chat, new(), true);
        }
        // без интернета: частые вопросы про приложение отвечаем сами
        bool offline = false;
        try { offline = Connectivity.Current.NetworkAccess != NetworkAccess.Internet; } catch { }
        if (offline)
        {
            string faq = MatchFaq(text);
            string r = faq ?? FixedReplies[12];
            History.Add(new Msg("model", r));
            Persist("model", r);
            Dbg.Log("каратель", "офлайн-ответ" + (faq != null ? " (частый вопрос)" : " (подсказка)"));
            return new Answer(r, new(), true);
        }
        try
        {
            var t = Playback.Track;
            var body = JsonSerializer.Serialize(new
            {
                messages = HintedMessages(),
                ctx = new
                {
                    version = AppInfo.Current.VersionString,
                    platform = DeviceInfo.Platform.ToString(),
                    track = t == null ? "" : Clean($"{t.Artist} — {t.Title}", 100),
                    library = BuildLibraryCtx(),
                    charts = BuildChartsCtx(false),
                    recs = BuildChartsCtx(true),
                    settings = BuildSettingsCtx()
                }
            });
            if (Stats.Banned) { Stats.ShowBanPage(); return new Answer("Доступ к серверным функциям ограничен. Подробности — на экране «Доступ ограничен».", new()); }
            using var rq = new HttpRequestMessage(HttpMethod.Post, GeminiBack.ProxyUrl + "/assistant") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            rq.Headers.Add("x-dev", Stats.DeviceId);
            using var resp = await Http.SendAsync(rq);
            if ((int)resp.StatusCode >= 500) throw new HttpRequestException("сервер/Gemini недоступен: " + (int)resp.StatusCode);
            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new HttpRequestException("неверный ответ сервера");
            string reply = root.TryGetProperty("reply", out var r) && r.ValueKind == JsonValueKind.String ? Cap(r.GetString(), MaxReply) : "";
            var acts = new List<Act>();
            offers.Clear();
            if (root.TryGetProperty("actions", out var a) && a.ValueKind == JsonValueKind.Array)
                foreach (var x in a.EnumerateArray())
                {
                    if (x.ValueKind != JsonValueKind.Object) continue;
                    if (acts.Count >= 3) break;
                    string type = x.TryGetProperty("type", out var ty) && ty.ValueKind == JsonValueKind.String ? ty.GetString() ?? "" : "";
                    if (!Allowed.Contains(type)) continue;
                    if (type == "offer_track")
                    {
                        // Каратель предложил трек из скачанных и спросил «Включить?» — запоминаем, дальше «да/нет» обрабатываем сами, мгновенно
                        string nm = x.TryGetProperty("name", out var on0) && on0.ValueKind == JsonValueKind.String ? Cap(on0.GetString(), 20) : "";
                        if (int.TryParse(nm.Trim().TrimEnd('.'), out var num) && num >= 1 && num <= libIds.Count)
                        {
                            var tr0 = Library.Items.FirstOrDefault(z => z.Id == libIds[num - 1]);
                            if (tr0 != null && !offers.Any(o => o.Id == tr0.Id)) offers.Add((tr0.Id, string.IsNullOrWhiteSpace(tr0.Artist) ? tr0.Title : tr0.Title + " — " + tr0.Artist));
                        }
                        continue;
                    }
                    acts.Add(new Act(type,
                        x.TryGetProperty("query", out var q) && q.ValueKind == JsonValueKind.String ? Cap(q.GetString(), MaxArg) : "",
                        x.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? Cap(n.GetString(), MaxArg) : ""));
                }
            if (string.IsNullOrWhiteSpace(reply)) reply = "Не расслышал, повтори ещё раз 🙂";
            History.Add(new Msg("model", reply));
            Persist("model", reply);
            Dbg.Log("каратель", $"ответ получен ({reply.Length} симв., действий {acts.Count})");
            return new Answer(reply, acts);
        }
        catch (Exception ex)
        {
            Dbg.Log("каратель", "ошибка запроса: " + ex.Message);
            if (History.Count > 0 && History[^1].Role == "user") History.RemoveAt(History.Count - 1);
            try { if (curChat != null && curChat.Msgs.Count > 0 && curChat.Msgs[^1].Role == "user") { curChat.Msgs.RemoveAt(curChat.Msgs.Count - 1); SaveChats(); } } catch { }
            return new Answer(NoConnectMsg, new());
        }
    }

    // последние реплики; к последней реплике человека добавляется подсказка о разнообразии
    static object[] HintedMessages()
    {
        var l = History.TakeLast(8).ToList();
        var res = new List<object>();
        for (int i = 0; i < l.Count; i++)
        {
            string tx = l[i].Text;
            if (i == l.Count - 1 && l[i].Role == "user")
                tx += "\n(служебная подсказка, не произноси её: если просят несколько треков — назови ровно столько, сколько просят, все РАЗНЫЕ, и для каждого поставь offer_track, а в тексте спроси, какой включить; не повторяй треки, которые уже называл раньше в этом разговоре; не выбирай трек только потому, что он на первом месте в чарте; выбирай по-разному.)";
            res.Add(new { role = l[i].Role, text = tx });
        }
        return res.ToArray();
    }

    /// <summary>Найти скачанный трек по Id, номеру из списка или по названию/исполнителю (на случай, если модель назвала текстом).</summary>
    public static TrackItem ResolveTrack(string name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0) return null;
        var tr = Library.Items.FirstOrDefault(x => x.Id == name);
        if (tr == null && int.TryParse(name.TrimEnd('.'), out var num) && num >= 1 && num <= libIds.Count)
            tr = Library.Items.FirstOrDefault(x => x.Id == libIds[num - 1]);
        if (tr == null)
        {
            var n = Norm(name);
            if (n.Length >= 3)
                tr = Library.Items.FirstOrDefault(x => { var t = Norm(x.Title); return t.Length >= 3 && (n.Contains(t) || t.Contains(n)); });
        }
        if (tr == null) Dbg.Log("каратель", "play_track: трек не найден по «" + name + "»");
        return tr;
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
                    case "play_track":
                    {
                        var tr = ResolveTrack(a.Name);
                        if (tr != null) { await Playback.StartQuietAsync(tr, null); TrackStarted = true; }
                        break;
                    }
                    case "play_pause": if (Playback.Track != null) Playback.Toggle(); break;
                    case "next": if (Playback.Track != null) Playback.Next(false); break;
                    case "prev": if (Playback.Track != null) Playback.Previous(); break;
                    case "shuffle": Playback.ToggleShuffle(); break;
                    case "open_player": if (Playback.Track != null) await SafeGo("player"); break;
                    case "open_home": await SafeGo("//home"); break;
                    case "open_charts": await SafeGo("//charts"); break;
                    case "open_library": await SafeGo("//library"); break;
                    case "open_recs": await SafeGo("recs"); break;
                    case "open_settings": await SafeGo("settings"); break;
                    case "open_backup": await SafeGo("backup"); break;
                    case "open_account": await SafeGo("account"); break;
                    case "open_debug": await SafeGo("debug"); break;
                    case "set_setting": ApplySetting(a.Name, a.Query); break;
                    case "check_update":
                        if (DeviceInfo.Platform == DevicePlatform.Android)
                        {
                            var rel = await Updater.CheckAsync();
                            if (rel != null) { Updater.Pending = rel; await SafeGo("update"); }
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
