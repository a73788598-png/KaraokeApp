using CoreGraphics;
using UIKit;

namespace KaraokeApp;

/// <summary>
/// Своё стеклянное меню долгого нажатия на вкладку (написано с нуля, без кода сторонних проектов).
/// Поведение: затемнение под панелью вкладок (панель остаётся яркой), панель меню выезжает пружиной над вкладкой,
/// палец можно вести по пунктам не отпуская — отпустил на пункте = выбор; отпустил мимо — меню остаётся, тап вне закрывает.
/// </summary>
sealed class TabMenu
{
    public sealed class Item { public string Title; public string Icon; public Action Run; }

    const double RowH = 40, Pad = 6;

    readonly UIView root = new UIView();                         // прозрачный слой в окне: ловит тап вне меню + панель
    readonly UIView dim = new UIView { BackgroundColor = UIColor.FromWhiteAlpha(0f, 0.46f), Alpha = 0 };   // затемнение ПОД панелью вкладок (панель остаётся яркой, как у Telegram)
    readonly UIView panel = new UIView();
    readonly List<UIView> rows = new();
    readonly List<Item> items;
    int hot = -1;
    bool closing;

    TabMenu(List<Item> items) { this.items = items; }

    /// <summary>Показывает меню. tabButton — кнопка вкладки в панели, finger — точка касания в окне.</summary>
    public static TabMenu Show(UIWindow win, UIView tabButton, List<Item> items)
    {
        var m = new TabMenu(items);
        m.Build(win, tabButton);
        return m;
    }

    void Build(UIWindow win, UIView tabButton)
    {
        root.Frame = win.Bounds;
        root.AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleHeight;
        root.AddGestureRecognizer(new UITapGestureRecognizer(() => Close(null)));

        // затемнение кладём под панель вкладок (если нашли её), чтобы панель осталась яркой
        UIView bar = null;
        for (var v = tabButton; v != null; v = v.Superview) { if (v is UITabBar) { bar = v; break; } }
        var host = bar?.Superview;
        if (host != null)
        {
            dim.Frame = host.Bounds;
            dim.AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleHeight;
            host.InsertSubviewBelow(dim, bar);
            dim.AddGestureRecognizer(new UITapGestureRecognizer(() => Close(null)));
        }
        else
        {
            dim.Frame = win.Bounds;
            dim.AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleHeight;
            root.InsertSubview(dim, 0);
        }

        var src = tabButton != null ? win.ConvertRectFromView(tabButton.Bounds, tabButton) : new CGRect(win.Bounds.Width / 2 - 40, win.Bounds.Height - 90, 80, 60);
        var barTop = bar != null ? win.ConvertRectFromView(bar.Bounds, bar).Top : src.Top;

        // ширина по самому длинному пункту
        var font = UIFont.SystemFontOfSize(17);
        double textW = 0;
        foreach (var it in items) textW = Math.Max(textW, new Foundation.NSString(it.Title ?? "").GetSizeUsingAttributes(new UIStringAttributes { Font = font }).Width);
        double w = Math.Clamp(Pad * 2 + 18 + 24 + 14 + textW + 22, 190, 280);
        double h = items.Count * RowH + Pad * 2;
        double x = Math.Clamp(src.GetMidX() - w / 2, 16, win.Bounds.Width - w - 16);
        double y = barTop - h - 8;
        panel.Frame = new CGRect(x, y, w, h);
        panel.Layer.CornerRadius = 28;
        panel.Layer.CornerCurve = CoreAnimation.CACornerCurve.Continuous;
        panel.Layer.MasksToBounds = false;
        NativeGlass.Attach(panel, 28, 0.04f, false, UIColor.FromRGBA(0.27f, 0.27f, 0.30f, 0.78f));
        panel.OverrideUserInterfaceStyle = UIUserInterfaceStyle.Dark;
        root.AddSubview(panel);

        for (int i = 0; i < items.Count; i++)
        {
            var row = new UIView(new CGRect(Pad, Pad + i * RowH, w - Pad * 2, RowH));
            row.Layer.CornerRadius = RowH / 2;
            row.Layer.CornerCurve = CoreAnimation.CACornerCurve.Continuous;
            row.ClipsToBounds = true;
            var ic = new UIImageView(UIImage.GetSystemImage(items[i].Icon ?? "circle")) { TintColor = UIColor.FromWhiteAlpha(1f, 0.85f), ContentMode = UIViewContentMode.ScaleAspectFit, Frame = new CGRect(18, (RowH - 24) / 2, 24, 24) };
            var lb = new UILabel(new CGRect(18 + 24 + 14, 0, row.Bounds.Width - 18 - 24 - 14 - 12, RowH)) { Text = items[i].Title, TextColor = UIColor.FromWhiteAlpha(1f, 0.92f), Font = font, Lines = 1, LineBreakMode = UILineBreakMode.TailTruncation };
            row.AddSubview(ic); row.AddSubview(lb);
            row.Alpha = 0;
            panel.AddSubview(row);
            rows.Add(row);
        }

        win.AddSubview(root);

        // выезд из вкладки: панель растёт от точки над вкладкой
        var anchor = new CGPoint(Math.Clamp((src.GetMidX() - x) / w, 0, 1), 1.0);
        panel.Layer.AnchorPoint = anchor;
        panel.Frame = new CGRect(x, y, w, h);   // после смены AnchorPoint вернуть кадр
        panel.Transform = CGAffineTransform.MakeScale(0.25f, 0.15f);
        panel.Alpha = 0;
        UIView.AnimateNotify(0.42, 0, (System.Runtime.InteropServices.NFloat)0.8, (System.Runtime.InteropServices.NFloat)0.5, UIViewAnimationOptions.AllowUserInteraction, () =>
        {
            panel.Transform = CGAffineTransform.MakeIdentity();
            panel.Alpha = 1;
        }, null);
        UIView.Animate(0.25, () => dim.Alpha = 1);
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            UIView.Animate(0.2, 0.05 + 0.035 * (rows.Count - 1 - i), UIViewAnimationOptions.AllowUserInteraction, () => r.Alpha = 1, null);
        }
        try { new UIImpactFeedbackGenerator(UIImpactFeedbackStyle.Light).ImpactOccurred(); } catch { }
    }

    int RowAt(UIView inView, CGPoint pt)
    {
        var p = inView.ConvertPointToView(pt, panel);
        if (!panel.Bounds.Contains(p)) return -1;
        for (int i = 0; i < rows.Count; i++) if (rows[i].Frame.Contains(p)) return i;
        return -1;
    }

    /// <summary>Палец ведут по меню: подсвечивает пункт под ним.</summary>
    public void Move(UIView inView, CGPoint pt)
    {
        int r = RowAt(inView, pt);
        if (r == hot) return;
        if (hot >= 0) rows[hot].BackgroundColor = UIColor.Clear;
        hot = r;
        if (hot >= 0)
        {
            rows[hot].BackgroundColor = UIColor.FromWhiteAlpha(1f, 0.14f);
            try { new UISelectionFeedbackGenerator().SelectionChanged(); } catch { }
        }
    }

    /// <summary>Палец отпустили: на пункте — выбираем, мимо — меню остаётся открытым (закроется тапом вне/по пункту).</summary>
    public void Release()
    {
        if (hot >= 0) { var it = items[hot]; Close(it); return; }
        // меню осталось: теперь пункты нажимаются тапом
        for (int i = 0; i < rows.Count; i++)
        {
            int k = i;
            rows[i].AddGestureRecognizer(new UITapGestureRecognizer(() => Close(items[k])));
        }
    }

    public void Cancel() => Close(null);

    void Close(Item run)
    {
        if (closing) return;
        closing = true;
        UIView.AnimateNotify(0.22, 0, 1, 0, UIViewAnimationOptions.CurveEaseIn, () =>
        {
            panel.Transform = CGAffineTransform.MakeScale(0.3f, 0.2f);
            panel.Alpha = 0;
            dim.Alpha = 0;
        }, _ => { root.RemoveFromSuperview(); dim.RemoveFromSuperview(); });
        if (run?.Run != null) MainThread.BeginInvokeOnMainThread(() => { try { run.Run(); } catch { } });
    }
}
