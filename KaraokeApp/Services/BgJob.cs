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
    const string Prefix = "com.karaoke.app.job.";
    static readonly string[] Keys = { "make", "upgrade" };
    static readonly object Gate = new();
    static BGContinuedProcessingTask cur;
    static string curKey;
    static double pendF;
    static string pendTitle, pendSub;
    static Action cancelCb;

    /// <summary>Вызывается один раз до конца запуска приложения: регистрирует обработчики задач.</summary>
    public static void Register()
    {
        try
        {
            if (!UIDevice.CurrentDevice.CheckSystemVersion(26, 0)) return;
            foreach (var k in Keys)
            {
                var key = k;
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

    static void Apply()
    {
        try
        {
            BGContinuedProcessingTask t;
            double f; string title, sub;
            lock (Gate) { t = cur; f = pendF; title = pendTitle; sub = pendSub; }
            if (t == null) return;
            t.Progress.CompletedUnitCount = (long)(Math.Clamp(f, 0, 1) * 1000);
            if (title != null) t.UpdateTitle(title, sub ?? "");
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
            if (!UIDevice.CurrentDevice.CheckSystemVersion(26, 0)) return;
            lock (Gate) { pendF = 0; pendTitle = title; pendSub = subtitle; cancelCb = onCancel; }
            var req = new BGContinuedProcessingTaskRequest(Prefix + key, title, subtitle);
            BGTaskScheduler.Shared.Submit(req, out NSError err);
        }
        catch { }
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
            BGContinuedProcessingTask t;
            lock (Gate) { t = cur; cur = null; cancelCb = null; }
            if (t != null) t.SetTaskCompleted(ok);
            else BGTaskScheduler.Shared.Cancel(Prefix + key);
        }
        catch { }
#endif
    }
}
