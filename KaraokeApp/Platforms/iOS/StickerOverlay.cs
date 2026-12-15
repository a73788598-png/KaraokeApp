using CoreGraphics;
using Foundation;
using UIKit;

namespace KaraokeApp;

/// <summary>Окно поверх всего: плашка KaraNova на месте Dynamic Island и питомец, который ходит по её верхнему краю.</summary>
public static class StickerOverlay
{
    sealed class PassWindow : UIWindow
    {
        public PassWindow(UIWindowScene scene) : base(scene) { }
        public override UIView HitTest(CGPoint point, UIEvent uievent) => null; // касания проходят сквозь окно
    }

    static PassWindow window;
    static UIView pill;
    static UIImageView pet;
    static NSTimer timer;
    static UIImage[] walk = new UIImage[2];
    static UIImage sit;
    static string shownPet;
    static int pillKind = -1;

    // состояние ходьбы
    static double x, dir = 1;
    static bool sitting;
    static double untilSwitch;
    static int frame;
    static double lastStep;
    static double minX, maxX, petW, petH;

    // Размеры и положение острова берутся по модели телефона (таблица DeviceMetrics из Telegram-iOS), иначе — по safe area
    static double IslandW = 126, IslandH = 37.33, IslandTop = 11;
    // Плашка спрятана ЗА островом: на 3 pt меньше него с каждой стороны — на экране не видна, на скриншоте видна
    const double Inset = 3;
    static double PillW => IslandW - 2 * Inset;
    static double PillH => IslandH - 2 * Inset;
    static double PillTop => IslandTop + Inset;

    [System.Runtime.InteropServices.DllImport("/usr/lib/libSystem.dylib")]
    static extern int sysctlbyname(string name, byte[] oldp, ref nint oldlenp, IntPtr newp, nint newlen);

    static string ModelId()
    {
        try
        {
            nint len = 0;
            sysctlbyname("hw.machine", null, ref len, IntPtr.Zero, 0);
            var buf = new byte[len];
            sysctlbyname("hw.machine", buf, ref len, IntPtr.Zero, 0);
            return System.Text.Encoding.ASCII.GetString(buf).TrimEnd('\0');
        }
        catch { return ""; }
    }

    static void DetectIsland(double safeTop)
    {
        switch (ModelId())
        {
            case "iPhone19,2": case "iPhone19,3": case "iPhone19,7":   // 18 Pro / Pro Max: остров заметно меньше
                IslandW = 284.0 / 3.0; IslandH = 110.0 / 3.0; IslandTop = 14; return;
            case "iPhone18,4":                                          // iPhone Air
                IslandW = 126; IslandH = 112.0 / 3.0; IslandTop = 59.0 / 3.0; return;
            case "iPhone17,1": case "iPhone17,2": case "iPhone18,1": case "iPhone18,2": case "iPhone18,3":   // 16 Pro / 17 Pro
                IslandW = 126; IslandH = 112.0 / 3.0; IslandTop = 41.0 / 3.0; return;
            case "iPhone15,2": case "iPhone15,3": case "iPhone15,4": case "iPhone15,5": case "iPhone16,1": case "iPhone16,2":
            case "iPhone17,3": case "iPhone17,4":                       // 14 Pro … 16
                IslandW = 126; IslandH = 112.0 / 3.0; IslandTop = 11; return;
        }
        // неизвестная модель: как у 16 Pro, если safe area большая, иначе как у 14 Pro
        IslandW = 126; IslandH = 112.0 / 3.0; IslandTop = safeTop >= 60 ? 41.0 / 3.0 : 11;
    }
    const double Scale = 1.07;

    static UIImage Load(string name)
    {
        try
        {
            var t = FileSystem.OpenAppPackageFileAsync("pets/" + name + ".png");
            using var st = t.GetAwaiter().GetResult();
            using var ms = new MemoryStream();
            st.CopyTo(ms);
            return UIImage.LoadFromData(NSData.FromArray(ms.ToArray()));
        }
        catch { return null; }
    }

    public static void Show(string petId, bool withPet = true, bool notch = false, bool plain = false)
    {
        var scene = UIApplication.SharedApplication.ConnectedScenes.OfType<UIWindowScene>().FirstOrDefault();
        if (scene == null) return;
        double W = scene.Screen.Bounds.Width;

        if (window == null)
        {
            window = new PassWindow(scene)
            {
                WindowLevel = UIWindowLevel.StatusBar + 100,
                BackgroundColor = UIColor.Clear,
                RootViewController = new UIViewController { View = { BackgroundColor = UIColor.Clear, UserInteractionEnabled = false } },
            };
            window.Frame = scene.Screen.Bounds;
        }
        window.Hidden = false;
        var root = window.RootViewController.View;
        try
        {
            var kw = UIApplication.SharedApplication.ConnectedScenes.OfType<UIWindowScene>().SelectMany(sc => sc.Windows).FirstOrDefault(w => w != window && w.IsKeyWindow);
            if (notch) { IslandW = 160; IslandH = 28; IslandTop = 0; }   // чёлка: плашка целиком под ней (у чёлки ≥209×30 pt)
            else if (plain) { IslandW = 106; IslandH = 30; IslandTop = 19; }   // телефон без выреза: небольшая видимая плашка сразу под строкой состояния
            else DetectIsland(kw?.SafeAreaInsets.Top ?? 0);
        }
        catch { }

        // плашка
        if (pill == null)
        {
            pillKind = KaraokeApp.Services.Stickers.PickPill();
            BuildPill(root, W);
        }

        // питомец (на телефонах с чёлкой и при выключенных стикерсах — только плашка)
        if (!withPet)
        {
            timer?.Invalidate(); timer = null;
            if (pet != null) pet.Hidden = true;
            return;
        }
        if (pet != null) pet.Hidden = false;
        if (shownPet != petId || pet == null)
        {
            shownPet = petId;
            walk[0] = Load(petId + "_walk0"); walk[1] = Load(petId + "_walk1"); sit = Load(petId + "_sit");
            if (pet == null)
            {
                pet = new UIImageView { UserInteractionEnabled = false };
                pet.Layer.MagnificationFilter = CoreAnimation.CALayer.FilterNearest;
                pet.ContentMode = UIViewContentMode.ScaleToFill;
                root.AddSubview(pet);
            }
            petW = 18 * Scale; petH = 13 * Scale;
            minX = (W - IslandW) / 2 + 12;
            maxX = (W + IslandW) / 2 - 12 - petW;
            x = (minX + maxX) / 2;
            sitting = false; dir = 1; frame = 0;
            untilSwitch = Now() + 4;
            Place();
        }

        timer?.Invalidate();
        timer = NSTimer.CreateRepeatingScheduledTimer(1.0 / 20, _ => Step());
        NSRunLoop.Main.AddTimer(timer, NSRunLoopMode.Common);
    }

    static double Now() => Environment.TickCount64 / 1000.0;

    static void BuildPill(UIView root, double W)
    {
        UIColor bg, fg;
        switch (pillKind)
        {
            case 1: bg = UIColor.FromRGB(42, 171, 238); fg = UIColor.White; break;      // голубая
            case 2: bg = UIColor.FromRGB(255, 90, 150); fg = UIColor.White; break;      // розовая
            default: bg = UIColor.White; fg = UIColor.FromRGB(24, 24, 30); break;       // белая
        }
        pill = new UIView(new CGRect((W - PillW) / 2, PillTop, PillW, PillH))
        {
            BackgroundColor = bg,
            UserInteractionEnabled = false,
        };
        pill.Layer.CornerRadius = (nfloat)(PillH / 2);
        pill.ClipsToBounds = true;

        var icon = new UIImageView(new CGRect(8, (PillH - 20) / 2, 20, 20)) { Image = Load("pill_icon") };
        icon.Layer.CornerRadius = (nfloat)6; icon.ClipsToBounds = true;
        pill.AddSubview(icon);

        var label = new UILabel(new CGRect(34, (PillH - 22) / 2, PillW - 34 - 6, 22))
        {
            Text = "KaraNova",
            TextColor = fg,
            Font = UIFont.SystemFontOfSize(15, UIFontWeight.Bold),
            AdjustsFontSizeToFitWidth = true,
            MinimumScaleFactor = 0.7f,
        };
        pill.AddSubview(label);
        root.AddSubview(pill);
    }

    static void Step()
    {
        if (pet == null) return;
        double now = Now();
        double dt = Math.Min(0.1, now - lastStep); lastStep = now;
        if (now >= untilSwitch)
        {
            sitting = !sitting;
            untilSwitch = now + (sitting ? 3 + Random.Shared.NextDouble() * 4 : 4 + Random.Shared.NextDouble() * 6);
            if (!sitting && Random.Shared.Next(2) == 0) dir = -dir;
        }
        if (!sitting)
        {
            x += dir * 14 * dt; // пикселей в секунду
            if (x <= minX) { x = minX; dir = 1; }
            if (x >= maxX) { x = maxX; dir = -1; }
            frame = ((int)(now * 4)) % 2;
        }
        Place();
    }

    static void Place()
    {
        if (pet == null) return;
        var img = sitting ? sit : walk[frame];
        if (img != null) pet.Image = img;
        pet.Frame = new CGRect(x, IslandTop - petH + 2, petW, petH);
        pet.Transform = dir < 0 ? CGAffineTransform.MakeScale(-1, 1) : CGAffineTransform.MakeIdentity();
    }

    public static void Hide()
    {
        timer?.Invalidate(); timer = null;
        if (window != null) window.Hidden = true;
    }
}
