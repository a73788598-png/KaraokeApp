using CoreGraphics;
using UIKit;

namespace KaraokeApp;

/// <summary>
/// Собственное контекстное меню вкладок KaraNova.
/// Меню появляется над исходной вкладкой; нижняя панель и выбранная в ней капсула
/// не перемещаются. Пока палец удерживается, Move подсвечивает пункт под пальцем;
/// Release выполняет выбранное действие.
/// </summary>
sealed class TabMenu
{
    public sealed class Item
    {
        public string Title;
        public string Icon;
        public Action Run;
    }

    const double RowHeight = 40;
    const double Padding = 6;

    readonly UIView root = new();
    readonly UIView dim = new() { BackgroundColor = UIColor.FromWhiteAlpha(0, 0.30f), Alpha = 0 };
    readonly UIView panel = new();
    readonly List<UIView> rows = new();
    readonly List<Item> items;
    UIWindow window;
    UIView tabBar;
    int highlighted = -1;
    bool closing;

    TabMenu(List<Item> items) => this.items = items ?? new List<Item>();

    public static TabMenu Show(UIWindow window, UIView tabButton, List<Item> items, UIView keepBrightBar = null, CGPoint? touch = null)
    {
        if (window == null || items == null || items.Count == 0) return null;
        var menu = new TabMenu(items);
        menu.Build(window, tabButton, keepBrightBar, touch);
        return menu;
    }

    void Build(UIWindow win, UIView tabButton, UIView keepBrightBar, CGPoint? touch)
    {
        window = win;
        root.Frame = win.Bounds;
        root.AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleHeight;
        root.BackgroundColor = UIColor.Clear;

        // Системная UITabBar (iOS 26+) или собственная MatteTabBar (iOS < 26).
        // В обоих случаях затемняем контент ПОД панелью, сама панель остаётся яркой.
        tabBar = keepBrightBar;
        if (tabBar == null)
        {
            for (var v = tabButton; v != null; v = v.Superview)
                if (v is UITabBar) { tabBar = v; break; }
        }

        var dimHost = tabBar?.Superview;
        if (dimHost != null)
        {
            dim.Frame = dimHost.Bounds;
            dim.AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleHeight;
            dimHost.InsertSubviewBelow(dim, tabBar);
        }
        else
        {
            dim.Frame = win.Bounds;
            dim.AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleHeight;
            root.AddSubview(dim);
        }

        // Закрытие по касанию вне панели меню. Касания внутри panel этот recognizer не получает.
        var outsideTap = new UITapGestureRecognizer(() => Close(null))
        {
            CancelsTouchesInView = false,
            Delegate = new OutsideTapDelegate(panel)
        };
        root.AddGestureRecognizer(outsideTap);
        var dimTap = new UITapGestureRecognizer(() => Close(null)) { CancelsTouchesInView = false };
        dim.AddGestureRecognizer(dimTap);

        CGRect sourceRect = tabButton != null
            ? win.ConvertRectFromView(tabButton.Bounds, tabButton)
            : new CGRect(win.Bounds.GetMidX() - 40, win.Bounds.Height - 90, 80, 60);
        // Меню должно вырастать ИЗ нажатой вкладки. Кнопку вкладки на iOS 26 находим не всегда (тогда раньше меню уезжало в центр экрана),
        // поэтому якорь берём от пальца, а если кнопка найдена и лежит рядом с пальцем — от её центра.
        double anchorX = touch.HasValue ? (double)touch.Value.X : sourceRect.GetMidX();
        if (touch.HasValue && tabButton != null && Math.Abs(sourceRect.GetMidX() - (double)touch.Value.X) < 110 && sourceRect.Width > 20 && sourceRect.Width < 200) anchorX = sourceRect.GetMidX();
        double barTop = tabBar != null ? win.ConvertRectFromView(tabBar.Bounds, tabBar).Top : sourceRect.Top;

        var font = UIFont.SystemFontOfSize(17, UIFontWeight.Regular);
        double textWidth = 0;
        foreach (var item in items)
        {
            var text = new Foundation.NSString(item.Title ?? string.Empty);
            textWidth = Math.Max(textWidth, text.GetSizeUsingAttributes(new UIStringAttributes { Font = font }).Width);
        }

        double width = Math.Clamp(Padding * 2 + 18 + 24 + 14 + textWidth + 22, 190, 280);
        double height = items.Count * RowHeight + Padding * 2;
        double x = Math.Clamp(anchorX - width / 2, 12, Math.Max(12, win.Bounds.Width - width - 12));
        double y = Math.Max(12, barTop - height - 8);

        panel.Bounds = new CGRect(0, 0, (nfloat)width, (nfloat)height);
        panel.Layer.CornerRadius = 28;
        panel.Layer.CornerCurve = CoreAnimation.CACornerCurve.Continuous;
        panel.Layer.MasksToBounds = false;
        panel.Layer.AnchorPoint = new CGPoint((nfloat)Math.Clamp((anchorX - x) / width, 0, 1), 1);
        panel.Layer.Position = new CGPoint((nfloat)(x + width * panel.Layer.AnchorPoint.X), (nfloat)(y + height));
        NativeGlass.Attach(panel, 28, 0.04f, false, UIColor.FromRGBA(0.36f, 0.36f, 0.40f, 0.52f));
        panel.OverrideUserInterfaceStyle = UIUserInterfaceStyle.Dark;
        root.AddSubview(panel);

        for (int i = 0; i < items.Count; i++)
        {
            var row = new UIView(new CGRect((nfloat)Padding, (nfloat)(Padding + i * RowHeight), (nfloat)(width - Padding * 2), (nfloat)RowHeight));
            row.Layer.CornerRadius = (nfloat)(RowHeight / 2);
            row.Layer.CornerCurve = CoreAnimation.CACornerCurve.Continuous;
            row.ClipsToBounds = true;

            var icon = new UIImageView(UIImage.GetSystemImage(items[i].Icon ?? "circle"))
            {
                TintColor = UIColor.FromWhiteAlpha(1, items[i].Run == null ? 0.38f : 0.86f),
                ContentMode = UIViewContentMode.ScaleAspectFit,
                Frame = new CGRect(18, (nfloat)((RowHeight - 22) / 2), 22, 22)
            };
            var label = new UILabel(new CGRect(18 + 24 + 14, 0, row.Bounds.Width - 18 - 24 - 14 - 12, (nfloat)RowHeight))
            {
                Text = items[i].Title,
                TextColor = UIColor.FromWhiteAlpha(1, items[i].Run == null ? 0.42f : 0.94f),
                Font = font,
                Lines = 1,
                LineBreakMode = UILineBreakMode.TailTruncation
            };
            row.AddSubview(icon);
            row.AddSubview(label);
            row.Alpha = 0;
            panel.AddSubview(row);
            rows.Add(row);
        }

        win.AddSubview(root);
        panel.Transform = CGAffineTransform.MakeScale(0.22f, 0.16f);
        panel.Alpha = 0;
        UIView.AnimateNotify(0.38, 0, (nfloat)0.78, (nfloat)0.48,
            UIViewAnimationOptions.AllowUserInteraction | UIViewAnimationOptions.BeginFromCurrentState,
            () => { panel.Transform = CGAffineTransform.MakeIdentity(); panel.Alpha = 1; }, null);
        UIView.Animate(0.22, () => dim.Alpha = 1);

        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            UIView.Animate(0.16, 0.035 * i, UIViewAnimationOptions.AllowUserInteraction,
                () => row.Alpha = 1, null);
        }

        try { new UIImpactFeedbackGenerator(UIImpactFeedbackStyle.Light).ImpactOccurred(); } catch { }
    }

    int RowAt(UIView coordinateView, CGPoint point)
    {
        if (coordinateView == null || !panel.IsDescendantOfView(window)) return -1;
        var local = coordinateView.ConvertPointToView(point, panel);
        if (!panel.Bounds.Contains(local)) return -1;
        for (int i = 0; i < rows.Count; i++)
            if (rows[i].Frame.Contains(local) && items[i].Run != null) return i;
        return -1;
    }

    /// <summary>Обновляет подсветку во время непрерывного удержания пальца.</summary>
    public void Move(UIView coordinateView, CGPoint point)
    {
        if (closing) return;
        int next = RowAt(coordinateView, point);
        if (next == highlighted) return;
        if (highlighted >= 0) rows[highlighted].BackgroundColor = UIColor.Clear;
        highlighted = next;
        if (highlighted >= 0)
        {
            rows[highlighted].BackgroundColor = UIColor.FromWhiteAlpha(1, 0.15f);
            try { new UISelectionFeedbackGenerator().SelectionChanged(); } catch { }
        }
    }

    /// <summary>Отпускание на пункте выполняет его. Отпускание вне пунктов оставляет меню для обычного тапа.</summary>
    public void Release()
    {
        if (closing) return;
        if (highlighted >= 0)
        {
            var selected = items[highlighted];
            Close(selected);
            return;
        }

        if (tapsAdded) return;
        tapsAdded = true;
        for (int i = 0; i < rows.Count; i++)
        {
            if (items[i].Run == null) continue;
            int index = i;
            rows[i].AddGestureRecognizer(new UITapGestureRecognizer(() => Close(items[index]))
            {
                CancelsTouchesInView = true
            });
        }
    }

    public bool IsClosed => closing;
    public bool Contains(CGPoint windowPoint)
    {
        if (closing || window == null) return false;
        return panel.Bounds.Contains(window.ConvertPointToView(windowPoint, panel));
    }
    bool tapsAdded;

    public void Cancel() => Close(null);

    void Close(Item selected)
    {
        if (closing) return;
        closing = true;
        UIView.AnimateNotify(0.18, 0, 1, 0,
            UIViewAnimationOptions.CurveEaseIn | UIViewAnimationOptions.BeginFromCurrentState,
            () =>
            {
                panel.Transform = CGAffineTransform.MakeScale(0.28f, 0.18f);
                panel.Alpha = 0;
                dim.Alpha = 0;
            }, _ =>
            {
                root.RemoveFromSuperview();
                dim.RemoveFromSuperview();
            });

        if (selected?.Run != null)
            MainThread.BeginInvokeOnMainThread(() => { try { selected.Run(); } catch { } });
    }

    sealed class OutsideTapDelegate : UIGestureRecognizerDelegate
    {
        readonly UIView menuPanel;
        public OutsideTapDelegate(UIView panel) => menuPanel = panel;
        public override bool ShouldReceiveTouch(UIGestureRecognizer recognizer, UITouch touch)
        {
            var view = touch.View;
            if (view == null) return true;
            var point = touch.LocationInView(menuPanel);
            return !menuPanel.Bounds.Contains(point);
        }
    }
}
