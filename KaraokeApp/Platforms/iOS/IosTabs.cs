using CoreGraphics;
using Foundation;
using UIKit;

namespace KaraokeApp;

/// <summary>
/// Нижняя панель на iPhone — системная (на iOS 26 это «жидкое стекло»). Здесь мы напрямую задаём у неё иконки
/// (контурная и закрашенная для выбранной вкладки), убираем подложку и даём экранам продолжаться под панелью.
/// Подход как в LocalEX: свой фон/appearance панели не ставим — это отключило бы родное стекло.
/// </summary>
static class IosTabs
{
    static bool reselect; static int lastSel;
    static readonly string[] Names = { "i_home", "i_charts", "i_search", "i_library" };

    internal static UIImage Icon(string name, double side)
    {
        try
        {
            var src = UIImage.FromBundle(name);
            if (src == null || src.Size.Width <= 0) return null;
            double k = Math.Min(side / src.Size.Width, side / src.Size.Height);
            var size = new CGSize(Math.Round(src.Size.Width * k), Math.Round(src.Size.Height * k));
            var fmt = new UIGraphicsImageRendererFormat { Opaque = false, Scale = 3 };
            var r = new UIGraphicsImageRenderer(size, fmt);
            var img = r.CreateImage(ctx => src.Draw(new CGRect(0, 0, size.Width, size.Height)));
            return img.ImageWithRenderingMode(UIImageRenderingMode.AlwaysTemplate);
        }
        catch { return null; }
    }

    const nint DimTag = 7731;
    static int dumpCount;

    /// <summary>Тонированная (тёмная) или стандартная панель — выбор в настройках. Тёмная: тёмная схема + затемняющий слой под значками.</summary>
    public static void ApplyBarStyle()
    {
        try
        {
            var tc = FindTabController();
            if (tc == null) return;
            bool tint = Microsoft.Maui.Storage.Preferences.Get("tint_bar", false);
            var style = tint ? UIUserInterfaceStyle.Dark : UIUserInterfaceStyle.Unspecified;
            bool changed = tc.TabBar.OverrideUserInterfaceStyle != style;
            tc.TabBar.OverrideUserInterfaceStyle = style;
            if (changed) RelayoutAfterStyle(tc);
            void Walk(UIView v, int d)
            {
                if (d > 3) return;
                foreach (var c in v.Subviews) { try { if (c.OverrideUserInterfaceStyle != style) c.OverrideUserInterfaceStyle = style; } catch { } Walk(c, d + 1); }
            }
            Walk(tc.TabBar, 0);
            // самая большая «подложка»-капсула внутри панели
            // берём самую большую подложку БЕЗ вложенных видов (чистое стекло): слой затемнения под кнопками и «таблеткой» выбранной вкладки,
            // а не внутри контейнера с кнопками (там он лежал поверх таблетки и резал её края)
            UIView platter = null; double best = 0;
            foreach (var c in tc.TabBar.Subviews)
            {
                double area = c.Bounds.Width * c.Bounds.Height;
                if (area > best && c.Tag != DimTag && c.Subviews.Length == 0) { best = area; platter = c; }
            }
            if (platter == null)
                foreach (var c in tc.TabBar.Subviews)
                {
                    double area = c.Bounds.Width * c.Bounds.Height;
                    if (area > best && c.Tag != DimTag) { best = area; platter = c; }
                }
            platter ??= tc.TabBar;
            // слой уже стоит на этой подложке и стиль не менялся — ничего не трогаем (каждая перестройка дёргала «таблетку»)
            bool has = false;
            foreach (var c in platter.Subviews) if (c.Tag == DimTag) { has = true; break; }
            if (!changed && ((tint && has) || (!tint && !has) ) )
                return;
            foreach (var v in new[] { platter, tc.TabBar })
                foreach (var c in v.Subviews.ToArray()) if (c.Tag == DimTag) c.RemoveFromSuperview();
            if (tint)
            {
                var dim = new UIView(platter.Bounds)
                {
                    Tag = DimTag,
                    UserInteractionEnabled = false,
                    BackgroundColor = UIColor.FromWhiteAlpha(0f, 0.2f),
                    AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleHeight,
                };
                var pr = platter.Layer.CornerRadius;
                dim.Layer.CornerRadius = pr > 0 ? pr : (nfloat)(platter.Bounds.Height / 2);   // скругление берём у самой подложки, чтобы форма совпала
                try { dim.Layer.CornerCurve = platter.Layer.CornerCurve; } catch { }
                platter.InsertSubview(dim, 0);
            }
            void Dump(UIView v, int d)
            {
                if (d > 4) return;
                foreach (var c in v.Subviews)
                {
                    KaraokeApp.Services.Dbg.Log("панель-дерево", new string(' ', d * 2) + c.GetType().Name + " кадр " + (int)c.Frame.X + "," + (int)c.Frame.Y + " " + (int)c.Frame.Width + "x" + (int)c.Frame.Height + " радиус " + c.Layer.CornerRadius.ToString("0") + " обрезка " + c.ClipsToBounds + " тег " + c.Tag);
                    Dump(c, d + 1);
                }
            }
            if (changed && dumpCount++ < 2) Dump(tc.TabBar, 0);   // дерево панели — только первые 2 раза, чтобы не забивать журнал
            KaraokeApp.Services.Dbg.Log("панель", "стиль: " + (tint ? "тёмная" : "обычная") + ", подложка " + platter.GetType().Name + " " + (int)platter.Bounds.Width + "x" + (int)platter.Bounds.Height);
        }
        catch { }
    }

    /// <summary>После смены тёмная/обычная панель системная панель перестраивает контроллер вкладок, и страницы (Главная) остаются пустыми.
    /// Принудительно перестраиваем раскладку всех вкладок и запускаем страховку несколько раз.</summary>
    static void RelayoutAfterStyle(UITabBarController tc)
    {
        void Fix()
        {
            try
            {
                foreach (var vc in tc.ViewControllers ?? Array.Empty<UIViewController>())
                {
                    var v = vc.ViewIfLoaded;
                    if (v == null) continue;
                    v.Hidden = false; v.Alpha = 1; v.SetNeedsLayout(); v.LayoutIfNeeded();
                }
                tc.View.SetNeedsLayout(); tc.View.LayoutIfNeeded();
                foreach (var it in Shell.Current?.Items ?? (IList<ShellItem>)new List<ShellItem>())
                    foreach (var sec in it.Items)
                        foreach (var sc in sec.Items)
                            if ((sc as IShellContentController)?.Page is ContentPage cp) { cp.Content?.InvalidateMeasure(); cp.InvalidateMeasure(); }
                PageRevive.Run();
                KaraokeApp.Services.Dbg.Log("панель", "смена стиля: перестроил вкладки");
            }
            catch { }
        }
        foreach (var ms in new[] { 50, 350, 1200 })
            _ = Task.Delay(ms).ContinueWith(_ => MainThread.BeginInvokeOnMainThread(Fix));
    }

    /// <summary>Запоминает выбранную вкладку в момент касания; если отпустили на «Поиск», а он уже был выбран — ставит курсор в поле.</summary>
    sealed class Reselect : UIGestureRecognizer
    {
        readonly UITabBarController tc;
        nint pre = -1;
        public Reselect(UITabBarController tc) : base() { this.tc = tc; CancelsTouchesInView = false; DelaysTouchesEnded = false; DelaysTouchesBegan = false; }
        public override void TouchesBegan(Foundation.NSSet touches, UIEvent evt) { pre = tc.SelectedIndex; }
        public override void TouchesEnded(Foundation.NSSet touches, UIEvent evt)
        {
            try
            {
                var t = touches.AnyObject as UITouch;
                if (t != null && pre == 2)
                {
                    var pt = t.LocationInView(tc.TabBar);
                    int idx = TabIndexAt(tc.TabBar, pt);
                    double frac = pt.X / Math.Max(1.0, tc.TabBar.Bounds.Width);
                    if (idx == 2 || (frac >= 0.5 && frac < 0.75))
                    {
                        KaraokeApp.Pages.SearchPage.FocusQuery?.Invoke();
                        Foundation.NSTimer.CreateScheduledTimer(0.25, _ => KaraokeApp.Pages.SearchPage.FocusQuery?.Invoke());
                    }
                }
            }
            catch { }
            State = UIGestureRecognizerState.Failed;
        }
        public override void TouchesCancelled(Foundation.NSSet touches, UIEvent evt) { State = UIGestureRecognizerState.Failed; }
        public override bool CanBePreventedByGestureRecognizer(UIGestureRecognizer preventing) => false;
        public override bool CanPreventGestureRecognizer(UIGestureRecognizer prevented) => false;
    }

    /// <summary>Номер вкладки под пальцем: по реальным кнопкам панели (слева направо), иначе поровну по ширине.</summary>
    static int TabIndexAt(UITabBar bar, CoreGraphics.CGPoint pt)
    {
        var rects = new List<CoreGraphics.CGRect>();
        void Walk(UIView v, int d)
        {
            if (d > 4) return;
            foreach (var c in v.Subviews)
            {
                var n = c.GetType().Name;
                if (c is UIControl && (n.Contains("TabBarButton") || n.Contains("TabButton"))) rects.Add(bar.ConvertRectFromView(c.Bounds, c));
                else Walk(c, d + 1);
            }
        }
        Walk(bar, 0);
        int count = bar.Items?.Length ?? 4;
        if (rects.Count == count)
        {
            rects.Sort((a, b) => a.X.CompareTo(b.X));
            for (int i = 0; i < rects.Count; i++) if (pt.X >= rects[i].Left && pt.X <= rects[i].Right) return i;
        }
        return (int)(pt.X / (bar.Bounds.Width / count));
    }


    // ---------- долгое нажатие на вкладки: родное системное контекстное меню (как в Telegram) ----------
    sealed partial class TabMenuDel : UIContextMenuInteractionDelegate
    {
        readonly UITabBarController tc;
        int index;
        CGRect hit;
        public TabMenuDel(UITabBarController tc) { this.tc = tc; }

        // поднимаем саму вкладку (иконка + подпись), а не снимок всей панели: нет чёрного пятна, меню выходит из вкладки
        public static UIView ButtonAt(UITabBar bar, int idx)
        {
            var list = new List<UIView>();
            void Walk(UIView v, int d)
            {
                if (d > 4) return;
                foreach (var c in v.Subviews)
                {
                    var n = c.GetType().Name;
                    if (c is UIControl && (n.Contains("TabBarButton") || n.Contains("TabButton"))) list.Add(c);
                    else Walk(c, d + 1);
                }
            }
            Walk(bar, 0);
            if (list.Count == 0) return null;
            list.Sort((a, b) => bar.ConvertRectFromView(a.Bounds, a).X.CompareTo(bar.ConvertRectFromView(b.Bounds, b).X));
            return idx >= 0 && idx < list.Count ? list[idx] : null;
        }

        public override UITargetedPreview GetPreviewForHighlightingMenu(UIContextMenuInteraction interaction, UIContextMenuConfiguration configuration)
        {
            try
            {
                var btn = ButtonAt(tc.TabBar, index);
                var prm = new UIPreviewParameters();
                prm.BackgroundColor = UIColor.Clear;
                if (btn != null)
                {
                    var r = btn.Bounds;
                    prm.VisiblePath = UIBezierPath.FromRoundedRect(new CGRect(r.X + 2, r.Y + 2, r.Width - 4, r.Height - 4), (r.Height - 4) / 2);
                    return new UITargetedPreview(btn, prm);
                }
                prm.VisiblePath = UIBezierPath.FromRoundedRect(hit, hit.Height / 2);
                return new UITargetedPreview(tc.TabBar, prm);
            }
            catch { return null; }
        }

        static UIAction Act(string title, string sf, Action run) =>
            UIAction.Create(title, UIImage.GetSystemImage(sf), null, _ => MainThread.BeginInvokeOnMainThread(() => { try { run(); } catch { } }));

        static async void Go(string route) { try { await Shell.Current.GoToAsync(route); } catch { } }

        public override UIContextMenuConfiguration GetConfigurationForMenu(UIContextMenuInteraction interaction, CoreGraphics.CGPoint location)
        {
            index = TabIndexAt(tc.TabBar, location);
            int cnt = Math.Max(1, tc.TabBar.Items?.Length ?? 4);
            double tw = tc.TabBar.Bounds.Width / cnt;
            hit = new CGRect(Math.Max(0, index * tw + 4), 4, tw - 8, tc.TabBar.Bounds.Height - 8);
            return UIContextMenuConfiguration.Create(null, null, _ =>
            {
                var items = new List<UIMenuElement>();
                switch (index)
                {
                    case 0:
                        items.Add(Act("Рекомендации", "sparkles", () => Go("recs")));
                        items.Add(Act("Мои скачанные", "arrow.down.circle", () => { KaraokeApp.Pages.TracksPage.Favorites = false; Go("tracks"); }));
                        break;
                    case 1:
                        items.Add(Act("Яндекс Музыка", "music.note.list", () => KaraokeApp.Pages.ChartsPage.Pick(KaraokeApp.Services.Charts.Yandex)));
                        items.Add(Act("Spotify", "music.note.list", () => KaraokeApp.Pages.ChartsPage.Pick(KaraokeApp.Services.Charts.Spotify)));
                        items.Add(Act("Apple Music", "music.note.list", () => KaraokeApp.Pages.ChartsPage.Pick(KaraokeApp.Services.Charts.Apple)));
                        break;
                    case 2:
                        var rec = KaraokeApp.Services.HomeFeed.Recent.Take(3).ToList();
                        if (rec.Count == 0) items.Add(UIAction.Create("Нет недавних запросов", null, null, _ => { }));
                        foreach (var q in rec)
                        {
                            var qq = q;
                            items.Add(Act(qq.Length > 50 ? qq.Substring(0, 49) + "…" : qq, "clock.arrow.circlepath", () => KaraokeApp.Pages.SearchPage.RunQuery(qq)));
                        }
                        break;
                    default:
                        items.Add(Act("Настройки", "gearshape", () => Go("settings")));
                        items.Add(Act("Изменить нижний бар", "dock.rectangle", () => KaraokeApp.Pages.SettingsPage.OpenBarCard()));
                        break;
                }
                return UIMenu.Create("", items.ToArray());
            });
        }
    }

    static bool menuDone;
    static TabMenu activeMenu;

    internal static List<TabMenu.Item> MenuItems(int index)
    {
        TabMenu.Item I(string title, string sf, Action run) => new TabMenu.Item { Title = title, Icon = sf, Run = run };
        static async void Go(string route) { try { await Shell.Current.GoToAsync(route); } catch { } }
        var items = new List<TabMenu.Item>();
        switch (index)
        {
            case 0:
                items.Add(I("Рекомендации", "sparkles", () => Go("recs")));
                items.Add(I("Мои скачанные", "arrow.down.circle", () => { KaraokeApp.Pages.TracksPage.Favorites = false; Go("tracks"); }));
                break;
            case 1:
                items.Add(I("Яндекс Музыка", "music.note.list", () => KaraokeApp.Pages.ChartsPage.Pick(KaraokeApp.Services.Charts.Yandex)));
                items.Add(I("Spotify", "music.note.list", () => KaraokeApp.Pages.ChartsPage.Pick(KaraokeApp.Services.Charts.Spotify)));
                items.Add(I("Apple Music", "music.note.list", () => KaraokeApp.Pages.ChartsPage.Pick(KaraokeApp.Services.Charts.Apple)));
                break;
            case 2:
                var rec = KaraokeApp.Services.HomeFeed.Recent.Take(3).ToList();
                if (rec.Count == 0) items.Add(I("Нет недавних запросов", "clock", null));
                foreach (var q in rec) { var qq = q; items.Add(I(qq.Length > 50 ? qq.Substring(0, 49) + "…" : qq, "clock.arrow.circlepath", () => KaraokeApp.Pages.SearchPage.RunQuery(qq))); }
                break;
            default:
                items.Add(I("Настройки", "gearshape", () => Go("settings")));
                items.Add(I("Изменить нижний бар", "dock.rectangle", () => KaraokeApp.Pages.SettingsPage.OpenBarCard()));
                items.Add(I("Debug settings", "ladybug", () => Go("debug")));
                break;
        }
        return items;
    }

    /// <summary>Своё меню по долгому нажатию на панель; вкладка определяется по месту касания.
    /// Касания берём из TouchHub (уровень приложения): жесты на самой панели перехватываются системой/скроллом.</summary>
    static UITabBarController hubTc; static bool hubMenu, lpDown, menuHeld; static CGPoint lpStart, lpLast; static int lpGen;

    static void AttachMenus(UITabBarController tc)
    {
        try
        {
            hubTc = tc;
            if (hubMenu) return;
            hubMenu = true;
            TouchHub.Touch += OnHubTouch;
            KaraokeApp.Services.Dbg.Log("меню", "долгое нажатие: перехват касаний включён");
        }
        catch { }
    }

    /// <summary>Системная панель iOS 26 ведёт «таблетку» за пальцем и переключает вкладку при отпускании. Когда открылось наше меню, обрываем
    /// эти системные касания: жесты и кнопки панели «выключаем-включаем» (это отмена текущего касания), и таблетка возвращается на своё место.</summary>
    static void CancelBarTouches(UIView bar)
    {
        try
        {
            int n = 0;
            void W(UIView v, int d)
            {
                if (d > 6) return;
                var grs = v.GestureRecognizers;
                if (grs != null) foreach (var g in grs) { if (g.Enabled) { g.Enabled = false; g.Enabled = true; n++; } }
                if (v is UIControl c && c.Enabled) { c.Enabled = false; c.Enabled = true; n++; }
                foreach (var sv in v.Subviews) W(sv, d + 1);
            }
            W(bar, 0);
            KaraokeApp.Services.Dbg.Log("меню", "касания панели оборваны: " + n);
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("меню", "обрыв касаний: " + ex.Message); }
    }

    static void OnHubTouch(CGPoint pt, UITouchPhase ph)
    {
        try
        {
            var tc = hubTc; var win = tc?.View?.Window;
            if (tc == null || win == null) return;
            var bar = tc.TabBar;
            if (ph == UITouchPhase.Began)
            {
                lpDown = true; lpStart = pt; lpLast = pt; int gen = ++lpGen;
                // меню осталось открытым после отпускания: палец снова на меню — снова можно вести по пунктам, как в Telegram
                if (activeMenu != null && !activeMenu.IsClosed && activeMenu.Contains(pt)) { menuHeld = true; activeMenu.Move(win, pt); return; }
                if (bar.Hidden || bar.Alpha < 0.1f || bar.Window == null) return;
                var r = win.ConvertRectFromView(bar.Bounds, bar);
                if (!r.Contains(pt)) return;
                Foundation.NSTimer.CreateScheduledTimer(0.26, _ =>
                {
                    try
                    {
                        if (gen != lpGen || !lpDown || menuHeld) return;
                        double dx = (double)(lpLast.X - lpStart.X), dy = (double)(lpLast.Y - lpStart.Y);
                        if (Math.Sqrt(dx * dx + dy * dy) > 16) return;
                        activeMenu?.Cancel();
                        int idx = TabIndexAt(bar, win.ConvertPointToView(lpStart, bar));
                        KaraokeApp.Services.Dbg.Log("меню", "долгое нажатие, вкладка " + idx);
                        activeMenu = TabMenu.Show(win, TabMenuDel.ButtonAt(bar, idx), MenuItems(idx), bar, lpStart);
                        menuHeld = true;
                        bar.UserInteractionEnabled = false; // системное нажатие по вкладке отменяется, вкладка не переключается
                        CancelBarTouches(bar);               // «таблетка» возвращается на место и не ездит за пальцем (панель потом включается снова — см. Ended)
                    }
                    catch (Exception ex) { KaraokeApp.Services.Dbg.Log("меню", "ошибка меню: " + ex.Message); }
                });
            }
            else if (ph == UITouchPhase.Moved)
            {
                lpLast = pt;
                if (menuHeld) activeMenu?.Move(win, pt);
            }
            else if (ph == UITouchPhase.Ended || ph == UITouchPhase.Cancelled)
            {
                lpDown = false; lpGen++;
                if (!bar.UserInteractionEnabled)
                    Foundation.NSTimer.CreateScheduledTimer(0.35, _ => { try { if (hubTc == tc) bar.UserInteractionEnabled = true; } catch { } });
                if (menuHeld)
                {
                    menuHeld = false;
                    var menu = activeMenu;
                    if (ph == UITouchPhase.Ended)
                    {
                        menu?.Move(win, pt);
                        menu?.Release();
                    }
                    else
                    {
                        menu?.Cancel();
                    }
                    // Меню после отпускания может остаться открытым (для тапа и повторного ведения пальцем)
                    if (menu == null || menu.IsClosed) activeMenu = null;
                    Foundation.NSTimer.CreateScheduledTimer(0.35, _ =>
                    {
                        try { if (hubTc == tc) bar.UserInteractionEnabled = true; }
                        catch { }
                    });
                }
            }
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("меню", "ошибка касания: " + ex.Message); }
    }

    public static void Apply()
    {
        try
        {
            var tc = FindTabController();
            if (tc == null) return;
            var items = tc.TabBar.Items;
            if (items == null) return;
            for (int i = 0; i < items.Length && i < Names.Length; i++)
            {
                var plain = Icon(Names[i], 27);
                var fill = Icon(Names[i] + "_fill", 27);
                if (plain != null) items[i].Image = plain;
                if (fill != null) items[i].SelectedImage = fill;
                else if (plain != null) items[i].SelectedImage = plain;
            }
            // подложку, если её поставил MAUI, убираем; appearance не трогаем (иначе пропадает родное стекло)
            tc.View.BackgroundColor = UIColor.Clear;
            try { tc.TabBar.BackgroundColor = null; tc.TabBar.BarTintColor = null; tc.TabBar.BackgroundImage = null; } catch { }
            // как в Telegram: стекло панели чуть темнее (тёмная схема даёт тёмное стекло, а не светлое поверх ярких обложек)
            ApplyBarStyle();
            // экраны вкладок продолжаются ПОД панелью
            tc.ExtendedLayoutIncludesOpaqueBars = true;
            tc.EdgesForExtendedLayout = UIRectEdge.All;
            if (tc.ViewControllers != null)
                foreach (var vc in tc.ViewControllers)
                {
                    vc.ExtendedLayoutIncludesOpaqueBars = true;
                    vc.EdgesForExtendedLayout = UIRectEdge.All;
                }
            FullSwipe.Enable(tc);
            AttachMenus(tc);
            Foundation.NSTimer.CreateScheduledTimer(0.6, _ => AttachMenus(tc));
            if (!reselect)
            {
                reselect = true;
                // повторный тап по уже выбранной вкладке «Поиск» → фокус в поле
                tc.TabBar.AddGestureRecognizer(new Reselect(tc));
                lastSel = (int)tc.SelectedIndex;
            }
        }
        catch { }
    }

    public static UITabBarController FindTabController()
    {
        UIViewController root = null;
        foreach (var scene in UIApplication.SharedApplication.ConnectedScenes)
        {
            if (scene is UIWindowScene ws)
            {
                foreach (var w in ws.Windows) { if (w.IsKeyWindow) { root = w.RootViewController; break; } }
                if (root == null && ws.Windows.Length > 0) root = ws.Windows[0].RootViewController;
            }
            if (root != null) break;
        }
        return Find(root);
    }

    static UITabBarController Find(UIViewController vc)
    {
        if (vc == null) return null;
        if (vc is UITabBarController t) return t;
        foreach (var c in vc.ChildViewControllers)
        {
            var r = Find(c);
            if (r != null) return r;
        }
        return Find(vc.PresentedViewController);
    }
}

/// <summary>Свайп «назад» от любой точки экрана (как в Telegram).</summary>
static class FullSwipe
{
    public static void Enable(UITabBarController tc)
    {
        var vcs = tc.ViewControllers;
        if (vcs == null) return;
        foreach (var vc in vcs)
        {
            try
            {
                var nav = vc as UINavigationController ?? FindNav(vc);
                if (nav != null) Hook(nav);
            }
            catch { }
        }
    }

    static UINavigationController FindNav(UIViewController vc)
    {
        foreach (var c in vc.ChildViewControllers)
        {
            if (c is UINavigationController n) return n;
            var r = FindNav(c);
            if (r != null) return r;
        }
        return null;
    }

    static void Hook(UINavigationController nav)
    {
        var pop = nav.InteractivePopGestureRecognizer;
        if (pop == null) return;
        var existing = nav.View?.GestureRecognizers;
        if (existing != null) foreach (var g in existing) if (g.Name == "kn_fullswipe") return;
        var targets = pop.ValueForKey(new NSString("targets")) as NSArray;
        if (targets == null || targets.Count == 0) return;
        var first = targets.GetItem<NSObject>(0);
        var target = first?.ValueForKey(new NSString("target"));
        if (target == null) return;
        var pan = new UIPanGestureRecognizer(target, new ObjCRuntime.Selector("handleNavigationTransition:"))
        {
            Name = "kn_fullswipe",
            Delegate = new Del(nav)
        };
        nav.View.AddGestureRecognizer(pan);
        pop.Enabled = false;
    }

    sealed class Del : UIGestureRecognizerDelegate
    {
        readonly UINavigationController nav;
        public Del(UINavigationController nav) { this.nav = nav; }
        public override bool ShouldBegin(UIGestureRecognizer recognizer)
        {
            if (recognizer is not UIPanGestureRecognizer p || p.View == null) return false;
            if (nav.ViewControllers.Length < 2) return false;
            var v = p.VelocityInView(p.View);
            return v.X > 0 && Math.Abs(v.X) > Math.Abs(v.Y) * 0.8;
        }
        public override bool ShouldBeRequiredToFailBy(UIGestureRecognizer gestureRecognizer, UIGestureRecognizer other)
            => other is UIPanGestureRecognizer && other.View is UIScrollView;
        public override bool ShouldRecognizeSimultaneously(UIGestureRecognizer gestureRecognizer, UIGestureRecognizer other) => false;
        public override bool ShouldReceiveTouch(UIGestureRecognizer recognizer, UITouch touch)
        {
            var v = touch.View;
            while (v != null) { if (v is UISlider || v is UITextView || v is UITextField) return false; v = v.Superview; }
            return nav.ViewControllers.Length >= 2;
        }
    }
}
