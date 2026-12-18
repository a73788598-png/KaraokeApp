using KaraokeApp.Models;

namespace KaraokeApp.Services;

/// <summary>
/// Фоновое обновление уже обработанных треков после выхода новой версии:
/// пересчёт подпевок и подстройки текста. Идёт при запуске приложения, никого не ждёт.
/// </summary>
public static class Migration
{
    static readonly object Gate = new();
    static Task running;
    static string currentId;
    static TaskCompletionSource currentDone;

    static CancellationTokenSource cts = new();
    static volatile bool paused;

    public static string Status = "";
    public static string LastError = "";
    public static bool IsRunning => running != null && !running.IsCompleted;

    /// <summary>
    /// Без аргументов — лёгкая сверка текстов (при запуске). includeSplit — ещё и пересчёт звука нейросетями:
    /// тяжёлый, поэтому только по кнопке; идёт на всех ядрах, экран не гаснет.
    /// </summary>
    public static void Start(bool includeSplit = false, bool quiet = false)
    {
        lock (Gate)
        {
            if (running != null && !running.IsCompleted) return;
            running = Task.Run(() => RunAsync(includeSplit, quiet));
        }
    }

    /// <summary>
    /// Тихое автообновление: при запуске и после каждого нового трека. Если выбрано «Высокое» — старые треки
    /// фоном доделываются всеми нейросетями (на половине ядер, без блокировки экрана).
    /// </summary>
    public static void StartAuto()
    {
        Start(Prefs.Quality == "high" && HeavyOk(), true);
    }

    /// <summary>Тяжёлое тихое улучшение звука — только пока телефон на зарядке и не горячий (иначе греется при обычном просмотре).</summary>
    public static bool HeavyOk()
    {
        try
        {
            var st = Microsoft.Maui.Devices.Battery.Default.State;
            if (st != Microsoft.Maui.Devices.BatteryState.Charging && st != Microsoft.Maui.Devices.BatteryState.Full) return false;
#if IOS
            if (Foundation.NSProcessInfo.ProcessInfo.ThermalState != Foundation.NSProcessInfoThermalState.Nominal) return false;
            if (Foundation.NSProcessInfo.ProcessInfo.LowPowerModeEnabled) return false;
#endif
            return true;
        }
        catch { return false; }
    }

    /// <summary>Пока человек обрабатывает новый трек — фоновые задачи уступают процессор.</summary>
    public static void Pause(bool on)
    {
        paused = on;
        if (on) { try { cts.Cancel(); } catch { } }
        else StartAuto();
    }

    static bool NeedsLight(TrackItem t) =>
        NeedsOriginal(t) || (t.HasLyrics && !t.ManualSync && t.RefineVersion < VocalTiming.RefineVersion);

    static bool NeedsOriginal(TrackItem t) =>
        !t.OriginalChecked && !t.ManualSync && t.LyricsSource != "lrclib";

    public static bool Needs(TrackItem t) =>
        NeedsOriginal(t) ||
        VocalSplit.NeedsUpdate(t) ||
        (t.HasLyrics && !t.ManualSync && t.RefineVersion < VocalTiming.RefineVersion);

    /// <summary>Если этот трек сейчас обновляется — дождаться (обычно пара секунд).</summary>
    public static Task WaitFor(string id)
    {
        lock (Gate)
            return currentId == id && currentDone != null ? currentDone.Task : Task.CompletedTask;
    }

    public static void CancelRun() { try { cts.Cancel(); } catch { } }

    static async Task RunAsync(bool includeSplit, bool quiet)
    {
        bool bg = includeSplit && !quiet;
        if (bg) BgJob.Start("upgrade", "Улучшаем звук", "Готовлюсь…", CancelRun);
        try { if (quiet && includeSplit) await Task.Delay(TimeSpan.FromSeconds(10)); } catch { }
        if (includeSplit && !quiet) MainThread.BeginInvokeOnMainThread(() => DeviceDisplay.Current.KeepScreenOn = true);
        try { await RunLoop(includeSplit, quiet); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { LastError = $"{ex.GetType().Name}: {ex.Message}"; }
        finally
        {
            if (includeSplit && !quiet) MainThread.BeginInvokeOnMainThread(() => DeviceDisplay.Current.KeepScreenOn = false);
            if (bg) BgJob.End("upgrade", string.IsNullOrEmpty(LastError));
        }
    }

    static async Task RunLoop(bool includeSplit, bool quiet)
    {
        // два прохода: трек, который сейчас играет, обновим, когда его перестанут слушать
        for (int pass = 0; pass < 20; pass++)
        {
            var todo = Library.Items.ToList().Where(t => includeSplit ? Needs(t) : NeedsLight(t)).ToList();
            if (todo.Count == 0) { Status = "Все треки обновлены"; return; }
            bool skipped = false;
            int k = 0;
            foreach (var t in todo)
            {
                k++;
                while (paused) await Task.Delay(2000);
                if (quiet && includeSplit && !HeavyOk()) { Status = "Улучшение звука подождёт зарядку и остывание"; return; }
                if (Playback.Track?.Id == t.Id) { skipped = true; Status = $"«{t.Title}» сейчас открыт в плеере — обновлю, когда закроете"; continue; }
                Status = $"Обновляю {k} из {todo.Count}: {t.Title}";
                if (includeSplit && !quiet) BgJob.Update((k - 1) / (double)todo.Count, "Улучшаем звук", $"{k} из {todo.Count}: {t.Title}");
                var done = new TaskCompletionSource();
                lock (Gate) { currentId = t.Id; currentDone = done; }
                if (cts.IsCancellationRequested) cts = new CancellationTokenSource();
                var token = cts.Token;
                try { await Task.Run(() => UpdateTrack(t, includeSplit, quiet, token)); }
                catch (OperationCanceledException) { skipped = true; }
                catch (Exception ex) { LastError = $"{t.Title}: {ex.GetType().Name}: {ex.Message}"; }
                finally
                {
                    lock (Gate) { currentId = null; currentDone = null; }
                    done.TrySetResult();
                }
            }
            if (!skipped) { Status = Library.Items.Any(x => includeSplit ? Needs(x) : NeedsLight(x)) ? "Не всё удалось обновить" : "Все треки обновлены"; return; }
            await Task.Delay(TimeSpan.FromSeconds(30));
        }
    }

    static async Task UpdateTrack(TrackItem t, bool includeSplit, bool quiet, CancellationToken ct)
    {
        // текст: есть ли в интернете оригинал с таймингами — тогда ставим его
        if (NeedsOriginal(t))
        {
            try
            {
                var user = LyricLine.ParseLrc(t.SyncedLyrics).Select(l => l.Text).Where(x => LyricsMatch.Norm(x).Length > 0).ToList();
                if (user.Count == 0 && !string.IsNullOrWhiteSpace(t.PlainLyrics))
                    user = t.PlainLyrics.Replace("\r", "").Split('\n').Where(x => LyricsMatch.Norm(x).Length > 0).ToList();
                var original = await LyricsMatch.FindOriginalAsync(t, user);
                if (original != null)
                {
                    t.SyncedLyrics = original;
                    t.OriginalLyrics = original;
                    t.LyricsSource = "lrclib";
                    t.Refined = false;
                    t.RefineVersion = 0;
                }
                t.OriginalChecked = true;
                Library.Save();
            }
            catch { } // нет интернета — проверим в следующий раз
        }

        if (includeSplit && VocalSplit.NeedsUpdate(t))
        {
            MdxSeparator.Background = quiet; // тихий режим — половина ядер, по кнопке — все
            try { VocalSplit.Update(t, ct); }
            finally { MdxSeparator.Background = false; }
        }

        if (t.HasLyrics && !t.ManualSync && t.RefineVersion < VocalTiming.RefineVersion)
        {
            string source = t.OriginalLyrics;
            if (source == null && t.Refined && t.LyricsSource != "user")
            {
                // старая подстройка могла сдвинуть строки — берём исходные тайминги из базы,
                // но только если это тот же самый текст (свой текст пользователя не трогаем)
                try
                {
                    var found = await LrcLib.SearchAsync($"{t.Artist} {t.Title}".Trim());
                    var cand = found.FirstOrDefault(r => r.HasSynced && Math.Abs(r.Duration - t.Duration) < 6)?.SyncedLyrics;
                    if (cand != null && LyricsMatch.SameText(LyricLine.ParseLrc(t.SyncedLyrics), LyricLine.ParseLrc(cand)))
                        source = cand;
                }
                catch { }
            }
            source ??= t.SyncedLyrics;

            var voice = VocalTiming.Load(t.Id);
            var refined = VocalTiming.Refine(LyricLine.ParseLrc(source), voice);
            t.OriginalLyrics ??= source;
            t.SyncedLyrics = Lrc.Build(refined);
            t.Refined = true;
            t.RefineVersion = VocalTiming.RefineVersion;
            Library.Save();
        }
    }
}
