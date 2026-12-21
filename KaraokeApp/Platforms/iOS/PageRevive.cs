using UIKit;
using KaraokeApp.Pages;

namespace KaraokeApp;

/// <summary>
/// Страховка от «пустой страницы» (баг: после выхода из карточки/свайпа вкладка остаётся тёмной, бар и мини-плеер на месте).
/// После каждого перехода проверяет нативный вид текущей страницы и всех его родителей: скрыт, прозрачен, сдвинут, нулевой размер —
/// и возвращает нормальное состояние. Что именно было не так, пишется в LastFix (для диагностики).
/// </summary>
static class PageRevive
{
    public static string LastFix = "";
    static bool hooked;
    static DateTime lastRun = DateTime.MinValue;
    static int touchGen;
    static int dumps;
    static int earlyLogs;

    /// <summary>Пустая страница возникает без перехода (Navigated не приходит) — поэтому проверяем и после касаний (с задержкой, не чаще раза в 1,5 с).</summary>
    static void Hook()
    {
        if (hooked) return;
        hooked = true;
        TouchHub.Touch += (pt, ph) =>
        {
            if (ph != UITouchPhase.Ended) return;
            int g = ++touchGen;
            Task.Delay(700).ContinueWith(_ => MainThread.BeginInvokeOnMainThread(() =>
            {
                if (g != touchGen || (DateTime.Now - lastRun).TotalSeconds < 1.5) return;
                Run(true);
            }));
        };
    }

    static bool recovering;
    static DateTime lastRecover = DateTime.MinValue;

    /// <summary>Быстрые тапы по вкладкам: Shell отсоединил вид страницы (Handler=null) и не пересоздал — вкладка пустая.
    /// Лечение: если через 0,5 с вида всё ещё нет — уходим на соседнюю вкладку и возвращаемся (Shell создаёт вид заново).</summary>
    static void RecoverNoHandler(Page page)
    {
        if (recovering || (DateTime.Now - lastRecover).TotalSeconds < 4) return;
        string route = page switch { HomePage => "home", ChartsPage => "charts", SearchPage => "search", LibraryPage => "library", _ => null };
        if (route == null) return;
        recovering = true;
        Task.Delay(500).ContinueWith(_ => MainThread.BeginInvokeOnMainThread(async () =>
        {
            try
            {
                var cur = Shell.Current?.CurrentPage;
                if (cur == null || cur.GetType() != page.GetType() || cur.Handler?.PlatformView != null) return; // уже пришло в норму
                lastRecover = DateTime.Now;
                KaraokeApp.Services.Dbg.Log("страница", $"ЛЕЧЕНИЕ: {route} без вида — перезаход через соседнюю вкладку");
                string other = route == "home" ? "charts" : "home";
                await Shell.Current.GoToAsync("//" + other);
                await Task.Delay(350);
                await Shell.Current.GoToAsync("//" + route);
                await Task.Delay(500);
                var after = Shell.Current?.CurrentPage;
                bool ok = after?.Handler?.PlatformView != null;
                KaraokeApp.Services.Dbg.Log("страница", $"ЛЕЧЕНИЕ: итог — вид {(ok ? "есть" : "НЕТ")}");
                if (!ok && Shell.Current is AppShell sh)
                {
                    // перезаход не помог: пересоздаём саму страницу вкладки (новый экземпляр вместо отсоединённого)
                    KaraokeApp.Services.Dbg.Log("страница", $"ЛЕЧЕНИЕ: пересоздаю страницу {route}");
                    ShellContent sc = route switch { "home" => sh.TabHome, "charts" => sh.TabCharts, "search" => sh.TabSearch, _ => sh.TabLibrary };
                    DataTemplate tpl = route switch
                    {
                        "home" => new DataTemplate(() => new HomePage()),
                        "charts" => new DataTemplate(() => new ChartsPage()),
                        "search" => new DataTemplate(() => new SearchPage()),
                        _ => new DataTemplate(() => new LibraryPage())
                    };
                    sc.Content = null;
                    sc.ContentTemplate = tpl;
                    await Shell.Current.GoToAsync("//" + other);
                    await Task.Delay(350);
                    await Shell.Current.GoToAsync("//" + route);
                    await Task.Delay(600);
                    var again = Shell.Current?.CurrentPage;
                    KaraokeApp.Services.Dbg.Log("страница", $"ЛЕЧЕНИЕ: после пересоздания вид {(again?.Handler?.PlatformView != null ? "есть" : "НЕТ")}");
                }
            }
            catch (Exception ex) { KaraokeApp.Services.Dbg.Log("страница", "ЛЕЧЕНИЕ: ошибка " + ex.Message); }
            finally { recovering = false; }
        }));
    }

    public static void Run(bool quiet = false, bool recheck = false)
    {
        try
        {
            Hook();
            lastRun = DateTime.Now;
            var page = Shell.Current?.CurrentPage;
            if (page == null) { if (earlyLogs++ < 8) KaraokeApp.Services.Dbg.Log("страница", "ПРОПУСК: CurrentPage = null"); return; }
            if (page?.Handler?.PlatformView is not UIView v)
            {
                // ДИАГНОСТИКА: страница есть, а нативного вида нет — именно так выглядит «пустая» вкладка (в журнале 20:31 после быстрых тапов по вкладкам проверка вообще не дошла до записи)
                if (earlyLogs++ < 8) KaraokeApp.Services.Dbg.Log("страница", $"ПРОПУСК: {page.GetType().Name} без нативного вида (Handler={(page.Handler == null ? "null" : page.Handler.GetType().Name)}, PlatformView={(page.Handler?.PlatformView?.GetType().Name ?? "null")})");
                RecoverNoHandler(page);
                return;
            }
            // Только страницы, где бывает «пустота». Плеер/текст/редакторы/шторки двигаются и гаснут сами (свайп вниз, выезд) —
            // там сброс сдвига/прозрачности ломает жест и даёт ложные «пустые страницы».
            if (page is not (HomePage or ChartsPage or SearchPage or LibraryPage or RecsPage or TracksPage or SettingsPage)) return;
            var notes = new List<string>();
            int depth = 0;
            for (UIView x = v; x != null && depth < 12; x = x.Superview, depth++)
            {
                string n = x.GetType().Name;
                if (x.Hidden) { x.Hidden = false; notes.Add($"{n}:hidden"); }
                if (x.Alpha < 0.99f) { x.Alpha = 1; notes.Add($"{n}:alpha"); }
                if (!x.Transform.IsIdentity) { x.Transform = CoreGraphics.CGAffineTransform.MakeIdentity(); notes.Add($"{n}:transform"); }
                if (x.Frame.Width < 1 || x.Frame.Height < 1) { notes.Add($"{n}:zero"); x.SetNeedsLayout(); x.Superview?.SetNeedsLayout(); }
            }
            if (v.Superview == null) notes.Add("page:nosuper");
            if (v.Window == null) { notes.Add("page:nowindow"); if (earlyLogs++ < 8) KaraokeApp.Services.Dbg.Log("страница", $"{page.GetType().Name}: вид отсоединён от окна (Window=null), Superview={(v.Superview?.GetType().Name ?? "null")}"); }
            // страница, у которой все вложенные виды скрыты/нулевые (пустая раскладка)
            if (page is ContentPage cp && cp.Content != null)
            {
                if (cp.Content.Handler?.PlatformView is UIView cv && (cv.Hidden || cv.Alpha < 0.99f || cv.Frame.Height < 1))
                { cv.Hidden = false; cv.Alpha = 1; notes.Add("content"); }
                if (cp.Content.Opacity < 0.99 || !cp.Content.IsVisible || cp.Content.TranslationX != 0 || cp.Content.TranslationY != 0)
                { cp.Content.IsVisible = true; cp.Content.Opacity = 1; cp.Content.TranslationX = 0; cp.Content.TranslationY = 0; notes.Add("mauiContent"); }
                cp.Content.InvalidateMeasure();
            }
            // «живая, но пустая» страница: список/прокрутка улетела за пределы содержимого (после смены панели/возврата) — возвращаем на место
            string scrollInfo = "";
            void WalkScroll(UIView x, int d)
            {
                if (d > 7) return;
                if (x is UIScrollView sv && sv.Bounds.Height > 50)
                {
                    var ins = sv.AdjustedContentInset;
                    double maxY = Math.Max((double)-ins.Top, (double)sv.ContentSize.Height + (double)ins.Bottom - (double)sv.Bounds.Height);
                    double minY = -(double)ins.Top;
                    double y = (double)sv.ContentOffset.Y;
                    if (scrollInfo.Length < 120) scrollInfo += $" [прокрутка y={y:0} из {minY:0}…{maxY:0}, высота {sv.ContentSize.Height:0}]";
                    if (y > maxY + 120 || y < minY - 120)   // малое выхождение за край — обычная «резинка» прокрутки, не пустая страница
                    {
                        sv.SetContentOffset(new CoreGraphics.CGPoint(sv.ContentOffset.X, Math.Clamp(y, minY, maxY)), false);
                        notes.Add($"scroll:{y:0}");
                    }
                }
                foreach (var c in x.Subviews) WalkScroll(c, d + 1);
            }
            WalkScroll(v, 0);
            // «живая, но пустая»: прокрутка есть, а содержимое внутри нулевой высоты / MAUI-содержимое без размера
            bool blank = false;
            void WalkBlank(UIView x, int d)
            {
                if (d > 7 || blank) return;
                if (x is UIScrollView sv && sv.Bounds.Height > 200 && sv.ContentSize.Height < 60) blank = true;
                foreach (var c in x.Subviews) WalkBlank(c, d + 1);
            }
            WalkBlank(v, 0);
            if (page is ContentPage cp2 && cp2.Content != null && v.Frame.Height > 200 && (cp2.Content.Height < 1 || cp2.Content.Width < 1)) blank = true;
            if (blank && !recheck)
            {
                // Сразу после перехода (меню вкладок, Push) вид ещё не разложен: «нулевой размер» бывает у здоровой страницы (скрин 20:42, Рекомендации).
                // Чиним только если пустота держится и через секунду.
                blank = false;
                string nm = page.GetType().Name;
                Task.Delay(1000).ContinueWith(_ => MainThread.BeginInvokeOnMainThread(() => { if (Shell.Current?.CurrentPage?.GetType().Name == nm) Run(true, true); }));
            }
            if (blank)
            {
                notes.Add("пустая раскладка");
                try
                {
                    if (page is ContentPage cp3 && cp3.Content is View old)
                    {
                        cp3.Content = null; cp3.Content = old;   // пересобираем нативное содержимое
                        old.InvalidateMeasure();
                    }
                }
                catch { }
                string tree = "";
                void Dump(UIView x, int d)
                {
                    if (d > 5 || tree.Length > 1500) return;
                    tree += $"\n{new string(' ', d)}{x.GetType().Name} {x.Frame.X:0},{x.Frame.Y:0} {x.Frame.Width:0}x{x.Frame.Height:0}{(x.Hidden ? " H" : "")}{(x.Alpha < 1 ? " a=" + x.Alpha.ToString("0.0") : "")}";
                    foreach (var c in x.Subviews) Dump(c, d + 1);
                }
                if (dumps++ < 5) Dump(v, 0); else tree = " (дерево уже записано)";
                KaraokeApp.Services.Dbg.Log("страница", "ПУСТАЯ — дерево до исправления:" + tree);
            }
            v.SetNeedsLayout();
            KaraokeApp.Services.Dbg.Log("страница", page.GetType().Name + (notes.Count > 0 ? " ПРОБЛЕМА: " + string.Join(", ", notes) : " ок") + scrollInfo + $" [вид {v.Frame.Width:0}x{v.Frame.Height:0}, подвидов {v.Subviews.Length}]");
            if (notes.Count > 0 && quiet && blank) { LastFix = DateTime.Now.ToString("HH:mm:ss") + " " + page.GetType().Name + ": " + string.Join(", ", notes); return; }
            if (notes.Count > 0)
            {
                LastFix = DateTime.Now.ToString("HH:mm:ss") + " " + page.GetType().Name + ": " + string.Join(", ", notes);
                // алерт убран (ложные срабатывания на здоровых страницах) — всё пишется в Debug
                
                
            }
        }
        catch { }
    }
}
