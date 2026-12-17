using CoreGraphics;
using UIKit;

namespace KaraokeApp;

/// <summary>
/// Своё стеклянное меню долгого нажатия на вкладку (написано с нуля, без кода сторонних проектов).
/// Поведение: вкладка «поднимается» над затемнением, панель меню выезжает из неё пружиной,
/// палец можно вести по пунктам не отпуская — отпустил на пункте = выбор; отпустил мимо — меню остаётся, тап вне закрывает.
/// </summary>
sealed class TabMenu
{
    public sealed class Item { public string Title; public string Icon; public Action Run; }

    const double RowH = 50, PanelW = 250, Pad = 6;

    readonly UIView root = new UIView();
    readonly UIView dim = new UIView { BackgroundColor = UIColor.FromWhiteAlpha(0f, 0.28f), Alpha = 0 };
    readonly UIView panel = new UIView();
    readonly List<UIView> rows = new();
    readonly List<Item> items;
    UIView lifted;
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
        dim.Frame = root.Bounds;
        dim.AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleHeight;
        root.AddSubview(dim);
        dim.AddGestureRecognizer(new UITapGestureRecognizer(() => Close(null)));

        var src = tabButton != null ? win.ConvertRectFromView(tabButton.Bounds, tabButton) : new CGRect(win.Bounds.Width / 2 - 40, win.Bounds.Height - 90, 80, 60);

        // поднятая вкладка: снимок кнопки поверх затемнения
        try
        {
            lifted = tabButton?.SnapshotView(true);
            if (lifted != null) { lifted.Frame = src; lifted.UserInteractionEnabled = false; }
        }
        catch { }

        double h = items.Count * RowH + Pad * 2;
        double x = Math.Clamp(src.GetMidX() - PanelW / 2, 14, win.Bounds.Width - PanelW - 14);
        double y = src.Top - h - 12;
        panel.Frame = new CGRect(x, y, PanelW, h);
        panel.Layer.CornerRadius = 26;
        panel.Layer.MasksToBounds = false;
        NativeGlass.Attach(panel, 26, 0.04f, false, UIColor.FromRGBA(0.10f, 0.08f, 0.16f, 0.55f));
        panel.OverrideUserInterfaceStyle = UIUserInterfaceStyle.Dark;
        root.AddSubview(panel);
        if (lifted != null) root.AddSubview(lifted);

        for (int i = 0; i < items.Count; i++)
        {
            var row = new UIView(new CGRect(Pad, Pad + i * RowH, PanelW - Pad * 2, RowH));
            row.Layer.CornerRadius = 20;
            row.ClipsToBounds = true;
            var ic = new UIImageView(UIImage.GetSystemImage(items[i].Icon ?? "circle")) { TintColor = UIColor.White, ContentMode = UIViewContentMode.ScaleAspectFit, Frame = new CGRect(14, 13, 24, 24) };
            var lb = new UILabel(new CGRect(52, 0, row.Bounds.Width - 62, RowH)) { Text = items[i].Title, TextColor = UIColor.White, Font = UIFont.SystemFontOfSize(17), Lines = 1, LineBreakMode = UILineBreakMode.TailTruncation };
            row.AddSubview(ic); row.AddSubview(lb);
            row.Alpha = 0;
            panel.AddSubview(row);
            rows.Add(row);
        }

        win.AddSubview(root);

        // выезд из вкладки: панель растёт от нижней середины, привязанной к вкладке
        var anchor = new CGPoint((src.GetMidX() - x) / PanelW, 1.0);
        panel.Layer.AnchorPoint = anchor;
        panel.Frame = new CGRect(x, y, PanelW, h);   // после смены AnchorPoint вернуть кадр
        panel.Transform = CGAffineTransform.MakeScale(0.2f, 0.12f);
        panel.Alpha = 0;
        UIView.AnimateNotify(0.42, 0, (System.Runtime.InteropServices.NFloat)0.78, (System.Runtime.InteropServices.NFloat)0.6, UIViewAnimationOptions.AllowUserInteraction, () =>
        {
            panel.Transform = CGAffineTransform.MakeIdentity();
            panel.Alpha = 1;
            dim.Alpha = 1;
        }, null);
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            UIView.Animate(0.22, 0.06 + 0.04 * (rows.Count - 1 - i), UIViewAnimationOptions.AllowUserInteraction, () => r.Alpha = 1, null);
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
            rows[hot].BackgroundColor = UIColor.FromWhiteAlpha(1f, 0.16f);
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
            if (lifted != null) lifted.Alpha = 0;
        }, _ => { root.RemoveFromSuperview(); });
        if (run?.Run != null) MainThread.BeginInvokeOnMainThread(() => { try { run.Run(); } catch { } });
    }
}
