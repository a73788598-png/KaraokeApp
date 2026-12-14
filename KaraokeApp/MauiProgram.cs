#if IOS
using Microsoft.Maui.Platform;
using KaraokeApp.Services;
#endif
namespace KaraokeApp;

public static class MauiProgram
{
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
                var ui = handler.PlatformView;
                var col = (view as Slider)?.ThumbColor ?? Colors.White;
                var img = SliderFeel.ThumbImage(col);
                ui.SetThumbImage(img, UIKit.UIControlState.Normal);
                ui.SetThumbImage(img, UIKit.UIControlState.Highlighted);
            }
            catch { }
#endif
        });

        // Вибрация на каждое нажатие кнопки
        Microsoft.Maui.Handlers.ButtonHandler.Mapper.AppendToMapping("Haptic", (handler, view) =>
        { if (view is Button b) SliderFeel.AttachTap(b); });
        Microsoft.Maui.Handlers.ImageButtonHandler.Mapper.AppendToMapping("Haptic", (handler, view) =>
        { if (view is ImageButton b) SliderFeel.AttachTap(b); });

#if IOS
        // Поля ввода: без системной рамки, без панели подсказок над клавиатурой
        Microsoft.Maui.Handlers.EntryHandler.Mapper.AppendToMapping("IosField", (handler, view) =>
        {
            var tf = handler.PlatformView;
            tf.BorderStyle = UIKit.UITextBorderStyle.None;
            tf.BackgroundColor = UIKit.UIColor.Clear;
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
            }
            catch { }
        });
        // Выпадающие списки и время: скруглённые, серого цвета как в Telegram
        void Soften(UIKit.UITextField tf)
        {
            tf.BorderStyle = UIKit.UITextBorderStyle.None;
            tf.BackgroundColor = UIKit.UIColor.FromRGB(28, 28, 30);
            tf.Layer.CornerRadius = 12;
            tf.ClipsToBounds = true;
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
        try { if (ex != null) File.WriteAllText(FilePath, DateTime.Now + "\n" + ex); } catch { }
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
