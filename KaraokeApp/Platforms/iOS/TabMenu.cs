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

    const double RowH = 54, PanelW = 262, Pad = 8;

    readonly UIView root = new UIView();
    readonly UIView dim = new UIVisualEffectView(UIBlurEffect.FromStyle(UIBlurEffectStyle.SystemUltraThinMaterialDark)) { Alpha = 0 };
    readonly UIView dimTint = new UIView { BackgroundColor = UIColor.FromWhiteAlpha(0f, 0.30f), Alpha = 0 };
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
        dimTint.Frame = root.Bounds;
        dimTint.AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleHeight;
        root.AddSubview(dimTint);
        dimTint.AddGestureRecognizer(new UITapGestureRecognizer(() => Close(null)));

        var src = tabButton != null ? win.ConvertRectFromView(tabButton.Bounds, tabButton) : new CGRect(win.Bounds.Width / 2 - 40, win.Bounds.Height - 90, 80, 60);

        // поднятая вкладка: чистая капсула с иконкой и подписью (снимок кнопки давал «пятно» от выбранной таблетки)
        try
        {
            var capsule = new CGRect(src.X - 4, src.Y + 2, src.Width + 8, src.Height - 4);
            var cap = new UIView(capsule) { UserInteractionEnabled = false };
            cap.Layer.CornerRadius = (nfloat)(capsule.Height / 2);
            cap.Layer.CornerCurve = CoreAnimation.CACornerCurve.Continuous;
            NativeGlass.Attach(cap, capsule.Height / 2, 0.06f, false, UIColor.FromRGBA(0.55f, 0.18f, 0.55f, 0.55f));
            UIImageView srcIcon = null; UILabel srcLabel = null;
            if (tabButton != null) FindParts(tabButton, ref srcIcon, ref srcLabel);
            if (srcIcon?.Image != null)
            {
                var iv = new UIImageView(srcIcon.Image.ImageWithRenderingMode(UIImageRenderingMode.AlwaysTemplate)) { TintColor = UIColor.White, ContentMode = UIViewContentMode.ScaleAspectFit };
                var isz = Math.Min(srcIcon.Bounds.Width, 30);
                iv.Frame = new CGRect((capsule.Width - isz) / 2, 8, isz, isz);
                cap.AddSubview(iv);
            }
            if (srcLabel != null)
            {
                var lb = new UILabel(new CGRect(0, capsule.Height - 22, capsule.Width, 16)) { Text = srcLabel.Text, TextColor = UIColor.White, Font = UIFont.SystemFontOfSize(11, UIFontWeight.Semibold), TextAlignment = UITextAlignment.Center, Lines = 1, AdjustsFontSizeToFitWidth = true, MinimumScaleFactor = 0.7f };
                cap.AddSubview(lb);
            }
            lifted = cap;
        }
        catch { }

        double h = items.Count * RowH + Pad * 2;
        double x = Math.Clamp(src.GetMidX() - PanelW / 2, 14, win.Bounds.Width - PanelW - 14);
        double y = src.Top - h - 14;
        panel.Frame = new CGRect(x, y, PanelW, h);
        panel.Layer.CornerRadius = 30;
        panel.Layer.MasksToBounds = false;
        NativeGlass.Attach(panel, 30, 0.04f, false, UIColor.FromRGBA(0.10f, 0.08f, 0.16f, 0.62f));
        panel.OverrideUserInterfaceStyle = UIUserInterfaceStyle.Dark;
        root.AddSubview(panel);
        if (lifted != null) root.AddSubview(lifted);

        for (int i = 0; i < items.Count; i++)
        {
            var row = new UIView(new CGRect(Pad, Pad + i * RowH, PanelW - Pad * 2, RowH));
            row.Layer.CornerRadius = 22;
            row.Layer.CornerCurve = CoreAnimation.CACornerCurve.Continuous;
            row.ClipsToBounds = true;
            var lb = new UILabel(new CGRect(16, 0, row.Bounds.Width - 66, RowH)) { Text = items[i].Title, TextColor = UIColor.White, Font = UIFont.SystemFontOfSize(17, UIFontWeight.Medium), Lines = 1, LineBreakMode = UILineBreakMode.TailTruncation };
            var ic = new UIImageView(UIImage.GetSystemImage(items[i].Icon ?? "circle")) { TintColor = UIColor.White, ContentMode = UIViewContentMode.ScaleAspectFit, Frame = new CGRect(row.Bounds.Width - 46, (RowH - 24) / 2, 30, 24) };
            row.AddSubview(lb); row.AddSubview(ic);
            if (i < items.Count - 1)
                row.AddSubview(new UIView(new CGRect(16, RowH - 0.5, row.Bounds.Width - 32, 0.5)) { BackgroundColor = UIColor.FromWhiteAlpha(1f, 0.14f), UserInteractionEnabled = false });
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
            dimTint.Alpha = 1;
        }, null);
        if (lifted != null)
        {
            lifted.Transform = CGAffineTransform.MakeIdentity();
            UIView.AnimateNotify(0.30, 0, (System.Runtime.InteropServices.NFloat)0.6, (System.Runtime.InteropServices.NFloat)0.8, UIViewAnimationOptions.AllowUserInteraction, () => lifted.Transform = CGAffineTransform.MakeScale(1.08f, 1.08f), null);
        }
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            UIView.Animate(0.22, 0.06 + 0.04 * (rows.Count - 1 - i), UIViewAnimationOptions.AllowUserInteraction, () => r.Alpha = 1, null);
        }
        try { new UIImpactFeedbackGenerator(UIImpactFeedbackStyle.Light).ImpactOccurred(); } catch { }
    }

    static void FindParts(UIView v, ref UIImageView icon, ref UILabel label)
    {
        foreach (var sv in v.Subviews)
        {
            if (icon == null && sv is UIImageView iv && iv.Image != null && iv.Bounds.Width > 12) icon = iv;
            if (label == null && sv is UILabel l && !string.IsNullOrEmpty(l.Text)) label = l;
            FindParts(sv, ref icon, ref label);
        }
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
            dimTint.Alpha = 0;
            if (lifted != null) lifted.Alpha = 0;
        }, _ => { root.RemoveFromSuperview(); });
        if (run?.Run != null) MainThread.BeginInvokeOnMainThread(() => { try { run.Run(); } catch { } });
    }
}
