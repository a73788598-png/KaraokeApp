using System.Text.Json;
using KaraokeApp.Audio;

namespace KaraokeApp.Services;

/// <summary>Что нового в каждой версии — показывается один раз после обновления.</summary>
public static class Changelog
{
    public static readonly (string version, string[] items)[] All =
    {
        ("1.9.3", new[]
        {
            "Новый экран «Изменить подпевки» (карандашик → настройки трека): звучит оригинал, виден весь текст, время показано точно (м:сс:сс). Нажмите «подпевка начинается здесь» и «заканчивается здесь» — отрезок добавится в список. Список по умолчанию — то, что нашла нейросеть; «Сбросить» возвращает его"
        }),
        ("1.9.2", new[]
        {
            "Подпевки вручную по времени: карандашик → настройки трека → «Подпевки по времени» (минуты:секунды.миллисекунды, по одной на строку). В этих местах голос играет громкостью подпевок — точнее любой автоматики"
        }),
        ("1.9.1", new[]
        {
            "Подпевки через Gemini теперь работают без своего ключа — через общий сервер приложения. Свой ключ в «Настройках» по-прежнему можно ввести (там есть инструкция, где его взять)"
        }),
        ("1.9.0", new[]
        {
            "Подпевки через Gemini: в «Настройках» вставьте свой ключ Google AI — в фоне приложение определит строки-подпевки (даже без скобок) для всех треков с нейросетями. Ключ хранится только на телефоне",
            "Подпевками считаются строки от Gemini и ваши ручные отметки (нажать и подержать подсвеченную строку)"
        }),
        ("1.8.10", new[]
        {
            "Откат: автоматические подпевки (по скобкам и по сравнению дорожек) отключены — они путали строки. Звук снова как до 1.8.4; подпевкой считаются только строки, отмеченные вручную (нажать и подержать подсвеченную строку)"
        }),
        ("1.8.9", new[]
        {
            "Подпевки в скобках: точнее ищется место «у-у» в конце и начале строки — по паузе перед ним, а не «за секунду до конца»"
        }),
        ("1.8.8", new[]
        {
            "Исправлено: после долгого нажатия на строку текст «зависал» и переставал прокручиваться за песней"
        }),
        ("1.8.7", new[]
        {
            "Подпевки без скобок: строки, которые поёт бэк-дорожка, определяются автоматически и подкрашиваются фиолетовым",
            "Нажмите и подержите уже подсвеченную строку — она станет подпевкой (или перестанет ею быть); отметка запоминается для трека"
        }),
        ("1.8.6", new[]
        {
            "Подпевки в скобках: границы берутся шире и привязаны к концу/началу фразы — «у-у» в конце строки больше не обрезается наполовину",
            "Долгое нажатие на строку: срабатывает быстрее (0,45 с), учитывает строку, которая была активна в момент касания, и не подвисает"
        }),
        ("1.8.5", new[]
        {
            "Исправлено: при подпевках по скобкам пропадала часть музыки — теперь дорожки вне скобок играют каждая по своему ползунку"
        }),
        ("1.8.4", new[]
        {
            "Если текст убегает или отстаёт на строчку — нажмите и подержите строку, которая поётся прямо сейчас: весь текст после неё встанет на место (запоминается для трека)",
            "Свой текст: пустые строки считаются границами куплетов при подстройке по голосу",
            "Подпевки в скобках снова работают как бэк-вокал",
            "Чарты: потяните вниз, чтобы обновить; «обновлено только что»"
        }),
        ("1.8.3", new[]
        {
            "Свой текст без таймингов: строки теперь привязываются к настоящим фразам голоса, а не делятся по слогам — длинные строки больше не уводят текст на строчку вперёд"
        }),
        ("1.8.2", new[]
        {
            "Длинные строки: исправлен лишний перенос текста при увеличении активной строки — строки больше не наезжают друг на друга и заливка идёт ровно",
            "Осторожнее сдвигаем текст целиком: не трогаем песни с повторами"
        }),
        ("1.8.1", new[]
        {
            "Заливка текста без белой каймы: спетая и не спетая части рисуются раздельно, ножки букв (например F) закрашиваются полностью, в том числе на перенесённых строках"
        }),
        ("1.8.0", new[]
        {
            "Системный плеер: обложка, полоса перемотки, перемешивание и повтор в шторке, на экране блокировки и в мини-плеере устройства",
            "Управление с наушников и Bluetooth-кнопок"
        }),
        ("1.7.1", new[]
        {
            "Исправлена ошибка скачивания нейросетей и обновлений (запрет сети на главном потоке)"
        }),
        ("1.7.0", new[]
        {
            "Музыка играет при выключенном экране и в фоне, управление в шторке уведомлений",
            "Кнопка устройств: телефон, наушники, Bluetooth — с точными названиями",
            "Обложка на весь экран или текст: переключатель сверху, нажатие на обложку, вибро-отклик",
            "Кнопки перемешивания, повтора и текста подсвечиваются, когда включены",
            "Исправлено название приложения на KaraNova"
        }),
        ("1.6.0", new[]
        {
            "Новое название и иконка: KaraNova",
            "«Высокое»: первый результат быстрее, потом трек тихо дорабатывается всеми нейросетями в фоне; старые треки тоже",
            "Текст: поиск большого сдвига (до 12 с), строка загорается чуть раньше, плавнее рисование",
            "Текст нельзя прокрутить в пустоту: упирается в первую и последнюю строки"
        }),
        ("1.5.0", new[]
        {
            "Текст песни двигается плавно (частота кадров экрана), красное плавно «забирает» буквы",
            "Плавный переход: следующий трек меняет карточку и текст сразу, с отсчётом 3-2-1",
            "Вкладки и треки открываются быстрее",
            "В Настройках видно, сколько заняла каждая нейросеть"
        }),
        ("1.4.0", new[]
        {
            "Настройки как в Spotify: «Воспроизведение» и «Качество медиафайлов»",
            "Эквалайзер на 6 полос с готовыми пресетами",
            "Выбор качества обработки при первом треке (Авто / Низкое / Обычное / Высокое)",
            "Текст: плавное красное свечение вместо побуквенной заливки, более точная синхронизация",
            "Треки и библиотека открываются быстрее"
        }),
        ("1.3.0", new[]
        {
            "Новая очередь: обложки, плавное появление и вибро-отклик на кнопки",
            "Плавные переходы между треками (настраиваются в Настройках)",
            "Пересчёт звука старых треков теперь по кнопке в Настройках: быстрее и без неожиданной нагрузки"
        }),
        ("1.2.0", new[]
        {
            "Очередь: после трека сам включается следующий из «Скачанных»",
            "Кнопки перемешивания, повтора (весь плейлист / один трек), предыдущий и следующий трек",
            "Обратный отсчёт 3-2-1 перед началом пения",
            "Три нейросети: голос, чистая музыка и подпевки отдельно — минус стал чище",
            "Поиск: скачанные треки первыми, обложки, без повторов",
            "Текст: вставленный текст сверяется с оригиналом в интернете",
            "В настройках виден ход обновления старых треков",
            "Самообновление: при выходе новой версии появится окно с описанием и кнопкой «Обновить»"
        })
    };

    public static string[] For(string version) =>
        All.FirstOrDefault(x => x.version == version).items ?? Array.Empty<string>();
}

/// <summary>Проверка новой версии на GitHub (раздел Releases) и установка APK.</summary>
public static class Updater
{
    /// <summary>Репозиторий с релизами: владелец/название.</summary>
    public const string Repo = "a73788598-png/KaraokeApp";

    public sealed record Release(string Version, string Notes, string ApkUrl);

    /// <summary>Что показать на полноэкранном окне: доступное обновление или «что нового» после обновления.</summary>
    public static Release Pending;
    public static string[] PendingNews;

    public static string CurrentVersion => AppInfo.Current.VersionString;

    static HttpClient NewClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("KaraokeApp");
        return http;
    }

    /// <summary>Новая версия или null, если обновлений нет (или нет интернета).</summary>
    public static async Task<Release> CheckAsync()
    {
        try
        {
            using var http = NewClient();
            var json = await http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest");
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string tag = root.GetProperty("tag_name").GetString()?.TrimStart('v', 'V') ?? "";
            if (!Version.TryParse(tag, out var latest) || !Version.TryParse(CurrentVersion, out var current)) return null;
            if (latest <= current) return null;

            string apk = null;
            foreach (var a in root.GetProperty("assets").EnumerateArray())
            {
                var name = a.GetProperty("name").GetString() ?? "";
                if (name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
                {
                    apk = a.GetProperty("browser_download_url").GetString();
                    break;
                }
            }
            if (apk == null) return null;
            string notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
            return new Release(tag, notes.Trim(), apk);
        }
        catch { return null; }
    }

    public static bool CanInstall => ApkInstaller.CanInstall;
    public static void OpenInstallSettings() => ApkInstaller.OpenInstallSettings();

    public static async Task DownloadAndInstallAsync(Release r, IProgress<double> progress)
    {
        var path = Path.Combine(FileSystem.CacheDirectory, "update.apk");
        if (File.Exists(path)) File.Delete(path);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("KaraokeApp");
        using var resp = await Task.Run(() => http.GetAsync(r.ApkUrl, HttpCompletionOption.ResponseHeadersRead));
        resp.EnsureSuccessStatusCode();
        long total = resp.Content.Headers.ContentLength ?? 0;
        await using (var src = await resp.Content.ReadAsStreamAsync())
        await using (var dst = File.Create(path))
        {
            var buf = new byte[1 << 16];
            long done = 0; int n;
            while ((n = await src.ReadAsync(buf)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n));
                done += n;
                if (total > 0) progress?.Report(done / (double)total);
            }
        }
        ApkInstaller.Install(path);
    }

    /// <summary>Экран «Что нового»: один раз после смены версии.</summary>
    public static string[] TakeWhatsNew()
    {
        var current = CurrentVersion;
        var last = Preferences.Get("last_version", null);
        if (last == current) return null;
        Preferences.Set("last_version", current);
        var items = Changelog.For(current);
        return items.Length == 0 ? null : items;
    }
}
