using UIKit;

namespace KaraokeApp;

/// <summary>
/// Страховка от «пустой страницы» (баг: после выхода из карточки/свайпа вкладка остаётся тёмной, бар и мини-плеер на месте).
/// После каждого перехода проверяет нативный вид текущей страницы и всех его родителей: скрыт, прозрачен, сдвинут, нулевой размер —
/// и возвращает нормальное состояние. Что именно было не так, пишется в LastFix (для диагностики).
/// </summary>
static class PageRevive
{
    public static string LastFix = "";

    public static void Run()
    {
        try
        {
            var page = Shell.Current?.CurrentPage;
            if (page?.Handler?.PlatformView is not UIView v) return;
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
            v.SetNeedsLayout();
            KaraokeApp.Services.Dbg.Log("страница", page.GetType().Name + (notes.Count > 0 ? " ПРОБЛЕМА: " + string.Join(", ", notes) : " ок") + scrollInfo + $" [вид {v.Frame.Width:0}x{v.Frame.Height:0}, подвидов {v.Subviews.Length}]");
            if (notes.Count > 0)
            {
                LastFix = DateTime.Now.ToString("HH:mm:ss") + " " + page.GetType().Name + ": " + string.Join(", ", notes);
                // временная диагностика: показываем, что именно было не так (пришли текст автору)
                MainThread.BeginInvokeOnMainThread(async () => { try { await page.DisplayAlert("Страница была пустой (диагностика)", LastFix, "OK"); } catch { } });
            }
        }
        catch { }
    }
}
