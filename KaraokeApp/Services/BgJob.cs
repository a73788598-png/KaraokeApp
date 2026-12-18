#if IOS
using BackgroundTasks;
using Foundation;
using UIKit;
#endif

namespace KaraokeApp.Services;

/// <summary>
/// Долгая работа (обработка трека, улучшение звука), которая продолжается после сворачивания приложения.
/// На iOS 26 это BGContinuedProcessingTask: система сама показывает прогресс в Live Activity / Dynamic Island,
/// а человек может отменить задачу кнопкой. Расширение (отдельный App ID) для этого не нужно.
/// На остальных системах — ничего не делает.
/// </summary>
public static class BgJob
{
#if IOS
    // Идентификатор задачи обязан начинаться с НАСТОЯЩЕГО bundle id приложения. При установке через Sideloadly он может отличаться от com.karaoke.app.
    static string Prefix => (NSBundle.MainBundle.BundleIdentifier ?? "com.karaoke.app") + ".job.";
    /// <summary>Что произошло с фоновой задачей (для диагностики; показывается один раз при ошибке).</summary>
    public static string Diag { get; private set; }
    static nint bgId = UIApplication.BackgroundTaskInvalid;
    static bool diagShown;
    static readonly string[] Keys = { "make", "upgrade", "net", "sync", "update", "pack" };
    static readonly object Gate = new();
    static BGContinuedProcessingTask cur;
    static string curKey;
    static double pendF;
    static string pendTitle, pendSub;
    static Action cancelCb;
    static System.Threading.Timer beat;
    static long lastShown;

    [System.Runtime.InteropServices.DllImport("/usr/lib/libSystem.dylib")]
    static extern nuint os_proc_available_memory();

    /// <summary>Записываем «последнее известное состояние» работы: если приложение убьют, при следующем запуске покажем, что было (память, нагрев, прогресс).</summary>
    static void Snap(string why)
    {
        try
        {
            long mb = (long)(os_proc_available_memory() / 1024 / 1024);
            var st = UIApplication.SharedApplication.ApplicationState.ToString();
            var th = NSProcessInfo.ProcessInfo.ThermalState.ToString();
            var line = $"{DateTime.Now:HH:mm:ss} {why}; ключ {curKey}; прогресс {lastShown / 10}%; экран: {st}; свободно памяти {mb} МБ; нагрев {th}";
            Preferences.Set("bg_last", line);
            Dbg.Log("фон", line);
        }
        catch { }
    }

    /// <summary>Если прошлый запуск закончился посреди задачи — вернуть текст с последним состоянием (один раз).</summary>
    public static string TakeCrash()
    {
        try
        {
            if (!Preferences.Get("bg_active", false)) return null;
            Preferences.Set("bg_active", false);
            return Preferences.Get("bg_last", "нет данных");
        }
        catch { return null; }
    }

    /// <summary>Система считает задачу зависшей, если прогресс долго не двигается (например, пока идёт один долгий шаг). Раз в несколько секунд чуть сдвигаем счётчик, пока работа реально идёт.</summary>
    static void Heartbeat()
    {
        try
        {
            BGContinuedProcessingTask t; double f;
            lock (Gate) { t = cur; f = pendF; }
            if (t == null) return;
            long real = (long)(Math.Clamp(f, 0, 1) * 1000);
            Snap("пульс");
            long v = Math.Max(real, lastShown);
            if (v == lastShown && v < 995) v++;
            lastShown = v;
            t.Progress.CompletedUnitCount = v;
        }
        catch { }
    }

    /// <summary>Вызывается один раз до конца запуска приложения: регистрирует обработчики задач.</summary>
    public static void Register()
    {
        try
        {
            if (!UIDevice.CurrentDevice.CheckSystemVersion(26, 0)) return;
            foreach (var k in Keys)
            {
                var key = k;
                // регистрировать можно только то, что перечислено в Info.plist, иначе система роняет приложение
                if (!Permitted(Prefix + key)) { Diag = "bundle id " + NSBundle.MainBundle.BundleIdentifier + ": идентификатор " + Prefix + key + " не разрешён в Info.plist"; continue; }
                BGTaskScheduler.Shared.Register(Prefix + key, null, task =>
                {
                    try
                    {
                        if (task is not BGContinuedProcessingTask t) return;
                        lock (Gate)
                        {
                            cur = t;
                            curKey = key;
                            t.ExpirationHandler = () =>
                            {
                                Action cb;
                                Snap("система остановила задачу (ExpirationHandler)");
                                lock (Gate) { cb = cancelCb; cur = null; }
                                try { cb?.Invoke(); } catch { }
                            };
                            t.Progress.TotalUnitCount = 1000;
                        }
                        Apply();
                    }
                    catch { }
                });
            }
        }
        catch { }
    }

    static bool Permitted(string id)
    {
        try
        {
            var arr = NSBundle.MainBundle.ObjectForInfoDictionary("BGTaskSchedulerPermittedIdentifiers") as NSArray;
            if (arr == null) return false;
            for (nuint i = 0; i < arr.Count; i++)
                if (arr.GetItem<NSString>(i).ToString() == id) return true;
        }
        catch { }
        return false;
    }

    static void Apply()
    {
        try
        {
            BGContinuedProcessingTask t;
            double f; string title, sub;
            lock (Gate) { t = cur; f = pendF; title = pendTitle; sub = pendSub; }
            if (t == null) return;
            t.Progress.CompletedUnitCount = Math.Max((long)(Math.Clamp(f, 0, 1) * 1000), lastShown);
            if (title != null) t.UpdateTitle(title, sub ?? "");
            if (t.Progress.CompletedUnitCount > lastShown) lastShown = t.Progress.CompletedUnitCount;
            lock (Gate) beat ??= new System.Threading.Timer(_ => Heartbeat(), null, 4000, 4000);
        }
        catch { }
    }
#endif

    /// <summary>Начать задачу. title — крупная строка («Отделяем подпевки»), subtitle — название трека. onCancel — если человек остановил задачу в системном окне.</summary>
    public static void Start(string key, string title, string subtitle, Action onCancel = null)
    {
#if IOS
        try
        {
            // запасной вариант для любой iOS: система даёт примерно полминуты после сворачивания
            if (bgId == UIApplication.BackgroundTaskInvalid)
                bgId = UIApplication.SharedApplication.BeginBackgroundTask("karanova-job", () =>
                {
                    // по истечении времени задачу обязательно нужно завершить, иначе система убивает приложение
                    var id = bgId; bgId = UIApplication.BackgroundTaskInvalid;
                    try { if (id != UIApplication.BackgroundTaskInvalid) UIApplication.SharedApplication.EndBackgroundTask(id); } catch { }
                });
            if (!UIDevice.CurrentDevice.CheckSystemVersion(26, 0)) return;
            lock (Gate) { pendF = 0; pendTitle = title; pendSub = subtitle; cancelCb = onCancel; }
            Preferences.Set("bg_active", true); curKey = key; Snap("старт");
            if (!Permitted(Prefix + key)) { Diag ??= "bundle id " + NSBundle.MainBundle.BundleIdentifier + ": идентификатор не разрешён"; return; }
            var req = new BGContinuedProcessingTaskRequest(Prefix + key, title, subtitle);
            bool okSubmit = BGTaskScheduler.Shared.Submit(req, out NSError err);
            Diag = okSubmit ? "ok: " + Prefix + key : "Submit не удался: " + (err?.LocalizedDescription ?? "?") + " (код " + (err?.Code.ToString() ?? "?") + ", bundle " + NSBundle.MainBundle.BundleIdentifier + ")";
        }
        catch { }
#endif
    }

    /// <summary>Диагностика: если фоновая задача не запустилась, один раз за запуск возвращает текст причины.</summary>
    public static string TakeProblem()
    {
#if IOS
        var crash = TakeCrash();
        if (crash != null) return "Прошлый раз приложение закрылось во время задачи. Последнее состояние: " + crash;
        if (diagShown || Diag == null || Diag.StartsWith("ok")) return null;
        diagShown = true;
        return Diag;
#else
        return null;
#endif
    }

    /// <summary>Обновить прогресс (0..1) и при желании подпись.</summary>
    public static void Update(double fraction, string title = null, string subtitle = null)
    {
#if IOS
        lock (Gate) { pendF = fraction; if (title != null) pendTitle = title; if (subtitle != null) pendSub = subtitle; }
        Apply();
#endif
    }

    /// <summary>Закончить задачу (успешно или нет).</summary>
    public static void End(string key, bool ok)
    {
#if IOS
        try
        {
            if (bgId != UIApplication.BackgroundTaskInvalid) { UIApplication.SharedApplication.EndBackgroundTask(bgId); bgId = UIApplication.BackgroundTaskInvalid; }
            BGContinuedProcessingTask t;
            lock (Gate) { t = cur; cur = null; cancelCb = null; }
            Preferences.Set("bg_active", false);
            try { lock (Gate) { beat?.Dispose(); beat = null; } lastShown = 0; } catch { }
            if (t != null) t.SetTaskCompleted(ok);
            else BGTaskScheduler.Shared.Cancel(Prefix + key);
        }
        catch { }
#endif
    }
}
