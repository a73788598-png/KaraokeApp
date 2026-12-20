using KaraokeApp.Services;
#if IOS
using Microsoft.Maui.Platform;
#endif
namespace KaraokeApp;

public static class MauiProgram
{
    #if ANDROID
    // Android: обрезка по границам отключена — содержимое (списки, карусели, плашки) не режется по краям и снизу
    static void NoClipA(Android.Views.View v)
    {
        try
        {
            Android.Views.View x = v;
            for (int i = 0; i < 4 && x != null; i++)
            {
                if (x is Android.Views.ViewGroup g) { g.SetClipChildren(false); g.SetClipToPadding(false); }
                x = x.Parent as Android.Views.View;
            }
        }
        catch { }
    }
#endif

    public static MauiApp CreateMauiApp()
    {
        CrashLog.Install();
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();

        // Убираем подчёркивание у полей ввода на Android
        Microsoft.Maui.Handlers.EntryHandler.Mapper.AppendToMapping("NoUnderline", (handler, view) =>
        {
#if ANDROID
            handler.PlatformView.BackgroundTintList =
                Android.Content.Res.ColorStateList.ValueOf(Android.Graphics.Color.Transparent);
#endif
        });

        // Ползунки: вибрация на каждом проценте (только когда двигает пользователь) и классический вид на iOS
        Microsoft.Maui.Handlers.SliderHandler.Mapper.AppendToMapping("Feel", (handler, view) =>
        {
            if (view is Slider sl) SliderFeel.Attach(sl);
#if IOS
            try
            {
                if ((view as Slider)?.StyleId != "classic") return;   // классический ползунок только у перемотки трека
                var ui = handler.PlatformView;
                var col = (view as Slider)?.ThumbColor ?? Colors.White;
                var img = SliderFeel.ThumbImage(col);
                ui.SetThumbImage(img, UIKit.UIControlState.Normal);
                ui.SetThumbImage(img, UIKit.UIControlState.Highlighted);
            }
            catch { }
#endif
        });

#if IOS
        // Стеклянные круглые кнопки «назад» и стеклянные плашки (Border со StyleId="glass") — системное стекло iOS
        Microsoft.Maui.Handlers.ImageButtonHandler.Mapper.AppendToMapping("Glass", (handler, view) =>
        {
            try
            {
                // сердечки на обложках — стекло iOS 26 (растягивается), значок меняется из HeartToggle
                if (view is Controls.HeartToggle ht && !ht.Plain)
                {
                    ht.BackgroundColor = Colors.Transparent;
                    ht.CornerRadius = 0;
                    ht.Padding = 0;
                    if (NativeGlass.TryGlassIconButton(handler.PlatformView, ht.CurrentIcon, ht.Box * 0.5))
                        ht.GlassOn = true;
                    else
                        NativeGlass.Attach(handler.PlatformView, ht.Box / 2, 0.06f);
                    return;
                }
                // кнопки шапки: «назад», «текст», «изменить», «очередь», «удалить» — стекло
                if (view is ImageButton ib && ib.Source is FileImageSource fs &&
                    (fs.File == "i_chevron.png" || fs.File == "i_text.png" || fs.File == "i_pencil.png" || fs.File == "i_queue.png" || fs.File == "i_trash.png"))
                {
                    string icon = fs.File.Replace(".png", "");
                    ib.BackgroundColor = Colors.Transparent;
                    ib.CornerRadius = 0;
                    // iOS 26: системная стеклянная кнопка (растягивается как в Telegram); иначе — запасной вариант со стеклом под кнопкой
                    var dk = ib.StyleId == "glassdark" ? UIKit.UIColor.FromRGBA(0f, 0f, 0f, 0.38f) : null;   // чуть притемнённое стекло
                    if (!NativeGlass.TryGlassButton(handler.PlatformView, icon, 20, dk))
                        NativeGlass.Attach(handler.PlatformView, -1, 0.06f, false, dk);
                }
            }
            catch { }
        });
        // Текстовые кнопки со StyleId="glassbtn" («Готово» и т.п.) — стеклянная капсула
        Microsoft.Maui.Handlers.ButtonHandler.Mapper.AppendToMapping("GlassBtn", (handler, view) =>
        {
            try
            {
                if (view is Button b && (b.StyleId == "glassbtn" || b.StyleId == "glassbtnacc" || b.StyleId == "glassbtndark"))
                {
                    b.BackgroundColor = Colors.Transparent;
                    b.BorderWidth = 0;
                    b.TextColor = Colors.White;   // раньше текст «Готово» был серым, как у выключенной кнопки
                    b.IsEnabled = true;
                    if (b.StyleId != "glassbtndark" && NativeGlass.TryGlassTextButton(handler.PlatformView,
                            b.StyleId == "glassbtnacc" ? UIKit.UIColor.FromRGBA(0.93f, 0.28f, 0.60f, 0.45f) : null))
                    {
                        // системное стекло: родное растягивание под пальцем (запасной вариант ниже — для iOS < 26)
                    }
                    else if (b.StyleId == "glassbtnacc")   // акцентная стеклянная кнопка: розовый тинт стекла
                        NativeGlass.Attach(handler.PlatformView, 20, 0.10f, false, UIKit.UIColor.FromRGBA(0.93f, 0.28f, 0.60f, 0.45f));
                    else if (b.StyleId == "glassbtndark")   // чуть притемнённое стекло, чтобы кнопку (Debug settings) было видно
                        NativeGlass.Attach(handler.PlatformView, 16, 0.06f, false, UIKit.UIColor.FromRGBA(0f, 0f, 0f, 0.38f));
                    else
                        NativeGlass.Attach(handler.PlatformView, -1, 0.06f);
                }
            }
            catch { }
        });
        // Системные значки SF Symbols: Image со StyleId "sf:имя|ЦВЕТ" (шторка устройств)
        Microsoft.Maui.Handlers.ImageHandler.Mapper.AppendToMapping("Sf", (handler, view) =>
        {
            try
            {
                var id = (view as Image)?.StyleId;
                if (id == null || !id.StartsWith("sf:")) return;
                var parts = id.Substring(3).Split('|');
                var img = UIKit.UIImage.GetSystemImage(parts[0]);
                if (img == null) return;
                var col = UIKit.UIColor.White;
                if (parts.Length > 1 && parts[1].Length == 6)
                {
                    int v = Convert.ToInt32(parts[1], 16);
                    col = UIKit.UIColor.FromRGB((v >> 16) & 255, (v >> 8) & 255, v & 255);
                }
                handler.PlatformView.Image = img.ApplyTintColor(col, UIKit.UIImageRenderingMode.AlwaysOriginal);
                handler.PlatformView.ContentMode = UIKit.UIViewContentMode.ScaleAspectFit;
            }
            catch { }
        });
        Microsoft.Maui.Handlers.BorderHandler.Mapper.AppendToMapping("Glass", (handler, view) =>
        {
            try
            {
                if (view is Border b && b.StyleId == "glass")
                {
                    double r = 16;
                    if (b.StrokeShape is Microsoft.Maui.Controls.Shapes.RoundRectangle rr) r = rr.CornerRadius.TopLeft;
                    // собственные фон и обводку плашки рисует MAUI — они не тянутся вместе со стеклом и оставались «тенью». Рисуем всё стеклом.
                    UIKit.UIColor tc = null;
                    var bg = b.BackgroundColor;
                    if (bg != null && bg.Alpha > 0.01f) tc = UIKit.UIColor.FromRGBA(bg.Red, bg.Green, bg.Blue, Math.Min(0.55f, bg.Alpha));
                    NativeGlass.Attach(handler.PlatformView, r, 0.03f, interactive: true, tintColor: tc);
                    b.BackgroundColor = Colors.Transparent;
                    b.Stroke = Colors.Transparent;
                }
            }
            catch { }
        });
#endif

#if ANDROID
        // Android: «жидкое» нажатие (вырастает, тянется за пальцем, пружинит) ТОЛЬКО у текстовых кнопок glassbtn («Готово»), мини-плеера и нижней панели.
        // Остальные кнопки/плашки — как были. Настоящего размытия фона нет.
        {
            var rim = new LinearGradientBrush(new GradientStopCollection
            {
                new GradientStop(Color.FromArgb("#66FFFFFF"), 0f),
                new GradientStop(Color.FromArgb("#14FFFFFF"), 0.55f),
                new GradientStop(Color.FromArgb("#40FFFFFF"), 1f),
            }, new Point(0, 0), new Point(1, 1));
            Microsoft.Maui.Handlers.ButtonHandler.Mapper.AppendToMapping("GlassBtnA", (handler, view) =>
            {
                try
                {
                    if (view is Button b && b.StyleId == "glassbtn")
                    {
                        b.BackgroundColor = Color.FromArgb("#8C150F22");
                        b.BorderColor = Color.FromArgb("#40FFFFFF");
                        b.BorderWidth = 1;
                        b.TextColor = Colors.White;
                        b.CornerRadius = 22;
                    }
                }
                catch { }
            });
            Microsoft.Maui.Handlers.BorderHandler.Mapper.AppendToMapping("GlassA", (handler, view) =>
            {
                try
                {
                    if (view is Border b && b.StyleId == "glass" && b.AutomationId == "MiniPlate")
                    {
                        var bg = b.BackgroundColor;
                        // под плашкой нет размытия, поэтому тёмная подложка плотнее, чтобы текст под ней не просвечивал
                        if (!BackdropBlur.Supported && (bg == null || bg.Alpha < 0.8f)) b.BackgroundColor = Color.FromArgb("#D0150F22"); else if (BackdropBlur.Supported) b.BackgroundColor = Color.FromArgb("#8C150F22");
                        b.Stroke = rim;
                        b.StrokeThickness = 1;
                    }
                }
                catch { }
            });
        }
#endif

        // Вибрация на каждое нажатие кнопки
        Microsoft.Maui.Handlers.ButtonHandler.Mapper.AppendToMapping("Haptic", (handler, view) =>
        { if (view is Button b) SliderFeel.AttachTap(b); });
        Microsoft.Maui.Handlers.ImageButtonHandler.Mapper.AppendToMapping("Haptic", (handler, view) =>
        { if (view is ImageButton b) SliderFeel.AttachTap(b); });

#if ANDROID
        // Полосы прокрутки убраны и на Android
        Microsoft.Maui.Handlers.ScrollViewHandler.Mapper.AppendToMapping("NoBar", (h, v) =>
        { try { h.PlatformView.VerticalScrollBarEnabled = false; h.PlatformView.HorizontalScrollBarEnabled = false; NoClipA(h.PlatformView); } catch { } });
        Microsoft.Maui.Controls.Handlers.Items.CollectionViewHandler.Mapper.AppendToMapping("NoBar", (h, v) =>
        { try { if (v is ItemsView iv) { iv.VerticalScrollBarVisibility = ScrollBarVisibility.Never; iv.HorizontalScrollBarVisibility = ScrollBarVisibility.Never; } NoClipA(h.PlatformView); } catch { } });
#endif
#if IOS
        // Прокрутка убирает клавиатуру
        Microsoft.Maui.Handlers.ScrollViewHandler.Mapper.AppendToMapping("KbDismiss", (h, v) =>
        { try { h.PlatformView.KeyboardDismissMode = UIKit.UIScrollViewKeyboardDismissMode.Interactive; h.PlatformView.ShowsVerticalScrollIndicator = false; h.PlatformView.ShowsHorizontalScrollIndicator = false; } catch { } });
        // Системные полосы прокрутки убраны везде (и у старого CollectionViewHandler, и у нового CollectionViewHandler2 из .NET 10)
        static void NoBarNative(UIKit.UIView v, int d = 0)
        {
            try
            {
                if (v == null || d > 3) return;
                if (v is UIKit.UIScrollView sv) { sv.ShowsVerticalScrollIndicator = false; sv.ShowsHorizontalScrollIndicator = false; }
                foreach (var c in v.Subviews) NoBarNative(c, d + 1);
            }
            catch { }
        }
        static void NoBarLater(UIKit.UIView v)
        {
            NoBarNative(v);
            foreach (var t in new[] { 0.2, 1.0, 3.0 })
                Foundation.NSTimer.CreateScheduledTimer(t, _ => NoBarNative(v));
        }
        Microsoft.Maui.Controls.Handlers.Items.CollectionViewHandler.Mapper.AppendToMapping("NoBar", (h, v) =>
        { try { if (v is ItemsView iv) { iv.VerticalScrollBarVisibility = ScrollBarVisibility.Never; iv.HorizontalScrollBarVisibility = ScrollBarVisibility.Never; } NoBarLater(h.PlatformView); } catch { } });
        Microsoft.Maui.Controls.Handlers.Items2.CollectionViewHandler2.Mapper.AppendToMapping("NoBar", (h, v) =>
        { try { if (v is ItemsView iv) { iv.VerticalScrollBarVisibility = ScrollBarVisibility.Never; iv.HorizontalScrollBarVisibility = ScrollBarVisibility.Never; } NoBarLater(h.PlatformView); } catch { } });

        // Поля ввода: видимая скруглённая окантовка (если поле не лежит внутри своей рамки), без панели подсказок над клавиатурой
        static bool InFrame(Element e) { var p = e?.Parent; return p is Border || (p is Grid && p.Parent is Border); }
        static void Outline(UIKit.UIView v)
        {
            v.BackgroundColor = UIKit.UIColor.FromRGB(28, 28, 30);
            v.Layer.CornerRadius = 10;
            v.Layer.BorderWidth = 1;
            v.Layer.BorderColor = UIKit.UIColor.FromWhiteAlpha(1f, 0.28f).CGColor;
            v.ClipsToBounds = true;
        }
        Microsoft.Maui.Handlers.EntryHandler.Mapper.AppendToMapping("IosField", (handler, view) =>
        {
            var tf = handler.PlatformView;
            tf.BorderStyle = UIKit.UITextBorderStyle.None;
            if (view is Entry en && !InFrame(en))
            {
                Outline(tf);
                if (en.MinimumHeightRequest < 44) en.MinimumHeightRequest = 44;   // поле было слишком низким и выглядело капсулой
                tf.RightView = new UIKit.UIView(new CoreGraphics.CGRect(0, 0, 12, 10));
                tf.RightViewMode = UIKit.UITextFieldViewMode.Always;
                tf.LeftView = new UIKit.UIView(new CoreGraphics.CGRect(0, 0, 12, 10));
                tf.LeftViewMode = UIKit.UITextFieldViewMode.Always;
            }
            else tf.BackgroundColor = UIKit.UIColor.Clear;
            try
            {
                tf.InputAssistantItem.LeadingBarButtonGroups = new UIKit.UIBarButtonItemGroup[0];
                tf.InputAssistantItem.TrailingBarButtonGroups = new UIKit.UIBarButtonItemGroup[0];
            }
            catch { }
        });
        Microsoft.Maui.Handlers.EditorHandler.Mapper.AppendToMapping("IosField", (handler, view) =>
        {
            try
            {
                handler.PlatformView.InputAssistantItem.LeadingBarButtonGroups = new UIKit.UIBarButtonItemGroup[0];
                handler.PlatformView.InputAssistantItem.TrailingBarButtonGroups = new UIKit.UIBarButtonItemGroup[0];
                if (view is Editor ed && !InFrame(ed))
                {
                    Outline(handler.PlatformView);
                    handler.PlatformView.TextContainerInset = new UIKit.UIEdgeInsets(10, 8, 10, 8);
                }
            }
            catch { }
        });
        // Выпадающие списки и время: скруглённая рамка с серым фоном, текст по центру с отступами
        void Soften(UIKit.UITextField tf)
        {
            tf.BorderStyle = UIKit.UITextBorderStyle.None;
            Outline(tf);
            tf.TextAlignment = UIKit.UITextAlignment.Center;
        }
        Microsoft.Maui.Handlers.PickerHandler.Mapper.AppendToMapping("IosSoft", (h, v) => Soften(h.PlatformView));
        Microsoft.Maui.Handlers.TimePickerHandler.Mapper.AppendToMapping("IosSoft", (h, v) => Soften(h.PlatformView));
        Microsoft.Maui.Handlers.DatePickerHandler.Mapper.AppendToMapping("IosSoft", (h, v) => Soften(h.PlatformView));
#endif

        return builder.Build();
    }
}

/// <summary>Тактильный отклик ползунков и кнопок.</summary>
public static class SliderFeel
{
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, object> done = new();
    class State { public bool Drag; public int Last = -1; }

    public static void Attach(Slider s)
    {
        if (done.TryGetValue(s, out _)) return;
        var st = new State();
        done.Add(s, st);
        s.DragStarted += (_, _) => { st.Drag = true; st.Last = Pct(s); };
        s.DragCompleted += (_, _) => st.Drag = false;
        s.ValueChanged += (_, _) =>
        {
            if (!st.Drag) return;
            int p = Pct(s);
            if (p != st.Last) { st.Last = p; Haptic.Tick(); }
        };
    }

    static int Pct(Slider s)
    {
        double span = s.Maximum - s.Minimum;
        return span <= 0 ? 0 : (int)Math.Round((s.Value - s.Minimum) / span * 100);
    }

    public static void AttachTap(Button b)
    {
        if (done.TryGetValue(b, out _)) return;
        done.Add(b, b);
        b.Pressed += (_, _) => Haptic.Tap();
    }

    public static void AttachTap(ImageButton b)
    {
        if (done.TryGetValue(b, out _)) return;
        done.Add(b, b);
        b.Pressed += (_, _) => Haptic.Tap();
    }

#if IOS
    /// <summary>Круглый «бегунок» старого вида вместо новой пилюли iOS 26.</summary>
    public static UIKit.UIImage ThumbImage(Color c)
    {
        const double d = 20;
        var r = new UIKit.UIGraphicsImageRenderer(new CoreGraphics.CGSize(d, d));
        return r.CreateImage(ctx =>
        {
            c.ToPlatform().SetFill();
            ctx.CGContext.FillEllipseInRect(new CoreGraphics.CGRect(0, 0, d, d));
        });
    }
#endif
}

public static class CrashLog
{
    static string FilePath => Path.Combine(FileSystem.AppDataDirectory, "last_crash.txt");

    public static void Install()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Write(e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { Write(e.Exception); e.SetObserved(); };
#if ANDROID
        Android.Runtime.AndroidEnvironment.UnhandledExceptionRaiser += (_, e) => Write(e.Exception);
#endif
    }

    static void Write(Exception ex)
    {
        try { if (ex != null) { File.WriteAllText(FilePath, DateTime.Now + "\n" + ex); Services.Dbg.Log("крах", ex.ToString().Replace('\n', ' ')); } } catch { }
    }

    /// <summary>Текст последнего падения (и удаляет его), либо null.</summary>
    public static string Take()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            var t = File.ReadAllText(FilePath);
            File.Delete(FilePath);
            return t;
        }
        catch { return null; }
    }
}
